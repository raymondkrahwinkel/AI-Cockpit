using Avalonia.Controls;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.UI;

namespace Cockpit.Plugin.Ssh.UI;

public sealed class SshUi : ICockpitPluginUi
{
    public void InitializeUi(ICockpitUiHost host) =>
        host.AddSettings(() => new SshSettingsControl(new SshSettings(host.Storage)));
}

internal sealed class SshSettingsControl : UserControl, IPluginSettingsView
{
    private readonly SshSettings _settings;
    private readonly CheckBox _enabled;
    private readonly TextBox _idleMinutes;

    public SshSettingsControl(SshSettings settings)
    {
        _settings = settings;
        _enabled = new CheckBox { Content = "Offer the cockpit-ssh MCP server to sessions", IsChecked = settings.McpEnabled };
        _idleMinutes = new TextBox { Text = settings.IdleMinutes.ToString() };
        Content = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                _enabled,
                new TextBlock { Text = "Idle timeout in minutes (0 keeps the connection open until the session ends)" },
                _idleMinutes,
            },
        };
    }

    public bool TryStage(out Action? commit, out string? error)
    {
        if (!int.TryParse(_idleMinutes.Text, out var minutes) || minutes < 0)
        {
            commit = null;
            error = "Enter zero or a positive number of minutes for the SSH idle timeout.";
            return false;
        }

        var enabled = _enabled.IsChecked == true;
        commit = () =>
        {
            _settings.McpEnabled = enabled;
            _settings.IdleMinutes = minutes;
        };
        error = null;
        return true;
    }
}
