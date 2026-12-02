using System.Text.Json;
using Cockpit.Plugins.Abstractions.Sessions;

namespace Cockpit.Plugin.ClaudeProvider;

// Folds a Claude SDK session's figures into the provider-neutral `PluginSessionStatus` (AC-530). Context used to be
// derived from tokens over window size, but broke on 2.1.226 when model naming diverged between lines — asked for
// directly instead, so an unreported figure stays absent rather than reading as zero.
internal sealed class ClaudeSdkUsage
{
    // DateTimeOffset.FromUnixTimeSeconds' own accepted range, asserted against the constants below in the tests so
    // this stays a guard rather than two numbers that drifted apart.
    private const long _MinEpochSeconds = -62135596800;
    private const long _MaxEpochSeconds = 253402300799;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, PluginRateLimitWindow> _windows = new(StringComparer.Ordinal);
    private readonly ClaudeModelIntelligence? _intelligence;
    private readonly Action<PluginModelObservation>? _recordObservation;
    private readonly string? _profile;

    private double? _contextUsedPercent;
    private long? _contextTokens;
    private string? _model;

    private volatile PluginSessionStatus? _status;

    // The latest snapshot, or `null` while the CLI has reported neither figure — which is also
    // what a session reports before its first turn settles.
    public PluginSessionStatus? Status => _status;

    public void ObserveModel(string? model) => _model = string.IsNullOrWhiteSpace(model) ? null : model;

    public ClaudeSdkUsage(
        ClaudeModelIntelligence? intelligence = null,
        Action<PluginModelObservation>? recordObservation = null,
        string? profile = null)
    {
        _profile = profile;
        _intelligence = intelligence;
        _recordObservation = recordObservation;
    }

    // Folds in the account-wide allowances from a `get_usage` reply. Keyed on the same wire names as
    // `rate_limit_event`, so a later event that carries a figure of its own replaces this one rather than
    // sitting beside it under a second label.
    public void ObserveAccountWindows(IReadOnlyDictionary<string, PluginRateLimitWindow> windows)
    {
        lock (_gate)
        {
            var changed = false;
            foreach (var (key, window) in windows)
            {
                if (_windows.TryGetValue(key, out var existing) && existing == window)
                {
                    continue;
                }

                _windows[key] = window;
                changed = true;
            }

            if (changed)
            {
                _Publish();
            }
        }

        _intelligence?.ObserveWindows(windows.Values, "Claude get_usage", DateTimeOffset.UtcNow, _recordObservation, _model, _profile);
    }

    // Folds in a `get_context_usage` reply — the CLI's own `percentage`, the figure `/context` prints. A reply
    // without one leaves the previous reading standing rather than blanking the segment.
    public void ObserveContextUsage(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object
            || !response.TryGetProperty("percentage", out var percentage)
            || percentage.ValueKind != JsonValueKind.Number
            || !percentage.TryGetDouble(out var percent)
            || !double.IsFinite(percent))
        {
            return;
        }

