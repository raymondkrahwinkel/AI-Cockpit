using System.Security.Cryptography;
using System.Text;

namespace Cockpit.Core.Mcp;

public sealed class McpToolNames
{
    public const int MaximumLength = 64;
    private const string GatewayPrefix = "mcp__cockpit__";
    private readonly Lock _sync = new();
    private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);
    private readonly HashSet<string> _usedAliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _canonical = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _gateway = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _modelNames = new(StringComparer.Ordinal);

    // AC-2433: the spelling Codex registers a tool under, every character outside [A-Za-z0-9_] as `_`
    // (rust-v0.172.0, `sanitize_responses_api_tool_name`). Mounted tools never share it, so Codex adds no suffix.
    public static string ModelName(string name) => new(name.Select(character => char.IsAsciiLetterOrDigit(character) ? character : '_').ToArray());

    public static string Alias(string serverName, ISet<string> used)
    {
        var folded = new string(serverName.Select(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' ? character : '_').ToArray());
        if (!folded.Any(char.IsAsciiLetterOrDigit))
        {
            folded = $"server_{used.Count + 1}";
        }
        var alias = folded;
        for (var suffix = 2; !used.Add(alias); suffix++)
        {
            alias = $"{folded}_{suffix}";
        }
        return alias;
    }

    public string ForTool(string serverName, string toolName)
    {
        lock (_sync)
        {
            if (!_aliases.TryGetValue(serverName, out var alias))
            {
                alias = Alias(serverName, _usedAliases);
                _aliases.Add(serverName, alias);
            }
            return _Map($"mcp__{alias}__{toolName}", mounted: true)[GatewayPrefix.Length..];
        }
    }

    public string ToGateway(string name) => _Map(name, mounted: false);

    // Only a mounted tool claims its model name: a name merely mentioned in a brief or a rule must not push a real
    // tool onto a hashed one.
    private string _Map(string name, bool mounted)
    {
        if (!name.StartsWith("mcp__", StringComparison.Ordinal))
        {
            return name;
        }
        lock (_sync)
        {
            if (!_gateway.TryGetValue(name, out var candidate))
            {
                var full = GatewayPrefix + name[5..];
                candidate = full;
                for (var attempt = 0; candidate.Length > MaximumLength || (_canonical.TryGetValue(candidate, out var previous) && previous != name)
                    || (mounted && _modelNames.TryGetValue(ModelName(candidate), out var owner) && owner != name); attempt++)
                {
                    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{name}/{attempt}")))[..12].ToLowerInvariant();
                    candidate = full[..Math.Min(full.Length, MaximumLength - hash.Length - 1)] + "_" + hash;
                }
                _gateway.Add(name, candidate);
                _canonical.Add(candidate, name);
            }
            if (mounted)
            {
                _modelNames.TryAdd(ModelName(candidate), name);
            }
            return candidate;
        }
    }

    public IReadOnlyList<string> TranslateRule(string rule)
    {
        if (!rule.StartsWith("mcp__", StringComparison.Ordinal) || rule.StartsWith(GatewayPrefix, StringComparison.Ordinal))
        {
            return [rule];
        }
        lock (_sync)
        {
            if (!rule.Contains('*') && rule[5..].Contains("__", StringComparison.Ordinal))
            {
                return [ToGateway(rule)];
            }
            var pattern = rule.Contains('*') ? rule : rule + "__*";
            var expression = "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*") + "$";
            var known = _gateway.Where(pair => System.Text.RegularExpressions.Regex.IsMatch(pair.Key, expression)).Select(pair => pair.Value);
            return [GatewayPrefix + pattern[5..], .. known];
        }
    }

    public string InBrief(string text, bool localTools = false) => System.Text.RegularExpressions.Regex.Replace(text,
        @"mcp__[A-Za-z0-9_-]+", match =>
        {
            var name = match.Value.StartsWith(GatewayPrefix, StringComparison.Ordinal) ? match.Value : ToGateway(match.Value);
            return localTools ? name[GatewayPrefix.Length..] : name;
        });

    public string ToCanonical(string name)
    {
        lock (_sync)
        {
            return _canonical.TryGetValue(name, out var canonical) || _canonical.TryGetValue(GatewayPrefix + name, out canonical) ? canonical
                : name.StartsWith(GatewayPrefix, StringComparison.Ordinal) ? "mcp__" + name[GatewayPrefix.Length..] : name;
        }
    }
}
