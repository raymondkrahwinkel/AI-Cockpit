using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Cockpit.Infrastructure.Hosting;

public sealed class StartupTimeline(ILogger logger)
{
    private readonly Lock _gate = new();
    private readonly long _startedAt = Stopwatch.GetTimestamp();
    private readonly List<(long StartedAt, string Timing)> _phases = [];
    private bool _completed;

    public IDisposable? Measure(string phase, bool summarize = true)
    {
        lock (_gate)
        {
            if (_completed)
            {
                return null;
            }

            var startedAt = Stopwatch.GetTimestamp();
            logger.LogInformation("startup {Phase} begin", phase);
            return new Phase(this, phase, startedAt, summarize);
        }
    }

    private void _Record(string phase, long startedAt, bool summarize)
    {
        var milliseconds = (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            if (summarize)
            {
                var offset = (long)Stopwatch.GetElapsedTime(_startedAt, startedAt).TotalMilliseconds;
                _phases.Add((startedAt, FormattableString.Invariant($"{phase}={milliseconds}ms@{offset}ms")));
            }

            logger.LogInformation("startup {Phase} end duration={ElapsedMs}ms", phase, milliseconds);
        }
    }

    public void Complete(string outcome)
    {
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            logger.LogInformation("startup timeline {Outcome} total={ElapsedMs}ms [{Phases}]",
                outcome, (long)Stopwatch.GetElapsedTime(_startedAt).TotalMilliseconds,
                string.Join(", ", _phases.OrderBy(phase => phase.StartedAt).Select(phase => phase.Timing)));
        }
    }

    private sealed class Phase(StartupTimeline timeline, string name, long startedAt, bool summarize) : IDisposable
    {
        public void Dispose() => timeline._Record(name, startedAt, summarize);
    }
}
