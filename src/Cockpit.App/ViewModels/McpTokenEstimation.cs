using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Mcp;
using Cockpit.Infrastructure.Mcp;
using Cockpit.Infrastructure.Sessions;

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

    // AC-2411: the same total, saying what it costs on this route. `onDemand` is a provider that loads tools through
    // its own search (Claude, Codex); otherwise `prefix` is what `LocalPrefix` worked out, and null — a route whose
    // rules this dialog cannot replay, or a count it cannot trust — keeps the neutral tools-only wording.
    public static string SummaryLabel(IEnumerable<McpServerSelectionItemViewModel> items, bool onDemand, (int Tokens, bool Search)? prefix)
    {
        var (tokens, _, anyEstimating, anyUnknown) = Total(items);
        if (anyEstimating)
        {
            return "MCP tools: estimating…";
        }

        var total = McpToolTokenMath.Format(tokens);
        var line = onDemand
            ? $"MCP tools: ~{total} tokens of tool schemas — loaded on demand (tool search)"
            : prefix switch
            {
                { Search: true } search => $"MCP tools: ~{total} tokens of tool schemas — ~{McpToolTokenMath.Format(search.Tokens)} sent with every turn, the rest on demand (tool search)",
                { } preload => $"MCP tools: ~{McpToolTokenMath.Format(preload.Tokens)} tokens sent with every turn",
                null => $"MCP tools: ~{total} tokens (estimate, tools only)",
            };
        return anyUnknown ? line + " + some unknown" : line;
    }

    // AC-2411: the per-turn prefix by `OpenAiCompatSessionDriver._BuildTurnTools`' rules (ticked + always-mounted vs the
    // threshold). Null when a count is unknown or `autoMounted` (git's PR endpoint) could flip the mode.
    public static (int Tokens, bool Search)? LocalPrefix(
        IEnumerable<McpServerSelectionItemViewModel> items,
        IReadOnlyList<McpServerSelectionItemViewModel> alwaysMounted,
        IReadOnlyList<McpServerSelectionItemViewModel> autoMounted)
    {
        var ticked = items.Where(item => item.IsEnabledForSession).ToList();
        if (ticked.Concat(alwaysMounted).Concat(autoMounted).Any(item => item.IsEstimatingTokens || item.TokenEstimate is not { Available: true }))
        {
            return null;
        }

        static int Tools(IEnumerable<McpServerSelectionItemViewModel> rows) => rows.Sum(row => row.TokenEstimate!.ToolCount);
        static int Tokens(IEnumerable<McpServerSelectionItemViewModel> rows) => rows.Sum(row => row.TokenEstimate!.EstimatedTokens);

        var tools = Tools(ticked) + Tools(alwaysMounted);
        if (tools > CockpitToolSearch.PreloadThreshold)
        {
            return (Tokens(alwaysMounted) + Tokens(ticked.Where(row => CodingTools.StaysNative(row.Name))), true);
        }

        // ponytail: an auto-mount that fits under the threshold adds its own schemas on top, so this is the floor of the
        // prefix — enough for a warning that never fires falsely; count the working directory's repo if it must be exact.
        return tools + Tools(autoMounted) <= CockpitToolSearch.PreloadThreshold
            ? (Tokens(ticked) + Tokens(alwaysMounted), false)
            : null;
    }
}
