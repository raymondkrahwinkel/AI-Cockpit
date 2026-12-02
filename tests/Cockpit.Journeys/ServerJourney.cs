using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Cockpit.App.Services;
using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Abstractions.Notifications;
using Cockpit.Core.Abstractions.Plugins;
using Cockpit.Core.Abstractions.Profiles;
using Cockpit.Core.Abstractions.Secrets;
using Cockpit.Core.Abstractions.Workspaces;
using Cockpit.Core.Configuration;
using Cockpit.Core.Mcp;
using Cockpit.Core.Notifications;
using Cockpit.Core.Profiles;
using Cockpit.Core.Plugins;
using Cockpit.Core.Secrets;
using Cockpit.Core.Workspaces;
using Cockpit.Infrastructure.BackendApi;
using Cockpit.Infrastructure.Hosting;
using Cockpit.Infrastructure.Mcp;
using Cockpit.Infrastructure.Plugins;

namespace Cockpit.Journeys;

// J8, the server as a container runs it: Cockpit.Server as a process of its own on a fresh state root, reached with a
// connect key, its sessions from the echo fixture plugin. An encrypted state is refused before anything starts.
[Collection(JourneyCollection.Alone)]
public sealed class ServerJourney
{
    private const string RunningLine = "Cockpit.Server running; UI assemblies loaded: ";

    // While this file exists the EchoSignIn profile reads as signed in.
    internal const string SignedInFile = "echo-signed-in";

    // The Discord lines for that profile. Other profiles may alarm too: the Claude plugin's cached check reads a
    // profile without credentials as expired a poll after it first guessed it signed in.
    private const string Expired = "The sign-in of profile 'EchoSignIn'";

    private const string Restored = "Profile 'EchoSignIn' on";

    private const string NeverSignedIn = "EchoNeverSignedIn";

    // The session lines, as the desktop words them.
    private const string NeedsAttention = "** — Needs attention";

    private const string Done = "** — Done";

    // What a `docker stop` waits before it kills.
    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(10);

