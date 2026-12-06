using Avalonia.Threading;
using Cockpit.Infrastructure.Plugins;
using Cockpit.App.Services;
using Cockpit.App.ViewModels;
using Cockpit.Core.Abstractions.Agents;
using Cockpit.Core.Abstractions.Assistant;
using Cockpit.Core.Abstractions.Audio;
using Cockpit.Core.Abstractions.Layout;
using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Abstractions.Notifications;
using Cockpit.Core.Abstractions.Profiles;
using Cockpit.Core.Abstractions.Projects;
using Cockpit.Core.Abstractions.SessionBehavior;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Terminal;
using Cockpit.Core.Abstractions.TranscriptDisplay;
using Cockpit.Core.Abstractions.Voice;
using Cockpit.Core.Abstractions.Workspaces;
using Cockpit.Core.Abstractions.Worktrees;
using Cockpit.Core.Layout;
using Cockpit.Core.Mcp;
using Cockpit.Core.Sessions;
using Cockpit.Core.Assistant;
using Cockpit.Infrastructure.Mcp;
using Cockpit.Infrastructure.Delegation;
using Cockpit.Core.Notifications;
using Cockpit.Core.Profiles;
using Cockpit.Core.Projects;
using Cockpit.Core.SessionBehavior;
using Cockpit.Core.Terminal;
using Cockpit.Core.TranscriptDisplay;
using Cockpit.Core.Voice;
using Cockpit.Core.Workspaces;
using Cockpit.Core.Worktrees;
using Cockpit.Infrastructure.Assistant;
using Cockpit.Infrastructure.Sessions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Microsoft.Extensions.DependencyInjection;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.Sessions;

namespace Cockpit.App.ViewTests;

/// <summary>
/// AC-719 ronde A: an assistant spawn whose folder resolves to a project starts through the same
/// <see cref="ProjectQuickStart"/> door the launcher's Start button and the sidebar's ▶ use, a failed worktree
/// isolation never raises a modal for a caller with no dialog to answer it, and the tri-state <c>isolate</c>
/// override on <c>start_agent</c> behaves exactly as documented — inherit, opt in, or a categorical refusal.
/// </summary>
[Collection("avalonia")]
public class AssistantSpawnProjectIsolationTests
{
    private const string Repository = "/repo";

