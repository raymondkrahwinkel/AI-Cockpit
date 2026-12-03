using System.Runtime.InteropServices;
using System.Text.Json;
using Cockpit.Plugin.Browser.Ipc;
using Xilium.CefGlue;

namespace Cockpit.Plugin.Browser.Host;

internal sealed partial class BrowserHostTab
{
    private const int MaxDiagnosticBytes = 256 * 1024;
    private readonly BrowserDiagnosticLog _diagnostics = new();
    private long _documentRevision;

    // The isolated world uses Chromium's DOM methods even if the page replaces those methods in its own world.
    private const string QueryScript = """
        (() => {
            const matches = document.querySelectorAll(%SELECTOR%);
            const elements = [];
            for (let i = 0; i < Math.min(matches.length, 20); i++) {
                const element = matches[i];
                const attributes = Object.create(null);
                for (const attr of Array.from(element.attributes).filter(a => /^(data|aria)-/.test(a.name)).slice(0, 20)) {
                    if (attr.name.length <= 100) attributes[attr.name] = attr.value.length <= 240 ? attr.value : "[redacted]";
                }
                elements.push({ tag: element.localName, attributes, textLength: element.textContent.length, childCount: element.childElementCount });
            }
            return { count: matches.length, elements };
        })()
        """;

    private void _StartDiagnostics(CefBrowserHost host)
    {
        _devToolsObserver ??= host.AddDevToolsMessageObserver(new DevToolsObserver(this));
        var arguments = CefDictionaryValue.Create();
        arguments.SetInt("maxPostDataSize", 0);
        host.ExecuteDevToolsMethod(Interlocked.Increment(ref _devToolsId), "Network.enable", arguments);
        host.ExecuteDevToolsMethod(Interlocked.Increment(ref _devToolsId), "Runtime.enable", CefDictionaryValue.Create());
    }

    private void _OnDiagnosticEvent(string method, nint parameters, int size)
    {
        if (size <= 0 || size > MaxDiagnosticBytes || method is not ("Network.requestWillBeSent" or
            "Network.responseReceived" or "Network.loadingFinished" or "Network.loadingFailed" or
            "Runtime.executionContextCreated" or "Runtime.executionContextDestroyed" or "Runtime.executionContextsCleared"))
        {
            return;
        }

        try
        {
            using var json = JsonDocument.Parse(Marshal.PtrToStringUTF8(parameters, size) ?? "{}");
            if (method.StartsWith("Runtime.", StringComparison.Ordinal))
            {
                _OnRuntimeContext(method, json.RootElement);
            }
            else
            {
                _diagnostics.Network(method, json.RootElement);
            }
        }
        catch (JsonException)
        {
        }
    }

    internal async Task<JsonElement> DiagnosticsAsync(BrowserIpcMessage message, CancellationToken token)
    {
        var request = message.Payload.Deserialize<BrowserTabDiagnostics>() ?? throw new InvalidDataException("Missing browser diagnostics request.");
        long revision = 0;
        JsonElement result = default;
        await OnCefAsync(() =>
        {
            _VerifyDiagnosticDocument(request.Origin);
            revision = _documentRevision;
            if (request.Kind == "console")
            {
                result = _diagnostics.ReadConsole(request.Since);
            }
        }, token);
        if (request.Kind == "console")
        {
            return result;
        }

        void Verify(CefBrowser _) => _VerifyDiagnosticDocument(request.Origin, revision);
        using var tree = await _DiagnosticMethodAsync("Page.getFrameTree", [], Verify, token);
        var main = tree.RootElement.GetProperty("frameTree").GetProperty("frame");
        switch (request.Kind)
        {
            case "network":
                var loader = main.GetProperty("loaderId").GetString();
                await OnCefAsync(() =>
                {
                    _VerifyDiagnosticDocument(request.Origin, revision);
                    result = string.IsNullOrEmpty(loader)
                        ? JsonSerializer.SerializeToElement(new { requests = Array.Empty<object>() })
                        : _diagnostics.ReadNetwork(loader, request.Text ?? "");
                }, token);
                return result;
            case "query" when request.Text is { Length: > 0 and <= 1000 } selector:
            {
                using var world = await _DiagnosticMethodAsync("Page.createIsolatedWorld",
                    new() { ["frameId"] = main.GetProperty("id").GetString() ?? "", ["worldName"] = "cockpit-diagnostics" }, Verify, token);
                using var evaluated = await _DiagnosticMethodAsync("Runtime.evaluate", new()
                {
                    ["contextId"] = world.RootElement.GetProperty("executionContextId").GetInt32(),
                    ["expression"] = QueryScript.Replace("%SELECTOR%", JsonSerializer.Serialize(selector), StringComparison.Ordinal),
                    ["returnByValue"] = true,
                }, Verify, token);
                if (evaluated.RootElement.TryGetProperty("exceptionDetails", out _))
                {
                    throw new InvalidDataException("The CSS selector could not be evaluated.");
                }
                await OnCefAsync(() => _VerifyDiagnosticDocument(request.Origin, revision), token);
                return BrowserDiagnosticRedaction.Json(evaluated.RootElement.GetProperty("result").GetProperty("value"));
            }
            default:
                throw new InvalidDataException("Invalid browser diagnostics request.");
        }
    }

    private async Task<JsonDocument> _DiagnosticMethodAsync(string method, Dictionary<string, object> parameters,
        Action<CefBrowser> verify, CancellationToken token) =>
        JsonDocument.Parse(await _ExecuteDevToolsAsync(method, parameters, token, verify, MaxDiagnosticBytes)
            ?? throw new InvalidDataException("The page did not return a bounded diagnostics result."));

    private void _VerifyDiagnosticDocument(string origin, long? revision = null)
    {
        if (_closing || (revision is { } expected && _documentRevision != expected) ||
            ControlPolicy.SameOrigin(_browser?.GetMainFrame()?.Url, origin) == false)
        {
            throw new InvalidDataException("The shared document changed.");
        }
    }
}
