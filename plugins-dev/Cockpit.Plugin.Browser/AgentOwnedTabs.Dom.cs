using System.Text.Json;

namespace Cockpit.Plugin.Browser;

internal sealed partial class AgentOwnedTabs
{
    private static bool ValidSelector(string? selector, string? selectorType, string? name) =>
        selector is null ? selectorType is null && name is null
            : !string.IsNullOrWhiteSpace(selector) && selector.Length <= 2000 &&
                ((selectorType is null or "css" or "text") && name is null || selectorType == "role" && name is null or { Length: <= 2000 });

    private sealed class TabDom(Func<string, object?, Task<JsonElement>> send)
    {
        private const string FindText = """
            text => {
                const normalize = value => value.replace(/\s+/gu, ' ').trim();
                const wanted = normalize(text);
                const elements = Array.from(document.body?.querySelectorAll('*') ?? []);
                const matches = elements.filter(e => e.getClientRects().length > 0 &&
                    (e.checkVisibility?.({visibilityProperty: true}) ?? true) &&
                    typeof e.innerText === 'string' && normalize(e.innerText) === wanted);
                return matches.find((e, i) => !matches[i+1] || !e.contains(matches[i+1])) ??
                    (normalize(document.body?.innerText ?? '') === wanted ? document.body : null);
            }
            """;

        public async Task<string?> FindAsync(string selector, string? selectorType, string? name)
        {
            JsonElement tree = await send("Page.getFrameTree", null).ConfigureAwait(false);
            string frameId = RequiredString(tree.GetProperty("frameTree").GetProperty("frame"), "id");
            JsonElement world = await send("Page.createIsolatedWorld", new { frameId, worldName = "cockpit-browser-dom" }).ConfigureAwait(false);
            int contextId = world.GetProperty("executionContextId").GetInt32();
            if (selectorType == "role")
            {
                JsonElement ax = await send("Accessibility.getFullAXTree", new { frameId }).ConfigureAwait(false);
                foreach (JsonElement node in ax.GetProperty("nodes").EnumerateArray())
                {
                    if (!node.GetProperty("ignored").GetBoolean() && node.TryGetProperty("backendDOMNodeId", out var backendNode) &&
                        string.Equals(AxValue(node, "role"), selector, StringComparison.OrdinalIgnoreCase) &&
                        (name is null || AxValue(node, "name") == name))
                    {
                        JsonElement resolved = await send("DOM.resolveNode", new
                        {
                            backendNodeId = backendNode.GetInt32(), executionContextId = contextId,
                        }).ConfigureAwait(false);
                        return RequiredString(resolved.GetProperty("object"), "objectId");
                    }
                }
                return null;
            }
            string literal = JsonSerializer.Serialize(selector);
            string expression = selectorType == "text" ? "(" + FindText + ")(" + literal + ")"
                : "document.querySelector(" + literal + ")";
            JsonElement result = await send("Runtime.evaluate", new { expression, contextId }).ConfigureAwait(false);
            JsonElement remote = EvaluationResult(result);
            return remote.TryGetProperty("objectId", out var value) ? value.GetString() : null;
        }

        public async Task<string> RequireAsync(string? selector, string? selectorType, string? name)
        {
            if (selector is null || await FindAsync(selector, selectorType, name).ConfigureAwait(false) is not { } element)
            {
                throw new OwnedTabException("element_not_found", "No element matches the selector.");
            }
            return element;
        }

        public async Task<JsonElement> OnElementAsync(string objectId, string functionDeclaration)
        {
            JsonElement result = await send("Runtime.callFunctionOn", new { objectId, functionDeclaration, returnByValue = true }).ConfigureAwait(false);
            return EvaluationResult(result).GetProperty("value");
        }

        public Task ReleaseAsync(string objectId) => send("Runtime.releaseObject", new { objectId });
    }

    private static JsonElement EvaluationResult(JsonElement evaluation)
    {
        if (evaluation.TryGetProperty("exceptionDetails", out _))
        {
            throw new OwnedTabException("invalid_argument", "The selector or page operation failed.");
        }
        return evaluation.GetProperty("result");
    }

    private static string? AxValue(JsonElement node, string key) =>
        node.TryGetProperty(key, out var field) && field.TryGetProperty("value", out var value) ? value.GetString() : null;
}
