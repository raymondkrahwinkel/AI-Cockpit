using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Threading;
using Cockpit.Plugins.Abstractions.Sessions;
using Cockpit.Plugins.Abstractions.UI;

namespace Cockpit.Plugin.StrataProvider.UI;

public sealed class StrataProviderUi : ICockpitPluginUi
{
    public void InitializeUi(ICockpitUiHost host) =>
        host.AddProviderConfigView(StrataConfig.ProviderId, json => new StrataProviderConfigView(StrataConfig.Read(json), host.Channel));
}

internal sealed class StrataProviderConfigView : IPluginProviderConfigView
{
    private readonly IPluginUiChannel _channel;
    private readonly StackPanel _view = new() { Spacing = 8 };
    private readonly StackPanel _manual = new() { Spacing = 8 };
    private readonly StackPanel _managed = new() { Spacing = 8 };
    private readonly TextBox _directory;
    private readonly NumericUpDown _port;
    private readonly CheckBox _useManaged;
    private readonly ComboBox _scriptModel;
    private readonly ComboBox _models = new() { PlaceholderText = "Choose a model" };
    private readonly ComboBox _devices = new() { PlaceholderText = "Automatic" };
    private readonly NumericUpDown _context;
    private readonly TextBox _kv;
    private readonly NumericUpDown _batch;
    private readonly TextBox _offload;
    private readonly NumericUpDown _threads;
    private readonly NumericUpDown _vramReserve = Number(3072);
    private readonly NumericUpDown _ramReserve = Number(10);
    private readonly NumericUpDown _coreReserve = Number(1);
    private readonly CheckBox _automaticUpdates = new() { Content = "Update automatically when idle" };
    private readonly TextBlock _status = ProviderConfigStatus.CreateLine();
    private readonly TextBlock _hardware = ProviderConfigStatus.CreateLine();
    private readonly TextBlock _advice = ProviderConfigStatus.CreateLine();
    private readonly TextBlock _downloadStatus = ProviderConfigStatus.CreateLine();
    private bool _downloading;
    private CancellationTokenSource _detached = new();
    private IDisposable? _progress;
    private StrataCatalog? _catalog;
    private string? _selectedDevice;
    private readonly StrataConfig _existing;
    private bool _restoring;

    public Control View => _view;

    internal StrataProviderConfigView(StrataConfig existing, IPluginUiChannel channel)
    {
        _existing = existing;
        _channel = channel;
        if (existing.Managed) _models.PlaceholderText = existing.Model;
        _directory = new TextBox { Text = existing.Directory };
        _port = Number(existing.Port, 1, 65535);
        _context = Number(existing.Context, 1);
        _kv = new TextBox { Text = existing.KvCache, PlaceholderText = "Automatic" };
        _batch = Number(existing.Batch, 1);
        _offload = new TextBox { Text = existing.Offload, PlaceholderText = "Automatic" };
        _threads = Number(existing.Threads, 1);
        _useManaged = new CheckBox { Content = "Use Cockpit-managed Strata", IsChecked = existing.Managed };
        _scriptModel = new ComboBox
        {
            ItemsSource = new[] { "qwen36", "flash" },
            SelectedItem = existing.Model == "flash" ? "flash" : "qwen36",
        };

        _manual.Children.Add(Field("Install folder", _directory));
        _manual.Children.Add(Field("Model", _scriptModel));

        _managed.Children.Add(Buttons(
            Button("Install Strata", async () =>
            {
                var status = await StatusAsync("install");
                if (status.Installed) _useManaged.IsChecked = true;
            }),
            Button("Check versions", () => StatusAsync("versions")),
            Button("Update", () => StatusAsync("update"))));
        _managed.Children.Add(_automaticUpdates);
        _managed.Children.Add(Field("GPU", _devices));
        _managed.Children.Add(Field("VRAM reserve (MiB)", _vramReserve));
        _managed.Children.Add(Field("RAM reserve (GiB)", _ramReserve));
        _managed.Children.Add(Field("CPU core reserve", _coreReserve));
        _managed.Children.Add(Buttons(Button("Load Strata catalog", LoadCatalogAsync), Button("Save hardware choices", SaveHardwareAsync)));
        _managed.Children.Add(_hardware);
        _managed.Children.Add(Field("Model variant", _models));
        _managed.Children.Add(_advice);
        _managed.Children.Add(Button("Download selected model", DownloadAsync));
        _managed.Children.Add(_downloadStatus);
        _managed.Children.Add(Field("Context tokens", _context));
        _managed.Children.Add(Field("KV cache format", _kv));
        _managed.Children.Add(Field("Prompt batch", _batch));
        _managed.Children.Add(Field("Expert RAM budget (GiB)", _offload));
        _managed.Children.Add(Field("CPU threads", _threads));

        _view.Children.Add(_useManaged);
        _view.Children.Add(Field("Loopback port", _port));
        _view.Children.Add(_manual);
        _view.Children.Add(_managed);
        _view.Children.Add(Button("Fetch running models", FetchAsync));
        _view.Children.Add(_status);

        _models.SelectionChanged += (_, _) => SelectModel();
        _useManaged.IsCheckedChanged += (_, _) => UpdateVisibility();
        // Manage Profiles keeps this view alive while another profile is shown, so token and progress subscription are per attach.
        _view.AttachedToVisualTree += async (_, _) =>
        {
            _progress?.Dispose();
            _detached = new CancellationTokenSource();
            _progress = channel.Subscribe("download.progress", e => Dispatcher.UIThread.Post(() =>
            {
                if (_downloading) ProviderConfigStatus.Set(_downloadStatus, $"Downloading… {e.Payload.GetString()}", true);
            }));
            await RunAsync(async () => ApplyMachine((await StatusAsync("status")).Machine));
        };
        _view.DetachedFromVisualTree += (_, _) =>
        {
            _detached.Cancel();
            _progress?.Dispose();
            _progress = null;
        };
        UpdateVisibility();
    }

