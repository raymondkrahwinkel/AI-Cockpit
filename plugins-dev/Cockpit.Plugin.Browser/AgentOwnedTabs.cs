using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cockpit.Plugin.Browser;

// Public ids never disclose a target or an endpoint. A restarted pane cannot inherit its old run's tabs.
internal sealed partial class AgentOwnedTabs
{
    private readonly AgentBrowserHost browsers;
    private readonly AddressPolicy addressPolicy;
    private readonly Action<string, string>? present;
    private readonly Func<string, string?>? sessionName;
    private readonly ConcurrentDictionary<Guid, string> _origins = new();

    // present: asks the UI to bring an operator tab forward (paneId, target); null when nothing can show it.
    public AgentOwnedTabs(AgentBrowserHost browsers, AddressPolicy? addressPolicy = null, Action<string, string>? present = null, Func<string, string?>? sessionName = null)
    {
        this.browsers = browsers;
        this.present = present;
        this.sessionName = sessionName;
        this.addressPolicy = addressPolicy ?? new AddressPolicy(() => []);
        browsers.NetworkPolicy = this.addressPolicy;
        browsers.RetainTargets = generation => _tabs.Values.Where(e => e.Generation == generation && e.Purpose == "operator" && !_closed.ContainsKey((generation, e.Target))).Select(e => e.Target).ToHashSet(StringComparer.Ordinal);
        browsers.GenerationEnded = Forget;
    }

    // AC-2151: nothing of an ended run stays addressable; its ids are refused as unknown, not just as ended.
    private void Forget(Guid generation)
    {
        foreach (var entry in _tabs.Values.Where(e => e.Generation == generation)) _tabs.TryRemove(entry.TabId, out _);
        foreach (var key in _closed.Keys.Where(k => k.Generation == generation)) _closed.TryRemove(key, out _);
        _origins.TryRemove(generation, out _);
        // The browser's run owns and has already disposed the boundary (OwnBoundary).
        _boundaries.TryRemove(generation, out _);
    }
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly ConcurrentDictionary<string, Entry> _tabs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, AgentTabBoundary> _boundaries = new();
    private readonly ConcurrentDictionary<(Guid Generation, string Target), byte> _closed = new();
    private readonly SemaphoreSlim _boundaryGate = new(1, 1);
    internal sealed record Entry(string TabId, string Owner, Guid Generation, string Target, string Purpose, string? Context);
    internal sealed record Info(string TabId, string Title, string Url, string Purpose,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Context = null);
    internal sealed record OpenResult(bool Ok, string? TabId = null, string? Url = null, string? Title = null,
        string? Purpose = null, string Presentation = "hidden", string? Code = null, string? Error = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Context = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DialogPending = false);

    // The session that opened an operator tab, for the label that outlives the session (a retained browser).
    internal string? OriginOfRetained(string retainedKey) =>
        retainedKey.StartsWith(AgentBrowserHost.RetainedPrefix, StringComparison.Ordinal)
        && Guid.TryParseExact(retainedKey[AgentBrowserHost.RetainedPrefix.Length..], "N", out var generation)
        && _origins.TryGetValue(generation, out var origin) ? origin : null;

    internal bool IsOperatorTab(string target) => _tabs.Values.Any(e => e.Purpose == "operator" && e.Target == target);

    public static bool IsOwnedId(string id) => id.StartsWith("owned:", StringComparison.Ordinal);

