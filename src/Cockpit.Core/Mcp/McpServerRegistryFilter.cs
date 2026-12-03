using Cockpit.Core.Profiles;
using Cockpit.Core.Projects;

namespace Cockpit.Core.Mcp;

// #44: applies the per-session MCP-server selection on top of the registry's own Enabled/Scope filtering. All three
// registry consumers (`McpToolProvider`, `PluginSessionDriverAdapter`, `PluginTtySessionProviderAdapter`) run through
// this first, so the per-session set is a pure narrowing, never a way to reach a server the registry itself disabled.
public static class McpServerRegistryFilter
{
    public const string ShellEndpointName = "cockpit-shell";

    public static bool UsesMinimalDefaults(SessionProfile? profile) =>
        profile?.Provider is SessionProvider.LmStudio or SessionProvider.Ollama or SessionProvider.Plugin;

    public static bool IsSelectedByDefault(McpServerConfig server, ProjectMcpOverlay? project, SessionProfile? profile)
    {
        if (project?.EnabledServerNames is not null || project is not null && !UsesMinimalDefaults(profile))
        {
            return project.IsSelectedByDefault(server);
        }

        if (project is not null && (server.ProjectLinked || project.AdditionalServers.Any(added =>
            string.Equals(added.Name, server.Name, StringComparison.OrdinalIgnoreCase))))
        {
            return project.IsSelectedByDefault(server);
        }

        if (profile?.EnabledMcpServerNames is { Count: > 0 } names)
        {
            return names.Contains(server.Name, StringComparer.OrdinalIgnoreCase);
        }

        return !UsesMinimalDefaults(profile) || ToolPrefixRules.StaysNative(server.Name);
    }

    public static IReadOnlySet<string>? EffectiveProviderSelection(IReadOnlySet<string>? sessionSelection, SessionProfile? profile) =>
        EffectiveSessionSelection(sessionSelection, profile?.EnabledMcpServerNames)
        ?? (UsesMinimalDefaults(profile) ? new ExactMcpServerSelection(
            [ToolPrefixRules.CodingEndpointName, ToolPrefixRules.CodingShellEndpointName]) : null);

    public static IReadOnlySet<string>? ForProviderLaunch(IReadOnlySet<string>? sessionSelection, SessionProfile? profile)
    {
        var selection = EffectiveProviderSelection(sessionSelection, profile);
        return UsesMinimalDefaults(profile) && selection is not null and not ExactMcpServerSelection
            ? new ExactMcpServerSelection(selection)
            : selection;
    }

    public static bool CanMountInDirectory(string serverName, string? workingDirectory) =>
        !string.IsNullOrWhiteSpace(workingDirectory)
        || (!ToolPrefixRules.StaysNative(serverName) && !string.Equals(serverName, ShellEndpointName, StringComparison.OrdinalIgnoreCase));

    // AC-204: drops enabled registry servers not named in `enabledServerNames`. `null` means no restriction;
    // `Internal` endpoints never fan out unnamed, and `AlwaysMounted` ones always pass through as cockpit
    // plumbing rather than an operator choice.
    public static IReadOnlyList<McpServerConfig> ApplySessionSelection(
        IReadOnlyList<McpServerConfig> registry,
        IReadOnlySet<string>? enabledServerNames) =>
        enabledServerNames is null
            ? [.. registry.Where(server => !server.Internal || server.AlwaysMounted)]
            : [.. registry.Where(server => server.AlwaysMounted || !server.Enabled || enabledServerNames.Contains(server.Name))];

    // The servers a picker may offer: enabled ones minus `Internal`/`AlwaysMounted` endpoints, which are not a
    // real choice (ticking either changes nothing, or is silently overruled). One rule instead of four pickers
    // (checklist, profile pre-selection, project editor, quick start) each answering it differently.
    public static IReadOnlyList<McpServerConfig> OfferedToOperator(IReadOnlyList<McpServerConfig> registry) =>
        [.. registry.Where(server => server.Enabled && !server.Internal && !server.AlwaysMounted)];

    // #44/AC-130: the explicit session selection, or else the profile's saved one, so a programmatic launch without
    // a New-session dialog still follows the profile. AC-2394 (Raymond, 27-11): an empty profile selection is no
    // preselection, so like null it means every server.
    public static IReadOnlySet<string>? EffectiveSessionSelection(
        IReadOnlySet<string>? sessionSelection,
        IReadOnlyList<string>? profileSelection) =>
        sessionSelection ?? (profileSelection is { Count: > 0 }
            ? new HashSet<string>(profileSelection, StringComparer.OrdinalIgnoreCase)
            : null);

    // A launcher checklist deliberately hides internal endpoints, but an explicitly configured management profile
    // must not lose one merely because the operator could not see a row for it. Only internal names already present
    // in the profile are carried; visible names remain governed by the launcher's checkboxes.
    public static IReadOnlySet<string>? WithInternalProfileServers(
        IReadOnlySet<string>? sessionSelection,
        IReadOnlySet<string>? profileSelection,
        IReadOnlyList<McpServerConfig> registry)
    {
        if (profileSelection is null)
        {
            return sessionSelection;
        }

        var internalNames = registry
            .Where(server => server.Internal && profileSelection.Contains(server.Name))
            .Select(server => server.Name)
            .ToList();
        if (internalNames.Count == 0)
        {
            return sessionSelection;
        }

        var result = sessionSelection is null
            ? new HashSet<string>(OfferedToOperator(registry).Select(server => server.Name), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(sessionSelection, StringComparer.OrdinalIgnoreCase);
        result.UnionWith(internalNames);
        return result;
    }

    // AC-869: folds auto-mount names into `selection` before ApplySessionSelection narrows the registry. A
    // null selection is materialized into the no-selection fan-out (OfferedToOperator) plus those names —
    // the same trick AssistantSessionHost.McpSelection uses for its own two servers.
    public static IReadOnlySet<string>? WithAutoMountedServers(
        IReadOnlySet<string>? selection,
        IReadOnlyList<McpServerConfig> registry,
        IReadOnlyCollection<string> autoMountedServerNames)
    {
        if (selection is ExactMcpServerSelection || autoMountedServerNames.Count == 0)
        {
            return selection;
        }

        var result = selection is null
            ? new HashSet<string>(OfferedToOperator(registry).Select(server => server.Name), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(selection, StringComparer.OrdinalIgnoreCase);
        result.UnionWith(autoMountedServerNames);
        return result;
    }
}
