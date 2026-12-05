using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cockpit.Plugin.StrataProvider;

internal sealed class StrataManagedInstallation
{
    private const string BootstrapRelease = "https://github.com/Niko1221/Strata/releases/download/v0.2.24";
    private const string BootstrapHash = "231B6323ECD99B42AC645056A9C5D162B2E1610AD6D4A8956B24DE996C86DDE9";
    private static readonly HttpClient Downloads = new();
    private readonly string _root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cockpit", "Strata");
    private readonly object _settingsLock = new();

    private string InstallDirectory => Path.Combine(_root, "install");
    private string Components => Path.Combine(_root, "components");
    private string BootstrapTerminal => Path.Combine(_root, "terminal", "current");
    private string Python(string terminal) => Path.Combine(terminal, "python", "python.exe");
    private string SettingsPath => Path.Combine(_root, "machine.json");
    internal bool IsInstalled => OperatingSystem.IsWindows() && File.Exists(Python(BootstrapTerminal));

    internal StrataMachineSettings ReadSettings()
    {
        lock (_settingsLock)
        {
            return File.Exists(SettingsPath)
                ? JsonSerializer.Deserialize<StrataMachineSettings>(File.ReadAllText(SettingsPath)) ?? new()
                : new();
        }
    }

    internal void WriteSettings(StrataMachineSettings settings)
    {
        if (settings.VramReserveMiB < 0 || settings.RamReserveGiB < 0 || settings.CoreReserve < 0)
        {
            throw new InvalidOperationException("Hardware reserves must be zero or greater.");
        }

        lock (_settingsLock)
        {
            Directory.CreateDirectory(_root);
            var pending = SettingsPath + ".tmp";
            File.WriteAllText(pending, JsonSerializer.Serialize(settings));
            File.Move(pending, SettingsPath, overwrite: true);
        }
    }

