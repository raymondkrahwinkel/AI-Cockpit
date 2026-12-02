using System.Text.Json;
using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Mcp;
using Cockpit.Core.Sessions;
using Cockpit.Core.Sessions.Permissions;
using Microsoft.Extensions.AI;
using Cockpit.Infrastructure.Mcp;
using Cockpit.Infrastructure.Plugins;
using Cockpit.Plugins.Abstractions.Projects;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Cockpit.Core.Tests.Mcp;

public partial class McpClientConnectorTests
{
    // Category E: folding and bounded gateway names must remain unique and reversible (AC-2128).
    private static void _AssertToolNameRules()
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        Assert.Equal("YouTrack__Personal", McpToolNames.Alias("YouTrack: Personal", used));
        Assert.Equal("YouTrack__Personal_2", McpToolNames.Alias("YouTrack? Personal", used));
        var names = new McpToolNames();
        var exposed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var canonical in new[]
        {
            "mcp__YouTrack__Personal__get_issue",
            "mcp__Depot__depot_krahwinkel-it_nl__get_self_registration",
            "mcp__" + new string('a', 70) + "__read",
            "mcp__" + new string('a', 70) + "__write",
        })
        {
            var gateway = names.ToGateway(canonical);
            Assert.True(gateway.Length <= 64);
            Assert.True(exposed.Add(gateway));
            Assert.Equal(canonical, names.ToCanonical(gateway));
            Assert.Equal(gateway, names.ToGateway(canonical));
        }
        var first = names.ForTool("a b", "read");
        var second = names.ForTool("a:b", "read");
        Assert.NotEqual(first, second);
        Assert.Equal(first, names.ForTool("a b", "read"));
        Assert.Equal("mcp__a_b__read", names.ToCanonical("mcp__cockpit__" + first));
        Assert.Equal("mcp__a_b__read", names.ToCanonical(first));
        Assert.Equal(first, names.InBrief("mcp__a_b__read", localTools: true));
        Assert.Equal("mcp__a_b_2__read", names.ToCanonical("mcp__cockpit__" + second));
        // AC-2433: Codex's per-tool rules match the raw MCP name, so two tools it reads alike keep theirs.
        var hyphen = names.ForTool("c-d", "read");
        var underscore = names.ForTool("c_d", "read");
        Assert.Equal("c_d__read", underscore);
        // No call name when two visible tools read alike: any name given could reach the other one.
        Assert.Null(McpToolNames.CodexName(underscore, [hyphen, underscore]));
        Assert.Null(McpToolNames.CodexName(hyphen, [hyphen, underscore]));
        Assert.Equal("c_d__read", McpToolNames.CodexName(hyphen, [hyphen]));
        Assert.Equal("Read", names.ToCanonical("Read"));
        Assert.Equal("mcp__depot__read", names.ToCanonical("mcp__depot__read"));
        var boundary = "mcp__" + new string('x', 50);
        Assert.Equal(64, names.ToGateway(boundary).Length);
        Assert.Equal("mcp__cockpit__" + boundary[5..], names.ToGateway(boundary));
    }

    // Category D: the wire contract must retain image blocks and tool metadata through the gateway.
    private static async Task _AssertGatewayContractAsync(InProcessMcpHttpServer upstream, McpClient direct)
    {
        _AssertToolNameRules();
        await _AssertBrainConnectionCacheAsync(upstream);
        await _AssertReportUnsettledWhileConnectingAsync(upstream);
        var config = new McpServerConfig { Name = "depot", Transport = McpTransport.Http, Url = upstream.Url };
        var registry = new List<McpServerConfig> { config };
        var catalog = Substitute.For<IMcpServerCatalog>();
        catalog.GetServersForProjectAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(registry);
        var keyring = new SessionMcpKeyring();
        var auth = new McpAuthKey();
        var mounts = new SessionMcpMounts();
        mounts.Bind("contract", new SessionMcpContext(null, "", null, "agent"));
        mounts.Grant("contract", ["depot"]);
        var token = keyring.TokenFor("contract");
        var provider = new McpToolProvider(catalog, Substitute.For<IMcpOAuthAuthorizer>(), Substitute.For<IMcpOAuthCoordinator>(), auth, keyring, NullLogger<McpToolProvider>.Instance, mounts: mounts);
        var directory = Path.Combine(Path.GetTempPath(), $"gateway-contract-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "cockpit.json");
            await using var gateway = new SessionMcpGatewayHost(auth, keyring, NullLoggerFactory.Instance, path, provider, mounts);
            await gateway.StartAsync(CancellationToken.None);
            await using var client = await McpClient.CreateAsync(new HttpClientTransport(new()
            {
                Endpoint = new Uri(gateway.UrlFor("contract") ?? throw new InvalidOperationException("Gateway unavailable")),
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {token}" },
            }));
            var original = Assert.Single(await direct.ListToolsAsync());
            var forwarded = Assert.Single(await client.ListToolsAsync());
            Assert.Equal("depot__contract", forwarded.Name);
            var expectedTool = JsonSerializer.SerializeToNode(original.ProtocolTool);
            var actualTool = JsonSerializer.SerializeToNode(forwarded.ProtocolTool);
            Assert.NotNull(expectedTool);
            Assert.NotNull(actualTool);
            expectedTool["name"] = forwarded.Name;
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(expectedTool, actualTool));
            var expected = await direct.CallToolAsync(original.Name);
            var actual = await client.CallToolAsync(forwarded.Name);
            Assert.True(System.Text.Json.Nodes.JsonNode.DeepEquals(JsonSerializer.SerializeToNode(expected), JsonSerializer.SerializeToNode(actual)));
            Assert.IsType<ImageContentBlock>(actual.Content[1]);
            Assert.Equal(token, keyring.CurrentToken("contract"));

            using var http = new HttpClient();
            using var initialize = new HttpRequestMessage(HttpMethod.Post, gateway.UrlFor("contract"));
            initialize.Headers.Authorization = new("Bearer", token);
            initialize.Headers.Accept.ParseAdd("application/json, text/event-stream");
            // AC-2163: termination must also work after the initialize request's context is disposed.
            initialize.Headers.ConnectionClose = true;
            initialize.Content = System.Net.Http.Json.JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "termination-contract", version = "1" } } });
            using var initialized = await http.SendAsync(initialize);
            initialized.EnsureSuccessStatusCode();
            string sessionId = initialized.Headers.GetValues("Mcp-Session-Id").Single();
            using var ready = new HttpRequestMessage(HttpMethod.Post, gateway.UrlFor("contract"));
            ready.Headers.Authorization = new("Bearer", token);
            ready.Headers.Accept.ParseAdd("application/json, text/event-stream");
            ready.Headers.Add("Mcp-Session-Id", sessionId);
            ready.Headers.Add("MCP-Protocol-Version", "2025-11-25");
            ready.Content = System.Net.Http.Json.JsonContent.Create(new { jsonrpc = "2.0", method = "notifications/initialized" });
            using var readyResponse = await http.SendAsync(ready);
            readyResponse.EnsureSuccessStatusCode();
            using var terminate = new HttpRequestMessage(HttpMethod.Delete, gateway.UrlFor("contract"));
            terminate.Headers.Authorization = new("Bearer", token);
            terminate.Headers.Add("Mcp-Session-Id", sessionId);
            terminate.Headers.Add("MCP-Protocol-Version", "2025-11-25");
            using var terminated = await http.SendAsync(terminate);
            Assert.True(terminated.IsSuccessStatusCode, $"DELETE returned {terminated.StatusCode}: {await terminated.Content.ReadAsStringAsync()}");

            // Category A: equal upstream names must retain both routing identity and their own permission class.
            await using var other = await InProcessMcpHttpServer.StartAsync<GatewayCollisionTool>();
            var second = config with { Name = "other", Url = other.Url };
            registry.Add(second);
            mounts.Grant("contract", ["depot", "other"]);
            await using var local = provider.CreateGatewaySession("contract", token, mounts.Set("contract")?.Context);
            // Category D (AC-2410): provider prompt caches need the same tool order whatever order servers mounted in.
            await local.AddServerAsync(second);
            await local.AddServerAsync(config);
            Assert.Equal(["depot__contract", "other__contract"], local.Tools.Select(tool => tool.Function.Name));
            Assert.Equal(ToolPermissionClass.ReadOnly, local.ToolClasses["mcp__depot__contract"]);
            Assert.Equal(ToolPermissionClass.Destructive, local.ToolClasses["mcp__other__contract"]);
            var routed = await local.Tools.Single(tool => tool.Function.Name == "other__contract").Function.InvokeAsync(new AIFunctionArguments());
            Assert.Contains("other-upstream", JsonSerializer.Serialize(routed));

            // Category C: revoke during a call must close its client response as well as cancel the upstream.
            await client.ListToolsAsync();
            using var callDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var pending = client.CallToolAsync("other__contract", new Dictionary<string, object?> { ["waitForRevoke"] = true },
                cancellationToken: callDeadline.Token).AsTask();
            await GatewayCollisionTool.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            keyring.Revoke("contract", token);
            await Assert.ThrowsAnyAsync<ModelContextProtocol.McpException>(async () => await pending.WaitAsync(TimeSpan.FromSeconds(2)));
            await GatewayCollisionTool.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    // Category C: while one server is still connecting, the report is not a settled (empty or partial) answer (AC-2423).
    private static async Task _AssertReportUnsettledWhileConnectingAsync(InProcessMcpHttpServer upstream)
    {
        using var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        silent.Start();
        var fast = new McpServerConfig { Name = "depot", Transport = McpTransport.Http, Url = upstream.Url };
        var slow = new McpServerConfig { Name = "slow", Transport = McpTransport.Http, Url = $"http://127.0.0.1:{((System.Net.IPEndPoint)silent.LocalEndpoint).Port}/" };
        var catalog = Substitute.For<IMcpServerCatalog>();
        catalog.GetServersForProjectAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(_ => new[] { fast, slow });
        var mounts = new SessionMcpMounts();
        mounts.Bind("unsettled", new SessionMcpContext(null, "", null, "agent"));
        mounts.Grant("unsettled", ["depot", "slow"]);
        var keyring = new SessionMcpKeyring();
        var provider = new McpToolProvider(catalog, Substitute.For<IMcpOAuthAuthorizer>(), Substitute.For<IMcpOAuthCoordinator>(),
            new McpAuthKey(), keyring, NullLogger<McpToolProvider>.Instance, mounts: mounts);
        await using var session = provider.CreateGatewaySession("unsettled", keyring.TokenFor("unsettled"), mounts.Set("unsettled")?.Context);
        _ = session.AddServerAsync(slow);
        await session.AddServerAsync(fast);
        Assert.False(mounts.ConnectionReport("unsettled")?.Settled);
    }

    // Category C: a connection report must not replace the cached upstream by dropping its brain query (AC-2310).
    private static async Task _AssertBrainConnectionCacheAsync(InProcessMcpHttpServer upstream)
    {
        var config = new McpServerConfig { Name = "depot", Transport = McpTransport.Http, Url = upstream.Url };
        var catalog = Substitute.For<IMcpServerCatalog>();
        catalog.GetServersForProjectAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(_ => new[] { config });
        var memory = new ProjectMemorySourceRegistry();
        memory.Register(new ProjectMemorySourceRegistration("depot", "Depot", "Load brain")
        {
            BrainMcpServerQuery = _ => new("depot", "brain", "krahwinkel-it/zyra"),
        });
        var mounts = new SessionMcpMounts();
        mounts.Bind("brain-cache", new SessionMcpContext(null, "", null, "agent") { Brain = "depot:krahwinkel-it/zyra" });
        mounts.Grant("brain-cache", ["depot"]);
        var keyring = new SessionMcpKeyring();
        var provider = new McpToolProvider(catalog, Substitute.For<IMcpOAuthAuthorizer>(), Substitute.For<IMcpOAuthCoordinator>(),
            new McpAuthKey(), keyring, NullLogger<McpToolProvider>.Instance, mounts: mounts, memorySources: memory);
        await using var session = provider.CreateGatewaySession("brain-cache", keyring.TokenFor("brain-cache"), mounts.Set("brain-cache")?.Context);
        var servers = await provider.GatewayServersAsync("brain-cache", CancellationToken.None);
        await session.UpdateServersAsync(servers);
        Assert.Single(session.Tools);
        catalog.ClearReceivedCalls();
        await session.UpdateServersAsync(servers);
        Assert.Empty(catalog.ReceivedCalls());
        config = config with { Url = upstream.Url + "?revision=2" };
        await session.UpdateServersAsync(await provider.GatewayServersAsync("brain-cache", CancellationToken.None));
        Assert.Single(session.Tools);
        Assert.Equal(2, catalog.ReceivedCalls().Count());
    }
}
