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

    internal static async Task<string> RunAsync(ProcessStartInfo info, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Strata process did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(Failure(process.ExitCode, await error, await output));
            }

            return await output;
        }
        catch (OperationCanceledException)
        {
            await StopAsync(process);
            throw;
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
