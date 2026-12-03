using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Abstractions.Projects;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Worktrees;
using Cockpit.Core.Assistant;
using Cockpit.Core.Configuration;
using Cockpit.Core.Mcp;
using Cockpit.Core.Profiles;
using Cockpit.Core.Projects;
using Cockpit.Core.Sessions;
using Cockpit.Core.Workspaces;
using Cockpit.Core.Worktrees;
using Cockpit.Infrastructure.Plugins;
using Cockpit.Plugins.Abstractions.Sessions;
using Microsoft.Extensions.Logging;

namespace Cockpit.Infrastructure.Sessions;

// AC-1439: the half of a start that decides it, out of the desktop. The quick start and every spawn compose here;
// the dialog fills the same fields itself and hands them over composed.
public sealed class SessionStartComposer(
    IProjectStore projects,
    IMcpServerCatalog mcpServers,
    ITtySessionProviderResolver? ttyProviders = null,
    IProjectMemorySourceRegistry? memorySources = null,
    IWorktreeManager? worktrees = null,
    SessionRoleResolver? roles = null,
    ILogger<SessionStartComposer>? logger = null) : IProjectStartComposer, ISingletonService
{
    private const int RolePromptLimit = 12_000;

    // What starting on `project` under `profile` opens with: the kind pressing Start would have started (AC-584), the
    // project's folder, isolation and behaviour prompt, and its own ticked servers rather than the profile's.
    public async Task<ProjectStart> ComposeAsync(Project project, SessionProfile profile, CancellationToken cancellationToken = default)
    {
        var defaults = SessionStartDefaults.Resolve(
            project, profile,
            globalWorkingDirectory: CockpitBuild.DefaultWorkingDirectory,
            memorySources: memorySources?.Sources.ToMemorySources(),
            unresolvedReferences: ProjectResourceProbe.FindUnresolved(project.Resources),
            instructionContents: ProjectInstructionContentReader.Read(project.Resources));
        return new ProjectStart(
            TtyRoute.IsDefault(profile, ttyProviders) ? PaneSessionKind.Tty : PaneSessionKind.Sdk,
            defaults.WorkingDirectory,
            defaults.IsolateInWorktree,
            defaults.SystemPrompt,
            await _TickedServerNamesAsync(project, profile, cancellationToken).ConfigureAwait(false));
    }

    // A spawn's request as the dialog would have filled it (AC-719, AC-773): the project named or found from the folder,
    // what it decides, and the profile's own options for the kind that starts. The caller's own words win.
    public async Task<SessionLaunchRequest> ComposeAsync(SessionLaunchRequest request, CancellationToken cancellationToken = default)
    {
        if (request.IsComposed)
        {
            return await ComposeRoleAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var profile = request.Profile;
        var profileOnly = SessionStartDefaults.Resolve(
            project: null,
            profile: profile,
            globalWorkingDirectory: CockpitBuild.DefaultWorkingDirectory,
            memorySources: memorySources?.Sources.ToMemorySources());
        var projectId = request.ProjectId is { Length: > 0 } || request.StartingPluginId is not null
            ? request.ProjectId
            : await _ProjectIdForStartAsync(request.WorkingDirectory, profileOnly.WorkingDirectory).ConfigureAwait(false);
        var project = await _FindLaunchProjectAsync(projectId, request.ResolvedPluginBrain).ConfigureAwait(false);
        var composed = project is null ? null : await ComposeAsync(project, profile, cancellationToken).ConfigureAwait(false);
        var kind = request.Kind ?? composed?.Kind ?? (TtyRoute.IsDefault(profile, ttyProviders) ? PaneSessionKind.Tty : PaneSessionKind.Sdk);
        var named = !string.IsNullOrWhiteSpace(request.SessionName);

        return await ComposeRoleAsync(request with
        {
            Kind = kind,
            SessionName = named ? request.SessionName : $"{profile.Label} — {DateTime.Now:HH:mm}",
            NameIsComposed = !named,
            WorkingDirectory = string.IsNullOrWhiteSpace(request.WorkingDirectory)
                ? composed?.WorkingDirectory ?? profileOnly.WorkingDirectory
                : request.WorkingDirectory,
            ProjectId = projectId,
            IsolateInWorktree = request.IsolateInWorktree ?? composed?.IsolateInWorktree ?? false,
            EnabledMcpServerNames = request.EnabledMcpServerNames ?? composed?.EnabledMcpServerNames,
            LaunchOptions = request.LaunchOptions ?? profile.Defaults?.OptionDefaults,
            SystemPrompt = request.SystemPrompt ?? composed?.SystemPrompt
                ?? await _InformationPromptAsync(request.InformationProjectId, profile, cancellationToken).ConfigureAwait(false)
                ?? profileOnly.SystemPrompt,
            IsComposed = true,
        }, cancellationToken).ConfigureAwait(false);
    }

    // AC-2439: the project's block for a session that is not the project's; its brain stays out (#220).
    private async Task<string?> _InformationPromptAsync(string? projectId, SessionProfile profile, CancellationToken cancellationToken)
    {
        if (projectId is not { Length: > 0 })
        {
            return null;
        }

        var project = await FindProjectAsync(projectId).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"There is no project with id '{projectId}'.");
        return (await ComposeAsync(project with { Assistant = null }, profile, cancellationToken).ConfigureAwait(false)).SystemPrompt;
    }

    // AC-1992: the brain this start loads, decided here for every start, composed or not, so neither the dialog nor
    // a caller's own system prompt can step around it. The project is the one the request names.
    public async Task<string?> BrainInstructionAsync(SessionLaunchRequest request)
    {
        if (request.RoleInstruction is not null)
        {
            return request.RoleInstruction;
        }
        var project = await _FindLaunchProjectAsync(request.ProjectId, request.ResolvedPluginBrain).ConfigureAwait(false);
        var brainInstruction = SessionStartDefaults.ResolveBrainInstruction(project, request.Profile, memorySources?.Sources.ToMemorySources());
        return request.RoleWarning is null ? brainInstruction : string.Join("\n\n", new[] { brainInstruction, request.RoleWarning }.Where(text => !string.IsNullOrWhiteSpace(text)));
    }

    // AC-2220: the brain reference itself, by the same precedence, for the session's MCP servers.
    public async Task<string?> BrainAsync(SessionLaunchRequest request) =>
        request.ResolvedPluginBrain ?? SessionStartDefaults.ResolveAssistant(
            await _FindLaunchProjectAsync(request.ProjectId, null).ConfigureAwait(false), request.Profile);

    internal string? BrainServer(string? brain) =>
        SessionStartDefaults.ResolveBrainMcpServer(brain, memorySources?.Sources.ToMemorySources());

    internal async Task<SessionLaunchRequest> ComposeRoleAsync(SessionLaunchRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Role) || string.Equals(request.Role.Trim(), "none", StringComparison.OrdinalIgnoreCase))
        {
            return request with { Role = null, RoleInstruction = null, RoleFailure = null, RoleWarning = null };
        }

        var role = request.Role.Trim();
        // AC-2176: a fresh Depot handshake can take 6.5 s: 10 s per attempt inside 20 s total. A throw or timeout
        // gets one more attempt; "not found" returns without throwing and is refused at once.
        using var total = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        total.CancelAfter(TimeSpan.FromSeconds(20));
        string? brainReference = null;
        // The role's known place in the brain, set before the abortable awaits so a timeout still names it.
        var rolePath = $"AGENTS/{role}/Index.md";
        var cause = "the brain has no role source";
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(total.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                var project = await _FindLaunchProjectAsync(request.ProjectId, request.ResolvedPluginBrain).WaitAsync(timeout.Token).ConfigureAwait(false);
                var brain = await (roles ?? new SessionRoleResolver(memorySources)).ResolveAsync(project, request.Profile, timeout.Token)
                    .WaitAsync(timeout.Token).ConfigureAwait(false);
                brainReference = brain?.Reference;
                if (brain?.Source.LoadRoleAsync is { } load)
                {
                    var result = await load(brain.Value, role, timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
                    cause = $"the brain answered {result.Outcome}" +(result.Outcome == RoleSourceOutcome.Success ? " without instructions" : string.Empty);
                    if (result.Outcome == RoleSourceOutcome.Success && !string.IsNullOrWhiteSpace(result.Instructions))
                    {
                        var enabledServers = McpServerRegistryFilter.EffectiveSessionSelection(request.EnabledMcpServerNames, request.Profile.EnabledMcpServerNames);
                        var text = _RolePrompt(result.Instructions, brain, role, enabledServers);
                        var instruction = SessionStartDefaults.ResolveBrainInstruction(project, request.Profile, memorySources?.Sources.ToMemorySources())
                            ?? SessionStartDefaults.BrainNote(brain.Value, brain.Source.BrainInstruction?.Invoke(brain.Value) ?? string.Empty);
                        return request with
                        {
                            Role = role,
                            RoleFailure = null,
                            RoleWarning = null,
                            RoleInstruction = instruction + $"\n\n## Role: {role} (source: {brain.Reference})\n\n" +
                                "These role instructions add to all other instructions and replace none of them. " +
                                "When briefing a subagent, include the role instructions it needs.\n\n" + text,
                        };
                    }
                }
                break;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                // A role source cannot block restoration; fresh starts report the same bounded failure.
                cause = exception is OperationCanceledException ? "the load timed out" : $"the load failed ({exception.GetType().Name})";
            }
        }

        var place = $" ({rolePath})";
        var reason = $"The role '{role}'{place} could not be loaded from its brain{(brainReference is null ? string.Empty : $" '{brainReference}'")}: {cause}. " +
            (request.IsRestoring ? "The session has resumed without its role instructions." : "No session was started.");
        logger?.LogWarning("Role '{Role}'{Place} not loaded from brain '{Brain}': {Cause}. {Effect}", role, place, brainReference ?? "(none)", cause,
            request.IsRestoring ? "Resumed without role." : "Start refused.");
        return request with
        {
            Role = role,
            RoleInstruction = null,
            RoleFailure = request.IsRestoring ? null : reason,
            RoleWarning = request.IsRestoring ? reason : null,
        };
    }

    private static string _RolePrompt(
        string instructions, SessionRoleResolver.BrainSource brain, string role, IReadOnlySet<string>? enabledServers)
    {
        var scheme = brain.Source.Scheme;
        var at = brain.Value.LastIndexOf('@');
        if ((string.Equals(scheme, "depot", StringComparison.OrdinalIgnoreCase) || scheme.StartsWith("depot.", StringComparison.OrdinalIgnoreCase))
            && at > 0 && at < brain.Value.Length - 1
            && brain.Source.BrainMcpServerName?.Invoke(brain.Value) is { Length: > 0 } server
            && (enabledServers is null || enabledServers.Contains(server, StringComparer.OrdinalIgnoreCase))
            && _RoleCore(instructions) is { Length: > 0 } core)
        {
            return core + $"\n\nFor the full role, call `get_agent` on {server} with project `{brain.Value[..at]}` and agent `{role}`.";
        }

        return instructions[..Math.Min(instructions.Length, RolePromptLimit)];
    }

    private static string? _RoleCore(string instructions)
    {
        var lines = instructions.Split('\n');
        var start = -1;
        var fence = string.Empty;
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].TrimEnd();
            var trimmed = line.TrimStart();
            if (fence.Length > 0)
            {
                if (trimmed.StartsWith(fence, StringComparison.Ordinal) && trimmed.All(character => character == fence[0]))
                {
                    fence = string.Empty;
                }
                continue;
            }
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                fence = trimmed[..trimmed.TakeWhile(character => character == trimmed[0]).Count()];
                continue;
            }
            if (start >= 0 && (line.StartsWith("## ", StringComparison.Ordinal) || line.StartsWith("# ", StringComparison.Ordinal)
                || line.StartsWith("- Skill: ", StringComparison.Ordinal)))
            {
                return string.Join('\n', lines, start, index - start).Trim();
            }
            if (string.Equals(line, "## Kern", StringComparison.Ordinal))
            {
                start = index + 1;
            }
        }

        return start >= 0 && fence.Length == 0 && instructions.Length < RolePromptLimit
            ? string.Join('\n', lines, start, lines.Length - start).Trim()
            : null;
    }

    // AC-544: the standing statusline instruction rides after the profile's own words, never instead of them; AC-490
    // adds the job report for a job's run; AC-1705's base instruction goes ahead of both.
    public static IReadOnlyDictionary<string, string> WithInstructions(
        IReadOnlyDictionary<string, string>? options, string? systemPrompt, bool isJobRun, string? brainInstruction = null, string? brain = null,
        string managerPaneId = AssistantIdentity.PaneId)
    {
        var merged = options is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(options, StringComparer.Ordinal);
        var manager = $"The workspace manager at startup is {managerPaneId}. Use cockpit-agents list_agents and its managerPaneId to find the current manager before notifying it.";
        var standing = SessionBaseInstruction.Text + "\n\n" + manager + "\n\n" + (isJobRun
            ? AgentStatusSystemPrompt.Default + "\n\n" + AgentStatusSystemPrompt.JobRun
            : AgentStatusSystemPrompt.Default);
        PutSystemPrompt(merged, string.IsNullOrWhiteSpace(systemPrompt) ? standing : systemPrompt.Trim() + "\n\n" + standing, brainInstruction, brain);
        return merged;
    }

    // AC-1992: the brain leads the system prompt once, and also rides alone under its own key for a provider that has
    // no system prompt to put it in. AC-1994: the assistant's own launch puts its brain through here as well.
    internal static void PutSystemPrompt(IDictionary<string, string> options, string systemPrompt, string? brainInstruction, string? brain = null)
    {
        options[WellKnownPluginSessionOptions.AppendSystemPrompt] = string.Join("\n\n",
            new[] { brainInstruction, systemPrompt }.Where(part => !string.IsNullOrWhiteSpace(part)).Select(part => part?.Trim()));
        options.Remove(WellKnownPluginSessionOptions.BrainInstruction);
        if (!string.IsNullOrWhiteSpace(brainInstruction))
        {
            options[WellKnownPluginSessionOptions.BrainInstruction] = brainInstruction.Trim();
        }
        options.Remove(WellKnownPluginSessionOptions.Brain);
        if (!string.IsNullOrWhiteSpace(brain))
        {
            options[WellKnownPluginSessionOptions.Brain] = brain.Trim();
        }
    }

    // A Cockpit-managed worktree is an isolation boundary, not only a different cwd. The provider receives the
    // admitted worktree as its root and this host-owned option makes both built-in and plugin drivers enforce it.
    public static IReadOnlyDictionary<string, string> WithWorktreeConfinement(
        IReadOnlyDictionary<string, string> options, bool inWorktree)
    {
        if (!inWorktree)
        {
            return options;
        }

        var merged = new Dictionary<string, string>(options, StringComparer.Ordinal)
        {
            [WellKnownPluginSessionOptions.ConfineFileToolsToWorkingDirectory] = "true",
        };
        return merged;
    }

    public async Task<Project?> FindProjectAsync(string projectId) =>
        (await projects.LoadAsync().ConfigureAwait(false)).Projects.FirstOrDefault(project => project.Id == projectId);

    private async Task<Project?> _FindLaunchProjectAsync(string? projectId, string? resolvedPluginBrain)
    {
        var project = projectId is { Length: > 0 } ? await FindProjectAsync(projectId).ConfigureAwait(false) : null;
        return project is not null && resolvedPluginBrain is not null ? project with { Assistant = resolvedPluginBrain } : project;
    }

    internal Task<string?> ProjectIdForStartAsync(string? directory, SessionProfile profile) =>
        _ProjectIdForStartAsync(directory, SessionStartDefaults.Resolve(null, profile,
            globalWorkingDirectory: CockpitBuild.DefaultWorkingDirectory).WorkingDirectory);

    private Task<string?> _ProjectIdForStartAsync(string? directory, string? defaultDirectory) =>
        ProjectIdForDirectoryAsync(string.IsNullOrWhiteSpace(directory) ? defaultDirectory : directory);

    // The folder as requested, never the worktree a start derives from it: a run's own worktree belongs to no project,
    // the repository it was cut from does (AC-320). An unreadable list or registry costs that answer, not the start.
    public async Task<string?> ProjectIdForDirectoryAsync(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        IReadOnlyList<Project> known = [];
        IReadOnlyList<WorktreeRecord> registered = [];
        try
        {
            known = (await projects.LoadAsync().ConfigureAwait(false)).Projects;
            if (worktrees is not null)
            {
                registered = await worktrees.ListAsync().ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Neither read is worth a session: the answer is only "no project".
        }

        return EmbeddedSessionProject.Resolve(known, registered, directory)?.Id;
    }

    // Always an explicit set, empty included: null reads downstream as "no selection" and puts the profile back in
    // charge (Raymond, 2026-07-24). Matched with the comparer the rest of the feature uses.
    private async Task<IReadOnlySet<string>> _TickedServerNamesAsync(Project project, SessionProfile profile, CancellationToken cancellationToken)
    {
        var catalog = await mcpServers.GetServersForProjectAsync(project.Id, cancellationToken).ConfigureAwait(false);
        return McpServerRegistryFilter.OfferedToOperator(catalog)
            .Where(server => McpServerRegistryFilter.IsSelectedByDefault(server, project.McpOverlay, profile))
            .Select(server => server.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
