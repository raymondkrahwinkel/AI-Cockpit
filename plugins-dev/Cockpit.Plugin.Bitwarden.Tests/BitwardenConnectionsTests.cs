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

        // A record stored before the server setting has no server: nothing about bws's server changes. US, EU and an own address go into the plugin's bws profile.
        Assert.Null(legacy.Server);
        Assert.Null(BitwardenCli.ServerUrl(legacy.Server));
        Assert.Equal("https://vault.bitwarden.com", BitwardenCli.ServerUrl("US"));
        Assert.Equal("https://vault.bitwarden.eu", BitwardenCli.ServerUrl(" EU "));
        Assert.Equal("https://bw.example.test/", BitwardenCli.ServerUrl("https://bw.example.test"));
        Assert.Equal("https://bw.example.test/", BitwardenCli.ServerUrl("HTTPS://BW.Example.test"));

        // A Warning before the Error block must not decide the classification; only the block counts.
        var warned = BitwardenCli.Classify("Warning: token cache is stale\nError:\n\nCaused by:\n    0: [401 Unauthorized]\n");
        Assert.Equal("token invalid (check the server: US or EU)", warned.Reason);
        Assert.Equal("token invalid (check the server: US or EU): [401 Unauthorized]", warned.Shown);

        // The plugin's bws profile keeps state_opt_out and state_dir of the operator's existing bws config.
        var config = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".cfg");
        var previous = Environment.GetEnvironmentVariable("BWS_CONFIG_FILE");
        try
        {
            File.WriteAllText(config, "[profiles.default]\nserver_base = \"https://x.invalid\"\nstate_opt_out = true\nstate_dir = \"d\"\n[profiles.other]\nstate_opt_out = false\n");
            Environment.SetEnvironmentVariable("BWS_CONFIG_FILE", config);
            Assert.Equal(["state_opt_out = true", "state_dir = \"d\""], BitwardenCli.ExistingSettings());
        }
        finally
        {
            Environment.SetEnvironmentVariable("BWS_CONFIG_FILE", previous);
            File.Delete(config);
        }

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

        List<(Connection, IReadOnlyList<(string, string)>)> vaults =
        [
            (legacy, [("s1", "DB"), ("s2", "API"), ("s5", "Synvolution/Mail")]),
            (synvolution, [("s3", "DB"), ("s4", "Mail")]),
        ];
        Assert.Equal((legacy, "s1", (string?)null), BitwardenProvider.Locate("bws://Agents/DB", vaults));
        Assert.Equal((synvolution, "s3", (string?)null), BitwardenProvider.Locate("bws://synvolution/DB", vaults));
        Assert.Equal((synvolution, "s3", (string?)null), BitwardenProvider.Locate("bws://p-syn/DB", vaults));
        Assert.Equal((legacy, "s2", (string?)null), BitwardenProvider.Locate("bws://API", vaults));
        Assert.Contains("ambiguous", Assert.Throws<BitwardenException>(() => BitwardenProvider.Locate("bws://DB", vaults)).Reason);
        Assert.Contains("ambiguous", Assert.Throws<BitwardenException>(() => BitwardenProvider.Locate("bws://Synvolution/Mail", vaults)).Reason);

        Assert.Equal((synvolution, "New"), BitwardenProvider.CreateTarget("Synvolution/New", [legacy, synvolution]));
        Assert.Throws<BitwardenException>(() => BitwardenProvider.CreateTarget("New", [legacy, synvolution]));
    }
}
