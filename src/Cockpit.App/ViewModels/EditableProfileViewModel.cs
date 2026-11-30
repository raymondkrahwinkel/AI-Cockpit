using Cockpit.App.Plugins;
using Cockpit.App.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Profiles;
using Cockpit.Core.ModelIntelligence;
using Cockpit.Core.Provisioning;
using Cockpit.Core.Sessions;
using Cockpit.Plugins.Abstractions.Sessions;
using Cockpit.Plugins.OpenAiCompat;

namespace Cockpit.App.ViewModels;

// The provider can only be chosen while adding a profile (`CanChooseProvider`) — it is fixed afterwards so
// credentials/config never go inconsistent (#26).
public partial class EditableProfileViewModel : ViewModelBase
{
    private IModelImageInput? _imageInput;
    private int _imageRevision;
    public IReadOnlyList<ImageInputMode> ImageInputModes { get; } = Enum.GetValues<ImageInputMode>();
    [ObservableProperty]
    private ImageInputMode _imageInputMode;
    [ObservableProperty]
    private string _imageInputStatus = "Images: off — unknown";

    partial void OnImageInputModeChanged(ImageInputMode value) => _ = RefreshImageInputAsync();

    public async Task RefreshImageInputAsync()
    {
        var revision = ++_imageRevision;
        try
        {
            var profile = ToProfile();
            var transport = _imageInput?.HasTransport(profile) == true;
            var decision = ImageInput.Resolve(ImageInputMode, transport, null, null);
            ImageInputStatus = $"Images: {(decision.SupportsVision ? "on" : "off")} — {decision.Source}";
            if (_imageInput is not null)
            {
                var model = ProfileModel.Of(profile) ?? profile.Defaults?.OptionDefaults?.GetValueOrDefault(WellKnownPluginSessionOptions.Model);
                var facts = await _imageInput.ReadAsync(profile, model);
                decision = ImageInput.Resolve(ImageInputMode, transport, facts.Service?.At(DateTimeOffset.UtcNow), facts.OpenRouter?.At(DateTimeOffset.UtcNow));
                if (revision == _imageRevision)
                {
                    ImageInputStatus = $"Images: {(decision.SupportsVision ? "on" : "off")} — {decision.Source}";
                }
            }
        }
        catch (Exception)
        {
            if (revision == _imageRevision)
            {
                ImageInputStatus = "Images: off — lookup unavailable";
            }
        }
    }
    public TermsNotice? TermsNotice => SelectedProvider.PluginProviderId is { } providerId
        ? _pluginProviderRegistry?.SessionProvider(providerId)?.TermsNotice
        : null;

    [ObservableProperty]
    private string _label;

    // AC-1585: the label the profile was read under; null for one added since. A store that keeps what it never
    // handed out (a server's secrets) needs it to tell a rename from a new profile.
    public string? OriginalLabel { get; set; }

    public string? CopyFromLabel { get; set; }

    // AC-1847: which servers this profile is kept in step with; set by Options › Sync, which owns the choice.
    [ObservableProperty]
    private SyncProfileRowViewModel? _syncChoice;

    [ObservableProperty]
    private string _configDir;

    [ObservableProperty]
    private string _executablePath;

    [ObservableProperty]
    private string _purpose;

    // The working directory a New session under this profile pre-fills (AC-130) — a per-project profile lands in
    // its project folder without picking one each time. Empty means no default (the folder field opens empty).
    [ObservableProperty]
    private string _defaultWorkingDirectory;

    // Appended to the provider's own system prompt, never replacing it (AC-142).
    [ObservableProperty]
    private string _profileSystemPrompt;

    // AC-1071: which assistant/persona a session under this profile runs as, e.g. "Zyra" — its own field rather
    // than a sentence in the prompt above, so the cockpit can state the choice and close the "which brain?"
    // question itself. Empty means none, or whatever the project says. Machine-local: profiles never travel.
    [ObservableProperty]
    private string _assistant;

    // AC-2420: what a manual Compact asks the summary to keep; empty sends the plain compaction.
    [ObservableProperty]
    private string _compactFocus;

    // AC-1992: the shared brain picker over `Assistant`, shown instead of the text field once a source has brains.
    // A pick writes the reference here; None writes empty, which saves as null.
    public BrainPickerViewModel BrainPicker { get; }

    // How much a session under this profile may hold before the OS cuts it off (AC-661). Null means the app
    // default. Numeric rather than text (AC-666): a typed "4096xcxc" used to parse back to null, so the editor
    // silently dropped the cap it appeared to show.
    [ObservableProperty]
    private int? _memoryCapMegabytes;

    public IReadOnlyList<GuardrailMode> GuardrailModes { get; } = Enum.GetValues<GuardrailMode>();

    [ObservableProperty]
    private GuardrailMode _guardrailMode = GuardrailMode.Strict;

    [ObservableProperty]
    private string _guardrailAllowedPathsText = string.Empty;

    // AC-2026: the most sessions that run under this profile at once; 0 or blank is unlimited.
    [ObservableProperty]
    private int? _maxParallelSessions;

    // Whether this profile pre-selects a specific set of MCP servers (AC-130). Off — the default — means no
    // restriction: a New session ticks every enabled server, as before. On reveals `McpServers` and
    // persists exactly the ticked ones, so a project profile need not re-toggle them each time.
    [ObservableProperty]
    private bool _restrictMcpServers;

    [ObservableProperty]
    private PermissionModeOption _selectedPermissionMode;

    // The Claude model default, as free text with suggestions — an alias, or a pinned model/snapshot.
    [ObservableProperty]
    private string _claudeModel = SessionOptionCatalog.DefaultModel.Value;

    [ObservableProperty]
    private EffortOption _selectedEffort;

    // The three SDK reading levels (AC-138) offered by the "Default view" picker; provider-neutral, since any profile
    // can launch an SDK session.
    public IReadOnlyList<ReadingLevelOption> ReadingLevels => SessionOptionCatalog.ReadingLevels;

