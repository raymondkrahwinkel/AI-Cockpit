using Avalonia.Threading;
using Cockpit.App.Services;
using Cockpit.App.ViewModels;
using Cockpit.Core.Abstractions.Diagnostics;
using Cockpit.Core.Abstractions.Notifications;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Voice;
using Cockpit.Core.Assistant;
using Cockpit.Core.Diagnostics;
using Cockpit.Core.Notifications;
using Cockpit.Core.Profiles;
using Cockpit.Core.Sessions;
using Cockpit.Infrastructure.Agents;
using Cockpit.Infrastructure.Sessions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Cockpit.App.ViewTests;

/// <summary>
/// AC-1373: the session registry follows the cockpit's panes, SDK and TTY alike, and a handle taken from it
/// reaches its pane from a request thread. Every read here happens off the UI thread, the way the backend will.
/// </summary>
[Collection("avalonia")]
public class SessionRegistryFeedTests
{
    [Fact]
    public async Task ClosingAPane_RemovesItWhileTheConversationIndexIsBlocked()
    {
        var sessions = new SessionRegistry();
        var inbox = new AgentMessageInbox();
        var settings = Substitute.For<INotificationSettingsStore>();
        settings.LoadAsync().Returns(new NotificationSettings());
        using var watcher = new SessionWatcher(inbox);
        using var monitor = new SessionMonitor(inbox, settings, watcher, NullLogger<SessionMonitor>.Instance)
        {
            Watching = () => sessions.All,
            Tail = _ => Task.FromResult<IReadOnlyList<string>>([]),
        };
        const int rootId = 900_001;
        const int childId = 900_002;
        const int deadParentId = 900_003;
        const int unrelatedId = 900_004;
        var started = DateTimeOffset.UnixEpoch;
        var executable = Path.Combine(Path.GetTempPath(), "job-child");
        var root = new ProcessRow(rootId, 0, TimeSpan.Zero, 0, executable, started);
        var child = new ProcessRow(childId, deadParentId, TimeSpan.Zero, 0, executable, started);
        var reused = child with { StartedAt = started.AddSeconds(1) };
        var table = Substitute.For<IProcessTableReader>();
        IReadOnlyList<ProcessRow> rows = [root, child with { ParentProcessId = rootId }];
        table.Read().Returns(_ => rows);
        table.ReadFresh().Returns(_ => rows);
        var resources = new ResourceMonitor(table, _ => null, monitor.ObserveClosedSession);
        var disposing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var jobGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var index = Substitute.For<IConversationIndex>();
        var indexGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closeStaging = new TaskCompletionSource<ConversationRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        index.StageCloseAsync(Arg.Any<ConversationRecord>()).Returns(call =>
        {
            closeStaging.TrySetResult(call.Arg<ConversationRecord>());
            return indexGate.Task;
        });
        var (cockpit, closing, staying) = Dispatcher.UIThread.Invoke(() =>
        {
            var cockpit = new CockpitViewModel(null, null, null, null, null, null, null, null, null, null, null, null,
                sessionRegistry: sessions, conversationIndex: index, resourceMonitor: resources);
            var closing = new SessionViewModel
            {
                HasPersistedPane = true,
                BelongsToNoWorkspace = true,
                ProcessId = rootId,
                SessionStatus = SessionStatus.Done,
            };
            var job = Substitute.For<IAsyncDisposable>();
            job.DisposeAsync().Returns(_ => _DisposeJobAsync());
            async ValueTask _DisposeJobAsync()
            {
                disposing.TrySetResult();
                await jobGate.Task;
                rows = [reused];
            }
            closing.OwnLifetimeScope(job);
            var staying = new SessionViewModel();
            cockpit.Sessions.Add(closing);
            cockpit.Sessions.Add(staying);
            cockpit.SampleResources();
            rows = [root, child];
            cockpit.SampleResources();
            return (cockpit, closing, staying);
        });
        Assert.NotNull(sessions.Find(closing.PaneId));

        try
        {
            await monitor.RunOnceAsync();
            Assert.DoesNotContain(inbox.Drain(AssistantIdentity.PaneId, 25).Messages, _IsAbandonedReport);
            Task close = Dispatcher.UIThread.InvokeAsync(() => cockpit.CloseSessionCommand.ExecuteAsync(closing));
            await disposing.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Null(sessions.Find(closing.PaneId));
            await monitor.RunOnceAsync();
            Assert.DoesNotContain(inbox.Drain(AssistantIdentity.PaneId, 25).Messages, _IsAbandonedReport);
            jobGate.TrySetResult();
            await close.WaitAsync(TimeSpan.FromSeconds(2));
            await monitor.RunOnceAsync();
            Assert.DoesNotContain(inbox.Drain(AssistantIdentity.PaneId, 25).Messages, _IsAbandonedReport);
            Assert.Null(sessions.Find(closing.PaneId));
            Assert.NotNull(sessions.Find(staying.PaneId));
            Assert.NotNull((await closeStaging.Task.WaitAsync(TimeSpan.FromSeconds(2))).ClosedAt);
            await Dispatcher.UIThread.InvokeAsync(() => cockpit.CloseSessionCommand.ExecuteAsync(closing))
                .WaitAsync(TimeSpan.FromSeconds(2));

            // The same lookup must report a child that really survives the close of its own pane.
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                staying.BelongsToNoWorkspace = true;
                staying.ProcessId = rootId;
                staying.SessionStatus = SessionStatus.Done;
                rows = [root, reused with { ParentProcessId = rootId }];
                cockpit.SampleResources();
                rows = [root with { StartedAt = started.AddSeconds(2) }, reused,
                    new ProcessRow(unrelatedId, rootId, TimeSpan.Zero, 0, executable, started.AddSeconds(3))];
                return cockpit.CloseSessionCommand.ExecuteAsync(staying);
            }).WaitAsync(TimeSpan.FromSeconds(2));
            await monitor.RunOnceAsync();
            var report = Assert.Single(inbox.Drain(AssistantIdentity.PaneId, 25).Messages, _IsAbandonedReport);
            Assert.Equal(staying.PaneId, report.SubjectPaneId);
            Assert.Contains($"PID {childId}, parent PID {deadParentId}", report.Body, StringComparison.Ordinal);
            Assert.Contains(executable, report.Body, StringComparison.Ordinal);
            Assert.DoesNotContain($"PID {unrelatedId}", report.Body, StringComparison.Ordinal);

