namespace Cockpit.Plugins.Abstractions.Sessions;

/// <summary>
/// Drives a single, persistent, multi-turn conversation with a plugin-registered provider and exposes it as a
/// typed event stream (#45) — the narrow, plugin-facing analogue of
/// <c>Cockpit.Core.Abstractions.Sessions.ISessionDriver</c>.
/// </summary>
/// <remarks>
/// Deliberately trimmed to what a third-party HTTP provider can support: no Claude-CLI-only live controls
/// (permission-mode/model/thinking-budget switch, always-allow rule persistence). The host's driver adapter
/// wraps an implementation of this interface to satisfy the real <c>ISessionDriver</c> contract, no-opping
/// the members this interface has no equivalent for.
/// </remarks>
public interface IPluginSessionDriver : IAsyncDisposable
{
    /// <summary>Whether the running driver can enforce a read-only tool boundary for one turn.</summary>
    bool SupportsReadOnlyTurns => false;

    /// <summary>Applies the host's tool filter; null clears it and unsupported drivers reject a non-null filter.</summary>
    Task SetReadOnlyTurnAsync(Func<string, bool>? toolFilter, CancellationToken cancellationToken = default)
    {
        if (toolFilter is not null)
        {
            throw new NotSupportedException("This provider cannot enforce read-only turns.");
        }

        return Task.CompletedTask;
    }

    Task<PluginChildTranscriptPage> ReadChildTranscriptAsync(string agentId, string? runId, string? cursor, CancellationToken cancellationToken = default) =>
        Task.FromResult(PluginChildTranscriptPage.Unavailable("provider does not support child history"));

    /// <summary>
    /// What this driver supports, so the UI renders/hides controls per provider.
    /// </summary>
    PluginSessionCapabilities Capabilities { get; }

    /// <summary>
    /// The provider's own session id, once known; <see langword="null"/> before that.
    /// </summary>
    string? SessionId { get; }

    /// <summary>
    /// The provider's conversation id as a three-state fact rather than a bare nullable string (AC-408): <see
    /// cref="PluginConversationIdState.Unknown"/> before <see cref="SessionId"/> is set, <see
    /// cref="PluginConversationIdState.Known"/> once it is, and <see cref="PluginConversationIdState.Unsupported"/>
    /// for a driver that accepts a resume target but cannot actually resume it (its own in-memory history, not a
    /// server-side conversation).
    /// </summary>
    /// <remarks>
    /// A default property derived straight from <see cref="SessionId"/>, so every already-compiled plugin driver
    /// reports correctly without change; a driver in the <c>Unsupported</c> case overrides this to say so.
    /// </remarks>
    PluginConversationId Conversation =>
        SessionId is { Length: > 0 } id ? PluginConversationId.Known(id) : PluginConversationId.Unknown;

    /// <summary>
    /// The OS process this session runs in, when the provider spawns one (#78, D10) — what the host's resource
    /// meter measures, together with everything that process spawned. The default is <see langword="null"/>: a
    /// provider that is an HTTP call rather than a local process has nothing to weigh, and a value the host would
    /// have to treat as a real pid. A default property, so no already-compiled plugin breaks.
    /// </summary>
    int? ProcessId => null;