    // The reading level a new SDK session under this profile opens with (AC-138) — the profile's "Default view".
    [ObservableProperty]
    private ReadingLevelOption _selectedReadingLevel = SessionOptionCatalog.DefaultReadingLevel;

    // Whether a session under this profile starts with "allow all tools" already on (#26) — only meaningful for a local
    // provider, which gates tool calls per-call rather than through Claude's permission modes.
    [ObservableProperty]
    private bool _autoApproveTools;

    // Whether another session may hand work to this profile (#67).
    [ObservableProperty]
    private bool _allowedAsTarget;

    // What this profile is good for, told to a calling agent so it picks the right one — e.g.
    [ObservableProperty]
    private string _delegationPurpose;

    // The kinds of work this profile accepts, comma-separated (e.g. "summarize, refactor"); empty accepts anything.
    [ObservableProperty]
    private string _allowedTaskTypes;

    // The directories a delegated task may run in, one per line. Empty means a caller may not choose one at all —
    // which is what made every delegation with a working directory fail: the policy existed, but nothing in this
    // dialog could grant it, so "allowed nowhere" was the only setting a profile could have.
    [ObservableProperty]
    private string _allowedWorkingDirs;

    // How many delegated tasks may run on this profile at once — the guard on its provider's usage pot (and, for a
    // local model, its GPU).
    [ObservableProperty]
    private int _maxConcurrentTasks;

    // Whether a task running on this profile may itself delegate.
    [ObservableProperty]
    private bool _mayDelegateFurther;

    // How long a delegated task may run here before the cockpit stops it — nobody is watching a delegated session, so a
    // model that loops would otherwise hold the slot forever.
    [ObservableProperty]
    private int _delegationTimeoutMinutes;

    // The most permissive class of tool a delegated session on this profile may run unattended (AC-79): plan/default =
    // read-only only, acceptEdits = also non-destructive writes, bypassPermissions = everything.
    [ObservableProperty]
    private string _permissionCeiling;

    // Tool names a delegated session may run unattended regardless of class/ceiling, one per line (AC-79) — the trust
    // anchor for a tool whose MCP server gives no reliable read-only hint.
    [ObservableProperty]
    private string _allowedTools;

    // The permission-ceiling values offered in the delegation dropdown (AC-79), least- to most-permissive.
    public IReadOnlyList<string> PermissionCeilingChoices { get; } = ["plan", "default", "acceptEdits", "bypassPermissions"];

    // AC-1593: the same values for the dropdown, with the ones above the organisation's delegation ceiling ruled out.
    public IReadOnlyList<SelectableChoice> PermissionCeilingChoiceItems =>
        [.. PermissionCeilingChoices.Select(value => new SelectableChoice(value, value, OrgPolicyCeilings.Allows(OrgPolicyCeilings.DelegationCeiling(_orgPolicy), value)))];

    public string? PermissionCeilingManagedLabel => OrgPolicyMarking.AtMost(_orgPolicy, OrgPolicyCeilings.DelegationCeiling(_orgPolicy));

    // AC-1593: an organisation that forbids auto-approve locks the checkbox; the stored value stays as it is.
    public bool AutoApproveToolsEditable => !OrgPolicyCeilings.AutoApproveForbidden(_orgPolicy);

    public string? AutoApproveToolsManagedLabel => OrgPolicyMarking.AutoApproveLabel(_orgPolicy);

    // AC-1593: why sessions under this profile do not start, as stored; the profile itself is kept and stays editable.
    public string? ProviderManagedLabel => OrgProviderPolicy.Refusal(_orgPolicy, _storedProfile);

    private SessionProviderOption _selectedProvider;

    // The provider dropdown writes null back when it cannot show the selection — a profile on a provider plugin that is
    // not loaded has an option its list lacks. That null is the dropdown's state, not a choice: the profile keeps its
    // provider, so IsPluginProvider and ToProfile never meet a null. Not raised again, or the dropdown would loop.
    public SessionProviderOption SelectedProvider
    {
        get => _selectedProvider;
        set
        {
            if (value is null || !SetProperty(ref _selectedProvider, value))
            {
                return;
            }

            _OnSelectedProviderChanged(value);
        }
    }

    // Only a freshly added profile may pick its provider; an existing one is fixed (#26), so the dropdown is disabled.
    [ObservableProperty]
    private bool _canChooseProvider;

    // Base URL of the local provider's OpenAI-compatible server (Ollama/LM Studio).
    [ObservableProperty]
    private string _baseUrl;

    // Model id for the local provider (as reported by `/v1/models`).
    [ObservableProperty]
    private string _model;

    // Optional API key for LM Studio behind a key-protected proxy; unused for Ollama.
    [ObservableProperty]
    private string _apiKey;

    // Optional base system prompt sent as the first message of every conversation for a local provider.
    [ObservableProperty]
    private string _systemPrompt;

    [ObservableProperty]
    private int _contextTokens = LocalModelContext.DefaultTokens;

    [ObservableProperty]
    private bool _loadModelWithContext;

    // AC-2421: stored inside `turnLimits`; 0 is never.
    [ObservableProperty]
    private int _restartAtPercent;

    // AC-1489: a local provider's context-guard bounds have no field of their own; kept so a save does not drop them.
    private readonly JsonElement? _turnLimits;

    // Login status of this profile's config directory, evaluated once when the dialog loads.
    [ObservableProperty]
    private bool _isLoggedIn;

    // The plugin-provided "add/edit profile" config panel (#45), built from the registered provider's
    // `CreateConfigView` when `SelectedProvider` is a plugin provider; `null` for a built-in provider, or when no
    // `IPluginRegistrations` was supplied (e.g.
    [ObservableProperty]
    private IPluginProviderConfigView? _pluginConfigView;

    private readonly IPluginRegistrations? _pluginProviderRegistry;
    private readonly ProvisionPolicy? _orgPolicy;
    private readonly SessionProfile _storedProfile;
    private readonly IPluginProviderConfigViews? _pluginConfigViews;

    // Resolves whether the selected provider has a TTY route at all (AC-139), the same question
    // `Cockpit.App.ViewModels.SessionKindDefaults` answers for the New-session dialog — reused here rather than a
    // second guess at the same fact.
    private readonly ITtySessionProviderResolver? _ttyProviderResolver;
    private readonly bool _hostRunsTty;

