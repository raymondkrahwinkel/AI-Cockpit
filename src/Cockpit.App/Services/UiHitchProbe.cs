using System.Diagnostics;
using Avalonia.Threading;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Voice;

namespace Cockpit.App.Services;

// AC-68 slice 3: measures desktop stutter as UI-thread scheduling jitter — a dispatcher timer that should tick every
// few ms, where lateness is how long the UI thread was busy or starved. A proxy, not a compositor frame-time
// (Avalonia exposes none), but it captures the main-thread contention that steers a GPU choice back to the CPU.
internal sealed class UiHitchProbe : IUiHitchProbe, ISingletonService
{
    private const double IntervalMs = 8;

    public IUiHitchSession Start() => new Session();

    internal sealed class LatenessSampler
    {
        private const int OverflowMs = 1000;
        private const int SlowMs = 33;
        private readonly int[] _buckets = new int[OverflowMs + 1];
        private DispatcherTimer? _timer;
        private long _lastTick;

        public void Start()
        {
            _lastTick = Stopwatch.GetTimestamp();
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(IntervalMs), DispatcherPriority.Background, _OnTick);
            _timer.Start();
        }

        public void Stop() => Dispatcher.UIThread.Post(() => _timer?.Stop());

        private void _OnTick(object? sender, EventArgs e)
        {
            var now = Stopwatch.GetTimestamp();
            var lateness = Stopwatch.GetElapsedTime(_lastTick, now).TotalMilliseconds - IntervalMs;
            _lastTick = now;
            Record(lateness);
        }

        internal void Record(double latenessMs)
        {
            var bucket = (int)Math.Clamp(Math.Ceiling(latenessMs), 0, OverflowMs);
            Interlocked.Increment(ref _buckets[bucket]);
        }

        public (int? P50, int? P95, int? P99, int Above33, int Samples) Drain()
        {
            Span<int> buckets = stackalloc int[OverflowMs + 1];
            var samples = 0;
            var above33 = 0;
            for (var ms = 0; ms < buckets.Length; ms++)
            {
                var count = Interlocked.Exchange(ref _buckets[ms], 0);
                buckets[ms] = count;
                samples += count;
                if (ms > SlowMs)
                {
                    above33 += count;
                }
            }

            return samples == 0 ? (null, null, null, 0, 0) : (
                _Percentile(buckets, samples, 50),
                _Percentile(buckets, samples, 95),
                _Percentile(buckets, samples, 99),
                above33, samples);
        }

        private static int _Percentile(ReadOnlySpan<int> buckets, int samples, int percentile)
        {
            var remaining = (samples * percentile + 99) / 100;
            for (var ms = 0; ms < buckets.Length - 1; ms++)
            {
                remaining -= buckets[ms];
                if (remaining <= 0)
                {
                    return ms;
                }
            }

            return OverflowMs;
        }
    }

    private sealed class Session : IUiHitchSession
    {
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly DispatcherTimer _timer;
        private double _lastMs;
        private double _maxHitchMs;

        public Session()
        {
            _lastMs = _stopwatch.Elapsed.TotalMilliseconds;
            _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(IntervalMs), DispatcherPriority.Background, _OnTick);
            // The timer must live on the UI thread; the calibrator that starts us runs on a background thread.
            Dispatcher.UIThread.Post(_timer.Start);
        }

        // Read from the calibrator's thread; a torn double read is harmless for a proxy metric.
        public double MaxHitchMs => Volatile.Read(ref _maxHitchMs);

        private void _OnTick(object? sender, EventArgs e)
        {
            var now = _stopwatch.Elapsed.TotalMilliseconds;
            var overshoot = now - _lastMs - IntervalMs;
            _lastMs = now;
            if (overshoot > _maxHitchMs)
            {
                Volatile.Write(ref _maxHitchMs, overshoot);
            }
        }

        public void Dispose() => Dispatcher.UIThread.Post(_timer.Stop);
    }
}
