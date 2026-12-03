using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Cockpit.Core.Abstractions.Voice;
using Cockpit.Core.Abstractions.Audio;
using Cockpit.Core.Assistant;
using Cockpit.Core.Diagnostics;
using Cockpit.Core.Mcp;
using Cockpit.Core.Sessions;
using Cockpit.Core.Usage;
using Cockpit.Core.UsagePill;
using Cockpit.Core.Voice;
using Cockpit.Plugins.Abstractions;
using Cockpit.App.Services;
using Cockpit.Plugins.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Shared;

namespace Cockpit.App.ViewModels;

// The surface every cockpit session panel shares regardless of mode (SDK chat or TTY terminal): the sidebar/overview
// title, selection, coarse status, and profile label, plus disposal.
public abstract partial class SessionPanelViewModel : ViewModelBase, IAsyncDisposable, ISimpleComposerTarget
{
    public ObservableCollection<ChildAgentViewModel> ChildAgents { get; } = [];
    protected virtual bool CanReceiveOperatorInput => !IsReadingChild;
    // Running token/cost total for the session (#8), folded from each completed turn's result usage.
    private protected readonly SessionUsageMeter _usage = new();
    // Taken at the launch rather than at construction: an isolated session is built, then waits on a `git worktree add`
    // before it starts, and counting that setup as working time would inflate the very baseline the token-reduction
    // work measures against (AC-251).
    private protected DateTimeOffset _startedAt = DateTimeOffset.Now;
    private readonly ISessionRunActivities? _heavyRuns;
    private IReadOnlyList<SessionRunActivity> _activeRuns = [];
    // The most recent write to the usage trail, awaited on teardown (AC-251). The write is not awaited per turn —
    // a turn settling must not wait on a file — but a session that closes right after its last turn would otherwise
    // race the process out and lose that turn from the record, which is the one case this ticket is named for.
    private Task? _pendingUsageWrite;
    // Where the running totals are kept so they outlive the session (AC-251). Null in the design-time graph and in
    // tests that build a session without one, which simply keeps the meter in memory as it always was.
    private readonly IUsageHistory? _usageHistory;
    // Deliberately not the provider's conversation id (the thing you resume by): panes come and go with the window, and
    // two panes can even resume the same conversation (AC-410).
    public string PaneId { get; private set; } = Guid.NewGuid().ToString("n");

    // Whether AdoptPaneId has already run — guards the one-time-before-attach contract; a second call is a
    // programming error (a pane being restored twice), not something to silently allow.
    private bool _paneIdAdopted;

    // Overrides `PaneId` with the id a saved pane was persisted under (AC-410), so a restored session keeps its earlier
    // identity instead of minting a new one.
    internal void AdoptPaneId(string paneId)
    {
        if (_paneIdAdopted)
        {
            throw new InvalidOperationException($"PaneId was already adopted once (as '{PaneId}'); a pane's identity cannot be reassigned a second time.");
        }

        if (string.IsNullOrWhiteSpace(paneId))
        {
            throw new ArgumentException("A restored pane's id cannot be null or blank.", nameof(paneId));
        }

        PaneId = paneId;
        _paneIdAdopted = true;
        _RefreshHeavyRuns();
    }

    // Whether messages other agents address to this pane reach it on their own, carried by its next outgoing turn
    // (AC-394), or whether it only ever sees them by calling `read_inbox` itself.
    public virtual bool DeliversInboxAtTurnStart => false;

    // Ask separately because a session whose driver never started can still hold a runtime (AC-395, AC-234).
    public virtual bool CanTakeAPrompt => false;

    // Display title for this session's sidebar/grid panel, e.g. "Session 1". Set by `CockpitViewModel`.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarCardTooltip), nameof(CloseConfirmationText))]
    private string _title = "Session";

    // Whether `Title` is still one the cockpit composed itself (AC-310, AC-324).
    public bool HasGeneratedName { get; set; } = true;

    // A short free-text line the agent or a plugin sets to say what this session is doing right now — a ticket it
    // picked up ("AC-13"), a phase, whatever (#AC-13).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarCardTooltip))]
    private string _statusline = string.Empty;

    // AC-1063: the sidebar card clips both the title (no ellipsis, hard-clipped by the panel edge) and the
    // statusline (ellipsis, but ~20-25 chars at the default width) — this is the only place either reads in full.
    // Null, not "", when there is nothing beyond the title: an empty ToolTip.Tip still renders an empty frame.
    public string? SidebarCardTooltip => string.IsNullOrEmpty(Statusline)
        ? (string.IsNullOrEmpty(Title) ? null : Title)
        : Title + Environment.NewLine + Statusline;

    // The session's own connection/activity line (e.g. "Connected (12 tools, …)", "Running", "TTY mode") — the
    // header's activity text when no `Statusline` is set. On the shared base so the one SessionHeaderBar
    // reads it for every session kind.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowMcpStatusButton))]
    private string _status = "Not started.";

    // The MCP servers this session has: seeded with the merged session/profile selection at launch (#44/AC-130),
    // then replaced by what its route reports it mounted (AC-927). `null` is unknown, not empty (AC-537). The one
    // source both the header's count and its hover read, so the two cannot disagree (AC-563 criterion 5).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectedStatusLine))]
    [NotifyPropertyChangedFor(nameof(McpServersTooltip))]
    [NotifyPropertyChangedFor(nameof(HasMcpServers), nameof(ShowMcpStatusButton))]
    private IReadOnlySet<string>? _mcpServerSelection;

    // Servers in the selection above that never got tools this session — unreachable, crashed at start, or
    // still waiting on an OAuth sign-in (AC-997). Reported alongside McpServerSelection so a server that fell
    // over stays in the selection instead of reading as one nobody ever checked.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConnectedStatusLine))]
    [NotifyPropertyChangedFor(nameof(McpServersTooltip))]
    [NotifyPropertyChangedFor(nameof(ShowMcpStatusButton))]
    private IReadOnlyList<McpServerConnectionIssue> _mcpServerConnectionIssues = [];

    partial void OnMcpServerSelectionChanged(IReadOnlySet<string>? oldValue, IReadOnlySet<string>? newValue)
    {
        if (Status == _ConnectedStatusLineFor(oldValue, McpServerConnectionIssues))
        {
            Status = ConnectedStatusLine;
        }
    }

    partial void OnMcpServerConnectionIssuesChanged(IReadOnlyList<McpServerConnectionIssue>? oldValue, IReadOnlyList<McpServerConnectionIssue> newValue)
    {
        if (Status == _ConnectedStatusLineFor(McpServerSelection, oldValue))
        {
            Status = ConnectedStatusLine;
        }
    }

    public bool HasMcpServers => McpServerSelection is { Count: > 0 };
    public bool ShowMcpStatusButton => HasMcpServers && Status == ConnectedStatusLine;

    // An unknown selection is left unsaid rather than reported as zero — the count is the one figure here that
    // describes the session's own setup, and a wrong one is worse than none (AC-537, AC-997).
    public string ConnectedStatusLine => _ConnectedStatusLineFor(McpServerSelection, McpServerConnectionIssues);

    private static string _ConnectedStatusLineFor(IReadOnlySet<string>? servers, IReadOnlyList<McpServerConnectionIssue>? issues)
    {
        var suffix = issues is { Count: > 0 } ? $", {issues.Count} could not connect" : string.Empty;
        return servers is { Count: > 0 }
            ? $"Connected ({servers.Count} MCP server{(servers.Count == 1 ? string.Empty : "s")}{suffix})."
            : "Connected.";
    }

    // It hangs on the column rather than on the text inside it, so an agent's `set_status` line cannot carry the list
    // off with the words it replaces — the list would otherwise be unreachable exactly while a session is working
    // (AC-563, AC-550, AC-544).
    public string McpServersTooltip => McpServerSelection switch
    {
        null => "MCP servers\nNot known for this session — neither it nor its profile named a selection.",
        { Count: 0 } => "MCP servers\nNone — this session was started with the selection empty.",
        var servers => "MCP servers\n" + string.Join('\n', servers.OrderBy(name => name, StringComparer.OrdinalIgnoreCase)) + McpConnectionIssuesLine + McpToolReachLine,
    };

    // AC-997: what fell over, spelled out — appended after the server list so a dropped server still reads as
    // selected, with the reason right next to it instead of only in cockpit.log.
    private string McpConnectionIssuesLine => McpServerConnectionIssues is { Count: > 0 } issues
        ? "\n\n" + string.Join('\n', issues.OrderBy(issue => issue.Name, StringComparer.OrdinalIgnoreCase).Select(issue => $"{issue.Name} — could not connect: {issue.Reason}"))
        : string.Empty;