    // AC-713: dispatches `Login` to whichever provider plugin this row's profile names.
    private readonly ISessionLoginFlows? _loginStarter;

    // The plugin config this row was loaded with — handed back by `ToProfile` while that provider is still selected and
    // its panel cannot produce one (unresolvable plugin, or not filled in), so its `ConfigJson` is never dropped (AC-1491).
    private readonly PluginProviderConfig? _storedPluginConfig;

    // Whether this row is a plugin-provider profile whose provider plugin is not currently resolvable
    // (removed, disabled, or failed to load) — the editor shows a "provider plugin not installed" state
    // instead of an empty settings region, and `ToProfile` preserves the original config as-is.
    public bool IsPluginProviderMissing =>
        IsPluginProvider
        && SelectedProvider.PluginProviderId is { Length: > 0 }
        && PluginConfigView is null;

    public IReadOnlyList<SessionProviderOption> Providers { get; }

    // Models the local server reported on the last refresh, offered as suggestions in the model picker.
    public ObservableCollection<string> AvailableModels { get; } = [];

    // Per-profile default editors for the selected plugin provider's own declared launch options (Claude's
    // permission mode/model/effort, Codex's sandbox) — rendered generically from the plugin's declaration, so the
    // host imposes no provider vocabulary. Local HTTP providers also expose the stream silence timeout here.
    public ObservableCollection<PluginTtyOptionSelectionViewModel> PluginOptionDefaults { get; } = [];

    // Whether the selected plugin provider declares any start-option defaults to edit.
    public bool HasPluginOptionDefaults => PluginOptionDefaults.Count > 0;

    // The profile's spawn environment variables (AC-22), one editable row each. Only shown when the provider
    // supports injection (`SupportsEnvVars`).
    public ObservableCollection<ProfileEnvironmentVariableViewModel> EnvironmentVariables { get; } = [];

    // One checkbox row per available MCP server (registry + plugin-provided) for the profile's pre-selection
    // (AC-130). Ticked according to the profile's saved selection, or all-ticked when it has none. Only shown when
    // `RestrictMcpServers` is on; hidden entirely when there are no servers to choose from.
    public ObservableCollection<McpServerSelectionItemViewModel> McpServers { get; } = [];

    // Whether there are any MCP servers to pre-select — the gate is hidden entirely when the catalog is empty.
    public bool HasMcpServers => McpServers.Count > 0;

    // Saved pre-selected servers the catalog did not offer at load (disabled/absent), so the checklist can't represent
    // them; preserved verbatim by `ToProfile` so a save never silently drops them.
    private readonly IReadOnlyList<string> _carriedOverMcpServerNames;

    private readonly IMcpToolTokenEstimator? _tokenEstimator;
    private CancellationTokenSource? _tokenEstimateCts;

    // The AC-134 pre-flight summary line for the ticked MCP servers; shown only once the pre-selection is revealed and
    // an estimator is available.
    public bool HasMcpTokenSummary => _tokenEstimator is not null && RestrictMcpServers && McpServers.Count > 0;

    // The rolled-up tool-token estimate for the ticked MCP servers (AC-134), labelled as a tools-only estimate.
    public string McpToolTokenSummary => McpTokenEstimation.SummaryLabel(McpServers);

    // Re-enumerates every offered MCP server's tools and refreshes the estimate (AC-134).
    [RelayCommand]
    private Task RefreshMcpTokens() => _EstimateMcpTokensAsync(refresh: true);

