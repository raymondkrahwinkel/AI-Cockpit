namespace Cockpit.Core.Mcp;

// AC-2411: which tools a local tool loop sends with every turn; the New-session estimate follows the same rules.
public static class ToolPrefixRules
{
    // Up to this many tools a session keeps everything preloaded; above it the catalogue moves behind `search_tools`.
    public const int PreloadThreshold = 30;

    public const string CodingEndpointName = "cockpit-coding";
    public const string CodingShellEndpointName = "cockpit-coding-shell";

    public static bool StaysNative(string serverName) =>
        string.Equals(serverName, CodingEndpointName, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(serverName, CodingShellEndpointName, StringComparison.OrdinalIgnoreCase);
}
