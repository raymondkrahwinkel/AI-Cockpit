using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Agents;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Assistant;
using Cockpit.Core.Workspaces;

namespace Cockpit.Infrastructure.Agents;

internal sealed class WorkspaceAgentChannel(ISessionDesks desks, ISessionRegistry sessions) : ISingletonService
{
    internal const string Refusal = "The recipient is outside the sender's workspace channel.";

    public Task<T> RunAsync<T>(Func<T> action) => desks.RunExclusiveAsync(action);

    public string Manager(string workspaceId) => _Manager(_FindWorkspace(workspaceId));

    public string[] ManagedWorkspaces(string paneId) => desks.Workspaces.Workspaces
        .Where(workspace => workspace.Type == WorkspaceType.Sessions && _Manager(workspace) == paneId)
        .Select(workspace => workspace.Id).ToArray();

    private Workspace? _FindWorkspace(string workspaceId) =>
        desks.Workspaces.Workspaces.FirstOrDefault(candidate => candidate.Id == workspaceId);

    private string _Manager(Workspace? workspace)
    {
        return workspace is { ManagerPaneId: { } paneId } && workspace.Type == WorkspaceType.Sessions
            && sessions.Find(paneId) is { IsTerminal: false } manager
            && manager.PlacedWorkspaceId == workspace.Id
            ? paneId
            : AssistantIdentity.PaneId;
    }

    public string? SendWorkspace(string from, string to)
    {
        var assistant = AssistantIdentity.PaneId;
        var workspaceId = WorkspaceOf(from == assistant ? to : from);
        if (workspaceId is null)
        {
            return null;
        }

        var manager = Manager(workspaceId);
        var allowed = from == assistant ? manager == assistant || manager == to
            : to == assistant ? manager == assistant || manager == from
            : WorkspaceOf(to) == workspaceId;
        return allowed ? workspaceId : null;
    }

    public bool CanRead(AgentMessage message, string reader)
    {
        if (message.WorkspaceId is not { } workspaceId)
        {
            return true;
        }

        var assistant = AssistantIdentity.PaneId;
        if (message.ForWorkspaceManager)
        {
            return _FindWorkspace(workspaceId) is { } workspace && workspace.Type == WorkspaceType.Sessions
                && _Manager(workspace) == (reader == Swarm.SwarmAssistantRelay.Outbox ? assistant : reader);
        }

        var manager = Manager(workspaceId);
        var sender = message.FromPaneId;
        if (sender != assistant && sessions.Find(sender) is not null && WorkspaceOf(sender) != workspaceId)
        {
            return false;
        }

        return reader is AssistantIdentity.PaneId or AssistantIdentity.ControllerInboxPaneId or Swarm.SwarmAssistantRelay.Outbox
            ? manager == assistant || manager == sender
            : WorkspaceOf(reader) == workspaceId && (sender != assistant || manager == assistant || manager == reader);
    }

    public bool CanReadSession(string paneId) =>
        WorkspaceOf(paneId) is not { } workspaceId || Manager(workspaceId) == AssistantIdentity.PaneId;

    public ISessionHandle? AddressedByAssistant(string paneId) =>
        SendWorkspace(AssistantIdentity.PaneId, paneId) is null ? null : sessions.Find(paneId);

    public string? WorkspaceOf(string paneId) =>
        sessions.Find(paneId) is { IsTerminal: false } session ? session.PlacedWorkspaceId : null;
}
