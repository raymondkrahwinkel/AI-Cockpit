using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cockpit.Plugin.StrataProvider;

internal sealed partial class StrataHost(StrataManagedInstallation installation)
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
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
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
