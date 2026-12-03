using Cockpit.Plugins.Abstractions.Sessions;

namespace Cockpit.Plugins.Abstractions;

/// <summary>
/// Actions a plugin can perform on the cockpit itself: start a session or delegate work to a profile.
/// </summary>
public interface ICockpitActions
{
    /// <summary>
    /// Opens a new session on the profile named <paramref name="profileLabel"/>, with <paramref name="prompt"/> as
    /// its first input. Returns the name the session got; throws when no profile carries that label.
    /// </summary>
    /// <remarks>
    /// <paramref name="workingDirectory"/> overrides the profile's own. Default throws rather than returning
    /// quietly — only the app's own host can actually open a session.
    /// </remarks>
    Task<string> StartSessionAsync(string profileLabel, string? prompt = null, string? workingDirectory = null) =>
        throw new NotSupportedException("This host cannot start sessions.");

    /// <summary>
    /// <see cref="StartSessionAsync(string, string?, string?)"/>, with the session's name said up front (#AC-312).
    /// Left null, the profile and the clock name it instead.
    /// </summary>
    /// <remarks>
    /// A separate overload, not a fourth parameter on the one above, for binary compatibility (#AC-40): an older
    /// host that predates this member has no default to fall back to, so it fails outright rather than silently
    /// using the three-argument behaviour — <c>minHostVersion</c> is what keeps a plugin off such a host.
    /// Implement both overloads or neither.
    /// </remarks>
    Task<string> StartSessionAsync(string profileLabel, string? prompt, string? workingDirectory, string? sessionName) =>
        throw new NotSupportedException("This host cannot start sessions.");

    /// <summary>Starts a session owned by this plugin, or returns the host's reason for refusing it.</summary>
    /// <remarks>Set <c>minHostVersion</c> to 0.185.0. Available on the host that runs the plugin backend.</remarks>
    Task<PluginSessionStartResult> StartSessionAsync(PluginSessionStartRequest request) =>
        throw new NotSupportedException("This host cannot start plugin-owned sessions.");

    /// <summary>Whether the host running this plugin backend supports session desk actions.</summary>
    bool SupportsSessionDesks => false;

    /// <summary>Lists the current desks with their stable IDs, names and type IDs.</summary>
    Task<IReadOnlyList<PluginSessionDesk>> GetSessionDesksAsync() =>
        throw new NotSupportedException("This host cannot list session desks.");

    /// <summary>Creates a Sessions desk or returns this plugin's existing desk with the same name.</summary>
    Task<PluginSessionDesk> CreateSessionDeskAsync(string name) =>
        throw new NotSupportedException("This host cannot create session desks.");

    /// <summary>Renames an existing Sessions desk owned by this plugin, returning false if the desk is absent or unowned by the caller.</summary>
    Task<bool> RenameSessionDeskAsync(string deskId, string name) =>
        throw new NotSupportedException("This host cannot rename session desks.");

    /// <summary>Whether the host supports reading and assigning session desk managers.</summary>
    bool SupportsSessionDeskManager => false;

    /// <summary>Assigns this plugin's live session on its own Sessions desk as manager, or clears the assignment with null. Returns false if refused.</summary>
    Task<bool> SetSessionDeskManagerAsync(string deskId, string? paneId) =>
        throw new NotSupportedException("This host cannot assign session desk managers.");

    /// <summary>Returns the effective manager's pane ID, or null for an unknown desk or when the assistant manages it.</summary>
    Task<string?> GetSessionDeskManagerAsync(string deskId) =>
        throw new NotSupportedException("This host cannot read session desk managers.");

    /// <summary>Closes a live session started by this plugin through the request-based start. Returns false if refused.</summary>
    /// <remarks>Set <c>minHostVersion</c> to 0.185.0. Ownership lasts for the live pane on the host running the plugin backend.</remarks>
    Task<bool> CloseSessionAsync(string paneId) =>
        throw new NotSupportedException("This host cannot close plugin-owned sessions.");

    /// <summary>Adds one MCP server to a live session started by this plugin, without restarting it.</summary>
    /// <remarks>Set <c>minHostVersion</c> to 0.185.0. Connection confirmation can arrive after the selection changes.</remarks>
    Task<PluginSessionMcpResult> AddSessionMcpServerAsync(string paneId, string serverName) =>
        throw new NotSupportedException("This host cannot change MCP servers for plugin-owned sessions.");

