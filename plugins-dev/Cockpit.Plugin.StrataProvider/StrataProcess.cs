using System.Collections.Concurrent;
using System.Diagnostics;

namespace Cockpit.Plugin.StrataProvider;

internal static class StrataProcess
{
    internal static ProcessStartInfo PowerShell(string path, params string[] arguments) =>
        Create(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "RemoteSigned", "-File", path, .. arguments]);

    internal static ProcessStartInfo Create(string executable, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["STRATA_UPDATE_CHECK"] = "0";
        return info;
    }

    internal static async Task<string> RunAsync(ProcessStartInfo info, CancellationToken cancellationToken, Action<string>? onLine = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var output = new ConcurrentQueue<string>();
        var error = new ConcurrentQueue<string>();
        var readers = 2;
        process.Exited += (_, _) => exited.TrySetResult();
        process.OutputDataReceived += (_, args) => Capture(output, args.Data);
        process.ErrorDataReceived += (_, args) => Capture(error, args.Data);
        if (!process.Start())
        {
            throw new InvalidOperationException("Strata process did not start.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await exited.Task.WaitAsync(cancellationToken);
            // A server started by PowerShell can keep the launcher's pipes open.
            await Task.WhenAny(drained.Task, Task.Delay(TimeSpan.FromSeconds(2)));
            var stdout = string.Join(Environment.NewLine, output);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(Failure(process.ExitCode, string.Join(Environment.NewLine, error), stdout));
            }

            return stdout;
        }
        catch (OperationCanceledException)
        {
            await StopAsync(process);
            throw;
        }

        void Capture(ConcurrentQueue<string> lines, string? line)
        {
            if (line is not null)
            {
                lines.Enqueue(line);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    onLine?.Invoke(line.Trim());
                }
            }
            else if (Interlocked.Decrement(ref readers) == 0)
            {
                drained.TrySetResult();
            }
        }
    }

    internal static async Task StopAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
        }

        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
    }

    internal static string Failure(int code, string stderr, string stdout)
    {
        var lines = (stdout + "\n" + stderr).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var detail = lines.Select(line => line.TrimStart('+', ' ')).LastOrDefault(line =>
            line.Any(char.IsLetterOrDigit) &&
            !line.StartsWith("FullyQualifiedErrorId", StringComparison.Ordinal) &&
            !line.StartsWith("CategoryInfo", StringComparison.Ordinal) &&
            !line.StartsWith("At ", StringComparison.Ordinal) &&
            !line.StartsWith("throw ", StringComparison.Ordinal)) ?? "No process output.";
        return $"Strata exited with code {code}. {detail}";
    }
}
