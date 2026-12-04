using System.ComponentModel;
using System.Diagnostics;
using Cockpit.Core.Abstractions.Diagnostics;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Diagnostics;

namespace Cockpit.App.Services;

// Samples what the cockpit and its sessions are using (#78): one process-table read per tick serves every
// session, and each session is measured as a *tree* (the `claude` process plus everything it spawned) so the
// CPU shown is the build the agent just started, not the idle parent.
public sealed class ResourceMonitor
{
    private readonly IProcessTableReader _reader;
    private readonly Func<int, double?> _pressureAvg10;
    private readonly Lock _sampleGate = new();
    private readonly Action<ClosedSessionProcessCheck>? _queueClosedSession;
    private readonly Dictionary<int, ResourceSample> _previous = [];
    private readonly Dictionary<string, SessionProcessIdentities> _sessionIdentities = new(StringComparer.Ordinal);
    private readonly SessionProcessMembership _membership = new();
    private DateTimeOffset _sampledAt = DateTimeOffset.MinValue;

    // AC-1233: allocation tests replace Linux procfs pressure reads to measure snapshot indexing deterministically.
    internal ResourceMonitor(IProcessTableReader reader, Func<int, double?> pressureAvg10,
        Action<ClosedSessionProcessCheck>? queueClosedSession = null)
    {
        _reader = reader;
        _pressureAvg10 = pressureAvg10;
        _queueClosedSession = queueClosedSession;
    }

    // Reads the machine once and reports what the cockpit itself and each of `measuredSessions`
    // (with their children) is using. The first call has nothing to compare against, so it reports memory and a
    // CPU of zero — a percentage only exists between two samples.
    public ResourceUsage Sample(IReadOnlyList<SessionProcessRef> measuredSessions)
    {
        var rows = _reader.Read();
        lock (_sampleGate)
        {
            return _Sample(rows, measuredSessions);
        }
    }

    private ResourceUsage _Sample(IReadOnlyList<ProcessRow> rows, IReadOnlyList<SessionProcessRef> measuredSessions)
    {
        var now = DateTimeOffset.UtcNow;
        var elapsed = _sampledAt == DateTimeOffset.MinValue ? TimeSpan.Zero : now - _sampledAt;
        var cores = Environment.ProcessorCount;
        var snapshot = ProcessTree.Snapshot(rows);

        var sessions = new List<SessionResourceUsage>(measuredSessions.Count);
        foreach (var (paneId, title, processId, rootIsShell) in measuredSessions)
        {
            if (TracksClosedSessions && !rootIsShell)
            {
                if (!_sessionIdentities.TryGetValue(paneId, out var identities) || identities.RootProcessId != processId)
                {
                    _sessionIdentities[paneId] = identities = new SessionProcessIdentities(processId);
                }

                identities.Observe(snapshot);
            }

            // AC-1096: membership rather than the ppid walk, so a process the session left behind keeps counting
            // after whatever launched it died and the walk can no longer reach it.
            var processes = _membership.Measure(rows, processId, rootIsShell);
            var measured = _Weigh(processId, processes.Usage, elapsed, cores);

            // AC-1060: read on the tick that already has the pid, since the meter that matters here is the one
            // `systemd-oomd` decides on and it lives per session cgroup. Null everywhere but Linux.
            sessions.Add(new SessionResourceUsage(
                paneId,
                title,
                measured.CpuPercent,
                measured.MemoryBytes,
                _pressureAvg10(processId),
                processes.Count,
                processes.AbandonedCount,
                processes.SpawnedCount,
                processes.OutstandingCount));
        }

        _sampledAt = now;

        if (_sessionIdentities.Count > 0)
        {
            foreach (var gone in _sessionIdentities.Keys.Where(paneId => !measuredSessions.Any(session => session.PaneId == paneId)).ToArray())
            {
                _sessionIdentities.Remove(gone);
            }
        }

        // Only when a session has actually gone: pruning allocates, and the ordinary tick measures the same
        // sessions as the one before it. The extra entry is the cockpit's own.
        if (_previous.Count > measuredSessions.Count + 1)
        {
            _Forget(measuredSessions.Select(session => session.ProcessId).ToHashSet());
        }

        // AC-1086: union of the cockpit's tree and every open session's membership, since the walk cannot reach a
        // process whose parent has gone. A union, not a sum: the tree still holds the session processes attached to
        // it. What a *closed* session left behind is in neither, and stays uncounted — AC-1260 owns that question.
        var held = snapshot.LiveReachableFrom([Environment.ProcessId]);
        _membership.UnionInto(held);
        var self = _Weigh(Environment.ProcessId, snapshot.SumOf(held), elapsed, cores);

        // The parts break that total into things the operator can name: the app itself, and the MCP tool servers
        // it started.
        return new ResourceUsage(
            self.CpuPercent,
            self.MemoryBytes,
            sessions,
            LocalModelServers.From(rows),
            CockpitBreakdown.From(rows, Environment.ProcessId, measuredSessions.Select(session => session.ProcessId).ToHashSet()));
    }

    internal bool TracksClosedSessions => _queueClosedSession is not null;

    internal IReadOnlyList<SessionProcessIdentity> CaptureClosingProcesses(string paneId, int rootProcessId)
    {
        var rows = _reader.ReadFresh();
        IReadOnlyDictionary<int, DateTimeOffset> members;
        lock (_sampleGate)
        {
            if (!_sessionIdentities.TryGetValue(paneId, out var identities) || identities.RootProcessId != rootProcessId || !identities.HasObservedRoot)
            {
                return [];
            }

            members = identities.Observe(ProcessTree.Snapshot(rows));
        }

        return rows.Where(row => members.ContainsKey(row.ProcessId))
            .Select(row => _Describe(row, members[row.ProcessId])).ToArray();
    }

