using System.Text.Json;

namespace Cockpit.Plugin.Browser;

internal sealed partial class AgentOwnedTabs
{
    public async Task<TabShareAnswer> ActAsync(string caller, TabShareRequest action, string? loadState = null, int timeoutMs = 30_000,
        string? url = null)
    {
        try
        {
            Validate(action, loadState, timeoutMs, url);
            Entry entry = RequireEntry(caller, action.TabId);
            var mutate = action.Tool != "wait";
            var session = Check(caller, entry.Generation, mutate);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(timeoutMs));
            using var ended = session.Ended.Register(timeout.Cancel);
            var token = timeout.Token;
            var boundary = await BoundaryAsync(caller, session, token).ConfigureAwait(false);
            await FindTargetAsync(session, entry.Target, token).ConfigureAwait(false);
            void CheckAction()
            {
                Check(caller, entry.Generation, mutate);
                RequireLiveEntry(entry);
            }
            Task<JsonElement> Send(string method, object? parameters) => boundary.CallAsync(entry.Target, method, parameters, token, CheckAction);
            async Task<JsonElement> Evaluate(string expression)
            {
                JsonElement result = await Send("Runtime.evaluate", new { expression, returnByValue = true }).ConfigureAwait(false);
                return EvaluationResult(result).GetProperty("value");
            }
            var dom = new TabDom(Send);
            AgentTabBoundary.PageObservations observation = boundary.Observe(entry.Target);
            if (action.Tool == "wait")
            {
                async Task<bool> IsReadyAsync()
                {
                    if (action.Selector is { } selector)
                    {
                        if (await dom.FindAsync(selector, action.SelectorType, action.SelectorName).ConfigureAwait(false) is not { } found)
                        {
                            return false;
                        }
                        await dom.ReleaseAsync(found).ConfigureAwait(false);
                        return true;
                    }
                    if (loadState == "networkidle")
                    {
                        return observation.IsNetworkIdle;
                    }
                    string expression = url is not null ? "location.href === " + JsonSerializer.Serialize(new Uri(url).AbsoluteUri)
                        : loadState == "load" ? "document.readyState === 'complete'" : "document.readyState !== 'loading'";
                    return (await Evaluate(expression).ConfigureAwait(false)).GetBoolean();
                }
                while (true)
                {
                    CheckAction();
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (await IsReadyAsync().ConfigureAwait(false))
                        {
                            CheckAction();
                            return new("", true, Action: "wait");
                        }
                    }
                    catch (IOException)
                    {
                        // Navigation can replace the execution context between consecutive CDP commands.
                    }
                    await Task.Delay(50, token).ConfigureAwait(false);
                }
            }

