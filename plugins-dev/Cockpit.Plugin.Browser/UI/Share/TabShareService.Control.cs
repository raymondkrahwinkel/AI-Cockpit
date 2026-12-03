using System.Text.Json;
using Cockpit.Plugin.Browser.Host;
using Cockpit.Plugin.Browser.UI.Engine;
using Cockpit.Plugins.Abstractions.Consent;

namespace Cockpit.Plugin.Browser.UI.Share;

// AC-1728: an agent acting in one of the user's tabs. Asking for control opens the share card on the agent's behalf;
// every action needs a control grant of exactly that session on exactly that tab, on the origin it was granted for,
// and goes in as the OSR input the operator's own mouse and keys use. No DevTools Input, no debugging port.
internal sealed partial class TabShareService
{
    public static readonly IReadOnlySet<string> ControlTools = new HashSet<string> { "control", "click", "type", "key", "scroll", "navigate" };

    private const string NoControl =
        "You do not control this tab: it was not shared with your session for control, sharing was stopped, the tab moved to another site, or the operator took over. Ask again with request_tab_control.";

    private static readonly string[] NeverCovered = ["Cookies and storage", "saved passwords and autofill", "other tabs", "downloads and uploads", "DevTools"];

    // The element's centre in CSS pixels after scrolling it into view, or null when nothing matches.
    private const string LocateScript =
        "(()=>{const e=document.querySelector(%SELECTOR%);if(!e)return null;e.scrollIntoView({behavior:'instant',block:'center',inline:'center'});"
        + "const r=e.getBoundingClientRect();return JSON.stringify({x:r.left+r.width/2,y:r.top+r.height/2});})()";

    // The focused field as tag, type and name, for the audit; never its value.
    private const string FocusedFieldScript =
        "(()=>{const e=document.activeElement;if(!e)return '';return e.tagName.toLowerCase()+(e.type?'['+e.type+']':'')+(e.name?' '+e.name:'')})()";

    // What one action did, as the audit and the bar say it. Typed text is never in it, only its length and the field.
    public static string Describe(string tool, string? text, double? x, double? y, string? selector, string? field) => tool switch
    {
        "click" => selector is null ? $"click at {x:0},{y:0}" : $"click {_Short(selector, 80)}",
        "type" => $"type {text?.Length ?? 0} characters" + (string.IsNullOrEmpty(field) ? string.Empty : $" into {_Short(field, 40)}"),
        "key" => $"press {text}",
        "scroll" => $"scroll {x:0},{y:0}",
        "navigate" => $"navigate to {_Short(text ?? string.Empty, 120)}",
        _ => tool,
    };

