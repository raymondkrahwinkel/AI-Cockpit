using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Cockpit.Core;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Assistant;
using Cockpit.Core.Abstractions.Clones;
using Cockpit.Core.Abstractions.Delegation;
using Cockpit.Core.Abstractions.Hotkeys;
using Cockpit.Core.Abstractions.Notifications;
using Cockpit.Core.Abstractions.Plugins;
using Cockpit.Core.Abstractions.Profiles;
using Cockpit.Core.Abstractions.Projects;
using Cockpit.Core.Abstractions.Screenshots;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Shell;
using Cockpit.Core.Abstractions.Terminal;
using Cockpit.Core.Abstractions.Voice;
using Cockpit.Core.Abstractions.Workspaces;
using Cockpit.Core.Abstractions.Worktrees;
using Cockpit.Core.Assistant;
using Cockpit.Core.Plugins;
using Cockpit.Core.Secrets;
using Cockpit.Core.Sessions.Tty;
using Cockpit.Core.Workspaces;
using Cockpit.Infrastructure.Agents;
using Cockpit.Infrastructure.Backup;
using Cockpit.Infrastructure.Ci;
using Cockpit.Infrastructure.Configuration;
using Cockpit.Infrastructure.HeavyRuns;
using Cockpit.Infrastructure.Hotkeys;
using Cockpit.Infrastructure.Mcp;
using Cockpit.Infrastructure.Notifications;
using Cockpit.Infrastructure.Plugins;
using Cockpit.Infrastructure.Projects;
using Cockpit.Infrastructure.Sessions;
using Cockpit.Infrastructure.Usage;
using Cockpit.Infrastructure.Vault;
using Cockpit.Infrastructure.Worktrees;
using Cockpit.Plugins.Abstractions;

namespace Cockpit.Infrastructure.Hosting;

// AC-1381: the backend's startup, for the desktop and for a process with no App. It comes in steps because the desktop
// runs its single-instance guard and its plugin pass in between; each step keeps the moment it had in `Program.cs`.
public sealed class CockpitBackend
{
    private readonly ConcurrentStack<IHostedService> _startedHostedServices = new();

    private Task? _reconcile;
    private bool _pluginSettingsSeeded;
    private bool _pluginsInitialized;
    private int _plannersRequested;
    private readonly bool _enableStorageMaintenance;

    private CockpitBackend(ServiceProvider services, bool enableStorageMaintenance)
    {
        Services = services;
        _enableStorageMaintenance = enableStorageMaintenance;
    }

    public ServiceProvider Services { get; }
    public IEnumerable<IHostedService> StartedHostedServices => _startedHostedServices;

