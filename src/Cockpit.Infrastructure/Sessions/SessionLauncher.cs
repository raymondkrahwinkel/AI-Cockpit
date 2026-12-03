using System.Runtime.CompilerServices;
using Cockpit.Core.Assistant;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Worktrees;
using Cockpit.Core.Mcp;
using Cockpit.Core.Profiles;
using Cockpit.Core.Projects;
using Cockpit.Core.Sessions;
using Cockpit.Core.Workspaces;
using Cockpit.Core.Worktrees;
using Cockpit.Core.WorkingPaths;
using Cockpit.Infrastructure.Agents;
using Cockpit.Infrastructure.Sessions.Tty;
using Microsoft.Extensions.Logging;

namespace Cockpit.Infrastructure.Sessions;

// AC-1378/AC-1439: the one start path, for the desktop, the assistant, the node tools and the API alike. It composes,
// admits, persists and records; `ISessionHosting` only makes the session, so a frontend's pane is its host's one owner.
public sealed class SessionLauncher(
    ISessionDesks desks,
    ISessionHosting hosting,
    SessionRegistry registry,
    SessionStartComposer composer,
    ITtySessionProviderResolver? ttyProviders = null,
    IWorktreeManager? worktrees = null,
    SessionStateRecorder? stateRecorder = null,
    ISessionStartObserver? startObserver = null,
    ProfileSessionLimit? limit = null,
    IConversationIndex? conversations = null,
    ISessionTranscriptStore? transcripts = null,
    SessionMcpMounts? mcpMounts = null,
    ILogger<SessionLauncher>? logger = null) : ISessionLauncher
{
    private bool _closed;
    private readonly ConditionalWeakTable<ISessionHandle, string> _pluginOwners = new();

    public Task<T> RunExclusiveAsync<T>(Func<T> decision) => desks.RunExclusiveAsync(decision);

    public WorkspaceSettings Workspaces => desks.Workspaces;

    internal Task<WorkspaceSettings> GetWorkspacesAsync() => desks.GetWorkspacesAsync();

    internal Task<Workspace> CreatePluginSessionsWorkspaceAsync(string pluginId, string name) =>
        desks.CreatePluginSessionsWorkspaceAsync(pluginId, name);

    internal Task<bool> RenamePluginSessionsWorkspaceAsync(string pluginId, string workspaceId, string name) =>
        desks.RenamePluginSessionsWorkspaceAsync(pluginId, workspaceId, name);

    internal Task<bool> SetPluginSessionsWorkspaceManagerAsync(string pluginId, string workspaceId, string? paneId) =>
        desks.SetPluginSessionsWorkspaceManagerAsync(pluginId, workspaceId, paneId, () =>
            paneId is null || FindPluginSession(paneId, pluginId) is { IsTerminal: false } session
                && session.PlacedWorkspaceId == workspaceId);

    internal async Task<string?> GetSessionDeskManagerAsync(string workspaceId)
    {
        await desks.GetWorkspacesAsync().ConfigureAwait(false);
        var channel = new WorkspaceAgentChannel(desks, registry);
        var manager = await channel.RunAsync(() => channel.Manager(workspaceId)).ConfigureAwait(false);
        return manager == AssistantIdentity.PaneId ? null : manager;
    }

    public bool CanCloseWorkspace(string workspaceId) => desks.CanCloseWorkspace(workspaceId);

    public bool ProfileHasTtyRoute(SessionProfile profile) => hosting.CanHost(PaneSessionKind.Tty) && TtyRoute.Exists(profile, ttyProviders);

    public Task<Project?> FindProjectByIdAsync(string projectId) => composer.FindProjectAsync(projectId);

    // AC-1444: a backend's stop closes the launcher first, in the section a start registers in, so no session lands
    // after the stop has counted the ones it ends. A start that comes later is refused with the reason.
    public Task CloseAsync() => RunExclusiveAsync(() => _closed = true);

    public async Task<LaunchedSession?> StartSessionAsync(SessionLaunchRequest request)
    {
        var askedForTty = request.Kind == PaneSessionKind.Tty;
        request = await composer.ComposeAsync(request).ConfigureAwait(false);
        if (request.RoleFailure is { } roleFailure)
        {
            return new LaunchedSession(string.Empty, request.SessionName ?? request.Profile.Label, null, FailureReason: roleFailure);
        }
        var profile = request.Profile;
        var kind = request.Kind ?? PaneSessionKind.Sdk;
        if (kind == PaneSessionKind.Tty && (!hosting.CanHost(PaneSessionKind.Tty) || (!askedForTty && !hosting.HostsTtyByDefault)))
        {
            // AC-1524: a host without a terminal has no TTY route, so whatever asked for one (the profile's default
            // included) runs as the SDK session the host can make. Decided here so every caller follows it.
            kind = PaneSessionKind.Sdk;
            request = request with { Kind = kind };
        }

        if (!hosting.CanHost(kind))
        {
            return null;
        }

        // AC-410: a pane a restart brought back is registered, recorded and waiting; naming it starts that one.
        var paneId = request.PaneId ?? Guid.NewGuid().ToString("n");
        var waiting = registry.Find(paneId) as IHostedSession;
        if (waiting is { AwaitsStart: false } || (waiting is null && registry.Find(paneId) is not null))
        {
            throw new InvalidOperationException($"Pane '{paneId}' is already running.");
        }

        // AC-2026: reserved before anything is hosted, so a start and a delegation cannot both take the last place.
        if (limit?.TryAdmit(profile, paneId) is { } full)
        {
            throw new ProfileSessionLimitException(full);
        }

        try
        {
            return await _StartAdmittedAsync(request, kind, paneId, waiting).ConfigureAwait(false);
        }
        finally
        {
            limit?.Release(paneId);
        }
    }

    private async Task<LaunchedSession?> _StartAdmittedAsync(SessionLaunchRequest request, PaneSessionKind kind, string paneId, IHostedSession? waiting)
    {
        var profile = request.Profile;
        var name = waiting?.Title ?? _NameOf(request);
        var workingDirectory = request.WorkingDirectory;
        // A provider can key its history by cwd. Preserve its original fallback for a resume without a recorded path.
        var resumes = request.IsRestoring || request.Resume?.IsResuming == true;
        if (!resumes && string.IsNullOrWhiteSpace(workingDirectory) && string.IsNullOrWhiteSpace(request.ProjectId))
        {
            workingDirectory = await _DefaultWorkingDirectoryAsync(request.WorkspaceId, paneId).ConfigureAwait(false);
        }
        else if (resumes && string.Equals(workingDirectory, SessionScratch.PathFor(paneId), DirectoryPath.Comparison))
        {
            workingDirectory = await _CreateScratchAsync(paneId).ConfigureAwait(false);
        }
        var admitted = await WorktreeAdmission.AdmitAsync(
            worktrees, paneId, profile.Label, workingDirectory, request.IsolateInWorktree == true && !request.RunUnisolated).ConfigureAwait(false);
        if (admitted.Decision is { } decision)
        {
            return new LaunchedSession(string.Empty, name, null, decision);
        }
        if (request.StartingPluginId is not null && admitted.Notice is { } notice)
        {
            return new LaunchedSession(string.Empty, name, null,
                new NeedsWorktreeDecision(request.WorkingDirectory, notice.Message));
        }

        var hosted = waiting ?? await _HostAsync(request, paneId, name, kind, admitted).ConfigureAwait(false);
        if (hosted is null)
        {
            return null;
        }

        try
        {
            if (waiting is not null && admitted.WorktreeBranch is { } reattached)
            {
                await waiting.SetWorktreeBranchAsync(reattached).ConfigureAwait(false);
            }

            // AC-1080: a resumed conversation repaints its recorded log before the first turn.
            if (request.Resume is { } resume)
            {
                await hosted.PrepareRecordedTranscriptAsync(resume).ConfigureAwait(false);
            }

            var brainInstruction = await composer.BrainInstructionAsync(request).ConfigureAwait(false);
            var brain = await composer.BrainAsync(request).ConfigureAwait(false);
            var selection = McpServerRegistryFilter.EffectiveProviderSelection(request.EnabledMcpServerNames, profile);
            if (selection is not null && composer.BrainServer(brain) is { } brainServer && !selection.Contains(brainServer))
            {
                selection = selection is ExactMcpServerSelection exact
                    ? new ExactMcpServerSelection(exact.Append(brainServer)) { AssistantManaged = exact.AssistantManaged }
                    : selection.Append(brainServer).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            var manager = new WorkspaceAgentChannel(desks, registry).Manager(hosted.PlacedWorkspaceId ?? request.WorkspaceId);
            var instructed = request with
            {
                EnabledMcpServerNames = selection,
                LaunchOptions = SessionStartComposer.WithWorktreeConfinement(
                    SessionStartComposer.WithInstructions(request.LaunchOptions, request.SystemPrompt, request.ProjectJobId is not null, brainInstruction,
                        brain, manager),
                    admitted.WorktreeBranch is not null),
            };
            if (request.StartingPluginId is { } startingPluginId && request.PluginOwnedMcpNames is { } ownedNames)
            {
                mcpMounts?.RestrictPluginOwnedServers(paneId, startingPluginId, ownedNames);
            }
            // AC-2162: establish profile/place before a fast provider reports its conversation id.
            if (stateRecorder is not null)
            {
                var permissionMode = kind == PaneSessionKind.Sdk || request.Profile.Provider is SessionProvider.ClaudeCli
                    ? request.PermissionMode ?? SessionPermissionModes.Default
                    : null;
                await stateRecorder.RecordSessionStartedAsync(
                    paneId, request.Profile, admitted.WorkingDirectory,
                    worktreePath: admitted.WorktreeBranch is not null ? admitted.WorkingDirectory : null,
                    worktreeBranch: admitted.WorktreeBranch, permissionMode, role: request.Role).ConfigureAwait(false);
            }
            await hosted.StartAsync(instructed, admitted.WorkingDirectory).ConfigureAwait(false);

            // Stopped while it came up: the stop found no runtime yet, so this one would run with no pane to reach it.
            if (registry.Find(paneId) != hosted)
            {
                await _TearDownAsync(hosted).ConfigureAwait(false);
                return null;
            }
        }
        catch when (waiting is null)
        {
            // A session that never came up goes, record and all, and the reason travels to the caller. A restored pane
            // stays, as it always did, and can be offered again.
            registry.Unregister(paneId);
            await _TearDownAsync(hosted).ConfigureAwait(false);
            await desks.RemovePaneAsync(request.WorkspaceId, paneId).ConfigureAwait(false);
            throw;
        }

        await _RecordStartAsync(hosted, request, admitted).ConfigureAwait(false);

        bool? promptDelivered = string.IsNullOrWhiteSpace(request.Prompt)
            ? null
            : await hosted.SubmitPromptWhenReadyAsync(request.Prompt).ConfigureAwait(false) ?? false;
        if (request.StartingPluginId is { } pluginId)
        {
            if (!ReferenceEquals(registry.Find(paneId), hosted))
            {
                return null;
            }
            _pluginOwners.Add(hosted, pluginId);
        }
        return new LaunchedSession(paneId, name, promptDelivered, UnisolatedNotice: admitted.Notice, RoleWarning: request.RoleWarning);
    }

    private async Task<string> _DefaultWorkingDirectoryAsync(string workspaceId, string paneId)
    {
        var projectIds = await RunExclusiveAsync(() => Workspaces.Workspaces.FirstOrDefault(desk => desk.Id == workspaceId)?
            .Panes.Select(pane => pane.ProjectId).OfType<string>().Where(id => id.Length > 0).Distinct().Take(2).ToArray() ?? [])
            .ConfigureAwait(false);
        if (projectIds is [var projectId]
            && (await composer.FindProjectAsync(projectId).ConfigureAwait(false))?.SourceDirectory is { Length: > 0 } directory
            && Directory.Exists(directory))
        {
            return directory;
        }

        return await _CreateScratchAsync(paneId).ConfigureAwait(false);
    }

    private async Task<string> _CreateScratchAsync(string paneId)
    {
        await SessionScratchCleanup.PendingFor(paneId).ConfigureAwait(false);
        return SessionScratch.Create(paneId, message => logger?.LogWarning("{Message}", message));
    }

    // Hosted, registered and recorded, in that order; null when the desk stopped holding sessions meanwhile.
    private async Task<IHostedSession?> _HostAsync(SessionLaunchRequest request, string paneId, string name, PaneSessionKind kind, AdmittedDirectory admitted)
    {
        // AC-1332: the handle carries who asked for it, so the pane it lands as is stamped before anything lists it.
        var nameIsChosen = !request.NameIsComposed && !string.IsNullOrWhiteSpace(request.SessionName);
        IHostedSession? hosted = null;
        bool registered;
        try
        {
            hosted = hosting.Host(new SessionHostingRequest(paneId, name, nameIsChosen, kind, request, admitted.WorkingDirectory, admitted.WorktreeBranch));

            // Registered in the same section that checks the desk, so a close counting its sessions sees this one.
            registered = hosted is not null
                && await RunExclusiveAsync(() => _IsSessionsDesk(request.WorkspaceId) && registry.Find(paneId) is null && _Register(hosted)).ConfigureAwait(false);
        }
        catch
        {
            // A UI that did not answer in time: the worktree admitted for this pane and whatever was made go with it.
            await _AbandonAsync(paneId, hosted).ConfigureAwait(false);
            throw;
        }

        if (hosted is null || !registered)
        {
            await _AbandonAsync(paneId, hosted).ConfigureAwait(false);
            return null;
        }

        // AC-410: written before the session starts, never after: a crash in between leaves at most a pane that does not
        // come back, never one that comes back describing a session that never started this way.
        try
        {
            await desks.AddPaneAsync(request.WorkspaceId, new WorkspacePane(paneId, PaneKind.AiSession)
            {
                ProfileId = request.Profile.Label,
                SessionKind = kind,
                WorkingDirectory = request.WorkingDirectory,
                Title = name,
                NameIsChosen = nameIsChosen,
                ProjectId = request.ProjectId,
                StartedByTheAssistant = request.StartedByTheAssistant,
            }).ConfigureAwait(false);
        }
        catch
        {
            await _AbandonAsync(paneId, hosted).ConfigureAwait(false);
            throw;
        }

        return hosted;
    }

    // Unregistered only while it is still this one, then stopped, with its admitted worktree released.
    private async Task _AbandonAsync(string paneId, IHostedSession? hosted)
    {
        if (hosted is not null && registry.Find(paneId) == hosted)
        {
            registry.Unregister(paneId);
        }

        if (hosted is not null)
        {
            await _TearDownAsync(hosted).ConfigureAwait(false);
        }
        else if (worktrees is not null)
        {
            await _ReleaseWorktreeAsync(paneId).ConfigureAwait(false);
        }
    }

    public async Task StopSessionAsync(string paneId)
    {
        if (registry.Find(paneId) is not IHostedSession { IsEmbedded: false } hosted)
        {
            return;
        }

        await _StopSessionAsync(hosted).ConfigureAwait(false);
    }

    internal async Task<bool> ClosePluginSessionAsync(string paneId, string pluginId)
    {
        return FindPluginSession(paneId, pluginId) is { } hosted && await _StopSessionAsync(hosted).ConfigureAwait(false);
    }

    internal IHostedSession? FindPluginSession(string paneId, string pluginId)
    {
        if (string.IsNullOrWhiteSpace(paneId) || string.Equals(paneId, AssistantIdentity.PaneId, StringComparison.Ordinal)
            || registry.Find(paneId) is not IHostedSession { IsEmbedded: false } hosted
            || !_pluginOwners.TryGetValue(hosted, out var owner) || !string.Equals(owner, pluginId, StringComparison.Ordinal))
        {
            return null;
        }

        return hosted;
    }

    private async Task<bool> _StopSessionAsync(IHostedSession hosted)
    {
        // A frontend's pane closes itself, record and worktree included; a backend host is the launcher's to clear.
        if (hosted is not (SessionHostHandle or BackendTtySession))
        {
            await hosting.StopAsync(hosted).ConfigureAwait(false);
            return true;
        }

        if (!registry.TryUnregister(hosted))
        {
            return false;
        }

        await _RecordConversationAsync(hosted, closed: true).ConfigureAwait(false);
        await _TearDownAsync(hosted).ConfigureAwait(false);
        await desks.RemovePaneAsync(hosted.WorkspaceId, hosted.PaneId).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> SetSessionNameAsync(string paneId, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || registry.Find(paneId) is not { IsEmbedded: false } handle
            || !await handle.SetNameAsync(name).ConfigureAwait(false))
        {
            return false;
        }
        if (desks is StoreSessionDesks stored)
        {
            await stored.RenamePaneAsync(handle.WorkspaceId, paneId, name.Trim()).ConfigureAwait(false);
            await _RecordConversationAsync(handle).ConfigureAwait(false);
        }
        return true;
    }

    public Task<Workspace> CreateSessionsWorkspaceAsync(string name) => desks.CreateSessionsWorkspaceAsync(name);

    public Task RenameWorkspaceAsync(string workspaceId, string name) => desks.RenameWorkspaceAsync(workspaceId, name);

    public Task<int> CloseWorkspaceIfEmptyAsync(string workspaceId) => desks.CloseWorkspaceIfEmptyAsync(workspaceId);

    // A second session on the same project is "Cockpit 2", not a second "Cockpit" (AC-324). Only a composed name is
    // numbered: a name somebody typed starts exactly as typed.
    private string _NameOf(SessionLaunchRequest request)
    {
        var given = request.SessionName?.Trim();
        var name = string.IsNullOrEmpty(given) ? request.Profile.Label : given;
        if (!request.NameIsComposed && !string.IsNullOrEmpty(given))
        {
            return name;
        }

        var taken = registry.All.Where(handle => !handle.IsEmbedded).Select(handle => handle.Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unique = name;
        for (var number = 2; taken.Contains(unique); number++)
        {
            unique = $"{name} {number}";
        }

        return unique;
    }

    // Written once, after the start: which worktree this session owns (AC-409), then the badge for a folder that is a
    // cockpit worktree it does not own (AC-633), then what the frontend keeps about the project (AC-490).
    private async Task _RecordStartAsync(IHostedSession hosted, SessionLaunchRequest request, AdmittedDirectory admitted)
    {
        if (admitted.WorktreeBranch is null && admitted.WorkingDirectory is { Length: > 0 } directory)
        {
            try
            {
                if ((await WorktreeAdmission.MatchingAsync(worktrees, directory).ConfigureAwait(false))?.Branch is { } branch)
                {
                    await hosted.SetWorktreeBranchAsync(branch).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // A badge is never worth a started session: an unreadable registry or a path git rejects leaves it off.
            }
        }

        startObserver?.SessionStarted(hosted.PaneId, request.ProjectId, request.ProjectJobId);
        await _RecordConversationAsync(hosted).ConfigureAwait(false);
    }

    private Task _RecordConversationAsync(ISessionHandle handle, bool closed = false)
    {
        if (conversations is null || handle is not SessionHostHandle)
        {
            return Task.CompletedTask;
        }
        var now = DateTimeOffset.UtcNow;
        return conversations.RecordAsync(new ConversationRecord(handle.PaneId, handle.Title, handle.ProjectId,
            handle.WorkingDirectory, handle.ActiveProfileLabel, handle.ProviderId, handle.LiveState.CliSessionId,
            handle.LiveState.CliSessionId is null ? SessionConversationIdState.Unknown : SessionConversationIdState.Known,
            now, now, handle.SessionStatus.ToString(), closed ? now : null, handle.StartedByTheAssistant, false,
            (transcripts as SessionTranscriptLog)?.LogPath(handle.PaneId)));
    }

    // Keyed on the pane, as the desktop's close is: a clean worktree goes with its branch, one holding work is retained.
    // Released here too for a pane that never landed, which no close will ever reach.
    private async Task _TearDownAsync(IHostedSession hosted)
    {
        await hosting.StopAsync(hosted).ConfigureAwait(false);
        await _ReleaseWorktreeAsync(hosted.PaneId).ConfigureAwait(false);
    }

    private async Task _ReleaseWorktreeAsync(string paneId)
    {
        if (worktrees is null)
        {
            return;
        }

        try
        {
            await worktrees.ReleaseAsync(paneId).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Left for the startup reconcile, as on the desktop.
        }
    }

    private bool _IsSessionsDesk(string workspaceId) =>
        desks.Workspaces.Workspaces.Any(workspace => workspace.Id == workspaceId && workspace.Type == WorkspaceType.Sessions);

    private bool _Register(ISessionHandle handle)
    {
        if (_closed)
        {
            throw new CockpitStoppingException();
        }

        registry.Register(handle);
        return true;
    }
}
