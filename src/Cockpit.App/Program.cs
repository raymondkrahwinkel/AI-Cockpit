using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Cockpit.App.Composition;
using Cockpit.App.Plugins;
using Cockpit.App.Services;
using Cockpit.App.ViewModels;
using Cockpit.App.Views;
using Cockpit.Core;
using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Configuration;
using Cockpit.Core.Layout;
using Cockpit.Core.Rendering;
using Cockpit.Core.Startup;
using Cockpit.Core.Updates;
using Cockpit.Infrastructure.Assistant;
using Cockpit.Infrastructure.BackendApi;
using Cockpit.Infrastructure.Configuration;
using Cockpit.Infrastructure;
using Cockpit.Infrastructure.Hosting;
using Cockpit.Infrastructure.Layout;
using Cockpit.Infrastructure.Plugins;
using Cockpit.Infrastructure.Provisioning;
using Cockpit.Infrastructure.Rendering;
using Cockpit.Infrastructure.Voice;
using Velopack;

namespace Cockpit.App;

sealed class Program
{
    private static RenderingSettings? _startupRenderingSettings;
    internal static RenderBackendChoice? StartupRenderBackend => _startupRenderingSettings?.Backend;
    internal static string? StartupGpuDeviceName => _startupRenderingSettings?.GpuDeviceName;

    // AC-883: internal rather than private so a view test can populate the container and then prove a pane did
    // *not* reach into it. With it null, "resolved nothing" and "was never allowed to resolve" look identical.
    public static volatile IServiceProvider Services = null!;

    // AC-1827: null for a start with no splash (a remote window, the tests).
    internal static StartupSequence? Startup { get; private set; }
    internal static Task? StartupWork { get; private set; }
    internal static WindowBounds? StartupMainBounds { get; private set; }
    internal static StartupTimeline? Timeline { get; private set; }
    private static readonly TaskCompletionSource _avaloniaReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly CancellationTokenSource _startupStopping = new();
    private static IDisposable? _avaloniaStartup;

    // AC-1505: what `--provision` brought in and AC-1506 applied; a failure opens the wizard with its reason.
    internal static ProvisioningOutcome? Provisioning { get; set; }

    // How long a restart-launched instance waits for the outgoing one to release the single-instance claim before
    // giving up. The outgoing side is hard-exited by the exit watchdog within a few seconds (bug #32), and the
    // wait returns the moment the claim frees — this is only the ceiling for a shutdown that drags.
    private static readonly TimeSpan RestartHandoffWait = TimeSpan.FromSeconds(10);

    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // Velopack must run first so its headless install/update passes cannot touch ordinary startup state
        // (AC-385). Auto-apply only on the operator's request, never for the headless children below (AC-738).
        VelopackApp.Build().SetAutoApplyOnStartup(_AppliesAStagedUpdate(args)).Run();

        // Calibration, dictation and a screenshot each finish without the cockpit ever starting, and all of them
        // have to be answered here — above the single-instance guard, which would otherwise stand them down
        // against the operator's running cockpit. `HeadlessRoutes` holds the list and the reasoning.
        if (HeadlessRoutes.TryRun(args, out var headlessExitCode))
        {
            Environment.Exit(headlessExitCode);

            return;
        }

        // AC-1487: a window on one connect server, with a root of its own and no backend. It reaches none of the steps below.
        if (RemoteInstance.ServerNameFrom(args) is { } remoteServer)
        {
            _RunRemoteWindow(args, remoteServer);

            return;
        }

        // AC-1381: the backend's own startup steps, each at the moment it had here; see `CockpitBackend` for what each does.
        CockpitBackend.ScrubInheritedEnvironment();

        // Acquire before housekeeping or plugin installation can delete files used by another cockpit (AC-4).
        // Development uses separate state; a marked restart waits through the intentional old/new overlap bounded
        // by the exit watchdog.
        var restartHandoff = args.Contains(AppRestartService.RestartArgument);
        using var singleInstance = SingleInstanceGuard.TryAcquire(
            CockpitBuild.IsDevelopment,
            restartHandoff ? RestartHandoffWait : TimeSpan.Zero);
        if (singleInstance is null)
        {
            _ShowAlreadyRunningNotice(args);

            return;
        }

