using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Agents;
using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Mcp;
using Cockpit.Core.Sessions;
using Cockpit.Infrastructure.BackendApi;
using Cockpit.Infrastructure.Swarm;
using Cockpit.Plugins.Abstractions.Mcp;

namespace Cockpit.Infrastructure.Mcp;

internal sealed record NodeListenAddress(System.Net.IPAddress Value);

// AC-13/AC-12: hosts one loopback MCP server per cockpit endpoint, mounted at startup or by a plugin via
// MountAsync; not written into the user-managed registry (AC-40). AC-790/AC-791/AC-856: with the node switch on,
// a NodeOnly endpoint — and only that — also gets an HTTPS listener guarded by connect keys (AC-1985).
internal sealed class CockpitMcpEndpointHost
    : IHostedService, ICockpitMcpEndpointHost, ICockpitInternalMcpProvider, ISingletonService, IAsyncDisposable
{
    private readonly IReadOnlyList<CockpitMcpEndpoint> _endpoints;
    private readonly IServiceProvider _services;
    private readonly McpAuthKey _authKey;
    private readonly SessionMcpKeyring _keyring;
    private readonly INodeEndpointSettingsStore _nodeEndpointSettings;
    private readonly NodeSelfSignedCertificate _nodeCertificate;
    private readonly SessionMcpMounts _mounts;
    private readonly System.Net.IPAddress _nodeListenAddress;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<CockpitMcpEndpointHost> _logger;
    private readonly List<WebApplication> _apps = [];
    private readonly List<MountedEndpoint> _mounted = [];
    private readonly Lock _mountedLock = new();
    private readonly SemaphoreSlim _mountGate = new(1, 1);

    // Loaded once, not once per endpoint: the class-level comment already promises the switch only takes effect on
    // the next launch, so it cannot change mid-run — re-reading and re-decrypting the whole of cockpit.json on
    // every one of the ~7 startup mounts would be pure waste for a value this run will never see change.
    private NodeEndpointSettings? _nodeSettings;

    // Same reasoning as _nodeSettings: the machine's LAN-facing address does not change between one mount and the
    // next within a single run, so a full network-interface enumeration per endpoint is redundant. A separate
    // "resolved" flag because the resolved value itself is legitimately null (no usable interface found).
    private string? _nodeReachableAddress;
    private bool _nodeReachableAddressResolved;

    // Whether the live shared-secret holder has been seeded from disk — see `MountAsync` for why this is a flag
    // and not just a comment. Guarded by `_mountGate`, like the mount it belongs to.

    public CockpitMcpEndpointHost(
        IEnumerable<CockpitMcpEndpoint> endpoints,
        IServiceProvider services,
        McpAuthKey authKey,
        SessionMcpKeyring keyring,
        INodeEndpointSettingsStore nodeEndpointSettings,
        NodeSelfSignedCertificate nodeCertificate,
        SessionMcpMounts mounts,
        ILoggerFactory loggerFactory,
        NodeListenAddress? nodeListenAddress = null)
    {
        _endpoints = [.. endpoints];
        _services = services;
        _authKey = authKey;
        _keyring = keyring;
        _nodeEndpointSettings = nodeEndpointSettings;
        _nodeCertificate = nodeCertificate;
        _mounts = mounts;
        _nodeListenAddress = nodeListenAddress?.Value ?? System.Net.IPAddress.Any;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<CockpitMcpEndpointHost>();
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // AC-1327 reviewbevinding 1: wires presence to the pairing broker's Changed event once, now that both
        // singletons exist — see `NodeControllerPresence.WatchPairing` for why this is not a constructor dependency.
        if (_services.GetService<NodeControllerPresence>() is { } presence
            && _services.GetService<INodePairingBroker>() is { } pairing)
        {
            presence.WatchPairing(pairing);
        }

        foreach (var endpoint in _endpoints)
        {
            try
            {
                // Built the tools instance from the application's own services, so a tool can depend on any
                // registered service (the statusline sink, etc.). An endpoint with no gate is always enabled; one that
                // carries an IsEnabled (AC-34's master switch) is hosted but only advertised to a session while it is on.
                var tools = ActivatorUtilities.CreateInstance(_services, endpoint.ToolsType);
                await _MountAsync(endpoint.ServerName, tools, endpoint.IsEnabled, endpoint.Internal, endpoint.AlwaysMounted, endpoint.NodeOnly, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // One endpoint failing to bind must not take down the others or the app; it just will not be
                // available this run.
                _logger.LogWarning(ex, "Could not start cockpit MCP endpoint {ServerName}.", endpoint.ServerName);
            }
        }
    }

    // A plugin's endpoint is never NodeOnly: that flag exists for this cockpit's own node-control endpoint, and a
    // plugin has no way to ask for a listener the operator's switches do not govern.
    public Task<bool> MountAsync(string serverName, object tools, Func<bool>? isEnabled = null, bool isInternal = false, bool alwaysMounted = false, CancellationToken cancellationToken = default) =>
        _MountAsync(serverName, tools, isEnabled, isInternal, alwaysMounted, nodeOnly: false, cancellationToken);

    public Task<bool> MountPluginEndpointAsync(string pluginId, string serverName, object tools, Func<bool>? isEnabled, bool isInternal) =>
        _MountAsync(serverName, tools, isEnabled, isInternal, alwaysMounted: false, nodeOnly: false, CancellationToken.None, pluginId);

    // AC-2024: the undo of a plugin's mount. The listener stays, so a session that still holds the URL gets a tool
    // error naming the plugin instead of a refused connection; a later mount of the name replaces it.
    public void Retire(string serverName, string reason)
    {
        lock (_mountedLock)
        {
            if (_mounted.FirstOrDefault(endpoint => endpoint.Name == serverName) is { } endpoint)
            {
                endpoint.Retired = reason;
            }
        }
    }

    public async Task UnmountAsync(string serverName, CancellationToken cancellationToken = default)
    {
        await _mountGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _UnmountLockedAsync(serverName).ConfigureAwait(false);
        }
        finally
        {
            _mountGate.Release();
        }
    }

    private async Task _UnmountLockedAsync(string serverName)
    {
        MountedEndpoint? endpoint;
        lock (_mountedLock)
        {
            endpoint = _mounted.FirstOrDefault(mounted => mounted.Name == serverName);
            if (endpoint is not null)
            {
                _mounted.Remove(endpoint);
                _apps.Remove(endpoint.App);
            }
        }

        if (endpoint is not null)
        {
            await endpoint.App.StopAsync().ConfigureAwait(false);
            await endpoint.App.DisposeAsync().ConfigureAwait(false);
        }
    }

    private int _MountedPort(string serverName)
    {
        lock (_mountedLock)
        {
            return _mounted.FirstOrDefault(endpoint => endpoint.Name == serverName) is { } endpoint ? new Uri(endpoint.Url).Port : 0;
        }
    }

    // The old listener has just stopped; give the OS a moment to release the port, else fall back to a fresh one.
    private static async Task<int> _WaitUntilFreeAsync(int port)
    {
        for (var attempt = 0; port != 0 && attempt < 20; attempt++)
        {
            try
            {
                var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
                probe.Start();
                probe.Stop();

                return port;
            }
            catch (System.Net.Sockets.SocketException)
            {
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        return 0;
    }

    private string? _RetiredReason(string serverName)
    {
        lock (_mountedLock)
        {
            return _mounted.FirstOrDefault(endpoint => endpoint.Name == serverName)?.Retired;
        }
    }

    private async Task<bool> _MountAsync(string serverName, object tools, Func<bool>? isEnabled, bool isInternal,
        bool alwaysMounted, bool nodeOnly, CancellationToken cancellationToken, string? contributingPluginId = null)
    {
        await _mountGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Idempotent per name: a plugin re-initialised, or two racing to mount, must not bind a second listener
            // for the same MCP server.
            var loopbackPort = 0;
            if (_IsMounted(serverName))
            {
                if (_RetiredReason(serverName) is null)
                {
                    return false;
                }

                // A session started before the update still holds the old URL, so the replacement takes its port.
                loopbackPort = _MountedPort(serverName);
                await _UnmountLockedAsync(serverName).ConfigureAwait(false);
                loopbackPort = await _WaitUntilFreeAsync(loopbackPort).ConfigureAwait(false);
            }

        build:
            var builder = WebApplication.CreateSlimBuilder();
            builder.Services.AddSingleton(_loggerFactory);

            // Hand the SDK the pre-built tools instance, not its type: WithTools(Type) activates a fresh instance
            // from this endpoint's own slim DI, where the tools' dependencies (resolved from the app's services when
            // the instance was built) do not live — so it would fail to resolve them at the first tool call.
            var mcpBuilder = builder.Services.AddMcpServer(options =>
            {
                if (tools is IMcpServerInstructions instructions)
                {
                    options.ServerInstructions = instructions.Instructions;
                }
            }).WithHttpTransport();
            _WithToolsInstance(mcpBuilder, tools);

            // AC-527: every endpoint this host mounts carries the agent line's mail on its tool results, resolved
            // from the application's services rather than this endpoint's slim container.
            mcpBuilder.WithRequestFilters(filters => filters.AddCallToolFilter(next => async (context, cancellationToken) =>
            {
                CallToolResult result;
                try
                {
                    if (_RetiredReason(serverName) is { } retired)
                    {
                        return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = retired }] };
                    }

                    var expectedParameters = _ExpectedParameterNames(context.MatchedPrimitive);
                    var unknownParameters = context.MatchedPrimitive is McpServerTool tool && context.Params.Arguments is { } arguments
                        ? UnknownParameterNames(tool.ProtocolTool.InputSchema, arguments.Keys)
                        : null;
                    result = unknownParameters is { Count: > 0 }
                        ? _UnknownToolArgumentsResult(context.Params.Name, unknownParameters, expectedParameters)
                        : await next(context, cancellationToken).ConfigureAwait(false);
                }
                // ArgumentException narrowed to the marshaller's own signature (ParamName "arguments") so a bug
                // inside a tool's own logic is never mislabelled as a bad call; JsonException is left broad, since
                // only argument deserialization throws it here.
                catch (Exception exception) when (exception is ArgumentException { ParamName: "arguments" } or JsonException)
                {
                    // AC-1028: surfaced as a readable result naming the bad parameter and the tool's full parameter
                    // list, so the calling agent can self-correct instead of reading this as "the tool is broken".
                    _logger.LogWarning(exception, "Tool {Tool} was called with an invalid argument.", context.Params.Name);
                    result = _ToolArgumentErrorResult(context, exception);
                }
                // AC-1138: a tool that gave up waiting for the UI thread answers with its own code rather than a
                // generic failure — the caller can tell "the cockpit is busy, try again" from "this went wrong",
                // and nothing it asked for was applied.
                catch (UiUnavailableException exception)
                {
                    _logger.LogWarning("Tool {Tool} gave up waiting for the UI thread after {Deadline}.", context.Params.Name, exception.Deadline);
                    result = _UiUnavailableResult(exception);
                }
                catch (UiOutcomeUnknownException exception)
                {
                    _logger.LogWarning("Tool {Tool} timed out after UI work had begun at {Deadline}.", context.Params.Name, exception.Deadline);
                    result = _UiOutcomeUnknownResult(exception);
                }

                await _AuditNodeCallAsync(nodeOnly, context.Params.Name, result).ConfigureAwait(false);
                return await McpInboxPiggyback.AttachAsync(result, _services.GetService<IAgentTurnInboxDelivery>(), _logger);
            }));

            var nodeSettings = _nodeSettings ??= await _nodeEndpointSettings.LoadAsync(cancellationToken).ConfigureAwait(false);

            // AC-856: a network listener is something an endpoint is built for, not something it gets for lacking
            // Internal — only NodeOnly binds off loopback. Withholding the socket beats refusing on it (AC-791),
            // and AC-1148's switch still decides the bind and not only the advertisement.
            var enabled = isEnabled ?? (static () => true);
            var bindNodeListener = nodeSettings.Enabled && nodeOnly && enabled();

            // AC-1288: the node port is fixed (AC-1284), so it can already be held — another cockpit on this
            // machine is the ordinary case. Kestrel fails the whole endpoint on that, loopback listener included,
            // and StartAsync's catch turns it into a log line nobody reads.
            if (bindNodeListener && _NodeListenerUnavailable(nodeSettings.McpPort) is { } unavailable)
            {
                NodeListenerError = unavailable;
                bindNodeListener = false;
            }

            builder.WebHost.ConfigureKestrel(options =>
            {
                // Port 0 lets the OS pick a free loopback port. IPv4 specifically, not ListenLocalhost — that binds
                // both families on one shared dynamic port, which Kestrel refuses.
                options.Listen(System.Net.IPAddress.Loopback, loopbackPort);
                if (bindNodeListener)
                {
                    // A second, network-reachable listener next to the loopback one (AC-790), guarded by connect keys
                    // rather than this run's ephemeral McpAuthKey — see McpAuthMiddleware.Require below.
                    // AC-1284: on the configured port, so the URL a controller stored survives this node restarting.

                    // ponytail: one fixed port for every NodeOnly endpoint — a second one would collide and lose its
                    // network listener. Give them an offset each if a second NodeOnly endpoint ever mounts.
                    options.Listen(_nodeListenAddress, nodeSettings.McpPort, listenOptions => listenOptions.UseHttps(_nodeCertificate.Value));
                }
            });

            // AC-1351: loaded before the listener takes a request, so a bad bootstrap key is in the log at startup.
            var connectKeys = bindNodeListener ? _services.GetService<ConnectKeyVerifier>() : null;
            if (connectKeys is not null)
            {
                await connectKeys.EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            }

            var app = builder.Build();

            // AC-1383: marked by path before the door below decides, so it can tell a backend API call from a tool call.
            app.Use(async (context, next) =>
            {
                McpRequestContext.MarkBackendApi(context.Request.Path.StartsWithSegments("/api"));
                await next(context).ConfigureAwait(false);
            });

            // Guard the endpoint before its tools: a request without this run's key never reaches the tool set (AC-40),
            // and AC-1148: nor does one this endpoint's own mount decision never granted.
            McpAuthMiddleware.Require(
                app,
                _authKey,
                _keyring,
                paneId => _AuthorizeAsync(paneId, serverName, enabled, nodeOnly),
                connectKeys);
            app.MapMcp("/mcp");

            // AC-1383: the backend API sits behind the node listener's door, so it is only there when that listener is.
            if (connectKeys is not null)
            {
                BackendApiRoutes.Map(app, _services);
                if (_services.GetService<SwarmNetworkPolicy>() is not null
                    && _services.GetService<SwarmMembershipStore>() is not null)
                {
                    SwarmSessionEventsEndpoint.Map(app, _services);
                    SwarmAssistantRelay.Map(app, _services);
                }
            }

            _apps.Add(app);

            try
            {
                await app.StartAsync(cancellationToken).ConfigureAwait(false);
            }
            // The port was free when probed but taken before Kestrel bound it: mount on a fresh one rather than not at all.
            catch (IOException) when (loopbackPort != 0)
            {
                _logger.LogWarning("Port {Port} of the {ServerName} MCP endpoint was taken before it could be reused; it starts on a new port, so sessions that started earlier need a new session for its tools.", loopbackPort, serverName);
                _apps.Remove(app);
                await app.DisposeAsync().ConfigureAwait(false);
                loopbackPort = 0;
                goto build;
            }

            var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()
                ?? throw new InvalidOperationException("Kestrel did not expose its bound addresses.");

            // The loopback listener's own address, kept as the endpoint's `Url` — unchanged external behaviour for
            // every caller that only ever knew this one listener.
            var loopbackUrl = addresses.Addresses.FirstOrDefault(address => address.Contains("127.0.0.1", StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"The {serverName} MCP endpoint bound no loopback address.");
            var url = $"{loopbackUrl.TrimEnd('/')}/mcp";

            // The node listener's address, translated from Kestrel's wildcard bind into something reachable from
            // another machine — "https://0.0.0.0:PORT" means nothing to a second cockpit's operator.
            string? nodeUrl = null;
            if (bindNodeListener)
            {
                var nodeListenAddress = addresses.Addresses.FirstOrDefault(address => address.StartsWith("https://", StringComparison.Ordinal));
                var reachableHost = _nodeListenAddress.Equals(System.Net.IPAddress.Any)
                    ? _GetReachableAddress()
                    : _nodeListenAddress.ToString();
                if (nodeListenAddress is not null && reachableHost is not null)
                {
                    var nodePort = new Uri(nodeListenAddress).Port;
                    nodeUrl = $"https://{reachableHost}:{nodePort}/mcp";
                }
            }

            lock (_mountedLock)
            {
                _mounted.Add(new MountedEndpoint(serverName, url, enabled, isInternal, alwaysMounted, nodeUrl, nodeOnly, app)
                {
                    ContributingPluginId = contributingPluginId,
                });
            }

            _logger.LogInformation("Cockpit MCP endpoint {ServerName} listening at {McpUrl}.", serverName, url);

            // AC-1351: what a controller connecting with a key compares its trust-on-first-use pin against.
            if (bindNodeListener)
            {
                _logger.LogInformation("Node listener for {ServerName} presents certificate fingerprint {Fingerprint}.", serverName, _nodeCertificate.Fingerprint);
            }

            return true;
        }
        finally
        {
            _mountGate.Release();
        }
    }

    // The cockpit-hosted endpoints as the session fan-out sees them (AC-40): each with its live loopback URL, this
    // run's auth flag, and its current enabled state (a plugin's toggle, or always on). Never touches the store, so
    // the operator's MCP-servers manager never lists them.
    public IReadOnlyList<McpServerConfig> GetServers()
    {
        // AC-2390: IsEnabled is an endpoint's own callback (a plugin's, the vault's); asked outside `_mountedLock`, so
        // one that blocks cannot hold every endpoint's tool calls and the UI thread with it.
        MountedEndpoint[] mounted;
        lock (_mountedLock)
        {
            mounted = [.. _mounted];
        }

        return
        [
            .. mounted.Select(endpoint => new McpServerConfig
            {
                Name = endpoint.Name,
                Transport = McpTransport.Http,
                Scope = McpServerScope.All,
                Url = endpoint.Url,
                // AC-1148: a NodeOnly endpoint is never offered to a session — it exists for the paired
                // controller, which does not read this list.
                Enabled = endpoint.IsEnabled() && !endpoint.NodeOnly && endpoint.Retired is null,
                CockpitHosted = true,
                Internal = endpoint.Internal,
                AlwaysMounted = endpoint.AlwaysMounted,
                ContributingPluginId = endpoint.ContributingPluginId,
            }),
        ];
    }

    // This instance's live network-node addresses (AC-790) — see ICockpitInternalMcpProvider.GetNodeAddresses.
    public IReadOnlyList<NodeEndpointAddress> GetNodeAddresses()
    {
        lock (_mountedLock)
        {
            return
            [
                .. _mounted
                    .Where(endpoint => endpoint.NodeUrl is not null)
                    .Select(endpoint => new NodeEndpointAddress(endpoint.Name, endpoint.NodeUrl!)),
            ];
        }
    }

    // AC-1148: the mount decision this host already makes, enforced at the door. Every input is read now rather
    // than captured at mount time, so a master switch flipped off or a pairing narrowed applies to the next call.
    private async ValueTask<bool> _AuthorizeAsync(string? paneId, string serverName, Func<bool> isEnabled, bool nodeOnly)
    {
        // AC-1351: a connect key is not held to a pairing's scope — a node reached by key has no pairing at all.
        var byConnectKey = McpRequestContext.CurrentNodeCaller is { ByConnectKey: true };
        var nodeScopeGranted = paneId == NodeCallerIdentity.PaneId && (byConnectKey || await NodeScopeGrantedAsync().ConfigureAwait(false));
        var allowed = McpEndpointAuthorization.Allows(paneId, serverName, isEnabled(), nodeScopeGranted, nodeOnly, _mounts);

        // A caller holds the line only after authorization and a granted node scope. Pairing holds by default;
        // a connect key holds only when it requests ownership. AC-1383: a backend API call never holds, whatever key.
        if (allowed && nodeScopeGranted && McpRequestContext.CurrentNodeCaller is { HoldsAssistant: true } holder && !McpRequestContext.IsBackendApiRequest && _services.GetService<NodeControllerPresence>() is { } presence)
        {
            // ponytail: holding keys and the pairing share one controller and inbox. Use a lease per credential
            // if multiple controllers need separate ownership.
            presence.Seen(
                byConnectKey ? holder.Label : _services.GetService<INodePairingBroker>()?.Pairing?.ControllerName ?? "the paired controller",
                holder);
        }

        return allowed;
    }

    // AC-794: an empty scope reaches no endpoint. Resolved from the service provider rather than injected — the
    // broker asks this host for its node addresses, and a constructor dependency closes that cycle. Internal so
    // the rule can be read back without an HTTPS round trip.
    internal async ValueTask<bool> NodeScopeGrantedAsync()
    {
        if (_services.GetService<INodePairingBroker>() is not { } broker)
        {
            return false;
        }

        await broker.EnsureLoadedAsync().ConfigureAwait(false);

        // AC-1292: an "all" flag is a granted scope too — without it a pairing that grants everything and ticks
        // nothing would be refused at the door before any endpoint got to answer for itself.
        return broker.Pairing is { } pairing
            && (pairing.AllowAllProfiles
                || pairing.AllowAllProjects
                || pairing.AllowedProfileLabels.Count > 0
                || pairing.AllowedProjectIds.Count > 0);
    }

    // AC-1351: every node-listener tool call into the audit, except the three list reads the controller polls every 20 s.
    private async Task _AuditNodeCallAsync(bool nodeOnly, string tool, CallToolResult result)
    {
        if (!nodeOnly
            || McpRequestContext.CurrentNodeCaller is not { } caller
            || tool.StartsWith("list_node_", StringComparison.Ordinal)
            || _services.GetService<NodeAccessAuditLog>() is not { } audit)
        {
            return;
        }

        var outcome = result.IsError == true ? "tool error" : "called";
        await audit.RecordAsync(NodeAccessAuditEntry.By(caller, DateTimeOffset.UtcNow, tool, outcome)).ConfigureAwait(false);
    }

    // AC-1288: see MountAsync. Set while the mount gate is held, read from the UI thread — a reference
    // assignment, and the Servers page reads it after the mount it belongs to has long finished.
    public string? NodeListenerError { get; private set; }

    // Probed rather than caught, so a held port costs the network listener and not the endpoint: by the time
    // Kestrel refuses, the loopback listener it shares is gone with it.

    // ponytail: a probe, so the port can still be taken in the window between — that run then fails as it did
    // before this, in the log. Bind the two listeners separately if that window ever matters.
    private string? _NodeListenerUnavailable(int port)
    {
        try
        {
            var probe = new System.Net.Sockets.TcpListener(_nodeListenAddress, port);
            probe.Start();
            probe.Stop();

            return null;
        }
        // Every socket refusal costs the network listener, but only one of them is the port being taken — a
        // privileged port answers with a permission error, and reading that as "another Cockpit has it" sends the
        // operator after a cockpit that is not running.
        catch (System.Net.Sockets.SocketException exception)
        {
            var reason = exception.SocketErrorCode == System.Net.Sockets.SocketError.AddressAlreadyInUse
                ? $"port {port} is already in use, most likely by another Cockpit on this machine"
                : $"port {port} could not be opened ({exception.Message.TrimEnd('.')})";

            return $"Not listening on the network: {reason}. Change NodeEndpoint.Port in cockpit.json and restart.";
        }
    }

    private string? _GetReachableAddress()
    {
        if (!_nodeReachableAddressResolved)
        {
            _nodeReachableAddress = NodeReachableAddress.Resolve();
            _nodeReachableAddressResolved = true;
        }

        return _nodeReachableAddress;
    }

    private bool _IsMounted(string serverName)
    {
        lock (_mountedLock)
        {
            return _mounted.Any(endpoint => string.Equals(endpoint.Name, serverName, StringComparison.Ordinal));
        }
    }

    // The generic WithTools<TToolType>(builder, TToolType target, JsonSerializerOptions?) overload — the one that
    // registers a pre-built instance. Reached by reflection because the tools type is only known at runtime (a
    // plugin's), and the SDK exposes no non-generic "register this instance" overload for a runtime Type.
    private static void _WithToolsInstance(IMcpServerBuilder mcpBuilder, object tools) =>
        ResolveWithToolsGeneric(typeof(McpServerBuilderExtensions)).MakeGenericMethod(tools.GetType()).Invoke(null, [mcpBuilder, tools, null]);

    internal static MethodInfo ResolveWithToolsGeneric(Type extensionsType)
    {
        var methods = extensionsType.GetMethods();
        var matches = methods.Where(method => method.Name == "WithTools"
                && method.IsGenericMethodDefinition
                && method.GetParameters() is { Length: 3 } parameters
                && parameters[1].ParameterType.IsGenericMethodParameter)
            .ToArray();
        if (matches.Length == 1)
        {
            return matches[0];
        }

        var overloads = methods.Where(method => method.Name == "WithTools")
            .Select(method => $"{method.Name}({string.Join(", ", method.GetParameters().Select(parameter => parameter.ParameterType.Name))})")
            .DefaultIfEmpty("none");
        throw new InvalidOperationException($"Could not resolve the generic WithTools(builder, target, options) overload in {extensionsType.FullName}. Found WithTools overloads: {string.Join("; ", overloads)}.");
    }

    // Turns a marshalling failure (a missing required argument, or one that will not deserialize) into a tool
    // result the calling agent can act on (AC-1028). The parameter list comes from the tool's own advertised
    // schema, not a hand-maintained list, so it can never drift from what the tool actually accepts.
    private static CallToolResult _ToolArgumentErrorResult(RequestContext<CallToolRequestParams> context, Exception exception)
    {
        var parameters = _ExpectedParameterNames(context.MatchedPrimitive);
        var message = parameters.Count > 0
            ? $"{context.Params.Name}: {exception.Message} Expected parameters: {string.Join(", ", parameters)}."
            : $"{context.Params.Name}: {exception.Message}";

        return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = message }] };
    }

    private static CallToolResult _UnknownToolArgumentsResult(string toolName, IReadOnlyList<string> parameters, IReadOnlyList<string> expectedParameters) =>
        new()
        {
            IsError = true,
            Content = [new TextContentBlock
            {
                Text = $"{toolName}: {string.Join(" ", parameters.Select(parameter => _UnknownParameterMessage(parameter, expectedParameters)))}",
            }],
        };

    private static string _UnknownParameterMessage(string parameter, IReadOnlyList<string> expectedParameters)
    {
        var suggestion = expectedParameters.FirstOrDefault(candidate => parameter.StartsWith(candidate, StringComparison.OrdinalIgnoreCase));
        return suggestion is null
            ? $"Unknown parameter '{parameter}'."
            : $"Unknown parameter '{parameter}'; did you mean '{suggestion}'?";
    }

    // AC-1138: the same `ok`/`error` shape the tools themselves answer in, plus the code an agent branches on.
    private static CallToolResult _UiUnavailableResult(UiUnavailableException exception)
    {
        var payload = JsonSerializer.Serialize(
            new { ok = false, code = UiUnavailableException.Code, error = exception.Message });

        return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = payload }] };
    }

    private static CallToolResult _UiOutcomeUnknownResult(UiOutcomeUnknownException exception)
    {
        var payload = JsonSerializer.Serialize(
            new { ok = false, code = UiOutcomeUnknownException.Code, error = exception.Message });

        return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = payload }] };
    }

    private static IReadOnlyList<string> _ExpectedParameterNames(IMcpServerPrimitive? primitive) =>
        primitive is McpServerTool tool
            ? _SchemaParameterNames(tool.ProtocolTool.InputSchema) ?? []
            : [];

    // Suggestion matching is deliberately prefix-only: it fixes profileLabel → profile without pretending to be fuzzy search.
    internal static IReadOnlyList<string>? UnknownParameterNames(JsonElement inputSchema, IEnumerable<string> parameters)
    {
        var expectedParameters = _SchemaParameterNames(inputSchema);
        if (expectedParameters is null)
        {
            return null;
        }

        return [.. parameters.Where(parameter => !expectedParameters.Contains(parameter, StringComparer.Ordinal))];
    }

    private static IReadOnlyList<string>? _SchemaParameterNames(JsonElement inputSchema) =>
        inputSchema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object
            ? [.. properties.EnumerateObject().Select(property => property.Name)]
            : null;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var app in _apps)
        {
            await app.StopAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _mountGate.Dispose();

        // The certificate is not disposed here: it is a shared singleton this machine's identity lives in, and
        // the pairing host holds the same instance.
        foreach (var app in _apps)
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    private sealed record MountedEndpoint(string Name, string Url, Func<bool> IsEnabled, bool Internal, bool AlwaysMounted = false, string? NodeUrl = null, bool NodeOnly = false, WebApplication App = null!)
    {
        public string? Retired { get; set; }
        public string? ContributingPluginId { get; init; }
    }
}
