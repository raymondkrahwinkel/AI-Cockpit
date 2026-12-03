using System.Text;
using System.Text.Json;
using Cockpit.Plugin.Browser.Ipc;
using Xilium.CefGlue;

namespace Cockpit.Plugin.Browser.Host;

internal sealed partial class BrowserHostTab
{
    private const int MaxEvaluationBytes = 16 * 1024;
    private const string RedactionWorld = "cockpit-evaluation-redaction";
    private readonly Dictionary<string, ScriptContext> _scriptContexts = [];

    // Kept inside the browser host. An isolated world prevents page overrides from hiding values from redaction.
    private const string RedactionValues = """
        (() => {
            const values = new Set();
            let size = 0;
            const add = value => {
                if (!value || values.has(value)) return;
                size += value.length;
                if (size > 32000 || values.size >= 512) throw new Error();
                values.add(value);
            };
            const credentials = (object, depth) => {
                if (depth > 12) throw new Error();
                if (!object || typeof object !== "object") return;
                for (const [key, value] of Object.entries(object)) {
                    if (/auth|cookie|secret|token|password|api[-_]?key|session/i.test(key)) {
                        if (typeof value === "string" || typeof value === "number") add(String(value));
                    }
                    credentials(value, depth + 1);
                }
            };
            for (const item of document.cookie.split(";")) {
                const equals = item.indexOf("=");
                if (equals >= 0) add(item.slice(equals + 1));
            }
            for (const name of ["localStorage", "sessionStorage"]) {
                const storage = globalThis[name];
                for (let i = 0; i < storage.length; i++) {
                    const value = storage.getItem(storage.key(i));
                    add(value);
                    let parsed;
                    try { parsed = JSON.parse(value); } catch { continue; }
                    credentials(parsed, 0);
                }
            }
            return Array.from(values);
        })()
        """;

    internal async Task<JsonElement> EvaluateAsync(BrowserIpcMessage message, CancellationToken token)
    {
        var call = message.Payload.Deserialize<BrowserTabEvaluate>() ?? throw new InvalidDataException("Missing browser evaluation.");
        if (call.Script.Length is 0 or > 4000)
        {
            throw new InvalidDataException("Invalid browser evaluation script.");
        }

        long revision = 0;
        await OnCefAsync(() =>
        {
            lock (_control)
            {
                revision = _documentRevision;
                VerifyControl(_browser);
            }
        }, token);

        using var tree = await _DiagnosticMethodAsync("Page.getFrameTree", [], VerifyDocument, token);
        var frame = tree.RootElement.GetProperty("frameTree").GetProperty("frame");
        var frameId = frame.GetProperty("id").GetString() ?? throw new InvalidDataException();
        using var world = await _DiagnosticMethodAsync("Page.createIsolatedWorld",
            new() { ["frameId"] = frameId, ["worldName"] = RedactionWorld }, VerifyDocument, token);
        int isolatedId = world.RootElement.GetProperty("executionContextId").GetInt32();
        ScriptContext? page = null;
        ScriptContext? redaction = null;
        await OnCefAsync(() =>
        {
            VerifyDocument(_browser);
            page = _scriptContexts.Values.LastOrDefault(context => context.FrameId == frameId && context.IsDefault);
            redaction = _scriptContexts.Values.LastOrDefault(context => context.FrameId == frameId &&
                context.Id == isolatedId && context.Name == RedactionWorld && context.IsDefault == false);
        }, token);
        if (page is null || redaction is null)
        {
            throw new InvalidDataException("The shared document execution context was unavailable.");
        }

        var secrets = new HashSet<string>(StringComparer.Ordinal);
        await CaptureSecretsAsync();
        string? raw = await _ExecuteDevToolsAsync("Runtime.evaluate", new Dictionary<string, object>
        {
            ["expression"] = call.Script,
            ["uniqueContextId"] = page.UniqueId,
            ["returnByValue"] = true,
            ["awaitPromise"] = true,
            ["timeout"] = 1500,
            ["allowUnsafeEvalBlockedByCSP"] = false,
        }, token, VerifyControl, MaxEvaluationBytes, underControl: true);
        using var evaluated = JsonDocument.Parse(raw ?? throw new InvalidDataException("The evaluation result was unavailable."));
        var value = _EvaluationValue(evaluated.RootElement);
        await CaptureSecretsAsync();
        var result = BrowserDiagnosticRedaction.Json(value, secrets);
        if (Encoding.UTF8.GetByteCount(result.GetRawText()) > MaxEvaluationBytes)
        {
            throw new InvalidDataException("The evaluation result exceeded its limit.");
        }
        return result;

        void VerifyDocument(CefBrowser? browser)
        {
            _VerifyDiagnosticDocument(call.Origin, revision);
            if (browser?.GetMainFrame()?.Url != call.Address)
            {
                throw new InvalidDataException("The tab address changed.");
            }
        }

        void VerifyControl(CefBrowser? browser)
        {
            VerifyDocument(browser);
            if (_actingGrant != call.Grant || _controlOrigin != call.Origin)
            {
                throw new InvalidDataException("The evaluation control grant ended.");
            }
        }

        async Task CaptureSecretsAsync()
        {
            using var snapshot = await _DiagnosticMethodAsync("Runtime.evaluate", new()
            {
                ["expression"] = RedactionValues,
                ["uniqueContextId"] = redaction.UniqueId,
                ["returnByValue"] = true,
                ["timeout"] = 1000,
            }, VerifyDocument, token);
            foreach (var item in _EvaluationValue(snapshot.RootElement).EnumerateArray())
            {
                if (item.GetString() is { Length: > 0 } secret)
                {
                    secrets.Add(secret);
                }
            }
        }
    }

    private static JsonElement _EvaluationValue(JsonElement root)
    {
        if (root.TryGetProperty("exceptionDetails", out _))
        {
            throw new InvalidDataException("JavaScript evaluation failed.");
        }
        var result = root.GetProperty("result");
        return result.TryGetProperty("value", out var value) ? value : JsonSerializer.SerializeToElement<object?>(null);
    }

    private void _OnRuntimeContext(string method, JsonElement data)
    {
        switch (method)
        {
            case "Runtime.executionContextsCleared":
                _scriptContexts.Clear();
                break;
            case "Runtime.executionContextDestroyed" when data.TryGetProperty("executionContextUniqueId", out var removed):
                _scriptContexts.Remove(removed.GetString() ?? "");
                break;
            case "Runtime.executionContextCreated" when data.TryGetProperty("context", out var context) &&
                context.TryGetProperty("auxData", out var info) && info.TryGetProperty("frameId", out var frame) &&
                info.TryGetProperty("isDefault", out var isDefault) && context.TryGetProperty("uniqueId", out var unique):
                var name = context.GetProperty("name").GetString() ?? "";
                if ((isDefault.GetBoolean() || name == RedactionWorld) &&
                    frame.GetString() is { } frameId && unique.GetString() is { } uniqueId)
                {
                    if (_scriptContexts.Count >= 128)
                    {
                        _scriptContexts.Remove(_scriptContexts.Keys.First());
                    }
                    _scriptContexts[uniqueId] = new ScriptContext(context.GetProperty("id").GetInt32(), uniqueId, frameId, name, isDefault.GetBoolean());
                }
                break;
        }
    }

    private sealed record ScriptContext(int Id, string UniqueId, string FrameId, string Name, bool IsDefault);
}
