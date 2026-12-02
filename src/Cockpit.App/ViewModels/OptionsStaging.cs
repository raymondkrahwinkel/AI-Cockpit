using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Cockpit.App.ViewModels;

// This list only answers "has the operator changed anything", for the footer's indicator and the warning on Escape
// (AC-999).
// Publisher trust is written by consent; there is no editable Options value to stage.
internal static class OptionsStaging
{
    // A character no setting can contain, so two different sets of values cannot join into the same string.
    private const char Separator = (char)1;

    // Bound two-way to a control the operator edits, and persisted on Apply. Paths, because three of them live
    // on the sub-view models the dialog reaches through (`Security`, `AssistantOptions`).
    // Remote ownership for every entry: docs/remote-options.md (AC-2278).
    public static readonly string[] EditedProperties =
    [
        "AgentsPaletteEnabled",
        "AgentsPaletteRailIcon",
        "AutoCloseOnExit",
        "AutomaticDockerCleanup",
        "CheckForUpdatesOnStartup",
        "CloneRoot",
        "CombineQueuedMessages",
        "DiscordNotificationsEnabled",
        "GlobalFocusRailLayout",
        "GlobalSingleSessionLayout",
        "GlobalStackSessionsVertically",
        "IdleThresholdMinutes",
        "IncludeNightlyBuilds",
        "LocalNotificationsEnabled",
        "LogDiagnosticSnapshots",
        "MemoryBudgetPercent",
        "MaxParallelRuns",
        "RunCpuCeilingPercent",
        "RunMemoryCeilingPercent",
        "MinimizeToTrayOnClose",
        "NotifyOnCiFailure",
        "MonitorMessagesPerHour",
        "NotificationSoundOnNeedsAttention",
        "NotificationSoundOnSessionFinished",
        "NotificationSoundsEnabled",
        "NotificationSoundVolume",
        "NotifyOnSessionFinished",
        "NotifyOnSessionIdle",
        "NotifyWhenAllSessionsIdle",
        "OpenInSimpleView",
        "OrchestratorMcpEnabled",
        "PluginRestartAdviceAfter",
        "QuickNoteGlobalHotkeyEnabled",
        "QuickNoteHotkeyKeyName",
        "RenderBackendSelection",
        "ScreenshotGlobalHotkeyEnabled",
        "ScreenshotHotkeyKeyName",
        "ScreenshotPreviewEnabled",
        "SelectedInputDevice",
        "SelectedGpuDevice",
        "SelectedOutputDevice",
        "SelectedReadAloudLanguage",
        "SelectedSttLanguage",
        "SelectedTerminalShell",
        "SessionFinishedCustomSoundPath",
        "SessionFinishedSound",
        "SelectedTranscriptionModel",
        "SelectedTtsVoice",
        "SelectedVoiceBackendPreference",
        "SessionIdleMinutes",
        "ShowDebugControls",
        "ShowTimestamps",
        "ShowUsagePillCacheHitRate",
        "ShowUsagePillCacheTemperature",
        "ShowUsagePillContext",
        "ShowUsagePillRateWindows",
        "ShowUsagePillSessionUsage",
        "TerminalCustomFontFamily",
        "TerminalCustomShell",
        "TerminalFontSelection",
        "TerminalFontSize",
        "NeedsAttentionCustomSoundPath",
        "NeedsAttentionSound",
        "ThemeMode",
        "VoiceAutoSubmit",
        "VoiceCustomModelName",
        "VoiceEnabled",
        "VoiceGlobalPushToTalk",
        "VoiceKeepModelsLoaded",
        "VoiceOpenMicSilenceTimeoutMs",
        "VoicePushToTalkKeyName",
        "VoiceStopReadAloudLevelThreshold",
        "VoiceStopReadAloudWhenSpeaking",
        "VoiceDuckOtherAudio",
        "VoiceDuckingPercent",
        "VoiceTtsSpeed",
        "WakeAgentsByDefault",
        "WebhookUrl",
        "WorktreeRoot",
        "Security.LockWithOperatingSystem",
        "Security.NodeEndpointEnabled",
        "Security.ShellAccessEnabled",
        "Security.TerminalAccessEnabled",
        "Swarm.ExtraInternalCidrsText",
        "Swarm.ReturnChoice",
        "AssistantOptions.AlwaysOnTop",
        "AssistantOptions.CompactionsBeforeRestart",
        "AssistantOptions.ContextCompactionPercent",
        "AssistantOptions.ConsentBypassAll",
        "AssistantOptions.IsEnabled",
        "AssistantOptions.PushToTalkKeyName",
        "AssistantOptions.RequireRole",
        "AssistantOptions.SelectedReadingLevel",
        "AssistantOptions.SpeakReplies",
        "AssistantOptions.WakeWordEnabled",
        "AssistantOptions.WakeWord",
        "AssistantOptions.WakeWordListeningSeconds",
        "AssistantOptions.SelectedSpeechMode",
        "AssistantOptions.SelectedSpeechMethod",
        "AssistantOptions.SelectedSpeechProfileLabel",
    ];

