namespace Cockpit.Core.Sessions;

// One version of one transcript row, durable enough to rebuild that row after a restart (AC-1090; was AC-684's
// assistant-only `AssistantTranscriptSnapshotEntry`). Not `AssistantTranscriptEntry` (AC-544's read-gateway
// projection, unfit to reconstruct a `ToolUse` chip). Core cannot see Cockpit.App's TranscriptEntryViewModel.

// `Id` is the row's identity, not the line's: a row that changes after it was first written is appended again
// under the same id, and the last version read wins. Positional so no caller can forget it and silently
// duplicate a row per version.

// The optional members below are init-only properties on purpose: one JSON object per line, so a member added
// later reads as its default out of an older build's log and an older build ignores one it does not know.
public sealed record TranscriptSnapshotEntry(
    string Id,
    string Kind,
    string Text,
    string? ToolName,
    string? InputJson,
    string? ToolUseId,
    string? ResultText,
    bool IsResultError,
    DateTimeOffset Timestamp)
{
    [TranscriptViewOnly]
    public IReadOnlyList<ReplyAttachment>? ReplyAttachments { get; init; }

    // AC-2445: the images the operator sent with a UserText row, for a channel that shows them (the phone). Live only,
    // like the row's own chip (AC-778): the log stays without image bytes, so a restored row has none.
    [TranscriptViewOnly]
    public IReadOnlyList<ImageAttachment>? Images { get; init; }

    // AC-146's nested sub-agent events, each a full entry that can itself nest. Without these a restored
    // Task/Agent row is an empty chip.
    public IReadOnlyList<TranscriptSnapshotEntry>? SubAgentRows { get; init; }

    // AC-1518: the anchor a nested row belongs under, set when that row is published or written on its own rather
    // than inside its anchor's `SubAgentRows`. Null for a top-level row and for one carried inside its anchor.
    public string? ParentRowId { get; init; }

    // What was allowed or denied. Without it a restored conversation is not auditable: the tool call is there,
    // the fact that somebody permitted it is not.
    public string? PermissionDecision { get; init; }

    // AC-720/AC-728: without these a failed turn comes back as an ordinary grey line.
    public SessionErrorKind? ErrorKind { get; init; }

    public DateTimeOffset? RetryAfter { get; init; }

    public bool IsFailedTurnRow { get; init; }

    // AC-1653: an ask_structured_question card still waiting for its answer, so a replay keeps its Send.
    public bool IsPendingBrokerAnswer { get; init; }

    // AC-935's thread structure, by row id — the live model holds object references, which no file can.
    public string? ReplyToId { get; init; }

    public string? LatestReplyId { get; init; }

    // AC-1056: a background task that outlived the crash is otherwise no longer coupled to the row that started it.
    public string? BackgroundTaskId { get; init; }

    // Assistant threads: the projects this row was put in itself. Null when it has none of its own — a row of a
    // turn follows its prompt, and a prompt or message without one is General — so a log from before this reads as
    // General. Empty means put in General on purpose.
    public IReadOnlyList<string>? ProjectIds { get; init; }

    public IReadOnlyDictionary<string, ProjectSource>? ProjectSources { get; init; }

    // Which part of a prompt about several projects belongs to which (§ 9.1). A reply carries its blocks as markers
    // in its own text instead, so it can keep streaming.
    public IReadOnlyList<TranscriptProjectPart>? ProjectParts { get; init; }

    // The projects the rest of this prompt's turn follows when the assistant named them (set_thread); null leaves
    // the turn on the prompt's own projects.
    public IReadOnlyList<string>? TurnProjectIds { get; init; }

    // An Inbox or Status row: who sent it, the kind they gave it, and for a watch report the pane it is about.
    public string? SenderPaneId { get; init; }

    public string? SenderTitle { get; init; }

    public string? MessageKind { get; init; }

    public string? SubjectPaneId { get; init; }

    // AC-1929: the member a row was written on while two leaders were apart; null for every row not merged after a split.
    public string? WrittenWhileApartOn { get; init; }

    // AC-1377: what the live view draws and a restore does not read — how a streamed reply was split over rows
    // (AC-1238/1265/1272), a waiting prompt, a clamp. Never written to the log, so it stays byte-equal to what it was.
    [TranscriptViewOnly]
    public bool StartsReply { get; init; }

    [TranscriptViewOnly]
    public bool IsReplyContinuation { get; init; }

    [TranscriptViewOnly]
    public bool ReplyContinuesBelow { get; init; }

    [TranscriptViewOnly]
    public bool StartsInsideCodeBlock { get; init; }

    [TranscriptViewOnly]
    public bool EndsInsideCodeBlock { get; init; }

    [TranscriptViewOnly]
    public bool StartsInsideTable { get; init; }

    [TranscriptViewOnly]
    public bool EndsInsideTable { get; init; }

    [TranscriptViewOnly]
    public int TableSpanRevision { get; init; }

    // Decision point 13 of AC-1090 stays open: a restore still reads no row as waiting.
    [TranscriptViewOnly]
    public bool IsPendingPermission { get; init; }

    // AC-1088: what the output measured before the cap, 0 when it fitted.
    [TranscriptViewOnly]
    public int TruncatedFromChars { get; init; }
}
