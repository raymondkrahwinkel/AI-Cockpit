using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Cockpit.Core.Abstractions.Agents;
using Cockpit.Core.Abstractions.Assistant;
using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Abstractions.Profiles;
using Cockpit.Core.Abstractions.Projects;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Abstractions.WorkingPaths;
using Cockpit.Core.Abstractions.Worktrees;
using Cockpit.Core.Assistant;
using Cockpit.Core.Mcp;
using Cockpit.Core.ModelIntelligence;
using Cockpit.Core.Projects;
using Cockpit.Core.Startup;
using Cockpit.Infrastructure.Assistant;
using Cockpit.Infrastructure.Backup;
using Cockpit.Infrastructure.Consent;
using Cockpit.Infrastructure.HeavyRuns;
using Cockpit.Infrastructure.Images;
using Cockpit.Infrastructure.ManagedCli;
using Cockpit.Infrastructure.Mentions;
using Cockpit.Infrastructure.Mcp;
using Cockpit.Infrastructure.Projects;
using Cockpit.Infrastructure.Sessions;
using Cockpit.Infrastructure.Sessions.Tty;
using Cockpit.Infrastructure.Vault;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.Backup;
using Cockpit.Plugins.Abstractions.Capabilities;
using Cockpit.Plugins.Abstractions.Channels;
using Cockpit.Plugins.Abstractions.Consent;
using Cockpit.Plugins.Abstractions.Health;
using Cockpit.Plugins.Abstractions.HeavyRuns;
using Cockpit.Plugins.Abstractions.ManagedCli;
using Cockpit.Plugins.Abstractions.Mcp;
using Cockpit.Plugins.Abstractions.Mentions;
using Cockpit.Plugins.Abstractions.Notifications;
using Cockpit.Plugins.Abstractions.Profiles;
using Cockpit.Plugins.Abstractions.Projects;
using Cockpit.Plugins.Abstractions.Sessions;
using Cockpit.Plugins.Abstractions.Settings;
using Cockpit.Plugins.Abstractions.StatusBar;
using Cockpit.Plugins.Abstractions.TimeTracking;
using Cockpit.Plugins.Abstractions.Tracking;
using Cockpit.Plugins.Abstractions.Vault;
using Cockpit.Plugins.Abstractions.Workflows;
using Cockpit.Plugins.Abstractions.Workspaces;

namespace Cockpit.Infrastructure.Plugins;

