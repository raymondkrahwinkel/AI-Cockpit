using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cockpit.Plugin.Browser.Host;

internal static partial class BrowserDiagnosticRedaction
{
    private const int MaxText = 2048;
    private const string Mask = "[redacted]";

    [GeneratedRegex(@"(?:https?|wss?)://[^\s<>""']+|\?[^\s<>""'#]+=[^\s<>""'#]*", RegexOptions.IgnoreCase)]
    private static partial Regex _Urls();

    [GeneratedRegex(@"(?:authorization|cookies?|token|secret|password|api[-_ ]?key|session[-_ ]?id)[""']?\s*[:=]|\bbearer\s+|\bbasic\s+[a-z0-9+/=]{8,}|\beyJ[a-z0-9_-]+\.[a-z0-9_.-]+", RegexOptions.IgnoreCase)]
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

    internal static JsonElement Json(JsonElement value) => JsonSerializer.SerializeToElement(_Value(value));

    private static object? _Value(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => _Object(value),
        JsonValueKind.Array => value.EnumerateArray().Select(_Value).ToArray(),
        JsonValueKind.String => Text(value.GetString() ?? ""),
        JsonValueKind.Null => null,
        _ => value,
    };

    private static Dictionary<string, object?> _Object(JsonElement value)
    {
        var result = new Dictionary<string, object?>();
        foreach (var field in value.EnumerateObject())
        {
            if (_Credentials().IsMatch(field.Name + ":") == false)
            {
                result[Text(field.Name)] = _Value(field.Value);
            }
        }
        return result;
    }

    private static string _Limit(string text) => text.Length <= MaxText ? text : Mask;
}