    /// <summary>Reads the current MCP selection and connection statuses for a live session started by this plugin.</summary>
    /// <remarks>Set <c>minHostVersion</c> to 0.185.0.</remarks>
    Task<PluginSessionMcpResult> GetSessionMcpSetAsync(string paneId) =>
        throw new NotSupportedException("This host cannot read MCP servers for plugin-owned sessions.");

    /// <summary>Checks the named servers against the start policy without opening a session or connecting to the servers.</summary>
    /// <remarks>Set <c>minHostVersion</c> to 0.185.0. A null profile label uses the named project's default.</remarks>
    Task<IReadOnlyList<PluginSessionMcpServerCheck>> CheckSessionMcpServersAsync(
        string? profileLabel, string? projectId, IReadOnlyList<string> serverNames) =>
        throw new NotSupportedException("This host cannot check MCP servers for plugin-owned sessions.");

    /// <summary>Checks the named servers as <see cref="CheckSessionMcpServersAsync(string?, string?, IReadOnlyList{string})"/> does, for a start that names <paramref name="brain"/>.</summary>
    /// <remarks>Set <c>minHostVersion</c> to 0.188.0. The brain follows the rules of <see cref="Sessions.PluginSessionStartRequest.Brain"/>.</remarks>
    Task<IReadOnlyList<PluginSessionMcpServerCheck>> CheckSessionMcpServersAsync(
        string? profileLabel, string? projectId, IReadOnlyList<string> serverNames, string? brain) =>
        throw new NotSupportedException("This host cannot check MCP servers for a plugin-owned session's brain.");

    /// <summary>
    /// Hands work to another profile as a background task and waits for what it produces (#67, #69). The task
    /// appears in the delegated-tasks view like any other.
    /// </summary>
    /// <remarks>
    /// Throws when the profile refused the work, when it failed, or when <paramref name="timeout"/> passes.
    /// </remarks>
    /// <param name="profileLabel">
    /// The profile to hand it to. It must have opted in as a delegation target.
    /// </param>
    /// <param name="prompt">
    /// The work.
    /// </param>
    /// <param name="workingDirectory">
    /// Where it runs, when the profile allows one to be named.
    /// </param>
    /// <param name="timeout">
    /// How long to wait for an answer. Null waits as long as the host's own default.
    /// </param>
    Task<string> DelegateAsync(string profileLabel, string prompt, string? workingDirectory = null, TimeSpan? timeout = null) =>
        throw new NotSupportedException("This host cannot delegate work.");

    /// <summary>
    /// The same, saying what the task may do (AC-971). Left out, a delegated task runs READ-ONLY — file writes and
    /// shell commands are refused by the host itself.
    /// </summary>
    /// <remarks>
    /// Pass <c>"acceptEdits"</c> for a task meant to change files, or <c>"bypassPermissions"</c> to also let it run
    /// commands; anything above the target profile's own ceiling is put to the operator rather than granted. A
    /// separate overload, not another optional parameter, so an already-compiled plugin keeps binding to the
    /// overload above and gets the safe read-only default.
    /// </remarks>
    Task<string> DelegateAsync(string profileLabel, string prompt, string? workingDirectory, TimeSpan? timeout, string? permission) =>
        DelegateAsync(profileLabel, prompt, workingDirectory, timeout);

    /// <summary>
    /// The same, telling <paramref name="taskStarted"/> the delegated task's id as soon as the task exists (AC-1543).
    /// A plugin keeps it to point at that task's transcript, also when the wait ends in a failure or a timeout.
    /// </summary>
    /// <remarks>
    /// Not called when the task was refused before it existed. The default never calls it; a plugin that relies on
    /// the id sets minHostVersion 0.97.0.
    /// </remarks>
    Task<string> DelegateAsync(string profileLabel, string prompt, string? workingDirectory, TimeSpan? timeout, string? permission, Action<string> taskStarted) =>
        DelegateAsync(profileLabel, prompt, workingDirectory, timeout, permission);

    /// <summary>
    /// Submits <paramref name="prompt"/> as a turn in the running agent session <paramref name="paneId"/> (AC-1724),
    /// but only after the operator approved it on the host's own confirmation card.
    /// </summary>
    /// <remarks>
    /// The card names this plugin, the session, <paramref name="reason"/> and the prompt word for word; it is never
    /// skipped and never remembered, and there is no overload without it. A session in the middle of a turn gets the
    /// prompt after that turn. Throws when the operator declines, and when the pane is not an agent session (the
    /// assistant's own included). Default throws; a plugin that calls it sets minHostVersion 0.108.0.
    /// </remarks>
    Task SendPromptToSessionAsync(string paneId, string prompt, string reason) =>
        throw new NotSupportedException("This host cannot send a prompt to a session.");
}
