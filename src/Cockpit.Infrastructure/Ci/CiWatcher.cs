using System.Diagnostics;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Agents;
using Cockpit.Core.Abstractions.Notifications;
using Cockpit.Core.Ci;
using Cockpit.Core.Notifications;
using Cockpit.Infrastructure.Agents;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cockpit.Infrastructure.Ci;

// A checkout to look at: which session is on it, and where. Two sessions on one directory are one thing to check —
// the checks belong to the branch, not to whoever is looking at it.
public sealed record WatchedCheckout(string PaneId, string Title, string Directory, string? WorkspaceId = null);

// AC-634: asks gh every few minutes whether the branch a session is on has gone red, and says so when it has. No
// model in the loop — gh answers and `RedChecks` decides — so a tick that finds nothing costs a process and nothing
// else. Nothing is started in response: what to do about a red check is the operator's call, or the assistant's.
public sealed class CiWatcher : ISingletonService, IDisposable
{
    // Long enough that a run gets time to finish and short enough that you hear about it while you are still on the
    // branch that broke. A CI run measured in minutes is not worth asking about every thirty seconds.
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    // Who the message is from. Not a pane and never will be — the cockpit itself noticed this, not a neighbour.
    private const string SenderPaneId = "cockpit-ci-watch";
    private const int MaxMessageLength = 2_000;
    private const string TruncationMarker = " … (more CI details omitted)";

    private readonly IAttentionNotifier _notifier;
    private readonly IAgentMessageInbox _inbox;
    private readonly INotificationSettingsStore _settingsStore;
    private readonly ILogger<CiWatcher> _logger;
    private readonly TimeProvider _time;

    // The red checks already reported, per checkout, so a branch that stays red stays quiet.
    private readonly Dictionary<string, Dictionary<string, IReadOnlySet<string>>> _reported = new(StringComparer.OrdinalIgnoreCase);

    // The checkouts already reported ready (AC-645), so a pull request that sits green all afternoon is said once.
    private readonly HashSet<string> _reportedReady = new(StringComparer.OrdinalIgnoreCase);

    private ITimer? _timer;

    // AC-1380: an int, not a bool — the tick now runs on the threadpool, where two overlapping ticks could
    // otherwise both read this false before either sets it, the same claim race `UiThreadCallClaim` guards against.
    private int _looking;
    private bool _disposed;

    public CiWatcher(
        IAttentionNotifier notifier,
        IAgentMessageInbox inbox,
        INotificationSettingsStore settingsStore,
        ILogger<CiWatcher>? logger = null)
        : this(notifier, inbox, settingsStore, logger, TimeProvider.System)
    {
    }

    // Test seam: a controllable clock, so the tick is provable without waiting five minutes for it.
    internal CiWatcher(
        IAttentionNotifier notifier,
        IAgentMessageInbox inbox,
        INotificationSettingsStore settingsStore,
        ILogger<CiWatcher>? logger,
        TimeProvider time)
    {
        _notifier = notifier;
        _inbox = inbox;
        _settingsStore = settingsStore;
        _logger = logger ?? NullLogger<CiWatcher>.Instance;
        _time = time;
    }

    // The checkouts to watch, asked fresh every tick: the live sessions and the directories they are working in. Set
    // by the cockpit, which owns the session list; nothing is watched until it is.
    public Func<IReadOnlyList<WatchedCheckout>>? Watching { get; set; }

    // Runs `gh pr checks` in a directory and hands back what it printed. Replaced by the tests, which have no
    // repository, no network and no wish for either.
    public Func<string, CancellationToken, Task<string>> Probe { get; set; } = _AskGhAsync;

    // The checked-out commit identifies a new push when the same job name fails again.
    public Func<string, CancellationToken, Task<string>> HeadProbe { get; set; } = _AskHeadAsync;

    // AC-645: `gh pr view` for the merge itself. A second call because `gh pr checks --json` has no `reviewDecision`
    // or `mergeable` to fold into — it only knows check fields — and only ever run once the checks are already green.
    public Func<string, CancellationToken, Task<string>> MergeProbe { get; set; } = _AskGhMergeStateAsync;

    // Starts watching the clock. Idempotent.
    public void Start()
    {
        if (_timer is not null || _disposed)
        {
            return;
        }

        _timer = _time.CreateTimer(_ => _OnTick(), null, Interval, Interval);

        _ = RunOnceAsync();
    }

