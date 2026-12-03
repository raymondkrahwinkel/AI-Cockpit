using System.Threading.Channels;
using Avalonia.Threading;
using Cockpit.App.Services;
using Cockpit.App.Plugins;
using Cockpit.App.ViewModels;
using Cockpit.Core.Abstractions.Audio;
using Cockpit.Core.Abstractions.Delegation;
using Cockpit.Core.Abstractions.Profiles;
using Cockpit.Core.Abstractions.Layout;
using Cockpit.Core.Abstractions.Notifications;
using Cockpit.Core.Abstractions.SessionBehavior;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Terminal;
using Cockpit.Core.Abstractions.TranscriptDisplay;
using Cockpit.Core.Abstractions.Voice;
using Cockpit.Core.Layout;
using Cockpit.Core.ModelIntelligence;
using Cockpit.Core.Notifications;
using Cockpit.Core.Profiles;
using Cockpit.Core.SessionBehavior;
using Cockpit.Core.Sessions;
using Cockpit.Core.Terminal;
using Cockpit.Core.TranscriptDisplay;
using Cockpit.Core.Voice;
using Cockpit.Core.Workspaces;
using Cockpit.Infrastructure.Sessions;
using Cockpit.Infrastructure.Plugins;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.UI;
using Cockpit.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Cockpit.App.ViewTests;

[Collection("avalonia")]
public sealed class PluginStartSessionDeliveryTests
{
    [Fact]
    public Task PluginSessionActions_HoldTheFirstTurnAndFocusOnlyExistingPanes() => HeadlessAvalonia.RunAsync(async () =>
    {
        var registry = new SessionRegistry();
        var launcher = new DesktopLauncher.Slot();
        var cockpit = _Cockpit(registry, launcher.Get);
        launcher.Launcher = DesktopLauncher.Over(cockpit, registry);

        var profiles = Substitute.For<ISessionProfileStore>();
        profiles.LoadAsync().Returns(Task.FromResult<IReadOnlyList<SessionProfile>>(
            [new SessionProfile("Codex", new ClaudeConfig("/fake/.claude"))]));
        var actions = new PluginActions(cockpit, () => null, Substitute.For<ISessionDialogService>(),
            profiles, new PluginBackendActions(profiles, Substitute.For<IDelegationService>()));

        var name = await Task.Run(() => actions.StartSessionAsync(
            "codex",
            "Book the confirmed week proposal.",
            null,
            "Hours week 43"));

        Assert.Equal("Hours week 43", name);
        var session = Assert.IsType<ThreadCheckedSession>(Assert.Single(cockpit.Sessions));
        Assert.True(session.HasPromptWaitingToBeDelivered);
        Assert.Equal(string.Empty, session.InputText);

        var other = new SessionViewModel();
        var otherDesk = Workspace.Create("Other desk", WorkspaceType.Sessions);
        cockpit.Workspaces.Settings = cockpit.Workspaces.Settings.WithWorkspace(otherDesk);
        session.WorkspaceId = otherDesk.Id;
        var activeDesk = cockpit.Workspaces.Settings.Workspaces.First(workspace => workspace.Type == WorkspaceType.Sessions && workspace.Id != otherDesk.Id);
        cockpit.Sessions.Add(other);
        cockpit.Workspaces.SelectWorkspaceCommand.Execute(activeDesk.Id);
        Assert.Equal(activeDesk.Id, cockpit.Workspaces.Active?.Id);
        cockpit.SimpleView = false;
        cockpit.SelectedSession = other;
        var surfaces = new RecordingUiSurfaces();
        using var services = new ServiceCollection().AddSingleton(cockpit)
            .AddSingleton(new PluginChannelHub(NullLogger<PluginChannelHub>.Instance)).BuildServiceProvider();
        ICockpitUiHost uiHost = new CockpitUiHost("test", "Test", Substitute.For<ICockpitHost>(), services, surfaces, surfaces, surfaces, surfaces, []);

        Assert.True(await Task.Run(() => uiHost.FocusSessionAsync(session.PaneId)));
        Assert.Same(session, cockpit.SelectedSession);
        Assert.False(await uiHost.FocusSessionAsync("closed-pane"));
        Assert.Same(session, cockpit.SelectedSession);
        cockpit.SimpleView = true;
        cockpit.SimpleSelectedSession = other;
        cockpit.Workspaces.SelectWorkspaceCommand.Execute(activeDesk.Id);
        Assert.True(await uiHost.FocusSessionAsync(session.PaneId));
        Assert.Same(session, cockpit.SimpleSelectedSession);
        Assert.Equal(otherDesk.Id, cockpit.Workspaces.Active?.Id);
        Assert.True(session.IsPaneVisible);
        Assert.True(session.HasPromptWaitingToBeDelivered);
        Assert.Equal(string.Empty, session.InputText);
        await _SimpleHomeDeliversTheHeldImageAsync();
    });