    public bool TryGetConfigJson(out string configJson)
    {
        var config = CurrentConfig();
        configJson = JsonSerializer.Serialize(config);
        return config.IsValid();
    }

    private StrataConfig CurrentConfig()
    {
        var selected = _models.SelectedItem as StrataModel;
        var managed = _useManaged.IsChecked == true;
        return new StrataConfig
        {
            Managed = managed,
            Directory = string.IsNullOrWhiteSpace(_directory.Text) ? StrataConfig.DefaultDirectory : _directory.Text.Trim(),
            Model = managed ? selected?.Id ?? (_existing.Managed ? _existing.Model : "qwen36") : (string)_scriptModel.SelectedItem!,
            Variant = managed ? selected?.Variant ?? _existing.Variant : null,
            Port = (int)(_port.Value ?? StrataConfig.DefaultPort),
            Context = (int)(_context.Value ?? 65536),
            KvCache = Clean(_kv.Text),
            Batch = (int?)_batch.Value,
            Offload = Clean(_offload.Text),
            Threads = (int?)_threads.Value,
        };
    }

    private async Task FetchAsync()
    {
        var reply = await InvokeAsync("fetch");
        _status.Text = reply.ValueKind == JsonValueKind.Null ? "Strata draait niet; start een sessie of de server" :
            string.Join(Environment.NewLine, reply.Deserialize<string[]>()!);
    }

    private async Task LoadCatalogAsync()
    {
        _catalog = (await InvokeAsync("catalog", CurrentMachine())).Deserialize<StrataCatalog>()!;
        var chosen = CurrentConfig().Model;
        var items = _catalog.Devices.Select(gpu => gpu.ToString()).Prepend("Automatic").ToArray();
        _devices.ItemsSource = items;
        _devices.SelectedIndex = 0;
        var index = Array.FindIndex(_catalog.Devices, gpu => gpu.Name == _selectedDevice);
        if (index >= 0) _devices.SelectedIndex = index + 1;
        _models.ItemsSource = _catalog.Models;
        _restoring = true;
        _models.SelectedItem = _catalog.Models.FirstOrDefault(model => model.Id == chosen);
        _restoring = false;
        _hardware.Text = $"{_catalog.Backend ?? "Backend undetected"} · {_catalog.RamGiB:0.#} GiB RAM · {_catalog.Cores} CPU cores";
        _status.Text = $"{_catalog.Models.Length} variants from the Strata catalog.";
    }

    private void SelectModel()
    {
        if (_models.SelectedItem is not StrataModel model || _catalog is null)
        {
            _advice.Text = "";
            return;
        }

        string verdict = model.Verdict switch
        {
            "fits" => "Can run",
            "no" => "Cannot run within the reserve",
            _ => "May be tight",
        };
        _advice.Text = $"{verdict}. {model.Reason}\n" +
            $"Download {model.DownloadGiB:0.#} GB · VRAM {model.VramGiB:0.#} GiB · RAM {model.RamGiB:0.#} GiB · CPU budget {_catalog.Threads} threads\n" +
            Performance(model, _catalog);
        if (!_restoring)
        {
            _context.Value = _catalog.SuggestedContext;
            _threads.Value = _catalog.Threads > 0 ? _catalog.Threads : null;
            _offload.Text = null;
            _batch.Value = null;
            _kv.Text = null;
        }
    }

