using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.Sessions;

namespace Cockpit.Plugin.ClaudeProvider;

// Claude as a provider plugin (Fase 4): the plan overturns the 2026-07-13 "Claude wordt geen provider-plugin"
// decision now the contract has grown enough to carry it. Registers both of Claude's routes under the id
// `claude` (matching the host's existing Claude id, so the resolver prefers this plugin while the in-tree route
// stays as a fallback during the transition): the *TTY* route (the interactive TUI in a pane) and the
// *SDK/session-driver* route (headless stream-json), whose permissions ride the control protocol rather than an
// HTTP MCP server (`ClaudeSdkSessionDriver`) — weg A, the plugin owns its own machinery.
public sealed class ClaudeProviderPlugin : ICockpitPlugin
{
    private readonly List<IDisposable> _handlers = [];

    public PluginMetadata Metadata { get; } = new(
        Id: "claude-provider",
        DisplayName: "Claude Code",
        Author: "Cockpit",
        Description: "Claude as a provider plugin. Runs the real interactive Claude TUI in a pane (TTY), with the "
            + "cockpit's workspace-trust, shared MCP servers, usage limits and the operator's own statusline preserved. "
            + "Requires the claude CLI installed and logged in on the machine running Cockpit.");

    public void ConfigureServices(IServiceCollection services)
    {
        // No local state or background services: the TTY provider is minted per session from the container.
    }

