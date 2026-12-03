using System.Text.Json;
using Cockpit.Plugin.Browser.Ipc;
using Xilium.CefGlue;

namespace Cockpit.Plugin.Browser.Host;

internal sealed partial class BrowserHostTab
{
    private enum ContextCommand
    {
        Back = 26500,
        Forward,
        Reload,
        OpenLink,
        CopyLink,
        CopyImage,
        Copy,
        Paste,
        SelectAll,
    }
    private long _contextMenuId;
    private (BrowserTabContextMenu Menu, CefRunContextMenuCallback Callback)? _contextMenu;

    private void _FinishContextMenu(int? command)
    {
        if (_contextMenu is not { } pending)
        {
            return;
        }
        _contextMenu = null;
        using var callback = pending.Callback;
        lock (_control)
        {
            if (_closing == false && _controlOrigin is null && pending.Menu.ControlRevision == _controlRevision &&
                command is { } id && pending.Menu.Items.Any(item => item.Id == id && item.Enabled))
            {
                callback.Continue(id, CefEventFlags.None);
            }
            else
            {
                callback.Cancel();
            }
        }
    }

    private async Task _SendContextMenuAsync(BrowserTabContextMenu menu)
    {
        if (await _SendContextMenuMessageAsync("tab.contextMenu", menu) == false)
        {
            await OnCefAsync(() =>
            {
                if (_contextMenu?.Menu.Id == menu.Id)
                {
                    _FinishContextMenu(null);
                }
            }, CancellationToken.None);
        }
    }

    private async Task<bool> _SendContextMenuMessageAsync<T>(string operation, T payload)
    {
        try
        {
            await _CallAsync(operation, JsonSerializer.SerializeToElement(payload));
            return true;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or OperationCanceledException or TimeoutException)
        {
            return false;
        }
    }

    private async Task _SendClipboardImageAsync(byte[] pixels, int width, int height, long revision)
    {
        try
        {
            using var buffer = _connection.CreateFrameBuffer(_storage, width, height, _id);
            buffer.View.WriteArray(0, pixels, 0, pixels.Length);
            await _SendContextMenuMessageAsync("tab.copyImage", new BrowserClipboardImage(revision, buffer.Descriptor));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _connection.Close();
        }
    }

    private sealed class ContextMenuHandler(BrowserHostTab owner) : CefContextMenuHandler
    {
        protected override void OnBeforeContextMenu(CefBrowser browser, CefFrame frame, CefContextMenuParams parameters, CefMenuModel model)
        {
            model.Clear();
            void Add(ContextCommand command, string label, bool enabled = true)
            {
                model.AddItem((int)command, label);
                model.SetEnabled((int)command, enabled);
            }

            Add(ContextCommand.Back, "Back", browser.CanGoBack);
            Add(ContextCommand.Forward, "Forward", browser.CanGoForward);
            Add(ContextCommand.Reload, "Reload");
            if (Uri.TryCreate(parameters.LinkUrl, UriKind.Absolute, out var link) &&
                (link.Scheme == Uri.UriSchemeHttp || link.Scheme == Uri.UriSchemeHttps))
            {
                Add(ContextCommand.OpenLink, "Open link in new tab");
            }
            if (parameters.UnfilteredLinkUrl is { Length: > 0 and <= 32768 })
            {
                Add(ContextCommand.CopyLink, "Copy link address");
            }
            if (parameters.HasImageContents && parameters.SourceUrl is { Length: > 0 })
            {
                Add(ContextCommand.CopyImage, "Copy image");
            }
            bool canCopy = parameters.SelectionText is { Length: > 0 } || parameters.EditState.HasFlag(CefContextMenuEditStateFlags.CanCopy);
            if (canCopy || parameters.IsEditable)
            {
                Add(ContextCommand.Copy, "Copy", canCopy);
            }
            if (parameters.IsEditable)
            {
                Add(ContextCommand.Paste, "Paste", parameters.EditState.HasFlag(CefContextMenuEditStateFlags.CanPaste));
            }
            Add(ContextCommand.SelectAll, "Select all");
        }

        protected override bool RunContextMenu(CefBrowser browser, CefFrame frame, CefContextMenuParams parameters,
            CefMenuModel model, CefRunContextMenuCallback callback)
        {
            if (owner._closing || owner._controlOrigin is not null)
            {
                callback.Cancel();
                callback.Dispose();
                return true;
            }
            owner._FinishContextMenu(null);
            var items = new BrowserMenuItem[checked((int)model.Count)];
            for (int index = 0; index < items.Length; index++)
            {
                nuint position = (nuint)index;
                items[index] = new BrowserMenuItem(model.GetCommandIdAt(position), model.GetLabelAt(position), model.IsEnabledAt(position));
            }
            var menu = new BrowserTabContextMenu(++owner._contextMenuId, Interlocked.Read(ref owner._controlRevision),
                parameters.X, parameters.Y, items, parameters.LinkUrl is { Length: > 0 and <= 32768 } url ? url : null);
            owner._contextMenu = (menu, callback);
            _ = owner._SendContextMenuAsync(menu);
            return true;
        }

        protected override bool OnContextMenuCommand(CefBrowser browser, CefFrame frame, CefContextMenuParams parameters,
            int commandId, CefEventFlags eventFlags)
        {
            if (owner._closing || owner._controlOrigin is not null)
            {
                return true;
            }
            switch ((ContextCommand)commandId)
            {
                case ContextCommand.Back: browser.GoBack(); break;
                case ContextCommand.Forward: browser.GoForward(); break;
                case ContextCommand.Reload: browser.Reload(); break;
                case ContextCommand.Copy: frame.Copy(); break;
                case ContextCommand.Paste: frame.Paste(); break;
                case ContextCommand.SelectAll: frame.SelectAll(); break;
                case ContextCommand.OpenLink: owner._NewTab(parameters.LinkUrl, userGesture: true); break;
                case ContextCommand.CopyLink:
                    _ = owner._SendContextMenuMessageAsync("tab.copyLink",
                        new BrowserClipboardText(Interlocked.Read(ref owner._controlRevision), parameters.UnfilteredLinkUrl));
                    break;
                case ContextCommand.CopyImage:
                    browser.GetHost().DownloadImage(parameters.SourceUrl, false, 4096, false,
                        new ClipboardImageCallback(owner, Interlocked.Read(ref owner._controlRevision)));
                    break;
            }
            return true;
        }
    }

    private sealed class ClipboardImageCallback(BrowserHostTab owner, long revision) : CefDownloadImageCallback
    {
        protected override void OnDownloadImageFinished(string imageUrl, int httpStatusCode, CefImage image)
        {
            using (image)
            {
                if (image is null || owner._closing || owner._controlOrigin is not null ||
                    revision != Interlocked.Read(ref owner._controlRevision))
                {
                    return;
                }
                using var bitmap = image.GetAsBitmap(1, CefColorType.Bgra8888, CefAlphaType.Premultiplied, out int width, out int height);
                if (bitmap is null || width is < 1 or > 4096 || height is < 1 or > 4096 || bitmap.Size != (long)width * height * 4)
                {
                    return;
                }
                var pixels = new byte[width * height * 4];
                if (bitmap.GetData(pixels, pixels.Length, 0) == pixels.Length)
                {
                    _ = owner._SendClipboardImageAsync(pixels, width, height, revision);
                }
            }
        }
    }
}