    public async Task<OpenResult> OpenAsync(string? caller, string url, string purpose, string? context = null)
    {
        if (string.IsNullOrEmpty(caller))
        {
            return new(false, Code: "not_owner", Error: "A session caller is required.");
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || purpose is not ("self" or "operator"))
        {
            return new(false, Code: "invalid_argument", Error: "Use an absolute http(s) URL and purpose self or operator.");
        }
        if (context is not null && (string.IsNullOrWhiteSpace(context) || context.Length > 80 || context.Any(char.IsControl)))
        {
            return new(false, Code: "invalid_argument", Error: "Use a context name of 1..80 characters.");
        }

        string? tabId = null, target = null;
        AgentTabBoundary? boundary = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var endpoint = await browsers.GetOrCreateAsync(caller, timeout.Token).ConfigureAwait(false);
            if (endpoint is null)
            {
                return new(false, Code: "browser_unavailable", Error: "The session browser is unavailable.");
            }
            var session = RequireSession(caller);
            if (session.Endpoint != endpoint)
                throw new OwnedTabException("session_ended", "The browser run has ended.");
            using var ended = session.Ended.Register(timeout.Cancel);
            boundary = await BoundaryAsync(caller, session, timeout.Token).ConfigureAwait(false);
            await boundary.DenyDownloadsAsync(timeout.Token).ConfigureAwait(false);
            Check(caller, session.Generation, mutate: true);
            string wsUrl;
            if (context is null)
            {
                using var response = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Put, session.Upstream + "/json/new?about:blank"), timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                using var created = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
                target = RequiredString(created.RootElement, "id");
                wsUrl = RequiredString(created.RootElement, "webSocketDebuggerUrl");
            }
            else
            {
                target = await boundary.CreateTargetAsync(context, session.NetworkProxyPort, timeout.Token,
                    () => Check(caller, session.Generation, mutate: true)).ConfigureAwait(false);
                wsUrl = RequiredString(await FindTargetAsync(session, target, timeout.Token).ConfigureAwait(false), "webSocketDebuggerUrl");
            }
            await boundary.ReadyAsync(target, timeout.Token).ConfigureAwait(false);
            tabId = Register(caller, session.Generation, target, "self", context).TabId;
            var loaded = new ConcurrentDictionary<string, TaskCompletionSource>();
            var loadFailure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var page = await CdpPage.ConnectAsync(wsUrl, (name, data) =>
            {
                if (name == "Page.lifecycleEvent" && data.GetProperty("name").GetString() == "DOMContentLoaded")
                {
                    try
                    {
                        loaded.GetOrAdd(RequiredString(data, "loaderId"), _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
                    }
                    catch (OwnedTabException ex)
                    {
                        loadFailure.TrySetException(ex);
                    }
                }
                else if (name == "Page.loadEventFailed")
                {
                    // A net error never reaches DOMContentLoaded; fail the open instead of waiting it out.
                    loadFailure.TrySetException(BoundaryFailure(boundary.TakeBlocked(target)));
                }
            }, timeout.Token).ConfigureAwait(false);
            await page.CallAsync("Page.enable", null, timeout.Token).ConfigureAwait(false);
            await page.CallAsync("Page.setLifecycleEventsEnabled", new { enabled = true }, timeout.Token).ConfigureAwait(false);
            Check(caller, session.Generation, mutate: true);
            await boundary.PermitAgentNavigationAsync(target, uri, timeout.Token).ConfigureAwait(false);
            Task<AgentTabBoundary.Dialog> dialog = boundary.Observe(target).DialogOpened;
            Task<JsonElement> navigating = page.CallAsync("Page.navigate", new { url = uri.AbsoluteUri }, timeout.Token,
                () => Check(caller, session.Generation, mutate: true));
            if (await Task.WhenAny(navigating, dialog).WaitAsync(timeout.Token).ConfigureAwait(false) == navigating)
            {
                JsonElement navigation = await navigating.ConfigureAwait(false);
                if (navigation.TryGetProperty("isDownload", out var download) && download.GetBoolean())
                {
                    throw new OwnedTabException("confirmation_required", "File transfer requires an operator action.");
                }
                if (navigation.TryGetProperty("errorText", out _))
                {
                    throw BoundaryFailure(boundary.TakeBlocked(target));
                }
                // Match the loader so about:blank cannot complete this open.
                string loader = RequiredString(navigation, "loaderId");
                Task completed = await Task.WhenAny(loaded.GetOrAdd(loader, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task,
                    loadFailure.Task, dialog).WaitAsync(timeout.Token).ConfigureAwait(false);
                await completed.ConfigureAwait(false);
            }
            Task<(string Url, string Title)>? reading = dialog.IsCompleted ? null : MetadataAsync(page, timeout.Token);
            var info = reading is not null && await Task.WhenAny(reading, dialog).WaitAsync(timeout.Token).ConfigureAwait(false) == reading
                ? await reading.ConfigureAwait(false)
                : (Url: uri.AbsoluteUri, Title: "");
            Check(caller, session.Generation);
            Register(caller, session.Generation, target, purpose, context);
            Check(caller, session.Generation);
            if (purpose == "operator")
            {
                _origins[session.Generation] = sessionName?.Invoke(caller) ?? caller;
                present?.Invoke(caller, target);
            }
            return new(true, tabId, info.Url, info.Title, purpose,
                purpose == "operator" ? (present is null ? "unavailable" : "requested") : "hidden", Context: context, DialogPending: dialog.IsCompleted);
        }
        catch (Exception ex) when (IsBrowserFailure(ex))
        {
            if (target is not null && boundary is not null)
            {
                foreach (Entry entry in _tabs.Values.Where(entry => entry.Target == target && entry.Owner == caller))
                {
                    _tabs.TryRemove(entry.TabId, out _);
                }
                // The 30 s open timeout may have cancelled `timeout`; the close needs its own live token.
                using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    await boundary.CloseTargetAsync(target, closeTimeout.Token).ConfigureAwait(false);
                }
                catch (Exception close) when (IsBrowserFailure(close))
                {
                    // Report the original open failure even if the target has already gone.
                }
            }
            return new(false, Purpose: purpose, Code: Code(ex), Error: Message(ex));
        }
    }

    private static async Task<JsonElement> FindTargetAsync(AgentBrowserHost.Session session, string target, CancellationToken token)
    {
        using var targets = JsonDocument.Parse(await Http.GetStringAsync(session.Upstream + "/json/list", token).ConfigureAwait(false));
        JsonElement found = targets.RootElement.EnumerateArray().FirstOrDefault(page => page.GetProperty("id").GetString() == target);
        return found.ValueKind != JsonValueKind.Undefined ? found.Clone() : throw new OwnedTabException("tab_gone", "The tab has closed.");
    }

    public async Task<IReadOnlyList<Info>> ListAsync(string caller)
    {
        var session = browsers.SessionFor(caller);
        if (session is null)
        {
            return [];
        }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var ended = session.Ended.Register(timeout.Cancel);
        using var pages = JsonDocument.Parse(await Http.GetStringAsync(session.Upstream + "/json/list", timeout.Token).ConfigureAwait(false));
        var result = new List<Info>();
        foreach (var entry in _tabs.Values.Where(e => e.Owner == caller && e.Generation == session.Generation))
        {
            var target = pages.RootElement.EnumerateArray().FirstOrDefault(p => p.GetProperty("id").GetString() == entry.Target);
            if (target.ValueKind != JsonValueKind.Undefined)
            {
                result.Add(new(entry.TabId, target.GetProperty("title").GetString() ?? "", target.GetProperty("url").GetString() ?? "", entry.Purpose, entry.Context));
            }
        }
        Check(caller, session.Generation);
        return result;
    }

    public async Task<TabShareAnswer> ReadAsync(string caller, string tabId, string mode, bool screenshot = false,
        string? selector = null, string? selectorType = null, string? name = null)
    {
        try
        {
            if (mode is not ("text" or "tree") || !ValidSelector(selector, selectorType, name))
            {
                throw new OwnedTabException("invalid_argument", "Use mode text or tree.");
            }
            Entry entry = RequireEntry(caller, tabId);
            var session = Check(caller, entry.Generation);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var ended = session.Ended.Register(timeout.Cancel);
            JsonElement target = await FindTargetAsync(session, entry.Target, timeout.Token).ConfigureAwait(false);
            using var page = await CdpPage.ConnectAsync(RequiredString(target, "webSocketDebuggerUrl"), (_, _) => { }, timeout.Token).ConfigureAwait(false);
            Check(caller, entry.Generation);
            var info = await MetadataAsync(page, timeout.Token).ConfigureAwait(false);
            string? text = null;
            string? png = null;
            if (selector is not null)
            {
                Task<JsonElement> Send(string method, object? parameters) => page.CallAsync(method, parameters, timeout.Token,
                    () => { Check(caller, entry.Generation); RequireLiveEntry(entry); });
                var dom = new TabDom(Send);
                string element = await dom.RequireAsync(selector, selectorType, name).ConfigureAwait(false);
                if (screenshot)
                {
                    JsonElement rectangle = await dom.OnElementAsync(element, """
                        function() {
                            const r = this.getBoundingClientRect();
                            const x = Math.max(0, r.left + window.scrollX);
                            const y = Math.max(0, r.top + window.scrollY);
                            return {x, y, width: r.right + window.scrollX - x, height: r.bottom + window.scrollY - y};
                        }
                        """).ConfigureAwait(false);
                    double width = rectangle.GetProperty("width").GetDouble();
                    double height = rectangle.GetProperty("height").GetDouble();
                    if (width <= 0 || height <= 0 || width > 4096 || height > 4096)
                    {
                        throw new OwnedTabException("invalid_argument", "The element needs a rendered box of at most 4096 by 4096 CSS pixels.");
                    }
                    JsonElement image = await Send("Page.captureScreenshot", new
                    {
                        format = "png", captureBeyondViewport = true,
                        clip = new { x = rectangle.GetProperty("x").GetDouble(), y = rectangle.GetProperty("y").GetDouble(), width, height, scale = 1 },
                    }).ConfigureAwait(false);
                    png = image.GetProperty("data").GetString();
                }
                else if (mode == "tree")
                {
                    text = FormatTree(await Send("Accessibility.queryAXTree", new { objectId = element }).ConfigureAwait(false));
                }
                else
                {
                    text = (await dom.OnElementAsync(element, "function() { return (this.innerText ?? '').slice(0, 200000); }")
                        .ConfigureAwait(false)).GetString();
                }
            }
            else if (screenshot)
            {
                // Chromium needs a rendered surface even when a later target made this tab backgrounded.
                await page.CallAsync("Page.bringToFront", null, timeout.Token).ConfigureAwait(false);
                png = (await page.CallAsync("Page.captureScreenshot", new { format = "png" }, timeout.Token).ConfigureAwait(false)).GetProperty("data").GetString();
            }
            else if (mode == "text")
            {
                text = (await page.CallAsync("Runtime.evaluate", new { expression = "document.body ? document.body.innerText.slice(0,200000) : ''", returnByValue = true }, timeout.Token).ConfigureAwait(false)).GetProperty("result").GetProperty("value").GetString();
            }
            else
            {
                var tree = await page.CallAsync("Accessibility.getFullAXTree", null, timeout.Token).ConfigureAwait(false);
                text = FormatTree(tree);
            }
            Check(caller, entry.Generation);
            RequireLiveEntry(entry);
            return new("", true, Url: info.Url, Title: info.Title, Text: text, ImagePng: png, TabId: tabId);
        }
        catch (Exception ex) when (IsBrowserFailure(ex)) { return new("", false, Error: Code(ex) + ": " + Message(ex)); }
    }

    private static string FormatTree(JsonElement tree)
    {
        string text = string.Join('\n', tree.GetProperty("nodes").EnumerateArray()
            .Where(node => !node.GetProperty("ignored").GetBoolean() && node.TryGetProperty("name", out _))
            .Select(node => AxValue(node, "role") + ": " + AxValue(node, "name")));
        return text[..Math.Min(text.Length, 200_000)];
    }

    private Entry RequireEntry(string caller, string? tabId) =>
        tabId is not null && _tabs.TryGetValue(tabId, out var entry) && entry.Owner == caller
            ? entry : throw new OwnedTabException("not_owner", "This tab does not belong to this session.");

    private void RequireLiveEntry(Entry entry)
    {
        if (!_tabs.TryGetValue(entry.TabId, out var current) || current != entry || _closed.ContainsKey((entry.Generation, entry.Target)))
        {
            throw new OwnedTabException("tab_gone", "The tab has closed.");
        }
    }

    private AgentBrowserHost.Session RequireSession(string caller) => browsers.SessionFor(caller)
        ?? throw new OwnedTabException("session_ended", "The browser run has ended.");

    private Entry Register(string caller, Guid generation, string target, string purpose, string? context)
    {
        lock (_tabs)
        {
            var entry = _tabs.Values.FirstOrDefault(e => e.Generation == generation && e.Target == target);
            entry = entry is null ? new("owned:" + Guid.NewGuid().ToString("N"), caller, generation, target, purpose, context)
                : entry with { Purpose = purpose };
            _tabs[entry.TabId] = entry;
            return entry;
        }
    }

    private async Task<AgentTabBoundary> BoundaryAsync(string caller, AgentBrowserHost.Session session, CancellationToken token)
    {
        await _boundaryGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_boundaries.TryGetValue(session.Generation, out var existing)) return existing;
            var boundary = new AgentTabBoundary((target, context) =>
            {
                if (browsers.SessionFor(caller)?.Generation != session.Generation) return false;
                Register(caller, session.Generation, target, "self", context);
                return true;
            }, target =>
            {
                _closed[(session.Generation, target)] = 0;
                browsers.TargetClosed(session.Generation, target);
            }, addressPolicy);
            try
            {
                await boundary.StartAsync(session.Upstream, token).ConfigureAwait(false);
                if (!browsers.OwnBoundary(caller, session.Generation, boundary))
                    throw new OwnedTabException("session_ended", "The browser run has ended.");
                _boundaries[session.Generation] = boundary;
                return boundary;
            }
            catch { boundary.Dispose(); throw; }
        }
        finally { _boundaryGate.Release(); }
    }

    private AgentBrowserHost.Session Check(string caller, Guid generation, bool mutate = false)
    {
        var session = RequireSession(caller);
        if (session.Generation != generation)
        {
            throw new OwnedTabException("session_ended", "The browser run has ended.");
        }
        if (mutate && session.OperatorDrives)
        {
            throw new OwnedTabException("operator_drives", "The operator is driving this browser.");
        }
        return session;
    }

    private static async Task<(string Url, string Title)> MetadataAsync(CdpPage page, CancellationToken token)
    {
        var result = await page.CallAsync("Runtime.evaluate", new { expression = "({url:location.href,title:document.title})", returnByValue = true }, token).ConfigureAwait(false);
        var value = result.GetProperty("result").GetProperty("value");
        if (!AgentTabBoundary.IsWeb(value.GetProperty("url").GetString()))
            throw new OwnedTabException("invalid_argument", "Only http(s) pages are allowed.");
        return (value.GetProperty("url").GetString() ?? "", value.GetProperty("title").GetString() ?? "");
    }

    private static string RequiredString(JsonElement value, string property) =>
        value.TryGetProperty(property, out var field) && field.ValueKind == JsonValueKind.String && field.GetString() is { Length: > 0 } text
            ? text : throw new OwnedTabException("browser_unavailable", $"The browser response is missing {property}.");

    internal static bool IsBrowserFailure(Exception ex) => ex is OwnedTabException or IOException or HttpRequestException or OperationCanceledException or System.Net.WebSockets.WebSocketException or ObjectDisposedException;
    internal static string Code(Exception ex) => ex is OwnedTabException owned ? owned.Code : ex is OperationCanceledException ? "timeout" : "browser_unavailable";
    internal static string Message(Exception ex) => ex is OwnedTabException ? ex.Message : "The browser operation could not complete.";
    private static OwnedTabException BoundaryFailure(AgentTabBoundary.Blocked? blocked) =>
        new(blocked?.Code ?? "browser_unavailable", blocked?.Error ?? "Navigation failed.");
    private sealed class OwnedTabException(string code, string message) : Exception(message) { public string Code { get; } = code; }
}
