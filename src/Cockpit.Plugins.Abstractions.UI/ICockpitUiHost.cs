using Avalonia.Controls;
using Cockpit.Plugins.Abstractions.CompanionTools;
using Cockpit.Plugins.Abstractions.Consent;
using Cockpit.Plugins.Abstractions.Docking;
using Cockpit.Plugins.Abstractions.ManagedCli;
using Cockpit.Plugins.Abstractions.Mcp;
using Cockpit.Plugins.Abstractions.Notifications;
using Cockpit.Plugins.Abstractions.Profiles;
using Cockpit.Plugins.Abstractions.Projects;
using Cockpit.Plugins.Abstractions.Sessions;
using Cockpit.Plugins.Abstractions.UI.Onboarding;
using Cockpit.Plugins.Abstractions.Widgets;
using Cockpit.Plugins.Abstractions.Workspaces;
using Material.Icons;

namespace Cockpit.Plugins.Abstractions.UI;

// AC-1389: what the host offers a plugin's UI part in ICockpitPluginUi.InitializeUi. A member is here when it
// means nothing without a window; the rest is ICockpitHost's. No Services on purpose: the UI part reaches its
// backend part through Channel only, so what works in-process keeps working when the backend is remote.
public interface ICockpitUiHost
{
    Settings.IPluginSyncCategory? AddSyncCategory(string key, string title, string description) => null;
    Task OpenSyncOptionsAsync() => Task.CompletedTask;

    /// <summary>Names the fixed server context of this window, or null for a local window.</summary>
    string? RemoteServer => null;

    /// <summary>
    /// This plugin's own channel to its backend part: invoke the actions it handles, subscribe to what it publishes.
    /// </summary>
    IPluginUiChannel Channel { get; }

    /// <summary>
    /// The plugin's storage — the same slice its backend part reads through <see cref="ICockpitHost.Storage"/>.
    /// </summary>
    IPluginStorage Storage { get; }

    /// <summary>
    /// Registers the plugin's settings view, opened from the gear next to the plugin in the plugin manager. Call at most once.
    /// </summary>
    void AddSettings(Func<Control> createView);

    /// <summary>
    /// Registers the settings view under <paramref name="category"/> in the Options window's navigation.
    /// </summary>
    void AddSettings(Func<Control> createView, string category);

    /// <summary>
    /// Whether this plugin registered a settings view.
    /// </summary>
    bool HasSettings { get; }

    /// <summary>
    /// Opens the Options window on this plugin's settings.
    /// </summary>
    Task ShowSettingsAsync();

    /// <summary>
    /// Runs <paramref name="callback"/> after the operator saved this plugin's settings.
    /// </summary>
    void OnSettingsSaved(Action callback);

    /// <summary>
    /// Awaits <paramref name="callback"/> after the operator saved this plugin's settings, before the host counts the
    /// save as done (AC-1891). For a callback that calls the plugin's own channel. The default body, for an
    /// implementation that predates it, runs the callback without waiting for it.
    /// </summary>
    void OnSettingsSaved(Func<Task> callback) => OnSettingsSaved(() => { _ = callback(); });

    /// <summary>
    /// Registers the view an admin opens from Admin → Plugins → Settings for a server this plugin is installed on
    /// (AC-1511). <paramref name="createView"/> gets a channel to this plugin's backend part on that server, not the
    /// one in this window's own process; it carries invokes only. Default no-op, so existing hosts keep compiling.
    /// </summary>
    void AddServerSettings(Func<IPluginUiChannel, Control> createView)
    {
    }

    /// <summary>
    /// Offers a way to begin on the first-run wizard's "How do you want to start?" step, next to the host's own
    /// choices. Default no-op, so existing hosts keep compiling.
    /// </summary>
    void AddFirstStartRoute(FirstStartRoute route)
    {
    }

    /// <summary>
    /// Adds a launcher button to the left menu; clicking runs <paramref name="onInvoke"/>.
    /// </summary>
    void AddSideMenuButton(string title, Action onInvoke);

