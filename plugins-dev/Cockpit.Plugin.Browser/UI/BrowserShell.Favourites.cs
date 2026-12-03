using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Cockpit.Plugin.Browser.UI.Engine;
using Material.Icons;
using Material.Icons.Avalonia;

namespace Cockpit.Plugin.Browser.UI;

internal sealed partial class BrowserShell
{
    private readonly BrowserFavourites? _favourites;
    private readonly Func<Task> _openSyncOptions;
    private readonly Button _star;
    private readonly MenuItem _manageFavourites;
    private readonly MenuItem _toggleFavourites;
    private readonly DockPanel _favouritesBar = new() { Margin = new Thickness(8, 0, 8, 8), ClipToBounds = true };
    private readonly StackPanel _favouriteButtons = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly Button _overflowFavourites = new() { Content = "»", Classes = { "Compact", "Ghost" }, Width = 28, IsVisible = false };
    private bool _starBusy;

    private Control _BuildFavouritesBar()
    {
        ToolTip.SetTip(_overflowFavourites, "More favourites");
        _favouritesBar.Children.Add(_Docked(_overflowFavourites, Dock.Right));
        _favouritesBar.Children.Add(_favouriteButtons);
        _favouritesBar.SizeChanged += (_, _) => _LayoutFavourites();
        return _favouritesBar;
    }

    private void _RefreshFavouritesChrome()
    {
        bool show = _agentSide == false && _favourites is not null;
        _star.IsVisible = _manageFavourites.IsVisible = _toggleFavourites.IsVisible = show;
        _favouritesBar.IsVisible = show && _favourites?.BarVisible == true;
        _toggleFavourites.ToggleType = MenuItemToggleType.CheckBox;
        _toggleFavourites.IsChecked = _favourites?.BarVisible == true;
        _star.IsEnabled = show && _model.Active is { } tab && BrowserFavourites.WebAddress(tab.Address);
        bool starred = _model.Active is { } active && _favourites?.Items.Any(item => item.Address == active.Address) == true;
        if (_star.Content is MaterialIcon icon)
        {
            icon.Kind = starred ? MaterialIconKind.Star : MaterialIconKind.StarOutline;
        }
        _star.Classes.Set("Accent", starred);
        ToolTip.SetTip(_star, starred ? "Edit favourite (Ctrl+D)" : "Add to favourites (Ctrl+D)");
    }

    private void _FavouritesChanged()
    {
        _RefreshFavouritesChrome();
        _LayoutFavourites();
    }

    private void _LayoutFavourites()
    {
        if (_favourites is null || _favouritesBar.IsVisible == false)
        {
            return;
        }
        _favouriteButtons.Children.Clear();
        _overflowFavourites.IsVisible = false;
        if (_favourites.Items.Count == 0)
        {
            _favouriteButtons.Children.Add(new TextBlock { Text = "Star a page to add it here.", Margin = new Thickness(4) }
                .Themed(TextBlock.ForegroundProperty, "CockpitTextFaintBrush"));
            return;
        }

        var buttons = _favourites.Items.Select(item => (Item: item, Button: _FavouriteButton(item))).ToArray();
        foreach (var (_, button) in buttons)
        {
            _favouriteButtons.Children.Add(button);
            button.Measure(Size.Infinity);
        }
        var available = _favouritesBar.Bounds.Width;
        var total = buttons.Sum(pair => pair.Button.DesiredSize.Width + _favouriteButtons.Spacing) - _favouriteButtons.Spacing;
        if (total <= available || available <= 0)
        {
            return;
        }
        var overflow = new MenuFlyout { VerticalOffset = 4 };
        double used = 0;
        bool full = false;
        foreach (var (item, button) in buttons)
        {
            used += button.DesiredSize.Width + _favouriteButtons.Spacing;
            full |= used > available - _overflowFavourites.Width - 8;
            if (full)
            {
                _favouriteButtons.Children.Remove(button);
                overflow.Items.Add(_MenuItem(item.Name, () => _model.Active?.Navigate(item.Address)));
            }
        }
        overflow.Items.Add(new Separator());
        overflow.Items.Add(_MenuItem("Favourites…", _ShowFavourites));
        _overflowFavourites.Flyout = overflow;
        _overflowFavourites.IsVisible = true;
    }

