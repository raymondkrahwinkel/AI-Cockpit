using Cockpit.Plugin.Browser.Ipc;
using Xilium.CefGlue;

namespace Cockpit.Plugin.Browser.Host;

internal sealed partial class BrowserHostTab
{
    private long _findRevision;
    private bool _finding;

    private void _Find(CefBrowserHost host, BrowserFindRequest request)
    {
        if (request.Revision <= _findRevision || request.Text is null || request.Text.Length > 1024)
        {
            throw new InvalidDataException("Invalid browser search.");
        }
        _findRevision = request.Revision;
        _finding = request.Text.Length > 0;
        if (_finding)
        {
            host.Find(request.Text, request.Forward, false, request.Next);
        }
        else
        {
            host.StopFinding(true);
            _State(_state with { FindResult = null });
        }
    }

    private sealed class FindHandler(BrowserHostTab owner) : CefFindHandler
    {
        protected override void OnFindResult(CefBrowser browser, int identifier, int count, CefRectangle selectionRect,
            int activeMatchOrdinal, bool finalUpdate)
        {
            if (owner._finding && finalUpdate)
            {
                var result = new BrowserFindResult(owner._findRevision, Math.Max(count, 0), Math.Max(activeMatchOrdinal, 0));
                owner._State(owner._state with { FindResult = result });
            }
        }
    }
}
