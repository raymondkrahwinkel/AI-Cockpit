using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Controls;
using Material.Icons;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Cockpit.App.Plugins;
using Cockpit.App.Files;
using Cockpit.Core.Abstractions;
using Cockpit.Core.Abstractions.Workspaces;
using Cockpit.Core.Secrets;
using Cockpit.Core.Toasts;
using Cockpit.Core.Workspaces;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.Widgets;
using Cockpit.Plugins.Abstractions.Workspaces;

namespace Cockpit.App.ViewModels;

// AC-1013: The workspace tab strip above the grid: which workspaces exist, which one is active, and...
public sealed partial class WorkspacesViewModel : ObservableObject, ISingletonService
{
    private readonly IWorkspaceSettingsStore? _store;
    private readonly IWidgetRegistry? _widgets;
    private readonly IWorkspaceTypeRegistry? _workspaceTypes;
    private readonly ToastHostViewModel? _toasts;
    private readonly SemaphoreSlim _workspaceSaves = new(1, 1);
    private Task? _initialization;

    // The built body of each plugin workspace, kept by workspace id so switching away and back shows the same
    // surface — and the same embedded session — rather than building a second one. Cleared for a workspace when
    // it is gone from the settings (see `_RefreshPluginBody`).
    private readonly Dictionary<string, Control> _pluginBodies = new(StringComparer.Ordinal);
    private readonly HashSet<string> _fileWorkspaceTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IWorkspaceContext> _pluginContexts = new(StringComparer.Ordinal);

    // AC-1750: the marks bodies put on their tabs, by workspace id. Not persisted: a body sets its own again once built.
    private readonly Dictionary<string, WorkspaceMarker> _markers = new(StringComparer.Ordinal);

    // Set when the saved workspaces could not be read — see `InitializeAsync`. Persistence stays off for the rest of the run.
    private bool _loadFailed;

    // Design-time/test constructor: a manager with no persistence and no widgets behind it.
    public WorkspacesViewModel()
        : this(null)
    {
    }

    // AC-1013: `toasts`:
    public WorkspacesViewModel(IWorkspaceSettingsStore? store, IWidgetRegistry? widgets = null, ToastHostViewModel? toasts = null, IWorkspaceTypeRegistry? workspaceTypes = null)
    {
        _store = store;
        _widgets = widgets;
        _workspaceTypes = workspaceTypes;
        _toasts = toasts;
        _settings = WorkspaceSettings.Default;
        _RefreshTabs();

        // AC-1013: Plugins initialize after this view model is built, so the widget list is empty right now...
        if (_widgets is not null)
        {
            _widgets.Changed += (_, _) =>
            {
                OnPropertyChanged(nameof(AvailableWidgets));
                OnPropertyChanged(nameof(HasAvailableWidgets));
                _RefreshWidgetPanes();
                OnPropertyChanged(nameof(ShowDashboardEmptyState));
            };
        }

        // Same late-arrival reason for workspace types: a plugin registers its type a moment after this is built,
        // so the "+" menu must hear about it, and a saved desk of that type — which rendered as an unknown-type
        // placeholder until now — must rebuild its body once the plugin is there.
        if (_workspaceTypes is not null)
        {
            _workspaceTypes.Changed += (_, _) =>
            {
                OnPropertyChanged(nameof(AvailablePluginWorkspaceTypes));
                OnPropertyChanged(nameof(HasAvailablePluginWorkspaceTypes));
                OnPropertyChanged(nameof(WorkspaceMenuOptions));
                _RefreshPluginBody();
                _RefreshTabCapabilities();
                OnPropertyChanged(nameof(ActivePluginBody));
                OnPropertyChanged(nameof(ShowUnknownPluginWorkspace));
                OnPropertyChanged(nameof(UnknownPluginWorkspaceTitle));
                OnPropertyChanged(nameof(UnknownPluginWorkspaceHint));
                OnPropertyChanged(nameof(ActiveHeaderActions));
            };
        }
    }

    [ObservableProperty]
    private WorkspaceSettings _settings;

    // AC-1751: raised when something walks to a floating workspace (its key, the sidebar); its window comes to the front instead.
    public event EventHandler<string>? FloatingWorkspaceShown;

    public event EventHandler? WorkspaceOpened;

    public event EventHandler? Changed;

    // The tab strip's items, rebuilt whenever the workspace set or the selection changes. A floating workspace has none.
    public ObservableCollection<WorkspaceTabViewModel> Tabs { get; } = [];

    public IEnumerable<WorkspaceTabViewModel> OpenItems => Tabs.Where(tab =>
        Settings.Workspaces.Any(workspace => workspace.Id == tab.Id && workspace.Type != WorkspaceType.Sessions && workspace.Type != WorkspaceType.Projects));

    public bool HasOpenItems => OpenItems.Any();

    [ObservableProperty]
    private bool _hasHiddenTabs;

    // The active dashboard's widget panes — what the dashboard grid renders. Empty for a Sessions workspace,
    // which draws the session grid instead.
    public ObservableCollection<WidgetPaneViewModel> WidgetPanes { get; } = [];

    // How many rows the dashboard has to draw: its configured height, or more once the widgets have grown past it.
    public int DashboardRows =>
        Active is not { } dashboard || dashboard.Type != WorkspaceType.Dashboard
            ? 0
            : DashboardGridMath.RequiredRows([.. dashboard.Panes.Select(pane => pane.Cell)], dashboard.Layout);

    // The dashboard's column count — what the grid's ColumnDefinitions are built from.
    public int DashboardColumns => Active is { } dashboard && dashboard.Type == WorkspaceType.Dashboard ? dashboard.Layout.Columns : 0;

    // Two-way for the ⚙'s Columns spinner. Separate from `DashboardColumns`, which the grid reads:
    // that one reports what is being drawn, this one accepts what the operator asks for and persists it.
    public decimal DashboardColumnsSetting
    {
        get => Active?.Layout.Columns ?? DashboardLayout.DefaultColumns;
        set
        {
            if (Active is { } dashboard && dashboard.Type == WorkspaceType.Dashboard && (int)value != dashboard.Layout.Columns)
            {
                _ = SetDashboardLayoutAsync(dashboard.Id, dashboard.Layout with { Columns = (int)value });
            }
        }
    }

