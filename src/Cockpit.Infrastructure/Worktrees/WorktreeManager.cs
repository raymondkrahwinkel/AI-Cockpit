using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Worktrees;
using Cockpit.Core.Worktrees;
using Cockpit.Infrastructure.Clones;
using Cockpit.Infrastructure.Configuration;
using Cockpit.Core.Sessions;
using System.Text.Json;

namespace Cockpit.Infrastructure.Worktrees;

internal sealed class WorktreeManager : IWorktreeManager, ISingletonService, IDisposable
{
    // Cap on the readable branch fragment in a folder name, so a long branch cannot push a Windows worktree path past its limit.
    private const int SlugLength = 32;

    private static readonly StringComparison PathComparison = GitPaths.PlatformComparison;

    private readonly IWorktreeRegistry _registry;
    private readonly Func<CancellationToken, Task<string>> _resolveRoot;
    private readonly ILogger<WorktreeManager>? _logger;
    private readonly IDockerCli? _dockerCli;
    private readonly string _leaseRoot;
    private readonly string _sessionTempRoot;
    private readonly Dictionary<string, WorktreeLease> _leases = new(StringComparer.Ordinal);
    private readonly object _leaseGate = new();
    private int _dockerUnavailableLogged;

    public event Action<WorktreeSourceRefresh>? SourceRefreshed;
    public event Action? WorktreesChanged;

    public WorktreeManager(IWorktreeRegistry registry, IWorktreeSettingsStore settings, ILogger<WorktreeManager>? logger = null, IDockerCli? dockerCli = null)
    {
        _registry = registry;
        _logger = logger;
        _leaseRoot = Path.Combine(CockpitConfigPath.Root, "worktree-leases");
        _sessionTempRoot = SessionScratch.LegacyRoot;
        // Nullable like `_liveSessions`/`_consent` on WorktreeTools: production DI resolves the real IDockerCli
        // (Scrutor registers it unconditionally — docker plugin installed or not, see DockerCli's own comment),
        // tests construct this directly and simply omit it to skip the cleanup being exercised.
        _dockerCli = dockerCli;

        // Resolved per create, so an operator override in Options takes effect on the next worktree, not only on
        // restart. An unreadable config must never make creating a worktree fail, so a load failure falls back to
        // the default root rather than throwing on the create path.
        _resolveRoot = async cancellationToken =>
        {
            string? root;
            try
            {
                root = (await settings.LoadAsync(cancellationToken).ConfigureAwait(false)).Root;
            }
            catch (Exception)
            {
                return CockpitConfigPath.WorktreesRoot;
            }

            return string.IsNullOrWhiteSpace(root) ? CockpitConfigPath.WorktreesRoot : Path.GetFullPath(root);
        };
    }

    // Test seam: place the worktrees under an arbitrary fixed root instead of the app state directory.
    internal WorktreeManager(IWorktreeRegistry registry, string worktreesRoot, ILogger<WorktreeManager>? logger = null, IDockerCli? dockerCli = null, string? sessionTempRoot = null)
    {
        _registry = registry;
        _resolveRoot = _ => Task.FromResult(worktreesRoot);
        _logger = logger;
        _dockerCli = dockerCli;
        _leaseRoot = Path.Combine(worktreesRoot, ".leases");
        _sessionTempRoot = sessionTempRoot ?? Path.Combine(worktreesRoot, ".session-temp");
    }

    public async Task<GitRepositoryInfo?> DetectRepositoryAsync(string directory, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        var insideWorkTree = await GitCli.RunAsync(directory, ["rev-parse", "--is-inside-work-tree"], cancellationToken).ConfigureAwait(false);
        if (insideWorkTree.ExitCode != 0 || insideWorkTree.StandardOutput.Trim() != "true")
        {
            return null;
        }

        // A repository with no commit yet has no HEAD to branch from; that is "cannot isolate", the same answer the
        // dialog wants for a non-repository, so it collapses to null rather than throwing at spawn time.
        var head = await GitCli.RunAsync(directory, ["rev-parse", "HEAD"], cancellationToken).ConfigureAwait(false);
        if (head.ExitCode != 0)
        {
            return null;
        }

        var root = await GitCli.RunCheckedAsync(directory, ["rev-parse", "--show-toplevel"], cancellationToken).ConfigureAwait(false);
        var branch = await GitCli.RunCheckedAsync(directory, ["rev-parse", "--abbrev-ref", "HEAD"], cancellationToken).ConfigureAwait(false);

        return new GitRepositoryInfo(
            Path.GetFullPath(root),
            head.StandardOutput.Trim(),
            branch.Equals("HEAD", StringComparison.Ordinal) ? null : branch);
    }