    /// <summary>
    /// Adds a launcher button to the left menu with a host-rendered material icon. An older host shows it without.
    /// </summary>
    void AddSideMenuButton(string title, Action onInvoke, MaterialIconKind iconKind) =>
        AddSideMenuButton(title, onInvoke);

    /// <summary>
    /// Adds a launcher button to the left menu with a live counter the plugin updates through the returned badge.
    /// </summary>
    SideMenuButtonBadge AddSideMenuButtonWithBadge(string title, Action onInvoke);

    /// <summary>
    /// Adds a launcher with a live badge and a host-rendered material icon.
    /// </summary>
    SideMenuButtonBadge AddSideMenuButtonWithBadge(string title, Action onInvoke, MaterialIconKind iconKind) =>
        AddSideMenuButtonWithBadge(title, onInvoke);

    /// <summary>
    /// Adds an inline section to the left menu, under the session list.
    /// </summary>
    void AddSideMenuSection(string title, Func<Control> createView);

    /// <summary>
    /// Adds a small control to every session's header bar, built once per session panel on the UI thread.
    /// </summary>
    void AddSessionHeaderItem(Func<IPluginSessionContext, Control> createView);

    /// <summary>
    /// Adds a banner under every session's transcript, built once per session panel on the UI thread.
    /// </summary>
    void AddSessionBanner(Func<IPluginSessionContext, Control> createView);

    /// <summary>
    /// Adds an action to the menu in every session's header, handed the session it was invoked from.
    /// </summary>
    void AddSessionHeaderAction(PluginSessionAction action);

    /// <summary>
    /// Adds a button to the Sessions toolbar.
    /// </summary>
    void AddToolbarAction(ToolbarAction action);

    /// <summary>
    /// Registers a keyboard shortcut.
    /// </summary>
    void AddShortcut(PluginShortcut shortcut);

    /// <summary>
    /// Registers a way to pick an earlier conversation to resume from the New-session dialog.
    /// </summary>
    void AddConversationPicker(ConversationPickerRegistration picker);

    /// <summary>
    /// Registers the add/edit-profile view for <paramref name="providerId"/>, one of this plugin's session
    /// providers; the argument is the profile's config JSON when editing, null when adding. Replaces the view
    /// factory the backend part put on its provider registration.
    /// </summary>
    void AddProviderConfigView(string providerId, Func<string?, IPluginProviderConfigView> createView);

    /// <summary>
    /// Contributes a panel type to the dashboard.
    /// </summary>
    void AddWidget(WidgetRegistration registration);

    /// <summary>
    /// Contributes a panel to the dock rail.
    /// </summary>
    void AddDockPanel(DockPanelRegistration registration);

    /// <summary>
    /// Shows a dock panel this plugin registered: opened in the rail, or its window raised when it floats. Does nothing
    /// for a panel another plugin registered or an unknown id. Host 0.113.0 and later; an older host does nothing.
    /// </summary>
    Task OpenDockPanelAsync(string panelId) => Task.CompletedTask;

    /// <summary>
    /// Shows one line of this plugin's own text in the status bar ("Browser · profile Raymond · 3 tabs"), replacing
    /// the line it showed before; null or blank removes it. Long text is cut. Host 0.116.0 and later; an older host
    /// and a server show nothing.
    /// </summary>
    void SetStatusText(string? text)
    {
    }

    /// <summary>Sets status text with a semantic badge tone. UI SDK 3.21.0, host 0.142.0; older hosts keep their default colour.</summary>
    void SetStatusText(string? text, SideMenuButtonBadgeTone tone) => SetStatusText(text);

    /// <summary>
    /// Makes the status text a button: a click opens the control <paramref name="createPopup"/> builds, above the status bar,
    /// and the action it is handed closes it. The plugin keeps the control current while it is open. Pass the same delegate
    /// each time, since a different one counts as a changed line. UI SDK 3.24.0, host 0.158.0; an older host and a
    /// server show plain text.
    /// </summary>
    void SetStatusText(string? text, SideMenuButtonBadgeTone tone, Func<Action, Control>? createPopup) => SetStatusText(text, tone);

