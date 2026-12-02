using Microsoft.Extensions.DependencyInjection;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Agents;
using Cockpit.Core.Abstractions.Assistant;
using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Assistant;
using Cockpit.Core.Mcp;

namespace Cockpit.Infrastructure.Agents;

// AC-1013: AC-392 inbox store, one waiting-message list per recipient. Locked (not a concurrent dict, unlike
// the roster) because delivery is check-then-act — dedup and fullness checks must be atomic against two
// concurrent notifies both seeing "no duplicate" and both adding one.
internal sealed class AgentMessageInbox : IAgentMessageInbox, ISingletonService
{
    // AC-1013: cap on one pane's waiting messages, so a recipient that never reads bounds host memory and the
    // duplicate scan. Past the cap the sender is told, rather than the oldest message being silently dropped.
    internal const int MaxWaitingPerPane = 500;
    private const string ManagerQueuePrefix = "workspace-manager:";

    // AC-1322: what a message carries once it falls back from the controller's queue to the local assistant.
    internal const string FellBackFromController =
        "[Was meant for the controller of this machine, which dropped away before collecting it.] ";

    private readonly object _lock = new();
    private readonly Dictionary<string, List<AgentMessage>> _inboxes = new(StringComparer.Ordinal);

    // AC-1013: messages taken for an unreported turn (AC-394). Separate dict rather than a flag on the message,
    // because the two states allow different next actions and a flag would need every reader to remember to skip it.
    private readonly Dictionary<string, List<AgentMessage>> _inFlight = new(StringComparer.Ordinal);

    private readonly INodeControllerPresence? _presence;

    // AC-1405: the controller-queue messages handed to a reader in a batch — the only ones its cursor may acknowledge.
    private readonly HashSet<string> _handedOver = new(StringComparer.Ordinal);

    // AC-1327 point 3: resolved lazily via the container, not taken as `IAssistantReadGateway` directly — its
    // app-side implementation depends on `CockpitViewModel`, which already depends on this class, so a
    // constructor-time dependency here would close a cycle.
    private readonly IServiceProvider? _services;

    internal static AgentMessageDelivery DeliverHostReport(IAgentMessageInbox inbox, string from, string kind, string body,
        string? workspaceId, string? subjectPaneId = null) =>
        workspaceId is not null && inbox is AgentMessageInbox store
            ? store._Deliver(null, from, ManagerQueuePrefix + workspaceId, kind, body, null, null, false, subjectPaneId, workspaceId, forManager: true)
            : inbox.Deliver(from, AssistantIdentity.PaneId, kind, body, subjectPaneId: subjectPaneId);

    internal bool UsesAssistant(string workspaceId) =>
        _services?.GetService<WorkspaceAgentChannel>()?.Manager(workspaceId) == AssistantIdentity.PaneId;

    // AC-1327 point 3: the controller last seen holding the line, remembered so the handover notice below can say
    // who and since when — `Current` is already null by the time `Changed` fires for the drop.
    private ActiveController? _lastKnownController;

    // AC-1322: the controller's queue lives in this store under `AssistantIdentity.ControllerInboxPaneId`; when the
    // controller drops away, whatever it had not collected folds into the local assistant's inbox. Subscribed
    // here rather than in a watcher because the move has to happen under `_lock`, in-flight included.
    public AgentMessageInbox(INodeControllerPresence? presence = null, IServiceProvider? services = null)
    {
        _presence = presence;
        _services = services;
        _lastKnownController = presence?.Current;

        if (presence is not null)
        {
            presence.Changed += (_, _) =>
            {
                // AC-1405: checked and folded with the holder held still, by the same rule Deliver and ReadFor fold by.
                var live = presence.WithHolder(holder =>
                {
                    lock (_lock)
                    {
                        _FoldStaleControllerMailUnlocked(holder);
                    }

                    return holder;
                });
                if (live is { } controller)
                {
                    _lastKnownController = controller;
                    return;
                }

                // AC-1327 point 3: one message to the local assistant once the controller lets go — after the
                // queue fallback above, which is synchronous and so always lands first.
                if (_lastKnownController is { } previous)
                {
                    _lastKnownController = null;
                    _ = _DeliverControllerHandoverNoticeAsync(previous);
                }
            };
        }
    }

