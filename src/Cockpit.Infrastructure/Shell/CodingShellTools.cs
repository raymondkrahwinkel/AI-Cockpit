using System.ComponentModel;
using ModelContextProtocol.Server;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Shell;
using Cockpit.Infrastructure.Sessions;
using Cockpit.Infrastructure.Mcp;
using Cockpit.Core.Provisioning;

namespace Cockpit.Infrastructure.Shell;

// The `cockpit-coding-shell` MCP tool (AC-1489): opencode's synchronous shell for a model on an HTTP provider, so it
// runs a build or a test and reads the outcome in one call instead of polling start_run. Named `shell`, not `bash`:
// on Windows it is PowerShell, and under the name bash a model writes bash syntax that fails there.
internal sealed class CodingShellTools(ISessionRegistry sessions, IShellCommandRunner runner, Func<string, bool>? executableExists = null, IOrgPolicy? orgPolicy = null, GuardNotifications? guardNotifications = null)
{
    private const int DefaultTimeoutMs = 120_000;
    private const int MaxTimeoutMs = 600_000;

    [McpServerTool(Name = "shell", ReadOnly = false, Destructive = true)]
    [Description("Runs one command line and waits for it to finish. On Windows the shell is PowerShell (pwsh when installed, otherwise powershell.exe), elsewhere bash: write the command in that syntax. Runs in your working directory or a session-allowed `workdir`. Returns the exit code and the end of the output (at most 50 KiB or 2000 lines). A run past `timeout` is stopped with everything it started.")]
    public async Task<string> Shell(
        [Description("The command line to run.")] string command,
        [Description("How long to wait, in milliseconds. Default 120000, at most 600000.")] int? timeout = null,
        [Description("The directory to run in, absolute or relative to your working directory. Only the session working directory, its scratch directory and allowed guardrail roots are accepted. Defaults to the working directory itself.")] string? workdir = null)
    {
        var inputError = ShellToolValidation.FragmentError(command, "command")
            ?? (workdir is null ? null : ShellToolValidation.FragmentError(workdir, "workdir"));
        if (inputError is not null)
        {
            return inputError;
        }

        var session = sessions.Find(McpRequestContext.CurrentPaneId ?? string.Empty);
        if (!CodingTools.TryResolveFor(session, workdir ?? ".", orgPolicy?.Current, out var directory, out var error, out var warning,
            violation => guardNotifications?.Report(McpRequestContext.CurrentPaneId ?? string.Empty, violation), "shell", requireSessionBoundary: true))
        {
            return error;
        }

        var kill = CodingTools.KillDecision(session, McpRequestContext.CurrentPaneId ?? string.Empty, command, directory, orgPolicy?.Current, violation => guardNotifications?.Report(McpRequestContext.CurrentPaneId ?? string.Empty, violation));
        if (kill.Deny)
        {
            return $"Error: {kill.Message}";
        }
        warning = kill.Message is { } killWarning ? CodingTools.WithWarning(warning, killWarning) : warning;

        if (!Directory.Exists(directory))
        {
            return $"Error: no such directory: {workdir}";
        }

        var (shell, arguments) = OperatingSystem.IsWindows()
            ? ((executableExists?.Invoke("pwsh") ?? _ExecutableExists("pwsh")) ? "pwsh" : "powershell.exe", new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", command })
            : ("/bin/bash", new[] { "-lc", command });
        ShellCommandResult result;
        try
        {
            result = await runner.RunAsync(directory, shell, arguments, TimeSpan.FromMilliseconds(Math.Clamp(timeout ?? DefaultTimeoutMs, 1, MaxTimeoutMs))).ConfigureAwait(false);
        }
        catch (Win32Exception ex)
        {
            return $"Error: could not start {shell}: {ex.Message}";
        }

        var output = string.IsNullOrEmpty(result.StandardError) ? result.StandardOutput : $"{result.StandardOutput}\n[stderr]\n{result.StandardError}";
        var status = result.TimedOut ? $"Timed out after {result.Duration.TotalSeconds:0.#}s and was stopped." : $"Exit code {result.ExitCode}.";
        return CodingTools.WithWarning(warning, $"{status}\n{_Tail(output)}");
    }

    private static bool _ExecutableExists(string executable)
    {
        return Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => directory.Trim('"'))
            .Any(directory => File.Exists(Path.Combine(directory, $"{executable}.exe"))) == true;
    }

    // The end of the output, where a build or test run puts its verdict, within opencode's 50 KiB / 2000-line cap.
    private static string _Tail(string text)
    {
        var start = Math.Max(0, text.Length - CodingTools.MaxChars);
        var lines = 0;
        for (var index = text.Length - 1; index > start; index--)
        {
            if (text[index] == '\n' && ++lines == CodingTools.MaxLines)
            {
                start = index + 1;
                break;
            }
        }

        if (start == 0)
        {
            return text;
        }

        if (char.IsLowSurrogate(text[start]))
        {
            start++;
        }

        return $"(output cut: the first {start} of {text.Length} chars are left out)\n{text[start..]}";
    }
}
