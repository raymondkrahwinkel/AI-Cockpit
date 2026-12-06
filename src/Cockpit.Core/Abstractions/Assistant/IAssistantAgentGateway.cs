namespace Cockpit.Core.Abstractions.Assistant;

/// <summary>
/// The host-side spawn service (AC-545): the one place a session is started, stopped or a desk created on an agent's
/// behalf. Every method takes a <see cref="SpawnTarget"/>, buildable only through its two named doors, never deriving/
/// defaulting a workspace, and never throws for a tellable outcome — comes back as a result with a reason instead.
/// </summary>
public interface IAssistantAgentGateway
{
    /// <summary>
    /// Reads a local session's current MCP set, including its manager and server availability.
    /// </summary>
    Task<SessionMcpSetResult> GetSessionMcpSetAsync(string paneId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SessionMcpSetResult(false, null, [], "Session MCP management is unavailable."));

    /// <summary>
    /// Changes a local set; the operator may add unless the assistant manages the set.
    /// </summary>
    Task<SessionMcpSetResult> ChangeSessionMcpServerAsync(string paneId, string name, bool add, bool byOperator = false, CancellationToken cancellationToken = default) =>
        Task.FromResult(new SessionMcpSetResult(false, null, [], "Session MCP management is unavailable."));

    /// <summary>
    /// Starts a session on <paramref name="request"/>'s profile and places it on the target's desk as an ordinary
    /// pane, with its own consents and transcript. The desk is <em>not</em> activated: a spawn elsewhere must leave
    /// the operator where they are, since work is often set up on another desk precisely so it does not interrupt.
    /// </summary>
    Task<AgentSpawnResult> SpawnAsync(AgentSpawnRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Closes the session on <paramref name="paneId"/>, whichever desk it is on. Refuses a pane that is not an agent
    /// session, one that does not exist, and the assistant's own. <paramref name="caller"/> defaults to the assistant
    /// (only caller until AC-795 gave a paired controller its own tools) — logging a stop from elsewhere as the assistant reads plausibly and is wrong.
    /// </summary>
    Task<AgentStopResult> StopAsync(
        string paneId,
        SpawnCaller caller = SpawnCaller.Assistant,
        string? callerPaneId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Renames the session on <paramref name="paneId"/> — the title in its header and sidebar row — exactly as an
    /// inline rename does, so it counts as a name somebody chose rather than one a later suggestion may replace.
    /// Refuses what <see cref="StopAsync"/> refuses: a pane not there, one inside a workspace's own surface, the assistant's own.
    /// </summary>
    Task<AssistantRenameResult> RenameSessionAsync(string paneId, string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Renames the workspace on <paramref name="workspaceId"/> — the tab label the operator reads — and persists it.
    /// The desk is not activated: renaming one is not the same as walking to it.
    /// </summary>
    Task<AssistantRenameResult> RenameWorkspaceAsync(string workspaceId, string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every workspace the cockpit has open, so a spoken name ("the Cockpit desk") can be turned into the id a
    /// spawn needs. Includes desks with nothing running on them, which is the half a session roster cannot show.
    /// </summary>
    Task<IReadOnlyList<AssistantWorkspaceRow>> ListWorkspacesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The profiles a spawn may name, with the provider and model each runs on. A spawn's profile is required and
    /// never defaulted, so without this the assistant's only way to learn the labels was guessing and reading the
    /// refusal. Asking "which profile?" is right; reciting all of them when the operator already said "a Claude one" is not.
    /// </summary>
    Task<IReadOnlyList<AssistantProfileRow>> ListProfilesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a Sessions workspace called <paramref name="name"/> and returns it. Unlike a spawn, this one does
    /// bring the operator to the new desk: asking for a workspace to be made is asking to be shown it, and there
    /// is nothing on it yet to interrupt.
    /// </summary>
    Task<AssistantWorkspaceRow?> CreateWorkspaceAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Closes the workspace on <paramref name="workspaceId"/> — counterpart of <see cref="CreateWorkspaceAsync"/>.
    /// Refuses while anything is on it, the same guarantee as the ✕'s confirmation dialog (sessions stopped one at
    /// a time, never swept up) since no dialog can be shown here. Also refuses the last desk and projects overview.
    /// </summary>
    Task<WorkspaceRemovalResult> RemoveWorkspaceAsync(string workspaceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts a message in the inbox of the agent session on <paramref name="paneId"/> — the same inbox
    /// <c>notify</c> delivers into, read via <c>read_inbox</c>/turn-start delivery. Reaches every desk, unlike
    /// <c>notify</c> (own desk only), since the assistant sits on no desk at all (AC-544/AC-545); its own door. Nothing is woken; delivery just waits.
    /// </summary>
    Task<AgentMessageResult> SendMessageAsync(string paneId, string kind, string body, CancellationToken cancellationToken = default);

    /// <summary>
    /// Submits <paramref name="prompt"/> as a turn on <paramref name="paneId"/> — goes in <em>and</em> is sent,
    /// unlike a message. Refuses what <see cref="StopAsync"/> refuses. A just-started session holds the turn
    /// instead of dropping it — <see cref="AgentPromptResult.Delivered"/> says which happened, never true for a wait.
    /// </summary>
    Task<AgentPromptResult> SendPromptAsync(string paneId, string prompt, CancellationToken cancellationToken = default);

    /// <summary>
    /// Arms the host-side session watcher (AC-640) on <paramref name="paneId"/> for one or more of the five event kinds,
    /// so the assistant is told when a session finishes, stalls, disappears or prints something it asked about, instead
    /// of polling <c>list_sessions</c>. Per pane, not automatic like <c>CiWatcher</c>. Refuses a dead pane, <c>stuck</c>/<c>pattern</c> with no transcript, or an invalid regex.
    /// </summary>
    Task<AssistantWatchResult> WatchSessionAsync(
        string paneId,
        IReadOnlyList<string>? events,
        int? afterMinutes = null,
        string? pattern = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Disarms the watch on <paramref name="paneId"/>. True when one was armed; false says there was nothing to
    /// stop, worth reporting rather than dressing up as a stop that happened. A pane the watcher itself finds gone
    /// disarms on its own, so this is for the ordinary case — stopping a session, or losing interest in one armed.
    /// </summary>
    Task<bool> UnwatchSessionAsync(string paneId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Re-owns the worktree at <paramref name="path"/> — currently the assistant's own — onto
    /// <paramref name="paneId"/> (AC-719 ronde B). Refuses when the worktree is not the assistant's, or when
    /// <paramref name="paneId"/> names no running agent session or the assistant itself.
    /// </summary>
    Task<WorktreeHandoverResult> HandoverWorktreeAsync(string path, string paneId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Turns a shared project <c>list_shared_projects</c> offered into an ordinary local project (AC-798), through
    /// the same route the "Add to my projects…" dialog runs, never a direct write to the project store. Three things
    /// never default — local folder, profile, one local reference per resource row — refused with the question when missing. Does not clone; the folder must exist.
    /// </summary>
    Task<AssistantProjectBindResult> BindSharedProjectAsync(
        string sharedProjectId,
        string sourceDirectory,
        string profileLabel,
        IReadOnlyList<string>? resourceReferences = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a brand-new local project (AC-799), not bound to any shared definition unlike <see cref="BindSharedProjectAsync"/>.
    /// A name matching one a connection already shares is refused (use that door instead). Null leaves each optional field
    /// to its default (no folder/profile/prompt/category, MCP servers all ticked, no worktree isolation); <paramref name="sourceDirectory"/> must exist when given.
    /// </summary>
    Task<AssistantProjectCreateResult> CreateProjectAsync(
        string name,
        string? description = null,
        string? sourceDirectory = null,
        string? defaultProfileLabel = null,
        string? behaviorPrompt = null,
        bool isolateInWorktreeByDefault = false,
        IReadOnlyList<string>? enabledMcpServerNames = null,
        string? category = null,
        IReadOnlyDictionary<string, string>? pluginFields = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The current values of the fields <see cref="UpdateProjectAsync"/> can change, for building a before/after
    /// consent card ahead of the call — null when <paramref name="projectId"/> names no project.
    /// </summary>
    Task<AssistantProjectSnapshot?> GetProjectSnapshotAsync(string projectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes named fields on an existing project (AC-1059), plus <paramref name="gitUrl"/>/<paramref name="memoryRef"/>
    /// which <see cref="CreateProjectAsync"/> cannot set at all. A null parameter leaves that field exactly as
    /// stored, the same "only the keys you name change" contract <c>start_agent</c>'s <c>options</c> carries; an
    /// empty string clears a text field, and <paramref name="pluginFields"/> upserts by key rather than replacing
    /// the whole map. An unknown <paramref name="projectId"/> is refused rather than throwing.
    /// </summary>
    Task<AssistantProjectUpdateResult> UpdateProjectAsync(
        string projectId,
        string? name = null,
        string? description = null,
        string? sourceDirectory = null,
        string? defaultProfileLabel = null,
        string? behaviorPrompt = null,
        bool? isolateInWorktreeByDefault = null,
        IReadOnlyList<string>? enabledMcpServerNames = null,
        string? category = null,
        IReadOnlyDictionary<string, string>? pluginFields = null,
        string? gitUrl = null,
        string? memoryRef = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Puts a clarifying question to the operator as a card in the assistant's own chat window (AC-955): radio
    /// buttons (<paramref name="multiSelect"/> false) or checkboxes, plus an optional "Other, namely…" row. Returns
    /// as soon as shown — the card sits until the UI's <c>SubmitQuestionAnswersCommand</c> resolves it, which this cannot await.
    /// </summary>
    Task<AskStructuredQuestionResult> AskStructuredQuestionAsync(
        string question,
        IReadOnlyList<(string Label, string? Description)> options,
        bool multiSelect,
        bool allowOther,
        string? header,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The same card, filed under <paramref name="projectIds"/> in the assistant's threads (voorstel § 9.4): it waits
    /// once in Questions for you and in each of their threads. A gateway without threads shows it unfiled.
    /// </summary>
    Task<AskStructuredQuestionResult> AskStructuredQuestionAsync(
        string question,
        IReadOnlyList<(string Label, string? Description)> options,
        bool multiSelect,
        bool allowOther,
        string? header,
        IReadOnlyList<string> projectIds,
        CancellationToken cancellationToken = default) =>
        AskStructuredQuestionAsync(question, options, multiSelect, allowOther, header, cancellationToken);

    /// <summary>
    /// The assistant's question cards still waiting on the operator, oldest first (list_open_questions, AC-1937).
    /// </summary>
    Task<IReadOnlyList<AssistantOpenQuestion>> ListOpenQuestionsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AssistantOpenQuestion>>([]);

    /// <summary>
    /// Closes an open question card without an answer from it (resolve_structured_question, AC-1937): it leaves
    /// Questions for you and keeps its place in the conversation with <paramref name="status"/> and <paramref name="note"/>.
    /// </summary>
    Task<AssistantThreadResult> ResolveQuestionAsync(string questionId, string status, string? note, CancellationToken cancellationToken = default) =>
        Task.FromResult(AssistantThreadResult.Unavailable);

    /// <summary>
    /// Files the rest of the current turn under <paramref name="projectIds"/> (set_thread, § 9.4); empty is General.
    /// </summary>
    Task<AssistantThreadResult> SetThreadAsync(IReadOnlyList<string> projectIds, CancellationToken cancellationToken = default) =>
        Task.FromResult(AssistantThreadResult.Unavailable);

    /// <summary>
    /// Splits the operator's last prompt over projects by quoting each part (tag_prompt, § 9.4).
    /// </summary>
    Task<AssistantThreadResult> TagPromptAsync(
        IReadOnlyList<(string ProjectId, string Quote)> parts, CancellationToken cancellationToken = default) =>
        Task.FromResult(AssistantThreadResult.Unavailable);

    /// <summary>
    /// Every project thread in the assistant's conversation, open or closed, with what speaks for closing it (list_threads).
    /// </summary>
    Task<IReadOnlyList<AssistantThreadInfo>> ListThreadsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<AssistantThreadInfo>>([]);

    /// <summary>
    /// Why the thread of <paramref name="projectId"/> cannot close right now, or null when it can — asked before the
    /// operator is, so a close that would be refused anyway never raises a card.
    /// </summary>
    Task<string?> WhyThreadCannotCloseAsync(string projectId, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(AssistantThreadResult.Unavailable.Note);

    /// <summary>
    /// Closes a project's thread: it leaves the rail, its rows stay (close_thread, after the operator's approval).
    /// </summary>
    Task<AssistantThreadResult> CloseThreadAsync(string projectId, CancellationToken cancellationToken = default) =>
        Task.FromResult(AssistantThreadResult.Unavailable);

    /// <summary>
    /// Brings a closed thread back to the rail (reopen_thread).
    /// </summary>
    Task<AssistantThreadResult> ReopenThreadAsync(string projectId, CancellationToken cancellationToken = default) =>
        Task.FromResult(AssistantThreadResult.Unavailable);

    /// <summary>
    /// Puts one row in the conversation suggesting the operator close these threads (suggest_closing_threads).
    /// </summary>
    Task<AssistantThreadResult> SuggestClosingThreadsAsync(IReadOnlyList<string> projectIds, CancellationToken cancellationToken = default) =>
        Task.FromResult(AssistantThreadResult.Unavailable);

    /// <summary>
    /// Opens <paramref name="url"/> in the operator's default browser (AC-587) — exists only because
    /// <c>Cockpit.Infrastructure</c>, where <c>open_url</c> lives, cannot reference <c>Cockpit.App</c> to reach
    /// <c>ExternalLink</c>. Refuses a non-absolute <c>http</c>/<c>https</c> address, same rule as <c>ExternalLink.TryParseWebAddress</c>.
    /// </summary>
    Task<OpenUrlResult> OpenUrlAsync(string url, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks a request from the <c>clear_conversation</c> tool (AC-1261) to clear the assistant's own conversation
    /// once its current turn ends — exists for the same reason <see cref="OpenUrlAsync"/> does: the host that owns
    /// the assistant's session lives in <c>Cockpit.App</c>, which <c>Cockpit.Infrastructure</c> cannot reference.
    /// Never clears immediately; see <c>AssistantSessionHost.RequestConversationClear</c> for the gate.
    /// </summary>
    /// <remarks>
    /// Default-implemented so the test doubles of this interface that never clear a conversation stay as they are.
    /// </remarks>
    Task<ClearConversationResult> RequestConversationClearAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(ClearConversationResult.Refused("Clearing the conversation is not available here."));

    /// <summary>
    /// AC-1324: resolves the Allow/Deny row <paramref name="toolUseId"/> on session <paramref name="paneId"/> the
    /// way the operator's own click does — the click just came from the controller's screen. False when that row
    /// is not open (any more), in which case nothing was done. Never called for the assistant's own decisions:
    /// the assistant does not answer permissions, its operator does.
    /// </summary>
    /// <remarks>
    /// Default-implemented so the test doubles of this interface that never answer a permission stay as they are.
    /// </remarks>
    Task<bool> RespondToPermissionAsync(string paneId, string toolUseId, bool allow, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    /// <summary>
    /// AC-1476: allows the open row and stops asking for the same tool with the same input for the rest of the
    /// session. False when the row is not open, as above.
    /// </summary>
    Task<bool> RespondToPermissionForSessionAsync(string paneId, string toolUseId, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);
}

// AC-1261: what came of a clear_conversation request. AlreadyQueued distinguishes a fresh request from a second
// call finding one already queued (idempotent), so the tool can report the difference rather than always saying
// the same thing.
public sealed record ClearConversationResult(bool Ok, bool AlreadyQueued, string? Error)
{
    public static ClearConversationResult Requested(bool alreadyQueued) => new(true, alreadyQueued, null);

    public static ClearConversationResult Refused(string error) => new(false, false, error);
}

// AC-1013: What came of binding a shared project (AC-798) — a refusal is a sentence the assistant says, not an
// exception it fails on. SourceName/SourceDirectory are echoed back so the confirmation names where it came from.
public sealed record AssistantProjectBindResult(
    bool Ok, string? ProjectId, string? Name, string? SourceName, string? SourceDirectory, string? Error)
{
    public static AssistantProjectBindResult Bound(string projectId, string name, string sourceName, string? sourceDirectory) =>
        new(true, projectId, name, sourceName, sourceDirectory, null);

    public static AssistantProjectBindResult Refused(string error) => new(false, null, null, null, null, error);
}

// What came of creating a project (AC-799). Same shape and same reason as `AgentStopResult` — a refusal is a
// sentence the assistant says, not an exception it fails on.
public sealed record AssistantProjectCreateResult(bool Ok, string? ProjectId, string? Name, string? Error)
{
    public static AssistantProjectCreateResult Created(string projectId, string name) => new(true, projectId, name, null);

    public static AssistantProjectCreateResult Refused(string error) => new(false, null, null, error);
}

// AC-1059: a project's current values, for the before/after consent card `update_project` raises ahead of
// changing anything — every field that tool can change, including GitUrl/MemoryRef, which `CreateProjectAsync`
// itself still cannot set.
public sealed record AssistantProjectSnapshot(
    string Id,
    string Name,
    string? Description,
    string? SourceDirectory,
    string? DefaultProfileLabel,
    string? BehaviorPrompt,
    bool IsolateInWorktreeByDefault,
    IReadOnlyList<string>? EnabledMcpServerNames,
    string? Category,
    IReadOnlyDictionary<string, string> PluginFields,
    string? GitUrl,
    string? MemoryRef);

// What came of changing an existing project (AC-1059). Same shape and same reason as `AssistantProjectCreateResult`
// — a refusal is a sentence the assistant says, not an exception it fails on.
public sealed record AssistantProjectUpdateResult(bool Ok, string? ProjectId, string? Name, string? Error)
{
    public static AssistantProjectUpdateResult Updated(string projectId, string name) => new(true, projectId, name, null);

    public static AssistantProjectUpdateResult Refused(string error) => new(false, null, null, error);
}

// One project thread as list_threads reports it: open or closed, how much is in it, when it last moved, what still
// runs for the project and what still waits on the operator there.
public sealed record AssistantThreadInfo(
    string ProjectId,
    string Name,
    bool IsClosed,
    int Rows,
    DateTimeOffset? LastActivity,
    IReadOnlyList<string> RunningSessions,
    int OpenQuestions);

// What came of set_thread or tag_prompt. A note is said back to the assistant even when it worked: a quote that was not
// found, an id no project has.
public sealed record AssistantThreadResult(bool Ok, string? Note)
{
    public static AssistantThreadResult Unavailable { get; } = new(false, "The threads are not available here.");
}

// What came of raising a structured question card (AC-955). Same shape and same reason as `AgentStopResult` — a
// refusal is a sentence the assistant says, not an exception it fails on.
public sealed record AskStructuredQuestionResult(bool Ok, string? Error)
{
    // AC-1937: the card's id, for resolve_structured_question; null from a gateway that cannot name it.
    public string? QuestionId { get; init; }

    public static AskStructuredQuestionResult Shown(string? questionId = null) => new(true, null) { QuestionId = questionId };

    public static AskStructuredQuestionResult Refused(string error) => new(false, error);
}

// AC-1937: one question card still waiting on the operator, as list_open_questions reports it. Threads are the names
// the rail shows ("General" for a card about no project), ProjectIds the ids behind them.
public sealed record AssistantOpenQuestion(
    string QuestionId,
    string Question,
    IReadOnlyList<string> ProjectIds,
    IReadOnlyList<string> Threads,
    DateTimeOffset AskedAt);

// AC-1937: how a question card was closed without its Send. The first three are the assistant's
// (resolve_structured_question); Dismissed is the operator's ✕.
public sealed record AssistantQuestionResolution(string Status, string? Note)
{
    public const string AnsweredInChat = "answered_in_chat";

    public const string Obsolete = "obsolete";

    public const string Withdrawn = "withdrawn";

    public const string Dismissed = "dismissed";

    public static IReadOnlyList<string> ByTheAssistant { get; } = [AnsweredInChat, Obsolete, Withdrawn];
}

// What came of a handover. Same shape and same reason as `AgentStopResult` — a refusal is a sentence the
// assistant says, not an exception it fails on.
public sealed record WorktreeHandoverResult(bool Ok, string? Path, string? Branch, string? SessionName, string? Error)
{
    public static WorktreeHandoverResult HandedOver(string path, string branch, string sessionName) =>
        new(true, path, branch, sessionName, null);

    public static WorktreeHandoverResult Refused(string error) => new(false, null, null, null, error);
}

// AC-1013: What came of opening a web address (AC-587). Url is echoed back so the assistant can say which one
// it was rather than assuming its own argument survived unchanged.
public sealed record OpenUrlResult(bool Ok, string? Url, string? Error)
{
    public static OpenUrlResult Opened(string url) => new(true, url, null);

    public static OpenUrlResult Refused(string error) => new(false, null, error);
}

// AC-1013: What came of arming a watch. Name is the watched session's title, so the confirmation names what is
// being watched rather than a pane id nobody can check by ear.
public sealed record AssistantWatchResult(bool Ok, string? Name, string? Error)
{
    public static AssistantWatchResult Watched(string name) => new(true, name, null);

    public static AssistantWatchResult Refused(string error) => new(false, null, error);
}

// AC-1013: What came of a message. DeliversAtTurnStart is reported because "delivered" on a pane with no
// passive delivery only means waiting, not told — else the assistant could wrongly report "I told them".
public sealed record AgentMessageResult(
    bool Ok,
    string? PaneId,
    string? SessionName,
    string? MessageId,
    bool Deduplicated,
    bool DeliversAtTurnStart,
    string? Error)
{
    public static AgentMessageResult Sent(string paneId, string sessionName, string messageId, bool deduplicated, bool deliversAtTurnStart) =>
        new(true, paneId, sessionName, messageId, deduplicated, deliversAtTurnStart, null);

    public static AgentMessageResult Refused(string error) => new(false, null, null, null, false, false, error);
}

// AC-1013: What came of a prompt. Delivered false means the session isn't up yet and the turn is held, not an
// error — without this field an assistant could wrongly say "sent" for work that hasn't started.
public sealed record AgentPromptResult(bool Ok, string? PaneId, string? SessionName, bool Delivered, string? Error)
{
    public static AgentPromptResult Handed(string paneId, string sessionName, bool delivered) =>
        new(true, paneId, sessionName, delivered, null);

    public static AgentPromptResult Refused(string error) => new(false, null, null, false, error);
}

// What came of removing a workspace. Same shape and same reason as `AgentStopResult`.
//
// `Name`: The tab label the desk had, so the confirmation names what the operator will see disappear.
public sealed record WorkspaceRemovalResult(bool Ok, string? Name, string? Error)
{
    public static WorkspaceRemovalResult Removed(string name) => new(true, name, null);

    public static WorkspaceRemovalResult Refused(string error) => new(false, null, error);
}

// AC-1013: One session to start — desk, profile (overrides project default, AC-436 guardrail 6), and what it's
// handed (Prompt, OptionOverrides AC-648/649, IsolateInWorktree AC-719). Kind exists because a Kind-less request
// once got mis-routed through cockpit-orchestrator, bypassing this gate — full history belongs on AC-1013.
public sealed record AgentSpawnRequest(
    SpawnTarget Target,
    string? ProfileLabel,
    string? ProjectId = null,
    string? Prompt = null,
    string? WorkingDirectory = null,
    string? SessionName = null,
    string? Kind = null,
    IReadOnlyDictionary<string, string>? OptionOverrides = null,
    bool? IsolateInWorktree = null,
    IReadOnlyList<string>? McpServers = null,
    string? Role = null,
    bool RoleChoiceRequired = false)
{
    // AC-2394: a plugin's brain for the session it starts; only taken when a registered source serves it.
    public string? Brain { get; init; }

    // AC-2439: a project the session is told about without belonging to it.
    public string? InformationProjectId { get; init; }

    public bool AugmentMcpServers { get; init; }

    public bool DeriveProject { get; init; } = true;
}

// AC-1013: What came of a spawn — a refusal carries Error and no pane, so a failed spawn is a sentence the
// operator hears, not a session that's silently missing. PromptDelivered (AC-760) and ResolvedProfileLabel
// (AC-773) are reported so the assistant states what actually happened rather than assuming.
public sealed record AgentSpawnResult(
    bool Ok, string? PaneId, string? SessionName, string? WorkingDirectory, string? Error,
    bool? PromptDelivered = null, string? ResolvedProfileLabel = null)
{
    public string? Role { get; init; }

    public string? RoleList { get; init; }

    // AC-2357: a hint for the caller when the brain has no roles to choose from.
    public string? RoleHint { get; init; }

    public IReadOnlyList<string>? McpServers { get; init; }

    public bool McpServersConfirmed { get; init; }

    public static AgentSpawnResult Started(
        string paneId, string sessionName, string? workingDirectory, bool? promptDelivered = null, string? resolvedProfileLabel = null) =>
        new(true, paneId, sessionName, workingDirectory, null, promptDelivered, resolvedProfileLabel);

    public static AgentSpawnResult Refused(string error) => new(false, null, null, null, error);
}

// What came of a stop. Same shape and same reason as `AgentSpawnResult`.
// AC-1519: `Note` says what the stop actually found when that was not a running session of this pane.
public sealed record AgentStopResult(bool Ok, string? PaneId, string? SessionName, string? Error, string? Note = null)
{
    public static AgentStopResult Stopped(string paneId, string sessionName, string? note = null) => new(true, paneId, sessionName, null, note);

    public static AgentStopResult Refused(string error) => new(false, null, null, error);
}

// What came of a rename: the name that now stands, or the reason it does not. Same shape and same reason as
// `AgentStopResult` — a refusal is a sentence the assistant says, not an exception it fails on.
public sealed record AssistantRenameResult(bool Ok, string? Name, string? Error)
{
    public static AssistantRenameResult Renamed(string name) => new(true, name, null);

    public static AssistantRenameResult Refused(string error) => new(false, null, error);
}

// AC-1013: One desk, as the assistant may see it. CanHostSessions is reported explicitly, not inferred from
// Type, because a dashboard desk would run a spawned session invisibly rather than refusing it.
public sealed record AssistantWorkspaceRow(
    string Id,
    string Name,
    string Type,
    bool CanHostSessions,
    int SessionCount,
    bool IsActive);

// AC-1013: One profile a spawn may name. Provider is reported so "a Claude one" resolves without guessing from
// the label's wording; a null Model means the provider's own default, distinct from blank.
public sealed record AssistantProfileRow(string Label, string Provider, string? Model)
{
    public IReadOnlyList<string>? EnabledMcpServers { get; init; }
    // AC-2026: the enforced parallel-session limit and what runs under it now; null where nothing counts.
    public Cockpit.Core.Sessions.ProfileSessionsView? Sessions { get; init; }
    // What this profile is actually configured to run at, in its provider's own vocabulary (AC-647) — read from
    // the provider's declared option schema, so a raw settings dump never has to be guessed at. Empty for a
    // provider that declares nothing; that is an answer, not a gap to fill with another provider's fields.
    public IReadOnlyList<AssistantProfileOptionRow> Options { get; init; } = [];
}

// AC-1013: One option a profile's provider understands (AC-647). SetOnProfile distinguishes what the profile
// chose from what merely applies as the provider's own default.
public sealed record AssistantProfileOptionRow(
    string Key,
    string Label,
    string? Value,
    string? ValueLabel,
    bool SetOnProfile);
