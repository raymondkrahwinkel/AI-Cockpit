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

    // What the operator sees: the short reason and the bounded, redacted bws causes.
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

        var temporaryConfig = Configure(start, token, server);
        try
        {
            return await RunProcessAsync(start, token, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteConfig(temporaryConfig);
        }
    }

    private static async Task<string> RunProcessAsync(ProcessStartInfo start, string token, CancellationToken cancellationToken)
    {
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

    // The returned path is owned by this invocation and is deleted when bws exits.
    internal static string? Configure(ProcessStartInfo start, string token, string? server, string? directory = null)
    {
        var url = ServerUrl(server);
        var text = $"[profiles.{ProfileName}]\nserver_base = \"{url}\"\nstate_opt_out = \"true\"\n";
        string? temporaryConfig = null;
        try
        {
            string config;
            try
            {
                config = WriteConfig(url, text, directory);
            }
            catch (Exception exception) when (url == UsServer && exception is (IOException or UnauthorizedAccessException))
            {
                temporaryConfig = Path.GetTempFileName();
                File.WriteAllText(temporaryConfig, text);
                config = temporaryConfig;
            }

            start.Environment[TokenVariable] = token;
            start.Environment.Remove(ServerVariable);
            start.Environment[ConfigVariable] = config;
            start.Environment[ProfileVariable] = ProfileName;
            return temporaryConfig;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            TryDeleteConfig(temporaryConfig);
            throw new BitwardenException("bws config unavailable");
        }
    }

    // Reuse an identical config. Write atomically so concurrent bws calls never read a partial profile.
    private static string WriteConfig(string url, string text, string? directory)
    {
        // DoNotVerify keeps the path absolute; an empty LocalApplicationData (some Linux setups) must never fall back to the working directory.
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        directory ??= string.IsNullOrWhiteSpace(root) ? "" : Path.Combine(root, "Cockpit.Plugin.Bitwarden", "bws");
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
        {
            throw new IOException("No absolute bws config folder");
        }

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "config-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16]);
        if (!File.Exists(path) || File.ReadAllText(path) != text)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, text);
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                TryDeleteConfig(temp);
                throw;
            }
        }

        return path;
    }

    private static void TryDeleteConfig(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Cleanup must not hide the bws result. Config files contain no token.
        }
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

    // Maps bws's stderr to a short reason (what callers compare on) and the CLI's actual causes.
    internal static BitwardenException Classify(string standardError, string token = "")
    {
        var causes = ErrorCauses(standardError, token);
        var text = ErrorUrl().Replace(string.Join('\n', causes), string.Empty).ToLowerInvariant();
        var detail = string.Join("; ", causes);
        if (detail.Length > 200)
        {
            var cause = causes[^1];
            detail = cause.Length > 200 ? cause[..200] : cause;
        }

        if (text.Contains("403") || text.Contains("forbidden") || text.Contains("permission") || text.Contains("read-only") || text.Contains("read only"))
        {
            return new BitwardenException("write permission denied", detail);
        }

        if (AuthenticationError().IsMatch(text))
        {
            return new BitwardenException("token invalid (check the server: US or EU)", detail);
        }

        if (text.Contains("network") || text.Contains("dns") || text.Contains("sending request") || text.Contains("timeout") || text.Contains("connect"))
        {
            return new BitwardenException("network", detail);
        }

        return new BitwardenException("bws failed", detail);
    }

    private static List<string> ErrorCauses(string standardError, string token)
    {
        var lines = standardError.Split('\n');
        var start = Array.FindIndex(lines, line => ErrorHead().IsMatch(line));
        var causes = new List<string>();
        foreach (var raw in lines.AsSpan(Math.Max(0, start)))
        {
            var line = LeadingNoise().Replace(raw.Trim(), string.Empty).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (DiagnosticFooter().IsMatch(line))
            {
                break;
            }

            if (token.Length > 0)
            {
                line = line.Replace(token, "***", StringComparison.Ordinal);
            }

            causes.Add(SecretShapes().Replace(line, "***"));
        }

        return causes;
    }

    [GeneratedRegex(@"^\s*error\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorHead();

    [GeneratedRegex(@"^(?:\d+:\s*)?(?:(?:error|caused by):\s*)?", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingNoise();

    [GeneratedRegex(@"^(?:location:|backtrace\b|spantrace\b)", RegexOptions.IgnoreCase)]
    private static partial Regex DiagnosticFooter();

    [GeneratedRegex(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorUrl();

    [GeneratedRegex(@"\b(?:401|unauthorized|authentication (?:failed|error)|failed to authenticate|(?:invalid|malformed|expired|revoked) (?:access )?token|(?:access )?token (?:is )?(?:invalid|malformed|expired|revoked))\b")]
    private static partial Regex AuthenticationError();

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