    [Fact]
    public async Task SpawnWhoseDirectoryResolvesToAProject_InheritsIsolationPromptAndProjectId()
    {
        foreach (var (server, accepted) in new (string?, bool)[]
        {
            (null, true), ("", true), ("cockpit-coding", true), ("cockpit-session", true),
            ("cockpit-elevated", false), ("cockpit-assistant", false), ("unknown", false),
            ("other-project-server", true), ("off-server", false), ("oauth", false), ("project-server", true),
        })
        {
            var profile = new SessionProfile("work", new ClaudeConfig("/fake/.claude"))
            {
                SystemPrompt = "You are Olaf.",
                EnabledMcpServerNames = ["profile-only"],
            };
            var project = Project.Create("Cockpit") with
            {
                SourceDirectories = [new(Repository)],
                IsolateInWorktreeByDefault = true,
                BehaviorPrompt = "Work ticket by ticket.",
                McpOverlay = new ProjectMcpOverlay { EnabledServerNames = ["project-server"] },
            };
            var worktrees = _WorktreeManagerThatIsolatesCleanly();

            var (gateway, cockpit, trail, workspaceId) = Dispatcher.UIThread.Invoke(() => _Gateway(profile, project, worktrees));

            var result = await gateway.SpawnAsync(_Request(workspaceId) with
            {
                WorkingDirectory = Repository,
                ProjectId = project.Id,
                McpServers = server is null ? null : server.Length == 0 ? [] : [server],
            });

            if (!accepted)
            {
                Assert.False(result.Ok, $"MCP server '{server}' must be refused");
                Assert.Contains(server!, result.Error);
                Assert.Equal(result.Error, Assert.Single(trail.Entries).Refusal);
                Assert.Empty(Dispatcher.UIThread.Invoke(() => cockpit.Sessions));
                continue;
            }

            Assert.True(result.Ok, result.Error);
            var launch = Dispatcher.UIThread.Invoke(() => cockpit.Sessions.Single().LaunchResult)!;
            Assert.True(launch.IsolateInWorktree);
            Assert.Contains("Work ticket by ticket.", launch.SystemPrompt);
            Assert.Equal(project.Id, launch.ProjectId);
            if (server is not null)
            {
                Assert.Equal(server.Length == 0 ? [] : new[] { server }, launch.EnabledMcpServerNames);
                Assert.IsType<ExactMcpServerSelection>(launch.EnabledMcpServerNames);
                Assert.Equal(server.Length == 0 ? [] : new[] { server }, Assert.Single(trail.Entries).McpServers);
            }
            else
            {
                Assert.Equal(["project-server"], launch.EnabledMcpServerNames);
                Assert.Null(Assert.Single(trail.Entries).McpServers);
            }
            if (server == "project-server")
            {
                // AC-2083: an explicit list wins over the project, so the server starts without its projectId too.
                var withoutProject = await gateway.SpawnAsync(_Request(workspaceId) with { McpServers = [server] });
                Assert.True(withoutProject.Ok, withoutProject.Error);
            }
        }

        var mounts = new SessionMcpMounts();
        var managedProfile = new SessionProfile("work", new ClaudeConfig("/fake/.claude"))
        {
            EnabledMcpServerNames = ["cockpit-coding", "cockpit-orchestrator", "cockpit-terminal"],
        };
        var managedProject = Project.Create("Managed") with { Assistant = "Aura" };
        var services = new ServiceCollection();
        var brainSources = new ProjectMemorySourceRegistry();
        brainSources.Register(new("depot", "Depot", "Read it through the Depot MCP.")
        {
            BrainMcpServerName = value => value.EndsWith("@depot.acme.example", StringComparison.Ordinal) ? "depot-acme" : null,
            ListBrainsAsync = _ => Task.FromResult(Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocationsResult.Success([
                new("acme/zyra@depot.acme.example", "Zyra"),
                new("acme/aura@depot.acme.example", "Aura"),
            ])),
        });
        var (management, managedCockpit, changes, operatorDeskId) = Dispatcher.UIThread.Invoke(() => _Gateway(
            managedProfile, managedProject, _WorktreeManagerThatIsolatesCleanly(), mcpMounts: mounts, pluginServices: services,
            memorySources: brainSources, loadWorkspacesOnDemand: true));
        mounts.Bind("managed", new SessionMcpContext(managedProject, Repository, null, "work", SessionMcpManager.Assistant));
        mounts.Grant("managed", ["cockpit-session"]);
        McpRequestContext.Set("ordinary-agent");
        Assert.False((await management.ChangeSessionMcpServerAsync("managed", "cockpit-coding", true)).Ok);
        McpRequestContext.Set(AssistantIdentity.PaneId);
        foreach (var forbidden in new[] { "cockpit-elevated", "unknown", "off-server", "oauth" })
        {
            Assert.False((await management.ChangeSessionMcpServerAsync("managed", forbidden, true)).Ok);
        }
        Assert.False((await management.ChangeSessionMcpServerAsync("managed", "cockpit-session", false)).Ok);
        Assert.True((await management.ChangeSessionMcpServerAsync("managed", "other-project-server", true)).Ok);
        Assert.Contains(changes.Entries, entry => entry.Action == AssistantSpawnAction.McpAdd &&
            entry.McpServersOutsideProject is { } outside && outside.Contains("other-project-server"));
        mounts.Bind("managed", new SessionMcpContext(Project.Create("Changed"), Repository, null, "work"));
        mounts.Grant("managed", ["project-server"]);
        Assert.True(mounts.IsMounted("managed", "other-project-server"));
        Assert.Equal(SessionMcpManager.Assistant, mounts.Set("managed")?.Context?.Manager);
        mounts.RestrictDelegation("managed", DelegationService._NarrowServersFor([
            new() { Name = "cockpit-orchestrator" }, new() { Name = "cockpit-terminal" }, new() { Name = "cockpit-coding" },
        ], managedProfile, null));
        Assert.False((await management.ChangeSessionMcpServerAsync("managed", "cockpit-orchestrator", true)).Ok);
        Assert.False((await management.ChangeSessionMcpServerAsync("managed", "cockpit-terminal", true)).Ok);
        Assert.True((await management.ChangeSessionMcpServerAsync("managed", "cockpit-coding", true)).Ok);
        Assert.True((await management.ChangeSessionMcpServerAsync("managed", "other-project-server", false, byOperator: true)).Ok);
        Assert.False(mounts.IsMounted("managed", "other-project-server"));
        Assert.Contains(changes.Entries, entry => entry.Action == AssistantSpawnAction.McpRemove && entry.Caller == SpawnCaller.Operator && entry.Refusal is null);
        McpRequestContext.Set(null);
        using var provider = services.BuildServiceProvider();
        var shared = Substitute.For<ICockpitActions>();
        ICockpitActions plugin = new PluginScopedActions("owner", "Owner", shared, provider);
        ICockpitActions other = new PluginScopedActions("other", "Other", shared, provider);
        Assert.True(plugin.SupportsSessionDesks);
        Assert.True(plugin.SupportsSessionDeskManager);
        Assert.Contains(await plugin.GetSessionDesksAsync(), candidate => candidate.Id == operatorDeskId);
        var desks = await Task.WhenAll(plugin.CreateSessionDeskAsync(" Release "), plugin.CreateSessionDeskAsync("release"));
        var desk = desks[0];
        var deskId = desk.Id;
        await Dispatcher.UIThread.InvokeAsync(() => managedCockpit.Workspaces.InitializeAsync());
        Assert.Equal(deskId, desks[1].Id);
        Assert.Equal(operatorDeskId, Dispatcher.UIThread.Invoke(() => managedCockpit.Workspaces.Active?.Id));
        Assert.NotEqual(operatorDeskId, deskId);
        Assert.NotEqual(deskId, (await other.CreateSessionDeskAsync("Release")).Id);
        Assert.False(await plugin.RenameSessionDeskAsync(operatorDeskId, "Taken over"));
        Assert.False(await other.RenameSessionDeskAsync(deskId, "Taken over"));
        Assert.True(await plugin.RenameSessionDeskAsync(deskId, "Managed release"));
        Assert.Equal(deskId, (await plugin.CreateSessionDeskAsync("managed release")).Id);
        Assert.Equal("Managed release", Assert.Single(await other.GetSessionDesksAsync(), candidate => candidate.Id == deskId).Name);
        var request = new PluginSessionStartRequest("work", ProjectId: managedProject.Id, DeskId: deskId, McpServers: ["project-server", "owner-endpoint"]);
        Assert.Contains("outside", (await plugin.StartSessionAsync(request with { McpServers = ["other-endpoint"] })).Error);
        Assert.Contains("outside", (await plugin.StartSessionAsync(request with { McpServers = ["other-project-server"] })).Error);
        var augment = request with { McpServers = ["owner-endpoint"], McpServersMode = PluginSessionMcpServersMode.Augment };
        Assert.Contains("outside", (await plugin.StartSessionAsync(augment with { McpServers = ["other-project-server"] })).Error);
        var augmented = await plugin.StartSessionAsync(augment);
        Assert.True(augmented.Ok, augmented.Error);
        Assert.Contains("owner-endpoint", augmented.McpServers!);
        Assert.Contains("cockpit-orchestrator", augmented.McpServers!);
        Assert.True(await plugin.CloseSessionAsync(Assert.IsType<string>(augmented.PaneId)));
        var replaced = await plugin.StartSessionAsync(request);
        Assert.DoesNotContain("cockpit-orchestrator", replaced.McpServers!);
        var paneId = Assert.IsType<string>(replaced.PaneId);
        Assert.Equal(deskId, Dispatcher.UIThread.Invoke(() => managedCockpit.Sessions.Single(session => session.PaneId == paneId).WorkspaceId));
        var siblingDesk = await plugin.CreateSessionDeskAsync("Another release");
        Assert.False(await plugin.SetSessionDeskManagerAsync(siblingDesk.Id, paneId));
        Assert.False(await plugin.SetSessionDeskManagerAsync(operatorDeskId, null));
        var otherPaneId = Assert.IsType<string>((await other.StartSessionAsync(request with { McpServers = ["project-server"] })).PaneId);
        Assert.False(await plugin.SetSessionDeskManagerAsync(deskId, otherPaneId));
        Assert.True(await other.CloseSessionAsync(otherPaneId));
        Assert.True(await plugin.SetSessionDeskManagerAsync(deskId, paneId));
        Assert.Equal(paneId, await other.GetSessionDeskManagerAsync(deskId));
        Assert.False(await other.SetSessionDeskManagerAsync(deskId, null));
        Assert.Equal(paneId, await plugin.GetSessionDeskManagerAsync(deskId));
        Assert.True(await plugin.SetSessionDeskManagerAsync(deskId, null));
        Assert.Null(await plugin.GetSessionDeskManagerAsync(deskId));
        mounts.Bind(paneId, new SessionMcpContext(managedProject, Repository, null, "work"));
        mounts.Grant(paneId, ["project-server"]);
        Assert.False((await other.AddSessionMcpServerAsync(paneId, "owner-endpoint")).Ok);
        Assert.False((await other.GetSessionMcpSetAsync(paneId)).Ok);
        Assert.Contains("outside", (await plugin.AddSessionMcpServerAsync(paneId, "other-project-server")).Error);
        var checks = await plugin.CheckSessionMcpServersAsync("work", managedProject.Id, ["owner-endpoint", "other-project-server"]);
        Assert.Equal(new[] { true, false }, checks.Select(check => check.Ok));
        var added = await plugin.AddSessionMcpServerAsync(paneId, "owner-endpoint");
        Assert.True(added.Ok, added.Error);
        Assert.Contains((await plugin.GetSessionMcpSetAsync(paneId)).Servers, server => server.Name == "owner-endpoint");
        Assert.False(await other.CloseSessionAsync(paneId));
        Assert.True(await plugin.CloseSessionAsync(paneId));
        Assert.False(await plugin.SetSessionDeskManagerAsync(deskId, paneId));

        // AC-2394: a plugin's brain is the session's whole brain only as a registered source serves it and no other
        // brain stands; its server is then allowed, without it or for any other brain the server stays outside.
        var projectless = new PluginSessionStartRequest("work", DeskId: deskId, McpServers: ["depot-acme"]);
        Assert.Contains("outside", (await plugin.StartSessionAsync(projectless)).Error);
        Assert.Contains("not served", (await plugin.StartSessionAsync(projectless with { Brain = "acme/zyra@depot.unknown.example" })).Error);
        Assert.Contains("differs", (await plugin.StartSessionAsync(request with { Brain = "acme/zyra@depot.acme.example" })).Error);
        var brainStart = await plugin.StartSessionAsync(projectless with { Brain = "acme/zyra@depot.acme.example" });
        Assert.True(brainStart.Ok, brainStart.Error);
        Assert.Equal("depot:acme/zyra@depot.acme.example", Dispatcher.UIThread.Invoke(() =>
            managedCockpit.Sessions.Single(session => session.PaneId == brainStart.PaneId).LaunchResult)?.Profile.Assistant);
        Assert.True(await plugin.CloseSessionAsync(Assert.IsType<string>(brainStart.PaneId)));
        await Dispatcher.UIThread.InvokeAsync(() => managedCockpit.Workspaces.CloseConfirmedAsync(deskId));
        Assert.DoesNotContain(await plugin.GetSessionDesksAsync(), candidate => candidate.Id == deskId);
        Assert.False(await plugin.RenameSessionDeskAsync(deskId, "Removed"));
        Assert.False((await plugin.StartSessionAsync(request)).Ok);
        Assert.NotEqual(deskId, (await plugin.CreateSessionDeskAsync("Managed release")).Id);

        // AC-2439: a project the session is only told about brings its block and its memory server, nothing else.
        var toldProject = managedProject with
        {
            Assistant = "Zyra", BehaviorPrompt = "Keep the log.", SourceDirectories = [new(Repository)], IsolateInWorktreeByDefault = true,
        };
        var toldServices = new ServiceCollection();
        var (_, toldCockpit, _, toldDeskId) = Dispatcher.UIThread.Invoke(() => _Gateway(managedProfile, toldProject,
            _WorktreeManagerThatIsolatesCleanly(), pluginServices: toldServices));
        using var toldProvider = toldServices.BuildServiceProvider();
        var toldPlugin = new PluginScopedActions("owner", "Owner", shared, toldProvider);
        var told = new PluginSessionStartRequest("work", WorkingDirectory: Repository, DeskId: toldDeskId) { InformationProjectId = toldProject.Id };
        Assert.Contains("Available projects", (await toldPlugin.StartSessionAsync(told with { InformationProjectId = "does-not-exist" })).Error);
        Assert.Contains("not both", (await toldPlugin.StartSessionAsync(told with { ProjectId = toldProject.Id })).Error);
        foreach (var explicitList in new string[]?[] { null, [] })
        {
            var toldStart = await toldPlugin.StartSessionAsync(told with { McpServers = explicitList });
            Assert.True(toldStart.Ok, toldStart.Error);
            var toldLaunch = Dispatcher.UIThread.Invoke(() =>
                toldCockpit.Sessions.Single(session => session.PaneId == toldStart.PaneId).LaunchResult)!;
            Assert.Contains("Keep the log.", toldLaunch.SystemPrompt);
            Assert.DoesNotContain("This session runs as Zyra", toldLaunch.SystemPrompt);
            Assert.Null(toldLaunch.ProjectId);
            Assert.Null(toldLaunch.Profile.Assistant);
            Assert.False(toldLaunch.IsolateInWorktree);
            Assert.Contains("depot-acme", toldLaunch.Profile.EnabledMcpServerNames!);
            if (explicitList is not null)
            {
                Assert.Equal(["depot-acme"], toldLaunch.EnabledMcpServerNames!);
            }
        }

        var fromProjectDirectory = told with { InformationProjectId = null };
        var inheritedStart = await toldPlugin.StartSessionAsync(fromProjectDirectory);
        Assert.True(inheritedStart.Ok, inheritedStart.Error);
        var inherited = Assert.IsType<NewSessionResult>(Dispatcher.UIThread.Invoke(() =>
            toldCockpit.Sessions.Single(session => session.PaneId == inheritedStart.PaneId).LaunchResult));
        Assert.Equal(toldProject.Id, inherited.ProjectId);
        Assert.Contains("Keep the log.", inherited.SystemPrompt);
        Assert.True(inherited.IsolateInWorktree);

        var optedOutStart = await toldPlugin.StartSessionAsync(fromProjectDirectory with { DeriveProject = false });
        Assert.True(optedOutStart.Ok, optedOutStart.Error);
        var optedOut = Assert.IsType<NewSessionResult>(Dispatcher.UIThread.Invoke(() =>
            toldCockpit.Sessions.Single(session => session.PaneId == optedOutStart.PaneId).LaunchResult));
        Assert.Null(optedOut.ProjectId);
        Assert.DoesNotContain("Keep the log.", optedOut.SystemPrompt ?? string.Empty);
        Assert.False(optedOut.IsolateInWorktree);
        Assert.Equal(Repository, optedOut.WorkingDirectory);

        var namedProject = managedProject with { Assistant = "Zyra" };
        var namedServices = new ServiceCollection();
        var (_, namedCockpit, _, namedDeskId) = Dispatcher.UIThread.Invoke(() => _Gateway(managedProfile, namedProject,
            _WorktreeManagerThatIsolatesCleanly(), pluginServices: namedServices, memorySources: brainSources));
        using var namedProvider = namedServices.BuildServiceProvider();
        var namedPlugin = new PluginScopedActions("owner", "Owner", shared, namedProvider);
        var matching = projectless with { ProjectId = namedProject.Id, DeskId = namedDeskId, Brain = "acme/zyra@depot.acme.example" };
        var namedStart = await namedPlugin.StartSessionAsync(matching);
        Assert.True(namedStart.Ok, namedStart.Error);
        var namedLaunch = Assert.IsType<NewSessionResult>(Dispatcher.UIThread.Invoke(() => namedCockpit.Sessions.Single().LaunchResult));
        Assert.Equal("depot:acme/zyra@depot.acme.example", namedLaunch.Profile.Assistant);
        Assert.DoesNotContain("This session runs as Zyra", namedLaunch.SystemPrompt ?? string.Empty);
        var namedCheck = Assert.Single(await namedPlugin.CheckSessionMcpServersAsync("work", namedProject.Id, ["depot-acme"], "Zyra"));
        Assert.True(namedCheck.Ok, namedCheck.Error);

        // AC-2394 (Raymond, 27-11): a profile without a preselection allows every offered server, internal ones still not.
        var openServices = new ServiceCollection();
        var (_, _, _, openDeskId) = Dispatcher.UIThread.Invoke(() => _Gateway(managedProfile with { EnabledMcpServerNames = [] }, managedProject,
            _WorktreeManagerThatIsolatesCleanly(), pluginServices: openServices));
        using var openProvider = openServices.BuildServiceProvider();
        var openPlugin = new PluginScopedActions("owner", "Owner", shared, openProvider);
        var open = await openPlugin.CheckSessionMcpServersAsync("work", null, ["cockpit-orchestrator", "cockpit-elevated"]);
        Assert.Equal(new[] { true, false }, open.Select(check => check.Ok));
        var openStart = await openPlugin.StartSessionAsync(augment with { ProjectId = null, DeskId = openDeskId });
        Assert.True(openStart.Ok, openStart.Error);
        Assert.Contains("cockpit-orchestrator", openStart.McpServers!);
        Assert.Contains("owner-endpoint", openStart.McpServers!);
        Assert.DoesNotContain("cockpit-elevated", openStart.McpServers!);
        Assert.True(await openPlugin.CloseSessionAsync(Assert.IsType<string>(openStart.PaneId)));
    }

