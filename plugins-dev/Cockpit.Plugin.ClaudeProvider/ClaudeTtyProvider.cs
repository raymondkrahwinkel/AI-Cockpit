using Cockpit.Plugins.Abstractions.Sessions;
using Cockpit.Plugins.Shared;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cockpit.Plugin.ClaudeProvider;

// The `claude` CLI as a TTY provider (Phase 4, route A) — port of the host's `ClaudeTtySessionProvider`.
// Never adds `-p`/stream-json: this is the genuine interactive TUI, which owns its own live switching
// (`/model`, Shift+Tab) since TTY mode has no control channel.
internal sealed class ClaudeTtyProvider(Func<string, string?>? managedResolver = null) : IPluginTtyProvider, IPluginMcpToolAuthorization
{
    private Func<string, bool>? _mayCall;
    public bool MayCallWithoutPrompt(string canonicalName, string argumentsJson) => _mayCall?.Invoke(canonicalName) == true;
    public const string PermissionModeKey = "permission-mode";
    public const string ModelKey = "model";
    public const string EffortKey = "effort";

    public PluginTtyLaunchSpec BuildLaunch(PluginTtyLaunchContext context)
    {
        var config = ClaudeProviderConfig.Parse(context.ConfigJson);
        _mayCall = name => ClaudeMcpPermissionRules.MayCallWithoutPrompt(config.ConfigDir, context.WorkingDirectory, context.Options.GetValueOrDefault(PermissionModeKey), name);
        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var workingDirectory = context.WorkingDirectory;
        var configJsonDirectory = ClaudeConfigPaths.ResolveConfigJsonDirectory(config.ConfigDir, userHome);

        // Trust must land before the process starts, or the TUI blocks on its interactive trust dialog on first
        // render — in the .claude.json the CLI reads for this spawn (the profile dir for a non-default profile).
        ClaudeWorkspaceTrust.MarkWorkingDirectoryTrusted(configJsonDirectory, workingDirectory);

        var environmentOverlay = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        ClaudePromptCacheLifetime.Apply(context.Options, environmentOverlay);
        var (statusFile, statusLineSettings) = ClaudeStatusLine.Install(configJsonDirectory, environmentOverlay);
        var settings = JsonNode.Parse(statusLineSettings ?? "{}") as JsonObject ?? new JsonObject();
        var hooks = statusFile is null ? new JsonObject() : JsonSerializer.SerializeToNode(TtyChildHooks.Settings(statusFile, "claude", environmentOverlay))!.AsObject();
        // AC-2248: called directly, without the PowerShell wrapper, because it runs on every tool call; double quotes suit Git Bash and cmd.
        var guard = $"\"{TtyChildHooks.Relay.Replace('\\', '/')}\" --guard";
        hooks["PreToolUse"] = JsonSerializer.SerializeToNode(new[] { new { hooks = new[] { new { type = "command", command = guard, timeout = 5 } } } });
        settings["hooks"] = hooks;
        ClaudeSandbox.Apply(settings, context.BaseEnvironment);
        // Same precedence as the child's environment: the overlay set below, else the base environment, else ~/.claude.
        var childStateDirectory = ClaudeConfigPaths.ResolveStateDirectory(
            ClaudeConfigPaths.ResolveSpawnOverride(config.ConfigDir, userHome), context.BaseEnvironment.GetValueOrDefault(ClaudeConfigPaths.EnvironmentVariable), userHome);
        ClaudePluginSelection.Apply(settings, context.Options.GetValueOrDefault(WellKnownPluginSessionOptions.ProviderPlugins), childStateDirectory);
        statusLineSettings = settings.ToJsonString();

        // AC-408/AC-1091: the session id is the transcript from the CLI's own statusline snapshot,
        // unambiguous per launch; falling back to the new *.jsonl since launch until that snapshot
        // exists, so the fallback never reports another session's file.
        if (context.ReportConversationId is { } reportConversationId)
        {
            var stateDirectory = ClaudeConfigPaths.ResolveStateDirectory(
                config.ConfigDir, Environment.GetEnvironmentVariable(ClaudeConfigPaths.EnvironmentVariable), userHome);
            var knownAtLaunch = new ClaudeTranscriptReader().SnapshotTranscripts(context.ConfigJson);
            _ = WatchConversationIdAsync(stateDirectory, knownAtLaunch, reportConversationId, statusFile);
        }

        if (ClaudeConfigPaths.ResolveSpawnOverride(config.ConfigDir, userHome) is { } configDirOverride)
        {
            environmentOverlay[ClaudeConfigPaths.EnvironmentVariable] = configDirOverride;
        }

        var mcpConfigPath = ClaudeMcpConfig.Write(context.McpServers);

        // The standing instructions the cockpit resolved for this session (a profile's identity, a project's
        // behaviour) alongside the orchestrator nudge: both are things the model should start knowing, and the
        // CLI takes one appended system prompt, so they travel as one value — into one file.
        var systemPromptPath = ClaudePrivateTempFile.WriteSystemPrompt(
            _AppendedInstructions(context.Options.GetValueOrDefault(WellKnownPluginSessionOptions.AppendSystemPrompt), context.DelegationSystemPrompt));

        var arguments = BuildArguments(
            context.Options.GetValueOrDefault(PermissionModeKey),
            context.Options.GetValueOrDefault(ModelKey),
            context.Options.GetValueOrDefault(EffortKey),
            mcpConfigPath,
            systemPromptPath,
            context.Resume,
            statusLineSettings);

        ClaudeMcpPermissionRules.Apply(context, config.ConfigDir, userHome, arguments);

        var sessionScopedFiles = new List<string>(3);
        if (mcpConfigPath is not null)
        {
            sessionScopedFiles.Add(mcpConfigPath);
        }

        if (statusFile is not null)
        {
            sessionScopedFiles.Add(statusFile);
            TtyChildHooks.RegisterFiles(statusFile, sessionScopedFiles);
        }

        // The prompt holds whatever standing instruction the operator wrote; it goes when the session does, the
        // same way the mcp-config does.
        if (systemPromptPath is not null)
        {
            sessionScopedFiles.Add(systemPromptPath);
        }

        return new PluginTtyLaunchSpec(
            // Resolve against PATH: a bare "claude" is not spawnable directly on Windows (no PATHEXT lookup),
            // so the locator finds the .cmd/.exe/.bat npm shim; a pinned absolute path passes through unchanged.
            // A cockpit-managed install (AC-20), if present, is preferred over PATH.
            ClaudeExecutableLocator.Resolve(config.ExecutablePath is { Length: > 0 } executable ? executable : "claude", managedResolver),
            arguments,
            environmentOverlay,
            workingDirectory,
            sessionScopedFiles)
        {
            StatusFile = statusFile,
            Model = context.Options.GetValueOrDefault(ModelKey),
        };
    }

