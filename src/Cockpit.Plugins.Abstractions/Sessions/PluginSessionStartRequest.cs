namespace Cockpit.Plugins.Abstractions.Sessions;

/// <summary>Options for starting a plugin-owned session.</summary>
/// <remarks>
/// An omitted desk uses the active Sessions desk, or the first Sessions desk. An omitted profile uses the named
/// project's default. Set isolation to true to require a worktree, or leave it unset to use the project's default.
/// An omitted MCP selection uses session defaults. An explicit list replaces that selection by default, or augments
/// the profile selection in <see cref="PluginSessionMcpServersMode.Augment"/> mode. Requested names must be selected by
/// the project or profile, contributed by the plugin or required by the brain. Core servers remain mounted.
/// </remarks>
public sealed record PluginSessionStartRequest(
    string? ProfileLabel = null,
    string? Prompt = null,
    string? WorkingDirectory = null,
    string? SessionName = null,
    string? ProjectId = null,
    string? Role = null,
    string? Model = null,
    string? Effort = null,
    IReadOnlyList<string>? McpServers = null,
    bool? IsolateInWorktree = null,
    string? DeskId = null)
{
    /// <summary>How the explicit <see cref="McpServers"/> list combines with the profile selection. Defaults to Replace.</summary>
    /// <remarks>Set <c>minHostVersion</c> to 0.196.0 when using Augment.</remarks>
    public PluginSessionMcpServersMode McpServersMode { get; init; }

    /// <summary>The brain the session loads, as <c>scheme:address@server</c> or <c>address@server</c>.</summary>
    /// <remarks>
    /// Set <c>minHostVersion</c> to 0.188.0. The host takes it only when exactly one registered memory source serves it
    /// and the project and profile name no other brain; otherwise the start is refused. That source's MCP server is
    /// then mounted as the brain server. Leave it null to use the project's or profile's brain.
    /// </remarks>
    public string? Brain { get; init; }

    /// <summary>The provider's own plugins this start loads, as the provider's plugin ids.</summary>
    /// <remarks>
    /// Set <c>minHostVersion</c> to 0.191.0. Null keeps the profile's plugins; an empty list loads none of them. A
    /// provider that does not declare the <c>plugins</c> option refuses the start with a reason. The Claude provider
    /// (0.42.0) takes <c>name@marketplace</c> ids and switches each other plugin enabled in the profile's
    /// <c>settings.json</c> off for this session, with its skills, hooks, commands and MCP servers. It writes no
    /// settings file and never enables a plugin the profile has off. The profile's own hooks, user skills outside a
    /// plugin, and plugins enabled only by project or managed settings stay as they are.
    /// </remarks>
    public IReadOnlyList<string>? ProviderPlugins { get; init; }

    /// <summary>A local project the session is told about without belonging to it.</summary>
    /// <remarks>
    /// Set <c>minHostVersion</c> to 0.191.0. The host adds that project's block (repositories, behaviour prompt and the
    /// instruction, memory, reference and information rows sessions reach) to the system prompt, and mounts the enabled
    /// MCP servers that serve its memory rows unless the project turned them off. An explicit
    /// <see cref="McpServers"/> list gets them added and checked like the names in it. The session takes no isolation,
    /// working folder, default profile or role, MCP choices or brain from the project, and none is derived from the
    /// working folder. An unknown id, or one named together with <c>ProjectId</c>, refuses the start. Null or empty
    /// changes nothing. It is not kept for a restore after a restart.
    /// </remarks>
    public string? InformationProjectId { get; init; }

    /// <summary>Whether the host can infer a project from the working directory when neither project ID is supplied. Defaults to true.</summary>
    public bool DeriveProject { get; init; } = true;
}

/// <summary>How a plugin-owned session applies an explicit MCP server list.</summary>
public enum PluginSessionMcpServersMode
{
    /// <summary>Replace the profile selection with the requested names.</summary>
    Replace,

    /// <summary>Keep the profile selection and add the requested names.</summary>
    Augment,
}

/// <summary>The session that started, or the host's refusal reason.</summary>
/// <remarks>PromptDelivered is null when there was no prompt. McpServers lists the selected servers until a connection report confirms which connected.</remarks>
public sealed record PluginSessionStartResult(
    bool Ok,
    string? PaneId,
    string? SessionName,
    string? ResolvedProfileLabel,
    bool? PromptDelivered,
    IReadOnlyList<string>? McpServers,
    string? Error,
    bool McpServersConfirmed = false);
