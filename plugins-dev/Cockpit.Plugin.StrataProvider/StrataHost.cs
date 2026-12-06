using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cockpit.Plugin.StrataProvider;

internal sealed partial class StrataHost(StrataManagedInstallation installation, StrataModelDownloads downloads)
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(2),
    };

    internal static async Task<string[]?> FetchAsync(StrataConfig config, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await Http.GetAsync(new Uri(config.Endpoint + "/models"), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"Port {config.Port} answered /v1/models with HTTP {(int)response.StatusCode}.");
            }

            var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            if (!json.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException($"Port {config.Port} did not return an OpenAI model list.");
            }

            return data.EnumerateArray().Select(model => model.GetProperty("id").GetString()).OfType<string>().ToArray();
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConnectionError)
        {
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    internal async Task<StrataServer> StartAsync(StrataConfig config, Action? starting, CancellationToken cancellationToken)
    {
        // The five minutes only count once the server is being started; a model download before that can take much longer.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = deadline.Token;
        Func<Task>? stop = null;
        try
        {
            var expected = config.Managed ? installation.ExpectedModel(config) : config.ExpectedModel;
            var models = await FetchAsync(config, token);
            if (models is not null)
            {
                return new StrataServer(MatchModel(config, expected, models));
            }

            if (!config.Managed && config.Port != StrataConfig.DefaultPort)
            {
                throw new InvalidOperationException($"Starten via Start-Strata.ps1 kan alleen op poort 8080; start Strata zelf op poort {config.Port}.");
            }

            starting?.Invoke();
            if (config.Managed)
            {
                if (await EnsureModelAsync(config, null, fromSession: true, token))
                {
                    expected = installation.ExpectedModel(config);
                }

                deadline.CancelAfter(TimeSpan.FromMinutes(5));
                var process = await installation.StartServerAsync(config, token);
                stop = async () =>
                {
                    using (process)
                    {
                        await process.StopAsync();
                    }
                };
                while (true)
                {
                    if (process.HasExited)
                    {
                        throw new InvalidOperationException(process.Failure());
                    }

                    models = await FetchAsync(config, token);
                    if (models is { Length: > 0 })
                    {
                        return new StrataServer(MatchModel(config, expected, models), stop);
                    }

                    await Task.Delay(TimeSpan.FromSeconds(1), token);
                }
            }

            deadline.CancelAfter(TimeSpan.FromMinutes(5));
            stop = await StartManualAsync(config, token);
            do
            {
                models = await FetchAsync(config, token);
                if (models is { Length: > 0 })
                {
                    return new StrataServer(MatchModel(config, expected, models), stop);
                }

                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
            while (true);
        }
        catch (Exception ex)
        {
            if (stop is not null)
            {
                await stop();
            }

            if (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Strata did not expose the selected model within five minutes.", ex);
            }

            throw;
        }
    }

    // Makes sure the model of a managed profile is on disk: downloads it (or joins the download already running) when
    // the Strata catalog lists it as not installed, or as installed with an older file than the one offered now.
    // Returns whether a download ran. `modelId` is the settings button's choice; a start uses the profile's own.
    internal async Task<bool> EnsureModelAsync(StrataConfig config, string? modelId, bool fromSession, CancellationToken cancellationToken)
    {
        // Another model's download, or one just cancelled, is waited for and the catalog read again: it may have changed what is missing.
        while (true)
        {
            var machine = installation.ReadSettings();
            StrataCatalog catalog;
            try
            {
                catalog = (await installation.CatalogAsync(machine, cancellationToken)).Deserialize<StrataCatalog>()!;
            }
            catch (Exception ex) when (ex is not OperationCanceledException && fromSession && installation.HasProfile(config))
            {
                // A catalog that cannot be read must not stop a model that is already installed from starting.
                return false;
            }

            var id = modelId ?? config.ProfileTag;
            var model = catalog.Models.FirstOrDefault(row => row.Id == id)
                ?? throw new InvalidOperationException($"The model {id} is not in the Strata catalog. Choose a model in the Strata profile settings.");
            if (!model.NeedsDownload)
            {
                return false;
            }

            var device = catalog.Devices.SingleOrDefault(gpu => gpu.Name == machine.Device);
            try
            {
                if (await downloads.JoinAsync(model.Id, model.DownloadGiB,
                    (onLine, token) => installation.DownloadAsync(config, model.Family, model.Variant, device, token, onLine), fromSession, cancellationToken))
                {
                    return true;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException("The model download was cancelled.");
            }
        }
    }

    private static string MatchModel(StrataConfig config, string expected, string[] models) =>
        models.FirstOrDefault(model => string.Equals(model, expected, StringComparison.OrdinalIgnoreCase)) ??
        throw new InvalidOperationException($"Port {config.Port} is serving {string.Join(", ", models)}. Stop that server before starting {expected}.");

    private static async Task<Func<Task>> StartManualAsync(StrataConfig config, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Start-Strata.ps1 is available on Windows.");
        }

        var path = Path.GetFullPath(config.Directory);
        var launcher = Path.Combine(path, "Start-Strata.ps1");
        var stopper = Path.Combine(path, "Stop-Strata.ps1");
        var record = Path.Combine(path, "state", "server.pid.json");
        if (!File.Exists(launcher) || !File.Exists(stopper))
        {
            throw new InvalidOperationException("Strata scripts were not found. Select the installation folder or install a managed copy.");
        }

        if (File.Exists(record))
        {
            throw new InvalidOperationException("Strata already has a server record. Start or stop that server manually.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var launchTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        launchTimeout.CancelAfter(TimeSpan.FromMinutes(1));
        var output = await StrataProcess.RunAsync(StrataProcess.PowerShell(launcher, "-Model", config.Model), launchTimeout.Token);
        var identity = await File.ReadAllTextAsync(record, CancellationToken.None);
        using var document = JsonDocument.Parse(identity);
        var pid = document.RootElement.GetProperty("pid").GetInt32();
        if (OwnedPid().Match(output).Groups[1].Value != pid.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            throw new InvalidOperationException("Strata's launcher did not confirm ownership of the recorded process.");
        }

        return async () =>
        {
            if (File.Exists(record) && await File.ReadAllTextAsync(record) == identity)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                await StrataProcess.RunAsync(StrataProcess.PowerShell(stopper, "-Model", config.Model), timeout.Token);
            }
        };
    }

    [GeneratedRegex(@"\(PID (\d+)\)")]
    private static partial Regex OwnedPid();
}
