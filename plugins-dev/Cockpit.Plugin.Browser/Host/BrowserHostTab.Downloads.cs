using Cockpit.Plugin.Browser.Ipc;
using Xilium.CefGlue;

namespace Cockpit.Plugin.Browser.Host;

internal sealed partial class BrowserHostTab
{
    private readonly Dictionary<uint, BrowserDownloadNotice> _downloadNotices = [];
    private BrowserDownloadNotice? _latestFinishedDownload;

    // Download callbacks and control changes share _control so a late callback cannot undo a cancellation.
    private void _StartDownloadNotice(uint id, string path)
    {
        _downloadNotices[id] = new BrowserDownloadNotice(id, path, -1, DownloadPhase.Running);
        _PostDownloads();
    }

    private bool _DownloadWasCancelled(uint id) =>
        _downloadNotices.TryGetValue(id, out var notice) && notice.Phase == DownloadPhase.Cancelled;

    private void _CancelDownload(uint id)
    {
        if (_downloadNotices.TryGetValue(id, out var notice) == false || notice.Phase != DownloadPhase.Running)
        {
            return;
        }
        _downloadNotices[id] = _latestFinishedDownload = notice with { Phase = DownloadPhase.Cancelled };
        if (_downloads.Remove(id, out var callback))
        {
            using (callback)
            {
                callback.Cancel();
            }
        }
        _PostDownloads();
    }

    private void _MarkDownloadsCancelled()
    {
        foreach (var notice in _downloadNotices.Values.Where(notice => notice.Phase == DownloadPhase.Running).ToArray())
        {
            _downloadNotices[notice.Id] = _latestFinishedDownload = notice with { Phase = DownloadPhase.Cancelled };
        }
        _PostDownloads();
    }

    private void _UpdateDownloadNotice(CefDownloadItem item)
    {
        if (_downloadNotices.TryGetValue(item.Id, out var notice) == false || notice.Phase != DownloadPhase.Running)
        {
            return;
        }
        var phase = item.IsComplete ? DownloadPhase.Completed
            : item.IsCanceled ? DownloadPhase.Cancelled
            : item.IsInterrupted || item.IsInProgress == false ? DownloadPhase.Failed
            : DownloadPhase.Running;
        var updated = notice with { Percent = item.PercentComplete, Phase = phase };
        if (updated == notice)
        {
            return;
        }
        if (phase == DownloadPhase.Running)
        {
            _downloadNotices[item.Id] = updated;
        }
        else
        {
            _downloadNotices.Remove(item.Id);
            _latestFinishedDownload = updated;
        }
        _PostDownloads();
    }

    private void _PostDownloads()
    {
        var running = _downloadNotices.Values.Where(notice => notice.Phase == DownloadPhase.Running);
        BrowserDownloadNotice[] downloads = _latestFinishedDownload is { } finished ? [.. running, finished] : [.. running];
        CefRuntime.PostTask(CefThreadId.UI, new ActionTask(() => _State(_state with { Downloads = downloads })));
    }
}