    // AC-1357: the sign-in poll, a second here instead of five minutes, so three polls fit in a few seconds.
    private static readonly TimeSpan LoginCheckInterval = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task TheServer_RefusesAnEncryptedState_AndStartsOnAPlainOne_RunsAnSdkSession_RunsATtyDefaultProfileAsSdk_AlarmsOnceOnAnExpiredSignIn_AnswersHealthzWithoutAKey_AndStopsOnSigterm()
    {
        var serverDirectory = _Metadata("CockpitServerDirectory");
        var depotBundle = Path.Combine(serverDirectory, "bundled-plugins", "depot");
        Assert.True(File.Exists(Path.Combine(depotBundle, "Cockpit.Plugin.Depot.dll")));
        Assert.True(File.Exists(Path.Combine(depotBundle, "Cockpit.Plugin.Depot.UI.dll")));
        Assert.Empty(Directory.EnumerateFiles(serverDirectory, "Avalonia*.dll", SearchOption.AllDirectories).Select(Path.GetFileName));

        var root = Directory.CreateTempSubdirectory("journey-server-").FullName;
        var encryptedRoot = Path.Combine(root, "encrypted");
        var encryptedStateRoot = Path.Combine(root, "encrypted-state");
        var stateRoot = Path.Combine(root, "state");
        Directory.CreateDirectory(encryptedRoot);
        var key = "ck_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        await using var discord = await _FakeDiscordAsync();
        await _PrepareStateRootAsync(encryptedStateRoot, 0, encryptedRoot, discord.Url, encrypted: true);
        var (fingerprint, controllerKey, healthKey) = await _PrepareStateRootAsync(stateRoot, 0, root, discord.Url);
        var keyFile = _Secret(root, "connect-key", key);
        string[] secrets = [key, controllerKey, healthKey];
        Process? server = null;
        try
        {
            var refusedRun = _RunServer(serverDirectory, encryptedStateRoot, keyFile);
            server = refusedRun.Process;
            await refusedRun.WaitForExitAsync(Until.Ceiling);
            Assert.NotEqual(0, refusedRun.Process.ExitCode);
            Assert.Contains("this state has encrypted credentials, and the server does not support encryption", refusedRun.Output, StringComparison.Ordinal);
            Assert.DoesNotContain(RunningLine, refusedRun.Output, StringComparison.Ordinal);
            _AssertCarriesNoSecret(refusedRun, secrets);
            server.Dispose();
            server = null;

            var run = _RunServer(
                serverDirectory,
                stateRoot,
                keyFile,
                new Dictionary<string, string> { ["COCKPIT_UNLOCK_PASSWORD_FILE"] = Path.Combine(root, "legacy-unlock") });
            server = run.Process;
            Assert.Equal($"{RunningLine}none.", await run.WaitForRunningAsync());
            Assert.Contains("COCKPIT_UNLOCK_PASSWORD_FILE is ignored", run.Output, StringComparison.Ordinal);

            using var admin = new BackendApiClient(new Uri($"https://127.0.0.1:{_McpPort(run.Output)}/"), key, fingerprint, TimeProvider.System);
            using var timeout = new CancellationTokenSource(Until.Ceiling);
            var remoteProfiles = new RemoteServerProfiles(admin);
            var profileServices = new ServerProfileServices("server", remoteProfiles);
            await profileServices.PrepareAsync(timeout.Token);
            var editor = profileServices.CreateEditor();
            await editor.LoadAsync();
            var ttyProfile = Assert.Single(editor.Profiles, profile => profile.Label == "EchoTty");
            Assert.False(ttyProfile.HasTtyProvider);
            Assert.True(ttyProfile.ShowsTtyFallbackMessage);
            await _WaitForProfileSignInAsync(admin, NeverSignedIn, "notSignedIn", timeout.Token);
            Assert.Equal(0, discord.Count($"profile '{NeverSignedIn}'"));
            // AC-1524: the profile that defaults to TTY runs as the SDK session a host without a terminal can make.
            var started = await admin.SendAsync<JsonObject>(HttpMethod.Post, "api/v1/sessions", new { profile = "EchoTty", prompt = "hello" });
            var paneId = started["paneId"]?.GetValue<string>() ?? "";
            var answer = await admin.StreamEventsAsync(0, timeout.Token)
                .FirstAsync(evt => evt.Kind == "row" && evt.Data.GetRawText().Contains(paneId, StringComparison.Ordinal) && evt.Data.GetRawText().Contains("echo: hello", StringComparison.Ordinal), timeout.Token);
            var cli = int.Parse(Regex.Match(answer.Data.GetRawText(), @"\(cli (\d+)\)").Groups[1].Value);

            Assert.True(await editor.PersistAsync());
            var savedTtyProfile = Assert.Single(await remoteProfiles.ListAsync(timeout.Token), profile => profile.Label == "EchoTty");
            Assert.Equal(ProfileSessionKind.Sdk, savedTtyProfile.Full?.DefaultKind);

            // AC-1467: the finished hello session is said once, and a session stopped on a permission once too.
            await admin.SendAsync<JsonObject>(HttpMethod.Post, "api/v1/sessions", new { profile = "Echo", prompt = "ask" });
            await discord.WaitForAsync(NeedsAttention, 1, timeout.Token);
            await discord.WaitForAsync(Done, 1, timeout.Token);
            Assert.Equal((1, 1), (discord.Count(NeedsAttention), discord.Count(Done)));

            // AC-1357: a sign-in that expires is said once, to Discord and to the controller; three more polls stay
            // quiet, and its return is said once too. A controller key's first call makes it the controller.
            await using var controller = await _ControllerAsync(_McpPort(run.Output), controllerKey, fingerprint);
            var initialInbox = await _ReadNodeInboxAsync(controller);
            Assert.DoesNotContain(initialInbox, message => message.Kind == "login-expired" && message.Body.Contains($"'{NeverSignedIn}'", StringComparison.Ordinal));
            File.Delete(Path.Combine(root, SignedInFile));
            await discord.WaitForAsync(Expired, 1, timeout.Token);
            var expired = await _ProfileHealthAsync(admin, "EchoSignIn", timeout.Token);
            Assert.Equal("expired", expired["signIn"]?.GetValue<string>());
            var expiredSince = expired["expiredSince"]?.ToJsonString();
            await Task.Delay(3 * LoginCheckInterval, timeout.Token);
            Assert.Equal(1, discord.Count(Expired));
            var stillExpired = await _ProfileHealthAsync(admin, "EchoSignIn", timeout.Token);
            Assert.Equal("expired", stillExpired["signIn"]?.GetValue<string>());
            Assert.Equal(expiredSince, stillExpired["expiredSince"]?.ToJsonString());
            var signIn = await admin.SendAsync<JsonObject>(HttpMethod.Post, "api/v1/profiles/EchoSignIn/sign-in", null, timeout.Token);
            var flowId = Assert.IsType<string>(signIn["flowId"]?.GetValue<string>());
            await admin.SendAsync<JsonObject>(HttpMethod.Post, $"api/v1/profiles/EchoSignIn/sign-in/{flowId}/input", new { text = "restore" }, timeout.Token);
            using var signInTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _WaitForProfileSignInAsync(admin, "EchoSignIn", "signedIn", signInTimeout.Token);
            await discord.WaitForAsync(Restored, 1, timeout.Token);
            Assert.Equal(1, discord.Count(Expired));
            var inbox = await _ReadNodeInboxAsync(controller);
            Assert.Equal(1, inbox.Count(message => message.Kind == "login-expired" && message.Body.Contains("'EchoSignIn'", StringComparison.Ordinal)));
            Assert.Equal(1, inbox.Count(message => message.Kind == "login-restored" && message.Body.Contains("'EchoSignIn'", StringComparison.Ordinal)));

            // AC-1471: an operate key sees the scheduled flow, starts it through its health action, and then sees the
            // completed run through the same real API. The flow has no manual trigger.
            using var operate = new BackendApiClient(new Uri($"https://127.0.0.1:{_McpPort(run.Output)}/"), healthKey, fingerprint, TimeProvider.System);
            var beforeRun = _WorkflowRunRow(await operate.GetAsync<JsonObject>("api/v1/health", timeout.Token));
            Assert.Equal("Journey scheduled · Not run · Never", beforeRun["label"]?.GetValue<string>());
            var actionId = Assert.IsType<string>(beforeRun["actionId"]?.GetValue<string>());
            var action = await operate.SendAsync<JsonObject>(
                HttpMethod.Post,
                $"api/v1/health/workflows-runs/actions/{actionId}",
                null,
                timeout.Token);
            Assert.True(action["succeeded"]?.GetValue<bool>());

            JsonObject? afterRun = null;
            while (afterRun is null)
            {
                var candidate = _WorkflowRunRow(await operate.GetAsync<JsonObject>("api/v1/health", timeout.Token));
                if (candidate["label"]?.GetValue<string>().StartsWith("Journey scheduled · Done ·", StringComparison.Ordinal) == true)
                {
                    afterRun = candidate;
                    continue;
                }

                await Task.Delay(50, timeout.Token);
            }

            Assert.NotNull(afterRun["at"]);

            // AC-1466: Docker's probe needs no key and hears only that the plugin engines hold; the API does not
            // answer without one. Last before the stop, so this refusal counts toward no lockout a step above meets.
            using var anonymous = new HttpClient(new SocketsHttpHandler { SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true } });
            var node = $"https://127.0.0.1:{_McpPort(run.Output)}";
            using var health = await anonymous.GetAsync($"{node}/healthz", timeout.Token);
            Assert.Equal(
                (HttpStatusCode.OK, """{"status":"healthy","sections":[{"name":"schedules-engine","healthy":true},{"name":"workflows-scheduler","healthy":true},{"name":"workflows-runs","healthy":true}]}"""),
                (health.StatusCode, await health.Content.ReadAsStringAsync(timeout.Token)));
            using var whoami = await anonymous.GetAsync($"{node}/api/v1/whoami", timeout.Token);
            Assert.Equal(HttpStatusCode.Unauthorized, whoami.StatusCode);

            // SIGTERM has no Windows counterpart a test can send to another process; there the cleanup below ends it.
            if (!OperatingSystem.IsWindows())
            {
                var clock = Stopwatch.StartNew();
                using (var signal = Process.Start("kill", ["-TERM", server.Id.ToString()]) ?? throw new InvalidOperationException("kill did not start."))
                {
                    await signal.WaitForExitAsync();
                }

                await run.WaitForExitAsync(StopGrace);
                Assert.True(clock.Elapsed < StopGrace, $"The stop took {clock.Elapsed}.");
                Assert.Equal(0, server.ExitCode);
                Assert.Contains("Cockpit.Server stopped.", run.Output, StringComparison.Ordinal);
                Assert.False(_IsRunning(cli), $"The session's process {cli} outlived the server.");
            }

            _AssertCarriesNoSecret(run, secrets);
        }
        finally
        {
            if (server is { HasExited: false })
            {
                server.Kill(entireProcessTree: true);
            }

            server?.Dispose();
            JourneyHost.RemoveStateRoot(root);
        }
    }

    // What the operator set up before: a desk, SDK and TTY profiles, the node door on `port`, plain credentials,
    // Discord at `webhookUrl`, a controller key and the echo plugin. Written by the backend's own stores, in-process;
    // returns the node's fingerprint and the controller key.
    internal static async Task<(string Fingerprint, string ControllerKey, string HealthKey)> _PrepareStateRootAsync(
        string stateRoot, int port, string root, string webhookUrl, bool withTtyProfile = true,
        PluginStoreConfig? pluginStore = null, bool encrypted = false, bool withEchoPlugin = true,
        bool withGitStatus = false, bool withBrowserPlugin = false)
    {
        var previous = Environment.GetEnvironmentVariable(CockpitBuild.StateRootVariable);
        Environment.SetEnvironmentVariable(CockpitBuild.StateRootVariable, stateRoot);

        // AC-1456: the key holder is process-wide; one left unlocked by an earlier preparation would encrypt with its key.
        SecretKeyHolder.Shared.Lock();
        try
        {
            var backend = CockpitBackend.Build(NullLoggerFactory.Instance);
            await using var services = backend.Services;
            var desk = Workspace.Create("Sessions", WorkspaceType.Sessions);
            await services.GetRequiredService<IWorkspaceSettingsStore>().SaveAsync(new WorkspaceSettings { Workspaces = [desk], ActiveWorkspaceId = desk.Id });
            await services.GetRequiredService<ISessionProfileStore>().SaveAsync(
            [
                new SessionProfile("Echo", new PluginProviderConfig("echo-provider.echo", "{}")) { DefaultKind = ProfileSessionKind.Sdk },
                .. withTtyProfile ? [new SessionProfile("EchoTty", new PluginProviderConfig("echo-provider.echo", "{}")) { DefaultKind = ProfileSessionKind.Tty }] : Array.Empty<SessionProfile>(),
                new SessionProfile("EchoSignIn", new PluginProviderConfig("echo-provider.echo", new JsonObject { ["signedInFile"] = Path.Combine(root, SignedInFile) }.ToJsonString())) { DefaultKind = ProfileSessionKind.Sdk },
                new SessionProfile(NeverSignedIn, new PluginProviderConfig("echo-provider.echo", new JsonObject { ["signedInFile"] = Path.Combine(root, "echo-never-signed-in") }.ToJsonString())) { DefaultKind = ProfileSessionKind.Sdk },
            ]);
            File.WriteAllText(Path.Combine(root, SignedInFile), "");
            await services.GetRequiredService<INotificationSettingsStore>().SaveAsync(new NotificationSettings { DiscordEnabled = true, WebhookUrl = webhookUrl, LoginCheckInterval = LoginCheckInterval });
            await services.GetRequiredService<INodeEndpointSettingsStore>().SaveAsync(new NodeEndpointSettings { Enabled = true, SharedSecret = Guid.NewGuid().ToString("N"), Port = port });
            if (pluginStore is not null)
            {
                await services.GetRequiredService<IPluginStoreConfigStore>().AddAsync(pluginStore);
            }

            if (encrypted)
            {
                await services.GetRequiredService<ISecretProtectionService>().EnableAsync(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)));
            }

            // AC-1525: without the echo plugin, a journey installs it from its store.
            // The app no longer ships git-status, so a journey that wants its settings view on the server asks for it.
            var serverPlugins = new[]
                {
                    ("echo-provider", "EchoProviderDirectory", withEchoPlugin),
                    ("git-status", "GitStatusDirectory", withGitStatus),
                    ("workflows", "WorkflowsDirectory", true),
                    ("browser", "BrowserDirectory", withBrowserPlugin),
                }
                .Where(plugin => plugin.Item3)
                .Select(plugin => (plugin.Item1, plugin.Item2))
                .ToArray();
            foreach (var (id, directory) in serverPlugins)
            {
                var plugin = Directory.CreateDirectory(Path.Combine(root, "bundled", id)).FullName;
                foreach (var file in Directory.EnumerateFiles(_Metadata(directory)))
                {
                    File.Copy(file, Path.Combine(plugin, Path.GetFileName(file)));
                }
            }

            Assert.Equal(serverPlugins.Select(plugin => plugin.Item1).Order(), (await new BundledPluginInstaller().InstallAsync(Path.Combine(root, "bundled"), PluginBootstrap.PluginsRoot)).Order());

            // AC-1712: a Playwright MCP in the registry for the browser plugin to recognise; the echo fixture never starts it.
            if (withBrowserPlugin)
            {
                await services.GetRequiredService<IMcpServerStore>().SaveAsync(
                [
                    new McpServerConfig { Id = McpServerIdentity.NewId(), Name = "playwright", Transport = McpTransport.Stdio, Command = "npx", Args = ["-y", "@playwright/mcp@latest"] },
                ]);
            }
            await services.GetRequiredService<IPluginRegistrationStore>().SaveDataAsync(
                "workflows",
                new Dictionary<string, string> { ["workflows"] = JsonSerializer.Serialize(_ScheduledWorkflowJson()) });
            var issuer = new NodeCaller("journey", "", ConnectKeyCapability.Admin, "127.0.0.1", CancellationToken.None, IssuedToOwner: true);
            var controllerKey = await services.GetRequiredService<ConnectKeyVerifier>().IssueAsync("controller", ConnectKeyCapability.Admin, 1, issuer, holdsAssistant: true, issuedToOwner: true);
            var healthKey = await services.GetRequiredService<ConnectKeyVerifier>().IssueAsync("health", ConnectKeyCapability.Operate, 1, issuer);
            return (services.GetRequiredService<NodeSelfSignedCertificate>().Fingerprint, controllerKey.Secret, healthKey.Secret);
        }
        finally
        {
            SecretKeyHolder.Shared.Lock();
            Environment.SetEnvironmentVariable(CockpitBuild.StateRootVariable, previous);
        }
    }

    private static string _ScheduledWorkflowJson() => new JsonArray
    {
        new JsonObject
        {
            ["Id"] = "journey-scheduled",
            ["Name"] = "Journey scheduled",
            ["IsActive"] = true,
            ["Nodes"] = new JsonArray
            {
                new JsonObject
                {
                    ["Id"] = "schedule",
                    ["TypeId"] = "cockpit.schedule",
                    ["Name"] = "Schedule",
                    ["Parameters"] = new JsonObject { ["When"] = "once 2099-01-01 00:00", ["Time zone"] = "UTC" },
                },
                new JsonObject
                {
                    ["Id"] = "notify",
                    ["TypeId"] = "cockpit.notify",
                    ["Name"] = "Notify",
                    ["Parameters"] = new JsonObject { ["Message"] = "Journey run now" },
                },
            },
            ["Connections"] = new JsonArray
            {
                new JsonObject { ["FromNodeId"] = "schedule", ["FromOutput"] = 0, ["ToNodeId"] = "notify" },
            },
        },
    }.ToJsonString();

    private static JsonObject _WorkflowRunRow(JsonObject health)
    {
        var sections = Assert.IsType<JsonArray>(health["sections"]);
        var section = Assert.IsType<JsonObject>(sections.Single(candidate =>
            candidate?["name"]?.GetValue<string>() == "workflows-runs"));
        var rows = Assert.IsType<JsonArray>(section["rows"]);
        return Assert.IsType<JsonObject>(rows.Single(candidate =>
            candidate?["actionId"] is not null
            && candidate?["label"]?.GetValue<string>().StartsWith("Journey scheduled ·", StringComparison.Ordinal) == true));
    }

    private static async Task _WaitForProfileSignInAsync(BackendApiClient client, string label, string signIn, CancellationToken cancellationToken)
    {
        while (true)
        {
            var profile = await _ProfileHealthAsync(client, label, cancellationToken);
            if (profile["signIn"]?.GetValue<string>() == signIn)
            {
                return;
            }

            await Task.Delay(50, cancellationToken);
        }
    }

    private static async Task<JsonObject> _ProfileHealthAsync(BackendApiClient client, string label, CancellationToken cancellationToken)
    {
        var health = await client.GetAsync<JsonObject>("api/v1/health", cancellationToken);
        var profiles = Assert.IsType<JsonArray>(health["profiles"]);
        return Assert.IsType<JsonObject>(profiles.Single(candidate => candidate?["label"]?.GetValue<string>() == label));
    }

    // A controller as NodeSessionsClient opens one: the node's certificate pinned, the key as its bearer.
    private static async Task<McpClient> _ControllerAsync(int port, string key, string fingerprint)
    {
        var url = $"https://127.0.0.1:{port}/mcp";
        var server = new McpServerConfig { Name = "journey-controller", Transport = McpTransport.Http, Url = url, PinnedCertificateFingerprint = fingerprint };
        return await McpClient.CreateAsync(NodeCertificatePin.TransportFor(server, new HttpClientTransportOptions
        {
            Endpoint = new Uri(url),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {key}" },
        }));
    }

    // What waits in the controller's inbox on the node, read from the start.
    private static async Task<List<(string Kind, string Body)>> _ReadNodeInboxAsync(McpClient controller)
    {
        var result = await controller.CallToolAsync("read_node_inbox", new Dictionary<string, object?>());
        var answer = JsonNode.Parse(string.Join("\n", result.Content.OfType<TextContentBlock>().Select(block => block.Text)));
        Assert.True(answer?["ok"]?.GetValue<bool>(), answer?.ToJsonString());
        return answer?["messages"]?.AsArray().Select(message => (message?["kind"]?.GetValue<string>() ?? "", message?["body"]?.GetValue<string>() ?? "")).ToList() ?? [];
    }

    // Discord as the server reaches it: a webhook on loopback that keeps every post.
    private static async Task<FakeDiscord> _FakeDiscordAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var discord = new FakeDiscord(app);
        app.MapPost("/webhook", async (HttpRequest request) =>
        {
            using var reader = new StreamReader(request.Body);
            discord.Add(JsonNode.Parse(await reader.ReadToEndAsync())?["content"]?.GetValue<string>() ?? "");
            return Results.NoContent();
        });
        await app.StartAsync();
        return discord;
    }

    internal static ServerRun _RunServer(string serverDirectory, string stateRoot, string keyFile, IReadOnlyDictionary<string, string>? environment = null)
    {
        var start = new ProcessStartInfo(Path.Combine(serverDirectory, OperatingSystem.IsWindows() ? "Cockpit.Server.exe" : "Cockpit.Server"))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = serverDirectory,
        };
        start.Environment[CockpitBuild.StateRootVariable] = stateRoot;
        start.Environment[ConnectKeyVerifier.BootstrapFileVariable] = keyFile;
        start.Environment["COCKPIT_NODE_LISTEN_ADDRESS"] = "127.0.0.1";
        foreach (var (name, value) in environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }
        var run = new ServerRun(new Process { StartInfo = start, EnableRaisingEvents = true });
        run.Process.Start();
        run.Process.BeginOutputReadLine();
        run.Process.BeginErrorReadLine();
        return run;
    }

    // Redaction is a second layer; without this, a later log line with a raw secret stays green. The message names none.
    private static void _AssertCarriesNoSecret(ServerRun run, string[] secrets) =>
        Assert.False(secrets.Any(secret => run.Output.Contains(secret, StringComparison.Ordinal)), "The server's output carries the unlock password or the connect key.");

    internal static string _Secret(string root, string name, string value)
    {
        var path = Path.Combine(root, name);
        File.WriteAllText(path, value);
        return path;
    }

    internal static int _McpPort(string output)
    {
        var match = Regex.Match(output, @"Now listening on: https://127\.0\.0\.1:(\d+)");
        return match.Success
            ? int.Parse(match.Groups[1].Value)
            : throw new InvalidOperationException($"Cockpit.Server did not report its node listener:\n{output}");
    }

    private static bool _IsRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    internal static string _Metadata(string key) =>
        typeof(ServerJourney).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == key).Value
        ?? throw new InvalidOperationException($"The journeys were built without {key}.");

    private sealed class FakeDiscord(WebApplication app) : IAsyncDisposable
    {
        private readonly List<string> _posts = [];

        public string Url => $"{app.Urls.First()}/webhook";

        public IReadOnlyList<string> Posts
        {
            get
            {
                lock (_posts)
                {
                    return [.. _posts];
                }
            }
        }

        public void Add(string post)
        {
            lock (_posts)
            {
                _posts.Add(post);
            }
        }

        public int Count(string text) => Posts.Count(post => post.Contains(text, StringComparison.Ordinal));

        public async Task WaitForAsync(string text, int count, CancellationToken cancellationToken)
        {
            while (Count(text) < count)
            {
                await Task.Delay(100, cancellationToken);
            }
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    internal sealed class ServerRun
    {
        private readonly List<string> _lines = [];
        private readonly TaskCompletionSource<string> _running = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ServerRun(Process process)
        {
            Process = process;
            process.OutputDataReceived += (_, line) => _Collect(line.Data);
            process.ErrorDataReceived += (_, line) => _Collect(line.Data);
            process.Exited += (_, _) => _exited.TrySetResult();
        }

        public Process Process { get; }

        public string Output
        {
            get
            {
                lock (_lines)
                {
                    return string.Join("\n", _lines);
                }
            }
        }

        public async Task<string> WaitForRunningAsync()
        {
            Task completed;
            try
            {
                completed = await Task.WhenAny(_running.Task, _exited.Task).WaitAsync(Until.Ceiling);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException(_Describe("Cockpit.Server did not report readiness"));
            }

            if (completed == _exited.Task || Process.HasExited)
            {
                throw new InvalidOperationException(_Describe("Cockpit.Server exited before it was ready"));
            }

            return await _running.Task;
        }

        public async Task WaitForExitAsync(TimeSpan timeout)
        {
            using var deadline = new CancellationTokenSource(timeout);
            try
            {
                await Process.WaitForExitAsync(deadline.Token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                throw new TimeoutException(_Describe("Cockpit.Server did not finish stopping"));
            }
        }

        private string _Describe(string reason)
        {
            var status = Process.HasExited ? $"exited with code {Process.ExitCode}" : "still running";
            var output = Regex.Replace(Output, @"ck_[A-Za-z0-9_-]{32,}", "[redacted]");
            return $"{reason} (PID {Process.Id}, {status}). Console:\n{output}";
        }

        private void _Collect(string? line)
        {
            if (line is null)
            {
                return;
            }

            lock (_lines)
            {
                _lines.Add(line);
            }

            var at = line.IndexOf(RunningLine, StringComparison.Ordinal);
            if (at >= 0)
            {
                _running.TrySetResult(line[at..]);
            }
        }
    }
}
