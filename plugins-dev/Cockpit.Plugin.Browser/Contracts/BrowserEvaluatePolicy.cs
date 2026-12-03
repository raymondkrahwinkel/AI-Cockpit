using System.Globalization;
using System.Net;

namespace Cockpit.Plugin.Browser.Contracts;

internal sealed record BrowserEvaluateDomains(string[] Never, string[] Production, string[] AllowInProduction);

internal static class BrowserEvaluatePolicy
{
    internal const int MaxScriptLength = 4000;

    internal static bool IsAllowed(string origin, BrowserEvaluateDomains domains)
    {
        return Uri.TryCreate(origin, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" &&
            NormalizeHost(address.IdnHost) is { } host &&
            _Includes(domains.Never, host) == false &&
            (_Includes(domains.Production, host) == false || _Includes(domains.AllowInProduction, host));
    }

    internal static string? NormalizeHost(string value)
    {
        string host = value.TrimEnd('.');
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip))
        {
            return ip.ToString();
        }
        if (Uri.CheckHostName(host) != UriHostNameType.Dns)
        {
            return null;
        }
        try
        {
            return new IdnMapping().GetAscii(host).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static bool _Includes(string[] entries, string host) =>
        entries.Any(entry => NormalizeHost(entry) is { } domain &&
            (host == domain || host.EndsWith("." + domain, StringComparison.Ordinal)));
}
