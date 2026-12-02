using System.Text.Json;
using Avalonia.Controls;
using Cockpit.Plugins.Abstractions.Channels;
using Cockpit.Plugins.Abstractions.UI;

namespace Cockpit.Plugin.Bitwarden.UI;

// Canned channel answers, so the page renders without bws or a token. The token is a placeholder of machine-account length.
internal static class BitwardenScenes
{
    public static IReadOnlyDictionary<string, Func<Control>> All { get; } = new Dictionary<string, Func<Control>>
    {
        ["bitwarden-bws-missing"] = () => _Page([], new TestReply(false, "bws CLI missing", [])),
        ["bitwarden-connections"] = () => _Page(
            [new ConnectionInfo("Agents", "Agents", false, null), new ConnectionInfo("Synvolution", "Agents", true, "token invalid")],
            new TestReply(true, null, [new ProjectInfo("p1", "Agents", 12), new ProjectInfo("p2", "Deploy", 3)])),
    };

    private static Control _Page(List<ConnectionInfo> connections, TestReply test)
    {
        var page = new BitwardenConnectPage(new SceneChannel(connections, test), null) { Margin = new(16) };
        page.Token.Text = "0." + new string('x', 36) + "." + new string('y', 30) + ":" + new string('z', 24);
        _ = page.TestAsync(); // the canned channel answers with completed tasks, so this finishes before the page is returned
        return page;
    }

    private sealed class SceneChannel(List<ConnectionInfo> connections, TestReply test) : IPluginUiChannel
    {
        public Task<JsonElement> InvokeAsync(string action, JsonElement payload, CancellationToken cancellationToken = default) =>
            Task.FromResult(action switch
            {
                BitwardenChannel.Status => JsonSerializer.SerializeToElement(new StatusReply("Available", connections.Count == 0 ? "NotConfigured" : "Error", null, connections), BitwardenChannel.Json),
                BitwardenChannel.Test => JsonSerializer.SerializeToElement(test, BitwardenChannel.Json),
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
