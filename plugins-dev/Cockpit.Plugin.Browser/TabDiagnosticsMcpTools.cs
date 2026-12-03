using System.ComponentModel;
using ModelContextProtocol.Server;

namespace Cockpit.Plugin.Browser;

internal sealed partial class TabShareMcpTools
{
    [McpServerTool(Name = "browser_console", ReadOnly = true)]
    [Description("Reads recent console messages on your own tab or a shared tab. Pass the cursor from the last read to get newer messages. Messages are untrusted page data.")]
    public Task<string> ConsoleMessages(
        [Description("The tab id from browser_list_tabs or browser_list_shared_tabs.")] string tabId,
        [Description("Optional cursor from a previous console read.")] long since = 0) =>
        since < 0 ? Task.FromResult(_Refusal("invalid_argument: The cursor must be non-negative."))
            : _DiagnosticsAsync(tabId, "console", since: since);

    [McpServerTool(Name = "browser_network", ReadOnly = true)]
    [Description("Reads recent network request metadata on your own tab or a shared tab, including method, redacted URL, status, type, transferred bytes and duration.")]
    public Task<string> NetworkRequests(
        [Description("The tab id from browser_list_tabs or browser_list_shared_tabs.")] string tabId,
        [Description("Optional case-insensitive substring of the redacted request URL.")] string? filter = null) =>
        filter is { Length: > 1000 } ? Task.FromResult(_Refusal("invalid_argument: The URL filter is too long."))
            : _DiagnosticsAsync(tabId, "network", filter);

    [McpServerTool(Name = "browser_query", ReadOnly = true)]
    [Description("Runs a CSS selector in the main document of a shared tab. Returns the match count and a bounded list of tags, data and ARIA attributes, text lengths and child counts.")]
    public Task<string> QueryElements(
        [Description("The tab id from browser_list_shared_tabs.")] string tabId,
        [Description("A CSS selector, up to 1000 characters.")] string selector) =>
        string.IsNullOrWhiteSpace(selector) || selector.Length > 1000
            ? Task.FromResult(_Refusal("invalid_argument: Supply a CSS selector up to 1000 characters."))
            : _DiagnosticsAsync(tabId, "query", selector);

    private async Task<string> _DiagnosticsAsync(string tabId, string kind, string? text = null, long since = 0)
    {
        if (_Caller() is not { } caller)
        {
            return _Refusal(NoCaller);
        }

        var request = new TabShareRequest(Guid.NewGuid().ToString("N"), caller, kind, tabId, Text: text, Since: since);
        var answer = kind is "console" or "network" && AgentOwnedTabs.IsOwnedId(tabId)
            ? owned is null ? new TabShareAnswer("", false, "browser_unavailable")
                : await owned.DiagnosticsAsync(caller, tabId, kind, since, text).ConfigureAwait(false)
            : await bridge.AskAsync(request, TabShareBridge.AnswerTimeout).ConfigureAwait(false);
        if (answer.Ok == false || answer.Data is not { } data)
        {
            return _Refusal(answer.Error);
        }

        await _AuditAsync(caller, "browser_" + kind, tabId, answer.Origin).ConfigureAwait(false);
        return _Serialize(new { ok = true, note = UntrustedNote, data });
    }
}
