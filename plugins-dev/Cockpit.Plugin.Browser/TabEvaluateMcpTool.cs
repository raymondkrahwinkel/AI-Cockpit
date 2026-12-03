using System.ComponentModel;
using Cockpit.Plugin.Browser.Contracts;
using ModelContextProtocol.Server;

namespace Cockpit.Plugin.Browser;

internal sealed partial class TabShareMcpTools
{
    [McpServerTool(Name = "browser_evaluate", ReadOnly = false, Destructive = true)]
    [Description("Runs JavaScript in the main document of a tab shared with Control. Each call needs the operator to approve the exact script. Returns bounded, redacted JSON.")]
    public async Task<string> Evaluate(
        [Description("The controlled tab id from browser_list_shared_tabs.")] string tabId,
        [Description("A JavaScript expression or script, up to 4000 characters.")] string script)
    {
        if (_Caller() is not { } caller)
        {
            return _Refusal(NoCaller);
        }
        if (string.IsNullOrWhiteSpace(script) || script.Length > BrowserEvaluatePolicy.MaxScriptLength)
        {
            return _Refusal("invalid_argument: Supply a script up to 4000 characters.");
        }

        var request = new TabShareRequest(Guid.NewGuid().ToString("N"), caller, "evaluate", tabId, Text: script);
        var answer = await bridge.AskAsync(request, RequestTimeout).ConfigureAwait(false);
        return answer.Ok && answer.Data is { } data && data.TryGetProperty("value", out var result)
            ? _Serialize(new { ok = true, note = UntrustedNote, result })
            : _Refusal(answer.Error);
    }
}
