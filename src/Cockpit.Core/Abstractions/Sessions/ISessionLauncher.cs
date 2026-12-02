using Cockpit.Core.Profiles;
using Cockpit.Core.Projects;
using Cockpit.Core.Sessions;
using Cockpit.Core.Workspaces;
using Cockpit.Core.Worktrees;

namespace Cockpit.Core.Abstractions.Sessions;

/// <summary>
/// Starts, stops and names sessions and keeps the desks they sit on, SDK and TTY alike (AC-1375).
/// Every decision over sessions and desks that reads more than one field goes through <see cref="RunExclusiveAsync{T}"/>.
/// </summary>
public interface ISessionLauncher
{
    /// <summary>
    /// Runs <paramref name="decision"/> under mutual exclusion with every other change to sessions and desks.
    /// Decide inside, act outside: each action below checks its own precondition again at the moment it runs.
    /// </summary>
    Task<T> RunExclusiveAsync<T>(Func<T> decision);

    /// <summary>
    /// The desks as they stand; read inside <see cref="RunExclusiveAsync{T}"/>.
    /// </summary>
    WorkspaceSettings Workspaces { get; }

    /// <summary>
    /// Whether the desk may be closed at all, the gate the tab's close button shows; read inside <see cref="RunExclusiveAsync{T}"/>.
    /// </summary>
    bool CanCloseWorkspace(string workspaceId);

    /// <summary>
    /// Whether <paramref name="profile"/> has a terminal route of its own, so it may start as a TTY session.
    /// </summary>
    bool ProfileHasTtyRoute(SessionProfile profile);

    /// <summary>
    /// The project with <paramref name="projectId"/>, or null when the cockpit has none by that id.
    /// </summary>
    Task<Project?> FindProjectByIdAsync(string projectId);

    /// <summary>
    /// Starts a session on the requested desk, or null when nothing could start — including when that desk no
    /// longer holds sessions by the time the pane would land on it.
    /// </summary>
    Task<LaunchedSession?> StartSessionAsync(SessionLaunchRequest request);

    /// <summary>
    /// Closes the grid session with <paramref name="paneId"/>; a pane the grid does not hold is left alone.
    /// </summary>
    Task StopSessionAsync(string paneId);

    /// <summary>
    /// Renames the grid session with <paramref name="paneId"/>; false when the grid holds no such pane.
    /// </summary>
    Task<bool> SetSessionNameAsync(string paneId, string name);

    /// <summary>
    /// Creates a new Sessions desk named <paramref name="name"/>.
    /// </summary>
    Task<Workspace> CreateSessionsWorkspaceAsync(string name);

    /// <summary>
    /// Renames the desk with <paramref name="workspaceId"/>.
    /// </summary>
    Task RenameWorkspaceAsync(string workspaceId, string name);

    /// <summary>
    /// Counts the sessions on the desk and closes it only when that count is zero, in one step.
    /// </summary>
    /// <returns>
    /// The number of sessions found on it; zero means it was closed.
    /// </returns>
    Task<int> CloseWorkspaceIfEmptyAsync(string workspaceId);
}

// AC-1375: one start as AssistantAgentGateway composes it. Kind null means the profile's own route; Kind Tty is only
// asked for once ProfileHasTtyRoute said yes, so both routes start through this one request. AC-1448: a restore passes
// its own PaneId, the key its recorded transcript is kept under; null fields start as before.
public sealed record SessionLaunchRequest(
    string WorkspaceId,
    SessionProfile Profile,
    string? Prompt,
    string? WorkingDirectory,
    string? SessionName,
    PaneSessionKind? Kind,
    IReadOnlyDictionary<string, string>? LaunchOptions,
    bool? IsolateInWorktree,
    string? ProjectId,
    bool StartedByTheAssistant,
    SessionResume? Resume = null,
    string? Model = null,
    string? PermissionMode = null,
    string? PaneId = null)
{
    // AC-1439: what the desktop's dialog settled and a spawn leaves to the launcher's compose (IsComposed false).
    public bool IsComposed { get; init; }

    public bool NameIsComposed { get; init; }

    public string? Effort { get; init; }

    public string? Role { get; init; }

    // A restore keeps its role choice even if the source is temporarily unavailable.
    public bool IsRestoring { get; init; }

    public string? RoleWarning { get; init; }

    public string? RoleFailure { get; init; }

    public string? RoleInstruction { get; init; }

    public IReadOnlySet<string>? EnabledMcpServerNames { get; init; }
    public IReadOnlyList<string>? McpServersOverride { get; init; }

    public ReadingLevel? ReadingLevel { get; init; }

    public string? ProjectJobId { get; init; }

    // Stamped by the host's plugin spawn door, never supplied by a plugin request.
    public string? StartingPluginId { get; init; }
    public IReadOnlySet<string>? PluginOwnedMcpNames { get; init; }
    public string? ResolvedPluginBrain { get; init; }

    // AC-2439: only its project block reaches the prompt; ProjectId stays empty.
    public string? InformationProjectId { get; init; }

    // The profile's and project's own words; the launcher folds the standing instruction after them (AC-544).
    public string? SystemPrompt { get; init; }

    // The person's answer to a NeedsWorktreeDecision: run in the folder as given, unisolated.
    public bool RunUnisolated { get; init; }
}

// PromptDelivered: null when no prompt was given, false when it is held until the session is ready.
// WorktreeDecision set (AC-1448): nothing started, and only a person may choose to run without isolation.
public sealed record LaunchedSession(
    string PaneId,
    string Name,
    bool? PromptDelivered,
    NeedsWorktreeDecision? WorktreeDecision = null,
    string? FailureReason = null,
    UnisolatedSessionNotice? UnisolatedNotice = null,
    string? RoleWarning = null);