    // Cancel does not undo what these feed, which is exactly why each one has to be named here rather than simply left
    // off the list above: a new control lands in a category on purpose or the guard test fails.
    public static readonly string[] ImmediateOrTransient =
    [
        // Store visibility is saved by Manage stores immediately, independently of the Options Apply/Cancel cycle.
        "Plugins.HiddenStoreSourceKeys",
        // Companion strip preferences are applied by Customize immediately, outside Options.
        "CompanionStripLayout",
        "IsTestingMic",
        "OptionsSearchText",
        "BackupIncludesCredentials",
        "BackupIncludesProfiles",
        "ScheduledBackupSettings",
        "Swarm.Address",
        // AC-1352: inputs to a connect action, not settings persisted by Apply.
        "Security.ConnectNodeName",
        "Security.ConnectHost",
        "Security.ConnectPort",
        "Security.ConnectKey",
        "Security.ConnectFingerprint",
    ];

    // The handlers in `OptionsDialog.axaml.cs` that act on the spot and are not undone by Cancel (AC-999 §6).
    public static readonly string[] ImmediateActionHandlers =
    [
        "OnEnableEncryption",
        "OnDisableEncryption",
        "OnChangePassword",
        "OnCheckForUpdates",
        "OnOpenUpdate",
        "OnCreateBackup",
        "OnRestoreBackup",
        "OnStopBackup",
        "OnExportAssistantMemory",
        "OnImportAssistantMemory",
        "OnRefreshDiagnostics",
        "OnCopyDiagnostics",
    ];

    // Click handlers that, unlike the ones above, *are* undone by Cancel — they only fill in a field the Profiles
    // fingerprint already covers (`EditableProfileViewModel.ConfigDir`/`DefaultWorkingDirectory`/`ExecutablePath`,
    // reverted with the rest of the profile by `Profiles.LoadAsync()`).
    public static readonly string[] ReversibleValueHandlers =
    [
        "OnBrowseProfileConfigDir",
        "OnBrowseProfileWorkingDirectory",
        "OnBrowseProfileExecutable",
        "OnRestoreDefaults",
    ];

    // AC-2018: what the dialog loads after it is already on screen (`CockpitViewModel.OptionsLoadingPages`). Their
    // pages are covered while that runs, so the operator cannot have touched them; their baseline is taken once the
    // load is done, the rest when the dialog opens.
    public static readonly string[] LoadedAfterOpen =
    [
        "SelectedGpuDevice",
        "SelectedInputDevice",
        "SelectedOutputDevice",
        "Swarm.ExtraInternalCidrsText",
        "Swarm.ReturnChoice",
    ];

    // A cheap value-identity of everything staged, compared against the same string taken when the dialog
    // opened. Cheaper and less brittle than mirroring 60-odd properties into a buffer object, and it is only
    // ever used for equality — the string itself is never shown or stored.
    public static string SettledFingerprint(CockpitViewModel cockpit)
    {
        var parts = EditedProperties.Except(LoadedAfterOpen).Select(path => _Format(_Read(cockpit, path))).ToList();

        // Two collections the dialog edits in place, which no property path reaches.
        parts.Add(string.Join(Separator, cockpit.ShortcutRows.Select(row => row.Gesture)));
        parts.Add(cockpit.ModelIntelligence.LocalTableFingerprint);
        parts.Add(cockpit.Sync.Fingerprint);
        parts.Add(cockpit.UsageThresholdSettings is { } thresholds
            ? string.Join(
                Separator,
                thresholds.Providers.Concat(thresholds.AssistantProviders)
                    .SelectMany(provider => provider.Signals)
                    .Select(signal => $"{signal.SignalKey}={_Format(signal.Threshold)}"))
            : string.Empty);

        return string.Join(Separator, parts);
    }

    public static string LoadedAfterOpenFingerprint(CockpitViewModel cockpit)
    {
        var parts = LoadedAfterOpen.Select(path => _Format(_Read(cockpit, path))).ToList();

        // Profiles (AC-1001): a full serialization of every edited row's would-be-saved shape, added/removed rows
        // included, rather than a hand-kept list of property paths — the same reasoning `ToProfile()` already gives for
        // not exposing a typed selection per provider.
        parts.Add(cockpit.Profiles is { } profiles
            ? string.Join(Separator, profiles.Profiles.Select(profile => _ProfileFingerprint(profile.ToProfile())))
            : string.Empty);

        return string.Join(Separator, parts);
    }

    private static string _ProfileFingerprint(Cockpit.Core.Profiles.SessionProfile profile) =>
        // Guardrail paths and streamSilenceTimeoutSeconds in OptionDefaults stage with the complete profile, including Cancel.
        JsonSerializer.Serialize(profile) + Separator + JsonSerializer.Serialize(profile.ProviderConfig, profile.ProviderConfig.GetType());

    private static object? _Read(object? root, string path)
    {
        var current = root;
        foreach (var segment in path.Split('.'))
        {
            if (current is null)
            {
                return null;
            }

            current = current.GetType().GetProperty(segment)?.GetValue(current);
        }

        return current;
    }

    // Reference types that are not `IFormattable` are combo-box items picked from a fixed catalogue, so which
    // instance is selected is the change worth seeing — identity says that without every option type having to
    // override ToString.
    private static string _Format(object? value) => value switch
    {
        null => string.Empty,
        string text => text,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        // `bool` is neither a string nor `IFormattable`, and boxing it into the identity branch below would give
        // the same value a different answer on every call — every setting would read as changed.
        ValueType boxed => boxed.ToString() ?? string.Empty,
        _ => RuntimeHelpers.GetHashCode(value).ToString(CultureInfo.InvariantCulture),
    };
}
