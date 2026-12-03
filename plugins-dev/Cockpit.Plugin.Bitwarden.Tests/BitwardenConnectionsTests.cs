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

        // A record stored before the server setting has no server: bws keeps its US default. EU and an own address become BWS_SERVER_URL.
        Assert.Null(legacy.Server);
        Assert.Null(BitwardenCli.ServerUrl(legacy.Server));
        Assert.Equal("https://vault.bitwarden.eu", BitwardenCli.ServerUrl(" EU "));
        Assert.Equal("https://bw.example.test", BitwardenCli.ServerUrl("https://bw.example.test"));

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
