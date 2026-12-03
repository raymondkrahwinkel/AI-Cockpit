using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Cockpit.Plugin.Bitwarden;

internal sealed class BitwardenException(string reason) : Exception(reason)
{
    public string Reason { get; } = reason;
}

// Runs the official `bws` CLI. The machine-account access token goes only into the child's environment, never into an argument.
internal sealed class BitwardenCli(Func<string, string?> resolveManagedCliPath)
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
        if (ServerUrl(server) is { } url)
        {
            start.Environment[ServerVariable] = url;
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

                throw new BitwardenException(Classify(await error.ConfigureAwait(false), token));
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

    // Null or "us" = bws's default (US cloud); "eu" = the EU cloud; anything else is the base address of a self-hosted server.
    internal static string? ServerUrl(string? server) => server?.Trim() switch
    {
        null or "" => null,
        { } value when value.Equals("us", StringComparison.OrdinalIgnoreCase) => null,
        { } value when value.Equals("eu", StringComparison.OrdinalIgnoreCase) => "https://vault.bitwarden.eu",
        { } value => value,
    };

    // Maps bws's stderr to a short reason. The two catch-all reasons carry the first line of bws's own text, minus the token.
    internal static string Classify(string standardError, string token = "")
    {
        var text = standardError.ToLowerInvariant();
        if (text.Contains("403") || text.Contains("forbidden") || text.Contains("permission") || text.Contains("read-only") || text.Contains("read only"))
        {
            return "write permission denied";
        }

        var detail = standardError.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        if (token.Length > 0)
        {
            detail = detail.Replace(token, "***", StringComparison.Ordinal);
        }

        detail = detail.Length > 200 ? detail[..200] : detail;
        var invalid = text.Contains("token") || text.Contains("authenticat") || text.Contains("401") || text.Contains("unauthori") || text.Contains("invalid");
        if (!invalid && (text.Contains("network") || text.Contains("dns") || text.Contains("sending request") || text.Contains("timeout") || text.Contains("connect")))
        {
            return "network";
        }

        var reason = invalid ? "token invalid (check the server: US or EU)" : "bws failed";
        return detail.Length == 0 ? reason : $"{reason}: {detail}";
    }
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
