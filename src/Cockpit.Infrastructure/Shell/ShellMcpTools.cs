using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Shell;
using Cockpit.Infrastructure.Mcp;
using Cockpit.Infrastructure.Sessions;

namespace Cockpit.Infrastructure.Shell;

// The `cockpit-shell` MCP tool (AC-1066): the shell a session with none of its own otherwise lacks. No command
// allow-list on purpose — `dotnet`/`python3`/`npx` all run arbitrary code, so one would only look like a boundary.
// `run_command` is annotated Destructive instead; the existing AC-79 ceiling machinery decides each call.
internal sealed class ShellMcpTools(IShellCommandRunner runner, ISessionRegistry sessions)
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = false };

    // Same ceiling as TerminalMcpTools.RunInTerminal: long enough for a real build, capped so a call cannot park
    // the session indefinitely.
    private const int DefaultTimeoutSeconds = 30;
    private const int MaxTimeoutSeconds = 600;

    [McpServerTool(Name = "run_command", ReadOnly = false, Destructive = true)]
    [Description("Runs one command as a child process and waits for it to finish — the shell a session on a provider with no built-in one (Bash is a Claude Code CLI feature) otherwise lacks. Returns exitCode, stdout, stderr, and timedOut. The command and its arguments are never re-parsed by a shell — pass each argument separately in `arguments`; to run a pipeline or use shell syntax, name a shell (e.g. \"sh\") as `command` and pass \"-c\" plus the script as arguments yourself. A run past `timeoutSeconds` is killed (including any child processes it started) and still returns whatever it had already printed, with timedOut set.")]
    public async Task<string> RunCommand(
        [Description("An existing directory, absolute or relative to your session working directory. It must be inside that directory.")] string directory,
        [Description("The executable to run, e.g. \"git\" or \"dotnet\" — never a shell string.")] string command,
        [Description("The command's arguments, one per array entry — never re-parsed by a shell.")] IReadOnlyList<string>? arguments = null,
        [Description("How long to wait, in seconds. Default 30, capped at 600.")] int timeoutSeconds = DefaultTimeoutSeconds,
        [Description("Optional fallback session id (COCKPIT_PANE_ID), only needed when the caller is unidentified.")] string? session = null)
    {
        var inputError = (session is null ? null : ShellToolValidation.FragmentError(session, "session"))
            ?? ShellToolValidation.FragmentError(directory, "directory")
            ?? ShellToolValidation.FragmentError(command, "command")
            ?? (arguments ?? []).Select((argument, index) => ShellToolValidation.FragmentError(argument, $"arguments[{index}]")).FirstOrDefault(error => error is not null);
        if (inputError is not null)
        {
            return _Serialize(new { ok = false, error = inputError });
        }

        var caller = McpRequestContext.CurrentPaneId ?? session;
        if (string.IsNullOrWhiteSpace(caller))
        {
            return _Serialize(new { ok = false, error = "Could not identify your session. Pass COCKPIT_PANE_ID as session." });
        }

        if (!CodingTools.TryResolve(sessions.Find(caller)?.WorkingDirectory, directory, out var resolved, out var error))
        {
            return _Serialize(new { ok = false, error });
        }

        if (!Directory.Exists(resolved))
        {
            return _Serialize(new { ok = false, error = $"No such directory: {directory}" });
        }

        var timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, MaxTimeoutSeconds));
        ShellCommandResult result;
        try
        {
            result = await runner.RunAsync(resolved, command, arguments ?? [], timeout).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or ArgumentException)
        {
            return _Serialize(new { ok = false, error = $"Could not run '{command}': {exception.Message}" });
        }
        return _Serialize(new
        {
            ok = true,
            session = caller,
            exitCode = result.ExitCode,
            timedOut = result.TimedOut,
            durationSeconds = Math.Round(result.Duration.TotalSeconds, 1),
            stdout = result.StandardOutput,
            stderr = result.StandardError,
        });
    }

    private static string _Serialize(object value) => JsonSerializer.Serialize(value, SerializerOptions);
}

internal static class ShellToolValidation
{
    private static readonly string[] ToolCallFragments = ["<parameter=", "<function=", "</tool_call>"];

    public static string? FragmentError(string value, string name) =>
        ToolCallFragments.Any(fragment => value.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            ? $"Malformed tool-call fragment in {name}. Resend the call with only that argument's value."
            : null;
}
