using Cockpit.Plugins.Abstractions.Consent;

namespace Cockpit.Plugins.Abstractions.Channels;

/// <summary>
/// What kind of transcript row this is — the plugin's copy of the kinds the chat window renders.
/// </summary>
public enum AssistantChannelRowKind
{
    /// <summary>
    /// The assistant's own prose.
    /// </summary>
    AssistantText,

    /// <summary>
    /// A message from the operator, whichever door it came in by.
    /// </summary>
    UserText,

    /// <summary>
    /// A tool call the assistant made.
    /// </summary>
    ToolUse,

    /// <summary>
    /// What a tool call came back with.
    /// </summary>
    ToolResult,

    /// <summary>
    /// Streamed reasoning.
    /// </summary>
    Thinking,

    /// <summary>
    /// A question card put to the operator.
    /// </summary>
    Question,

    /// <summary>
    /// A turn finished, with whatever it reported.
    /// </summary>
    TurnCompleted,

    /// <summary>
    /// A failure the driver reported.
    /// </summary>
    Error,

    /// <summary>
    /// A rule across the transcript, e.g. "context cleared".
    /// </summary>
    Divider,

    /// <summary>
    /// Mail delivered by another session or agent.
    /// </summary>
    Inbox,

    /// <summary>
    /// A session status report.
    /// </summary>
    Status,
}

/// <summary>
/// One row of the assistant's transcript as a channel plugin sees it (AC-1023 §4) — the same collection the chat
/// window reads, flattened to something carrying no <c>Cockpit.App</c> types.
/// </summary>
public sealed record AssistantChannelRow
{
    /// <summary>
    /// Stable for the life of the row, so an update is recognisable as the same row rather than a new message.
    /// </summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// Which kind of row this is, so the plugin can apply its <see cref="AssistantChannelVerbosity"/>.
    /// </summary>
    public required AssistantChannelRowKind Kind { get; init; }

    /// <summary>
    /// The row's text as it stands right now. A streaming row grows, so this is a snapshot rather than a delta.
    /// </summary>
    public required string Text { get; init; }

    /// <summary>
    /// When the row arrived.
    /// </summary>
    public required DateTimeOffset Timestamp { get; init; }

    /// <summary>
    /// The tool being called on a <see cref="AssistantChannelRowKind.ToolUse"/> row; null elsewhere.
    /// </summary>
    public string? ToolName { get; init; }

    /// <summary>
    /// What the tool came back with, once it has; null while the call is still running.
    /// </summary>
    public string? ResultText { get; init; }

    /// <summary>
    /// The visible sender name of an Inbox or Status row, without a pane identifier.
    /// </summary>
    public string? SenderTitle { get; init; }

    /// <summary>
    /// The original question payload, including saved answers or its resolution.
    /// </summary>
    public string? QuestionJson { get; init; }

    /// <summary>
    /// Whether the broker card still accepts an operator answer.
    /// </summary>
    public bool IsPendingQuestion { get; init; }

    /// <summary>
    /// False the first time a row is seen and true every time it is raised again because it changed — post on the
    /// first, edit on the rest.
    /// </summary>
    public bool IsUpdate { get; init; }

    /// <summary>
    /// The questions a <see cref="AssistantChannelRowKind.Question"/> row asks, with their choices (AC-1553); empty
    /// elsewhere. Answer with <see cref="IAssistantChannelGateway.AnswerAsync"/> under <see cref="CorrelationId"/>.
    /// </summary>
    public IReadOnlyList<AssistantChannelQuestion> Questions { get; init; } = [];

    /// <summary>
    /// The key an answer to <see cref="Questions"/> comes back under. Opaque: the one who asked made it.
    /// </summary>
    public string? CorrelationId { get; init; }

    /// <summary>
    /// Files and images that go out with this row, each under its own name (AC-1553).
    /// </summary>
    public IReadOnlyList<AssistantChannelAttachment> Attachments { get; init; } = [];

    /// <summary>
    /// The images the operator sent with a <see cref="AssistantChannelRowKind.UserText"/> row, as sent (AC-2445; host
    /// 0.191.0). Only while the conversation runs: a row restored after a restart has none. Separate from
    /// <see cref="Attachments"/>, so a channel that posts those does not repost the operator's own images.
    /// </summary>
    public IReadOnlyList<AssistantChannelAttachment> Images { get; init; } = [];
}