    /// <summary>
    /// Contributes a tool to the companion window.
    /// </summary>
    void AddCompanionTool(CompanionToolRegistration registration);

    /// <summary>
    /// Contributes a workspace type the operator can open as a tab.
    /// </summary>
    void AddWorkspaceType(WorkspaceTypeRegistration registration);

    /// <summary>
    /// Opens (or focuses) a workspace of the type this plugin registered under <paramref name="workspaceTypeId"/>.
    /// </summary>
    Task OpenWorkspaceAsync(string workspaceTypeId);

    /// <summary>
    /// Opens (or focuses) one instance of this plugin's workspace type <paramref name="workspaceTypeId"/>, by its key or as
    /// the preview tab (see <see cref="WorkspaceOpenOptions"/>). An older host opens the type as <see cref="OpenWorkspaceAsync(string)"/> does.
    /// </summary>
    Task OpenWorkspaceAsync(string workspaceTypeId, WorkspaceOpenOptions options) => OpenWorkspaceAsync(workspaceTypeId);

    /// <summary>The open instances of this plugin's workspace type that carry an instance key, in the main window and in their own windows; host 0.138.0+.</summary>
    IReadOnlyList<OpenWorkspaceInstance> GetOpenWorkspaces(string workspaceTypeId) => [];

    /// <summary>Raised when a workspace is opened, closed, pinned, floated or docked; host 0.138.0+.</summary>
    event EventHandler OpenWorkspacesChanged
    {
        add { }
        remove { }
    }

    /// <summary>Registers a host-owned Markdown file workspace bound to this plugin's channel; host 0.137.0+.</summary>
    void AddFileWorkspaceType(string workspaceTypeId, string title)
    {
    }

    /// <summary>
    /// Adds the host's file browser to the dock rail over this plugin's file source, on this computer and on each server
    /// this desktop manages; register the workspace type first. UI SDK 3.27.0, host 0.168.0; an older host does nothing.
    /// </summary>
    void AddFileBrowser(Files.FileBrowserRegistration registration)
    {
    }

    /// <summary>Opens or focuses a file without replacing its document, undo history or unsaved changes.</summary>
    Task OpenFileWorkspaceAsync(string workspaceTypeId, Files.FileWorkspaceOpenOptions options) => Task.CompletedTask;

    /// <summary>
    /// The live view of the embedded session <paramref name="paneId"/> (see <see cref="IEmbeddedSession"/>), the
    /// same control on every call, and a control has one parent, so place it in one spot. Null when no such
    /// embedded session is open; a session in the grid is not embedded.
    /// </summary>
    Control? CreateEmbeddedSessionView(string paneId);

    /// <summary>
    /// Shows <paramref name="createContent"/> in a dialog and completes when it closes.
    /// </summary>
    Task ShowDialogAsync(string title, Func<Control> createContent, double width = 720, double height = 560);

    /// <summary>
    /// Shows a dialog, or focuses the one already open under <paramref name="singleInstanceKey"/>.
    /// </summary>
    Task ShowDialogAsync(string title, Func<Control> createContent, string singleInstanceKey, double width = 720, double height = 560);

    /// <summary>
    /// Opens the New-session dialog, optionally prefilled; <paramref name="onStarted"/> gets the new pane id.
    /// </summary>
    Task ShowNewSessionDialogAsync(NewSessionPrefill? prefill = null, Action<string>? onStarted = null, Action? onCancelled = null);

    /// <summary>
    /// Renders <paramref name="markdown"/> the way the cockpit renders its own.
    /// </summary>
    Control CreateMarkdownView(string markdown);

    /// <summary>A live-preview Markdown editor over <paramref name="markdown"/>; null on a host without one.</summary>
    IMarkdownEditor? CreateMarkdownEditor(string markdown) => null;

    /// <summary>
    /// A live Markdown editor over a file of a live file source registered with <see cref="AddFileWorkspaceType"/>; null on a host
    /// without one, or when the type is not registered. UI SDK 3.26.0, host 0.167.0.
    /// </summary>
    Files.ILiveMarkdownEditor? CreateLiveMarkdownEditor(Files.LiveMarkdownEditorOptions options) => null;