    private async Task<TabShareAnswer> _ControlAsync(TabShareRequest request, CancellationToken cancellationToken)
    {
        if (request.Tool == "control")
        {
            return await _AskControlAsync(request, cancellationToken);
        }

        if (request.TabId is not { } tabId || _Controlled(request.PaneId, tabId) is not ({ } tab, { } grant))
        {
            return _Refuse(request, NoControl);
        }

        double? x = request.X, y = request.Y;
        string? field = null;
        string? frames = null;
        (int X, int Y)? click = null;
        if (request.Tool == "click" && request.Selector is { } selector)
        {
            if (_Point(await _DevToolsAsync(tab, "Runtime.evaluate", _Evaluate(LocateScript.Replace("%SELECTOR%", JsonSerializer.Serialize(selector))))) is not { } point)
            {
                return _Refuse(request, "No element on the page matches that selector.");
            }

            (x, y) = point;
        }

        // The frames are noted before the hit test and compared again on CEF's thread right before the click, so a frame
        // added under the point in between refuses it.
        if (request.Tool == "click")
        {
            frames = await tab.View.FrameSignatureAsync();
            var metrics = await _DevToolsAsync(tab, "Page.getLayoutMetrics", new Dictionary<string, object>());
            if (x is null || y is null || frames is null || MapClick(metrics, x.Value, y.Value, request.Selector is not null) is not { } point)
            {
                return _RefuseClick(request, null);
            }

            var (allowed, hit) = await _HitTestAsync(tab, point.DocumentX, point.DocumentY);
            if (allowed == false)
            {
                return _RefuseClick(request, hit);
            }

            click = (point.ViewX, point.ViewY);
        }

        if (request.Tool == "type")
        {
            field = TabReader.Text(await _DevToolsAsync(tab, "Runtime.evaluate", _Evaluate(FocusedFieldScript)));
        }

        // Decided again on CEF's UI thread right before the input: the same grant, the same origin, and for keys a
        // focused frame on that origin. The answer, and so the audit line, comes only after the input went in.
        cancellationToken.ThrowIfCancellationRequested();
        var gate = new AgentGate(grant.Id, grant.Origin, request.Tool is "type" or "key", () => cancellationToken.IsCancellationRequested == false && ReferenceEquals(Grants.Authorize(request.PaneId, tabId, control: true), grant));
        var (done, refusal) = await _ActAsync(request, tab, grant, gate, click, frames);
        cancellationToken.ThrowIfCancellationRequested();
        if (_Controlled(request.PaneId, tabId) is not { } after || ReferenceEquals(after.Grant, grant) == false)
        {
            return _Refuse(request, NoControl);
        }
        if (done == false)
        {
            return _Refuse(request, refusal ?? NoControl);
        }

        var action = Describe(request.Tool, request.Text, x, y, request.Selector, field);
        Grants.MarkAction(grant, action, DateTimeOffset.Now);
        return new TabShareAnswer(request.Id, true, Origin: grant.Origin, Url: tab.Address, Title: tab.Title, Action: action);
    }

    private static async Task<(bool Done, string? Refusal)> _ActAsync(TabShareRequest request, BrowserTab tab, TabGrant grant, AgentGate gate, (int X, int Y)? click, string? frames)
    {
        switch (request.Tool)
        {
            case "click" when click is { } point && frames is { } signature:
                return (await tab.View.AgentClick(point.X, point.Y, gate, signature), null);
            case "type" when request.Text is { Length: > 0 and <= ControlPolicy.MaxTyped } text:
                return (await tab.View.AgentType(text, gate), null);
            case "key" when request.Text is { } key:
                var code = KeyCodes.FromName(key);
                return code == 0
                    ? (false, $"Unknown key \"{key}\". Use a name such as Enter, Tab, Escape, Backspace or ArrowDown.")
                    : (await tab.View.AgentKey(code, gate), null);
            case "scroll":
                return (await tab.View.AgentScroll((int)(request.X ?? 0), (int)(request.Y ?? 0), gate), null);
            case "navigate" when request.Text is { } address:
                return ControlPolicy.SameOrigin(address, grant.Origin)
                    ? (await tab.View.AgentNavigate(address, gate), null)
                    : (false, $"Control covers {grant.Origin} only. Another site needs its own approval: ask again with request_tab_control after the operator opens it.");
            default:
                return (false, $"Missing or invalid arguments for {request.Tool}.");
        }
    }

    private static TabShareAnswer _RefuseClick(TabShareRequest request, string? hit) =>
        _Refuse(request, $"That point is not on this site's own page: it hit {hit ?? "no identifiable element"}. Control covers the top page only.");

