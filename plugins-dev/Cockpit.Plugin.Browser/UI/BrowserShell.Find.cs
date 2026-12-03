using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Cockpit.Plugin.Browser.UI.Engine;
using Material.Icons;

namespace Cockpit.Plugin.Browser.UI;

internal sealed partial class BrowserShell
{
    private readonly TextBox _findText = new() { PlaceholderText = "Find in page", MaxLength = 1024 };
    private readonly TextBlock _findCount = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 52 };
    private readonly Border _findBar = new() { IsVisible = false, Padding = new Thickness(8, 4) };
    private BrowserView? _findView;
    private string? _findAddress;

    private Border _BuildFindBar()
    {
        AutomationProperties.SetName(_findText, "Find in page");
        _findText.TextChanged += (_, _) => _Find(forward: true, next: false);
        _findBar.Child = new DockPanel
        {
            Children =
            {
                _Docked(_IconButton(MaterialIconKind.Close, "Close find", () => _CloseFind(restoreFocus: true)), Dock.Right),
                _Docked(_IconButton(MaterialIconKind.ChevronDown, "Next match", () => _Find(forward: true, next: true)), Dock.Right),
                _Docked(_IconButton(MaterialIconKind.ChevronUp, "Previous match", () => _Find(forward: false, next: true)), Dock.Right),
                _Docked(_findCount, Dock.Right),
                _findText,
            },
        };
        return _findBar.Themed(Border.BackgroundProperty, "CockpitSecondaryBgBrush");
    }

    private bool _HandleFindKey(KeyEventArgs e)
    {
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control && _agentSide == false &&
            _model.Engine.State == BrowserEngineState.Ready && _model.Active is { } tab)
        {
            if (_findView is null)
            {
                _findView = tab.View;
                _findAddress = tab.Address;
                _findView.FindResultChanged += _ShowFindResult;
                _findBar.IsVisible = true;
            }
            _findText.Focus();
            _findText.SelectAll();
            return true;
        }
        if (_findView is null)
        {
            return false;
        }
        if (e.Key == Key.Escape)
        {
            _CloseFind(restoreFocus: true);
            return true;
        }
        if (_findText.IsFocused && e.Key == Key.Enter && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            _Find(forward: e.KeyModifiers == KeyModifiers.None, next: true);
            return true;
        }
        return false;
    }

    private void _Find(bool forward, bool next)
    {
        if (_findView is not { } view)
        {
            return;
        }
        if (next == false)
        {
            _findCount.Text = string.Empty;
        }
        view.Find(_findText.Text ?? string.Empty, forward, next);
    }

    private void _ShowFindResult(int count, int active) => _findCount.Text = $"{active} of {count}";

    private void _CloseFind(bool restoreFocus)
    {
        if (_findView is not { } view)
        {
            return;
        }
        _findView = null;
        view.FindResultChanged -= _ShowFindResult;
        view.Find(string.Empty, forward: true, next: false);
        _findBar.IsVisible = false;
        _findText.Text = string.Empty;
        _findCount.Text = string.Empty;
        if (restoreFocus)
        {
            view.Focus();
        }
    }
}
