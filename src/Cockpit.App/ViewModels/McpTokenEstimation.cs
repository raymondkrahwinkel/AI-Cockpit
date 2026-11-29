using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Mcp;
using Cockpit.Infrastructure.Mcp;

namespace Cockpit.App.ViewModels;

// Shared AC-134 helpers for an MCP-server checklist (the New-session dialog and the profile editor both use one):
// estimating each row's tool tokens in the background, and rolling the ticked rows up into a labelled running total.
internal static class McpTokenEstimation
{
    // Estimates each server in turn (the estimator caches, so re-runs are cheap unless `refresh`),
    // marking each row as estimating while its turn is in flight. A per-server failure lands as an unavailable
    // estimate rather than stopping the rest.
    public static async Task EstimateAllAsync(
        IReadOnlyList<McpServerSelectionItemViewModel> items,
        IMcpToolTokenEstimator estimator,
        bool refresh,
        CancellationToken cancellationToken)
    {
        foreach (var item in items)
        {
            // A newer run (a refresh, or the dialog closing) supersedes this one — stop launching estimates rather
            // than churn through the rest; the row's flag is set only when its turn comes, so no row is left stuck
            // "estimating".
            cancellationToken.ThrowIfCancellationRequested();

            item.IsEstimatingTokens = true;
            try
            {
                item.TokenEstimate = await estimator.EstimateAsync(item.Name, refresh, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                item.IsEstimatingTokens = false;
                throw;
            }
            catch
            {
                item.TokenEstimate = McpServerToolEstimate.Unavailable(item.Name);
            }
            finally
            {
                item.IsEstimatingTokens = false;
            }
        }
    }

    // The rolled-up figure over the *ticked* rows: the summed known tokens, whether any ticked row is still counting,
    // and whether any ticked row's cost is unknown (a server that would not enumerate).
    public static (int Tokens, int Tools, bool AnyEstimating, bool AnyUnknown) Total(IEnumerable<McpServerSelectionItemViewModel> items)
    {
        var tokens = 0;
        var tools = 0;
        var anyEstimating = false;
        var anyUnknown = false;

        foreach (var item in items.Where(item => item.IsEnabledForSession))
        {
            if (item.IsEstimatingTokens)
            {
                anyEstimating = true;
            }
            else if (item.TokenEstimate is { Available: true } estimate)
            {
                tokens += estimate.EstimatedTokens;
                tools += estimate.ToolCount;
            }
            else if (item.TokenEstimate is { Available: false })
            {
                anyUnknown = true;
            }
        }

        return (tokens, tools, anyEstimating, anyUnknown);
    }

    // The operator-facing summary line for the ticked rows, labelled clearly as a tools-only estimate. The profile
    // editor has no session route yet, so it keeps this neutral form; the New-session dialog passes the route.
    public static string SummaryLabel(IEnumerable<McpServerSelectionItemViewModel> items)
    {
        var (tokens, _, anyEstimating, anyUnknown) = Total(items);
        if (anyEstimating)
        {
            return "MCP tools: estimating…";
        }

        var line = $"MCP tools: ~{McpToolTokenMath.Format(tokens)} tokens (estimate, tools only)";
        return anyUnknown ? line + " + some unknown" : line;
    }

    // AC-2411: the same total, saying what it costs on this route. `onDemandAlways` is a provider that always loads
    // tools through search (Claude's own tool search, Codex on the gateway's fallback); every other route — the
    // OpenAI-compat driver and the gateway for other plugins — preloads everything up to the search threshold.
    public static string SummaryLabel(IEnumerable<McpServerSelectionItemViewModel> items, bool onDemandAlways)
    {
        var (tokens, _, anyEstimating, anyUnknown) = Total(items);
        if (anyEstimating)
        {
            return "MCP tools: estimating…";
        }

        var line = PreloadTokens(items, onDemandAlways) > 0
            ? $"MCP tools: ~{McpToolTokenMath.Format(tokens)} tokens sent with every turn"
            : $"MCP tools: ~{McpToolTokenMath.Format(tokens)} tokens of tool schemas — loaded on demand (tool search)";
        return anyUnknown ? line + " + some unknown" : line;
    }

    // The part of the total that sits in every turn's prefix: all of it up to `CockpitToolSearch.PreloadThreshold`
    // tools, none past it (only `search_tools`/`call_tool` and always-mounted tools go along then).
    public static int PreloadTokens(IEnumerable<McpServerSelectionItemViewModel> items, bool onDemandAlways)
    {
        var (tokens, tools, _, _) = Total(items);
        return onDemandAlways || tools > CockpitToolSearch.PreloadThreshold ? 0 : tokens;
    }
}