    private async Task _EstimateMcpTokensAsync(bool refresh)
    {
        if (_tokenEstimator is null || McpServers.Count == 0)
        {
            return;
        }

        _tokenEstimateCts?.Cancel();
        _tokenEstimateCts?.Dispose();
        _tokenEstimateCts = new CancellationTokenSource();

        try
        {
            await McpTokenEstimation.EstimateAllAsync([.. McpServers], _tokenEstimator, refresh, _tokenEstimateCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer run or the editor closing.
        }
    }

    // Revealing the pre-selection (AC-130) is when the token estimate becomes worth computing (AC-134): count then,
    // not while the section is hidden. The estimator caches per server, so re-revealing — or another profile using
    // the same servers — does not re-spawn them.
    partial void OnRestrictMcpServersChanged(bool value)
    {
        OnPropertyChanged(nameof(HasMcpTokenSummary));
        if (value)
        {
            _ = _EstimateMcpTokensAsync(refresh: false);
        }
    }

    private void _OnMcpServerRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(McpServerSelectionItemViewModel.IsEnabledForSession)
            or nameof(McpServerSelectionItemViewModel.TokenEstimate)
            or nameof(McpServerSelectionItemViewModel.IsEstimatingTokens))
        {
            OnPropertyChanged(nameof(McpToolTokenSummary));
        }
    }

    // Whether the selected provider's sessions honour a profile's environment variables at spawn (AC-22) — the plugin
    // provider's declared capability, the single gate (Claude and Codex are plugins; the retired Claude-CLI enum
    // resolves to the Ollama fallback and never reaches here).
    public bool SupportsEnvVars =>
        SelectedProvider.Value == SessionProvider.Plugin
        && SelectedProvider.PluginProviderId is { } providerId
        && _pluginProviderRegistry?.SessionProvider(providerId)?.Capabilities.SupportsEnvVars == true;

    // AC-1219: auto-approve is a cockpit setting, not a provider option — a session gates tool calls through the
    // per-call prompt whenever its provider brings no permission modes of its own, plugin (OpenRouter, Gemini, Grok)
    // as much as local (Ollama/LM Studio). Hidden only where a permission mode already decides, which is where it
    // would be a dead control (SessionViewModel's `isLocalToolSession`, the same pair, is what reads it at start).
    public bool ShowAutoApproveTools =>
        IsLocalProvider
        || (SelectedProvider.Value == SessionProvider.Plugin
            && SelectedProvider.PluginProviderId is { } autoApproveProviderId
            && _pluginProviderRegistry?.SessionProvider(autoApproveProviderId)?.Capabilities.SupportsPermissions == false);

    // AC-2420: only a provider that compacts in place takes a focus; the Claude plugin is not `IsClaudeProvider`.
    public bool SupportsContextCompaction =>
        SelectedProvider.Value == SessionProvider.Plugin
        && SelectedProvider.PluginProviderId is { } compactionProviderId
        && _pluginProviderRegistry?.SessionProvider(compactionProviderId)?.Capabilities.SupportsContextCompaction == true;

    // The alias suggestions for the editable Claude model field (see `SessionOptionCatalog.ClaudeModelSuggestions`).
    public IReadOnlyList<string> ClaudeModelSuggestions => SessionOptionCatalog.ClaudeModelSuggestions;

    public bool IsClaudeProvider => SelectedProvider.Value == SessionProvider.ClaudeCli;

    // The local OpenAI-compatible providers (Ollama/LM Studio) — a plugin provider (#45) is neither this nor
    // `IsClaudeProvider`, so it gets its own `IsPluginProvider`.
    public bool IsLocalProvider => SelectedProvider.Value is SessionProvider.Ollama or SessionProvider.LmStudio;

    public bool IsLmStudioProvider => SelectedProvider.Value == SessionProvider.LmStudio;

    // Whether the selected provider is registered by a plugin (#45) — swaps the fixed local-provider fields for
    // `PluginConfigView`'s content.
    public bool IsPluginProvider =>
        SelectedProvider.Value == SessionProvider.Plugin
        && SelectedProvider.PluginProviderId is { Length: > 0 };

    // Whether this host runs terminals and the selected provider has a TTY route (AC-139).
    public bool HasTtyProvider => _hostRunsTty && SessionKindDefaults.HasTtyRoute(_ToRouteCheckProfile(), _ttyProviderResolver);

    public bool ShowsTtyFallbackMessage { get; }

    // A placeholder profile carrying only the selected provider's identity, for `HasTtyProvider` to ask
    // `SessionKindDefaults.HasTtyRoute` without needing the rest of the row to be valid yet.
    private SessionProfile _ToRouteCheckProfile() => new(
        "route-check",
        SelectedProvider.Value switch
        {
            SessionProvider.Plugin => new PluginProviderConfig(SelectedProvider.PluginProviderId ?? string.Empty, "{}"),
            SessionProvider.Ollama => new OllamaConfig(string.Empty, string.Empty, null),
            SessionProvider.LmStudio => new LmStudioConfig(string.Empty, string.Empty, null, null),
            _ => new ClaudeConfig(string.Empty, null),
        });

    // The New-session Kind toggle's pre-selection for this profile (AC-139) — the operator can still overrule it per
    // session.
    [ObservableProperty]
    private SessionKind _selectedDefaultKind = SessionKind.Tty;

    public bool IsDefaultKindSdk => SelectedDefaultKind == SessionKind.Sdk;

    public bool IsDefaultKindTty => SelectedDefaultKind == SessionKind.Tty;

    // Whether a new session under this profile opens SDK by default, gating the SDK-only "Default view".
    public bool IsDefaultKindEffectivelySdk => IsDefaultKindSdk || !HasTtyProvider;

    [RelayCommand]
    private void SelectDefaultKindSdk() => SelectedDefaultKind = SessionKind.Sdk;

    [RelayCommand]
    private void SelectDefaultKindTty() => SelectedDefaultKind = SessionKind.Tty;

    partial void OnSelectedDefaultKindChanged(SessionKind value)
    {
        OnPropertyChanged(nameof(IsDefaultKindSdk));
        OnPropertyChanged(nameof(IsDefaultKindTty));
        OnPropertyChanged(nameof(IsDefaultKindEffectivelySdk));
    }

    // Label shown in the profile list, with the provider (and local model) appended (#26). A plugin
    // provider (#45) uses `SelectedProvider`'s own display name directly — `ProfileDisplay`
    // has no registry access to look up a specific plugin's label from the bare enum value.
    public string DisplayLabel => IsPluginProvider
        ? $"{Label} ({SelectedProvider.Label})"
        : ProfileDisplay.Format(Label, SelectedProvider.Value, Model);

    // Placeholder for the base-URL field, defaulting to the selected local provider's usual localhost address.
    public string BaseUrlPlaceholder => SessionProviderCatalog.DefaultBaseUrl(SelectedProvider.Value);

    public string LoginStatusLabel => IsLoggedIn ? "logged in" : "not logged in";

    public string LoginStatusBrushKey => IsLoggedIn ? "CockpitStatusDoneBrush" : "CockpitStatusWaitingBrush";

    // AC-713: secondary entry point to sign in before ever starting a session — same flow the transcript row shows.
    [ObservableProperty]
    private LoginFlowRowViewModel? _loginFlow;

    public bool HasLoginFlow => LoginFlow is not null;

    // Disposes the outgoing flow — its `ILoginFlow` owns a real `claude`/`codex` subprocess, which must not be
    // orphaned just because the operator started a second attempt. `ManageProfilesDialogViewModel.CloseRequested`
    // disposes whatever is still running when the dialog itself closes.
    partial void OnLoginFlowChanging(LoginFlowRowViewModel? oldValue, LoginFlowRowViewModel? newValue)
    {
        if (oldValue is not null && !ReferenceEquals(oldValue, newValue))
        {
            _ = oldValue.DisposeAsync().AsTask();
        }
    }

    partial void OnLoginFlowChanged(LoginFlowRowViewModel? value) => OnPropertyChanged(nameof(HasLoginFlow));

    // Whether this row's *current* provider (the picker may have changed since the last save) actually declared a
    // login at all — not just whether `_loginStarter` is wired. Without this, a Gemini/Kimi/local-model row would
    // show the whole LOGIN section with a green "logged in" status for a provider that has no login concept.
    public bool CanStartLogin => _loginStarter?.CanStartLogin(ToProfile()) ?? false;

    [RelayCommand(CanExecute = nameof(CanStartLogin))]
    private void Login()
    {
        if (_loginStarter?.StartLogin(ToProfile(), CancellationToken.None) is not { } flow)
        {
            return;
        }

        var loginFlow = new LoginFlowRowViewModel(flow)
        {
            RestartSignIn = () =>
            {
                Login();
                return Task.CompletedTask;
            },
        };
        loginFlow.Completed = succeeded =>
        {
            if (succeeded)
            {
                IsLoggedIn = true;
            }
        };
        LoginFlow = loginFlow;
    }

    // Whether this row has the fields its provider needs to launch — a label always, plus a config
    // directory (Claude), a base URL and model (local), or a plugin config view that validates (#45).
    public bool IsValid =>
        IsValidBesidesProviderSettings
        && SelectedProvider.Value switch
        {
            SessionProvider.ClaudeCli => !string.IsNullOrWhiteSpace(ConfigDir),
            SessionProvider.Plugin => PluginConfigView is not null && PluginConfigView.TryGetConfigJson(out _),
            _ => !string.IsNullOrWhiteSpace(BaseUrl) && !string.IsNullOrWhiteSpace(Model) && ContextTokens > 0,
        };

    // AC-1995: what IsValid checks apart from the provider's own settings, for a fixed provider whose view this desktop lacks.
    public bool IsValidBesidesProviderSettings =>
        !string.IsNullOrWhiteSpace(Label)
        && _GuardrailAllowedPaths().All(GuardrailPaths.IsValid)
        && _AreEnvironmentVariablesValid()
        && StreamSilenceTimeout.IsValid(PluginOptionDefaults.FirstOrDefault(option => option.Key == StreamSilenceTimeout.Key)?.Value)
        && (!IsLmStudioProvider || LmStudioLoadOptionsError is null);

    // Every row a settable POSIX name, no key twice — a duplicate would silently overwrite its sibling at spawn.
    // Case-insensitive, because the spawn composition is (TtyEnvironment, the Claude driver's environment): two
    // case-variant rows are one variable there, so they are the duplicate this gate exists to catch.
    private bool _AreEnvironmentVariablesValid() =>
        EnvironmentVariables.All(row => row.IsKeyValid)
        && EnvironmentVariables.Select(row => row.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() == EnvironmentVariables.Count;

    [RelayCommand]
    private void AddEnvironmentVariable() => EnvironmentVariables.Add(new ProfileEnvironmentVariableViewModel());

    [RelayCommand]
    private void RemoveEnvironmentVariable(ProfileEnvironmentVariableViewModel row) => EnvironmentVariables.Remove(row);

    partial void OnIsLoggedInChanged(bool value)
    {
        OnPropertyChanged(nameof(LoginStatusLabel));
        OnPropertyChanged(nameof(LoginStatusBrushKey));
    }

    private void _OnSelectedProviderChanged(SessionProviderOption value)
    {
        // Point the base URL at the newly chosen provider's default port when adding a profile — including
        // switching Ollama↔LM Studio (11434↔1234) — unless the operator typed a custom URL we should keep.
        if (CanChooseProvider && IsLocalProvider && (string.IsNullOrWhiteSpace(BaseUrl) || _IsAKnownDefaultUrl(BaseUrl)))
        {
            BaseUrl = SessionProviderCatalog.DefaultBaseUrl(value.Value);
        }

        // Rebuild the plugin config view for the newly chosen provider when adding a profile. Must run before
        // the CanStartLogin notification below, or that getter's ToProfile() still sees the previous selection.
        if (CanChooseProvider)
        {
            PluginConfigView = value.Value == SessionProvider.Plugin && value.PluginProviderId is { } providerId
                ? _TryCreateConfigView(_pluginConfigViews?.Find(providerId), null)
                : null;

            // A freshly added profile has no stored defaults yet — every option starts unset.
            _RefreshPluginOptionDefaults(storedDefaults: null);
        }

        OnPropertyChanged(nameof(IsClaudeProvider));
        OnPropertyChanged(nameof(TermsNotice));
        OnPropertyChanged(nameof(IsLocalProvider));
        OnPropertyChanged(nameof(IsLmStudioProvider));
        OnPropertyChanged(nameof(IsPluginProvider));
        OnPropertyChanged(nameof(IsPluginProviderMissing));
        OnPropertyChanged(nameof(DisplayLabel));
        OnPropertyChanged(nameof(BaseUrlPlaceholder));
        OnPropertyChanged(nameof(SupportsEnvVars));
        OnPropertyChanged(nameof(SupportsContextCompaction));
        OnPropertyChanged(nameof(ShowAutoApproveTools));
        OnPropertyChanged(nameof(HasTtyProvider));
        OnPropertyChanged(nameof(IsDefaultKindEffectivelySdk));
        OnPropertyChanged(nameof(CanStartLogin));
        LoginCommand.NotifyCanExecuteChanged();
    }

    // Rebuilds `PluginOptionDefaults` from the selected plugin provider's declared launch options, each pre-filled from
    // `storedDefaults` (the profile's saved value) and otherwise left unset.
    private void _RefreshPluginOptionDefaults(IReadOnlyDictionary<string, string>? storedDefaults)
    {
        PluginOptionDefaults.Clear();

        if (_pluginProviderRegistry is not null
            && SelectedProvider.Value == SessionProvider.Plugin
            && SelectedProvider.PluginProviderId is { } providerId
            && _pluginProviderRegistry.SessionProvider(providerId) is { } registration)
        {
            foreach (var option in registration.Options)
            {
                // AC-1102: a key the profile does not store stays blank, never borrowing the option's declared
                // default — Apply would persist that as the operator's own choice and pin a value nobody picked.
                var value = storedDefaults?.GetValueOrDefault(option.Key);
                if (providerId == ClaudePluginProfile.ProviderId && option.Key == ClaudePluginProfile.PromptCacheLifetimeOptionKey)
                {
                    value ??= option.DefaultValue;
                }

                var editor = new PluginTtyOptionSelectionViewModel(option.Key, option.Label, option.Choices, value, option.ChoiceLabels, _orgPolicy);
                if (option.Key == WellKnownPluginSessionOptions.Model)
                {
                    editor.PropertyChanged += (_, _) => _ = RefreshImageInputAsync();
                }
                PluginOptionDefaults.Add(editor);
            }
        }

        if (IsLocalProvider)
        {
            PluginOptionDefaults.Add(new PluginTtyOptionSelectionViewModel(
                StreamSilenceTimeout.Key, StreamSilenceTimeout.Label, [], storedDefaults?.GetValueOrDefault(StreamSilenceTimeout.Key)));
        }

        OnPropertyChanged(nameof(HasPluginOptionDefaults));
    }

    partial void OnPluginConfigViewChanged(IPluginProviderConfigView? value) => OnPropertyChanged(nameof(IsPluginProviderMissing));

    partial void OnLabelChanged(string value) => OnPropertyChanged(nameof(DisplayLabel));

    partial void OnModelChanged(string value)
    {
        OnPropertyChanged(nameof(DisplayLabel));
        _ = RefreshImageInputAsync();
    }

    private static bool _IsAKnownDefaultUrl(string url) =>
        url == SessionProviderCatalog.DefaultBaseUrl(SessionProvider.Ollama)
        || url == SessionProviderCatalog.DefaultBaseUrl(SessionProvider.LmStudio);

    // AC-1393: a split provider's backend carries a throwing placeholder until its UI part's InitializeUi
    // replaces it. Treated as "no config view" (the existing missing-provider UX), not a crash of the whole
    // profile list, which ManageProfilesDialogViewModel builds by constructing one of these per profile up front.
    private static IPluginProviderConfigView? _TryCreateConfigView(Func<string?, IPluginProviderConfigView>? createConfigView, string? configJson)
    {
        if (createConfigView is null)
        {
            return null;
        }

        try
        {
            return createConfigView(configJson);
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // `canChooseProvider`: Only a freshly added profile may pick its provider (#26) (#45, AC-130, AC-139, AC-713).
    public EditableProfileViewModel(
        SessionProfile profile,
        bool isLoggedIn,
        bool canChooseProvider = false,
        IReadOnlyList<SessionProviderOption>? providers = null,
        IPluginRegistrations? pluginProviderRegistry = null,
        IReadOnlyList<string>? availableMcpServerNames = null,
        IMcpToolTokenEstimator? tokenEstimator = null,
        ITtySessionProviderResolver? ttyProviderResolver = null,
        ISessionLoginFlows? loginStarter = null,
        IPluginProviderConfigViews? pluginConfigViews = null,
        ProvisionPolicy? orgPolicy = null,
        bool hostRunsTty = true,
        string? brainHint = null,
        IModelImageInput? imageInput = null)
    {
        _orgPolicy = orgPolicy;
        _imageInput = imageInput;
        _imageInputMode = profile.ImageInputMode;
        _storedProfile = profile;
        _pluginConfigViews = pluginConfigViews;
        _tokenEstimator = tokenEstimator;
        _ttyProviderResolver = ttyProviderResolver;
        _hostRunsTty = hostRunsTty;
        _loginStarter = loginStarter;
        _label = profile.Label;
        _configDir = profile.Claude?.ConfigDir ?? string.Empty;
        _executablePath = profile.Claude?.ExecutablePath ?? string.Empty;
        _purpose = profile.Purpose ?? string.Empty;
        _defaultWorkingDirectory = profile.DefaultWorkingDirectory ?? string.Empty;
        _profileSystemPrompt = profile.SystemPrompt ?? string.Empty;
        _assistant = profile.Assistant ?? string.Empty;
        _compactFocus = profile.CompactFocus ?? string.Empty;
        BrainPicker = new BrainPickerViewModel(
            pluginProviderRegistry?.MemorySourceRegistrations ?? [],
            profile.Assistant,
            brainHint ?? "None names no brain, so the provider's own instruction files decide. A project's own brain goes first.");
        BrainPicker.ValueChanged += reference => Assistant = reference ?? string.Empty;
        _memoryCapMegabytes = profile.MemoryCapMegabytes;
        _guardrailMode = profile.GuardrailMode;
        _guardrailAllowedPathsText = string.Join(Environment.NewLine, profile.GuardrailAllowedPaths);
        _maxParallelSessions = profile.MaxParallelSessions;
        // Absent/no-restriction is TTY, the same long-standing hard default SessionKindDefaults.ResolveDefaultKind
        // falls back to for the New-session dialog itself.
        _selectedDefaultKind = profile.DefaultKind == ProfileSessionKind.Sdk ? SessionKind.Sdk : SessionKind.Tty;
        ShowsTtyFallbackMessage = !hostRunsTty && profile.DefaultKind == ProfileSessionKind.Tty;

        // MCP pre-selection (AC-130): a non-null saved set restricts; null means "all servers" (the gate stays off).
        // Each available server is ticked when the profile has no restriction or when its selection names the server.
        _restrictMcpServers = profile.EnabledMcpServerNames is not null;
        var available = new HashSet<string>(availableMcpServerNames ?? [], StringComparer.OrdinalIgnoreCase);
        var selected = profile.EnabledMcpServerNames is { } names ? new HashSet<string>(names, StringComparer.OrdinalIgnoreCase) : null;
        foreach (var name in availableMcpServerNames ?? [])
        {
            var item = new McpServerSelectionItemViewModel(name) { IsEnabledForSession = selected?.Contains(name) ?? true };
            item.PropertyChanged += _OnMcpServerRowChanged;
            McpServers.Add(item);
        }

        // If the profile already restricts its MCP servers, the pre-selection is shown from the start, so its
        // token estimate (AC-134) is worth computing now; otherwise it waits until the operator reveals it.
        if (_restrictMcpServers)
        {
            _ = _EstimateMcpTokensAsync(refresh: false);
        }

        // Carry it through untouched on save rather than let a Save silently drop a selection the operator can't even
        // see here — the alternative wiped it the moment its server went absent.
        _carriedOverMcpServerNames = selected is null ? [] : [.. selected.Where(name => !available.Contains(name))];
        // The typed permission/model/effort selections back the retired Claude-CLI editor block (hidden now that Claude
        // is a plugin); a plugin profile's real defaults come from OptionDefaults via PluginOptionDefaults. Seed the
        // typed fields with the app defaults rather than the profile's legacy typed values, which are migration-only.
        _selectedPermissionMode = SessionOptionCatalog.DefaultPermissionMode;
        _claudeModel = SessionOptionCatalog.DefaultModel.Value;
        _selectedEffort = SessionOptionCatalog.DefaultEffort;
        _autoApproveTools = profile.Defaults?.AutoApproveTools ?? false;
        _selectedReadingLevel = SessionOptionCatalog.ResolveReadingLevel(profile.Defaults?.DefaultReadingLevel);

        var delegation = profile.DelegationPolicy;
        _allowedAsTarget = delegation.AllowedAsTarget;
        _delegationPurpose = delegation.Purpose ?? string.Empty;
        _allowedTaskTypes = delegation.AllowedTaskTypes is { Count: > 0 } types ? string.Join(", ", types) : string.Empty;
        _allowedWorkingDirs = delegation.AllowedWorkingDirs is { Count: > 0 } dirs ? string.Join(Environment.NewLine, dirs) : string.Empty;
        _maxConcurrentTasks = delegation.MaxConcurrent;
        _mayDelegateFurther = delegation.MayDelegateFurther;
        _delegationTimeoutMinutes = delegation.TimeoutMinutes;
        _permissionCeiling = delegation.PermissionCeiling;
        _allowedTools = delegation.AllowedTools is { Count: > 0 } allowedTools ? string.Join(Environment.NewLine, allowedTools) : string.Empty;

        _canChooseProvider = canChooseProvider;
        _isLoggedIn = isLoggedIn;
        _pluginProviderRegistry = pluginProviderRegistry;
        Providers = providers ?? SessionProviderCatalog.Providers;

        (_baseUrl, _model, _apiKey, _systemPrompt) = profile.ProviderConfig switch
        {
            OllamaConfig ollama => (ollama.BaseUrl, ollama.Model, string.Empty, ollama.SystemPrompt ?? string.Empty),
            LmStudioConfig lmStudio => (lmStudio.BaseUrl, lmStudio.Model, lmStudio.ApiKey ?? string.Empty, lmStudio.SystemPrompt ?? string.Empty),
            _ => (string.Empty, string.Empty, string.Empty, string.Empty),
        };
        (_contextTokens, _loadModelWithContext) = profile.ProviderConfig switch
        {
            OllamaConfig ollama => (LocalModelContext.Normalize(ollama.ContextTokens), false),
            LmStudioConfig lmStudio => (LocalModelContext.Normalize(lmStudio.ContextTokens), lmStudio.LoadModelWithContext),
            _ => (LocalModelContext.DefaultTokens, false),
        };
        _turnLimits = profile.ProviderConfig switch
        {
            OllamaConfig ollama => ollama.TurnLimits,
            LmStudioConfig lmStudio => lmStudio.TurnLimits,
            _ => null,
        };
        _restartAtPercent = LocalModelContext.RestartPercent(_turnLimits);
        _InitializeLmStudioOptions(profile.ProviderConfig as LmStudioConfig);
        _localReasoningEffort = profile.ProviderConfig switch
        {
            LmStudioConfig lmStudio => lmStudio.ReasoningEffort ?? string.Empty,
            OllamaConfig ollama => ollama.ReasoningEffort ?? string.Empty,
            _ => string.Empty,
        };

        if (profile.ProviderConfig is PluginProviderConfig pluginConfig)
        {
            _selectedProvider = Providers.FirstOrDefault(option => option.Value == SessionProvider.Plugin && option.PluginProviderId == pluginConfig.ProviderId)
                ?? new SessionProviderOption($"Plugin ({pluginConfig.ProviderId})", SessionProvider.Plugin, pluginConfig.ProviderId);
            _pluginConfigView = _TryCreateConfigView(pluginConfigViews?.Find(pluginConfig.ProviderId), pluginConfig.ConfigJson);
            _storedPluginConfig = pluginConfig;
        }
        else
        {
            _selectedProvider = SessionProviderCatalog.Resolve(profile.Provider);
        }

        // Build the generic per-profile option-default editors from the (possibly plugin) provider, pre-filled from
        // the profile's saved defaults — the provider-neutral successor to the typed permission/model/effort combos.
        _RefreshPluginOptionDefaults(profile.Defaults?.OptionDefaults);

        foreach (var variable in profile.EnvironmentVariables ?? [])
        {
            EnvironmentVariables.Add(new ProfileEnvironmentVariableViewModel(variable.Key, variable.Value, variable.IsSecret));
        }
        _ = RefreshImageInputAsync();
    }

    // Rebuilds an immutable profile from the current edits, for persisting on save.
    public SessionProfile ToProfile()
    {
        // A plugin profile stores its start defaults only in the generic OptionDefaults map and writes the legacy
        // typed permission/model/effort fields blank, so those become a no-op the migration ignores on later loads —
        // OptionDefaults is the single source. A non-plugin provider (Ollama/LM Studio) keeps the legacy typed fields.
        var defaults = IsPluginProvider
            ? new ProfileDefaults(string.Empty, string.Empty, string.Empty, AutoApproveTools) { OptionDefaults = _CollectPluginOptionDefaults() }
            : new ProfileDefaults(SelectedPermissionMode.Value, SessionOptionCatalog.ModelForValue(ClaudeModel).Value, SelectedEffort.Value, AutoApproveTools);
        // The reading level is provider-neutral (AC-138) — any profile can launch an SDK session — so it rides on
        // Defaults for both the plugin and the legacy-typed branch above rather than only one of them.
        defaults = defaults with { DefaultReadingLevel = SelectedReadingLevel.Value, OptionDefaults = _CollectPluginOptionDefaults() };

        return new(
            Label.Trim(),
            _ToProviderConfig(),
            string.IsNullOrWhiteSpace(Purpose) ? null : Purpose.Trim(),
            defaults,
            _ToDelegationPolicy())
        {
            EnvironmentVariables = EnvironmentVariables.Count > 0
                ? [.. EnvironmentVariables.Select(row => row.ToDomain())]
                : null,
            // Off is "no restriction" — null, so every enabled server is ticked and future ones are included. On
            // persists the ticked servers plus any saved names the catalog didn't offer here (carried over untouched),
            // as this profile's explicit pre-selection.
            EnabledMcpServerNames = RestrictMcpServers
                ? [.. McpServers.Where(server => server.IsEnabledForSession).Select(server => server.Name), .. _carriedOverMcpServerNames]
                : null,
            DefaultWorkingDirectory = string.IsNullOrWhiteSpace(DefaultWorkingDirectory) ? null : DefaultWorkingDirectory.Trim(),
            SystemPrompt = string.IsNullOrWhiteSpace(ProfileSystemPrompt) ? null : ProfileSystemPrompt.Trim(),
            Assistant = string.IsNullOrWhiteSpace(Assistant) ? null : Assistant.Trim(),
            CompactFocus = string.IsNullOrWhiteSpace(CompactFocus) ? null : CompactFocus.Trim(),
            ImageInputMode = ImageInputMode,
            MemoryCapMegabytes = MemoryCapMegabytes is > 0 ? MemoryCapMegabytes : null,
            GuardrailMode = GuardrailMode,
            GuardrailAllowedPaths = _GuardrailAllowedPaths(),
            MaxParallelSessions = Math.Max(0, MaxParallelSessions ?? 0),
            // A host without terminals persists SDK. Locally, a provider without a TTY route keeps the existing null.
            DefaultKind = !_hostRunsTty
                ? ProfileSessionKind.Sdk
                : HasTtyProvider
                    ? (SelectedDefaultKind == SessionKind.Sdk ? ProfileSessionKind.Sdk : ProfileSessionKind.Tty)
                    : null,
        };
    }

    private string[] _GuardrailAllowedPaths() => GuardrailAllowedPathsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    // The per-profile option defaults the operator set, keyed by option key; only the ones actually chosen (a blank
    // value leaves the option on the plugin's own default). Null when the provider declares no options.
    private IReadOnlyDictionary<string, string>? _CollectPluginOptionDefaults()
    {
        if (!HasPluginOptionDefaults)
        {
            return null;
        }

        var defaults = PluginOptionDefaults
            .Where(option => !string.IsNullOrWhiteSpace(option.Value))
            .Where(option => option.Key != ClaudePluginProfile.PromptCacheLifetimeOptionKey || option.Value != "default")
            .ToDictionary(option => option.Key, option => option.Value!);
        return defaults.Count > 0 ? defaults : null;
    }

    // A profile that is not a target carries no policy at all, so cockpit.json stays quiet about the profiles
    // that have nothing to do with delegation.
    private DelegationPolicy? _ToDelegationPolicy()
    {
        if (!AllowedAsTarget)
        {
            return null;
        }

        var taskTypes = AllowedTaskTypes
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        // One directory per line; a comma is a legal character in a path, so it cannot be the separator here the way
        // it is for task types.
        var workingDirs = AllowedWorkingDirs
            .Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        // One tool name per line, same reasoning as working dirs (a tool name is free-form text).
        var allowedTools = AllowedTools
            .Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        // An empty/unrecognised ceiling falls back to the default rather than persisting a blank the decider would
        // read as the most restrictive.
        var ceiling = PermissionCeilingChoices.Contains(PermissionCeiling) ? PermissionCeiling : DelegationPolicy.DefaultPermissionCeiling;

        return new DelegationPolicy(
            AllowedAsTarget: true,
            MaxConcurrent: Math.Max(1, MaxConcurrentTasks),
            AllowedWorkingDirs: workingDirs.Count > 0 ? workingDirs : null,
            PermissionCeiling: ceiling,
            MayDelegateFurther: MayDelegateFurther,
            TimeoutMinutes: Math.Max(0, DelegationTimeoutMinutes),
            AllowedTaskTypes: taskTypes.Count > 0 ? taskTypes : null,
            Purpose: string.IsNullOrWhiteSpace(DelegationPurpose) ? null : DelegationPurpose.Trim(),
            Tags: null,
            AllowedTools: allowedTools.Count > 0 ? allowedTools : null);
    }

    private ProviderConfig _ToProviderConfig()
    {
        var systemPrompt = string.IsNullOrWhiteSpace(SystemPrompt) ? null : SystemPrompt.Trim();
        if (SelectedProvider.Value == SessionProvider.Plugin)
        {
            if (PluginConfigView is not null && PluginConfigView.TryGetConfigJson(out var configJson))
            {
                return new PluginProviderConfig(SelectedProvider.PluginProviderId ?? string.Empty, configJson);
            }

            // AC-1491: no panel, or one not filled in yet — the stored config if it is this provider's, else an empty
            // one. Never a throw: CanStartLogin and the Options fingerprint read this, and IsValid still refuses a save.
            return _storedPluginConfig is { } stored && stored.ProviderId == SelectedProvider.PluginProviderId
                ? stored
                : new PluginProviderConfig(SelectedProvider.PluginProviderId ?? string.Empty, string.Empty);
        }

        return SelectedProvider.Value switch
        {
            SessionProvider.Ollama => new OllamaConfig(BaseUrl.Trim(), Model.Trim(), systemPrompt, LocalModelContext.WithRestartPercent(_turnLimits, RestartAtPercent), LocalModelContext.Normalize(ContextTokens), _LocalReasoningEffort()),
            SessionProvider.LmStudio => new LmStudioConfig(BaseUrl.Trim(), Model.Trim(), string.IsNullOrWhiteSpace(ApiKey) ? null : ApiKey.Trim(), systemPrompt, LocalModelContext.WithRestartPercent(_turnLimits, RestartAtPercent), LocalModelContext.Normalize(ContextTokens), LoadModelWithContext, _LmStudioLoadOptions(), _ToggleValue(LmStudioThinking), _LocalReasoningEffort()),
            _ => new ClaudeConfig(ConfigDir.Trim(), string.IsNullOrWhiteSpace(ExecutablePath) ? null : ExecutablePath.Trim()),
        };
    }
}