/// <summary>
/// A consent prompt waiting on the assistant, relayed to a channel so it can be answered from there (AC-1023 §5).
/// Render <see cref="ConsentRequest.Action"/> verbatim, never a summary of it.
/// </summary>
public sealed record AssistantChannelConsentPrompt(Guid Id, ConsentRequest Request, bool CanRemember);

/// <summary>
/// What came of handing a channel message to the assistant. <see cref="Ignored"/> is §3's case and not an error to
/// report back: the sender is not allowed, and the plugin stays silent.
/// </summary>
public sealed record AssistantChannelSendResult(bool Ok, bool Ignored, string? Error)
{
    /// <summary>
    /// Why the images that came with this message were not passed on, when the message itself was (AC-1049) —
    /// <see cref="Ok"/> stays true and the text arrived, so this is a sign to show the sender, not a failure.
    /// Null when there was nothing to refuse.
    /// </summary>
    public string? ImagesRefused { get; init; }

    /// <summary>
    /// The message reached the assistant by the same route as text typed in the chat window.
    /// </summary>
    public static AssistantChannelSendResult Sent() => new(true, false, null);

    /// <summary>
    /// The text reached the assistant but its images did not, for <paramref name="reason"/> — too big, not an
    /// image, or a session that cannot see one. Tell the sender; do not resend the text.
    /// </summary>
    public static AssistantChannelSendResult SentWithoutImages(string reason) =>
        new(true, false, null) { ImagesRefused = reason };

    /// <summary>
    /// The sender is not allowed on this channel. Say nothing back to them.
    /// </summary>
    public static AssistantChannelSendResult IgnoredSender() => new(false, true, null);

    /// <summary>
    /// Something else stopped it — the channel closed, the assistant refused — and <paramref name="error"/> says what.
    /// </summary>
    public static AssistantChannelSendResult Refused(string error) => new(false, false, error);
}

/// <summary>
/// One page of the assistant's earlier conversation (AC-2238): <see cref="Rows"/> newest first, and
/// <see cref="Before"/>, the cursor for the next older page, null when this page reached the start.
/// </summary>
public sealed record AssistantChannelHistoryPage(IReadOnlyList<AssistantChannelRow> Rows, string? Before)
{
    /// <summary>
    /// A host that cannot read earlier rows, or a conversation with none.
    /// </summary>
    public static AssistantChannelHistoryPage Empty { get; } = new([], null);
}

/// <summary>
/// The seam a channel plugin gets from <see cref="ICockpitHost.OpenAssistantChannel"/> (AC-1023): messages in,
/// transcript rows out, consent relayed both ways. Dispose to close the channel; nothing here ends the conversation.
/// </summary>
public interface IAssistantChannelGateway : IDisposable
{
    /// <summary>Questions still waiting when a transport reconnects.</summary>
    IReadOnlyList<AssistantChannelRow> PendingQuestions => [];

    /// <summary>Answers every question in a card with its own structured selection; requires host 0.176.0.</summary>
    Task<AssistantChannelSendResult> AnswerQuestionsAsync(string senderUserId, string correlationId,
        IReadOnlyList<IReadOnlyList<string>> answers, CancellationToken cancellationToken = default) =>
        Task.FromResult(AssistantChannelSendResult.Refused("This host cannot take structured question answers."));

    /// <summary>
    /// Whether the assistant sees images right now (AC-2265), so a channel can offer an attach button only where it
    /// works. False while the assistant is not running, and on a host that predates this member; images sent anyway
    /// come back as <see cref="AssistantChannelSendResult.ImagesRefused"/>.
    /// </summary>
    bool AcceptsImages => false;

    /// <summary>
    /// Image support changed, including when the assistant starts or is replaced; read <see cref="AcceptsImages"/> again.
    /// </summary>
    event EventHandler? AcceptsImagesChanged
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Atomically claims an idle assistant for a host-enforced read-only turn; a refusal queues nothing.
    /// Cancellation before Started withdraws the claim. Completion carries the answer after TurnCompleted.
    /// </summary>
    Task<AssistantChannelTurn> TryStartReadOnlyTurnAsync(string senderUserId, string text, CancellationToken cancellationToken = default) =>
        Task.FromResult(AssistantChannelTurn.Refused(AssistantTurnAdmission.NoAssistant));