            using var feedback = await boundary.ObserveActionAsync(entry.Target, token).ConfigureAwait(false);
            boundary.TakeBlocked(entry.Target);
            await boundary.DenyDownloadsAsync(token).ConfigureAwait(false);
            Task<AgentTabBoundary.Dialog> dialog = observation.DialogOpened;
            if (dialog.IsCompleted && action.Tool != "close")
            {
                throw new OwnedTabException("dialog_pending", "Handle the tab's JavaScript dialog first.");
            }
            async Task<JsonElement> SendInputAsync(string method, object parameters)
            {
                Task<JsonElement> command = Send(method, parameters);
                if (await Task.WhenAny(command, dialog).WaitAsync(token).ConfigureAwait(false) == command)
                {
                    return await command.ConfigureAwait(false);
                }
                return default;
            }
            switch (action.Tool)
            {
                case "navigate":
                    await boundary.PermitAgentNavigationAsync(entry.Target, new Uri(action.Text!, UriKind.Absolute), token).ConfigureAwait(false);
                    JsonElement navigation = await SendInputAsync("Page.navigate", new { url = action.Text }).ConfigureAwait(false);
                    if (navigation.ValueKind == JsonValueKind.Undefined)
                    {
                        break;
                    }
                    if (navigation.TryGetProperty("isDownload", out var download) && download.GetBoolean())
                        throw new OwnedTabException("confirmation_required", "File transfer requires an operator action.");
                    if (navigation.TryGetProperty("errorText", out _))
                    {
                        throw BoundaryFailure(boundary.TakeBlocked(entry.Target));
                    }
                    break;
                case "close":
                    var closed = await Send("Target.closeTarget", new { targetId = entry.Target }).ConfigureAwait(false);
                    if (!closed.GetProperty("success").GetBoolean())
                    {
                        throw new OwnedTabException("browser_unavailable", "The tab could not be closed.");
                    }
                    _tabs.TryRemove(entry.TabId, out _);
                    break;
                case "type":
                    if (action.Selector is not null)
                    {
                        string field = await dom.RequireAsync(action.Selector, action.SelectorType, action.SelectorName).ConfigureAwait(false);
                        string function = """
                            function() {
                                const isTextInput = this instanceof HTMLInputElement &&
                                    ['text', 'search', 'email', 'tel', 'url', 'password', 'number'].includes(this.type);
                                if (!this.isContentEditable && !isTextInput && !(this instanceof HTMLTextAreaElement)) return false;
                                if (this.matches(':disabled,[readonly]')) return false;
                                this.focus();
                                return this.getRootNode().activeElement === this;
                            }
                            """;
                        Task<JsonElement> focusing = dom.OnElementAsync(field, function);
                        if (await Task.WhenAny(focusing, dialog).WaitAsync(token).ConfigureAwait(false) == dialog)
                        {
                            break;
                        }
                        bool focused = (await focusing.ConfigureAwait(false)).GetBoolean();
                        await dom.ReleaseAsync(field).ConfigureAwait(false);
                        if (!focused)
                        {
                            throw new OwnedTabException("invalid_argument", "The selected element is not a focusable text field.");
                        }
                    }
                    await SendInputAsync("Input.insertText", new { text = action.Text }).ConfigureAwait(false);
                    break;
                case "key":
                    var keyActivation = await ValidateActivationAsync(Evaluate, "document.activeElement").ConfigureAwait(false);
                    if (keyActivation.FileChooser && action.Text is "Enter" or "Space" || keyActivation.Navigation && action.Text == "Enter")
                    {
                        feedback.ExpectSignal();
                    }
                    var (key, code) = Key(action.Text!);
                    await SendInputAsync("Input.dispatchKeyEvent", new { type = "keyDown", key, windowsVirtualKeyCode = code, text = key.Length == 1 ? key : "" }).ConfigureAwait(false);
                    if (!dialog.IsCompleted)
                    {
                        await SendInputAsync("Input.dispatchKeyEvent", new { type = "keyUp", key, windowsVirtualKeyCode = code }).ConfigureAwait(false);
                    }
                    break;
                case "scroll":
                    await Send("Input.dispatchMouseEvent", new { type = "mouseWheel", x = 0, y = 0, deltaX = -action.X, deltaY = -action.Y }).ConfigureAwait(false);
                    break;
                case "click":
                    var x = action.X;
                    var y = action.Y;
                    if (action.Selector is not null)
                    {
                        string element = await dom.RequireAsync(action.Selector, action.SelectorType, action.SelectorName).ConfigureAwait(false);
                        JsonElement point = await dom.OnElementAsync(element, """
                            function() {
                                this.scrollIntoView({behavior:'instant', block:'center', inline:'center'});
                                const r = this.getBoundingClientRect();
                                const x = r.x+r.width/2;
                                const y = r.y+r.height/2;
                                return r.width > 0 && r.height > 0 ? {x, y} : null;
                            }
                            """).ConfigureAwait(false);
                        await dom.ReleaseAsync(element).ConfigureAwait(false);
                        if (point.ValueKind == JsonValueKind.Null)
                        {
                            throw new OwnedTabException("element_not_clickable", "The matching element is not visible at the click point.");
                        }
                        x = point.GetProperty("x").GetDouble();
                        y = point.GetProperty("y").GetDouble();
                    }
                    var activation = await ValidateActivationAsync(Evaluate, "document.elementFromPoint(" + JsonSerializer.Serialize(x) + "," + JsonSerializer.Serialize(y) + ")").ConfigureAwait(false);
                    if (activation.Navigation || activation.FileChooser)
                    {
                        feedback.ExpectSignal();
                    }
                    await SendInputAsync("Input.dispatchMouseEvent", new { type = "mousePressed", x, y, button = "left", clickCount = 1 }).ConfigureAwait(false);
                    if (!dialog.IsCompleted)
                    {
                        await SendInputAsync("Input.dispatchMouseEvent", new { type = "mouseReleased", x, y, button = "left", clickCount = 1 }).ConfigureAwait(false);
                    }
                    break;
            }
            Check(caller, entry.Generation);
            if (action.Tool is "click" or "key" or "navigate")
            {
                Task<AgentTabBoundary.Blocked?> completion = feedback.WaitAsync(token);
                if (await Task.WhenAny(completion, dialog).ConfigureAwait(false) == completion &&
                    await completion.ConfigureAwait(false) is { } blocked)
                {
                    throw BoundaryFailure(blocked);
                }
            }
            Check(caller, entry.Generation);
            if (dialog.IsCompleted)
            {
                timeout.Cancel();
                return new("", true, Action: action.Tool, Data: JsonSerializer.SerializeToElement(true));
            }
            return new("", true, Action: action.Tool);
        }
        catch (Exception ex) when (IsBrowserFailure(ex))
        {
            return new("", false, Error: Code(ex) + ": " + Message(ex));
        }
    }

    private static void Validate(TabShareRequest action, string? loadState, int timeoutMs, string? url)
    {
        var valid = action.Tool switch
        {
            "navigate" => Uri.TryCreate(action.Text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https",
            "click" => action.Selector is not null && action.X is null && action.Y is null
                || action.Selector is null && action.X is { } x && double.IsFinite(x) && x >= 0 && action.Y is { } y && double.IsFinite(y) && y >= 0,
            "type" => action.Text is { Length: <= 2000 },
            "key" => action.Text is { } key && Key(key).Code != 0,
            "scroll" => action.X is { } dx && double.IsFinite(dx) && action.Y is { } dy && double.IsFinite(dy),
            "wait" => action.Selector is not null && loadState is null && url is null
                || action.Selector is null && (url is null && loadState is "load" or "domcontentloaded" or "networkidle"
                    || loadState is null && AgentTabBoundary.IsWeb(url)),
            "close" => true,
            _ => false,
        };
        if (!valid || !ValidSelector(action.Selector, action.SelectorType, action.SelectorName) || timeoutMs is < 1 or > 30_000)
        {
            throw new OwnedTabException("invalid_argument", "Invalid browser action, selector, loadState or timeout (1..30000 ms).");
        }
    }

    private static async Task<(bool Navigation, bool FileChooser)> ValidateActivationAsync(Func<string, Task<JsonElement>> evaluate, string element)
    {
        var activation = await evaluate("(() => { const e=(" + element + "); const a=e?.closest('a,area'); const f=e?.closest('input[type=file]') || e?.closest('label')?.control; return {href:a?.href || '', fileChooser:f?.type === 'file' && !f.matches(':disabled')}; })()").ConfigureAwait(false);
        if (activation.GetProperty("href").GetString() is { Length: > 0 } url && !AgentTabBoundary.IsWeb(url))
        {
            throw new OwnedTabException("invalid_argument", "Only http(s) links are allowed.");
        }
        return (activation.GetProperty("href").GetString() is { Length: > 0 }, activation.GetProperty("fileChooser").GetBoolean());
    }

    private static (string Key, int Code) Key(string key) => key switch
    {
        "Enter" => (key, 13), "Tab" => (key, 9), "Escape" => (key, 27), "Backspace" => (key, 8),
        "Delete" => (key, 46), "ArrowUp" => (key, 38), "ArrowDown" => (key, 40),
        "ArrowLeft" => (key, 37), "ArrowRight" => (key, 39), "PageUp" => (key, 33),
        "PageDown" => (key, 34), "Home" => (key, 36), "End" => (key, 35), "Space" => (" ", 32),
        _ when key.Length == 1 && char.IsAsciiLetter(key[0]) => (key, char.ToUpperInvariant(key[0])),
        _ => (key, 0),
    };
}
