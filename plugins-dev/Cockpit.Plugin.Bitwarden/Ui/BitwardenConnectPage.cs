using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Cockpit.Plugins.Abstractions.ManagedCli;
using Cockpit.Plugins.Abstractions.UI;
using Cockpit.Plugins.Abstractions.Vault;

namespace Cockpit.Plugin.Bitwarden.UI;

// AC-2453: the connections (one Secrets Manager project read by one machine-account token each), and adding more: test a
// token, see which projects it reads, add one connection per project. The token is sent to the backend on Test and Add only;
// it stays in the field so the same token can add another project, and is never read back.
internal sealed class BitwardenConnectPage : UserControl
{
    private const string InstallPage = "https://bitwarden.com/help/secrets-manager-cli/";
    private const string EuServer = "EU";
    private const string CustomServer = "Custom address";

    private readonly IPluginUiChannel _channel;
    private readonly ChannelVaultContext _context;
    private readonly TextBox _token = new() { PasswordChar = '•', PlaceholderText = "0.…", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _server = new()
    {
        ItemsSource = new[] { "US", EuServer, CustomServer },
        SelectedIndex = 0,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    private readonly TextBox _serverAddress = new() { PlaceholderText = "https://bitwarden.example.com", IsVisible = false };
    private readonly Button _test = new() { Content = "Test connection", VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBox _label = new() { PlaceholderText = "Label (optional, defaults to the project name)", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _connections = new() { Spacing = 8 };
    private readonly StackPanel _result = new() { Spacing = 6 };
    private readonly TextBlock _summary = _Text(string.Empty, 12.5);
    private readonly ContentControl _cliPanel = new();
    private readonly Func<Control>? _createManagedCli;
    private string? _testedToken;
    private string? _testedServer;
    private int _generation;

    // createManagedCli builds the host's Install / Update / Remove panel for bws; a scene leaves it out.
    public BitwardenConnectPage(IPluginUiChannel channel, Func<Control>? createManagedCli)
    {
        _channel = channel;
        _createManagedCli = createManagedCli;
        _cliPanel.Content = createManagedCli?.Invoke();
        _context = new ChannelVaultContext(channel);
        // The button keeps its own width; a long token scrolls inside the field instead of pushing the button off.
        var tokenRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        tokenRow.Children.Add(_token);
        Grid.SetColumn(_test, 1);
        tokenRow.Children.Add(_test);
        _test.Click += async (_, _) => await TestAsync();
        _token.TextChanged += (_, _) => _DropStaleResult();
        _server.SelectionChanged += (_, _) =>
        {
            _serverAddress.IsVisible = _server.SelectedItem is CustomServer;
            _DropStaleResult(serverChoiceChanged: true);
        };
        _serverAddress.TextChanged += (_, _) => _DropStaleResult();
        _context.AvailabilityChanged += (_, _) => Dispatcher.UIThread.Post(_ApplyAvailability);

        // No ScrollViewer: the host dialog already wraps every settings view in one.
        Content = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new VaultEncryptionRequiredPanel(_context),
                _Text("Lets your agents use secrets from Bitwarden Secrets Manager projects through Cockpit's vault. Agents get names; the value goes only into a process when it starts.", 12.5),
                _Text("Use separate projects for agents. Create a project that holds only what agents may use, for example Agents, and move those secrets into it. Then create a machine account in Bitwarden that can read only that project. Never give it your other projects: whatever a connected project holds, an approved agent process can receive.", 11.5),
                _Heading("CONNECTIONS"),
                _summary,
                _connections,
                _Text("Agents name a secret as bws://<label>/<name>. A bare name works only while it is unique across connections; otherwise it is refused as ambiguous. Creating or updating items is off by default per connection, needs the account's create/update permissions, and never deletes anything. The bws CLI receives a written value (the whole JSON bundle for multi-field items) in its process arguments, visible to local process inspection; Cockpit never returns it to agents.", 11),
                _Heading("ADD A CONNECTION"),
                new Label { Content = "Server", Target = _server },
                _server,
                _serverAddress,
                tokenRow,
                _Text("An access token of a machine account, created in Bitwarden Secrets Manager under Machine accounts › Access tokens. Stored encrypted with your other credentials (Options › Security); agents and the vault MCP can never read it. Needs the Secrets Manager CLI (bws), which Cockpit can install.", 11),
                _cliPanel,
                _label,
                _result,
            },
        };
        _ = _RefreshAsync();
    }

    internal TextBox Token => _token;

    private string? _SelectedServer => _server.SelectedItem switch
    {
        EuServer => "eu",
        CustomServer => _serverAddress.Text?.Trim() ?? string.Empty,
        _ => null,
    };

    // A result and its Add buttons belong to the token and server that were tested; changing either drops them, and bumps the
    // generation so an answer still on its way is discarded too.
    private void _DropStaleResult(bool serverChoiceChanged = false)
    {
        if (serverChoiceChanged || _token.Text != _testedToken || _SelectedServer != _testedServer)
        {
            _generation++;
            _result.Children.Clear();
        }
    }

    private async Task _RefreshAsync()
    {
        if (await _CallAsync<StatusReply>(BitwardenChannel.Status, null) is { } status)
        {
            _ApplyStatus(status);
        }
    }

    private void _ApplyStatus(StatusReply status)
    {
        _context.Availability = Enum.TryParse<VaultAvailability>(status.Availability, out var availability) ? availability : VaultAvailability.EncryptionOff;
        _summary.Text = status.Connections.Count == 0
            ? "No connections yet. Test a token below to see which projects it reads; nothing is saved until you add one."
            : $"{status.Connections.Count} connection{(status.Connections.Count == 1 ? string.Empty : "s")}. Removing one here never deletes anything in Bitwarden.";
        _connections.Children.Clear();
        foreach (var connection in status.Connections)
        {
            _connections.Children.Add(_Row(connection));
        }

        if (status.Error is { } error)
        {
            _result.Children.Add(_Notice($"Not added: {error}.", isError: true));
        }

        _ApplyAvailability();
    }

    private Border _Row(ConnectionInfo connection)
    {
        var state = _Text(string.Empty, 12);
        _ShowState(state, connection.Error);
        var writes = new CheckBox { Content = "Allow agents to create and update items", IsChecked = connection.AllowWrites };
        writes.IsCheckedChanged += async (_, _) =>
        {
            if (await _CallAsync<StatusReply>(BitwardenChannel.SetWrites, new WritesRequest(connection.Label, writes.IsChecked == true)) is { } status)
            {
                _ApplyStatus(status);
            }
        };
        var test = new Button { Content = "Test" };
        test.Click += async (_, _) =>
        {
            test.IsEnabled = false;
            state.Text = "Testing…";
            var checkedInfo = await _CallAsync<ConnectionInfo>(BitwardenChannel.Check, new LabelRequest(connection.Label));
            _ShowState(state, checkedInfo is null ? "connection not found" : checkedInfo.Error);
            test.IsEnabled = true;
        };
        var remove = new Button { Content = "Remove" };
        ToolTip.SetTip(remove, "Removes this connection from Cockpit. Nothing in Bitwarden is deleted.");
        remove.Click += async (_, _) =>
        {
            if (await _CallAsync<StatusReply>(BitwardenChannel.Remove, new LabelRequest(connection.Label)) is { } status)
            {
                _ApplyStatus(status);
            }
        };
        var row = new Border
        {
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = $"{connection.Label} · project {connection.Project}", FontSize = 12.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    state,
                    new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { writes, test, remove } },
                },
            },
        };
        row.Bind(Border.BorderBrushProperty, row.GetResourceObservable("CockpitTextFaintBrush"));
        return row;
    }

    private static void _ShowState(TextBlock state, string? error)
    {
        state.Text = error is null ? "Connected · machine account" : $"Error: {error}";
        state.Bind(TextBlock.ForegroundProperty, state.GetResourceObservable(error is null ? "CockpitTextPrimaryBrush" : "CockpitStatusErrorBrush"));
    }

    private void _ApplyAvailability()
    {
        var open = _context.Availability == VaultAvailability.Available;
        _token.IsEnabled = open;
        _test.IsEnabled = open;
        _label.IsEnabled = open;
        _server.IsEnabled = open;
        _serverAddress.IsEnabled = open;
        _connections.IsEnabled = open;
        _result.IsEnabled = open;
    }

    internal async Task TestAsync()
    {
        _result.Children.Clear();
        var token = _token.Text ?? string.Empty;
        var server = _SelectedServer;
        _testedToken = _token.Text;
        _testedServer = server;
        var generation = ++_generation;
        if (_server.SelectedItem is CustomServer
            && (!Uri.TryCreate(server, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps))
        {
            _result.Children.Add(_Notice("Enter a valid HTTPS server address.", isError: true));
            return;
        }

        _test.IsEnabled = false;
        var reply = await _CallAsync<TestReply>(BitwardenChannel.Test, new TokenRequest(token, server));
        _ApplyAvailability();
        if (reply is null || generation != _generation)
        {
            return;
        }

        if (!reply.Ok)
        {
            _result.Children.Add(_Failure($"Could not check the token: {reply.Error}.", reply.Error));
            return;
        }

        if (reply.Projects.Count == 0)
        {
            _result.Children.Add(_Notice("This token reads no project. Give its machine account access to a project in Bitwarden, then test again.", isError: true));
            return;
        }

        _result.Children.Add(_Text(reply.Projects.Count == 1
            ? "This token reads one project. Add it as a connection:"
            : $"This token reads {reply.Projects.Count} projects. Add each one agents may use as its own connection; the token is stored once per connection, encrypted.", 12));
        foreach (var project in reply.Projects)
        {
            var add = new Button { Content = $"Add {project.Name}" };
            add.Classes.Add("Accent");
            add.Click += async (_, _) => await _AddAsync(project, add, token, server);
            _result.Children.Add(new WrapPanel
            {
                ItemSpacing = 8,
                LineSpacing = 6,
                Children = { new TextBlock { Text = $"{project.Name} · {project.Secrets} secrets", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center }, add },
            });
        }
    }

    private async Task _AddAsync(ProjectInfo project, Button add, string token, string? server)
    {
        add.IsEnabled = false;
        var status = await _CallAsync<StatusReply>(BitwardenChannel.Add, new AddRequest(token, project.Id, _label.Text, server));
        if (status is null)
        {
            add.IsEnabled = true;
            return;
        }

        _ApplyStatus(status);
        if (status.Error is null)
        {
            add.Content = $"Added {project.Name}";
            _label.Text = string.Empty;
        }
        else
        {
            add.IsEnabled = true;
        }
    }

    private async Task<T?> _CallAsync<T>(string action, object? payload)
    {
        try
        {
            var element = await _channel.InvokeAsync(action, JsonSerializer.SerializeToElement(payload ?? true, BitwardenChannel.Json));
            return element.Deserialize<T>(BitwardenChannel.Json);
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException)
        {
            _summary.Text = "The Bitwarden plugin is not running.";
            return default;
        }
    }

    private static TextBlock _Text(string text, double size) => new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };

    private static TextBlock _Heading(string text) => new() { Text = text, FontSize = 11, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };

    private static Border _Notice(string text, bool isError, Control? below = null) => new()
    {
        Padding = new Thickness(10),
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        BorderBrush = new SolidColorBrush(Color.Parse(isError ? "#D9534F" : "#4CAF50")),
        Child = new StackPanel { Spacing = 6, Children = { _Text(text, 12), below ?? new Panel() } },
    };

    // A missing `bws` offers Cockpit's own checksum-verified install, then tests again; the CLI page stays as the manual route.
    // Any other reason is shown as it is.
    private Border _Failure(string text, string? reason)
    {
        if (reason != "bws CLI missing")
        {
            return _Notice(text, isError: true);
        }

        var install = new Button { Content = "Install bws" };
        install.Classes.Add("Accent");
        var page = new Button { Content = "Open the Secrets Manager CLI page" };
        var progress = _Text(string.Empty, 12);
        progress.IsVisible = false;
        install.Click += async (_, _) => await _InstallCliAsync(install, progress);
        page.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
            {
                await launcher.LaunchUriAsync(new Uri(InstallPage));
            }
        };
        var below = new StackPanel
        {
            Spacing = 6,
            Children = { new WrapPanel { ItemSpacing = 8, LineSpacing = 6, Children = { install, page } }, progress },
        };
        return _Notice($"{text} Cockpit can install the Secrets Manager CLI (bws) for you, checked against the SHA-256 checksum Bitwarden publishes.", isError: true, below: below);
    }

    private async Task _InstallCliAsync(Button install, TextBlock progress)
    {
        install.IsEnabled = false;
        progress.IsVisible = true;
        progress.Text = "Installing bws and verifying its checksum…";
        var result = await _CallAsync<ManagedCliInstallResult>(BitwardenChannel.InstallCli, null);
        if (result is not { Success: true })
        {
            progress.Text = $"Could not install bws: {result?.Error ?? "no answer from the plugin"}";
            install.IsEnabled = true;
            return;
        }

        _cliPanel.Content = _createManagedCli?.Invoke();
        await TestAsync();
    }

    // The page's view of the host's context, over the channel: the panel only needs the availability, its change event and Open Security.
    private sealed class ChannelVaultContext : IVaultProviderContext
    {
        private readonly IPluginUiChannel _channel;
        private VaultAvailability _availability = VaultAvailability.EncryptionOff;

        public ChannelVaultContext(IPluginUiChannel channel)
        {
            _channel = channel;
            channel.Subscribe(BitwardenChannel.AvailabilityChanged, channelEvent =>
            {
                if (Enum.TryParse<VaultAvailability>(channelEvent.Payload.GetString(), out var availability))
                {
                    Availability = availability;
                }
            });
        }

        public VaultAvailability Availability
        {
            get => _availability;
            set
            {
                _availability = value;
                AvailabilityChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public event EventHandler? AvailabilityChanged;

        public bool TryStoreCredential(string value) => false;

        public string? ReadCredential() => null;

        public void ClearCredential()
        {
        }

        public void OpenEncryptionSettings() => _ = _channel.InvokeAsync(BitwardenChannel.OpenSecurity, JsonSerializer.SerializeToElement(true));
    }
}
