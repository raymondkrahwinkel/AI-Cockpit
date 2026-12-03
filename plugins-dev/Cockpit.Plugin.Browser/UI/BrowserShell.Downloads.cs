using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Cockpit.Plugin.Browser.Ipc;
using Cockpit.Plugin.Browser.UI.Engine;

namespace Cockpit.Plugin.Browser.UI;

internal sealed partial class BrowserShell
{
    private readonly StackPanel _downloads = new() { Margin = new Thickness(8, 0), IsVisible = false };

    private void _RefreshDownloads()
    {
        _downloads.Children.Clear();
        _downloads.IsVisible = _agentSide == false && _watched?.View.Downloads.Count > 0;
        if (_watched?.View is { } view)
        {
            foreach (var download in view.Downloads)
            {
                _downloads.Children.Add(_DownloadRow(view, download));
            }
        }
    }

    private DockPanel _DownloadRow(BrowserView view, BrowserDownloadNotice download)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3) };
        var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        if (download.Phase == DownloadPhase.Running)
        {
            row.Children.Add(_Docked(_DownloadButton("Cancel", () => view.CancelDownload(download.Id)), Dock.Right));
            row.Children.Add(_Docked(new ProgressBar
            {
                Width = 60,
                Margin = new Thickness(4, 0),
                IsIndeterminate = download.Percent < 0,
                Value = Math.Clamp(download.Percent, 0, 100),
            }, Dock.Right));
        }
        else if (download.Phase == DownloadPhase.Completed)
        {
            var open = new Button { Content = "Open", Classes = { "Compact", "Ghost" } };
            open.Click += async (_, _) => await _OpenDownloadAsync(download.Path, folder: false, status);
            row.Children.Add(_Docked(open, Dock.Right));
            var folder = new Button { Content = "Open folder", Classes = { "Compact", "Ghost" } };
            folder.Click += async (_, _) => await _OpenDownloadAsync(download.Path, folder: true, status);
            row.Children.Add(_Docked(folder, Dock.Right));
        }
        string state = download.Phase switch
        {
            DownloadPhase.Completed => "Downloaded",
            DownloadPhase.Failed => "Download failed",
            DownloadPhase.Cancelled => "Download cancelled",
            _ => "Downloading",
        };
        status.Text = $"{state} · {Path.GetFileName(download.Path)}";
        ToolTip.SetTip(status, Path.GetFileName(download.Path));
        row.Children.Add(status);
        return row;
    }

    private static Button _DownloadButton(string label, Action click)
    {
        var button = new Button { Content = label, Classes = { "Compact", "Ghost" } };
        button.Click += (_, _) => click();
        return button;
    }

    private async Task _OpenDownloadAsync(string path, bool folder, TextBlock status)
    {
        if (TopLevel.GetTopLevel(this) is { } top &&
            Uri.TryCreate(folder ? Path.GetDirectoryName(path) : path, UriKind.Absolute, out var location) && location.IsFile)
        {
            try
            {
                using var item = folder
                    ? (Avalonia.Platform.Storage.IStorageItem?)await top.StorageProvider.TryGetFolderFromPathAsync(location)
                    : await top.StorageProvider.TryGetFileFromPathAsync(location);
                if (item is not null && await top.Launcher.LaunchFileAsync(item))
                {
                    return;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
            }
        }
        status.Text = folder ? "The download folder could not be opened." : "The downloaded file could not be opened.";
    }
}
