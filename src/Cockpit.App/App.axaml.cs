using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Cockpit.App.Controls;
using Cockpit.App.Logging;
using Cockpit.App.Diagnostics;
using Cockpit.App.Plugins;
using Cockpit.App.Services;
using Cockpit.App.ViewModels;
using Cockpit.App.ViewModels.Onboarding;
using Cockpit.App.Views;
using Cockpit.App.Views.Onboarding;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Delegation;
using Cockpit.Core.Abstractions.Secrets;
using Cockpit.Core.Abstractions.Plugins;
using Cockpit.Core.Abstractions.Toasts;
using Cockpit.Core.Backup;
using Cockpit.Core.Abstractions.Profiles;
using Cockpit.Core.Abstractions.Projects;
using Cockpit.Infrastructure.Projects;
using Cockpit.Core.Configuration;
using Cockpit.Core.Plugins;
using Cockpit.Core.Toasts;
using Cockpit.Infrastructure.Assistant;
using Cockpit.Infrastructure.Backup;
using Cockpit.Infrastructure.Diagnostics;
using Cockpit.Infrastructure.ManagedCli;
using Cockpit.Infrastructure.Plugins;
using Cockpit.Infrastructure.Provisioning;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.Mcp;
using Cockpit.Plugins.Abstractions.StatusBar;
using Cockpit.Plugins.Abstractions.UI;
using Cockpit.Plugins.Abstractions.Workflows;

using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Provisioning;
using Cockpit.Core.Startup;
using Cockpit.Infrastructure.Hosting;
using Cockpit.Infrastructure.Sessions;
using Cockpit.Infrastructure.Sessions.Tty;
using Cockpit.Plugins.Abstractions.Sessions;
namespace Cockpit.App;

public partial class App : Application
{
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private MainWindow? _mainWindow;
    private SplashWindow? _splash;
    private SplashViewModel? _splashViewModel;
    private UnlockWindow? _screenLockWindow;
    private DispatcherTimer? _pluginUpdateTimer;

    internal CockpitViewModel? CockpitForTeardown { get; private set; }

    // True once a real quit was requested (tray "Quit"), so `MainWindow` lets the close
    // through instead of hiding to tray (#33). Distinguishes a genuine quit from a close-to-tray.
    public bool IsQuitting { get; private set; }

