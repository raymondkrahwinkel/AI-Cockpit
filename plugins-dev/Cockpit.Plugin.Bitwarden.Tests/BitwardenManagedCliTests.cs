using System.Net;
using Cockpit.Plugins.Abstractions.ManagedCli;

namespace Cockpit.Plugin.Bitwarden.Tests;

public sealed class BitwardenManagedCliTests
{
    // A: the host installs only what matches the plan's SHA-256, so the plan must carry the hash of exactly this asset,
    // and must refuse rather than fall back when Bitwarden's list has no line for it.
    [Fact]
    public async Task DownloadPlan_TakesOnlyTheExactAssetsChecksum_AndRefusesWithoutOne()
    {
        var platform = new ManagedCliPlatform("win32", "x64", IsMusl: false);
        const string Asset = "bws-x86_64-pc-windows-msvc-1.0.0.zip";
        var lookalikes = $"{new string('a', 64)}  bws-aarch64-pc-windows-msvc-1.0.0.zip\n{new string('b', 64)}  {Asset}.sig\n";

        var plan = await BitwardenManagedCli.BuildPlanAsync(_Http(lookalikes + $"{new string('c', 64)}  {Asset}\n"), platform, "1.0.0", CancellationToken.None);

        Assert.Equal(new string('c', 64), plan.ExpectedSha256);
        Assert.Equal($"https://github.com/bitwarden/sdk-sm/releases/download/bws-v1.0.0/{Asset}", plan.Url);
        await Assert.ThrowsAsync<InvalidOperationException>(() => BitwardenManagedCli.BuildPlanAsync(_Http(lookalikes), platform, "1.0.0", CancellationToken.None));
    }

    private static HttpClient _Http(string checksums) => new(new ChecksumHandler(checksums));

    private sealed class ChecksumHandler(string checksums) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.RequestUri?.AbsolutePath.EndsWith("bws-sha256-checksums-1.0.0.txt", StringComparison.Ordinal) == true
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(checksums) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
