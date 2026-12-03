using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Cockpit.Plugin.Browser.UI.Runtime;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugin.Browser.Contracts;

namespace Cockpit.Plugin.Browser.UI;

// The plugin settings: which engine this plugin version brings, and whether it has aged past the point where updating
// is advised (AC-1727, information only), and whether agents get the Cockpit browser (AC-1712, saved on OK).
internal sealed class BrowserEngineInfoControl : UserControl, IPluginSettingsView
{
    // The backend half reads the same key (BrowserSettings); the UI half never references that assembly.
    private const string AgentsUseCockpitBrowserKey = "agentsUseCockpitBrowser";

    private readonly IPluginStorage _storage;
    private readonly BrowserSettings _settings;
    private readonly CheckBox _agentsUseCockpitBrowser;
    private readonly CheckBox _hardwareAcceleration;
    private readonly BrowserTabSession _tabSession;
    private readonly ComboBox _startupMode;
    private readonly TextBox _startPage;
    private readonly TextBox _agentNetworkAllowlist;
    private readonly TextBox _neverEvaluate;
    private readonly TextBox _productionDomains;
    private readonly TextBox _allowEvaluateInProduction;

    public BrowserEngineInfoControl(CefRuntimeCatalog catalog, IPluginStorage storage, BrowserTabSession tabSession)
    {
        _storage = storage;
        _settings = new BrowserSettings(storage);
        _tabSession = tabSession;
        _hardwareAcceleration = new CheckBox
        {
            Content = "Hardware acceleration",
            IsChecked = _settings.IsHardwareAccelerationEnabled,
        };
        ToolTip.SetTip(_hardwareAcceleration, "Use the GPU for the browser. Off by default on Linux. Restart Cockpit after changing this setting.");
        _agentsUseCockpitBrowser = new CheckBox
        {
            Content = "Agents use the Cockpit browser",
            IsChecked = storage.Get<bool?>(AgentsUseCockpitBrowserKey) ?? true,
        };
        ToolTip.SetTip(_agentsUseCockpitBrowser, "A session with Playwright MCP gets its own headless Chromium with an empty profile. Off: Playwright starts its own browser, as before.");
        _startupMode = new ComboBox
        {
            ItemsSource = new[] { "Restore previous tabs", "Empty new tab", "Start page (URL)" },
            SelectedIndex = (int)tabSession.StartupMode,
        };
        _startPage = new TextBox { Text = tabSession.StartPage, PlaceholderText = "https://example.com" };
        _startupMode.SelectionChanged += (_, _) => _startPage.IsVisible = _startupMode.SelectedIndex == (int)BrowserStartupMode.StartPage;
        _startPage.IsVisible = _startupMode.SelectedIndex == (int)BrowserStartupMode.StartPage;
        _agentNetworkAllowlist = new TextBox
        {
            AcceptsReturn = true,
            Text = string.Join(Environment.NewLine, _settings.AgentNetworkAllowlist),
            PlaceholderText = "dev.example.com:8080",
        };
        var domains = _settings.EvaluateDomains;
        _neverEvaluate = _DomainEditor(domains.Never);
        _productionDomains = _DomainEditor(domains.Production);
        _allowEvaluateInProduction = _DomainEditor(domains.AllowInProduction);

        var panel = new StackPanel
        {
            Margin = new Thickness(4),
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = "Browser engine", FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = $"CEF {catalog.CefVersion} · Chromium {catalog.ChromiumVersion}" },
                new TextBlock { Text = $"Built {catalog.BuildDate:yyyy-MM-dd}" },
            },
        };

        if (catalog.IsOutdated(DateOnly.FromDateTime(DateTime.Today)))
        {
            panel.Children.Add(new TextBlock { Text = "Engine outdated · update the plugin", Foreground = Brushes.OrangeRed });
        }

        panel.Children.Add(_hardwareAcceleration);
        panel.Children.Add(new TextBlock { Text = "Restart Cockpit to apply changes to hardware acceleration.", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "Agents", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        panel.Children.Add(_agentsUseCockpitBrowser);
        panel.Children.Add(new TextBlock { Text = "Agent network allowlist (one host, host:port or CIDR per line)", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_agentNetworkAllowlist);
        panel.Children.Add(new TextBlock { Text = "JavaScript evaluation (one host or domain per line, includes subdomains)", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock { Text = "Never allow JavaScript evaluation" });
        panel.Children.Add(_neverEvaluate);
        panel.Children.Add(new TextBlock { Text = "Production domains" });
        panel.Children.Add(_productionDomains);
        panel.Children.Add(new TextBlock { Text = "Allow evaluation requests in production" });
        panel.Children.Add(_allowEvaluateInProduction);
        panel.Children.Add(new TextBlock { Text = "On startup", FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        panel.Children.Add(_startupMode);
        panel.Children.Add(_startPage);
        Content = panel;
    }

    public bool TryStage(out Action? commit, out string? error)
    {
        var entries = _Entries(_agentNetworkAllowlist);
        if (entries.Any(entry => !NetworkAllowlist.IsValid(entry)))
        {
            commit = null;
            error = "Use a host, host:port or CIDR for each agent network allowlist entry.";
            return false;
        }
        var never = _Entries(_neverEvaluate);
        var production = _Entries(_productionDomains);
        var exceptions = _Entries(_allowEvaluateInProduction);
        if (never.Concat(production).Concat(exceptions).Any(entry => BrowserEvaluatePolicy.NormalizeHost(entry) is null))
        {
            commit = null;
            error = "Use an IP address, host or domain on each JavaScript evaluation line.";
            return false;
        }
        var useCockpitBrowser = _agentsUseCockpitBrowser.IsChecked ?? true;
        var hardwareAcceleration = _hardwareAcceleration.IsChecked == true;
        var startupMode = Enum.IsDefined(typeof(BrowserStartupMode), _startupMode.SelectedIndex)
            ? (BrowserStartupMode)_startupMode.SelectedIndex
            : BrowserStartupMode.RestorePreviousTabs;
        var startPage = string.IsNullOrWhiteSpace(_startPage.Text) ? BrowserModel.StartAddress : _startPage.Text;
        commit = () =>
        {
            _storage.Set(AgentsUseCockpitBrowserKey, useCockpitBrowser);
            _settings.IsHardwareAccelerationEnabled = hardwareAcceleration;
            _settings.SaveAgentNetworkAllowlist(entries);
            _settings.EvaluateDomains = new(never, production, exceptions);
            _tabSession.Configure(startupMode, startPage);
        };
        error = null;
        return true;
    }

    private static TextBox _DomainEditor(string[] entries) =>
        new() { AcceptsReturn = true, Text = string.Join(Environment.NewLine, entries) };

    private static string[] _Entries(TextBox box) =>
        (box.Text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
