using System.Globalization;
using System.Text.RegularExpressions;

namespace Cockpit.Plugin.OnePassword;

internal sealed partial class OnePasswordUsage
{
    private readonly Queue<DateTimeOffset> _calls = new();
    private RateLimit[]? _limits;
    private DateTimeOffset? _checkedAt;
    private string? _error;
    private string? _healthError;
    private DateTimeOffset _retryAt;

    public void CountCall(DateTimeOffset now)
    {
        lock (_calls)
        {
            _Prune(now);
            _calls.Enqueue(now);
        }
    }

    public (string? Error, UsageReply Usage) Snapshot(DateTimeOffset now)
    {
        lock (_calls)
        {
            _Prune(now);
            var error = now < _retryAt ? OnePasswordException.RateLimited(_retryAt - now).Reason : _error ?? _healthError;
            var hourAgo = now.AddHours(-1);
            return (error, new UsageReply(_calls.Count(call => call > hourAgo), _calls.Count, _limits, _checkedAt));
        }
    }

    // The last call's failure; a later successful call clears it, so the status does not stay on a recovered error.
    public bool SetError(string? error)
    {
        lock (_calls)
        {
            var changed = _error != error;
            _error = error;
            return changed;
        }
    }

    // Set only by a retest; ordinary calls do not clear it.
    public void SetHealthError(string? error)
    {
        lock (_calls)
        {
            _error = null;
            _healthError = error;
        }
    }

    public DateTimeOffset RecordLimit(DateTimeOffset now, TimeSpan? retryAfter)
    {
        lock (_calls)
        {
            var reset = _limits?.Where(limit => limit.Used >= limit.Limit && limit.ResetsAt > now)
                .Max(limit => limit.ResetsAt);
            _retryAt = retryAfter is { } delay ? now + delay : reset ?? now.AddMinutes(5);
            if (reset is { } knownReset && knownReset > _retryAt)
            {
                _retryAt = knownReset;
            }

            _error = "rate-limited";
            return _retryAt;
        }
    }

    public TimeSpan Backoff(DateTimeOffset now)
    {
        lock (_calls)
        {
            return _retryAt - now;
        }
    }

    public void ReadLimits(string output, DateTimeOffset now)
    {
        List<RateLimit> limits = [];
        foreach (var line in output.Split('\n'))
        {
            var columns = line.Split((char[]?)null, 6, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (columns is not [var type, var action, var cap, var used, _, var remainingTime]
                || !int.TryParse(cap, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) || limit <= 0
                || !int.TryParse(used, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            {
                continue;
            }

            string? window = (type, action) switch
            {
                ("token", "read") => "Hourly reads",
                ("token", "write") => "Hourly writes",
                ("account", "read_write") => "Daily account requests",
                _ => null,
            };
            if (window is not null)
            {
                var reset = _Duration(ResetPattern().Match(remainingTime), roundUp: true);
                limits.Add(new RateLimit(window, count, limit, reset is { } delay ? now + delay : null));
            }
        }

        if (limits.Count == 0)
        {
            throw new OnePasswordException("unexpected rate limit response");
        }

        lock (_calls)
        {
            _limits = limits.ToArray();
            _checkedAt = now;
        }
    }

    public static TimeSpan? RetryAfter(string error) => _Duration(RetryPattern().Match(error), roundUp: false);

    private static TimeSpan? _Duration(Match match, bool roundUp)
    {
        if (!match.Success || !int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
        {
            return null;
        }

        var unit = char.ToLowerInvariant(match.Groups[2].ValueSpan[0]);
        double secondsPerUnit = unit switch { 'h' => 3600, 'm' => 60, 'd' => 86400, _ => 1 };
        // The CLI displays rounded relative reset times.
        return TimeSpan.FromSeconds(Math.Clamp((count + (roundUp ? 1d : 0d)) * secondsPerUnit, 1, 86400));
    }

    private void _Prune(DateTimeOffset now)
    {
        while (_calls.TryPeek(out var first) && first <= now.AddDays(-1))
        {
            _calls.Dequeue();
        }
    }

    [GeneratedRegex(@"^([0-9]+)\s+(seconds?|minutes?|hours?|days?)\s+from now$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ResetPattern();

    [GeneratedRegex(@"\b(?:try again|retry)\s+(?:in|after)\s+([0-9]+)\s*(seconds?|minutes?|hours?|days?|s|m|h|d)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RetryPattern();
}
