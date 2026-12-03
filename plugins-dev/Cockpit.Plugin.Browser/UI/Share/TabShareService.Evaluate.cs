using System.Text.Json;
using Cockpit.Core.Consent;
using Cockpit.Plugin.Browser.Contracts;
using Cockpit.Plugin.Browser.Ipc;
using Cockpit.Plugin.Browser.UI.Engine;
using Cockpit.Plugins.Abstractions.Consent;

namespace Cockpit.Plugin.Browser.UI.Share;

internal sealed partial class TabShareService
{
    private async Task<TabShareAnswer> _EvaluateAsync(TabShareRequest request, CancellationToken token)
    {
        if (request.TabId is not { } tabId || _Controlled(request.PaneId, tabId) is not ({ } tab, { } grant) ||
            tab.View is not HostBrowserView view)
        {
            return _Refuse(request, NoControl);
        }
        if (request.Text is not { Length: > 0 and <= BrowserEvaluatePolicy.MaxScriptLength } script)
        {
            return _Refuse(request, "The script is empty or too long.");
        }

        var target = new BrowserTabEvaluate(grant.Id, grant.Origin, tab.Address, script);
        var settings = new BrowserSettings(_host.Storage);
        if (BrowserEvaluatePolicy.IsAllowed(target.Origin, settings.EvaluateDomains) == false)
        {
            return _Refuse(request, "JavaScript evaluation is disabled on this domain.");
        }

        var source = new ConsentSource(request.PaneId, null, ConsentSourceCatalog.PluginPrompt);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(CardTimeout);
        var consent = new ConsentRequest($"Run JavaScript on {target.Origin}", script, source, "browser.evaluate", ConsentRisk.Dangerous);
        var decision = await _host.RequestConsentAsync(consent, timeout.Token).WaitAsync(timeout.Token);
        token.ThrowIfCancellationRequested();
        if (decision is not { IsApproved: true, Bypassed: false, Remembered: false })
        {
            return _Refuse(request, "The operator did not allow this script.");
        }
        if (_StillControlled() == false || BrowserEvaluatePolicy.IsAllowed(target.Origin, settings.EvaluateDomains) == false)
        {
            return _Refuse(request, "The tab or its evaluation permission changed while approval was pending.");
        }

        var result = await view.EvaluateAsync(target, token);
        await _host.RequestConsentAsync(new ConsentRequest(
            "Browser evaluation result",
            $"Tab {tabId} · {target.Origin}\n{result?.GetRawText() ?? "No result was available."}",
            source, "browser.evaluate.result", ConsentRisk.LowRisk, PreApprovedBy: "Per-call browser evaluation approval"));
        token.ThrowIfCancellationRequested();
        if (_StillControlled() == false)
        {
            return _Refuse(request, "Control of the tab changed during evaluation.");
        }
        if (result is null)
        {
            return _Refuse(request, "The script failed or its JSON result could not be returned safely.");
        }
        Grants.MarkAction(grant, "run JavaScript", DateTimeOffset.Now);
        return new TabShareAnswer(request.Id, true, Origin: target.Origin, Data: JsonSerializer.SerializeToElement(new { value = result.Value }));

        bool _StillControlled() => _Controlled(request.PaneId, tabId) is { } current &&
            ReferenceEquals(current.Grant, grant) && grant.Origin == target.Origin && tab.Address == target.Address;
    }
}