    // Before the single-instance guard, and before anything can spawn: scrub inherited session identity (AC-42),
    // terminal identity (#58) and credentials. AC-1351: the bootstrap connect key is one of those credentials, so it
    // is taken for the node's door first and never reaches a session.
    public static void ScrubInheritedEnvironment()
    {
        ConnectKeyBootstrapEnvironment.Capture();

        var markers = new List<string>();
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && TtyEnvironment.IsHostControlled(key))
            {
                markers.Add(key);
            }
        }

        foreach (var key in markers)
        {
            // Managed + native (libc) both: Skia and a spawned child read the native environ via getenv, so a
            // managed-only removal would leave the stripped variable leaking through.
            ProcessEnvironment.Remove(key);
        }

        // A terminal-specific TERM (e.g. xterm-ghostty) is what the SvcSystems/Skia render stack keys off,
        // drawing every line underlined; normalise anything that is not already the generic value.
        var term = Environment.GetEnvironmentVariable("TERM");
        if (!string.IsNullOrEmpty(term) && !string.Equals(term, TtyEnvironment.TermValue, StringComparison.OrdinalIgnoreCase))
        {
            ProcessEnvironment.Assign("TERM", TtyEnvironment.TermValue);
        }
    }

    // Once this process is the cockpit. The bare AI_COCKPIT marker reaches every nested agent regardless of spawn path
    // (#45 D4); MSBuild workers otherwise outlive their build. Then, before any state access, restrict legacy
    // world-readable files and remove crash-left --mcp-config files containing bearer headers.
    public static void MarkProcess()
    {
        ProcessEnvironment.Assign("AI_COCKPIT", "1");
        ProcessEnvironment.Assign("MSBUILDDISABLENODEREUSE", "1");
        CredentialFileHousekeeping.Run();
    }

    // A GUI or AppImage launch hands this process a PATH without the user's bin directories (AC-19), and a session not
    // resumed after a crash still has its processes (AC-1093). Both are dealt with before any session of this run.
    public static void RepairProcess(ILoggerFactory loggerFactory)
    {
        StartupPathRepair.Run(loggerFactory.CreateLogger(typeof(StartupPathRepair)));
        StaleSessionProcessSweep.Run(loggerFactory.CreateLogger(typeof(StaleSessionProcessSweep)));
        VaultSecretFiles.SweepStale(CockpitConfigPath.Default, loggerFactory.CreateLogger<VaultSecretFiles>());
    }

    // AC-1510: settings taken over from another machine land before the container exists, so nothing has read them yet.
    // AC-1827: public so the desktop runs it as its own splash step; `Build` still does it unless told it was done.
    public static void ApplyIncomingSettings(ILoggerFactory loggerFactory)
    {
        var syncLogger = loggerFactory.CreateLogger<SettingsCarrierSync>();
        try
        {
            SettingsCarrierSync.ApplyIncomingAsync(CockpitConfigPath.Default, syncLogger).GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            syncLogger.LogWarning(exception, "Applying the settings taken over from another machine failed");
        }
    }

    // Core and the no-frontend defaults, then Infrastructure and whatever `frontend` adds; the last registration wins,
    // so a desktop's own seams replace the defaults. AC-1392: then plugin phase 1, before the container is built,
    // so a plugin's ConfigureServices registers on top of all of it (#14).
    public static CockpitBackend Build(
        ILoggerFactory loggerFactory,
        Action<IServiceCollection>? frontend = null,
        PluginStartup plugins = PluginStartup.None,
        System.Net.IPAddress? nodeListenAddress = null,
        bool applyIncomingSettings = true,
        bool enableStorageMaintenance = false,
        StartupTimeline? startupTimeline = null)
    {
        using var phase = startupTimeline?.Measure("host build");
        var services = new ServiceCollection();
        ManagedConfigKeys.Log = loggerFactory.CreateLogger(typeof(ManagedConfigKeys));

        if (applyIncomingSettings)
        {
            ApplyIncomingSettings(loggerFactory);
        }

        services.AddSingleton<ILoggerFactory>(loggerFactory);
        services.AddLogging();
        services.AddCore();
        services.AddSingleton(new Core.Swarm.SwarmHost(frontend is null ? Core.Swarm.SwarmHostKind.Server : Core.Swarm.SwarmHostKind.Desktop));
        _AddNoFrontendDefaults(services);
        services.AddInfrastructure().AddServices(
            typeof(Cockpit.Core.DependencyInjection).Assembly,
            typeof(Cockpit.Infrastructure.DependencyInjection).Assembly);
        services.AddSingleton<IPluginAdministration, PluginAdministration>();
        if (frontend is null)
        {
            // AC-1357: nobody sits at a backend without a frontend, so it is away; a host with one keeps its own detector.
            services.AddSingleton<IPresenceDetector, AwayPresenceDetector>();
            // AC-1467: and nobody sees its sessions, so it says what the desktop's view model would have said.
            services.AddSingleton<IHostedService, SessionAttentionNotifications>();
            services.AddSingleton<ServerRestartSignal>();
        }

        frontend?.Invoke(services);
        if (nodeListenAddress is not null)
        {
            services.AddSingleton(new NodeListenAddress(nodeListenAddress));
        }

        if (plugins != PluginStartup.None)
        {
            using var pluginPhase = startupTimeline?.Measure("plugins");
            _LoadPlugins(services, loggerFactory, plugins == PluginStartup.SafeMode, withoutFrontend: frontend is null, startupTimeline);
        }

        CockpitBackend? built = null;
        services.AddSingleton(_ => built ?? throw new InvalidOperationException("The backend is resolved from its own container only once built."));
        built = new CockpitBackend(services.BuildServiceProvider(), enableStorageMaintenance);
        return built;
    }

    // The hosted services first: the MCP permission server must run before the first session spawns a CLI. Then the
    // worktree reconcile and state compaction, against one saved-pane roster so restorable panes are not treated as
    // orphans (AC-85/AC-409/AC-410), registered with the gate before it starts so a restore waits for it.
    public void Start(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var service in Services.GetServices<IHostedService>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            _startedHostedServices.Push(service);
            service.StartAsync(cancellationToken).GetAwaiter().GetResult();
        }

        cancellationToken.ThrowIfCancellationRequested();
        var reconcile = ReconcileWorktreesAndCompactStateAsync(
            Services.GetRequiredService<IWorktreeManager>(),
            Services.GetRequiredService<ISessionStateStore>(),
            Services.GetRequiredService<IWorkspaceSettingsStore>());
        Services.GetRequiredService<IWorktreeReconcileGate>().SignalStarted(reconcile);
        _reconcile = reconcile;

        // Reconcile the repository-clone registry too (AC-90): forget any clone whose folder disappeared since last
        // run so the reuse check and the list reflect what is on disk. Fire-and-forget, and it only drops registry
        // entries — a clone folder that still exists is never deleted, because it may hold uncommitted work.
        _ = Services.GetRequiredService<IRepositoryCloneManager>().ReconcileAsync();
    }

    // AC-1392: plugin phase 2's first backend step, where the desktop had it in App. The declared secret keys before
    // any settings are read, or ciphertext could reach a plugin; the terminal and shell switches before any session can
    // start. True when a key was declared, which can turn a stored value into a credential.
    public bool SeedPluginSettings()
    {
        if (Services.GetService<PluginManager>() is not { } plugins || _pluginSettingsSeeded)
        {
            return false;
        }

        _pluginSettingsSeeded = true;

        // ponytail: blocks on its store loads, as the whole plugin startup does (_LoadPlugins, PluginStorage.ForPlugin):
        // synchronous by design, before the UI or on its thread with loads that never capture it. Ceiling: an async
        // startup that awaits these, once a frontend needs one.
        var declared = Services.GetRequiredService<IPluginSecretFieldStore>().LoadAsync().GetAwaiter().GetResult()
            .Concat(plugins.Loaded.SelectMany(discovered => discovered.Manifest.SecretKeys))
            .ToList();
        if (declared.Count > 0)
        {
            SecretKeyHolder.Shared.Declare(declared);
        }

        // AC-34/AC-1066: a session that launches before the operator ever opens Options still gets the saved choice.
        Services.GetRequiredService<ITerminalAccessSwitch>().Enabled =
            Services.GetRequiredService<ITerminalAccessSettingsStore>().LoadAsync().GetAwaiter().GetResult().Enabled;
        Services.GetRequiredService<IShellAccessSwitch>().Enabled =
            Services.GetRequiredService<IShellAccessSettingsStore>().LoadAsync().GetAwaiter().GetResult().Enabled;

        return declared.Count > 0;
    }

    // AC-1392: plugin phase 2's backend half — before the planners and the restore. Seeds the settings above if the
    // frontend has not, then every plugin's Initialize with the host `hostFor` builds, a windowless one by default.
    public void InitializePlugins(Func<DiscoveredPlugin, ICockpitPlugin, ICockpitHost>? hostFor = null, Action? initializeFrontend = null)
    {
        if (Services.GetService<PluginManager>() is not { } plugins)
        {
            return;
        }

        SeedPluginSettings();
        plugins.Initialize(hostFor ?? BackendHostFor(), initializeFrontend);
        _pluginsInitialized = true;
    }

    // Test seam: runs first inside the background start, standing in for a planner that is slow to start.
    internal Action? BeforePlanners { get; set; }

    // AC-1889: the planners off the caller's thread, so a frontend can show its window first. Never throws: a planner
    // that fails is logged, and the task still completes. Whatever must be up before the first frame stays out of here.
    public Task StartPlannersInBackgroundAsync()
    {
        var logger = Services.GetRequiredService<ILoggerFactory>().CreateLogger<CockpitBackend>();
        if (Interlocked.Exchange(ref _plannersRequested, 1) == 1)
        {
            logger.LogInformation("Planners already started.");
            return Task.CompletedTask;
        }

        return Task.Run(() =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                BeforePlanners?.Invoke();
                StartPlanners();
                logger.LogInformation("Planners started in {ElapsedMs} ms.", clock.ElapsedMilliseconds);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "The planners did not start; a background watcher may be missing until the next start.");
            }
        });
    }

    // AC-1380's planners. Never before `Start`: the worktree planner's crash net assumes the startup sweep has run, and
    // the rest read a registry the reconcile's roster decides. The Depot watcher polls only what its `BoundProjects`
    // names, which a frontend that owns a project list sets before this.
    public void StartPlanners()
    {
        if (_reconcile is null)
        {
            throw new InvalidOperationException("The planners start after the startup reconcile, and Start has not run it yet.");
        }

        // AC-1392: nor before the plugins' Initialize, which registers the providers and endpoints a planner may reach.
        if (Services.GetService<PluginManager>() is not null && !_pluginsInitialized)
        {
            throw new InvalidOperationException("The planners start after the plugins' Initialize, and InitializePlugins has not run it yet.");
        }

        // AC-1380: the session registry reads are thread-safe from any thread (AC-1373), and every planner below
        // ticks on a threadpool thread.
        var sessionRegistry = Services.GetRequiredService<ISessionRegistry>();

        // AC-634: watch the branches the sessions are on for a failing CI check. The watch set is the live sessions
        // rather than a configured list, so a worktree opened later is followed without anyone saying so.
        if (Services.GetService<CiWatcher>() is { } ciWatcher)
        {
            ciWatcher.Watching = () =>
            [
                .. sessionRegistry.All
                    .Where(session => !string.IsNullOrWhiteSpace(session.WorkingDirectory))
                    .Select(session => new WatchedCheckout(session.PaneId, session.Title, session.WorkingDirectory ?? string.Empty,
                        session.PlacedWorkspaceId)),
            ];
            ciWatcher.Start();
        }

        // AC-640: the same shape one layer along, for the sessions the assistant armed a watch on with
        // `watch_session`. Started with nothing watched, unlike the CI one: it only ever follows what it was asked to.
        if (Services.GetService<SessionWatcher>() is { } sessionWatcher)
        {
            sessionWatcher.Probe = SessionWatcher.ProbeOf(sessionRegistry);
            sessionWatcher.Start();
        }

        if (Services.GetService<SessionMonitor>() is { } sessionMonitor)
        {
            sessionMonitor.Watching = () => sessionRegistry.All;
            sessionMonitor.Start();
        }

        // AC-656: and give every pane a turn as soon as its own inbox has mail, instead of leaving it for that
        // pane's next turn or tool call to notice. Unlike SessionWatcher this needs nothing armed — every live pane
        // is checked, the assistant included (`All` does not carry it; `cockpit-agents` reaches it anyway).
        if (Services.GetService<InboxWakeScheduler>() is { } inboxWakeScheduler)
        {
            inboxWakeScheduler.Panes = () =>
            [
                AssistantIdentity.PaneId,
                .. sessionRegistry.All.Select(session => session.PaneId),
            ];
            inboxWakeScheduler.Start();
        }

        // AC-1706: and nudge a session the assistant started once when a turn ends without a closing; that wake above
        // turns the nudge into its turn.
        Services.GetService<StallNudger>()?.Start(sessionRegistry);
        Services.GetService<HomeFolderWatcher>()?.Start(sessionRegistry, Services.GetService<IDelegationService>());

        // AC-1719: first fold what is older than 90 days into day aggregates, before the recorder reads or appends.
        // Blocks this thread; fine, as the cockpit calls StartPlanners off the UI thread (AC-1889).
        Services.GetService<SessionDayRetention>()?.Run();

        // AC-1717: and keep every session's busy/idle, operator actions and statuslines in `session-timeline.jsonl`.
        Services.GetService<SessionTimelineRecorder>()?.Start(sessionRegistry);

        // AC-643: and keep the worktree crash net ticking after the startup sweep, against the sessions that are
        // live at that moment — a worktree whose owner crashed at noon is reconciled then, not at the next restart.
        if (Services.GetService<WorktreeReconciler>() is { } worktreeReconciler)
        {
            // AC-654: asked of the liveness registry rather than the grid, because a pane-only answer misses the
            // sessions that run without one (a delegated task, AC-106) and sweeps the worktree out from under them.
            var liveSessions = Services.GetService<ILiveSessionRegistry>();
            worktreeReconciler.LiveSessionIds = liveSessions is { } registry
                ? () => registry.LiveSessionIds
                : () => sessionRegistry.All.Select(session => session.PaneId).ToList();
            worktreeReconciler.Start();
        }

        // AC-1502: the scheduled backup, here so a headless server makes it too.
        Services.GetService<ScheduledBackup>()?.Start();

        // AC-1535: the machine's load, sampled from the start, so the heavy-run queue's first decision is no guess.
        Services.GetService<MachineResources>()?.Start();
        if (_enableStorageMaintenance)
        {
            Services.GetService<Cockpit.Core.Diagnostics.IDockerStorageMaintenance>()?.Start();
        }

        // AC-894: poll every Depot-bound project's checksum for a change made elsewhere. AC-1570: the first pass runs at
        // once, and the catalog (which hands the watcher its projects, loading its settings on demand) must exist by then.
        _ = Services.GetService<IProjectCatalog>();
        Services.GetService<DepotSyncWatcher>()?.Start();

        // AC-1510: after the plugins' Initialize, where a carrier registers.
        Services.GetService<SettingsCarrierSync>()?.Start();

        // AC-644: the same crash net one layer up, for the claims a session that never closed left standing.
        if (Services.GetService<StaleClaimReaper>() is { } claimReaper)
        {
            claimReaper.LivePaneIds = () =>
            [
                // The assistant, which `All` does not carry, holds claims like anyone else: `cockpit-agents`
                // is AlwaysMounted and reaches it too. Left out, its own claims would be reaped on the first tick.
                AssistantIdentity.PaneId,
                .. sessionRegistry.All.Select(session => session.PaneId),
            ];
            claimReaper.Start();
        }
    }

    // AC-1442: the teardown without App, by `Program.TearDownCockpitAsync`'s rules, under one deadline: the sessions in
    // parallel get its first half (AC-1124), the listeners in reverse and the container what is left of it. A session
    // keeps its record and worktree, as a desktop shutdown keeps them for the restore (AC-410).
    public async Task StopAsync(TimeSpan budget)
    {
        using var deadline = new CancellationTokenSource(budget);
        using var sessionsDeadline = new CancellationTokenSource(budget / 2);
        var logger = Services.GetRequiredService<ILoggerFactory>().CreateLogger<CockpitBackend>();

        // AC-1444: the doors stay open until the listeners stop, so the launcher closes first: a start through any of
        // them (the node API, delegation, a plugin) is refused, and one already registered is in the count below.
        if (Services.GetService<ISessionLauncher>() is SessionLauncher launcher)
        {
            await launcher.CloseAsync().ConfigureAwait(false);
        }

        IDisposable?[] planners =
        [
            Services.GetService<HomeFolderWatcher>(),
            Services.GetService<CiWatcher>(), Services.GetService<SessionWatcher>(), Services.GetService<SessionMonitor>(),
            Services.GetService<InboxWakeScheduler>(), Services.GetService<StallNudger>(), Services.GetService<SessionTimelineRecorder>(),
            Services.GetService<WorktreeReconciler>(), Services.GetService<DepotSyncWatcher>(), Services.GetService<StaleClaimReaper>(),
            Services.GetService<ScheduledBackup>(), Services.GetService<SettingsCarrierSync>(),
        ];
        foreach (var planner in planners)
        {
            try
            {
                planner?.Dispose();
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "{Planner} failed to stop.", planner?.GetType().Name);
            }
        }

        var registry = Services.GetRequiredService<SessionRegistry>();
        var hosting = Services.GetRequiredService<ISessionHosting>();
        var sessions = registry.All.OfType<IHostedSession>().Where(session => !session.IsEmbedded).ToList();
        if (registry.Assistant is IHostedSession assistant)
        {
            sessions.Add(assistant);
        }

        await Task.WhenAll(sessions.Select(session => _StopSessionAsync(session, registry, hosting, sessionsDeadline.Token, budget / 4, logger))).ConfigureAwait(false);

        foreach (var service in Services.GetServices<IHostedService>().Reverse())
        {
            await _WithinAsync(service.StopAsync(deadline.Token), deadline.Token, service.GetType().Name, logger).ConfigureAwait(false);
        }

        await _WithinAsync(Services.DisposeAsync().AsTask(), deadline.Token, "The service container", logger).ConfigureAwait(false);
    }

    // A step cut off by the deadline is left to finish on its own, and a fault it ends in later is still logged.
    private static async Task _WithinAsync(Task step, CancellationToken deadline, string what, ILogger logger)
    {
        try
        {
            await step.WaitAsync(deadline).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            logger.LogWarning("{What} did not stop within the stop's deadline; stopping without it.", what);
            _ = step.ContinueWith(
                late => logger.LogWarning(late.Exception, "{What} failed to stop after the deadline.", what),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "{What} failed to stop.", what);
        }
    }

    // The stop the launcher's own teardown starts with. One still going at the deadline has its process tree ended, as
    // taken before the stop let go of the runtime; the anchors close only at the end of a dispose that is wedged.
    private static async Task _StopSessionAsync(IHostedSession session, SessionRegistry registry, ISessionHosting hosting, CancellationToken deadline, TimeSpan killGrace, ILogger logger)
    {
        using var process = _ProcessOf(session);
        var stop = Task.CompletedTask;
        try
        {
            if (ReferenceEquals(registry.Assistant, session))
            {
                registry.UnregisterAssistant();
            }
            else if (registry.Find(session.PaneId) == session)
            {
                registry.Unregister(session.PaneId);
            }

            stop = hosting.StopAsync(session);
            await stop.WaitAsync(deadline).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            logger.LogWarning("Session {PaneId} did not stop within its share of the deadline; ending its process tree.", session.PaneId);
            if (process is not null)
            {
                CommandRunnerProcess._KillTree(process);
                await _ConfirmEndedAsync(process, session.PaneId, killGrace, logger).ConfigureAwait(false);
            }

            _ = stop.ContinueWith(
                late => logger.LogWarning(late.Exception, "Session {PaneId} failed to stop after the deadline.", session.PaneId),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Session {PaneId} failed to stop.", session.PaneId);
        }
    }

    // The tree kill swallows a refusal (access denied), so whether the process is really gone is checked here, within
    // a grace taken from the same deadline: one still running is named in the log rather than left running unseen.
    private static async Task _ConfirmEndedAsync(System.Diagnostics.Process process, string paneId, TimeSpan grace, ILogger logger)
    {
        using var settle = new CancellationTokenSource(grace);
        try
        {
            await process.WaitForExitAsync(settle.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Session {PaneId}: process {ProcessId} is still running after its tree was ended; it is left behind.", paneId, process.Id);
        }
        catch (InvalidOperationException exception)
        {
            logger.LogWarning(exception, "Session {PaneId}: whether process {ProcessId} ended could not be checked.", paneId, process.Id);
        }
    }

    private static System.Diagnostics.Process? _ProcessOf(IHostedSession session)
    {
        try
        {
            return session is SessionHostHandle { ProcessId: { } processId } ? System.Diagnostics.Process.GetProcessById(processId) : null;
        }
        catch (ArgumentException)
        {
            // Already gone: nothing of it is left to end.
            return null;
        }
    }

    // Read the saved AI-pane roster once so worktree reconciliation and state compaction cannot disagree, and
    // compaction can safely drop state for panes that will not be restored (AC-410).
    private static async Task ReconcileWorktreesAndCompactStateAsync(
        IWorktreeManager worktreeManager,
        ISessionStateStore sessionStateStore,
        IWorkspaceSettingsStore workspaceSettingsStore)
    {
        var restorablePaneIds = await SessionRestoreRoster.PaneIdsAsync(workspaceSettingsStore).ConfigureAwait(false);

        // At fresh start, retain roster worktrees for possible restore; outside it, remove clean worktrees, retain
        // dirty ones, and prune stale Git metadata (AC-85).
        await worktreeManager.ReconcileAsync(restorablePaneIds).ConfigureAwait(false);

        // Fold duplicate session-state records left by earlier runs (AC-409), now against the same roster: a pane
        // no longer named in cockpit.json has its state dropped instead of kept forever. Run after the reconcile
        // above so a worktree it just kept for a restorable pane is never the one compaction treats as gone.
        await sessionStateStore.CompactAsync(restorablePaneIds).ConfigureAwait(false);
    }

    // Plugin phase 1 (#14): install what this build ships, discover, and instantiate and configure each plugin that may
    // load; a failure is logged and the backend continues without plugins. Safe mode discovers but loads none (AC-478).
    // AC-1403: without a frontend, a backend part that reaches for Avalonia is refused with its reason.
    private static void _LoadPlugins(
        IServiceCollection services, ILoggerFactory loggerFactory, bool safeMode, bool withoutFrontend, StartupTimeline? startupTimeline)
    {
        var diagnostics = new PluginDiagnostics(safeMode);
        services.AddSingleton(diagnostics);
        services.AddSingleton<IPluginDiagnostics>(diagnostics);
        var manager = new PluginManager(loggerFactory.CreateLogger<PluginManager>(), diagnostics, safeMode);
        try
        {
            // Before discovery, for first-run availability; best-effort, so a failure cannot hide installed plugins.
            _InstallBundledPlugins(loggerFactory);
#if DEBUG
            // Dev inner loop only: replace already-installed first-party plugins with their freshly built bytes.
            _RefreshDevPlugins(loggerFactory);
#endif

            // The one pass that applies a staged update or a marked removal: no plugin is loaded yet.
            IReadOnlyList<DiscoveredPlugin> discovered;
            using (startupTimeline?.Measure("plugin discovery", summarize: false))
            {
                discovered = new PluginBootstrap()
                    .ApplyPendingChangesAndDiscoverAsync(AbstractionsContract.Version).GetAwaiter().GetResult();
            }

            manager.LoadAndConfigure(discovered, services,
                new PluginActivator(loggerFactory.CreateLogger<PluginActivator>(), withoutFrontend).Activate, startupTimeline);

            // AC-2025: copies of versions that are no longer installed, and of plugins that are off, are dropped.
            if (!safeMode)
            {
                PluginShadow.Sweep(PluginBootstrap.PluginsRoot, discovered.Where(plugin => plugin.Decision == PluginLoadDecision.Load));
            }
        }
        catch (Exception exception)
        {
            loggerFactory.CreateLogger<CockpitBackend>().LogError(exception, "Plugin discovery failed; continuing without plugins.");
        }

        services.AddSingleton(manager);
        services.AddSingleton(manager.McpProviders);
    }

    private static void _InstallBundledPlugins(ILoggerFactory loggerFactory)
    {
        var bundledRoot = Path.Combine(AppContext.BaseDirectory, BundledPluginInstaller.BundledFolderName);

        try
        {
            var installed = new BundledPluginInstaller(loggerFactory.CreateLogger<BundledPluginInstaller>())
                .InstallAsync(bundledRoot, PluginBootstrap.PluginsRoot)
                .GetAwaiter()
                .GetResult();

            if (installed.Count > 0)
            {
                loggerFactory.CreateLogger<CockpitBackend>().LogInformation(
                    "Installed the plugins shipped with this build: {Plugins}", string.Join(", ", installed));
            }
        }
        catch (Exception exception)
        {
            loggerFactory.CreateLogger<CockpitBackend>().LogWarning(
                exception, "Could not install the bundled plugins; continuing with whatever is already installed.");
        }
    }

#if DEBUG
    // Refreshes already-installed first-party plugins from their freshly built output (see DevPluginInstaller).
    private static void _RefreshDevPlugins(ILoggerFactory loggerFactory)
    {
        try
        {
            var refreshed = new DevPluginInstaller(loggerFactory.CreateLogger<DevPluginInstaller>())
                .InstallAsync(PluginBootstrap.PluginsRoot)
                .GetAwaiter()
                .GetResult();

            if (refreshed.Count > 0)
            {
                loggerFactory.CreateLogger<CockpitBackend>().LogInformation(
                    "Refreshed first-party plugins from the dev build: {Plugins}", string.Join(", ", refreshed));
            }
        }
        catch (Exception exception)
        {
            loggerFactory.CreateLogger<CockpitBackend>().LogWarning(
                exception, "Could not refresh dev plugins; continuing with whatever is already installed.");
        }
    }
#endif

    // The windowless host for every plugin, sharing one observer, one actions surface and one cache file (AC-1294). AC-1509:
    // the desktop hands it to a plugin's first-start part too, which runs before there is a window to build its own host on.
    public Func<DiscoveredPlugin, ICockpitPlugin, ICockpitHost> BackendHostFor()
    {
        var registrationStore = Services.GetRequiredService<IPluginRegistrationStore>();
        var secretFieldStore = Services.GetRequiredService<IPluginSecretFieldStore>();
        var cache = PluginCacheStore.ForStateRoot(Services.GetService<ILogger<PluginCacheStore>>());
        var sessions = new PluginBackendSessionObserver(Services.GetRequiredService<ISessionRegistry>(), Services);
        var actions = new PluginBackendActions(
            Services.GetRequiredService<ISessionProfileStore>(),
            Services.GetRequiredService<IDelegationService>(),
            Services.GetService<ISessionLauncher>(),
            Services.GetService<Cockpit.Core.Abstractions.Agents.IWorkspaceAgentCoordinator>());
        var diagnostics = Services.GetRequiredService<PluginDiagnostics>();
        var plugins = Services.GetService<PluginManager>();

        return (discovered, plugin) => new PluginBackendHost(
            discovered.FolderId,
            discovered.Manifest.Name,
            Services,
            PluginStorage.ForPlugin(discovered, registrationStore, secretFieldStore),
            sessions,
            actions,
            diagnostics,
            plugin.GetType(),
            cache.CreateFor(discovered.FolderId),
            discovered.Manifest.Capabilities,
            plugins?.RuntimeFor(discovered.FolderId));
    }

    // AC-1378/AC-1439: the one launcher everywhere; without a frontend it keeps the desks as saved and hosts its sessions
    // itself. A desktop registers its own desks, hosting and assistant factory, and never reads the saved desks here.
    private static void _AddNoFrontendDefaults(IServiceCollection services)
    {
        services.AddSingleton<ISessionDesks>(provider =>
        {
            var workspaces = provider.GetRequiredService<IWorkspaceSettingsStore>();

            // ponytail: blocks on the desk load; safe while the backend path has no SynchronizationContext to deadlock on.
            // Ceiling: a host that resolves this on a context thread (a UI thread) could hang; then load the desks in Start.
            return new StoreSessionDesks(
                workspaces.LoadAsync().GetAwaiter().GetResult(), workspaces, provider.GetRequiredService<ISessionRegistry>());
        });
        services.AddSingleton<ISessionHosting, BackendSessionHosting>();
        services.AddSingleton<Cockpit.Infrastructure.Sessions.Tty.ServerTerminals>();
        services.AddSingleton<IAssistantSessionFactory, BackendAssistantSessions>();
        services.AddSingleton<ISessionLauncher, SessionLauncher>();
        services.AddSingleton<IProjectComposer, BackendProjectComposer>();
        services.AddSingleton<IAssistantConversation, HostAssistantConversation>();
        services.AddSingleton<IExternalLinkOpener, NoBrowserLinkOpener>();
        services.AddSingleton<IUiHitchProbe, NoUiHitchProbe>();
        services.AddSingleton<IDesktopDisplays, NoDesktopDisplays>();
        services.AddSingleton<IGlobalHotkeyService, NoOpGlobalHotkeyService>();
        services.AddSingleton<IPresenceDetector, NoOpPresenceDetector>();
    }
}

// AC-1392: whether Build runs plugin phase 1. None for a backend that carries no plugins (a test, a probe); SafeMode
// discovers them but instantiates none (AC-478).
public enum PluginStartup
{
    None,
    Load,
    SafeMode,
}