    public async Task<string?> DetectRemoteUrlAsync(string directory, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        var remotes = await GitCli.RunAsync(directory, ["remote"], cancellationToken, timeout: TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        if (remotes.ExitCode != 0)
        {
            return null;
        }

        var names = remotes.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var remote = names.FirstOrDefault(name => string.Equals(name, "origin", StringComparison.Ordinal))
            ?? (names.Length == 1 ? names[0] : null);
        if (remote is null)
        {
            return null;
        }

        var url = await GitCli.RunAsync(directory, ["remote", "get-url", remote], cancellationToken, timeout: TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        return url.ExitCode == 0 && !string.IsNullOrWhiteSpace(url.StandardOutput) ? url.StandardOutput.Trim() : null;
    }

    public string? NormalizeGitUrl(string url)
    {
        if (GitCloneUrl.CarriesCredentials(url)) return null;
        try { return GitCloneUrl.Parse(url).RemoteUrl; }
        catch (FormatException) { return null; }
    }

    public async Task<WorktreeRecord> CreateAsync(
        string sessionId,
        string branch,
        string directory,
        WorktreeSourceHandling handling = WorktreeSourceHandling.BringUpToDate,
        bool isAgentCreated = false,
        string? baseRef = null,
        CancellationToken cancellationToken = default)
    {
        var repository = await DetectRepositoryAsync(directory, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException(
                $"'{directory}' is not inside a git repository with a commit, so it cannot be isolated in a worktree.");

        return await _CreateAsync(repository, sessionId, branch, handling, isAgentCreated, isRunWorktree: false, baseRef, cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorktreeRecord?> CreateForRunAsync(string directory, string? label, string? baseRef, CancellationToken cancellationToken = default)
    {
        if (await DetectRepositoryAsync(directory, cancellationToken).ConfigureAwait(false) is not { } repository)
        {
            return null;
        }

        var runId = Guid.NewGuid().ToString("N");
        return await _CreateAsync(repository, runId, _BuildBranchName(label, runId), WorktreeSourceHandling.BringUpToDate,
            isAgentCreated: false, isRunWorktree: true, baseRef, cancellationToken).ConfigureAwait(false);
    }

    private async Task<WorktreeRecord> _CreateAsync(
        GitRepositoryInfo repository, string worktreeId, string branch, WorktreeSourceHandling handling,
        bool isAgentCreated, bool isRunWorktree, string? baseRef, CancellationToken cancellationToken)
    {
        // AC-1337: an explicit base ref forks from that named branch's remote tip — a different question than
        // "is the checkout's own branch current" below, and answered without touching the checkout at all.
        var sourceRefresh = string.IsNullOrWhiteSpace(baseRef)
            ? await WorktreeSourceUpdater.BringUpToDateAsync(repository, handling, cancellationToken).ConfigureAwait(false)
            : await WorktreeSourceUpdater.ForkFromNamedBranchAsync(repository, baseRef, cancellationToken).ConfigureAwait(false);
        if (sourceRefresh.ForkCommit is { } forkAt)
        {
            repository = repository with { HeadCommit = forkAt };
        }

        // Announced here rather than through the returned record: from this line on the checkout may already have
        // moved and everything below can still fail (cancelled start, taken branch name, git error), and a record
        // nobody receives cannot tell anyone their branch moved. A listener that throws must not abort creation.
        try
        {
            SourceRefreshed?.Invoke(sourceRefresh);
        }
        catch (Exception)
        {
            // Telling someone is best-effort; making the worktree is not.
        }

        var worktreesRoot = await _resolveRoot(cancellationToken).ConfigureAwait(false);
        var worktreePath = _ResolveWorktreePath(worktreesRoot, repository.Root, worktreeId, branch);

        // The worktree must never live inside the repository it checks out — that pollutes the working tree it is
        // meant to keep clean and risks git tracking its own worktree. The state root is always elsewhere, so this
        // guards a test seam and a future caller more than the production path, but it fails closed either way.
        if (_IsInside(worktreePath, repository.Root))
        {
            throw new InvalidOperationException(
                $"Refusing to create a worktree at '{worktreePath}' — it is inside the repository at '{repository.Root}'.");
        }

        var leasePath = await _AcquireLeaseAsync(worktreePath, repository.Root, cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(worktreePath)!);

            // -b, never -B: an already-existing branch is a hard failure, not a silent reset of its history onto a new
            // base. --lock protects the worktree from Git pruning. Submodules are
            // not auto-populated: `git worktree add` has no --recurse-submodules option (verified against git 2.55).
            var lockReason = isRunWorktree ? $"cockpit run {worktreeId}" : $"cockpit session {worktreeId}";
            await GitCli.RunCheckedAsync(
                repository.Root,
                ["worktree", "add", "--lock", "--reason", lockReason, "-b", branch, worktreePath, repository.HeadCommit],
                cancellationToken).ConfigureAwait(false);

            var record = new WorktreeRecord(
                isRunWorktree ? string.Empty : worktreeId,
                repository.Root,
                Path.GetFullPath(worktreePath),
                branch,
                repository.HeadCommit,
                DateTimeOffset.UtcNow)
            {
                // The branch we forked from — measured against its moving tip later so a merged worktree reads clean.
                // Null when HEAD was detached at creation; the status check falls back to the repository's default branch.
                BaseBranch = repository.CurrentBranch,
                IsAgentCreated = isAgentCreated,
                IsRunWorktree = isRunWorktree,
            };
            await _registry.AddAsync(record, cancellationToken).ConfigureAwait(false);
            if (isRunWorktree)
            {
                _ReleaseLease(leasePath);
            }

            _RaiseWorktreesChanged();

            // Carried on the returned record, not persisted: the caller that started this session is the one that tells
            // the operator where it forked from, and after that the answer is history.
            return record with { SourceRefresh = sourceRefresh };
        }
        catch
        {
            _ReleaseLease(leasePath);
            throw;
        }
    }

    public Task<WorktreeRecord> CreateForSessionAsync(
        string sessionId,
        string? sessionLabel,
        string directory,
        WorktreeSourceHandling handling = WorktreeSourceHandling.BringUpToDate,
        bool isAgentCreated = false,
        string? baseRef = null,
        CancellationToken cancellationToken = default) =>
        CreateAsync(sessionId, _BuildBranchName(sessionLabel, sessionId), directory, handling, isAgentCreated, baseRef, cancellationToken);

    public Task<IReadOnlyList<WorktreeRecord>> ListAsync(CancellationToken cancellationToken = default) =>
        _registry.ListAsync(cancellationToken);

    public async Task HoldRunWorktreeAsync(string directory, string paneId, CancellationToken cancellationToken = default)
    {
        if (await WorktreeAdmission.MatchingAsync(this, directory, cancellationToken).ConfigureAwait(false) is not { IsRunWorktree: true } record)
        {
            return;
        }

        await _AcquireLeaseAsync(record.Path, record.Path, cancellationToken, embeddedPaneId: paneId).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(record.Path)
                || await WorktreeAdmission.MatchingAsync(this, record.Path, cancellationToken).ConfigureAwait(false) is not { IsRunWorktree: true })
            {
                throw new DirectoryNotFoundException($"The run worktree at '{record.Path}' is no longer available.");
            }
        }
        catch
        {
            _ReleaseEmbeddedRunHold(paneId);
            throw;
        }
    }

    public async Task<IReadOnlyList<WorktreeStatus>> GetStatusesAsync(CancellationToken cancellationToken = default)
    {
        // Each worktree's status is several independent git subprocesses (a porcelain status plus resolving its base
        // ref and counting unmerged commits); run them across worktrees at once so opening the panel costs the slowest
        // tree rather than the sum of all of them. Order is preserved (Task.WhenAll keeps it).
        var records = (await _registry.ListAsync(cancellationToken).ConfigureAwait(false)).ToList();
        foreach (var repository in records.Select(record => record.RepositoryRoot).Distinct(StringComparer.Ordinal).ToList())
        {
            foreach (var missing in await _MissingWorktreesAsync(repository, cancellationToken).ConfigureAwait(false))
            {
                if (records.Any(record => _SamePath(record.Path, missing.Record.Path)) == false)
                {
                    records.Add(missing.Record);
                }
            }
        }

        return await Task.WhenAll(records.Select(record => _StatusOfAsync(record, cancellationToken))).ConfigureAwait(false);
    }

    private static async Task<WorktreeStatus> _StatusOfAsync(WorktreeRecord record, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(record.Path))
        {
            return new WorktreeStatus(record, Exists: false, HasUncommittedChanges: false, StrandableCommits: 0);
        }

        try
        {
            var status = await GitCli.RunCheckedAsync(record.Path, ["status", "--porcelain"], cancellationToken).ConfigureAwait(false);
            var strandable = await _StrandableCommitCountAsync(record, cancellationToken).ConfigureAwait(false);

            return new WorktreeStatus(
                record,
                Exists: true,
                HasUncommittedChanges: status.Length > 0,
                StrandableCommits: strandable)
            {
                UncommittedFileCount = status.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length,
            };
        }
        catch (Exception)
        {
            // The folder is there but git could not answer from inside it. A folder that is no longer a working
            // tree at all holds no working copy to lose; reading it as "uncommitted changes" would make the row
            // unsweepable, the same unremovable-row state as AC-342.
            if (!await _HasWorkingCopyAsync(record.Path, cancellationToken).ConfigureAwait(false))
            {
                return new WorktreeStatus(record, Exists: true, HasUncommittedChanges: false, StrandableCommits: 0)
                {
                    WorkingCopyMissing = true,
                };
            }

            // A working copy git cannot read (corrupt, mid-delete). Report it as holding changes: a status we cannot
            // confirm is treated as not-clean, so the panel never invites a remove that might lose work it could not
            // see.
            return new WorktreeStatus(record, Exists: true, HasUncommittedChanges: true, StrandableCommits: 0);
        }
    }

    // Whether a git working copy is still at <paramref name="path"/> — git's own answer, not an inference from the
    // folder. A git that cannot be run at all counts as "there is one": an answer we could not get is not evidence
    // the checkout is gone, and every caller is safer keeping a worktree than forgetting one.
    private static async Task<bool> _HasWorkingCopyAsync(string path, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path))
        {
            return false;
        }

        try
        {
            var inside = await GitCli.RunAsync(path, ["rev-parse", "--is-inside-work-tree"], cancellationToken).ConfigureAwait(false);
            return inside.ExitCode == 0 && inside.StandardOutput.Trim().Equals("true", StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return true;
        }
    }

