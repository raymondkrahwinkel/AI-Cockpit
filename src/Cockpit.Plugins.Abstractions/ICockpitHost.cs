using Cockpit.Plugins.Abstractions.Channels;
using Cockpit.Plugins.Abstractions.Consent;
using Cockpit.Plugins.Abstractions.ManagedCli;
using Cockpit.Plugins.Abstractions.Mcp;
using Cockpit.Plugins.Abstractions.Notifications;
using Cockpit.Plugins.Abstractions.Profiles;
using Cockpit.Plugins.Abstractions.Sessions;
using Cockpit.Plugins.Abstractions.StatusBar;
using Cockpit.Plugins.Abstractions.TimeTracking;
using Cockpit.Plugins.Abstractions.Workflows;

namespace Cockpit.Plugins.Abstractions;

/// <summary>
/// What the host offers a plugin during <see cref="ICockpitPlugin.Initialize"/>: the built service provider,
/// cockpit actions, per-plugin storage, and every contribution point.
/// </summary>
/// <remarks>
/// This facade is the contract's only intended growth surface — new capabilities are added here (as default
/// interface methods) rather than by widening the other interfaces.
/// </remarks>
public interface ICockpitHost
{
    /// <summary>
    /// Registers delivery of deliberate operator phone pings; requires host 0.179.0.
    /// </summary>
    IOperatorPhoneNotifications? OperatorPhoneNotifications => null;

    /// <summary>Revocable operator decisions, independent of any transport; requires host 0.176.0.</summary>
    IOperatorActionService? OperatorActions => null;

    /// <summary>Authenticated operator transport, available only to the host-authorised adapter; requires host 0.176.0.</summary>
    IOperatorActionTransport? OperatorTransport => null;

    IServiceProvider Services { get; }

    ICockpitActions Actions { get; }

    IPluginStorage Storage { get; }

    /// <summary>
    /// Whether the host has no desktop UI for capabilities that require one.
    /// </summary>
    bool IsHeadless => false;

    /// <summary>
    /// The operator's own time entries. Needs <c>"capabilities": ["time.entries"]</c> in
    /// <c>plugin.json</c>; without it the host throws <see cref="UnauthorizedAccessException"/> naming the capability.
    /// </summary>
    ICockpitTimeEntries TimeEntries => UnavailableCockpitTimeEntries.Instance;

    /// <summary>
    /// The timeline and usage of every session over a range (AC-1720). Needs <c>"capabilities": ["timeline.read-all"]</c>
    /// in <c>plugin.json</c>; without it the host throws <see cref="UnauthorizedAccessException"/> naming the capability.
    /// </summary>
    ICockpitTimelineReader Timeline => UnavailableCockpitTimelineReader.Instance;

    /// <summary>
    /// Where what the plugin can rebuild goes: fetched data, run history, anything it would refetch rather than
    /// miss (AC-1294). Its own file, outside the settings and outside a backup — see <see cref="IPluginCache"/>
    /// for why it has no <c>SetSecret</c>.
    /// </summary>
    /// <remarks>
    /// A default implementation, so this is an addition to the contract rather than a break of it: a host
    /// implementation that predates it — a plugin's test double, say — keeps compiling and gets a cache that
    /// lives as long as the process does.
    /// </remarks>
    IPluginCache Cache => InMemoryPluginCache.Shared;

    /// <summary>
    /// Registers a source of long-running, agent-started background activities shown in the app status bar
    /// (AC-82), with a Kill button the operator controls — never the agent. The plugin supplies the list and the
    /// stop callback.
    /// </summary>
    /// <remarks>
    /// Default no-op so existing implementations keep compiling untouched — only the app's own host renders it.
    /// </remarks>
    void AddSupervisedActivityProvider(ISupervisedActivitySource source)
    {
    }

    /// <summary>
    /// Contributes a step to the workflow editor (#69) — "Move a ticket to In Progress", "Comment on a pull
    /// request". The step appears in the picker under its own category and runs like any other.
    /// </summary>
    /// <remarks>
    /// Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    void AddWorkflowStep(IWorkflowStep step)
    {
    }

    /// <summary>
    /// The steps every plugin has contributed — what the workflows plugin reads to build its picker. A plugin that is
    /// not the workflows plugin has no reason to call this. Default empty.
    /// </summary>
    IReadOnlyList<IWorkflowStep> WorkflowSteps => [];

