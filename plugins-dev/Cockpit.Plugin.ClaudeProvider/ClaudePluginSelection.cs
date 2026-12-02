using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cockpit.Plugin.ClaudeProvider;

internal static class ClaudePluginSelection
{
    // AC-2430: disables, for this process only, each plugin the profile enables and the start did not name; "none" matches no plugin id.
    public static void Apply(JsonObject settings, string? selection, string stateDirectory)
    {
        if (string.IsNullOrWhiteSpace(selection))
        {
            return;
        }

        var path = Path.Combine(stateDirectory, "settings.json");
        if (!File.Exists(path) || JsonNode.Parse(File.ReadAllText(path))?["enabledPlugins"] is not JsonObject enabled)
        {
            return;
        }

        var named = selection.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var disabled = new JsonObject();
        foreach (var (id, value) in enabled)
        {
            if (value?.GetValueKind() != JsonValueKind.False && !named.Contains(id, StringComparer.Ordinal))
            {
                disabled[id] = false;
            }
        }

        if (disabled.Count > 0)
        {
            settings["enabledPlugins"] = disabled;
        }
    }
}
