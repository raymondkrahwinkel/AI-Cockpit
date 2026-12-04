namespace Cockpit.Core.Diagnostics;

// Adds a process up with everything it spawned (#78). This is the whole reason the meter is worth having: a
// session *is* a `claude` process, but the CPU an operator wants to see is the build, the test run or
// the grep it started. Measuring the parent alone would read 0% at precisely the moment they look.
public static class ProcessTree
{
    public static ResourceSample Sum(IReadOnlyList<ProcessRow> rows, int rootProcessId) =>
        Snapshot(rows).Sum(rootProcessId);

    // The one snapshot a cached read already built, or a fresh one — so a second caller on the same tick pays for
    // indexing the table once rather than twice (AC-1233).
    public static ProcessTableSnapshot Snapshot(IReadOnlyList<ProcessRow> rows) =>
        rows is ProcessTableSnapshotRows snapshotRows
            ? snapshotRows.Snapshot
            : new ProcessTableSnapshot(rows);
}

public sealed class ProcessTableSnapshot
{
    private readonly Dictionary<int, List<int>> _children = [];
    private readonly Dictionary<int, ProcessRow> _byId = [];

    public ProcessTableSnapshot(IReadOnlyList<ProcessRow> rows)
    {
        foreach (var row in rows)
        {
            _byId[row.ProcessId] = row;
        }

        foreach (var row in rows)
        {
            // AC-2353: a parent that started after its child is a reused pid, not the real parent — following
            // that link pulls a stranger's whole subtree into whoever walks through it.
            if (_byId.TryGetValue(row.ParentProcessId, out var parent) && parent.StartedAt > row.StartedAt)
            {
                continue;
            }

            if (!_children.TryGetValue(row.ParentProcessId, out var list))
            {
                list = [];
                _children[row.ParentProcessId] = list;
            }

            list.Add(row.ProcessId);
        }
    }

    // AC-2353: whether `processId` now names a process that began after `moment` — a reused pid, so not whoever held
    // it when it was remembered. Unknown start times (readers that cannot say) never count as reused.
    public bool StartedAfter(int processId, DateTimeOffset moment) =>
        _byId.TryGetValue(processId, out var row) && row.StartedAt > moment;

    public ProcessRow? FindProcess(int processId) => _byId.GetValueOrDefault(processId);

    // An empty result is an exited session, not an error.
    public ResourceSample Sum(int rootProcessId) => SumOf(LiveReachableFrom([rootProcessId]));

    // AC-1096: every live process reachable from `seeds` by parent links, the seeds themselves included. Seeds
    // that are no longer in the table drop out, which is how a remembered membership shrinks as processes exit.
    public HashSet<int> LiveReachableFrom(IEnumerable<int> seeds)
    {
        var reached = new HashSet<int>();
        var pending = new Stack<int>(seeds);

        while (pending.Count > 0)
        {
            var current = pending.Pop();

            if (!_byId.ContainsKey(current) || !reached.Add(current))
            {
                continue;
            }

            if (_children.TryGetValue(current, out var kids))
            {
                foreach (var kid in kids)
                {
                    pending.Push(kid);
                }
            }
        }

        return reached;
    }

    // AC-1096: members whose parent is no longer one of them — on Windows a dead pid, on Linux the init process
    // that adopted them. These are exactly the ones a walk from `rootProcessId` can no longer reach.
    public int AbandonedCount(IReadOnlySet<int> members, int rootProcessId)
    {
        var abandoned = 0;

        foreach (var processId in members)
        {
            if (processId != rootProcessId
                && _byId.TryGetValue(processId, out var row)
                && !members.Contains(row.ParentProcessId))
            {
                abandoned++;
            }
        }

        return abandoned;
    }

    // AC-1331: live processes with a shell on the path from the root — work the session started and waits on. The
    // root is never counted and marks the path only for a terminal pane (`rootIsShell`), since on Windows the `.cmd`
    // shim makes `cmd.exe` every agent's root. A shell in `launcherShells` started an MCP server and is looked past.
    public int OutstandingCount(IReadOnlySet<int> members, IReadOnlySet<int> launcherShells, int rootProcessId, bool rootIsShell)
    {
        var budget = members.Count;
        return _OutstandingBelow(rootProcessId, rootIsShell, launcherShells, ref budget);
    }

    // AC-1331: every shell below the root, into `shells` — taken in a session's first samples to know its launchers.
    public void AddShellsBelow(IReadOnlySet<int> members, int rootProcessId, HashSet<int> shells)
    {
        var budget = members.Count;
        _AddShellsBelow(rootProcessId, shells, ref budget);
    }

    private void _AddShellsBelow(int processId, HashSet<int> shells, ref int budget)
    {
        if (!_children.TryGetValue(processId, out var kids))
        {
            return;
        }

        foreach (var kid in kids)
        {
            if (--budget < 0)
            {
                break;
            }

            if (_IsShell(_byId[kid].Name))
            {
                shells.Add(kid);
            }

            _AddShellsBelow(kid, shells, ref budget);
        }
    }

    // Recursive so a sample allocates nothing (AC-1233). `budget` bounds the walk: a table read while processes
    // come and go can contain a cycle, and a live tree never has more processes than the membership holds.
    private int _OutstandingBelow(int processId, bool underShell, IReadOnlySet<int> launcherShells, ref int budget)
    {
        if (!_children.TryGetValue(processId, out var kids))
        {
            return 0;
        }

        var outstanding = 0;
        foreach (var kid in kids)
        {
            if (--budget < 0)
            {
                break;
            }

            var shellOnPath = underShell || (!launcherShells.Contains(kid) && _IsShell(_byId[kid].Name));
            outstanding += (shellOnPath ? 1 : 0) + _OutstandingBelow(kid, shellOnPath, launcherShells, ref budget);
        }

        return outstanding;
    }

    // `ps` on macOS reports a login shell as `-zsh` and may carry the path; Windows reports `cmd.exe`. Matched as a
    // span so the trim does not allocate on every sample.
    private static bool _IsShell(string name) =>
        ShellNames.Contains(Path.GetFileName(name.AsSpan()).TrimStart('-'));

    private static readonly HashSet<string>.AlternateLookup<ReadOnlySpan<char>> ShellNames =
        new HashSet<string>(["sh", "bash", "zsh", "dash", "fish", "ksh", "cmd.exe", "powershell.exe", "pwsh.exe"], StringComparer.OrdinalIgnoreCase)
            .GetAlternateLookup<ReadOnlySpan<char>>();

    // AC-1096: weighs an explicit set rather than a tree, for a membership the parent chain can no longer describe.
    public ResourceSample SumOf(IReadOnlyCollection<int> processIds)
    {
        var cpu = TimeSpan.Zero;
        var memory = 0L;

        foreach (var processId in processIds)
        {
            if (_byId.TryGetValue(processId, out var row))
            {
                cpu += row.CpuTime;
                memory += row.WorkingSetBytes;
            }
        }

        return new ResourceSample(cpu, memory);
    }
}