    // How this session's tools reach the model (AC-963): preloaded into every request, or kept out of the prompt
    // and found with `search_tools`. The line above stays about servers — that is the unit the operator set up —
    // while this says what became of the tools those servers brought, which is otherwise invisible.
    private string McpToolReachLine => McpToolReach is { Length: > 0 } reach ? "\n\n" + reach : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(McpServersTooltip))]
    private string? _mcpToolReach;

    private static string _Tools(int count) => count == 1 ? "tool" : "tools";

    // The tool-search proxies, named as literals to keep the App off Infrastructure's internals — kept in sync with
    // CockpitToolSearch.SearchToolName / CallToolName. Their presence in the init event is what says a session went
    // into search mode, since only a driver that did offers them.
    private const string SearchToolName = "search_tools";
    private const string CallToolName = "call_tool";

    // What the hover says when a session reports no tools at all (AC-964): its servers may well have connected,
    // and none of their tools can be reached from here — which is what a provider with no tool loop looks like.
    // Deliberately about reach rather than cause: a loop that connected and found nothing looks the same here.
    public const string NoToolReach = "None of these servers' tools can be called from this session.";

    // The tool-reach line for what a driver reported it can reach. Only ever shown beside a non-empty server list
    // (see McpServersTooltip), so it never reads as a claim about a session that mounted nothing.
    public static string? McpToolReachFor(IReadOnlyList<string> toolNames)
    {
        var searchable = toolNames.Contains(SearchToolName) && toolNames.Contains(CallToolName);
        var count = searchable ? toolNames.Count - 2 : toolNames.Count;
        return count switch
        {
            <= 0 => NoToolReach,
            _ when searchable => $"{count} {_Tools(count)} — searchable with `{SearchToolName}`, not preloaded.",
            _ => $"{count} {_Tools(count)} — preloaded into every request.",
        };
    }

    // Mirrors `Cockpit.Core.Debugging.DebugSettings.ShowDebugControls` (#73): whether this
    // session's header shows the controls that exist to investigate the cockpit (the TTY's Redraw) rather than
    // to do the work. Seeded by `CockpitViewModel` and kept live from Options.
    [ObservableProperty]
    private bool _showDebugControls;

    // The consent request waiting on this session, if any (#AC-47) — set by `CockpitViewModel` when the
    // broker opens a prompt for this pane, cleared when it resolves. Drives the inline consent banner in the pane
    // chrome (null hides it). On the shared base so both session kinds (SDK chat, TTY) show it the same way.
    [ObservableProperty]
    private ConsentPromptViewModel? _pendingConsent;

    public bool HasInlineConsent => PendingConsent?.IsInline == true;

    // The process this session runs in, once it has one (#78) — what the resource meter weighs, together with
    // everything that process spawns. Null for a session that is an HTTP call rather than a process (Ollama,
    // LM Studio), and null before launch.
    [ObservableProperty]
    private int? _processId;

    // True while the sidebar row is showing its inline rename text box (context-menu → Rename).
    [ObservableProperty]
    private bool _isRenaming;

    // The in-progress title while renaming; committed to `Title` or discarded.
    [ObservableProperty]
    private string _editTitle = string.Empty;

    // The choices this session was created with (profile/kind/mode/model/effort), captured by
    // `CockpitViewModel` so the context-menu Duplicate can start another just like it.
    public NewSessionResult? LaunchResult { get; set; }

    // Whether this pane offers "Clear context" (AC-564). False here, and true for the SDK panel that overrides
    // it: a TTY session is a real TUI where the operator simply types `/clear`, so offering a second, less
    // capable way to do it there would be the confusing one.
    public virtual bool SupportsClearContext => false;

    // Set by `CockpitViewModel`; gates whether closing this session also removes that record, so a plain terminal's
    // close never writes a no-op workspace change (AC-410).
    internal bool HasPersistedPane { get; set; }

    // The restore plan this pane was brought back with (AC-410), or null for a session that was never restored — which
    // is what keeps the banner below off every ordinary, freshly started session.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRestoreOffer))]
    [NotifyPropertyChangedFor(nameof(CanResumeConversation))]
    [NotifyPropertyChangedFor(nameof(RestoreOfferText))]
    [NotifyPropertyChangedFor(nameof(RestoreDegradedReason))]
    private SessionRestorePlan? _restoreOffer;

    // Whether the restore-offer banner shows at all.
    public bool HasRestoreOffer => RestoreOffer is not null;

    // Whether "Resume conversation" should be offered — only when the plan is confident the earlier conversation is still there.
    public bool CanResumeConversation => RestoreOffer?.Availability == SessionRestoreAvailability.Known;

    // The banner's headline: what was open and where, before anything has been started again.
    public string RestoreOfferText
    {
        get
        {
            if (RestoreOffer is not { } offer)
            {
                return string.Empty;
            }

            var where = string.IsNullOrWhiteSpace(offer.Pane.WorkingDirectory)
                ? string.Empty
                : $" in {offer.Pane.WorkingDirectory}";

            return $"This session was open when the cockpit closed{where}. Nothing has started yet.";
        }
    }

    // Why the earlier conversation cannot be resumed, for the banner's second line; empty when it can (`CanResumeConversation`).
    public string RestoreDegradedReason =>
        RestoreOffer is { Availability: not SessionRestoreAvailability.Known } offer ? offer.Explanation : string.Empty;

    // Raised when the operator resolves a restore offer by picking a start (AC-410) — `CockpitViewModel` starts the
    // session accordingly and clears `RestoreOffer` once it lands.
    public event EventHandler<SessionRestoreChoice>? RestoreDecided;

    // "Resume conversation" — picks the earlier conversation back up.
    [RelayCommand]
    private void ResumeConversation()
    {
        if (RestoreOffer is not null)
        {
            RestoreDecided?.Invoke(this, SessionRestoreChoice.Resume);
        }
    }

    // "Start fresh" — starts a new conversation in this pane instead.
    [RelayCommand]
    private void StartFresh()
    {
        if (RestoreOffer is not null)
        {
            RestoreDecided?.Invoke(this, SessionRestoreChoice.StartFresh);
        }
    }

    // "Close" on the restore-offer banner: the pane was never started, so there is no busy turn to interrupt and no
    // confirmation to ask for — the same reasoning a TTY's own "exit" close already relies on.
    [RelayCommand]
    private void CloseRestoredPane() => RaiseCloseRequested();

    // Takes a name a plugin proposed — the ticket it just linked to this session (#AC-310) — unless the session already
    // carries a name somebody chose, in which case it keeps that one and this reports false.
    public bool SuggestName(string name)
    {
        if (!HasGeneratedName || string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        Title = name.Trim();
        // AC-514: a suggested name only ever lived on this view model — the pane record a restart reads back still
        // carried whatever title the session was created with (AC-324).
        RaiseNameChanged();
        return true;
    }

    // Starts an inline rename, seeding the editable title from the current one.
    public void BeginRename()
    {
        EditTitle = Title;
        IsRenaming = true;
    }

    // Commits the inline rename (keeping the current title if the edit is blank).
    public void CommitRename()
    {
        var trimmed = EditTitle?.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            SetNameDirectly(trimmed);
        }

        IsRenaming = false;
    }

    // Sets the title outright — an operator's own word, the same as an inline rename, whether it arrived through one
    // (`CommitRename`) or through `SetSessionName`/`SetActiveSessionStatusAsync` (#AC-13/#AC-312) (AC-514).
    internal void SetNameDirectly(string name)
    {
        Title = name.Trim();
        HasGeneratedName = false;
        // AC-514: without this, the pane record a restart reads back kept whatever title the session was created
        // with — none of Title/HasGeneratedName changing after that ever reached the persisted pane on their own.
        RaiseNameChanged();
    }

    // Cancels the inline rename, discarding the edit.
    public void CancelRename() => IsRenaming = false;

    // True while this is `CockpitViewModel.SelectedSession` — drives the sidebar's active-item highlight. Set by `CockpitViewModel`.
    [ObservableProperty]
    private bool _isSelected;

    // AC-1302: the same for the Simple stand's rail, which keeps a selection of its own (AC-1301). A second flag
    // rather than a shared one: the two stands may point at different sessions, and one flag would make the rail
    // mark whatever the panels grid has open. Set by `CockpitViewModel`, like `IsSelected`.
    [ObservableProperty]
    private bool _isSelectedInSimpleStand;

    // AC-1529: on screen in the Simple stand — its own header, the reading column and `ReadingLevel.Simple` follow
    // from this, while the session's own reading level stays what Panels shows. Set by `CockpitViewModel`.
    [ObservableProperty]
    private bool _isShownInSimpleStand;

    partial void OnIsShownInSimpleStandChanged(bool value) => OnShownInSimpleStandChanged();

    protected virtual void OnShownInSimpleStandChanged()
    {
    }

    // AC-1528: Home's "Waiting for you" says when a conversation was started.
    public DateTimeOffset StartedAt => _startedAt;

    // AC-1529: the Simple header's stand, in plain words rather than `SessionStatusLabel`'s.
    public string SimpleStatusLabel => SessionStatus switch
    {
        SessionStatus.Busy or SessionStatus.WorkingBackground =>
            string.IsNullOrEmpty(SimpleActivityLabel) ? "Busy" : $"Busy · {SimpleActivityLabel}",
        SessionStatus.NeedsAttention => "Waiting for you",
        SessionStatus.Done => "Done",
        SessionStatus.Failed => "Stopped with an error",
        _ => "Idle",
    };

    protected virtual string SimpleActivityLabel => string.Empty;

    // AC-1529: Stop in the Simple header. Only an SDK turn is the host's to break off (AC-294), so the base has none.
    public virtual bool ShowsSimpleStop => false;

    public virtual System.Windows.Input.ICommand? SimpleStopCommand => null;

    // AC-1533: ⋯ → Details reads these. A TTY session's are its launch values; the SDK session's are the live ones.
    public virtual string? DetailsPermissionMode => LaunchResult?.Mode.Value;

    public virtual string? DetailsModel => LaunchResult?.Model.Label;

    public virtual double? DetailsCostUsd => HasUsage ? _usage.TotalCostUsd : null;

    // AC-1530/AC-1533: how a step's folder, a made file or Open folder reaches the system; a test hands in its own.
    internal Func<string, bool> OpenPath { get; set; } = ExternalLink.TryOpenWithSystemApp;

    // Whether this panel's view is shown in the session grid: always in multi-session (grid) mode, and only when
    // selected in single-pane mode (#24 / Zoom).
    [ObservableProperty]
    private bool _isPaneVisible = true;

    // Whether the workspace tab now showing owns this pane — true even while zoom hides it, which is what
    // `IsPaneVisible` cannot say (zoom collapses this desk's own panes too). The grid sizes itself from this, or
    // a two-pane tab lays out as a 2×2 because a third session runs elsewhere (AC-696). Set alongside the other.
    [ObservableProperty]
    private bool _isOnActiveDesk = true;

    // This pane's position in the sidebar's own order (AC-444), stamped by `CockpitViewModel._SyncVisibleSessionsCore`
    // whenever that order is reconciled.
    [ObservableProperty]
    private int _sidebarIndex;

    // Coarse provider status. A queued or running `start_run` is derived over Idle/Done without destroying this value,
    // so the provider's own status is still there when the verdict removes the run.
    private SessionStatus _sessionStatus = SessionStatus.Idle;

    public SessionStatus SessionStatus
    {
        get => SessionWorkStatus.Derive(_sessionStatus, _activeRuns);
        set
        {
            var previous = SessionStatus;
            if (!SetProperty(ref _sessionStatus, value) || previous == SessionStatus)
            {
                return;
            }

            OnSessionStatusChanged(SessionStatus);
        }
    }

    // When this session last did anything — every status change stamps it. The cockpit's idle sweep measures
    // against this to let a finished session fall back to `SessionStatus.Idle` once it has been
    // quiet long enough.
    public DateTimeOffset LastActivityUtc { get; private set; } = DateTimeOffset.UtcNow;

    // AC-1273: when this session's last background shell left the provider's task list, or null while one is still
    // running or the session has already moved on since. Kept on the session rather than in a dictionary beside the
    // sweep so it dies with the session instead of needing pruning at every place a pane goes away.
    public DateTimeOffset? BackgroundShellsEndedUtc { get; set; }

    // Label of the profile the running session was started under, once known.
    [ObservableProperty]
    private string? _activeProfileLabel;

    // When true, transcript rows show their arrival timestamp (T7). Set by `CockpitViewModel`
    // from the saved transcript-display setting and updated live when it is toggled in Options. Lives on
    // the shared base so both session kinds carry it uniformly, though only the SDK chat renders it.
    [ObservableProperty]
    private bool _showTimestamps;

    // When true, sending "exit" closes this session once its turn completes (T10). Set by
    // `CockpitViewModel` from the saved session-behaviour setting and updated live on toggle.
    [ObservableProperty]
    private bool _autoCloseOnExit;

    // Raised when the session asks to be closed by itself (T10: after an "exit" turn completes), so
    // `CockpitViewModel` can run its normal close/teardown flow. The panel never closes
    // itself — the cockpit owns the session collection.
    public event EventHandler? CloseRequested;

    // Signals `CockpitViewModel` to close this session through its own flow.
    protected void RaiseCloseRequested() => CloseRequested?.Invoke(this, EventArgs.Empty);

    // Raised whenever `Title` changes after the session already exists — a suggested name (`SuggestName`) or an inline
    // rename (`CommitRename`) — so `CockpitViewModel` can persist it to the pane's saved record (AC-514).
    public event EventHandler? NameChanged;

    private void RaiseNameChanged() => NameChanged?.Invoke(this, EventArgs.Empty);

    // Raises `CloseRequested` as the pane's own close does: a test exercising the cockpit's close wiring, and a pane whose
    // handle left the registry (AC-1450).
    internal void RequestSelfClose() => RaiseCloseRequested();

    // True while a close is awaiting confirmation for this panel, so its sidebar row shows an inline
    // "Close? / Keep" prompt rather than dropping a busy session on a single click (mirrors the
    // Manage-profiles remove confirm, L11).
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConfirmingRemoteStop))]
    private bool _isConfirmingClose;

    // True when closing would interrupt work in flight, so the close asks first — a running turn or a session
    // whose background sub-agents are still going. Idle/waiting/done sessions close on a single click.
    // AC-1456: a session on a connect server always asks, since stopping it ends it there for good.
    public bool RequiresCloseConfirmation => IsRemote || SessionStatus is SessionStatus.Busy or SessionStatus.WorkingBackground;

    [ObservableProperty]
    private bool _isWorkspaceManager;

    // AC-1456: the connect server this session runs on; null for one on this laptop.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemote), nameof(ServerChipLabel), nameof(ShowsLocalChip), nameof(RequiresCloseConfirmation), nameof(CloseConfirmationText), nameof(IsConfirmingRemoteStop))]
    private string? _remoteServer;

    public bool IsRemote => RemoteServer is not null;

    // AC-1456: set by the cockpit while a server group stands beside this laptop's sessions, so a local pane says so too.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLocalChip))]
    private bool _showsWhereItRuns;

    public bool ShowsLocalChip => ShowsWhereItRuns && !IsRemote;

    // The machine badge the flat "Waiting for you" list shows on this row; null while the grouped list is showing.
    [ObservableProperty]
    private string? _machineBadge;

    public string ServerChipLabel => RemoteServer ?? "this laptop";

    // The remote stop asks in the pane itself; a local close keeps its inline prompt in the sidebar row.
    public bool IsConfirmingRemoteStop => IsRemote && IsConfirmingClose;

    public string CloseConfirmationText => RemoteServer is { } server
        ? $"Stop \"{Title}\" on {server}? The session ends on the server. Its transcript stays readable; the conversation cannot be continued."
        : "Close?";

    // It deliberately does not affect `SessionStatus` — a dev server or a `tail -f` never ends, and holding the status
    // on one would strand the session on "working" forever, which is worse than the premature Done it set out to fix
    // (AC-276). AC-1331: the base reads it from the process tree; a route with its own signal unions that in.
    public virtual bool HasOutstandingBackgroundShells => _hasOutstandingProcesses;

    public IReadOnlyList<SessionRunActivity> ActiveRuns => _activeRuns;

    public bool HasActiveRun => _activeRuns.Count > 0;

    public bool HasOutstandingWork => SessionWorkStatus.HasOutstandingWork(HasOutstandingBackgroundShells, _activeRuns);

    public string RunStatusLabel
    {
        get
        {
            if (_activeRuns.FirstOrDefault() is not { } run)
            {
                return string.Empty;
            }

            var label = string.IsNullOrWhiteSpace(run.Label)
                || string.Equals(run.Label.Trim(), run.Command.Trim(), StringComparison.Ordinal)
                || run.Label.Contains('\r')
                || run.Label.Contains('\n')
                || run.Label.Length > 80
                ? string.Empty
                : $": {run.Label.Trim()}";
            return run.State == SessionRunState.Queued
                ? $"Waiting for run{label}: queued ({run.WaitReason ?? "waiting"})"
                : $"Waiting for run{label}: running {_RunDuration(run.Since)}";
        }
    }

    public string RunCommandTooltip => _activeRuns.FirstOrDefault()?.Command ?? string.Empty;

    private bool _hasOutstandingProcesses;
    private bool _lastSampleHadOutstanding;
    private int _outstandingSampleStreak;

    // AC-1096: what this session's processes are doing, refreshed by the cockpit's resource sample. All zero
    // until the first sample, and for a session with no local process to weigh (an HTTP-backed provider).
    [ObservableProperty]
    private double _processCpuPercent;

    [ObservableProperty]
    private long _processMemoryBytes;

    [ObservableProperty]
    private int _processCount;

    [ObservableProperty]
    private int _abandonedProcessCount;

    // AC-1306: above this much resident memory the measure line speaks; below it a session is doing what a session
    // does and the figure is noise. 512 MB — a resting agent process sits well under it, a build or a test host over.
    internal const long QuietProcessMemoryBytes = 512L * 1024 * 1024;

    // AC-1096: the processes behind the status, on the row the status is already on — an idle session with a test
    // host still resident reads exactly like a finished one without this number. Empty when there is none.
    public string ProcessActivityLabel
    {
        get
        {
            // AC-1306: it says nothing at all unless there is something to say. A session holding a normal amount
            // of memory and nothing left behind gets no line rather than an empty one, and the row is shorter for
            // it — which is the whole point at a sidebar 222 px wide with a workspace tree in it now.
            if (ProcessCount == 0 || (AbandonedProcessCount == 0 && ProcessMemoryBytes < QuietProcessMemoryBytes))
            {
                return string.Empty;
            }

            var held = $"{ProcessCpuPercent:0}% · {ProcessMemoryBytes / 1024d / 1024d:0} MB";
            return AbandonedProcessCount > 0 ? $"{AbandonedProcessCount} left behind · {held}" : held;
        }
    }

    partial void OnProcessCpuPercentChanged(double value) => OnPropertyChanged(nameof(ProcessActivityLabel));

    partial void OnProcessMemoryBytesChanged(long value) => OnPropertyChanged(nameof(ProcessActivityLabel));

    partial void OnProcessCountChanged(int value) => OnPropertyChanged(nameof(ProcessActivityLabel));

    partial void OnAbandonedProcessCountChanged(int value) => OnPropertyChanged(nameof(ProcessActivityLabel));

    // AC-1310: called on every resource sample with what this session has running beside its own root process.
    // AC-1331: damped symmetrically — two samples to raise and two to clear — so a shell caught once (Claude's
    // statusline hook) cannot flip the flag and fire a second "finished" toast on its way back down.
    internal virtual void OnProcessesSampled(int spawnedProcessCount, int outstandingProcessCount)
    {
        var hasOutstanding = outstandingProcessCount > 0;
        _outstandingSampleStreak = hasOutstanding == _lastSampleHadOutstanding ? _outstandingSampleStreak + 1 : 1;
        _lastSampleHadOutstanding = hasOutstanding;

        if (_outstandingSampleStreak >= 2 && _hasOutstandingProcesses != hasOutstanding)
        {
            _hasOutstandingProcesses = hasOutstanding;
            OnPropertyChanged(nameof(HasOutstandingBackgroundShells));
            OnPropertyChanged(nameof(HasOutstandingWork));
            OnPropertyChanged(nameof(SessionStatusLabel));
        }
    }

    // Short human-readable label for `SessionStatus`, for the sidebar status row. AC-1311: three visual classes
    // reach the operator (needs-eyes-on-it, working, quiet — see `RequestsAttention`/`SessionStatusBrushKey`),
    // but the exact wording stays per-status here and in the tooltip, next to `ProcessActivityLabel`.

    // AC-1334: Idle and Done are the two words that otherwise claim nothing is happening while
    // `HasOutstandingBackgroundShells` says a shell the status machine deliberately does not hold (AC-276) is
    // still running — Busy/WorkingBackground/NeedsAttention/Failed already say enough on their own.
    public string SessionStatusLabel => SessionStatus switch
    {
        SessionStatus.Busy => "Busy",
        SessionStatus.WorkingBackground => "Working (background)",
        SessionStatus.NeedsAttention => "Needs attention",
        SessionStatus.Done => HasOutstandingBackgroundShells ? "Done · background work" : "Done",
        SessionStatus.Failed => "Failed",
        _ => HasOutstandingBackgroundShells ? "Idle · background work" : "Idle",
    };

    // What the running session's driver supports (#26), so the view hides controls a local provider does not offer instead of showing dead ones. Defaults to the full Claude-CLI set until a session starts.
    [ObservableProperty]
    private SessionCapabilities _capabilities = SessionCapabilities.ClaudeCli;

    // Short provider label shown next to a non-Claude session ("Ollama"/"LM Studio"); empty for a Claude session, which needs no badge.
    [ObservableProperty]
    private string _providerBadge = string.Empty;

    // This session's working directory, once known — the SDK session learns it from its `init` event, the TTY session
    // from its launch path.
    [ObservableProperty]
    private string? _workingDirectory;

    // How full the context window is (#45 D7 / AC-37), the header's "ctx" figure. Null until the provider reports
    // it — a bar reading "0%" would be a claim rather than a silence. On the shared base so the one header control
    // (SessionHeaderBar) reads it for every session kind.
    [ObservableProperty]
    private double? _contextUsedPercent;

    // The provider's usage windows (5h / wk / …), each self-labelled with its used-percent and reset time (AC-37);
    // empty when the provider reports none. Feeds the shared header's usage pill and its flyout, so both the SDK and
    // TTY sessions render the same pill from one place.
    public ObservableCollection<SessionRateWindow> RateLimits { get; } = [];

    // Show the pill for context or rate windows so compaction cannot hide otherwise reachable limits (AC-37).
    public bool HasUsagePill => ContextUsedPercent is not null || RateLimits.Count > 0;

    // The whole usage story for the pill's hover, including when each window rolls over — the thing a bar cannot say.
    [ObservableProperty]
    private string _limitsTooltip = string.Empty;

    // Folds a provider's usage readings into the header (AC-229) — an unmatched key is dropped rather than
    // guessed at. AC-761 F1: merges into the last known reading per key instead of replacing the set, so an
    // incomplete snapshot keeps its last known value; `ResetUsageHistory` is what forgets one.
    public void ApplyUsage(IReadOnlyList<PluginUsageSignal> signals, IReadOnlyList<PluginUsageReading> readings)
    {
        // Kept for _DescribeUnreportedWindows, which needs every declared allowance signal — not just the ones a
        // reading arrived for — to say which one is missing (#1105).
        _declaredSignals = signals;

        foreach (var reading in readings)
        {
            if (signals.FirstOrDefault(signal => signal.Key == reading.SignalKey) is not { } declared)
            {
                continue;
            }

            _lastReadings[reading.SignalKey] = (declared, reading);
        }

        var described = new List<string>(_lastReadings.Count);
        double? context = null;
        var windows = new List<SessionRateWindow>(_lastReadings.Count);

        _thresholds.Clear();

        foreach (var (declared, reading) in _lastReadings.Values)
        {
            var threshold = declared.Kind is PluginUsageSignalKind.Fill
                ? _ResolveContextGuard(declared).ThresholdPercent ?? declared.DefaultThresholdPercent
                : _ResolveThreshold(declared.Key, declared.DefaultThresholdPercent);

            if (declared.Kind is PluginUsageSignalKind.Fill)
            {
                context = reading.UsedPercent;
                ContextThreshold = threshold;
            }
            else
            {
                windows.Add(new SessionRateWindow(declared.Label, reading.UsedPercent, reading.ResetsAt, threshold));
            }

            _thresholds[declared.Label] = threshold;
            described.Add(_DescribeReading(declared, reading));
            if (declared.Kind is not PluginUsageSignalKind.Fill)
            {
                _RaiseOrClearWarning(declared, reading, threshold);
            }
        }

        ContextUsedPercent = context;
        _GuardTheContext();

        RateLimits.Clear();
        foreach (var window in windows)
        {
            RateLimits.Add(window);
        }

        LimitsTooltip = string.Join(Environment.NewLine, described);
    }

    // AC-2414: the tokens in the context, as the last model request counted them; null while unknown.
    public long? ContextTokens { get; private protected set; }

    public void ReportContextTokens(long? tokens)
    {
        ContextTokens = tokens;
        _GuardTheContext();
    }

    protected virtual PluginUsageSignal? DeclaredContextSignal =>
        _declaredSignals.FirstOrDefault(signal => signal.Kind is PluginUsageSignalKind.Fill);

    protected virtual SessionContextUsage ContextUsageForGuard => new(ContextUsedPercent, ContextTokens);

    internal SessionContextGuard? ReadContextGuard() => this is TtyViewModel { IsTerminal: true }
        ? null
        : _ResolveContextGuard(DeclaredContextSignal);

    private SessionContextGuard _ResolveContextGuard(PluginUsageSignal? fill) => UsageThresholdSettings.ResolveContextGuard(
        UsageThresholds, UsageProviderId ?? ProviderId, ActiveProfileLabel, PaneId == AssistantIdentity.PaneId,
        fill is null ? null : (fill.Key, fill.DefaultThresholdPercent), ContextUsageForGuard);

    // AC-2414: percentage and token limit share one line, so one crossing; the Assistant compacts itself and shows none.
    private void _GuardTheContext()
    {
        var guard = _ResolveContextGuard(DeclaredContextSignal);
        var over = guard.Usage.UsedPercent >= ContextThreshold || guard.IsOverTokenThreshold;
        var percent = guard.Usage.UsedPercent is { } used ? $"{Math.Round(used, MidpointRounding.AwayFromZero):0}%" : null;
        var tokens = guard.Usage.UsedTokens is { } count ? $"{SessionUsageMeter.FormatTokens(count)} tokens" : null;
        var figures = percent is not null && tokens is not null ? $"{percent} ({tokens})" : percent ?? tokens;

        _RaiseOrClear(
            ContextWarningKey,
            over && PaneId != AssistantIdentity.PaneId ? $"Context {figures} — long contexts cost more per turn and lose detail." : null,
            kind: PluginUsageSignalKind.Fill);
        RebuildUsagePillItems();
    }

    private const string ContextWarningKey = "cockpit.context";

    // The last known reading per signal key, merged into by every `ApplyUsage` call (AC-761 F1).
    private readonly Dictionary<string, (PluginUsageSignal Signal, PluginUsageReading Reading)> _lastReadings = [];

    // AC-761 F1 / AC-564: forgets every merged reading and threshold, so a context-clear or session end does not
    // let a stale figure from the old conversation resurface on the next `ApplyUsage` call.
    protected void ResetUsageHistory()
    {
        _lastReadings.Clear();
        _thresholds.Clear();
        _declaredSignals = [];
        ContextTokens = null;
        _RaiseOrClear(ContextWarningKey, says: null);
    }

    // The threshold each rendered figure was measured against, by the label it renders under, so the pill and the
    // bar colour at the point the provider called worth-mentioning rather than at a constant of the host's own.
    private readonly Dictionary<string, double> _thresholds = [];

    // Where the context bar starts to colour, as the provider declared it; null before anything has been reported.
    [ObservableProperty]
    private double? _contextThreshold;

    // Which signals are over their threshold, what each says, whether the subject blocks the session outright
    // (memory cap spent) rather than merely limiting it (allowance running low) — oldest crossing first (AC-683).
    // Kind is null for a line no usage signal raised (memory cap, auth expiry) — AC-782 reads it for the Compact line.
    private readonly List<(string Key, string Text, bool Blocks, PluginUsageSignalKind? Kind)> _standing = [];

    // Which signals the operator has taken down by hand, one key at a time — dismissed, or acted on by scheduling
    // the resume they offered. Separate from _standing: the figure can still be over its threshold while its line
    // stays quiet until it has been away and come back (AC-683: a dismiss must not silence a sibling too).
    private readonly HashSet<string> _silenced = [];

    // Which signal the standing resume offer belongs to, if any — the offer's own line is what carries its
    // buttons, so a later crossing on some other subject must not take them with it.
    private string? _offeredSignal;

    // The bar's lines, blocking subjects first and then the order each first crossed (AC-683 criterion 9) — not
    // "last crossed", which used to let a session that would still run happily bump the warning that will not.
    // Rebuilt whole by `_RebuildWarnings`, the same "clear and re-add" shape `RateLimits`/`UsagePillItems` use.
    public ObservableCollection<SessionWarningItem> Warnings { get; } = [];

    // Back-compat for a caller that still asks for "the" warning as a single string (AC-230's original surface):
    // the top line, or empty when the bar has nothing standing. `Warnings` is the real state now; these two are
    // derived from it so bindings and tests that never learned about the collection keep working.
    public string UsageWarning => Warnings.Count > 0 ? Warnings[0].Text : string.Empty;

    // Whether the session bar shows a usage warning at all.
    public bool HasUsageWarning => Warnings.Count > 0;

    // Rebuilds `Warnings` (and the derived UsageWarning/HasUsageWarning) from `_standing` minus `_silenced` — the
    // one place that decides what the bar shows. `OrderByDescending` is a stable sort in .NET, so subjects that
    // block equally keep the order they first crossed in rather than being reshuffled on every rebuild.
    private void _RebuildWarnings()
    {
        Warnings.Clear();
        foreach (var standing in _standing.Where(s => !_silenced.Contains(s.Key)).OrderByDescending(s => s.Blocks))
        {
            Warnings.Add(new SessionWarningItem(
                standing.Key,
                standing.Text,
                ShowResumeOffer: standing.Key == _offeredSignal && CanOfferResume,
                ShowChangeResumeMoment: standing.Key == _offeredSignal && CanChangeResumeMoment,
                ShowKill: standing.Key == MemoryCapWarningKey && IsOverMemoryCap,
                ShowSignInAgain: standing.Key == AuthExpiryWarningKey,
                ShowCompact: standing.Kind == PluginUsageSignalKind.Fill && Capabilities.SupportsContextCompaction));
        }

        OnPropertyChanged(nameof(UsageWarning));
        OnPropertyChanged(nameof(HasUsageWarning));
    }

    // Each session kind knows its own route (the SDK runtime, the terminal's stdin); the base only knows that a session
    // can be spoken to (AC-234).
    public virtual Task<bool> SendPromptAsync(string prompt) => Task.FromResult(false);

    // Back-compat for a caller that still asks the bar to dismiss itself without saying which line (AC-230's
    // original surface): takes down the top line, the same one `UsageWarning` reads from. New callers use
    // `DismissWarningCommand` with the line's own key instead.
    [RelayCommand]
    private void DismissUsageWarning()
    {
        if (Warnings.Count > 0)
        {
            _SilenceOne(Warnings[0].Key);
        }
    }

    // Takes one line down by its key (AC-683) — what each row's own Dismiss button calls.
    [RelayCommand]
    private void DismissWarning(string key) => _SilenceOne(key);

    // Where this signal warns for this session (AC-233): what the operator set for the Assistant if this pane is
    // the Assistant, else for the profile, else for the provider, else what the provider itself declared. One
    // resolver, so the pill, the bar and the warning cannot end up judging the same figure by different numbers.
    private double _ResolveThreshold(string signalKey, double declared) =>
        UsageThresholds?.Resolve(UsageProviderId ?? string.Empty, ActiveProfileLabel, signalKey, declared, PaneId == AssistantIdentity.PaneId)
        ?? declared;

    // The operator's own thresholds, handed in by the cockpit; null means every signal follows its provider's declaration.
    public UsageThresholdSettings? UsageThresholds { get; set; }

    // Which provider's declarations this session's readings belong to, so a per-provider threshold can be found.
    public string? UsageProviderId { get; set; }

    private void _RaiseOrClearWarning(PluginUsageSignal signal, PluginUsageReading reading, double threshold)
    {
        if (reading.UsedPercent < threshold)
        {
            // Back under: forget it, so the next crossing is announced rather than swallowed as already-said, and take
            // down what this signal still has on screen.
            _RaiseOrClear(signal.Key, says: null, kind: signal.Kind);

            if (_offeredSignal == signal.Key)
            {
                _ClearResumeOffer();
            }

            return;
        }

        var name = string.IsNullOrWhiteSpace(signal.Description) ? signal.Label : signal.Description;
        var used = Math.Round(reading.UsedPercent, MidpointRounding.AwayFromZero);
        var returns = reading.ResetsAt is { } at ? $", back {at.ToLocalTime():ddd HH:mm}" : string.Empty;
        var says = $"{name} is {used:0}% used{returns}.";

        _RaiseOrClear(signal.Key, says, kind: signal.Kind);

        // The offer waits for the allowance to actually be spent, not for the threshold that warns about it (Raymond,
        // 2026-07-24): warning at 90% is "keep an eye on this", and there is nothing to pick up from yet — a session
        // that can still work does not need scheduling.
        if (_offeredSignal is null
            && signal is { Kind: PluginUsageSignalKind.Allowance, SupportsResume: true }
            && used >= 100
            && reading.ResetsAt is { } moment)
        {
            // A minute past the reset, never on it (Raymond, 2026-07-24): the rollover is the provider's moment,
            // not ours, and a prompt landing on the same second can still meet a spent allowance — clock skew
            // between here and their side is enough. A minute costs nothing and removes the whole question.
            ResumeAt = moment.AddMinutes(1);
            ResumePrompt = signal.DefaultResumePrompt ?? string.Empty;
            ResumeReason = $"{name} is {used:0}% used";
            _offeredSignal = signal.Key;

            // "Keep an eye on this" is what got clicked away; this is the allowance actually being gone, and the
            // buttons that act on it live inside the bar — so being silenced at 91% must not leave the offer sitting
            // behind a hidden banner where nothing can reach it.
            _silenced.Remove(signal.Key);
            _RebuildWarnings();
        }
    }

    // `blocks` is AC-683's severity flag — true only for a subject that blocks the session outright (the memory cap
    // actually spent), which is what sorts it above subjects that merely limit it (AC-661).
    private void _RaiseOrClear(string key, string? says, bool blocks = false, PluginUsageSignalKind? kind = null)
    {
        if (says is null)
        {
            _standing.RemoveAll(standing => standing.Key == key);
            _silenced.Remove(key);
            _RebuildWarnings();
            return;
        }

        var already = _standing.FindIndex(standing => standing.Key == key);
        if (already >= 0)
        {
            // Still over its line, so its crossing has been spent and the bar does not go back up — a bar that
            // returns at 91%, 92%, 93% is noise. What it would say is kept current all the same: a figure that
            // climbs while another warning covers it must not come back afterwards understating itself.
            _standing[already] = (key, says, blocks, kind);
        }
        else
        {
            _standing.Add((key, says, blocks, kind));
        }

        _RebuildWarnings();
    }

    // The key the memory-cap warning stands under, so it behaves like any other bar warning — dismissable, and
    // said again when the session drops back and climbs a second time.
    private const string MemoryCapWarningKey = "cockpit.memory-cap";

    // Where this session's warning sits inside its cap. Not so near the ceiling that the warning and the kill
    // arrive together, which would make the warning pointless.
    private const double MemoryCapWarnShare = 0.8;

    // What this session's process tree may hold before the OS cuts it off (AC-661); null when nothing caps it.
    public long? MemoryCapBytes { get; set; }

    // Whether this session is over its memory cap, which is what puts the Kill button on the bar (AC-700). Nothing
    // closes it on its own since AC-692, so the choice is the operator's and it is offered where the warning is.
    [ObservableProperty]
    private bool _isOverMemoryCap;

    // Puts the session's own approach to its cap on the bar (AC-661), and past the cap the same line with a Kill
    // button beside the toast that also fires (AC-700) — being cut off is announced before it happens, and the
    // choice outlives the toast. One key for both states; the over/under verdict is `SessionMemoryPressure`'s.
    public void ReportMemoryAgainstCap(long usedBytes)
    {
        if (MemoryCapBytes is not { } cap || cap <= 0)
        {
            return;
        }

        var crossing = SessionMemoryPressure.Decide(usedBytes, cap, IsOverMemoryCap);
        IsOverMemoryCap = crossing.Warned;

        if (crossing.Warn)
        {
            // AC-700: a fresh crossing, so a Dismiss at 80% cannot leave the Kill button behind a hidden bar.
            _RaiseOrClear(MemoryCapWarningKey, says: null);
        }

        _RaiseOrClear(
            MemoryCapWarningKey,
            IsOverMemoryCap
                ? $"This session is over its {ByteSize.Human(cap)} memory cap, holding {ByteSize.Human(usedBytes)}. " +
                  "The cockpit will not close it on its own."
                : usedBytes < cap * MemoryCapWarnShare
                    ? null
                    : $"This session is holding {ByteSize.Human(usedBytes)} of its {ByteSize.Human(cap)} memory cap. " +
                      "Over it the session is cut off by the operating system — the cockpit itself is not.",
            blocks: IsOverMemoryCap);
    }

    // "Kill session" on the over-cap bar. Straight down the ordinary self-close path — where the toast's own Kill
    // lands too, and deliberately without the "still running, close it?" prompt: the operator just answered it.
    [RelayCommand]
    private void KillOverCapSession() => RaiseCloseRequested();

    // The key the memory-pressure warning stands under (AC-1060). Its own key, not the cap's: a session can stall
    // hard while staying well inside its cap, which is exactly what happened to the two sessions oomd killed.
    private const string MemoryPressureWarningKey = "cockpit.memory-pressure";

    // How long this session's cgroup has been stalling, carried between samples — the "for > 20s" half of the test.
    private SessionPressureState _pressure;

    // AC-1060: puts the run-up to an oomd kill on the bar, minutes before it happens. Returns true on the sample
    // that first holds long enough, so the caller raises its toast once rather than on every tick after.
    public bool ReportMemoryPressure(double? pressureAvg10)
    {
        // No reading is not a calm reading: off Linux, and for a session with no cgroup left, the meter simply is
        // not there. Leaving the state untouched keeps a run in progress from being reset by a missed sample.
        if (pressureAvg10 is not { } avg10)
        {
            return false;
        }

        var decision = SessionPressureAlarm.Decide(avg10, DateTimeOffset.UtcNow, _pressure);
        _pressure = decision.Next;

        _RaiseOrClear(
            MemoryPressureWarningKey,
            _pressure.Warned
                ? "This session is stalling on memory. While the machine stays under pressure, systemd-oomd ends "
                  + "the whole session at once — closing something else now is what keeps this one alive."
                : null);

        return decision.Warn;
    }

    // The key the auth-expiry warning stands under (AC-713), same bookkeeping as the memory cap above.
    private const string AuthExpiryWarningKey = "cockpit.auth-expiry";

    // AC-713: no countdown — neither CLI publishes a token's expiry, and both refresh their own access token.
    public void ReportLoginStatus(bool isLoggedIn) =>
        _RaiseOrClear(
            AuthExpiryWarningKey,
            isLoggedIn ? null : "This profile's login is about to expire. Sign in again to keep working.",
            blocks: true);

    // "Sign in again" on the auth-expiry line. The base does nothing: only a session that actually knows how to
    // start a login flow overrides this (the SDK route, in `SessionViewModel`) — a TTY session never raises this
    // warning in the first place, since its pty already shows the CLI's own login prompt on a failed auth.
    protected virtual void OnSignInAgainRequested()
    {
    }

    [RelayCommand]
    private void SignInAgain() => OnSignInAgainRequested();

    // Takes one line down — what the operator asked for on that particular subject (AC-683). What it could say
    // stays quiet until it has been away and come back. No longer "the whole bar": a dismiss on one subject must
    // not take a sibling down with it before the operator has even seen it.
    private void _SilenceOne(string key)
    {
        _silenced.Add(key);
        _RebuildWarnings();
    }

    // Withdraws the offer to pick this session up later. A resume that is already waiting is deliberately left
    // alone: the offer is ours to take back once the allowance it was measured against has rolled over, but a
    // moment the operator committed to is theirs to cancel.
    private void _ClearResumeOffer()
    {
        ResumeAt = null;
        ResumePrompt = string.Empty;
        ResumeReason = string.Empty;
        _offeredSignal = null;
    }

    // Handed in by the cockpit, which owns the one scheduler; null in the graphs that schedule nothing, and the offer
    // then never appears (AC-231, AC-234, AC-368).
    public IScheduledResumes? Resumes
    {
        get => _resumes;
        set
        {
            if (ReferenceEquals(_resumes, value))
            {
                return;
            }

            if (_resumes is not null)
            {
                _resumes.PendingChanged -= _OnPendingResumesChanged;
            }

            _resumes = value;

            if (_resumes is not null)
            {
                _resumes.PendingChanged += _OnPendingResumesChanged;
            }

            _SyncPendingResumeLabel();
            OnPropertyChanged(nameof(CanOfferResume));
            OnPropertyChanged(nameof(CanChangeResumeMoment));
            _RebuildWarnings();
        }
    }

    private IScheduledResumes? _resumes;

    // AC-1380: straight through — `ScheduledResumeCoordinator` itself now posts a due tick back to the thread that
    // called `StartAsync` (the UI thread, in this app), so this still always runs where it always did.
    private void _OnPendingResumesChanged(object? sender, EventArgs e) => _SyncPendingResumeLabel();

    // Reads the pending line off the scheduler — the one place that decides what it says, so a resume that fired,
    // lapsed or was cancelled cannot leave its banner behind, and a session handed a scheduler that already knows about
    // it shows the banner without waiting for an event (AC-410).
    private void _SyncPendingResumeLabel() =>
        PendingResumeLabel = _resumes?.PendingFor(PaneId) is { } waiting
            ? $"Resuming {waiting.DueAt.ToLocalTime():ddd HH:mm}"
            : string.Empty;

    // When the allowance behind the current warning rolls over — the moment a resume would be timed to. Null when nothing schedulable is warned about.
    [ObservableProperty]
    private DateTimeOffset? _resumeAt;

    // What a resume would send, starting from the provider's own default and editable before it is scheduled.
    [ObservableProperty]
    private string _resumePrompt = string.Empty;

    // Why the offer is there, in the words the warning used, so the pending line can say what it is waiting for.
    [ObservableProperty]
    private string _resumeReason = string.Empty;

    // Whether the warning carries an offer to pick this session up again when its allowance returns.
    public bool CanOfferResume => Resumes is not null && ResumeAt is not null && !HasPendingResume;

    partial void OnResumeAtChanged(DateTimeOffset? value)
    {
        OnPropertyChanged(nameof(CanOfferResume));
        OnPropertyChanged(nameof(CanChangeResumeMoment));
        _RebuildWarnings();
    }

    // The line shown while a resume is waiting — a silent timer that fires at 07:30 is a surprise, not a feature.
    // Derived from the scheduler and never set from outside: written by hand it went stale the moment anything
    // happened to the resume it described (AC-368).
    [ObservableProperty]
    private string _pendingResumeLabel = string.Empty;

    // Whether a resume is waiting on this session.
    public bool HasPendingResume => PendingResumeLabel.Length > 0;

    partial void OnPendingResumeLabelChanged(string value)
    {
        OnPropertyChanged(nameof(HasPendingResume));
        OnPropertyChanged(nameof(CanOfferResume));
        OnPropertyChanged(nameof(CanChangeResumeMoment));
        _RebuildWarnings();
    }

    // Schedules the offered resume: this session, at the allowance's own reset moment, with whatever the prompt field says.
    [RelayCommand]
    private async Task ScheduleResumeAsync()
    {
        if (Resumes is not { } scheduler || ResumeAt is not { } moment)
        {
            return;
        }

        var prompt = string.IsNullOrWhiteSpace(ResumePrompt) ? "continue" : ResumePrompt.Trim();

        // The pending line follows from the scheduler saying so, not from this command assuming it worked.
        await scheduler.ScheduleAsync(new ScheduledResume(PaneId, moment, prompt, ResumeReason));

        // AC-683: only the offer's own line goes quiet — it was acted on, a sibling standing beside it was not.
        if (_offeredSignal is { } offered)
        {
            _SilenceOne(offered);
        }
    }

    // Asks the operator for a moment and a prompt, starting from whatever this session would have used. Set by
    // the cockpit, which owns the dialogs; null where there is no way to ask, and the override is then not offered.
    public Func<DateTimeOffset, string, Task<(DateTimeOffset Moment, string Prompt)?>>? AskForResumeMoment { get; set; }

    // Whether the offered moment can be overridden — the same offer, with the time and prompt yours to change.
    public bool CanChangeResumeMoment => CanOfferResume && AskForResumeMoment is not null;

    // Schedules the resume at a moment of the operator's choosing instead of the one the allowance dictates
    // (AC-231). The reset is the sensible default, not a rule — a week that returns at 11:00 on a Saturday is no
    // use to someone who will not be there until Monday.
    [RelayCommand]
    private async Task ChangeResumeMomentAsync()
    {
        if (Resumes is not { } scheduler || AskForResumeMoment is not { } ask || ResumeAt is not { } suggested)
        {
            return;
        }

        var prompt = string.IsNullOrWhiteSpace(ResumePrompt) ? "continue" : ResumePrompt.Trim();
        if (await ask(suggested, prompt) is not { } chosen)
        {
            return;
        }

        await scheduler.ScheduleAsync(new ScheduledResume(PaneId, chosen.Moment, chosen.Prompt, ResumeReason));

        // AC-683: only the offer's own line goes quiet — it was acted on, a sibling standing beside it was not.
        if (_offeredSignal is { } offered)
        {
            _SilenceOne(offered);
        }
    }

    // Cancels the resume waiting on this session, dropping it from storage rather than only from view.
    [RelayCommand]
    private async Task CancelResumeAsync()
    {
        if (Resumes is { } scheduler)
        {
            await scheduler.CancelAsync(PaneId);
        }
    }

    // One hover line per reading: what it is in words, how far along, and when it comes back. Rounded away from
    // zero rather than .NET's banker's rounding, which turns 42.5% into 42% and would quietly under-report on the
    // halves — the wrong direction for a figure you are watching fill up.
    private static string _DescribeReading(PluginUsageSignal signal, PluginUsageReading reading)
    {
        var name = string.IsNullOrWhiteSpace(signal.Description) ? signal.Label : signal.Description;
        var resets = reading.ResetsAt is { } at ? $" — resets {at.ToLocalTime():ddd HH:mm}" : string.Empty;

        return $"{name}: {Math.Round(reading.UsedPercent, MidpointRounding.AwayFromZero):0}% used{resets}";
    }

    // The short "kind" chip on the header (AC-37): "TTY" for a terminal session, the provider tag ("SDK", a plugin
    // name) for an SDK one. Empty hides the chip. On the base so the one SessionHeaderBar renders it for every kind.
    [ObservableProperty]
    private string? _kindLabel;

    // The git branch of the worktree this session was isolated in (AC-85), shown as a header chip when set —
    // e.g. `cockpit/&lt;slug&gt;`. Empty/null hides the chip (the session runs in the folder as given). On the
    // base so the one SessionHeaderBar renders it for every kind that can carry a worktree.
    [ObservableProperty]
    private string? _worktreeBranch;

    // Recomputed on a UI-thread timer in `Cockpit.App.Views.CockpitView` from `IClaimCollisionMonitor`, never from
    // anything an agent's tool result carries: this is operator-only, the chip `Controls.SessionHeaderBar` shows and
    // nothing else (AC-439, AC-393).
    [ObservableProperty]
    private bool _hasClaimCollision;

    // Carried rather than resolved on demand because a session outlives the dialog that started it — and a project the
    // operator has since deleted must not change what a running session was launched with (AC-163).
    [ObservableProperty]
    private string? _projectId;

    // The plugin provider this pane was started on, so disabling that plugin can see which sessions it would cut off (AC-2024).
    public virtual string? ProviderId => null;

    // Whether plugin-contributed session-header items show (AC-25/AC-37): true for a real agent session, false for
    // a plain terminal, where a plugin session indicator has nothing to say. On the base so the one SessionHeaderBar
    // gates the shared PluginSessionHeaderHost without needing the TTY-only IsTerminal flag.
    [ObservableProperty]
    private bool _showPluginHeaderItems = true;

    // True once any usage/cost has accrued (#8), so the header's token/cost meter shows only when there is something to show. On the base so the one SessionHeaderBar renders it (a session kind with no usage feed leaves it false).
    [ObservableProperty]
    private bool _hasUsage;

    // Compact token/cost meter text next to the pill, e.g. "45.2k tok · $0.0123" (#8).
    [ObservableProperty]
    private string _usageSummary = string.Empty;

    // Per-bucket usage breakdown for the meter's hover (#8).
    [ObservableProperty]
    private string _usageTooltip = string.Empty;

    // Which metrics the header's usage pill shows (AC-105), a global preference pushed down from
    // `CockpitViewModel`. Defaults to just the context window — the original behaviour.
    [ObservableProperty]
    private IReadOnlyList<UsagePillField> _usagePillVisibleFields = [UsagePillField.Context];

    // The mini-pills the header renders (AC-105): one per selected field the session actually has data for, in
    // the operator's chosen order. Rebuilt whenever the selection or any underlying metric changes.
    public ObservableCollection<UsagePillItem> UsagePillItems { get; } = [];

    // Whether the header's kind chip (TTY / SDK / provider tag) shows: by default whenever there is a label. The SDK
    // session overrides this to drop the chip at the Simple reading level (AC-138), where a model/provider tag is
    // jargon the level exists to hide.
    public virtual bool ShowKindChip => !string.IsNullOrEmpty(KindLabel);

    partial void OnKindLabelChanged(string? value) => OnPropertyChanged(nameof(ShowKindChip));

    // The pill itself stays empty (AC-530 criterion 5 — a window whose fill is unknown must not render as 0%); this is
    // the flyout's line, where the operator looks when they wonder where it went (AC-549).
    [ObservableProperty]
    private string _unreportedWindowsNotice = string.Empty;

    // The declared signals behind the session's last ApplyUsage call (#1105), kept so
    // _DescribeUnreportedWindows can recheck whenever RateWindows is toggled or the windows themselves
    // change — not just the instant a snapshot lands.
    private IReadOnlyList<PluginUsageSignal> _declaredSignals = [];

    private string _DescribeUnreportedWindows()
    {
        // Nothing has been reported at all yet (a session that has not had its first usage event): silence is the
        // honest answer there, not a claim about what the provider can do. Same silence when the operator has not
        // asked to see rate windows at all — nothing was attempted, so there is nothing to explain.
        if (!HasUsagePill || !UsagePillVisibleFields.Contains(UsagePillField.RateWindows))
        {
            return string.Empty;
        }

        // A declared allowance signal (#1105: whatever the provider's registration lists — "5h"/"wk" for Claude,
        // "7d" for Codex) with no matching window in RateLimits is one the operator would expect to see and does
        // not. This is provider-neutral by construction: nothing here names a specific window shape.
        var missing = _declaredSignals
            .Where(signal => signal.Kind == PluginUsageSignalKind.Allowance)
            .Select(signal => signal.Label)
            .Distinct()
            .Where(label => RateLimits.All(window => window.Label != label))
            .ToList();

        return missing.Count switch
        {
            0 => string.Empty,
            1 => $"{missing[0]}: no figure reported for this session.",
            _ => $"{string.Join(", ", missing)}: no figure reported for this session.",
        };
    }

    public bool HasUsagePillSegments => UsagePillItems.Count > 0;

    public bool HasUsagePillRegion => HasUsagePillSegments || HasUsagePill;

    // Whether a divider sits between the last metric segment and the chevron — only when both are present.
    public bool ShowChevronDivider => UsagePillItems.Count > 0 && HasUsagePill;

    protected SessionPanelViewModel(IUsageHistory? usageHistory = null, ISessionRunActivities? heavyRuns = null)
    {
        _usageHistory = usageHistory;
        _heavyRuns = heavyRuns;
        if (_heavyRuns is not null)
        {
            _heavyRuns.Changed += _OnHeavyRunsChanged;
            _RefreshHeavyRuns();
        }
        // HasUsagePill and the mini-pills both depend on the RateLimits collection as well as ContextUsedPercent,
        // so a window being added/cleared has to refresh them too (the ctx setter is covered by the partials below).
        RateLimits.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasUsagePill));
            RebuildUsagePillItems();
        };
    }

    internal void SetActiveRuns(IReadOnlyList<SessionRunActivity> runs)
    {
        if (_activeRuns.SequenceEqual(runs))
        {
            OnPropertyChanged(nameof(RunStatusLabel));
            return;
        }

        var previousStatus = SessionStatus;
        _activeRuns = runs;
        OnPropertyChanged(nameof(ActiveRuns));
        OnPropertyChanged(nameof(HasActiveRun));
        OnPropertyChanged(nameof(HasOutstandingWork));
        OnPropertyChanged(nameof(RunStatusLabel));
        OnPropertyChanged(nameof(RunCommandTooltip));
        OnPropertyChanged(nameof(SessionStatusLabel));

        if (previousStatus != SessionStatus)
        {
            OnPropertyChanged(nameof(SessionStatus));
            OnSessionStatusChanged(SessionStatus);
        }
    }

    private void _OnHeavyRunsChanged() => Dispatcher.UIThread.Post(_RefreshHeavyRuns);

    private void _RefreshHeavyRuns()
    {
        if (!IsRemote)
        {
            SetActiveRuns(_heavyRuns?.RunsForPane(PaneId) ?? []);
        }
    }

    private static string _RunDuration(DateTimeOffset since)
    {
        var elapsed = DateTimeOffset.UtcNow - since;
        return elapsed.TotalHours >= 1 ? elapsed.ToString(@"hh\:mm\:ss") : elapsed.ToString(@"mm\:ss");
    }

    // The renders' stand-in for a session that reported these totals.
    internal void ShowUsageTotals(SessionUsageTotals totals)
    {
        _usage.Totals = totals;
        HasUsage = _usage.HasData;
        RebuildUsagePillItems();
    }

    private protected void _RecordUsageSnapshot()
    {
        if (_usageHistory is null || !_usage.HasData)
        {
            return;
        }

        var metadata = GetUsageSnapshotMetadata();
        _pendingUsageWrite = _usageHistory.RecordAsync(new UsageSnapshot
        {
            PaneId = PaneId,
            StartedAt = _startedAt,
            RecordedAt = DateTimeOffset.Now,
            RunKind = metadata.RunKind,
            RunId = metadata.RunId,
            RunLabel = metadata.RunLabel,
            ProfileLabel = ActiveProfileLabel,
            Model = metadata.Model,
            InputTokens = _usage.InputTokens,
            OutputTokens = _usage.OutputTokens,
            CacheReadInputTokens = _usage.CacheReadInputTokens,
            CacheCreationInputTokens = _usage.CacheCreationInputTokens,
            CacheCountedPromptTokens = _usage.Totals.CacheCountedPromptTokens,
            TotalCostUsd = _usage.TotalCostUsd,
            Turns = _usage.Turns,
        });
    }

    private protected async ValueTask _DrainUsageWritesAsync()
    {
        Task? pendingUsageWrite;
        do
        {
            pendingUsageWrite = _pendingUsageWrite;
            if (pendingUsageWrite is null)
            {
                return;
            }

            await pendingUsageWrite;
        }
        while (UsageWritesMayBeQueuedDuringDrain && !ReferenceEquals(_pendingUsageWrite, pendingUsageWrite));
    }

    private protected virtual bool UsageWritesMayBeQueuedDuringDrain => false;

    // Run metadata is subtype-specific; the remaining snapshot fields are the shared recording contract.
    private protected virtual (UsageRunKind RunKind, string? RunId, string? RunLabel, string? Model) GetUsageSnapshotMetadata() =>
        (UsageRunKind.Interactive, null, null, null);

    partial void OnContextUsedPercentChanged(double? value)
    {
        OnPropertyChanged(nameof(HasUsagePill));
        RebuildUsagePillItems();
    }

    partial void OnUsagePillVisibleFieldsChanged(IReadOnlyList<UsagePillField> value)
    {
        RebuildUsagePillItems();
    }

    partial void OnHasUsageChanged(bool value)
    {
        RebuildUsagePillItems();
    }

    partial void OnUsageSummaryChanged(string value) => RebuildUsagePillItems();

    // The SessionUsage segment shows UsageSummary with UsageTooltip on hover; the usage feed sets the summary
    // before the tooltip, so without rebuilding on the tooltip too the hover text would lag a turn behind.
    partial void OnUsageTooltipChanged(string value) => RebuildUsagePillItems();

    // Rebuilds `UsagePillItems` from the selected fields, keeping only the metrics this session has a
    // value for — a selected field with no data (a rate window the provider never reported, usage on a session
    // kind that has none) simply yields no pill, the same silence the single ctx pill kept.
    protected void RebuildUsagePillItems()
    {
        UsagePillItems.Clear();
        _countingCachePill = null;
        foreach (var field in UsagePillVisibleFields)
        {
            foreach (var item in BuildUsagePillItems(field))
            {
                // Every segment but the first carries a divider on its left, so they read as one pill.
                item.ShowLeadingDivider = UsagePillItems.Count > 0;
                UsagePillItems.Add(item);
            }
        }

        _RunCacheClock();
        UnreportedWindowsNotice = _DescribeUnreportedWindows();

        OnPropertyChanged(nameof(HasUsagePillRegion));
        OnPropertyChanged(nameof(HasUsagePillSegments));
        OnPropertyChanged(nameof(ShowChevronDivider));
    }

    // Most fields yield at most one segment; RateWindows (#1105 A2) yields one per window the provider
    // actually reported, in the order it reported them — a five-hour-plus-weekly provider draws two segments
    // from this one field, a seven-day-only provider draws one, with no enum value per window shape.
    private IEnumerable<UsagePillItem> BuildUsagePillItems(UsagePillField field)
    {
        switch (field)
        {
            case UsagePillField.Context when ContextUsedPercent is { } percent:
                var brush = UsageSeverity.BrushKeyFor(percent, _ThresholdFor("ctx"));
                yield return new UsagePillItem(
                    $"ctx {percent:0}%",
                    _ResolveContextGuard(DeclaredContextSignal).IsOverTokenThreshold && brush == "CockpitTextSecondaryBrush"
                        ? "CockpitStatusWaitingBrush"
                        : brush,
                    $"Context window: {percent:0}% used");
                break;

            // Suppress cost here because this is its only rendering; deselecting usage must remove it, not move it.
            case UsagePillField.SessionUsage when HasUsage:
                yield return new UsagePillItem(UsageSummary, "CockpitTextSecondaryBrush", UsageTooltip);
                break;

            case UsagePillField.CacheHitRate when HasUsage:
                yield return _usage.CacheHitPill(_ResolveThreshold(Core.Sessions.UsageThresholdSettings.CacheSignalKey, Core.Sessions.UsageThresholdSettings.CacheDefaultThresholdPercent));
                break;

            case UsagePillField.RateWindows:
                foreach (var window in RateLimits)
                {
                    yield return _WindowPillItem(window);
                }

                break;

            // AC-2413: nothing while a turn runs, the clock of the previous one no longer holds then.
            case UsagePillField.CacheTemperature when SessionStatus != SessionStatus.Busy
                && _usage.CacheWarmth(DateTimeOffset.UtcNow, ContextTokens) is { } warmth:
                _countingCachePill = warmth.IsWarm ? warmth.Pill : null;
                yield return warmth.Pill;
                break;
        }
    }

    // AC-2413: the cache segment while it is shown and still warm, and the one clock per pane that counts it down.
    private UsagePillItem? _countingCachePill;
    private DispatcherTimer? _cacheClock;

    private void _RunCacheClock()
    {
        if (_countingCachePill is null || _disposed)
        {
            _cacheClock?.Stop();
            return;
        }

        if (_cacheClock is null)
        {
            _cacheClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _cacheClock.Tick += (_, _) => _TickCacheClock();
        }

        _cacheClock.Start();
    }

    // Writes into the segment on screen rather than rebuilding the list, which would close a tooltip under the pointer.
    private void _TickCacheClock()
    {
        if (_countingCachePill is not { } pill || _usage.CacheWarmth(DateTimeOffset.UtcNow, ContextTokens) is not { } warmth)
        {
            _cacheClock?.Stop();
            return;
        }

        pill.DisplayText = warmth.Pill.DisplayText;
        pill.SeverityBrushKey = warmth.Pill.SeverityBrushKey;
        pill.Tooltip = warmth.Pill.Tooltip;
        if (!warmth.IsWarm)
        {
            _cacheClock?.Stop();
        }
    }

    private UsagePillItem _WindowPillItem(SessionRateWindow window) =>
        new($"{window.Label} {window.UsedPercent:0}%", UsageSeverity.BrushKeyFor(window.UsedPercent, _ThresholdFor(window.Label)), $"{window.Label}: {window.UsedPercent:0}% used");

    // What the provider called worth mentioning for the signal behind this label, or null when the figure came
    // from a route that declares none (an SDK driver reporting windows without signals, or a design-time stub).
    private double? _ThresholdFor(string label) => _thresholds.TryGetValue(label, out var threshold) ? threshold : null;

    // Raised for each chunk of visible text this session produces (assistant text, tool output, or — for the TTY
    // session — a tailed transcript line), surfaced to plugins via the read/observe surface so a watcher can scan for
    // an output signal such as a new pull-request url.
    public event EventHandler<string>? OutputTextProduced;

    // Surfaces a chunk of produced text to `OutputTextProduced` subscribers (the read/observe surface). No-op for empty text.
    protected void RaiseOutputText(string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            OutputTextProduced?.Invoke(this, text);
        }
    }

    // Raised when this session's agent completes a tool call (AC-116), coupling its name and input with the result —
    // surfaced to plugins via `ICockpitSessionObserver.ToolActivityObserved` so a contribution can react to a specific
    // tool rather than scan prose.
    public event EventHandler<SessionToolActivity>? ToolActivityProduced;

    // Surfaces a completed tool call to `ToolActivityProduced` subscribers (the read/observe surface). No-op for a blank tool name (nothing to attribute the result to).
    protected void RaiseToolActivity(string toolName, string inputJson, string resultContent, bool isError)
    {
        if (!string.IsNullOrEmpty(toolName))
        {
            ToolActivityProduced?.Invoke(this, new SessionToolActivity(PaneId, toolName, inputJson, resultContent, isError));
        }
    }

    private IReadOnlyList<SessionImageAttachment> _currentTurnImages = [];

    // Turn-scoped: set when an image-bearing message is sent (`SetCurrentTurnImages`) and cleared when the turn
    // completes (`ClearCurrentTurnImages`), so the host-side observer can hand a plugin exactly this turn's images when
    // it reacts to a tool call, never a stale earlier set (AC-116).
    public IReadOnlyList<SessionImageAttachment> CurrentTurnImages => _currentTurnImages;

    // Records the images the just-sent message carried as this turn's images (AC-116).
    protected void SetCurrentTurnImages(IReadOnlyList<ImageAttachment> images) => _currentTurnImages = SessionImageAttachments.From(images);

    // Drops the current turn's images (AC-116) — called when the turn completes, so a later image-less turn attaches nothing.
    protected void ClearCurrentTurnImages() => _currentTurnImages = [];

    private IVoicePushToTalkService? _voicePushToTalk;
    private IVoiceSettingsStore? _voiceSettingsStore;
    private IVoicePlaybackQueue? _voicePlaybackQueue;
    private bool _readAloudCancelled;
    private long _readAloudTurn;
    private EventHandler<VoicePlaybackStoppedEventArgs>? _playbackStoppedHandler;
    private IOpenMicState? _openMicState;

    public bool IsAudioAvailable { get; private set; } = true;

    public string VoiceTooltip => IsAudioAvailable ? "Hold to dictate into this box" : "Audio is unavailable. See Health for details.";

    // Where a hold reports what it is doing. This view model is where the in-window F9 handlers and the global
    // `Services.VoicePushToTalkCoordinator` meet, so it is the one place that can say the same thing on
    // both routes — the in-window one said nothing at all before AC-557.
    private VoiceOverlayCoordinator? _voiceOverlay;

    // How long a failed dictation's explanation stays on the pill. Long enough to read a sentence, short enough
    // that it does not sit on top of whatever the operator does next.
    private static readonly TimeSpan VoiceFailureLinger = TimeSpan.FromSeconds(5);

    // Open-mic's claim on the microphone, held for the length of a push-to-talk hold and released when it ends
    // (AC-627). Null when no hold is in progress, or when there is no open-mic to step aside.
    private IDisposable? _openMicSuspension;

    // Mirrors the saved voice-input setting, loaded once via `InitializeVoice`. Gates `BeginVoiceHold` so a disabled operator's F9 does nothing.
    [ObservableProperty]
    private bool _voiceEnabled;

    // Avalonia `Key` enum name for the configured push-to-talk hotkey (e.g. "F9"); the view parses it to compare against `KeyEventArgs.Key`.
    [ObservableProperty]
    private string _pushToTalkKeyName = "F9";

    // When true, the `VoicePushToTalkCoordinator` already routes the OS-wide hotkey to whichever session is selected,
    // so this session's own local KeyDown/KeyUp handler must no-op — see `PushToTalkKeyGate` — to avoid firing the same
    // hold twice.
    [ObservableProperty]
    private bool _globalPushToTalkEnabled;

    // Two Sessions workspaces are separate desks: each shows only its own sessions, and switching away hides the rest
    // rather than closing them, so a session keeps running (and keeps its pty) while you look elsewhere.
    [ObservableProperty]
    private string _workspaceId = string.Empty;

    // True only for the voice assistant — the third session kind, which is neither a pane on a desk nor a headless task
    // with an owner pane (AC-543).
    public bool BelongsToNoWorkspace { get; internal set; }

    // AC-1300: whether the assistant started this session, mirroring `WorkspacePane.StartedByTheAssistant` so a
    // restored pane comes back with the relation intact. Read through `AssistantSessionOrigin.Resolve`, never
    // directly — that is where the assistant's own exception lives.
    public bool StartedByTheAssistant { get; internal set; }

    // Mirrors `Cockpit.Core.Voice.VoiceSettings.AutoSubmitAfterVoice`: when true a finished transcript is submitted right after injection (see `OnVoiceSubmitRequested`) instead of waiting for a manual send.
    [ObservableProperty]
    private bool _autoSubmitAfterVoice;

    // Mirrors `Cockpit.Core.Voice.VoiceSettings.TtsVoiceSid` — the SupertonicTTS speaker used for read-aloud (#35). Loaded on the shared base even though only the SDK session kind triggers synthesis, the same "load every voice field once" approach as the other voice settings here.
    [ObservableProperty]
    private int _ttsVoiceSid = 1;

    // Mirrors `Cockpit.Core.Voice.VoiceSettings.ReadAloudLanguage` — the language ("en"/"nl") this session's read-aloud is synthesized in (#35), passed on every enqueue.
    [ObservableProperty]
    private string _readAloudLanguage = "en";

    // Per-session read-aloud toggle (#35): when true, completed assistant replies are extracted and enqueued for TTS
    // playback as the SDK session's event stream completes a turn.
    [ObservableProperty]
    private bool _readResponsesAloud;

    partial void OnReadResponsesAloudChanged(bool value)
    {
        // Turning read-aloud off must silence it now — stop in-flight and queued playback immediately,
        // not just suppress future turns.
        if (!value)
        {
            OnReadAloudInvalidated();
            _voicePlaybackQueue?.StopAll();
        }
        else if (IsAudioAvailable && _voicePlaybackQueue is not null)
        {
            _ = _voicePlaybackQueue.WarmUpAsync();
        }
    }

    // Wires the shared push-to-talk plumbing and loads the current voice settings. Called from the
    // concrete view model's constructor rather than folded into the base constructor, since the two
    // session kinds take a different set of optional services.
    protected void InitializeVoice(
        IVoicePushToTalkService? voicePushToTalk,
        IVoiceSettingsStore? voiceSettingsStore,
        IVoicePlaybackQueue? voicePlaybackQueue = null,
        IOpenMicState? openMicState = null,
        VoiceOverlayCoordinator? voiceOverlay = null,
        IAudioAvailability? audioAvailability = null)
    {
        _voicePushToTalk = voicePushToTalk;
        _voiceSettingsStore = voiceSettingsStore;
        _voicePlaybackQueue = voicePlaybackQueue;
        if (_voicePlaybackQueue is not null)
        {
            _playbackStoppedHandler = (_, stopped) =>
            {
                OnReadAloudInvalidated();
                if (string.Equals(stopped.OwnerId, PaneId, StringComparison.Ordinal))
                {
                    _readAloudCancelled = true;
                }
            };
            _voicePlaybackQueue.PlaybackStopped += _playbackStoppedHandler;
        }
        _openMicState = openMicState;
        _voiceOverlay = voiceOverlay;
        IsAudioAvailable = audioAvailability?.IsAvailable ?? true;

        if (voiceSettingsStore is not null)
        {
            _ = _LoadVoiceSettingsAsync(voiceSettingsStore);
        }
    }

    private async Task _LoadVoiceSettingsAsync(IVoiceSettingsStore voiceSettingsStore)
    {
        var settings = await voiceSettingsStore.LoadAsync();
        VoiceEnabled = settings.IsEnabled;
        PushToTalkKeyName = settings.PushToTalkKeyName;
        GlobalPushToTalkEnabled = settings.GlobalPushToTalk;
        AutoSubmitAfterVoice = settings.AutoSubmitAfterVoice;
        TtsVoiceSid = settings.TtsVoiceSid;
        ReadAloudLanguage = settings.ReadAloudLanguage;
    }

    // A no-op when the playback queue was never wired (design-time/tests) or there is nothing to say (AC-729, AC-410).
    protected Task EnqueueReadAloudAsync(string text)
        => EnqueueReadAloudAsync(TtsProseExtractor.Extract(text));

    protected Task EnqueueReadAloudAsync(IReadOnlyList<string> sentences)
        => EnqueueReadAloudAsync(sentences, CaptureReadAloudTurn());

    protected (long Turn, int Generation) CaptureReadAloudTurn()
        => (_readAloudTurn, _voicePlaybackQueue?.Generation ?? 0);

    // AC-2230: the one place every read-aloud passes, so the speaker toggle holds whichever path started the turn.
    // Only a click on "Read full reply aloud" (explicitRequest) speaks while the toggle is off.
    protected Task EnqueueReadAloudAsync(IReadOnlyList<string> sentences, (long Turn, int Generation) expected, bool explicitRequest = false)
    {
        if (_voicePlaybackQueue is null || _readAloudCancelled || CaptureReadAloudTurn() != expected || (!ReadResponsesAloud && !explicitRequest))
        {
            return Task.CompletedTask;
        }

        var source = PaneId == AssistantIdentity.PaneId ? VoicePlaybackSource.Assistant : VoicePlaybackSource.Session;

        if (sentences.Count == 0)
        {
            return Task.CompletedTask;
        }

        // Read before the call, not after it: a barge-in that lands while NotifyPreparing is running — a subscriber to
        // its PlaybackActiveChanged event calling StopAll, or the push-to-talk hold doing so from its own thread —
        // bumps the generation in between (AC-546).
        var generation = _voicePlaybackQueue.Generation;

        // Show the overlay now: the first synthesis (and any first-use model download) runs before a word is
        // heard, and that gap otherwise reads as nothing happening.
        _voicePlaybackQueue.NotifyPreparing(source, PaneId);

        if (_voicePlaybackQueue.Generation != generation || CaptureReadAloudTurn() != expected || _readAloudCancelled)
        {
            // Read-aloud was cancelled while this batch was being prepared — drop it instead of speaking over the
            // interrupt the operator just made.
            return Task.CompletedTask;
        }

        if (source == VoicePlaybackSource.Assistant)
        {
            _voicePlaybackQueue.Enqueue(SpokenReplyLanguages.Segment(sentences, ReadAloudLanguage), TtsVoiceSid, source, PaneId);
        }
        else
        {
            _voicePlaybackQueue.Enqueue(sentences, TtsVoiceSid, ReadAloudLanguage, source, PaneId);
        }
        return Task.CompletedTask;
    }

    protected void CompleteReadAloudStream()
    {
        if (_voicePlaybackQueue is not null)
        {
            var source = PaneId == AssistantIdentity.PaneId ? VoicePlaybackSource.Assistant : VoicePlaybackSource.Session;
            _voicePlaybackQueue.CompleteStream(source, PaneId);
        }
    }

    protected void ResetReadAloudCancellation()
    {
        OnReadAloudInvalidated();
        _readAloudTurn++;
        _readAloudCancelled = false;
    }

    protected void CancelReadAloud()
    {
        OnReadAloudInvalidated();
        _readAloudCancelled = true;
        _readAloudTurn++;
        _voicePlaybackQueue?.StopAll();
    }

    protected virtual void OnReadAloudInvalidated() { }

    // Starts a push-to-talk hold (KeyDown on the configured hotkey). Returns false — a no-op the
    // caller should not mark `Handled` for — when voice is off, unwired, or a hold is already in
    // progress (the underlying service's own key-repeat guard).
    public bool BeginVoiceHold()
    {
        if (!CanReceiveOperatorInput || !IsAudioAvailable || !VoiceEnabled || _voicePushToTalk is null)
        {
            return false;
        }

        // A push-to-talk hold means "listen to me now" — interrupt whatever read-aloud playback is
        // running (on this session or any other; the queue is one shared singleton, #35) so it never
        // talks over the dictation.
        _voicePlaybackQueue?.StopAll();

        var started = _voicePushToTalk.BeginHold();
        if (started)
        {
            _voiceOverlay?.SetPushToTalk(VoiceOverlayState.Listening);

            // AC-627: and open-mic steps aside for the length of the hold. Here because both the global and the
            // in-window F9 route come through this method; `??=` so a doubled hold cannot strand the first claim.
            _openMicSuspension ??= _openMicState?.SuspendForHold();
        }

        return started;
    }

    // No-op when voice was never wired (AC-557).
    public async Task EndVoiceHoldAsync()
    {
        if (_voicePushToTalk is null)
        {
            return;
        }

        // The key is up, so open-mic gets the microphone back — before the transcription, which on first use can
        // spend minutes downloading a model (AC-627).
        _openMicSuspension?.Dispose();
        _openMicSuspension = null;

        _voiceOverlay?.SetPushToTalk(VoiceOverlayState.Transcribing);

        // First use downloads the model and a GPU runtime before it can transcribe a word, and the pill said
        // "Transcribing…" throughout — for minutes. Subscribed only for this hold: the service is shared by
        // every session, so a lasting subscription would narrate one session's download into all of them.
        void OnPreparing(object? _, VoicePreparationProgress step) =>
            Dispatcher.UIThread.Post(() => HandleVoicePreparing(step));
        void OnPrepared(object? _, EventArgs __) =>
            Dispatcher.UIThread.Post(() => _voiceOverlay?.SetPushToTalk(VoiceOverlayState.Transcribing));

        _voicePushToTalk.Preparing += OnPreparing;
        _voicePushToTalk.Prepared += OnPrepared;
        try
        {
            var text = await _voicePushToTalk.EndHoldAsync();
            if (string.IsNullOrEmpty(text))
            {
                // The most common way this ends in nothing: a hold too short for the voice-activity detector to
                // find speech in, discarded correctly and until now silently.
                _ReportVoiceFailure("No speech heard — hold the key while you talk, then let go.");
                return;
            }

            OnOperatorVoiceTextReady(text);
            if (AutoSubmitAfterVoice)
            {
                OnVoiceSubmitRequested();
            }

            _voiceOverlay?.SetPushToTalk(null);
        }
        catch (Exception ex)
        {
            // Includes a release with no hold behind it: the service throws, and that used to land in a status
            // property nothing rendered. Caught rather than guarded against, because a hold this view model did not
            // start is still one somebody has to be told about.
            _ReportVoiceFailure($"Dictation failed — {ex.Message}");
        }
        finally
        {
            _voicePushToTalk.Preparing -= OnPreparing;
            _voicePushToTalk.Prepared -= OnPrepared;
        }
    }

    // Test seam: the UI-thread half of a preparation step. Sets the state as well as the words — it cannot be set
    // up front, because on every run after the first there is nothing to prepare and the pill should go straight
    // to its spinner.
    internal void HandleVoicePreparing(VoicePreparationProgress step) =>
        _voiceOverlay?.SetPushToTalk(VoiceOverlayState.Preparing, step.Description, step.Fraction);

    private void _ReportVoiceFailure(string message) =>
        _voiceOverlay?.ShowPushToTalkThenClear(VoiceOverlayState.Failed, message, VoiceFailureLinger);

    // Places only: whatever the text contains, it does not send.
    public void InjectText(string text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            OnVoiceTextReady(text);
        }
    }

    // Injects text into this session's input surface and submits it — what a self-driving embedded run (AC-152) uses
    // to hand its agent a work brief without a human turn, unlike `InjectText` which only places the text
    // for the operator to send. A blank text does nothing.
    public virtual void InjectAndSubmit(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        OnVoiceTextReady(text);
        OnVoiceSubmitRequested();
    }

    internal virtual Task<PromptSubmission> SubmitInjectedPromptAsync(Draft draft) =>
        Task.FromResult(PromptSubmission.Failed);

    private Draft? _promptHeldUntilReady;

    public bool HasPromptWaitingToBeDelivered => _promptHeldUntilReady is not null;

    // True means sent, false means held or queued, and null means the pane refused the prompt.
    public async Task<bool?> SubmitPromptWhenReadyAsync(string prompt, IReadOnlyList<byte[]>? images = null)
    {
        if (string.IsNullOrWhiteSpace(prompt) || IsClosing || _disposed || HasPromptWaitingToBeDelivered)
        {
            return null;
        }

        var draft = new Draft(prompt, images ?? [], null);
        if (CanTakeAPrompt)
        {
            return (await SubmitInjectedPromptAsync(draft)) switch
            {
                PromptSubmission.Sent => true,
                PromptSubmission.Queued => false,
                _ => null,
            };
        }

        if (SessionStatus == SessionStatus.Failed)
        {
            return null;
        }

        HoldPrompt(draft);
        return false;
    }

    protected void HoldPrompt(Draft draft) => _promptHeldUntilReady = draft;

    protected virtual void SubmitInjectedDraft(Draft draft) => InjectAndSubmit(draft.Text);

    protected void DeliverHeldPrompt()
    {
        if (_promptHeldUntilReady is not { } held || !CanTakeAPrompt)
        {
            return;
        }

        // Cleared before the send, not after: a delivery that throws must not leave the brief queued to be sent a
        // second time by the next readiness change.
        _promptHeldUntilReady = null;
        SubmitInjectedDraft(held);
    }

    // Injects an open-mic transcript into this session and submits it when `AutoSubmitAfterVoice`
    // is on — the finished-transcript half of `EndVoiceHoldAsync`, for the hands-free open-mic
    // path that produces text without a hold.
    public void InjectVoiceTranscript(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        OnOperatorVoiceTextReady(text);
        if (AutoSubmitAfterVoice)
        {
            OnVoiceSubmitRequested();
        }
    }

    // Keeps real operator dictation distinct from text injected by an agent or the host.
    protected virtual void OnOperatorVoiceTextReady(string text) => OnVoiceTextReady(text);

    // Injects text into this session kind's own input surface (chat input box or raw pty bytes).
    protected abstract void OnVoiceTextReady(string text);

    // Submits the just-injected transcript when `AutoSubmitAfterVoice` is on — the SDK
    // session sends its input box, the TTY session writes a trailing carriage return. Default no-op so
    // a session kind without a submit gesture simply leaves the text in place.
    protected virtual void OnVoiceSubmitRequested()
    {
    }

    // Hands a screenshot the operator just took (AC-220) to this session's own input surface, and says what happened:
    // `null` when it landed, otherwise a short reason to show them.
    public Task<string?> InjectScreenshotAsync(byte[] screenshotPng)
    {
        if (screenshotPng.Length == 0)
        {
            return Task.FromResult<string?>("The capture came back empty.");
        }

        return ScreenshotRefusalReason is { } refusal
            ? Task.FromResult<string?>(refusal)
            : OnScreenshotCapturedAsync(screenshotPng);
    }

    // Takes a captured screenshot into this session kind's input surface — only called once `ScreenshotRefusalReason`
    // has said it can.
    protected abstract Task<string?> OnScreenshotCapturedAsync(byte[] screenshotPng);

    // Why a screenshot cannot go into this session right now, or null when it can (AC-220). One sentence with
    // two readers: the hotkey path shows it as a toast, the composer's button disables itself and puts it in
    // its tooltip — so the button and the key can never disagree about what works.
    public string? ScreenshotRefusalReason => ScreenshotPlatformRefusal ?? ScreenshotKindRefusal;

    // Set by the cockpit when this platform has no screen capture at all, so a session that could otherwise
    // take one still says the truth. Null where capture works.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ScreenshotRefusalReason))]
    [NotifyPropertyChangedFor(nameof(CanCaptureScreenshot))]
    [NotifyPropertyChangedFor(nameof(ScreenshotTooltip))]
    private string? _screenshotPlatformRefusal;

    // Why this session *kind* cannot take one — a terminal cannot, whatever the platform does. Null when it can.
    protected virtual string? ScreenshotKindRefusal => null;

    // Runs the capture for this session, wired by the cockpit when the session is added. Null in the
    // design-time and unit-test graphs, where there is no picker to open — and the button disables itself.
    public Func<SessionPanelViewModel, Task>? ScreenshotCapture { get; set; }

    // Whether the composer's screenshot button does anything: something to run it, and nothing standing in the way.
    public bool CanCaptureScreenshot => ScreenshotCapture is not null && ScreenshotRefusalReason is null;

    // What the button says on hover — the refusal when there is one, so a disabled button explains itself instead of just being grey.
    public string ScreenshotTooltip => ScreenshotRefusalReason ?? "Take a screenshot into this session";

    // Opens the desktop's screenshot picker and attaches the result here. The button's command; the global hotkey takes the same path through the coordinator.
    [RelayCommand(CanExecute = nameof(CanCaptureScreenshot))]
    private Task CaptureScreenshotAsync() => ScreenshotCapture?.Invoke(this) ?? Task.CompletedTask;

    // Re-evaluates the button once the cockpit has handed this panel its capture — a plain setter, so nothing notifies on its own.
    internal void NotifyScreenshotWiringChanged() => _NotifyScreenshotAvailabilityChanged();

    // The driver settles its capabilities after start (screenshot availability, AC-893's Compact button), so both
    // follow from the capability itself rather than from whichever call site happens to set it first — covers
    // every ordering, including a session that starts already over threshold.
    partial void OnCapabilitiesChanged(SessionCapabilities value)
    {
        _NotifyScreenshotAvailabilityChanged();
        _RebuildWarnings();
    }

    private void _NotifyScreenshotAvailabilityChanged()
    {
        OnPropertyChanged(nameof(ScreenshotRefusalReason));
        OnPropertyChanged(nameof(CanCaptureScreenshot));
        OnPropertyChanged(nameof(ScreenshotTooltip));
        CaptureScreenshotCommand.NotifyCanExecuteChanged();
    }

    // Pushes a visual verify screenshot (AC-86) into this session as a real user turn — the text snapshot rides the
    // verify tool result instead, so this is only the image a tool result cannot carry.
    public abstract Task<bool> FeedVerifyResultAsync(string caption, byte[] screenshotPng);

    // Theme brush resource key for the status dot — resolved in the view via a converter. AC-1311: Failed shares
    // the waiting brush deliberately — it sits in the same needs-eyes-on-it class as NeedsAttention (see
    // `RequestsAttention`), and that grouping is the point: a crashed session must stand out, not read as idle.
    public string SessionStatusBrushKey => BrushKeyOf(SessionStatus);

    internal static string BrushKeyOf(SessionStatus status) => status switch
    {
        SessionStatus.Busy => "CockpitStatusBusyBrush",
        SessionStatus.WorkingBackground => "CockpitStatusBackgroundBrush",
        SessionStatus.NeedsAttention or SessionStatus.Failed => "CockpitStatusWaitingBrush",
        SessionStatus.Done => "CockpitStatusDoneBrush",
        _ => "CockpitTextFaintBrush",
    };

    // Needs eyes on it: stuck waiting on the operator, a crashed turn (AC-1311), or a consent prompt is open
    // (AC-444 #2) — the rail's sort order and the status dot. `SessionWatcher`'s own `needs-attention` probe
    // stays narrower than this; see its comment for why.
    public bool RequestsAttention =>
        SessionStatus is SessionStatus.NeedsAttention or SessionStatus.Failed || PendingConsent is not null;

    // Sort key for the focus-rail's tile order (AC-444 #2): attention-needing sessions first, then the
    // sidebar's own order. A single int rather than two separate comparisons — `Controls.SessionTilePanel`
    // reads this off a plain attached property and stays unaware of what `SessionPanelViewModel` even is.
    public int RailSortKey => (RequestsAttention ? 0 : 1) * 1_000_000 + SidebarIndex;

    // Keeps the derived status label/brush in sync whenever `SessionStatus` changes, and
    // records the moment as this session's last activity so the cockpit can tell how long it has been quiet.
    private void OnSessionStatusChanged(SessionStatus value)
    {
        LastActivityUtc = DateTimeOffset.UtcNow;
        OnPropertyChanged(nameof(SessionStatusLabel));
        OnPropertyChanged(nameof(SimpleStatusLabel));
        OnPropertyChanged(nameof(SessionStatusBrushKey));
        OnPropertyChanged(nameof(RequiresCloseConfirmation));
        OnPropertyChanged(nameof(RequestsAttention));
        OnPropertyChanged(nameof(RailSortKey));
        if (UsagePillVisibleFields.Contains(UsagePillField.CacheTemperature))
        {
            RebuildUsagePillItems();
        }

        DeliverHeldPrompt();
    }

    partial void OnPendingConsentChanged(ConsentPromptViewModel? value)
    {
        OnPropertyChanged(nameof(RequestsAttention));
        OnPropertyChanged(nameof(RailSortKey));
        OnPropertyChanged(nameof(HasInlineConsent));
        OnConsentCardChanged();
        DeliverHeldPrompt();
    }

    // AC-1715: for a pane whose transcript names the call a card belongs to.
    protected virtual void OnConsentCardChanged()
    {
    }

    partial void OnSidebarIndexChanged(int value) => OnPropertyChanged(nameof(RailSortKey));

    // What owns this pane's place in the DI container, handed over by whoever resolved it: a pane resolved straight
    // from the root provider stays rooted there — transcript and all — for the run however carefully it was closed,
    // and one resolved into a scope of its own takes that scope with it here instead (AC-787).
    private IAsyncDisposable? _lifetimeScope;
    private bool _disposed;
    internal bool IsClosing { get; set; }

    public void OwnLifetimeScope(IAsyncDisposable scope) => _lifetimeScope = scope;

    public async ValueTask DisposeAsync()
    {
        ReturnToParentCommand.Execute(null);
        // Disposing the scope below disposes what it handed out, which is this pane again — and the close paths in
        // CockpitViewModel are not the only caller either.
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cacheClock?.Stop();
        OnReadAloudInvalidated();

        if (_voicePlaybackQueue is not null && _playbackStoppedHandler is not null)
        {
            _voicePlaybackQueue.PlaybackStopped -= _playbackStoppedHandler;
            _playbackStoppedHandler = null;
        }

        if (_heavyRuns is not null)
        {
            _heavyRuns.Changed -= _OnHeavyRunsChanged;
        }

        // Closing a session that is reading responses aloud must silence it too — otherwise its queued and in-flight
        // utterances keep playing after the panel is gone.
        if (ReadResponsesAloud)
        {
            _voicePlaybackQueue?.StopAll();
        }

        // The scheduler is one singleton for the whole run: a panel that stays subscribed after it closes keeps
        // itself alive for as long as the cockpit is open, one leaked panel per closed session.
        Resumes = null;

        await DisposeCoreAsync();

        if (_lifetimeScope is { } scope)
        {
            _lifetimeScope = null;
            await scope.DisposeAsync();
        }
    }

    // Kind-specific teardown (kill the CLI process, stop the transcript tailer), run after read-aloud is silenced.
    protected abstract ValueTask DisposeCoreAsync();
}
