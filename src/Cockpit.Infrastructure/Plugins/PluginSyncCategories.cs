using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cockpit.Core.Configuration;
using Cockpit.Infrastructure.Configuration;
using Cockpit.Plugins.Abstractions.Settings;

namespace Cockpit.Infrastructure.Plugins;

public sealed class PluginSyncCategories(SettingsCarriers carriers)
{
    private readonly ConcurrentDictionary<string, PluginSyncCategoryRow> _rows = new(StringComparer.Ordinal);
    private readonly CockpitConfigFileAccess _config = new(CockpitConfigPath.Default);

    internal IReadOnlyList<PluginSyncCategoryRow> Rows =>
        carriers.Carrier is null ? [] : [.. _rows.Values.OrderBy(row => row.Title, StringComparer.Ordinal)];

    public (IPluginSyncCategory Category, Action Remove) Add(string pluginId, string key, string title, string description)
    {
        if (!_Valid(pluginId) || !_Valid(key))
        {
            throw new ArgumentException("Sync category identifiers use ASCII letters, numbers, hyphens or underscores.");
        }

        var id = $"plugin:{pluginId}/{key}";
        var row = new PluginSyncCategoryRow(id, title, description);
        _rows[id] = row;
        return (new Category(id, _config, carriers), () => _rows.TryRemove(new KeyValuePair<string, PluginSyncCategoryRow>(id, row)));
    }

    private static bool _Valid(string id) =>
        id.Length is > 0 and <= 80 && id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');

    private sealed class Category(string id, CockpitConfigFileAccess config, SettingsCarriers carriers) : IPluginSyncCategory
    {
        public async Task<T?> ReadAsync<T>() =>
            (await config.ReadAsync(CancellationToken.None).ConfigureAwait(false))?.SettingsSync?["PluginValues"]?[id] is { } stored
                ? stored.Deserialize<T>()
                : default;

        public Task SaveAsync<T>(T value)
        {
            var stored = JsonSerializer.SerializeToNode(value);
            return config.UpdateAsync(file =>
            {
                var sync = file.SettingsSync ??= new JsonObject();
                var values = sync["PluginValues"] as JsonObject ?? new JsonObject();
                values[id] = stored;
                if (values.Parent is null)
                {
                    sync["PluginValues"] = values;
                }
            }, CancellationToken.None);
        }

        public async Task<PluginSyncTargets> ReadTargetsAsync()
        {
            var connected = carriers.All;
            if (connected.Count == 0)
            {
                return new PluginSyncTargets(false, []);
            }

            var file = await config.ReadAsync(CancellationToken.None).ConfigureAwait(false);
            var chosen = file?.SettingsSync?["Categories"]?[id] as JsonArray ?? [];
            var targets = chosen.Select(item => item?.GetValue<string>()).OfType<string>();
            return new PluginSyncTargets(true,
                [.. targets.Select(target => connected.FirstOrDefault(carrier => carrier.Id == target)?.DisplayName ?? target)]);
        }
    }
}