    [Fact]
    public async Task ADeskClosedAfterTheSpawnDecided_ButBeforeThePaneLands_IsRefused_AndNoSessionRunsOnIt()
    {
        // AC-1375, the counter-proof of the exclusivity: the gateway decides on the desk in one section and starts after it,
        // and composing the project awaits in between. Without the start's own re-check the pane lands on a desk no
        // tab shows any more — it runs, spends and cannot be reached.
        var profile = new SessionProfile("work", new ClaudeConfig("/fake/.claude"));
        var project = Project.Create("Cockpit") with { SourceDirectories = [new(Repository)] };
        var other = Workspace.Create("Other", WorkspaceType.Sessions);

        var (gateway, cockpit, trail, workspaceId) = Dispatcher.UIThread.Invoke(() => _Gateway(
            profile, project, _WorktreeManagerThatIsolatesCleanly(),
            whileComposing: host => host.Workspaces.Settings = new WorkspaceSettings { Workspaces = [other], ActiveWorkspaceId = other.Id }));

        var result = await gateway.SpawnAsync(_Request(workspaceId) with { WorkingDirectory = Repository });

        Assert.Equal("The cockpit could not start a session just now.", result.Error);
        Assert.Empty(Dispatcher.UIThread.Invoke(() => cockpit.Sessions.ToList()));
        Assert.Equal(result.Error, Assert.Single(trail.Entries).Refusal);
    }

