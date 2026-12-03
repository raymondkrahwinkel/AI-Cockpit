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

        Configure(start, token, server);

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

    // Every bws call gets the plugin's own config for the chosen server and nothing from the environment: no inherited server variable.
    internal static void Configure(ProcessStartInfo start, string token, string? server, string? directory = null)
    {
        start.Environment[TokenVariable] = token;
        start.Environment.Remove(ServerVariable);
        start.Environment[ConfigVariable] = WriteConfig(ServerUrl(server), directory);
        start.Environment[ProfileVariable] = ProfileName;
    }

    // One config per server in the plugin's own data folder, one profile. state_opt_out is the TOML string "true": bws never caches
    // authentication state for the plugin. Written to a temp file in the same folder and moved over; an identical file is left alone.
    private static string WriteConfig(string url, string? directory)
    {
        var text = $"[profiles.{ProfileName}]\nserver_base = \"{url}\"\nstate_opt_out = \"true\"\n";
        // DoNotVerify keeps the path absolute; an empty LocalApplicationData (some Linux setups) must never fall back to the working directory.
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        directory ??= string.IsNullOrWhiteSpace(root) ? "" : Path.Combine(root, "Cockpit.Plugin.Bitwarden", "bws");
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathRooted(directory))
        {
            throw new BitwardenException("bws config folder unavailable: no absolute local data folder");
        }

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "config-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16]);
        if (!File.Exists(path) || File.ReadAllText(path) != text)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, text);
            File.Move(temp, path, overwrite: true);
        }

        return path;
    }

    // Null or empty = the US cloud; "us" = the US cloud; "eu" = the EU cloud; anything else is the base address of a self-hosted server.
    internal static string ServerUrl(string? server) => server?.Trim() switch
    {
        null or "" => UsServer,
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
