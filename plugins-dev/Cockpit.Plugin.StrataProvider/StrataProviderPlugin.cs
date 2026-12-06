using System.Text.Json;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.Notifications;
using Cockpit.Plugins.Abstractions.Profiles;
using Cockpit.Plugins.Abstractions.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cockpit.Plugin.StrataProvider;

public sealed class StrataProviderPlugin : ICockpitPlugin
{
    private readonly StrataManagedInstallation _installation = new();
    private readonly StrataModelDownloads _downloads = new();
    private readonly List<IDisposable> _handlers = [];
    private readonly CancellationTokenSource _lifetime = new();
    private StrataServerLifecycle _lifecycle = null!;
    private StrataHost _strata = null!;
    private string? _toastedPhase;
    private ILogger? _logger;
    private ICockpitHost _host = null!;

    public PluginMetadata Metadata { get; } = new("strata-provider", "Strata", Author: "Cockpit",
        Description: "Runs local Strata models on demand through the OpenAI-compatible API.");

    public void ConfigureServices(IServiceCollection services)
    {
    }

    public void Initialize(ICockpitHost host)
    {
        _host = host;
        _logger = host.Services?.GetService<ILoggerFactory>()?.CreateLogger("Cockpit.Plugin.StrataProvider");
        _strata = new StrataHost(_installation, _downloads);
        _lifecycle = new StrataServerLifecycle(_strata.StartAsync);
        _downloads.Changed += OnDownloadChanged;
        host.AddSupervisedActivityProvider(_downloads.Activity);
        host.AddSessionProvider(new SessionProviderRegistration(StrataConfig.ProviderId, "Strata",
            _ => new StrataDriverFactory(_lifecycle, () => host.ShowToast("Strata start…")),
            new PluginSessionCapabilities(false, false) { HostToolLoop = PluginHostToolLoop.ToolsAndSearch },
            new StrataConfig().BaseUrl)
        {
            ReadModelCatalogAsync = async (json, cancellationToken) =>
            {
                var ids = await StrataHost.FetchAsync(StrataConfig.Read(json), cancellationToken);
                return ids is null ? PluginProfileModelCatalog.Unknown :
                    new PluginProfileModelCatalog(PluginCatalogStatus.Known, [.. ids.Select(id => new PluginProfileModel(id, PluginCatalogStatus.Unknown, []))]);
            },
        });

        _handlers.Add(host.Channel.Handle("settings", HandleSettingsAsync));
        if (OperatingSystem.IsWindows())
        {
            _ = AutoUpdateAsync(_lifetime.Token);
        }
    }

    private async Task<JsonElement> HandleSettingsAsync(JsonElement payload, CancellationToken cancellationToken)
    {
        var request = payload.GetProperty("Request").Deserialize<StrataSettingsRequest>()!;
        if (!request.Config.IsValid())
        {
            throw new InvalidOperationException("Enter a valid Strata profile first.");
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var token = lifetime.Token;
        switch (payload.GetProperty("Action").GetString())
        {
            case "status":
                return Status();
            case "fetch":
                return JsonSerializer.SerializeToElement(await StrataHost.FetchAsync(request.Config, token));
            case "install":
                var installed = await _lifecycle.MaintainAsync(() => _installation.InstallAsync(token), defer: false, token);
                return Status(installed ? "Strata is installed." : "Close the Strata sessions before installing.");
            case "versions":
                return Status(await _installation.VersionsAsync(token));
            case "update":
                var updated = await _lifecycle.MaintainAsync(() => ApplyUpdateAsync(_lifetime.Token), defer: true, token);
                return Status(updated ? await _installation.VersionsAsync(token) : "Update queued until the last Strata session closes.");
            case "catalog":
                return await _installation.CatalogAsync(request.Machine ?? _installation.ReadSettings(), token);
            case "machine":
                _installation.WriteSettings(request.Machine ?? throw new InvalidOperationException("Hardware settings are missing."));
                return Status();
            case "download":
                // Not under MaintainAsync: that gate would hold every session start back for the whole download.
                var downloaded = await _strata.EnsureModelAsync(request.Config, request.ModelId, fromSession: false, token);
                return Status(downloaded ? "Model downloaded." : "This model is already downloaded.");
            case "cancel-download":
                _downloads.Cancel();
                return Status();
            default:
                throw new InvalidOperationException("Unknown Strata settings action.");
        }
    }

    private void OnDownloadChanged(StrataDownloadState state)
    {
        _host.Channel.Publish("download.progress", JsonSerializer.SerializeToElement(state));
        // One toast when a download begins and one when it ends; the progress itself lives in the panel and the status bar.
        if (state.Phase == _toastedPhase || (!state.IsTerminal && _toastedPhase is not (null or "done" or "failed" or "cancelled" or "paused")))
        {
            return;
        }

        _toastedPhase = state.Phase;
        var message = state.IsTerminal ? state.Message ?? state.Phase : $"Downloading Strata model {state.ModelId}…";
        _host.ShowToast(message, state.Phase == "failed" ? PluginToastSeverity.Warning : PluginToastSeverity.Information);
    }

    private JsonElement Status(string? message = null) =>
        JsonSerializer.SerializeToElement(new StrataInstallationStatus(_installation.IsInstalled, _installation.ReadSettings(), message, _downloads.Current));

    private async Task ApplyUpdateAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            await _installation.UpdateAsync(timeout.Token);
            _host.ShowToast("Strata updated.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger?.LogWarning(ex, "Strata update failed.");
            var message = timeout.IsCancellationRequested && ex is OperationCanceledException
                ? "Strata update timed out after five minutes."
                : ex.Message;
            _host.ShowToast(message, PluginToastSeverity.Warning);
        }
    }

    private async Task AutoUpdateAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        try
        {
            do
            {
                try
                {
                    if (_installation.IsInstalled && _installation.ReadSettings().AutoUpdate)
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        timeout.CancelAfter(TimeSpan.FromMinutes(2));
                        if (await _installation.HasUpdateAsync(timeout.Token))
                        {
                            await _lifecycle.MaintainAsync(() => ApplyUpdateAsync(cancellationToken), defer: true, cancellationToken);
                        }
                    }
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    _logger?.LogWarning(ex, "Strata automatic update check failed.");
                }
            }
            while (await timer.WaitForNextTickAsync(cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _downloads.Changed -= OnDownloadChanged;
        _downloads.Cancel();
        foreach (var handler in _handlers)
        {
            handler.Dispose();
        }

        _lifetime.Dispose();
    }
}
