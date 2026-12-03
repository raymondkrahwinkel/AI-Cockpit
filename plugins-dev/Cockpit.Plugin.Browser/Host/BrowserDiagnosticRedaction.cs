using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cockpit.Plugin.Browser.Host;

internal static partial class BrowserDiagnosticRedaction
{
    private const int MaxText = 2048;
    private const string Mask = "[redacted]";

    [GeneratedRegex(@"(?:https?|wss?)://[^\s<>""']+|\?[^\s<>""'#]+=[^\s<>""'#]*", RegexOptions.IgnoreCase)]
    private static partial Regex _Urls();

    [GeneratedRegex(@"(?:auth(?:orization)?|cookies?|token|secret|password|api[-_ ]?key|session(?:[-_ ]?id)?)[""']?\s*[:=]|\bbearer\s+|\bbasic\s+[a-z0-9+/=]{8,}|\beyJ[a-z0-9_-]+\.[a-z0-9_.-]+", RegexOptions.IgnoreCase)]
    private static partial Regex _Credentials();

    internal static string Url(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var address) == false ||
            address.Scheme is not ("http" or "https" or "ws" or "wss"))
        {
            return Mask;
        }

        var path = new UriBuilder(address) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.AbsoluteUri;
        return _Limit(path + (address.Query.Length == 0 ? "" : "?" + Mask));
    }

    internal static string Text(string text)
    {
        // Strip a credential-bearing field as a whole, including free-form header and JSON log messages.
        if (text.Length > MaxText || _Credentials().IsMatch(text))
        {
            return Mask;
        }

        return _Urls().Replace(text, match => match.Value[0] == '?' ? "?" + Mask : Url(match.Value));
    }

    internal static JsonElement Json(JsonElement value, IReadOnlySet<string>? secrets = null) =>
        JsonSerializer.SerializeToElement(_Value(value, secrets));

    private static object? _Value(JsonElement value, IReadOnlySet<string>? secrets) => value.ValueKind switch
    {
        JsonValueKind.Object => _Object(value, secrets),
        JsonValueKind.Array => value.EnumerateArray().Select(item => _Value(item, secrets)).ToArray(),
        JsonValueKind.String => _RedactText(value.GetString() ?? "", secrets),
        JsonValueKind.Null => null,
        _ when secrets?.Contains(value.GetRawText()) == true => Mask,
        _ => value,
    };

    private static Dictionary<string, object?> _Object(JsonElement value, IReadOnlySet<string>? secrets)
    {
        var result = new Dictionary<string, object?>();
        foreach (var field in value.EnumerateObject())
        {
            if (_Credentials().IsMatch(field.Name + ":") == false && _ContainsSecret(field.Name, secrets) == false)
            {
                result[Text(field.Name)] = _Value(field.Value, secrets);
            }
        }
        return result;
    }

    private static string _RedactText(string text, IReadOnlySet<string>? secrets) => _ContainsSecret(text, secrets) ? Mask : Text(text);

    private static bool _ContainsSecret(string text, IReadOnlySet<string>? secrets) =>
        secrets is not null && (secrets.Contains(text) || secrets.Any(secret => secret.Length >= 4 &&
            text.Contains(secret, StringComparison.Ordinal)));

    private static string _Limit(string text) => text.Length <= MaxText ? text : Mask;
}
