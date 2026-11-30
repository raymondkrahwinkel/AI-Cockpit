namespace Cockpit.Plugins.Abstractions.Sessions;

/// <summary>
/// Option keys the host bridges from its own typed session-start surface into a plugin driver's
/// <see cref="IPluginSessionDriver.StartAsync(string?, string?, string?, System.Collections.Generic.IReadOnlyDictionary{string, string}?, System.Collections.Generic.IReadOnlyList{PluginMcpServer}?, System.Threading.CancellationToken)"/>
/// options map.
/// </summary>
/// <remarks>
/// A provider that does not declare a given key never reads it — carrying an unread key is always safe.
/// </remarks>
public static class WellKnownPluginSessionOptions
{
    /// <summary>
    /// The option key by which a plugin driver receives the host's Claude-style permission-mode selection.
    /// </summary>
    public const string PermissionMode = "permission-mode";

    /// <summary>
    /// The option key for the model — the host's driver adapter wires its typed <c>SetModelAsync</c> to a live
    /// <see cref="IPluginSessionDriver.SetLiveOptionAsync"/> under this key, so a plugin that declares
    /// <see cref="PluginSessionCapabilities.SupportsLiveModelSwitch"/> receives a mid-session model change.
    /// </summary>
    public const string Model = "model";

    /// <summary>
    /// The option key by which a plugin driver receives the host's reasoning-effort selection (AC-1342) — the
    /// well-known key an embedded session's <see cref="Workspaces.EmbeddedSessionRequest.Effort"/> rides into a
    /// plugin driver's options map under, mirroring <see cref="Model"/>.
    /// </summary>
    public const string Effort = "effort";

    /// <summary>
    /// The option key by which the host hands a plugin driver the session's own pane id (#AC-13). A provider that
    /// spawns a child process should set it as the <c>COCKPIT_PANE_ID</c> environment variable, so the agent inside
    /// can name its own session to the cockpit-session MCP server's <c>set_status</c> tool. A provider with nothing
    /// to spawn simply ignores it. The TTY route sets the variable host-side and does not use this key.
    /// </summary>
    public const string PaneId = "cockpit.pane-id";

    /// <summary>
    /// The option key by which the host hands a plugin driver a hidden system prompt to prepend for this one session
    /// (AC-180) — the "you are the CEO, this is how you plan" briefing an embedded Autopilot run gives its agent
    /// without the operator seeing it as a turn (<see cref="Workspaces.EmbeddedSessionRequest.AppendSystemPrompt"/>).
    /// </summary>
    /// <remarks>
    /// Each driver applies it its own way (Claude/Codex CLI's <c>--append-system-prompt</c>, a leading system
    /// message for an OpenAI-compatible model). A provider that cannot inject a system prompt ignores it.
    /// <para>
    /// More than one thing rides this key (AC-147): the host also folds the delegation nudge onto it for a session
    /// that mounted the orchestrator, appended rather than in place of whatever was already there. A driver must
    /// therefore treat the value as one block of instructions to hand over whole, and never assume it is only the
    /// briefing its own caller set.
    /// </para>
    /// </remarks>
    public const string AppendSystemPrompt = "cockpit.append-system-prompt";

    /// <summary>
    /// The option key by which the host hands a driver the brain this session loads (AC-1992), as its own part next
    /// to <see cref="AppendSystemPrompt"/>.
    /// </summary>
    /// <remarks>
    /// The host already puts the same text at the head of <see cref="AppendSystemPrompt"/>, so a driver that applies
    /// that key ignores this one. A driver that cannot apply a system prompt sends this text as the session's first
    /// visible message, before the operator's first turn, and only on a fresh start: a resumed conversation already
    /// holds it. Nothing else from <see cref="AppendSystemPrompt"/> may go along with it. Absent means no brain.
    /// </remarks>
    public const string BrainInstruction = "cockpit.brain-instruction";

    /// <summary>
    /// The option key by which the host carries the brain reference a start resolved (AC-2220) to where it binds the
    /// session's MCP servers. Host-owned: a driver ignores it. Absent means no brain.
    /// </summary>
    public const string Brain = "cockpit.brain";

    /// <summary>
    /// The option key by which the host asks a driver to confine this session's file tools to its working directory
    /// (AC-174) — set to <c>"true"</c> when the host isolates an embedded session in a worktree
    /// (<see cref="Workspaces.EmbeddedSessionRequest.IsolateInWorktree"/>).
    /// </summary>
    /// <remarks>
    /// A provider that reaches files only through out-of-process MCP servers honours it by re-rooting its file
    /// servers at the working directory and dropping every server that could write or execute outside it, then
    /// reports <c>ConfinesFileAccessToWorkingDirectory = true</c>. A provider that already confines natively ignores
    /// it. The flag alone is never trusted — only a driver that actually confined sets the capability.
    /// </remarks>
    public const string ConfineFileToolsToWorkingDirectory = "cockpit.confine-file-tools";

    /// <summary>
    /// The option key by which the host tells a driver that nobody is watching this session — <c>"true"</c> for a
    /// delegated task (#67) or an embedded run that drives itself, <c>"false"</c> for a session an operator sits
    /// in front of.
    /// </summary>
    /// <remarks>
    /// The host states one or the other on every launch; a driver that finds the key missing must read that as
    /// unattended, the safe answer. A driver that narrows this session's tool surface makes that narrowing
    /// authoritative when this is set (Claude pairs <c>--mcp-config</c> with <c>--strict-mcp-config</c>) and additive
    /// when it is not. A provider with nothing to narrow ignores it.
    /// </remarks>
    public const string Unattended = "cockpit.unattended";

    /// <summary>
    /// The option key for the provider's own plugins this start loads: a comma-separated list of plugin ids, or
    /// <c>none</c>. See <see cref="PluginSessionStartRequest.ProviderPlugins"/>.
    /// </summary>
    public const string ProviderPlugins = "plugins";
}
