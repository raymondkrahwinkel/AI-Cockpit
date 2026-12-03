using System.Text.Json;
using Connection = Cockpit.Plugin.Bitwarden.BitwardenProvider.Connection;

namespace Cockpit.Plugin.Bitwarden.Tests;

public sealed class BitwardenConnectionsTests
{
    // A: a reference that can mean secrets in two vaults must be refused, never resolved to either; the connection stored
    // before AC-2453 must keep resolving its old references.
    [Fact]
    public void OldConnectionMigrates_AndAReferenceResolvesOnlyWhenItNamesOneVault()
    {
        var legacy = Assert.Single(BitwardenProvider.ParseConnections("""{"Token":"t1","ProjectId":"p-agents","ProjectName":"Agents"}""", legacyAllowWrites: true));
        Assert.Equal(new Connection("t1", "p-agents", "Agents", "Agents", AllowWrites: true), legacy);

        // A record stored before the server setting has no server, and an empty field means the same: US.
        Assert.Null(legacy.Server);
        Assert.Equal("https://vault.bitwarden.com", BitwardenCli.ServerUrl(legacy.Server));
        Assert.Equal("https://vault.bitwarden.com", BitwardenCli.ServerUrl(" "));
        Assert.Equal("https://vault.bitwarden.com", BitwardenCli.ServerUrl("US"));
        Assert.Equal("https://vault.bitwarden.eu", BitwardenCli.ServerUrl(" EU "));
        Assert.Equal("https://bw.example.test/", BitwardenCli.ServerUrl("https://bw.example.test"));
        Assert.Equal("https://bw.example.test/", BitwardenCli.ServerUrl("HTTPS://BW.Example.test"));

        var savedServers = BitwardenProvider.ParseConnections("""
            {"Connections":[
                {"Token":"t2","ProjectId":"p-eu","Label":"EU","Server":"eu"},
                {"Token":"t3","ProjectId":"p-custom","Label":"Custom","Server":"https://bw.example.test"}
            ]}
            """, legacyAllowWrites: false);
        Assert.Collection(savedServers,
            eu => Assert.Equal("https://vault.bitwarden.eu", BitwardenCli.ServerUrl(eu.Server)),
            custom => Assert.Equal("https://bw.example.test/", BitwardenCli.ServerUrl(custom.Server)));

        // A Warning before the Error block must not decide the classification; only the block counts.
        var warned = BitwardenCli.Classify("Warning: token cache is stale\nError:\n\nCaused by:\n    0: [401 Unauthorized]\n");
        Assert.Equal("token invalid (check the server: US or EU)", warned.Reason);
        Assert.Equal("token invalid (check the server: US or EU): [401 Unauthorized]", warned.Shown);

        // Every bws call gets the plugin's own one-profile config (state_opt_out as the string "true") and no inherited server variable.
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var inherited = Environment.GetEnvironmentVariable("BWS_SERVER_URL");
        try
        {
            Environment.SetEnvironmentVariable("BWS_SERVER_URL", "https://inherited.invalid");
            var start = new System.Diagnostics.ProcessStartInfo("bws");
            BitwardenCli.Configure(start, "tok", "", directory);
            Assert.False(start.Environment.ContainsKey("BWS_SERVER_URL"));
            Assert.Equal("cockpit", start.Environment["BWS_PROFILE"]);
            Assert.Equal("[profiles.cockpit]\nserver_base = \"https://vault.bitwarden.com\"\nstate_opt_out = \"true\"\n", File.ReadAllText(start.Environment["BWS_CONFIG_FILE"]!));
            BitwardenCli.Configure(start, "tok", "EU", directory);
            Assert.Contains("https://vault.bitwarden.eu", File.ReadAllText(start.Environment["BWS_CONFIG_FILE"]!));
            Assert.Equal(2, Directory.GetFiles(directory).Length);

            // A relative or empty config folder is refused, never resolved against the working directory.
            Assert.Throws<BitwardenException>(() => BitwardenCli.Configure(start, "tok", "EU", "relative-bws"));
            Assert.False(Directory.Exists("relative-bws"));

            var blockedDirectory = Path.Combine(directory, "blocked");
            File.WriteAllText(blockedDirectory, "not a directory");
            var unavailable = Assert.Throws<BitwardenException>(() => BitwardenCli.Configure(start, "tok", "EU", blockedDirectory));
            Assert.DoesNotContain(blockedDirectory, unavailable.Shown);
            Assert.DoesNotContain("tok", unavailable.Shown);

            foreach (var server in new[] { null, "US" })
            {
                var fallback = Assert.IsType<string>(BitwardenCli.Configure(start, "tok", server, blockedDirectory));
                try
                {
                    Assert.Equal(fallback, start.Environment["BWS_CONFIG_FILE"]);
                    Assert.Contains("server_base = \"https://vault.bitwarden.com\"", File.ReadAllText(fallback));
                    Assert.Contains("state_opt_out = \"true\"", File.ReadAllText(fallback));
                    Assert.False(start.Environment.ContainsKey("BWS_SERVER_URL"));
                }
                finally
                {
                    File.Delete(fallback);
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("BWS_SERVER_URL", inherited);
            Directory.Delete(directory, recursive: true);
        }

        var endpoint = "http://127.0.0.1:49151/identity/connect/token";
        var schemeError = BitwardenCli.Classify(
            $"Error:\n\nCaused by:\n    0: error sending request for url ({endpoint})\n    1: URL scheme is not allowed\n\nLocation:\n    crates/bws/src/main.rs:401\n");
        Assert.DoesNotContain("token invalid", schemeError.Shown);
        Assert.Contains("URL scheme is not allowed", schemeError.Shown);

        var longError = BitwardenCli.Classify($"Error:\nCaused by:\n    0: {new string('x', 240)}\n    1: request failed for dummy-credential\n", "dummy-credential");
        Assert.Contains("request failed for ***", longError.Shown);
        Assert.DoesNotContain("dummy-credential", longError.Shown);
        Assert.True(longError.Shown.Length <= "bws failed: ".Length + 200);

        // bws 2.1.0 prints a bare "Error:" first; the cause on the next lines must still show, without the token.
        var denied = BitwardenCli.Classify("Error:\n\nCaused by:\n    0: Received error message from server: [403 Forbidden] for tok-123\n", "tok-123");
        Assert.Equal("write permission denied", denied.Reason);
        Assert.Equal("write permission denied: Received error message from server: [403 Forbidden] for ***", denied.Shown);

        // An own address with credentials, a query or a fragment is refused (without echoing it), so bws can never quote a secret back.
        foreach (var bad in new[] { "https://user:pw@bw.example.test", "https://bw.example.test/x?key=dummy", "https://bw.example.test/x#frag", "https://bw.example.test/x?a=b@c", "http://bw.example.test", "bw.example.test" })
        {
            var refused = Assert.Throws<BitwardenException>(() => BitwardenCli.ServerUrl(bad));
            Assert.DoesNotContain("example", refused.Shown);
        }

        Assert.Equal("http://localhost:8080/", BitwardenCli.ServerUrl("http://localhost:8080"));

        var synvolution = new Connection("t2", "p-syn", "Agents", "Synvolution");
        var stored = JsonSerializer.Serialize(new BitwardenProvider.ConnectionList([legacy, synvolution]));
        Assert.Equal([legacy, synvolution], BitwardenProvider.ParseConnections(stored, legacyAllowWrites: false));

        const string synMailId = "1b88058a-6c77-431a-b7e8-91554b924407";
        List<(Connection, IReadOnlyList<(string, string)>)> vaults =
        [
            (legacy, [("s1", "DB"), ("s2", "API"), ("s5", "Synvolution/Mail")]),
            (synvolution, [("s3", "DB"), (synMailId, "Mail")]),
        ];
        Assert.Equal((legacy, "s1", (string?)null), BitwardenProvider.Locate("bws://Agents/DB", vaults));
        Assert.Equal((synvolution, "s3", (string?)null), BitwardenProvider.Locate("bws://synvolution/DB", vaults));
        Assert.Equal((synvolution, "s3", (string?)null), BitwardenProvider.Locate("bws://p-syn/DB", vaults));
        Assert.Equal((synvolution, synMailId, (string?)null), BitwardenProvider.Locate($"bws://{synMailId}", vaults));
        Assert.Equal((synvolution, synMailId, (string?)null), BitwardenProvider.Locate($"bws://synvolution/{synMailId.ToUpperInvariant()}", vaults));
        var wrongVault = Assert.Throws<BitwardenException>(() => BitwardenProvider.Locate($"bws://Agents/{synMailId}", vaults));
        Assert.EndsWith("Searched Bitwarden connections: Agents", wrongVault.Reason);
        var missing = Assert.Throws<BitwardenException>(() => BitwardenProvider.Locate($"bws://{Guid.Empty:D}", vaults));
        Assert.EndsWith("Searched Bitwarden connections: Agents, Synvolution", missing.Reason);
        Assert.Equal((legacy, "s2", (string?)null), BitwardenProvider.Locate("bws://API", vaults));
        Assert.Contains("ambiguous", Assert.Throws<BitwardenException>(() => BitwardenProvider.Locate("bws://DB", vaults)).Reason);
        Assert.Contains("ambiguous", Assert.Throws<BitwardenException>(() => BitwardenProvider.Locate("bws://Synvolution/Mail", vaults)).Reason);

        Assert.Equal((synvolution, "New"), BitwardenProvider.CreateTarget("Synvolution/New", [legacy, synvolution]));
        Assert.Throws<BitwardenException>(() => BitwardenProvider.CreateTarget("New", [legacy, synvolution]));
    }
}
