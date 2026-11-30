using Cockpit.Core.Abstractions.Voice;
using Cockpit.Core.Sessions;

namespace Cockpit.Core.Abstractions.Sessions;

/// <summary>
/// One live session pane, SDK or TTY, as the backend reaches it without a view model (AC-1373).
/// Reads may come from any thread; whoever supplies the handle marshals whatever needs its own thread.
/// </summary>
public interface ISessionHandle
{
    IReadOnlyList<string>? McpServersOverride => null;

    /// <summary>
    /// The active SDK tool's full label and elapsed-state text; terminal panes have no tool stream.
    /// </summary>
    Task<(string Activity, string ActivityAge)> ReadActivityAsync() =>
        Task.FromResult((string.Empty, string.Empty));
    /// <summary>
    /// The session's turn-time control, when this handle owns one.
    /// </summary>
    ISessionControl? Control => null;

    /// <summary>
    /// Runs an operation against the session control on the thread its owner requires; false when no control exists.
    /// </summary>
    async Task<bool> UseControlAsync(Func<ISessionControl, Task> use)
    {
        ArgumentNullException.ThrowIfNull(use);
        if (Control is not { } control)
        {
            return false;
        }

        await use(control).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The pane id, the key everything else about a session is filed under.
    /// </summary>
    string PaneId { get; }

    /// <summary>
    /// The name the operator sees for this session.
    /// </summary>
    string Title { get; }

    /// <summary>
    /// The workspace (desk) the pane sits on.
    /// </summary>
    string WorkspaceId { get; }

    /// <summary>
    /// The desk the pane counts as sitting on: its own <see cref="WorkspaceId"/>, else the first Sessions desk (AC-543).
    /// Null for a pane that belongs to no desk.
    /// </summary>
    string? PlacedWorkspaceId { get; }

    /// <summary>
    /// The directory the session works in, or null when it has none yet.
    /// </summary>
    string? WorkingDirectory { get; }

    /// <summary>
    /// The branch of the worktree the cockpit made for this session, or null.
    /// </summary>
    string? WorktreeBranch { get; }

    /// <summary>
    /// The label of the profile the session runs under.
    /// </summary>
    string? ActiveProfileLabel { get; }

    Cockpit.Core.Profiles.SessionProfile? ActiveProfile => null;

    /// <summary>
    /// The project the session was started for, or null when it has none.
    /// </summary>
    string? ProjectId => null;

    /// <summary>
    /// The plugin provider the session runs on, null for a plain terminal or a handle that cannot tell (AC-2024).
    /// </summary>
    string? ProviderId => null;

    SessionContextUsage ContextUsage => default;

    SessionContextGuard? ReadContextGuard() => null;

    /// <summary>
    /// True when the assistant started this session rather than the operator (AC-1300); what AC-1706's stall nudge is limited to.
    /// </summary>
    bool StartedByTheAssistant => false;

    /// <summary>
    /// The run a plugin embedded this session for (<c>EmbeddedSessionRequest.RunId</c>), or null.
    /// </summary>
    string? RunId => null;

    /// <summary>
    /// True for a plain shell pane, which has no agent behind it.
    /// </summary>
    bool IsTerminal { get; }

    /// <summary>
    /// True for a pane a plugin embeds in its own surface (an Autopilot step, say), which the session grid never lists.
    /// </summary>
    bool IsEmbedded { get; }

    /// <summary>
    /// The coarse lifecycle state the sidebar dot shows.
    /// </summary>
    SessionStatus SessionStatus { get; }

    /// <summary>
    /// What the session last said it is working on; empty when nothing was set.
    /// </summary>
    string Statusline { get; }

    /// <summary>
    /// Whether a prompt sent now would be taken rather than refused.
    /// </summary>
    bool CanTakeAPrompt { get; }

    /// <summary>
    /// Whether the session's own next turn carries its agent inbox.
    /// </summary>
    bool DeliversInboxAtTurnStart { get; }

    /// <summary>
    /// Whether a prompt is held until the session is ready to take it.
    /// </summary>
    bool HasPromptWaitingToBeDelivered { get; }

    /// <summary>
    /// Whether a shell the session backgrounded is still running; asked where the session keeps its task list.
    /// </summary>
    Task<bool> HasOutstandingBackgroundShellsAsync();

    /// <summary>
    /// Whether a consent banner is waiting for the operator on this pane.
    /// </summary>
    bool HasPendingConsent { get; }

    /// <summary>
    /// The number of live processes in the session's tree.
    /// </summary>
    int ProcessCount { get; }

    /// <summary>
    /// The CPU the session's process tree uses, in percent.
    /// </summary>
    double ProcessCpuPercent { get; }

    /// <summary>
    /// The memory the session's process tree uses, in bytes.
    /// </summary>
    long ProcessMemoryBytes { get; }

    /// <summary>
    /// The processes the session left running after the work that started them ended.
    /// </summary>
    int AbandonedProcessCount { get; }

    /// <summary>
    /// The last <paramref name="count"/> transcript rows, oldest first, with the total the transcript holds.
    /// Empty for a plain terminal, which has no agent to have written anything.
    /// </summary>
    Task<SessionTranscriptSlice> ReadTranscriptAsync(int count);

    /// <summary>
    /// The tail of the transcript prefix strictly before its global row index; TotalEntries is the prefix length.
    /// </summary>
    async Task<SessionTranscriptSlice> ReadTranscriptBeforeAsync(int before, int count)
    {
        SessionTranscriptSlice transcript = await ReadTranscriptAsync(int.MaxValue).ConfigureAwait(false);
        int end = Math.Clamp(before, 0, transcript.TotalEntries);
        int first = transcript.TotalEntries - transcript.Entries.Count;
        return new SessionTranscriptSlice(
            [.. transcript.Entries.Take(Math.Max(0, end - first)).TakeLast(count)], end);
    }

    /// <summary>
    /// The host-owned transcript rows with the event-log seq <paramref name="lastSeq"/> gives in the same instant, so a reader following the log after it gets each later upsert once (AC-1388).
    /// Null for a handle whose session keeps no host-owned transcript.
    /// </summary>
    Task<SessionRowSnapshot?> ReadRowsAtAsync(Func<long> lastSeq) => Task.FromResult<SessionRowSnapshot?>(null);

    /// <summary>
    /// Whether this session has a record <see cref="ReadTranscriptAsync"/> can read back at all — a route, not
    /// content (AC-294). False for a plain terminal, for a provider that records nothing readable, and before a
    /// TTY session's pty is up; true for a session that has a route and has simply written nothing to it yet.
    /// </summary>
    bool HasReadableTranscript { get; }

    /// <summary>
    /// Sends <paramref name="prompt"/> as the operator's next message; false when the session cannot take it.
    /// </summary>
    Task<bool> SendPromptAsync(string prompt);

    /// <summary>
    /// Submits <paramref name="prompt"/> now (true) or holds it until the session is ready (false), in the same step
    /// as checking that no earlier prompt is still held; null accepts nothing when one is held or input is refused.
    /// </summary>
    Task<bool?> SubmitPromptWhenReadyAsync(string prompt);

    /// <summary>
    /// Records <paramref name="branch"/> as the branch of the worktree this session now owns (AC-719).
    /// </summary>
    Task SetWorktreeBranchAsync(string? branch);

    /// <summary>
    /// Answers the pending permission prompt for <paramref name="toolUseId"/>; false when no such prompt is open.
    /// <paramref name="forSession"/> (AC-1476) also stops prompting for that tool with that exact input for the
    /// rest of the session, and only means something on an allow.
    /// </summary>
    Task<bool> RespondToPermissionByIdAsync(string toolUseId, bool allow, bool forSession = false);

    /// <summary>Answers only this exact pending permission revision, atomically with the desktop answer.</summary>
    Task<bool> RespondToPermissionRevisionAsync(SessionPendingPermission expected, bool allow,
        OperatorDecisionOrigin origin = OperatorDecisionOrigin.Desktop) => Task.FromResult(false);

    /// <summary>
    /// Answers a pending structured question once; false when this handle cannot answer it.
    /// </summary>
    Task<bool> RespondToPermissionWithAnswersAsync(string toolUseId, bool allow, string answersJson) => Task.FromResult(false);

    /// <summary>
    /// Hands a verify render back to the session as its next input; false when the session cannot take it.
    /// </summary>
    Task<bool> FeedVerifyResultAsync(string caption, byte[] screenshotPng);

    /// <summary>
    /// Every Allow/Deny question this session is stopped on right now (AC-1324); empty for a TTY session or a
    /// plain terminal, which have no tool-permission rows of their own.
    /// </summary>
    Task<IReadOnlyList<SessionPendingPermission>> ReadPendingPermissionsAsync();

    /// <summary>
    /// Sets what the session says it is working on; true when a live pane took it (AC-13).
    /// </summary>
    Task<bool> SetStatuslineAsync(string statusline);

    /// <summary>
    /// Proposes <paramref name="name"/> as the session's name; false when the operator already named it on
    /// purpose, which leaves the existing name standing (AC-310).
    /// </summary>
    Task<bool> SuggestNameAsync(string name);

    /// <summary>
    /// Names the session <paramref name="name"/> as a name somebody chose, which a later suggestion leaves standing;
    /// true when a live pane took it (AC-1392). Defaults to <see cref="SuggestNameAsync"/> for a handle without that notion.
    /// </summary>
    Task<bool> SetNameAsync(string name) => SuggestNameAsync(name);

    /// <summary>
    /// Types <paramref name="text"/> into the session's input and submits it, as dictation does; true when a live pane
    /// took it (AC-1392). Defaults to <see cref="SendPromptAsync"/> for a handle with no input of its own.
    /// </summary>
    Task<bool> InjectAndSubmitAsync(string text) => SendPromptAsync(text);

    /// <summary>
    /// Whether this session takes images with a message (AC-2265), as the composer's paste button decides. False by
    /// default: a TTY session, a plain terminal and a remote handle have no host-owned turn to put an image in.
    /// </summary>
    bool AcceptsImages => false;

    /// <summary>
    /// Submits <paramref name="text"/> with <paramref name="pngImages"/> as one operator message, queued behind a turn in
    /// flight like a typed one, and apart from whatever the operator has pending in the composer (AC-2265). True when a
    /// live session took it; false by default, and whenever <see cref="AcceptsImages"/> is false.
    /// </summary>
    Task<bool> SubmitWithImagesAsync(string text, IReadOnlyList<byte[]> pngImages) => Task.FromResult(false);

    /// <summary>
    /// Places <paramref name="text"/> in the session's input without submitting it, for the operator to edit or send
    /// (AC-1399); true when a live pane took it. False by default: a handle with no input of its own has nowhere to put it.
    /// </summary>
    Task<bool> InsertTextAsync(string text) => Task.FromResult(false);

    /// <summary>
    /// The three fields a wake decision reads as one instant, not as three separate moments a consent banner or a
    /// turn starting could fall between (AC-1374). Use this, not the individual properties, wherever a decision
    /// chains more than one of them.
    /// </summary>
    Task<SessionWakeState> ReadWakeStateAsync();

    /// <summary>
    /// Raised when a transcript row is added or changed, carrying the sequence number the upsert was stamped with (AC-1386).
    /// Never raised by a handle whose session keeps no host-owned transcript, such as a TTY pane or a plain terminal.
    /// </summary>
    event Action<TranscriptRowUpsert>? RowUpserted
    {
        add
        {
        }

        remove
        {
        }
    }

    /// <summary>
    /// Raised for each chunk of text the session produces for the operator: a top-level reply or a top-level tool's
    /// output (AC-1415). Raised outside the handle's own lock, on whichever thread produced it.
    /// </summary>
    event Action<string>? OutputTextProduced
    {
        add
        {
        }

        remove
        {
        }
    }

    /// <summary>
    /// Raised when the session's agent completes a top-level tool call, its name and input coupled with its result
    /// (AC-1415). Never raised by a plain terminal.
    /// </summary>
    event Action<SessionToolCall>? ToolActivityProduced
    {
        add
        {
        }

        remove
        {
        }
    }

    /// <summary>
    /// The images the message that started the current turn carried (AC-1415); empty when it carried none or no turn runs.
    /// </summary>
    IReadOnlyList<ImageAttachment> CurrentTurnImages => [];

    /// <summary>
    /// The status, outstanding tool calls, background tasks, usage and connection the session's events folded to
    /// (AC-1437); <see cref="SessionLiveState.None"/> for a handle whose session keeps no host-owned fold.
    /// </summary>
    SessionLiveState LiveState => SessionLiveState.None;

    /// <summary>
    /// Raised with the new <see cref="LiveState"/> whenever it changes (AC-1437), outside the handle's own lock.
    /// A TTY pane raises it for its status only (AC-1717); a plain terminal never does.
    /// </summary>
    event Action<SessionLiveState>? LiveStateChanged
    {
        add
        {
        }

        remove
        {
        }
    }

    /// <summary>
    /// Raised when a turn ends, completed or broken off by a session error (AC-1437), outside the handle's own lock.
    /// </summary>
    event Action<SessionTurnEnd>? TurnEnded
    {
        add
        {
        }

        remove
        {
        }
    }

    /// <summary>
    /// Raised when the operator sends a prompt or answers a permission or a question card (AC-1717). Carries no content.
    /// </summary>
    event Action<SessionOperatorAction>? OperatorActed
    {
        add
        {
        }

        remove
        {
        }
    }

    /// <summary>
    /// Raised for every tool call or tool result, a sub-agent's included: the session doing real work (AC-215, AC-1437).
    /// </summary>
    event Action? ToolProgressed
    {
        add
        {
        }

        remove
        {
        }
    }

    /// <summary>
    /// Raised when the provider gives its own verdict on one background task (AC-1057, AC-1437).
    /// </summary>
    event Action<SessionBackgroundTaskNotice>? BackgroundTaskNotified
    {
        add
        {
        }

        remove
        {
        }
    }
}

// AC-1388: a pane's rows as they stood at log seq `Seq`; every upsert after it has a higher seq.
public sealed record SessionRowSnapshot(IReadOnlyList<TranscriptSnapshotEntry> Rows, long Seq);

// AC-1415: one completed top-level tool call, as ISessionHandle.ToolActivityProduced reports it.
public sealed record SessionToolCall(string PaneId, string ToolName, string InputJson, string ResultContent, bool IsError);

// AC-1324: one open Allow/Deny question on a session, as its own handle reports it — the same shape
// IAssistantReadGateway's AssistantPendingPermission carries minus the pane id, which the caller already has.
public sealed record SessionPendingPermission(string ToolUseId, string ToolName, string InputJson, DateTimeOffset SinceUtc);

// AC-1374: HasPendingConsent, SessionStatus and CanTakeAPrompt, read together — see ISessionHandle.ReadWakeStateAsync.
// AC-2005: TypesIntoATerminal says a prompt is typed into a TUI's own input; OperatorIsTyping that a person is using it.
public sealed record SessionWakeState(
    bool HasPendingConsent,
    SessionStatus SessionStatus,
    bool CanTakeAPrompt,
    bool TypesIntoATerminal = false,
    bool OperatorIsTyping = false);