    // The macOS application menu's own two entries (AC-1299), following DataTray (SE-278). Their Click handlers
    // are wired in _StartCockpit once the view model exists; the headers need nothing, so they are set here.
    private readonly NativeMenuItem _appMenuAboutItem = new($"About {CockpitProduct.DisplayName}");
    private readonly NativeMenuItem _appMenuSettingsItem =
        new("Settings…") { Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Meta) };

    public override void Initialize()
    {
        using var phase = Program.Timeline?.Measure("Avalonia app styles", summarize: false);
        AvaloniaXamlLoader.Load(this);

        // macOS builds its Apple-menu/About/Hide/Quit labels from Application.Name, not the bundle's Info.plist.
        Name = CockpitProduct.DisplayName;

        // Must be attached here, not in OnFrameworkInitializationCompleted: Avalonia.Native's app-menu exporter is
        // constructed between the two (AppBuilder.SetupUnsafe → AfterSetup) and, finding no menu on the Application,
        // commits to its own "About Avalonia" for good. Services/Hide/Quit are appended by the platform.
        NativeMenu.SetMenu(this, new NativeMenu
        {
            _appMenuAboutItem,
            new NativeMenuItemSeparator(),
            _appMenuSettingsItem,
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;

            // The desktop's own route into a shutdown — an OS log-off or restart ending the session — as something
            // distinct from the tray's Quit. Both used to end the process through the same silent teardown, so an
            // operator finding the cockpit gone had no way to tell "Windows ended my session" from anything else.
            desktop.ShutdownRequested += (_, shutdown) =>
            {
                LifecycleLog.Write($"The desktop lifetime requested shutdown (quit already requested: {IsQuitting}).");

                // AC-958: hold every request — each carries its own args, so cancelling the first says nothing about
                // a second one arriving mid-teardown — and shut down once the sessions are actually torn down.
                shutdown.Cancel = true;
                _ = TearDownThenShutdownAsync();
            };

            // AC-1827: the splash tracks the essential steps, even when the backend is already ready.
            if (Program.Startup is { } startup && Program.StartupWork is { } startupWork)
            {
                _ShowSplash(desktop, startup, startupWork);
                base.OnFrameworkInitializationCompleted();
                Program.CompleteAvaloniaStartup();

                return;
            }

            _BeginCockpit(desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void _BeginCockpit(IClassicDesktopStyleApplicationLifetime desktop)
    {
        using var milestone = new StartupMilestone(Program.Services.GetRequiredService<ILogger<App>>(), "_BeginCockpit");
        // Encrypted credentials: the key comes from a password, so the cockpit cannot be built yet — the view
        // model, the plugins and the MCP servers all read settings, and reading them without the key would
        // hand them ciphertext. The unlock window goes first and the app starts behind it.
        var protection = Program.Services.GetRequiredService<ISecretProtectionService>();
        if (_IsLockedAtStartup(protection))
        {
            _ShowUnlockWindow(desktop, protection);

            return;
        }

#if DEBUG
        if (_CanBypassOnboardingForMeasurementHarness(
            Environment.GetEnvironmentVariable("COCKPIT_MEASUREMENT_HARNESS"),
            Environment.GetEnvironmentVariable(CockpitBuild.StateRootVariable)))
        {
            _StartCockpit(desktop);
        }
        else
#endif
        {
            _StartCockpitAndOnboard(desktop);
        }
    }

#if DEBUG
    // A measurement needs an intentionally empty isolated state root; onboarding would fill it.
    private static bool _CanBypassOnboardingForMeasurementHarness(string? harness, string? configuredStateRoot)
    {
        if (string.IsNullOrWhiteSpace(harness))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(configuredStateRoot) || !Path.IsPathFullyQualified(configuredStateRoot))
        {
            throw new InvalidOperationException("COCKPIT_MEASUREMENT_HARNESS requires an absolute COCKPIT_STATE_ROOT.");
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (comparer.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredStateRoot)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(CockpitBuild.DefaultStateRoot))))
        {
            throw new InvalidOperationException("COCKPIT_MEASUREMENT_HARNESS requires a non-default COCKPIT_STATE_ROOT.");
        }

        return true;
    }
#endif

    // AC-1827: the cockpit is built once the essential steps are done, its window shown at the end over the fading splash.
    private void _ShowSplash(IClassicDesktopStyleApplicationLifetime desktop, StartupSequence startup, Task startupWork)
    {
        var viewModel = new SplashViewModel(startup);
        var splash = new SplashWindow(viewModel, Program.StartupMainBounds);
        _splash = splash;
        _splashViewModel = viewModel;
        desktop.MainWindow = splash;
        // A tick as well, so the countdown moves while a step does not.
        var clock = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, (_, _) => viewModel.Refresh());
        clock.Start();
        void Refresh() => Dispatcher.UIThread.Post(viewModel.Refresh);
        startup.Changed += Refresh;
        viewModel.Refresh();
        splash.Closed += (_, _) =>
        {
            clock.Stop();
            startup.Changed -= Refresh;
        };

        _ = _StartBehindSplashAsync(desktop, startup, startupWork);
    }

    private async Task _StartBehindSplashAsync(IClassicDesktopStyleApplicationLifetime desktop, StartupSequence startup, Task startupWork)
    {
        try
        {
            await startupWork;
            await Dispatcher.UIThread.InvokeAsync(() => _UnlockInSplashAsync(startup));
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!IsQuitting)
                {
                    _BeginCockpit(desktop);
                }
            });
        }
        catch (Exception exception)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (!IsQuitting)
                {
                    _ReportStartFailed(desktop, exception);
                }
            });
        }
    }

    // No cockpit to open: say so rather than hang behind the splash.
    private void _ReportStartFailed(IClassicDesktopStyleApplicationLifetime desktop, Exception exception)
    {
        LifecycleLog.Write($"Cockpit could not start: {exception}");
        Program.Timeline?.Complete("failed");
        var dialog = new ConfirmationDialog
        {
            DataContext = new ConfirmationDialogViewModel("Cockpit could not start", exception.Message, "Close"),
        };
        dialog.Closed += (_, _) => desktop.Shutdown(1);
        desktop.MainWindow = dialog;
        dialog.Show();
        _splash?.Close();
        _splash = null;
    }

    private async Task _UnlockInSplashAsync(StartupSequence startup)
    {
        if (IsQuitting || _splash is not { } splash || _splashViewModel is not { } model)
        {
            return;
        }

        var protection = Program.Services.GetRequiredService<ISecretProtectionService>();
        if (!_IsLockedAtStartup(protection))
        {
            return;
        }

        var unlock = new UnlockViewModel(protection);
        using var milestone = new StartupMilestone(Program.Services.GetRequiredService<ILogger<App>>(), "unlock");
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        unlock.Unlocked += (_, _) => completed.TrySetResult();
        startup.AddOperatorStep("Unlocking…", _ => completed.Task);
        model.BeginUnlock(unlock);
        splash.TakeFocus();
        _ = _LogFirstCommittedFrameAsync("login first render");
        // The Hello prompt runs beside the step: an unlock either way completes it, a cancel leaves the password.
        await Task.WhenAll(startup.RunPendingAsync(), splash.OfferHelloAsync(unlock));
        model.EndUnlock();
        await _YieldToPaintAsync();
    }

    // The main window shows beneath the splash only once the steps are done and the minimum hold has passed.
    private async Task _FinishSplashAsync(StartupSequence startup)
    {
        var splash = _splash;
        try
        {
            await startup.RunPendingAsync();
            if (_splashViewModel?.StillToHold is { Ticks: > 0 } hold)
            {
                await Task.Delay(hold);
            }
        }
        catch (Exception exception)
        {
            Program.Services.GetRequiredService<ILogger<App>>().LogWarning(exception, "The start-up steps ended with an error; opening the cockpit anyway.");
        }
        finally
        {
            _ShowMainWindow();
            Program.Services.GetRequiredService<ILogger<App>>().LogInformation(
                "config parses during startup: {Parses}", Cockpit.Infrastructure.Configuration.CockpitConfigReads.Parses);
            _StartPlanners();
            _splash = null;
            if (splash is not null)
            {
                await splash.FadeOutAsync();
            }
        }

        StartupStepNotices.Show(startup, Program.Services.GetRequiredService<IToastService>());
    }

    // AC-509 criterion 4: unlock first, onboarding after. Every route that ends in the main window being shown
    // goes through this — see the Show()-inventory in the App.axaml.cs class doc and the two callers below.
    private void _StartCockpitAndOnboard(IClassicDesktopStyleApplicationLifetime desktop)
    {
        InitializeFirstStart();

        // Read before either window exists, the same way _IsLockedAtStartup reads its own decision: this picks
        // which window shows next, so it has to be known before that window is built rather than raced against it.
        if (_NeedsOnboarding())
        {
            var stateStore = Program.Services.GetRequiredService<IFirstRunWizardStateStore>();
            var resume = _ReadFirstRunResume(stateStore);
            if (Program.Provisioning?.Failure is null && FirstRunWizardResume.NeedsLoadedProviders(resume))
            {
                _StartCockpit(desktop);
                _ = _ShowResumedOnboardingAsync();
            }
            else
            {
                _ShowOnboardingWizard(desktop, stateStore, resume);
            }

            return;
        }

        _StartCockpit(desktop);
    }

    // A broken read must not stop the app from starting at all — same reasoning as _IsLockedAtStartup, and the
    // same fail-open: skipping onboarding once is recoverable (Help menu's "Run setup again", AC-512), a cockpit
    // that never starts is not.
    private static bool _NeedsOnboarding()
    {
        try
        {
            return Program.Services.GetRequiredService<IFirstRunWizardStateStore>()
                .GetCompletedVersionAsync().GetAwaiter().GetResult() is null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Keep the wizard open until the cockpit is shown so desktop lifetime never sees zero windows. Building it
    // here avoids IFirstRunWizard's close-before-return contract (AC-512); Closing covers every exit route.
    private static FirstRunWizardResumeState? _ReadFirstRunResume(IFirstRunWizardStateStore stateStore)
    {
        try
        {
            return stateStore.GetResumeStateAsync().GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            Program.Services.GetRequiredService<ILogger<App>>().LogWarning(
                exception,
                "Reading the first-run wizard resume state failed; setup will start without it.");
            // A damaged hand-off must not keep first start from opening; the operator can make the choices again.
            return null;
        }
    }

    private static async Task _ShowResumedOnboardingAsync()
    {
        try
        {
            await Program.Services.GetRequiredService<IFirstRunWizard>().ShowAsync();
        }
        catch (Exception exception)
        {
            Program.Services.GetRequiredService<ILogger<App>>().LogWarning(
                exception,
                "Reopening first-start setup after provider loading failed.");
        }
    }

    private void _ShowOnboardingWizard(
        IClassicDesktopStyleApplicationLifetime desktop,
        IFirstRunWizardStateStore stateStore,
        FirstRunWizardResumeState? resume)
    {
        IFirstRunWizardStep[] steps = [.. Program.Services.GetServices<IFirstRunWizardStep>()];

        FirstRunWizardResume.Apply(
            steps,
            resume,
            Program.Services.GetRequiredService<DeferredAssistantProfileCoordinator>());

        // AC-1505: a failed --provision lands on slot 10 with its reason, on the choice step (AC-1504).
        int? startAtOrder = resume?.StartAtOrder;
        if (Program.Provisioning?.Failure is { } provisioningFailure && steps.OfType<StartChoiceStep>().FirstOrDefault() is { } choiceStep)
        {
            choiceStep.Notice = provisioningFailure;
            startAtOrder = choiceStep.Order;
        }

        var viewModel = new FirstRunWizardViewModel(steps, FirstRunWizardViewModel.EpicPlan, startAtOrder);
        var window = new FirstRunWizardWindow { DataContext = viewModel };
        var finished = false;

        async Task FinishThenCloseAsync()
        {
            await viewModel.FinishFromStartupAsync(stateStore, () => _StartCockpit(desktop));
            finished = true;
            window.Close();
        }

        // AC-1336: cancel the close first so MarkCompletedAsync can be awaited — Avalonia does not hold a
        // window open across an await on its own, the same shape OptionsDialog's OnClosingDialog already uses.
        window.Closing += (_, e) =>
        {
            if (!finished)
            {
                e.Cancel = true;
                // AC-1343: fire-and-forget is fine — Closing is a void event handler; the await lives inside
                // FinishThenCloseAsync itself, which the cancel above buys time for.
                _ = FinishThenCloseAsync();
            }
        };

        desktop.MainWindow = window;

        // Avalonia auto-shows only the first MainWindow; after startup unlock, this replacement needs Show().
        window.Show();
        _ = _LogFirstCommittedFrameAsync("onboarding first render");
        _splash?.Close();
        _splash = null;
    }

    // Use the settings-store retry for concurrent saves (review #9). An unreadable file falls through to normal
    // startup so store recovery can report it in a window, rather than opening an unlock screen backed by that read.
    private static bool _IsLockedAtStartup(ISecretProtectionService protection)
    {
        try
        {
            return protection.GetStatusAsync().GetAwaiter().GetResult() is { Enabled: true, Unlocked: false };
        }
        catch (Exception)
        {
            return false;
        }
    }

    // The unlock window is the app's only window until the password is right. It is the lifetime's MainWindow so
    // the framework shows it; the real one replaces it, and is shown before this one closes — a moment with no
    // window at all is a moment the desktop lifetime reads as "the app is done".
    private void _ShowUnlockWindow(IClassicDesktopStyleApplicationLifetime desktop, ISecretProtectionService protection)
    {
        var viewModel = new UnlockViewModel(protection);
        var window = new UnlockWindow { DataContext = viewModel };
        window.Opened += (_, _) => _ = _LogFirstCommittedFrameAsync("login first render");
        var milestone = new StartupMilestone(Program.Services.GetRequiredService<ILogger<App>>(), "unlock");

        viewModel.Unlocked += (_, _) =>
        {
            milestone.Dispose();
            // AC-509 criterion 4: unlock first, onboarding after — this is the "locked at startup" half of that
            // ordering, the other half is the direct call in OnFrameworkInitializationCompleted below.
            _StartCockpitAndOnboard(desktop);
            window.Close();
        };

        desktop.MainWindow = window;
    }

    // Locks only the running cockpit UI; the in-memory key and agents remain active (AC-5). The coordinator provides
    // UI-thread dispatch and idempotence, while completion signals that a later OS lock may lock again.
    private async Task _LockToUnlockScreen()
    {
        if (_mainWindow is null)
        {
            return;
        }

        // This route is reachable only after onboarding, so it needs no separate gate (AC-509). Bring a hidden or
        // minimized cockpit forward first so the modal has a visible owner and does not look like a freeze.
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }

        var protection = Program.Services.GetRequiredService<ISecretProtectionService>();
        var viewModel = new UnlockViewModel(protection);
        var window = new UnlockWindow { DataContext = viewModel, Topmost = true };
        window.OfferHello();

        // Same contract as startup: the password is the key, and Unlocked fires once it is right (or once the operator
        // took the forgotten-password way out, which turns encryption off — after which nothing re-locks). Closing the
        // dialog is what completes ShowDialog's task.
        viewModel.Unlocked += (_, _) => window.Close();

        // Held for as long as the screen is up so the OS unlock can hand it the keyboard (AC-187) — it was shown while
        // the desktop was still locked, where activation does not stick.
        _screenLockWindow = window;

        // Modality does not cover sibling work surfaces (AC-367), so hide and later restore them to lock the whole
        // app without discarding their state.
        using var surfaces = Program.Services.GetRequiredService<SurfaceWindows>().HideAll();

        try
        {
            await window.ShowDialog(_mainWindow);
        }
        finally
        {
            _screenLockWindow = null;
        }
    }

    private static void _HoldSkeletonsUntilLoaded(CockpitViewModel cockpit, Task<Task> restoreStarted)
    {
        cockpit.IsRestoringSessions = true;
        cockpit.IsLoadingProjects = !cockpit.ProjectsLoaded.IsCompleted;
        _ = _ClearWhenAsync(cockpit.ProjectsLoaded, () => cockpit.IsLoadingProjects = false);
        _ = _ClearWhenAsync(restoreStarted.Unwrap(), () => cockpit.IsRestoringSessions = false);
    }

    // A failed load clears too: a skeleton that never goes away would be the very "stuck" feeling this avoids.
    private static async Task _ClearWhenAsync(Task loading, Action clear)
    {
        try
        {
            await loading;
        }
        catch (Exception)
        {
        }

        await Dispatcher.UIThread.InvokeAsync(clear);
    }

    private void _StartCockpit(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var started = _StartCockpitAsync(desktop);
        if (started.IsCompleted)
        {
            started.GetAwaiter().GetResult();
            return;
        }

        _ = _LogIfFaultedAsync(started, desktop);
    }

    private async Task _LogIfFaultedAsync(Task started, IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            await started;
        }
        catch (Exception exception)
        {
            Program.Services.GetRequiredService<ILogger<App>>().LogError(exception, "Starting the cockpit failed after the splash was up.");

            if (_splash is not null)
            {
                _ReportStartFailed(desktop, exception);
                return;
            }

            // The start failed before it reached its own planner start (AC-1889); the window is up, so start them here.
            _StartPlanners();

            // A skeleton that never clears would read as a hang; show what there is instead.
            if (Current is App { _mainWindow.DataContext: CockpitViewModel cockpit })
            {
                cockpit.IsRestoringSessions = false;
                cockpit.IsLoadingProjects = false;
            }
        }
    }

    // AC-1829: behind the splash the start is cut into pieces with a paint between each, so the splash keeps moving
    // instead of waiting out one long block of UI-thread work. Without a splash it all runs in one go, as before.
    private Task _YieldToPaintAsync() =>
        _splash is null ? Task.CompletedTask : Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded).GetTask();

    private async Task _StartCockpitAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var cockpitViewModel = Program.Services.GetRequiredService<CockpitViewModel>();
        CockpitForTeardown = cockpitViewModel;

        // AC-1829: the restore only starts further down; the skeletons wait on it, not the splash.
        var restoreStarted = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);

        // AC-1094: core (non-plugin) sources of supervised background activity, e.g. RunTracker for a tracked test
        // run — resolved by the public interface only, so this needs no reference to any concrete Infrastructure
        // type. Plugins add theirs later, through ICockpitHost, as they load.
        foreach (var source in Program.Services.GetServices<ISupervisedActivitySource>())
        {
            cockpitViewModel.PluginSupervisedActivities.Add(new PluginSupervisedActivity(null, source));
        }

        // ProfileDisplayConverter is x:Static rather than DI-created, so supply the now-populated registry here to
        // show plugin provider names instead of "(Plugin)".
        Converters.ProfileDisplayConverter.PluginProviderRegistry =
            Program.Services.GetRequiredService<Cockpit.Infrastructure.Sessions.IPluginProviderRegistry>();

        await _YieldToPaintAsync();

        // AC-1829: the window opens before these have landed, so the areas they fill show skeletons until then.
        _HoldSkeletonsUntilLoaded(cockpitViewModel, restoreStarted.Task);

        _mainWindow = new MainWindow
        {
            DataContext = cockpitViewModel,
        };
        desktop.MainWindow = _mainWindow;

        // Avalonia cannot re-show a closed window; clearing it here makes every show route use its existing null
        // guard instead of crashing from a tray handler.
        _mainWindow.Closed += (_, _) =>
        {
            _mainWindow = null;
            if (!IsQuitting)
            {
                RequestQuit();
            }
        };

        // The onboarding gate owns every creation route (AC-509). Show explicitly because Avalonia will not
        // auto-show a MainWindow that replaces the startup unlock window. AC-1827: behind a splash it is shown at the end.
        if (_splash is null)
        {
            _ShowMainWindow();
        }

        await _YieldToPaintAsync();
        FollowTheme(cockpitViewModel);
        _SetUpTrayIcon();

        // Same routes as the sidebar's Options and About (AC-1299); no-op off macOS, where nothing exports this menu.
        _appMenuAboutItem.Click += (_, _) => cockpitViewModel.AboutCommand.Execute(null);
        _appMenuSettingsItem.Click += (_, _) => cockpitViewModel.OptionsCommand.Execute(null);

        // AC-237: resolved here, ahead of plugin phase 2 below, so its subscription to the tool registry's
        // Changed event is already listening by the time a plugin registers a companion tool.
        Program.Services.GetRequiredService<CompanionWindowPresenter>();

        // AC-2209: resolved for its subscription, so a look-along the assistant starts shows its frame, timer and Stop.
        Program.Services.GetRequiredService<ScreenLookAlongPresenter>();

        // AC-1343: restoring saved workspaces and their panes is started further down, after usage thresholds
        // load — see RestoreCockpitAsync's own comment for why.

        // The feature coordinators are resolved for their constructors: each subscribes to the hotkey
        // coordinator there, and a singleton nobody asks for is never built — so an unresolved one would
        // simply not be listening when its key fires.
        Program.Services.GetRequiredService<VoicePushToTalkCoordinator>();

        StartAssistant(cockpitViewModel);

        // Held on the view model as well as resolved: every session panel is handed the capture its composer
        // button runs from here, the same way the open-mic coordinator is exposed for the sidebar toggle.
        cockpitViewModel.Screenshots = Program.Services.GetRequiredService<ScreenshotCoordinator>();

        // Resolved for its constructor like the others above (AC-492); held so the palette can open the note too.
        cockpitViewModel.QuickNotes = Program.Services.GetRequiredService<QuickNoteCoordinator>();

        // Fire-and-forget (#34, AC-220): arms every desktop-wide key the operator switched on, as one
        // registration. A no-op when none of them is, so the portal/keyboard-hook is only ever touched for an
        // operator who opted in.
        _ = Program.Services.GetRequiredService<GlobalHotkeyCoordinator>().ApplyAsync();

        // When enabled, an OS lock triggers the pure UI lock while the key and agents stay active (AC-5). The
        // coordinator owns gating/idempotence; App supplies and awaits the unlock window.
        var screenLock = Program.Services.GetRequiredService<ScreenLockCoordinator>();
        screenLock.LockAction = () => Dispatcher.UIThread.InvokeAsync(_LockToUnlockScreen);
        screenLock.RestoreFocusAction = () => Dispatcher.UIThread.Post(() => _screenLockWindow?.TakeFocus());
        // AC-1343: fire-and-forget — no persistence, no ordering dependency. An uncaught StartAsync failure here
        // is a known, separate gap, out of this ticket's scope.
        _ = screenLock.StartAsync();

        // Open-mic dictation: expose the coordinator so the sidebar toggle can turn it on/off at
        // runtime, and resume listening at startup if it was left on. No-op when voice is off.
        var openMicCoordinator = Program.Services.GetRequiredService<OpenMicCoordinator>();
        cockpitViewModel.OpenMic = openMicCoordinator;
        // AC-1343: fire-and-forget — the coordinator's own try/catch logs a start failure (OpenMicCoordinator.cs:96).
        _ = openMicCoordinator.StartAsync();

        await Program.Services.GetRequiredService<AudioDuckingCoordinator>().StartAsync();
        Program.Services.GetRequiredService<SpeechModelWarmupCoordinator>().Start();

        // AC-718: started here, not as an IHostedService — Dispatcher.UIThread is only safe to touch once
        // Avalonia's own Setup() has bound it to this thread, which by this point in the lifecycle it has.
        var diagnosticsBackgroundService = Program.Services.GetRequiredService<DiagnosticsBackgroundService>();
        var debugSettings = await Program.Services.GetRequiredService<Cockpit.Core.Abstractions.Debugging.IDebugSettingsStore>().LoadAsync();
        diagnosticsBackgroundService.ConfigureThresholds(debugSettings);

        // AC-1125 D: read on demand from the diag line, not pushed on every session/layout change — cheapest
        // way to give the background service the three fields only the view model knows.
        diagnosticsBackgroundService.SetSessionContext(() => (
            cockpitViewModel.Sessions.Count,
            cockpitViewModel switch
            {
                { SingleSessionLayout: true } => "single",
                { FocusRailLayout: true } => "focus+rail",
                { StackSessionsVertically: true } => "stacked",
                _ => "grid",
            }));

        // AC-1263: cutting a runaway subtree leaves the app alive and a hole on screen. The toast is what keeps
        // that from reading as a rendering bug nobody reports.
        diagnosticsBackgroundService.SetToasts(Program.Services.GetRequiredService<IToastService>());
        diagnosticsBackgroundService.Start();

        // AC-733: a plain background thread, not UI-bound — started here too, just to sit beside its sibling.
        Program.Services.GetRequiredService<AdaptiveGcCompactor>().Start();

        // Attach the scheduler outside the view-model constructor so test/design graphs never write to disk
        // (AC-234), and do so before plugins can create sessions that would otherwise miss pending resumes.
        cockpitViewModel.ScheduledResumes = Program.Services.GetService<ScheduledResumeCoordinator>();

        // #14 Plugins — phase 2: now the container and the cockpit view model exist, hand each loaded
        // plugin the host built for it so it can register its Options tab / side-menu section.
        BeginStartupNotifications(cockpitViewModel);
        if (Program.RenderModeFallbackNotice.Length > 0)
        {
            Program.Services.GetRequiredService<IToastService>().Show(Program.RenderModeFallbackNotice, ToastSeverity.Warning);
        }
        await _YieldToPaintAsync();
        InitializePlugins();
        await _YieldToPaintAsync();

        // AC-237: reopen the companion window if it was left open, now that plugins have had their chance to
        // register a tool — the first paint this way already shows them instead of an empty card. AC-1343:
        // fire-and-forget — RestoreAsync's own Show() re-saves the value it just read (:41), so a lost write is harmless.
        _ = Program.Services.GetRequiredService<CompanionWindowPresenter>().RestoreAsync();

        // Silent unless the operator is carrying a plugin this build has replaced, in which case they are told
        // and asked — rather than having it cleaned out of their plugins folder behind their back. AC-1343: the
        // check itself does not persist; its toast action's own removal does, behind a click, out of scope here.
        _ = Program.Services.GetRequiredService<SupersededPluginNotice>().CheckAsync();

        // After the plugins, so the servers they contribute (a Depot connection) are in the catalog to be asked about.
        // AC-1343: fire-and-forget — reads only; token persistence happens behind a click, in the OAuth coordinator.
        var mcpSignInNotice = Program.Services.GetRequiredService<McpSignInNotice>();
        mcpSignInNotice.Watch();
        _ = mcpSignInNotice.CheckAsync();

        _SayWhenDepotSyncCannotCheck(Program.Services.GetRequiredService<CockpitViewModel>());
        _AskWhenSettingsConflict();

        // AC-1519: name the panes whose leftover session this start stopped, so a pane reading Idle says why.
        _NotifyStoppedLeftovers();

