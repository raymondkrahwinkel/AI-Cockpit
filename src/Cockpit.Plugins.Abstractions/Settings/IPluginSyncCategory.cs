namespace Cockpit.Plugins.Abstractions.Settings;

public interface IPluginSyncCategory
{
    Task<T?> ReadAsync<T>();
    Task SaveAsync<T>(T value);
    Task<PluginSyncTargets> ReadTargetsAsync();
}

public sealed record PluginSyncTargets(bool Available, IReadOnlyList<string> Selected);
