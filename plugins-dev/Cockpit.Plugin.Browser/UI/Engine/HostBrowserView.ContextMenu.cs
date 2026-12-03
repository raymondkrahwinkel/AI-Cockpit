using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Cockpit.Plugin.Browser.Ipc;

namespace Cockpit.Plugin.Browser.UI.Engine;

internal sealed partial class HostBrowserView
{
    private ContextMenu? _contextMenu;
    internal Action<string?>? FavouriteRequested { get; set; }

    private bool _CanUseContextMenu(long revision) =>
        _closing == false && _faulted == false && _topLevel is not null && _control.Origin is null && revision == _controlRevision;

    private void _OpenContextMenu(BrowserTabContextMenu request)
    {
        if (_CanUseContextMenu(request.ControlRevision) == false)
        {
            _Queue("tab.contextSelection", new BrowserMenuSelection(request.Id, null));
            return;
        }
        _contextMenu?.Close();
        var menu = new ContextMenu
        {
            Placement = PlacementMode.Bottom,
            PlacementRect = new Rect(Math.Clamp(request.X, 0, Bounds.Width), Math.Clamp(request.Y, 0, Bounds.Height), 1, 1),
        };
        bool selected = false;
        foreach (var option in request.Items)
        {
            var item = new MenuItem { Header = option.Label, IsEnabled = option.Enabled };
            item.Click += (_, _) =>
            {
                if (_CanUseContextMenu(request.ControlRevision))
                {
                    selected = true;
                    _Queue("tab.contextSelection", new BrowserMenuSelection(request.Id, option.Id));
                }
            };
            menu.Items.Add(item);
        }
        if (FavouriteRequested is not null)
        {
            if (request.LinkUrl is { } link && BrowserFavourites.WebAddress(link))
            {
                AddFavourite("Add link to favourites", link);
            }
            AddFavourite("Add page to favourites", null);
        }
        void AddFavourite(string label, string? url, bool enabled = true)
        {
            var item = new MenuItem { Header = label, IsEnabled = enabled };
            item.Click += (_, _) =>
            {
                if (_CanUseContextMenu(request.ControlRevision))
                {
                    FavouriteRequested?.Invoke(url);
                }
            };
            menu.Items.Add(item);
        }
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_contextMenu, menu))
            {
                _contextMenu = null;
            }
            if (selected == false)
            {
                _Queue("tab.contextSelection", new BrowserMenuSelection(request.Id, null));
            }
        };
        _contextMenu = menu;
        menu.Open(this);
    }

    private async Task _CopyContextAsync(BrowserIpcMessage message)
    {
        if (_topLevel?.Clipboard is not { } clipboard)
        {
            return;
        }
        if (message.Operation == "tab.copyLink")
        {
            var link = message.Payload.Deserialize<BrowserClipboardText>() ?? throw new InvalidDataException("Missing browser clipboard text.");
            if (_CanUseContextMenu(link.ControlRevision))
            {
                await clipboard.SetTextAsync(link.Text);
            }
            return;
        }
        var image = message.Payload.Deserialize<BrowserClipboardImage>() ?? throw new InvalidDataException("Missing browser clipboard image.");
        if (_CanUseContextMenu(image.ControlRevision) == false)
        {
            return;
        }
        var descriptor = image.Buffer;
        using var buffer = _host.Connection.OpenFrameBuffer(_host.BufferDirectory, descriptor, TabId);
        using var bitmap = new WriteableBitmap(new PixelSize(descriptor.Width, descriptor.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var target = bitmap.Lock())
        {
            buffer.CopyRectangle(target.Address, target.RowBytes, 0, 0, descriptor.Width, descriptor.Height, write: false);
        }
        await clipboard.SetBitmapAsync(bitmap);
        await clipboard.FlushAsync();
    }
}
