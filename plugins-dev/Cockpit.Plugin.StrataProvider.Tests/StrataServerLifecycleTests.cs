namespace Cockpit.Plugin.StrataProvider.Tests;

public sealed class StrataServerLifecycleTests
{
    [Fact]
    public async Task ConcurrentStartsShareOneServerAndOneDownload()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int starts = 0;
        int stops = 0;
        var config = new StrataConfig();
        var lifecycle = new StrataServerLifecycle(async (_, _, cancellationToken) =>
        {
            Interlocked.Increment(ref starts);
            entered.TrySetResult();
            await ready.Task.WaitAsync(cancellationToken);
            return new StrataServer("model", () =>
            {
                Interlocked.Increment(ref stops);
                return Task.CompletedTask;
            });
        });

        var firstStart = lifecycle.AcquireAsync(config, null, timeout.Token);
        await entered.Task.WaitAsync(timeout.Token);
        var secondStart = lifecycle.AcquireAsync(config, null, timeout.Token);
        ready.SetResult();
        await using var first = await firstStart;
        await using var second = await secondStart;

        Assert.Equal(1, starts);
        Assert.Equal(first.Model, second.Model);
        await first.DisposeAsync();
        Assert.Equal(0, stops);
        await second.DisposeAsync();
        Assert.Equal(1, stops);

        // A start on another port and the settings button need the same model: one download, joined by both.
        var downloads = new StrataModelDownloads();
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int downloadRuns = 0;
        Task Download(Action<string> onLine, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref downloadRuns);
            return finish.Task.WaitAsync(cancellationToken);
        }

        var fromSession = downloads.JoinAsync("model", 1, Download, fromSession: true, timeout.Token);
        var fromButton = downloads.JoinAsync("model", 1, Download, fromSession: false, timeout.Token);
        finish.SetResult();
        await fromSession;
        await fromButton;
        Assert.Equal(1, downloadRuns);

        // Closing the last session pauses the download; a start right after waits for that cleanup, then downloads again.
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int pausedRuns = 0;
        async Task Slow(Action<string> onLine, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref pausedRuns) == 1)
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    await cleanup.Task;
                    throw;
                }
            }
        }

        using var closed = new CancellationTokenSource();
        var closing = downloads.JoinAsync("model", 1, Slow, fromSession: true, closed.Token);
        closed.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => closing);
        var restart = downloads.JoinAsync("model", 1, Slow, fromSession: true, timeout.Token);
        Assert.False(restart.IsCompleted);
        cleanup.SetResult();
        Assert.False(await restart);
        Assert.True(await downloads.JoinAsync("model", 1, Slow, fromSession: true, timeout.Token));
        Assert.Equal(2, pausedRuns);

        // An unreadable run profile of one model marks only that model as needing setup; it never fails the catalog for the others.
        var root = Path.Combine(Path.GetTempPath(), "strata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "install"));
        try
        {
            File.WriteAllText(Path.Combine(root, "install", "strata-flash.json"), "{ not json");
            File.WriteAllText(Path.Combine(root, "install", "strata-qwen.json"), "{\"backend\":\"hip\"}");
            var installation = new StrataManagedInstallation(root);
            Assert.True(installation.NeedsSetup("flash", "hip"));
            Assert.False(installation.NeedsSetup("qwen", "hip"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