    internal async Task InstallAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Managed Strata installation is available on Windows.");
        }

        if (!IsInstalled)
        {
            Directory.CreateDirectory(_root);
            var installer = Path.Combine(_root, $"install-{Guid.NewGuid():N}.ps1");
            try
            {
                var bytes = await Downloads.GetByteArrayAsync(BootstrapRelease + "/install.ps1", cancellationToken);
                if (Convert.ToHexString(SHA256.HashData(bytes)) != BootstrapHash)
                {
                    throw new InvalidOperationException("Strata's bootstrap installer has an unexpected SHA-256.");
                }

                await File.WriteAllBytesAsync(installer, bytes, cancellationToken);
                var info = Isolate(StrataProcess.PowerShell(installer));
                info.Environment["STRATA_NO_PATH"] = "1";
                info.Environment["STRATA_FEED"] = BootstrapRelease;
                await StrataProcess.RunAsync(info, cancellationToken);
            }
            finally
            {
                File.Delete(installer);
            }
        }

        await UpdateAsync(cancellationToken);
    }

    internal Task<string> VersionsAsync(CancellationToken cancellationToken) =>
        StrataProcess.RunAsync(Cli("update", "--check"), cancellationToken);

    internal async Task<bool> HasUpdateAsync(CancellationToken cancellationToken)
    {
        var raw = await StrataProcess.RunAsync(Cli("update", "--check", "--output", "json"), cancellationToken);
        using var parsed = JsonDocument.Parse(raw);
        var report = parsed.RootElement;
        return new[] { "engine", "control" }.Any(name =>
            report.GetProperty(name).GetProperty("status").GetString() is "available" or "install");
    }

    internal Task<string> UpdateAsync(CancellationToken cancellationToken) =>
        StrataProcess.RunAsync(Cli("update", "--yes"), cancellationToken);

    internal async Task<JsonElement> CatalogAsync(StrataMachineSettings settings, CancellationToken cancellationToken)
    {
        var terminal = ActiveTerminal();
        var script = await File.ReadAllTextAsync(Path.Combine(AppContextForPlugin, "Catalog.py"), cancellationToken);
        var info = Isolate(StrataProcess.Create(Python(terminal),
            ["-B", "-c", script, terminal, JsonSerializer.Serialize(settings)]));
        var json = await StrataProcess.RunAsync(info, cancellationToken);
        return JsonSerializer.Deserialize<JsonElement>(json);
    }

    internal async Task DownloadAsync(StrataConfig config, string family, string variant, StrataDevice? gpu, CancellationToken cancellationToken)
    {
        if (!StrataConfig.IsCatalogKey(family) || !StrataConfig.IsCatalogKey(variant))
        {
            throw new InvalidOperationException("Choose a model from the Strata catalog.");
        }

        var terminal = ActiveTerminal();
        var settings = ReadSettings();
        var options = new List<string>
        {
            Path.Combine(terminal, "setup.py"), "--setup", "--family", family, "--model", variant, "--yes",
            "--no-start", "--no-browser", "--parallel", "1", "--vision", "no", "--host", "127.0.0.1",
            "--port", Number(config.Port), "--context", Number(config.Context), "--data-dir", Path.Combine(_root, "models"),
            "--vram-reserve-mib", Number(settings.VramReserveMiB),
        };
        if (gpu is not null)
        {
            options.AddRange(["--gpu", Number(gpu.Index)]);
            if (gpu.Backend is { } backend)
            {
                options.AddRange(["--backend", backend]);
            }
        }

        var info = Isolate(StrataProcess.Create(Python(terminal), options));
        info.Environment["STRATA_CONTROL_INSTALL"] = "1";
        await StrataProcess.RunAsync(info, cancellationToken);
    }

    internal string ExpectedModel(StrataConfig config)
    {
        var path = ProfilePath(config);
        if (!File.Exists(path))
        {
            return config.ExpectedModel;
        }

        using var json = JsonDocument.Parse(File.ReadAllText(path));
        return json.RootElement.GetProperty("model_name").GetString() ?? config.ExpectedModel;
    }

    internal async Task<RunningServer> StartServerAsync(StrataConfig config, CancellationToken cancellationToken)
    {
        var source = ProfilePath(config);
        if (!File.Exists(source))
        {
            throw new InvalidOperationException("Download the selected model in the Strata profile settings before starting it.");
        }

        var profile = JsonNode.Parse(File.ReadAllText(source))!.AsObject();
        var args = profile["args"]!.AsArray();
        SetArgument(args, "--max-context", Number(config.Context));
        SetArgument(args, "--kv", config.KvCache);
        SetArgument(args, "--prefill", config.Batch is { } batch ? Number(batch) : null);
        SetArgument(args, "--resident-budget-gib", config.Offload);
        var settings = ReadSettings();
        SetArgument(args, "--vram-reserve-mib", Number(settings.VramReserveMiB));
        if (settings.Device is not null)
        {
            var catalog = (await CatalogAsync(settings, cancellationToken)).Deserialize<StrataCatalog>()!;
            var device = catalog.Devices.Single(gpu => gpu.Name == settings.Device);
            if (device.Backend is { } backend && profile["backend"]?.GetValue<string>() is { } configured && backend != configured)
            {
                throw new InvalidOperationException("The selected GPU needs another backend. Prepare this model for that GPU in the Strata settings.");
            }

            if (device.Backend == "hip" && !device.NativeHip)
            {
                throw new InvalidOperationException("The HIP engine could not verify the selected GPU. Check the installed engine and driver.");
            }

            profile["gpu"] = device.Index;
            profile.Remove("gpus");
            profile.Remove("gpu_roles");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var runtime = Path.Combine(_root, "runtime");
        Directory.CreateDirectory(runtime);
        var runConfig = Path.Combine(runtime, $"cockpit-{config.Port}-{Guid.NewGuid():N}.json");
        File.WriteAllText(runConfig, profile.ToJsonString());

        try
        {
            var info = Cli("serve", "--profile", runConfig, "--host", "127.0.0.1", "--port", Number(config.Port), "--output", "jsonl");
            if (config.Threads is { } threads)
            {
                info.Environment["OMP_NUM_THREADS"] = Number(threads);
            }

            return new RunningServer(info, runConfig);
        }
        catch
        {
            File.Delete(runConfig);
            throw;
        }
    }

    private string ProfilePath(StrataConfig config)
    {
        var tag = config.Model switch
        {
            "qwen36" when config.Variant is null => "qwen36-ud-q4_k_xl",
            "flash" when config.Variant is null => "q2_0",
            _ => config.Model,
        };
        return Path.Combine(InstallDirectory, $"strata-{tag}.json");
    }

    private ProcessStartInfo Cli(params string[] args)
    {
        if (!IsInstalled)
        {
            throw new InvalidOperationException("Install managed Strata first.");
        }

        var terminal = ActiveTerminal();
        return Isolate(StrataProcess.Create(Python(terminal), [Path.Combine(terminal, "strata.py"), .. args]));
    }

    private string ActiveTerminal()
    {
        var control = Path.Combine(Components, "control");
        var pointer = Path.Combine(control, "active.json");
        if (File.Exists(pointer))
        {
            using var json = JsonDocument.Parse(File.ReadAllText(pointer));
            var folder = json.RootElement.GetProperty("folder").GetString();
            if (StrataConfig.IsCatalogKey(folder))
            {
                var terminal = Path.Combine(control, folder!);
                if (File.Exists(Python(terminal)) && File.Exists(Path.Combine(terminal, "strata.py")))
                {
                    return terminal;
                }
            }
        }

        return BootstrapTerminal;
    }

    private ProcessStartInfo Isolate(ProcessStartInfo info)
    {
        foreach (var name in info.Environment.Keys.Where(key => key.StartsWith("STRATA_", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            info.Environment.Remove(name);
        }

        info.WorkingDirectory = _root;
        info.Environment.Remove("PYTHONHOME");
        info.Environment.Remove("PYTHONPATH");
        info.Environment["PYTHONNOUSERSITE"] = "1";
        info.Environment["PYTHONUTF8"] = "1";
        info.Environment["STRATA_UPDATE_CHECK"] = "0";
        info.Environment["STRATA_EXIT_WITH_PARENT"] = "1";
        info.Environment["STRATA_COMPONENTS_DIR"] = Components;
        info.Environment["STRATA_DATA_DIR"] = _root;
        info.Environment["STRATA_HOME"] = _root;
        info.Environment["STRATA_SETTINGS_FILE"] = Path.Combine(_root, "settings.json");
        info.Environment["STRATA_INSTALL_DIR"] = InstallDirectory;
        info.Environment["STRATA_RUNTIME_DIR"] = Path.Combine(_root, "runtime");
        info.Environment["STRATA_PROFILE_DIR"] = Path.Combine(_root, "profiles");
        info.Environment["STRATA_NO_HANDOVER"] = "1";
        return info;
    }

    private static string AppContextForPlugin => Path.GetDirectoryName(typeof(StrataManagedInstallation).Assembly.Location)!;
    private static string Number(int number) => number.ToString(CultureInfo.InvariantCulture);

    private static void SetArgument(JsonArray args, string name, string? value)
    {
        if (value is null)
        {
            return;
        }

        for (var index = 0; index + 1 < args.Count; index++)
        {
            if (args[index]?.GetValue<string>() == name)
            {
                args[index + 1] = value;
                return;
            }
        }

        args.Add(name);
        args.Add(value);
    }

    internal sealed class RunningServer : IDisposable
    {
        private readonly Process _process;
        private readonly string _config;
        private string _lastOutput = "";
        private string _lastError = "";

        internal RunningServer(ProcessStartInfo info, string config)
        {
            _config = config;
            _process = new Process { StartInfo = info };
            _process.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _lastOutput = e.Data; };
            _process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _lastError = e.Data; };
            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }

        internal bool HasExited => _process.HasExited;

        internal string Failure()
        {
            _process.WaitForExit();
            return StrataProcess.Failure(_process.ExitCode, _lastError, _lastOutput);
        }

        internal Task StopAsync() => StrataProcess.StopAsync(_process);

        public void Dispose()
        {
            _process.Dispose();
            File.Delete(_config);
        }
    }
}
