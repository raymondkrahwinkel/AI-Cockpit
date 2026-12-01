using System.Text.Json;
using Avalonia.Controls;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.Channels;
using Cockpit.Plugins.Abstractions.UI;

namespace Cockpit.Plugin.Bitwarden.UI;

// Canned channel answers, so the page renders without bws or a token. The token is a placeholder of machine-account length.
internal static class BitwardenScenes
{
    public static IReadOnlyDictionary<string, Func<Control>> All { get; } = new Dictionary<string, Func<Control>>
    {
        ["bitwarden-bws-missing"] = () => _BwsMissing(),
    };

    private static Control _BwsMissing()
    {
        var page = new BitwardenConnectPage(new SceneChannel(), new SceneStorage(), null) { Margin = new(16) };
        page.Token.Text = "0." + new string('x', 36) + "." + new string('y', 30) + ":" + new string('z', 24);
        page.TestAsync().GetAwaiter().GetResult();
        return page;
    }

    private sealed class SceneStorage : IPluginStorage
    {
        private readonly Dictionary<string, object?> _values = [];

        public T? Get<T>(string key) => _values.TryGetValue(key, out var value) && value is T typed ? typed : default;

        public void Set<T>(string key, T value) => _values[key] = value;
    }

    private sealed class SceneChannel : IPluginUiChannel
    {
        public Task<JsonElement> InvokeAsync(string action, JsonElement payload, CancellationToken cancellationToken = default) =>
            Task.FromResult(action switch
            {
                BitwardenChannel.Status => JsonSerializer.SerializeToElement(new StatusReply("Available", "NotConfigured", null, null), BitwardenChannel.Json),
                BitwardenChannel.Test => JsonSerializer.SerializeToElement(new TestReply(false, "bws CLI missing", []), BitwardenChannel.Json),
                _ => throw new NotSupportedException(action),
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
