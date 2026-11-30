namespace Cockpit.Plugin.Ssh;

internal interface ISshConnection : IDisposable
{
    Task Ready { get; }
    Task Exited { get; }
    Task<SshRunResult> RunAsync(string script, int timeoutSeconds, CancellationToken cancellationToken);
    bool TryExpire(TimeSpan idle);
}

internal sealed record SshRunResult(
    string Stdout, string Stderr, int? ExitCode, bool Truncated, bool TimedOut = false, bool StillRunning = false);
