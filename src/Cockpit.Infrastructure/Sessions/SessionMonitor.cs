using System.Collections.Concurrent;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Agents;
using Cockpit.Core.Abstractions.Notifications;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Diagnostics;
using Cockpit.Infrastructure.Agents;
using Microsoft.Extensions.Logging;

namespace Cockpit.Infrastructure.Sessions;

// AC-1312: automatic safety net; the host remembers incidents across assistant conversation restarts.
public sealed class SessionMonitor(
    IAgentMessageInbox inbox,
    INotificationSettingsStore settingsStore,
    SessionWatcher watcher,
    ILogger<SessionMonitor> logger) : ISingletonService, IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
    private const string SenderPaneId = "cockpit-session-monitor";
    private const string TruncationMarker = " … (more session details omitted)";
    private const int MaxMessageLength = 2_000;
    private const string Failed = "failed";
    private const string Abandoned = "abandoned-processes";

    private readonly Dictionary<string, Observation> _lastSeen = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<ClosedSessionProcessCheck> _closedChecks = new();
    private readonly Dictionary<string, Observation> _closedWithSurvivors = new(StringComparer.Ordinal);
    private readonly HashSet<(string PaneId, string Signal)> _reported = [];
    private readonly Queue<DateTimeOffset> _sent = new();
    private ITimer? _timer;
    private int _looking;
    private bool _disposed;

    public Func<IReadOnlyList<ISessionHandle>>? Watching { get; set; }

    public TimeProvider Time { get; set; } = TimeProvider.System;

    public Func<ISessionHandle, Task<IReadOnlyList<string>>> Tail { get; set; } = async handle =>
        handle.HasReadableTranscript
            ? (await handle.ReadTranscriptAsync(5).ConfigureAwait(false)).Entries.Select(entry => entry.Text).ToList()
            : [];

    public void Start()
    {
        if (_timer is not null || _disposed)
        {
            return;
        }

        _timer = Time.CreateTimer(_ => _OnTick(), null, Interval, Interval);
    }

    internal void ObserveClosedSession(ClosedSessionProcessCheck check) => _closedChecks.Enqueue(check);

    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || Watching is not { } watching || Interlocked.CompareExchange(ref _looking, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var live = new Dictionary<string, Observation>(StringComparer.Ordinal);
            foreach (ISessionHandle handle in watching())
            {
                if (handle.IsTerminal)
                {
                    continue;
                }

                try
                {
                    var workspaceId = handle.PlacedWorkspaceId;
                    var title = handle.Title;
                    SessionWakeState state = await handle.ReadWakeStateAsync().ConfigureAwait(false);
                    bool needsAttention = state.SessionStatus == SessionStatus.NeedsAttention || state.HasPendingConsent
                        || (await handle.ReadPendingPermissionsAsync().ConfigureAwait(false)).Count > 0;
                    live[handle.PaneId] = new Observation(handle, workspaceId, title, state.SessionStatus, needsAttention,
                        watcher.CaptureArming(handle.PaneId, SessionWatchEvents.Gone));
                }
                catch (Exception exception)
                {
                    logger.LogDebug(exception, "Reading monitor state for {PaneId} failed; the next tick tries again.", handle.PaneId);
                    if (_lastSeen.TryGetValue(handle.PaneId, out Observation? previous))
                    {
                        live[handle.PaneId] = previous;
                    }
                }
            }

            var active = new Dictionary<(string PaneId, string Signal), Observation>();
            foreach ((string paneId, Observation session) in live)
            {
                if (session.Status == SessionStatus.Failed)
                {
                    active[(paneId, Failed)] = session;
                }
                if (session.NeedsAttention)
                {
                    active[(paneId, SessionWatchEvents.NeedsAttention)] = session;
                }
            }

            foreach ((string paneId, Observation last) in _lastSeen)
            {
                if (!live.ContainsKey(paneId) && last.Status is not (SessionStatus.Idle or SessionStatus.Done)
                    && !last.GoneArmed())
                {
                    active[(paneId, SessionWatchEvents.Gone)] = last;
                }
            }

            _ReadClosedChecks();
            foreach ((string paneId, Observation session) in _closedWithSurvivors)
            {
                active[(paneId, Abandoned)] = session;
            }

            _reported.IntersectWith(active.Keys.Where(key => !_lastSeen.TryGetValue(key.PaneId, out var previous)
                || previous.WorkspaceId == active[key].WorkspaceId));
            var findings = active.Where(entry => !_reported.Contains(entry.Key) && !_IsArmed(entry.Key)).ToList();
            if (findings.Count > 0)
            {
                var settings = await settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
                DateTimeOffset now = Time.GetUtcNow();
                while (_sent.TryPeek(out DateTimeOffset sent) && now - sent >= TimeSpan.FromHours(1))
                {
                    _sent.Dequeue();
                }

                foreach (var workspace in findings.GroupBy(entry => entry.Value.WorkspaceId))
                {
                    if (_sent.Count >= Math.Max(1, settings.MonitorMessagesPerHour))
                    {
                        break;
                    }

                    if (await _ReportAsync(workspace).ConfigureAwait(false))
                    {
                        _sent.Enqueue(now);
                        foreach (var entry in workspace)
                        {
                            if (entry.Key.Signal == Abandoned)
                            {
                                _closedWithSurvivors.Remove(entry.Key.PaneId);
                            }
                            else
                            {
                                _reported.Add(entry.Key);
                            }
                        }
                    }
                }
            }

            _Remember(live, active);
        }
        finally
        {
            Interlocked.Exchange(ref _looking, 0);
        }
    }

    private void _ReadClosedChecks()
    {
        while (_closedChecks.TryDequeue(out var check))
        {
            try
            {
                var survivors = check.FindSurvivors();
                if (survivors.Count > 0)
                {
                    _closedWithSurvivors[check.PaneId] = new Observation(null, check.WorkspaceId, check.Title, check.Status,
                        false, () => false, survivors);
                }
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Could not verify processes after closing pane {PaneId}.", check.PaneId);
            }
        }
    }

    private async Task<bool> _ReportAsync(IGrouping<string?, KeyValuePair<(string PaneId, string Signal), Observation>> workspace)
    {
        var summaries = new List<string>();
        var processDetails = new List<string>();
        var transcripts = new List<string>();
        var panes = workspace.GroupBy(entry => entry.Key.PaneId).ToArray();
        foreach (var group in panes)
        {
            Observation session = group.First().Value;
            string signals = string.Join(", ", group.Select(entry => entry.Key.Signal));
            var survivors = group.FirstOrDefault(entry => entry.Key.Signal == Abandoned).Value?.SurvivingProcesses;
            string abandoned = survivors is null ? string.Empty : $"; {survivors.Count} processes survived teardown";
            summaries.Add($"Session '{_Short(session.Title, 120)}' ({group.Key}) — {signals}{abandoned}; last status: {session.Status}.");
            if (survivors is not null)
            {
                processDetails.AddRange(survivors.Select(process =>
                    $"  ({group.Key}) PID {process.ProcessId}, parent PID {process.ParentProcessId}, path: {_Short(process.ExecutablePath ?? "unavailable", 320)}"));
            }
            if (session.Handle is { } handle)
            {
                IReadOnlyList<string> rows = await _TailAsync(handle).ConfigureAwait(false);
                string tail = string.Join("\n", rows.TakeLast(5).Select(row => "> " + _Short(row, 200)));
                if (tail.Length > 0 && handle.PlacedWorkspaceId == session.WorkspaceId)
                {
                    transcripts.Add($"{group.Key}:\n{tail}");
                }
            }
        }

        // Put identities before transcripts so a long tail cannot hide the other affected panes.
        string body = string.Join("\n", summaries.Concat(processDetails)) + "\n\n" + string.Join("\n\n", transcripts)
            + "\nNothing has been started about it.";
        if (body.Length > MaxMessageLength)
        {
            body = body[..(MaxMessageLength - TruncationMarker.Length)] + TruncationMarker;
        }

        var delivery = AgentMessageInbox.DeliverHostReport(inbox, SenderPaneId, "session", body,
            workspace.Key, panes.Length == 1 ? panes[0].Key : null);
        if (delivery.Outcome == AgentMessageDeliveryOutcome.RecipientInboxFull)
        {
            return false;
        }

        logger.LogInformation("Session monitor queued {Count} findings for the effective manager.", workspace.Count());
        return true;
    }

    private bool _IsArmed((string PaneId, string Signal) finding) => watcher.IsArmed(finding.PaneId,
        finding.Signal == Failed ? SessionWatchEvents.BusyToIdle : finding.Signal);

    private void _Remember(Dictionary<string, Observation> live, Dictionary<(string PaneId, string Signal), Observation> active)
    {
        // A disappeared pane held by the ceiling or a full inbox must survive until its report is accepted.
        foreach (var entry in active.Where(entry => entry.Key.Signal == SessionWatchEvents.Gone && !_reported.Contains(entry.Key)))
        {
            live.TryAdd(entry.Key.PaneId, entry.Value);
        }
        _lastSeen.Clear();
        foreach ((string paneId, Observation session) in live)
        {
            _lastSeen[paneId] = session;
        }
    }

    private async Task<IReadOnlyList<string>> _TailAsync(ISessionHandle handle)
    {
        try
        {
            return await Tail(handle).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogDebug(exception, "Reading monitor transcript for {PaneId} failed; reporting without it.", handle.PaneId);
            return [];
        }
    }

    private static string _Short(string text, int limit)
    {
        string single = AgentMessageContent.Normalize(text, out _).ReplaceLineEndings(" ").Trim();
        return single.Length <= limit ? single : single[..limit] + "…";
    }

    private async void _OnTick()
    {
        try
        {
            await RunOnceAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "A session monitor tick failed; the next tick tries again.");
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
        _timer = null;
    }

    private sealed record Observation(ISessionHandle? Handle, string? WorkspaceId, string Title, SessionStatus Status,
        bool NeedsAttention, Func<bool> GoneArmed, IReadOnlyList<SessionProcessIdentity>? SurvivingProcesses = null);
}