    /// <summary>
    /// Hands a message from <paramref name="senderUserId"/> to the assistant, by the same route as typed text. The
    /// channel's own <see cref="AssistantChannelAccess"/> is checked here first.
    /// </summary>
    Task<AssistantChannelSendResult> SendAsync(string senderUserId, string text, CancellationToken cancellationToken = default) =>
        SendAsync(senderUserId, text, [], cancellationToken);

    /// <summary>
    /// The same, with images attached to the message (AC-1049) — one message, not one per attachment, and an
    /// empty <paramref name="text"/> with images is a message too. Hand the bytes over exactly as the platform
    /// delivered them: what an image is, how big and how many is decided host-side, and refused ones come back as
    /// <see cref="AssistantChannelSendResult.ImagesRefused"/> with the text still delivered.
    /// </summary>
    /// <remarks>
    /// Added as a second member rather than by changing the one above, so no <c>abstractionsVersion</c> bump is
    /// needed (AC-1049).
    /// </remarks>
    Task<AssistantChannelSendResult> SendAsync(
        string senderUserId,
        string text,
        IReadOnlyList<byte[]> images,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// A transcript row arrived or changed — never a replay of what was already there. Raised on the UI thread, one
    /// per change including streaming deltas, so a plugin posting to a rate-limited platform coalesces them itself.
    /// </summary>
    event EventHandler<AssistantChannelRow>? RowChanged;

    /// <summary>
    /// The assistant stopped working on a turn (busy to idle). A successful turn leaves no row of its own, so a channel
    /// holding back a final answer posts it on this (AC-2084). Raised after the turn's last row.
    /// </summary>
    /// <remarks>
    /// A default no-op member, so no <c>abstractionsVersion</c> bump is needed (as AC-1049).
    /// </remarks>
    event EventHandler? TurnEnded
    {
        add { }
        remove { }
    }

    /// <summary>
    /// The assistant is waiting on a consent decision. Only its own prompts — another session's never reach a channel.
    /// </summary>
    event EventHandler<AssistantChannelConsentPrompt>? ConsentPromptOpened;

    /// <summary>
    /// A relayed prompt was resolved, here or in the app, and its surface can come down.
    /// </summary>
    event EventHandler<Guid>? ConsentPromptClosed;

    /// <summary>
    /// Answers a prompt this channel was told about, exactly as the card in the app does. An id it was not told
    /// about is ignored, so learning one elsewhere is not a way in.
    /// </summary>
    void RespondToConsent(Guid promptId, ConsentOutcome outcome, bool remember = false);

    /// <summary>
    /// Answers a question this channel was shown under <paramref name="correlationId"/> (AC-1553), with the labels
    /// picked or the operator's own words in <paramref name="chosen"/> — the same answer the card in the app sends.
    /// </summary>
    /// <remarks>
    /// The channel's <see cref="AssistantChannelAccess"/> is checked first, and an id it was not shown is refused, so
    /// learning one elsewhere is not a way in. A text reply such as "2" that <see cref="SendAsync(string, string, CancellationToken)"/>
    /// gets while a question waits is read with <see cref="AssistantChannelQuestion.ReadReply"/> the same way. The
    /// default refuses; a plugin that answers this way sets minHostVersion 0.98.0.
    /// </remarks>
    Task<AssistantChannelSendResult> AnswerAsync(
        string senderUserId,
        string correlationId,
        IReadOnlyList<string> chosen,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(AssistantChannelSendResult.Refused("This cockpit cannot take answers from a channel."));

    /// <summary>
    /// Reads at most <paramref name="limit"/> rows of the conversation that were there before now, newest first, older
    /// than the row whose <see cref="AssistantChannelRow.Id"/> is <paramref name="before"/> (the newest when null). The
    /// ids are the ones <see cref="RowChanged"/> uses, so a row seen live and read back is the same row. The channel's
    /// <see cref="AssistantChannelAccess"/> does not apply: it is the same conversation this channel already receives.
    /// </summary>
    /// <remarks>
    /// Default empty, so older hosts keep working; a plugin that calls it sets minHostVersion 0.171.0 (AC-2238).
    /// </remarks>
    Task<AssistantChannelHistoryPage> ReadRowsAsync(int limit, string? before, CancellationToken cancellationToken = default) =>
        Task.FromResult(AssistantChannelHistoryPage.Empty);
}
