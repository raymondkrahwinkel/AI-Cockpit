using Cockpit.Core.Abstractions.Worktrees;
using Cockpit.Core.Sessions;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace Cockpit.Infrastructure.Sessions;

internal static class SessionScratchCleanup
{
    public static Process? CaptureProcess(int? processId)
    {
        try
        {
            if (processId is not > 0)
            {
                return null;
            }
            var process = Process.GetProcessById(processId.Value);
            _ = process.SafeHandle;
            return process;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    // AC-2235: Git Bash fixes /tmp (usertemp = TMP of the first MSYS process) for every bash of the user until
    // the last MSYS process exits. If that first process was this session's, deleting anything in it breaks /tmp
    // and the temp files of all other sessions; leave it alone. Probing only costs one bash start per closing session.
    private static bool _IsMsysTmp(string path)
    {
        var bash = Path.Combine(Environment.GetEnvironmentVariable("ProgramFiles") ?? "", "Git", "bin", "bash.exe");
        if (!OperatingSystem.IsWindows() || !File.Exists(bash))
        {
            return false;
        }
        try
        {
            using var probe = Process.Start(new ProcessStartInfo(bash, ["-c", "cygpath -w /tmp"])
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            var tmp = probe?.StandardOutput.ReadToEnd().Trim();
            return probe is not null && probe.WaitForExit(5000) && tmp is { Length: > 0 } && SessionScratch.IsInside(tmp, path);
        }
        catch (Exception exception) when (exception is IOException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    // AC-2401: a restarted pane reuses its scratch path, so it waits for the old cleanup before claiming it.
    private static readonly ConcurrentDictionary<string, Task> Cleanups = new(StringComparer.OrdinalIgnoreCase);

    public static Task PendingFor(string paneId) => Cleanups.GetValueOrDefault(SessionScratch.PathFor(paneId)) ?? Task.CompletedTask;

    public static Task DeleteAsync(string path, string paneId, IWorktreeManager? worktrees, ILogger? logger, Process? process = null)
    {
        var cleanup = _DeleteAsync(path, paneId, worktrees, logger, process);
        return _ForgetWhenDoneAsync(path, Cleanups.AddOrUpdate(path, cleanup, (_, earlier) => Task.WhenAll(earlier, cleanup)));
    }

    private static async Task _ForgetWhenDoneAsync(string path, Task pending)
    {
        await pending.ConfigureAwait(false);
        // The pair, not the key: a newer cleanup for this path stays registered.
        Cleanups.TryRemove(KeyValuePair.Create(path, pending));
    }

    private static async Task _DeleteAsync(string path, string paneId, IWorktreeManager? worktrees, ILogger? logger, Process? process)
    {
        // AC-2401: waiting, probing bash and the recursive delete never run on the calling (UI) thread.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            if (process is not null && !process.WaitForExit(5000))
            {
                logger?.LogWarning("Session process is still running; keeping scratch directory '{Path}'.", path);
                return;
            }
            var registered = worktrees is null ? [] : await worktrees.ListAsync().ConfigureAwait(false);
            SessionScratch.Delete(path, paneId, registered.Select(record => record.Path),
                message => logger?.LogInformation("Scratch cleanup on dispose: {Message}", message),
                isSharedTmp: _IsMsysTmp(path));
        }
        catch (Exception exception)
        {
            logger?.LogWarning(exception, "Could not remove session scratch directory '{Path}'.", path);
        }
        finally
        {
            process?.Dispose();
        }
    }
}
