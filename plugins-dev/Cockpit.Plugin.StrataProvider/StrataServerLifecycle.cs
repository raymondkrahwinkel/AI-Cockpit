namespace Cockpit.Plugin.StrataProvider;

internal sealed record StrataServer(string Model, Func<Task>? Stop = null);

internal sealed class StrataServerLifecycle(Func<StrataConfig, Action?, CancellationToken, Task<StrataServer>> start)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<int, ServerUse> _active = [];
    private Func<Task>? _pendingMaintenance;

    internal async Task<Lease> AcquireAsync(StrataConfig config, Action? starting, CancellationToken cancellationToken)
    {
        ServerUse use;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_active.TryGetValue(config.Port, out var existing))
            {
                if (existing.Config.ExpectedModel != config.ExpectedModel)
                {
                    throw new InvalidOperationException($"Strata on port {config.Port} is in use with {existing.Config.ExpectedModel}.");
                }

                use = existing;
                if (!use.Start.IsCompleted)
                {
                    starting?.Invoke();
                }
            }
            else
            {
                use = new ServerUse(config);
                use.Start = start(config, starting, use.Cancellation.Token);
                _active.Add(config.Port, use);
            }

            use.Users++;
        }
        finally
        {
            _gate.Release();
        }

        try
        {
            var server = await use.Start.WaitAsync(cancellationToken);
            return new Lease(server.Model, () => ReleaseAsync(use));
        }
        catch
        {
            await ReleaseAsync(use);
            throw;
        }
    }

    private async Task ReleaseAsync(ServerUse use)
    {
        await _gate.WaitAsync();
        try
        {
            if (--use.Users != 0)
            {
                return;
            }

            await use.Cancellation.CancelAsync();
            try
            {
                StrataServer? server;
                try
                {
                    server = await use.Start;
                }
                catch when (use.Start.IsCanceled || use.Start.IsFaulted)
                {
                    server = null;
                }

                if (server?.Stop is { } stop)
                {
                    await stop();
                }
            }
            finally
            {
                _active.Remove(use.Config.Port);
                use.Cancellation.Dispose();
            }

            if (_active.Count == 0 && _pendingMaintenance is { } maintenance)
            {
                _pendingMaintenance = null;
                await maintenance();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async Task<bool> MaintainAsync(Func<Task> work, bool defer, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_active.Count != 0)
            {
                if (defer)
                {
                    _pendingMaintenance = work;
                }

                return false;
            }

            await work();
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed class ServerUse(StrataConfig config)
    {
        internal StrataConfig Config { get; } = config;
        internal CancellationTokenSource Cancellation { get; } = new();
        internal Task<StrataServer> Start { get; set; } = null!;
        internal int Users { get; set; }
    }

    internal sealed class Lease(string model, Func<Task> release) : IAsyncDisposable
    {
        private Func<Task>? _release = release;
        internal string Model { get; } = model;

        public ValueTask DisposeAsync() =>
            Interlocked.Exchange(ref _release, null) is { } dispose ? new ValueTask(dispose()) : ValueTask.CompletedTask;
    }
}
