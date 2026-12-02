using System.Collections.Concurrent;
using System.Diagnostics;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Assistant;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Profiles;
using Cockpit.Core.Projects;
using Cockpit.Core.Sessions;
using Cockpit.Infrastructure.Plugins;
using Cockpit.Plugins.Abstractions.Projects;
using Microsoft.Extensions.Logging;
using RoleListResult = Cockpit.Core.Projects.RoleListResult;
using RoleSourceOutcome = Cockpit.Core.Projects.RoleSourceOutcome;

namespace Cockpit.Infrastructure.Sessions;

public sealed class SessionRoleResolver(
    IProjectMemorySourceRegistry? memorySources = null,
    IAssistantProfileStore? assistantProfiles = null,
    ILogger<SessionRoleResolver>? logger = null) : ISessionRoleCatalog, ISingletonService
{
    private static readonly TimeSpan ListBudget = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);
    private readonly ConcurrentDictionary<string, CachedRoles> _roleLists = new(StringComparer.Ordinal);

    public async Task<RoleListResult> ListAsync(Project? project, SessionProfile? profile, CancellationToken cancellationToken = default)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(ListBudget);
        CachedRoles? cached = null;
        try
        {
            var chosen = await _ChooseBrainAsync(project, profile, budget.Token).WaitAsync(budget.Token).ConfigureAwait(false);
            budget.Token.ThrowIfCancellationRequested();
            var key = ProjectMemoryRef.IsBrainReference(chosen) ? chosen ?? string.Empty : string.Empty;
            var sources = memorySources?.Sources ?? [];
            if (_roleLists.TryGetValue(key, out var entry) && entry.Sources.SequenceEqual(sources, ReferenceEqualityComparer.Instance))
            {
                cached = entry;
                if (Stopwatch.GetElapsedTime(entry.ReadAt) < CacheLifetime)
                {
                    return entry.Result;
                }
            }

            var brain = await _ResolveBrainAsync(chosen, sources, budget.Token).WaitAsync(budget.Token).ConfigureAwait(false);
            RoleListResult result = brain?.Source.ListRolesAsync is { } list
                ? await list(brain.Value, budget.Token).WaitAsync(budget.Token).ConfigureAwait(false)
                : new(RoleSourceOutcome.NoRoles, []);
            budget.Token.ThrowIfCancellationRequested();
            if (result.Outcome != RoleSourceOutcome.Unavailable)
            {
                result = result with { Roles = result.Roles.Where(role => !string.Equals(role.Name, "none", StringComparison.OrdinalIgnoreCase)).ToArray() };
                _roleLists[key] = new(sources, Stopwatch.GetTimestamp(), result);
                return result;
            }

            logger?.LogWarning("The role source reported that its role list is unavailable");
        }
        catch (OperationCanceledException exception) when (budget.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning(exception, "The role list timed out after {BudgetSeconds} seconds", ListBudget.TotalSeconds);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger?.LogWarning(exception, "The role list could not be loaded");
        }

        return new(RoleSourceOutcome.Unavailable, cached?.Result.Roles ?? []);
    }

    public async Task<BrainSource?> ResolveAsync(Project? project, SessionProfile? profile, CancellationToken cancellationToken)
    {
        var sources = memorySources?.Sources ?? [];
        var chosen = await _ChooseBrainAsync(project, profile, cancellationToken).ConfigureAwait(false);
        return await _ResolveBrainAsync(chosen, sources, cancellationToken).ConfigureAwait(false);
    }

    private async Task<string?> _ChooseBrainAsync(Project? project, SessionProfile? profile, CancellationToken cancellationToken)
    {
        var chosen = SessionStartDefaults.ResolveAssistant(project, profile);
        if (!ProjectMemoryRef.IsBrainReference(chosen) && assistantProfiles is not null)
        {
            chosen = (await assistantProfiles.LoadAsync(cancellationToken).ConfigureAwait(false)).Profile?.Assistant;
        }
        return chosen;
    }

    private static async Task<BrainSource?> _ResolveBrainAsync(
        string? chosen, IReadOnlyList<ProjectMemorySourceRegistration> sources, CancellationToken cancellationToken)
    {
        if (ProjectMemoryRef.IsBrainReference(chosen))
        {
            ProjectMemoryRef.TryParse(chosen, out var scheme, out var value);
            var owner = sources.OrderByDescending(source => string.Equals(source.Scheme, scheme, StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault(source => !string.IsNullOrWhiteSpace(source.BrainInstruction?.Invoke(value)));
            return owner is null ? null : new BrainSource(chosen ?? string.Empty, value, new[] { owner }.ToMemorySources()[0]);
        }

        var brains = new Dictionary<string, BrainSource>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            if (source.ListBrainsAsync is not { } list)
            {
                continue;
            }
            var result = await list(cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (result.Outcome != ProjectMemorySourceLocationsOutcome.Success)
            {
                throw new InvalidOperationException("The brain list is unavailable.");
            }
            foreach (var brain in result.Locations)
            {
                brains.TryAdd(brain.Value, new BrainSource($"{source.Scheme}:{brain.Value}", brain.Value, new[] { source }.ToMemorySources()[0]));
            }
        }
        return brains.Count == 1 ? brains.Values.Single() : null;
    }

    // AC-2442: the assistant start's own choice — the profile's explicit brain, or the automatic one only when its role loads.
    public async Task<BrainSource?> ResolveForAssistantAsync(CancellationToken cancellationToken)
    {
        var slot = assistantProfiles is null ? null : await assistantProfiles.LoadAsync(cancellationToken).ConfigureAwait(false);
        var sources = memorySources?.Sources ?? [];
        var chosen = SessionStartDefaults.ResolveAssistant(null, slot?.Profile);
        if (ProjectMemoryRef.IsBrainReference(chosen))
        {
            return await _ResolveBrainAsync(chosen, sources, cancellationToken).ConfigureAwait(false);
        }

        var role = slot?.AssistantRole?.Trim();
        if (string.IsNullOrEmpty(role) || string.Equals(role, "none", StringComparison.OrdinalIgnoreCase) || slot?.Profile is null)
        {
            return null;
        }
        var brain = await _ResolveBrainAsync(null, sources, cancellationToken).ConfigureAwait(false);
        if (brain?.Source.LoadRoleAsync is not { } load)
        {
            return null;
        }
        var loaded = await load(brain.Value, role, cancellationToken).ConfigureAwait(false);
        return loaded.Outcome == RoleSourceOutcome.Success && !string.IsNullOrWhiteSpace(loaded.Instructions) ? brain : null;
    }

    private sealed record CachedRoles(IReadOnlyList<ProjectMemorySourceRegistration> Sources, long ReadAt, RoleListResult Result);

    public sealed record BrainSource(string Reference, string Value, ProjectMemorySource Source);
}
