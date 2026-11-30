using Cockpit.Plugins.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Cockpit.Plugin.Ssh;

public sealed class SshPlugin : ICockpitPlugin
{
    private SshConnectionRegistry? _connections;

    public PluginMetadata Metadata { get; } = new(
        Id: "ssh",
        DisplayName: "SSH",
        Author: "Cockpit",
        Description: "Run commands over a reusable OpenSSH connection owned by a local session.");

    public void ConfigureServices(IServiceCollection services)
    {
    }

    public void Initialize(ICockpitHost host)
    {
        var settings = new SshSettings(host.Storage);
        var connections = new SshConnectionRegistry(host.Sessions, () => settings.IdleMinutes, destination => new SshConnection(destination));
        _connections = connections;
        _ = host.AddMcpEndpoint("cockpit-ssh", new SshMcpTools(host, connections), isEnabled: () => settings.McpEnabled);
        host.AddSupervisedActivityProvider(connections);
    }

    public void Dispose() => _connections?.Dispose();
}