#if DEBUG
        // AC-185: the dev inner loop — watches plugins-dev for a rebuild and offers one toast action to reload
        // it, instead of a manual restart after every build. DEBUG only, and a no-op off a dev checkout.
        Program.Services.GetService<DevPluginReloadWatcher>()?.Start();
#endif

        // Check plugin updates after discovery and every 15 minutes (#59), plus the cockpit once at startup when
        // enabled (#71). Background failures stay silent and surface only when requested from Options.
        _ = cockpitViewModel.InitialiseUpdatesAsync();
        // AC-188: and keep looking every hour after that, so a window left open for a workday still learns about a
        // build cut hours later. Reuses the same toast/banner/dedup path; stopped when the view model disposes.
        cockpitViewModel.StartPeriodicUpdateChecks();

        // AC-234: and now start it watching the clock, once the sessions it resolves against can exist.
        _ = _StartScheduledResumesAsync(cockpitViewModel);

        // AC-233: the operator's own thresholds, loaded once and handed to every session started after this, plus
        // the settings screen that edits them.
        var thresholdsLoaded = Program.Services.GetService<IUsageThresholdStore>() is { } thresholdStore
            ? _LoadUsageThresholdsAsync(cockpitViewModel, thresholdStore)
            : Task.CompletedTask;

        // AC-1343: started here, not at MainWindow.Show() above — a pane restored before UsageThresholds is set
        // reads null and is never revisited (CockpitViewModel.cs sets it only once, from the load above).
        restoreStarted.SetResult(RestoreCockpitAsync(cockpitViewModel, thresholdsLoaded, Path.Combine(CockpitBuild.StateRoot, KeptNotificationsFile)));

        // AC-1001: Options → Profiles, built the same way SessionDialogService builds the standalone dialog it
        // replaces — same services, same view model type, just handed to the cockpit instead of a window.
        cockpitViewModel.Profiles = new ManageProfilesDialogViewModel(
            Program.Services.GetRequiredService<ISessionProfileStore>(),
            Program.Services.GetRequiredService<IProfileLoginChecker>(),
            Program.Services.GetService<IModelCatalog>(),
            Program.Services.GetService<IPluginRegistrations>(),
            Program.Services.GetService<IMcpServerCatalog>(),
            Program.Services.GetService<IMcpToolTokenEstimator>(),
            Program.Services.GetService<ITtySessionProviderResolver>(),
            Program.Services.GetService<ISessionLoginFlows>(),
            Program.Services.GetService<IPluginProviderConfigViews>(),
            Program.Services.GetService<IOrgPolicy>(),
            imageInput: Program.Services.GetService<Cockpit.Core.ModelIntelligence.IModelImageInput>());

        // AC-1002: Options → MCP Servers, built the same way SessionDialogService builds the standalone dialog it
        // replaces — same services, same view model type, just handed to the cockpit instead of a window.
        cockpitViewModel.McpServers = new McpServersViewModel(
            Program.Services.GetRequiredService<IMcpServerStore>(),
            Program.Services.GetServices<ICockpitInternalMcpProvider>(),
            Program.Services.GetService<IMcpOAuthCoordinator>());

        var pluginUpdateChecker = Program.Services.GetRequiredService<IPluginUpdateChecker>();
        // The managed-CLI update check (#AC-20) rides the same timer: one look on startup, then every 15 minutes,
        // toasting once when an installed managed CLI (claude/codex) has a newer version available.
        var managedCliUpdateChecker = Program.Services.GetRequiredService<ManagedCliUpdateChecker>();
        _ = pluginUpdateChecker.CheckNowAsync();
        _ = managedCliUpdateChecker.CheckNowAsync();
        _pluginUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
        _pluginUpdateTimer.Tick += (_, _) =>
        {
            _ = pluginUpdateChecker.CheckNowAsync();
            _ = managedCliUpdateChecker.CheckNowAsync();
        };
        _pluginUpdateTimer.Start();

        if (_splash is not null && Program.Startup is { } sequence)
        {
            _ = _FinishSplashAsync(sequence);
        }
        else
        {
            _StartPlanners();
        }
    }

    // AC-1889: the backend's planners (AC-1380, AC-1381) start once the main window is shown, off the UI thread. Nothing
    // before Show or the session restore needs them: the worktree reconcile gate comes from Start, and the crash-net
    // sweep first ticks a quarter of an hour on. The recorder and the wake schedule begin a moment later than before.
    private static void _StartPlanners() => _ = _StartPlannersAsync();

    private static async Task _StartPlannersAsync()
    {
        using var milestone = new StartupMilestone(Program.Services.GetRequiredService<ILogger<App>>(), "StartPlanners");
        await Program.Services.GetRequiredService<CockpitBackend>().StartPlannersInBackgroundAsync();
    }

    private void _ShowMainWindow()
    {
        if (_mainWindow is not { } window)
        {
            return;
        }

        using (var milestone = new StartupMilestone(Program.Services.GetRequiredService<ILogger<App>>(), "MainWindow.Show()"))
        {
            window.Show();
        }

        _ = _LogFirstCommittedFrameAsync();
    }

    private static async Task _LogFirstCommittedFrameAsync(string phase = "first committed frame")
    {
        var logger = Program.Services.GetRequiredService<ILogger<App>>();
        var timeline = Program.Timeline;
        try
        {
            // Give bindings and layout a chance to submit the new content before requesting a render batch.
            using (timeline?.Measure(phase) ?? new StartupMilestone(logger, phase))
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                if (Compositor.TryGetDefaultCompositor() is not { } compositor)
                {
                    timeline?.Complete("render unavailable");
                    return;
                }

                await compositor.RequestCompositionBatchCommitAsync().Rendered.ConfigureAwait(false);
            }

            timeline?.Complete("ready");
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Startup frame probe failed for {Phase}.", phase);
            timeline?.Complete("render probe failed");
        }
    }

    // The assistant's standing parts: its hotkey, its host on the cockpit and the chip. AC-1422: internal so the
    // journeys start the assistant the way the cockpit does.
    internal void StartAssistant(CockpitViewModel cockpitViewModel)
    {
        // Resolve the assistant hotkey to start listening, and refresh it after Options saves so changes apply
        // immediately (AC-543). This does not start an assistant instance.
        var assistantPushToTalk = Program.Services.GetRequiredService<AssistantPushToTalkCoordinator>();

        // Load assistant availability at startup so the first F10 does not use the stale off-by-default state.
        // Availability checks start no instance; the first hold or click still does that.
        var assistantHost = Program.Services.GetRequiredService<AssistantSessionHost>();
        // AC-1343: fire-and-forget — reads only; the stale-read window before this resolves is accepted above.
        _ = assistantHost.ApplySettingsAsync();

        // Handed over rather than injected: the host is built *from* the cockpit view model, so the view model
        // cannot take it as a constructor argument. Options → Assistant needs it for the one thing only a living
        // assistant can do — restart onto a permission mode it was not launched with.
        cockpitViewModel.AssistantHost = assistantHost;

        // The chip, and what feeds it. Started here rather than in its constructor because it subscribes to the
        // open-mic coordinator, which is resolved further down — and because the view model it hands over has to
        // exist before the sidebar binds to it.
        var assistantIndicator = Program.Services.GetRequiredService<AssistantIndicatorCoordinator>();
        assistantIndicator.Start();
        assistantPushToTalk.FollowSettings(cockpitViewModel.AssistantOptions, assistantIndicator);

        // The broker reads the consent-bypass snapshot synchronously; refresh its singleton after Options saves so
        // disabled sources stop bypassing on the next request, not the next restart (AC-575).
        var consentBypass = Program.Services.GetRequiredService<AssistantConsentBypassPolicy>();
        // AC-1343: fire-and-forget — reads only, with its own try/catch (AssistantConsentBypassPolicy.cs:31).
        cockpitViewModel.AssistantOptions.Saved += (_, _) => _ = consentBypass.ApplySettingsAsync();

        assistantIndicator.SetCollapsed(cockpitViewModel.SidebarCollapsed);
        cockpitViewModel.AssistantIndicator = assistantIndicator.Indicator;
        cockpitViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CockpitViewModel.SidebarCollapsed))
            {
                assistantIndicator.SetCollapsed(cockpitViewModel.SidebarCollapsed);
            }
        };
    }

    // AC-1509: the plugins' first-start routes, before the wizard can open. Plugin phase 2 below runs only once the wizard
    // is done, so without this a plugin's route would exist for "Run setup again" and never on the first start itself.
    // Internal so the journeys run it in App's order.
    internal static void InitializeFirstStart()
    {
        if (Program.Services.GetService<PluginManager>() is null)
        {
            return;
        }

        Program.Services.GetRequiredService<PluginUiManager>().InitializeFirstStart(
            PluginUiManager.ActivateUi,
            Program.Services.GetRequiredService<CockpitBackend>().BackendHostFor(),
            discovered => new FirstStartHost(discovered.FolderId, discovered.Manifest.Name, Program.Services),
            Program.Services.GetRequiredService<IFirstStartRouteRegistry>());
    }

    // Phase 2 of the plugin lifecycle: the backend's half (AC-1392) with a DesktopBackendHost per plugin carrying the
    // built service provider, the cockpit as the contribution sink, the shared actions and its own storage slice;
    // then the UI parts. AC-1422: internal so the journeys run this phase itself, the plugins' UI parts included.
    internal void InitializePlugins()
    {
        using var milestone = new StartupMilestone(Program.Services.GetRequiredService<ILogger<App>>(), "plugins activated");
        if (Program.Services.GetService<PluginManager>() is null)
        {
            return;
        }

        var cockpit = Program.Services.GetRequiredService<CockpitViewModel>();
        var registrationStore = Program.Services.GetRequiredService<IPluginRegistrationStore>();
        var secretFieldStore = Program.Services.GetRequiredService<IPluginSecretFieldStore>();
        var dialogHost = Program.Services.GetRequiredService<IPluginDialogHost>();

        // One store for every plugin's cache, read once here (AC-1294): what a plugin can rebuild stays out of
        // `cockpit.json`, where a settings restore would have replaced it with the source machine's copy.
        var pluginCache = PluginCacheStore.ForStateRoot(Program.Services.GetService<ILogger<PluginCacheStore>>());

        // AC-1392: the declared secret keys and the terminal/shell switches, at the moment they always were. A plugin's
        // declared field names can turn a value the host did not recognise as a credential into one it does, so the
        // awareness banner (AC-41) re-evaluates (AC-1343: fire-and-forget, no persistence of its own).
        var backend = Program.Services.GetRequiredService<CockpitBackend>();
        if (backend.SeedPluginSettings())
        {
            _ = cockpit.Security.RefreshAsync();
        }

        var actions = new PluginActions(
            cockpit,
            () => _mainWindow is null ? null : TopLevel.GetTopLevel(_mainWindow)?.Clipboard,
            Program.Services.GetRequiredService<ISessionDialogService>(),
            Program.Services.GetRequiredService<ISessionProfileStore>(),
            new PluginBackendActions(
                Program.Services.GetRequiredService<ISessionProfileStore>(),
                Program.Services.GetRequiredService<IDelegationService>()));

        // One shared read/observe surface across all plugins, mirroring the single shared actions surface.
        var sessionObserver = new PluginSessionObserver(
            cockpit, Program.Services.GetService<ISessionRegistry>(), Program.Services.GetService<ISessionLauncher>());

        // The same singleton the startup banner (CockpitViewModel) and the Plugin manager read (#184) — a
        // contribution failure recorded here reaches both without a second source of truth to keep in sync.
        var diagnostics = Program.Services.GetRequiredService<PluginDiagnostics>();

        var firstPartyCompanionTools = new FirstPartyCompanionToolHost(
            Program.Services.GetRequiredService<ICompanionToolRegistry>(),
            _CreateFirstPartyCompanionToolStorage(registrationStore),
            sessionObserver);
        var assistantCompanionTool = Program.Services.GetRequiredService<AssistantIndicatorCoordinator>().CreateCompanionTool();
        if (!firstPartyCompanionTools.AddCompanionTool(assistantCompanionTool))
        {
            diagnostics.Record(
                "first-party-companion-tools",
                "Assistant",
                "companion-tool",
                $"Companion tool '{assistantCompanionTool.Id}' is already contributed by another plugin; this registration is ignored.");
        }

        // AC-239: the second first-party companion tool through the same host — proof the seam AC-238 built
        // carries more than one resident.
        var screenshots = Program.Services.GetRequiredService<ScreenshotCoordinator>();
        screenshots.AssistantScreenshotCaptured += async (_, _) =>
            await Program.Services.GetRequiredService<AssistantIndicatorCoordinator>().OpenCompanionComposerAsync();
        var screenshotCompanionTool = screenshots.CreateCompanionTool();
        if (!firstPartyCompanionTools.AddCompanionTool(screenshotCompanionTool))
        {
            diagnostics.Record(
                "first-party-companion-tools",
                "Screenshot",
                "companion-tool",
                $"Companion tool '{screenshotCompanionTool.Id}' is already contributed by another plugin; this registration is ignored.");
        }

        var attentionFeed = Program.Services.GetRequiredService<CompanionAttentionFeed>();
        if (firstPartyCompanionTools.AddCompanionTool(attentionFeed.CreateCompanionTool()))
        {
            firstPartyCompanionTools.AddCompanionTool(attentionFeed.CreateStatusTool());
            attentionFeed.Start();
        }

        // AC-1389: one backend host per plugin, shared by its backend part and the UI part's CockpitUiHost that forwards
        // what a backend can do too to it, and built on demand for a plugin that is only a UI part.
        var pluginManager = Program.Services.GetRequiredService<PluginManager>();
        var hosts = new Dictionary<DiscoveredPlugin, ICockpitHost>();
        ICockpitHost HostFor(DiscoveredPlugin discovered, Type pluginType)
        {
            lock (hosts)
            {
                return hosts.TryGetValue(discovered, out var existing) ? existing : hosts[discovered] = new DesktopBackendHost(
                    discovered.FolderId,
                    discovered.Manifest.Name,
                    Program.Services,
                    actions,
                    PluginStorage.ForPlugin(discovered, registrationStore, secretFieldStore),
                    sessionObserver,
                    diagnostics,
                    // AC-499: distinguish the plugin's own MCP provider registration from other plugins'.
                    pluginType,
                    pluginCache.CreateFor(discovered.FolderId),
                    discovered.Manifest.Capabilities,
                    pluginManager.RuntimeFor(discovered.FolderId));
            }
        }

        // AC-1389: the UI parts, after every backend part has registered, so a UI part can rely on its backend's
        // registrations (a provider it adds a config view to) being there.
        var uiParts = Program.Services.GetRequiredService<PluginUiManager>();
        cockpit.LocalPluginUiPart = uiParts.UiPartOf;
        ICockpitUiHost UiHostFor(DiscoveredPlugin discovered, ICockpitPluginUi ui) => new CockpitUiHost(
                discovered.FolderId,
                discovered.Manifest.Name,
                HostFor(discovered, ui.GetType()),
                Program.Services,
                cockpit,
                dialogHost,
                actions,
                sessionObserver,
                // The keys this plugin says hold a credential. They already gate encryption and the backup scrubber;
                // handing them to the widget registry lets a dashboard export drop them too, which is the third place
                // a declared secret has to be honoured.
                discovered.Manifest.SecretKeys ?? [],
                pluginManager.RuntimeFor(discovered.FolderId));
        // AC-2025: awaited by the activation, so a UI part that fails fails the update instead of reporting it done.
        pluginManager.StartUiPart = (discovered, plugin, isCurrent) => UiThreadCall.Uncapped(() =>
        {
            if (!isCurrent())
            {
                return Task.FromResult<string?>("The activation was abandoned.");
            }

            var failure = uiParts.InitializeUiOne(discovered, plugin, PluginUiManager.ActivateUi, UiHostFor);
            Program.Services.GetRequiredService<HelpService>().Invalidate();
            cockpit.RefreshLivePlugin(discovered.FolderId);
            return Task.FromResult(failure);
        });
        // AC-2024: uncapped, as a timeout here would leave the plugin half gone with its registration already saved.
        pluginManager.RunOnUiThread = work => UiThreadCall.Uncapped(() =>
        {
            work();
            return Task.CompletedTask;
        });
        pluginManager.UpdateBlocker = folderId => UiThreadCall.Uncapped(() => Task.FromResult<string?>(
            cockpit.Workspaces.HasGuardedPluginWorkspace(folderId) ? "A workspace of this plugin asks before it closes." : null));
        pluginManager.StopUiPart = uiParts.DeactivateUiAsync;
        pluginManager.Deactivated += (discovered, plugin) =>
        {
            // The host holds the runtime that just closed; the next activation has to build its own.
            lock (hosts)
            {
                hosts.Remove(discovered);
            }

            Program.Services.GetRequiredService<HelpService>().Invalidate();
            cockpit.ForgetLivePlugin(discovered.FolderId);
        };
        backend.InitializePlugins(
            (discovered, plugin) => HostFor(discovered, plugin.GetType()),
            () => uiParts.InitializeUi(PluginUiManager.ActivateUi, UiHostFor));
        cockpit.FollowRemoteFileWorkspaces(uiParts.RegisterRemoteFileWorkspaces);

        // The templates installed from a store (#69) join the ones the plugins ship, in the same registry: to the
        // operator "a flow somebody already drew" is one kind of thing, whether it came with a plugin or from a store.
        // Read after the plugins have registered theirs, so an id clash is the store's copy losing to the plugin's own.
        _RegisterInstalledTemplates(
            Program.Services.GetRequiredService<IWorkflowTemplateLibrary>(),
            Program.Services.GetRequiredService<IWorkflowTemplateRegistry>());

        // After plugin phase 2 exposes connections, migrate legacy name-keyed OAuth tokens to stable IDs (AC-403).
        // Block the already-visible UI until completion so it cannot briefly report a present credential missing;
        // later launches perform only a small, non-writing config read.
        Program.Services.GetRequiredService<McpOAuthTokenAdoption>().RunAsync().GetAwaiter().GetResult();

        _AskForRestoredSignIns(cockpit);

        // AC-2336: the vault's start-up check, after unlock; it wipes its section if encryption was turned off.
        var vault = Program.Services.GetRequiredService<IVaultOverviewService>();
        vault.UseEncryptionSettings(() => Dispatcher.UIThread.InvokeAsync(() => cockpit.OpenOptionsCategoryAsync("security")));
        cockpit.Vault.OpenOverview = () => _ = cockpit.OpenOptionsCategoryAsync("vault");
        cockpit.Vault.Attach(
            vault,
            Program.Services.GetRequiredService<Cockpit.Core.Abstractions.Sessions.ISessionRegistry>(),
            Program.Services.GetService<Cockpit.Core.Abstractions.Projects.IProjectStore>(),
            paneId => cockpit.OpenSessionByPane(paneId),
            () => _ = cockpit.OpenOptionsCategoryAsync("security"),
            cockpit.Security);
        vault.CheckAtStartAsync().GetAwaiter().GetResult();

        // AC-1506: provisioning's second phase, now that a connection's plugin can redeem the token. Not awaited here:
        // a plugin's sign-in may need this thread. What is left for the operator to do arrives as one toast.
        if (Program.Provisioning is { Failure: null } provisioning)
        {
            _ = _FinishProvisioningAsync(provisioning);
        }

        // Surface any load/init failures (phase 1 or 2), and any plugins now awaiting approval (AC-208), as
        // banners; the app kept running regardless.
        cockpit.RefreshPluginFailures();
        _ApplyDeferredAssistantProfile();
    }

    private static void _ApplyDeferredAssistantProfile()
    {
        var coordinator = Program.Services.GetRequiredService<DeferredAssistantProfileCoordinator>();
        var pendingAssistantName = coordinator.PendingAssistantName;
        var assistantName = string.IsNullOrWhiteSpace(pendingAssistantName)
            ? "The selected assistant"
            : pendingAssistantName;
        try
        {
            if (!coordinator.ApplyAsync().GetAwaiter().GetResult())
            {
                Program.Services.GetRequiredService<IToastService>().Show(
                    $"{assistantName} could not be started. Run setup again and try again.",
                    ToastSeverity.Error);
            }
        }
        catch (Exception exception)
        {
            Program.Services.GetRequiredService<ILogger<App>>().LogWarning(
                exception,
                "Applying the deferred first-run assistant profile for {AssistantName} failed.",
                assistantName);
            Program.Services.GetRequiredService<IToastService>().Show(
                $"{assistantName} could not be set as your assistant. Run setup again and try again.",
                ToastSeverity.Error);
        }
    }

    // AC-1503: what a restore left empty, one toast each so every line has its own button. The button opens the plugin's
    // own settings where the existing Sign in runs; nothing opens a browser by itself (AC-1517).
    private static void _AskForRestoredSignIns(CockpitViewModel cockpit)
    {
        var toasts = Program.Services.GetRequiredService<IToastService>();

        var notice = Program.Services.GetRequiredService<McpSignInNotice>();

        foreach (var signIn in RestoredSignIns.Take(CockpitBuild.StateRoot))
        {
            // A stored MCP token names its server and no plugin; the plugin that contributed that server owns its Sign in.
            var serverPlugin = signIn.PluginId is null ? _PluginContributing(signIn.Label) : null;

            if ((signIn.PluginId ?? serverPlugin) is { } pluginId && cockpit.HasPluginSettings(pluginId))
            {
                var name = serverPlugin is null ? cockpit.PluginSettings[pluginId].PluginName : signIn.Label;
                // Sticky: after a restore this is the only place the operator is told, and five seconds is not enough to read it.
                // A toast action is synchronous, so the wrapper observes and logs the detached settings task.
                toasts.Show(
                    EmptiedSignIn.Ask(name),
                    ToastSeverity.Warning,
                    [new ToastAction("Sign in", () => _ = _OpenPluginSettingsAsync(cockpit, pluginId))],
                    sticky: true);

                if (serverPlugin is not null)
                {
                    // The startup check would name the same server a second time.
                    notice.Announced(signIn.Label);
                }
            }
            else
            {
                toasts.Show(EmptiedSignIn.Ask(signIn.Label), ToastSeverity.Warning);
            }
        }
    }

    // The plugin whose IPluginMcpProvider lists a server of this name, or null when none does.
    private static string? _PluginContributing(string serverName)
    {
        foreach (var (discovered, plugin) in Program.Services.GetRequiredService<PluginManager>().LoadedParts)
        {
            try
            {
                if (plugin is IPluginMcpProvider provider && provider.GetMcpServers().Any(server => string.Equals(server.Name, serverName, StringComparison.Ordinal)))
                {
                    return discovered.FolderId;
                }
            }
            catch (Exception exception)
            {
                Program.Services.GetService<ILoggerFactory>()?.CreateLogger("Cockpit.App.RestoredSignIns").LogWarning(exception,"Plugin {Plugin} failed to list its MCP servers while a restored sign-in was matched.", discovered.FolderId);
            }
        }

        return null;
    }

    // AC-1503: a bound project whose Depot check cannot get an answer (typically: not signed in) is said once, with the way
    // to the Depot settings, instead of the sync going quiet for good.
    private static void _SayWhenDepotSyncCannotCheck(CockpitViewModel cockpit)
    {
        if (Program.Services.GetService<DepotSyncWatcher>() is not { } watcher)
        {
            return;
        }

        var toasts = Program.Services.GetRequiredService<IToastService>();
        var catalog = Program.Services.GetRequiredService<IProjectCatalog>();
        var signIns = Program.Services.GetService<PluginSignInStanding>();
        watcher.WaitsForSignIn = () => signIns is null ? Task.FromResult(false) : signIns.WaitsAsync("depot");
        watcher.OnFailing = (projectId, reason, offerSettings) =>
        {
            var name = catalog.Current.Settings.Projects.FirstOrDefault(project => project.Id == projectId)?.Name ?? projectId;
            var message = $"The Depot sync cannot check {name}: {reason}";

            if (offerSettings && cockpit.HasPluginSettings("depot"))
            {
                // A toast action is synchronous, so the wrapper observes and logs the detached settings task.
                toasts.Show(message, ToastSeverity.Warning, "Open Depot settings", () => _ = _OpenPluginSettingsAsync(cockpit, "depot"));
            }
            else
            {
                toasts.Show(message, ToastSeverity.Warning);
            }
        };
    }

    // AC-1510: a setting changed both here and on another machine is the operator's choice, offered from a toast so it
    // never interrupts; the dialog lists every open one again, so a toast dismissed unread loses nothing.
    private static void _AskWhenSettingsConflict()
    {
        if (Program.Services.GetService<SettingsCarrierSync>() is not { } sync)
        {
            return;
        }

        var toasts = Program.Services.GetRequiredService<IToastService>();
        sync.Restart = () => Program.Services.GetRequiredService<IAppRestartService>().Restart();
        sync.OnConflicts = conflicts => Dispatcher.UIThread.Post(() => toasts.Show(
            $"{(conflicts.Count == 1 ? "1 setting" : $"{conflicts.Count} settings")} changed both here and on your other machine. Nothing was overwritten.",
            ToastSeverity.Warning,
            // Toast actions cannot return a task; the handler logs and surfaces failures itself.
            [new ToastAction("Choose…", () => _ = _ChooseSettingsAsync(sync))],
            sticky: false,
            source: "Settings sync",
            key: "settings-sync.conflicts"));
    }

    private static async Task _ChooseSettingsAsync(SettingsCarrierSync sync)
    {
        try
        {
            if (sync.Conflicts is not { Count: > 0 } conflicts
                || Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
            {
                return;
            }

            var answers = await new SettingsConflictDialog { DataContext = new SettingsConflictViewModel(conflicts) }
                .ShowDialog<IReadOnlyDictionary<string, bool>?>(owner);
            if (answers is { Count: > 0 })
            {
                await sync.ResolveAsync(answers);
            }
        }
        catch (Exception exception)
        {
            Program.Services.GetService<ILoggerFactory>()?.CreateLogger("Cockpit.App.SettingsSync").LogWarning(exception, "Applying the settings choices failed");
            Program.Services.GetRequiredService<IToastService>().Show($"Your choices could not be applied: {exception.Message}", ToastSeverity.Error);
        }
    }

    private static async Task _FinishProvisioningAsync(ProvisioningOutcome provisioning)
    {
        try
        {
            await _FinishProvisioningCoreAsync(provisioning);
        }
        catch (Exception exception)
        {
            Program.Services.GetService<ILoggerFactory>()?.CreateLogger("Cockpit.Provisioning")
                .LogWarning(exception, "Finishing provisioning failed.");
        }
    }

    private static async Task _FinishProvisioningCoreAsync(ProvisioningOutcome provisioning)
    {
        var finished = await ProvisionManifestApplier.FinishAsync(
            provisioning,
            Program.Services.GetRequiredService<PluginChannelHub>(),
            CockpitBuild.StateRoot,
            Program.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Cockpit.Provisioning"));
        Program.Provisioning = finished;
        var cockpit = Program.Services.GetRequiredService<CockpitViewModel>();
        // The report only knows plugin ids; the user should read the name the button shows.
        var named = (finished.Manifest?.Connections ?? []).Select(connection => connection.Plugin).Distinct().Where(cockpit.HasPluginSettings).ToList();
        var open = finished.Report
            .Where(line => line.Reason is ProvisionManifestApplier.SignInNeeded or ProvisionManifestApplier.TokenNeeded or ProvisionManifestApplier.ConnectionSkipped)
            .Select(line => named.Aggregate(line.Detail, (detail, plugin) => detail?.Replace(
                $"the settings of plugin {plugin} and", $"the {cockpit.PluginSettings[plugin].PluginName} settings and")))
            .ToList();
        if (open.Count == 0)
        {
            return;
        }

        var message = $"This cockpit was set up for you. Still to do: {string.Join("; ", open)}.";
        var signInPlugin = (finished.Manifest?.Connections ?? [])
            .Where(connection => finished.Report.Any(line => line.Reason == ProvisionManifestApplier.SignInNeeded && line.Path == $"connections.{connection.Id}"))
            .Select(connection => connection.Plugin)
            .FirstOrDefault(cockpit.HasPluginSettings);
        if (signInPlugin is null)
        {
            Program.Services.GetRequiredService<IToastService>().Show(message, ToastSeverity.Information);
            return;
        }

        Program.Services.GetRequiredService<IToastService>().Show(
            message, ToastSeverity.Information, $"Open {cockpit.PluginSettings[signInPlugin].PluginName} settings",
            // A toast action is synchronous, so the wrapper observes and logs the detached settings task.
            () => _ = _OpenPluginSettingsAsync(cockpit, signInPlugin));
    }

    private static async Task _OpenPluginSettingsAsync(CockpitViewModel cockpit, string pluginId)
    {
        try
        {
            await cockpit.OpenPluginSettingsAsync(pluginId);
        }
        catch (Exception exception)
        {
            Program.Services.GetService<ILoggerFactory>()?.CreateLogger("Cockpit.App.PluginSettings")
                .LogWarning(exception, "Opening settings for plugin {PluginId} failed.", pluginId);
        }
    }

    private static void _RegisterInstalledTemplates(IWorkflowTemplateLibrary library, IWorkflowTemplateRegistry registry)
    {
        foreach (var installed in library.Load())
        {
            try
            {
                registry.Register(new WorkflowTemplate(
                    installed.Id,
                    installed.Name,
                    installed.Description ?? string.Empty,
                    installed.Json,
                    installed.Category ?? "Installed"));
            }
            catch (InvalidOperationException)
            {
                // A plugin already offers a template under this id — its own copy wins, and the store's is skipped
                // rather than taking the app down over a name.
            }
        }
    }

    // First-party companion tools use their own durable storage slice; this is not a synthetic plugin.
    private static PluginStorage _CreateFirstPartyCompanionToolStorage(IPluginRegistrationStore store)
    {
        const string ownerId = "first-party-companion-tools";
        return new PluginStorage(
            store.LoadDataAsync(ownerId).GetAwaiter().GetResult(),
            // AC-1343: Set is fire-and-forget — safe because PluginRegistrationStore.DisposeAsync drains it through
            // CockpitConfigFileAccess.FlushAsync before the container releases the store on exit. AC-2444: the write
            // is returned, so SetAsync can wait for it.
            data => store.SaveDataAsync(ownerId, data));
    }

    // Restores and focuses the main window from the tray. A non-null window proves onboarding already ran, so this
    // route needs no separate gate (AC-509).
    public void ShowMainWindow()
    {
        if (_mainWindow is null)
        {
            return;
        }

        WindowActivation.BringToFront(_mainWindow);
    }

    // Really quits the app (tray "Quit", a restart): through the lifetime's ShutdownRequested like a log-off, so whatever
    // listens there (a plugin shutting its engine down first, AC-1711) hears every quit; that handler runs the teardown.
    public void RequestQuit()
    {
        LifecycleLog.Write("Quit requested from inside the app (tray Quit or a restart handoff).");
        IsQuitting = true;
        if (_desktop is { } desktop)
        {
            desktop.TryShutdown();
            return;
        }

        _ = TearDownThenShutdownAsync();
    }

    // Every quit route ends here. The lifetime's `Shutdown()` is a *forced* shutdown that never raises
    // ShutdownRequested, which is why RequestQuit asks with TryShutdown first instead of calling this directly.
    internal async Task TearDownThenShutdownAsync()
    {
        // Before the first await, so MainWindow's close sees a real quit rather than a close-to-tray.
        IsQuitting = true;

        if (_mainWindow is Views.MainWindow main && !await main.ConfirmWorkspaceCloseAsync().ConfigureAwait(true))
        {
            IsQuitting = false;
            return;
        }

        await Program.TearDownCockpitAsync();

        // Posted, not called: with nothing to tear down this returns inside the ShutdownRequested handler that just
        // cancelled, and re-entering the lifetime's shutdown from there is asking for it.
        Dispatcher.UIThread.Post(() => _desktop?.Shutdown());
    }

    // AC-860: one subscription, taken when the main window is up — every window reads the app-wide variant set here,
    // so one per TopLevel would be the same work seven times over (`TopLevel.PlatformSettings` is not public in 12.1
    // anyway). The stand stays on the view model and is saved from there. `platform` is a seam for headless tests.
    internal void FollowTheme(CockpitViewModel cockpit, IPlatformSettings? platform = null)
    {
        platform ??= PlatformSettings;
        var selector = new Theming.ThemeSelector(
            cockpit.ThemeMode,
            platform?.GetColorValues().ThemeVariant ?? PlatformThemeVariant.Dark,
            variant => RequestedThemeVariant = variant);

        selector.SetMode(cockpit.ThemeMode);
        cockpit.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CockpitViewModel.ThemeMode))
            {
                selector.SetMode(cockpit.ThemeMode);
            }
        };
        if (platform is not null)
        {
            // Fired by the OS; nothing here says on which thread, and the variant is a UI property.
            platform.ColorValuesChanged += (_, values) =>
                Dispatcher.UIThread.Post(() => selector.SetSystem(values.ThemeVariant));
        }
    }

    // Keep the tray icon visible so support is obvious; only the setting changes close into hide (#33).
    // Otherwise it remains a Show/Quit shortcut and closing exits normally.
    private void _SetUpTrayIcon()
    {
        var showItem = new NativeMenuItem($"Show {CockpitProduct.DisplayName}");
        showItem.Click += (_, _) => ShowMainWindow();

        // AC-237: toggles rather than only shows, since the window's own header has no tray-independent way to
        // reopen it once hidden — this is the DoD's "pops up/hides from the tray" both ways.
        var companionItem = new NativeMenuItem("Show / hide companion");
        companionItem.Click += (_, _) => Program.Services.GetRequiredService<CompanionWindowPresenter>().Toggle();

        var quitItem = new NativeMenuItem("Quit");
        quitItem.Click += (_, _) => RequestQuit();

        var tray = new TrayIcon
        {
            Icon = CockpitWindowChrome.CreateAppIcon(),
            ToolTipText = CockpitProduct.DisplayName,
            Menu = new NativeMenu { Items = { showItem, companionItem, quitItem } },
        };
        tray.Clicked += (_, _) => ShowMainWindow();

        TrayIcon.SetIcons(this, [tray]);
    }

    // AC-1804: what still needs you from a plugin, in the state root; only the caller of RestoreCockpitAsync picks it.
    internal const string KeptNotificationsFile = "notifications.json";

    private static readonly TimeSpan StartupNotificationWindow = TimeSpan.FromSeconds(10);

    // AC-1803: opened before the plugins start, since restored sign-ins and a plugin's first tick already post then.
    internal static void BeginStartupNotifications(CockpitViewModel cockpit) =>
        cockpit.ToastHost.BeginStartupNotificationBundle(StartupNotificationWindow, () => _ = cockpit.ShowNotificationsAsync());

    // Load workspaces before restoring their AI-session panes (AC-410). InitializeAsync never throws, so a failed
    // load continues safely with the in-memory default and nothing to restore. AC-1343: waits for thresholdsLoaded
    // first — a restored pane reads CockpitViewModel.UsageThresholds once, at creation, null until then.
    internal static async Task RestoreCockpitAsync(CockpitViewModel cockpit, Task thresholdsLoaded, string? keptNotificationsPath = null)
    {
        if (keptNotificationsPath is not null)
        {
            await cockpit.ToastHost.RestoreNotificationsAsync(keptNotificationsPath);
        }

        // No host (a test driving the restore on its own) means no startup attempt to report on or complete.
        var attempt = Program.Services?.GetService<StartupAttempt>();
        if (attempt is { Disabled.Count: > 0 })
        {
            _SayWhatTheLastStartTurnedOff(attempt.Disabled);
        }

        await thresholdsLoaded;
        await cockpit.Workspaces.InitializeAsync();
        await cockpit.RestoreSessionPanesAsync();

        // AC-2039: restored and still up a while later, so this start did not keep the operator out.
        _ = attempt?.CompleteAfterAsync(StartupAttempt.StableAfter);
    }

    // AC-2109: the same plugin was being restored in two interrupted starts, so this one turned it off.
    private static void _SayWhatTheLastStartTurnedOff(IReadOnlyList<DisabledPlugin> disabled)
    {
        var names = string.Join(", ", disabled.Select(plugin => plugin.Name));
        var toasts = Program.Services.GetRequiredService<IToastService>();
        var administration = Program.Services.GetRequiredService<IPluginAdministration>();
        toasts.Show(
            $"Cockpit stopped during two starts while it was opening {names}, so {(disabled.Count == 1 ? "it is" : "they are")} turned off for now.",
            ToastSeverity.Warning,
            [new ToastAction("Turn back on", () => _ = _TurnBackOnAsync(disabled, administration, toasts))],
            sticky: true,
            source: null,
            key: StartupAttempt.FileName);
    }

    private static async Task _TurnBackOnAsync(IReadOnlyList<DisabledPlugin> disabled, IPluginAdministration administration, IToastService toasts)
    {
        foreach (var plugin in disabled)
        {
            await administration.SetEnabledAsync(plugin.Id, enabled: true, plugin.PinnedSha256);
        }

        toasts.Show($"{string.Join(", ", disabled.Select(plugin => plugin.Name))} will load again at the next start.", ToastSeverity.Information);
    }

    // Starts the scheduled resumes (AC-234) and, unlike the bare fire-and-forget this replaces, watches how that
    // goes. A scheduler that failed to start is the one failure nobody notices by itself: nothing is on screen to
    // look wrong, and the first sign would be a resume that quietly never arrives, hours later (AC-368).
    private static void _NotifyStoppedLeftovers()
    {
        if (StaleSessionProcessSweep.StoppedPanes is not { Count: > 0 } panes)
        {
            return;
        }

        var registry = Program.Services.GetRequiredService<ISessionRegistry>();
        var names = string.Join(", ", panes.Select(paneId =>
            paneId.Length == 0 ? "a pane of an older Cockpit build" : registry.Find(paneId)?.Title ?? paneId));
        var message = $"Stopped the session still running from a previous Cockpit run in: {names}. Start it again to pick the work back up.";
        Program.Services.GetService<ILoggerFactory>()?.CreateLogger("Cockpit.App.LeftoverSessions").LogWarning("{Message}", message);
        Program.Services.GetRequiredService<IToastService>().Show(message, ToastSeverity.Warning);
    }

    private static async Task _StartScheduledResumesAsync(CockpitViewModel cockpit)
    {
        try
        {
            await cockpit.StartScheduledResumesAsync();
        }
        catch (Exception exception)
        {
            Program.Services.GetService<ILoggerFactory>()?.CreateLogger("Cockpit.App.ScheduledResumes")
                .LogError(exception, "Scheduled resumes could not be started; nothing that was scheduled will be sent.");

            // Said out loud, on the same host the startup toasts use: silence here is what AC-368 was.
            cockpit.ToastHost.Add(
                "Scheduled resumes are not running — anything scheduled will not be sent.",
                ToastSeverity.Error,
                null,
                null);
        }
    }

    // Builds the usage-threshold settings (AC-233) from what every registered provider declares — TTY and SDK
    // alike, since a provider can offer either route and declares the same signals for both — and hands the saved
    // values to the cockpit so sessions started from here judge their figures by them.
    private static async Task _LoadUsageThresholdsAsync(CockpitViewModel cockpit, IUsageThresholdStore store)
    {
        var providers = new List<(string ProviderId, string DisplayName, IReadOnlyList<PluginUsageSignal> Signals)>();
        var ttyRegistry = Program.Services.GetService<IPluginTtyProviderRegistry>();
        var sdkRegistry = Program.Services.GetService<IPluginProviderRegistry>();

        foreach (var registration in ttyRegistry?.Registrations ?? [])
        {
            providers.Add((registration.ProviderId, registration.DisplayName, registration.UsageSignals));
        }

        foreach (var registration in sdkRegistry?.Registrations ?? [])
        {
            // A provider registered on both routes declares the same signals for each; list it once.
            if (!providers.Any(entry => string.Equals(entry.ProviderId, registration.ProviderId, StringComparison.OrdinalIgnoreCase)))
            {
                providers.Add((registration.ProviderId, registration.DisplayName, registration.UsageSignals));
            }
        }

        var settings = new UsageThresholdsViewModel(store);
        await settings.LoadAsync(providers, providerId => ttyRegistry?.OwnerOf(providerId) ?? sdkRegistry?.OwnerOf(providerId));

        cockpit.UsageThresholdSettings = settings;
        cockpit.UsageThresholds = await store.LoadAsync();
    }
}
