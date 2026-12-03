using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Material.Icons;

namespace Cockpit.Plugin.Browser.UI;

internal sealed class BrowserCustomDeviceDialog : Window
{
    private static readonly double[] Scales = [1, 1.5, 2, 2.625, 3];
    private readonly TextBox _width = new() { Text = "1280" };
    private readonly TextBox _height = new() { Text = "720" };
    private readonly TextBox _name = new() { PlaceholderText = "Optional", MaxLength = 80 };
    private readonly ComboBox _scale = new()
    {
        ItemsSource = Scales.Select(value => FormattableString.Invariant($"{value:0.###}×")).ToArray(),
        SelectedIndex = 0,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    private readonly TextBlock _error = new() { IsVisible = false, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _apply = new() { Content = "Apply", IsDefault = true, Classes = { "Accent" } };
    private BrowserDevicePreset? _preset;

    internal BrowserCustomDeviceDialog()
    {
        Title = "Custom size";
        Width = 440;
        MaxWidth = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var dimensions = new Grid { ColumnDefinitions = new ColumnDefinitions("*,8,*") };
        var heightField = _Field("Height (px)", _height);
        Grid.SetColumn(heightField, 2);
        dimensions.Children.Add(_Field("Width (px)", _width));
        dimensions.Children.Add(heightField);

        var cancel = new Button { Content = "Cancel", IsCancel = true, Classes = { "Subtle" } };
        cancel.Click += (_, _) => Close();
        _apply.Click += (_, _) =>
        {
            if (_preset is { } preset)
            {
                Close(preset);
            }
        };
        _error.Themed(TextBlock.ForegroundProperty, "CockpitTextSecondaryBrush");
        Content = new StackPanel
        {
            Margin = new Thickness(16), Spacing = 8,
            Children =
            {
                dimensions, _Field("Scale factor", _scale), _Field("Name", _name), _error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { cancel, _apply },
                },
            },
        };
        _width.TextChanged += (_, _) => _Validate();
        _height.TextChanged += (_, _) => _Validate();
        _name.TextChanged += (_, _) => _Validate();
        _scale.SelectionChanged += (_, _) => _Validate();
        _Validate();
    }

    private void _Validate()
    {
        _preset = null;
        if (_ReadSize(_width) is not { } width || width is < 240 or > 3840)
        {
            _error.Text = "Width must be between 240 and 3840 px.";
        }
        else if (_ReadSize(_height) is not { } height)
        {
            _error.Text = "Enter a positive height in pixels.";
        }
        else if (_scale.SelectedIndex >= 0)
        {
            var name = _name.Text?.Trim();
            var preset = new BrowserDevicePreset(string.IsNullOrEmpty(name) ? $"{width} × {height}" : name,
                width, height, Scales[_scale.SelectedIndex], MaterialIconKind.Monitor);
            if (preset.IsSupported)
            {
                _preset = preset;
            }
            else
            {
                _error.Text = "This resolution exceeds the browser's frame limit. Reduce the size or scale factor.";
            }
        }
        _error.IsVisible = _preset is null;
        _apply.IsEnabled = _preset is not null;
    }

    private static int? _ReadSize(TextBox field) =>
        int.TryParse(field.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

    private static StackPanel _Field(string label, Control field) => new()
    {
        Spacing = 4,
        Children = { new TextBlock { Text = label }, field },
    };
}