    internal void ObserveClosedSession(string paneId, string? workspaceId, string title, SessionStatus status,
        IReadOnlyList<SessionProcessIdentity> candidates)
    {
        if (candidates.Count > 0)
        {
            _queueClosedSession?.Invoke(new ClosedSessionProcessCheck(paneId, workspaceId, title, status, () => _FindSurvivors(candidates)));
        }
    }

    private IReadOnlyList<SessionProcessIdentity> _FindSurvivors(IReadOnlyList<SessionProcessIdentity> candidates)
    {
        var byPid = candidates.ToDictionary(candidate => candidate.ProcessId);
        var survivors = new List<SessionProcessIdentity>();
        foreach (var row in _reader.ReadFresh())
        {
            if (byPid.TryGetValue(row.ProcessId, out var before) && _StartedAt(row) == before.StartedAt)
            {
                var after = _Describe(row, before.StartedAt);
                survivors.Add(after with { ExecutablePath = after.ExecutablePath ?? before.ExecutablePath });
            }
        }

        return survivors;
    }

    private static DateTimeOffset? _StartedAt(ProcessRow row)
    {
        if (row.StartedAt is { } observed)
        {
            return observed;
        }

        try
        {
            using var process = Process.GetProcessById(row.ProcessId);
            return process.StartTime.ToUniversalTime();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }

    private static SessionProcessIdentity _Describe(ProcessRow row, DateTimeOffset startedAt)
    {
        string? executablePath = Path.IsPathFullyQualified(row.Name) ? row.Name : null;
        if (executablePath is null)
        {
            try
            {
                using var process = Process.GetProcessById(row.ProcessId);
                DateTime processStart = process.StartTime.ToUniversalTime();
                // WMI truncates process creation to microseconds.
                if (startedAt.UtcTicks / 10 == processStart.Ticks / 10)
                {
                    executablePath = process.MainModule?.FileName;
                }
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
            {
                // The table may know the identity even when the OS denies access to its executable.
            }
        }

        return new SessionProcessIdentity(row.ProcessId, row.ParentProcessId, startedAt, executablePath);
    }

    // Close reports need verified identities, even on platforms whose resource table only carries PIDs.
    private sealed class SessionProcessIdentities(int rootProcessId)
    {
        private ProcessTableSnapshot? _lastSnapshot;
        private DateTimeOffset? _rootStartedAt;
        private Dictionary<int, DateTimeOffset> _alive = [];

        public int RootProcessId => rootProcessId;
        public bool HasObservedRoot => _rootStartedAt is not null;

        public IReadOnlyDictionary<int, DateTimeOffset> Observe(ProcessTableSnapshot snapshot)
        {
            if (ReferenceEquals(_lastSnapshot, snapshot))
            {
                return _alive;
            }

            _lastSnapshot = snapshot;
            var live = new Dictionary<int, DateTimeOffset>();
            if (snapshot.FindProcess(rootProcessId) is { } root && _StartedAt(root) is { } start)
            {
                _rootStartedAt ??= start;
                if (_rootStartedAt == start)
                {
                    live.Add(rootProcessId, start);
                }
            }

            foreach (var (pid, startedAt) in _alive)
            {
                if (pid != rootProcessId && snapshot.FindProcess(pid) is { } row && _StartedAt(row) == startedAt)
                {
                    live.Add(pid, startedAt);
                }
            }

            foreach (int pid in snapshot.LiveReachableFrom(live.Keys))
            {
                if (pid != rootProcessId && !live.ContainsKey(pid)
                    && snapshot.FindProcess(pid) is { } row && _StartedAt(row) is { } startedAt)
                {
                    live.Add(pid, startedAt);
                }
            }

            _alive = live;
            return live;
        }
    }

    private (double CpuPercent, long MemoryBytes) _Weigh(int processId, ResourceSample current, TimeSpan elapsed, int cores)
    {
        var cpu = _previous.TryGetValue(processId, out var previous)
            ? CpuPercent.Between(previous, current, elapsed, cores)
            : 0;

        _previous[processId] = current;
        return (cpu, current.WorkingSetBytes);
    }

    // A session that closed must not keep its remembered members and its last sample here for the life of the app.
    private void _Forget(IReadOnlyCollection<int> measuredSessions)
    {
        _membership.Retain(measuredSessions);

        foreach (var gone in _previous.Keys
            .Where(processId => processId != Environment.ProcessId && !measuredSessions.Contains(processId))
            .ToArray())
        {
            _previous.Remove(gone);
        }
    }
}

// What the cockpit is using now, its per-session breakdown, and the local model servers beside it (#78). Servers
// are kept apart from the total since they aren't the cockpit's children and outlive its sessions, but are still
// reported since they're the heaviest thing on the machine.
public sealed record ResourceUsage(
    double CpuPercent,
    long MemoryBytes,
    IReadOnlyList<SessionResourceUsage> Sessions,
    IReadOnlyList<ModelServerUsage> ModelServers,
    CockpitParts Parts)
{
    public static readonly ResourceUsage None = new(0, 0, [], [], CockpitParts.None);
}

// One session's share, measured across everything it has spawned. `PressureAvg10` is its cgroup's memory stall share
// over ten seconds (AC-1060), null off Linux. `AbandonedProcessCount` no longer hang off it by parent link (AC-1096);
// `SpawnedProcessCount` drops its own root (AC-1310); `OutstandingProcessCount` run under a shell it started (AC-1331).
public sealed record SessionResourceUsage(
    string PaneId,
    string Title,
    double CpuPercent,
    long MemoryBytes,
    double? PressureAvg10 = null,
    int ProcessCount = 0,
    int AbandonedProcessCount = 0,
    int SpawnedProcessCount = 0,
    int OutstandingProcessCount = 0);