    // Selector rects are relative to the layout viewport. CEF input starts at the visual viewport and uses DIPs.
    // Chromium's DOM hit test takes document CSS pixels, so probe the document point corresponding to the sent input.
    internal static (int ViewX, int ViewY, int DocumentX, int DocumentY)? MapClick(string? metrics, double x, double y, bool fromLayoutViewport)
    {
        try
        {
            using var document = JsonDocument.Parse(metrics ?? string.Empty);
            var viewport = document.RootElement.GetProperty("cssVisualViewport");
            if (fromLayoutViewport)
            {
                x -= viewport.GetProperty("offsetX").GetDouble();
                y -= viewport.GetProperty("offsetY").GetDouble();
            }

            var zoom = viewport.GetProperty("zoom").GetDouble() * viewport.GetProperty("scale").GetDouble();
            if (double.IsFinite(zoom) == false || zoom <= 0
                || x < 0 || x >= viewport.GetProperty("clientWidth").GetDouble()
                || y < 0 || y >= viewport.GetProperty("clientHeight").GetDouble())
            {
                return null;
            }

            var viewX = checked((int)Math.Round(x * zoom));
            var viewY = checked((int)Math.Round(y * zoom));
            var documentX = checked((int)Math.Round(viewport.GetProperty("pageX").GetDouble() + viewX / zoom));
            var documentY = checked((int)Math.Round(viewport.GetProperty("pageY").GetDouble() + viewY / zoom));
            return (viewX, viewY, documentX, documentY);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            return null;
        }
    }

    // DevTools supplies the frame and element for the same point used for the native click.
    private static async Task<(bool Allowed, string? Hit)> _HitTestAsync(BrowserTab tab, int x, int y)
    {
        await _DevToolsAsync(tab, "DOM.enable", new Dictionary<string, object>());
        var node = await _DevToolsAsync(tab, "DOM.getNodeForLocation", new Dictionary<string, object> { ["x"] = x, ["y"] = y });
        var frames = await _DevToolsAsync(tab, "Page.getFrameTree", new Dictionary<string, object>());
        if (_BackendNodeId(node) is not { } backendNodeId)
        {
            return (false, null);
        }

        var described = await _DevToolsAsync(tab, "DOM.describeNode", new Dictionary<string, object> { ["backendNodeId"] = backendNodeId });
        var allowed = ControlPolicy.ClickTarget(node, frames, described, out var hit);
        return (allowed, hit);
    }