    // Two-way for the ⚙'s "Show grid lines" toggle — draws the cells the widgets snap to, off by default.
    public bool DashboardShowGridLines
    {
        get => Active?.Layout.ShowGridLines ?? false;
        set
        {
            if (Active is { } dashboard && dashboard.Type == WorkspaceType.Dashboard && value != dashboard.Layout.ShowGridLines)
            {
                _ = SetDashboardLayoutAsync(dashboard.Id, dashboard.Layout with { ShowGridLines = value });
            }
        }
    }

    // Two-way for the ⚙'s Rows spinner — the dashboard's starting height, which it grows past as widgets are added.
    public decimal DashboardRowsSetting
    {
        get => Active?.Layout.Rows ?? DashboardLayout.DefaultRows;
        set
        {
            if (Active is { } dashboard && dashboard.Type == WorkspaceType.Dashboard && (int)value != dashboard.Layout.Rows)
            {
                _ = SetDashboardLayoutAsync(dashboard.Id, dashboard.Layout with { Rows = (int)value });
            }
        }
    }

    // True when a dashboard is active and holds nothing yet — the "Add widget" empty state, not the session one.
    public bool ShowDashboardEmptyState => IsDashboardActive && WidgetPanes.Count == 0;

    // Every widget type the installed plugins contribute — what the "Add widget" picker lists. Empty until a widget-providing plugin is installed.
    public IReadOnlyList<WidgetRegistration> AvailableWidgets => _widgets?.Widgets ?? [];

    // True when at least one plugin contributes a widget; gates the "Add widget" picker so it never opens an empty list.
    public bool HasAvailableWidgets => AvailableWidgets.Count > 0;

    // Whether the session grid and its empty state apply at all — false on a dashboard, which owns the content area instead.
    public bool IsSessionsActive => Active?.Type == WorkspaceType.Sessions;

    // AC-674: whether a session has anywhere else to go — gates the sidebar's "Move to workspace" entry so it
    // never opens onto an empty list.
    public bool HasOtherSessionWorkspaces => Settings.Workspaces.Count(workspace => workspace.Type == WorkspaceType.Sessions) > 1;

    // The active workspace — what the grid renders. Never null once loaded (`WorkspaceSettings.Normalized` guarantees one).
    public Workspace? Active => Settings.Active;

    // AC-1013: The strip is always shown. It used to hide itself at a single workspace — "a lone tab is...
    public bool ShowTabStrip => true;

    // True when the active workspace hosts widgets — gates the ⚙ dashboard settings and the "Add widget" affordance.
    public bool IsDashboardActive => Active?.Type == WorkspaceType.Dashboard;

    // True when the projects overview is the active workspace (AC-162) — the host draws the project cards instead of a grid.
    public bool IsProjectsActive => Active?.Type == WorkspaceType.Projects;

    // True when the active workspace is a plugin-registered type: the host draws neither the session grid nor the
    // widget grid, but the plugin's own full-surface body (`ActivePluginBody`).
    public bool IsPluginWorkspaceActive => Active is { } active && !active.Type.IsBuiltIn;

    // Every plugin-registered workspace type — what the "+" menu offers below the two host types. Empty until a workspace-providing plugin is installed.
    public IReadOnlyList<WorkspaceTypeRegistration> AvailablePluginWorkspaceTypes => _workspaceTypes?.WorkspaceTypes ?? [];

    // True when at least one plugin contributes a workspace type — gates the "+" menu's plugin section so it never shows an empty heading.
    public bool HasAvailablePluginWorkspaceTypes => AvailablePluginWorkspaceTypes.Count > 0;

    // The "+" menu's entries: the two host types, then every plugin-registered type, in one uniform shape so the
    // menu is a single list bound to a single command (a plugin type with no vector icon falls back to a neutral
    // plugin mark).
    public IReadOnlyList<WorkspaceMenuOption> WorkspaceMenuOptions =>
    [
        new("Sessions", MaterialIconKind.ChatOutline, "AI sessions and terminals", WorkspaceType.Sessions),
        new("Dashboard", MaterialIconKind.ViewDashboardOutline, "Widgets", WorkspaceType.Dashboard),
        // The projects overview is deliberately absent: it is always open and cannot be added a second time, so
        // offering it here would be a menu entry whose only possible outcome is nothing happening.
        .. AvailablePluginWorkspaceTypes.Select(type =>
            new WorkspaceMenuOption(type.Title, type.IconKind ?? MaterialIconKind.PuzzleOutline, type.Description, new WorkspaceType(type.Id))),
    ];

    // The active plugin workspace's body, built by its plugin and cached per workspace (see
    // `_RefreshPluginBody`). Null when a host type is active, or when the active plugin type's plugin
    // is not installed — the view shows the unknown-type placeholder then (`ShowUnknownPluginWorkspace`).
    public Control? ActivePluginBody =>
        Active is { Type.IsBuiltIn: false } active ? BodyFor(active) : null;

    // True when a plugin workspace is active but its body could not be built — the plugin that registers this type
    // is not installed. The view shows a placeholder rather than an empty surface, and the body rebuilds itself the
    // moment the plugin registers (the registry raises `Changed`).
    public bool ShowUnknownPluginWorkspace =>
        IsPluginWorkspaceActive && ActivePluginBody is null;

    // AC-2024: a plugin disabled in this run has a way back the operator can name; one never seen may need installing.
    private bool _ActivePluginWasDisabled => Active is { } active && _workspaceTypes?.IsWithdrawn(active.Type.Id) == true;

    public string UnknownPluginWorkspaceTitle =>
        _ActivePluginWasDisabled ? "This workspace's plugin is disabled." : "This workspace's plugin is not installed.";

    public string UnknownPluginWorkspaceHint =>
        _ActivePluginWasDisabled
            ? "Enable the plugin in the Plugin store, and this workspace comes back."
            : "Install or enable the plugin that provides it, and this workspace comes back.";

    // AC-1711: the header-row buttons of the active plugin workspace's type, drawn on the tab strip only while a
    // workspace of that type is active. Empty for a host type or a type whose plugin is not installed.
    public IReadOnlyList<ToolbarAction> ActiveHeaderActions =>
        IsPluginWorkspaceActive && Active is { } active
            ? AvailablePluginWorkspaceTypes.FirstOrDefault(type => type.Id == active.Type.Id)?.HeaderActions ?? []
            : [];

    // AC-1751: whether the tab strip offers "⧉ Pop out" for the active workspace.
    public bool CanPopOutActive => Active is { } active && CanFloat(active);

