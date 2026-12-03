using Avalonia.Threading;
using Cockpit.App.ViewModels;
using Cockpit.Core.Abstractions.Assistant;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Workspaces;
using Cockpit.Core.Assistant;
using Cockpit.Core.Workspaces;

namespace Cockpit.App.Services;

// AC-1439: what only the desktop has, handed to the backend's one launcher: the desks on screen, the panes that host its
// sessions, what it keeps about a project, and the assistant's window. Sessions and desks only change on the UI thread,
// so that thread is the exclusion, with the deadlines the gateway always had (AC-1375).
internal sealed class DesktopSessionSeams(Func<CockpitViewModel> cockpit)
    : ISessionDesks, ISessionHosting, ISessionStartObserver, IAssistantSessionFactory, IWorkspaceCommands
{
    private readonly Lock _workspaceGate = new();
    private WorkspacesViewModel? _workspaces;

    public event EventHandler? Changed;

    // Observing the backend's events must not construct the desktop before its normal startup (AC-2286).
    private WorkspacesViewModel _Workspaces
    {
        get
        {
            lock (_workspaceGate)
            {
                if (_workspaces is null)
                {
                    _workspaces = cockpit().Workspaces;
                    _workspaces.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
                }
                return _workspaces;
            }
        }
    }

    public Task<Workspace> CreateWorkspaceAsync(Workspace workspace) =>
        UiThreadCall.RunAsync(() => cockpit().Workspaces.CreateWorkspaceAsync(workspace));

    public Task UpdateWorkspaceAsync(Workspace workspace) =>
        UiThreadCall.RunAsync(() => cockpit().Workspaces.UpdateWorkspaceAsync(workspace));

    public Task SelectWorkspaceAsync(string workspaceId) =>
        UiThreadCall.RunAsync(() => cockpit().Workspaces.SelectWorkspaceCommand.ExecuteAsync(workspaceId));

    public Task MoveWorkspaceAsync(string workspaceId, int index) =>
        UiThreadCall.RunAsync(() => cockpit().Workspaces.MoveWorkspaceToIndexAsync(workspaceId, index));

    public Task<bool> MoveSessionPaneAsync(string paneId, string targetWorkspaceId) => UiThreadCall.RunAsync(async () =>
    {
        var desktop = cockpit();
        if (desktop.Sessions.FirstOrDefault(session => session.PaneId == paneId) is not { } session)
        {
            return false;
        }
        await desktop.MoveSessionToWorkspaceCommand.ExecuteAsync((session, targetWorkspaceId));
        return session.WorkspaceId == targetWorkspaceId;
    });
    public Task<T> OnOwnerThreadAsync<T>(Func<Task<T>> action) =>
        Dispatcher.UIThread.CheckAccess() ? action() : Dispatcher.UIThread.InvokeAsync(action);

    public Task<T> RunExclusiveAsync<T>(Func<T> decision) => UiThreadCall.RunAsync(decision);

    public WorkspaceSettings Workspaces => _Workspaces.Settings;

    public Task<WorkspaceSettings> GetWorkspacesAsync() => UiThreadCall.Uncapped(async () =>
    {
        await _Workspaces.InitializeAsync();
        return _Workspaces.Settings;
    });

    // The Simple stand keeps its own selection (AC-1301), so the stand on screen decides which one counts.
    public string? SelectedPaneId => cockpit() is { SimpleView: var simple } desktop
        ? (simple ? desktop.SimpleSelectedSession : desktop.SelectedSession)?.PaneId
        : null;

    public bool CanCloseWorkspace(string workspaceId) => cockpit().Workspaces.CanClose(workspaceId);

    public Task<Workspace> CreateSessionsWorkspaceAsync(string name) =>
        UiThreadCall.RunAsync(() => cockpit().Workspaces.CreateSessionsWorkspaceAsync(name));

    public Task<Workspace> CreatePluginSessionsWorkspaceAsync(string pluginId, string name) =>
        UiThreadCall.Uncapped(() => _Workspaces.CreatePluginSessionsWorkspaceAsync(pluginId, name));

    public Task<bool> RenamePluginSessionsWorkspaceAsync(string pluginId, string workspaceId, string name) =>
        UiThreadCall.Uncapped(() => _Workspaces.RenamePluginSessionsWorkspaceAsync(pluginId, workspaceId, name));

    public Task<bool> SetPluginSessionsWorkspaceManagerAsync(string pluginId, string workspaceId, string? paneId, Func<bool> canAssign) =>
        UiThreadCall.Uncapped(() => _Workspaces.SetPluginSessionsWorkspaceManagerAsync(pluginId, workspaceId, paneId, canAssign));

    public Task RenameWorkspaceAsync(string workspaceId, string name) =>
        UiThreadCall.RunAsync(() => cockpit().Workspaces.RenameWorkspaceAsync((workspaceId, name)));

    // Counted by the same placement rule `list_workspaces` reports by, but wider than that roster: a plain terminal
    // counts too, since the close would kill its pty just the same. Nothing awaits between the count and the close.
    public Task<int> CloseWorkspaceIfEmptyAsync(string workspaceId) =>
        UiThreadCall.RunAsync(async () =>
        {
            var desktop = cockpit();
            var firstSessionsWorkspaceId = SessionWorkspacePlacement.FirstSessionsWorkspaceId(desktop.Workspaces.Settings);
            var occupants = desktop.AllSessions().Count(session => string.Equals(
                SessionWorkspacePlacement.Resolve(session, firstSessionsWorkspaceId), workspaceId, StringComparison.Ordinal));
            if (occupants == 0)
            {
                await desktop.CloseWorkspaceAsync(workspaceId).ConfigureAwait(true);
            }

            return occupants;
        });

    // Uncapped: the start waits on this write (AC-410), and a slow save must not turn into a failed start.
    public Task AddPaneAsync(string workspaceId, WorkspacePane pane) =>
        UiThreadCall.Uncapped(() => cockpit().PersistLaunchedPaneAsync(workspaceId, pane));

    public Task RemovePaneAsync(string workspaceId, string paneId) =>
        UiThreadCall.RunAsync(() => cockpit().Workspaces.RemovePaneAsync(workspaceId, paneId));

    public bool CanHost(PaneSessionKind kind) => cockpit().CanHostSession(kind);

    public IHostedSession? Host(SessionHostingRequest request) => UiThreadCall.Run(() => cockpit().HostSession(request));

    public Task StopAsync(IHostedSession session) =>
        session is SessionPanelHandle handle ? UiThreadCall.RunAsync(() => cockpit().StopHostedAsync(handle)) : Task.CompletedTask;

    // Called once the launch's worktree probe is done, which can be after teardown disposed the container while the
    // dispatcher still drains (Program.TearDownCockpitAsync, JourneyHost.DisposeAsync): then there is nobody to tell.
    public void SessionStarted(string paneId, string? projectId, string? projectJobId) =>
        Dispatcher.UIThread.Post(() =>
        {
            CockpitViewModel desktop;
            try
            {
                desktop = cockpit();
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            desktop.NoteSessionStarted(paneId, projectId, projectJobId);
        });

    public IAssistantSession? CreateAssistantSession() =>
        UiThreadCall.Run(() => cockpit().CreateAssistantHandle(AssistantIdentity.PaneId));

    public void ReleaseAssistantSession(IAssistantSession session) => UiThreadCall.Run(() =>
    {
        if (session is SessionPanelHandle { Pane: { } pane })
        {
            cockpit().ReleaseAssistantSession(pane);
        }
    });
}