    private static async Task _SimpleHomeDeliversTheHeldImageAsync()
    {
        var profile = new SessionProfile("Default", new ClaudeConfig("/fake/.claude")) { ImageInputMode = ImageInputMode.On };
        var profiles = Substitute.For<ISessionProfileStore>();
        profiles.LoadAsync().Returns(Task.FromResult<IReadOnlyList<SessionProfile>>([profile]));
        var driver = Substitute.For<ISessionDriver>();
        driver.Capabilities.Returns(SessionCapabilities.ClaudeCli);
        var events = Channel.CreateUnbounded<SessionEvent>();
        driver.Events.Returns(events.Reader.ReadAllAsync());
        var drivers = Substitute.For<ISessionDriverFactory>();
        drivers.Create(Arg.Any<SessionProfile?>()).Returns(driver);
        await using var session = TestSessions.Pane(new SessionManager(drivers));
        var launcher = Substitute.For<ISessionLauncher>();
        var cockpit = _Cockpit(new SessionRegistry(), () => launcher, profiles);
        cockpit.Sessions.Add(session);
        launcher.StartSessionAsync(Arg.Any<SessionLaunchRequest>())
            .Returns(new LaunchedSession(session.PaneId, "Opening image", null));
        byte[] image = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        var delivered = new TaskCompletionSource<IReadOnlyList<ImageAttachment>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.SendUserMessageAsync("Opening image", Arg.Any<IReadOnlyList<ImageAttachment>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                delivered.SetResult(call.Arg<IReadOnlyList<ImageAttachment>?>());
                return Task.CompletedTask;
            });

        SimpleHomeViewModel home = cockpit.SimpleHome;
        home.ChooseFolder("/fake");
        home.InputText = "Opening image";
        await home.InjectScreenshotAsync(image);
        await home.SendCommand.ExecuteAsync(null);
        Assert.Same(session, cockpit.SimpleSelectedSession);
        Assert.True(session.HasPromptWaitingToBeDelivered);
        await session.StartConfiguredAsync(profile, SessionOptionCatalog.DefaultPermissionMode,
            SessionOptionCatalog.DefaultModel, SessionOptionCatalog.DefaultEffort);

        var images = await delivered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(images);
        Assert.Equal(ImageAttachment.FromBytes(image, "image/png"), Assert.Single(images));
        Assert.Empty(session.PendingAttachments);
    }

    private static CockpitViewModel _Cockpit(SessionRegistry registry, Func<ISessionLauncher> launcher, ISessionProfileStore? profiles = null)
    {
        var notifications = Substitute.For<INotificationSettingsStore>();
        notifications.LoadAsync().Returns(new NotificationSettings());
        var transcriptDisplay = Substitute.For<ITranscriptDisplaySettingsStore>();
        transcriptDisplay.LoadAsync().Returns(new TranscriptDisplaySettings());
        var sessionBehavior = Substitute.For<ISessionBehaviorSettingsStore>();
        sessionBehavior.LoadAsync().Returns(new SessionBehaviorSettings());
        var layout = Substitute.For<ILayoutSettingsStore>();
        layout.LoadAsync().Returns(new LayoutSettings());
        var voice = Substitute.For<IVoiceSettingsStore>();
        voice.LoadAsync().Returns(new VoiceSettings());
        var terminal = Substitute.For<ITerminalSettingsStore>();
        terminal.LoadAsync().Returns(new TerminalSettings());

        return new CockpitViewModel(
            () => new ThreadCheckedSession(),
            () => new TtyViewModel(),
            Substitute.For<ISessionDialogService>(),
            Substitute.For<IAudioCaptureService>(),
            Substitute.For<IAudioPlaybackService>(),
            Substitute.For<IAttentionNotifier>(),
            notifications,
            transcriptDisplay,
            sessionBehavior,
            layout,
            voice,
            terminal,
            sessionProfileStore: profiles,
            sessionRegistry: registry,
            sessionLauncher: launcher);
    }

    private sealed class ThreadCheckedSession : SessionViewModel
    {
        public override bool CanTakeAPrompt
        {
            get
            {
                Assert.True(Dispatcher.UIThread.CheckAccess(), "Prompt readiness must be checked on the UI thread.");
                return base.CanTakeAPrompt;
            }
        }
    }
}