    /// <summary>
    /// Registers first-refusal handling for transcript links recognized by this plugin.
    /// </summary>
    void AddLinkHandler(LinkHandlerRegistration registration)
    {
    }

    /// <summary>
    /// A small "?" that opens <paramref name="article"/> in the help window; invisible when there is no such article.
    /// </summary>
    Control CreateHelpHint(string article, string? section = null, string? label = null);

    /// <summary>
    /// Opens <paramref name="article"/> in the help window.
    /// </summary>
    void OpenHelp(string article, string? section = null);

    /// <summary>
    /// Whether the help window has <paramref name="article"/> (and <paramref name="section"/>).
    /// </summary>
    bool HasHelp(string article, string? section = null);

    /// <summary>
    /// The pane id of the session this window has selected, or null when none is. A plugin that acts on it passes
    /// it on by id: the backend part has no active session.
    /// </summary>
    string? ActivePaneId { get; }

    /// <summary>
    /// The working directory of the session this window has selected, or null.
    /// </summary>
    string? ActiveSessionWorkingDirectory { get; }

    /// <summary>
    /// The id of the project the session this window has selected belongs to (AC-1737), or null when none is selected
    /// or it has no project. <see cref="ActiveSessionChanged"/> fires when it moves; the name is in
    /// <see cref="GetProjectsAsync"/>. Default null, so existing hosts keep compiling.
    /// </summary>
    string? ActiveProjectId => null;

    /// <summary>
    /// The live usage of the session this window has selected, or null.
    /// </summary>
    SessionUsageSnapshot? ActiveSessionUsage { get; }

    /// <summary>
    /// Raised when this window selects another session, or the selected session's working directory or project moves.
    /// </summary>
    event EventHandler? ActiveSessionChanged;

    /// <summary>
    /// Raised when <see cref="ActiveSessionUsage"/> moves — this window selected another session, or the selected
    /// session's context or rate-limit figures updated.
    /// </summary>
    event EventHandler? ActiveSessionUsageChanged;

    /// <summary>
    /// Puts <paramref name="text"/> on this machine's clipboard.
    /// </summary>
    Task SetClipboardTextAsync(string text);

    /// <summary>
    /// Asks the operator to confirm; true when they did.
    /// </summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "Confirm");

    /// <summary>
    /// Shows a toast, optionally with one action.
    /// </summary>
    void ShowToast(string message, PluginToastSeverity severity = PluginToastSeverity.Information, string? actionLabel = null, Action? onAction = null);

    /// <summary>
    /// Shows a silent operating-system notification for when the operator is not looking at the cockpit (AC-1588). A
    /// click brings the cockpit to the front and then runs <paramref name="onClick"/> on the UI thread, for opening
    /// the place the notification is about.
    /// </summary>
    /// <remarks>
    /// Nothing is shown while the cockpit window is active (use <see cref="ShowToast"/> then), nor when the operator
    /// turned local notifications off or muted this plugin's notifications. The UI part always runs on the
    /// operator's own desktop, so a backend part on a server raises one by telling its UI part over
    /// <see cref="Channel"/>. Fire-and-forget. Default: a no-op, for a host that predates this member.
    /// </remarks>
    void ShowSystemNotification(string title, string body, Action? onClick = null)
    {
    }

    /// <summary>
    /// Asks the host's consent gate — see <see cref="ICockpitHost.RequestConsentAsync(ConsentRequest)"/>.
    /// </summary>
    Task<ConsentDecision> RequestConsentAsync(ConsentRequest request);

