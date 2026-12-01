using Avalonia.Controls;
using Cockpit.Plugins.Abstractions.ManagedCli;
using Cockpit.Plugins.Abstractions.UI;

namespace Cockpit.Plugin.Bitwarden.UI;

// The UI part of the Bitwarden plugin (AC-2349): its connect page under Options › PLUGINS.
public sealed class BitwardenUi : ICockpitPluginUi
{
    public void InitializeUi(ICockpitUiHost host)
    {
        host.AddSettings(() => new BitwardenConnectPage(host.Channel, host.Storage, () => new ManagedCliConfigSection(host, "bws", "Secrets Manager CLI (bws)").View));
    }

    // Fixed, network-free views for `--screenshot --scene plugin:<name>`.
    public static IReadOnlyDictionary<string, Func<Control>> Scenes => BitwardenScenes.All;
}
