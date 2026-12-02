using Cockpit.Plugins.Abstractions.Mcp;
using Cockpit.Plugins.Abstractions.Sessions;
using Cockpit.Plugins.Abstractions.StatusBar;

namespace Cockpit.Plugin.Ssh;

internal sealed class SshConnectionRegistry : ISupervisedActivitySource, IDisposable
{
    private readonly ICockpitSessionObserver _sessions;
    private readonly Func<int> _idleMinutes;
    private readonly Func<string, ISshConnection> _connect;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Timer _idleTimer;
    private bool _disposed;

    public SshConnectionRegistry(ICockpitSessionObserver sessions, Func<int> idleMinutes, Func<string, ISshConnection> connect)
    {
        _sessions = sessions;
        _idleMinutes = idleMinutes;
        _connect = connect;
        _sessions.SessionClosed += _SessionClosed;
        _idleTimer = new Timer(_ => _ExpireIdle(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }

    public string Label => "SSH connections";
    public event Action? Changed;

    public async Task<SshConnectionInfo> OpenAsync(McpCaller? caller, string host, CancellationToken cancellationToken)
    {
        var paneId = _RequireLocalPane(caller);
        Entry entry;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            var session = _sessions.OpenSessions.FirstOrDefault(item => item.PaneId == paneId)
                ?? throw new UnauthorizedAccessException("The calling Cockpit session is no longer open.");
            entry = _entries.Values.FirstOrDefault(item =>
                item.PaneId == paneId && item.Info.Host == host && !item.Connection.Exited.IsCompleted)
                ?? _Add(session, host);
        }

        await entry.Connection.Ready.WaitAsync(cancellationToken).ConfigureAwait(false);
        _ = Get(caller, entry.Info.Id);
        return entry.Info;
    }

    public ISshConnection Get(McpCaller? caller, string id)
    {
        var paneId = _RequireLocalPane(caller);
        lock (_gate)
        {
            return _FindOwned(paneId, id).Connection;
        }
    }

    public void Close(McpCaller? caller, string id)
    {
        var paneId = _RequireLocalPane(caller);
        Entry entry;
        lock (_gate)
        {
            entry = _FindOwned(paneId, id);
            _entries.Remove(id);
        }

        entry.Connection.Dispose();
        Changed?.Invoke();
    }

    public IReadOnlyList<SshConnectionInfo> List(McpCaller? caller)
    {
        var paneId = _RequireLocalPane(caller);
        lock (_gate)
        {
            return [.. _entries.Values.Where(entry => entry.PaneId == paneId && entry.IsOpen).Select(entry => entry.Info)];
        }
    }

    public IReadOnlyList<SupervisedActivity> Snapshot()
    {
        lock (_gate)
        {
            return [.. _entries.Values.Where(entry => entry.IsOpen).Select(entry => new SupervisedActivity(
                entry.Info.Id, entry.Info.Host,
                [new ActivityDetail("Session", entry.SessionName), new ActivityDetail("Opened", entry.Info.OpenedAt.ToLocalTime().ToString("g"))],
                () => Task.Run(() => _Remove(entry))))];
        }
    }

    private Entry _Add(OpenCockpitSession session, string host)
    {
        var info = new SshConnectionInfo(Guid.NewGuid().ToString("N"), host, DateTimeOffset.UtcNow);
        var entry = new Entry(info, session.PaneId, session.Name, _connect(host));
        _entries.Add(info.Id, entry);
        _ = Task.Run(() => _WatchAsync(entry));
        return entry;
    }

    private async Task _WatchAsync(Entry entry)
    {
        try
        {
            await entry.Connection.Ready.ConfigureAwait(false);
        }
        catch (Exception)
        {
            _Remove(entry);
            return;
        }

        Changed?.Invoke();
        await entry.Connection.Exited.ConfigureAwait(false);
        _Remove(entry);
    }

    private Entry _FindOwned(string paneId, string id) =>
        _entries.TryGetValue(id, out var entry) && entry.PaneId == paneId && entry.IsOpen
            ? entry
            : throw new KeyNotFoundException("SSH connection not found. Open a connection first.");

    private static string _RequireLocalPane(McpCaller? caller) =>
        caller is { Kind: McpCallerKind.Session or McpCallerKind.Assistant } && !string.IsNullOrWhiteSpace(caller.PaneId)
            ? caller.PaneId
            : throw new UnauthorizedAccessException("SSH requires a local Cockpit session or the local assistant.");

    private void _Remove(Entry entry)
    {
        lock (_gate)
        {
            if (!_entries.Remove(entry.Info.Id))
            {
                return;
            }
        }

        entry.Connection.Dispose();
        Changed?.Invoke();
    }

    private void _SessionClosed(object? sender, string paneId)
    {
        Entry[] closed;
        lock (_gate)
        {
            closed = [.. _entries.Values.Where(entry => entry.PaneId == paneId)];
            foreach (var entry in closed)
            {
                _entries.Remove(entry.Info.Id);
            }
        }

        foreach (var entry in closed)
        {
            entry.Connection.Dispose();
        }

        if (closed.Length != 0)
        {
            Changed?.Invoke();
        }
    }

    private void _ExpireIdle()
    {
        var minutes = _idleMinutes();
        if (minutes <= 0)
        {
            return;
        }

        Entry[] entries;
        lock (_gate)
        {
            entries = [.. _entries.Values.Where(entry => entry.IsOpen)];
        }

        foreach (var entry in entries)
        {
            if (entry.Connection.TryExpire(TimeSpan.FromMinutes(minutes)))
            {
                _Remove(entry);
            }
        }
    }

    public void Dispose()
    {
        Entry[] entries;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            entries = [.. _entries.Values];
            _entries.Clear();
        }

        _sessions.SessionClosed -= _SessionClosed;
        _idleTimer.Dispose();
        foreach (var entry in entries)
        {
            entry.Connection.Dispose();
        }
    }

    private sealed record Entry(SshConnectionInfo Info, string PaneId, string SessionName, ISshConnection Connection)
    {
        public bool IsOpen => Connection.Ready.IsCompletedSuccessfully && !Connection.Exited.IsCompleted;
    }
}

internal sealed record SshConnectionInfo(string Id, string Host, DateTimeOffset OpenedAt);
