using System.Net;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Cockpit.App.ViewModels;
using Cockpit.App.Views;
using Cockpit.Core.Abstractions.Assistant;
using Cockpit.Core.Abstractions.Profiles;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Voice;
using Cockpit.Core.Assistant;
using Cockpit.Core.ModelIntelligence;
using Cockpit.Core.Profiles;
using Cockpit.Core.Sessions;
using Cockpit.Core.Swarm;
using Cockpit.Infrastructure.BackendApi;
using Cockpit.Infrastructure.Mcp;
using Cockpit.Infrastructure.Sessions;
using Cockpit.Infrastructure.ModelIntelligence;
using Cockpit.Infrastructure.Swarm;
using Cockpit.Plugins.Abstractions.Sessions;
using Cockpit.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Cockpit.App.ViewTests;

// Attachment previews need Avalonia's bitmap decoder.
[Collection("avalonia")]
public class AssistantChatComposerTests
{
    /// <summary>A real 1×1 PNG — the attachment chip decodes what it is given.</summary>
    private static byte[] Png => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    /// <summary>
    /// Criterion 4: a pasted image with nothing typed goes, instead of hanging in the strip forever. Both gates
    /// used to refuse it — the window's CanSend and the host's own empty-text guard.
    /// </summary>
    [Fact]
    public async Task AMessageWithOnlyAnImage_Sends() => await HeadlessAvalonia.RunAsync(async () =>
    {
        var events = Channel.CreateUnbounded<SessionEvent>();
        var driver = Substitute.For<ISessionDriver>();
        driver.Capabilities.Returns(SessionCapabilities.ClaudeCli);
        driver.Events.Returns(events.Reader.ReadAllAsync());
        var factory = Substitute.For<ISessionDriverFactory>();
        factory.Create(Arg.Any<SessionProfile?>()).Returns(driver);
        var providers = Substitute.For<IProviderModelIntelligence>();
        providers.ReadAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new PluginModelIntelligence
        {
            Models = [new("opus") { PublicModelRef = "~anthropic/claude-opus-latest" }],
        });
        var catalog = Substitute.For<IModelIntelligence>();
        var snapshots = new TaskCompletionSource<IReadOnlyList<ModelSnapshot>>(TaskCreationOptions.RunContinuationsAsynchronously);
        catalog.GetSnapshotsAsync(Arg.Any<CancellationToken>()).Returns(snapshots.Task);
        var reader = new ModelImageInputReader(catalog, providers, Substitute.For<IPluginProviderRegistry>());
        var now = DateTimeOffset.UtcNow;
        var clock = Substitute.For<TimeProvider>();
        clock.GetUtcNow().Returns(_ => now);
        var scheduled = new TaskCompletionSource<TimerCallback>(TaskCreationOptions.RunContinuationsAsynchronously);
        clock.CreateTimer(Arg.Any<TimerCallback>(), Arg.Any<object?>(), Arg.Any<TimeSpan>(), Arg.Any<TimeSpan>()).Returns(call =>
        {
            scheduled.TrySetResult(call.ArgAt<TimerCallback>(0));
            return Substitute.For<ITimer>();
        });
        var profiles = Substitute.For<ISessionProfileStore>();
        await using var runtime = new SessionRuntime(factory, Profile, imageInput: reader, profiles: profiles, timeProvider: clock);
        var manager = Substitute.For<ISessionManager>();
        manager.Create(Arg.Any<SessionProfile?>()).Returns(runtime);
        await using var session = TestSessions.Pane(manager);
        await session.StartConfiguredAsync(Profile, SessionOptionCatalog.DefaultPermissionMode, SessionOptionCatalog.ResolveModel("opus"), SessionOptionCatalog.DefaultEffort);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pasteReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.PropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(SessionViewModel.CanPasteImages) && session.CanPasteImages)
            {
                pasteReady.TrySetResult();
            }
        };
        runtime.EventAppended += evt =>
        {
            if (evt is SessionCapabilitiesChanged { Capabilities.SupportsVision: true })
            {
                ready.TrySetResult();
            }
            if (evt is SessionInitialized)
            {
                confirmed.TrySetResult(runtime.Capabilities?.SupportsVision == true);
            }
        };
        var snapshot = new ModelSnapshot("~anthropic/claude-opus-latest", "Opus", new(null, null), null, null, new(null, null, null), [], [],
            "OpenRouter", now, TimeSpan.FromHours(1)) { SupportsImageInput = true, AliasTarget = "anthropic/claude-opus-4.7" };
        snapshots.SetResult([snapshot]);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await scheduled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        scheduled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await runtime.SendUserMessageAsync("hello");
        events.Writer.TryWrite(new SessionInitialized { SessionId = "S1", Cwd = "/repo", Tools = [], Model = "claude-opus-4-7" });
        Assert.True(await confirmed.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        var refresh = await scheduled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True((await reader.ReadAsync(Profile, "claude-opus-4-7")).OpenRouter?.SupportsImageInput);
        await pasteReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(session.CanPasteImages);
        var host = _FakeHost(session);
        var vm = new AssistantChatViewModel(host, _FakeSettingsStore(), Substitute.For<IVoicePlaybackQueue>());
        session.PendingAttachments.Add(new ImageAttachmentViewModel(Png, a => session.PendingAttachments.Remove(a)));

        Assert.True(vm.SendCommand.CanExecute(null));

        await vm.SendCommand.ExecuteAsync(null);

        await host.Received().SubmitAsync(Arg.Is<Draft>(draft => draft.Text == string.Empty && draft.Images.Count == 1),
            Arg.Any<Action>(), Arg.Any<CancellationToken>());

        clock.Received().CreateTimer(Arg.Any<TimerCallback>(), Arg.Any<object?>(), TimeSpan.FromHours(1), Timeout.InfiniteTimeSpan);
        catalog.GetSnapshotsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<ModelSnapshot>>(new HttpRequestException("offline")));
        var retry = await RefreshAsync(refresh, TimeSpan.FromHours(1), TimeSpan.FromSeconds(30));
        Assert.True(runtime.Capabilities?.SupportsVision);
        retry = await RefreshAsync(retry, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60));
        retry = await RefreshAsync(retry, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120));
        retry = await RefreshAsync(retry, TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(240));
        retry = await RefreshAsync(retry, TimeSpan.FromSeconds(240), TimeSpan.FromSeconds(480));
        retry = await RefreshAsync(retry, TimeSpan.FromSeconds(480), TimeSpan.FromMinutes(15));
        retry = await RefreshAsync(retry, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(15));

        catalog.GetSnapshotsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<ModelSnapshot>>([snapshot with { SupportsImageInput = false, FetchedAt = now }]));
        retry = await RefreshAsync(retry, TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(45));
        Assert.False(runtime.Capabilities?.SupportsVision);
        catalog.GetSnapshotsAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<ModelSnapshot>>(new HttpRequestException("offline")));
        retry = await RefreshAsync(retry, TimeSpan.FromMinutes(45), TimeSpan.FromSeconds(30));

        clock.ClearReceivedCalls();
        catalog.ClearReceivedCalls();
        profiles.Saved += Raise.Event<Func<IReadOnlyList<SessionProfile>, Task>>((object)new[] { Profile with { ImageInputMode = ImageInputMode.Off } });
        retry(null);
        profiles.Saved += Raise.Event<Func<IReadOnlyList<SessionProfile>, Task>>((object)new[] { Profile with { ImageInputMode = ImageInputMode.On } });
        retry(null);
        clock.DidNotReceive().CreateTimer(Arg.Any<TimerCallback>(), Arg.Any<object?>(), Arg.Any<TimeSpan>(), Arg.Any<TimeSpan>());
        await catalog.DidNotReceive().GetSnapshotsAsync(Arg.Any<CancellationToken>());
        await _SendTakesTextAndImagesBeforeDeliveryAsync(assistant: false);
        await _SendTakesTextAndImagesBeforeDeliveryAsync(assistant: true);
        await _RefusedImageDraftIsRestoredAsync(supportsImages: true, imageCount: 11);
        await _RefusedImageDraftIsRestoredAsync(supportsImages: false, imageCount: 1);
        await _FailedSendReturnsDraftAsync(assistant: true);
        await _FailedSendReturnsDraftAsync(newText: "new text");
        await _FailedSendReturnsDraftAsync(newChip: true);
        await _FailedSendReturnsDraftAsync(newReply: true);
        await _FailedQueuedSendReturnsDraftAsync();
        await _FailedRemoteSendReturnsDraftOnceAsync();
        await _InjectionsLeaveDraftAndReplyUntouchedAsync();
        await _SwarmImageLeavesOperatorDraftUntouchedAsync();

        async Task<TimerCallback> RefreshAsync(TimerCallback callback, TimeSpan elapsed, TimeSpan expected)
        {
            now += elapsed;
            scheduled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            clock.ClearReceivedCalls();
            callback(null);
            var next = await scheduled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Received(1).CreateTimer(Arg.Any<TimerCallback>(), Arg.Any<object?>(), expected, Timeout.InfiniteTimeSpan);
            return next;
        }
    });

    /// <summary>
    /// Criterion 5: Arrow-Up on an empty box brings the last queued message back to edit. The session's own recall
    /// puts it in the session's composer, which this window does not show — so it has to land in the window's box.
    /// </summary>
    [Fact]
    public void RecallingAQueuedMessage_PutsItInTheWindowsOwnInputBox() => HeadlessAvalonia.Run(() =>
    {
        var session = new SessionViewModel();
        // The parameterless constructor is the previewer's — it seeds a sample queued message; a real session
        // starts with an empty queue.
        session.QueuedMessages.Clear();
        var vm = new AssistantChatViewModel(_FakeHost(session), _FakeSettingsStore(), Substitute.For<IVoicePlaybackQueue>());
        session.QueuedMessages.Add(new QueuedMessageViewModel(new QueuedPrompt("kijk hier nog eens naar", []), replyTo: null, m => session.QueuedMessages.Remove(m)));

        Assert.True(vm.RecallLastQueuedMessage());

        Assert.Equal("kijk hier nog eens naar", vm.InputText);
        Assert.Empty(session.InputText);
        Assert.Empty(session.QueuedMessages);
    });

    private static readonly SessionProfile Profile = new("default", new ClaudeConfig(@"C:\fake\.claude"));

    private static async Task _SendTakesTextAndImagesBeforeDeliveryAsync(bool assistant)
    {
        var entered = new TaskCompletionSource<IReadOnlyList<ImageAttachment>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (pane, driver) = await _StartDraftSessionAsync();
        await using var session = pane;
        driver.SendUserMessageAsync("look", Arg.Any<IReadOnlyList<ImageAttachment>?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            entered.TrySetResult(call.Arg<IReadOnlyList<ImageAttachment>?>() ?? []);
            return release.Task;
        });
        var host = _FakeHost(session);
        host.SubmitAsync(Arg.Any<Draft>(), Arg.Any<Action>(), Arg.Any<CancellationToken>()).Returns(call =>
            TestSessions.Assistant(session).SubmitAsync(call.Arg<Draft>(), ownsDraft: true, call.Arg<Action>()));
        using var vm = new AssistantChatViewModel(host, _FakeSettingsStore(), Substitute.For<IVoicePlaybackQueue>());
        session.AddPastedImage(Png);
        if (assistant)
        {
            vm.InputText = "look";
        }
        else
        {
            session.InputText = "look";
        }

        Task sending = assistant ? vm.SendCommand.ExecuteAsync(null) : session.SendCommand.ExecuteAsync(null);
        try
        {
            var images = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(session.PendingAttachments);
            Assert.Empty(assistant ? vm.InputText : session.InputText);
            session.AddPastedImage(Png);
            Assert.Single(images);
        }
        finally
        {
            release.TrySetResult();
            await sending;
        }

        Assert.Single(session.PendingAttachments);
    }

    private static async Task _SwarmImageLeavesOperatorDraftUntouchedAsync()
    {
        var (pane, driver) = await _StartDraftSessionAsync();
        await using var session = pane;
        using var vm = new AssistantChatViewModel(_FakeHost(session), _FakeSettingsStore(), Substitute.For<IVoicePlaybackQueue>());
        vm.InputText = "operator draft";
        session.AddPastedImage(Png);
        ImageAttachmentViewModel operatorChip = Assert.Single(session.PendingAttachments);
        var received = new TaskCompletionSource<IReadOnlyList<ImageAttachment>>(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.SendUserMessageAsync("[from Desktop] remote image", Arg.Any<IReadOnlyList<ImageAttachment>?>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                received.TrySetResult(call.Arg<IReadOnlyList<ImageAttachment>?>() ?? []);
                return Task.CompletedTask;
            });

        string path = Path.Combine(Environment.GetEnvironmentVariable("COCKPIT_SCRATCH") ?? Path.GetTempPath(), $"swarm-draft-{Guid.NewGuid():N}");
        DirectoryInfo directory = Directory.CreateDirectory(path);
        try
        {
            using var certificate = new NodeSelfSignedCertificate(Path.Combine(path, "node.pfx"));
            var identity = new SwarmIdentity(certificate);
            var member = new SwarmMember(certificate.Value.PublicKey.ExportSubjectPublicKeyInfo(), "Desktop",
                1, [], 7443, identity.MemberId, DateTimeOffset.UnixEpoch, 1);
            var membership = new SwarmMembershipStore(Path.Combine(path, "members.json"));
            membership.Save(SwarmMembership.Replay([identity.Sign(SwarmMembership.ToPayload(member))]));
            var leadership = Substitute.For<ISwarmLeadership>();
            leadership.IsSelf.Returns(true);
            leadership.WithLeader(Arg.Any<Func<SwarmMember?, bool>>()).Returns(call => call.Arg<Func<SwarmMember?, bool>>()(member));
            using ServiceProvider services = new ServiceCollection().AddSingleton(identity).AddSingleton(membership).BuildServiceProvider();
            var relay = new SwarmAssistantRelay(leadership, services) { Start = _ => Task.FromResult<IAssistantSession?>(TestSessions.Assistant(session)) };

            var message = new SwarmAssistantMessage(Guid.NewGuid(), "remote image", [Png]);
            Assert.True(await relay.ReceiveAsync(member.Id, message, CancellationToken.None));
            Assert.Equal(ImageAttachment.FromBytes(Png, "image/png"), Assert.Single(await received.Task.WaitAsync(TimeSpan.FromSeconds(5))));
            Assert.Equal("operator draft", vm.InputText);
            Assert.Same(operatorChip, Assert.Single(session.PendingAttachments));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task _RefusedImageDraftIsRestoredAsync(bool supportsImages, int imageCount)
    {
        var (pane, driver) = await _StartDraftSessionAsync(supportsImages);
        await using var session = pane;
        var reply = new TranscriptEntryViewModel(TranscriptEntryKind.UserText, "existing");
        session.Transcript.Add(reply);
        session.InputText = "draft";
        session.PendingReplyTo = reply;
        for (var index = 0; index < imageCount; index++)
        {
            session.PendingAttachments.Add(new ImageAttachmentViewModel(Png, chip => session.PendingAttachments.Remove(chip)));
        }

        await session.SendCommand.ExecuteAsync(null);

        Assert.Equal("draft", session.InputText);
        Assert.Equal(imageCount, session.PendingAttachments.Count);
        Assert.Same(reply, session.PendingReplyTo);
        Assert.Contains(session.Transcript, row => row.Kind == TranscriptEntryKind.Error);
        await driver.DidNotReceive().SendUserMessageAsync(
            Arg.Any<string>(), Arg.Any<IReadOnlyList<ImageAttachment>?>(), Arg.Any<CancellationToken>());
    }

    private static async Task _FailedSendReturnsDraftAsync(
        bool assistant = false, string newText = "", bool newChip = false, bool newReply = false)
    {
        var (pane, driver) = await _StartDraftSessionAsync();
        await using var session = pane;
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.SendUserMessageAsync(Arg.Any<string>(), Arg.Any<IReadOnlyList<ImageAttachment>?>(), Arg.Any<CancellationToken>())
            .Returns(_ => failed.Task);
        var originalReply = new TranscriptEntryViewModel(TranscriptEntryKind.UserText, "original target");
        var nextReply = new TranscriptEntryViewModel(TranscriptEntryKind.UserText, "new target");
        session.Transcript.Add(originalReply);
        session.Transcript.Add(nextReply);
        session.PendingReplyTo = originalReply;
        session.AddPastedImage(Png);
        var host = _FakeHost(session);
        host.SubmitAsync(Arg.Any<Draft>(), Arg.Any<Action>(), Arg.Any<CancellationToken>()).Returns(call =>
            TestSessions.Assistant(session).SubmitAsync(call.Arg<Draft>(), ownsDraft: true, call.Arg<Action>()));
        using var vm = new AssistantChatViewModel(host, _FakeSettingsStore(), Substitute.For<IVoicePlaybackQueue>());
        if (assistant)
        {
            vm.InputText = "original";
        }
        else
        {
            session.InputText = "original";
        }
        Task sending = assistant ? vm.SendCommand.ExecuteAsync(null) : session.SendCommand.ExecuteAsync(null);
        Assert.False(sending.IsCompleted);

        session.InputText = newText;
        if (newChip)
        {
            session.AddPastedImage(Png);
        }
        if (newReply)
        {
            session.PendingReplyTo = nextReply;
        }
        failed.SetException(new InvalidOperationException("driver send failed"));
        await sending;

        if (newText.Length > 0 || newChip || newReply)
        {
            Assert.Equal(newText, session.InputText);
            Assert.Equal(newChip ? 1 : 0, session.PendingAttachments.Count);
            Assert.Same(newReply ? nextReply : null, session.PendingReplyTo);
            Assert.False(session.RecallLastQueuedMessage());
            session.InputText = string.Empty;
            foreach (ImageAttachmentViewModel chip in session.PendingAttachments.ToArray())
            {
                chip.RemoveCommand.Execute(null);
            }
            session.PendingReplyTo = null;
            Assert.True(session.RecallLastQueuedMessage());
        }

        Assert.Equal("original", assistant ? vm.InputText : session.InputText);
        Assert.Single(session.PendingAttachments);
        Assert.Same(originalReply, session.PendingReplyTo);
    }

    private static async Task _FailedQueuedSendReturnsDraftAsync()
    {
        var (pane, driver) = await _StartDraftSessionAsync(supportsMidTurnInput: false);
        await using var session = pane;
        driver.SendUserMessageAsync("queued", Arg.Any<IReadOnlyList<ImageAttachment>?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException(new InvalidOperationException("queued send failed")));
        session.IsBusy = true;
        session.InputText = "queued";
        session.AddPastedImage(Png);
        await session.SendCommand.ExecuteAsync(null);
        Assert.Single(session.QueuedMessages);

        var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.PendingAttachments.CollectionChanged += (_, _) => restored.TrySetResult();
        Assert.IsType<SessionHost>(session.Control).CompleteTurn();
        await restored.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("queued", session.InputText);
        Assert.Single(session.PendingAttachments);
        Assert.Empty(session.QueuedMessages);
    }

    private static async Task _InjectionsLeaveDraftAndReplyUntouchedAsync()
    {
        var (pane, driver) = await _StartDraftSessionAsync();
        await using var session = pane;
        var reply = new TranscriptEntryViewModel(TranscriptEntryKind.UserText, "reply target");
        session.Transcript.Add(reply);
        session.PendingReplyTo = reply;
        session.AddPastedImage(Png);
        ImageAttachmentViewModel chip = Assert.Single(session.PendingAttachments);
        session.InputText = "operator text";
        session.IsBusy = true;

        Assert.Equal(PromptSubmission.Sent, await session.SubmitInjectedPromptAsync(new Draft("mid-turn injection", [], null)));
        await driver.Received(1).SendUserMessageAsync("mid-turn injection",
            Arg.Is<IReadOnlyList<ImageAttachment>?>(images => images == null || images.Count == 0), Arg.Any<CancellationToken>());
        var directFailure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.SendUserMessageAsync("direct injection", Arg.Any<IReadOnlyList<ImageAttachment>?>(), Arg.Any<CancellationToken>())
            .Returns(_ => directFailure.Task);
        session.InjectAndSubmit("direct injection");
        try
        {
            Assert.False(session.SendCommand.CanExecute(null));
            Assert.Equal("operator text", session.InputText);
            Assert.Same(chip, Assert.Single(session.PendingAttachments));
        }
        finally
        {
            directFailure.TrySetException(new InvalidOperationException("direct injection failed"));
            await (session.SendCommand.ExecutionTask ?? Task.CompletedTask);
        }

        Assert.Equal(PromptSubmission.Failed, await session.SubmitInjectedPromptAsync(new Draft(" ", [], null)));
        var fail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.SendUserMessageAsync("failed injection", Arg.Any<IReadOnlyList<ImageAttachment>?>(), Arg.Any<CancellationToken>())
            .Returns(_ => fail.Task);
        Task<PromptSubmission> submitting = session.SubmitInjectedPromptAsync(new Draft("failed injection", [], null));
        Assert.False(submitting.IsCompleted);
        fail.SetException(new InvalidOperationException("injection failed"));
        Assert.Equal(PromptSubmission.Failed, await submitting);

        Assert.Equal("operator text", session.InputText);
        Assert.Same(chip, Assert.Single(session.PendingAttachments));
        Assert.Same(reply, session.PendingReplyTo);
        await session.SendCommand.ExecuteAsync(null);
        Assert.Contains(session.Transcript, row => row.Text == "operator text" && row.ReplyTo == reply);
    }

    private static async Task _FailedRemoteSendReturnsDraftOnceAsync()
    {
        var http = new HttpClient(new _RefusedSubmit()) { BaseAddress = new Uri("https://backend.invalid/") };
        using var client = new BackendApiClient(http, TimeProvider.System, "api/v1/events");
        var remote = new RemoteSessionHandle(client, "remote", isAssistant: false);
        var control = Substitute.For<ISessionControl>();
        control.IsRunning.Returns(true);
        control.SubmitAsync(Arg.Any<QueuedPrompt>(), Arg.Any<bool>())
            .Returns(call => remote.SubmitAsync(call.Arg<QueuedPrompt>(), call.Arg<bool>()));
        remote.TurnFailedToStart += (prompt, exception) =>
            control.TurnFailedToStart += Raise.Event<Action<QueuedPrompt, Exception>>(prompt, exception);
        var controls = Substitute.For<ISessionControlFactory>();
        controls.Create(Arg.Any<Func<string>>()).Returns(control);
        await using var session = new SessionViewModel(controls) { InputText = "unsent image" };
        session.AddPastedImage(Png);

        await session.SendCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("unsent image", session.InputText);
        Assert.Single(session.PendingAttachments);
        session.TakeDraft();
        Assert.False(session.RecallLastQueuedMessage());
    }

    private sealed class _RefusedSubmit : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    private static async Task<(SessionViewModel Session, ISessionDriver Driver)> _StartDraftSessionAsync(
        bool supportsImages = true, bool supportsMidTurnInput = true)
    {
        var driver = Substitute.For<ISessionDriver>();
        driver.Events.Returns(_EmptyEvents());
        driver.Capabilities.Returns(SessionCapabilities.ClaudeCli with
        {
            SupportsVision = supportsImages,
            SupportsMidTurnInput = supportsMidTurnInput,
        });
        var factory = Substitute.For<ISessionDriverFactory>();
        factory.Create(Arg.Any<SessionProfile?>()).Returns(driver);
        var session = TestSessions.Pane(new SessionManager(factory));
        await session.StartConfiguredAsync(
            Profile with { ImageInputMode = supportsImages ? ImageInputMode.On : ImageInputMode.Off },
            SessionOptionCatalog.DefaultPermissionMode, SessionOptionCatalog.DefaultModel, SessionOptionCatalog.DefaultEffort);
        return (session, driver);
    }

    /// <summary>AC-942 criterion 3: Esc interrupts the turn, same as clicking Stop.</summary>
    [Fact]
    public async Task Escape_WhileBusy_InterruptsTheTurn() => await HeadlessAvalonia.RunAsync(async () =>
    {
        var (vm, session, driver, playback) = await _StartedVmAsync();
        session.IsBusy = true;
        var window = new AssistantChatWindow { Width = 420, Height = 560, DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var box = _InputBox(window);

        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();

        await driver.Received().InterruptAsync(Arg.Any<CancellationToken>());
        playback.Received().StopAll();
        window.Close();
    });

    /// <summary>AC-942 criterion 3: an open mention picker wins Esc over the interrupt.</summary>
    [Fact]
    public async Task Escape_WithMentionPickerOpen_ClosesThePicker_AndDoesNotInterrupt() => await HeadlessAvalonia.RunAsync(async () =>
    {
        var (vm, session, driver, _) = await _StartedVmAsync();
        session.IsBusy = true;
        session.WorkingDirectory = "/repo";
        var window = new AssistantChatWindow { Width = 420, Height = 560, DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var box = _InputBox(window);
        box.Text = "@";
        box.CaretIndex = 1;
        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = Key.None });
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.MentionPicker.IsOpen);

        box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.MentionPicker.IsOpen);
        await driver.DidNotReceive().InterruptAsync(Arg.Any<CancellationToken>());
        window.Close();
    });

    private static TextBox _InputBox(Window window) =>
        window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "InputBox");

    private static async Task<(AssistantChatViewModel Vm, SessionViewModel Session, ISessionDriver Driver, IVoicePlaybackQueue Playback)> _StartedVmAsync()
    {
        var driver = Substitute.For<ISessionDriver>();
        driver.Events.Returns(_EmptyEvents());
        var factory = Substitute.For<ISessionDriverFactory>();
        factory.Create(Arg.Any<SessionProfile?>()).Returns(driver);
        var session = TestSessions.Pane(new SessionManager(factory));
        await session.StartConfiguredAsync(
            Profile, SessionOptionCatalog.DefaultPermissionMode, SessionOptionCatalog.DefaultModel, SessionOptionCatalog.DefaultEffort);

        var playback = Substitute.For<IVoicePlaybackQueue>();
        var vm = new AssistantChatViewModel(_FakeHost(session), _FakeSettingsStore(), playback);
        return (vm, session, driver, playback);
    }

    private static async IAsyncEnumerable<SessionEvent> _EmptyEvents(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        yield break;
    }

    private static IAssistantSessionHost _FakeHost(SessionViewModel? session)
    {
        var host = Substitute.For<IAssistantSessionHost>();
        host.Session.Returns(TestSessions.Assistant(session));
        host.Activity.Returns(AssistantActivity.Ready);
        host.EnsureStartedAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult<IAssistantSession?>(TestSessions.Assistant(session)));
        host.SubmitAsync(Arg.Any<Draft>(), Arg.Any<Action>(), Arg.Any<CancellationToken>()).Returns(PromptSubmission.Sent);
        return host;
    }

    private static IAssistantSettingsStore _FakeSettingsStore()
    {
        var store = Substitute.For<IAssistantSettingsStore>();
        store.LoadAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new AssistantSettings { IsEnabled = true }));
        return store;
    }
}