    private static string Performance(StrataModel model, StrataCatalog catalog)
    {
        if (catalog.Backend == "hip" && catalog.Cores == 8 &&
            catalog.Devices.Any(gpu => gpu.Name.Contains("RX 7900 XT", StringComparison.OrdinalIgnoreCase)))
        {
            return model.Id switch
            {
                "qwen36-ud-q4_k_xl" => "Reference at 64k on RX 7900 XT: about 2½ min to start, 26–32 tokens/s in the speed run.",
                "q2_0" => "Reference at 64k on RX 7900 XT: 25–73 tokens/s in the speed run, depending on prompt reuse.",
                _ => "Start time and tokens/s have not been measured for this variant.",
            };
        }

        return "Start time and tokens/s have not been measured for this hardware.";
    }

    private async Task DownloadAsync()
    {
        // After reopening nothing is selected until the catalog is loaded; the backend resolves the id itself.
        var modelId = (_models.SelectedItem as StrataModel)?.Id ?? CurrentConfig().Model;
        var attach = _detached; // a re-attach swaps _detached; the download must stop if the attach it was clicked in ended
        _downloading = true;
        ProviderConfigStatus.Set(_downloadStatus, "Downloading… this can take several minutes.", true);
        try
        {
            await SaveHardwareAsync();
            attach.Token.ThrowIfCancellationRequested();
            var result = (await InvokeAsync("download", modelId: modelId)).Deserialize<StrataInstallationStatus>()!;
            ProviderConfigStatus.Set(_downloadStatus, result.Message ?? "", result.Message == "Model downloaded.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ProviderConfigStatus.Set(_downloadStatus, ex.Message, false);
        }
        catch (OperationCanceledException)
        {
            // Detached mid-download: reopening must not keep claiming a download is running.
            _downloadStatus.Text = "";
            throw;
        }
        finally
        {
            _downloading = false;
        }
    }

    private async Task SaveHardwareAsync() => ApplyMachine((await StatusAsync("machine", CurrentMachine())).Machine);

    private StrataMachineSettings CurrentMachine() =>
        new(_catalog is null ? _selectedDevice : _devices.SelectedIndex > 0 ? _catalog.Devices[_devices.SelectedIndex - 1].Name : null,
            (int)(_vramReserve.Value ?? 3072), (int)(_ramReserve.Value ?? 10), (int)(_coreReserve.Value ?? 1), _automaticUpdates.IsChecked == true);

    private void ApplyMachine(StrataMachineSettings settings)
    {
        _selectedDevice = settings.Device;
        _automaticUpdates.IsChecked = settings.AutoUpdate;
        _vramReserve.Value = settings.VramReserveMiB;
        _ramReserve.Value = settings.RamReserveGiB;
        _coreReserve.Value = settings.CoreReserve;
    }

    private async Task<StrataInstallationStatus> StatusAsync(string action, StrataMachineSettings? machine = null)
    {
        var status = (await InvokeAsync(action, machine)).Deserialize<StrataInstallationStatus>()!;
        _status.Text = status.Message ?? (status.Installed ? "Managed Strata installed." : "");
        return status;
    }

    private Task<JsonElement> InvokeAsync(string action, StrataMachineSettings? machine = null, string? modelId = null) =>
        _channel.InvokeAsync("settings", JsonSerializer.SerializeToElement(new
        {
            Action = action,
            Request = new StrataSettingsRequest(CurrentConfig(), machine, modelId),
        }), _detached.Token);

    private void UpdateVisibility()
    {
        _managed.IsVisible = _useManaged.IsChecked == true;
        _manual.IsVisible = !_managed.IsVisible;
    }

    private Button Button(string label, Func<Task> command)
    {
        var button = new Button { Content = label };
        button.Click += async (_, _) => await RunAsync(command);
        return button;
    }

    private async Task RunAsync(Func<Task> command)
    {
        _view.IsEnabled = false;
        var attach = _detached; // a re-attach swaps _detached; judge cancellation against the token this command started with
        try
        {
            await command();
        }
        catch (OperationCanceledException) when (attach.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
        }
        finally
        {
            _view.IsEnabled = true;
        }
    }

    private static NumericUpDown Number(int? value, int minimum = 0, int maximum = int.MaxValue) =>
        new() { Value = value, Minimum = minimum, Maximum = maximum, Increment = 1, FormatString = "0" };

    private static StackPanel Field(string title, Control field) => new() { Spacing = 3, Children = { new TextBlock { Text = title }, field } };

    private static WrapPanel Buttons(params Button[] buttons)
    {
        var panel = new WrapPanel { ItemSpacing = 6, LineSpacing = 6 };
        foreach (var button in buttons) panel.Children.Add(button);
        return panel;
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
