using Cockpit.Core.Mcp;
using System.Text.Json.Serialization;

namespace Cockpit.Core.Abstractions.Agents;

// AC-1013: One message one agent session addressed to another (AC-392) — an envelope with a stated origin, its Id
// host-minted. AC-1405: sender profile, project and (in the controller's queue) the holder it was queued for are
// stamped at delivery; `ProfileWide` marks a message about a profile, such as a sign-in alarm, judged on profile alone.
public sealed record AgentMessage(
    string Id,
    string FromPaneId,
    string ToPaneId,
    string Kind,
    string Body,
    DateTimeOffset SentAtUtc,
    string? SenderProfile = null,
    string? SenderProjectId = null,
    string? Holder = null,
    bool ProfileWide = false,

    // The pane a report is about when its sender is no pane (the session watcher), so it files under that project.
    string? SubjectPaneId = null,
    string? WorkspaceId = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ForWorkspaceManager { get; init; }
}

// What became of one `IAgentMessageInbox.Deliver` call.
public enum AgentMessageDeliveryOutcome
{
    // The message was added to the recipient's inbox.
    Delivered,

    // An identical message was already waiting unread, so nothing was added and the waiting one is returned instead.
    Deduplicated,

    // The recipient already holds the most messages one inbox keeps, so this one was not accepted.
    RecipientInboxFull,
}

// AC-1013: The result of a delivery attempt. Message is the newly created one on Delivered, the already-waiting
// duplicate on Deduplicated (so the sender gets that id back, not one for a message nobody holds), else null.
public sealed record AgentMessageDelivery(AgentMessageDeliveryOutcome Outcome, AgentMessage? Message);

// AC-1013: One `Drain`'s worth of mail. Remaining must be told to the caller — a capped batch is otherwise
// indistinguishable from an empty inbox, and the tail silently never gets read.
public sealed record AgentInboxBatch(IReadOnlyList<AgentMessage> Messages, int Remaining);

/// <summary>
/// The pending messages agent sessions have addressed to each other (AC-392): what <c>notify</c> writes into and
/// <c>read_inbox</c> drains. Runtime, not durable — the notify trail (<see cref="IAgentNotifyAuditLog"/>) is that
/// record. Workspace messages carry the workspace in which the host accepted them.
/// </summary>
public interface IAgentMessageInbox
{
    /// <summary>
    /// Puts a message from <paramref name="fromPaneId"/> in <paramref name="toPaneId"/>'s inbox, minting its id and
    /// timestamp. An identical still-unread message is not duplicated — the waiting one comes back instead, and one
    /// in flight (<see cref="TakeForDelivery"/>) still counts as unread. Callers must have already established the panes may talk.
    /// The sender's profile and project travel with the message for <see cref="ReadFor"/> to judge; a message for the
    /// controller's queue is stamped with the live holder, and any queued for a holder no longer live falls back locally.
    /// </summary>
    AgentMessageDelivery Deliver(string fromPaneId, string toPaneId, string kind, string body, string? senderProfile = null, string? senderProjectId = null, bool profileWide = false, string? subjectPaneId = null, string? workspaceId = null);

    /// <summary>
    /// Reads <paramref name="paneId"/>'s inbox for one reader with the controller held still and under the lock
    /// delivery takes (AC-1405): null unless <paramref name="isReader"/> accepts the live holder, else drops what this
    /// reader was handed up to and including <paramref name="afterMessageId"/> and hands over the next
    /// <paramref name="limit"/>. Only messages <paramref name="mayRead"/> admits are dropped, handed over or counted.
    /// </summary>
    AgentInboxBatch? ReadFor(string paneId, string? afterMessageId, Func<ActiveController?, bool> isReader, Func<AgentMessage, bool> mayRead, int limit);

    /// <summary>
    /// Takes up to <paramref name="limit"/> waiting messages for <paramref name="paneId"/>, oldest first, removing
    /// them once each (see <see cref="AgentInboxBatch.Remaining"/>). Bounded because a full <c>MaxWaitingPerPane</c>
    /// inbox is hundreds of thousands of tokens a neighbour could spend without consent (AC-392/AC-394), so the cap is the recipient's call, never a sender's.
    /// </summary>
    AgentInboxBatch Drain(string paneId, int limit, Func<AgentMessage, bool>? mayRead = null);

    /// <summary>
    /// The oldest message waiting for <paramref name="paneId"/>, without taking it — for a caller that only needs
    /// to know whether there is unread mail (AC-656's inbox-linked wake). Null when nothing is waiting; a message
    /// already in flight (<see cref="TakeForDelivery"/>) does not count, since something already took it.
    /// </summary>
    AgentMessage? PeekOldest(string paneId, Func<AgentMessage, bool>? mayRead = null);

    /// <summary>
    /// Takes up to <paramref name="limit"/> of <paramref name="paneId"/>'s waiting messages like <see cref="Drain"/>,
    /// but holds them <em>in flight</em> until the caller reports which way it went via <see cref="ConfirmDelivered"/>
    /// or <see cref="ReturnUndelivered"/> — needed because turn-start delivery (AC-394) reads the inbox before the send that carries them exists, so a failed send must not leave the sender told "arrived" for a batch nobody saw.
    /// </summary>
    AgentInboxBatch TakeForDelivery(string paneId, int limit, Func<AgentMessage, bool>? mayRead = null);

    /// <summary>
    /// Says the messages <see cref="TakeForDelivery"/> handed over did reach <paramref name="paneId"/>, so they are
    /// dropped for good. Ids that are not in flight for this pane are ignored — a confirmation that arrives twice
    /// says the same thing the second time.
    /// </summary>
    void ConfirmDelivered(string paneId, IReadOnlyList<string> messageIds);

    /// <summary>
    /// Says the messages <see cref="TakeForDelivery"/> handed over did <em>not</em> reach <paramref name="paneId"/>,
    /// so they go back to waiting at the front, keeping original order, since they must not lose their place for
    /// having been attempted. Ids not in flight for this pane are ignored.
    /// </summary>
    void ReturnUndelivered(string paneId, IReadOnlyList<string> messageIds);

    /// <summary>
    /// Takes one message back out of <paramref name="toPaneId"/>'s inbox by the id <see cref="Deliver"/> minted for
    /// it — for a caller whose just-delivered message's recipient session ended before delivery. Narrower than
    /// <see cref="Forget"/>: other senders' mail is not this caller's to drop. False when already drained, retracted, or in flight.
    /// </summary>
    bool Retract(string toPaneId, string messageId);

    /// <summary>
    /// Drops <paramref name="paneId"/>'s inbox unread — for an ended session, so messages stop being held forever.
    /// Anything in flight (<see cref="TakeForDelivery"/>) goes with it, so <see cref="ReturnUndelivered"/> cannot
    /// resurrect an inbox nothing answers to. Idempotent. Messages this pane <em>sent</em> are untouched.
    /// </summary>
    void Forget(string paneId);
}