        // Mark this process — and therefore every session it spawns — as running inside AI-Cockpit, then restrict
        // leftover credential files before any state access. Set before anything can spawn a session.
        CockpitBackend.MarkProcess();
        if (OperatingSystem.IsWindows())
        {
            _startupRenderingSettings = RenderBackendConfig.Read();
            _SetBrowserGpuArguments(_startupRenderingSettings.GpuDeviceName);
        }

        var logPath = CockpitBuild.LogPath;

        // One logger factory shared between the pre-container plugin pass (below) and DI, so both write
        // to the same file — a second FileLoggerProvider would truncate the log a second time at startup.
        using var fileLogger = new Cockpit.App.Logging.FileLoggerProvider(logPath);
        // AC-2444: the Depot plugin (mobile relay, pairing) and the OAuth sign-in lines, kept apart for days.
        using var connectionsLogger = new Cockpit.App.Logging.FileLoggerProvider(
            Path.Combine(Path.GetDirectoryName(logPath) ?? string.Empty, "connections.log"),
            category => category.StartsWith("Cockpit.Plugin.Depot", StringComparison.Ordinal)
                || category.StartsWith("Cockpit.Infrastructure.Mcp.McpOAuth", StringComparison.Ordinal));
        using var loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.AddConsole();
            builder.AddProvider(fileLogger);
            builder.AddProvider(connectionsLogger);
        });
        using var installationInstance = InstallationInstanceGuard.Acquire(
            loggerFactory.CreateLogger<InstallationInstanceGuard>());

        // First line of every run, so the kept previous log says which process it was and how it was started —
        // a restart handoff and a hand launch leave the same trail otherwise.
        Cockpit.App.Logging.LifecycleLog.Use(loggerFactory);
        Cockpit.App.Logging.LifecycleLog.Write(
            $"Cockpit {Cockpit.Core.Plugins.HostVersionInfo.Current} starting: pid {Environment.ProcessId}, args [{string.Join(' ', ProvisioningEntry.RedactArguments(args))}].");

        var timeline = new StartupTimeline(loggerFactory.CreateLogger<StartupTimeline>());
        Timeline = timeline;
        var audioSpike = args.Contains("--audio-spike");
        // AC-1827: the heavy half of the start is the splash's first two steps; the single-instance claim above stays first.
        Startup = new StartupSequence();
        Startup.AddCore("Loading settings…", _ => _OnStaThread(() =>
        {
            _startupStopping.Token.ThrowIfCancellationRequested();
            using var phase = timeline.Measure("host settings");
            // Up front, before anything resolves a tool or spawns a session: the PATH repair and the stale-process sweep.
            CockpitBackend.RepairProcess(loggerFactory);

            // AC-1505: route D, before any plugin loads. A restart is the same run going on, so it does not fetch again.
            if (!restartHandoff && ProvisioningEntry.UrlFromArguments(args) is { } provisionUrl)
            {
                Provisioning = ProvisioningEntry.ProvisionAsync(
                    provisionUrl,
                    args.Contains(ProvisioningEntry.ReapplyArgument),
                    CockpitBuild.StateRoot,
                    loggerFactory.CreateLogger("Cockpit.Provisioning"), _startupStopping.Token).GetAwaiter().GetResult();
            }

            CockpitBackend.ApplyIncomingSettings(loggerFactory);
        }), essential: true);
        Startup.AddCore("Loading plugins…", async _ =>
        {
            if (!audioSpike)
            {
                await _avaloniaReady.Task.WaitAsync(_startupStopping.Token).ConfigureAwait(false);
            }

            await _OnStaThread(() =>
            {
                _startupStopping.Token.ThrowIfCancellationRequested();
                // AC-2039: an unfinished start turns off the named plugin or enters safe mode.
                var attempt = StartupAttempt.Begin(loggerFactory.CreateLogger<StartupAttempt>());
                var backend = CockpitBackend.Build(
                    loggerFactory,
                    services =>
                    {
                        AddDesktop(services, loggerFactory);
                        services.AddSingleton(attempt);
                    },
                    args.Contains(PluginManager.SafeModeArgument) || attempt.SafeMode ? PluginStartup.SafeMode : PluginStartup.Load,
                    applyIncomingSettings: false,
                    enableStorageMaintenance: true,
                    startupTimeline: timeline);
                if (!_PublishServices(backend.Services))
                {
                    attempt.Complete();
                    backend.Services.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    _startupStopping.Token.ThrowIfCancellationRequested();
                }

                if (!audioSpike)
                {
                    using var phase = timeline.Measure("host start");
                    backend.Start(_startupStopping.Token);
                }
            }).ConfigureAwait(false);
        }, essential: true);

        if (audioSpike)
        {
            Startup.RunPendingAsync().GetAwaiter().GetResult();
            timeline.Complete("audio spike");
            AudioSpike.RunAsync(Services).GetAwaiter().GetResult();
            return;
        }

        // Log and handle recoverable dispatcher/render exceptions so one plugin surface cannot take down every
        // session and workspace. Fatal conditions still exit through their own paths.
        var uptime = System.Diagnostics.Stopwatch.StartNew();
        var lastRenderClockRecovery = Cockpit.App.Diagnostics.RenderClockRecovery.NeverRecovered;
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, exceptionEvent) =>
        {
            // Not from the container: teardown disposes it while the dispatcher still drains, and the net must not throw.
            var logger = loggerFactory.CreateLogger("Cockpit.App.UIThread");

            // AC-1236: read the tree before anything else, while it still carries what the cut pass left unfinished.
            if (Cockpit.App.Diagnostics.RenderClockRecovery.IsCutOff(exceptionEvent.Exception))
            {
                Cockpit.App.Diagnostics.LayoutLoopReport.Record(
                    _OpenWindows(), Cockpit.App.Diagnostics.LayoutLoopReport.RecordPathFor(logPath), logger);
            }

            logger.LogError(exceptionEvent.Exception, "Unhandled UI-thread exception caught by the global net; the cockpit stays up.");

            if (Cockpit.App.Diagnostics.RenderClockRecovery.ShouldRecover(
                    exceptionEvent.Exception, uptime.Elapsed - lastRenderClockRecovery))
            {
                lastRenderClockRecovery = uptime.Elapsed;
                logger.LogWarning("renderclock restart requested after a cut-off layout pass (AC-1104).");
                _RequestRenderClockRestart();
            }

            exceptionEvent.Handled = true;
        };

        // The Kestrel hosts' ConsoleLifetime swallows SIGTERM (AC-2057); only the first signal, once the UI is up, is routed into the quit route.
        var quitRequested = 0;
        var signals = OperatingSystem.IsWindows()
            ? []
            : new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGQUIT }.Select(signal =>
                PosixSignalRegistration.Create(signal, context =>
                {
                    if (Application.Current is not App app || Interlocked.Exchange(ref quitRequested, 1) == 1)
                    {
                        return;
                    }

                    context.Cancel = true;
                    Cockpit.App.Logging.LifecycleLog.Write($"{signal} received; requesting a quit.");
                    Avalonia.Threading.Dispatcher.UIThread.Post(app.RequestQuit);
                })).ToList();

        var exitCode = 0;
        try
        {
            _avaloniaStartup = timeline.Measure("Avalonia/UI");
            var app = BuildAvaloniaApp();
            StartupMainBounds = StartupWindowBounds.ReadMain();
            // Prepare settings alongside Avalonia. Plugin and host startup wait for the desktop to be ready.
            StartupWork = Startup.RunPendingAsync();
            exitCode = app.StartWithClassicDesktopLifetime(args);
        }
        catch (Exception exception)
        {
            exitCode = 1;
            Cockpit.App.Logging.LifecycleLog.Write($"Desktop lifetime failed: {exception}");
        }
        finally
        {
            Interlocked.Exchange(ref _avaloniaStartup, null)?.Dispose();
            Cockpit.App.Logging.LifecycleLog.Write("Desktop lifetime ended; tearing down sessions and exiting.");

            DisposeCockpit();
            timeline.Complete(exitCode == 0 ? "desktop lifetime ended" : "failed");
            fileLogger.Flush();
            GC.KeepAlive(signals);
            Environment.Exit(exitCode);
        }
    }

    internal static void CompleteAvaloniaStartup()
    {
        Interlocked.Exchange(ref _avaloniaStartup, null)?.Dispose();
        _avaloniaReady.TrySetResult();
    }

    private static bool _PublishServices(IServiceProvider services)
    {
        lock (_teardownGate)
        {
            if (_startupStopping.IsCancellationRequested)
            {
                return false;
            }

            Services = services;
            return true;
        }
    }

    // The desktop's own registrations on top of the backend's: its scanned services, which replace the backend's
    // no-frontend defaults. The plugins' own registrations follow in the backend's plugin phase 1 (#14).
    // AC-1422: internal so the journeys build this composition itself rather than a copy of it that could drift.
    internal static void AddDesktop(IServiceCollection services, ILoggerFactory loggerFactory)
    {
        services.AddDesktopInfrastructure();
        if (Startup is not null)
        {
            services.AddSingleton(Startup);
        }

        services.AddServices(typeof(Program).Assembly);

        // AC-1379: the scan registers the assistant's host over the plain presence; the desktop's hears a controller come
        // and go on the UI thread, which its chip is bound to. Last wins, and the scanned interface forwards to this one.
        services.AddSingleton(provider => ActivatorUtilities.CreateInstance<AssistantSessionHost>(
            provider, new UiThreadControllerPresence(provider.GetRequiredService<INodeControllerPresence>())));

        // AC-1392: the UI half of the plugin lifecycle, over the manager the backend's plugin phase 1 registers.
        services.AddSingleton(provider => new PluginUiManager(
            loggerFactory.CreateLogger<PluginUiManager>(),
            provider.GetRequiredService<PluginDiagnostics>(),
            provider.GetRequiredService<PluginManager>()));

        // AC-1033: the knowledge base reads the loaded plugins' assemblies for the documentation they embed.
        // Nothing is scanned until the help is first opened or a `?` asks whether its target exists.
        services.AddSingleton<HelpService>();

        services.AddSessionPanes();
        services.AddBackendSeams();
    }

    // STA, as Main always was: this is the work it did before the splash.
    private static Task _OnStaThread(Action work)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                work();
                done.SetResult();
            }
            catch (Exception exception)
            {
                done.SetException(exception);
            }
        })
        {
            IsBackground = true,
            Name = "cockpit-startup",
        };
        if (OperatingSystem.IsWindows())
        {
            thread.SetApartmentState(ApartmentState.STA);
        }

        thread.Start();

        return done.Task;
    }

    private static IReadOnlyList<Avalonia.Controls.Window> _OpenWindows() =>
        Application.Current?.ApplicationLifetime
            is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.Windows
            : [];

    // Posted rather than called here: this runs while the failed render operation is still unwinding, and only once
    // that has finished is MediaContext's own _nextRenderOp cleared — a request made before then would be dropped as
    // "a render is already scheduled". Any window will do; MediaContext is one instance per UI thread.
    private static void _RequestRenderClockRestart() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                if (Application.Current?.ApplicationLifetime
                    is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime { Windows: [var window, ..] })
                {
                    window.RequestAnimationFrame(_ => { });
                }
            },
            Avalonia.Threading.DispatcherPriority.Background);

    // Apply an operator-requested package only from a usable desktop launch, never a headless child or one that
    // will yield to an existing cockpit. Take the request last so an ineligible launch leaves it pending (AC-738).
    private static bool _AppliesAStagedUpdate(string[] args) =>
        !Cockpit.Infrastructure.Voice.HeadlessCalibration.IsRequested(args)
        && !Cockpit.Infrastructure.Voice.HeadlessDictation.IsRequested(args)
        && !Screenshotter.IsRequested(args)
        && RemoteInstance.ServerNameFrom(args) is null
        && !string.Equals(Environment.GetEnvironmentVariable("VELOPACK_RESTART"), "true", StringComparison.OrdinalIgnoreCase)
        && !SingleInstanceGuard.IsHeldByAnotherCockpit()
        && !InstallationInstanceGuard.IsAnotherInstanceRunning()
        && UpdateOnNextStart.TakeRequest();

    // AC-1487: `--remote`. `RemoteStartup` is the whole route short of Avalonia's run: the roots, the claims, the read of
    // the local registry. No `CockpitBackend`: no hosted service, plugin, hotkey or listener, and no port.
    private static void _RunRemoteWindow(string[] args, string server)
    {
        var category = Composition.RemoteWindowProcess.OptionsCategoryFrom(args);
        using var startup = RemoteStartup.Begin(server, logPath =>
            LoggerFactory.Create(builder => builder.AddProvider(new Cockpit.App.Logging.FileLoggerProvider(logPath))));
        if (startup is null)
        {
            _ShowAlreadyRunningNotice(args);

            return;
        }

        Cockpit.App.Logging.LifecycleLog.Use(startup.Loggers);
        Cockpit.App.Logging.LifecycleLog.Write(
            $"Cockpit {Cockpit.Core.Plugins.HostVersionInfo.Current} starting as a remote window on {server}: pid {Environment.ProcessId}.");
        _ShowUntilClosed(args, show =>
        {
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, exceptionEvent) =>
            {
                startup.Logger.LogError(exceptionEvent.Exception, "Unhandled UI-thread exception in the remote window; it stays up.");
                exceptionEvent.Handled = true;
            };
            if (!startup.NeedsUnlock || startup.Protection is not { } protection)
            {
                return _RemoteWindow(startup, category);
            }

            // The desktop's own unlock window, over the registry's read-only unlock: the key stays in this process's memory.
            var unlock = new UnlockViewModel(protection) { OffersReset = false };
            var window = new UnlockWindow { DataContext = unlock };
            unlock.Unlocked += (_, _) =>
            {
                show(_RemoteWindow(startup, category));
                window.Close();
            };
            return window;
        });
    }

    private static Avalonia.Controls.Window _RemoteWindow(RemoteStartup startup, string? category)
    {
        var window = new MainWindow(windowBoundsStore: null, startup.Server);
        var surfaces = new SurfaceWindows();
        var ui = new Plugins.RemoteWindowUi(window, surfaces, startup.Loggers);
        window.Closed += (_, _) => ui.Dispose();
        var cockpit = startup.Open((viewModel, category) =>
        {
            if (surfaces.TryActivateAsync(typeof(OptionsDialog)) is { } pending)
            {
                if (category is not null)
                {
                    window.OwnedWindows.OfType<OptionsDialog>().FirstOrDefault()?.SelectCategory(category);
                }
                return pending;
            }

            var options = new OptionsDialog { DataContext = viewModel };
            if (category is not null)
            {
                options.Opened += (_, _) => options.SelectCategory(category);
            }

            return surfaces.ShowAsync(typeof(OptionsDialog), options, window);
        }, async (manager, filter) =>
        {
            if (surfaces.TryActivateAsync(typeof(PluginStoreDialog)) is { } pending)
            {
                await pending;
                return;
            }

            var viewModel = new PluginStoreDialogViewModel(manager, filter);
            var store = new PluginStoreDialog { DataContext = viewModel, Title = $"Plugin store · {startup.Server}" };
            await viewModel.LoadAsync();
            await surfaces.ShowAsync(typeof(PluginStoreDialog), store, window);
        }, (title, message, confirmLabel) =>
            new ConfirmationDialog { DataContext = new ConfirmationDialogViewModel(title, message, confirmLabel) }
                .ShowDialog<bool>(window.OwnedWindows.LastOrDefault() ?? window),
            project => surfaces.ShowAsync(typeof(ProjectDialog), new ProjectDialog { DataContext = project, Title = project.DialogTitle }, window), ui: ui);
        if (cockpit is null)
        {
            ui.Dispose();
            return new ConfirmationDialog { DataContext = new ConfirmationDialogViewModel("Cannot open the remote window", startup.Refusal ?? "", "Close") };
        }

        window.DataContext = cockpit;
        window.Opened += async (_, _) =>
        {
            await startup.InitializeUiAsync(ui, cockpit);
            if (category is not null)
            {
                await cockpit.OpenOptionsCategoryAsync(category);
            }
        };
        return window;
    }

    // This process's windows without the app's lifetime (see `_ShowAlreadyRunningNotice`); it ends when the last one closes.
    private static void _ShowUntilClosed(string[] args, Func<Action<Avalonia.Controls.Window>, Avalonia.Controls.Window> createWindow) =>
        BuildAvaloniaApp().Start((_, _) =>
        {
            using var closed = new CancellationTokenSource();
            var open = 0;
            void Show(Avalonia.Controls.Window window)
            {
                open++;
                window.Closed += (_, _) =>
                {
                    open--;
                    if (open == 0)
                    {
                        closed.Cancel();
                    }
                };
                window.Show();
            }

            Show(createWindow(Show));
            Avalonia.Threading.Dispatcher.UIThread.MainLoop(closed.Token);
        }, args);

    // The notice a refused second start shows (AC-4). Avalonia is started for this one window and nothing else:
    // Start() leaves the ApplicationLifetime null, so App.OnFrameworkInitializationCompleted builds no cockpit —
    // which is what makes it safe to do this with the app's own AppBuilder and get its theme and chrome for free.
    private static void _ShowAlreadyRunningNotice(string[] args)
    {
        BuildAvaloniaApp().Start((_, _) =>
        {
            using var dismissed = new CancellationTokenSource();
            var notice = new SingleInstanceNoticeDialog();
            notice.Closed += (_, _) => dismissed.Cancel();
            notice.Show();

            // The notice is the whole of this process's UI, so its own dispatcher loop is the app's: it runs until
            // the window is closed and then Main returns. There is no lifetime here to end it for us.
            Avalonia.Threading.Dispatcher.UIThread.MainLoop(dismissed.Token);
        }, args);
    }

    // What the session teardown gets on the way out, and the figure the exit watchdog is set from — one constant,
    // so the two can never drift apart again (AC-956). Three seconds is what the watchdog used to allow in
    // practice; naming it here is what makes that a decision rather than a coincidence.
    private static readonly TimeSpan TeardownBudget = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan StartupShutdownBudget = TimeSpan.FromSeconds(3);
    private static readonly Lock _teardownGate = new();
    private static Task? _teardown;

    internal static Task TearDownCockpitAsync() => _GetTeardown(desktopRunning: true);

    private static Task _GetTeardown(bool desktopRunning)
    {
        lock (_teardownGate)
        {
            return _teardown ??= _TearDownCockpitAsync(desktopRunning);
        }
    }

    private static async Task _TearDownCockpitAsync(bool desktopRunning)
    {
        var startupBudget = StartupWork is { IsCompleted: false } ? StartupShutdownBudget : TimeSpan.Zero;
        StartExitWatchdog(startupBudget + TeardownBudget + TimeSpan.FromSeconds(1));
        var continuation = desktopRunning ? ConfigureAwaitOptions.ContinueOnCapturedContext : ConfigureAwaitOptions.None;
        await _AwaitStartupBeforeTeardownAsync().ConfigureAwait(continuation | ConfigureAwaitOptions.ForceYielding);

        try
        {
            CompleteStartupAttempt();
            // AC-958: session teardown uses the dispatcher while the desktop is still pumping it.
            if (desktopRunning && Application.Current is App { CockpitForTeardown: { } cockpit } && Services is { } services)
            {
                if (services.GetService<AudioDuckingCoordinator>() is { } ducking)
                {
                    await ducking.DisposeAsync();
                }
                await AwaitTeardownAsync(cockpit.DisposeAsync().AsTask(), TeardownBudget, () => cockpit.PendingTeardownCount);
            }
        }
        finally
        {
            await DisposeServiceContainerAsync().ConfigureAwait(false);
        }
    }

    private static async Task _AwaitStartupBeforeTeardownAsync()
    {
        if (StartupWork is not { } startup)
        {
            return;
        }

        try
        {
            var completion = startup.IsCompleted ? startup : Task.WhenAll(startup, _startupStopping.CancelAsync());
            await completion.WaitAsync(StartupShutdownBudget).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_startupStopping.IsCancellationRequested)
        {
            Cockpit.App.Logging.LifecycleLog.Write("Startup cancelled during shutdown.");
        }
        catch (TimeoutException) when (!startup.IsCompleted)
        {
            Cockpit.App.Logging.LifecycleLog.Write($"Startup did not stop within {StartupShutdownBudget} during shutdown.");
        }
        catch (Exception exception)
        {
            Cockpit.App.Logging.LifecycleLog.Write($"Startup failed before teardown: {exception}");
        }
    }

    // AC-1202: its own bound, separate from TeardownBudget above — AwaitTeardownAsync can already spend the
    // full 3s against the 4s watchdog, so this gets what is safely left rather than a share of the whole budget.
    // Direct Velopack updates bypass the desktop lifetime, so they clear the marker first.
    internal static void CompleteStartupAttempt() => Services?.GetService<StartupAttempt>()?.Complete();

    private static readonly TimeSpan ContainerDisposeBudget = TimeSpan.FromMilliseconds(800);

    // AC-1202: asynchronously disposes singleton resources; sync disposal rejects CockpitViewModel's async-only path.
    // Kept separate so tests can exercise it without starting TearDownCockpitAsync's exit watchdog.
    internal static async Task DisposeServiceContainerAsync()
    {
        var services = Services;
        if (services is not IAsyncDisposable disposable)
        {
            return;
        }

        // BackgroundService.Dispose only cancels; StopAsync also awaits its work and final writes.
        using var stopping = new CancellationTokenSource(ContainerDisposeBudget);
        foreach (var service in services.GetService<CockpitBackend>()?.StartedHostedServices ?? [])
        {
            try
            {
                await service.StopAsync(stopping.Token).WaitAsync(stopping.Token).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Cockpit.App.Logging.LifecycleLog.Write($"{service.GetType().Name} failed to stop: {exception}");
            }
        }

        try
        {
            await disposable.DisposeAsync().AsTask().WaitAsync(ContainerDisposeBudget).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Cockpit.App.Logging.LifecycleLog.Write(
                $"Service container did not finish disposing within {ContainerDisposeBudget}; exiting without it.");
        }
    }

    // The bounded, logged half — its own method so a test can drive a teardown that wedges and one that throws.
    // AC-1134: `pendingCount`, when given, is read only once the budget is spent, so the exit log says how many
    // sessions had not finished tearing down instead of just falling silent.
    internal static async Task AwaitTeardownAsync(Task teardown, TimeSpan budget, Func<int>? pendingCount = null)
    {
        try
        {
            if (await Task.WhenAny(teardown, Task.Delay(budget)).ConfigureAwait(false) == teardown)
            {
                await teardown.ConfigureAwait(false);

                return;
            }

            var pendingClause = pendingCount is null ? string.Empty : $" {pendingCount()} session(s) had not finished tearing down.";
            Cockpit.App.Logging.LifecycleLog.Write($"Cockpit teardown did not finish within {budget}; exiting without it.{pendingClause}");
        }
        catch (Exception exception)
        {
            Cockpit.App.Logging.LifecycleLog.Write($"Cockpit teardown failed: {exception}");
        }
    }

    // A forced lifetime exit joins the same teardown, with a bound even if the dispatcher has stopped pumping.
    private static void DisposeCockpit() => AwaitTeardownAsync(
        _GetTeardown(desktopRunning: false), StartupShutdownBudget + TeardownBudget + ContainerDisposeBudget).GetAwaiter().GetResult();

    // A background hard-exit deadline ensures main-thread teardown cannot leave the process lingering at
    // "Application is shutting down..." (#32).
    private static void StartExitWatchdog(TimeSpan deadline)
    {
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(deadline);
            Environment.Exit(0);
        })
        {
            IsBackground = true,
            Name = "cockpit-exit-watchdog",
        };
        watchdog.Start();
    }

    private static void _SetBrowserGpuArguments(string deviceName)
    {
        const string webViewArguments = "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS";
        var existingArguments = Environment.GetEnvironmentVariable(webViewArguments) ?? string.Empty;
        var inheritedGpuArguments = Environment.GetEnvironmentVariable(ChromiumGpuArguments.EnvironmentVariable);
        if (!string.IsNullOrEmpty(inheritedGpuArguments) && existingArguments.EndsWith(inheritedGpuArguments, StringComparison.Ordinal))
        {
            existingArguments = existingArguments[..^inheritedGpuArguments.Length];
        }
        var gpuArguments = string.Join(' ', ChromiumGpuArguments.For(deviceName));
        Environment.SetEnvironmentVariable(ChromiumGpuArguments.DeviceNameVariable, deviceName);
        Environment.SetEnvironmentVariable(ChromiumGpuArguments.EnvironmentVariable, gpuArguments);
        Environment.SetEnvironmentVariable(webViewArguments, $"{existingArguments.TrimEnd()} {gpuArguments}".TrimStart());
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .With(CockpitFontOptions())
            .LogToTrace();

        // Before DI, honor COCKPIT_RENDER_BACKEND or the saved macOS override while leaving default Metal detection
        // alone. The inert-on-other-platforms option enables same-build Metal memory comparisons (AC-57/AC-67).
        var settings = _startupRenderingSettings ?? RenderBackendConfig.Read();
        if (RenderBackendOverride.Resolve(settings.Backend) is { } selection)
        {
            builder = builder.With(new AvaloniaNativePlatformOptions { RenderingMode = [.. selection.Modes] });
        }
        if (OperatingSystem.IsWindows())
        {
            var options = new Win32PlatformOptions
            {
                GraphicsAdapterSelectionCallback = adapters => _SelectWindowsAdapter(adapters, settings.GpuDeviceName),
            };
            if (RenderBackendOverride.WindowsModes(settings.Backend) is { } modes)
            {
                options.RenderingMode = [.. modes];
            }

            builder = builder.With(options).AfterSetup(_ => _LogWindowsRenderMode(settings.Backend));
        }

        return builder;
    }

    // AC-2460: the startup log names the chosen and the actual render mode; a chosen mode that did not take is
    // recorded for Options to report, and Avalonia has already fallen through to Automatisch.
    private static void _LogWindowsRenderMode(RenderBackendChoice choice)
    {
        // AvaloniaLocator is internal in Avalonia 12 and nothing public names the live render mode, so ask it by reflection.
        var locator = Type.GetType("Avalonia.AvaloniaLocator, Avalonia.Base")?.GetProperty("Current")?.GetValue(null);
        if (locator is null)
        {
            Cockpit.App.Logging.LifecycleLog.Write($"Render mode: chosen {choice}, in use unknown.");
            return;
        }

        var graphics = locator.GetType().GetMethod("GetService", [typeof(Type)])
            ?.Invoke(locator, [typeof(Avalonia.Platform.IPlatformGraphics)])?.GetType().Name ?? "";
        var actual = graphics.Contains("Wgl", StringComparison.OrdinalIgnoreCase) ? RenderBackendChoice.Wgl
            : graphics.Length > 0 ? RenderBackendChoice.Angle
            : RenderBackendChoice.Software;
        Cockpit.App.Logging.LifecycleLog.Write($"Render mode: chosen {choice}, in use {actual} ({(graphics.Length > 0 ? graphics : "software")}).");
        if (choice != RenderBackendChoice.Auto && choice != actual)
        {
            RenderModeFallbackNotice = $"Render-modus {choice} werkte niet; Cockpit gebruikt Automatisch.";
            Cockpit.App.Logging.LifecycleLog.Write(RenderModeFallbackNotice);
        }
    }

    internal static string RenderModeFallbackNotice { get; private set; } = string.Empty;

    private static int _SelectWindowsAdapter(
        IReadOnlyList<PlatformGraphicsDeviceAdapterDescription> adapters, string deviceName)
    {
        using var phase = Timeline?.Measure("Avalonia GPU selection", summarize: false);
        foreach (var (name, luid) in GpuHardwareProbe.WindowsAdapters(deviceName))
        {
            for (var index = 0; index < adapters.Count; index++)
            {
                var adapter = adapters[index];
                if (adapter.DeviceLuid is { Length: sizeof(long) } bytes && BitConverter.ToInt64(bytes) == luid)
                {
                    var mode = string.Equals(name, deviceName, StringComparison.OrdinalIgnoreCase) ? "Selected" : "Automatic";
                    Cockpit.App.Logging.LifecycleLog.Write($"Avalonia GPU preference {mode}: {name} (LUID {luid:X16}).");
                    return index;
                }
            }
        }

        Cockpit.App.Logging.LifecycleLog.Write("Avalonia GPU preference Automatic: no matching DXGI adapter, using the default.");
        return 0;
    }

    // Add platform emoji fallbacks because Inter/Cascadia Mono lack those glyphs. Share the setup so headless
    // Screenshotter verifies the same font selection as the UI.
    internal static FontManagerOptions CockpitFontOptions() => new()
    {
        FontFallbacks =
        [
            new FontFallback { FontFamily = new FontFamily("Segoe UI Emoji") },
            new FontFallback { FontFamily = new FontFamily("Noto Color Emoji") },
            new FontFallback { FontFamily = new FontFamily("Apple Color Emoji") },
        ],
    };
}