    public async Task<bool> IsCleanAsync(WorktreeRecord record, CancellationToken cancellationToken = default)
    {
        if (await _PorcelainDirtyAsync(record.Path, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        return await _StrandableCommitCountAsync(record, cancellationToken).ConfigureAwait(false) == 0;
    }

    // The work a removal would strand: commits that exist nowhere but in this worktree's branch (AC-266). Asks
    // three cheap questions and stops at the first "safe": reachable from base/remote, present by content via
    // `git cherry` (squash/rebase rewrites SHAs), or same file content as base. Errs towards "still holds work".
    private static Task<int> _StrandableCommitCountAsync(WorktreeRecord record, CancellationToken cancellationToken) =>
        _CommitsOutsideBaseAsync(record, treatPushedAsSafe: true, cancellationToken);

    // Whether every commit on this branch is in the base branch itself — a push to a remote does NOT count.
    // Deleting the local branch is gated on this rather than on IsCleanAsync: a remote-tracking ref may be stale
    // (force-push, deleted remote branch). Keeping the branch costs a dead ref; getting it wrong costs the commits.
    private static async Task<bool> _IsFullyInBaseAsync(WorktreeRecord record, CancellationToken cancellationToken) =>
        await _CommitsOutsideBaseAsync(record, treatPushedAsSafe: false, cancellationToken).ConfigureAwait(false) == 0;

    // Both existing callers measure the worktree's own HEAD from inside it; the leftover-folder safety check below
    // (RemoveAsync) cannot do that — the folder is precisely the one git no longer recognises as a working tree —
    // so it measures the branch by name from the repository root instead. Same question, two vantage points.
    private static Task<int> _CommitsOutsideBaseAsync(WorktreeRecord record, bool treatPushedAsSafe, CancellationToken cancellationToken) =>
        _CommitsOutsideBaseAsync(record, record.Path, "HEAD", treatPushedAsSafe, cancellationToken);

    private static async Task<int> _CommitsOutsideBaseAsync(WorktreeRecord record, string gitContextPath, string tip, bool treatPushedAsSafe, CancellationToken cancellationToken)
    {
        var baseRef = await _ResolveBaseRefAsync(record with { Path = gitContextPath }, cancellationToken).ConfigureAwait(false);
        List<string> arguments = ["rev-list", "--count", tip, "--not", baseRef];
        if (treatPushedAsSafe)
        {
            arguments.Add("--remotes");
        }

        var raw = await GitCli.RunCheckedAsync(gitContextPath, arguments, cancellationToken).ConfigureAwait(false);
        if (!int.TryParse(raw, out var count) || count == 0)
        {
            return 0;
        }

        return await _IsInBaseByContentAsync(gitContextPath, tip, baseRef, cancellationToken).ConfigureAwait(false) ? 0 : count;
    }

    // Whether the base already holds this branch's work under different commits — the squash/rebase/cherry-pick case,
    // where comparing history by identity says "unmerged" about work that is demonstrably in the base.
    private static async Task<bool> _IsInBaseByContentAsync(string path, string tip, string baseRef, CancellationToken cancellationToken)
    {
        // '+' marks a commit whose patch the base does not have; none of them means every commit arrived. Skipped
        // when a merge commit is among them: git cherry emits no line for a merge, so a branch whose only unmerged
        // commit IS a merge would falsely read as "all present" on an empty answer.
        var merges = await GitCli.RunAsync(path, ["rev-list", "--count", "--merges", tip, "--not", baseRef], cancellationToken).ConfigureAwait(false);
        var hasNoMergeCommit = merges.ExitCode == 0 && merges.StandardOutput.Trim() == "0";

        var cherry = await GitCli.RunAsync(path, ["cherry", baseRef, tip], cancellationToken).ConfigureAwait(false);
        if (hasNoMergeCommit
            && cherry.ExitCode == 0
            && !cherry.StandardOutput.Split('\n').Any(line => line.StartsWith('+')))
        {
            return true;
        }

        // Several commits squashed into one: no per-commit patch matches, so ask instead whether the files this
        // branch touched look exactly the same in the base. Paths come from the fork point (three-dot); -z avoids
        // git's default quoting/octal-escaping of non-ASCII paths, which would make a pathspec match nothing.
        var touched = await GitCli.RunAsync(path, ["diff", "--name-only", "-z", $"{baseRef}...{tip}"], cancellationToken).ConfigureAwait(false);
        var paths = touched.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (touched.ExitCode != 0 || paths.Length == 0)
        {
            return false;
        }

        var difference = await GitCli.RunAsync(
            path,
            ["diff", "--quiet", baseRef, tip, "--", .. paths],
            cancellationToken).ConfigureAwait(false);

        return difference.ExitCode == 0;
    }

    // The ref to measure "unmerged" against: the base branch's current tip, so a merged worktree reads as clean. The
    // first candidate git can resolve to a commit wins (a recorded base branch since deleted is skipped), and the
    // frozen fork commit is the last resort so this never throws — it just falls back to the old ahead-of-fork count.
    private static async Task<string> _ResolveBaseRefAsync(WorktreeRecord record, CancellationToken cancellationToken)
    {
        // The common, current-format case: the branch we forked from is recorded. Resolve it and stop, so the panel's
        // per-worktree fan-out never spends the default-branch discovery below on every tree it already knows the
        // base of.
        var recordedBase = record.BaseBranch;
        if (!string.IsNullOrWhiteSpace(recordedBase)
            && await _ResolvesToCommitAsync(record.Path, recordedBase, cancellationToken).ConfigureAwait(false))
        {
            return await _FurthestKnownTipAsync(record.Path, recordedBase, cancellationToken).ConfigureAwait(false);
        }

        // Legacy records and detached-HEAD creations have no recorded branch: fall back to the repository's default
        // branch, preferring the LOCAL ref (from origin/HEAD's name) so a merged-but-not-pushed local main still
        // reads as merged. Only falls to the remote-tracking ref, then the frozen fork commit, if that fails.
        var originHead = await GitCli.RunAsync(
            record.Path,
            ["symbolic-ref", "--short", "refs/remotes/origin/HEAD"],
            cancellationToken).ConfigureAwait(false);
        var remoteDefault = originHead.ExitCode == 0 ? originHead.StandardOutput.Trim() : string.Empty;

        var candidates = new List<string>();
        if (remoteDefault.StartsWith("origin/", StringComparison.Ordinal))
        {
            candidates.Add(remoteDefault["origin/".Length..]);
        }

        candidates.Add("main");
        candidates.Add("master");

        if (remoteDefault.Length > 0)
        {
            candidates.Add(remoteDefault);
        }

        foreach (var candidate in candidates.Distinct(StringComparer.Ordinal))
        {
            if (await _ResolvesToCommitAsync(record.Path, candidate, cancellationToken).ConfigureAwait(false))
            {
                return await _FurthestKnownTipAsync(record.Path, candidate, cancellationToken).ConfigureAwait(false);
            }
        }

        return record.BaseCommit;
    }

    // The base branch as far along as this repository knows it: its local tip, or its remote-tracking tip when the
    // local one has not caught up. A local branch lagging behind the remote would report work as unmerged that the
    // remote already absorbed. Only ever moves FORWARD — a local branch ahead (merged, not yet pushed) wins.
    private static async Task<string> _FurthestKnownTipAsync(string path, string branch, CancellationToken cancellationToken)
    {
        // git's own answer to "where does this branch push to", rather than guessing at origin/<branch>: it honours a
        // second remote, a differently-named upstream, and a branch whose name has slashes of its own.
        var upstream = await GitCli.RunAsync(
            path,
            ["rev-parse", "--abbrev-ref", $"{branch}@{{upstream}}"],
            cancellationToken).ConfigureAwait(false);

        var tracking = upstream.StandardOutput.Trim();
        if (upstream.ExitCode != 0 || tracking.Length == 0)
        {
            return branch;
        }

        var ancestorCheck = await GitCli.RunAsync(
            path,
            ["merge-base", "--is-ancestor", branch, tracking],
            cancellationToken).ConfigureAwait(false);

        return ancestorCheck.ExitCode == 0 ? tracking : branch;
    }

    // Whether git can peel <paramref name="reference"/> to a commit from within the worktree — the gate that keeps a
    // candidate that no longer exists (a deleted base branch) or is not a commit out of the count measurement.
    private static async Task<bool> _ResolvesToCommitAsync(string path, string reference, CancellationToken cancellationToken)
    {
        var verify = await GitCli.RunAsync(
            path,
            ["rev-parse", "--verify", "--quiet", $"{reference}^{{commit}}"],
            cancellationToken).ConfigureAwait(false);

        return verify.ExitCode == 0;
    }

    public Task<bool> HasUncommittedChangesAsync(WorktreeRecord record, CancellationToken cancellationToken = default) =>
        _PorcelainDirtyAsync(record.Path, cancellationToken);

    // The porcelain "uncommitted changes or untracked files" check, shared by the teardown clean-gate and the
    // agent-facing dirty-removal consent gate so the rule lives in one place. A folder git cannot read (corrupt,
    // mid-delete) is treated as holding changes — a state we cannot prove clean is never silently discarded.
    private static async Task<bool> _PorcelainDirtyAsync(string path, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path))
        {
            return false;
        }

        try
        {
            var status = await GitCli.RunCheckedAsync(path, ["status", "--porcelain"], cancellationToken).ConfigureAwait(false);
            return status.Length > 0;
        }
        catch (Exception)
        {
            // Unreadable because there is no working copy left in the folder — nothing to discard, so nothing dirty.
            // Unreadable for any other reason is the corrupt/mid-delete case above: treated as holding changes.
            return await _HasWorkingCopyAsync(path, cancellationToken).ConfigureAwait(false);
        }
    }

