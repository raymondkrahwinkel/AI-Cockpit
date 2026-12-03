using System.Collections.Concurrent;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Runtime.InteropServices;
using Cockpit.Core.Configuration;

namespace Cockpit.Core.Sessions;

public static class SessionScratch
{
    private static readonly ConcurrentDictionary<(string Basis, string PaneId), string> AlternatePaths = new();

    public const string BaseVariable = "COCKPIT_SCRATCH_ROOT";
    public static IReadOnlyList<string> EnvironmentKeys { get; } = ["COCKPIT_SCRATCH", "TEMP", "TMP", "TMPDIR"];
    public const string MarkerName = ".cockpit-owner";
    public static string BasePath => Path.GetFullPath(Environment.GetEnvironmentVariable(BaseVariable)
        ?? (OperatingSystem.IsWindows() ? @"C:\ck" : Path.Combine(Path.GetTempPath(), "ck")));
    public static string FallbackBase => Path.Combine(Path.GetTempPath(), "ck");
    public static string LegacyRoot => Path.Combine(Path.GetTempPath(), "cockpit", _Fingerprint());

    public static string PathFor(string paneId)
    {
        var basis = _ResolveBase(null);
        return AlternatePaths.GetValueOrDefault((basis, paneId)) ?? Path.Combine(basis, _Name(paneId));
    }

    // AC-2250: the session's Windows job is named at launch, so a guard can find it before the process exists.
    public static string JobNameOf(string scratchPath) => "cockpit-session-" + Path.GetFileName(Path.TrimEndingDirectorySeparator(scratchPath));

    public static string Create(string paneId, Action<string>? log = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(paneId);
        var basis = _ResolveBase(log);
        var key = (basis, paneId);
        var path = AlternatePaths.GetValueOrDefault(key) ?? Path.Combine(basis, _Name(paneId));
        var useAlternate = false;
        if (Directory.Exists(path))
        {
            if (OwnerOf(path) == paneId)
            {
                _ShareWithAgentGroup(path);
                return path;
            }
            if (!_HasNoValidMarker(path))
            {
                throw new IOException($"Scratch directory '{path}' is not owned by this session.");
            }

            // AC-1942: a directory nobody owns would block this pane id forever; set it aside, contents intact.
            var orphan = $"{path}-orphan-{DateTime.Now:yyyyMMddHHmmss}";
            try
            {
                Directory.Move(path, orphan);
            }
            catch (IOException exception)
            {
                var previous = path;
                path = Path.Combine(basis, Guid.NewGuid().ToString("N"));
                useAlternate = true;
                log?.Invoke($"Could not set aside scratch directory '{previous}'; using '{path}': {exception.Message}");
            }
            if (!useAlternate)
            {
                log?.Invoke($"Scratch directory '{path}' had no valid owner marker; moved to '{orphan}'.");
            }
        }

        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            var owner = identity.User ?? throw new IOException("No Windows owner identity.");
            var security = new DirectorySecurity();
            security.SetOwner(owner);
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(path).Create(security);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _ShareWithAgentGroup(path);
        }