    // One look at every watched checkout. Public because the tests drive it directly rather than waiting five
    // minutes for a timer — the same seam `ScheduledResumeCoordinator.RunDueAsync` opens.
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        // A look that outlasts the interval must not have a second one started on top of it: two answers racing to
        // update what has been reported is how a failure is announced twice, or not at all.
        if (Watching is null || Interlocked.CompareExchange(ref _looking, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var settings = await _settingsStore.LoadAsync(cancellationToken).ConfigureAwait(false);
            if (!settings.NotifyOnCiFailure)
            {
                // Checked before anything is run, not before anything is delivered: the cost of this feature is the
                // processes it starts, and an operator who turned it off should not be paying it.
                return;
            }

            var checkoutGroups = Watching()
                .Where(checkout => !string.IsNullOrWhiteSpace(checkout.Directory))
                .GroupBy(checkout => checkout.Directory, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var checkouts = checkoutGroups.Select(group => group.First()).ToList();

            _Forget(checkouts);

            foreach (var group in checkoutGroups)
            {
                var recipients = group.ToList();
                await _LookAsync(recipients[0], recipients, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _looking, 0);
        }
    }

    private async Task _LookAsync(WatchedCheckout checkout, IReadOnlyList<WatchedCheckout> recipients, CancellationToken cancellationToken)
    {
        string output;
        try
        {
            output = await Probe(checkout.Directory, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // No gh, no login, no pull request, no network. None of that is news every five minutes, and nothing has
            // been remembered that did not happen — the next look tries again.
            _logger.LogDebug(exception, "Asking gh about {Directory} failed; the next look will try again.", checkout.Directory);
            return;
        }

        string head;
        try
        {
            head = await HeadProbe(checkout.Directory, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "Asking git for the head of {Directory} failed; keeping the existing CI deduplication.", checkout.Directory);
            head = string.Empty;
        }

        var checks = RedChecks.Parse(output);
        var reports = _reported.GetValueOrDefault(checkout.Directory) ?? new(StringComparer.Ordinal);
        var alreadyReported = reports.GetValueOrDefault(head, new HashSet<string>(StringComparer.Ordinal));
        var newlyRed = RedChecks.NewlyRed(checks, alreadyReported);

        reports.Clear();
        reports[head] = RedChecks.RedNames(checks);
        _reported[checkout.Directory] = reports;

        if (!RedChecks.AllGreen(checks))
        {
            // Back out of ready here rather than below, so a pull request that was reported ready, took a push and
            // went red is news again when it comes back green — the red branch returns before ever getting there.
            _reportedReady.Remove(checkout.Directory);
        }

        if (newlyRed.Count > 0)
        {
            await _ReportAsync(checkout, recipients, newlyRed, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _LookAtReadinessAsync(checkout, recipients, checks, cancellationToken).ConfigureAwait(false);
    }

    // AC-645: the mirror of a red check — nothing failing, nothing pending, nothing blocking the merge, and nobody
    // pressing the button. Said once per crossing into ready, the same way red is said once per crossing into red.
    private async Task _LookAtReadinessAsync(WatchedCheckout checkout, IReadOnlyList<WatchedCheckout> recipients, IReadOnlyList<CiCheck> checks, CancellationToken cancellationToken)
    {
        if (!RedChecks.AllGreen(checks))
        {
            return;
        }

        if (_reportedReady.Contains(checkout.Directory))
        {
            // Already said. Returning here is also what keeps a pull request left sitting ready at one gh process
            // per tick rather than two — green but not yet mergeable is the one case that pays for the second.
            return;
        }

        string output;
        try
        {
            output = await MergeProbe(checkout.Directory, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "Asking gh about the merge state of {Directory} failed; the next look will try again.", checkout.Directory);
            return;
        }

        if (!RedChecks.ParseMergeState(output).IsReadyToMerge)
        {
            return;
        }

        _reportedReady.Add(checkout.Directory);
        await _ReportReadyAsync(checkout, recipients, cancellationToken).ConfigureAwait(false);
    }

    private async Task _ReportReadyAsync(WatchedCheckout checkout, IReadOnlyList<WatchedCheckout> recipients, CancellationToken cancellationToken)
    {
        _logger.LogInformation("CI went green and the pull request is mergeable on {Title} ({Directory}).", checkout.Title, checkout.Directory);

        await _notifier.NotifyAttentionAsync(
            new AttentionNotification(checkout.Title, "CI is green and the pull request is ready to merge"),
            cancellationToken).ConfigureAwait(false);

        _Deliver(recipients, subject => $"CI is green on '{subject.Title}' ({subject.Directory}) and the pull request is mergeable with nothing "
            + "blocking review. It is still unmerged. Nothing has been started about it.");
    }

    private async Task _ReportAsync(WatchedCheckout checkout, IReadOnlyList<WatchedCheckout> recipients, IReadOnlyList<CiCheck> red, CancellationToken cancellationToken)
    {
        var named = string.Join(", ", red.Select(check => check.Name));
        _logger.LogInformation("CI went red on {Title} ({Directory}): {Checks}.", checkout.Title, checkout.Directory, named);

        // The operator first, over the line they already tuned: an OS toast at the desk, Discord when away.
        await _notifier.NotifyAttentionAsync(
            new AttentionNotification(checkout.Title, $"CI failed: {named}"),
            cancellationToken).ConfigureAwait(false);

        _Deliver(recipients, subject => $"CI failed on '{subject.Title}' ({subject.Directory}): {named}. "
            + $"{string.Join(" ", red.Select(check => check.Link).Where(link => link.Length > 0))} "
            + "Nothing has been started about it.");
    }

    private void _Deliver(IReadOnlyList<WatchedCheckout> recipients, Func<WatchedCheckout, string> message)
    {
        foreach (var workspace in recipients.GroupBy(checkout => checkout.WorkspaceId))
        {
            var body = _Bound(message(workspace.First()));
            AgentMessageInbox.DeliverHostReport(_inbox, SenderPaneId, "ci", body, workspace.Key);
            if (workspace.Key is null || _inbox is AgentMessageInbox store && store.UsesAssistant(workspace.Key))
            {
                foreach (var paneId in workspace.Select(checkout => checkout.PaneId).Distinct(StringComparer.Ordinal))
                {
                    _inbox.Deliver(SenderPaneId, paneId, "ci", body, workspaceId: workspace.Key);
                }
            }
        }
    }

    private static string _Bound(string message) =>
        message.Length <= MaxMessageLength ? message : message[..(MaxMessageLength - TruncationMarker.Length)] + TruncationMarker;

    // Drops what was remembered about checkouts nobody is on any more, so a long run does not accumulate the branches
    // of every session ever closed.
    private void _Forget(IReadOnlyList<WatchedCheckout> checkouts)
    {
        var live = checkouts.Select(checkout => checkout.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _reported.Keys.Where(directory => !live.Contains(directory)).ToList())
        {
            _reported.Remove(gone);
        }

        _reportedReady.RemoveWhere(directory => !live.Contains(directory));
    }

    private async void _OnTick()
    {
        try
        {
            await RunOnceAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // A watcher must never be the reason the cockpit falls over, but it must leave a trace — a failure that
            // stops the loop silently is a watcher that reports green forever.
            _logger.LogError(exception, "A CI check failed; the next one will try again.");
        }
    }

    // `gh pr checks` for the pull request of whatever branch this directory is on. The exit code is ignored on
    // purpose: gh exits 8 while checks are pending and 1 when one failed, and writes the JSON either way.
    private static Task<string> _AskGhAsync(string workingDirectory, CancellationToken cancellationToken) =>
        _RunProcessAsync("gh", workingDirectory, ["pr", "checks", "--json", "bucket,name,workflow,link"], cancellationToken);

    // AC-645: the two fields that say whether anything is still blocking the merge. A merged or closed pull request
    // makes this fail or answer nothing, which reads as not ready — so a branch already merged is never reported.
    private static Task<string> _AskGhMergeStateAsync(string workingDirectory, CancellationToken cancellationToken) =>
        _RunProcessAsync("gh", workingDirectory, ["pr", "view", "--json", "reviewDecision,mergeable"], cancellationToken);

    private static async Task<string> _AskHeadAsync(string workingDirectory, CancellationToken cancellationToken) =>
        (await _RunProcessAsync("git", workingDirectory, ["rev-parse", "HEAD"], cancellationToken).ConfigureAwait(false)).Trim();

    private static async Task<string> _RunProcessAsync(string executable, string workingDirectory, string[] arguments, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(workingDirectory))
        {
            return string.Empty;
        }

        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Exception)
        {
            // gh is not installed or not on PATH. Nothing to watch with, and nothing worth saying about it.
            return string.Empty;
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));

        try
        {
            // Both streams drained concurrently: a gh that fills the stderr pipe while nothing reads it never exits.
            var readOutput = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var readError = process.StandardError.ReadToEndAsync(deadline.Token);
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
            _ = await readError.ConfigureAwait(false);
            return await readOutput.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception)
            {
                // Already gone between the check and the kill.
            }

            return string.Empty;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Watching = null;
        _timer?.Dispose();
        _timer = null;
    }
}