    // Returns a notice for the caller to surface when the removal succeeded but left something on disk the operator
    // should know about — null on a plain removal, with nothing left behind to mention.
    public async Task<string?> RemoveAsync(WorktreeRecord record, bool force = false, CancellationToken cancellationToken = default)
    {
        var runLease = record.IsRunWorktree
            ? await _AcquireLeaseAsync(record.Path, record.Path, cancellationToken).ConfigureAwait(false)
            : null;
        try
        {
            var records = await _registry.ListAsync(cancellationToken).ConfigureAwait(false);
            var otherOwners = records.Where(other => other.SessionId != record.SessionId).Select(other => other.SessionId).ToArray();
            return await _RemoveAsync(record, force, cancellationToken, otherOwners).ConfigureAwait(false);
        }
        finally
        {
            if (runLease is not null)
            {
                _ReleaseLease(runLease);
            }
        }
    }

    private async Task<string?> _RemoveAsync(WorktreeRecord record, bool force, CancellationToken cancellationToken, IReadOnlyCollection<string>? liveSessionIds)
    {
        if (Directory.Exists(record.Path) == false)
        {
            await _PruneMissingAsync(record.RepositoryRoot, cancellationToken).ConfigureAwait(false);
            await _registry.RemoveAsync(record.Path, cancellationToken).ConfigureAwait(false);
            if (!record.IsRunWorktree)
            {
                _ReleaseLeaseForPath(record.Path);
            }
            _RaiseWorktreesChanged();
            return null;
        }

        // AC-1010: every removal path converges here, so the worktree's dev stack is torn down with it.
        // Best-effort and reported, never fatal — see _CleanupContainersAsync.
        var dockerNotice = await _CleanupContainersAsync(record, cancellationToken, liveSessionIds).ConfigureAwait(false);

        if (Directory.Exists(record.RepositoryRoot))
        {
            var refusal = await _AskGitToRemoveAsync(record, force, cancellationToken).ConfigureAwait(false);
            if (refusal is not null)
            {
                _logger?.LogInformation(
                    "git refused to remove worktree '{Branch}' at '{Path}': {Refusal}", record.Branch, record.Path, refusal);
            }

            // A refusal about a folder that still holds a working copy stands. With no working copy left, only the
            // registry entry outlived the worktree, so dropping it IS the removal; failing instead would leave a
            // Remove button that can never succeed (AC-342). Git's own admin entry is the reconcile sweep's job.
            if (refusal is not null && await _HasWorkingCopyAsync(record.Path, cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException(refusal);
            }
        }
        // Else (AC-507): the repository is gone, so `git worktree remove` can't run — drop the registry entry
        // unconditionally, leaving the folder as-is (Route A, Raymond, 2026-07-30); refusing instead reproduces
        // AC-342.

        // "Removed from the cockpit" must still mean "gone from disk" whenever provable, so a folder that still
        // holds content is only ever left in place when deleting it cannot be shown safe (cleanup-policy A).
        string? notice = null;
        try
        {
            if (Directory.Exists(record.Path) && Directory.EnumerateFileSystemEntries(record.Path).Any())
            {
                if (await _CanDeleteLeftoverFolderAsync(record, cancellationToken).ConfigureAwait(false))
                {
                    try
                    {
                        Directory.Delete(record.Path, recursive: true);
                        notice =
                            $"'{record.Branch}' could not be handed back to git, so its worktree folder at '{record.Path}' was " +
                            "checked by hand: everything left in it was already safely committed on the branch, so the folder " +
                            "itself was deleted.";
                        _logger?.LogInformation(
                            "Deleted leftover worktree folder '{Path}' for branch '{Branch}': its content matched what the branch already has committed.",
                            record.Path, record.Branch);
                    }
                    catch (Exception)
                    {
                        notice = _LeftOnDiskNotice(record);
                        _logger?.LogWarning(
                            "Leftover worktree folder '{Path}' for branch '{Branch}' was provably safe to delete but the delete itself failed; left on disk.",
                            record.Path, record.Branch);
                    }
                }
                else
                {
                    notice = _LeftOnDiskNotice(record);
                    _logger?.LogInformation(
                        "Leftover worktree folder '{Path}' for branch '{Branch}' could not be proven safe to delete; left on disk.",
                        record.Path, record.Branch);
                }
            }
        }
        catch (Exception)
        {
            // An unreadable folder (permissions, a dying mount) is still a folder that might hold something, the
            // same safe direction as _PorcelainDirtyAsync/_HasWorkingCopyAsync. Dropping the entry must never
            // depend on enumerating what is left behind — that would reintroduce the undeletable row this fixes.
            notice = $"'{record.Branch}''s worktree folder at '{record.Path}' could not be checked and was left on disk, untouched.";
            _logger?.LogWarning(
                "Could not even check what is left in '{Path}' for branch '{Branch}'; left on disk, untouched.", record.Path, record.Branch);
        }

        await _registry.RemoveAsync(record.Path, cancellationToken).ConfigureAwait(false);
        _TryRemoveIfEmpty(record.Path);
        _TryRemoveIfEmpty(Path.GetDirectoryName(record.Path));
        _RaiseWorktreesChanged();

        return dockerNotice is null
            ? notice
            : notice is null ? dockerNotice : $"{notice}{Environment.NewLine}{dockerNotice}";
    }

    // AC-1010: tears down the docker-compose stack this worktree started, keyed on docker's own exact-path label
    // (never a name guess) so a live worktree's stack is never a candidate. Volumes go too — see PR description
    // for the full rationale.
    private async Task<string?> _CleanupContainersAsync(WorktreeRecord record, CancellationToken cancellationToken, IReadOnlyCollection<string>? liveSessionIds = null)
    {
        if (_dockerCli is null)
        {
            return null;
        }

        try
        {
            var listing = await _dockerCli.RunAsync(
                ["ps", "-a", "--filter", $"label=com.docker.compose.project.working_dir={record.Path}",
                    "--format", "{{.ID}}\t{{.Label \"com.docker.compose.project\"}}"],
                cancellationToken).ConfigureAwait(false);

            if (listing.ExitCode != 0)
            {
                return $"Could not check for docker containers left by this worktree ('{listing.StandardError.Trim()}'); none were touched.";
            }

            var rows = listing.StandardOutput
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split('\t'))
                .ToList();
            if (liveSessionIds is { Count: > 0 })
            {
                var records = await _registry.ListAsync(cancellationToken).ConfigureAwait(false);
                var protectedProjects = _LiveProjects(await _ContainersAsync(cancellationToken).ConfigureAwait(false), records, liveSessionIds);
                rows = rows.Where(row => row.Length < 2 || protectedProjects.Contains(row[1].Trim()) == false).ToList();
            }

            var containerIds = rows.Select(row => row[0].Trim()).Where(id => id.Length > 0).ToList();
            if (containerIds.Count == 0)
            {
                return null;
            }

            await _dockerCli.RunAsync(["rm", "-f", .. containerIds], cancellationToken).ConfigureAwait(false);

            var projects = rows
                .Where(row => row.Length > 1 && row[1].Trim().Length > 0)
                .Select(row => row[1].Trim())
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var removedVolumes = 0;
            foreach (var project in projects)
            {
                var volumeListing = await _dockerCli.RunAsync(
                    ["volume", "ls", "-q", "--filter", $"label=com.docker.compose.project={project}"],
                    cancellationToken).ConfigureAwait(false);
                var volumeIds = volumeListing.ExitCode == 0
                    ? volumeListing.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(id => id.Trim()).Where(id => id.Length > 0).ToList()
                    : [];
                if (volumeIds.Count > 0)
                {
                    await _dockerCli.RunAsync(["volume", "rm", .. volumeIds], cancellationToken).ConfigureAwait(false);
                    removedVolumes += volumeIds.Count;
                }
            }

            _logger?.LogInformation(
                "Removed {ContainerCount} docker container(s) and {VolumeCount} volume(s) left running by worktree '{Path}'.",
                containerIds.Count, removedVolumes, record.Path);

            return $"Stopped and removed {containerIds.Count} docker container(s) (and {removedVolumes} volume(s)) this worktree's dev stack left running.";
        }
        catch (DockerUnavailableException)
        {
            _LogDockerUnavailable();
            return "Docker is not available on this host; container cleanup skipped.";
        }
        catch (Exception exception)
        {
            // docker not installed, not on PATH, unreachable (no daemon), or no permission — never lets a worktree
            // fail to go away because its dev stack could not be checked (AC criterion 4), only says so.
            _logger?.LogWarning(exception, "Could not clean up docker containers for worktree '{Path}'.", record.Path);
            return $"Could not clean up docker containers left by this worktree ({exception.Message}); none were touched.";
        }
    }