    private Button _FavouriteButton(BrowserFavourite item)
    {
        var favicon = _model.Tabs.FirstOrDefault(tab => tab.Address == item.Address)?.Favicon;
        Control icon = favicon is null
            ? new MaterialIcon { Kind = MaterialIconKind.Web, Width = 14, Height = 14 }
            : new Image { Source = favicon, Width = 14, Height = 14 };
        var label = new TextBlock { Text = item.Name, TextTrimming = TextTrimming.CharacterEllipsis };
        var content = new DockPanel { HorizontalSpacing = 4, Children = { _Docked(icon, Dock.Left), label } };
        var button = new Button { Content = content, Classes = { "Compact", "Ghost" }, MaxWidth = 180 };
        ToolTip.SetTip(button, item.Name);
        button.Click += (_, _) => _model.Active?.Navigate(item.Address);
        var copy = new MenuItem { Header = "Copy address" };
        copy.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            {
                await clipboard.SetTextAsync(item.Address);
            }
        };
        button.ContextMenu = new ContextMenu
        {
            VerticalOffset = 4,
            Items =
            {
                _MenuItem("Open in new tab", () => _model.NewTab(item.Address)), copy,
                _MenuItem("Edit", () => _ShowFavourites(item.Id)),
                _MenuItem("Remove", () => _ = _favourites?.RemoveAsync(item.Id)),
                new Separator(), _MenuItem("Favourites…", _ShowFavourites),
            },
        };
        if (_favourites is { } favourites)
        {
            FavouriteDrag.Attach(button, button, item.Id, favourites, startOnMove: true);
        }
        return button;
    }

    private bool _HandleFavouritesKey(KeyEventArgs e)
    {
        if (_favourites is null || _agentSide)
        {
            return false;
        }
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.D, KeyModifiers.Control): _ = _StarAsync(); return true;
            case (Key.B, KeyModifiers.Control | KeyModifiers.Shift): _favourites.ToggleBar(); return true;
            case (Key.O, KeyModifiers.Control | KeyModifiers.Shift): _ShowFavourites(); return true;
            default: return false;
        }
    }

    private async Task _StarAsync()
    {
        if (_starBusy || _agentSide || _favourites is not { } favourites || _model.Active is not { } tab)
        {
            return;
        }
        _starBusy = true;
        try
        {
            if (await favourites.AddAsync(tab.Address, tab.Title) is not { } item || _agentSide || _disposed || _model.Active != tab)
            {
                return;
            }

            var name = new TextBox { Text = item.Name };
            var sync = new StackPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            var flyout = new Flyout
            {
                VerticalOffset = 4,
                Content = new StackPanel
                {
                    Width = 275, Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = "Favourite", FontWeight = FontWeight.SemiBold },
                        new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "Name" }, name } }, sync, actions,
                    },
                },
            };
            actions.Children.Add(FavouritesDialog.Button("Remove", async () =>
            {
                if (await favourites.RemoveAsync(item.Id))
                {
                    flyout.Hide();
                }
            }));
            actions.Children.Add(FavouritesDialog.Button("Done", async () =>
            {
                var renamed = string.IsNullOrWhiteSpace(name.Text) ? item : item with { Name = name.Text.Trim() };
                if (await favourites.EditAsync(renamed))
                {
                    flyout.Hide();
                }
            }, "Accent"));
            flyout.ShowAt(_star);
            await FavouritesDialog.ShowSyncAsync(sync, favourites, _openSyncOptions);
        }
        finally
        {
            _starBusy = false;
        }
    }

    private void _ShowFavourites() => _ShowFavourites(null);

    private void _ShowFavourites(Guid? editing)
    {
        if (_agentSide == false && _favourites is { } favourites && TopLevel.GetTopLevel(this) is Window owner)
        {
            _ = new FavouritesDialog(favourites, _openSyncOptions, editing).ShowDialog(owner);
        }
    }

    private void _WatchFavouriteMenu(BrowserTab? tab, bool watch)
    {
        if (tab?.View is HostBrowserView view)
        {
            view.FavouriteRequested = watch && _favourites is not null ? _OnFavouriteRequested : null;
        }
    }

    private async void _OnFavouriteRequested(string? url)
    {
        if (_agentSide || _favourites is not { } favourites)
        {
            return;
        }
        if (url is null)
        {
            await _StarAsync();
        }
        else
        {
            await favourites.AddAsync(url, url);
        }
    }
}
