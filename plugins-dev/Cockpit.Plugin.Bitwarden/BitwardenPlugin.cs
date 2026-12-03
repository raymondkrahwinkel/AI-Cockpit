using System.Text.Json;
using Cockpit.Plugins.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Cockpit.Plugin.Bitwarden;

// AC-2349: Bitwarden Secrets Manager as a provider of the host's vault hub. Its connect page lives in the UI part and reaches this
// part through the plugin channel only.
public sealed class BitwardenPlugin : ICockpitPlugin
{
    private readonly List<IDisposable> _registrations = [];
    private BitwardenProvider? _provider;
    private EventHandler? _availability;

    public PluginMetadata Metadata { get; } = new(
        Id: "bitwarden",
        DisplayName: "Bitwarden",
        Author: "Cockpit",
        Description: "Connects Bitwarden Secrets Manager projects to Cockpit's vault through machine accounts and the official `bws` CLI, so agents can use their secrets without seeing a value. Each connection is one project read by one token; one token may back several. Tokens are stored encrypted by the vault, which needs Cockpit's credential encryption to be on.");

    public void ConfigureServices(IServiceCollection services)
    {
    }

    public void Initialize(ICockpitHost host)
    {
        // Bitwarden publishes SHA-256 checksums for bws, so the host may install it; a pinned or PATH copy still wins.
        host.AddManagedCli(BitwardenManagedCli.Descriptor);
        var provider = new BitwardenProvider(new BitwardenCli(host.ResolveManagedCliPath), host.Storage);
        provider.Bind(host.AddVaultProvider(provider));
        _provider = provider;

        _registrations.Add(host.Channel.Handle(BitwardenChannel.Status, async (_, ct) => _Reply(await provider.StatusAsync(ct).ConfigureAwait(false))));
        _registrations.Add(host.Channel.Handle(BitwardenChannel.Test, async (payload, ct) => _Reply(await provider.TestAsync(_Token(payload), payload.Deserialize<TokenRequest>(BitwardenChannel.Json)?.Server, ct).ConfigureAwait(false))));
        _registrations.Add(host.Channel.Handle(BitwardenChannel.Add, async (payload, ct) =>
        {
            var request = payload.Deserialize<AddRequest>(BitwardenChannel.Json);
            return _Reply(await provider.AddAsync(request?.Token.Trim() ?? string.Empty, request?.Server, request?.ProjectId ?? string.Empty, request?.Label, ct).ConfigureAwait(false));
        }));
        _registrations.Add(host.Channel.Handle(BitwardenChannel.Remove, async (payload, ct) =>
            _Reply(await provider.RemoveAsync(_Label(payload), ct).ConfigureAwait(false))));
        _registrations.Add(host.Channel.Handle(BitwardenChannel.SetWrites, async (payload, ct) =>
        {
            var request = payload.Deserialize<WritesRequest>(BitwardenChannel.Json);
            return _Reply(await provider.SetWritesAsync(request?.Label ?? string.Empty, request?.Allow == true, ct).ConfigureAwait(false));
        }));
        _registrations.Add(host.Channel.Handle(BitwardenChannel.Check, async (payload, ct) =>
            _Reply(await provider.CheckAsync(_Label(payload), ct).ConfigureAwait(false))));
        // The host downloads into a staging folder, checks the published SHA-256 and only then moves bws into place.
        _registrations.Add(host.Channel.Handle(BitwardenChannel.InstallCli, async (_, ct) =>
            _Reply(await host.InstallManagedCliAsync(BitwardenManagedCli.CliName, ct).ConfigureAwait(false))));
        _registrations.Add(host.Channel.Handle(BitwardenChannel.OpenSecurity, (_, _) =>
        {
            provider.OpenEncryptionSettings();
            return Task.FromResult(_Reply(true));
        }));

        _availability = (_, _) => host.Channel.Publish(BitwardenChannel.AvailabilityChanged, _Reply(provider.Availability.ToString()));
        provider.AvailabilityChanged += _availability;
    }

    public void Dispose()
    {
        if (_provider is { } provider && _availability is { } handler)
        {
            provider.AvailabilityChanged -= handler;
        }

        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }
    }

    private static string _Token(JsonElement payload) =>
        payload.Deserialize<TokenRequest>(BitwardenChannel.Json)?.Token.Trim() ?? string.Empty;

    private static string _Label(JsonElement payload) =>
        payload.Deserialize<LabelRequest>(BitwardenChannel.Json)?.Label ?? string.Empty;

    private static JsonElement _Reply<T>(T value) => JsonSerializer.SerializeToElement(value, BitwardenChannel.Json);
}
