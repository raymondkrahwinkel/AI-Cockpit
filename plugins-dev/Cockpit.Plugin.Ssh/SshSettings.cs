using Cockpit.Plugins.Abstractions;

namespace Cockpit.Plugin.Ssh;

internal sealed class SshSettings(IPluginStorage storage)
{
    public bool McpEnabled
    {
        get => storage.Get<bool?>("mcpEnabled") ?? true;
        set => storage.Set("mcpEnabled", value);
    }

    public int IdleMinutes
    {
        get => Math.Max(0, storage.Get<int?>("idleMinutes") ?? 0);
        set => storage.Set("idleMinutes", value);
    }
}