    // AC-1405: what was queued for a holder that is no longer the live one — gone, run out, revoked or taken over —
    // falls back here, checked under the presence's gate on every delivery and read rather than left to its Changed.
    private void _FoldStaleControllerMailUnlocked(ActiveController? holder)
    {
        var live = _StampOf(holder);
        _FoldControllerQueueIntoLocalUnlocked(message => live is null || !string.Equals(message.Holder, live, StringComparison.Ordinal));
    }

    // The holder a controller-queue message is stamped with: the key's prefix, or one fixed mark for the pairing.
    private static string? _StampOf(ActiveController? holder) => holder is null ? null : holder.KeyPrefix ?? "pairing";

    // Call only while already holding `_lock` — see `Deliver`'s own idempotent call, closing the race in
    // reviewbevinding 2 (AC-1327): presence can expire between a caller reading it and the delivery below landing.
    private void _FoldControllerQueueIntoLocalUnlocked(Func<AgentMessage, bool> stale)
    {
        var folding = new List<AgentMessage>();
        foreach (var queue in new[] { _inFlight, _inboxes })
        {
            if (queue.TryGetValue(AssistantIdentity.ControllerInboxPaneId, out var held))
            {
                folding.AddRange(held.Where(stale));
                held.RemoveAll(message => stale(message));
                if (held.Count == 0)
                {
                    queue.Remove(AssistantIdentity.ControllerInboxPaneId);
                }
            }
        }

        if (folding.Count == 0)
        {
            return;
        }

        _handedOver.ExceptWith(folding.Select(message => message.Id));
        if (!_inboxes.TryGetValue(AssistantIdentity.PaneId, out var local))
        {
            local = [];
            _inboxes[AssistantIdentity.PaneId] = local;
        }

        // Past the cap rather than dropped: these were accepted once already, and a message nobody can be told
        // about is worse than a queue one batch over its bound.
        local.AddRange(folding.Select(message => message with
        {
            ToPaneId = AssistantIdentity.PaneId,
            Body = FellBackFromController + message.Body,
        }));
    }

    // AC-1327 point 3: who controlled this machine, for how long, and what is running here now — best-effort on
    // the session list, since the handover notice is still worth sending without it.
    private async Task _DeliverControllerHandoverNoticeAsync(ActiveController previous)
    {
        // The whole body, not just the session-list read below: this is fire-and-forget off an event handler
        // with no await point on the caller's side, so anything left to throw here becomes an unobserved Task.
        try
        {
            IReadOnlyList<AssistantSessionRow> sessions = [];
            if (_services?.GetService<IAssistantReadGateway>() is { } sessionsRead)
            {
                try
                {
                    sessions = await sessionsRead.ListSessionsAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // Best-effort — the notice still says who and when without the session list.
                }
            }

            var running = sessions.Count == 0 ? "nothing" : string.Join(", ", sessions.Select(session => session.Name));
            Deliver(
                previous.Name,
                AssistantIdentity.PaneId,
                "controller-handover",
                $"{previous.Name} controlled this machine from {previous.SinceUtc:u} to {DateTimeOffset.UtcNow:u}. "
                + $"Running here now: {running}.");
        }
        catch (Exception)
        {
            // Swallowed deliberately — see the comment above the try.
        }
    }

    public AgentMessageDelivery Deliver(string fromPaneId, string toPaneId, string kind, string body, string? senderProfile = null, string? senderProjectId = null, bool profileWide = false, string? subjectPaneId = null, string? workspaceId = null) =>
        _presence is null
            ? _Deliver(null, fromPaneId, toPaneId, kind, body, senderProfile, senderProjectId, profileWide, subjectPaneId, workspaceId)
            : _presence.WithHolder(holder => _Deliver(holder, fromPaneId, toPaneId, kind, body, senderProfile, senderProjectId, profileWide, subjectPaneId, workspaceId));

