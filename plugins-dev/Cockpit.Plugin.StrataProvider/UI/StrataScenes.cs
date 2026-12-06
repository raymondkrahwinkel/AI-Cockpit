using System.Text.Json;
using Avalonia.Controls;
using Cockpit.Plugins.Abstractions.Channels;
using Cockpit.Plugins.Abstractions.UI;

namespace Cockpit.Plugin.StrataProvider.UI;

// Canned channel answers, so the profile panel renders without Strata installed. Model id and sizes are those of the real Qwen4 download.
internal static class StrataScenes
{
    private const string ModelId = "qwen4-35b-a3b-ud-q4_k_xl";

    public static IReadOnlyDictionary<string, Func<Control>> All { get; } = new Dictionary<string, Func<Control>>
    {
        ["strata-missing"] = () => Panel(installed: false, update: false, download: null),
        ["strata-downloaded"] = () => Panel(installed: true, update: false, download: null),
        ["strata-update"] = () => Panel(installed: true, update: true, download: null),
        ["strata-downloading"] = () => Panel(installed: false, update: false,
            download: new StrataDownloadState(ModelId, "downloading", 12_300_000_000, 38_900_000_000, 85_400_000)),
    };

    private static Control Panel(bool installed, bool update, StrataDownloadState? download)
    {
        var config = new StrataConfig { Managed = true, Model = ModelId };
        var view = new StrataProviderConfigView(config, new SceneChannel(installed, update, download)).View;
        view.Margin = new(16);
        return view;
    }

    private sealed class SceneChannel(bool installed, bool update, StrataDownloadState? download) : IPluginUiChannel
    {
        public Task<JsonElement> InvokeAsync(string action, JsonElement payload, CancellationToken cancellationToken = default) =>
            Task.FromResult(payload.GetProperty("Action").GetString() switch
            {
                "status" => JsonSerializer.SerializeToElement(new StrataInstallationStatus(true, new StrataMachineSettings(), null, download)),
                "catalog" => JsonSerializer.SerializeToElement(new StrataCatalog("hip", 64, 8, 4, 65536,
                    [new StrataDevice("AMD Radeon RX 7900 XT", 0, 20, "amd", true)],
                    [new StrataModel(ModelId, "qwen4", "ud-q4_k_xl", "Qwen4 35B-A3B UD-Q4_K_XL", 38.9, 18, 24, 0, installed, update, true, "fits", "Fits in VRAM and RAM.")])),
                "machine" => JsonSerializer.SerializeToElement(new StrataInstallationStatus(true, new StrataMachineSettings())),
                _ => throw new NotSupportedException(payload.GetProperty("Action").GetString()),
            });

        public IDisposable Subscribe(string name, Action<PluginChannelEvent> handler) => new Unsubscribe();

        private sealed class Unsubscribe : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
