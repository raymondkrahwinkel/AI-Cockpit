using System.Text.Json;
using Cockpit.Plugin.Depot.Contracts;
using Cockpit.Plugin.Depot.Model;
using Cockpit.Plugins.Abstractions;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Logging;

namespace Cockpit.Plugin.Depot.Events;

// AC-2224: a "devices" event (DEP-628) names the phone; DEP-629 adds its name, platform and pairing time.
internal sealed record DepotEvent(
    string Topic,
    string Kind,
    string? Address,
    long Version,
    string? DeviceId = null,
    string? CockpitAuthorizationId = null,
    string? Name = null,
    DateTimeOffset? PairedAt = null);

internal interface IDepotEventHub : IAsyncDisposable
{
    bool IsConnected { get; }

    Task StartAsync(CancellationToken cancellationToken);

    Task SubscribeAsync(string topic, CancellationToken cancellationToken);

    Task HeartbeatAsync(CancellationToken cancellationToken);
}

internal delegate IDepotEventHub DepotEventHubFactory(
    DepotConnectionRegistration connection,
    string userId,
    Action<DepotEvent> onEvent,
    Func<Task> onReconnected,
    Func<Exception?, Task> onClosed);

internal static class DepotEventReconnect
{
    internal static readonly TimeSpan[] Backoff = [TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];
}

// AC-2444: Depot ties a phone's link to the cockpit's grant, and a new sign-in makes a new grant. This id stays the same
// across sign-ins and restarts, so Depot can carry the link from the old grant to the new one. A new id is handed out only
// once it is saved: an id a restart would not read back would point Depot at an installation that no longer exists.
internal static class DepotInstallation
{
    private const string Key = "installationId";
    private static readonly TimeSpan[] Retry = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];

    public static async Task<string> IdAsync(IPluginStorage storage, ILogger? logger)
    {
        if (storage.Get<string>(Key) is { Length: > 0 } saved)
        {
            return saved;
        }

        var id = Guid.NewGuid().ToString("N");
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await storage.SetAsync(Key, id).ConfigureAwait(false);
                return id;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                logger?.LogWarning(exception, "Depot: saving the installation id failed; trying again.");
            }

            await Task.Delay(Retry[Math.Min(attempt, Retry.Length - 1)]).ConfigureAwait(false);
        }
    }
}

internal sealed class SignalRDepotEventHub : IDepotEventHub
{
    private readonly HubConnection _connection;
    private readonly Task<string> _installationId;
    private static readonly TimeSpan SavedWait = TimeSpan.FromSeconds(5);
    private static readonly Lazy<string?> PluginVersion = new(_PluginVersion);

    public bool IsConnected => _connection.State == HubConnectionState.Connected;

    public SignalRDepotEventHub(
        DepotConnectionRegistration connection,
        string userId,
        Task<string> installationId,
        Func<HttpMessageHandler> handler,
        Action<DepotEvent> onEvent,
        Func<Task> onReconnected,
        Func<Exception?, Task> onClosed)
    {
        _installationId = installationId;
        _connection = new HubConnectionBuilder()
            .WithUrl(
                $"{connection.Url.TrimEnd('/')}/hubs/cockpit?expectedUser={Uri.EscapeDataString(userId)}",
                options => DepotSignalR.Configure(options, handler))
            .WithAutomaticReconnect(DepotEventReconnect.Backoff)
            .Build();
        _connection.On<JsonElement>("event", payload =>
        {
            if (payload.Deserialize<DepotEvent>(DepotChannel.Json) is { } cockpitEvent)
            {
                onEvent(cockpitEvent);
            }
        });
        _connection.Reconnected += _ => onReconnected();
        _connection.Closed += onClosed;
    }

    public Task StartAsync(CancellationToken cancellationToken) => _connection.StartAsync(cancellationToken);

    public Task SubscribeAsync(string topic, CancellationToken cancellationToken) =>
        _connection.InvokeAsync("Subscribe", topic, cancellationToken);

    public async Task HeartbeatAsync(CancellationToken cancellationToken)
    {
        string? installationId = null;
        try
        {
            installationId = await _installationId.WaitAsync(SavedWait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // AC-2444: not saved yet; this beat keeps the cockpit present without it, a later one carries it.
        }
        catch (NotSupportedException)
        {
            // AC-2444: this host's storage cannot confirm a save, so no id is handed out; the cockpit stays present.
        }

        await _connection.InvokeAsync("Heartbeat", new
        {
            machineName = Environment.MachineName,
            cockpitVersion = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3),
            pluginVersion = PluginVersion.Value,
            installationId,
        }, cancellationToken).ConfigureAwait(false);
    }

    private static string? _PluginVersion()
    {
        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(typeof(SignalRDepotEventHub).Assembly.Location) ?? string.Empty, "plugin.json")));
            return manifest.RootElement.GetProperty("version").GetString();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            System.Diagnostics.Trace.TraceWarning("Depot: reading the plugin version failed: {0}", exception.Message);
            return null;
        }
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