    private static int? _BackendNodeId(string? result)
    {
        try
        {
            using var document = JsonDocument.Parse(result ?? string.Empty);
            return document.RootElement.TryGetProperty("backendNodeId", out var id) ? id.GetInt32() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The share card on the agent's behalf: the asking session fixed, Control picked, its reason shown as its own words.
    private async Task<TabShareAnswer> _AskControlAsync(TabShareRequest request, CancellationToken cancellationToken)
    {
        var tab = request.TabId is { } id ? _model.Tabs.FirstOrDefault(tab => tab.Id == id) : _model.Active;
        var session = (await _OpenSessionsAsync(cancellationToken)).FirstOrDefault(session => session.PaneId == request.PaneId);
        if (tab is null || session is null || tab.View.HostStopped.IsCancellationRequested || _IsWeb(tab.Address) == false)
        {
            return _Refuse(request, "There is no such web page open in the operator's browser to ask about.");
        }

        var origin = TabGrantRegistry.OriginOf(tab.Address);
        var consent = new ConsentRequest(
            $"{session.Name} asks to control this tab",
            $"{tab.Address} · your own profile, signed in\n"
            + $"The agent says (its own words, not checked): \"{_Short(request.Text ?? string.Empty, 300)}\"\n"
            + "This one tab only, until you stop, the tab closes or the session ends.",
            new ConsentSource(request.PaneId, null, "Browser"),
            "browser.control",
            ConsentRisk.Dangerous)
        {
            Choices =
            [
                new ConsentChoice("session", "With", [new ConsentOption(session.PaneId, session.Name, Selected: true)]),
                new ConsentChoice("mode", "What the agent may do",
                [
                    new ConsentOption(Watch, "Watch", "Address, title, page text (accessibility tree) and a screenshot of this one tab."),
                    new ConsentOption(Control, "Control", $"Watch, plus click, type, scroll and navigate, only within {origin}. Every form submission asks you again.", Selected: true),
                ], AllowMultiple: true),
            ],
            ApproveLabel = "Allow control",
            Never = NeverCovered,
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CardTimeout);
        var decision = await _host.RequestConsentAsync(consent, timeout.Token).WaitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (decision.IsApproved == false || decision.Chosen?.GetValueOrDefault("mode") is not { Count: > 0 } modes || _model.Tabs.Contains(tab) == false || tab.View.HostStopped.IsCancellationRequested)
        {
            return _Refuse(request, "The operator did not allow control of this tab.");
        }

        var mode = modes.Contains(Control) ? Control : Watch;
        Grants.Share(session.PaneId, session.Name, tab.Id, origin, mode);
        return new TabShareAnswer(request.Id, true, Origin: origin, Url: tab.Address, Title: tab.Title, Text: tab.Id, Action: mode);
    }

    private (BrowserTab Tab, TabGrant Grant)? _Controlled(string paneId, string tabId) =>
        Grants.Authorize(paneId, tabId, control: true) is { } grant
        && _model.Tabs.FirstOrDefault(tab => tab.Id == tabId) is { } tab
        && tab.View.HostStopped.IsCancellationRequested == false
        && string.Equals(TabGrantRegistry.OriginOf(tab.Address), grant.Origin, StringComparison.OrdinalIgnoreCase)
            ? (tab, grant)
            : null;

    // Send in the form bar: the held request goes on only while the tab still has a controller on its target's origin.
    public static void SendHeld(TabGrantRegistry grants, BrowserTab tab)
    {
        var held = grants.TakeHeld(tab.Id);
        var origin = grants.ForTab(tab.Id).FirstOrDefault(grant => grant.Controls)?.Origin;
        if (held is not null && origin is not null && ControlPolicy.SameOrigin(_Target(held), origin))
        {
            tab.View.ReleaseHeldSubmit();
            return;
        }

        tab.View.DropHeldSubmit();
    }

    public static void DropHeld(TabGrantRegistry grants, BrowserTab tab)
    {
        grants.TakeHeld(tab.Id);
        tab.View.DropHeldSubmit();
    }

    // The view already held it in CEF; another origin never reaches this, it was cancelled there.
    private void _SubmitHeld(BrowserTab tab, string method, string url) => Grants.Hold(tab.Id, $"{method} {url}");

    // Each view holds submissions and refuses file pickers exactly while its tab has a controller, on its origin, and
    // knows which grant may act now: none while watching, paused or taken over.
    private void _SyncControlled()
    {
        foreach (var tab in _model.Tabs)
        {
            var controller = Grants.ForTab(tab.Id).FirstOrDefault(grant => grant.Controls);
            var origin = controller?.Origin;
            tab.View.SetControl(origin, controller is null ? null : Grants.Authorize(controller.PaneId, tab.Id, control: true)?.Id);
            if (origin is null)
            {
                DropHeld(Grants, tab);
            }
        }
    }

    private static string _Target(string submit) => submit[(submit.IndexOf(' ') + 1)..];

    // Your own click or key in a controlled tab pauses the agent there until you give control back, and drops
    // whatever submission was waiting, so nothing the agent started can be sent on your later click.
    private void _OperatorInput(BrowserTab tab)
    {
        if (Grants.ForTab(tab.Id).Any(grant => grant.Controls && grant.OperatorHolds == false))
        {
            Grants.TakeOver(tab.Id);
            DropHeld(Grants, tab);
        }
    }

    private static bool _IsWeb(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    private static Dictionary<string, object> _Evaluate(string expression) => new() { ["expression"] = expression, ["returnByValue"] = true };

    private static (double X, double Y)? _Point(string? evaluateResult)
    {
        if (TabReader.Text(evaluateResult) is not { } json)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return (document.RootElement.GetProperty("x").GetDouble(), document.RootElement.GetProperty("y").GetDouble());
    }

    private static string _Short(string text, int max) => text.Length > max ? text[..max] + "…" : text;
}