    private AgentMessageDelivery _Deliver(ActiveController? holder, string fromPaneId, string toPaneId, string kind, string body, string? senderProfile, string? senderProjectId, bool profileWide, string? subjectPaneId, string? workspaceId, bool forManager = false)
    {
        if (toPaneId is AssistantIdentity.PaneId or AssistantIdentity.ControllerInboxPaneId
            && _services?.GetService<Cockpit.Core.Swarm.ISwarmLeadership>() is { IsActive: true, IsSelf: false })
            toPaneId = Cockpit.Infrastructure.Swarm.SwarmAssistantRelay.Outbox;
        lock (_lock)
        {
            // AC-1405: first, so mail queued for a holder no longer live neither dedups nor crowds out mail for the next.
            if (_presence is not null && !forManager)
            {
                _FoldStaleControllerMailUnlocked(holder);
            }

            _inboxes.TryGetValue(toPaneId, out var waiting);
            _inFlight.TryGetValue(toPaneId, out var inFlight);
            if (forManager)
            {
                inFlight = _inFlight.Values.SelectMany(messages => messages).Where(message => message.ToPaneId == toPaneId).ToList();
            }

            // AC-1013: dedup is on content, not a sender-chosen id (a resend has no id to repeat). Only unread
            // messages count — read ones aren't duplicates and can be said again — and in-flight ones count too,
            // or the window between draining a turn's batch and it landing lets the same message through twice.
            var duplicate = _FirstMatch(waiting, fromPaneId, toPaneId, kind, body, workspaceId)
                ?? _FirstMatch(inFlight, fromPaneId, toPaneId, kind, body, workspaceId);
            if (duplicate is not null)
            {
                return new AgentMessageDelivery(AgentMessageDeliveryOutcome.Deduplicated, duplicate);
            }

            // Unread is unread for the cap as well: counting only the waiting list would let a sender past
            // MaxWaitingPerPane by delivering while a batch happens to be in flight.
            if ((waiting?.Count ?? 0) + (inFlight?.Count ?? 0) >= MaxWaitingPerPane)
            {
                return new AgentMessageDelivery(AgentMessageDeliveryOutcome.RecipientInboxFull, null);
            }

            if (waiting is null)
            {
                // Created only once something is actually going in it, so a refused delivery never leaves an empty
                // inbox behind under a pane id.
                waiting = [];
                _inboxes[toPaneId] = waiting;
            }

            var delivered = new AgentMessage(
                Guid.NewGuid().ToString("n"),
                fromPaneId,
                toPaneId,
                kind,
                body,
                DateTimeOffset.UtcNow,
                senderProfile,
                senderProjectId,
                string.Equals(toPaneId, AssistantIdentity.ControllerInboxPaneId, StringComparison.Ordinal) ? _StampOf(holder) : null,
                profileWide,
                subjectPaneId,
                workspaceId) { ForWorkspaceManager = forManager };
            waiting.Add(delivered);

            // AC-1327 reviewbevinding 2, AC-1405: the controller can drop away or change between AgentsMcpTools reading it
            // and this delivery landing; folding here, with the holder held still, sends such mail to the local assistant.
            if (_presence is not null && !forManager)
            {
                _FoldStaleControllerMailUnlocked(holder);
            }

            return new AgentMessageDelivery(AgentMessageDeliveryOutcome.Delivered, delivered);
        }
    }

    public AgentInboxBatch? ReadFor(string paneId, string? afterMessageId, Func<ActiveController?, bool> isReader, Func<AgentMessage, bool> mayRead, int limit) =>
        _presence is null
            ? _ReadFor(null, paneId, afterMessageId, isReader, mayRead, limit)
            : _presence.WithHolder(holder => _ReadFor(holder, paneId, afterMessageId, isReader, mayRead, limit));

    private AgentInboxBatch? _ReadFor(ActiveController? holder, string paneId, string? afterMessageId, Func<ActiveController?, bool> isReader, Func<AgentMessage, bool> mayRead, int limit)
    {
        lock (_lock)
        {
            // AC-1405: under the presence's gate and then this lock, the order delivery takes too, so neither a takeover
            // nor mail routed to a new holder can come between the reader check and the read.
            if (_presence is not null)
            {
                _FoldStaleControllerMailUnlocked(holder);
            }

            if (!isReader(holder))
            {
                return null;
            }

            _inboxes.TryGetValue(paneId, out var waiting);
            var readable = (waiting ?? []).Where(mayRead).ToList();
            var cursor = afterMessageId is null
                ? -1
                : readable.FindIndex(message => string.Equals(message.Id, afterMessageId, StringComparison.Ordinal));

            // The cursor acknowledges only what this reader was handed, so mail it never saw (outside its scope until it
            // widened) stays even when it lies before the cursor.
            foreach (var message in readable.Take(cursor + 1))
            {
                if (_handedOver.Remove(message.Id))
                {
                    waiting?.Remove(message);
                }
            }

            var unread = readable.Where(message => waiting?.Contains(message) == true).ToList();
            var batch = unread.Take(limit).ToList();
            _handedOver.UnionWith(batch.Select(message => message.Id));
            return new AgentInboxBatch(batch, Math.Max(0, unread.Count - limit));
        }
    }