            var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            table.ReadFresh().Returns(_ =>
            {
                readStarted.TrySetResult();
                releaseRead.Task.GetAwaiter().GetResult();
                return rows;
            });
            var blocked = Dispatcher.UIThread.Invoke(() =>
            {
                var pane = new SessionViewModel { BelongsToNoWorkspace = true, ProcessId = rootId };
                cockpit.Sessions.Add(pane);
                return pane;
            });
            Task blockedClose = Dispatcher.UIThread.InvokeAsync(() => cockpit.CloseSessionCommand.ExecuteAsync(blocked));
            try
            {
                await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
                await blockedClose.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Null(sessions.Find(blocked.PaneId));
            }
            finally
            {
                releaseRead.TrySetResult();
                await blockedClose.WaitAsync(TimeSpan.FromSeconds(2));
            }
        }
        finally
        {
            jobGate.TrySetResult();
            indexGate.TrySetResult();
            await Dispatcher.UIThread.InvokeAsync(async () => await cockpit.DisposeAsync()).WaitAsync(TimeSpan.FromSeconds(2));
        }

        _ = index.Received(1).StageCloseAsync(Arg.Any<ConversationRecord>());
    }

    private static bool _IsAbandonedReport(Core.Abstractions.Agents.AgentMessage message) =>
        message.Body.Contains("abandoned-processes", StringComparison.Ordinal);

    // CLAUDE.md, SDK↔TTY: the statusline, reading a transcript back and pushing text plus Enter belong on both routes.
    [Fact]
    public async Task ATtyPane_IsReachableThroughItsHandle()
    {
        var sessions = new SessionRegistry();
        var written = new List<string>();
        var slice = new SessionTranscriptSlice([new SessionTranscriptEntry("AssistantText", "cutting the branch", null)], TotalEntries: 7);
        var paneId = Dispatcher.UIThread.Invoke(() =>
        {
            var cockpit = new CockpitViewModel(sessionRegistry: sessions);
            var reader = Substitute.For<ISessionTranscriptReader>();
            reader.ReadEntries(Arg.Any<SessionProfile?>(), Arg.Any<string?>(), 1).Returns(slice);
            var tty = new TtyViewModel(Substitute.For<ITtyLauncher>(), Substitute.For<ITtySessionProviderResolver>(), transcriptReader: reader)
            {
                Statusline = "AC-1373",
                PromptSink = written.Add,
            };
            tty.TrackLimits("session-7.json", [], null);
            tty.MarkHostedTuiReady();
            cockpit.Sessions.Add(tty);
            return tty.PaneId;
        });

        var handle = sessions.Find(paneId);

        Assert.NotNull(handle);
        Assert.Equal("AC-1373", handle.Statusline);
        Assert.Same(slice, await handle.ReadTranscriptAsync(1));
        Assert.True(await handle.SendPromptAsync("carry on"));
        Assert.Equal(["carry on\r"], Dispatcher.UIThread.Invoke(() => written.ToList()));
    }
}
