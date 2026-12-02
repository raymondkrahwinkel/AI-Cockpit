using System.Text.Json;
using Cockpit.Plugins.Abstractions.Sessions;

namespace Cockpit.Plugin.ClaudeProvider;

internal static class ClaudeUsageJson
{
    public static PluginTokenUsage Parse(JsonElement usage)
    {
        var hasSplit = usage.TryGetProperty("cache_creation", out var cacheCreation)
            && cacheCreation.ValueKind == JsonValueKind.Object;

        return new PluginTokenUsage(
            _ReadCount(usage, "input_tokens") ?? 0,
            _ReadCount(usage, "output_tokens") ?? 0,
            _ReadCount(usage, "cache_read_input_tokens") ?? 0,
            _ReadCount(usage, "cache_creation_input_tokens") ?? 0)
        {
            CacheCreation5mInputTokens = hasSplit ? _ReadCount(cacheCreation, "ephemeral_5m_input_tokens") : null,
            CacheCreation1hInputTokens = hasSplit ? _ReadCount(cacheCreation, "ephemeral_1h_input_tokens") : null,
        };
    }

    // A non-integral or out-of-range number must not stop the transcript reader.
    private static int? _ReadCount(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var count) ? count : null;
}