    public void Initialize(ICockpitHost host)
    {
        var intelligence = new ClaudeModelIntelligence();
        // Sweep what sessions that were killed rather than closed left behind (the plugin-side equivalent of the
        // host's former startup housekeeping, now that these files live here): the statusline snapshots, and the
        // mcp-configs and system-prompt files whose own teardown-time delete a hard exit can cut off (AC-956).
        ClaudeStatusLine.SweepStale();
        ClaudePrivateTempFile.SweepStale();

        // The cockpit can install and manage the claude binary itself (AC-20). Registering the descriptor lets the
        // host resolve a managed copy; the providers below prefer it over PATH via host.ResolveManagedCliPath.
        host.AddManagedCli(ClaudeManagedCli.Descriptor);

        host.AddTtyProvider(new TtyProviderRegistration(
            ProviderId: ClaudeProviderIds.Claude,
            DisplayName: "Claude",
            CreateProvider: _ => new ClaudeTtyProvider(host.ResolveManagedCliPath),
            Options:
            [
                new PluginTtyLaunchOption(ClaudeTtyProvider.PermissionModeKey, "Permission mode", ClaudeOptionChoices.PermissionModes, "default")
                    { ChoiceLabels = ClaudeOptionChoices.PermissionModeLabels },
                new PluginTtyLaunchOption(ClaudeTtyProvider.ModelKey, "Model", ClaudeOptionChoices.ModelSuggestions)
                    { ChoiceLabels = ClaudeOptionChoices.ModelLabels },
                new PluginTtyLaunchOption(ClaudeTtyProvider.EffortKey, "Effort", ClaudeOptionChoices.EffortLevels)
                    { ChoiceLabels = ClaudeOptionChoices.EffortLabels },
                new PluginTtyLaunchOption(ClaudePromptCacheLifetime.OptionKey, ClaudePromptCacheLifetime.Label,
                    ClaudePromptCacheLifetime.Choices, ClaudePromptCacheLifetime.ProviderDefault)
                    { ChoiceLabels = ClaudePromptCacheLifetime.ChoiceLabels },
            ])
        {
            // The provider-specific behaviours the host used to hold in-tree, now owned here (weg A) and reached
            // through the generic registration seams: the status tail reads this plugin's own JSONL transcript,
            // the login gate asks its own CLI's `auth status`, and self-detection finds its own config dirs — so
            // the core carries no Claude-format knowledge and Codex can fill the same seams for its own routes.
            CreateTranscriptReader = _ => new ClaudeTranscriptReader(),
            IsLoggedIn = configJson => ClaudeProfileDiscovery.IsLoggedIn(configJson, host.ResolveManagedCliPath),
            CheckLoginAsync = (configJson, cancellationToken) => ClaudeLoginStatus.CheckAsync(configJson, host.ResolveManagedCliPath, cancellationToken),
            CredentialKind = ClaudeProfileDiscovery.CredentialKind,
            StartLogin = (configJson, ct) => ClaudeLoginFlow.Start(configJson, host.ResolveManagedCliPath, ct),
            DetectProfiles = ClaudeProfileDiscovery.Detect,
            UsageSignals = ClaudeUsageSignals.Declarations,
            // Hosts that know ReadProfileUsage use it; for the others ReadUsage observes with a null profile, which
            // is unknown rather than a wrong subscription.
            ReadUsage = json =>
            {
                var readings = ClaudeUsageSignals.Read(json);
                intelligence.ObserveStatusLine(readings, DateTimeOffset.UtcNow, host.RecordModelObservation);
                return readings;
            },
            ReadProfileUsage = (configJson, json) =>
            {
                var readings = ClaudeUsageSignals.Read(json);
                intelligence.ObserveStatusLine(readings, DateTimeOffset.UtcNow, host.RecordModelObservation, ClaudeConfigPaths.ProfileKey(configJson));
                return readings;
            },
        });

        // The SDK/session-driver route (weg A): the headless stream-json driver, whose tool-approval prompts ride the
        // control protocol in-band (no HTTP MCP permission server) — hence SupportsPermissions: true. Same provider id
        // as the TTY route above: a profile names "claude" and gets whichever route its session opens.
        host.AddSessionProvider(new SessionProviderRegistration(
            ProviderId: ClaudeProviderIds.Claude,
            DisplayName: "Claude",
            CreateDriverFactory: _ => new ClaudeSdkSessionDriverFactory(host.ResolveManagedCliPath, intelligence, host.RecordModelObservation),
            // These registration capabilities are the ones the host actually honours: SessionDriverFactory builds the
            // PluginSessionDriverAdapter from registration.Capabilities, not from the driver instance's own Capabilities.
            // So SupportsVision must be declared here — the SDK driver already builds base64 image content blocks, but
            // without this the host gates a pasted image off ("provider does not support image input") anyway. Likewise
            // ConfinesFileAccessToWorkingDirectory (AC-174): Claude spawns in the session's working directory and edits
            // with cwd-bound tools, so an isolated Autopilot run stays in its worktree — without this on the registration
            // the host refuses a Claude step for "does not confine its file tools to the worktree".
            // ConfinesViaPermissionsOnly (AC-190): that confinement leans on Claude's permission system, which
            // bypassPermissions (--dangerously-skip-permissions) disables — so the host's driver adapter downgrades the
            // mapped confinement to false for a bypass session, and the fail-closed isolation gate refuses an isolated
            // Claude step that a bypass mode would leave free to write outside its worktree. Codex, confined by a real OS
            // sandbox, leaves this false and stays confined in every mode.
            // DeclaredOptions (AC-649): the three option keys this driver reads, stated rather than left for a caller
            // to know — `effort` was a Claude-private key no consumer could discover at all.
            // SupportsMidTurnInput (AC-739): same trap — the driver instance's own Capabilities already vouches for
            // this, but SessionViewModel.SendAsync never sees it unless it is declared here too; left off, a mid-turn
            // send stays queued instead of writing straight through.
            // SupportsLiveModelSwitch/SupportsPermissionModeSwitch/SupportsContextCompaction: same trap, caught
            // auditing AC-739 — all three were true on the driver instance and absent here, so the header's live
            // model/permission-mode controls and the AC-664 compact button were silently dead in the running app.
            Capabilities: new PluginSessionCapabilities(SupportsTools: true, SupportsPermissions: true, SupportsVision: true) { SupportsEnvVars = true, ConfinesFileAccessToWorkingDirectory = true, ConfinesViaPermissionsOnly = true, SupportsMidTurnInput = true, SupportsLiveModelSwitch = true, SupportsPermissionModeSwitch = true, SupportsContextCompaction = true, DeclaredOptions = ClaudeOptionChoices.DeclaredSessionOptions })
        {
            TermsNotice = new TermsNotice("Claude (Anthropic): use is governed by your agreement with Anthropic.", new Uri("https://www.anthropic.com/legal/consumer-terms"), "Subscription login: personal and individual; do not share it. In the EEA, consumer plans are non-commercial. For business or shared use, choose Team/Enterprise or an API-key profile.", "API-key use is billed to the key owner and governed by Anthropic Commercial Terms.", new Uri("https://www.anthropic.com/legal/commercial-terms")),
            Options =
            [
                new PluginSessionLaunchOption(ClaudeSdkSessionDriver.PermissionModeOptionKey, "Permission mode", ClaudeOptionChoices.PermissionModes, "default")
                    { ChoiceLabels = ClaudeOptionChoices.PermissionModeLabels },
                new PluginSessionLaunchOption(ClaudeSdkSessionDriver.ModelOptionKey, "Model", ClaudeOptionChoices.ModelSuggestions)
                    { ChoiceLabels = ClaudeOptionChoices.ModelLabels, CostEstimatesCheapestFirst = ClaudeOptionChoices.ModelCostEstimatesCheapestFirst },
                new PluginSessionLaunchOption(ClaudeSdkSessionDriver.EffortOptionKey, "Effort", ClaudeOptionChoices.EffortLevels, "medium")
                    { ChoiceLabels = ClaudeOptionChoices.EffortLabels },
                new PluginSessionLaunchOption(ClaudePromptCacheLifetime.OptionKey, ClaudePromptCacheLifetime.Label,
                    ClaudePromptCacheLifetime.Choices, ClaudePromptCacheLifetime.ProviderDefault)
                    { ChoiceLabels = ClaudePromptCacheLifetime.ChoiceLabels },
            ],

            // The same three things a Claude session runs out of, whichever route it opened through — an SDK
            // session already reports the figures at each turn boundary, so this only says what they are.
            UsageSignals = ClaudeUsageSignals.Declarations,
            ReadModelIntelligenceAsync = (configJson, _) => Task.FromResult(intelligence.Read(ClaudeConfigPaths.ProfileKey(configJson))),

            // Declared on both routes (AC-629). Claude is answered by the TTY one, but leaving this silent would
            // make the plugin the example that an SDK-only provider need not declare a gate.
            IsLoggedIn = configJson => ClaudeProfileDiscovery.IsLoggedIn(configJson, host.ResolveManagedCliPath),
            CheckLoginAsync = (configJson, cancellationToken) => ClaudeLoginStatus.CheckAsync(configJson, host.ResolveManagedCliPath, cancellationToken),
            CredentialKind = ClaudeProfileDiscovery.CredentialKind,
            StartLogin = (configJson, ct) => ClaudeLoginFlow.Start(configJson, host.ResolveManagedCliPath, ct),
        });

        // The config view may run on another machine than this profile, so it asks here instead of checking disks itself.
        _handlers.Add(host.Channel.Handle(ClaudeProviderChannel.ConfigChoices, (_, _) => Task.FromResult(ClaudeConfigCheck.Serialize(
            ClaudeConfigCheck.Choices(ClaudeProfileDiscovery.Detect(), host.ResolveManagedCliPath, File.Exists)))));
        _handlers.Add(host.Channel.Handle(ClaudeProviderChannel.CheckConfig, (payload, _) =>
        {
            var request = payload.Deserialize<ClaudeCheckConfigRequest>(ClaudeProviderChannel.Json)
                ?? throw new ArgumentException("The request carries no config.", nameof(payload));
            return Task.FromResult(ClaudeConfigCheck.Serialize(
                ClaudeConfigCheck.Check(request, host.ResolveManagedCliPath, Directory.Exists, File.Exists)));
        }));

        // First reading now, so the first dialog has a real answer instead of a cold guess. Nothing waits for it.
        foreach (var profile in ClaudeProfileDiscovery.Detect())
        {
            ClaudeLoginStatus.Warm(profile.ConfigJson, host.ResolveManagedCliPath);
        }
    }

    public void Dispose()
    {
        foreach (var handler in _handlers)
        {
            handler.Dispose();
        }

        _handlers.Clear();
    }
}