    public AgentInboxBatch Drain(string paneId, int limit, Func<AgentMessage, bool>? mayRead = null)
    {
        var managed = _ManagedQueues(paneId);
        lock (_lock)
        {
            var batch = _TakeWaiting(paneId, limit, mayRead, managed);
            return _AddressBatch(batch, paneId);
        }
    }

    public AgentMessage? PeekOldest(string paneId, Func<AgentMessage, bool>? mayRead = null)
    {
        var managed = _ManagedQueues(paneId);
        lock (_lock)
        {
            var message = _WaitingFor(paneId, managed).FirstOrDefault(mayRead ?? (_ => true));
            return message is null ? null : _Address(message, paneId);
        }
    }

    internal AgentMessage[] CaptureAssistantStandby()
    {
        lock (_lock)
            return [.. _inFlight.GetValueOrDefault(AssistantIdentity.PaneId, []), .. _inboxes.GetValueOrDefault(AssistantIdentity.PaneId, [])];
    }

    internal void RestoreAssistantStandby(IEnumerable<AgentMessage> messages)
    {
        lock (_lock)
        {
            if (!_inboxes.TryGetValue(AssistantIdentity.PaneId, out var waiting))
            {
                _inboxes[AssistantIdentity.PaneId] = waiting = [];
            }
            var known = waiting.Concat(_inFlight.GetValueOrDefault(AssistantIdentity.PaneId, [])).Select(message => message.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var message in messages)
                if (message.ToPaneId == AssistantIdentity.PaneId && known.Add(message.Id))
                {
                    waiting.Add(message);
                }
        }
    }

    public AgentInboxBatch TakeForDelivery(string paneId, int limit, Func<AgentMessage, bool>? mayRead = null)
    {
        var managed = _ManagedQueues(paneId);
        lock (_lock)
        {
            var batch = _TakeWaiting(paneId, limit, mayRead, managed);
            if (batch.Messages.Count == 0)
            {
                return batch;
            }

            if (!_inFlight.TryGetValue(paneId, out var held))
            {
                held = [];
                _inFlight[paneId] = held;
            }

            held.AddRange(batch.Messages);
            return _AddressBatch(batch, paneId);
        }
    }

    private AgentInboxBatch _TakeWaiting(string paneId, int limit, Func<AgentMessage, bool>? mayRead, string[] managed)
    {
        var readable = _WaitingFor(paneId, managed).Where(mayRead ?? (_ => true)).ToList();
        var batch = readable.Take(limit).ToArray();
        var remaining = readable.Count - batch.Length;
        foreach (var message in batch)
        {
            var waiting = _inboxes[message.ToPaneId];
            waiting.Remove(message);
            if (waiting.Count == 0)
            {
                _inboxes.Remove(message.ToPaneId);
            }
        }

        return new AgentInboxBatch(batch, remaining);
    }

    private string[] _ManagedQueues(string paneId)
    {
        var target = _services?.GetService<Cockpit.Core.Swarm.ISwarmLeadership>() is { IsActive: true, IsSelf: false }
            ? Swarm.SwarmAssistantRelay.Outbox : AssistantIdentity.PaneId;
        if (paneId == Swarm.SwarmAssistantRelay.Outbox && target == paneId)
        {
            paneId = AssistantIdentity.PaneId;
        }
        else if (paneId == AssistantIdentity.PaneId && target != paneId)
        {
            return [];
        }

        return _services?.GetService<WorkspaceAgentChannel>()?.ManagedWorkspaces(paneId) ?? [];
    }

