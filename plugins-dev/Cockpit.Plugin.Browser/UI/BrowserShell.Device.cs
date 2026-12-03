using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Cockpit.Plugin.Browser.UI.Engine;
using Cockpit.Plugins.Abstractions;
using Material.Icons;
using Material.Icons.Avalonia;

namespace Cockpit.Plugin.Browser.UI;

internal sealed partial class BrowserShell
{
    private const string CustomDevicesKey = "customDevicePresets";
    private static readonly KeyGesture DeviceShortcut = new(Key.M, KeyModifiers.Control | KeyModifiers.Shift);
    private readonly IPluginStorage? _deviceStorage;
    private readonly Button _deviceButton = new() { Classes = { "Compact", "Subtle" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly MenuFlyout _deviceMenu = new() { Placement = PlacementMode.BottomEdgeAlignedRight };
    private readonly Border _deviceStrip = new() { IsVisible = false, Padding = new Thickness(8, 4) };
    private readonly TextBlock _deviceDetails = new()
    {
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
    };
    private readonly Button _deviceFit = new() { Classes = { "Compact", "Subtle" } };
    private readonly Button _deviceActual = new() { Classes = { "Compact", "Subtle" }, Content = "100%" };
    private readonly ScaleTransform _deviceScale = new();
    private readonly LayoutTransformControl _deviceFrame = new();
    private readonly Border _deviceBackdrop = new() { IsVisible = false, IsHitTestVisible = false };
    private readonly ScrollViewer _deviceScroll = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
    };
    private BrowserDeviceMode? _displayedDevice;

    private void _BuildDeviceControls()
    {
        _deviceButton.Flyout = _deviceMenu;
        _deviceMenu.Opening += (_, _) => _BuildDeviceMenu();
        ToolTip.SetTip(_deviceButton, "Device emulation for this tab (Ctrl+Shift+M)");
        Avalonia.Automation.AutomationProperties.SetName(_deviceButton, "Device emulation");
        _deviceFit.Click += (_, _) => _ChangeDevice(mode => mode with { Fit = true });
        _deviceActual.Click += (_, _) => _ChangeDevice(mode => mode with { Fit = false });

        var rotate = _IconButton(MaterialIconKind.ScreenRotation, "Rotate", () => _ChangeDevice(mode => mode with { Rotated = !mode.Rotated }));
        var stop = _IconButton(MaterialIconKind.Close, "Stop emulating", () => _SelectDevice(null));
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children = { _deviceFit, _deviceActual, rotate, stop },
        };
        _deviceStrip.Child = new DockPanel { HorizontalSpacing = 8, Children = { _Docked(actions, Dock.Right), _deviceDetails } };
        _deviceStrip.Themed(Border.BackgroundProperty, "CockpitStatusBusyChipTintBrush");
        _deviceBackdrop.Themed(Border.BackgroundProperty, "CockpitInsetBgBrush");
        _deviceFrame.Child = _page;
        _deviceFrame.LayoutTransform = _deviceScale;
        _deviceScroll.Content = _deviceFrame;
        _deviceScroll.SizeChanged += (_, _) => _LayoutDevice();
    }

    private void _BuildDeviceMenu()
    {
        _deviceMenu.Items.Clear();
        var mode = _model.Active?.DeviceMode;
        _deviceMenu.Items.Add(_DeviceItem(null, mode));
        _AddDeviceGroup("Tablet", BrowserDevicePreset.Tablets, mode);
        _AddDeviceGroup("Phone", BrowserDevicePreset.Phones, mode);
        var custom = _deviceStorage?.Get<List<BrowserDevicePreset>>(CustomDevicesKey) ?? [];
        _AddDeviceGroup("Custom", custom.Where(preset => preset is { IsSupported: true }), mode);
        _deviceMenu.Items.Add(_MenuItem("Custom size…", () => _ = _CustomDeviceAsync()));
        _deviceMenu.Items.Add(new Separator());
        var orientation = new MenuItem { Header = "Orientation", IsEnabled = mode is not null };
        orientation.Items.Add(_OrientationItem("Portrait", landscape: false, mode));
        orientation.Items.Add(_OrientationItem("Landscape", landscape: true, mode));
        _deviceMenu.Items.Add(orientation);
    }

    private void _AddDeviceGroup(string title, IEnumerable<BrowserDevicePreset> presets, BrowserDeviceMode? mode)
    {
        _deviceMenu.Items.Add(new MenuItem { Header = title, IsEnabled = false });
        foreach (var preset in presets)
        {
            _deviceMenu.Items.Add(_DeviceItem(preset, mode));
        }
    }