        using (var stream = new FileStream(Path.Combine(path, MarkerName), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(_Fingerprint() + "\n" + paneId));
        }
        if (useAlternate)
        {
            AlternatePaths[key] = path;
        }
        return path;
    }

    private static string _ResolveBase(Action<string>? log)
    {
        var basis = BasePath;
        try
        {
            _Probe(basis);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            basis = FallbackBase;
            log?.Invoke($"Scratch base is not writable; using '{basis}': {exception.Message}");
            _Probe(basis);
        }

        _ShareWithAgentGroup(basis);
        return basis;
    }

    private static void _ShareWithAgentGroup(string path)
    {
        if (OperatingSystem.IsWindows()
            || !int.TryParse(Environment.GetEnvironmentVariable("COCKPIT_AGENT_GROUP"), out var gid) || gid < 0)
        {
            return;
        }
        if (chown(path, -1, gid) != 0)
        {
            throw new IOException($"Cannot share scratch directory '{path}' with agent group {gid} (errno {Marshal.GetLastPInvokeError()}).");
        }
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute);
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int chown([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int owner, int group);

    public static string Instruction(string path) =>
        $"Je tijdelijke map is $COCKPIT_SCRATCH ({path}). Zet tijdelijke bestanden, scripts, renders en clones alleen daar of in je worktree, nooit in de home-map of de root van een schijf. Cockpit ruimt die map op als je sessie sluit; wat bewaard moet blijven, hoort in de repo of in Depot. Start containers met `--label cockpit.pane=$COCKPIT_PANE_ID`, dan mag je ze zelf weer stoppen.";

    public static string? OwnerOf(string path)
    {
        if (!Directory.Exists(path) || _IsLink(path) || _IsLink(Path.GetDirectoryName(Path.GetFullPath(path)) ?? path))
        {
            return null;
        }
        var marker = Path.Combine(path, MarkerName);
        if (!File.Exists(marker) || (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0)
        {
            return null;
        }
        var parts = File.ReadAllText(marker).Split('\n');
        return parts.Length == 2 && parts[0] == _Fingerprint() && !string.IsNullOrWhiteSpace(parts[1])
            ? parts[1] : null;
    }

    // AC-1942: true only for "belongs to nobody"; a link, or another session's valid marker, is never orphaned.
    private static bool _HasNoValidMarker(string path)
    {
        if (_IsLink(path) || _IsLink(Path.GetDirectoryName(Path.GetFullPath(path)) ?? path))
        {
            return false;
        }
        var marker = Path.Combine(path, MarkerName);
        if (!File.Exists(marker) || (File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0)
        {
            return true;
        }
        try
        {
            var parts = File.ReadAllText(marker).Split('\n');
            return parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public static void Delete(string path, string paneId, IEnumerable<string> registeredWorktrees, Action<string>? log = null, bool isSharedTmp = false)
    {
        if (OwnerOf(path) != paneId || registeredWorktrees.Any(worktree => IsInside(worktree, path)))
        {
            return;
        }
        if (isSharedTmp)
        {
            // ponytail: stays until a later cleanup no longer sees it as Git Bash /tmp; no sweeper, so one leftover directory per case is the ceiling.
            log?.Invoke($"Keeping scratch directory '{path}' of pane '{paneId}': Git Bash uses it as /tmp for all sessions.");
            return;
        }
        log?.Invoke($"Removing scratch directory '{path}' of pane '{paneId}'.");
        _DeleteContents(path);
        File.Delete(Path.Combine(path, MarkerName));
        Directory.Delete(path);
        if (Path.GetDirectoryName(path) is { } basis)
        {
            AlternatePaths.TryRemove(KeyValuePair.Create((basis, paneId), path));
        }
    }

    public static bool IsInside(string path, string root) =>
        Path.GetFullPath(path).Equals(Path.GetFullPath(root), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
        || Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static void _DeleteContents(string path, bool isRoot = true)
    {
        if (_IsLink(path))
        {
            throw new IOException("Scratch directory was replaced by a symbolic link or junction.");
        }
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            if (isRoot && entry.Name == MarkerName)
            {
                continue;
            }
            if ((entry.Attributes & FileAttributes.Directory) != 0 && (entry.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                _DeleteContents(entry.FullName, isRoot: false);
            }
            if ((entry.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                entry.Attributes &= ~FileAttributes.ReadOnly;
            }
            entry.Delete();
        }
    }

    private static void _Probe(string basis)
    {
        Directory.CreateDirectory(basis);
        if (_IsLink(basis))
        {
            throw new IOException("Scratch base contains a symbolic link or junction.");
        }
        using var probe = new FileStream(Path.Combine(basis, Guid.NewGuid().ToString("N")),
            FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    private static bool _IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static string _Name(string paneId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(paneId);
        if (paneId.Contains('\n') || paneId.Contains('\r'))
        {
            throw new ArgumentException("A pane id must be a single line.", nameof(paneId));
        }
        return _Hash(_Fingerprint() + paneId)[..6];
    }

    private static string _Fingerprint()
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(CockpitBuild.StateRoot));
        return _Hash(OperatingSystem.IsWindows() ? normalized.ToLowerInvariant() : normalized)[..16];
    }

    private static string _Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
