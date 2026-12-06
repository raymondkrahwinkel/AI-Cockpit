using System.Text.Json;
using Cockpit.Plugins.Abstractions.StatusBar;

namespace Cockpit.Plugin.StrataProvider;

// The one place a Strata model download runs: a session start and the settings button join the same download,
// which outlives the settings window. It pauses itself only when the last session waiting for it closes;
// setup.py resumes where it stopped at the next start.
internal sealed class StrataModelDownloads
{
    internal const string PausedMessage = "Strata model download paused — it resumes the next time you start this profile";

    private readonly object _lock = new();
    private Running? _current;

    internal event Action<StrataDownloadState>? Changed;

    internal StrataDownloadState? Current
    {
        get
        {
            lock (_lock)
            {
                return _current?.State;
            }
        }
    }

    internal ISupervisedActivitySource Activity => new ActivitySource(this);

    // Starts the download of `modelId` or joins the one running; true once it is done. False: another model was downloading
    // or this one was just cancelled; that is cleaned up now, so the caller looks again.
    // run: receives every output line of setup.py and the download's own token. fromSession: a start waits for it, the button does not.
    internal async Task<bool> JoinAsync(string modelId, double totalGiB, Func<Action<string>, CancellationToken, Task> run, bool fromSession, CancellationToken wait)
    {
        Running running;
        Running? blocking = null;
        lock (_lock)
        {
            if (_current is { } existing)
            {
                if (existing.ModelId != modelId || existing.Cancellation.IsCancellationRequested)
                {
                    blocking = existing;
                }

                running = existing;
            }
            else
            {
                running = _current = new Running(modelId, fromSession);
                running.Task = ExecuteAsync(running, totalGiB, run);
            }

            if (fromSession && blocking is null)
            {
                running.Sessions++;
            }
        }

        if (blocking is not null)
        {
            try
            {
                await blocking.Task.WaitAsync(wait);
            }
            catch (Exception) when (!wait.IsCancellationRequested)
            {
                // How the other download ended is its own starter's business.
            }

            return false;
        }

        try
        {
            await running.Task.WaitAsync(wait);
            return true;
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested && fromSession)
        {
            lock (_lock)
            {
                if (--running.Sessions == 0 && running.FromSession && _current == running)
                {
                    running.Paused = true;
                    running.Cancellation.Cancel();
                }
            }

            throw;
        }
    }

    // The operator's Cancel.
    internal void Cancel()
    {
        lock (_lock)
        {
            _current?.Cancellation.Cancel();
        }
    }

    private async Task ExecuteAsync(Running running, double totalGiB, Func<Action<string>, CancellationToken, Task> run)
    {
        await Task.Yield();
        var progress = new StrataDownloadProgress(running.ModelId, (long)(totalGiB * 1e9));
        Publish(running, progress.State);
        try
        {
            await run(line => { if (progress.Feed(line) is { } state) Publish(running, state); }, running.Cancellation.Token);
            Publish(running, progress.End("done", "Model downloaded."));
        }
        catch (OperationCanceledException)
        {
            Publish(running, running.Paused ? progress.End("paused", PausedMessage) : progress.End("cancelled", "Download cancelled."));
            throw;
        }
        catch (Exception ex)
        {
            var reason = progress.Error ?? ex.Message;
            Publish(running, progress.End("failed", $"Downloading {running.ModelId} failed: {reason}"));
            throw new InvalidOperationException($"Downloading {running.ModelId} failed: {reason}", ex);
        }
        finally
        {
            lock (_lock)
            {
                _current = null;
                running.Cancellation.Dispose();
            }
        }
    }

    private void Publish(Running running, StrataDownloadState state)
    {
        lock (_lock)
        {
            running.State = state;
        }

        Changed?.Invoke(state);
    }

    private sealed class Running(string modelId, bool fromSession)
    {
        internal string ModelId { get; } = modelId;
        internal bool FromSession { get; } = fromSession;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal Task Task { get; set; } = null!;
        internal int Sessions { get; set; }
        internal bool Paused { get; set; }
        internal StrataDownloadState State { get; set; } = new(modelId, "downloading", 0, 0, 0);
    }

    private sealed class ActivitySource(StrataModelDownloads owner) : ISupervisedActivitySource
    {
        public string Label => "Strata downloads";

        public event Action? Changed
        {
            add => owner.Changed += _ => value?.Invoke();
            remove { }
        }

        public IReadOnlyList<SupervisedActivity> Snapshot() =>
            owner.Current is { IsTerminal: false } state
                ? [new SupervisedActivity(state.ModelId, $"{state.ModelId}: {state.Describe()}", [new ActivityDetail("Model", state.ModelId)], () => { owner.Cancel(); return Task.CompletedTask; })]
                : [];
    }
}

// Turns the `--output jsonl` events of setup.py into the operator-facing state of one download.
internal sealed class StrataDownloadProgress(string modelId, long expectedBytes)
{
    private readonly object _lock = new();
    private readonly Dictionary<string, (long Done, long Total)> _files = [];
    private long _lastTick = Environment.TickCount64;
    private long _lastDone;
    private double _speed;

    internal StrataDownloadState State { get; private set; } = new(modelId, "downloading", 0, expectedBytes, 0);
    internal string? Error { get; private set; }

    // The new state after one output line, or null when the line says nothing new (human text, unknown event).
    internal StrataDownloadState? Feed(string line)
    {
        if (!line.StartsWith('{'))
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            lock (_lock)
            {
                switch (root.GetProperty("event").GetString())
                {
                    case "progress":
                        return Progress(root.GetProperty("label").GetString() ?? "", root.GetProperty("done_bytes").GetInt64(), root.GetProperty("total_bytes").GetInt64());
                    case "step":
                        var title = root.GetProperty("title").GetString() ?? "";
                        return title.Contains("download", StringComparison.OrdinalIgnoreCase) ? null : State = State with { Phase = "preparing", Message = title };
                    case "error":
                        Error = root.GetProperty("message").GetString();
                        return null;
                    default:
                        return null;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    internal StrataDownloadState End(string phase, string message)
    {
        lock (_lock)
        {
            return State = State with { Phase = phase, Message = message, BytesPerSecond = 0 };
        }
    }

    private StrataDownloadState Progress(string label, long done, long total)
    {
        if (label.StartsWith("Verifying ", StringComparison.Ordinal))
        {
            return State = State with { Phase = "verifying", DoneBytes = done, TotalBytes = total, BytesPerSecond = 0, Message = null };
        }

        _files[label] = (done, total);
        var totalDone = _files.Values.Sum(file => file.Done);
        var now = Environment.TickCount64;
        if (now - _lastTick >= 1000)
        {
            var instant = (totalDone - _lastDone) * 1000.0 / (now - _lastTick);
            _speed = _speed == 0 ? instant : (_speed * 0.7) + (instant * 0.3);
            _lastTick = now;
            _lastDone = totalDone;
        }

        return State = new StrataDownloadState(modelId, "downloading", totalDone, Math.Max(expectedBytes, _files.Values.Sum(file => file.Total)), Math.Max(0, _speed));
    }
}