    /// <summary>
    /// Starts the underlying provider session. <paramref name="model"/>, when non-null/whitespace, selects
    /// the model to use for this session. Must be called once before <see cref="SendUserMessageAsync"/> or
    /// <see cref="Events"/> produce anything.
    /// </summary>
    Task StartAsync(string? model = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts the session with the working directory, resume target, per-session launch options and MCP servers
    /// the cockpit knows (#45 D5, #44) — the surface the host's driver adapter actually calls. The default drops
    /// all of these and calls <see cref="StartAsync(string?, CancellationToken)"/>, so a driver with no working
    /// directory, history, launch options or MCP tool source of its own (an HTTP provider) need not override this.
    /// </summary>
    /// <param name="workingDirectory">
    /// When non-null/whitespace, the directory the session runs in, so a provider that needs one (a spawned CLI)
    /// takes it from here rather than asking the operator.
    /// </param>
    /// <param name="resumeSessionId">
    /// When non-null/whitespace, resumes that existing conversation instead of starting fresh.
    /// </param>
    /// <param name="options">
    /// The operator's answers to this provider's declared <see cref="SessionProviderRegistration.Options"/>
    /// (sandbox, model, …), keyed by each option's <see cref="PluginSessionLaunchOption.Key"/>.
    /// </param>
    /// <param name="mcpServers">
    /// The endpoints the host resolved from its shared registry for this session (#26); a provider that hosts
    /// tools of its own (an agent CLI) exposes them, one with no tool source ignores them.
    /// </param>
    Task StartAsync(string? model, string? workingDirectory, string? resumeSessionId, IReadOnlyDictionary<string, string>? options, IReadOnlyList<PluginMcpServer>? mcpServers, CancellationToken cancellationToken) =>
        StartAsync(model, cancellationToken);

    /// <summary>
    /// Starts the session with, additionally, the profile's own environment variables to inject into the spawned
    /// process (AC-22). The default drops them and calls the overload above; a driver that does spawn a process
    /// overrides this and reports <see cref="PluginSessionCapabilities.SupportsEnvVars"/> so the host offers the
    /// profile editor in the first place.
    /// </summary>
    /// <param name="environment">
    /// Already scrubbed host-side (a host-controlled key never crosses this boundary); the driver applies them
    /// as-is, before its own variables, so its own config-dir/credential rules keep the last word.
    /// </param>
    Task StartAsync(string? model, string? workingDirectory, string? resumeSessionId, IReadOnlyDictionary<string, string>? options, IReadOnlyList<PluginMcpServer>? mcpServers, IReadOnlyDictionary<string, string>? environment, CancellationToken cancellationToken) =>
        StartAsync(model, workingDirectory, resumeSessionId, options, mcpServers, cancellationToken);

    /// <summary>
    /// Starts the session with, additionally, the tools the host mounted and gates for it (AC-964) — the surface a
    /// driver that runs the model's tool loop itself overrides, so a chat provider gains tool calling without ever
    /// owning an MCP client or a permission decision.
    /// </summary>
    /// <remarks>
    /// <paramref name="toolset"/> is non-null only when this provider's registration declares a
    /// <see cref="PluginSessionCapabilities.HostToolLoop"/> other than <see cref="PluginHostToolLoop.None"/>, and it
    /// replaces <paramref name="mcpServers"/> rather than adding to it: the host already connected those endpoints
    /// on this session's behalf. Every call goes back through the host, which decides it against the operator's
    /// approval and this session's permission ceiling and writes the transcript's tool rows — so a driver that
    /// forgets any of that cannot widen what the session may do. The default drops it and calls the overload above,
    /// so an already-compiled plugin loads and behaves exactly as before.
    /// </remarks>
    Task StartAsync(string? model, string? workingDirectory, string? resumeSessionId, IReadOnlyDictionary<string, string>? options, IReadOnlyList<PluginMcpServer>? mcpServers, IReadOnlyDictionary<string, string>? environment, IPluginToolset? toolset, CancellationToken cancellationToken) =>
        StartAsync(model, workingDirectory, resumeSessionId, options, mcpServers, environment, cancellationToken);

    /// <summary>
    /// Sends a user message; the session stays open for further turns afterwards.
    /// </summary>
    Task SendUserMessageAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a user message with pasted/attached images (#64) — the surface the host's driver adapter calls when the
    /// operator attaches an image and the provider declared <see cref="PluginSessionCapabilities.SupportsVision"/>.
    /// The default drops the images and calls the text-only overload above.
    /// </summary>
    /// <remarks>
    /// A driver that supports vision overrides this to carry the images to its provider, and reports
    /// <c>SupportsVision: true</c> so the host offers the attach affordance in the first place.
    /// </remarks>
    Task SendUserMessageAsync(string text, IReadOnlyList<PluginImageAttachment>? images, CancellationToken cancellationToken) =>
        SendUserMessageAsync(text, cancellationToken);

    /// <summary>
    /// Interrupts the current in-flight turn, if any.
    /// </summary>
    Task InterruptAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Asks the provider to compact this conversation in place (AC-664) — summarise what has been said so far and
    /// carry on as the same conversation — in its own vocabulary, so the host never has to know one. Implementing it
    /// means reporting <see cref="PluginSessionCapabilities.SupportsContextCompaction"/>; the default is a no-op, so
    /// an already-compiled plugin keeps loading.
    /// </summary>
    Task CompactContextAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// <see cref="CompactContextAsync(CancellationToken)"/> with what the summary has to keep (AC-2420);
    /// <see langword="null"/> or blank asks for the plain compaction. The default drops the focus, so a plugin that
    /// predates it keeps compacting.
    /// </summary>
    Task CompactContextAsync(string? focus, CancellationToken cancellationToken) => CompactContextAsync(cancellationToken);

    /// <summary>
    /// Resolves an outstanding <see cref="PluginPermissionRequested"/> decision — the operator's allow/deny
    /// for a pending tool call, correlated on <paramref name="toolUseId"/>.
    /// </summary>
    Task RespondToPermissionAsync(string toolUseId, bool allow, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves the decision carrying the operator's answers as well (AC-715) — what a clarifying-question tool
    /// asks for, where allow/deny alone leaves the agent approved but unanswered. The default drops
    /// <paramref name="answersJson"/> and falls back to the plain allow above.
    /// </summary>
    /// <param name="answersJson">
    /// A JSON object keyed by question text, which the driver translates to its provider's shape.
    /// </param>
    Task RespondToPermissionAsync(string toolUseId, bool allow, string? answersJson, CancellationToken cancellationToken) =>
        RespondToPermissionAsync(toolUseId, allow, cancellationToken);

    /// <summary>
    /// Resolves the decision with the reason for a refusal (AC-971) — what the host's own gate must say when it
    /// denies a tool call for an unattended, delegated session, where a driver's stock "denied by the operator"
    /// would be untrue. The default drops <paramref name="denyReason"/> and falls back to the overload above.
    /// </summary>
    /// <param name="denyReason">
    /// Ignored on an allow.
    /// </param>
    Task RespondToPermissionAsync(string toolUseId, bool allow, string? answersJson, string? denyReason, CancellationToken cancellationToken) =>
        RespondToPermissionAsync(toolUseId, allow, answersJson, cancellationToken);

    /// <summary>
    /// Allows the outstanding decision for <paramref name="toolUseId"/> <em>and</em> stops prompting for the like
    /// of it for the rest of this session (D4) — the operator's "allow always". The default falls back to a
    /// one-time allow when a driver cannot persist the decision.
    /// </summary>
    /// <remarks>
    /// The rule is session-scoped only — the narrow surface has no profile-rule vocabulary, so cross-restart
    /// persistence stays a host/Claude concern. A provider that can say this to its agent (Codex's
    /// <c>acceptForSession</c>) overrides this.
    /// </remarks>
    Task AllowPermissionAlwaysAsync(string toolUseId, CancellationToken cancellationToken = default) =>
        RespondToPermissionAsync(toolUseId, allow: true, cancellationToken);

    /// <summary>
    /// The provider's latest limits snapshot (#45 D7) — how full the context window is and how much of its usage
    /// windows are spent, which the host polls and renders as the session header's limit bars. The default is
    /// <see langword="null"/> for a provider that reports no usage; a header shows nothing rather than a made-up
    /// zero.
    /// </summary>
    /// <remarks>
    /// A driver that receives usage updates from its provider (Codex's <c>thread/tokenUsage/updated</c> and
    /// <c>account/rateLimits/updated</c>) keeps the newest snapshot here.
    /// </remarks>
    PluginSessionStatus? Status => null;

    /// <summary>
    /// The controls this running session can switch mid-conversation (#45 D4) — Codex's model and reasoning
    /// effort, each a per-turn override the driver applies to the next turn it sends. The provider owns the whole
    /// vocabulary, so the host renders them in a generic panel without knowing what any of them mean.
    /// </summary>
    /// <remarks>
    /// The running-session mirror of <see cref="SessionProviderRegistration.Options"/>. The current value rides
    /// each option's <see cref="PluginSessionLaunchOption.DefaultValue"/> so the panel opens on what the session
    /// is actually using. The default is empty for a provider with nothing to switch live; a driver reports these
    /// once its session is up, the same moment the host reads <see cref="Capabilities"/>.
    /// </remarks>
    IReadOnlyList<PluginSessionLaunchOption> LiveOptions => [];

    /// <summary>
    /// The live, ordered stream of typed transcript events for this session.
    /// </summary>
    IAsyncEnumerable<PluginSessionEvent> Events { get; }

    /// <summary>
    /// Turns per-tool-call approval prompts on or off for this session. Default no-op: a driver with no
    /// tool source of its own has nothing to gate.
    /// </summary>
    Task SetAutoApproveToolsAsync(bool enabled, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// Switches one of the <see cref="LiveOptions"/> for the rest of this session (#45 D4) — the operator picked a
    /// new value in the live-control panel. Default no-op: a driver that declares no live options has none to
    /// switch.
    /// </summary>
    /// <param name="key">
    /// The option's <see cref="PluginSessionLaunchOption.Key"/>.
    /// </param>
    /// <param name="value">
    /// The chosen entry; the driver applies it to the next turn it sends (Codex carries model/effort as per-turn
    /// overrides on <c>turn/start</c>).
    /// </param>
    Task SetLiveOptionAsync(string key, string value, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