    private IEnumerable<AgentMessage> _WaitingFor(string paneId, string[] managed)
    {
        var own = (_inboxes.GetValueOrDefault(paneId) ?? []).Where(message => !message.ForWorkspaceManager);
        var reports = managed.SelectMany(workspace => _inboxes.GetValueOrDefault(ManagerQueuePrefix + workspace) ?? []);
        return own.Concat(reports);
    }

    private static AgentInboxBatch _AddressBatch(AgentInboxBatch batch, string paneId) =>
        batch with { Messages = batch.Messages.Select(message => _Address(message, paneId)).ToArray() };

    private static AgentMessage _Address(AgentMessage message, string paneId) =>
        message.ForWorkspaceManager ? message with { ToPaneId = paneId } : message;

    public void ConfirmDelivered(string paneId, IReadOnlyList<string> messageIds)
    {
        lock (_lock)
        {
            _TakeInFlight(paneId, messageIds);
        }
    }

    public void ReturnUndelivered(string paneId, IReadOnlyList<string> messageIds)
    {
        lock (_lock)
        {
            var returning = _TakeInFlight(paneId, messageIds);
            if (returning.Count == 0)
            {
                return;
            }

            _ReturnWaiting(returning);
        }
    }

    private void _ReturnWaiting(IEnumerable<AgentMessage> returning)
    {
        foreach (var group in returning.GroupBy(message => message.ToPaneId, StringComparer.Ordinal))
        {
            if (!_inboxes.TryGetValue(group.Key, out var waiting))
            {
                waiting = [];
                _inboxes[group.Key] = waiting;
            }

            waiting.InsertRange(0, group);
        }
    }

    // AC-1013: pulls named messages out of `paneId`'s in-flight list, held order preserved. Missing ids are
    // skipped, not reported — a batch a `Forget` already dropped has no outcome left to record. Call under `_lock`.
    private List<AgentMessage> _TakeInFlight(string paneId, IReadOnlyList<string> messageIds)
    {
        if (messageIds.Count == 0 || !_inFlight.TryGetValue(paneId, out var held))
        {
            return [];
        }

        var wanted = new HashSet<string>(messageIds, StringComparer.Ordinal);
        var taken = held.Where(message => wanted.Contains(message.Id)).ToList();
        held.RemoveAll(message => wanted.Contains(message.Id));

        if (held.Count == 0)
        {
            _inFlight.Remove(paneId);
        }

        return taken;
    }

    public bool Retract(string toPaneId, string messageId)
    {
        lock (_lock)
        {
            if (!_inboxes.TryGetValue(toPaneId, out var waiting))
            {
                return false;
            }

            var index = waiting.FindIndex(message => string.Equals(message.Id, messageId, StringComparison.Ordinal));
            if (index < 0)
            {
                return false;
            }

            waiting.RemoveAt(index);
            if (waiting.Count == 0)
            {
                // The same reason Deliver only creates an inbox once something is going in it: a retracted delivery
                // must not leave an empty inbox behind under a pane id, which for a pane that has just closed is
                // exactly the residue the retraction exists to prevent.
                _inboxes.Remove(toPaneId);
            }

            return true;
        }
    }

    public void Forget(string paneId)
    {
        lock (_lock)
        {
            _inboxes.Remove(paneId);

            // A manager delivery still needs its result so a failed send can return to the workspace.
            if (_inFlight.TryGetValue(paneId, out var held))
            {
                held.RemoveAll(message => !message.ForWorkspaceManager);
                if (held.Count == 0)
                {
                    _inFlight.Remove(paneId);
                }
            }
        }
    }

    private static AgentMessage? _FirstMatch(List<AgentMessage>? messages, string fromPaneId, string toPaneId, string kind, string body, string? workspaceId) =>
        messages?.FirstOrDefault(message => _IsSame(message, fromPaneId, toPaneId, kind, body, workspaceId));

    private static bool _IsSame(AgentMessage message, string fromPaneId, string toPaneId, string kind, string body, string? workspaceId) =>
        string.Equals(message.FromPaneId, fromPaneId, StringComparison.Ordinal)
        && string.Equals(message.ToPaneId, toPaneId, StringComparison.Ordinal)
        && string.Equals(message.Kind, kind, StringComparison.Ordinal)
        && string.Equals(message.Body, body, StringComparison.Ordinal) && message.WorkspaceId == workspaceId;
}