    /// <summary>Raised after a plugin contributes a workflow step; rebuild cached engines for subsequent runs.</summary>
    event EventHandler? WorkflowStepsChanged
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Contributes a ready-made flow (#69) — "a ticket you pick becomes a branch, an agent and a status change". A
    /// plugin that contributes steps knows how they fit together; a template is that knowledge, offered instead of an
    /// empty canvas. Shown in the workflows plugin's "New flow" picker under this plugin's name. Default no-op so
    /// existing <see cref="ICockpitHost"/> implementations (test fakes, older plugin builds) keep compiling untouched.
    /// </summary>
    void AddWorkflowTemplate(WorkflowTemplate template)
    {
    }

    /// <summary>
    /// The templates every plugin has contributed — what the workflows plugin reads to build its "New flow" picker. Default empty.
    /// </summary>
    IReadOnlyList<WorkflowTemplate> WorkflowTemplates => [];

    /// <summary>
    /// Fires a trigger this plugin contributed (an <see cref="IWorkflowStep"/> whose
    /// <see cref="IWorkflowStep.IsTrigger"/> is true). Every active flow that begins with that trigger runs,
    /// starting with <paramref name="data"/>.
    /// </summary>
    /// <remarks>
    /// Fire it when the thing actually happened, not when it might have.
    /// </remarks>
    void RaiseWorkflowTrigger(string typeId, IReadOnlyDictionary<string, string> data)
    {
    }

    /// <summary>
    /// Raised when any plugin fires a trigger — what the workflows plugin listens to. No other plugin has a reason to.
    /// </summary>
    event EventHandler<WorkflowTriggerFired>? WorkflowTriggerRaised
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Raised when the account behind one of this plugin's own OAuth servers may have changed (AC-1665): a sign-in
    /// stored a new token, or the server was signed out. The argument is the server's name as this plugin contributed it.
    /// </summary>
    /// <remarks>
    /// Never a token or an account id, and not raised for a silent renewal or for another plugin's server. For dropping
    /// what was cached about the previous account. Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    event EventHandler<string>? McpServerAccountChanged
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Registers a handler for an intent other plugins can send to this one (AC-95), under
    /// <paramref name="action"/> — the receiving half of <see cref="SendIntent"/>. Registering the same action
    /// twice from one plugin throws.
    /// </summary>
    /// <remarks>
    /// The host stamps the calling plugin's id on every intent it delivers, so <paramref name="handler"/> can
    /// trust <see cref="PluginIntent.CallerPluginId"/>. Default no-op so existing implementations keep compiling
    /// untouched.
    /// </remarks>
    void RegisterIntentHandler(string action, Func<PluginIntent, Task<IReadOnlyDictionary<string, string>>> handler)
    {
    }

    /// <summary>
    /// Sends an intent to the plugin with id <paramref name="targetPluginId"/> and returns its handler's result,
    /// or <see langword="null"/> when that plugin is not installed or registered no handler for
    /// <paramref name="action"/> (AC-95).
    /// </summary>
    /// <remarks>
    /// Addressing is by manifest id and an agreed action string, so the caller need not reference the target's
    /// types. The host stamps this plugin's own id as <see cref="PluginIntent.CallerPluginId"/>; a plugin cannot
    /// send under another's name. Default returns <see langword="null"/> so existing implementations keep
    /// compiling untouched.
    /// </remarks>
    Task<IReadOnlyDictionary<string, string>?> SendIntent(string targetPluginId, string action, IReadOnlyDictionary<string, string> data) =>
        Task.FromResult<IReadOnlyDictionary<string, string>?>(null);

    /// <summary>
    /// Whether the plugin with id <paramref name="targetPluginId"/> has registered a handler for
    /// <paramref name="action"/> (AC-95) — what a plugin checks before offering a menu item that would otherwise
    /// dispatch to nobody.
    /// </summary>
    /// <remarks>
    /// The id and action are matched case-sensitively (see <see cref="PluginIntent"/>). Check it when the
    /// operator is about to act rather than from <see cref="ICockpitPlugin.Initialize"/>: a target that loads
    /// after you has not registered yet when yours runs. Default <see langword="false"/> so existing
    /// implementations keep compiling untouched.
    /// </remarks>
    bool CanSendIntent(string targetPluginId, string action) => false;

    /// <summary>
    /// This plugin's own channel to its UI part (AC-1389): register the actions the UI may invoke, and publish
    /// the events it subscribes to. The only route between the two halves of a plugin — they share no objects.
    /// </summary>
    /// <remarks>
    /// Unlike <see cref="SendIntent"/> it never reaches another plugin. Default is a channel that keeps nothing,
    /// so existing implementations keep compiling untouched.
    /// </remarks>
    IPluginBackendChannel Channel => NullPluginBackendChannel.Instance;

    /// <summary>
    /// The plugins the host has loaded, each with its manifest id and human-readable name (AC-189) — used to turn
    /// another plugin's id into a name to show, instead of the bare id.
    /// </summary>
    /// <remarks>
    /// <see cref="PluginMetadata.Id"/> is the same host-stamped id carried by
    /// <see cref="RegisteredAutopilotTemplate.OwnerPluginId"/> and <see cref="PluginIntent.CallerPluginId"/>.
    /// Default empty so existing implementations keep compiling untouched.
    /// </remarks>
    IReadOnlyList<PluginMetadata> InstalledPlugins => [];

    /// <summary>
    /// Registers an Autopilot goal/brief template this plugin contributes (AC-189) — the template equivalent of
    /// <see cref="AddWorkflowTemplate"/>, for the list an operator picks a run's brief from.
    /// </summary>
    /// <remarks>
    /// Registrations live only in memory — call this from <see cref="ICockpitPlugin.Initialize"/> on every start.
    /// Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    void RegisterAutopilotTemplate(PluginAutopilotTemplate template)
    {
    }

    /// <summary>
    /// The Autopilot templates every plugin has contributed — what the Autopilot plugin reads to build its template picker. Default empty.
    /// </summary>
    IReadOnlyList<RegisteredAutopilotTemplate> RegisteredAutopilotTemplates => [];

    /// <summary>
    /// Registers a new session provider (#45) — the plugin equivalent of the built-in Claude-CLI/Ollama/LM-Studio
    /// providers — backed by the plugin's own <see cref="IPluginSessionDriver"/> and config view.
    /// </summary>
    /// <remarks>
    /// Default no-op so existing implementations keep compiling untouched — only the app's own host overrides it.
    /// </remarks>
    void AddSessionProvider(SessionProviderRegistration registration)
    {
    }

    /// <summary>
    /// Registers the provider's CLI as one that can run as the real interactive TUI in a pane — the plugin
    /// equivalent of the built-in <c>claude</c> TTY mode.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="AddSessionProvider"/>, since a provider offers what it can — a local model has
    /// no TUI, a TUI-only agent has no headless driver. Default no-op so existing implementations keep compiling
    /// untouched.
    /// </remarks>
    void AddTtyProvider(TtyProviderRegistration registration)
    {
    }

    /// <summary>
    /// Hands the host something a provider saw happen — a quota reading, a rate-limit refusal, a latency (AC-1808) — so it
    /// can learn patterns no feed publishes. Safe to call from any thread, and never blocks.
    /// </summary>
    /// <remarks>
    /// Default no-op, which is also what a host before 0.128.0 does with it, so a provider can call it unconditionally.
    /// </remarks>
    void RecordModelObservation(PluginModelObservation observation)
    {
    }

    /// <summary>
    /// Registers (or updates) an HTTP MCP server in the shared registry (#60), so both session worlds can use
    /// its tools without the operator adding it by hand. Idempotent upsert-by-name.
    /// </summary>
    /// <remarks>
    /// Never force-changes an entry's enabled state or scope — a server the operator disabled, rescoped, or
    /// deleted stays that way. Returns a <see cref="Task"/> because it persists to disk; call it fire-and-forget
    /// from a synchronous callback such as <see cref="ICockpitPlugin.Initialize"/>. Default no-op so existing
    /// implementations keep compiling untouched.
    /// </remarks>
    Task AddMcpServer(McpServerContribution contribution) => Task.CompletedTask;

    /// <summary>
    /// Removes an MCP server from the shared registry by name (#60, AC-11), if it is there — what a plugin that
    /// now owns its servers through <see cref="Mcp.IPluginMcpProvider"/> uses to reclaim entries an earlier
    /// version pushed there.
    /// </summary>
    /// <remarks>
    /// A no-op when no entry of that name exists. Returns a <see cref="Task"/> because it persists to disk; call
    /// it fire-and-forget, same as <see cref="AddMcpServer"/>.
    /// </remarks>
    Task RemoveMcpServer(string name) => Task.CompletedTask;

    /// <summary>
    /// Where the cockpit's OAuth standing is for the MCP server this plugin contributed under <paramref name="name"/>
    /// via <see cref="AddMcpServer"/> (AC-243/AC-355) — no network, no browser, just what is stored.
    /// </summary>
    /// <remarks>
    /// <see cref="PluginMcpAuthState.Unknown"/> covers a name with no OAuth server registered as well as a host
    /// that predates this member. Default <see cref="PluginMcpAuthState.Unknown"/> so existing implementations
    /// keep compiling untouched.
    /// </remarks>
    Task<Mcp.PluginMcpAuthState> GetMcpServerAuthStateAsync(string name, CancellationToken cancellationToken = default) =>
        Task.FromResult(Mcp.PluginMcpAuthState.Unknown);

    /// <summary>
    /// The operator's own "sign in" act (AC-243/AC-355) for the MCP server this plugin contributed under
    /// <paramref name="name"/> via <see cref="AddMcpServer"/> — opens a browser if needed and reports a named
    /// outcome.
    /// </summary>
    /// <remarks>
    /// Never returns a bearer token (Iron Law #8), only whether asking for one worked. Default
    /// <see cref="Mcp.PluginMcpSignInOutcome.Unavailable"/> so existing implementations keep compiling untouched.
    /// </remarks>
    Task<Mcp.PluginMcpSignInOutcome> SignInMcpServerAsync(string name, CancellationToken cancellationToken = default) =>
        Task.FromResult(Mcp.PluginMcpSignInOutcome.Unavailable);

    /// <summary>
    /// Signs in to the MCP server this plugin contributed under <paramref name="name"/> without a browser
    /// (AC-1511): the host redeems a grant of <paramref name="grantType"/> with <paramref name="parameters"/> at the
    /// token endpoint the server's own OAuth metadata names, and keeps the tokens it gets where
    /// <see cref="SignInMcpServerAsync"/> keeps them.
    /// </summary>
    /// <remarks>
    /// For a one-time credential the server issued for exactly this, such as an installation token. Never returns a
    /// bearer token (Iron Law #8), only whether the server accepted the grant:
    /// <see cref="Mcp.PluginMcpSignInOutcome.Declined"/> when it refused it. A <c>client_id</c> in
    /// <paramref name="parameters"/> is the client the tokens are kept for. Default
    /// <see cref="Mcp.PluginMcpSignInOutcome.Unavailable"/> so existing implementations keep compiling untouched.
    /// </remarks>
    Task<Mcp.PluginMcpSignInOutcome> SignInMcpServerWithGrantAsync(
        string name,
        string grantType,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Mcp.PluginMcpSignInOutcome.Unavailable);

    /// <summary>
    /// Signs out of the MCP server this plugin contributed under <paramref name="name"/> (AC-1660): the host forgets
    /// the tokens it keeps for it, so the next use asks for a sign-in again.
    /// </summary>
    /// <remarks>
    /// Local only: nothing is revoked at the server, and a session started earlier keeps its token until it expires.
    /// Read <see cref="GetMcpServerAuthStateAsync"/> afterwards for the standing; the default is a no-op.
    /// </remarks>
    Task SignOutMcpServerAsync(string name, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// Has every live session that mounted the MCP server this plugin contributed under <paramref name="name"/> ask
    /// it for <c>tools/list</c> again and tell its agent the list changed, without a restart.
    /// </summary>
    /// <remarks>
    /// For a server that never sends <c>tools/list_changed</c> itself, such as a stateless one whose tools changed
    /// after an authorization elsewhere. Only this plugin's own servers; the default is a no-op.
    /// </remarks>
    Task RefreshMcpServerAsync(string name, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// Sets (or, with <see langword="null"/> or <see cref="Mcp.PluginMcpAdvisoryLevel.Ok"/>, clears) the advisory the
    /// host shows with the MCP server this plugin contributed under <paramref name="name"/> (AC-2219).
    /// </summary>
    /// <remarks>Own servers only. Launch-time information, so it works on both session routes. Default no-op.</remarks>
    void SetMcpServerAdvisory(string name, Mcp.PluginMcpAdvisory? advisory)
    {
    }

    /// <summary>
    /// Calls <paramref name="toolName"/> on the MCP server this plugin contributed under <paramref name="name"/>
    /// via <see cref="AddMcpServer"/> — on the app's own behalf, not a session's (AC-502), before any session
    /// exists.
    /// </summary>
    /// <remarks>
    /// Refuses any <paramref name="name"/> this plugin did not itself register. Never opens a browser — a server
    /// with no usable token answers <see cref="Mcp.PluginMcpToolCallOutcome.AuthorizationRequired"/>; offer
    /// <see cref="SignInMcpServerAsync"/> instead. Never returns a bearer token (Iron Law #8).
    /// <paramref name="projectId"/> (AC-218) scopes to a server contributed only for one project;
    /// <see langword="null"/> reaches only servers pushed into the shared registry via <see cref="AddMcpServer"/>.
    /// Default <see cref="Mcp.PluginMcpToolCallResult.Unavailable"/> so existing implementations keep compiling
    /// untouched.
    /// </remarks>
    Task<Mcp.PluginMcpToolCallResult> CallMcpToolAsync(
        string name,
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null,
        string? projectId = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Mcp.PluginMcpToolCallResult.Unavailable);

    /// <summary>
    /// Makes one tool call against an MCP server this plugin contributed under <paramref name="serverName"/> via
    /// <see cref="AddMcpServer"/>, outside any running session (AC-503) — e.g. to confirm a value the operator
    /// just typed actually resolves to something.
    /// </summary>
    /// <remarks>
    /// A server that is not signed in reports <see cref="Mcp.McpProbeOutcome.NotSignedIn"/> without attempting a
    /// connection; this never opens a browser. A timeout, a network failure, or any other exception answers
    /// <see cref="Mcp.McpProbeOutcome.Failed"/> — never <see cref="Mcp.McpProbeOutcome.NotFound"/>, which is
    /// reported only when the tool itself ran and said so. Iron Law #8:
    /// <see cref="Mcp.McpProbeResult.Detail"/> never carries the bearer token or any other credential, only the
    /// tool's own response text on <see cref="Mcp.McpProbeOutcome.Success"/>. Default
    /// <see cref="Mcp.McpProbeOutcome.Failed"/> (no detail) so existing implementations keep compiling untouched.
    /// </remarks>
    /// <param name="serverName">
    /// The name this plugin registered the server under via <see cref="AddMcpServer"/> (<see cref="Mcp.McpServerContribution.Name"/>).
    /// </param>
    /// <param name="toolName">
    /// The MCP tool to call.
    /// </param>
    /// <param name="arguments">
    /// The tool's arguments, or null for none.
    /// </param>
    Task<Mcp.McpProbeResult> ProbeMcpToolAsync(
        string serverName,
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(Mcp.McpProbeResult.Failed);

    /// <summary>
    /// A handler that sends HTTP requests to the OAuth MCP server this plugin contributed under
    /// <paramref name="name"/> through <see cref="Mcp.IPluginMcpProvider.GetMcpServers"/>, carrying the cockpit's
    /// credential for it (AC-1587), for that server's own routes beside its MCP endpoint, such as a REST API or a
    /// SignalR hub.
    /// </summary>
    /// <remarks>
    /// The host sets the bearer on its own copy of each request, so neither the plugin's request, the response nor
    /// an exception ever carries the token (Iron Law #8); this guards the handler's own surface, not an in-process
    /// plugin that goes around it. Only the origin of that server's URL is served (scheme,
    /// host and port; <c>ws</c>/<c>wss</c> count as <c>http</c>/<c>https</c>). A request for any other origin, or
    /// for a name that is not one of this plugin's own OAuth servers, throws <see cref="HttpRequestException"/>.
    /// Redirects come back as they are and are never followed. Without a usable credential the answer is a 401
    /// that never reached the server; offer <see cref="SignInMcpServerAsync"/>. A 401 from the server renews the
    /// credential the way the server's MCP connection does, and a request without a body is sent once more. It
    /// serves as an <see cref="HttpClient"/>'s handler and from SignalR's
    /// <c>HttpConnectionOptions.HttpMessageHandlerFactory</c> for HTTP transports. For WebSockets, set
    /// <c>WebSocketFactory</c> to connect with <c>ClientWebSocket.ConnectAsync(uri, invoker, cancellationToken)</c>,
    /// using an <c>HttpMessageInvoker</c> over this handler; SignalR's HTTP/1.1 default bypasses it. The default, for a host that
    /// predates this member, is a handler that throws <see cref="HttpRequestException"/> on every request.
    /// </remarks>
    HttpMessageHandler CreateAuthorizedHandler(string name) => new Mcp.UnavailableAuthorizedHandler();

    /// <summary>
    /// The same handler as <see cref="CreateAuthorizedHandler(string)"/>, carrying a token for <paramref name="scope"/>
    /// alone (AC-1586), narrowed from the cockpit's sign-in by a refresh (RFC 6749 §6), for a scope the plugin listed in
    /// <see cref="Mcp.McpServerContribution.OAuthHostOnlyScopes"/>.
    /// </summary>
    /// <remarks>
    /// That token stays in the cockpit: it is never stored with the sign-in and never handed to a session, so an agent
    /// cannot use it. Its answers are those of the other overload, origin rule and 401s included; a server that states a
    /// scope wider than <paramref name="scope"/> gets a 401 that never left the host (one it leaves out counts as asked). The
    /// default, for a host that predates this member, is a handler that throws <see cref="HttpRequestException"/>.
    /// </remarks>
    HttpMessageHandler CreateAuthorizedHandler(string name, string scope) => new Mcp.UnavailableAuthorizedHandler();

    /// <summary>
    /// Sets the short free-text statusline shown under a session's title, in its header and the sidebar (#AC-13),
    /// or clears it with an empty string. The session is named by its <c>IPluginSessionContext.PaneId</c>.
    /// </summary>
    /// <remarks>
    /// A paneId that matches no live session is a no-op. Marshals to the UI thread itself. Default no-op so
    /// existing implementations keep compiling untouched.
    /// </remarks>
    Task SetSessionStatusline(string paneId, string statusline) => Task.CompletedTask;

    /// <summary>
    /// Sets or clears the statusline of the session named by <paramref name="paneId"/> like
    /// <see cref="SetSessionStatusline"/> does, and answers whether a live session took it (AC-1419).
    /// </summary>
    /// <remarks>
    /// Answers false when no live session has that paneId or it closed before the act. Default answers false, the
    /// honest answer of a host that predates this member.
    /// </remarks>
    Task<bool> SetSessionStatuslineAsync(string paneId, string statusline) => Task.FromResult(false);

    /// <summary>
    /// Renames a session — the title shown in its header and the sidebar — named by its
    /// <c>IPluginSessionContext.PaneId</c> (#AC-13).
    /// </summary>
    /// <remarks>
    /// A blank name is ignored; a paneId that matches no live session is a no-op. Marshals to the UI thread
    /// itself. Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    Task SetSessionName(string paneId, string name) => Task.CompletedTask;

    /// <summary>
    /// Renames the session named by <paramref name="paneId"/> like <see cref="SetSessionName"/> does, and answers
    /// whether a live session took the name (AC-1419).
    /// </summary>
    /// <remarks>
    /// Answers false for a blank name, when no live session has that paneId, or when it closed before the act.
    /// Default answers false, the honest answer of a host that predates this member.
    /// </remarks>
    Task<bool> SetSessionNameAsync(string paneId, string name) => Task.FromResult(false);

    /// <summary>
    /// Names a session the way <see cref="SetSessionName"/> does, but leaves alone a session whose name somebody
    /// chose already — in the New-session dialog or by renaming it in the sidebar (#AC-310). Use
    /// <see cref="SetSessionName"/> when the caller means it regardless.
    /// </summary>
    /// <remarks>
    /// Blank names, unknown pane ids and already-named sessions are all no-ops, never errors. Marshals to the UI
    /// thread itself. Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    Task SuggestSessionName(string paneId, string name) => Task.CompletedTask;

    /// <summary>
    /// Sends <paramref name="text"/> to the session named by <paramref name="paneId"/> as a submitted turn — the
    /// seam a plugin uses to hand a started session a prompt without a human turn.
    /// </summary>
    /// <remarks>
    /// A paneId that matches no live session is a no-op, never an error. Marshals to the UI thread itself.
    /// Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    Task SendToSessionAsync(string paneId, string text) => Task.CompletedTask;

    /// <summary>
    /// The same, with images attached to the message (AC-2265) — one message, not one per image, and an empty
    /// <paramref name="text"/> with images is a message too. Hand the bytes over as they arrived: what an image is, how
    /// big and how many is decided host-side, as on <see cref="Channels.IAssistantChannelGateway"/>.
    /// </summary>
    /// <remarks>
    /// A session that cannot see images (<see cref="Sessions.OpenCockpitSession.AcceptsImages"/> false: a TTY session, a
    /// plain terminal, a model without image input) still gets the text; the images come back refused with a reason.
    /// Marshals to the UI thread itself. The default sends the text alone and refuses the images, the honest answer of
    /// a host that predates this member.
    /// </remarks>
    async Task<SessionSendResult> SendToSessionAsync(string paneId, string text, IReadOnlyList<byte[]> images)
    {
        await SendToSessionAsync(paneId, text).ConfigureAwait(false);
        return new SessionSendResult(!string.IsNullOrEmpty(text), images.Count > 0 ? "this Cockpit does not pass images on to a session" : null);
    }

    /// <summary>
    /// Places <paramref name="text"/> in the input of the session named by <paramref name="paneId"/> without sending
    /// it, so the operator can still edit it (AC-1399) — what <see cref="ICockpitActions.InjectIntoActiveSessionAsync"/>
    /// did for the selected session, for a named one.
    /// </summary>
    /// <remarks>
    /// Answers false when no live session has that paneId, or when it has no input to place text in (a headless
    /// session): the caller decides whether that is an error. Marshals to the UI thread itself. Default answers
    /// false, the honest answer of a host that predates this member.
    /// </remarks>
    Task<bool> InsertIntoSessionAsync(string paneId, string text) => Task.FromResult(false);

    /// <summary>
    /// Puts a message in the cockpit-assistant's inbox (AC-1338) — the same channel a session's <c>notify</c> to
    /// <c>cockpit-assistant</c> uses — so a plugin can hand the assistant evidence to judge without a toast or a desk.
    /// </summary>
    /// <remarks>
    /// The assistant reads it as data from a stated origin (this plugin), never as an operator instruction. Never
    /// throws; false on a host with no assistant inbox or when that inbox is full, and the default body returns false.
    /// </remarks>
    Task<bool> NotifyAssistantAsync(string kind, string body) => Task.FromResult(false);

    /// <summary>
    /// The brain the cockpit-assistant works on right now (AC-2442): the one its profile names, else the only brain
    /// the registered memory sources offer. Read it on every call; it follows a profile change.
    /// </summary>
    /// <remarks>
    /// Null when there is no brain, no memory source serves it, or the brain list cannot be reached. Never throws
    /// but for cancellation. Needs no capability. The default returns null, the answer of a host before 0.189.0.
    /// </remarks>
    ValueTask<Projects.PluginBrainRef?> GetAssistantBrainAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult<Projects.PluginBrainRef?>(null);

    /// <summary>
    /// Asks the machine-wide queue for heavy runs (AC-1535) for a place for <paramref name="request"/>. Returns at
    /// once; the slot's <see cref="HeavyRuns.IHeavyRunSlot.Admitted"/> completes when the run may start.
    /// </summary>
    /// <remarks>
    /// A <see cref="HeavyRuns.HeavyRunKind.Light"/> run is admitted at once. The default body admits every run at once,
    /// the honest answer of a host without a queue.
    /// </remarks>
    HeavyRuns.IHeavyRunSlot RequestHeavyRunSlot(HeavyRuns.HeavyRunRequest request) => HeavyRuns.AdmittedHeavyRunSlot.Instance;

    /// <summary>
    /// Puts a message in the inbox of the session named by <paramref name="paneId"/> (AC-1535), with this plugin as
    /// the stated sender — how a plugin hands a session the verdict of work it started without holding its turn.
    /// </summary>
    /// <remarks>
    /// The session's own wake consent decides whether a turn is started for it. Never throws; false when the inbox
    /// is full or the host has none, and the default body returns false.
    /// </remarks>
    Task<bool> DeliverToSessionInboxAsync(string paneId, string kind, string body) => Task.FromResult(false);

    /// <summary>
    /// Opens a chat channel — a Discord or Slack bot — as a second door onto the assistant's own conversation
    /// (AC-1023). Null on a host with no assistant; dispose the gateway to close the channel.
    /// </summary>
    IAssistantChannelGateway? OpenAssistantChannel(AssistantChannelContribution contribution) => null;

    /// <summary>
    /// The chat channels open right now that take a plugin's message (AC-1544), each with its targets.
    /// </summary>
    /// <remarks>
    /// Empty on a host without them, the default. A plugin that reads them sets minHostVersion 0.99.0.
    /// </remarks>
    IReadOnlyList<OperatorMessageChannelInfo> OperatorMessageChannels => [];

    /// <summary>
    /// Sends <paramref name="message"/> through the open channel <paramref name="channelId"/> to <paramref name="targetId"/>
    /// (AC-1544). An answer to its question goes to <paramref name="onAnswer"/>, once, from an allowed account only.
    /// </summary>
    /// <remarks>
    /// Never throws: a channel that is not open, a target it does not have, or a send that fails comes back as
    /// <see cref="OperatorMessageResult.Failed"/>. The default fails; a plugin that sends sets minHostVersion 0.99.0.
    /// </remarks>
    Task<OperatorMessageResult> SendOperatorMessageAsync(
        string channelId,
        string targetId,
        OperatorMessage message,
        Func<OperatorMessageAnswer, Task>? onAnswer = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(OperatorMessageResult.Failed("This cockpit cannot send a message through a channel."));

    /// <summary>
    /// Binds a plugin surface — a diagram or whiteboard window (AC-832) — to the session already running behind
    /// <paramref name="paneId"/>. The binding starts nothing and ends nothing.
    /// </summary>
    /// <remarks>
    /// Never null: a pane id no session is running behind comes back as a <see cref="DetachedSessionBinding"/>,
    /// the same not-<see cref="IPluginSessionBinding.IsLive"/> state reached when its session ends. A binding
    /// holds no view, so any number of surfaces may bind to one session. Default returns the detached binding.
    /// </remarks>
    IPluginSessionBinding BindToSession(string paneId) => new DetachedSessionBinding(paneId);

    /// <summary>
    /// Creates one git worktree for a multi-session run (AC-174) and returns its path and branch, or null when
    /// <paramref name="repositoryDirectory"/> is not a git repository or the host has no worktree manager.
    /// </summary>
    /// <remarks>
    /// The worktree persists after the run and is managed from the Worktrees panel like any other. Default null
    /// so existing implementations keep compiling untouched.
    /// </remarks>
    Task<Workspaces.PluginWorktreeInfo?> CreateRunWorktreeAsync(string repositoryDirectory, string? label = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<Workspaces.PluginWorktreeInfo?>(null);

    /// <summary>
    /// Same as <see cref="CreateRunWorktreeAsync(string, string?, CancellationToken)"/>, but forks the worktree from
    /// <paramref name="baseRef"/>'s remote tip (AC-1337) instead of the checkout's own branch.
    /// </summary>
    /// <remarks>
    /// A separate overload rather than a third parameter, for binary compatibility (AC-40): calling it raises the
    /// manifest's minHostVersion. Null behaves exactly like the two-argument overload. Default forwards to it, so
    /// an older host keeps compiling.
    /// </remarks>
    Task<Workspaces.PluginWorktreeInfo?> CreateRunWorktreeAsync(string repositoryDirectory, string? label, string? baseRef, CancellationToken cancellationToken = default) =>
        CreateRunWorktreeAsync(repositoryDirectory, label, cancellationToken);

    /// <summary>
    /// Starts a host-owned session embedded in the workspace <paramref name="workspaceId"/>, exactly as that
    /// workspace's <see cref="Workspaces.IWorkspaceContext.EmbedSession"/> would (AC-1398): the host ties it to that
    /// workspace and ends it when the workspace closes. Null when this host cannot embed sessions.
    /// </summary>
    /// <remarks>
    /// How a backend part drives sessions a workspace shows: the UI part hands over
    /// <see cref="Workspaces.IWorkspaceContext.WorkspaceId"/>, the backend holds the returned session by its
    /// <see cref="Workspaces.IEmbeddedSession.PaneId"/>, and the UI part places its view with
    /// <c>ICockpitUiHost.CreateEmbeddedSessionView</c>. From host 0.86.0 any thread will do: the host marshals to its UI
    /// thread itself, as it does for the returned session's members; an older host needs the UI thread. Default null,
    /// so existing hosts keep compiling.
    /// </remarks>
    Workspaces.IEmbeddedSession? EmbedSession(string workspaceId, Workspaces.EmbeddedSessionRequest request) => null;

    /// <summary>
    /// Reports whether <paramref name="directory"/> is a git repository (AC-174), so a plugin can decide up front
    /// whether work there can be isolated in a worktree.
    /// </summary>
    /// <remarks>
    /// The default is <see cref="Workspaces.GitDirectoryStatus.Unknown"/>, not a bool, so the decision stays
    /// fail-closed: only a positive <see cref="Workspaces.GitDirectoryStatus.NotARepository"/> licenses running
    /// without isolation.
    /// </remarks>
    Task<Workspaces.GitDirectoryStatus> DetectGitDirectoryStatusAsync(string directory, CancellationToken cancellationToken = default) =>
        Task.FromResult(Workspaces.GitDirectoryStatus.Unknown);

    /// <summary>
    /// The working directories the cockpit remembers for its New-session quick-pick (AC-174), so a plugin that asks the
    /// operator to name a working directory can offer the same pinned favorites and recents instead of a blank field.
    /// Default <see cref="Workspaces.PluginRememberedWorkingPaths.Empty"/> so existing hosts keep compiling untouched.
    /// </summary>
    Task<Workspaces.PluginRememberedWorkingPaths> GetRememberedWorkingPathsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Workspaces.PluginRememberedWorkingPaths.Empty);

    /// <summary>
    /// Records <paramref name="directory"/> as most-recently-used in the shared working-directory history (AC-174), so a
    /// folder the operator picked in a plugin (Autopilot's plan) shows up in the same quick-pick next time — here and in
    /// the New-session dialog. A blank path is a no-op. Default no-op so existing hosts keep compiling untouched.
    /// </summary>
    Task RememberWorkingPathAsync(string directory, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Adds an in-process MCP server to the cockpit (#AC-12): the host mounts <paramref name="tools"/> — an
    /// already-built class whose <c>[McpServerTool]</c> methods are the tools — on a loopback address under
    /// <paramref name="serverName"/>. Idempotent per name.
    /// </summary>
    /// <remarks>
    /// The endpoint is not written to the operator's MCP-servers registry (AC-40). <paramref name="isEnabled"/>
    /// is read each time servers are gathered, so a toggle takes effect live; <see langword="null"/> means always
    /// on. <paramref name="isInternal"/> marks the endpoint internal-only (AC-204): hidden from user-facing MCP
    /// selection, but still mountable when a launch names it explicitly. Call it fire-and-forget from
    /// <see cref="ICockpitPlugin.Initialize"/>. This overload is kept binary-separate from the three-argument one
    /// below so pre-AC-204 plugin binaries keep resolving their call against a real method. Default no-op.
    /// </remarks>
    Task AddMcpEndpoint(string serverName, object tools, Func<bool>? isEnabled, bool isInternal) => Task.CompletedTask;

    /// <summary>
    /// Three-argument <see cref="AddMcpEndpoint(string, object, Func{bool}?, bool)"/> — the original signature,
    /// preserved verbatim for binary compatibility with plugins compiled before the <c>isInternal</c> flag
    /// existed. Registers a non-internal endpoint (visible to user-facing MCP selection).
    /// </summary>
    Task AddMcpEndpoint(string serverName, object tools, Func<bool>? isEnabled = null) =>
        AddMcpEndpoint(serverName, tools, isEnabled, isInternal: false);

    /// <summary>
    /// The read/observe surface over the cockpit's sessions: the active session's working directory and a stream
    /// of session output, so a plugin can react to what a session is doing rather than only writing into it.
    /// </summary>
    /// <remarks>
    /// Default returns <see cref="NullCockpitSessionObserver.Instance"/> so existing implementations keep
    /// compiling untouched — only the app's own host supplies a live one.
    /// </remarks>
    ICockpitSessionObserver Sessions => NullCockpitSessionObserver.Instance;

    /// <summary>
    /// The pane id of the session behind the in-process MCP call currently being handled — the transport-verified
    /// caller (AC-128), so a plugin's own MCP tool acts on the calling session rather than an agent-supplied id.
    /// </summary>
    /// <remarks>
    /// Null outside an MCP call, and on an older host that predates this — use the agent-supplied id only as a
    /// fallback when this is null.
    /// </remarks>
    string? CurrentMcpCallerPaneId => null;

    /// <summary>
    /// Who is behind the in-process MCP call currently being handled (AC-1685): its pane, whether it is the assistant,
    /// an ordinary session or a remote caller, and the connect key's label when one was used. Read from the transport,
    /// never from the tool's arguments.
    /// </summary>
    /// <remarks>
    /// Null outside an MCP call, and on an older host that predates this. A tool meant for the owner only must then
    /// refuse (fail closed): null is "unknown", never "probably the assistant".
    /// </remarks>
    McpCaller? CurrentMcpCaller => null;

    /// <summary>
    /// The cockpit's configured session profiles (#9): what identities exist and where each keeps its provider
    /// state on disk. Read fresh on every call.
    /// </summary>
    /// <remarks>
    /// Default returns an empty list so existing implementations keep compiling untouched.
    /// </remarks>
    Task<IReadOnlyList<PluginProfileInfo>> GetProfilesAsync() => Task.FromResult<IReadOnlyList<PluginProfileInfo>>([]);

    /// <summary>Reads the available models and per-model efforts for the named local-to-this-host profile.</summary>
    /// <remarks>
    /// The label comes from <see cref="GetProfilesAsync"/>. A missing profile, unavailable provider or
    /// unverified listing returns <see cref="PluginProfileModelCatalog.Unknown"/>. Set <c>minHostVersion</c> to 0.186.0.
    /// </remarks>
    Task<PluginProfileModelCatalog> GetProfileModelCatalogAsync(string profileLabel, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(PluginProfileModelCatalog.Unknown);
    }

    /// <summary>Reads the last reported quota windows for a local profile label from <see cref="GetProfilesAsync"/>.</summary>
    /// <remarks>Null means unsupported; an empty list means no windows are known for the profile.</remarks>
    Task<IReadOnlyList<PluginQuotaState>?> GetProfileQuotaAsync(string profileLabel, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<PluginQuotaState>?>(null);
    }

    /// <summary>
    /// The cockpit's projects (AC-1737), in the operator's order, including the ones with no folder. Read fresh on
    /// every call. On a server, that server's projects.
    /// </summary>
    /// <remarks>
    /// Default returns an empty list so existing implementations keep compiling untouched.
    /// </remarks>
    Task<IReadOnlyList<Projects.PluginProjectInfo>> GetProjectsAsync() => Task.FromResult<IReadOnlyList<Projects.PluginProjectInfo>>([]);

    /// <summary>
    /// The id of the project the session <paramref name="paneId"/> belongs to (AC-1737), or null when it has none or
    /// there is no such session. Its name is in <see cref="GetProjectsAsync"/>.
    /// </summary>
    /// <remarks>
    /// The backend has no selected session: pass <see cref="CurrentMcpCallerPaneId"/>, or the pane the UI part sent.
    /// Default null so existing implementations keep compiling untouched.
    /// </remarks>
    Task<string?> GetSessionProjectIdAsync(string paneId, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);

    /// <summary>
    /// Shows a transient in-app toast in the cockpit (#61) — how a plugin tells the operator that something
    /// happened while they were working elsewhere in the app.
    /// </summary>
    /// <remarks>
    /// <paramref name="actionLabel"/> and <paramref name="onAction"/> are supplied together to give the toast a
    /// single button; it auto-dismisses, so it announces rather than blocks. Default no-op so existing
    /// implementations keep compiling untouched.
    /// </remarks>
    void ShowToast(string message, PluginToastSeverity severity = PluginToastSeverity.Information, string? actionLabel = null, Action? onAction = null)
    {
    }

    /// <summary>
    /// A toast with several buttons (AC-1549), the first one primary, such as a reminder's Done · Snooze 10 min ·
    /// 1 hour; a <paramref name="sticky"/> one stays until it is answered or closed, for a toast that asks.
    /// </summary>
    /// <remarks>
    /// Default shows the first action only. A headless host writes it to its log, like any toast. A plugin that
    /// relies on more than one button sets minHostVersion 0.100.0.
    /// </remarks>
    void ShowToast(string message, PluginToastSeverity severity, IReadOnlyList<PluginToastAction> actions, bool sticky) =>
        ShowToast(message, severity, actions.FirstOrDefault()?.Label, actions.FirstOrDefault()?.OnInvoke);

    /// <summary>
    /// Posts <paramref name="notification"/> as a toast and into the notification center (AC-1804). One with actions
    /// stays until answered, and is still there after a restart if <see cref="AddNotificationSource"/> confirms it.
    /// </summary>
    /// <remarks>
    /// Default shows it as a sticky toast when it has actions, kept for nothing. A plugin that relies on it being kept
    /// sets minHostVersion 0.132.0.
    /// </remarks>
    void Notify(PluginNotification notification) =>
        ShowToast(notification.Message, notification.Severity, notification.Actions, sticky: notification.Actions.Count > 0);

    /// <summary>
    /// Registers how the cockpit re-checks this plugin's kept notifications at startup (AC-1804): it hands
    /// <paramref name="recheck"/> each kept <see cref="PluginNotification.Key"/>, after every plugin has initialized.
    /// </summary>
    /// <remarks>
    /// Answer the notification as it stands now, with live actions, or null when it was resolved meanwhile; the
    /// cockpit then shows it as resolved, never with a button that no longer works. Default no-op.
    /// </remarks>
    void AddNotificationSource(Func<string, Task<PluginNotification?>> recheck)
    {
    }

    /// <summary>
    /// Asks the operator to approve a single action before the plugin performs it (#AC-47) — the shared consent
    /// gate for anything a plugin does with the operator's rights on an agent's say-so.
    /// </summary>
    /// <remarks>
    /// The gate belongs to the host, never to the plugin: the surface renders
    /// <see cref="ConsentRequest.Action"/> verbatim rather than any wording the plugin composes, so a
    /// prompt-injected caller cannot describe a hostile action as a benign one. Default denies — fail closed.
    /// </remarks>
    Task<ConsentDecision> RequestConsentAsync(ConsentRequest request) => Task.FromResult(ConsentDecision.Denied);

    /// <summary>
    /// <see cref="RequestConsentAsync(ConsentRequest)"/> with a deadline: when <paramref name="cancellationToken"/> is
    /// cancelled before anyone answers, the prompt is taken down everywhere it shows and the answer is
    /// <see cref="ConsentOutcome.Denied"/> — never an approval.
    /// </summary>
    /// <remarks>
    /// Default denies, the same fail-closed answer as the overload without a deadline. A plugin that relies on the
    /// prompt closing sets minHostVersion 0.38.0.
    /// </remarks>
    Task<ConsentDecision> RequestConsentAsync(ConsentRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(ConsentDecision.Denied);

    /// <summary>
    /// Adds a field to the project editor (AC-317) — "which YouTrack project is this project" — so a project
    /// carries an identifier this plugin resolves, picked from a list the plugin supplies.
    /// </summary>
    /// <remarks>
    /// The value is the host's to store, on the project itself; read it back with
    /// <see cref="GetProjectFieldValueAsync"/>. A key another plugin already registered is kept as it was and
    /// this registration ignored. Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    void AddProjectField(Projects.ProjectFieldRegistration registration)
    {
    }

    /// <summary>
    /// The project fields every plugin has contributed — what the project editor reads to draw them. Default empty.
    /// </summary>
    IReadOnlyList<Projects.ProjectFieldRegistration> ProjectFields => [];

    /// <summary>
    /// Claims some or all of a project's own host fields — Name, Description, Logo, Behaviour, the MCP overlay,
    /// the worktree switch — as externally managed (AC-604, route B), so the editor can draw a Shared/This-machine
    /// badge instead of drawing every project the same way.
    /// </summary>
    /// <remarks>
    /// Unlike <see cref="AddProjectField"/>, this does not add a field — it claims ownership of fields that
    /// already exist. The first registration for a given
    /// <see cref="Projects.ProjectOwnershipRegistration.ProjectId"/> wins. An edit made to a claimed field never
    /// reaches <c>cockpit.json</c> — see <see cref="GetProjectFieldOwnership"/>. Default no-op so existing
    /// implementations keep compiling untouched.
    /// </remarks>
    void ClaimProjectOwnership(Projects.ProjectOwnershipRegistration registration)
    {
    }

    /// <summary>
    /// The resolved ownership of <paramref name="projectId"/>'s own host fields (AC-604) — every
    /// <see cref="Projects.HostProjectField"/> the project editor knows about, each either claimed or left local.
    /// </summary>
    /// <remarks>
    /// Null when nothing ever claimed this project: the editor then draws it exactly as it always has. Default
    /// null so existing implementations keep compiling untouched.
    /// </remarks>
    IReadOnlyDictionary<Projects.HostProjectField, Projects.ProjectFieldOwnership?>? GetProjectFieldOwnership(string projectId) => null;

    /// <summary>
    /// Registers a place a project's memory can live other than a folder (AC-165/166) — a Depot project, say — so
    /// the project editor can offer it beside "Folder".
    /// </summary>
    /// <remarks>
    /// A scheme another plugin already registered is kept as it was and this registration ignored (matched
    /// case-insensitively). Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    void AddProjectMemorySource(Projects.ProjectMemorySourceRegistration registration)
    {
    }

    /// <summary>
    /// Withdraws the memory source registered under <paramref name="scheme"/> (AC-501), so it stops being offered
    /// in the project editor's picker.
    /// </summary>
    /// <remarks>
    /// A no-op when nothing is registered under this scheme. Does not touch any project's own stored
    /// <c>MemoryRef</c>. Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    void RemoveProjectMemorySource(string scheme)
    {
    }

    /// <summary>
    /// The memory sources every plugin has contributed — what the project editor's picker and a session's standing instructions both read. Default empty.
    /// </summary>
    IReadOnlyList<Projects.ProjectMemorySourceRegistration> ProjectMemorySources => [];

    /// <summary>
    /// Declares a group <see cref="Projects.ProjectMemorySourceRegistration.FamilyKey"/> can opt an instance into
    /// (AC-499) — "Depot", say — so the project editor's picker offers one "Depot" entry regardless of how many
    /// connections are configured, rather than one row per connection.
    /// </summary>
    /// <remarks>
    /// A key another plugin already declared is kept as it was and this registration ignored (matched
    /// case-insensitively). Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    void AddProjectMemorySourceFamily(Projects.ProjectMemorySourceFamily family)
    {
    }

    /// <summary>Rewrites the part after <c>&lt;scheme&gt;:</c> of every project's stored references under <paramref name="scheme"/> that <paramref name="rewrite"/> maps to a value (null leaves it); returns how many changed, default 0.</summary>
    Task<int> RewriteProjectReferencesAsync(string scheme, Func<string, string?> rewrite, CancellationToken cancellationToken = default) =>
        Task.FromResult(0);

    /// <summary>
    /// What the operator picked for <paramref name="key"/> on the project a session belongs to (AC-317), or
    /// <see langword="null"/> when that session has no project or the project is not linked. Reading half of
    /// <see cref="AddProjectField"/>.
    /// </summary>
    /// <remarks>
    /// A null <paramref name="paneId"/> means the selected session
    /// (<see cref="ICockpitSessionObserver.ActivePaneId"/>). Default <see langword="null"/> so existing
    /// implementations keep compiling untouched.
    /// </remarks>
    Task<string?> GetProjectFieldValueAsync(string key, string? paneId = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    /// <summary>
    /// Every value the operator picked for <paramref name="key"/> on the project a session belongs to (AC-884) —
    /// the plural of <see cref="GetProjectFieldValueAsync"/>, empty under the same conditions that answers null for.
    /// Default empty so existing <see cref="ICockpitHost"/> implementations keep compiling untouched.
    /// </summary>
    Task<IReadOnlyList<string>> GetProjectFieldValuesAsync(string key, string? paneId = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);

    /// <summary>
    /// The project's own Memory rows (AC-483/AC-827) — 0, 1 or several, read-only. The missing read half of
    /// <see cref="AddProjectMemorySource"/>/<see cref="ProjectMemorySources"/>, which register where a scheme
    /// resolves rather than what a project stored. Resolved like <see cref="GetProjectFieldValueAsync"/>: null/blank
    /// <paramref name="paneId"/> means the selected session; no linked project answers empty. Default empty.
    /// </summary>
    Task<IReadOnlyList<Projects.ProjectMemoryRow>> GetProjectMemoryRowsAsync(string? paneId = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Projects.ProjectMemoryRow>>([]);

    /// <summary>The Memory rows of a local project by its id, without a session; the same rows as <see cref="GetProjectMemoryRowsAsync"/>.</summary>
    /// <remarks>Set <c>minHostVersion</c> to 0.191.0. Null means unsupported; an unknown or empty id answers empty.</remarks>
    Task<IReadOnlyList<Projects.ProjectMemoryRow>?> GetMemoryRowsOfProjectAsync(string projectId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<Projects.ProjectMemoryRow>?>(null);
    }

    /// <summary>
    /// Registers a tracker a plugin can post back to (AC-154) — the writing half of an issue tracker (YouTrack, GitHub
    /// Issues), so a consumer (Autopilot) can leave evidence and move an issue's stage tracker-neutrally. First
    /// registration for a <see cref="Tracking.ITrackerProvider.TrackerId"/> wins; a later one for the same id is
    /// ignored. Default no-op so existing <see cref="ICockpitHost"/> implementations (test fakes, older plugin builds)
    /// keep compiling untouched — only the app's own host records it.
    /// </summary>
    void AddTrackerProvider(Tracking.ITrackerProvider provider)
    {
    }

    /// <summary>
    /// The trackers every plugin has contributed — what a consumer reads to find the one for an issue's tracker id. Default empty.
    /// </summary>
    IReadOnlyList<Tracking.ITrackerProvider> TrackerProviders => [];

    /// <summary>
    /// Raised after a tracker joined or left <see cref="TrackerProviders"/>, for instance because its plugin was
    /// disabled. A consumer that holds on to a tracker for longer than a call watches this. Default never raised.
    /// </summary>
    event EventHandler? TrackerProvidersChanged
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Registers a managed-CLI install recipe (#AC-20): the host can then download the provider's CLI, verify it,
    /// keep it up to date, and hand its path back through <see cref="ResolveManagedCliPath"/>.
    /// </summary>
    /// <remarks>
    /// A convenience, never a dependency: a pinned absolute path still wins, and a machine with no managed copy
    /// falls back to PATH untouched. Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    void AddManagedCli(ManagedCliDescriptor descriptor)
    {
    }

    /// <summary>
    /// The path to the newest managed copy of <paramref name="cliName"/> the host has installed, or
    /// <see langword="null"/> when none is installed (#AC-20).
    /// </summary>
    /// <remarks>
    /// Consulted <em>after</em> a pinned absolute path but <em>before</em> PATH. Default <see langword="null"/>
    /// so existing implementations keep compiling untouched.
    /// </remarks>
    string? ResolveManagedCliPath(string cliName) => null;

    /// <summary>
    /// Downloads and installs the latest version of a registered managed CLI (#AC-20), returning where it landed
    /// or why it could not.
    /// </summary>
    /// <remarks>
    /// Never throws: a checksum mismatch, an offline machine or an unregistered name comes back as an
    /// unsuccessful <see cref="ManagedCliInstallResult"/>. Default returns a failure so existing implementations
    /// keep compiling untouched.
    /// </remarks>
    Task<ManagedCliInstallResult> InstallManagedCliAsync(string cliName, CancellationToken cancellationToken = default) =>
        Task.FromResult(ManagedCliInstallResult.Fail("This host does not install managed CLIs."));

    /// <summary>
    /// Removes the cockpit-managed copy of a CLI (#AC-20), so resolution falls back to a pinned path or PATH.
    /// Returns whether anything was removed.
    /// </summary>
    /// <remarks>
    /// Default <see langword="false"/> so existing implementations keep compiling untouched.
    /// </remarks>
    bool RemoveManagedCli(string cliName) => false;

    /// <summary>
    /// Reports the installed and latest-available versions of a managed CLI (#AC-20), so a config view can offer
    /// "Update to X" only when a newer version actually exists.
    /// </summary>
    /// <remarks>
    /// A lightweight channel check, no download; a channel it cannot reach comes back as a null
    /// <see cref="ManagedCliStatus.LatestVersion"/> rather than a thrown error. Default returns both-null so
    /// existing implementations keep compiling untouched.
    /// </remarks>
    Task<ManagedCliStatus> GetManagedCliStatusAsync(string cliName, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ManagedCliStatus(null, null));

    /// <summary>
    /// Whether the background update check installs a newer version of a managed CLI itself, instead of only
    /// toasting that one exists (AC-767).
    /// </summary>
    /// <remarks>
    /// Default <see langword="true"/>: an installation that never touched this setting keeps auto-updating.
    /// </remarks>
    Task<bool> GetManagedCliAutoUpdateAsync(string cliName, CancellationToken cancellationToken = default) =>
        Task.FromResult(true);

    /// <summary>
    /// Turns auto-update for a managed CLI on or off (AC-767) — what the checkbox writes. Default no-op so existing
    /// <see cref="ICockpitHost"/> implementations keep compiling untouched; only the app's own host persists it.
    /// </summary>
    Task SetManagedCliAutoUpdateAsync(string cliName, bool enabled, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    /// <summary>
    /// Registers something this plugin gives every session as it starts (AC-165), e.g. environment variables,
    /// asked for per session so the answer can depend on the project it belongs to.
    /// </summary>
    /// <remarks>
    /// The host asks each registered provider once per launch and merges what they return, so a plugin
    /// contributes once and reaches every provider without knowing any of them. Default no-op so existing
    /// implementations keep compiling untouched.
    /// </remarks>
    void AddSessionResourceProvider(Sessions.ISessionResourceProvider provider)
    {
    }

    /// <summary>
    /// The session-resource providers every plugin has contributed — what a starting session is assembled from. Default empty.
    /// </summary>
    IReadOnlyList<Sessions.ISessionResourceProvider> SessionResourceProviders => [];

    /// <summary>
    /// Connects a secret store to the host's vault hub (AC-2336) and returns the provider's own encryption-gated context.
    /// </summary>
    /// <remarks>
    /// Default: a context that is never available, so existing implementations keep compiling untouched.
    /// </remarks>
    Vault.IVaultProviderContext AddVaultProvider(Vault.IVaultProvider provider) => Vault.UnavailableVaultProviderContext.Instance;

    /// <summary>
    /// Registers a place a plugin can list projects it shares elsewhere but this machine has not bound yet
    /// (AC-245), so the Projects workspace can offer them beside the local ones under a heading named by
    /// <see cref="Projects.SharedProject.SourceName"/>.
    /// </summary>
    /// <remarks>
    /// A <see cref="Projects.ISharedProjectSource.Key"/> another plugin already registered is kept as it was and
    /// this registration ignored. Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    void AddSharedProjectSource(Projects.ISharedProjectSource source)
    {
    }

    /// <summary>
    /// Withdraws the shared-project source registered under <paramref name="key"/> (AC-245), so a source that no
    /// longer applies stops being offered.
    /// </summary>
    /// <remarks>
    /// A no-op when nothing is registered under this key. Default no-op so existing implementations keep
    /// compiling untouched.
    /// </remarks>
    void RemoveSharedProjectSource(string key)
    {
    }

    /// <summary>
    /// The shared-project sources every plugin has contributed — what the Projects workspace reads to list them. Default empty.
    /// </summary>
    IReadOnlyList<Projects.ISharedProjectSource> SharedProjectSources => [];

    /// <summary>
    /// Registers a source of suggestions for the chat's @-list, shown under "Suggested by plugins".
    /// </summary>
    /// <remarks>
    /// A <see cref="Mentions.IPluginMentionSource.Key"/> another plugin already registered is kept as it was and
    /// this registration ignored. Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    void AddMentionSource(Mentions.IPluginMentionSource source)
    {
    }

    /// <summary>
    /// Withdraws the mention source registered under <paramref name="key"/>; a no-op when nothing is registered under it.
    /// </summary>
    /// <remarks>
    /// Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    void RemoveMentionSource(string key)
    {
    }

    /// <summary>
    /// Registers a health section (AC-1466) the host reads on every health request, so /healthz sees this plugin's state.
    /// Default no-op so existing implementations keep compiling untouched.
    /// </summary>
    void AddHealthSection(Health.IPluginHealthSection section)
    {
    }

    /// <summary>
    /// Registers a place the cockpit's own portable settings can be kept for the operator (AC-540), so a fresh install
    /// can take them over. The carrier only stores the blob; which settings go in is the host's choice.
    /// </summary>
    /// <remarks>
    /// The host keeps one carrier: a second registration is ignored. Default no-op so existing implementations keep
    /// compiling untouched.
    /// </remarks>
    void AddSettingsCarrier(Settings.SettingsCarrierRegistration registration)
    {
    }

    /// <summary>
    /// Registers a place a cockpit backup can be kept (AC-1508). The operator picks it beside the local file in
    /// Options → Backup, and a scheduled backup can write to it; the host builds the archive and restores from it.
    /// </summary>
    /// <remarks>
    /// Keyed by <see cref="Backup.IBackupTarget.Id"/>: a second registration under an id already taken is ignored.
    /// Default no-op so existing implementations keep compiling untouched.
    /// </remarks>
    void AddBackupTarget(Backup.IBackupTarget target)
    {
    }

    /// <summary>
    /// Withdraws the backup target registered under <paramref name="id"/>, for a target whose place is gone — a
    /// connection the operator removed. An unknown id is a no-op, and so is the default.
    /// </summary>
    void RemoveBackupTarget(string id)
    {
    }

    /// <summary>
    /// Registers a step of the cockpit's own start (AC-1827) the splash shows by <paramref name="label"/> while
    /// <paramref name="run"/> works, e.g. "Connecting to Depot…". Call it from <see cref="ICockpitPlugin.Initialize"/>.
    /// </summary>
    /// <remarks>
    /// The host runs every step beside the others and watches each: after 4 seconds the splash says it is slower than
    /// usual, after 12 the token is cancelled and the cockpit opens without the step and offers a Retry, and an
    /// exception shows as a failed step. A step can therefore never hold the start up. Default no-op so existing
    /// implementations keep compiling untouched; a plugin that calls it sets minHostVersion 0.130.0.
    /// </remarks>
    void AddStartupStep(string label, Func<CancellationToken, Task> run)
    {
    }

    /// <summary>
    /// Registers one file provider on this plugin's own channel. Dispose the registration when unloading.
    /// Requires host 0.136.0; older hosts reject the operation without registering partial handlers.
    /// </summary>
    IDisposable AddFileSource(Files.IFileSourceProvider provider) =>
        throw new NotSupportedException("This host does not support file sources.");

    /// <summary>Registers runtime plugin stores. Dispose the registration when unloading. Requires host 0.162.0.</summary>
    IDisposable AddPluginStoreSource(Plugins.IPluginStoreSourceProvider provider) =>
        throw new NotSupportedException("This host does not support plugin store sources.");

}