    private MenuItem _DeviceItem(BrowserDevicePreset? preset, BrowserDeviceMode? mode)
    {
        var dimensions = preset is null ? "window size" : FormattableString.Invariant($"{preset.Width} × {preset.Height}  ·  {preset.Scale:0.###}×");
        var label = new DockPanel
        {
            MinWidth = 250, HorizontalSpacing = 8,
            Children =
            {
                _Docked(new TextBlock { Text = dimensions }.Themed(TextBlock.ForegroundProperty, "CockpitTextSecondaryBrush"), Dock.Right),
                _Docked(_DeviceIcon(preset?.Icon ?? MaterialIconKind.Monitor, 16), Dock.Left),
                new TextBlock { Text = preset?.Name ?? "Desktop", TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.Radio, IsChecked = preset == mode?.Preset };
        item.Click += (_, _) => _SelectDevice(preset);
        return item;
    }

    private MenuItem _OrientationItem(string label, bool landscape, BrowserDeviceMode? mode)
    {
        var item = _MenuItem(label, () => _ChangeDevice(current => current.Landscape == landscape ? current : current with { Rotated = !current.Rotated }));
        item.ToggleType = MenuItemToggleType.Radio;
        item.IsChecked = mode?.Landscape == landscape;
        return item;
    }

    private bool _ShowDeviceMenu()
    {
        if (_deviceButton.IsEnabled == false || _deviceButton.IsVisible == false)
        {
            return false;
        }
        _deviceMenu.ShowAt(_deviceButton);
        return true;
    }

    private void _SelectDevice(BrowserDevicePreset? preset)
    {
        if (_agentSide == false && _model.Active is { } tab)
        {
            var current = tab.DeviceMode;
            _SetDevice(tab, preset is null ? null : new BrowserDeviceMode(preset, current?.Fit ?? true, current?.Rotated ?? false));
        }
    }

    private void _ChangeDevice(Func<BrowserDeviceMode, BrowserDeviceMode> change)
    {
        if (_model.Active is { DeviceMode: { } mode } tab && _agentSide == false)
        {
            _SetDevice(tab, change(mode));
        }
    }

    private void _SetDevice(BrowserTab tab, BrowserDeviceMode? mode)
    {
        if (tab.View is HostBrowserView view)
        {
            tab.DeviceMode = mode;
            view.SetDeviceViewport(mode, _deviceScroll.Bounds.Size);
            _Refresh();
        }
    }

    private async Task _CustomDeviceAsync()
    {
        if (TopLevel.GetTopLevel(this) is not Window parent || _model.Active is not { } tab)
        {
            return;
        }
        var preset = await new BrowserCustomDeviceDialog().ShowDialog<BrowserDevicePreset?>(parent);
        if (preset is null || _model.Tabs.Contains(tab) == false)
        {
            return;
        }
        if (_deviceStorage is not null)
        {
            var presets = _deviceStorage.Get<List<BrowserDevicePreset>>(CustomDevicesKey) ?? [];
            presets.Add(preset);
            _deviceStorage.Set(CustomDevicesKey, presets);
        }
        _SetDevice(tab, new BrowserDeviceMode(preset));
    }

    private void _RefreshDevice(BrowserTab? tab)
    {
        var mode = tab?.DeviceMode;
        _deviceButton.IsVisible = _agentSide == false;
        _deviceButton.IsEnabled = tab?.View is HostBrowserView && _model.Engine.State == BrowserEngineState.Ready;
        _deviceMenuItem.IsVisible = _deviceButton.IsVisible;
        _deviceMenuItem.IsEnabled = _deviceButton.IsEnabled;
        _deviceButton.Classes.Set("Accent", mode is not null);
        _deviceButton.Classes.Set("Subtle", mode is null);
        var icon = _DeviceIcon(mode?.Preset.Icon ?? MaterialIconKind.MonitorCellphone, 16);
        _deviceButton.Content = _compact ? icon : new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children =
            {
                icon,
                new TextBlock { Text = mode?.Preset.Name ?? "Desktop", MaxWidth = 90, TextTrimming = TextTrimming.CharacterEllipsis },
                _DeviceIcon(MaterialIconKind.ChevronDown, 14),
            },
        };
        if (mode == _displayedDevice)
        {
            return;
        }
        _displayedDevice = mode;
        _deviceStrip.IsVisible = mode is not null;
        _deviceBackdrop.IsVisible = mode is not null;
        _page.Width = mode?.Width ?? double.NaN;
        _page.Height = mode?.Height ?? double.NaN;
        _deviceFrame.HorizontalAlignment = mode is null ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        _deviceFrame.VerticalAlignment = mode is null ? VerticalAlignment.Stretch : mode.Fit ? VerticalAlignment.Center : VerticalAlignment.Top;
        _deviceScroll.HorizontalScrollBarVisibility = mode is { Fit: false } ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        _deviceScroll.VerticalScrollBarVisibility = _deviceScroll.HorizontalScrollBarVisibility;
        _deviceScroll.Offset = default;
        _deviceFit.Classes.Set("Accent", mode is { Fit: true });
        _deviceActual.Classes.Set("Accent", mode is { Fit: false });
        _LayoutDevice();
    }

    private void _LayoutDevice()
    {
        var scale = 1d;
        if (_displayedDevice is { } mode)
        {
            var available = _deviceScroll.Bounds.Size;
            if (mode.Fit)
            {
                scale = Math.Clamp(Math.Min((available.Width - 48) / mode.Width, (available.Height - 64) / mode.Height), 0.01, 1);
            }
            _deviceDetails.Text = FormattableString.Invariant($"{mode.Preset.Name}  ·  {mode.Width} × {mode.Height}  ·  {mode.Preset.Scale:0.###}× DPR");
            _deviceFit.Content = mode.Fit ? $"Fit ({scale:P0})" : "Fit";
        }
        _deviceScale.ScaleX = scale;
        _deviceScale.ScaleY = scale;
    }

    private static MaterialIcon _DeviceIcon(MaterialIconKind kind, int size) =>
        new() { Kind = kind, Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
}
