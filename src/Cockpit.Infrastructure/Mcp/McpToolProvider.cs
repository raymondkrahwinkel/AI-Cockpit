using System.Collections.Concurrent;
using System.Net.Sockets;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Abstractions.Worktrees;
using Cockpit.Core.Mcp;
using Cockpit.Core.Sessions;
using Cockpit.Core.Sessions.Permissions;
using Cockpit.Infrastructure.Plugins;
using Cockpit.Infrastructure.Sessions;

namespace Cockpit.Infrastructure.Mcp;

// `IMcpToolProvider` that connects to each enabled server in the shared registry via the MCP
// client (#26), skipping unreachable ones; OAuth servers go through `IMcpOAuthAuthorizer`.
// Also the app's own `IMcpToolInvoker` (AC-502), same connect path for one tool on one server.
internal sealed partial class McpToolProvider(
    IMcpServerCatalog catalog,
    IMcpOAuthAuthorizer oauthAuthorizer,
    IMcpOAuthCoordinator oauthCoordinator,
    McpAuthKey authKey,
    SessionMcpKeyring keyring,
    ILogger<McpToolProvider> logger,
    IWorktreeManager? worktreeManager = null,
    SessionMcpMounts? mounts = null,
    SessionMcpGatewayHost? gateway = null,
    Cockpit.Core.Abstractions.Sessions.ISessionProcessAnchor? processAnchor = null,
    SessionStdioProcesses? stdioProcesses = null,
    IProjectMemorySourceRegistry? memorySources = null)
    : IMcpToolProvider, IMcpToolInvoker, ISingletonService
{
    internal TimeSpan RemovedCallDrainTimeout { get; init; } = TimeSpan.FromMinutes(2);
    internal TimeProvider Time { get; init; } = TimeProvider.System;
    private readonly ConcurrentDictionary<string, LocalConnection> _localConnections = new();
    private readonly IMcpServerCatalog _catalog = catalog;
    private readonly IMcpOAuthCoordinator _oauthCoordinator = oauthCoordinator;
    private readonly SessionMcpMounts? _mounts = mounts;
    private readonly SessionMcpKeyring _keyring = keyring;
    private readonly ILogger<McpToolProvider> _logger = logger;
    private event Action<string>? _refreshRequested;

    public void RefreshServer(string name) => _refreshRequested?.Invoke(name);

    public async Task<IMcpToolSession> ConnectAsync(IReadOnlySet<string>? enabledServerNames = null, string? paneId = null, string? confineFileToolsToDirectory = null, string? projectId = null, string? workingDirectory = null, CancellationToken cancellationToken = default, string? agentName = null)
    {
        try
        {
            if (gateway?.UrlFor(paneId ?? "launch") is null)
            {
                throw new InvalidOperationException("The session MCP gateway is unavailable.");
            }
            var candidatePane = string.IsNullOrEmpty(paneId) ? Guid.NewGuid().ToString("N") : paneId;
            await gateway.BindLaunchAsync(candidatePane, projectId, workingDirectory, confineFileToolsToDirectory, agentName,
                enabledServerNames is ExactMcpServerSelection { AssistantManaged: true }, cancellationToken, brain: _mounts?.Set(candidatePane)?.Context?.Brain).ConfigureAwait(false);
            paneId = candidatePane;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(exception, "Preparing the session MCP gateway failed; session launch was stopped.");
            throw GatewayLaunchFailure.Stopped(exception);
        }
        // AC-89: a session with a pane id mints one per-session token here (not per server) so every
        // cockpit-hosted endpoint it connects to can attribute requests to this pane; no pane id falls back to the shared app key.
        var sessionToken = string.IsNullOrEmpty(paneId) ? null : _keyring.TokenFor(paneId);
        if (paneId is not null && _mounts?.Set(paneId) is { PreserveSelection: true } desired)
        {
            enabledServerNames = new ExactMcpServerSelection(desired.ServerNames) { AssistantManaged = desired.Context?.Manager == SessionMcpManager.Assistant };
        }
        // AC-11/AC-218: registry plus what active plugins provide, scoped to projectId so a local model
        // sees a plugin's/project's own servers too, not just the unscoped registry.
        var registry = await _catalog.GetServersForSessionAsync(projectId, enabledServerNames, cancellationToken).ConfigureAwait(false);
        // AC-869: cockpit-github-pull-requests is Internal (hidden from every picker); a git-repo working
        // directory names it explicitly here rather than through operator config.
        var autoMounted = await GitHubPullRequestsAutoMount.NamesAsync(worktreeManager, workingDirectory, cancellationToken).ConfigureAwait(false);
        var effectiveSelection = McpServerRegistryFilter.WithAutoMountedServers(enabledServerNames, registry, autoMounted);
        var sessionRegistry = McpServerRegistryFilter.ApplySessionSelection(registry, effectiveSelection);
        // Local models host the built-in defaults (#26) overlaid by the registry (a registry entry, including
        // a disabled one, overrides the same-named built-in). #44's per-session selection is already applied above.
        var set = paneId is null ? null : _mounts?.Set(paneId);
        var enabledServers = _WithBrainQuery(_EffectiveServers(sessionRegistry).Where(server => server.Enabled
            && (set?.AllowsServer(server) ?? true)
            && McpServerRegistryFilter.CanMountInDirectory(server.Name, workingDirectory)
            && (enabledServerNames is null || effectiveSelection?.Contains(server.Name) == true || server.AlwaysMounted)), paneId);

        // AC-1962: confine Cockpit's file tools without changing the operator's MCP selection.
        if (!string.IsNullOrWhiteSpace(confineFileToolsToDirectory))
        {
            enabledServers = _ConfinedServers(enabledServers, confineFileToolsToDirectory);
            var independentServers = enabledServers.Where(server =>
                !string.Equals(server.Name, "filesystem", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(server.Name, CodingTools.EndpointName, StringComparison.OrdinalIgnoreCase));
            _logger.LogInformation(
                "MCP file confinement covers the filesystem preset and cockpit-coding at {Root}; other selected servers outside that guarantee: [{Names}]. Their own access rules apply.",
                confineFileToolsToDirectory, string.Join(", ", independentServers.Select(server => server.Name)));
        }

        // AC-1148: the mount decision recorded before the first connect, not after it — the cockpit-hosted
        // endpoints below refuse a pane they were never mounted for, and this route is one of their clients.
        // AC-1962: confinement grants the same selection, including independently scoped servers.
        if (!string.IsNullOrEmpty(paneId))
        {
            _mounts?.Grant(paneId, [.. enabledServers.Select(server => server.Name)]);
        }

        var session = new LiveMcpToolSession(this, paneId, sessionToken, projectId, agentName, ownsToken: true);
        try
        {
            var connecting = Task.WhenAll(enabledServers.Select(server => session.AddServerAsync(server, cancellationToken)));
            try { await connecting.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken); }
            catch (TimeoutException) { }
            session.WatchMounts(confineFileToolsToDirectory, workingDirectory);
            return session;
        }
        catch
        {
            await session.DisposeAsync();
            throw;
        }
    }

    // AC-2220: the query parameter the session's brain hangs on one server, on the upstream address the agent never sees.
    private List<McpServerConfig> _WithBrainQuery(IEnumerable<McpServerConfig> servers, string? paneId)
    {
        var query = _BrainQuery(paneId);
        return servers.Select(server => query?.ApplyTo(server) ?? server).ToList();
    }

    private McpServerQueryParameter? _BrainQuery(string? paneId) => paneId is null ? null
        : SessionStartDefaults.ResolveBrainMcpServerQuery(_mounts?.Set(paneId)?.Context?.Brain, memorySources?.Sources.ToMemorySources());

    private void _LogBrainQuery(McpServerConfig server, string? paneId)
    {
        if (_BrainQuery(paneId) is { } query && string.Equals(server.Name, query.ServerName, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation("MCP server {Server} for session {Pane} carries the brain parameter {Name}={Value}.", query.ServerName, paneId, query.Name, query.Value);
        }
    }

    internal IMcpToolSession CreateGatewaySession(string paneId, string token, SessionMcpContext? context) =>
        new LiveMcpToolSession(this, paneId, token, context?.Project?.Id, context?.AgentName, ownsToken: false);

    internal async Task<IReadOnlyList<McpServerConfig>> GatewayServersAsync(string paneId, CancellationToken ct)
    {
        var set = _mounts?.Set(paneId);
        if (set is null) { return []; }
        var registry = await _catalog.GetServersForSessionAsync(set.Context?.Project?.Id, set.PreserveSelection ? new ExactMcpServerSelection(set.ServerNames) : set.ServerNames, ct);
        var workingDirectory = set.Context is { HasWorkingDirectory: true } context ? context.WorkingDirectory : null;
        var selected = _WithBrainQuery(registry.Where(server => server.Enabled && set.ServerNames.Contains(server.Name) && set.AllowsServer(server)
            && McpServerRegistryFilter.CanMountInDirectory(server.Name, workingDirectory)), paneId);
        return set.Context?.ConfineRoot is { } root ? _ConfinedServers(selected, root) : selected;
    }

    public async Task<IReadOnlyList<AIFunction>?> EnumerateServerToolsAsync(string serverName, string? projectId = null, CancellationToken cancellationToken = default)
    {
        var registry = await _catalog.GetServersForProjectAsync(projectId, cancellationToken).ConfigureAwait(false);
        var server = registry.FirstOrDefault(candidate =>
            candidate.Enabled && string.Equals(candidate.Name, serverName, StringComparison.OrdinalIgnoreCase));

        // Unknown/disabled server, or one whose only auth is an interactive OAuth sign-in: a pre-flight count
        // (AC-134) must neither spawn the built-in defaults nor pop a browser, so those come back "unknown".
        if (server is null || server.Auth == McpServerAuth.OAuth)
        {
            return null;
        }

        // Connect ONLY this one server — bypassing ConnectAsync/_EffectiveServers, which would overlay the built-in
        // local-default servers (filesystem/fetch/git/…) and both spawn and count them (AC-134 security review).
        var (connection, _) = await _ConnectServerAsync(server, sessionToken: null, cancellationToken).ConfigureAwait(false);
        if (connection is null)
        {
            return null;
        }

        try
        {
            return connection.Tools;
        }
        finally
        {
            await connection.Client.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async Task<McpToolInvocationResult> InvokeAsync(
        string serverName,
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null,
        string? projectId = null,
        IReadOnlyList<McpServerConfig>? callerFallbackServers = null,
        CancellationToken cancellationToken = default)
    {
        var registry = await _catalog.GetServersForProjectAsync(projectId, cancellationToken).ConfigureAwait(false);
        var server = registry.FirstOrDefault(candidate =>
            candidate.Enabled && string.Equals(candidate.Name, serverName, StringComparison.OrdinalIgnoreCase));

        // AC-499: the _catalog only carries a plugin-delivered server once a project points at it. A caller
        // entitled to that server (scoped by the host, see ICockpitHost.CallMcpToolAsync) can still reach it via
        // callerFallbackServers — the same asymmetry CockpitHost's acceptance check already tolerates.
        server ??= callerFallbackServers?.FirstOrDefault(candidate =>
            candidate.Enabled && string.Equals(candidate.Name, serverName, StringComparison.OrdinalIgnoreCase));

        if (server is null)
        {
            return McpToolInvocationResult.Failed($"No enabled MCP server named \"{serverName}\".");
        }

        // Same AC-134 rule EnumerateServerToolsAsync follows: never pop an interactive browser sign-in from this
        // path — report the named outcome instead, so a caller can offer its own "sign in" action.
        var (connection, failureReason) = await _ConnectServerAsync(server, sessionToken: null, cancellationToken).ConfigureAwait(false);
        if (connection is null)
        {
            if (failureReason == NeedsSignIn)
            {
                return McpToolInvocationResult.AuthorizationRequired;
            }

            return McpToolInvocationResult.Failed($"Could not connect to \"{serverName}\".");
        }

        try
        {
            var result = await connection.Client.CallToolAsync(toolName, arguments, cancellationToken: cancellationToken).ConfigureAwait(false);
            var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(block => block.Text));

            return result.IsError == true
                ? McpToolInvocationResult.Failed(text.Length > 0 ? text : $"\"{toolName}\" reported an error.")
                : McpToolInvocationResult.Success(text);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "MCP tool {Tool} on {Server} could not be called", toolName, serverName);
            return McpToolInvocationResult.Failed(exception.Message);
        }
        finally
        {
            await connection.Client.DisposeAsync().ConfigureAwait(false);
        }
    }

    // The connect result plus, on failure, the operator-facing reason (AC-997) — carried alongside the null
    // ServerConnection rather than thrown, since Task.WhenAll below needs one result per server regardless of
    // which one failed.
    private async Task<(ServerConnection? Connection, string? FailureReason)> _ConnectServerAsync(McpServerConfig server, string? sessionToken, CancellationToken cancellationToken, string? agentName = null, bool gateway = false, string? paneId = null)
    {
        var callerToken = cancellationToken;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(gateway ? 15 : 60));
        cancellationToken = deadline.Token;
        McpClient? client = null;
        var connected = false;
        string? accessToken = null;
        var scopeChallenge = server.Auth == McpServerAuth.OAuth ? new InsufficientScopeObserver() : null;
        var signIn = new McpSignInStageRecorder();
        var local = _LocalConnectionFor(server);
        LocalConnection? lockedLocal = null;

        try
        {
            // AC-1517: settled through the coordinator, which renews silently and names a needed sign-in in the
            // cockpit. Connecting interactively here opened a browser tab from a background plugin call.
            if (server.Auth == McpServerAuth.OAuth)
            {
                var access = await _oauthCoordinator.AcquireAsync(server, interactive: false, cancellationToken).ConfigureAwait(false);
                if (access.State != McpAuthState.Authorized)
                {
                    return (null, NeedsSignIn);
                }

                accessToken = access.AccessToken;
            }

            if (local is not null)
            {
                await local.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                lockedLocal = local;
                if (local.Backoff.IsWaiting(Time))
                {
                    return (null, local.FailureReason);
                }
            }
            var transport = _BuildTransport(server, sessionToken, agentName, gateway, paneId, scopeChallenge, signIn);
            if (gateway)
            {
                transport = new CancellationForwardingTransport(transport, _logger);
            }
            client = await McpClientConnector.ConnectAsync(transport, options: null, cancellationToken).ConfigureAwait(false);
            var serverTools = await client.ListToolsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

            // AC-79: classify each tool from its MCP annotations at connect; an absent readOnlyHint stays
            // Unknown, never "safe". Preset identified by npm package (AC-100): the name-based fallback below
            // must never fire for an arbitrary server that happens to expose write_file/read_file.
            var isFilesystemPreset = server.Args.Any(arg => arg.Contains(McpServerPresets.FilesystemServerPackage, StringComparison.OrdinalIgnoreCase));

            var classes = new Dictionary<string, ToolPermissionClass>(StringComparer.Ordinal);
            foreach (var tool in serverTools)
            {
                var annotations = tool.ProtocolTool.Annotations;
                var annotationClass = DelegatedToolPermissionPolicy.Classify(annotations?.ReadOnlyHint, annotations?.DestructiveHint);

                // AC-100/AC-112: the built-in filesystem preset ships no hints, so its write_file is Unknown
                // and would get blocked. Fall back to first-party name knowledge, but ONLY for that preset and
                // ONLY where the hint is Unknown — any explicit hint always wins; a rogue server gets no such treatment.
                classes[tool.Name] = annotationClass == ToolPermissionClass.Unknown && isFilesystemPreset
                    ? DelegatedToolPermissionPolicy.ClassifyWellKnown(tool.Name) ?? annotationClass
                    : annotationClass;
            }

            connected = true;
            if (local is not null)
            {
                local.Backoff = default;
                local.FailureReason = null;
            }
            return (new ServerConnection(client, [.. serverTools], server.Name, classes), null);
        }
        catch (Exception ex) when (lockedLocal is not null && !callerToken.IsCancellationRequested &&
            !signIn.SignInRequired && scopeChallenge?.Seen != true &&
            (NodeConnectionFailure.Find<SocketException>(ex) is not null ||
                (cancellationToken.IsCancellationRequested && ex is OperationCanceledException)))
        {
            if (lockedLocal.Backoff.Failures == 0)
            {
                _logger.LogWarning(ex, "MCP server {Name} is unreachable; backing off connection attempts.", server.Name);
            }
            lockedLocal.Backoff = lockedLocal.Backoff.Failed(Time);
            lockedLocal.FailureReason = cancellationToken.IsCancellationRequested ? "Connection timed out." : _ShortReason(ex);
            return (null, lockedLocal.FailureReason);
        }
        catch (Exception ex) when (server.Auth == McpServerAuth.OAuth)
        {
            // Same idiom as McpOAuthCoordinator's non-interactive handshake: with nobody here to answer a browser
            // prompt, any failure at this transport reads as "no usable sign-in yet" rather than a specific status
            // code — the SDK's own OAuth negotiation can fail several ways before it ever gets as far as one.
            if (signIn.SignInRequired && accessToken is not null)
            {
                await _oauthCoordinator.ReportSignInRequiredAsync(server, accessToken, CancellationToken.None).ConfigureAwait(false);
            }
            else if (scopeChallenge?.Seen == true && accessToken is not null)
            {
                await _oauthCoordinator.ReportInsufficientScopeAsync(server, accessToken, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                // A deadline or cancel used to log nothing and read as "needs a sign-in"; it is neither, so it is named.
                if (local is null || !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "MCP server {Name} could not be connected{Cause}; skipping its tools", server.Name,
                        cancellationToken.IsCancellationRequested ? " (timed out or cancelled)" : string.Empty);
                }
                if (cancellationToken.IsCancellationRequested)
                {
                    return (null, "Connection timed out.");
                }
            }

            return (null, NeedsSignIn);
        }
        catch (Exception ex)
        {
            if (local is null || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "MCP server {Name} could not be connected — skipping its tools", server.Name);
            }
            return (null, _ShortReason(ex));
        }
        finally
        {
            lockedLocal?.Gate.Release();
            if (!connected && client is not null)
            {
                try
                {
                    await client.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "MCP server {Name} could not be disposed after its tools failed to load", server.Name);
                }
            }
        }
    }

    private LocalConnection? _LocalConnectionFor(McpServerConfig server) =>
        server.Transport == McpTransport.Http && !server.CockpitHosted &&
        Uri.TryCreate(server.Url, UriKind.Absolute, out var uri) && uri.IsLoopback
            ? _localConnections.GetOrAdd(uri.GetLeftPart(UriPartial.Path), static _ => new()) : null;

    private sealed class LocalConnection
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public ConnectionBackoff Backoff { get; set; }
        public string? FailureReason { get; set; }
    }

    // The operator-facing reason (AC-997): the exception's own message, one line, no stack trace — never
    // ex.ToString(), which would carry both.
    private static string _ShortReason(Exception ex) => ex.Message.Split('\n')[0].Trim();

    // One server's successful connect result: the live client (kept for disposal), its tools, their permission classes, and its name.
    private sealed record ServerConnection(McpClient Client, IReadOnlyList<AIFunction> Tools, string Name, IReadOnlyDictionary<string, ToolPermissionClass> ToolClasses);

    // Built-in local defaults, overlaid with the registry: a registry server (that is not Claude-only)
    // replaces the built-in of the same name, so the user can retarget filesystem or drop a default by
    // disabling a same-named entry. Registry-only servers (All/LocalOnly scope) are added as well.
    internal static IReadOnlyList<McpServerConfig> _EffectiveServers(IReadOnlyList<McpServerConfig> registry)
    {
        var byName = new Dictionary<string, McpServerConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var server in McpServerPresets.LocalDefaults)
        {
            byName[server.Name] = server;
        }

        foreach (var server in registry.Where(server => server.Scope != McpServerScope.ClaudeOnly))
        {
            byName[server.Name] = server;
        }

        return [.. byName.Values];
    }

    // AC-1962: preserve selection; replace filesystem from the trusted preset so an override cannot widen its root.
    internal static List<McpServerConfig> _ConfinedServers(IReadOnlyList<McpServerConfig> effective, string root)
    {
        var filesystem = McpServerPresets.LocalDefaults.Single(server => server.Name == "filesystem");
        return [.. effective.Select(server => string.Equals(server.Name, "filesystem", StringComparison.OrdinalIgnoreCase)
            ? _ReRootLastArg(filesystem, root)
            : server)];
    }

    // Re-roots a filesystem-style stdio preset by replacing its last CLI argument (the server's single allowed
    // directory) with the worktree, so its sandbox is the worktree rather than the user's home folder. The filesystem
    // server sandboxes on this argument, not on the process cwd, so rewriting the arg is what actually confines it.
    private static McpServerConfig _ReRootLastArg(McpServerConfig server, string root)
    {
        if (server.Args is not { Count: > 0 })
        {
            return server;
        }

        var args = server.Args.ToArray();
        args[^1] = root;
        return server with { Args = args };
    }

    private const string NeedsSignIn = "Needs a sign-in.";

    private IClientTransport _BuildTransport(McpServerConfig server, string? sessionToken, string? agentName = null, bool gateway = false, string? paneId = null, DelegatingHandler? observer = null, McpSignInStageRecorder? signIn = null) => server.Transport switch
    {
        McpTransport.Stdio when gateway => new SessionStdioClientTransport(server, paneId is null ? null : _mounts?.Set(paneId)?.Context, processAnchor, paneId, stdioProcesses, _logger),
        McpTransport.Stdio => new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = server.Name,
            Command = server.Command ?? string.Empty,
            Arguments = [.. server.Args],
            EnvironmentVariables = StdioServerEnvironment.Build(),
        }),
        // AC-792: pinned to one certificate when this server is a paired Cockpit node, untouched otherwise.
        McpTransport.Http => NodeCertificatePin.TransportFor(server, new HttpClientTransportOptions
        {
            Name = server.Name,
            Endpoint = new Uri(server.Url ?? string.Empty),
            TransportMode = HttpTransportMode.AutoDetect,
            // AC-40/AC-89: a bearer header carries the auth for a cockpit-hosted endpoint (this session's
            // per-session token, else the shared app key) or a user API-key server's own key; OAuth via the authorizer.
            // AC-354: operator headers first, then the auth-derived Authorization on top.
            AdditionalHeaders = _Headers(server, sessionToken, agentName),
            // Never interactive (AC-1517): the browser opens only from a Sign in the operator pressed, so a token
            // the coordinator approved but the server then refuses ends as a failed connect, not as a stray tab.
            OAuth = server.Auth == McpServerAuth.OAuth ? oauthAuthorizer.CreateOptions(server, interactive: false, stageRecorder: signIn) : null,
        }, timeout: gateway ? Timeout.InfiniteTimeSpan : null, observer),
        _ => throw new NotSupportedException($"Unsupported MCP transport {server.Transport}."),
    };

    // Same operator-headers-vs-managed-credential rule the spawn paths use (McpAgentHeaders); here the cockpit
    // sets the Authorization itself in-process instead of a spawned agent's provider writing it.
    private Dictionary<string, string> _Headers(McpServerConfig server, string? sessionToken, string? agentName)
    {
        var bearer = server.CockpitHosted && sessionToken is not null
            ? sessionToken
            : CockpitMcpBearer.For(server, authKey);

        var headers = new Dictionary<string, string>(McpAgentHeaders.For(server, bearer, agentName), StringComparer.OrdinalIgnoreCase);
        if (bearer is not null)
        {
            headers["Authorization"] = $"Bearer {bearer}";
        }

        return headers;
    }

    // Notes a 403 whose Bearer challenge says error="insufficient_scope", which the SDK otherwise turns into a refused sign-in.
    private sealed class InsufficientScopeObserver : DelegatingHandler
    {
        public bool Seen { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            Seen |= response.StatusCode == System.Net.HttpStatusCode.Forbidden
                && response.Headers.WwwAuthenticate.Any(challenge =>
                    string.Equals(challenge.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
                    && challenge.Parameter is { } parameter
                    && System.Text.RegularExpressions.Regex.IsMatch(parameter, @"(^|[\s,])error\s*=\s*""?insufficient_scope""?\s*(,|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            return response;
        }
    }
}
