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
    }
}
