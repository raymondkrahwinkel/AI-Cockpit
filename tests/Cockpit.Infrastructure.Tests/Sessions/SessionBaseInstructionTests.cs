using Cockpit.Core.Abstractions.Worktrees;
using Cockpit.Core.Sessions;
using Cockpit.Core.Worktrees;
using Cockpit.Infrastructure.Sessions;
using NSubstitute;

namespace Cockpit.Infrastructure.Tests.Sessions;

public class SessionBaseInstructionTests
{
    // AC-1942 (L2 data loss): a scratch directory without a marker is set aside intact, not a permanent block.
    [Fact]
    public async Task Create_DirectoryWithoutMarker_MovesItAsideIntactAndStartsAFreshOwnedOne()
    {
        var previous = Environment.GetEnvironmentVariable(SessionScratch.BaseVariable);
        var basis = Path.Combine(Path.GetTempPath(), $"cockpit-scratch-{Guid.NewGuid():N}");
        try
        {
            Environment.SetEnvironmentVariable(SessionScratch.BaseVariable, basis);
            var pane = Guid.NewGuid().ToString("N");
            var path = SessionScratch.PathFor(pane);
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "render.png"), "keep me");

            var created = SessionScratch.Create(pane);

            Assert.Equal(path, created);
            Assert.Equal(pane, SessionScratch.OwnerOf(created));
            var orphan = Assert.Single(Directory.GetDirectories(basis, Path.GetFileName(path) + "-orphan-*"));
            Assert.Equal("keep me", File.ReadAllText(Path.Combine(orphan, "render.png")));

            // AC-2401 (F): closing cleans up off the calling (UI) thread, and a restart of the pane can wait for it.
            var callerThread = 0;
            var cleanupThread = 0;
            var registered = new TaskCompletionSource<IReadOnlyList<WorktreeRecord>>();
            var worktrees = Substitute.For<IWorktreeManager>();
            worktrees.ListAsync(Arg.Any<CancellationToken>()).Returns(_ =>
            {
                cleanupThread = Environment.CurrentManagedThreadId;
                return registered.Task;
            });
            var cleanup = Task.CompletedTask;
            var caller = new Thread(() =>
            {
                callerThread = Environment.CurrentManagedThreadId;
                cleanup = SessionScratchCleanup.DeleteAsync(created, pane, worktrees, logger: null);
            });
            caller.Start();
            caller.Join();
            var pending = SessionScratchCleanup.PendingFor(pane);
            Assert.False(pending.IsCompleted, "a restart of the pane waits while the cleanup runs");
            registered.SetResult([]);
            await cleanup;

            Assert.True(pending.IsCompletedSuccessfully);
            Assert.Same(Task.CompletedTask, SessionScratchCleanup.PendingFor(pane));
            Assert.NotEqual(callerThread, cleanupThread);
            Assert.False(Directory.Exists(created));
        }
        finally
        {
            Environment.SetEnvironmentVariable(SessionScratch.BaseVariable, previous);
            Directory.Delete(basis, recursive: true);
        }
    }
}
