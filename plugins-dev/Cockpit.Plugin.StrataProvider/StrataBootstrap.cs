using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Cockpit.Plugin.StrataProvider;

internal static class StrataBootstrap
{
    internal const string StableFeed = "https://github.com/Niko1221/Strata/releases/latest/download/strata-feed.json";
    // Strata ships this feed key in terminal/strata_control/update_keys.json.
    private const string FeedKeyId = "5d1bc23abbeffd0d";
    private const string FeedPublicKey = "KjnXZB0T1r3dmBNot8h+c4rTicRtllg1LH9fUlTw4ZY=";
    private static readonly HttpClient Downloads = new();

    internal static async Task InstallAsync(string terminal, CancellationToken cancellationToken)
    {
        byte[] manifest = await Downloads.GetByteArrayAsync(StableFeed, cancellationToken);
        byte[] signature = await Downloads.GetByteArrayAsync(StableFeed + ".sig", cancellationToken);
        VerifySignature(manifest, signature);

        using JsonDocument document = JsonDocument.Parse(manifest);
        JsonElement feed = document.RootElement;
        if (feed.GetProperty("schema_version").GetInt32() != 1 ||
            feed.GetProperty("feed").GetString() != "strata-updates" || feed.GetProperty("channel").GetString() != "stable" ||
            (feed.TryGetProperty("expires_at", out var expiry) && expiry.ValueKind != JsonValueKind.Null && expiry.GetDateTimeOffset() <= DateTimeOffset.UtcNow))
        {
            throw new InvalidOperationException("Strata's signed stable feed has an unsupported format or has expired.");
        }

        JsonElement package = feed.GetProperty("control").GetProperty("packages").EnumerateArray().Single(entry =>
            entry.GetProperty("platform").GetString() == "windows-x86_64" && entry.GetProperty("format").GetString() == "zip");
        var archiveUri = new Uri(new Uri(StableFeed), package.GetProperty("url").GetString());
        if (archiveUri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException("Strata's Control archive URL must use HTTPS.");
        }

        string parent = Path.GetDirectoryName(terminal)!;
        DirectoryInfo staging = Directory.CreateDirectory(Path.Combine(parent, $".bootstrap-{Guid.NewGuid():N}"));
        try
        {
            string archive = Path.Combine(staging.FullName, "control.zip");
            await DownloadArchiveAsync(archiveUri, archive, package.GetProperty("sha256").GetString(), cancellationToken);
            string extracted = Path.Combine(staging.FullName, "control");
            ZipFile.ExtractToDirectory(archive, extracted);
            if (!File.Exists(Path.Combine(extracted, "strata.py")) || !File.Exists(Path.Combine(extracted, "python", "python.exe")))
            {
                throw new InvalidOperationException("Strata's Control archive is missing the Terminal entry point or Python runtime.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(extracted, terminal);
        }
        finally
        {
            staging.Delete(recursive: true);
        }
    }

    private static void VerifySignature(byte[] manifest, byte[] signature)
    {
        using JsonDocument document = JsonDocument.Parse(signature);
        JsonElement envelope = document.RootElement;
        var verifier = new Ed25519Signer();
        verifier.Init(false, new Ed25519PublicKeyParameters(Convert.FromBase64String(FeedPublicKey)));
        verifier.BlockUpdate(manifest, 0, manifest.Length);
        if (envelope.GetProperty("alg").GetString() != "ed25519" || envelope.GetProperty("key_id").GetString() != FeedKeyId ||
            !verifier.VerifySignature(envelope.GetProperty("value").GetBytesFromBase64()))
        {
            throw new InvalidOperationException("Strata's stable feed signature could not be verified.");
        }
    }

    private static async Task DownloadArchiveAsync(Uri uri, string archive, string? expectedHash, CancellationToken cancellationToken)
    {
        await using Stream download = await Downloads.GetStreamAsync(uri, cancellationToken);
        await using var target = new FileStream(archive, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        await download.CopyToAsync(target, cancellationToken);
        target.Position = 0;
        byte[] hash = await SHA256.HashDataAsync(target, cancellationToken);
        if (!string.Equals(Convert.ToHexString(hash), expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Strata's Control archive does not match the SHA-256 in the signed feed.");
        }
    }
}