    /// <summary>
    /// Asks the host's consent gate, denied when <paramref name="cancellationToken"/> fires first.
    /// </summary>
    Task<ConsentDecision> RequestConsentAsync(ConsentRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Asks for consent in the window where the operator initiated the request.
    /// Floating panels can present the card in their own window.
    /// </summary>
    Task<ConsentDecision> RequestConsentAsync(ConsentRequest request, Window owner, CancellationToken cancellationToken) =>
        RequestConsentAsync(request, cancellationToken);

    /// <summary>
    /// The session profiles the operator has.
    /// </summary>
    Task<IReadOnlyList<PluginProfileInfo>> GetProfilesAsync();

    /// <summary>
    /// The cockpit's projects — see <see cref="ICockpitHost.GetProjectsAsync"/>. In a view opened for a server, that
    /// server's projects. Default empty, so existing hosts keep compiling.
    /// </summary>
    Task<IReadOnlyList<PluginProjectInfo>> GetProjectsAsync() => Task.FromResult<IReadOnlyList<PluginProjectInfo>>([]);

    /// <summary>
    /// The servers this desktop manages (AC-1547), each with a host for this plugin there: its channel, storage, profiles
    /// and projects are the server's, so the plugin's own screen manages the server. Host is null with the reason when the
    /// plugin is missing there or runs another version. Empty in a view already opened for a server. Default empty.
    /// </summary>
    Task<IReadOnlyList<PluginServerTarget>> GetServerTargetsAsync() => Task.FromResult<IReadOnlyList<PluginServerTarget>>([]);

    /// <summary>
    /// Sends <paramref name="text"/> to the session <paramref name="paneId"/>, as if typed and submitted.
    /// </summary>
    Task SendToSessionAsync(string paneId, string text);

    /// <summary>
    /// Places <paramref name="text"/> in the input of the session <paramref name="paneId"/> without sending it, so the
    /// operator can still edit it (AC-1397) — the per-pane successor of <c>ICockpitActions.InjectIntoActiveSessionAsync</c>.
    /// Does nothing for an unknown pane.
    /// </summary>
    Task InsertIntoSessionAsync(string paneId, string text);

    /// <summary>
    /// Shows the existing session in this window without changing or sending its input. Returns false when
    /// the pane is absent or this host cannot focus sessions. Requires host 0.122.0.
    /// </summary>
    Task<bool> FocusSessionAsync(string paneId) => Task.FromResult(false);

    /// <summary>
    /// The project-memory rows of the session <paramref name="paneId"/>'s project.
    /// </summary>
    Task<IReadOnlyList<ProjectMemoryRow>> GetProjectMemoryRowsAsync(string? paneId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends an intent to another plugin — see <see cref="ICockpitHost.SendIntent"/>.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>?> SendIntent(string targetPluginId, string action, IReadOnlyDictionary<string, string> data);

    /// <summary>
    /// Whether another plugin handles <paramref name="action"/> — see <see cref="ICockpitHost.CanSendIntent"/>.
    /// </summary>
    bool CanSendIntent(string targetPluginId, string action);

    /// <summary>
    /// The path of a managed CLI this plugin registered, or null while it is not installed.
    /// </summary>
    string? ResolveManagedCliPath(string cliName);

    /// <summary>
    /// The installed and latest version of a managed CLI.
    /// </summary>
    Task<ManagedCliStatus> GetManagedCliStatusAsync(string cliName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Installs (or updates) a managed CLI.
    /// </summary>
    Task<ManagedCliInstallResult> InstallManagedCliAsync(string cliName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a managed CLI this plugin registered. Returns false when there was nothing installed to remove.
    /// </summary>
    bool RemoveManagedCli(string cliName);

    /// <summary>
    /// Whether a managed CLI updates itself.
    /// </summary>
    Task<bool> GetManagedCliAutoUpdateAsync(string cliName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets whether a managed CLI updates itself.
    /// </summary>
    Task SetManagedCliAutoUpdateAsync(string cliName, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the MCP server <paramref name="name"/> this plugin contributed is signed in.
    /// </summary>
    Task<PluginMcpAuthState> GetMcpServerAuthStateAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts the sign-in of the MCP server <paramref name="name"/> this plugin contributed.
    /// </summary>
    Task<PluginMcpSignInOutcome> SignInMcpServerAsync(string name, CancellationToken cancellationToken = default);

    /// <summary>
    /// Signs out of the MCP server <paramref name="name"/> this plugin contributed, forgetting its token locally (AC-1660).
    /// </summary>
    Task SignOutMcpServerAsync(string name, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