    // How often `WatchConversationIdAsync` re-scans the config dir — the same interval
    // `ClaudeTranscriptReader` already polls at.
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    // How long `WatchConversationIdAsync` keeps scanning before giving up — long enough to outlast ordinary
    // CLI startup latency, short enough to close the cross-session window described below promptly.
    private static readonly TimeSpan WatchTimeout = TimeSpan.FromSeconds(10);

    // Correlates via the CLI's own statusline snapshot first — unique per launch, so concurrent starts under
    // the same profile never collide — then falls back to the "new file since launch" scan: the per-session
    // folder name is undocumented, so more than one new file with no snapshot to disambiguate stays silent.
    internal static async Task WatchConversationIdAsync(
        string stateDirectory,
        IReadOnlySet<string> knownAtLaunch,
        Action<PluginConversationId> reportConversationId,
        string? statusFile = null,
        TimeSpan? pollInterval = null,
        TimeSpan? timeout = null)
    {
        var interval = pollInterval ?? PollInterval;
        var deadline = DateTime.UtcNow + (timeout ?? WatchTimeout);
        try
        {
            while (DateTime.UtcNow < deadline)
            {
                if (ClaudeTranscriptReader.TranscriptPathFrom(statusFile) is { } stated)
                {
                    reportConversationId(PluginConversationId.Known(Path.GetFileNameWithoutExtension(stated)));
                    return;
                }

                var newTranscripts = ClaudeTranscriptReader.EnumerateTranscripts(stateDirectory).Where(path => !knownAtLaunch.Contains(path)).ToList();
                if (newTranscripts.Count == 1)
                {
                    reportConversationId(PluginConversationId.Known(Path.GetFileNameWithoutExtension(newTranscripts[0])));
                    return;
                }

                if (newTranscripts.Count > 1)
                {
                    return;
                }

                await Task.Delay(interval, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Best-effort — a transient enumeration failure (the config dir vanishing) simply ends the watch
            // instead of reporting a conversation id that was never confirmed.
        }
    }

    // The session's standing instructions and the orchestrator nudge as one value, blank-separated — the
    // instructions first, since they say who the session is and what it works on, and the nudge is a note about
    // tools. Null when neither applies, which leaves the flag off entirely.
    internal static string? _AppendedInstructions(string? instructions, string? delegationSystemPrompt)
    {
        var parts = new[] { instructions, delegationSystemPrompt }
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Select(part => part!.Trim())
            .ToList();

        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    // The launch-only start-default flags for the TTY spawn (`internal` for unit tests). Deliberately no
    // `-p`/stream-json/permission-prompt-tool: the interactive TUI prompts for permission itself.
    internal static List<string> BuildArguments(
        string? permissionMode,
        string? model,
        string? effort,
        string? mcpConfigPath,
        string? appendSystemPromptPath,
        PluginTtyResume? resume,
        string? settingsJson)
    {
        var arguments = new List<string>();

        // Settings for this process only — the statusline relay. Passed as JSON, not a file, so it never lands on
        // disk to be forgotten, and merged by the CLI over the operator's own settings, which stay untouched.
        if (!string.IsNullOrWhiteSpace(settingsJson))
        {
            arguments.Add("--settings");
            arguments.Add(settingsJson);
        }

        // Pick up an earlier conversation. --resume without an id would open the CLI's own picker, which the
        // cockpit does not want — the choice was already made in the New-session dialog.
        if (resume is { SessionId: null })
        {
            arguments.Add("--continue");
        }
        else if (resume is { SessionId: { Length: > 0 } sessionId })
        {
            arguments.Add("--resume");
            arguments.Add(sessionId.Trim());
        }

        // Bypass is a launch-only synonym for --dangerously-skip-permissions; the CLI does not accept both flags,
        // so they are mutually exclusive here.
        if (string.Equals(permissionMode, "bypassPermissions", StringComparison.Ordinal))
        {
            arguments.Add("--dangerously-skip-permissions");
        }
        else if (!string.IsNullOrWhiteSpace(permissionMode))
        {
            arguments.Add("--permission-mode");
            arguments.Add(permissionMode);
        }

        if (!string.IsNullOrWhiteSpace(model))
        {
            arguments.Add("--model");
            arguments.Add(model);
        }

        if (!string.IsNullOrWhiteSpace(effort))
        {
            arguments.Add("--effort");
            arguments.Add(effort);
        }

        // Fan the shared MCP registry into the interactive TUI — deliberately without --strict-mcp-config, so the
        // cockpit servers add on top of the CLI's own user/project config rather than replacing it.
        if (!string.IsNullOrWhiteSpace(mcpConfigPath))
        {
            arguments.Add("--mcp-config");
            arguments.Add(mcpConfigPath);
        }

        // What the session starts knowing: the standing instructions (AC-142/AC-158) and the orchestrator nudge
        // (#67). By path rather than by value — a standing instruction is operator-written and grows, and a
        // command line does not.
        if (!string.IsNullOrWhiteSpace(appendSystemPromptPath))
        {
            arguments.Add("--append-system-prompt-file");
            arguments.Add(appendSystemPromptPath);
        }

        return arguments;
    }
}
