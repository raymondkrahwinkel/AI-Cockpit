using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Material.Icons;
using Material.Icons.Avalonia;

namespace Cockpit.Plugin.Browser.UI;

internal sealed class FavouritesDialog : Window
{
    private readonly BrowserFavourites _favourites;
    private readonly TextBox _search = new() { PlaceholderText = "Search favourites" };
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly StackPanel _undoBar = new();
    private Guid? _editing;
    private (BrowserFavourite Item, int Index)? _undo;

    internal FavouritesDialog(BrowserFavourites favourites, Func<Task> openSyncOptions, Guid? editing)
    {
        _favourites = favourites;
        _editing = editing;
        Title = "Favourites";
        Width = 580;
        Height = 470;
        MinWidth = 350;
        MinHeight = 340;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var footer = new StackPanel { Spacing = 8 };
        Content = new DockPanel
        {
            Margin = new Thickness(16), VerticalSpacing = 8,
            Children =
            {
                _Dock(_search, Dock.Top), _Dock(_undoBar, Dock.Bottom), _Dock(footer, Dock.Bottom),
                new ScrollViewer { Content = _rows },
            },
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        };
        _search.TextChanged += (_, _) => _ShowRows();
        _favourites.Changed += _ShowRows;
        Closed += (_, _) => _favourites.Changed -= _ShowRows;
        _ShowRows();
        _ = ShowSyncAsync(footer, favourites, openSyncOptions);
    }

    private void _ShowRows()
    {
        _rows.Children.Clear();
        var query = _search.Text?.Trim() ?? "";
        var visible = _favourites.Items.Where(item => item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.Address.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (visible.Length == 0)
        {
            _rows.Children.Add(new TextBlock
            {
                Text = _favourites.Items.Count == 0 ? "No favourites yet. Star a page in the address bar to add it here." : "No favourites match your search.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8),
            });
        }

        foreach (var item in visible)
        {
            _rows.Children.Add(_editing == item.Id ? _EditRow(item) : _ItemRow(item, visible));
        }
        _undoBar.Children.Clear();
        if (_undo is { } undo)
        {
            _undoBar.Children.Add(new DockPanel
            {
                HorizontalSpacing = 8,
                Children =
                {
                    _Dock(Button("Undo", async () =>
                    {
                        if (await _favourites.RestoreAsync(undo.Item, undo.Index))
                        {
                            _undo = null;
                            _ShowRows();
                        }
                    }), Dock.Right),
                    new TextBlock { Text = $"Removed “{undo.Item.Name}”", TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center },
                },
            });
        }
    }

    private Control _ItemRow(BrowserFavourite item, BrowserFavourite[] visible)
    {
        var handle = _Icon(MaterialIconKind.DragVertical, "Drag to reorder (Alt+Up or Alt+Down)", () => { });
        var text = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                new TextBlock { Text = item.Name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = item.Address, TextTrimming = TextTrimming.CharacterEllipsis }
                    .Themed(TextBlock.ForegroundProperty, "CockpitTextFaintBrush"),
            },
        };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children =
            {
                _Icon(MaterialIconKind.Pencil, "Edit", () => { _editing = item.Id; _ShowRows(); }),
                _Icon(MaterialIconKind.DeleteOutline, "Remove", () => _ = _RemoveAsync(item)),
            },
        };
        var row = new DockPanel { HorizontalSpacing = 8, Margin = new Thickness(8), Children = { _Dock(handle, Dock.Left), _Dock(actions, Dock.Right), text } };
        FavouriteDrag.Attach(handle, row, item.Id, _favourites, startOnMove: false);
        handle.KeyDown += async (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.Alt && e.Key is Key.Up or Key.Down)
            {
                int target = Array.IndexOf(visible, item) + (e.Key == Key.Up ? -1 : 1);
                if (target >= 0 && target < visible.Length)
                {
                    await _favourites.MoveAsync(item.Id, visible[target].Id);
                    _rows.Children.OfType<DockPanel>().SelectMany(panel => panel.Children).OfType<Button>()
                        .FirstOrDefault(button => button.Tag is Guid id && id == item.Id)?.Focus();
                }
                e.Handled = true;
            }
        };
        handle.Tag = item.Id;
        return row;
    }

    private Control _EditRow(BrowserFavourite item)
    {
        var name = new TextBox { Text = item.Name };
        var address = new TextBox { Text = item.Address };
        var save = Button("Save", async () =>
        {
            if (name.Text?.Trim() is { Length: > 0 } label && address.Text?.Trim() is { } url &&
                BrowserFavourites.WebAddress(url) && _favourites.Items.All(entry => entry.Id == item.Id || entry.Address != url))
            {
                if (await _favourites.EditAsync(item with { Name = label, Address = url }))
                {
                    _editing = null;
                    _ShowRows();
                }
            }
        }, "Accent");
        void Check()
        {
            var url = address.Text?.Trim() ?? "";
            save.IsEnabled = string.IsNullOrWhiteSpace(name.Text) == false && BrowserFavourites.WebAddress(url) &&
                _favourites.Items.All(entry => entry.Id == item.Id || entry.Address != url);
        }
        address.TextChanged += (_, _) => Check();
        name.TextChanged += (_, _) => Check();
        Check();
        return new StackPanel
        {
            Margin = new Thickness(8), Spacing = 8,
            Children =
            {
                new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "Name" }, name } },
                new StackPanel { Spacing = 4, Children = { new TextBlock { Text = "Address" }, address } },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children =
                    {
                        save, Button("Cancel", () => { _editing = null; _ShowRows(); return Task.CompletedTask; }),
                    },
                },
            },
        };
    }

    private async Task _RemoveAsync(BrowserFavourite item)
    {
        var index = _favourites.Items.ToList().IndexOf(item);
        if (index >= 0 && await _favourites.RemoveAsync(item.Id))
        {
            _undo = (item, index);
            _ShowRows();
        }
    }

    internal static async Task ShowSyncAsync(StackPanel panel, BrowserFavourites favourites, Func<Task> openSyncOptions)
    {
        try
        {
            var targets = await favourites.TargetsAsync();
            panel.Children.Clear();
            var text = targets.Selected.Count > 0
                ? $"Synced via {string.Join(" + ", targets.Selected)}"
                : "Kept on this computer.";
            panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }
                .Themed(TextBlock.ForegroundProperty, "CockpitTextSecondaryBrush"));
            if (targets.Available && targets.Selected.Count == 0)
            {
                panel.Spacing = 8;
                panel.Children.Add(Button("Change in Options › Sync", openSyncOptions));
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            panel.Children.Add(new TextBlock { Text = "Sync status unavailable." });
        }
    }

    internal static Button Button(string label, Func<Task> action, string style = "Subtle")
    {
        var button = new Button { Content = label, Classes = { "Compact", style } };
        button.Click += async (_, _) => await action();
        return button;
    }

    private static Button _Icon(MaterialIconKind kind, string label, Action click)
    {
        var button = new Button { Content = new MaterialIcon { Kind = kind, Width = 15, Height = 15 }, Classes = { "Compact", "Ghost" } };
        ToolTip.SetTip(button, label);
        Avalonia.Automation.AutomationProperties.SetName(button, label);
        button.Click += (_, _) => click();
        return button;
    }

    private static Control _Dock(Control control, Dock dock)
    {
        DockPanel.SetDock(control, dock);
        return control;
    }
}