    [Fact]
    public async Task IsolateFalse_IsRefusedOutright_BeforeAnySessionOrWorktreeIsTouched()
    {
        var profile = new SessionProfile("work", new ClaudeConfig("/fake/.claude"));
        var project = Project.Create("Cockpit") with { SourceDirectories = [new(Repository)], IsolateInWorktreeByDefault = true };
        var worktrees = _WorktreeManagerThatIsolatesCleanly();

        var (gateway, cockpit, trail, workspaceId) = Dispatcher.UIThread.Invoke(() => _Gateway(profile, project, worktrees));

        var result = await gateway.SpawnAsync(_Request(workspaceId) with { WorkingDirectory = Repository, IsolateInWorktree = false });

        Assert.False(result.Ok);
        Assert.Contains("isolate: false", result.Error);
        Assert.Empty(Dispatcher.UIThread.Invoke(() => cockpit.Sessions));
        Assert.Single(trail.Entries);
        await worktrees.DidNotReceiveWithAnyArgs().CreateForSessionAsync(default!, default, default!);
        await worktrees.DidNotReceiveWithAnyArgs().DetectRepositoryAsync(default!);
    }

    [Fact]
    public async Task FailedIsolation_RefusesWithTheReason_AndNeverShowsAModal()
    {
        // AC-719: a spawn is never interactive — a dialog on the main window would stall a turn the caller cannot
        // see, on a desk the operator may not be looking at. This is the one that used to be reachable only through
        // the operator's own New-session dialog; ronde A is what makes it reachable from a spawn at all.
        var profile = new SessionProfile("work", new ClaudeConfig("/fake/.claude"));
        var project = Project.Create("Cockpit") with { SourceDirectories = [new(Repository)], IsolateInWorktreeByDefault = true };
        var worktrees = Substitute.For<IWorktreeManager>();
        worktrees.ListAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<WorktreeRecord>());
        worktrees.DetectRepositoryAsync(Repository, Arg.Any<CancellationToken>())
            .Returns(new GitRepositoryInfo(Repository, "abc123", "main"));
        worktrees.CreateForSessionAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<WorktreeSourceHandling>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("fatal: could not create work tree"));

        var dialogs = Substitute.For<ISessionDialogService>();
        var (gateway, cockpit, _, workspaceId) = Dispatcher.UIThread.Invoke(() => _Gateway(profile, project, worktrees, dialogs));

        var result = await gateway.SpawnAsync(_Request(workspaceId) with { WorkingDirectory = Repository });

        Assert.False(result.Ok);
        Assert.Contains("worktree isolation failed", result.Error);
        Assert.Contains("could not create work tree", result.Error);
        Assert.Empty(Dispatcher.UIThread.Invoke(() => cockpit.Sessions));
        await dialogs.DidNotReceiveWithAnyArgs().ShowConfirmationDialogAsync(default!, default!, default!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALiveOrdinarySessionsWorktree_RefusesTheHeadlessSecondWriter(bool sdkProfile)
    {
        var profile = sdkProfile
            ? new SessionProfile("work", new LmStudioConfig("http://localhost:1234", "model"))
            : new SessionProfile("work", new ClaudeConfig("/fake/.claude"));
        var project = Project.Create("Cockpit") with { SourceDirectories = [new(Repository)], IsolateInWorktreeByDefault = true };

        var worktrees = Substitute.For<IWorktreeManager>();
        var (gateway, cockpit, _, workspaceId) = Dispatcher.UIThread.Invoke(() => _Gateway(profile, project, worktrees));

        var owner = Dispatcher.UIThread.Invoke(() =>
        {
            var existing = new SessionViewModel { Title = "Still running" };
            cockpit.Sessions.Add(existing);
            return existing.PaneId;
        });
        worktrees.ListAsync(Arg.Any<CancellationToken>()).Returns([
            new WorktreeRecord(owner, Repository, Repository, "someone-elses-branch", "abc123", DateTimeOffset.UnixEpoch),
        ]);
        worktrees.ReattachAsync(Repository, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new WorktreeAdmissionException(Repository, owner));

        var result = await gateway.SpawnAsync(_Request(workspaceId) with { WorkingDirectory = Repository });

        Assert.False(result.Ok);
        Assert.Contains($"Cannot start in '{Repository}'", result.Error);
        Assert.Contains($"live Cockpit session '{owner}'", result.Error);
        Assert.Contains("already owns that worktree", result.Error);
        await worktrees.Received(1).ReattachAsync(Repository, Arg.Any<string>(), Arg.Any<CancellationToken>());
        await worktrees.DidNotReceiveWithAnyArgs().CreateForSessionAsync(default!, default, default!);
    }

    [Fact]
    public async Task SpawnWithAnUnknownProjectId_IsRefused_AndNeverFallsBackToTheFolder()
    {
        var profile = new SessionProfile("work", new ClaudeConfig("/fake/.claude"));
        var project = Project.Create("Cockpit") with { SourceDirectories = [new(Repository)], DefaultProfileLabel = "work" };
        var worktrees = _WorktreeManagerThatIsolatesCleanly();

        var (gateway, cockpit, trail, workspaceId) = Dispatcher.UIThread.Invoke(() => _Gateway(profile, project, worktrees));

        // Repository would map-match the real project if resolution ever fell through to that — it must not.
        var result = await gateway.SpawnAsync(new AgentSpawnRequest(
            SpawnTarget.NamedByTheAssistant(workspaceId), ProfileLabel: null, ProjectId: "does-not-exist", WorkingDirectory: Repository));

        Assert.False(result.Ok);
        Assert.Contains("no project with id 'does-not-exist'", result.Error);
        Assert.Empty(Dispatcher.UIThread.Invoke(() => cockpit.Sessions));
        Assert.Single(trail.Entries);
    }

    private static IWorktreeManager _WorktreeManagerThatIsolatesCleanly()
    {
        var worktrees = Substitute.For<IWorktreeManager>();
        worktrees.ListAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<WorktreeRecord>());
        worktrees.DetectRepositoryAsync(Repository, Arg.Any<CancellationToken>())
            .Returns(new GitRepositoryInfo(Repository, "abc123", "main"));
        worktrees.CreateForSessionAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>(), Arg.Any<WorktreeSourceHandling>(), Arg.Any<bool>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new WorktreeRecord("owner", Repository, "/repo-wt", "ac-719-branch", "abc123", DateTimeOffset.UnixEpoch)));
        return worktrees;
    }

    private static AgentSpawnRequest _Request(string workspaceId) =>
        new(SpawnTarget.NamedByTheAssistant(workspaceId), "work");

    private static (AssistantAgentGateway Gateway, CockpitViewModel Cockpit, RecordingSpawnTrail Trail, string WorkspaceId) _Gateway(
        SessionProfile profile, Project project, IWorktreeManager worktreeManager, ISessionDialogService? dialogService = null,
        LiveSessionRegistry? liveSessions = null,
        SessionRegistry? sessionRegistry = null,
        Action<CockpitViewModel>? whileComposing = null,
        SessionMcpMounts? mcpMounts = null, IServiceCollection? pluginServices = null, IProjectMemorySourceRegistry? memorySources = null,
        bool loadWorkspacesOnDemand = false)
    {
        var sessions = sessionRegistry ?? new SessionRegistry();
        var desk = Workspace.Create("Release", WorkspaceType.Sessions);
        var settings = new WorkspaceSettings { Workspaces = [desk], ActiveWorkspaceId = desk.Id };
        var workspaceStore = loadWorkspacesOnDemand ? Substitute.For<IWorkspaceSettingsStore>() : null;
        workspaceStore?.LoadAsync(Arg.Any<CancellationToken>()).Returns(settings);

        var projectStore = Substitute.For<IProjectStore>();
        projectStore.LoadAsync(Arg.Any<CancellationToken>()).Returns(new ProjectSettings { Projects = [project] });
        var dialogs = dialogService ?? Substitute.For<ISessionDialogService>();
        var projects = TestProjects.ViewModel(projectStore, dialogs);
        projects.LoadAsync().GetAwaiter().GetResult();

        var profileStore = Substitute.For<ISessionProfileStore>();
        profileStore.LoadAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<SessionProfile>>([profile]));
        var mcpCatalog = Substitute.For<IMcpServerCatalog>();
        CockpitViewModel? composingFor = null;
        mcpCatalog.GetServersForProjectAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            whileComposing?.Invoke(composingFor ?? throw new InvalidOperationException("Composed before the cockpit was built."));
            return Task.FromResult<IReadOnlyList<McpServerConfig>>([
                new() { Name = "cockpit-coding" },
                new() { Name = "cockpit-session", AlwaysMounted = true },
                new() { Name = "cockpit-elevated", Internal = true },
                new() { Name = "cockpit-assistant", Internal = true },
                new() { Name = "owner-endpoint", CockpitHosted = true, Internal = true, ContributingPluginId = "owner" },
                new() { Name = "other-endpoint", CockpitHosted = true, Internal = true, ContributingPluginId = "other" },
                new() { Name = "off-server", Enabled = false },
                new() { Name = "oauth", Auth = McpServerAuth.OAuth },
                new() { Name = "cockpit-orchestrator" },
                new() { Name = "cockpit-terminal" },
                new() { Name = "depot-acme" },
                .. call.ArgAt<string?>(0) == project.Id ? new McpServerConfig[] { new() { Name = "project-server", ProjectLinked = true } } : [],
            ]);
        });
        mcpCatalog.GetServersAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<McpServerConfig>>([
            new() { Name = "other-project-server", ProjectLinked = true },
            new() { Name = "project-server", ProjectLinked = true },
        ]));
        mcpCatalog.GetMemoryServerNamesAsync(project.Id, Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<string>>(["depot-acme"]));
        var composer = new SessionStartComposer(
            projectStore, mcpCatalog, Substitute.For<ITtySessionProviderResolver>(), new ProjectMemorySourceRegistry(), worktreeManager);
        var quickStart = new ProjectQuickStart(profileStore, composer);

        var notificationSettingsStore = Substitute.For<INotificationSettingsStore>();
        notificationSettingsStore.LoadAsync().Returns(new NotificationSettings());
        var transcriptDisplaySettingsStore = Substitute.For<ITranscriptDisplaySettingsStore>();
        transcriptDisplaySettingsStore.LoadAsync().Returns(new TranscriptDisplaySettings());
        var sessionBehaviorSettingsStore = Substitute.For<ISessionBehaviorSettingsStore>();
        sessionBehaviorSettingsStore.LoadAsync().Returns(new SessionBehaviorSettings());
        var layoutSettingsStore = Substitute.For<ILayoutSettingsStore>();
        layoutSettingsStore.LoadAsync().Returns(new LayoutSettings());
        var voiceSettingsStore = Substitute.For<IVoiceSettingsStore>();
        voiceSettingsStore.LoadAsync().Returns(new VoiceSettings());
        var terminalSettingsStore = Substitute.For<ITerminalSettingsStore>();
        terminalSettingsStore.LoadAsync().Returns(new TerminalSettings());

        var cockpit = new CockpitViewModel(
            () => new SessionViewModel(),
            () => new TtyViewModel(),
            dialogs,
            Substitute.For<IAudioCaptureService>(),
            Substitute.For<IAudioPlaybackService>(),
            Substitute.For<IAttentionNotifier>(),
            notificationSettingsStore,
            transcriptDisplaySettingsStore,
            sessionBehaviorSettingsStore,
            layoutSettingsStore,
            voiceSettingsStore,
            terminalSettingsStore,
            workspaceSettingsStore: workspaceStore,
            sessionProfileStore: profileStore,
            worktreeManager: worktreeManager,
            projects: projects,
            projectQuickStart: quickStart,
            liveSessions: liveSessions,
            sessionRegistry: sessions);
        if (workspaceStore is null)
        {
            cockpit.Workspaces.Settings = settings;
        }
        composingFor = cockpit;

        var trail = new RecordingSpawnTrail();
        var launcher = DesktopLauncher.Over(cockpit, sessions, worktreeManager, mcpCatalog);
        var gateway = AssistantAgentGatewayGraph.Over(
                cockpit,
                sessions,
                profileStore,
                trail,
                Substitute.For<IWorkspaceAgentGateway>(),
                Substitute.For<IAgentMessageInbox>(),
                Substitute.For<IAgentNotifyAuditLog>(),
                Substitute.For<IPluginProviderRegistry>(),
                new SessionWatcher(Substitute.For<IAgentMessageInbox>()),
                Substitute.For<IAssistantSessionHost>(),
                worktreeManager,
                mcpServerCatalog: mcpCatalog,
                mcpMounts: mcpMounts, launcher: launcher, memorySources: memorySources, sessionStartComposer: composer);
        pluginServices?.AddSingleton<ISessionLauncher>(launcher).AddSingleton<IAssistantAgentGateway>(gateway);
        return (gateway, cockpit, trail, desk.Id);
    }

    private sealed class RecordingSpawnTrail : IAssistantSpawnAuditLog
    {
        public List<AssistantSpawnAuditEntry> Entries { get; } = [];

        public Task RecordAsync(AssistantSpawnAuditEntry entry, CancellationToken cancellationToken = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AssistantSpawnAuditEntry>> ReadRecentAsync(int limit = 200, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AssistantSpawnAuditEntry>>([.. Enumerable.Reverse(Entries)]);
    }
}