// AC-1392: the `ICockpitHost` a plugin's backend part receives, scoped by `pluginId`, with no window behind it.
// Sessions are reached through ISessionRegistry/ISessionLauncher, which marshal for themselves. The window members
// are no-ops that say so once per plugin; the desktop's DesktopPluginHost overrides them until F2.14 (AC-1369).
internal class PluginBackendHost(
    string pluginId,
    string pluginName,
    IServiceProvider services,
    IPluginStorage storage,
    ICockpitSessionObserver sessions,
    ICockpitActions actions,
    PluginDiagnostics diagnostics,
    Type? ownPluginType = null,
    IPluginCache? cache = null,
    IReadOnlyList<string>? capabilities = null,
    PluginRuntime? runtime = null) : ICockpitHost
{
    // AC-2024: every Add* records its undo here, only after the registry accepted it: a refused id is another plugin's.
    public PluginRuntime Runtime { get; } = _WithChannel(runtime ?? new PluginRuntime(pluginId), services);

    private static PluginRuntime _WithChannel(PluginRuntime runtime, IServiceProvider services)
    {
        runtime.Add(() => services.GetService<PluginChannelHub>()?.Remove(runtime.PluginId));
        return runtime;
    }

    // Without a cache file behind it — a test host — the plugin still gets a cache, one that lives as long as
    // this host does. `Cache` is never null (AC-1294).
    private readonly IPluginCache _cache = cache ?? new InMemoryPluginCache();

    // This plugin's open channels, keyed by the id it named them (AC-1023). Kept so re-opening one replaces it
    // rather than leaving a second gateway subscribed to the same transcript, doubling every relayed row.
    private readonly Dictionary<string, IAssistantChannelGateway> _assistantChannels = new(StringComparer.Ordinal);

    private int _saidWindowless;

    // The plugin's folder id and manifest name, for a derived host's own registrations and log lines.
    protected string PluginId => pluginId;

    protected string PluginName => pluginName;

    public IServiceProvider Services => services;

    // AC-1724: scoped to this plugin, so a prompt into a session is asked about under this plugin's own name.
    public ICockpitActions Actions { get; } = new PluginScopedActions(pluginId, pluginName, actions, services);

    public IPluginStorage Storage => storage;

    public virtual bool IsHeadless => true;

    // AC-1730: the operator's own time is handed only to a plugin whose consented manifest asks for it; any other
    // plugin gets a refusal that names the missing capability, never an empty log.
    public ICockpitTimeEntries TimeEntries => (capabilities ?? []).Contains(CapabilityCatalog.TimeEntries)
        ? services.GetRequiredService<ICockpitTimeEntries>()
        : throw new UnauthorizedAccessException(
            $"Plugin '{pluginId}' needs the capability '{CapabilityCatalog.TimeEntries}' in its plugin.json to use the operator's time entries.");

    // AC-1720: every session's timeline and spend, the same way.
    public ICockpitTimelineReader Timeline => (capabilities ?? []).Contains(CapabilityCatalog.TimelineReadAll)
        ? services.GetRequiredService<ICockpitTimelineReader>()
        : throw new UnauthorizedAccessException(
            $"Plugin '{pluginId}' needs the capability '{CapabilityCatalog.TimelineReadAll}' in its plugin.json to read the timeline of every session.");

    public IPluginCache Cache => _cache;

    // AC-1389: this plugin's slice of the backend's channel hub, which the UI part's CockpitUiHost reaches by the same id.
    public IPluginBackendChannel Channel => services.GetRequiredService<PluginChannelHub>().For(pluginId);

    public IDisposable AddFileSource(Cockpit.Plugins.Abstractions.Files.IFileSourceProvider provider)
    {
        var registration = Files.FileSourceChannel.Register(Channel, provider, _Logger());
        Runtime.Add(registration);
        return registration;
    }

    public IDisposable AddPluginStoreSource(Cockpit.Plugins.Abstractions.Plugins.IPluginStoreSourceProvider provider)
    {
        var registration = services.GetRequiredService<PluginStoreSources>().Add(provider);
        Runtime.Add(registration);
        return registration;
    }

    public ICockpitSessionObserver Sessions => sessions;

    public IOperatorActionService? OperatorActions => services.GetService<OperatorActionService>();

    public IOperatorPhoneNotifications? OperatorPhoneNotifications => services.GetService<OperatorPhoneNotifications>();

    public IOperatorActionTransport? OperatorTransport => pluginId == "depot"
        ? services.GetService<OperatorActionService>() is { } service ? new _OperatorTransport(service) : null
        : null;

    private sealed class _OperatorTransport(OperatorActionService service) : IOperatorActionTransport
    {
        public IOperatorActionChannel OpenChannel() => service.OpenChannel();
        public IOperatorActionChannel OpenChannel(string deviceId) => service.OpenChannel(deviceId);
    }

    // AC-128: the transport-verified pane behind the current in-process MCP call, read from the ambient request
    // context the auth middleware set. A plugin's own MCP tool keys on this so it acts on the calling session, not a
    // session id the agent named. Null off the verified path (no MCP call in flight).
    public string? CurrentMcpCallerPaneId => McpRequestContext.CurrentPaneId;

    // AC-1685: the same verified caller with its kind, so an owner-only tool can tell the assistant from a session.
    public McpCaller? CurrentMcpCaller => McpRequestContext.CurrentCaller;

    // The legacy typed Claude profile's own models and effort levels, which only the desktop's option catalog holds.
    protected virtual IReadOnlyList<string> LegacyClaudeModels => [];

    protected virtual IReadOnlyList<string> LegacyClaudeEfforts => [];

    // The one hop the assistant's gateway needs: none here, the desktop's goes through its UI thread (AC-1379).
    protected virtual IAssistantSessionHost AssistantHostFor(IAssistantSessionHost host) => host;

    public virtual void AddSupervisedActivityProvider(ISupervisedActivitySource source) =>
        _NoWindow(nameof(AddSupervisedActivityProvider));

    // AC-1549: several buttons; a host without a window logs it as the one-button toast it would have been.
    public virtual void ShowToast(string message, PluginToastSeverity severity, IReadOnlyList<PluginToastAction> actions, bool sticky) =>
        ShowToast(message, severity, actions.FirstOrDefault()?.Label, actions.FirstOrDefault()?.OnInvoke);

    // A toast with nobody to read it still says something, so it goes to the log at its own severity.
    public virtual void ShowToast(string message, PluginToastSeverity severity = PluginToastSeverity.Information, string? actionLabel = null, Action? onAction = null) =>
        _Logger()?.Log(
            severity switch
            {
                PluginToastSeverity.Error => LogLevel.Error,
                PluginToastSeverity.Warning => LogLevel.Warning,
                _ => LogLevel.Information,
            },
            "Plugin {PluginId}: {Message}",
            pluginId,
            message);

    // AC-1544: every plugin's host reads the one registry, so a plugin reaches channels another plugin opened.
    public IReadOnlyList<OperatorMessageChannelInfo> OperatorMessageChannels =>
        services.GetService<OperatorMessageRegistry>()?.Channels ?? [];

    public Task<OperatorMessageResult> SendOperatorMessageAsync(
        string channelId,
        string targetId,
        OperatorMessage message,
        Func<OperatorMessageAnswer, Task>? onAnswer = null,
        CancellationToken cancellationToken = default) =>
        services.GetService<OperatorMessageRegistry>() is { } registry
            ? registry.SendAsync(channelId, targetId, message, onAnswer, cancellationToken)
            : Task.FromResult(OperatorMessageResult.Failed("This cockpit cannot send a message through a channel."));

    public IAssistantChannelGateway? OpenAssistantChannel(AssistantChannelContribution contribution)
    {
        ArgumentNullException.ThrowIfNull(contribution);

        // GetService, not GetRequiredService: a host built without an assistant (tests, a headless run) has no
        // channel to offer, which the contract says is a null rather than a throw.
        if (services.GetService<IAssistantSessionHost>() is not { } assistantHost)
        {
            return null;
        }

        if (_assistantChannels.Remove(contribution.Id, out var previous))
        {
            previous.Dispose();
        }

        var gateway = new AssistantChannelGateway(
            contribution,
            AssistantHostFor(assistantHost),
            services.GetRequiredService<IConsentBroker>(),
            services.GetRequiredService<ILogger<AssistantChannelGateway>>(),
            services.GetService<OperatorMessageRegistry>());
        _assistantChannels[contribution.Id] = gateway;
        Runtime.Add(() =>
        {
            if (_assistantChannels.Remove(contribution.Id, out var open))
            {
                open.Dispose();
            }
        });

        return gateway;
    }

    public Task<ConsentDecision> RequestConsentAsync(ConsentRequest request) =>
        RequestConsentAsync(request, CancellationToken.None);

    public Task<ConsentDecision> RequestConsentAsync(ConsentRequest request, CancellationToken cancellationToken) =>
        // The plugin's identity is stamped here, not taken from the request — a plugin cannot ask under another's name.
        services.GetRequiredService<IConsentBroker>()
            .RequestConsentAsync(request with { Source = request.Source with { PluginId = pluginId } }, cancellationToken);

    public void AddProjectField(ProjectFieldRegistration registration)
    {
        // Refused means another plugin already registered this key. That is the agreed case, not a mistake — the
        // GitHub Issues and Pull Requests plugins both offer "which repository" so either one alone still shows the
        // field — so this is logged at debug level, unlike the widget/workspace clashes.
        var registry = services.GetRequiredService<IProjectFieldRegistry>();
        if (registry.Register(registration))
        {
            Runtime.Add(() => registry.Remove(registration.Key));
        }
        else
        {
            _Logger()?.LogDebug("Project field '{ProjectFieldKey}' is already contributed; this registration is ignored", registration.Key);
        }
    }

    public IReadOnlyList<ProjectFieldRegistration> ProjectFields =>
        services.GetRequiredService<IProjectFieldRegistry>().Fields;

    public void ClaimProjectOwnership(ProjectOwnershipRegistration registration)
    {
        // Refused means another plugin already claims this project. That is the agreed case, not a mistake — the
        // same reason AddProjectField logs at debug level rather than warning.
        var registry = services.GetRequiredService<IProjectOwnershipRegistry>();
        if (registry.Register(registration))
        {
            Runtime.Add(() => registry.Remove(registration));
        }
        else
        {
            _Logger()?.LogDebug(
                "Project '{ProjectId}' ownership is already claimed by another plugin; this registration is ignored",
                registration.ProjectId);
        }
    }

    public IReadOnlyDictionary<HostProjectField, ProjectFieldOwnership?>? GetProjectFieldOwnership(string projectId) =>
        services.GetRequiredService<IProjectOwnershipRegistry>().Resolve(projectId);

    public void AddProjectMemorySource(ProjectMemorySourceRegistration registration)
    {
        // Refused means another plugin already contributes this scheme — agreement, not a clash, the same reason
        // AddProjectField logs at debug rather than warning.
        var registry = services.GetRequiredService<IProjectMemorySourceRegistry>();
        if (registry.Register(registration))
        {
            Runtime.Add(() => registry.Remove(registration.Scheme));
        }
        else
        {
            _Logger()?.LogDebug("Memory source '{MemorySourceScheme}' is already contributed; this registration is ignored", registration.Scheme);
        }
    }

    public void RemoveProjectMemorySource(string scheme) =>
        services.GetRequiredService<IProjectMemorySourceRegistry>().Remove(scheme);

    public IReadOnlyList<ProjectMemorySourceRegistration> ProjectMemorySources =>
        services.GetRequiredService<IProjectMemorySourceRegistry>().Sources;

    public async Task<int> RewriteProjectReferencesAsync(string scheme, Func<string, string?> rewrite, CancellationToken cancellationToken = default)
    {
        var editor = services.GetRequiredService<IProjectEditor>();
        var changed = 0;
        foreach (var project in (await services.GetRequiredService<IProjectStore>().LoadAsync(cancellationToken)).Projects)
        {
            var resources = new List<ProjectResource>(project.Resources.Count);
            var rewritten = 0;
            foreach (var resource in project.Resources)
            {
                var replacement = ProjectMemoryRef.TryParse(resource.Reference, out var found, out var value)
                    && string.Equals(found, scheme, StringComparison.OrdinalIgnoreCase)
                    && rewrite(value) is { Length: > 0 } next && next != value
                        ? resource with { Reference = $"{found}:{next}" }
                        : resource;
                rewritten += ReferenceEquals(replacement, resource) ? 0 : 1;
                resources.Add(replacement);
            }

            if (rewritten > 0 && await editor.UpdateStoredProjectAsync(project with { Resources = resources }) is not null)
            {
                changed += rewritten;
            }
        }

        if (changed > 0 && services.GetService<IProjectCatalog>() is { } catalog)
        {
            _ = catalog.RefreshSharedProjectsAsync(CancellationToken.None);
        }

        return changed;
    }

    public void AddProjectMemorySourceFamily(ProjectMemorySourceFamily family)
    {
        // Refused means another plugin already declared this key — agreement, not a clash, the same reason
        // AddProjectMemorySource logs at debug rather than warning.
        var registry = services.GetRequiredService<IProjectMemorySourceRegistry>();
        if (registry.RegisterFamily(family))
        {
            Runtime.Add(() => registry.RemoveFamily(family.Key));
        }
        else
        {
            _Logger()?.LogDebug("Memory source family '{MemorySourceFamilyKey}' is already declared; this registration is ignored", family.Key);
        }
    }

    public void AddSharedProjectSource(ISharedProjectSource source)
    {
        // Refused means another plugin already contributes this key — agreement, not a clash, the same reason
        // AddProjectMemorySource logs at debug rather than warning.
        var registry = services.GetRequiredService<ISharedProjectSourceRegistry>();
        if (registry.Register(source))
        {
            Runtime.Add(() => registry.Remove(source.Key));
        }
        else
        {
            _Logger()?.LogDebug("Shared-project source '{SharedProjectSourceKey}' is already contributed; this registration is ignored", source.Key);
        }
    }

    public void RemoveSharedProjectSource(string key) =>
        services.GetRequiredService<ISharedProjectSourceRegistry>().Remove(key);

    public IReadOnlyList<ISharedProjectSource> SharedProjectSources =>
        services.GetRequiredService<ISharedProjectSourceRegistry>().Sources;

    public void AddMentionSource(IPluginMentionSource source)
    {
        var sources = services.GetRequiredService<PluginMentionSources>();
        if (sources.Register(source))
        {
            Runtime.Add(() => sources.Remove(source.Key));
        }
        else
        {
            _Logger()?.LogDebug("Mention source '{MentionSourceKey}' is already contributed; this registration is ignored", source.Key);
        }
    }

    public void RemoveMentionSource(string key) => services.GetRequiredService<PluginMentionSources>().Remove(key);

    public void AddHealthSection(IPluginHealthSection section)
    {
        var sections = services.GetRequiredService<PluginHealthSections>();
        if (sections.Add(pluginId, section))
        {
            Runtime.Add(() => sections.Remove(section));
        }
    }

    public void AddSettingsCarrier(SettingsCarrierRegistration registration)
    {
        _RegisterSignInStanding();
        var carriers = services.GetRequiredService<SettingsCarriers>();
        if (carriers.Add(pluginId, registration))
        {
            Runtime.Add(() => carriers.Remove(registration.Id));
        }
    }

    public void AddBackupTarget(IBackupTarget target)
    {
        _RegisterSignInStanding();
        var targets = services.GetRequiredService<BackupTargets>();
        if (targets.Add(pluginId, target))
        {
            Runtime.Add(() => targets.Remove(target.Id));
        }
    }

    // AC-1663: lets a background job of this plugin ask whether the plugin waits for a sign-in.
    private void _RegisterSignInStanding()
    {
        if (services.GetService<PluginSignInStanding>() is { } standing)
        {
            standing.Register(pluginId, _WaitsForSignInAsync);
            Runtime.Add(() => standing.Remove(pluginId));
        }
    }

    // True when one of this plugin's own OAuth servers has no usable sign-in; the host names that itself, once (AC-1517).
    private async Task<bool> _WaitsForSignInAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<IMcpOAuthCoordinator>() is not { } coordinator)
        {
            return false;
        }

        foreach (var server in _OwnMcpServerContributions().Where(server => server.Auth == McpServerAuth.OAuth))
        {
            if (await coordinator.GetStateAsync(server, cancellationToken).ConfigureAwait(false) == McpAuthState.AuthorizationRequired)
            {
                return true;
            }
        }

        return false;
    }

    public void RemoveBackupTarget(string id) =>
        services.GetRequiredService<BackupTargets>().Remove(id);

    // Kept for the host's lifetime so later startup-step registrations also run immediately after live activation.
    internal bool IsLiveActivation { get; set; }

    public void AddStartupStep(string label, Func<CancellationToken, Task> run)
    {
        var sequence = services.GetService<StartupSequence>();
        if (sequence is null)
        {
            return;
        }

        var step = sequence.AddPlugin(label, run);
        Runtime.Add(() => sequence.Remove(step));
        if (IsLiveActivation)
        {
            _ = _RunStartupStepAsync(sequence, step, label);
        }
    }

    private async Task _RunStartupStepAsync(StartupSequence sequence, StartupStep step, string label)
    {
        try
        {
            await sequence.RetryAsync(step).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _Logger()?.LogWarning(exception, "Plugin {PluginId}'s startup step '{Label}' could not run.", pluginId, label);
        }
    }

    public async Task<string?> GetProjectFieldValueAsync(string key, string? paneId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key) || await _ProjectOfAsync(paneId, cancellationToken) is not { } projectId)
        {
            return null;
        }

        var projects = await services.GetRequiredService<IProjectStore>().LoadAsync(cancellationToken);
        return projects.Find(projectId)?.LinkedAs(key);
    }

    public async Task<IReadOnlyList<string>> GetProjectFieldValuesAsync(string key, string? paneId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(key) || await _ProjectOfAsync(paneId, cancellationToken) is not { } projectId)
        {
            return [];
        }

        var projects = await services.GetRequiredService<IProjectStore>().LoadAsync(cancellationToken);
        return projects.Find(projectId)?.LinkedAsAll(key) ?? [];
    }

    public async Task<IReadOnlyList<ProjectMemoryRow>> GetProjectMemoryRowsAsync(string? paneId, CancellationToken cancellationToken) =>
        await _ProjectOfAsync(paneId, cancellationToken) is { } projectId
            ? await _MemoryRowsAsync(projectId, cancellationToken)
            : [];

    public async Task<IReadOnlyList<ProjectMemoryRow>?> GetMemoryRowsOfProjectAsync(string projectId, CancellationToken cancellationToken) =>
        await _MemoryRowsAsync(projectId, cancellationToken);

    private async Task<IReadOnlyList<ProjectMemoryRow>> _MemoryRowsAsync(string projectId, CancellationToken cancellationToken)
    {
        var projects = await services.GetRequiredService<IProjectStore>().LoadAsync(cancellationToken);
        var resources = projects.Find(projectId)?.Resources ?? [];
        return [.. resources
            .Where(resource => resource.Role == ProjectResourceRole.Memory)
            .Select(resource => new ProjectMemoryRow(resource.Reference, resource.Label, resource.ReachesSessions))];
    }

    // AC-1737: every project, the folderless ones too, as list_projects answers it.
    public async Task<IReadOnlyList<PluginProjectInfo>> GetProjectsAsync()
    {
        var projects = await services.GetRequiredService<IProjectStore>().LoadAsync().ConfigureAwait(false);
        return [.. projects.Projects.Select(project => new PluginProjectInfo(project.Id, project.Name)
        {
            SourceDirectory = project.SourceDirectory,
            Repositories = [.. project.SourceDirectories.Select(repository => new PluginProjectRepository(repository.Path, repository.Label))],
            Links = _ProjectLinks(project),
        })];
    }

    private static IReadOnlyList<PluginProjectLink> _ProjectLinks(Project project)
    {
        var depotIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var links = new List<PluginProjectLink>();
        links.AddRange(project.LinkedAsAll(Project.YouTrackProjectKey).Select(id => new PluginProjectLink("youtrack", id)));
        links.AddRange(project.LinkedAsAll("github.repository").Select(id => new PluginProjectLink("github", id)));

        // Shared bindings carry an authority before the project id; memory resources use the id directly.
        if (project.SharedSourceKey is { } key && key.StartsWith("depot:", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate("https://" + key["depot:".Length..], UriKind.Absolute, out var binding)
            && binding.HostNameType != UriHostNameType.Unknown && binding.UserInfo.Length == 0
            && binding.Query.Length == 0 && binding.Fragment.Length == 0
            && _IsDepotProjectId(binding.AbsolutePath[1..]))
        {
            var id = binding.AbsolutePath[1..];
            depotIds.Add(id);
            links.Add(new("depot", id));
        }

        foreach (var resource in project.Resources.Where(resource => resource.Role == ProjectResourceRole.Memory))
        {
            var separator = resource.Reference.IndexOf(':');
            if (separator < 0)
            {
                continue;
            }

            var scheme = resource.Reference[..separator];
            var id = resource.Reference[(separator + 1)..];
            if ((scheme.Equals("depot", StringComparison.OrdinalIgnoreCase)
                    || (scheme.StartsWith("depot.", StringComparison.OrdinalIgnoreCase) && _IsDepotSlug(scheme["depot.".Length..])))
                && _IsDepotProjectId(id) && depotIds.Add(id))
            {
                links.Add(new("depot", id));
            }
        }

        return links;
    }

    private static bool _IsDepotProjectId(string value) => value.Split('/', 2).All(_IsDepotSlug);

    private static bool _IsDepotSlug(string value) =>
        value.Length > 0 && char.IsLetterOrDigit(value[0])
        && value.All(character => char.IsLetterOrDigit(character) || character is '-' or '_');

    public Task<string?> GetSessionProjectIdAsync(string paneId, CancellationToken cancellationToken) =>
        _ProjectOfAsync(paneId, cancellationToken);

    // No pane named means no project: the backend has no selected session. Which project a pane belongs to is one
    // question with one answer (AC-320); a host without that resolver asks the pane's own handle.
    private async Task<string?> _ProjectOfAsync(string? paneId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(paneId))
        {
            return null;
        }

        var projectId = services.GetService<ISessionProjectResolver>() is { } resolver
            ? await resolver.ProjectIdOfAsync(paneId, cancellationToken)
            : services.GetService<ISessionRegistry>()?.Find(paneId)?.ProjectId;
        return string.IsNullOrEmpty(projectId) ? null : projectId;
    }

    public void AddTrackerProvider(ITrackerProvider provider)
    {
        // First registration for a tracker id wins; a later one is logged and ignored rather than added beside it.
        var registry = services.GetRequiredService<ITrackerProviderRegistry>();
        if (registry.Register(provider))
        {
            Runtime.Add(() => registry.Unregister(provider));
        }
        else
        {
            _Logger()?.LogWarning("Tracker '{TrackerId}' is already contributed by another plugin; this registration is ignored", provider.TrackerId);
        }
    }

    public IReadOnlyList<ITrackerProvider> TrackerProviders =>
        services.GetRequiredService<ITrackerProviderRegistry>().Providers;

    public event EventHandler? TrackerProvidersChanged
    {
        add => services.GetRequiredService<ITrackerProviderRegistry>().Changed += value;
        remove => services.GetRequiredService<ITrackerProviderRegistry>().Changed -= value;
    }

    public void AddSessionResourceProvider(ISessionResourceProvider provider)
    {
        // Refused means this exact provider is already registered — a plugin whose Initialize ran twice, not two
        // plugins clashing. Nothing is lost by ignoring it, so this is a debug line rather than a warning.
        var registry = services.GetRequiredService<ISessionResourceProviderRegistry>();
        if (registry.Register(provider))
        {
            Runtime.Add(() => registry.Unregister(provider));
        }
        else
        {
            _Logger()?.LogDebug("Session-resource provider {Provider} is already registered; this registration is ignored", provider.GetType().Name);
        }
    }

    public IReadOnlyList<ISessionResourceProvider> SessionResourceProviders =>
        services.GetRequiredService<ISessionResourceProviderRegistry>().Providers;

    public IVaultProviderContext AddVaultProvider(IVaultProvider provider)
    {
        var hub = services.GetService<VaultHub>();
        if (hub?.Register(pluginId, provider) is not { } context)
        {
            _Logger()?.LogWarning("Vault provider '{ProviderId}' is already registered or this host has no vault; this registration is ignored", provider.Id);
            return UnavailableVaultProviderContext.Instance;
        }

        Runtime.Add(() => hub.Unregister(provider));
        return context;
    }

    public void AddWorkflowStep(IWorkflowStep step)
    {
        var registry = services.GetRequiredService<IWorkflowStepRegistry>();
        registry.Register(step);
        Runtime.Add(() => registry.Unregister(step));
    }

    public IReadOnlyList<IWorkflowStep> WorkflowSteps =>
        services.GetRequiredService<IWorkflowStepRegistry>().Steps;

    public event EventHandler? WorkflowStepsChanged
    {
        add => services.GetRequiredService<IWorkflowStepRegistry>().Changed += value;
        remove => services.GetRequiredService<IWorkflowStepRegistry>().Changed -= value;
    }

    // The contributing plugin's own name is the heading a template is filed under, unless it says otherwise: that is
    // where an operator looks for "the YouTrack one".
    public void AddWorkflowTemplate(WorkflowTemplate template)
    {
        var registry = services.GetRequiredService<IWorkflowTemplateRegistry>();
        var filed = template with { Category = template.Category ?? pluginName };
        registry.Register(filed);
        Runtime.Add(() => registry.Unregister(filed));
    }

    public IReadOnlyList<WorkflowTemplate> WorkflowTemplates =>
        services.GetRequiredService<IWorkflowTemplateRegistry>().Templates;

    public void RaiseWorkflowTrigger(string typeId, IReadOnlyDictionary<string, string> data) =>
        services.GetRequiredService<IWorkflowStepRegistry>().Raise(typeId, data);

    public event EventHandler<WorkflowTriggerFired>? WorkflowTriggerRaised
    {
        add => services.GetRequiredService<IWorkflowStepRegistry>().Fired += value;
        remove => services.GetRequiredService<IWorkflowStepRegistry>().Fired -= value;
    }

    // The caller's id is stamped here from this host's own pluginId, never taken from the caller — a plugin cannot
    // register a handler as, or send an intent under, another plugin's name (same rule as RequestConsentAsync).
    public void RegisterIntentHandler(string action, Func<PluginIntent, Task<IReadOnlyDictionary<string, string>>> handler)
    {
        var registry = services.GetRequiredService<IPluginIntentRegistry>();
        registry.Register(pluginId, action, handler);
        Runtime.Add(() => registry.Unregister(pluginId, action));
    }

    public Task<IReadOnlyDictionary<string, string>?> SendIntent(string targetPluginId, string action, IReadOnlyDictionary<string, string> data) =>
        services.GetRequiredService<IPluginIntentRegistry>()
            .Dispatch(new PluginIntent(pluginId, targetPluginId, action, data));

    public bool CanSendIntent(string targetPluginId, string action) =>
        services.GetRequiredService<IPluginIntentRegistry>().HasHandler(targetPluginId, action);

    // The loaded plugins by their host-stamped FolderId (the same id stamped on intents and template registrations) and
    // their manifest name, so a plugin can show a readable name for another plugin's id. GetService, not required: the
    // manager is absent in some hosting/test paths, in which case there is simply nothing to attribute.
    public IReadOnlyList<PluginMetadata> InstalledPlugins =>
        services.GetService<PluginManager>() is { } manager
            ? [.. manager.Loaded.Select(plugin => new PluginMetadata(
                plugin.FolderId,
                plugin.Manifest.Name,
                plugin.Manifest.Version,
                plugin.Manifest.Author,
                plugin.Manifest.Description))]
            : [];

    // The owner id is stamped here from this host's own pluginId, never taken from the caller — a plugin cannot
    // register a template under another plugin's name (same rule as RegisterIntentHandler above).
    public void RegisterAutopilotTemplate(PluginAutopilotTemplate template)
    {
        var registry = services.GetRequiredService<IAutopilotTemplateRegistry>();
        registry.Register(pluginId, template);
        Runtime.Add(() => registry.Unregister(pluginId, template.Id));
    }

    public IReadOnlyList<RegisteredAutopilotTemplate> RegisteredAutopilotTemplates =>
        services.GetRequiredService<IAutopilotTemplateRegistry>().Registrations;

    public void AddSessionProvider(SessionProviderRegistration registration)
    {
        var registry = services.GetRequiredService<IPluginProviderRegistry>();
        registry.Register(registration, pluginId);
        Runtime.Add(() => registry.Unregister(registration.ProviderId, pluginId));
    }

    public void AddTtyProvider(TtyProviderRegistration registration)
    {
        var registry = services.GetRequiredService<IPluginTtyProviderRegistry>();
        registry.Register(registration, pluginId);
        Runtime.Add(() => registry.Unregister(registration.ProviderId, pluginId));
    }

    public void RecordModelObservation(PluginModelObservation observation)
    {
        var value = observation.Kind switch
        {
            PluginModelObservationKind.QuotaReading => observation.Quota?.UsedPercent,
            PluginModelObservationKind.Latency => observation.Latency?.TotalSeconds,
            _ => 1d,
        };
        if (value is { } measured)
        {
            services.GetService<IModelObservationStore>()?.Record(new ModelObservation(observation.ProviderId, observation.Model, Enum.Parse<ModelObservationKind>(observation.Kind.ToString()), observation.At, measured, observation.Quota?.Label, observation.Profile));
        }
    }

    public async Task<IReadOnlyList<PluginProfileInfo>> GetProfilesAsync()
    {
        var profiles = await services.GetRequiredService<ISessionProfileStore>().LoadAsync().ConfigureAwait(false);
        var registry = services.GetRequiredService<IPluginProviderRegistry>();
        var logins = services.GetService<IProfileLoginChecker>();
        return profiles
            .Select(profile =>
            {
                var model = _DeclaredModelOption(registry, profile);
                var effort = _DeclaredEffortOption(registry, profile);
                return new PluginProfileInfo(profile.Label, profile.Provider.ToString(), profile.Claude?.ConfigDir ?? string.Empty)
                {
                    ProviderId = profile.ProviderConfig is Core.Profiles.PluginProviderConfig provider
                        ? provider.ProviderId
                        : profile.Provider.ToString(),
                    // AC-256: asks the provider for its models instead of keeping the host's own copy of the
                    // Claude aliases, which had drifted out of cheapest-first order. Falls back to the catalogue
                    // only when there is no registration to ask (unloaded provider plugin, legacy typed config).
                    ModelSuggestions = model?.Choices ?? (profile.Claude is not null ? LegacyClaudeModels : []),
                    // Cost is the provider's own estimate or nothing at all; the host never ranks or prices a model.
                    ModelCostEstimatesCheapestFirst = model?.CostEstimatesCheapestFirst ?? [],
                    // AC-1342: the same declared schema list_profiles and start_agent's option check read — a
                    // provider's own KnownValues for "effort", not a host-owned list. Null KnownValues (free-form or
                    // resolved only once live, Codex's own) reports empty, same as declaring no effort option at all.
                    EffortSuggestions = effort?.KnownValues?.Select(value => value.Value).ToList()
                        ?? (profile.Claude is not null ? LegacyClaudeEfforts : []),
                    // The local, free-to-run providers; everything else (Claude, Codex, hosted plugin providers) is a paid API.
                    ProviderAvailable = _ProviderAvailable(registry, profile),
                    RunsLocally = profile.Provider is Core.Profiles.SessionProvider.Ollama or Core.Profiles.SessionProvider.LmStudio,
                    UsesPersonalLogin = NodeCallerSessionPolicy.UsesPersonalLogin(profile, logins),
                };
            })
            .ToList();
    }

    private static bool _ProviderAvailable(IPluginProviderRegistry registry, Core.Profiles.SessionProfile profile) =>
        profile.ProviderConfig is not Core.Profiles.PluginProviderConfig plugin || registry.Resolve(plugin.ProviderId) is not null;

    public async Task<IReadOnlyList<PluginQuotaState>?> GetProfileQuotaAsync(
        string profileLabel, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var profiles = await services.GetRequiredService<ISessionProfileStore>().LoadAsync(cancellationToken).ConfigureAwait(false);
        var profile = profiles.FirstOrDefault(candidate =>
            string.Equals(candidate.Label, profileLabel, StringComparison.OrdinalIgnoreCase));
        if (profile is null || !_ProviderAvailable(services.GetRequiredService<IPluginProviderRegistry>(), profile))
        {
            return [];
        }

        var reader = services.GetRequiredService<ModelIntelligence.ModelPictureReader>();
        return await reader.ReadQuotaAsync(profile.Label, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PluginProfileModelCatalog> GetProfileModelCatalogAsync(
        string profileLabel, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(ModelIntelligence.ModelPictureReader.ProviderBudget);

        try
        {
            var profiles = await services.GetRequiredService<ISessionProfileStore>().LoadAsync(budget.Token)
                .WaitAsync(budget.Token).ConfigureAwait(false);
            var profile = profiles.FirstOrDefault(candidate =>
                string.Equals(candidate.Label, profileLabel, StringComparison.OrdinalIgnoreCase));

            switch (profile?.ProviderConfig)
            {
                case Core.Profiles.LmStudioConfig lmStudio:
                    return await _ReadLocalModelCatalogAsync(lmStudio.BaseUrl, lmStudio.ApiKey, budget.Token).ConfigureAwait(false);
                case Core.Profiles.OllamaConfig ollama:
                    return await _ReadLocalModelCatalogAsync(ollama.BaseUrl, null, budget.Token).ConfigureAwait(false);
                case Core.Profiles.PluginProviderConfig plugin:
                    var registry = services.GetRequiredService<IPluginProviderRegistry>();
                    if (registry.Resolve(plugin.ProviderId) is { } registration)
                    {
                        if (registration.ReadModelCatalogAsync is { } readCatalog)
                        {
                            return await readCatalog(plugin.ConfigJson, budget.Token).WaitAsync(budget.Token).ConfigureAwait(false);
                        }

                        var declared = registration.Capabilities.DeclaredOptions;
                        var models = declared.FirstOrDefault(option => option.Key == WellKnownPluginSessionOptions.Model)
                            ?.KnownValues?.Select(value => value.Value).ToArray()
                            ?? (registration.Options.FirstOrDefault(option => option.Key == WellKnownPluginSessionOptions.Model)
                                ?.Choices is { Count: > 0 } choices ? choices : null);
                        var efforts = declared.FirstOrDefault(option => option.Key == WellKnownPluginSessionOptions.Effort)
                            ?.KnownValues?.Select(value => value.Value).ToArray();
                        return _BuildModelCatalog(models, efforts);
                    }
                    break;
                case Core.Profiles.ClaudeConfig:
                    return _BuildModelCatalog(
                        LegacyClaudeModels.Count > 0 ? LegacyClaudeModels : null,
                        LegacyClaudeEfforts.Count > 0 ? LegacyClaudeEfforts : null);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _Logger()?.LogDebug("Could not read the profile model catalog: {Reason}.", exception.GetType().Name);
        }

        return PluginProfileModelCatalog.Unknown;
    }

    private async Task<PluginProfileModelCatalog> _ReadLocalModelCatalogAsync(
        string baseUrl, string? apiKey, CancellationToken cancellationToken)
    {
        var catalog = services.GetRequiredService<IModelCatalog>();
        var models = await catalog.ReadModelsAsync(baseUrl, apiKey, cancellationToken)
            .WaitAsync(cancellationToken).ConfigureAwait(false);
        return _BuildModelCatalog(models, null);
    }

    private static PluginProfileModelCatalog _BuildModelCatalog(IReadOnlyList<string>? models, IReadOnlyList<string>? efforts) =>
        models is null ? PluginProfileModelCatalog.Unknown : new(
            PluginCatalogStatus.Known,
            models.Select(id => new PluginProfileModel(id, efforts is null ? PluginCatalogStatus.Unknown : PluginCatalogStatus.Known, efforts ?? [])).ToArray());

    // The profile's model launch option, if its provider declares one, found via the well-known `Model`
    // key. Reads only statically declared options, not `ResolveOptionsAsync` — that hits a CLI, and this
    // runs on every plan emission and step start, where a stall would be felt.
    private static PluginSessionLaunchOption? _DeclaredModelOption(IPluginProviderRegistry registry, Core.Profiles.SessionProfile profile) =>
        profile.ProviderConfig is Core.Profiles.PluginProviderConfig plugin
            ? registry.Resolve(plugin.ProviderId)?.Options.FirstOrDefault(option => option.Key == WellKnownPluginSessionOptions.Model)
            : null;

    // The profile's declared effort option (AC-1342), if its provider states one — the driver-capability schema
    // (`Capabilities.DeclaredOptions`), the same source `list_profiles` and `start_agent`'s option validation read,
    // not the New-session dialog's launch-option list `_DeclaredModelOption` reads above.
    private static PluginSessionOptionDescriptor? _DeclaredEffortOption(IPluginProviderRegistry registry, Core.Profiles.SessionProfile profile) =>
        profile.ProviderConfig is Core.Profiles.PluginProviderConfig plugin
            ? registry.Resolve(plugin.ProviderId)?.Capabilities.DeclaredOptions.FirstOrDefault(option => option.Key == WellKnownPluginSessionOptions.Effort)
            : null;

    // Idempotent upsert-by-name into `IMcpServerStore` (#60), refreshing only plugin-owned connection
    // fields on repeat calls (Enabled/Scope stay as the operator left them). Fire-and-forget (#184): I/O
    // failures are caught and attributed to this plugin instead of throwing unobserved.
    public async Task AddMcpServer(McpServerContribution contribution)
    {
        var store = services.GetRequiredService<IMcpServerStore>();

        try
        {
            var servers = (await store.LoadAsync().ConfigureAwait(false)).ToList();
            var existingIndex = servers.FindIndex(server => string.Equals(server.Name, contribution.Name, StringComparison.Ordinal));

            if (existingIndex < 0)
            {
                servers.Add(PluginMcpMapping.ToServerConfig(contribution));
            }
            else
            {
                // Refresh only the connection fields; Scope/Enabled stay as the operator left them. Reuses
                // ToServerConfig instead of restating its auth-field-clearing rule (AC-500).
                var refreshed = PluginMcpMapping.ToServerConfig(contribution);
                servers[existingIndex] = servers[existingIndex] with
                {
                    Transport = refreshed.Transport,
                    IncludeAgentName = refreshed.IncludeAgentName,
                    Url = refreshed.Url,
                    Auth = refreshed.Auth,
                    ApiKey = refreshed.ApiKey,
                    OAuthAuthority = refreshed.OAuthAuthority,
                    OAuthClientId = refreshed.OAuthClientId,
                    OAuthScopes = refreshed.OAuthScopes,
                    OAuthHostOnlyScopes = refreshed.OAuthHostOnlyScopes,
                };
            }

            await store.SaveAsync(servers).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _Logger()?.LogWarning(exception, "Plugin {PluginId}'s MCP server contribution '{ServerName}' failed to register.", pluginId, contribution.Name);
            diagnostics.Record(pluginId, pluginName, "mcp-server", exception.Message);
        }
    }

    // Same fire-and-forget exposure as `AddMcpServer` (#184): a store failure here is caught and attributed to this plugin; resolving the store and a shutdown cancellation are excluded the same way.
    public async Task RemoveMcpServer(string name)
    {
        var store = services.GetRequiredService<IMcpServerStore>();

        try
        {
            var servers = (await store.LoadAsync().ConfigureAwait(false)).ToList();

            // Only write when something actually goes — this runs on every start of a plugin that reclaims its
            // pushed entries, and re-saving an unchanged registry each launch is needless churn.
            if (servers.RemoveAll(server => string.Equals(server.Name, name, StringComparison.Ordinal)) > 0)
            {
                await store.SaveAsync(servers).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _Logger()?.LogWarning(exception, "Plugin {PluginId}'s MCP server removal ('{ServerName}') failed.", pluginId, name);
            diagnostics.Record(pluginId, pluginName, "mcp-server", exception.Message);
        }
    }

    // Looks up the OAuth server for `name` (shared registry, then AC-504 per-plugin fallback for
    // per-project delivery like Depot) and asks `IMcpOAuthCoordinator` non-interactively (AC-243).
    // An unresolved name or missing coordinator answers Unknown rather than throwing.
    public async Task<PluginMcpAuthState> GetMcpServerAuthStateAsync(string name, CancellationToken cancellationToken = default)
    {
        if (services.GetService<IMcpOAuthCoordinator>() is not { } coordinator)
        {
            return PluginMcpAuthState.Unknown;
        }

        try
        {
            var server = await _ResolveOAuthServerAsync(name, cancellationToken).ConfigureAwait(false);
            if (server is null)
            {
                return PluginMcpAuthState.Unknown;
            }

            return await coordinator.GetStateAsync(server, cancellationToken).ConfigureAwait(false) switch
            {
                McpAuthState.Authorized => PluginMcpAuthState.Authorized,
                McpAuthState.AuthorizationRequired => PluginMcpAuthState.AuthorizationRequired,
                _ => PluginMcpAuthState.Unknown,
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            diagnostics.Record(pluginId, pluginName, "mcp-auth-state", exception.Message);
            return PluginMcpAuthState.Unknown;
        }
    }

    // Drives the same interactive loopback sign-in the MCP-servers dialog offers (AC-243/AC-355), reporting
    // only a named outcome — never a token (Iron Law #8) or the dialog's own failure detail. An unmatched
    // name or missing coordinator answers Unavailable without attempting anything.
    public async Task<PluginMcpSignInOutcome> SignInMcpServerAsync(string name, CancellationToken cancellationToken = default)
    {
        if (services.GetService<IMcpOAuthCoordinator>() is not { } coordinator)
        {
            return PluginMcpSignInOutcome.Unavailable;
        }

        try
        {
            var server = await _ResolveOAuthServerAsync(name, cancellationToken).ConfigureAwait(false);
            if (server is null)
            {
                return PluginMcpSignInOutcome.Unavailable;
            }

            var access = await coordinator.AcquireAsync(server, interactive: true, cancellationToken).ConfigureAwait(false);
            return access.State == McpAuthState.Authorized ? PluginMcpSignInOutcome.Authorized : PluginMcpSignInOutcome.Declined;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            diagnostics.Record(pluginId, pluginName, "mcp-sign-in", exception.Message);
            return PluginMcpSignInOutcome.Unreachable;
        }
    }

    // AC-1660: only this plugin's own OAuth servers, like CreateAuthorizedHandler, then the dialog's own sign-out, which
    // forgets the stored token; another plugin's or the registry's sign-in is never this plugin's to end. The host-only
    // tokens of AC-1586 are held only while that stored record stands, so they lapse with it.
    public async Task SignOutMcpServerAsync(string name, CancellationToken cancellationToken = default)
    {
        if (services.GetService<IMcpOAuthCoordinator>() is not { } coordinator)
        {
            return;
        }

        try
        {
            if (_OwnOAuthServer(name) is { } server)
            {
                await coordinator.SignOutAsync(server, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            diagnostics.Record(pluginId, pluginName, "mcp-sign-out", exception.Message);
        }
    }

    // Own servers only, like sign-out: another plugin's sessions are never this plugin's to reconnect.
    public Task RefreshMcpServerAsync(string name, CancellationToken cancellationToken = default)
    {
        if (_OwnMcpServerContributions().Any(server => string.Equals(server.Name, name, StringComparison.Ordinal)))
        {
            services.GetService<IMcpToolProvider>()?.RefreshServer(name);
        }

        return Task.CompletedTask;
    }

    public void SetMcpServerAdvisory(string name, PluginMcpAdvisory? advisory)
    {
        if (!_OwnMcpServerContributions().Any(server => string.Equals(server.Name, name, StringComparison.Ordinal)))
        {
            return;
        }

        var level = advisory?.Level switch
        {
            PluginMcpAdvisoryLevel.Warning => McpAdvisoryLevel.Warning,
            PluginMcpAdvisoryLevel.Critical => McpAdvisoryLevel.Critical,
            _ => McpAdvisoryLevel.Ok,
        };
        McpServerAdvisories.Shared.Set(name, advisory is null || level == McpAdvisoryLevel.Ok ? null : new McpServerAdvisory(level, advisory.Text, advisory.Link));
    }

    // AC-1511: the same server lookup as SignInMcpServerAsync, then a grant redeemed without a browser. The plugin
    // hands over the grant's parameters and gets an outcome back, never a token.
    public async Task<PluginMcpSignInOutcome> SignInMcpServerWithGrantAsync(
        string name,
        string grantType,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken = default)
    {
        if (services.GetService<McpOAuthGrantRedeemer>() is not { } redeemer
            || await _ResolveOAuthServerAsync(name, cancellationToken).ConfigureAwait(false) is not { } server)
        {
            return PluginMcpSignInOutcome.Unavailable;
        }

        var outcome = await redeemer.RedeemAsync(server, grantType, parameters, cancellationToken).ConfigureAwait(false);
        if (outcome == PluginMcpSignInOutcome.Authorized && _OwnOAuthServer(server.Name) is not null)
        {
            // The redeemer stores its token itself and never passes the coordinator, so it is said here, for own servers only.
            _RaiseAccountChanged(server.Name);
        }

        return outcome;
    }

    // AC-1665: handlers of this plugin only; one relay on the coordinator, made when the first one subscribes.
    private EventHandler<string>? _accountChanged;
    private bool _relayingAccountChanges;
    private readonly Lock _accountChangedLock = new();

    public event EventHandler<string>? McpServerAccountChanged
    {
        add
        {
            lock (_accountChangedLock)
            {
                _accountChanged += value;
                if (!_relayingAccountChanges && services.GetService<IMcpOAuthCoordinator>() is { } coordinator)
                {
                    _relayingAccountChanges = true;
                    Action<McpServerConfig> relay = server =>
                    {
                        if (_OwnOAuthServer(server.Name) is not null)
                        {
                            _RaiseAccountChanged(server.Name);
                        }
                    };
                    coordinator.AccountChanged += relay;
                    Runtime.Add(() => coordinator.AccountChanged -= relay);
                }
            }
        }
        remove
        {
            lock (_accountChangedLock)
            {
                _accountChanged -= value;
            }
        }
    }

    private void _RaiseAccountChanged(string name)
    {
        EventHandler<string>? handlers;
        lock (_accountChangedLock)
        {
            handlers = _accountChanged;
        }

        try
        {
            handlers?.Invoke(this, name);
        }
        catch (Exception exception)
        {
            diagnostics.Record(pluginId, pluginName, "mcp-account-changed", exception.Message);
        }
    }

    // Calls a tool on this plugin's own MCP server via `IMcpToolInvoker` (AC-502), never opening a browser
    // or exposing the bearer token. Accepts any `name` known to the registry or a plugin's `GetMcpServers`
    // (AC-504); AC-499 scopes the invoker's own caller fallback list to this plugin's contributions only.
    public async Task<PluginMcpToolCallResult> CallMcpToolAsync(
        string name,
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null,
        string? projectId = null,
        CancellationToken cancellationToken = default)
    {
        if (!await _IsKnownMcpServerNameAsync(name, cancellationToken).ConfigureAwait(false))
        {
            return PluginMcpToolCallResult.Unavailable;
        }

        if (services.GetService<IMcpToolInvoker>() is not { } invoker)
        {
            return PluginMcpToolCallResult.Unavailable;
        }

        try
        {
            var result = await invoker.InvokeAsync(name, toolName, arguments, projectId, _OwnMcpServerContributions(), cancellationToken).ConfigureAwait(false);
            return result.Outcome switch
            {
                McpToolInvocationOutcome.Success => PluginMcpToolCallResult.Success(result.Content ?? string.Empty),
                McpToolInvocationOutcome.AuthorizationRequired => PluginMcpToolCallResult.AuthorizationRequired,
                _ => PluginMcpToolCallResult.Failed(_UnwrapToolInvocationError(toolName, result.Error ?? "The tool call failed.")),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            diagnostics.Record(pluginId, pluginName, "mcp-tool-call", exception.Message);
            return PluginMcpToolCallResult.Failed(_UnwrapToolInvocationError(toolName, exception.Message));
        }
    }

    // AC-1587: only this plugin's own OAuth servers, never the cross-plugin lookup sign-in uses, since this one spends
    // the credential. Redirects are not followed, so a server cannot steer the bearer to another origin.
    public HttpMessageHandler CreateAuthorizedHandler(string name) =>
        new PluginMcpAuthorizedHandler(
            name,
            () => _OwnOAuthServer(name),
            services.GetService<IMcpOAuthCoordinator>(),
            OAuthUpstreamHandler.Create());

    // AC-1586: the same, with a host-only token for `scope` alone, which no session is ever handed.
    public HttpMessageHandler CreateAuthorizedHandler(string name, string scope)
    {
        var hostOnly = services.GetService<McpOAuthHostOnlyTokens>();
        return new PluginMcpAuthorizedHandler(
            name,
            () => _OwnOAuthServer(name),
            hostOnly is null ? null : (server, cancellationToken) => hostOnly.AcquireAsync(server, scope, rejected: null, cancellationToken),
            hostOnly is null ? null : (server, rejected, cancellationToken) => hostOnly.AcquireAsync(server, scope, rejected, cancellationToken),
            OAuthUpstreamHandler.Create());
    }

    private McpServerConfig? _OwnOAuthServer(string name) =>
        _OwnMcpServerContributions().FirstOrDefault(
            server => string.Equals(server.Name, name, StringComparison.Ordinal) && server.Auth == McpServerAuth.OAuth);

    // AC-748: the MCP client SDK prefixes failed-call messages with "An error occurred invoking '{toolName}': ".
    // Stripped once here rather than in every caller that pattern-matches the tool's own error text
    // (e.g. Depot's PublishAsync StartsWith("[NotFound]")).
    private static string _UnwrapToolInvocationError(string toolName, string message)
    {
        var prefix = $"An error occurred invoking '{toolName}': ";
        return message.StartsWith(prefix, StringComparison.Ordinal) ? message[prefix.Length..] : message;
    }

    // The OAuth server named `name`: shared registry first, then (AC-504) every plugin's project-agnostic
    // `GetMcpServers()` — sign-in has no project to scope by here. A plugin that throws while listing is
    // logged and skipped, same as `McpServerCatalog` does, not fatal to the lookup.
    private async Task<McpServerConfig?> _ResolveOAuthServerAsync(string name, CancellationToken cancellationToken)
    {
        var store = services.GetRequiredService<IMcpServerStore>();
        var fromRegistry = (await store.LoadAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal) && candidate.Auth == McpServerAuth.OAuth);

        if (fromRegistry is not null)
        {
            return fromRegistry;
        }

        return (services.GetService<PluginMcpProviderRegistry>()?.Providers ?? [])
            .SelectMany(_SafeContributionsOf)
            .Select(PluginMcpMapping.ToServerConfig)
            .FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal) && candidate.Auth == McpServerAuth.OAuth);
    }

    // Whether `name` resolves to anything at all — shared registry (any auth kind) or any plugin's
    // `GetMcpServers()` (AC-502 review), same lax cross-plugin scope as `_ResolveOAuthServerAsync`.
    // What matters: a cockpit-internal endpoint can never pass this check.
    private async Task<bool> _IsKnownMcpServerNameAsync(string name, CancellationToken cancellationToken)
    {
        var store = services.GetRequiredService<IMcpServerStore>();
        var inRegistry = (await store.LoadAsync(cancellationToken).ConfigureAwait(false))
            .Any(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal));

        if (inRegistry)
        {
            return true;
        }

        return (services.GetService<PluginMcpProviderRegistry>()?.Providers ?? [])
            .SelectMany(_SafeContributionsOf)
            .Any(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal));
    }

    private IReadOnlyList<McpServerContribution> _SafeContributionsOf(IPluginMcpProvider provider)
    {
        try
        {
            return provider.GetMcpServers();
        }
        catch (Exception exception)
        {
            _Logger()?.LogWarning(exception, "A plugin failed to list its MCP servers while resolving an OAuth sign-in; leaving them out of the lookup.");
            return [];
        }
    }

    // This plugin's own MCP servers (AC-499), handed to `IMcpToolInvoker`/`IMcpToolProbe` as an additive
    // fallback list. Scoped by `ownPluginType` to only the matching `IPluginMcpProvider` instance(s), never
    // the whole container-wide set, so this can never fall back into another plugin's server.
    private IReadOnlyList<McpServerConfig> _OwnMcpServerContributions()
    {
        if (ownPluginType is null)
        {
            return [];
        }

        return (services.GetService<PluginMcpProviderRegistry>()?.Providers ?? [])
            .Where(provider => provider.GetType() == ownPluginType)
            .SelectMany(_SafeContributionsOf)
            .Select(PluginMcpMapping.ToServerConfig)
            .ToList();
    }

    // Delegates to `IMcpToolProbe` (AC-503), mapping its result onto `McpProbeResult`; no probe registered
    // answers Failed without attempting anything. AC-499: also hands the probe `_OwnMcpServerContributions`
    // as fallback, since this call takes no project id — else a per-project plugin (Depot) is unprobeable.
    public async Task<McpProbeResult> ProbeMcpToolAsync(
        string serverName,
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null,
        CancellationToken cancellationToken = default)
    {
        if (services.GetService<IMcpToolProbe>() is not { } probe)
        {
            return McpProbeResult.Failed;
        }

        try
        {
            var result = await probe.ProbeAsync(serverName, toolName, arguments, _OwnMcpServerContributions(), cancellationToken).ConfigureAwait(false);
            return result.Outcome switch
            {
                McpToolProbeOutcome.NotSignedIn => McpProbeResult.NotSignedIn,
                McpToolProbeOutcome.NotFound => McpProbeResult.NotFound,
                McpToolProbeOutcome.Success => McpProbeResult.Success(result.Detail),
                _ => McpProbeResult.Failed,
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Never token/credential data here (Iron Law #8) — only the server/tool names, which are configuration.
            diagnostics.Record(pluginId, pluginName, "mcp-probe", exception.Message);
            return McpProbeResult.Failed;
        }
    }

    public async Task AddMcpEndpoint(string serverName, object tools, Func<bool>? isEnabled = null, bool isInternal = false)
    {
        if (services.GetService<ICockpitMcpEndpointHost>() is { } endpointHost
            && await endpointHost.MountPluginEndpointAsync(pluginId, serverName, tools, isEnabled, isInternal).ConfigureAwait(false))
        {
            Runtime.Add(() => endpointHost.Retire(serverName, $"plugin {pluginName} is uitgeschakeld"));
        }
    }

    public void AddManagedCli(ManagedCliDescriptor descriptor)
    {
        var managedClis = services.GetRequiredService<IManagedCliService>();
        managedClis.Register(descriptor);
        Runtime.Add(() => managedClis.Unregister(descriptor));
    }

    public string? ResolveManagedCliPath(string cliName) =>
        services.GetService<IManagedCliService>()?.ResolveInstalledPath(cliName);

    public Task<ManagedCliInstallResult> InstallManagedCliAsync(string cliName, CancellationToken cancellationToken = default) =>
        services.GetService<IManagedCliService>() is { } managedCli
            ? managedCli.EnsureInstalledAsync(cliName, cancellationToken)
            : Task.FromResult(ManagedCliInstallResult.Fail("Managed CLIs are not available in this host."));

    public bool RemoveManagedCli(string cliName) =>
        services.GetService<IManagedCliService>()?.RemoveInstalled(cliName) ?? false;

    public Task<ManagedCliStatus> GetManagedCliStatusAsync(string cliName, CancellationToken cancellationToken = default) =>
        services.GetService<IManagedCliService>() is { } managedCli
            ? managedCli.GetStatusAsync(cliName, cancellationToken)
            : Task.FromResult(new ManagedCliStatus(null, null));

    public Task<bool> GetManagedCliAutoUpdateAsync(string cliName, CancellationToken cancellationToken = default) =>
        services.GetService<IManagedCliAutoUpdateStore>() is { } autoUpdateStore
            ? autoUpdateStore.IsEnabledAsync(cliName, cancellationToken)
            : Task.FromResult(true);

    public Task SetManagedCliAutoUpdateAsync(string cliName, bool enabled, CancellationToken cancellationToken = default) =>
        services.GetService<IManagedCliAutoUpdateStore>() is { } autoUpdateStore
            ? autoUpdateStore.SetAsync(cliName, enabled, cancellationToken)
            : Task.CompletedTask;

    public Task SetSessionStatusline(string paneId, string statusline) => SetSessionStatuslineAsync(paneId, statusline);

    public Task<bool> SetSessionStatuslineAsync(string paneId, string statusline) =>
        _ActOnSessionAsync(paneId, session => session.SetStatuslineAsync(statusline ?? string.Empty));

    public Task SetSessionName(string paneId, string name) => SetSessionNameAsync(paneId, name);

    public Task<bool> SetSessionNameAsync(string paneId, string name) =>
        string.IsNullOrWhiteSpace(name)
            ? Task.FromResult(false)
            : _ActOnSessionAsync(paneId, session => session.SetNameAsync(name));

    public Task SuggestSessionName(string paneId, string name) =>
        string.IsNullOrWhiteSpace(name)
            ? Task.CompletedTask
            : _ActOnSessionAsync(paneId, session => session.SuggestNameAsync(name));

    public Task SendToSessionAsync(string paneId, string text) =>
        string.IsNullOrEmpty(text)
            ? Task.CompletedTask
            : _SendToSessionAsync(paneId, session => session.InjectAndSubmitAsync(text));

    // AC-2265: the assistant channel's trust boundary and refusal shape. The images are decoded before the pane is looked
    // up, off the UI thread; a session that cannot see them still gets the text, and the sender hears why they did not go.
    public async Task<SessionSendResult> SendToSessionAsync(string paneId, string text, IReadOnlyList<byte[]> images)
    {
        var (accepted, refusal) = InboundImage.NormalizeAll(images);
        var blind = false;
        var delivered = await _SendToSessionAsync(paneId, session =>
        {
            if (accepted.Count > 0 && session.AcceptsImages)
            {
                return session.SubmitWithImagesAsync(text, accepted);
            }

            blind = accepted.Count > 0;
            return string.IsNullOrEmpty(text) ? Task.FromResult(false) : session.InjectAndSubmitAsync(text);
        }).ConfigureAwait(false);

        if (blind)
        {
            refusal = string.Join("; ", new[] { "this session cannot see images", refusal }.OfType<string>());
        }

        return new SessionSendResult(delivered, refusal);
    }

    private Task<bool> _SendToSessionAsync(string paneId, Func<ISessionHandle, Task<bool>> send) =>
        _ActOnSessionAsync(paneId, async session =>
        {
            // A task must never become an answer to an SDK question or a TTY's own permission dialog.
            if (session.SessionStatus == SessionStatus.NeedsAttention || session.HasPendingConsent
                || (await session.ReadPendingPermissionsAsync().ConfigureAwait(false)).Count > 0)
            {
                return false;
            }
            return await send(session).ConfigureAwait(false);
        });

    public Task<bool> InsertIntoSessionAsync(string paneId, string text) =>
        string.IsNullOrEmpty(text)
            ? Task.FromResult(false)
            : _ActOnSessionAsync(paneId, session => session.InsertTextAsync(text));

    // A plugin or workflow may call from any thread, and the target may already be gone — a no-op then, never an
    // error. Decided under the launcher's exclusion (F1), acted on outside it, and looked up again right before
    // acting, so a pane that closed in between is left alone rather than written to (AC-1392).
    private async Task<bool> _ActOnSessionAsync(string paneId, Func<ISessionHandle, Task<bool>> act)
    {
        if (string.IsNullOrEmpty(paneId)
            || services.GetService<ISessionRegistry>() is not { } registry
            || services.GetService<ISessionLauncher>() is not { } launcher)
        {
            return false;
        }

        if (await launcher.RunExclusiveAsync(() => registry.Find(paneId)).ConfigureAwait(false) is not { } decided
            || !ReferenceEquals(registry.Find(paneId), decided))
        {
            return false;
        }

        return await act(decided).ConfigureAwait(false);
    }

    // AC-2442: the assistant's brain as the session resolver sees it, read fresh so a profile change shows at once.
    public async ValueTask<PluginBrainRef?> GetAssistantBrainAsync(CancellationToken cancellationToken = default)
    {
        if (services.GetService<SessionRoleResolver>() is not { } resolver)
        {
            return null;
        }

        try
        {
            var brain = await resolver.ResolveForAssistantAsync(cancellationToken).ConfigureAwait(false);
            return brain is null ? null : new PluginBrainRef(brain.Source.Scheme, brain.Value);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    // AC-1338: the same inbox a session's `notify cockpit-assistant` lands in, with this plugin as the stated sender —
    // the shape CiWatcher/SessionWatcher already use for a non-pane sender. The assistant is not in the registry's
    // panes (deliberately unwakeable through SendToSessionAsync), so this is a plugin's only door to it.
    public Task<bool> NotifyAssistantAsync(string kind, string body)
    {
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(body) || services.GetService<IAgentMessageInbox>() is not { } inbox)
        {
            return Task.FromResult(false);
        }

        // Bounded like CiWatcher's own deliveries, only wider: an evidence package (a diff-stat, a build tail) needs
        // room, but a plugin must not be able to pour a megabyte into the assistant's context in one message.
        var bounded = body.Length <= MaxAssistantNotifyLength
            ? body
            : body[..(MaxAssistantNotifyLength - AssistantNotifyTruncationMarker.Length)] + AssistantNotifyTruncationMarker;
        var delivery = inbox.Deliver($"cockpit-plugin:{pluginId}", AssistantIdentity.PaneId, kind.Trim(), bounded);
        return Task.FromResult(delivery.Outcome != AgentMessageDeliveryOutcome.RecipientInboxFull);
    }

    // AC-1535: the same queue `start_run` uses, so a plugin's gate and a session's test run wait in one line.
    public IHeavyRunSlot RequestHeavyRunSlot(HeavyRunRequest request) =>
        services.GetService<HeavyRunQueue>()?.Request(request) ?? AdmittedHeavyRunSlot.Instance;

    // AC-1535: a session's own inbox, with this plugin as the stated sender, bounded like the assistant's.
    public Task<bool> DeliverToSessionInboxAsync(string paneId, string kind, string body)
    {
        if (string.IsNullOrWhiteSpace(paneId) || string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(body)
            || services.GetService<IAgentMessageInbox>() is not { } inbox)
        {
            return Task.FromResult(false);
        }

        var bounded = body.Length <= MaxAssistantNotifyLength
            ? body
            : body[..(MaxAssistantNotifyLength - AssistantNotifyTruncationMarker.Length)] + AssistantNotifyTruncationMarker;
        var delivery = inbox.Deliver($"cockpit-plugin:{pluginId}", paneId, kind.Trim(), bounded);
        return Task.FromResult(delivery.Outcome != AgentMessageDeliveryOutcome.RecipientInboxFull);
    }

    private const int MaxAssistantNotifyLength = 6_000;
    private const string AssistantNotifyTruncationMarker = " … (the rest of this message was cut off)";

    // The registry's snapshot read is safe from any thread, so this needs no hop; the binding reads it again on
    // every use rather than keeping anything of the pane.
    public IPluginSessionBinding BindToSession(string paneId) =>
        !string.IsNullOrEmpty(paneId) && services.GetService<ISessionRegistry>() is { } registry && registry.Find(paneId) is not null
            ? new PluginSessionBinding(paneId, registry, sessions, SendToSessionAsync)
            : new DetachedSessionBinding(paneId ?? string.Empty);

    public Task<PluginWorktreeInfo?> CreateRunWorktreeAsync(string repositoryDirectory, string? label, CancellationToken cancellationToken) =>
        CreateRunWorktreeAsync(repositoryDirectory, label, baseRef: null, cancellationToken);

    // AC-1337: forking from `baseRef`'s remote tip (an epic run's collection branch) instead of the checkout's own
    // branch when one is given. Null when there is no worktree manager or `repositoryDirectory` is no repository.
    public async Task<PluginWorktreeInfo?> CreateRunWorktreeAsync(string repositoryDirectory, string? label, string? baseRef, CancellationToken cancellationToken)
    {
        if (services.GetService<IWorktreeManager>() is not { } worktrees
            || await worktrees.CreateForRunAsync(repositoryDirectory, label, baseRef, cancellationToken).ConfigureAwait(false) is not { } worktree)
        {
            return null;
        }

        return new PluginWorktreeInfo(worktree.Path, worktree.Branch);
    }

    public async Task<GitDirectoryStatus> DetectGitDirectoryStatusAsync(string directory, CancellationToken cancellationToken)
    {
        // No worktree manager (or no path) means the host cannot tell — Unknown, which the caller treats as needing
        // isolation, never as a licence to run free.
        if (string.IsNullOrWhiteSpace(directory) || services.GetService<IWorktreeManager>() is not { } worktrees)
        {
            return GitDirectoryStatus.Unknown;
        }

        // DetectRepositoryAsync returns null both for a true non-repository and for a probe failure on a real
        // one (dubious ownership, permission/lock error) — so "not a repository" is decided from the
        // filesystem (no .git), not from the probe failing, to avoid dropping isolation on a real checkout.
        var confirmedRepository = false;
        try
        {
            confirmedRepository = await worktrees.DetectRepositoryAsync(directory, cancellationToken).ConfigureAwait(false) is not null;
        }
        catch (Cockpit.Core.Worktrees.GitUnavailableException)
        {
            // AC-2114: no git means unconfirmed, the same as a failed probe.
        }

        return GitDirectoryStatusResolver.Resolve(directory, confirmedRepository);
    }

    public async Task<PluginRememberedWorkingPaths> GetRememberedWorkingPathsAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<IWorkingPathHistoryStore>() is not { } store)
        {
            return PluginRememberedWorkingPaths.Empty;
        }

        var history = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        return new PluginRememberedWorkingPaths(history.Favorites, history.Recent);
    }

    public async Task RememberWorkingPathAsync(string directory, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(directory) || services.GetService<IWorkingPathHistoryStore>() is not { } store)
        {
            return;
        }

        await store.RecordRecentAsync(directory, cancellationToken).ConfigureAwait(false);
    }

    private ILogger? _Logger() => services.GetService<ILoggerFactory>()?.CreateLogger<PluginBackendHost>();

    // Once per plugin, not per call: one line says this plugin's window contributions are dropped, and why.
    private void _NoWindow(string member)
    {
        if (Interlocked.Exchange(ref _saidWindowless, 1) == 0)
        {
            _Logger()?.LogInformation(
                "Plugin {PluginId} called {Member}, and this backend has no window: its window contributions are ignored.",
                pluginId,
                member);
        }
    }
}