    private static string _LeftOnDiskNotice(WorktreeRecord record) =>
        $"'{record.Branch}' could not be handed back to git and was only dropped from the list. " +
        $"Its worktree folder was left on disk at '{record.Path}' and is no longer managed by the cockpit. " +
        "If its repository only became unavailable temporarily (an unmounted drive, for example), this " +
        "worktree was created locked, so it will not be reclaimed automatically once the repository " +
        "comes back — run 'git worktree unlock' and 'git worktree prune' there by hand.";

    // Whether a leftover worktree folder holds nothing beyond what a commit already safely preserves elsewhere, so
    // deleting it destroys no work (physical deletion only ever follows proof, cleanup-policy A). Checks commit
    // reachability from base/remote and byte-for-byte file match against the branch tip; "cannot tell" answers false.
    private static async Task<bool> _CanDeleteLeftoverFolderAsync(WorktreeRecord record, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(record.RepositoryRoot))
        {
            // Nowhere to ask anything — the repository itself is what is gone (AC-507's own case), which must never
            // be treated as "provably safe" by default.
            return false;
        }

        try
        {
            var strandedElsewhere = await _CommitsOutsideBaseAsync(
                record, record.RepositoryRoot, record.Branch, treatPushedAsSafe: true, cancellationToken).ConfigureAwait(false);
            if (strandedElsewhere != 0)
            {
                return false;
            }

            return await _MatchesTrackedContentAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // git could not answer one of the two questions above (the branch no longer resolves, a rev-list
            // failed) — the same "cannot prove, so do not touch it" fallback every other cleanup-policy-A check in
            // this file takes.
            return false;
        }
    }

    // Whether every real file under the folder is exactly what the branch's own tip already committed — compares
    // git's tree listing to disk, since the folder's local git recognition is gone. Any extra file, mismatch, or
    // unwalkable folder reads as "not provably safe": a false "safe" loses work, a false "not sure" only strands a folder.
    private static async Task<bool> _MatchesTrackedContentAsync(WorktreeRecord record, CancellationToken cancellationToken)
    {
        var tracked = await _TrackedBlobsAsync(record.RepositoryRoot, record.Branch, cancellationToken).ConfigureAwait(false);
        if (tracked is null)
        {
            return false;
        }

        List<string> onDisk;
        try
        {
            onDisk = Directory.EnumerateFiles(record.Path, "*", SearchOption.AllDirectories)
                .Where(file => !_IsGitLinkArtifact(record.Path, file))
                .ToList();
        }
        catch (Exception)
        {
            return false;
        }

        foreach (var file in onDisk)
        {
            var relative = Path.GetRelativePath(record.Path, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!tracked.TryGetValue(relative, out var blobSha))
            {
                return false;
            }

            var hash = await GitCli.RunAsync(record.RepositoryRoot, ["hash-object", file], cancellationToken).ConfigureAwait(false);
            if (hash.ExitCode != 0 || !string.Equals(hash.StandardOutput.Trim(), blobSha, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    // The branch's own tracked files, by path, at its current tip — null when the branch itself no longer resolves
    // to a commit (deleted, or never existed), which leaves nothing to compare the folder's content against.
    private static async Task<Dictionary<string, string>?> _TrackedBlobsAsync(string repositoryRoot, string branch, CancellationToken cancellationToken)
    {
        if (!await _ResolvesToCommitAsync(repositoryRoot, branch, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var listing = await GitCli.RunAsync(repositoryRoot, ["ls-tree", "-r", "-z", branch], cancellationToken).ConfigureAwait(false);
        if (listing.ExitCode != 0)
        {
            return null;
        }

        var blobs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in listing.StandardOutput.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = entry.IndexOf('\t');
            if (tab < 0)
            {
                continue;
            }

            // "<mode> <type> <sha>" before the tab; only a blob (a file) is a candidate here — a submodule's
            // "commit" entry has nothing on disk in this folder that hash-object could ever match.
            var metadata = entry[..tab].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (metadata.Length == 3 && metadata[1] == "blob")
            {
                blobs[entry[(tab + 1)..]] = metadata[2];
            }
        }

        return blobs;
    }

    // The worktree's own dangling git-link file — the very thing broken here, which is why the folder needed asking
    // about at all — is not "work" and is excluded from the comparison above rather than counted as an untracked
    // file that blocks the delete.
    private static bool _IsGitLinkArtifact(string worktreePath, string filePath) =>
        Path.GetRelativePath(worktreePath, filePath).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0]
            .Equals(".git", StringComparison.Ordinal);

    // Asks git to remove the worktree and reports what it refused with, or null when it went through. Unlocked
    // first because git declines a locked worktree without a second --force; that unlock may itself fail and is
    // deliberately ignored — the removal is the step that has to land. Git being unrunnable is a refusal like any other.
    private static async Task<string?> _AskGitToRemoveAsync(WorktreeRecord record, bool force, CancellationToken cancellationToken)
    {
        string[] arguments = force
            ? ["worktree", "remove", "--force", record.Path]
            : ["worktree", "remove", record.Path];

        try
        {
            await GitCli.RunAsync(record.RepositoryRoot, ["worktree", "unlock", record.Path], cancellationToken).ConfigureAwait(false);
            var removal = await GitCli.RunAsync(record.RepositoryRoot, arguments, cancellationToken).ConfigureAwait(false);

            return removal.ExitCode == 0 ? null : GitCli.DescribeFailure(removal);
        }
        catch (InvalidOperationException exception)
        {
            return exception.Message;
        }
    }

    // The empty folders a removal leaves behind: the worktree's own (git may not delete it, e.g. a lingering
    // Windows handle) and the per-repository grouping folder above it, which git never touches. Sweep both so
    // finished repositories do not accumulate empty directories. Best-effort and only when empty.
    private static void _TryRemoveIfEmpty(string? directory)
    {
        try
        {
            if (directory is not null && Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
        catch (Exception)
        {
            // An empty folder we could not remove is untidy, not dangerous.
        }
    }

    public async Task<WorktreeRecord?> ReattachAsync(string worktreePath, string newSessionId, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(worktreePath);
        var leasePath = await _AcquireLeaseAsync(fullPath, fullPath, cancellationToken).ConfigureAwait(false);
        try
        {
            var records = await _registry.ListAsync(cancellationToken).ConfigureAwait(false);
            var existing = records.FirstOrDefault(record => string.Equals(Path.GetFullPath(record.Path), fullPath, PathComparison));
            if (existing is null)
            {
                _ReleaseLease(leasePath);
                return null;
            }

            // Re-lock so a reconcile sweep leaves the reattached worktree alone, and re-own it so liveness and teardown
            // follow the new session. Locking is best-effort (may already be locked, or the repository gone — AC-507):
            // an unhandled failure here previously took the whole reattach down before the re-own below ever ran.
            var locked = true;
            try
            {
                await GitCli.RunAsync(
                    existing.RepositoryRoot,
                    ["worktree", "lock", "--reason", $"cockpit session {newSessionId}", existing.Path],
                    cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                // git could not even start against this repository root — nothing to lock, so nothing to re-own is
                // blocked by it. The record says so honestly (IsLocked = false) rather than claiming a lock that never
                // landed; a later reconcile sweep may prune it, which is no worse than today.
                locked = false;
            }

            var reattached = await _registry.TransferAsync(existing.Path, existing.SessionId, newSessionId, cancellationToken).ConfigureAwait(false);
            if (reattached is null)
            {
                _ReleaseLease(leasePath);
                throw new WorktreeAdmissionException(existing.Path, existing.SessionId);
            }

            var result = reattached with { IsLocked = locked };
            if (result.IsLocked != reattached.IsLocked)
            {
                await _registry.AddAsync(result, cancellationToken).ConfigureAwait(false);
            }

            _RaiseWorktreesChanged();
            return result;
        }
        catch
        {
            _ReleaseLease(leasePath);
            throw;
        }
    }

    public async Task<WorktreeRecord?> TransferAsync(
        string worktreePath,
        string expectedSessionId,
        string targetSessionId,
        CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(worktreePath);
        var leasePath = _FindLease(fullPath) is { EmbeddedPanes: null } lease ? lease.Identity : null;
        var leaseWasHeld = leasePath is not null;
        leasePath ??= await _AcquireLeaseAsync(fullPath, fullPath, cancellationToken).ConfigureAwait(false);
        try
        {
            var records = await _registry.ListAsync(cancellationToken).ConfigureAwait(false);
            var existing = records.FirstOrDefault(record => string.Equals(Path.GetFullPath(record.Path), fullPath, PathComparison));
            if (existing is null)
            {
                if (!leaseWasHeld)
                {
                    _ReleaseLease(leasePath);
                }

                return null;
            }

            var transferred = await _registry.TransferAsync(existing.Path, expectedSessionId, targetSessionId, cancellationToken).ConfigureAwait(false);
            if (transferred is null)
            {
                if (!leaseWasHeld)
                {
                    _ReleaseLease(leasePath);
                }
            }
            else
            {
                _RaiseWorktreesChanged();
            }

            return transferred;
        }
        catch
        {
            if (!leaseWasHeld)
            {
                _ReleaseLease(leasePath);
            }

            throw;
        }
    }

    public async Task ReleaseOwnershipAsync(string worktreePath, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(worktreePath);
        var records = await _registry.ListAsync(cancellationToken).ConfigureAwait(false);
        if (records.FirstOrDefault(record => string.Equals(Path.GetFullPath(record.Path), fullPath, PathComparison)) is not { } existing)
        {
            return;
        }

        // Only the owner is given up — no git call, no removal. What that makes possible: the record reads as an
        // ordinary orphan everywhere else that matters (the reconcile sweep, the MCP remove guard's liveness check),
        // without this method having to know or duplicate either of their rules.
        await _registry.AddAsync(existing with { SessionId = string.Empty }, cancellationToken).ConfigureAwait(false);
        _ReleaseLeaseForPath(fullPath);
    }

    public async Task ReleaseAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        _ReleaseEmbeddedRunHold(sessionId);
        var records = await _registry.ListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var record in records.Where(record => string.Equals(record.SessionId, sessionId, StringComparison.Ordinal)))
        {
            try
            {
                await _CleanupNetworksAsync(record, cancellationToken).ConfigureAwait(false);
                if (record.IsRunWorktree)
                {
                    await _registry.TransferAsync(record.Path, sessionId, string.Empty, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await _ReleaseOneAsync(record, cancellationToken, liveSessionIds: records.Where(other => other.SessionId != sessionId).Select(other => other.SessionId).ToArray()).ConfigureAwait(false);
                }
            }
            finally
            {
                _ReleaseLeaseForPath(record.Path);
            }
        }
    }

    public async Task CleanupDockerNetworksAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        var records = await _registry.ListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var record in records.Where(record => string.Equals(record.SessionId, sessionId, StringComparison.Ordinal)))
        {
            await _CleanupNetworksAsync(record, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task ReconcileAsync(IReadOnlyCollection<string> liveSessionIds, CancellationToken cancellationToken = default)
    {
        var records = await _registry.ListAsync(cancellationToken).ConfigureAwait(false);
        var freshRepositories = new HashSet<string>(StringComparer.Ordinal);
        var fetchedRepositories = new Dictionary<string, bool>(StringComparer.FromComparison(PathComparison));
        foreach (var repository in records.Select(record => record.RepositoryRoot).Distinct(StringComparer.Ordinal))
        {
            try
            {
                var common = await GitCli.RunCheckedAsync(repository, ["rev-parse", "--path-format=absolute", "--git-common-dir"], cancellationToken).ConfigureAwait(false);
                if (fetchedRepositories.TryGetValue(common, out var fresh) == false)
                {
                    await _PruneMissingAsync(repository, cancellationToken).ConfigureAwait(false);
                    var fetch = await GitCli.RunAsync(repository, ["fetch", "--prune", "--all"], cancellationToken,
                        environment: new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" }).ConfigureAwait(false);
                    fresh = fetch.ExitCode == 0;
                    fetchedRepositories.Add(common, fresh);
                }

                if (fresh)
                {
                    freshRepositories.Add(repository);
                }
            }
            catch (Exception exception) when (cancellationToken.IsCancellationRequested == false)
            {
                _logger?.LogWarning(exception, "Could not refresh repository '{Path}'; existing worktrees will be kept.", repository);
            }
        }

        var orphans = records.Where(record => !Directory.Exists(record.Path)
            || (!record.IsRunWorktree && !liveSessionIds.Contains(record.SessionId))).ToList();
        _logger?.LogInformation(
            "Reconcile sweep: {OrphanCount} of {TotalCount} registered worktrees belong to no live session.",
            orphans.Count, records.Count);

        foreach (var record in orphans)
        {
            try
            {
                if (Directory.Exists(record.Path) == false)
                {
                    await RemoveAsync(record, force: false, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                var leasePath = await _AcquireLeaseAsync(record.Path, record.RepositoryRoot, cancellationToken).ConfigureAwait(false);
                try
                {
                    await _CleanupNetworksAsync(record, cancellationToken).ConfigureAwait(false);
                    var status = await _StatusOfAsync(record, cancellationToken).ConfigureAwait(false);
                    var safe = status.HasUncommittedChanges == false && status.StrandableCommits == 0
                        && (freshRepositories.Contains(record.RepositoryRoot)
                            || await _IsFullyInBaseAsync(record, cancellationToken).ConfigureAwait(false));
                    if (safe || status.NothingToKeep)
                    {
                        await _ReleaseOneAsync(record, cancellationToken, knownClean: safe, liveSessionIds).ConfigureAwait(false);
                    }
                    else
                    {
                        await _RetainAsync(status, freshRepositories.Contains(record.RepositoryRoot), cancellationToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _ReleaseLease(leasePath);
                }
            }
            catch (WorktreeAdmissionException)
            {
                _logger?.LogInformation("Reconcile skipped {WorktreePath} because another Cockpit still holds its writer lease.", record.Path);
            }
            catch (Exception exception)
            {
                // One orphan that will not release (a stale lock, a folder still held) must not abort the sweep and
                // strand every remaining orphan across restarts — skip it; the next reconcile retries it. This runs as
                // a fire-and-forget at startup, so a throw here would also be an unobserved task exception.
                _logger?.LogWarning(exception, "Reconcile sweep could not release orphaned worktree '{Path}'; left for the next sweep.", record.Path);
            }
        }

        await _CleanupSessionResourcesAsync(records, liveSessionIds, cancellationToken).ConfigureAwait(false);
    }

    private static bool _SamePath(string left, string right) =>
        string.Equals(left.Replace('\\', '/').TrimEnd('/'), right.Replace('\\', '/').TrimEnd('/'), PathComparison);

    private static async Task<List<(WorktreeRecord Record, string AdminName)>> _MissingWorktreesAsync(string repository, CancellationToken cancellationToken)
    {
        List<(WorktreeRecord, string)> missing = [];
        if (Directory.Exists(repository) == false)
        {
            return missing;
        }

        var listing = await GitCli.RunCheckedAsync(repository, ["worktree", "list", "--porcelain", "-z"], cancellationToken).ConfigureAwait(false);
        var common = await GitCli.RunCheckedAsync(repository, ["rev-parse", "--path-format=absolute", "--git-common-dir"], cancellationToken).ConfigureAwait(false);
        var adminRoot = Path.Combine(common, "worktrees");
        if (Directory.Exists(adminRoot) == false)
        {
            return missing;
        }

        foreach (var entry in listing.Split("\0\0", StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = entry.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var path = fields.FirstOrDefault(field => field.StartsWith("worktree ", StringComparison.Ordinal))?[9..];
            if (path is null || Directory.Exists(path))
            {
                continue;
            }

            foreach (var admin in Directory.EnumerateDirectories(adminRoot))
            {
                var gitdir = Path.Combine(admin, "gitdir");
                if (File.Exists(gitdir) && _SamePath((await File.ReadAllTextAsync(gitdir, cancellationToken).ConfigureAwait(false)).Trim(), $"{path}/.git"))
                {
                    var branch = fields.FirstOrDefault(field => field.StartsWith("branch refs/heads/", StringComparison.Ordinal))?[18..] ?? "HEAD";
                    var head = fields.FirstOrDefault(field => field.StartsWith("HEAD ", StringComparison.Ordinal))?[5..] ?? string.Empty;
                    var record = new WorktreeRecord(string.Empty, repository, path, branch, head, DateTimeOffset.UtcNow)
                    {
                        IsLocked = fields.Any(field => field == "locked" || field.StartsWith("locked ", StringComparison.Ordinal)),
                    };
                    missing.Add((record, Path.GetFileName(admin)));
                    break;
                }
            }
        }

        return missing;
    }

    private static async Task _PruneMissingAsync(string repository, CancellationToken cancellationToken)
    {
        foreach (var missing in await _MissingWorktreesAsync(repository, cancellationToken).ConfigureAwait(false))
        {
            if (missing.Record.IsLocked)
            {
                var unlock = await GitCli.RunAsync(repository, ["worktree", "unlock", missing.AdminName], cancellationToken).ConfigureAwait(false);
                if (unlock.ExitCode != 0)
                {
                    await GitCli.RunCheckedAsync(repository, ["worktree", "unlock", missing.Record.Path], cancellationToken).ConfigureAwait(false);
                }
            }
        }

        if (Directory.Exists(repository))
        {
            await GitCli.RunCheckedAsync(repository, ["worktree", "prune", "--expire", "now"], cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task _RetainAsync(WorktreeStatus status, bool remoteFresh, CancellationToken cancellationToken)
    {
        var reason = status.HasUncommittedChanges
            ? status.UncommittedFileCount > 0 ? $"{status.UncommittedFileCount} {(status.UncommittedFileCount == 1 ? "file" : "files")} not committed" : "Worktree could not be checked"
            : status.StrandableCommits > 0 ? $"{status.StrandableCommits} {(status.StrandableCommits == 1 ? "commit" : "commits")} not on the remote"
            : remoteFresh == false ? "Fetch failed"
            : "Worktree could not be checked";
        if (remoteFresh == false && (status.HasUncommittedChanges || status.StrandableCommits > 0))
        {
            reason += "; fetch failed";
        }

        await _registry.AddAsync(status.Record with { IsRetained = true, RetentionReason = reason }, cancellationToken).ConfigureAwait(false);
        _RaiseWorktreesChanged();
    }

    private async Task _CleanupSessionResourcesAsync(IReadOnlyList<WorktreeRecord> records, IReadOnlyCollection<string> liveSessionIds, CancellationToken cancellationToken)
    {
        if (_dockerCli is not null)
        {
            try
            {
                var containers = await _ContainersAsync(cancellationToken).ConfigureAwait(false);
                var liveProjects = _LiveProjects(containers, records, liveSessionIds);
                var ryukSessions = containers.Where(container => container.Image.Split('/').Last().Split(':', '@')[0] == "ryuk")
                    .Select(container => container.Label("org.testcontainers.session-id")).ToHashSet(StringComparer.Ordinal);
                foreach (var container in containers)
                {
                    var project = container.Label("com.docker.compose.project");
                    var directory = container.Label("com.docker.compose.project.working_dir");
                    var session = container.Label("org.testcontainers.session-id");
                    var orphan = container.Label("org.testcontainers") == "true" && session.Length > 0 && ryukSessions.Contains(session) == false;
                    if (orphan && liveProjects.Contains(project) == false && _IsLiveDirectory(directory, records, liveSessionIds) == false)
                    {
                        await _dockerCli.RunAsync(["rm", "-f", container.Id], cancellationToken).ConfigureAwait(false);
                    }
                }

                foreach (var directory in containers.Select(container => container.Label("com.docker.compose.project.working_dir")).Distinct(StringComparer.Ordinal))
                {
                    if (directory.Length > 0 && _IsInside(directory, _sessionTempRoot) && _IsLiveDirectory(directory, records, liveSessionIds) == false)
                    {
                        var resource = new WorktreeRecord(string.Empty, string.Empty, directory, string.Empty, string.Empty, DateTimeOffset.UtcNow);
                        await _CleanupContainersAsync(resource, cancellationToken, liveSessionIds).ConfigureAwait(false);
                    }
                }
            }
            catch (DockerUnavailableException)
            {
                _LogDockerUnavailable();
            }
            catch (Exception exception) when (cancellationToken.IsCancellationRequested == false)
            {
                _logger?.LogWarning(exception, "Could not clean up session containers.");
            }
        }

        foreach (var basis in new[] { SessionScratch.BasePath, SessionScratch.FallbackBase }.Distinct())
        {
            if (!Directory.Exists(basis) || (File.GetAttributes(basis) & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }
            foreach (var directory in Directory.EnumerateDirectories(basis))
            {
                try
                {
                    if (SessionScratch.OwnerOf(directory) is { } owner && !liveSessionIds.Contains(owner))
                    {
                        SessionScratch.Delete(directory, owner, records.Select(record => record.Path),
                            message => _logger?.LogInformation("Scratch cleanup in orphan sweep: {Message}", message));
                    }
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    _logger?.LogWarning(exception, "Could not remove session scratch directory '{Path}'.", directory);
                }
            }
        }

        // AC-1818: preserve the fingerprint-scoped legacy TEMP sweep for one release, then remove it.
        if (Directory.Exists(_sessionTempRoot) == false || (File.GetAttributes(_sessionTempRoot) & FileAttributes.ReparsePoint) != 0)
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(_sessionTempRoot))
        {
            if (liveSessionIds.Contains(Path.GetFileName(directory)))
            {
                continue;
            }

            try
            {
                // A retained or unregistered checkout can still hold work, even inside disposable TEMP.
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) == 0
                    && Directory.EnumerateFileSystemEntries(directory, ".git", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Any() == false)
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
            catch (Exception exception) when (cancellationToken.IsCancellationRequested == false)
            {
                _logger?.LogWarning(exception, "Could not remove session TEMP directory '{Path}'.", directory);
            }
        }
    }

    private bool _IsLiveDirectory(string directory, IReadOnlyList<WorktreeRecord> records, IReadOnlyCollection<string> liveSessionIds) =>
        directory.Length > 0
        && (records.Any(record => liveSessionIds.Contains(record.SessionId) && _IsInside(directory, record.Path))
            || liveSessionIds.Any(pane => _IsInside(directory, SessionScratch.PathFor(pane))
                || _IsInside(directory, Path.Combine(SessionScratch.FallbackBase, Path.GetFileName(SessionScratch.PathFor(pane)))))
            || liveSessionIds.Any(pane => _IsInside(directory, Path.Combine(_sessionTempRoot, pane))));

    private HashSet<string> _LiveProjects(IReadOnlyList<SessionContainer> containers, IReadOnlyList<WorktreeRecord> records, IReadOnlyCollection<string> liveSessionIds) =>
        containers.Where(container => _IsLiveDirectory(container.Label("com.docker.compose.project.working_dir"), records, liveSessionIds))
            .Select(container => container.Label("com.docker.compose.project")).Where(project => project.Length > 0).ToHashSet(StringComparer.Ordinal);

    private async Task<IReadOnlyList<SessionContainer>> _ContainersAsync(CancellationToken cancellationToken)
    {
        if (_dockerCli is null)
        {
            return [];
        }

        var listing = await _dockerCli.RunAsync(["ps", "-aq"], cancellationToken).ConfigureAwait(false);
        if (listing.ExitCode != 0)
        {
            throw new InvalidOperationException("Could not list Docker containers.");
        }

        var ids = listing.StandardOutput.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ids.Length == 0)
        {
            return [];
        }

        var inspection = await _dockerCli.RunAsync(["inspect", .. ids], cancellationToken).ConfigureAwait(false);
        if (inspection.ExitCode != 0)
        {
            throw new InvalidOperationException("Could not inspect Docker containers.");
        }

        using var document = JsonDocument.Parse(inspection.StandardOutput);
        return document.RootElement.EnumerateArray().Select(container => new SessionContainer(
            container.GetProperty("Id").GetString() ?? string.Empty,
            container.GetProperty("Config").GetProperty("Image").GetString() ?? string.Empty,
            container.GetProperty("Config").GetProperty("Labels").Deserialize<Dictionary<string, string>>() ?? [])).ToArray();
    }

    private sealed record SessionContainer(string Id, string Image, IReadOnlyDictionary<string, string> Labels)
    {
        public string Label(string key) => Labels.GetValueOrDefault(key, string.Empty);
    }

    private async Task _CleanupNetworksAsync(WorktreeRecord record, CancellationToken cancellationToken)
    {
        if (_dockerCli is null)
        {
            return;
        }

        try
        {
            // Compose normalizes its default project name, so a raw worktree folder can silently miss its labels.
            var project = new string(Path.GetFileName(record.Path).ToLowerInvariant().Where(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-').ToArray());
            var networks = await _dockerCli.RunAsync(
                ["network", "ls", "-q", "--filter", $"label=com.docker.compose.project={project}"], cancellationToken).ConfigureAwait(false);
            if (networks.ExitCode != 0)
            {
                return;
            }

            foreach (var network in networks.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(id => id.Trim()))
            {
                var inspection = await _dockerCli.RunAsync(["network", "inspect", network, "--format", "{{len .Containers}}"], cancellationToken).ConfigureAwait(false);
                if (inspection.ExitCode == 0 && inspection.StandardOutput.Trim() == "0")
                {
                    await _dockerCli.RunAsync(["network", "rm", network], cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (DockerUnavailableException)
        {
            _LogDockerUnavailable();
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "Could not clean up Docker networks for worktree '{Path}'.", record.Path);
        }
    }

    private void _LogDockerUnavailable()
    {
        if (Interlocked.Exchange(ref _dockerUnavailableLogged, 1) == 0)
        {
            _logger?.LogInformation("Docker is not available on this host; container cleanup skipped.");
        }
    }

    private async Task _ReleaseOneAsync(WorktreeRecord record, CancellationToken cancellationToken, bool? knownClean = null, IReadOnlyCollection<string>? liveSessionIds = null)
    {
        // A worktree with no working copy left has nothing to keep, and nothing about it can be measured either:
        // the clean check below would fail and mark the record retained, leaving the unremovable row AC-342 fixes.
        // Drop it here instead; the branch is kept, as on every other removal.
        if (!await _HasWorkingCopyAsync(record.Path, cancellationToken).ConfigureAwait(false))
        {
            await _RemoveAsync(record, force: false, cancellationToken, liveSessionIds).ConfigureAwait(false);
            return;
        }

        bool clean;
        try
        {
            clean = knownClean ?? await IsCleanAsync(record, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // If we cannot tell (the worktree folder is gone, git errors), treat it as not clean: keeping a worktree
            // that might hold work is the safe direction (cleanup-policy A never destroys work on a guess).
            clean = false;
        }

        if (clean)
        {
            // Asked while the worktree is still there. The branch goes only when its work is in the base branch
            // itself, otherwise finished sessions pile up branches nobody merges. Stricter than the clean-gate
            // above (AC-266), which also calls a pushed branch safe — not a reason to drop local commits.
            bool isWorkInTheBase;
            try
            {
                isWorkInTheBase = await _IsFullyInBaseAsync(record, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception)
            {
                isWorkInTheBase = false;
            }

            await _RemoveAsync(record, force: false, cancellationToken, liveSessionIds).ConfigureAwait(false);

            // Best-effort: the worktree, the thing that shared the working tree, is already gone; a branch git
            // declines to delete is not worth failing on.
            if (isWorkInTheBase)
            {
                await GitCli.RunAsync(record.RepositoryRoot, ["branch", "-d", "--", record.Branch], cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            await _RetainAsync(await _StatusOfAsync(record, cancellationToken).ConfigureAwait(false), remoteFresh: true, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<string> _AcquireLeaseAsync(
        string worktreePath, string repositoryRoot, CancellationToken cancellationToken, string? embeddedPaneId = null)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(worktreePath));
        var comparison = await GitPaths.ComparisonForLeaseAsync(repositoryRoot, cancellationToken).ConfigureAwait(false);
        var identity = comparison == StringComparison.OrdinalIgnoreCase ? fullPath.ToUpperInvariant() : fullPath;
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();
        var lockPath = Path.Combine(_leaseRoot, $"{name}.lock");

        string? embeddedOwner = null;
        lock (_leaseGate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_leases.TryGetValue(identity, out var held))
            {
                if (held.EmbeddedPanes is { } panes)
                {
                    if (embeddedPaneId is not null)
                    {
                        panes.Add(embeddedPaneId);
                        return identity;
                    }

                    embeddedOwner = panes.First();
                }
            }
            else
            {
                Directory.CreateDirectory(_leaseRoot);
                try
                {
                    var stream = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    _leases.Add(identity, new WorktreeLease(identity, fullPath, comparison, stream,
                        embeddedPaneId is null ? null : new HashSet<string>(StringComparer.Ordinal) { embeddedPaneId }));
                    return identity;
                }
                catch (IOException)
                {
                    // Another host can still hold the file lease when this manager has no local entry.
                }
            }
        }

        throw embeddedOwner is not null
            ? new WorktreeAdmissionException(fullPath, embeddedOwner)
            : await _AdmissionRefusalAsync(fullPath, comparison, cancellationToken).ConfigureAwait(false);
    }

    private async Task<WorktreeAdmissionException> _AdmissionRefusalAsync(string worktreePath, StringComparison comparison, CancellationToken cancellationToken)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(worktreePath));
        try
        {
            var records = await _registry.ListAsync(cancellationToken).ConfigureAwait(false);
            var ownerSessionId = records.FirstOrDefault(record =>
                string.Equals(Path.GetFullPath(record.Path), fullPath, comparison))?.SessionId;
            return new WorktreeAdmissionException(fullPath, string.IsNullOrEmpty(ownerSessionId) ? "an unknown session" : ownerSessionId);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return new WorktreeAdmissionException(fullPath, "an unknown session");
        }
    }

    private void _ReleaseLease(string identity)
    {
        WorktreeLease? lease;
        lock (_leaseGate)
        {
            if (!_leases.Remove(identity, out lease))
            {
                return;
            }
        }

        lease.Stream.Dispose();
    }

    private void _ReleaseLeaseForPath(string worktreePath)
    {
        if (_FindLease(worktreePath) is { EmbeddedPanes: null } lease)
        {
            _ReleaseLease(lease.Identity);
        }
    }

    private void _ReleaseEmbeddedRunHold(string sessionId)
    {
        lock (_leaseGate)
        {
            var lease = _leases.Values.FirstOrDefault(candidate => candidate.EmbeddedPanes?.Contains(sessionId) == true);
            if (lease?.EmbeddedPanes is { } panes && panes.Remove(sessionId) && panes.Count == 0)
            {
                _leases.Remove(lease.Identity);
                lease.Stream.Dispose();
            }
        }
    }

    private WorktreeLease? _FindLease(string worktreePath)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(worktreePath));
        lock (_leaseGate)
        {
            return _leases.Values.FirstOrDefault(lease => string.Equals(lease.Path, fullPath, lease.Comparison));
        }
    }

    public void Dispose()
    {
        FileStream[] leases;
        lock (_leaseGate)
        {
            leases = [.. _leases.Values.Select(lease => lease.Stream)];
            _leases.Clear();
        }

        foreach (var lease in leases)
        {
            lease.Dispose();
        }
    }

    private sealed record WorktreeLease(
        string Identity, string Path, StringComparison Comparison, FileStream Stream, HashSet<string>? EmbeddedPanes);

    private static string _ResolveWorktreePath(string worktreesRoot, string repositoryRoot, string sessionId, string branch)
    {
        // Grouped per repository (a short stable hash of its root) so one repository's worktrees stay together and a
        // `git worktree list` cleanup is simple; the leaf carries a readable branch fragment plus the session id, so
        // two sessions on the same repository never collide.
        var repositoryFolder = _ShortHash(repositoryRoot);
        var slug = _Slug(branch);
        var shortId = _ShortId(sessionId);
        var leaf = slug.Length > 0 ? $"{slug}-{shortId}" : shortId;

        return Path.GetFullPath(Path.Combine(worktreesRoot, repositoryFolder, leaf));
    }

    // No ticket is bound to a session at start yet, so the branch is a readable slug plus the session's short id
    // (§10.5.4) — the id, not a timestamp, since two sessions in the same second would otherwise collide on the name.
    private static string _BuildBranchName(string? sessionLabel, string sessionId)
    {
        var slug = _Slug(sessionLabel ?? string.Empty);
        return $"cockpit/{(slug.Length > 0 ? slug : "session")}-{_ShortId(sessionId)}";
    }

    private static string _ShortHash(string value)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    private static string _ShortId(string sessionId)
    {
        var compact = new string(sessionId.Where(char.IsLetterOrDigit).Take(8).ToArray());
        return compact.Length > 0 ? compact : _ShortHash(sessionId);
    }

    private static string _Slug(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        return slug.Length > SlugLength ? slug[..SlugLength].Trim('-') : slug;
    }

    // Best-effort like SourceRefreshed above: a listener (the status-bar counter) that throws must not turn an
    // already-successful mutation into a reported failure.
    private void _RaiseWorktreesChanged()
    {
        try
        {
            WorktreesChanged?.Invoke();
        }
        catch (Exception)
        {
        }
    }

    private static bool _IsInside(string candidate, string parent)
    {
        var candidateFull = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var parentFull = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(candidateFull, parentFull, PathComparison))
        {
            return true;
        }

        var relative = Path.GetRelativePath(parentFull, candidateFull);
        return relative != "." && !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }
}
