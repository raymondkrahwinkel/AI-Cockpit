using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cockpit.Plugin.Bitwarden;

internal sealed class BitwardenException : Exception
{
    private readonly string? _detail;

    public BitwardenException(string reason, string? detail = null) : base(reason)
    {
        Reason = reason;
        _detail = detail;
    }

    // The short reason callers compare on; never carries bws's own text.
    public string Reason { get; }

    // What the operator sees: the short reason plus the first substantive line bws printed, already bounded and redacted.
    public string Shown => string.IsNullOrEmpty(_detail) ? Reason : $"{Reason}: {_detail}";
}

// Runs the official `bws` CLI. The machine-account access token goes only into the child's environment, never into an argument.
internal sealed partial class BitwardenCli(Func<string, string?> resolveManagedCliPath)
{
    public const string TokenVariable = "BWS_ACCESS_TOKEN";
    public const string ServerVariable = "BWS_SERVER_URL";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public async Task<string> RunAsync(string token, string? server, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(resolveManagedCliPath("bws") is { Length: > 0 } managed ? managed : "bws")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[TokenVariable] = token;
        // No server on the connection: bws keeps whatever it uses today. Otherwise a plugin-owned bws profile carries the server.
        if (ServerUrl(server) is { } url)
        {
            start.Environment[ConfigVariable] = WriteProfile(url);
            start.Environment[ProfileVariable] = ProfileName;
            start.Environment.Remove(ServerVariable);
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new BitwardenException("bws CLI missing");
        }
        catch (Win32Exception)
        {
            throw new BitwardenException("bws CLI missing");
        }

        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                if (process.ExitCode == 0)
                {
                    return await output.ConfigureAwait(false);
                }

                throw Classify(await error.ConfigureAwait(false), token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                process.Kill(entireProcessTree: true);
                throw new BitwardenException("network");
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                throw;
            }
        }
    }

    private const string UsServer = "https://vault.bitwarden.com";

    private const string ConfigVariable = "BWS_CONFIG_FILE";
    private const string ProfileVariable = "BWS_PROFILE";
    private const string ProfileName = "cockpit";

    // The plugin's own bws config: the chosen server plus state_opt_out and state_dir taken over from the operator's bws config.
    // The file name carries a hash of its content, so connections with different servers never overwrite each other.
    private static string WriteProfile(string url)
    {
        var text = new StringBuilder($"[profiles.{ProfileName}]\nserver_base = \"{url}\"\n");
        foreach (var line in ExistingSettings())
        {
            text.Append(line).Append('\n');
        }

        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cockpit.Plugin.Bitwarden", "bws");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "config-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16]);
        if (!File.Exists(path))
        {
            File.WriteAllText(path, text.ToString());
        }

        return path;
    }

    // state_opt_out and state_dir lines of the profile bws would use today; none when there is no config.
    internal static IEnumerable<string> ExistingSettings()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var explicitFile = Environment.GetEnvironmentVariable(ConfigVariable);
        var candidates = explicitFile is { Length: > 0 }
            ? [explicitFile]
            : new[] { Path.Combine(home, ".bws", "config"), Path.Combine(home, ".config", "bws", "config") };
        var file = candidates.FirstOrDefault(File.Exists);
        if (file is null)
        {
            yield break;
        }

        var profile = Environment.GetEnvironmentVariable(ProfileVariable) is { Length: > 0 } name ? name : "default";
        var inProfile = false;
        foreach (var raw in File.ReadLines(file))
        {
            var line = raw.Trim();
            if (line.StartsWith('['))
            {
                inProfile = line.Equals($"[profiles.{profile}]", StringComparison.OrdinalIgnoreCase);
            }
            else if (inProfile && (line.StartsWith("state_opt_out", StringComparison.Ordinal) || line.StartsWith("state_dir", StringComparison.Ordinal)))
            {
                yield return line;
            }
        }
    }

    // Null or empty = no server chosen (bws unchanged); "us" = the US cloud; "eu" = the EU cloud; anything else is the base address of a self-hosted server.
    internal static string? ServerUrl(string? server) => server?.Trim() switch
    {
        null or "" => null,
        { } value when value.Equals("us", StringComparison.OrdinalIgnoreCase) => UsServer,
        { } value when value.Equals("eu", StringComparison.OrdinalIgnoreCase) => "https://vault.bitwarden.eu",
        { } value => Validated(value),
    };

    // An own address must be a plain absolute https URL (http only for loopback) without credentials, query or fragment, so it never
    // carries a secret that bws could quote back. The refusal does not repeat the address.
    private static string Validated(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
        && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
        && !value.Contains('@') && !value.Contains('?') && !value.Contains('#')
            ? uri.AbsoluteUri
            : throw new BitwardenException("server address refused: use https://host[:port][/path] without credentials, ? or #");

    // Maps bws's stderr to a short reason (what callers compare on) plus the first substantive line bws printed.
    internal static BitwardenException Classify(string standardError, string token = "")
    {
        standardError = ErrorBlock(standardError);
        var text = standardError.ToLowerInvariant();
        var detail = Detail(standardError, token);
        if (text.Contains("403") || text.Contains("forbidden") || text.Contains("permission") || text.Contains("read-only") || text.Contains("read only"))
        {
            return new BitwardenException("write permission denied", detail);
        }

        var invalid = text.Contains("token") || text.Contains("authenticat") || text.Contains("401") || text.Contains("unauthori") || text.Contains("invalid");
        if (!invalid && (text.Contains("network") || text.Contains("dns") || text.Contains("sending request") || text.Contains("timeout") || text.Contains("connect")))
        {
            return new BitwardenException("network", detail);
        }

        return new BitwardenException(invalid ? "token invalid (check the server: US or EU)" : "bws failed", detail);
    }

    // With an "Error:" block in stderr only that block counts; warnings printed before it do not. Without one, everything counts.
    private static string ErrorBlock(string standardError)
    {
        var lines = standardError.Split('\n');
        var start = Array.FindIndex(lines, line => ErrorHead().IsMatch(line));
        return start < 0 ? standardError : string.Join('\n', lines[start..]);
    }

    [GeneratedRegex(@"^\s*error\b:?", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorHead();

    // bws 2.x prints "Error:" alone on a line, then "Caused by:" and numbered causes. The first line with real text wins.
    internal static string Detail(string standardError, string token)
    {
        foreach (var raw in standardError.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var line = LeadingNoise().Replace(raw, string.Empty).Trim();
            if (line.Length == 0 || line.Equals("caused by:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (token.Length > 0)
            {
                line = line.Replace(token, "***", StringComparison.Ordinal);
            }

            line = SecretShapes().Replace(line, "***");
            return line.Length > 200 ? line[..200] : line;
        }

        return string.Empty;
    }

    [GeneratedRegex(@"^(?:\d+:\s*)?(?:error:?\s*)?", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingNoise();

    // An access token (0.<id>.<secret>[:<key>]) or a bearer value, even when it is not the one the connection holds.
    [GeneratedRegex(@"\b0\.[0-9a-f-]{36}\.\S+|bearer\s+\S+", RegexOptions.IgnoreCase)]
    private static partial Regex SecretShapes();

    // Lenient: entries without a usable id or name are skipped; only a response that is not a JSON array is an error.
    internal static List<(string Id, string Name)> ParseProjects(string json) => _Parse(json, "name");

    // A secret list also carries every value. Only id and key are copied out of the parsed document; the value is never read.
    internal static List<(string Id, string Name)> ParseSecrets(string json) => _Parse(json, "key");

    // The value of one `bws secret get` answer.
    internal static string ParseValue(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()!
                : throw new BitwardenException("unexpected response");
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new BitwardenException("unexpected response");
        }
    }

    private static List<(string Id, string Name)> _Parse(string json, string nameProperty)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var list = new List<(string, string)>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.Object
                    && element.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String
                    && element.TryGetProperty(nameProperty, out var name) && name.ValueKind == JsonValueKind.String
                    && id.GetString() is { Length: > 0 } idText && name.GetString() is { Length: > 0 } nameText)
                {
                    list.Add((idText, nameText));
                }
            }

            return list;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new BitwardenException("unexpected response");
        }
    }
}