        lock (_gate)
        {
            _contextUsedPercent = Math.Clamp(percent, 0, 100);
            _Publish();
        }
    }

    // AC-2419: summed `modelUsage`; null while unknown, since a resumed session's totals include earlier processes.
    private (long Input, long Output, long CacheRead, long CacheCreation)? _modelTotals = (0, 0, 0, 0);
    private bool _compacted;

    public void ObserveResume() => _modelTotals = null;

    // The CLI leaves a `/compact` turn's own `usage` at zero (measured); null means keep what the turn reported.
    public PluginTokenUsage? ObserveCompaction(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("type", out var type)
            || type.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        if (type.GetString() is "system")
        {
            _compacted |= root.TryGetProperty("subtype", out var subtype)
                && subtype.ValueKind == JsonValueKind.String && subtype.GetString() is "compact_boundary";
            return null;
        }

        if (type.GetString() is not "result")
        {
            return null;
        }

        var compacted = _compacted;
        _compacted = false;
        var before = _modelTotals;
        if (!root.TryGetProperty("modelUsage", out var models) || models.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        (long Input, long Output, long CacheRead, long CacheCreation) after = (0, 0, 0, 0);
        foreach (var model in models.EnumerateObject())
        {
            after = (
                after.Input + _Count(model.Value, "inputTokens"),
                after.Output + _Count(model.Value, "outputTokens"),
                after.CacheRead + _Count(model.Value, "cacheReadInputTokens"),
                after.CacheCreation + _Count(model.Value, "cacheCreationInputTokens"));
        }

        _modelTotals = after;
        var countedByTheTurn = root.TryGetProperty("usage", out var usage)
            && _Count(usage, "input_tokens") + _Count(usage, "output_tokens")
                + _Count(usage, "cache_read_input_tokens") + _Count(usage, "cache_creation_input_tokens") > 0;
        if (!compacted || countedByTheTurn || before is not { } previous)
        {
            return null;
        }

        return new PluginTokenUsage(
            _Delta(after.Input, previous.Input),
            _Delta(after.Output, previous.Output),
            _Delta(after.CacheRead, previous.CacheRead),
            _Delta(after.CacheCreation, previous.CacheCreation));

        static int _Delta(long now, long then) => (int)Math.Clamp(now - then, 0, int.MaxValue);
    }

    // AC-2413: when the next main-conversation request was sent, and when the newest one that started was.
    private DateTimeOffset? _requestSentAt;
    private DateTimeOffset? _requestStartedAt;

    // A message handed to an idle CLI; one queued behind a running turn starts no request yet.
    public void ObserveUserMessageSent()
    {
        lock (_gate)
        {
            if (_requestStartedAt is null)
            {
                _requestSentAt ??= DateTimeOffset.UtcNow;
            }
        }
    }

    // The start of the turn's last request, null if it was not seen; the next turn begins from nothing.
    public DateTimeOffset? TakeCacheRequestStart()
    {
        lock (_gate)
        {
            var startedAt = _requestStartedAt;
            _requestSentAt = _requestStartedAt = null;
            return startedAt;
        }
    }

    // A tool result sends the next request and `message_start` confirms it went out. That event arrives later than
    // the start, so it only commits the time noted before it.
    private void _ObserveRequestStart(JsonElement root, string? type)
    {
        if (type is not ("user" or "stream_event")
            || root.TryGetProperty("parent_tool_use_id", out var parent) && parent.ValueKind == JsonValueKind.String)
        {
            return;
        }

        lock (_gate)
        {
            if (type is "user")
            {
                _requestSentAt = DateTimeOffset.UtcNow;
            }
            else if (root.TryGetProperty("event", out var streamed) && streamed.ValueKind == JsonValueKind.Object
                && streamed.TryGetProperty("type", out var kind) && kind.ValueKind == JsonValueKind.String
                && kind.GetString() is "message_start")
            {
                _requestStartedAt = _requestSentAt;
                _requestSentAt = null;
            }
        }
    }

    // Folds one already-parsed stdout line in. Lines this class has no use for are ignored, so it can be handed
    // every line without the caller classifying first.
    public void Observe(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("type", out var type)
            || type.ValueKind != JsonValueKind.String)
        {
            return;
        }

        _ObserveContextTokens(root, type.GetString());
        _ObserveRequestStart(root, type.GetString());
        if (type.GetString() is not "rate_limit_event")
        {
            return;
        }

        var asOf = DateTimeOffset.UtcNow;
        PluginRateLimitWindow? window;
        lock (_gate)
        {
            window = _ObserveRateLimit(root);
            _Publish();
        }

        if (window is not null)
        {
            _intelligence?.ObserveWindows([window], "Claude rate_limit_event", asOf, _recordObservation, _model, _profile);
        }

        if (_IsRateLimitRefusal(root))
        {
            _recordObservation?.Invoke(new PluginModelObservation(ClaudeProviderIds.Claude, PluginModelObservationKind.RateLimitRefusal, asOf) { Model = _model, Profile = _profile });
        }
    }

    // AC-2414: a result's `usage` sums every request of the turn, so the context comes off the newest assistant line.
    private void _ObserveContextTokens(JsonElement root, string? type)
    {
        long? tokens = null;
        if (type is "assistant")
        {
            if (root.TryGetProperty("parent_tool_use_id", out var parent) && parent.ValueKind == JsonValueKind.String
                || !root.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object
                || !message.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            tokens = _Count(usage, "input_tokens") + _Count(usage, "cache_read_input_tokens") + _Count(usage, "cache_creation_input_tokens");
            // A line the CLI made up itself (an error notice) carries zeroes and says nothing about the context.
            if (tokens is 0)
            {
                return;
            }
        }
        else if (type is not "system"
            || !root.TryGetProperty("subtype", out var subtype)
            || subtype.ValueKind != JsonValueKind.String || subtype.GetString() is not "compact_boundary")
        {
            return;
        }

        lock (_gate)
        {
            _contextTokens = tokens;
            _Publish();
        }
    }

    private static long _Count(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var tokens) ? tokens : 0;

    // The CLI restates a window whenever its figure changes, so the newest line for a type replaces the previous one
    // and a type never seen simply has no segment.
    private PluginRateLimitWindow? _ObserveRateLimit(JsonElement root)
    {
        if (!root.TryGetProperty("rate_limit_info", out var info) || info.ValueKind != JsonValueKind.Object
            || !info.TryGetProperty("rateLimitType", out var wireType) || wireType.ValueKind != JsonValueKind.String
            || wireType.GetString() is not { Length: > 0 } key)
        {
            return null;
        }

        // utilization is absent whenever the account is not near the window it names — the percentage then comes
        // from `get_usage` instead, so leaving whatever was already published in place is the point here.
        if (!info.TryGetProperty("utilization", out var utilization) || utilization.ValueKind != JsonValueKind.Number
            || !utilization.TryGetDouble(out var fraction))
        {
            return null;
        }

        // Past the allowance is real and must show; below zero is not a percentage at all. The finiteness check
        // runs on the scaled figure because the overflow happens in the multiply, else it could reach the header
        // as "∞%" and size a bar against nothing.
        var usedPercent = fraction * 100;
        if (!double.IsFinite(usedPercent) || usedPercent < 0)
        {
            return null;
        }

        // resetsAt is epoch seconds when present; a window without one still counts, it just has no scheduled
        // resume. Range-checked rather than handed straight to FromUnixTimeSeconds, which throws outside its own
        // bounds — this runs on the stdout pump, where a throw would end the pump and take the session down.
        DateTimeOffset? resetsAt = info.TryGetProperty("resetsAt", out var reset) && reset.ValueKind == JsonValueKind.Number
            && reset.TryGetInt64(out var epochSeconds)
            && epochSeconds is >= _MinEpochSeconds and <= _MaxEpochSeconds
            ? DateTimeOffset.FromUnixTimeSeconds(epochSeconds)
            : null;

        // Left unclamped exactly as the statusline route leaves it: an account past its allowance genuinely reports
        // more than 100%, and rounding that down to a tidy 100 would hide the overage the operator most needs to see.
        var window = new PluginRateLimitWindow(
            ClaudeUsageSignals.WindowLabel(key),
            usedPercent,
            resetsAt,
            WindowMinutes: null);
        _windows[key] = window;
        return window;
    }

    private static bool _IsRateLimitRefusal(JsonElement root) =>
        root.TryGetProperty("rate_limit_info", out var info)
        && info.ValueKind == JsonValueKind.Object
        && info.TryGetProperty("status", out var status)
        && status.ValueKind == JsonValueKind.String
        && status.GetString() is "rejected" or "denied" or "limited" or "rate_limited";

    private void _Publish()
    {
        // Ordered so the pill reads ctx · 5h · wk however the replies happened to arrive; a window this build has no
        // declaration for sorts last rather than displacing the two the operator knows.
        var windows = _windows.Values
            .OrderBy(window => window.Label switch
            {
                _ when string.Equals(window.Label, ClaudeUsageSignals.WindowLabel(ClaudeUsageSignals.FiveHourWireType), StringComparison.Ordinal) => 0,
                _ when string.Equals(window.Label, ClaudeUsageSignals.WindowLabel(ClaudeUsageSignals.WeeklyWireType), StringComparison.Ordinal) => 1,
                _ => 2,
            })
            .ThenBy(window => window.Label, StringComparer.Ordinal)
            .ToArray();

        var status = new PluginSessionStatus(_contextUsedPercent, windows) { ContextTokens = _contextTokens };
        _status = status.HasAny ? status : null;
    }
}