    internal bool CanFloat(Workspace workspace) =>
        !workspace.Type.IsBuiltIn && AvailablePluginWorkspaceTypes.FirstOrDefault(type => type.Id == workspace.Type.Id)?.CanFloat == true;

    // AC-1751: the workspace into its own window. A preview is pinned first: a window never holds a preview.
    public async Task PopOutAsync(string workspaceId)
    {
        if (Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == workspaceId) is not { IsFloating: false } workspace || !CanFloat(workspace))
        {
            return;
        }

        await _ApplyAsync(Settings.WithFloating(workspaceId, true));
        (_pluginContexts.GetValueOrDefault(workspaceId) as WorkspaceContext)?.SetPreview(false);
    }

    // AC-1751: the floating workspace back to its place in the strip, active.
    public Task DockBackAsync(string workspaceId) => _ApplyAsync(Settings.WithFloating(workspaceId, false));

    // AC-1751: the body a floating workspace's window shows, the same instance its tab showed; null while its plugin is not registered.
    internal Control? BodyFor(Workspace workspace) => _EnsureBody(workspace) ? _pluginBodies[workspace.Id] : null;

    internal MarkdownFileWorkspace? FileBodyFor(Workspace workspace) =>
        _pluginBodies.GetValueOrDefault(workspace.Id) as MarkdownFileWorkspace
        ?? (_fileWorkspaceTypes.Contains(workspace.Type.Id) ? BodyFor(workspace) as MarkdownFileWorkspace : null);

    internal void RegisterFileWorkspaceType(string id)
    {
        _fileWorkspaceTypes.Add(id);
        _RefreshTabCapabilities();
    }

    internal void UnregisterFileWorkspaceType(string id)
    {
        _fileWorkspaceTypes.Remove(id);
        _RefreshTabCapabilities();
    }

    private void _RefreshTabCapabilities()
    {
        foreach (var tab in Tabs)
        {
            tab.RefreshCapabilities();
        }
    }

    // AC-2431: plugin initialization can ask for desks before the startup restore reaches them.
    public Task InitializeAsync(CancellationToken cancellationToken = default) =>
        _initialization ??= _LoadAsync(cancellationToken);

    private async Task _LoadAsync(CancellationToken cancellationToken)
    {
        if (_store is null)
        {
            return;
        }

        try
        {
            Settings = await _store.LoadAsync(cancellationToken);
        }
        catch (Exception exception)
        {
            _loadFailed = true;
            _toasts?.Add(
                $"Your saved workspaces could not be read: {exception.Message} This cockpit has started on a default one, and nothing will be saved over yours until it is restarted.",
                ToastSeverity.Error,
                actionLabel: null,
                onAction: null);
        }
    }

    // AC-1013: The Sessions workspace a new session belongs on, creating one when there is none (Raymond,...
    public string EnsureSessionWorkspace()
    {
        if (Active is { } active && active.Type == WorkspaceType.Sessions)
        {
            return active.Id;
        }

        if (Settings.Workspaces.FirstOrDefault(workspace => workspace.Type == WorkspaceType.Sessions) is { } existing)
        {
            // One exists but a dashboard is showing: switch to it, so the session appears where it was put
            // rather than somewhere the operator has to go and find.
            _ = _ApplyAsync(Settings.WithActive(existing.Id));
            return existing.Id;
        }

        var created = Workspace.Create(_UniqueName(WorkspaceType.Sessions), WorkspaceType.Sessions);
        _ = _ApplyAsync(Settings.WithWorkspace(created));
        return created.Id;
    }

    [RelayCommand]
    private Task AddWorkspaceAsync(WorkspaceType type) =>
        _ApplyAsync(Settings.WithWorkspace(Workspace.Create(_UniqueName(type), type)));

    // AC-1013: Creates a Sessions desk called `name` and returns it — the "+" menu's own act, but with the
    public async Task<Workspace> CreateSessionsWorkspaceAsync(string name)
    {
        var created = Workspace.Create(name, WorkspaceType.Sessions);
        await _ApplyAsync(Settings.WithWorkspace(created));
        return _remoteLauncher is null ? created : Settings.Active ?? throw new InvalidOperationException("The server created no workspace.");
    }

    internal async Task<Workspace> CreateWorkspaceAsync(Workspace workspace)
    {
        var created = workspace with { Id = Guid.NewGuid().ToString("n"), Name = workspace.Name.Trim(), Panes = [], IsFloating = false, PluginOwnerId = null };
        await _ApplyAsync(Settings.WithWorkspace(created));
        return created;
    }

    internal async Task<Workspace> CreatePluginSessionsWorkspaceAsync(string pluginId, string name) =>
        (await _ApplyPluginDeskAsync(settings => settings.GetOrCreatePluginSessionsWorkspace(pluginId, name)))!;

    internal async Task<bool> RenamePluginSessionsWorkspaceAsync(string pluginId, string workspaceId, string name) =>
        await _ApplyPluginDeskAsync(settings => settings.FindPluginSessionsWorkspace(pluginId, workspaceId) is { } desk
            ? desk with { Name = name }
            : null, (previous, current) => previous.Name == current.Name) is not null;

    internal async Task<bool> SetPluginSessionsWorkspaceManagerAsync(string pluginId, string workspaceId, string? paneId, Func<bool> canAssign) =>
        await _ApplyPluginDeskAsync(settings => settings.FindPluginSessionsWorkspace(pluginId, workspaceId) is { } desk && canAssign()
            ? desk with { ManagerPaneId = paneId }
            : null, (previous, current) => previous.ManagerPaneId == current.ManagerPaneId) is not null;

    internal Task SetManagerAsync(string workspaceId, string? paneId) =>
        _ApplyAsync(Settings.WithManager(workspaceId, paneId));

    internal Task UpdateWorkspaceAsync(Workspace workspace) =>
        Settings.Workspaces.FirstOrDefault(current => current.Id == workspace.Id) is { } current
            ? _ApplyAsync(Settings.WithUpdated(current.WithPresentation(workspace))) : Task.CompletedTask;

    internal Task MoveWorkspaceToIndexAsync(string workspaceId, int index) => _ApplyAsync(Settings.WithMoved(workspaceId, index));

    // AC-1013: Brings the workspace of type `workspaceTypeId` to the front, creating one when none is open
    public async Task OpenWorkspaceAsync(string workspaceTypeId)
    {
        await _OpenWorkspaceAsync(workspaceTypeId);
        WorkspaceOpened?.Invoke(this, EventArgs.Empty);
    }

    private Task _OpenWorkspaceAsync(string workspaceTypeId)
    {
        var type = WorkspaceType.FromId(workspaceTypeId);
        if (Active is { } active && active.Type == type)
        {
            return Task.CompletedTask;
        }

        if (Settings.Workspaces.FirstOrDefault(workspace => workspace.Type == type) is { } existing)
        {
            return _ApplyAsync(Settings.WithActive(existing.Id));
        }

        // Name the tab after the plugin type's registered title ("Autopilot"), the way the "+" menu does; a host
        // type has no registration, and its own id already reads as the title ("Projects").
        var title = _workspaceTypes?.WorkspaceTypes.FirstOrDefault(registration => registration.Id == type.Id)?.Title ?? type.Id;
        return _ApplyAsync(Settings.WithWorkspace(Workspace.Create(_UniqueName(title), type)));
    }

    // AC-1750: one instance of a plugin type by key, or the preview tab, which a new preview replaces in the same strip position.
    public async Task OpenWorkspaceAsync(string workspaceTypeId, WorkspaceOpenOptions options)
    {
        await _OpenWorkspaceAsync(workspaceTypeId, options);
        WorkspaceOpened?.Invoke(this, EventArgs.Empty);
    }

    private Task _OpenWorkspaceAsync(string workspaceTypeId, WorkspaceOpenOptions options)
    {
        if (options.InstanceKey is null && !options.Preview)
        {
            return _OpenWorkspaceAsync(workspaceTypeId);
        }

        var type = WorkspaceType.FromId(workspaceTypeId);
        if (options.InstanceKey is { } key
            && Settings.Workspaces.FirstOrDefault(workspace => workspace.Type == type && workspace.InstanceKey == key) is { } keyed)
        {
            // Opening a preview as a kept tab (a double-click on its row) keeps it, as VS Code does.
            return keyed.IsPreview && !options.Preview ? _PinAndShowAsync(keyed.Id) : _ApplyAsync(Settings.WithActive(keyed.Id));
        }

        var title = options.Title
            ?? _workspaceTypes?.WorkspaceTypes.FirstOrDefault(registration => registration.Id == type.Id)?.Title
            ?? type.Id;
        var created = Workspace.Create(options.InstanceKey is null ? _UniqueName(title) : title, type) with
        {
            InstanceKey = options.InstanceKey,
            IsPreview = options.Preview,
        };

        return options.Preview && Settings.Workspaces.FirstOrDefault(workspace => workspace.IsPreview) is { } preview
            ? _ApplyAsync(Settings.WithReplaced(preview.Id, created))
            : _ApplyAsync(Settings.WithWorkspace(created));
    }

    private async Task _PinAndShowAsync(string workspaceId)
    {
        await PinWorkspaceAsync(workspaceId);
        await _ApplyAsync(Settings.WithActive(workspaceId));
    }

    // AC-1750: makes a preview tab a kept one, so the next preview opens beside it. A no-op on a tab that is not a preview.
    public async Task PinWorkspaceAsync(string workspaceId)
    {
        if (Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == workspaceId) is not { IsPreview: true } preview)
        {
            return;
        }

        await _ApplyAsync(Settings.WithUpdated(preview with { IsPreview = false }));
        (_pluginContexts.GetValueOrDefault(workspaceId) as WorkspaceContext)?.SetPreview(false);
    }

    // AC-1750: a double-click on a tab pins a preview, renames a plain workspace, and leaves a keyed one alone: its body owns the title.
    public Task DoubleClickTabAsync(WorkspaceTabViewModel tab)
    {
        if (tab.IsPreview)
        {
            return PinWorkspaceAsync(tab.Id);
        }

        if (tab.CanRename)
        {
            tab.BeginRename();
        }

        return Task.CompletedTask;
    }

    private void _SetMarker(string workspaceId, WorkspaceMarker? marker)
    {
        if (marker is { } set)
        {
            _markers[workspaceId] = set;
        }
        else
        {
            _markers.Remove(workspaceId);
        }

        if (Tabs.FirstOrDefault(tab => tab.Id == workspaceId) is { } shown)
        {
            shown.Marker = marker;
        }
    }

    private Task _SetTitleAsync(string workspaceId, string title) =>
        string.IsNullOrWhiteSpace(title) || Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == workspaceId) is not { } workspace
            ? Task.CompletedTask
            : _ApplyAsync(Settings.WithUpdated(workspace with { Name = title.Trim() }));

    // AC-1013: Whether closing this workspace would do anything. False for the last one — the cockpit...
    // Answering false is what greys the ✕ and the menu entry of the last desk and of the projects overview, a fixture.
    public bool CanClose(string workspaceId) => Settings.CanClose(workspaceId);

    // AC-1972: whether the body of `workspaceId` marked its tab unsaved — the bulk-close question names those tabs.
    internal bool IsUnsaved(string workspaceId) => _markers.TryGetValue(workspaceId, out var marker) && marker == WorkspaceMarker.Unsaved;

    // AC-1972: the strip tabs a bulk close from `workspaceId`'s menu would close, and the ones in its reach that stay
    // because they cannot close. The last-workspace rule is CloseWorkspaceAsync's own re-check, per close.
    public (IReadOnlyList<Workspace> Closing, IReadOnlyList<Workspace> Staying) BulkCloseScope(BulkClose action, string workspaceId)
    {
        var strip = Settings.Workspaces.Where(workspace => !workspace.IsFloating).ToList();
        var index = strip.FindIndex(workspace => workspace.Id == workspaceId);
        if (index < 0)
        {
            return ([], []);
        }

        var reach = action switch
        {
            BulkClose.Others => strip.Where(workspace => workspace.Id != workspaceId).ToList(),
            BulkClose.ToTheRight => strip.Skip(index + 1).ToList(),
            _ => strip,
        };
        var closing = reach.Where(workspace => CanClose(workspace.Id)).ToList();
        return (closing, [.. reach.Where(workspace => !closing.Contains(workspace))]);
    }

    internal bool HasCloseGuards =>_pluginContexts.Values.OfType<WorkspaceContext>().Any(context => context.HasCloseGuard);

    public Task<bool> ConfirmCloseAsync(string workspaceId) =>
        (_pluginContexts.GetValueOrDefault(workspaceId) as WorkspaceContext)?.ConfirmCloseAsync() ?? Task.FromResult(true);

    // AC-2025: whether an open workspace of this plugin asks before it closes. A live update closes them without asking.
    internal bool HasGuardedPluginWorkspace(string pluginId)
    {
        var types = _workspaceTypes?.TypesOf(pluginId) ?? [];
        return Settings.Workspaces.Any(workspace =>
            types.Contains(workspace.Type.Id) && (_pluginContexts.GetValueOrDefault(workspace.Id) as WorkspaceContext)?.HasCloseGuard == true);
    }

    // AC-2024: the guards of every open workspace of this plugin, stopping at the first the operator declines.
    public async Task<bool> ConfirmPluginWorkspacesCloseAsync(string pluginId)
    {
        var types = _workspaceTypes?.TypesOf(pluginId) ?? [];
        foreach (var workspace in Settings.Workspaces.Where(workspace => types.Contains(workspace.Type.Id)).ToList())
        {
            if (!await ConfirmCloseAsync(workspace.Id).ConfigureAwait(true))
            {
                return false;
            }
        }

        return true;
    }

    public async Task<bool> ConfirmCloseAllAsync()
    {
        var confirmed = new Dictionary<WorkspaceContext, long>();
        while (true)
        {
            var context = _pluginContexts.Values.OfType<WorkspaceContext>().FirstOrDefault(candidate =>
                candidate.HasCloseGuard && (!confirmed.TryGetValue(candidate, out var version) || version != candidate.CloseGuardVersion));
            if (context is null)
            {
                return true;
            }
            var currentVersion = context.CloseGuardVersion;
            if (!await context.ConfirmCloseAsync().ConfigureAwait(true))
            {
                return false;
            }
            confirmed[context] = currentVersion;
        }
    }

    internal Task CloseConfirmedAsync(string workspaceId) => _ApplyAsync(Settings.WithoutWorkspace(workspaceId));

    [RelayCommand]
    private async Task CloseWorkspaceAsync(string workspaceId)
    {
        if (CanClose(workspaceId) && await ConfirmCloseAsync(workspaceId).ConfigureAwait(true))
        {
            await CloseConfirmedAsync(workspaceId).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private Task SelectWorkspaceAsync(string workspaceId) => _ApplyAsync(Settings.WithActive(workspaceId));

    // AC-1306: the sidebar tree's chevron. Collapsing is the one gesture on that node that walks nowhere, so it
    // deliberately does not go through `SelectWorkspaceAsync` — the rest of the node does.
    [RelayCommand]
    private Task ToggleSidebarCollapsedAsync(string workspaceId) =>
        _ApplyAsync(Settings.WithSidebarCollapsed(workspaceId, !IsSidebarCollapsed(workspaceId)));

    // Whether the sidebar tree draws `workspaceId`'s node closed.
    public bool IsSidebarCollapsed(string workspaceId) => Settings.CollapsedSidebarWorkspaceIds.Contains(workspaceId);

    // Drops a dragged tab at `targetIndex` in the strip (Raymond, 2026-07-15). Persists, so
    // the order you arranged is the order you come back to; the selection stays where it was, since
    // rearranging the desks is not the same as walking to another one.
    public Task MoveWorkspaceAsync(string workspaceId, int targetIndex) =>
        _ApplyAsync(Settings.WithMoved(workspaceId, _WorkspaceIndexOfTab(targetIndex)));

    // AC-1751: a strip position as a position among all workspaces, since a floating one has no tab.
    private int _WorkspaceIndexOfTab(int tabIndex) =>
        Tabs.Count == 0
            ? tabIndex
            : Settings.Workspaces.ToList().FindIndex(workspace => workspace.Id == Tabs[Math.Clamp(tabIndex, 0, Tabs.Count - 1)].Id);

    // Ctrl+Shift+Left — the previous workspace, wrapping past the first (Raymond, 2026-07-15).
    [RelayCommand]
    private Task SelectPreviousWorkspaceAsync() => _ApplyAsync(Settings.WithSteppedActive(-1));

    // Ctrl+Shift+Right — the next workspace, wrapping past the last.
    [RelayCommand]
    private Task SelectNextWorkspaceAsync() => _ApplyAsync(Settings.WithSteppedActive(1));

    // Renames a desk and persists it. Public because the tab strip is no longer the only caller — the assistant
    // renames one too (AC-592) — and a command executed from code hides whether it was awaited.
    [RelayCommand]
    public Task RenameWorkspaceAsync((string WorkspaceId, string Name) rename)
    {
        if (Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == rename.WorkspaceId) is not { } workspace
            || string.IsNullOrWhiteSpace(rename.Name))
        {
            return Task.CompletedTask;
        }

        return _ApplyAsync(Settings.WithUpdated(workspace with { Name = rename.Name.Trim() }));
    }

    // Applies a dashboard's grid settings (its ⚙). Ignored for a Sessions workspace, which has no grid to set.
    public Task SetDashboardLayoutAsync(string workspaceId, DashboardLayout layout)
    {
        if (Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == workspaceId) is not { } dashboard || dashboard.Type != WorkspaceType.Dashboard)
        {
            return Task.CompletedTask;
        }

        return _ApplyAsync(Settings.WithUpdated(dashboard with { Layout = layout.Clamped() }));
    }

    // AC-1013: Overrides how this Sessions workspace arranges its panes, or hands it back to Options —...
    public Task SetSessionLayoutAsync(string workspaceId, bool? singleSession, bool? stackVertically, double? focusRailWeight, bool? focusRailLayout)
    {
        if (Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == workspaceId) is not { } sessions || sessions.Type != WorkspaceType.Sessions)
        {
            return Task.CompletedTask;
        }

        return _ApplyAsync(Settings.WithUpdated(sessions with
        {
            SingleSessionLayout = singleSession,
            StackSessionsVertically = stackVertically,
            FocusRailWeight = focusRailWeight,
            FocusRailLayout = focusRailLayout,
        }));
    }

    // Places a widget on the active dashboard, at the first free cell its size fits
    // (`DashboardGridMath.PlaceNext`). Ignored unless a dashboard is active — a Sessions
    // workspace cannot hold a widget, and the affordance that calls this is hidden there anyway.
    public Task AddWidgetAsync(string widgetId, int columnSpan = 1, int rowSpan = 1)
    {
        if (Active is not { } dashboard || dashboard.Type != WorkspaceType.Dashboard)
        {
            return Task.CompletedTask;
        }

        var cell = DashboardGridMath.PlaceNext([.. dashboard.Panes.Select(pane => pane.Cell)], dashboard.Layout, columnSpan, rowSpan);
        var pane = new WorkspacePane(Guid.NewGuid().ToString("n"), PaneKind.Widget) { WidgetId = widgetId, Cell = cell };
        return _ApplyAsync(Settings.WithUpdated(dashboard.WithPane(pane)));
    }

    // Places a widget picked from the "Add widget" list, at the size its type asks for.
    [RelayCommand]
    private Task PlaceWidgetAsync(WidgetRegistration? registration) =>
        registration is null
            ? Task.CompletedTask
            : AddWidgetAsync(registration.Id, registration.DefaultColumnSpan, registration.DefaultRowSpan);

    // Adds a workspace from the "+" menu — a host type or a plugin type alike, since the menu option carries the type either way.
    [RelayCommand]
    private Task AddWorkspaceOptionAsync(WorkspaceMenuOption? option) =>
        option is null
            ? Task.CompletedTask
            : _ApplyAsync(Settings.WithWorkspace(Workspace.Create(_UniqueName(option.Title), option.Type)));

    // AC-1013: Moves a widget from the dashboard showing to another one (F5): dragged onto its tab, it...
    public async Task<bool> MovePaneToWorkspaceAsync(string paneId, string targetWorkspaceId)
    {
        if (Active is not { } source || source.Type != WorkspaceType.Dashboard
            || source.Id == targetWorkspaceId
            || source.Panes.FirstOrDefault(pane => pane.Id == paneId) is not { } moving
            || Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == targetWorkspaceId) is not { } target || target.Type != WorkspaceType.Dashboard)
        {
            return false;
        }

        var cell = DashboardGridMath.PlaceNext(
            [.. target.Panes.Select(pane => pane.Cell)],
            target.Layout,
            moving.Cell.ColumnSpan,
            moving.Cell.RowSpan);

        await _ApplyAsync(Settings
            .WithUpdated(source.WithoutPane(paneId))
            .WithUpdated(target.WithPane(moving with { Cell = cell })));

        return true;
    }

    // AC-674: counterpart to MovePaneToWorkspaceAsync for AI-session/terminal panes — same one-write, pane-keeps-
    // its-id rules, so a moved session is re-desked, not rebuilt.
    // False when the move does not apply: same desk, either workspace missing, or the target rejects the pane's kind.
    public async Task<bool> MoveSessionPaneToWorkspaceAsync(string sourceWorkspaceId, string paneId, string targetWorkspaceId)
    {
        if (sourceWorkspaceId == targetWorkspaceId
            || Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == sourceWorkspaceId) is not { } source
            || source.Panes.FirstOrDefault(pane => pane.Id == paneId) is not { } moving
            || Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == targetWorkspaceId) is not { } target
            || !WorkspaceTypeRules.Accepts(target.Type, moving.Kind))
        {
            return false;
        }

        await _ApplyAsync(Settings
            .WithUpdated(source.WithoutPane(paneId))
            .WithUpdated(target.WithPane(moving)));

        return true;
    }

    // Removes a pane from the active workspace (the pane's ✕).
    public Task RemovePaneAsync(string paneId) =>
        Active is not { } workspace ? Task.CompletedTask : _ApplyAsync(Settings.WithUpdated(workspace.WithoutPane(paneId)));

    // Removes a pane from a specific workspace by id, whether or not it is the one on screen (AC-410): a session
    // on a Sessions desk the operator is not currently looking at must still lose its persisted pane record when
    // it closes. A no-op when `workspaceId` names no workspace.
    public Task RemovePaneAsync(string workspaceId, string paneId) =>
        Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == workspaceId) is not { } workspace
            ? Task.CompletedTask
            : _ApplyAsync(Settings.WithUpdated(workspace.WithoutPane(paneId)));

    // AC-1013: Adds a pane to a specific workspace by id (AC-410) — the counterpart to
    public Task AddPaneAsync(string workspaceId, WorkspacePane pane) =>
        Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == workspaceId) is not { } workspace
            ? Task.CompletedTask
            : _ApplyAsync(Settings.WithUpdated(workspace.WithPane(pane)));

    // AC-1013: Updates a persisted AI-session pane's title and whether it was chosen (AC-514) — the...
    public Task RenamePaneAsync(string workspaceId, string paneId, string title, bool nameIsChosen) =>
        Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == workspaceId) is not { } workspace
            ? Task.CompletedTask
            : _ApplyAsync(Settings.WithUpdated(workspace.WithPaneRenamed(paneId, title, nameIsChosen)));

    // Moves a pane to `cell` after a drag. Position only — the pane itself is never rebuilt, which is what keeps a dragged terminal from losing its pty (leermoment 2026-07-13).
    public Task MovePaneAsync(string paneId, GridCell cell) =>
        Active is not { } workspace ? Task.CompletedTask : _ApplyAsync(Settings.WithUpdated(workspace.WithPaneMoved(paneId, cell)));

    // AC-1013: Drops a dragged widget on a cell: the cell takes it, or its occupant swaps places with it
    public Task DropPaneAsync(string paneId, int column, int row)
    {
        if (Active is not { } dashboard || dashboard.Type != WorkspaceType.Dashboard
            || DashboardGridMath.Drop([.. dashboard.Panes.Select(pane => (pane.Id, pane.Cell))], paneId, (column, row), dashboard.Layout) is not { } arranged)
        {
            return Task.CompletedTask;
        }

        var updated = dashboard with
        {
            Panes = [.. dashboard.Panes.Select(pane => pane with { Cell = arranged.First(entry => entry.Id == pane.Id).Cell })],
        };

        return _ApplyAsync(Settings.WithUpdated(updated));
    }

    // Resizes a widget by dragging its corner: the cell under the pointer becomes its new bottom-right. A size
    // that would leave the grid or cover a neighbour is refused, so the pane stops at the obstacle and keeps
    // its last good size (`DashboardGridMath.Resize`).
    public Task ResizePaneAsync(string paneId, int column, int row)
    {
        if (Active is not { } dashboard || dashboard.Type != WorkspaceType.Dashboard
            || DashboardGridMath.Resize([.. dashboard.Panes.Select(pane => (pane.Id, pane.Cell))], paneId, (column, row), dashboard.Layout) is not { } resized)
        {
            return Task.CompletedTask;
        }

        return _ApplyAsync(Settings.WithUpdated(dashboard.WithPaneMoved(paneId, resized)));
    }

    // AC-1013: The active dashboard as a file. Credentials are dropped on the way out (`DashboardExporter`),
    public string? ExportActiveDashboard()
    {
        if (Active is not { } dashboard || dashboard.Type != WorkspaceType.Dashboard || _widgets is null)
        {
            return null;
        }

        var export = DashboardExporter.ToExport(dashboard, _ConfigOf, new SecretFields(_widgets.DeclaredSecretKeys));
        return JsonSerializer.Serialize(export, _FileJson);
    }

    // Adds a dashboard from an exported file. Returns what came of it — including the widget types this
    // cockpit does not have, which were skipped — or null when the file is not one this build can read.
    public async Task<DashboardImport?> ImportDashboardAsync(string json)
    {
        DashboardExport? export;
        try
        {
            export = JsonSerializer.Deserialize<DashboardExport>(json, _FileJson);
        }
        catch (JsonException)
        {
            // A file that is not a dashboard is a thing to say so about, not to throw over.
            return null;
        }

        if (export is null || !DashboardExporter.CanRead(export) || _widgets is null)
        {
            return null;
        }

        var import = DashboardExporter.FromExport(export, _widgets.IsInstalled, _UniqueName(export.Name));

        // AC-1013: Read before anything lands. A widget's settings travel as the raw JSON it wrote, so a file...
        Dictionary<string, IReadOnlyDictionary<string, JsonElement>> settings = [];
        try
        {
            foreach (var (paneId, config) in import.Config)
            {
                settings[paneId] = config.ToDictionary(
                    entry => entry.Key,
                    entry => JsonSerializer.Deserialize<JsonElement>(entry.Value));
            }
        }
        catch (JsonException)
        {
            return null;
        }

        await _ApplyAsync(Settings.WithWorkspace(import.Workspace));

        // After the workspace lands, so the instances exist to write to.
        foreach (var (paneId, config) in settings)
        {
            if (WidgetPanes.FirstOrDefault(pane => pane.Id == paneId) is { } placed)
            {
                placed.WriteConfig(config);
            }
        }

        return import;
    }

    // A name that does not collide with what is already there — importing the same dashboard twice gives "Monitoring" and "Monitoring 2", not two of the same tab.
    private string _UniqueName(string preferred)
    {
        var baseName = string.IsNullOrWhiteSpace(preferred) ? "Dashboard" : preferred.Trim();
        if (Settings.Workspaces.All(workspace => workspace.Name != baseName))
        {
            return baseName;
        }

        for (var suffix = 2; ; suffix++)
        {
            var candidate = $"{baseName} {suffix}";
            if (Settings.Workspaces.All(workspace => workspace.Name != candidate))
            {
                return candidate;
            }
        }
    }

    private IReadOnlyDictionary<string, string> _ConfigOf(string paneId) =>
        WidgetPanes.FirstOrDefault(pane => pane.Id == paneId)?.ReadConfig() ?? new Dictionary<string, string>();

    private static readonly JsonSerializerOptions _FileJson = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    // AC-1013: Puts `settings` on screen and on disk — every change here settles through this one path.
    private async Task _ApplyAsync(WorkspaceSettings settings)
    {
        if (ReferenceEquals(settings, Settings))
        {
            return;
        }

        // AC-1751: walking to a floating workspace raises its window; the strip keeps its active tab.
        if (settings.ActiveWorkspaceId != Settings.ActiveWorkspaceId
            && settings.Workspaces.FirstOrDefault(workspace => workspace.Id == settings.ActiveWorkspaceId) is { IsFloating: true } floating)
        {
            FloatingWorkspaceShown?.Invoke(this, floating.Id);
            settings = settings with { ActiveWorkspaceId = Settings.ActiveWorkspaceId };
        }

        if (_remoteLauncher is not null)
        {
            await _ApplyRemoteAsync(Settings, settings);
            return;
        }

        Settings = settings;
        if (_store is null || _loadFailed)
        {
            return;
        }

        await _workspaceSaves.WaitAsync();
        try
        {
            await _store.SaveAsync(Settings);
        }
        catch (Exception exception)
        {
            // Left on screen rather than reverted: the operator is mid-gesture, and yanking the widget back under
            // their pointer explains nothing. What they need is to know it did not land, while it is still theirs
            // to retry.
            _toasts?.Add(
                $"This workspace change could not be saved: {exception.Message} It is on screen, but it will be gone after a restart.",
                ToastSeverity.Error,
                actionLabel: null,
                onAction: null);
        }
        finally
        {
            _workspaceSaves.Release();
        }
    }

    private async Task<Workspace?> _ApplyPluginDeskAsync(
        Func<WorkspaceSettings, Workspace?> change, Func<Workspace, Workspace, bool>? canReapply = null)
    {
        await InitializeAsync();
        await _workspaceSaves.WaitAsync();
        try
        {
            if (_loadFailed || _remoteLauncher is not null)
            {
                throw new InvalidOperationException("This desktop cannot persist plugin-owned desks.");
            }

            if (change(Settings) is not { } desk)
            {
                return null;
            }

            var previous = Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == desk.Id);
            if (previous != desk)
            {
                if (_store is not null)
                {
                    await _store.SaveAsync(_ApplyDesk(Settings));
                }

                Settings = _ApplyDesk(Settings);
            }

            return desk;

            // Operator changes made during the save take precedence in the next snapshot.
            WorkspaceSettings _ApplyDesk(WorkspaceSettings settings)
            {
                if (previous is null)
                {
                    return settings.WithWorkspace(desk, activate: false);
                }

                var current = settings.Workspaces.FirstOrDefault(workspace => workspace.Id == desk.Id);
                return current is not null && canReapply?.Invoke(previous, current) == true && change(settings) is { } updated
                    ? settings.WithUpdated(updated)
                    : settings;
            }
        }
        finally
        {
            _workspaceSaves.Release();
        }
    }

    partial void OnSettingsChanged(WorkspaceSettings value)
    {
        Changed?.Invoke(this, EventArgs.Empty);
        _RefreshTabs();
        _RefreshWidgetPanes();
        _RefreshPluginBody();
        OnPropertyChanged(nameof(OpenItems));
        OnPropertyChanged(nameof(HasOpenItems));
        OnPropertyChanged(nameof(Active));
        OnPropertyChanged(nameof(ShowTabStrip));
        OnPropertyChanged(nameof(IsDashboardActive));
        OnPropertyChanged(nameof(IsSessionsActive));
        OnPropertyChanged(nameof(HasOtherSessionWorkspaces));
        OnPropertyChanged(nameof(IsProjectsActive));
        OnPropertyChanged(nameof(IsPluginWorkspaceActive));
        OnPropertyChanged(nameof(ActivePluginBody));
        OnPropertyChanged(nameof(ShowUnknownPluginWorkspace));
        OnPropertyChanged(nameof(UnknownPluginWorkspaceTitle));
        OnPropertyChanged(nameof(UnknownPluginWorkspaceHint));
        OnPropertyChanged(nameof(ActiveHeaderActions));
        OnPropertyChanged(nameof(ShowDashboardEmptyState));
        OnPropertyChanged(nameof(DashboardRows));
        OnPropertyChanged(nameof(DashboardColumns));
        OnPropertyChanged(nameof(DashboardColumnsSetting));
        OnPropertyChanged(nameof(DashboardRowsSetting));
        OnPropertyChanged(nameof(DashboardShowGridLines));
    }

    // Rebuilds the active dashboard's panes. A pane whose widget type no longer resolves is skipped rather
    // than fatal: uninstalling or disabling a plugin leaves its widgets behind in a saved dashboard, and that
    // must cost the operator the pane, not the workspace.
    private void _RefreshWidgetPanes()
    {
        if (_widgets is null || Active is not { } dashboard || dashboard.Type != WorkspaceType.Dashboard)
        {
            WidgetPanes.Clear();
            return;
        }

        // AC-1013: Reconcile rather than rebuild. Clearing and re-creating every pane on any change threw away...
        var wanted = dashboard.Panes
            .Where(pane => pane.WidgetId is { } widgetId && _widgets.IsInstalled(widgetId))
            .ToList();

        foreach (var stale in WidgetPanes.Where(existing => wanted.All(pane => pane.Id != existing.Id)).ToList())
        {
            WidgetPanes.Remove(stale);
        }

        foreach (var pane in wanted)
        {
            if (WidgetPanes.FirstOrDefault(existing => existing.Id == pane.Id) is { } known)
            {
                // Only the placement can have changed; the widget behind it is the same instance.
                known.Pane = pane;
                continue;
            }

            if (_widgets.CreateInstance(pane.WidgetId!, pane.Id) is { } instance)
            {
                WidgetPanes.Add(new WidgetPaneViewModel(pane, instance.Registration, instance.Context));
            }

            // A pane whose widget type does not resolve is skipped, not fatal: uninstalling or disabling a
            // plugin leaves its widgets behind in a saved dashboard, and that must cost the pane, not the
            // workspace. It reappears when the plugin registers (the registry raises Changed).
        }
    }

    // AC-1013: Builds the active plugin workspace's body once and keeps it, and drops the bodies of...
    private void _RefreshPluginBody()
    {
        // The embedded sessions of a closed plugin workspace are torn down by the shell's CloseForWorkspace; here
        // we release the cached control so a reused id cannot show a stale body.
        foreach (var staleId in _pluginBodies.Keys.Where(_BodyIsStale).ToList())
        {
            // The workspace is really gone (not just switched away from): tell its body so a long-running job (Autopilot's
            // autonomous run) is cancelled and torn down, before the cached control is released.
            if (_pluginContexts.TryGetValue(staleId, out var context) && context is WorkspaceContext concrete)
            {
                concrete.RaiseClosed();
            }

            _pluginContexts.Remove(staleId);
            _pluginBodies.Remove(staleId);
            _markers.Remove(staleId);
        }

        if (Active is { } active && !active.Type.IsBuiltIn)
        {
            _EnsureBody(active);
        }
    }

    // AC-2024: a workspace can stay while its plugin left; the body then goes, and the tab shows the placeholder.
    private bool _BodyIsStale(string workspaceId) =>
        Settings.Workspaces.FirstOrDefault(workspace => workspace.Id == workspaceId) is not { } workspace
        || _workspaceTypes?.IsRegistered(workspace.Type.Id) == false;

    // Builds a plugin workspace's body once; false while the plugin of its type is not registered.
    private bool _EnsureBody(Workspace workspace)
    {
        if (_pluginBodies.ContainsKey(workspace.Id))
        {
            return true;
        }

        if (_workspaceTypes?.CreateBody(workspace.Type.Id, workspace.Id) is not { } built)
        {
            return false;
        }

        if (built.Context is WorkspaceContext context)
        {
            var workspaceId = workspace.Id;
            context.InstanceKey = workspace.InstanceKey;
            context.SetPreview(workspace.IsPreview);
            context.TitleSet = title => _ = _SetTitleAsync(workspaceId, title);
            context.MarkerSet = marker => _SetMarker(workspaceId, marker);
            context.PinRequested = () => _ = PinWorkspaceAsync(workspaceId);
        }

        _pluginContexts[workspace.Id] = built.Context;
        _pluginBodies[workspace.Id] = built.Registration.CreateBody(built.Context);
        return true;
    }

    private void _RefreshTabs()
    {
        Tabs.Clear();
        foreach (var workspace in Settings.Workspaces.Where(workspace => !workspace.IsFloating))
        {
            Tabs.Add(new WorkspaceTabViewModel(workspace, isActive: workspace.Id == Active?.Id, owner: this, icon: _IconFor(workspace))
            {
                Marker = _markers.TryGetValue(workspace.Id, out var marker) ? marker : null,
            });
        }
    }

    // The tab icon for a workspace: a plugin type's own registered icon, else the host default the tab view model carries for a Sessions/Dashboard workspace (null keeps that default).
    private MaterialIconKind? _IconFor(Workspace workspace) =>
        workspace.Type.IsBuiltIn
            ? null
            : _workspaceTypes?.WorkspaceTypes.FirstOrDefault(type => type.Id == workspace.Type.Id)?.IconKind;

    // AC-1013: "Dashboard", then "Dashboard 2", … — a name the operator can rename, but never a strip of...
    private string _UniqueName(WorkspaceType type) => _UniqueName(type.Id);
}

// AC-1972: the three bulk closes under Close in a tab's context menu.
public enum BulkClose
{
    Others,
    ToTheRight,
    All,
}

// AC-1972: the workspaces a bulk close closes, how many of them have something to lose, and the one question for them.
internal sealed record BulkClosePlan(IReadOnlyList<string> WorkspaceIds, int Count, string Title, string Message);
