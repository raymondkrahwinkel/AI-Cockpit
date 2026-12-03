using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Cockpit.App.Composition;
using Cockpit.App.Plugins;
using Cockpit.App.Services;
using Cockpit.App.ViewModels;
using Cockpit.App.Views;
using Cockpit.Core.Abstractions.Assistant;
using Cockpit.Core.Abstractions.Mcp;
using Cockpit.Core.Abstractions.Mentions;
using Cockpit.Core.Abstractions.Profiles;
using Cockpit.Core.Mcp;
using Cockpit.Core.Plugins;
using Cockpit.Core.Profiles;
using Cockpit.Core.Projects;
using Cockpit.Core.Sessions;
using Cockpit.Core.Toasts;
using Cockpit.Plugins.Abstractions;
using Cockpit.Plugins.Abstractions.Capabilities;
using Cockpit.Plugins.Abstractions.Consent;
using Cockpit.Plugins.Abstractions.Vault;
using Cockpit.Plugins.Abstractions.Projects;
using Cockpit.Plugins.Abstractions.Sessions;
using Cockpit.Core.Abstractions.Sessions;
using Cockpit.Core.Layout;
using Cockpit.Core.Abstractions.Voice;
using Cockpit.Core.Voice;
using Microsoft.Extensions.DependencyInjection;

namespace Cockpit.App;

// Lets an external caller verify the UI layout without a display attached (Iron Law #9: automated visual verification).
internal static partial class Screenshotter
{
    private const int DefaultWindowWidth = 1100;
    private const int DefaultWindowHeight = 760;

    private static Window _CompanionScene(bool empty)
    {
        var window = new CompanionWindow(null);
        window.ApplyLayout(CompanionSceneOrientation == "v" ? CompanionOrientation.Vertical : CompanionOrientation.Horizontal, alwaysOnTop: true);
        window.SetTools(empty ? [] : _CompanionSceneItems());
        return window;
    }

    private static Window _ElapsedScene(int width, int height, ReadingLevel level, bool assistant)
    {
        var session = new SessionViewModel { Title = "Session", ReadingLevel = level };
        session.Transcript.Add(new TranscriptEntryViewModel(TranscriptEntryKind.ToolUse, "")
        {
            ToolName = "Bash", ToolUseId = "elapsed-scene", InputJson = "{\"command\":\"dotnet build Cockpit.slnx\"}",
        });
        session.ShowActiveToolCalls([new SessionActiveToolCall("elapsed-scene", "Bash", DateTimeOffset.Now.AddSeconds(-72))]);
        if (assistant)
        {
            var chat = _AssistantChatViewModel(session);
            chat.IsSimpleViewHost = level == ReadingLevel.Simple;
            return new Window { Width = width, Height = height, Content = new AssistantChatView { DataContext = chat } };
        }

        session.IsShownInSimpleStand = level == ReadingLevel.Simple;
        return new Window { Width = width, Height = height, Content = new SessionView { DataContext = session } };
    }

    private static Window _BackgroundWorkScene()
    {
        var session = new SessionViewModel();
        session.Apply(new BackgroundTasksChanged
        {
            SessionId = "s1",
            Tasks =
            [
                new BackgroundTask("agent-1", BackgroundTaskKind.SubAgent, "Review the session driver changes"),
                new BackgroundTask("agent-2", BackgroundTaskKind.SubAgent, "Check the Background pop-out and tests"),
            ],
            Children =
            [
                new BackgroundTask("agent-1", BackgroundTaskKind.SubAgent, "Review the session driver changes")
                {
                    LastTool = "Bash", Tokens = 18400,
                },
                new BackgroundTask("agent-2", BackgroundTaskKind.SubAgent, "Check the Background pop-out and tests")
                {
                    LastTool = "mcp__Depot__depot_krahwinkel-it_nl__read_many", Tokens = 90700,
                },
                new BackgroundTask("agent-3", BackgroundTaskKind.SubAgent, "Review the parser")
                {
                    State = "completed", LastTool = "Bash", Tokens = 31200,
                },
                new BackgroundTask("agent-4", BackgroundTaskKind.SubAgent, "Read the project decisions")
                {
                    State = "completed", LastTool = "mcp__Depot__depot_krahwinkel-it_nl__read_many", Tokens = 90700,
                },
            ],
        });
        return new Window { Width = 450, Height = 380, Content = new Controls.BackgroundWorkList { DataContext = session } };
    }

    public const string Argument = "--screenshot";

    // A render that has not finished by now is stuck, not slow — and a stuck render used to hold the process
    // until somebody killed it, which from the outside is indistinguishable from a scene that takes a while (AC-1235).
    private static readonly TimeSpan RenderDeadline = TimeSpan.FromSeconds(120);

    public static bool IsRequested(string[] args) => args.Contains(Argument);

    // The whole command line this route answers, parsed here rather than in `Program` so that nothing between the
    // switch and the render touches the operator's state — see the call site for why that matters (AC-1235).
    // Returns the process exit code: every failure says why on stderr, and success names the file it wrote.
    public static int RunFromCommandLine(string[] args)
    {
        var index = Array.IndexOf(args, Argument);
        if (index + 1 >= args.Length)
        {
            Console.Error.WriteLine($"{Argument} requires an output PNG path argument.");

            return 1;
        }

        var outputPngPath = args[index + 1];

        // "--snapshot <path>" also dumps the laid-out visual tree as text (AC-86 verify loop), and
        // "--snapshot-target <x:Name>" scopes that dump to one control's subtree.
        var scene = _Value(args, "--scene");
        var snapshotPath = _Value(args, "--snapshot");
        var snapshotTarget = _Value(args, "--snapshot-target");

        // "--theme Light|Dark" renders the other variant (AC-860); the app's own default stands when it is absent.
        var theme = _Value(args, "--theme");
        if (theme is not null && theme is not ("Light" or "Dark"))
        {
            Console.Error.WriteLine($"--theme must be Light or Dark; it is \"{theme}\".");

            return 1;
        }

        CompanionScenePosition = _Value(args, "--pos") ?? CompanionScenePosition;
        CompanionSceneOrientation = _Value(args, "--orient") ?? CompanionSceneOrientation;
        if (_Value(args, "--popouts") is { } popOuts && int.TryParse(popOuts, out var count))
        {
            CompanionScenePopOuts = count;
        }

        var width = DefaultWindowWidth;
        var height = DefaultWindowHeight;
        if (_Value(args, "--size") is { } size)
        {
            if (size.Split('x') is not [var rawWidth, var rawHeight] ||
                !int.TryParse(rawWidth, out width) || !int.TryParse(rawHeight, out height))
            {
                Console.Error.WriteLine($"--size must be WxH in whole pixels; it is \"{size}\".");

                return 1;
            }
        }

        using var deadline = new Timer(
            _ =>
            {
                Console.Error.WriteLine(
                    $"Screenshot of scene \"{scene ?? "main window"}\" did not finish within {RenderDeadline.TotalSeconds:0} seconds; giving up.");
                Console.Error.Flush();
                Environment.Exit(1);
            },
            state: null,
            RenderDeadline,
            Timeout.InfiniteTimeSpan);

        try
        {
            Run(outputPngPath, width, height, scene, snapshotPath, snapshotTarget, theme);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Screenshot failed: {exception.Message}");

            return 1;
        }

        // The whole point of this route is a file an agent can look at, so the run only reports success once it has
        // one — an encoder that writes nothing used to leave exit 0 and an empty directory behind (AC-1235). Naming
        // the resolved path is what makes a relative one that landed elsewhere obvious rather than missing.
        var written = new FileInfo(Path.GetFullPath(outputPngPath));
        if (!written.Exists || written.Length == 0)
        {
            Console.Error.WriteLine($"Screenshot reported success but wrote no image to \"{written.FullName}\".");

            return 1;
        }

        Console.WriteLine($"Wrote {written.FullName} ({written.Length} bytes).");

        return 0;
    }

    private static string? _Value(string[] args, string name) =>
        Array.IndexOf(args, name) is var index && index >= 0 && index + 1 < args.Length ? args[index + 1] : null;

    public static void Run(string outputPngPath, int width = DefaultWindowWidth, int height = DefaultWindowHeight, string? scene = null, string? snapshotPath = null, string? snapshotTarget = null, string? theme = null)
    {
        if (!Path.GetExtension(outputPngPath).Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Screenshot output path must have a .png extension.", nameof(outputPngPath));
        }

        BuildHeadlessAvaloniaApp().SetupWithoutStarting();

        if (theme is not null)
        {
            Application.Current!.RequestedThemeVariant = theme == "Light" ? ThemeVariant.Light : ThemeVariant.Dark;
        }

        var window = ShowScene(scene, width, height);

        var frame = window.CaptureRenderedFrame()
            ?? throw new InvalidOperationException("Headless renderer produced no frame to capture.");

        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPngPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        frame.Save(outputPngPath, PngBitmapEncoderOptions.Default);

        if (!string.IsNullOrEmpty(snapshotPath))
        {
            _WriteSnapshot(window, snapshotPath, snapshotTarget);
        }

        window.Close();
    }

    // The window each scene name asks for. A table rather than a switch so the set of names can be read off it:
    // anything that has to cover every screen — the theme baseline (AC-338) above all — would otherwise be
    // working from a hand-written list, and a hand-written list is blind to exactly the scene nobody remembered.
    private static readonly Dictionary<string, Func<int, int, Window>> Scenes = _WithMentionScenes(_WithProjectScenes(new(StringComparer.Ordinal)
    {
        ["companion-tools"] = (_, _) => _CompanionScene(empty: false),
        ["companion-empty"] = (_, _) => _CompanionScene(empty: true),
        ["companion-popout"] = _CompanionPopOutScene,
        ["companion-strip"] = _CompanionStripScene,
        ["companion-look-along"] = _CompanionLookAlongScene,
        ["companion-customize"] = (w, h) => _CompanionCustomizeScene(w, h, reordered: false),
        ["companion-customize-reordered"] = (w, h) => _CompanionCustomizeScene(w, h, reordered: true),
        ["companion-live-note"] = _CompanionLiveNoteScene,
        ["companion-status"] = (w, h) => _CompanionStatusScene(w, h, "all"),
        ["companion-status-waiting"] = (w, h) => _CompanionStatusScene(w, h, "waiting"),
        ["companion-status-quiet"] = (w, h) => _CompanionStatusScene(w, h, "quiet"),
        ["companion-notifications"] = (w, h) => _CompanionNotificationsScene(w, h, terminal: false),
        ["companion-notifications-tty"] = (w, h) => _CompanionNotificationsScene(w, h, terminal: true),
        ["companion-assistant"] = (w, h) => _CompanionAssistantScene(w, h),
        ["companion-assistant-questions"] = (w, h) => _CompanionAssistantScene(w, h, questions: true),
        ["companion-screenshot"] = (w, h) => _CompanionAssistantScene(w, h, recipients: true),
        ["companion-screenshot-tty"] = (w, h) => _CompanionAssistantScene(w, h, recipients: true, tty: true),
        ["session-background-work"] = (_, _) => _BackgroundWorkScene(),
        // AC-2028: the status bar at rest and busy, the test-runs dialog, and the disk panel open on a critical drive.
        ["statusbar-rest"] = (_, _) => _StatusBarScene(busy: false),
        ["statusbar-hover"] = (_, _) => _StatusBarScene(busy: false),
        ["statusbar-busy"] = (_, _) => _StatusBarScene(busy: true),
        ["statusbar-disk-popup"] = (_, _) => _StatusBarScene(busy: false),
        // AC-2347: the vault hub's screens.
        ["vault-options"] = (_, _) => _VaultOptions(VaultAvailability.Available),
        ["vault-options-encryption-off"] = (_, _) => _VaultOptions(VaultAvailability.EncryptionOff),
        ["vault-statusbar-panel"] = (_, _) => _VaultStatusBarScene(),
        ["vault-consent"] = (width, height) => _VaultConsent(width, height),
        ["vault-consent-long"] = (width, height) => _VaultConsentLong(width, height),
        ["test-runs"] = (_, _) => _TestRunsScene(),
        ["child-history-sidebar"] = (_, _) => _ChildHistorySidebar(),
        ["child-history-sidebar-open"] = (_, _) => _ChildHistorySidebar(),
        ["child-history-popout"] = (_, _) => _ChildHistoryPopout(),
        ["tty-claude-child-popout"] = (_, _) => _TtyChildHistoryScene("Claude", false),
        ["tty-codex-child-popout"] = (_, _) => _TtyChildHistoryScene("Codex", false),
        ["tty-child-reading"] = (_, _) => _TtyChildHistoryScene("Claude", true),
        ["child-history-finished"] = (_, _) => _ChildHistoryScene("finished"),
        ["child-history-running"] = (_, _) => _ChildHistoryScene("running"),
        ["child-history-empty"] = (_, _) => _ChildHistoryScene("empty"),
        ["child-history-unavailable"] = (_, _) => _ChildHistoryScene("unavailable"),
        // AC-1827: the splash before its step UI appears, loading, slower than usual, carried on without, and failed.
        // AC-1829: the real window while projects and sessions are still loading.
        ["main-loading"] = (_, _) => _MainWhileLoading(),
        ["splash-fast"] = (_, _) => SplashScene.Fast(),
        ["splash-unlock"] = (_, _) => SplashScene.Unlock(),
        ["splash-unlock-busy"] = (_, _) => SplashScene.Unlock(busy: true),
        ["splash-unlock-wrong"] = (_, _) => SplashScene.Unlock(wrong: true),
        // AC-1879: Windows Hello in the unlock step — offered, cancelled (amber), and its key gone on this computer.
        ["splash-unlock-hello"] = (_, _) => SplashScene.Unlock(hello: "offered"),
        ["splash-unlock-hello-cancelled"] = (_, _) => SplashScene.Unlock(hello: "cancelled"),
        ["splash-unlock-hello-gone"] = (_, _) => SplashScene.Unlock(hello: "gone"),
        ["options-security-hello"] = (_, _) => _OptionsSecurityHello(),
        ["options-security-hello-busy"] = (_, _) => _OptionsSecurityHello(busy: true),
        ["options-hello-turn-on"] = (_, _) => new PasswordDialog
        {
            DataContext = new ViewModels.PasswordDialogViewModel(
                "Turn on Windows Hello",
                "Confirm with your encryption password. Windows then asks for your face, fingerprint or PIN once, to bind the key to this computer.",
                requiresCurrent: false,
                confirmOnlyNote: "Your password keeps working. Change it later and Windows Hello is turned off until you turn it on again."),
        },
        ["splash-unlocked"] = (_, _) => SplashScene.Unlock(unlocked: true),
        ["splash-unlocked-plugins"] = (_, _) => SplashScene.Unlock(unlocked: true, plugins: true),
        ["splash-unlock-reset"] = (_, _) => UnlockWindow.CreateResetConfirmation(),
        ["splash-loading"] = (_, _) => SplashScene.Loading(),
        ["splash-slow"] = (_, _) => SplashScene.Slow(),
        ["splash-skipped"] = (_, _) => SplashScene.Skipped(),
        ["splash-failed"] = (_, _) => SplashScene.Failed(),
        ["about"] = (_, _) => new AboutDialog { DataContext = ViewModels.AboutInfo.FromAssembly(typeof(Screenshotter).Assembly) },
        // AC-512: the in-app glossary — the guide's own depth stays on the website, this is what a fresh install
        // can still read without a browser.
        ["glossary"] = (_, _) => new GlossaryDialog(),
        // AC-512: the sidebar's Help flyout, opened the way session-settings-flyout already proves headless
        // rendering can — after the window is up, via the Hovers table below.
        ["help-menu"] = (_, _) => new MainWindow { DataContext = new ViewModels.CockpitViewModel() },
        ["sidebar-footer-menu"] = (_, _) => _SidebarFooterScene(simple: false),
        ["simple-help-menu"] = (_, _) => _SidebarFooterScene(simple: true),
        // AC-1763 (mockups Productivity v3 #09, Company v8 #22 and v7 #21): the sidebar's plugin cards — Productivity's two
        // buttons and its Tijd section in one card, the single-button plugins together in "Plugins" — open, or folded.
        ["sidebar-plugins"] = (width, height) => _PluginSidebarScene(width, height, folded: false),
        ["sidebar-plugins-folded"] = (width, height) => _PluginSidebarScene(width, height, folded: true),
        // AC-1750 (mockup AC-1749 v003): a kept tab with an unsaved marker beside the preview tab, italic and labelled.
        ["file-browser"] = (width, height) => _FileBrowserScene(width, height, readOnly: false),
        ["file-browser-readonly"] = (width, height) => _FileBrowserScene(width, height, readOnly: true),
        ["file-browser-hostkey"] = (width, height) => _FileBrowserScene(width, height, readOnly: false, hostKey: HostKeyScene.Changed),
        ["file-browser-hostkey-unverified"] = (width, height) => _FileBrowserScene(width, height, readOnly: false, hostKey: HostKeyScene.NotVerified),
        ["workspace-preview-tab"] = (_, _) => _WorkspacePreviewTabScene(),
        ["workspace-tab-overflow"] = (_, _) => _WorkspacePreviewTabScene(overflow: true),
        ["workspace-tab-overflow-middle"] = (_, _) => _WorkspacePreviewTabScene(overflow: true),
        ["workspace-tab-interactions"] = (_, _) => _WorkspacePreviewTabScene(overflow: true),
        ["workspace-tab-list"] = (_, _) => _WorkspacePreviewTabScene(overflow: true),
        ["workspace-menu-preview"] = (width, height) => _MarkdownFileScene(width, height, "preview"),
        ["workspace-menu-projects"] = (width, height) => _MarkdownFileScene(width, height, "preview"),
        // AC-1751 (mockup AC-1749 v003, flow 8): a keyed workspace popped out into its own window, with "⇤ Dock back".
        ["workspace-floating"] = (_, _) => _WorkspaceFloatingScene(),
        // AC-2024: the tab of a workspace whose plugin was just disabled.
        ["workspace-plugin-disabled"] = (_, _) => _WorkspacePluginDisabledScene(),
        // AC-1753 (mockup AC-1749 v003, flows 6 and 10): the Markdown editor live, with the caret in a table, as source, and read-only.
        ["markdown-editor"] = (width, height) => _MarkdownEditorScene(width, height, editor => editor.EditLine(12, atEnd: true)),
        ["markdown-file-new"] = (width, height) => _MarkdownFileScene(width, height, "new"),
        ["markdown-file-create"] = (_, _) => _NewMarkdownFileDialogScene(),
        ["markdown-file-new-folder"] = (_, _) => _NewMarkdownFileDialogScene("depot-new-folder"),
        ["markdown-file-new-folder-error"] = (_, _) => _NewMarkdownFileDialogScene("depot-new-folder-error"),
        ["markdown-file-editing"] = (width, height) => _MarkdownFileScene(width, height, "editing"),
        ["markdown-file-saved"] = (width, height) => _MarkdownFileScene(width, height, "saved"),
        ["markdown-file-conflict"] = (width, height) => _MarkdownFileScene(width, height, "conflict"),
        ["markdown-file-conflict-compare"] = (width, height) => _MarkdownFileScene(width, height, "conflict-compare"),
        ["markdown-file-readonly"] = (width, height) => _MarkdownFileScene(width, height, "readonly"),
        ["markdown-file-images"] = (width, height) => _MarkdownFileScene(width, height, "images"),
        ["markdown-file-live"] = (width, height) => _MarkdownFileScene(width, height, "live"),
        ["markdown-file-live-timeout"] = (width, height) => _MarkdownFileScene(width, height, "live-timeout"),
        ["markdown-file-live-light"] = (width, height) => _MarkdownFileScene(width, height, "live-light"),
        ["markdown-file-live-light-saved"] = (width, height) => _MarkdownFileScene(width, height, "live-light-saved"),
        ["markdown-file-sign-in-expired"] = (width, height) => _MarkdownFileScene(width, height, "sign-in-expired"),
        ["markdown-file-schema-mismatch"] = (width, height) => _MarkdownFileScene(width, height, "schema-mismatch"),
        ["markdown-file-viewer"] = (width, height) => _MarkdownFileScene(width, height, "viewer"),
        // AC-1900 (mockup AC-1895 v2, screens 4 and 4p): others' carets and selections, the avatars in the header, and the list they open.
        ["markdown-file-presence"] = (width, height) => _MarkdownFileScene(width, height, "presence"),
        ["markdown-file-agent"] = (width, height) => _MarkdownFileScene(width, height, "presence-agent"),
        ["markdown-file-presence-popover"] = (width, height) => _MarkdownFileScene(width, height, "presence"),
        ["markdown-file-presence-away"] = (width, height) => _MarkdownFileScene(width, height, "presence-away"),
        ["markdown-file-saver-saved"] = (width, height) => _MarkdownFileScene(width, height, "presence-saved"),
        ["markdown-file-saver-not-yet"] = (width, height) => _MarkdownFileScene(width, height, "presence-not-yet"),
        ["markdown-file-saver-agent"] = (width, height) => _MarkdownFileScene(width, height, "presence-agent"),
        ["preview-tab"] = (width, height) => _MarkdownFileScene(width, height, "preview"),
        ["markdown-file-floating"] = (width, height) => _MarkdownFileScene(width, height, "floating"),
        ["markdown-file-discard"] = (_, _) => new ConfirmationDialog
        {
            DataContext = new ConfirmationDialogViewModel("Discard unsaved changes?",
                "Close md-editor-in-cockpit.md without saving? Your changes will be lost.", "Discard changes"),
        },
        // AC-1972: Close all on a strip with sessions, an unsaved file, an empty desk and a preview — one question.
        ["workspace-bulk-close"] = (_, _) => _WorkspaceBulkCloseScene(),
        ["markdown-editor-table"] =(width, height) => _MarkdownEditorScene(width, height, editor => editor.EditLine(27, atEnd: true)),
        ["markdown-editor-source"] = (width, height) => _MarkdownEditorScene(width, height, editor => editor.ShowSource = true),
        ["markdown-editor-readonly"] = (width, height) => _MarkdownEditorScene(width, height, editor =>
        {
            editor.IsReadOnly = true;
            editor.MarkLine(7);
        }),
        // AC-1549: a reminder going off with the plugin's screen closed — the cockpit's own toast, its three buttons.
        ["toast-reminder"] = (width, _) => _ReminderToastScene(width),
        // AC-1033: the knowledge base in the five states that decide whether it works. A plugin's own branch
        // is not staged here — it would need a plugin assembly this build has not loaded; HelpWindowTests
        // covers it instead, in both configurations.
        ["help"] = (_, _) => _Help(null),
        ["help-article"] = (_, _) => _Help(new Core.Help.HelpAddress("welcome")),
        ["help-deep-link"] = (_, _) => _Help(
            new Core.Help.HelpAddress("core-concepts", "profile"), "a “?” beside a session's profile"),
        ["help-search"] = (_, _) => _HelpSearching("plugin"),
        ["help-broken-link"] = (_, _) => _Help(new Core.Help.HelpAddress("slack", "interactivity")),
        ["single-instance"] = (_, _) => new SingleInstanceNoticeDialog(),
        ["options"] = (_, _) => new OptionsDialog { DataContext = new ViewModels.CockpitViewModel() },
        ["options-notifications"] = (_, _) => _OptionsOnTab("Notifications"),
        ["shortcuts"] = (_, _) => _OptionsOnTab("Shortcuts"),
        // AC-1814: Options › Model intelligence with data, and with too little data for any pattern.
        ["options-model-intelligence"] = ModelIntelligenceScene.Filled,
        ["options-model-intelligence-unknown"] = ModelIntelligenceScene.Unknown,
        // AC-1846: Options › Sync, unchanged and with pending changes, and the conflict between two servers.
        ["options-sync"] = SyncScene.Unchanged,
        ["options-sync-changes"] = SyncScene.Changed,
        ["options-sync-servers"] = SyncScene.Changed,
        ["options-sync-picker"] = SyncScene.Changed,
        // AC-1847: the Profiles row opened with two overrides, and the same choice as a field on the profile page.
        ["options-sync-profiles"] = SyncScene.Profiles,
        ["options-sync-profile-dialog"] = SyncScene.ProfilePage,
        ["options-sync-conflict"] = (width, height) => SyncScene.Disagree(width, height),
        ["debug"] = (_, _) => _OptionsOnTab("Debug"),
        ["appearance"] = (_, _) => _OptionsOnTab("Appearance"),
        // AC-445: the Layout section (single session / stack vertically / focus + rail) lives on the Sessions
        // tab, not the Notifications tab "options" opens on.
        ["session-layout"] = (_, _) => _OptionsOnTab("Sessions"),
        ["options-run-limits"] = (width, height) =>
        {
            var dialog = _OptionsOnTab("Sessions");
            dialog.Width = width;
            dialog.Height = height;
            return dialog;
        },
        // AC-445: the workspace ⚙'s own Layout flyout, opened the way session-settings-flyout already proves
        // headless rendering can. Needs a session so `ShowSessionGrid` shows the toolbar the ⚙ lives in.
        ["workspace-layout-flyout"] = (width, height) => _MainWindowWithOneSession(width, height),
        ["session-tree"] = (width, height) => _MainWindowWithSessionTree(width, height),
        // AC-1503: what the first start after a restore says about the sign-ins that came back empty.
        ["restore-signins"] = (width, height) => _MainWindowAfterARestore(width, height),
        ["depot-invitation"] = (width, height) => _MainWindowWithDepotInvitation(width, height),
        // AC-1000: Voice and Assistant are now separate top-level categories rather than Carousel sub-pages of one
        // Voice tab — own scenes rather than reusing "options", since neither category renders on the category that
        // scene opens on (Notifications) and a layout change to a page nothing captures is a layout change nobody
        ["voice-transcribe"] = (_, _) => _OptionsOnTab("Voice"),
        ["voice-wake-word"] = (_, _) => _OptionsWakeWord(),
        // AC-1881: an Optimus laptop — the backend combo offers each GPU and Auto names the dedicated one.
        ["voice-transcribe-gpus"] = (_, _) => _OptionsVoiceWithTwoGpus(),
        ["voice-assistant"] = (_, _) => _OptionsAssistantPage(),
        ["assistant-speech"] = (_, _) => _OptionsAssistantPage(),
        ["assistant-speech-profile"] = (_, _) => _OptionsAssistantPage(speechProfile: true),
        ["assistant-speech-full"] = (_, _) => _OptionsAssistantPage(fullSpeech: true),
        ["assistant-speech-rules"] = (_, _) => _OptionsAssistantPage(rulesSpeech: true),
        ["assistant-speech-unavailable"] = (_, _) => _OptionsAssistantPage(audioAvailable: false),
        // AC-1567: the organisation's rule set as the read-only block on the same page.
        ["options-assistant-org-rules"] = (_, _) => _OptionsAssistantPage(orgRules: true),
        // AC-1000: the consent-bypass state (one recognised source, one orphaned #K11 key) that used to render on
        // the old "voice-assistant" scene now lives on Security — its own scene rather than folding it into a plain
        // "security" scene, since nothing else needs that seeded ConsentBypassSources state.
        ["security-consent-bypass"] = (_, _) => _OptionsSecurityConsentBypassPage(),
        // AC-1082: a refusing plugin row and an unrelated pending change at once — the footer state that used to
        // draw the refusal over "Unsaved changes" in the same grid column.
        ["options-apply-blocked"] = (_, _) => _OptionsApplyBlockedFooter(),
        // AC-289: a provider plugin's own page carrying the usage warnings it declared, moved there from Sessions.
        ["options-plugin-declared"] = (_, _) => _OptionsPluginDeclared(),
        ["options-page-loading"] = (_, _) => _OptionsPageLoading(),
        // AC-1508: Options → Backup with a Depot connection chosen under Where to, and the backups it holds.
        ["options-backup-depot"] = (_, _) => _OptionsBackupToDepot(),
        // AC-1662: the scheduled backup's status line after a successful run.
        ["options-backup-status"] = (_, _) => _OptionsBackupStatus(),
        ["profiles"] = (_, _) => new ManageProfilesDialog { DataContext = new ViewModels.ManageProfilesDialogViewModel(), Height = 900 },
        // AC-1992: the Brain picker on a profile whose brain is listed by one of two servers that both have a "Zyra",
        // with a third server whose listing failed, said under the picker rather than shown as an empty list.
        ["profiles-brain-picker"] = (_, _) => _ManageProfilesBrainPicker(),
        // AC-1019: Options → Profiles at a resting height much shorter than the selected profile's detail form, so
        // the list column (with Add/Remove) and the detail column can be seen scrolling independently rather than
        // sharing one page-wide ScrollViewer.
        ["options-profiles"] = (_, _) => _OptionsProfilesPage(),
        ["options-profiles-focus"] = (_, _) => _OptionsProfilesPage(focusProfile: true),
        ["options-swarm"] = (_, _) => _OptionsSwarm(),
        ["options-swarm-kicked"] = (_, _) => _OptionsSwarm(removal: "Laptop removed this machine from the swarm. Your sessions here keep running. Join again with confirmation on both screens and a new rank. removed_from_swarm"),
        ["options-swarm-removal-pending"] = (_, _) => _OptionsSwarm(removal: "Kicked · removal_pending: sleeping members learn the signed removal at their next contact."),
        ["options-swarm-no-answer"] = (_, _) => _OptionsSwarm(failure: "no_answer"),
        ["options-swarm-refused"] = (_, _) => _OptionsSwarm(failure: "connection_refused"),
        ["options-swarm-certificate"] = (_, _) => _OptionsSwarm(failure: "certificate_changed"),
        ["options-swarm-public"] = (_, _) => _OptionsSwarm(failure: "address_not_internal"),
        ["options-swarm-empty"] = (_, _) => _OptionsSwarm(empty: true),
        ["options-swarm-invalid-cidr"] = (_, _) => _OptionsSwarm(invalidCidr: true),
        ["options-swarm-settings"] = (_, _) => _OptionsSwarm(),
        ["options-swarm-incoming"] = (_, _) => _OptionsSwarm(incoming: true),
        // AC-1458: the connect form after a connect that went through — they match, and Connected; and the four
        // connection statuses beside the four outcomes, each drawn by the same view the Servers page uses.
        ["options-servers"] = (_, _) => _OptionsServers(connected: true),
        ["options-servers-disconnected"] = (_, _) => _OptionsServers(connected: false),
        ["options-nodes-status"] = (width, height) => _NodesConnectionStatus(width, height),
        // AC-1456: a connect server as a group in the session list, by an admin key and by a scoped operate key.
        // AC-1762: the sidebar's foldable sections, open and with This machine and the server folded, beside mockup v8.
        ["sidebar"] = (width, height) => ServerGroupScene.Sidebar(width, height, collapsed: false),
        ["sidebar-collapsed"] = (width, height) => ServerGroupScene.Sidebar(width, height, collapsed: true),
        ["sidebar-waiting"] = ServerGroupScene.SidebarWaiting,
        ["swarm-sidebar"] = (width, height) => _SwarmSidebar(width, height),
        ["swarm-sidebar-asleep"] = (width, height) => _SwarmSidebar(width, height, asleep: true),
        ["swarm-sidebar-start"] = (width, height) => _SwarmSidebar(width, height, start: true),
        ["swarm-sidebar-empty"] = (width, height) => _SwarmSidebar(width, height, empty: true),
        ["server-group"] = ServerGroupScene.Admin,
        ["server-group-operate"] = ServerGroupScene.Operate,
        ["server-start-refused"] = ServerGroupScene.StartRefused,
        ["remote-window"] = ServerGroupScene.Remote,
        ["remote-projects"] = ServerGroupScene.RemoteProjects,
        ["remote-project-new"] = (_, _) => ServerGroupScene.RemoteProjectEditor(existing: false),
        ["remote-project-edit"] = (_, _) => ServerGroupScene.RemoteProjectEditor(existing: true),
        ["remote-options-security"] = (_, _) => ServerGroupScene.RemoteOptions("security"),
        ["remote-options-swarm"] = (_, _) => ServerGroupScene.RemoteOptions("swarm"),
        ["remote-options-servers"] = (_, _) => ServerGroupScene.RemoteOptions("servers"),
        ["server-pane-permission"] = ServerGroupScene.Permission,
        // AC-1457: the Health tab of a connect server, for an admin key (alarm, device code) and for an operate key.
        ["server-health"] = ServerGroupScene.Health,
        ["server-health-operate"] = ServerGroupScene.HealthOperate,
        // Its own scene rather than a state of "profiles": it is a different window with a different, shorter set of
        // blocks, and the one control this ticket moved — the restart, which only shows with a living assistant behind
        // it — renders nowhere else.
        ["assistant-profile"] = (_, _) => new AssistantProfileDialog
        {
            DataContext = new ViewModels.AssistantProfileDialogViewModel(
                new _FakeAssistantSessionHost(),
                // AC-1994: one Depot server with brains, so the shared picker shows on the slot's stored brain.
                new Composition.PluginRegistrations(new _FakeClaudeProviderRegistry(), memorySources: new _MemorySourceRegistry([_BrainServer("depot", "Acme", "depot.acme.example")])),
                _ConfigViews(ClaudePluginProfile.ProviderId, _ => new _PlaceholderConfigView())),
            Height = 1220,
        },
        // The Default kind editor (AC-139) in each of its three states: a Claude profile (has a TTY route) with the
        // toggle pre-set to TTY, the same profile with it pre-set to SDK, and a local-provider profile (no TTY route at
        // all) where the toggle disappears in favour of a plain "SDK-only" label.
        ["profiles-default-kind-tty"] = (_, _) => _ManageProfilesWithDefaultKind(SessionKind.Tty),
        ["profiles-default-kind-sdk"] = (_, _) => _ManageProfilesWithDefaultKind(SessionKind.Sdk),
        ["profiles-default-kind-sdk-only"] = (_, _) => _ManageProfilesSdkOnlyDefaultKind(),
        // AC-2026: the Maximum parallel sessions field, set to 2, scrolled into view.
        ["profiles-max-parallel-sessions"] = (_, _) => _ManageProfilesEditing(
            new SessionProfile("work", ClaudePluginProfile.Create("/home/raymond/.claude-work", null), Purpose: "Primary Claude profile") { MaxParallelSessions = 2 }),
        // AC-1102: SESSION DEFAULTS had no scene at all, so the one block where an option can read as set or unset
        // could not be looked at. Stages both states and both control shapes at once — see the builder's remarks.
        ["profiles-plugin-option-defaults"] = (_, _) => _ManageProfilesPluginOptionDefaults(),
        ["verify-runners"] = (_, _) => new VerifyRunnersDialog { DataContext = new ViewModels.VerifyRunnersViewModel() },
        ["verify-runners-edit"] = (_, _) => _VerifyRunnersEditing(),
        ["new-session-roles"] = (_, _) => _RoleScene(false),
        ["assistant-profile-roles"] = (_, _) => _RoleScene(true),
        ["new-session"] = (_, _) => new NewSessionDialog { DataContext = new ViewModels.NewSessionDialogViewModel() },
        // AC-2411: the MCP total per route — a local model preloads every schema (here over a tenth of its 16k window, so
        // the amber hint shows), Claude loads them on demand.
        ["new-session-mcp-local"] = (_, _) => _NewSessionMcp(new OllamaConfig("http://localhost:11434", "qwen3:14b", ContextTokens: 16384)),
        ["new-session-mcp-claude"] = (_, _) => _NewSessionMcp(ClaudePluginProfile.Create("~/.claude-personal", null)),
        // AC-2026: the dialog on a profile that already runs its parallel-session maximum: the reason shows and Start is off.
        ["new-session-profile-full"] = (_, _) => new NewSessionDialog
        {
            DataContext = new ViewModels.NewSessionDialogViewModel
            {
                FullReason = profile => $"Profile '{profile.Label}' is at its maximum of 2 parallel sessions (2 open: Cockpit, Depot; 0 delegated). Close a session or wait for a task to finish.",
            },
        },
        // The project editor and the projects window, both of which show a project's own information rows
        // (AC-295) — the editor as key/value boxes, the window as the label-over-value block a card shows.
        ["project-editor"] = (_, _) => new ProjectDialog { DataContext = new ViewModels.ProjectDialogViewModel() },
        // AC-1993: the shared Brain picker where the project's Assistant field sits.
        ["project-editor-brain-picker"] = (_, _) => _ProjectEditorWithBrainPicker(),
        // The same editor once a plugin contributes a memory source (AC-165/166). Its own scene because the Memory
        // row only grows its picker when something is registered, and nothing is in a plain render: without this the
        // one state the operator sees differently is the one state that cannot be looked at.
        ["project-editor-memory-source"] = (_, _) => _ProjectEditorWithMemorySource(),
        ["project-editor-resources"] = (_, _) => _ProjectEditorWithResources(),
        // AC-605: the three scope shapes/actions that scene above has no room left to show alongside its own two
        // rows — see _ProjectEditorWithResourceScopes's own remarks on why this is a separate scene rather than
        // more rows crammed into that one.
        ["project-editor-resource-scopes"] = (_, _) => _ProjectEditorWithResourceScopes(),
        // Name and Behaviour are shared (Name read-only, Behaviour editable — the badge's own two lock states),
        // Description/ Logo/MCP overlay/the worktree switch stay local, each carrying its own "● This machine" badge
        // rather than no badge at all, since the project as a whole has a claim (HasFieldOwnership) (AC-604).
        ["project-editor-ownership"] = (_, _) => _ProjectEditorWithOwnership(),
        // AC-248: the warning is the one thing on this screen that has to read while the checklist around it is
        // locked, so it needs a scene where the overlay is both claimed and read-only.
        ["project-editor-mcp-not-here"] = (_, _) => _ProjectEditorWithUnavailableMcpServer(),
        // AC-620, IL#9: the confirmation screen before a local project's first publish — the design-time sample already
        // carries a portable resource, a machine-scope one and a filled connection/target picker, so this scene draws
        // the same populated state the design-time previewer does rather than an empty shell (AC-699).
        ["share-project-dialog"] = (_, _) => new ShareProjectDialog { DataContext = new ShareProjectDialogViewModel(), Height = 900 },
        // Stage populated and empty server families together to prove both row states within the dialog clamp
        // (AC-499).
        ["project-editor-memory-source-families"] = (_, _) => _ProjectEditorWithMemorySourceFamilies(),
        // Give each mutually exclusive picker state its own scene so sign-in and load failures cannot look like an
        // empty list (AC-502).
        ["memory-source-location-picker"] = (_, _) => _MemorySourceLocationPicker(),
        ["memory-source-location-picker-sign-in"] = (_, _) => _MemorySourceLocationPickerSignIn(),
        ["memory-source-location-picker-error"] = (_, _) => _MemorySourceLocationPickerError(),
        // Use a long, mixed-height list to prove the preselected current row scrolls into view correctly (AC-499).
        ["memory-source-location-picker-current"] = (_, _) => _MemorySourceLocationPickerCurrent(),
        // AC-499: the other half of the same case — a Reference the picker's list does not contain (removed,
        // mistyped, no longer visible to this login). Nothing selected; see the view model's own remarks on why a
        // stale value never falls back to picking something else.
        ["memory-source-location-picker-current-missing"] = (_, _) => _MemorySourceLocationPickerCurrentMissing(),
        // AC-503: the three states a Memory row's own reachability check can land on — confirmed, not found, and
        // not signed in/unreachable — staged directly (see _ProjectEditorWithMemorySourceReachability's own
        // remarks on why this scene sets Reachability rather than going through a real check delegate).
        ["project-editor-memory-source-reachability"] = (_, _) => _ProjectEditorWithMemorySourceReachability(),
        // A row's "Send along" checkbox (AC-486) — its own scene rather than a third row in the one above; see
        // _ProjectEditorWithInstructionsSendAlong's own remarks on why combining the two cost the resources scene
        // a hint it had already proved visible.
        ["project-editor-instructions-send-along"] = (_, _) => _ProjectEditorWithInstructionsSendAlong(),
        // AC-612: a row pointing at a likely secrets location — its own scene rather than a row folded into
        // project-editor-resources or project-editor-resource-scopes above, the same "no room left under the fold"
        // reasoning both of those scenes' own remarks already give, and see _ProjectEditorWithSecretPath's own remarks
        ["project-editor-secret-path"] = (_, _) => _ProjectEditorWithSecretPath(),
        // AC-245: the "Shared via Depot — …" groups beside the local projects — one healthy group with two rows
        // (name/description/role pill, "Not set up yet" badge), one group carrying a source error instead.
        // AC-246: the "Finish setting up…" bind step — bare, Profile required and Folder optional, matching the AC-242
        // mockup section 4.
        ["shared-project-binding"] = (_, _) => new SharedProjectBindingDialog { DataContext = new ViewModels.SharedProjectBindingDialogViewModel() },
        // AC-247, mockup section 6: the conflict window ProjectDialogViewModel.SaveAsync opens on a checksum
        // mismatch — the design-time instance's own two rows (one collision, one one-sided remote change) prove
        // both row shapes render and the warning note only shows for the collision.
        ["project-conflict"] = (_, _) => new ProjectDefinitionConflictDialog { DataContext = new ViewModels.ProjectDefinitionConflictViewModel() },
        // AC-1510: settings both machines changed since they last agreed, one answered and two still open, so both row
        // states and the enabled Apply show.
        ["settings-conflict"] = (_, _) =>
        {
            var conflicts = new ViewModels.SettingsConflictViewModel();
            conflicts.Rows[0].TakeTheirs = true;
            return new SettingsConflictDialog { DataContext = conflicts };
        },
        // --size 900x900) used to get the built-in size back regardless — the block rendered, but entirely below the
        // fold, which is what actually happened here (measured: at the built-in size only the section's heading,
        // half-cut, was ever on screen) (AC-246).
        ["shared-project-binding-resource-rows"] = (width, height) =>
            new SharedProjectBindingDialog { DataContext = ViewModels.SharedProjectBindingDialogViewModel.DesignSampleWithResourceRows(), Width = width, Height = height },
        // AC-618: categories as the list's main grouping, in a non-alphabetical order ("Werk" before "Privé"), with
        // "Uncategorized" always last (and shown even though nothing is left in it here) and every card's origin
        // badge — "● This machine" and "◆ Depot — Work" — now that the old "On this machine" heading is gone.
        ["plugin-store"] = (_, _) => _PluginStore(),
        ["plugin-store-organizations"] = (_, _) => new PluginStoreDialog { DataContext = _PluginStoreOrganizations() },
        ["plugin-store-installed"] = (_, _) => _PluginStoreInstalled(),
        ["plugin-store-installed-sources"] = (_, _) => _PluginStoreInstalledSources(),
        ["plugin-store-two-stores"] = (_, _) => new PluginStoreDialog { DataContext = _PluginStoreTwoStores() },
        ["plugin-store-switch-consent"] = (_, _) => new ConfirmationDialog
        {
            DataContext = new ViewModels.ConfirmationDialogViewModel("Confirm plugin publisher",
                ViewModels.PluginConsentTerms.PublisherMessage(new PluginKeyConsentRequest("docker", "1.9.0", PluginTrustDecision.SourceChanged,
                    null, null, null, null, null, null, null, "depot:depot.acme.example/acme")), "Install"),
        },
        // AC-2024: the list right after a live disable, with no restart banner.
        ["plugin-store-disabled-live"] = (_, _) => _PluginStoreDisabledLive(),
        ["plugin-store-updates-incompatible"] = (_, _) => _PluginStoreUpdatesWithIncompatible(),
        ["plugin-store-update-failed"] = (_, _) => _PluginStoreUpdateFailed(),
        // AC-2025: Update all, the plugins updated while the cockpit ran; the mixed batch with its one restart notice and its failure; the memory advice.
        ["plugin-store-updated-live"] = (_, _) => _PluginStoreUpdatedLive(mixed: false),
        ["plugin-store-update-all-mixed"] = (_, _) => _PluginStoreUpdatedLive(mixed: true),
        ["plugin-store-restart-advice"] = (_, _) => _PluginStoreRestartAdvice(),
        // AC-553: the eleven bundled plugins' real logo tiles — its own scene, not added to `_SampleStorePlugins`,
        // whose row count PluginStoreBusyGateTests asserts on. Height raised past the dialog's own 820: twelve
        // rows do not fit at rest.
        ["plugin-store-logos"] = (_, _) => new PluginStoreDialog { DataContext = _PluginStoreWithLogos(), Height = 1900 },
        // The store's two busy states (AC-420) — otherwise only reachable while a real download is in flight.
        ["plugin-store-installing"] = (_, _) => _PluginStoreBusy(percent: null, "Downloading 'GitHub Issues' v1.8.0… 12.4 / 38.0 MB"),
        ["plugin-store-updating"] = (_, _) => _PluginStoreBusy(percent: 200.0 / 6, "Updating 'Git status' (3 of 6)…"),
        ["manage-stores"] = (_, _) => _ManageStores(),
        ["tasks"] = (_, _) => new DelegatedTasksDialog { DataContext = new ViewModels.DelegatedTasksViewModel() },
        // AC-397, populated: the empty shape is the design-time one and proves nothing about the row templates, and
        // this window is five lists whose failure mode is one of them quietly bound to the wrong collection.
        ["agent-line"] = (_, _) => new AgentLineInspectorDialog { DataContext = _AgentLine() },
        ["set-status"] = (_, _) => new SetStatusDialog { DataContext = new ViewModels.SetStatusDialogViewModel("AC-32 — manual status") },
        ["mcp-advisory-checklist"] = (_, _) => _McpAdvisoryChecklist(),
        ["mcp-advisory-details"] = (_, _) => new MainWindow { DataContext = _McpAdvisoryDetails() },
        ["mcp-advisory-options"] = (_, _) => _McpAdvisoryOptions(),
        ["session-mcp"] = (_, _) => new SessionMcpDialog { DataContext = new ViewModels.SessionMcpDialogViewModel() },
        // AC-492: the quick-note surface with a failed write, since that is the state the ticket's one hard rule is
        // about — the note stays, and the line under it says why.
        ["quick-note"] = (_, _) => new QuickNoteWindow { DataContext = new ViewModels.QuickNoteViewModel { Note = "Ask finance for the Q3 numbers before Friday.", Message = "Could not save: Depot is unreachable. Your note is kept here." } },
        ["session"] = (_, _) => new MainWindow { DataContext = new ViewModels.CockpitViewModel { GlobalSingleSessionLayout = true } },
        // AC-1301: the Simple stand. Its own scene because it is the one thing no other scene can show — that
        // the panels stand is hidden rather than dismantled, and that the title bar and the status bar around
        // both stands are the same in either.
        ["simple-view"] = (_, _) => new MainWindow { DataContext = _SimpleStand(withAssistant: true) },
        ["usage-pill-cache"] = (_, _) => _UsagePillCacheWarmth(),
        // Tall enough to reach "4. Usage pill", which the Appearance page keeps below the fold.
        ["usage-pill-options"] = (_, _) =>
        {
            var dialog = _OptionsOnTab("Appearance");
            dialog.Height = 1000;
            return dialog;
        },
        ["ac2066-assistant-claude"] = (_, _) => new MainWindow { DataContext = _UsageSimpleScene(true, false, false) },
        ["ac2066-assistant-codex"] = (_, _) => new MainWindow { DataContext = _UsageSimpleScene(true, true, false) },
        ["ac2066-docked-claude"] = (_, _) => new MainWindow { DataContext = _UsageSimpleScene(false, false, false) },
        ["ac2066-docked-codex"] = (_, _) => new MainWindow { DataContext = _UsageSimpleScene(false, true, false) },
        ["ac2066-session-claude"] = (_, _) => new MainWindow { DataContext = _UsageSimpleScene(false, false, true) },
        ["ac2066-session-codex"] = (_, _) => new MainWindow { DataContext = _UsageSimpleScene(false, true, true) },
        // AC-1302 criterion 4(b): the same stand with no assistant session, so the rail has no root to hang a
        // tree under and lists the sessions flat. Its own scene because that is a different rail, not a variation.
        ["simple-view-no-assistant"] = (_, _) => new MainWindow { DataContext = _SimpleStand(withAssistant: false) },
        // Assistant threads: the stand with no dock tab and no chip counts open questions on its assistant row.
        ["simple-view-assistant-questions"] = (_, _) => new MainWindow { DataContext = _SimpleStandWithQuestions() },
        // Assistant threads in the Simple stand's own column: the third host, which draws no frame of its own.
        ["simple-view-assistant-threads"] = (_, _) => new MainWindow { DataContext = _SimpleStandWithThreads() },
        // AC-1305: the same stand with two sessions waiting for consent outside its column. Its own scene because
        // the notification only exists in that state, and because two at once is the case the prototype never drew.
        ["simple-view-consent"] = (_, _) => new MainWindow { DataContext = _SimpleStandAwaitingConsent() },

        // AC-1528: Home (mockup simple-view-home-en.png) — the greeting, its own box, what waits and the projects.
        ["simple-view-home"] = (_, _) => new MainWindow { DataContext = _SimpleStandHome() },
        // AC-1824: the plugin dock panels on the Simple stand's rail — collapsed, a browser-like panel open, a file tree open.
        ["simple-dock-rail-collapsed"] = (_, _) => new MainWindow { DataContext = _SimpleStandWithDockRail(null) },
        ["simple-dock-rail-browser"] = (_, _) => new MainWindow { DataContext = _SimpleStandWithDockRail("sample.browser") },
        ["simple-dock-rail-over-assistant"] = (_, _) => new MainWindow { DataContext = _SimpleStandWithDockRail("sample.browser", sessionPicked: true) },
        ["simple-dock-rail-back-to-assistant"] = (_, _) => new MainWindow { DataContext = _SimpleStandWithDockRail(null, sessionPicked: true) },
        ["simple-dock-rail-files"] = (_, _) => new MainWindow { DataContext = _SimpleStandWithDockRail("sample.files") },
        // AC-1532: Earlier conversations over Home (mockup simple-view-history.png).
        ["simple-view-history"] = (_, _) => new MainWindow { DataContext = _SimpleStandHistory() },
        // AC-1527: the stand's Projects page, reached through the rail's own entry.
        ["simple-view-projects"] = (_, _) => new MainWindow { DataContext = _SimpleStandProjects() },
        ["simple-view-projects-detail"] = (_, _) => new MainWindow { DataContext = _SimpleStandProjects("Cockpit") },
        // AC-1529: a picked conversation in a project, at work — the header, the stand and Stop over the 720px column.
        ["simple-view-conversation"] = (_, _) => new MainWindow { DataContext = _SimpleStandConversation() },
        // AC-488: Home on a cockpit that has no projects yet, the second place the starting-point gallery is drawn.
        ["simple-view-home-long-name"] = (_, _) => new MainWindow { DataContext = _SimpleStandHome(longName: true) },
        ["simple-view-home-empty"] = (_, _) => new MainWindow { DataContext = _SimpleStandHome(withProjects: false) },
        // AC-1316: the assistant's own conversation with it switched off — the reason where its rows would stand.
        ["simple-view-assistant-off"] = (_, _) => new MainWindow { DataContext = _SimpleStandAssistant(assistantOff: true) },
        // AC-1321: the node while a paired controller holds the line — the takeover notice, and no button, since nothing here ends it.
        ["simple-view-assistant-controlled"] = (_, _) => new MainWindow { DataContext = _SimpleStandAssistant(controlled: true) },
        ["scratch-empty"] = (_, _) => new MainWindow { DataContext = _SimpleStandConversation(withCost: true) },
        ["scratch-grown"] = (_, _) => new MainWindow { DataContext = _SimpleStandConversation(withCost: true) },
        ["scratch-hover"] = (_, _) => new MainWindow { DataContext = _SimpleStandConversation(withCost: true) },
        // AC-1533: the same conversation with ⋯ → Details open — where it works, what it may do, its cost and model.
        ["simple-view-conversation-details"] = (_, _) => new MainWindow { DataContext = _SimpleStandConversation(withCost: true) },
        // A restored profile whose start cannot succeed on this machine: the reason where the off notice stands, tried once.
        ["simple-view-assistant-failed"] = (_, _) => new MainWindow { DataContext = _SimpleStandAssistant(failedToStart: "The assistant could not start: An error occurred trying to start process '/home/raymond/.local/bin/claude'. The system cannot find the file specified.") },
        // AC-696: two sessions on the desk showing, a third on another. Its own scene because the plain
        // "session" one puts every session on one desk and so cannot show the difference: these two used to
        // lay out as the top row of a 2x2, the other desk's session claiming an empty row underneath.
        ["session-two-desks"] = (_, _) => new MainWindow { DataContext = _TwoSessionDesks() },
        // AC-670: the focus+rail layout, which is the only way to see what a rail tile actually renders as — a
        // miniature of the terminal with the controls you drive it with taken out, one column deep.
        ["focus-rail"] = (_, _) => new MainWindow { DataContext = new ViewModels.CockpitViewModel { GlobalFocusRailLayout = true } },
        // The component has scenes of its own below, but those render it alone — what neither of them can show is
        // whether it survives the collapse in place, which is the half of criterion 6 that is about the sidebar rather
        // than about the chip (AC-543).
        ["assistant-indicator-all-states"] = (_, _) => _AssistantIndicatorGallery(),
        ["sidebar-assistant"] = (_, _) => _SidebarWithAssistant(collapsed: false),
        ["sidebar-assistant-rail"] = (_, _) => _SidebarWithAssistant(collapsed: true),
        // Off means no chip at all, not a chip reporting that it is off (AC-542's own wording). Its own scene
        // because the absence is the thing being attested to, and absence is exactly what a passing test suite
        // looks like when nobody ever rendered it.
        ["sidebar-assistant-off"] = (_, _) => _SidebarWithAssistant(collapsed: false, featureEnabled: false),
        // A sub-agent's own activity nested under its parent Task tool-use row (AC-146), collapsed (the default an
        // operator meets) and expanded — the verbosity a collapsed default guards against is exactly the thing
        // this ticket's own acceptance criteria demanded be eyeballed on screen, not just asserted in a test.
        ["session-subagent"] = (width, height) => new Window { Width = width, Height = height, Content = _SubAgentSession(expanded: false) },
        ["session-subagent-expanded"] = (width, height) => new Window { Width = width, Height = height, Content = _SubAgentSession(expanded: true) },

        // AC-1056: a blocking call and a background one in the same transcript — the pair that used to render
        // identically, which is the whole thing this scene exists to show apart.
        ["session-background-tool"] = (width, height) => new Window { Width = width, Height = height, Content = _BackgroundToolSession() },
        // Rendered rather than only asserted on the parser, because "a link is there" and "it reads as a link, and the
        // one next to it is a different link" are separate claims and only the second is visible (AC-558).
        ["session-links"] = (width, height) => new Window { Width = width, Height = height, Content = _LinkTranscript() },
        // AC-1316: a four-column reply table wider than the pane — the shape that used to run off the right edge —
        // with a one-character column beside a long prose one, so the squeeze can be seen landing on the right one.
        ["session-table"] = (width, height) => new Window { Width = width, Height = height, Content = _TableTranscript() },
        // AC-745: the user's own message bubble now carries the same hover copy action the assistant reply
        // already had — focused via the Hovers table below, since the row keeps it at opacity 0 until then.
        ["session-user-row-copy"] = (width, height) => new Window { Width = width, Height = height, Content = _UserRowCopySession() },
        ["assistant-chat-user-row-copy"] = (_, _) => _AssistantChatUserRowCopy(),
        // AC-715: the clarifying-question card in its two states — waiting for an answer, and answered. Two scenes
        // because neither renders the other's surface, and because a passing test can say the labels are bound
        // while the screen still shows raw JSON.
        ["session-question"] = (width, height) => new Window { Width = width, Height = height, Content = _AskUserQuestionSession(answered: false) },
        ["session-question-answered"] = (width, height) => new Window { Width = width, Height = height, Content = _AskUserQuestionSession(answered: true) },
        // AC-489: the approval in plain words, at the two levels that render it differently — Simple, where the
        // command is a fold of its own, and Developer, where the tool chip is that fold. A passing test can say
        // the sentence is bound and the screen still be a wall of JSON with a stray line above it.
        ["session-consent-plain"] = (width, height) => new Window { Width = width, Height = height, Content = _PlainConsentSession(ReadingLevel.Simple) },
        ["session-consent-plain-developer"] = (width, height) => new Window { Width = width, Height = height, Content = _PlainConsentSession(ReadingLevel.Developer) },
        // The fallback: a command that cannot be restated from itself keeps the raw call rather than a guess.
        ["session-consent-plain-fallback"] = (width, height) => new Window { Width = width, Height = height, Content = _PlainConsentFallbackSession() },
        // AC-1724: a plugin's prompt into a running session, on the host's own card on that session's pane.
        ["session-consent-plugin-prompt"] = (width, height) => new Window { Width = width, Height = height, Content = _PluginPromptConsentSession() },
        // AC-1714: a card with choices that belongs to no session, as the window shows it — the browser's share card.
        ["window-consent-choices"] = (width, height) => new Window { Width = width, Height = height, Content = _WindowConsentChoices(_ShareCard()) },
        ["window-consent-control"] = (width, height) => new Window { Width = width, Height = height, Content = _WindowConsentChoices(_ControlCard()) },
        // AC-700: the memory-cap warning in both of its states. The Kill button is the whole point of the second
        // one and it only exists as a binding — a test can say IsOverMemoryCap is true and still be looking at a
        // bar where nothing is drawn.
        ["session-memory-cap-near"] = (width, height) => new Window { Width = width, Height = height, Content = _MemoryCapBar(overCap: false) },
        ["session-memory-cap-over"] = (width, height) => new Window { Width = width, Height = height, Content = _MemoryCapBar(overCap: true) },
        // AC-683: two warnings standing at once — the memory cap actually spent (blocks) and an allowance running
        // low (merely limits it) — stacked, blocking line first, each with its own Dismiss. A single-warning
        // scene cannot show criterion 9's ordering; this is the shape that used to collapse to one visible line.
        ["session-warnings-stacked"] = (width, height) => new Window { Width = width, Height = height, Content = _StackedWarningsSession() },
        // A narrow pane with everything on the header at once: render at --size 720x400 and 520x400.
        ["session-header-crowded"] = (width, height) => new Window { Width = width, Height = height, Content = _CrowdedHeaderSession() },
        ["session-settings-flyout"] = (width, height) => new Window { Width = width, Height = height, Content = _SessionSettingsFlyout(withLiveControls: true) },
        ["session-mcp-header"] = (width, height) => new Window { Width = width, Height = height, Content = _McpHeader(servers: new HashSet<string> { "youtrack", "depot", "cockpit-local-ci", "github-issues" }) },
        ["session-settings-flyout-no-live-controls"] = (width, height) => new Window { Width = width, Height = height, Content = _SessionSettingsFlyout(withLiveControls: false) },
        // AC-563, staged open by the Hovers table below. See _McpHeader for why each of these four is its own.
        ["session-kind-chip-hover"] = (width, height) => new Window { Width = width, Height = height, Content = _McpHeader(servers: new HashSet<string> { "youtrack", "depot" }) },
        ["session-mcp-hover"] = (width, height) => new Window { Width = width, Height = height, Content = _McpHeader(servers: new HashSet<string> { "youtrack", "depot", "cockpit-local-ci", "github-issues" }) },
        ["session-mcp-hover-statusline"] = (width, height) => new Window { Width = width, Height = height, Content = _McpHeader("AC-563 — wiring the header hover", new HashSet<string> { "youtrack", "depot", "cockpit-local-ci", "github-issues" }) },
        ["session-mcp-hover-unknown"] = (width, height) => new Window { Width = width, Height = height, Content = _McpHeader() },
        ["session-run-queued"] = (width, height) => new Window { Width = width, Height = height, Content = _RunStatusSession(queued: true) },
        ["session-run-running"] = (width, height) => new Window { Width = width, Height = height, Content = _RunStatusSession(queued: false) },
        // AC-740: the @-mention picker, staged open by the Hovers table below (typing is a caret-driven gesture,
        // not something a scene can pre-stage the way a static transcript can).
        ["mention-popup-home"] = _MentionPopupHome,
        ["mention-popup-home-tokens"] = _MentionPopupHome,
        ["session-mention-picker"] = (width, height) => new Window { Width = width, Height = height, Content = _MentionPicker() },
        ["tty"] = (width, height) => new Window { Width = width, Height = height, Content = new Views.TtyView { DataContext = new ViewModels.TtyViewModel() } },
        // A plain terminal pane (#AC-25/#AC-29): its own scene so the shared header's terminal treatment
        // (kind chip "TTY", no plugin host, no usage pill, shell name only in the cwd tooltip) is verifiable
        // headless — the SDK-only 'session' scene is exactly what let the earlier TTY-header miss slip through.
        ["terminal"] = (width, height) => new Window { Width = width, Height = height, Content = new Views.TtyView { DataContext = ViewModels.TtyViewModel.DesignTerminal() } },
        // Two scenes because the resumable case hides the degraded reason and the degraded case hides the Resume
        // button, so neither renders the other's surface; two views because SessionView and TtyView each spell the
        // banner out separately, and a banner added to only one of them is exactly the kind of half-landed change a
        ["restore-offer"] = (width, height) => _RestorePane(width, height, degraded: false),
        ["restore-offer-degraded"] = (width, height) => _RestorePane(width, height, degraded: true),
        ["plugin-update-badge"] = (_, _) => _PluginUpdateBadge(),
        // AC-1515: the update banner with its "What's new", and the dialog it opens — read, and unreadable.
        ["update-banner"] = (_, _) => _UpdateBanner(),
        ["whats-new"] = (_, _) => _WhatsNew(new Core.Updates.ChangelogResult(
            "### Added\n\n- added: a **What's new** button on the update banner, listing every changelog entry between your build and the offered one\n\n"
            + "### Fixed\n\n- fixed: picking OpenAI for a new profile no longer shows an exception under the provider\n"
            + "- fixed: selected Options profiles use the settings-navigation accent rail",
            null)),
        ["whats-new-failed"] = (_, _) => _WhatsNew(Core.Updates.ChangelogResult.Failed(
            "The changelog could not be read from GitHub: No such host is known.")),
        ["toolbar-actions"] = (_, _) => _ToolbarActions(),
        // The windows that had no scene at all (AC-414). Each is staged in the state that paints the most of
        // itself, because a dialog rendered in its resting state records the colours of an empty form and leaves
        // exactly the surfaces nobody can eyeball — an error line, a filled list — out of its own baseline.
        ["clone-from-git-url"] = (_, _) => _CloneFromGitUrl(),
        ["command-palette"] = (_, _) => _CommandPalette(),
        ["confirmation"] = (_, _) => new ConfirmationDialog
        {
            DataContext = new ViewModels.ConfirmationDialogViewModel(
                "Remove store", "Remove 'AI-Cockpit Plugins'? The plugins you installed from it stay where they are.", "Remove"),
        },
        // AC-512 criterion 4: the honest notice a browser that would not even start gets, instead of the Guide
        // menu item quietly opening nothing — reuses the same confirmation surface with an OK-only label.
        ["guide-unreachable"] = (_, _) => new ConfirmationDialog
        {
            DataContext = new ViewModels.ConfirmationDialogViewModel(
                "Can't open your browser",
                $"{Core.Configuration.CockpitBrand.ProductName} could not open your browser to show the guide. "
                + $"It lives online at {Core.Configuration.CockpitBrand.GuideUrl} — visit it once you have a "
                + "browser and a connection.",
                "OK"),
        },
        // Asked for while changing a password, which is the variant with the extra field: the same dialog with
        // one fewer box paints nothing this one does not.
        ["password"] = (_, _) => new PasswordDialog
        {
            DataContext = new ViewModels.PasswordDialogViewModel(
                "Change your password", "Type the password you use now, then the one you want.", requiresCurrent: true),
        },
        ["plugin-key-changed"] = (_, _) => new PublisherKeyChangedDialog
        {
            DataContext = new PluginKeyConsentRequest("acme-tools", "2.4.0", PluginTrustDecision.KeyChanged,
                "acme", "depot.example", "SHA256:4dGsEgg14BFnREFGj96+RZpCH8D3lSMJmMkYQ6Pd1cY", null,
                "github.com/acme/tools", "v2.4.0", "SHA256:7f3aEgg14BFnREFGj96+RZpCH8D3lSMJmMkYQ6Pc19e", "depot:depot.example/acme"),
        },
        ["plugin-publisher-consent"] = (_, _) => new ConfirmationDialog
        {
            DataContext = new ViewModels.ConfirmationDialogViewModel("Confirm plugin publisher",
                ViewModels.PluginConsentTerms.PublisherMessage(new PluginKeyConsentRequest("acme-tools", "1.2.0", PluginTrustDecision.FirstInstall,
                    "acme", "depot.example", "SHA256:4dGsEgg14BFnREFGj96+RZpCH8D3lSMJmMkYQ6Pd1cY", "Acme release key",
                    "github.com/acme/tools", "v1.2.0", null, null)), "Install"),
        },
        ["plugin-consent"] = (_, _) => new PluginConsentDialog
        {
            DataContext = new ViewModels.PluginConsentInfo(
                "GitHub Issues", "1.8.0", "Cockpit", "/home/you/.config/Cockpit/plugins/github-issues",
                "9f2c4b1ea7d05836c1b4e0f9a3d7c25e8b6041fd93a7e2c5b80d1a6a4e37c9b2",
                [CapabilityCatalog.TimeEntries]) { Publisher = new PluginTrustEntry("depot:depot.example/acme", "SHA256:4dGsEgg14BFnREFGj96+RZpCH8D3lSMJmMkYQ6Pd1cY") },
        },
        ["restore-selection"] = (_, _) => _RestoreSelection(),
        ["schedule-resume"] = (_, _) => new ScheduleResumeDialog { DataContext = new ViewModels.ScheduleResumeDialogViewModel() },
        // With the password rejected, because the error line is the only thing on this window that is not always
        // there — and the window stands in front of a cockpit nobody can reach past it to look.
        ["unlock"] = (_, _) => new UnlockWindow
        {
            DataContext = new ViewModels.UnlockViewModel { Error = "That password does not unlock these credentials." },
        },
        ["worktrees"] = (_, _) => new WorktreesDialog { DataContext = new ViewModels.WorktreesViewModel() },
        // The voice pill's rows are mutually exclusive, so one scene shows one row — and a row with no scene cannot be
        // rendered at all, because a render is asked for by name and nothing walks this table.
        ["voice-overlay-listening"] = (_, _) => _VoiceOverlay(ViewModels.VoiceOverlayState.Listening),
        ["voice-overlay-preparing"] = (_, _) => _VoiceOverlay(ViewModels.VoiceOverlayState.Preparing, "Downloading the speech model (1.1 of 1.6 GB)", progress: 0.7),
        ["voice-overlay-transcribing"] = (_, _) => _VoiceOverlay(ViewModels.VoiceOverlayState.Transcribing),
        ["voice-overlay-speaking"] = (_, _) => _VoiceOverlay(ViewModels.VoiceOverlayState.Speaking),
        ["voice-overlay-unavailable"] = (_, _) => _VoiceOverlay(ViewModels.VoiceOverlayState.Unavailable, "Open mic is on"),

        // Wrapped in a small fixed Window rather than the default 1100x760 (the "tty"/"terminal" scenes' own approach)
        // because this control is a sidebar chip, not a full pane — a full-size render would show mostly empty
        // background (AC-543).
        ["assistant-indicator-ready"] = (_, _) => _AssistantIndicator(Cockpit.Core.Assistant.AssistantActivity.Ready),
        ["assistant-indicator-listening"] = (_, _) => _AssistantIndicator(Cockpit.Core.Assistant.AssistantActivity.Listening),
        ["assistant-indicator-listening-continuously"] = (_, _) => _AssistantIndicator(Cockpit.Core.Assistant.AssistantActivity.ListeningContinuously),
        ["assistant-indicator-thinking"] = (_, _) => _AssistantIndicator(Cockpit.Core.Assistant.AssistantActivity.Thinking),
        // The two states that moved off the floating voice pill (2026-08-08). Preparing is rendered with a step
        // and a percentage, which is the whole reason it is not a differently-worded Transcribing.
        ["assistant-indicator-transcribing"] = (_, _) => _AssistantIndicator(Cockpit.Core.Assistant.AssistantActivity.Transcribing),
        ["assistant-indicator-preparing"] = (_, _) => _AssistantIndicator(
            Cockpit.Core.Assistant.AssistantActivity.Preparing,
            preparationStatus: "Downloading speech model", preparationProgress: 0.63),
        ["assistant-indicator-speaking"] = (_, _) => _AssistantIndicator(Cockpit.Core.Assistant.AssistantActivity.Speaking),
        // Dictating (F9) beside Listening (F10) above is the pair criterion 6 exists for — amber vs cyan, and
        // "Dictating" vs "Listening" in words, never only the colour.
        ["assistant-indicator-dictating"] = (_, _) => _AssistantIndicator(Cockpit.Core.Assistant.AssistantActivity.Dictating),
        ["assistant-indicator-unavailable"] = (_, _) => _AssistantIndicator(
            Cockpit.Core.Assistant.AssistantActivity.Unavailable, unavailableReason: "No model on this machine"),
        // The rail form (criterion 6/19): collapsed while still listening continuously, so the mode dot that is
        // this state's whole point (Theme.axaml's Ellipse.assistantIndicatorModeDot remarks) is on screen, not
        // just the plain ring every other collapsed state would show identically.
        ["assistant-indicator-rail"] = (_, _) => _AssistantIndicator(
            Cockpit.Core.Assistant.AssistantActivity.ListeningContinuously,
            listeningMode: Cockpit.Core.Assistant.AssistantListeningMode.AlwaysOn, collapsed: true),
        ["assistant-indicator-listening-mode-always-on"] = (_, _) => _AssistantIndicator(
            Cockpit.Core.Assistant.AssistantActivity.Ready, listeningMode: Cockpit.Core.Assistant.AssistantListeningMode.AlwaysOn),
        // Criterion 18: the one-time AlwaysOn cost explanation, mid-flow — picked but not yet confirmed.
        ["assistant-indicator-always-on-confirm"] = (_, _) => _AssistantIndicator(
            Cockpit.Core.Assistant.AssistantActivity.Ready, alwaysOnConfirmationPending: true),

        // AC-543 (strand 4): the pop-out chat window (AssistantChatWindow.axaml), criterion 11's other half — the
        // indicator is a badge, this is where the conversation actually reads.
        ["elapsed-session-simple"] = (width, height) => _ElapsedScene(width, height, ReadingLevel.Simple, false),
        ["elapsed-session-classic"] = (width, height) => _ElapsedScene(width, height, ReadingLevel.Developer, false),
        ["elapsed-assistant-simple"] = (width, height) => _ElapsedScene(width, height, ReadingLevel.Simple, true),
        ["elapsed-assistant-classic"] = (width, height) => _ElapsedScene(width, height, ReadingLevel.Developer, true),
        ["assistant-chat"] = (_, _) => _AssistantChat(withConversation: true),
        ["assistant-read-full"] = (_, _) => _AssistantReadFull(),
        ["assistant-chat-attachments"] = (_, _) => _AssistantReplyAttachments(),
        ["assistant-chat-file-drop"] = (_, _) => _AssistantChat(withConversation: true),
        ["session-file-drop"] = (width, height) => new Window { Width = width, Height = height, Content = new SessionView { DataContext = new SessionViewModel { Title = "Session" } } },
        ["assistant-chat-empty"] = (_, _) => _AssistantChat(withConversation: false),
        ["assistant-chat-speak-off"] = (_, _) => _AssistantChat(withConversation: true, speakReplies: false),
        ["assistant-chat-always-on"] = (_, _) => _AssistantChat(withConversation: true, alwaysOn: true),
        ["assistant-swarm-follower"] = (_, _) => _AssistantSwarm(),
        ["assistant-swarm-leader"] = (_, _) => _AssistantSwarm(selfLeads: true),
        ["assistant-swarm-server"] = (_, _) => _AssistantSwarm(serverLeads: true),
        ["assistant-swarm-takeover"] = (_, _) => _AssistantSwarm(selfLeads: true, takeover: true),
        ["assistant-swarm-merge"] = (_, _) => _AssistantSwarm(merging: true),
        ["assistant-swarm-merge-question"] = (_, _) => _AssistantSwarm(selfLeads: true, merging: true, question: true),
        // AC-953: the same chat surface in its other host — docked into the right-hand rail, inside MainWindow,
        // with Undock where the floating window has Close. The scene that shows what "docked is ordinary cockpit
        // UI" actually looks like: in the column structure beside the session content, no chrome of its own.
        ["assistant-docked"] = (_, _) => _AssistantDockedInTheRail(),
        ["agents-docked"] = (_, _) => _AgentsOverview(floating: false),
        ["agents-undocked"] = (_, _) => _AgentsOverview(floating: true),
        ["agents-filters-docked"] = (_, _) => _AgentsOverview(floating: false, filters: true),
        ["agents-filters-undocked"] = (width, height) => _AgentsOverview(floating: true, filters: true, width: width, height: height),
        ["agents-docked-expanded"] = (_, _) => _AgentsOverview(floating: false, expanded: true),
        ["agents-undocked-expanded"] = (_, _) => _AgentsOverview(floating: true, expanded: true),
        ["agents-child-open"] = (_, _) => _AgentsOverview(floating: false, expanded: true),
        ["agents-palette"] = (_, _) => _AgentsPalette(filtered: false),
        ["agents-palette-waiting"] = (_, _) => _AgentsPalette(filtered: true),
        ["agents-palette-entries"] = (width, height) => _AgentsPaletteEntries(width, height),
        ["agents-palette-options"] = (_, _) => _AgentsPaletteOptions(),
        ["agents-swarm"] = (width, height) => _AgentsSwarm(width, height, asleep: false),
        ["agents-swarm-asleep"] = (width, height) => _AgentsSwarm(width, height, asleep: true),
        ["child-steering-sdk"] = (_, _) => _ChildSteeringScene(),
        ["child-steering-prepared"] = (_, _) => _ChildSteeringScene(),
        ["child-steering-stopped"] = (_, _) => _ChildSteeringScene(),
        ["child-steering-stale"] = (_, _) => _ChildSteeringScene(),
        ["child-steering-tty"] = (_, _) => _ChildSteeringScene(terminal: true),
        ["child-steering-terminal-open"] = (_, _) => _ChildSteeringScene(terminal: true),
        // AC-960 criterion 15: a plugin-registered panel (a stand-in for GitHubPullRequestsWidget — Cockpit.App
        // does not reference that store-distributed plugin's assembly) at the rail's minimum and maximum content
        // widths, plus the collapsed rail carrying both the Assistant's tab and this one.
        ["dock-panel-pull-requests-min"] = (_, _) => _DockRailWithPullRequestsPanel(Cockpit.Core.Layout.LayoutSettings.MinDockRailWidth),
        ["dock-panel-pull-requests-max"] = (width, _) => _DockRailWithPullRequestsPanel(ViewModels.CockpitViewModel.ClampDockRailWidth(double.MaxValue, width, Cockpit.Core.Layout.LayoutSettings.DefaultSidebarWidth)),
        ["dock-rail-collapsed-two-tabs"] = (_, _) => _DockRailCollapsedWithTwoTabs(),
        // AC-1710 (mockup AC-1708 screens 2 and 3): a KeepAlive + CanFloat panel docked beside the assistant, with
        // the rail header's undock button, and the same panel standing in its own window with "Dock back".
        ["dock-panel-keepalive"] = (_, _) => _DockRailWithKeptPanel(),
        ["dock-panel-floating"] = (_, _) => new Docking.DockPanelWindow(_KeptDockPanel(), _KeptDockPanelView(), boundsStore: null),
        // AC-1802 (mockup 2026-10-27 screen 03): the Notifications panel docked on Needs you, and the window the
        // bell opens it in from the Simple stand.
        ["notifications-panel"] = (_, _) => _NotificationsPanel(),
        ["notifications-startup-bundle"] = (_, _) => _NotificationsStartupBundle(),
        // AC-1853 (screens 04 and 09): All with titles, day groups and Clear read; what a restart brought back.
        ["notifications-all"] = (_, _) => _NotificationsPanel(_SeedAllNotifications, ViewModels.NotificationFilter.All),
        ["notifications-restart"] = (_, _) => _NotificationsPanel(_SeedRestartedNotifications, ViewModels.NotificationFilter.NeedsYou),
        ["notifications-window"] = (_, _) =>
        {
            var notifications = _SampleNotifications();
            return new Docking.DockPanelWindow(
                new Cockpit.Plugins.Abstractions.Docking.DockPanelRegistration(
                    ViewModels.NotificationCenterViewModel.DockPanelId, "Notifications", Material.Icons.MaterialIconKind.BellOutline, () => new TextBlock()),
                new NotificationsPanelView { DataContext = notifications.Notifications },
                boundsStore: null);
        },
        // AC-740 addendum: the picker in the pop-out's own composer, staged open by the Hovers table below.
        ["assistant-chat-mention-picker"] = (_, _) => _AssistantChatMentionPicker(),
        ["assistant-chat-mention-picker-280"] = (_, height) => new Window { Width = 280, Height = height, Content = new AssistantChatView { DataContext = _AssistantChatMentionPickerViewModel() } },
        // AC-683 criteria 1-3: the usage-pill row and the stacked warning bar, both new to this window — it had
        // neither before, which was the whole premise of the ticket (a running-out allowance was invisible on
        // the assistant's one and only surface).
        ["assistant-chat-warnings"] = (_, _) => _AssistantChatWithWarnings(),
        ["assistant-chat-question"] = (_, _) => _AssistantChatQuestion(),
        // AC-1018: the broker route (AssistantConversation.ShowQuestionAsync) builds its row with Kind =
        // Question, not ToolUse like the scene above — the gap that let the card silently never render live.
        ["assistant-chat-question-broker"] = (_, _) => _AssistantChatBrokerQuestion(),
        // AC-1523: an approval card with a 3,000-character behaviour prompt, and a short one beside it — the long
        // one pushed Approve/Deny out of the window, the short one must not grow empty space in return.
        ["assistant-chat-consent-long"] = (_, _) => _AssistantChatConsent(_LongProjectUpdate()),
        // AC-1715: the assistant asks to look along; the card sits in its own conversation.
        ["assistant-chat-look-along"] = (_, _) => _AssistantChatLookAlong(),
        ["assistant-chat-look-along-others"] = (_, _) => _AssistantChatLookAlong(showOthers: true),
        ["assistant-chat-look-at-screen"] = (_, _) => _AssistantChatLookAtScreen(),
        ["assistant-chat-consent-short"] = (_, _) => _AssistantChatConsent("Project: Synvolution-MailCatch\nDescription: \"Mail sink\" → \"Mail sink for staging\""),

        // AC-776 Deel 1: the session-status pill in all six SessionStatus values, and the same pill's "⋯" flyout
        // staged open by the Hovers table below (criterion 12's four scenes: all-statuses, the opened session
        // list, the 340px narrow wrap, and Deel 2's opened history/export dropdown).
        ["assistant-chat-session-pill"] = (_, _) => _AssistantChatSessionPill(sessionCount: 6),
        ["assistant-chat-session-pill-list-open"] = (_, _) => _AssistantChatSessionPill(sessionCount: 6),
        ["assistant-chat-session-pill-narrow"] = (_, _) => _AssistantChatSessionPill(sessionCount: 6, width: 340),
        ["assistant-chat-history-dropdown-open"] = (_, _) => _AssistantChat(withConversation: true),

        // Assistant threads: the rail with labels (960), icons (520), the labels over the chat, the picker below 340,
        // a project thread and Questions for you.
        ["assistant-threads-all"] = (_, _) => _AssistantThreads(960),
        ["assistant-threads-runs"] = (_, _) => _AssistantThreads(960, thread: "depot", runs: true),
        ["assistant-threads-depot"] = (_, _) => _AssistantThreads(960, thread: "depot"),
        ["assistant-threads-questions"] = (_, _) => _AssistantThreads(960, questions: true),
        ["assistant-threads-questions-answered"] = (_, _) => _AssistantThreads(960, questions: true, answered: true),
        ["assistant-threads-cockpit"] = (_, _) => _AssistantThreads(960, thread: "cockpit"),
        ["assistant-threads-waymark"] = (_, _) => _AssistantThreads(960, thread: "waymark"),
        ["assistant-threads-overview"] = (_, _) => _AssistantThreads(960, overview: true),
        ["assistant-threads-closed"] = (_, _) => _AssistantThreads(960, closed: true),
        ["assistant-threads-closed-narrow"] = (_, _) => _AssistantThreads(520, closed: true),
        ["assistant-threads-suggestion"] = (_, _) => _AssistantThreads(960, suggestion: true),
        // AC-1748: "Icons only" chosen, which the file now keeps.
        ["assistant-threads-icons-only"] = (_, _) => _AssistantThreads(960, iconsOnly: true),
        ["assistant-threads-logos"] = (_, _) => _AssistantThreads(960, thread: "depot", logos: true),
        ["assistant-threads-logos-icons"] = (_, _) => _AssistantThreads(520, thread: "depot", logos: true),
        ["assistant-threads-icons"] = (_, _) => _AssistantThreads(520),
        ["assistant-threads-drag"] = (_, _) => _AssistantThreads(960, dragging: true),
        ["assistant-threads-drag-narrow"] = (_, _) => _AssistantThreads(520, dragging: true),
        ["assistant-threads-moved"] = (_, _) => _AssistantThreads(960, moved: true),
        ["assistant-threads-overlay"] = (_, _) => _AssistantThreads(520, overlay: true),
        ["assistant-threads-docked-600"] = (_, _) => _AssistantThreadsDocked(600),
        ["assistant-threads-docked-400"] = (_, _) => _AssistantThreadsDocked(400),
        ["assistant-threads-docked-280"] = (_, _) => _AssistantThreadsDocked(280),
        // The narrow stand's own way to the closed threads, its flyout staged open by the Hovers table below.
        ["assistant-threads-docked-280-closed"] = (_, _) => _AssistantThreadsDocked(280, closed: true),
        // The narrow stand's picker opened: the rail's groups, divider and heading included, in its list.
        ["assistant-threads-docked-280-picker"] = (_, _) => _AssistantThreadsDocked(280),
        ["assistant-threads-docked-collapsed"] = (_, _) => _AssistantThreadsDocked(null),

        // AC-566 criterion 8: the preview window gated behind Confirm(), with a wide screenshot and a narrow
        // one — the two extremes Stretch="Uniform" has to lay out, rather than only whatever aspect ratio a
        // developer's own screen happens to produce.
        ["screenshot-preview-wide"] = (_, _) => Views.ScreenshotPreviewWindow.Build(_StandInPng(1600, 500), "personal - webshop"),
        ["screenshot-preview-narrow"] = (_, _) => Views.ScreenshotPreviewWindow.Build(_StandInPng(500, 1400), "personal - webshop"),

        // The file preview a clickable path opens, once per body that draws its own inset: rendered markdown, source
        // text and an image have to sit the same distance from the dialog's edges.
        ["file-preview-markdown"] = (_, _) => _FilePreview("notes.md", System.Text.Encoding.UTF8.GetBytes(
            "# Release notes\n\nThe first paragraph runs long enough to wrap against the right edge of the dialog, so the gap on that side can be read as well as the one on the left.\n\n- first item\n- second item\n\n```\nvar x = 1;\n```\n\n| name | size |\n|---|---|\n| a.txt | 1 KB |\n")),
        ["file-preview-text"] = (_, _) => _FilePreview("Foo.cs", System.Text.Encoding.UTF8.GetBytes("namespace Demo;\n\npublic sealed class Foo\n{\n    public int Bar => 1;\n}\n")),
        ["file-preview-image"] = (_, _) => _FilePreview("pic.png", _StandInPng(300, 200)),

        // AC-509: the first-run wizard shell on its first step, wired the way both production call sites build it
        // — the epic's own five-slot plan, so this baseline is what "Step 1 of 5" and the Depot placeholder
        // actually render as, not just the shell in isolation. Iron Law #9.
        ["first-run-wizard"] = (_, _) => new Views.Onboarding.FirstRunWizardWindow
        {
            DataContext = new ViewModels.Onboarding.FirstRunWizardViewModel(
                [new Views.Onboarding.WelcomeStep()],
                ViewModels.Onboarding.FirstRunWizardViewModel.EpicPlan),
        },

        // AC-1280: the restore page in the shell it lives in, on the choice step's "Restore a backup file" (AC-1504), in
        // slot 10. Staged without a container — the page does nothing until a file is chosen, so there is no archive.
        ["first-run-restore"] = (_, _) => _StartChoiceWizard(pickRestore: true, withPluginRoute: false),

        // AC-1504: the choice step with a route a plugin offers, picked — the three choices of the design.
        ["first-run-start-choice"] = (_, _) => _StartChoiceWizard(pickRestore: false, withPluginRoute: true),

        // AC-1509: route C as the bundled Depot draws it — the sign-in, the choice between C1 and C2 after it, and offline.
        ["first-run-depot-sign-in"] = (_, _) => _DepotRouteWizard(null),
        ["first-run-depot-choice"] = (_, _) => _DepotRouteWizard(
            """{"state":"signed-in","message":"Signed in to depot.example.com.","targetId":"depot:scene","backups":[{"id":"a","createdAt":"2026-10-19T21:10:00+00:00","size":2168000}],"manifest":"{}","notes":[]}"""),
        ["first-run-depot-org-choice"] = (_, _) => _DepotRouteWizard(
            """{"state":"signed-in","message":"Signed in to depot.example.com.","targetId":"depot:scene","backups":[],"candidates":[{"slug":"acme","name":"Acme BV"},{"slug":"globex","name":"Globex"}],"notes":[]}"""),
        // AC-1670: an organisation chosen, and the screen that says what it sets up before "Set it up" is pressed.
        ["first-run-depot-consent"] = (_, _) => _DepotRouteWizard(
            """{"state":"signed-in","message":"Signed in to depot.example.com.","targetId":"depot:scene","backups":[],"candidates":[{"slug":"acme","name":"Acme BV"},{"slug":"globex","name":"Globex"}],"manifest":"{\"format\":\"cockpit.provision\",\"formatVersion\":1,\"issuer\":{\"kind\":\"depot\",\"organization\":{\"id\":\"019f4da0d22e77d79401467fffa3c1ad\"}},\"plugins\":{\"required\":[{\"id\":\"claude-provider\"},{\"id\":\"git-status\"}]},\"settings\":{\"terminal.fontSize\":{\"value\":15,\"mode\":\"default\",\"by\":\"org\"},\"layout.sidebarWidth\":{\"value\":300,\"mode\":\"default\",\"by\":\"org\"}},\"profiles\":{\"items\":[{\"id\":\"dev\",\"label\":\"Acme dev\",\"by\":\"org\"}]},\"projects\":{\"own\":[{\"id\":\"site\",\"name\":\"Acme website\"}]}}","notes":[]}""",
            chooseOrganization: true),
        ["first-run-depot-offline"] = (_, _) => _DepotRouteWizard(
            """{"state":"offline","message":"Couldn't reach https://depot.example.com. Check the address, or skip this and connect to Depot later from its settings."}"""),

        // AC-585: the assistant step in the shell it lives in, claiming slot 25 — no store wired, so it renders the
        // design-time AssistantStepViewModel (off, no profile, local-only note showing).
        ["first-run-assistant"] = (_, _) => new Views.Onboarding.FirstRunWizardWindow
        {
            DataContext = new ViewModels.Onboarding.FirstRunWizardViewModel(
                [new Views.Onboarding.AssistantStep(new ViewModels.Onboarding.AssistantStepViewModel())],
                ViewModels.Onboarding.FirstRunWizardViewModel.EpicPlan),
        },

        // AC-1671: the assistant on, no profile yet, and two providers chosen in the previous step: Next is off with its reason.
        ["first-run-assistant-chosen"] = (_, _) => _AssistantWithChosenProviders(),
        // AC-1673: the choice and its Gemini details use the regular assistant profile editor in first-run mode.
        ["first-run-assistant-provider-choice"] = (_, _) => _FirstRunAssistantProfile(openProviderList: true),
        ["first-run-assistant-gemini"] = (_, _) => _FirstRunAssistantProfile(openProviderList: false),
        ["first-run-assistant-providers-local"] = (_, _) => _FirstRunAssistantProfile(openProviderList: true, []),
        ["first-run-assistant-providers-claude"] = (_, _) => _FirstRunAssistantProfile(openProviderList: true,
            [new SessionProviderOption("Claude", SessionProvider.Plugin, "claude-provider.claude")]),
        ["first-run-assistant-providers-claude-codex"] = (_, _) => _FirstRunAssistantProfile(openProviderList: true,
            [
                new SessionProviderOption("Claude", SessionProvider.Plugin, "claude-provider.claude"),
                new SessionProviderOption("Codex (CLI)", SessionProvider.Plugin, _FakeCodexProviderRegistry.ProviderId),
            ]),
        ["first-run-assistant-providers-claude-gemini"] = (_, _) => _FirstRunAssistantProfile(openProviderList: true,
            [
                new SessionProviderOption("Claude", SessionProvider.Plugin, "claude-provider.claude"),
                new SessionProviderOption("Gemini", SessionProvider.Plugin, "gemini-provider.gemini"),
                new SessionProviderOption("OpenAI", SessionProvider.Plugin, "gemini-provider.openai"),
            ]),
        // AC-1741: the same editor in first-run mode and in Options, per provider, to lay side by side.
        ["first-run-assistant-claude-session-defaults"] = (_, _) => _FirstRunEditorWithDefaults("Claude"),
        ["first-run-assistant-codex-session-defaults"] = (_, _) => _FirstRunEditorWithDefaults("Codex"),
        ["assistant-profile-claude"] = (_, _) => _OptionsEditorWithDefaults("Claude"),
        ["assistant-profile-codex"] = (_, _) => _OptionsEditorWithDefaults("Codex"),
        ["first-run-assistant-claude-resumed"] = (_, _) => _AssistantWithDeferredClaude(),
        // AC-1673: the two explicit choices from step 3; a found Claude CLI is visible but not selected.
        ["first-run-provider-ticked"] = (_, _) => _ProviderStepTicked(),

        // Stage provider availability states directly so this headless scene does not depend on a store fetch
        // (AC-510[b]).
        ["provider-step-catalogue"] = (_, _) => _AsWindow(_ProviderStepCatalogue(), 640, 560),
        // Criterion 3: offline is a plain statement, not styled as an error — the local-providers note above it
        // is unaffected either way.
        ["provider-step-offline"] = (_, _) => _AsWindow(_ProviderStepOffline(), 640, 480),
        // Criterion 2's remaining two shapes — a fresh install and a batch failure — plus the "half succeeded"
        // summary line, all only reachable in the real app after InstallSelectedCommand actually runs.
        ["provider-step-install-outcomes"] = (_, _) => _AsWindow(_ProviderStepInstallOutcomes(), 640, 560),


        // AC-511 criterion 7: the work-kind step in the shell it actually lives in, at the shell's own fixed size,
        // in both the state that fits and the one that does not. A work kind that pre-ticks six plugins is the
        // case where the confirm button can be pushed past the bottom edge, and nobody sees that on three rows.
        ["first-run-work-kind"] = (_, _) => _WorkKindWizard(pluginCount: 3),
        ["first-run-work-kind-long"] = (_, _) => _WorkKindWizard(pluginCount: 6),
        // AC-1316: the fold open on one row — the grant, the origin and the checksum are folded, never hidden, and
        // this is the half of that sentence the two scenes above cannot show.
        ["first-run-work-kind-unfolded"] = (_, _) => _WorkKindWizard(pluginCount: 3),
    }));

    private static Window _StartChoiceWizard(bool pickRestore, bool withPluginRoute)
    {
        var routes = new Plugins.FirstStartRouteRegistry();
        if (withPluginRoute)
        {
            routes.Register(
                new Cockpit.Plugins.Abstractions.UI.Onboarding.FirstStartRoute(
                    "depot.sign-in",
                    "Sign in to a Depot",
                    "Restore your latest backup, or set up from your profile and your organisation.",
                    () => new Avalonia.Controls.TextBlock { Text = "The plugin's own sign-in goes here.", Margin = new Avalonia.Thickness(4, 0) })
                {
                    IconKind = Material.Icons.MaterialIconKind.Cloud,
                },
                "Depot");
        }

        var step = new Views.Onboarding.StartChoiceStep(new ViewModels.Onboarding.RestoreStepViewModel(), routes);
        var window = new Views.Onboarding.FirstRunWizardWindow
        {
            DataContext = new ViewModels.Onboarding.FirstRunWizardViewModel([step], ViewModels.Onboarding.FirstRunWizardViewModel.EpicPlan),
        };
        step.ViewModel.ChooseCommand.Execute(step.ViewModel.Options[pickRestore ? 1 : withPluginRoute ? 2 : 0]);

        return window;
    }

    // The Depot plugin's UI part loaded from bundled-plugins as the app loads it, its route picked and, with `answer`, signed
    // in: the backend part's answer is staged by the channel the scene hands the route, so no Depot is reached.
    private static Window _DepotRouteWizard(string? answer, bool chooseOrganization = false)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, Cockpit.Infrastructure.Plugins.BundledPluginInstaller.BundledFolderName, "depot");
        if (!PluginManifest.TryParse(File.ReadAllText(Path.Combine(folder, "plugin.json")), out var manifest, out var error) || manifest is null)
        {
            throw new InvalidOperationException($"The bundled Depot plugin in {folder} has no readable plugin.json: {error}");
        }

        var discovered = new DiscoveredPlugin(folder, "depot", manifest, string.Empty, PluginLoadDecision.Load);
        var ui = Plugins.PluginUiManager.ActivateUi(discovered, null) as Cockpit.Plugins.Abstractions.UI.Onboarding.IFirstStartPluginUi
            ?? throw new InvalidOperationException("The bundled Depot plugin offers no first-start route.");
        var routes = new Plugins.FirstStartRouteRegistry();
        foreach (var route in ui.CreateFirstStartRoutes(new _SceneFirstStartHost(answer)))
        {
            routes.Register(route, manifest.Name);
        }

        var step = new Views.Onboarding.StartChoiceStep(new ViewModels.Onboarding.RestoreStepViewModel(), routes);
        var window = new Views.Onboarding.FirstRunWizardWindow
        {
            DataContext = new ViewModels.Onboarding.FirstRunWizardViewModel([step], ViewModels.Onboarding.FirstRunWizardViewModel.EpicPlan),
        };
        step.ViewModel.ChooseCommand.Execute(step.ViewModel.Options[^1]);

        var content = step.ViewModel.SelectedContent ?? throw new InvalidOperationException("The Depot route shows nothing.");
        var controls = content.GetLogicalDescendants().OfType<Control>().ToList();
        controls.OfType<TextBox>().First(box => box.Name == "DepotFirstStartUrl").Text = "https://depot.example.com";
        if (answer is not null)
        {
            controls.OfType<Button>().First(button => button.Name == "DepotFirstStartSignIn").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }

        if (chooseOrganization)
        {
            Dispatcher.UIThread.RunJobs();
            content.GetLogicalDescendants().OfType<Button>().First(button => button.Name == "DepotFirstStartSetUpOrganization").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }

        return window;
    }

    // What the Depot route may ask of the host, staged: its channel answers the sign-in with `answer`, and nothing restores.
    private sealed class _SceneFirstStartHost(string? answer) : Cockpit.Plugins.Abstractions.UI.Onboarding.IFirstStartHost, Cockpit.Plugins.Abstractions.UI.IPluginUiChannel
    {
        public Cockpit.Plugins.Abstractions.UI.IPluginUiChannel Channel => this;

        public Task<System.Text.Json.JsonElement> InvokeAsync(string action, System.Text.Json.JsonElement payload, CancellationToken cancellationToken = default) =>
            Task.FromResult(System.Text.Json.JsonDocument.Parse(answer ?? "{}").RootElement);

        public IDisposable Subscribe(string name, Action<Cockpit.Plugins.Abstractions.Channels.PluginChannelEvent> handler) => new _Nothing();

        public Task<string> RestoreBackupAsync(string targetId, string backupId, CancellationToken cancellationToken = default) => Task.FromResult(string.Empty);

        public async Task<IReadOnlyList<string>> ApplyManifestAsync(
            string manifestJson, Func<IReadOnlyList<string>, Task<bool>> consent, CancellationToken cancellationToken = default)
        {
            if (Core.Provisioning.ProvisionManifestReader.Read(manifestJson).Manifest is { } manifest)
            {
                _ = await consent(Plugins.FirstStartHost.WhatItSetsUp(manifest, id => id == "git-status" ? "Git status" : null));
            }

            return [];
        }

        private sealed class _Nothing : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }

    private static Window _ProviderStepTicked()
    {
        var view = _ProviderStepCatalogue();
        var viewModel = (ViewModels.Onboarding.ProviderStepViewModel)(view.DataContext ?? throw new InvalidOperationException("The provider step has no view model."));
        foreach (var provider in viewModel.Providers.Where(provider => provider.Row.Id is "gemini-provider" or "cli-agent-provider"))
        {
            provider.IsSelected = true;
        }

        return new Views.Onboarding.FirstRunWizardWindow
        {
            DataContext = new ViewModels.Onboarding.FirstRunWizardViewModel([new _SceneProviderStep(viewModel)], ViewModels.Onboarding.FirstRunWizardViewModel.EpicPlan),
        };
    }

    private static (Cockpit.Infrastructure.Sessions.IPluginProviderRegistry Registry, string Id, string Name, Func<string?, Cockpit.Plugins.Abstractions.Sessions.IPluginProviderConfigView> View) _DefaultsProvider(string which) =>
        which == "Codex"
            ? (new _FakeCodexProviderRegistry(), _FakeCodexProviderRegistry.ProviderId, "Codex (CLI)", _ => new _CodexPlaceholderConfigView())
            : (new _FakeClaudeProviderRegistry(), ClaudePluginProfile.ProviderId, "Claude", _ => new _PlaceholderConfigView());

    private static Window _FirstRunEditorWithDefaults(string which)
    {
        var (registry, id, name, view) = _DefaultsProvider(which);
        var option = new SessionProviderOption(name, SessionProvider.Plugin, id);
        AssistantProfileSetup setup = new([option], option, static (_, _) => Task.CompletedTask);
        return new AssistantProfileDialog
        {
            DataContext = new AssistantProfileDialogViewModel(pluginProviderRegistry: new Composition.PluginRegistrations(registry), pluginConfigViews: _ConfigViews(id, view), setup: setup),
            Height = 1220,
        };
    }

    private static Window _OptionsEditorWithDefaults(string which)
    {
        var (registry, id, name, view) = _DefaultsProvider(which);
        var viewModel = new AssistantProfileDialogViewModel(
            new _FakeAssistantProfileStore(new SessionProfile($"{name} (assistant)", new PluginProviderConfig(id, "{}"))),
            new _FakeSessionProfileStore(),
            new _FakeAssistantSessionHost(),
            pluginProviderRegistry: new Composition.PluginRegistrations(registry),
            pluginConfigViews: _ConfigViews(id, view));
        viewModel.LoadAsync().GetAwaiter().GetResult();
        return new AssistantProfileDialog { DataContext = viewModel, Height = 1220 };
    }

    private static Window _RoleScene(bool assistant)
    {
        var roleSource = _BrainServer("depot", "Acme", "depot.acme.example") with
        {
            BrainInstruction = _ => "Load this brain through its source.",
            ListRolesAsync = (_, _) => Task.FromResult(new Cockpit.Plugins.Abstractions.Projects.RoleListResult(
                Cockpit.Plugins.Abstractions.Projects.RoleSourceOutcome.Success,
                [new Cockpit.Plugins.Abstractions.Projects.SessionRole("Programmer", "Build and maintain software."),
                 new Cockpit.Plugins.Abstractions.Projects.SessionRole("PersonalAssistant", "Plan work and keep track of commitments.")])),
        };
        var resolver = new Cockpit.Infrastructure.Sessions.SessionRoleResolver(new _MemorySourceRegistry([roleSource]));
        if (assistant)
        {
            var window = Scenes["assistant-profile"](560, 1220);
            var vm = (AssistantProfileDialogViewModel)(window.DataContext ?? throw new InvalidOperationException("Missing assistant profile scene."));
            vm.RolePicker.Restore("PersonalAssistant");
            vm.RolePicker.LoadAsync(resolver, null, vm.Profile.ToProfile()).GetAwaiter().GetResult();
            return window;
        }
        var session = new NewSessionDialogViewModel();
        session.RolePicker.Restore("Programmer");
        session.RolePicker.LoadAsync(resolver, null, session.SelectedProfile).GetAwaiter().GetResult();
        return new NewSessionDialog { DataContext = session };
    }

    private static NewSessionDialog _NewSessionMcp(ProviderConfig provider)
    {
        var session = new NewSessionDialogViewModel(new _FakeSessionProfileStore(), new _LoggedInChecker(), tokenEstimator: new _FixedTokenEstimator());
        session.Profiles.Add(new SessionProfile("project", provider));
        session.SelectedProfile = session.Profiles[0];
        session.SelectedKind = SessionKind.Sdk;
        foreach (var (name, tools, tokens) in new[] { ("Depot", 12, 1400), ("YouTrack", 9, 1100), ("cockpit-agents", 6, 700) })
        {
            session.McpServers.Add(new McpServerSelectionItemViewModel(name) { IsEnabledForSession = true, TokenEstimate = new(name, tools, tokens, Available: true) });
        }

        var dialog = new NewSessionDialog { DataContext = session };
        foreach (var checklist in Avalonia.LogicalTree.LogicalExtensions.GetLogicalDescendants(dialog).OfType<Controls.McpServerChecklist>())
        {
            checklist.IsExpanded = true;
        }

        return dialog;
    }

    private sealed class _LoggedInChecker : IProfileLoginChecker
    {
        public bool IsLoggedIn(SessionProfile profile) => true;
    }

    private sealed class _FixedTokenEstimator : IMcpToolTokenEstimator
    {
        public Task<McpServerToolEstimate> EstimateAsync(string serverName, bool refresh = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(McpServerToolEstimate.Unavailable(serverName));
    }

    private sealed class _FakeAssistantProfileStore(SessionProfile profile) : IAssistantProfileStore
    {
        public Task<Cockpit.Core.Assistant.AssistantProfileSlot> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new Cockpit.Core.Assistant.AssistantProfileSlot(profile));

        public Task<Cockpit.Core.Assistant.AssistantProfileSlot> RepointAsync(SessionProfile record, bool replacesStandingInstruction, CancellationToken cancellationToken = default, string? assistantRole = null) =>
            Task.FromResult(new Cockpit.Core.Assistant.AssistantProfileSlot(record, null, replacesStandingInstruction, assistantRole));

        public Task<Cockpit.Core.Assistant.AssistantProfileSlot> UnsetAsync(string reason, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Cockpit.Core.Assistant.AssistantProfileSlot(null, reason));
    }

    private static Window _FirstRunAssistantProfile(
        bool openProviderList,
        IReadOnlyList<SessionProviderOption>? stagedProviders = null)
    {
        var gemini = new SessionProviderOption("Gemini", SessionProvider.Plugin, "gemini-provider.gemini");
        stagedProviders ??=
        [
            gemini,
            new SessionProviderOption("OpenAI", SessionProvider.Plugin, "gemini-provider.openai"),
            new SessionProviderOption("Codex (CLI)", SessionProvider.Plugin, _FakeCodexProviderRegistry.ProviderId),
        ];
        AssistantProfileSetup setup = new(
            [
                .. SessionProviderCatalog.Providers.Where(option => option.Value is SessionProvider.Ollama or SessionProvider.LmStudio),
            .. stagedProviders,
            ],
            openProviderList ? null : stagedProviders.FirstOrDefault(provider => provider.PluginProviderId == gemini.PluginProviderId),
            static (_, _) => Task.CompletedTask);
        var configViews = new Plugins.PluginProviderConfigViews();
        configViews.Register("gemini-provider.gemini", static _ => new _FirstRunGeminiConfigView());
        var viewModel = new AssistantProfileDialogViewModel(pluginConfigViews: configViews, setup: setup);
        var dialog = new AssistantProfileDialog { DataContext = viewModel };
        if (openProviderList)
        {
            dialog.Opened += (_, _) => dialog.GetLogicalDescendants().OfType<ComboBox>()
                .Single(combo => combo.ItemsSource is IEnumerable<SessionProviderOption> providers && providers.Any())
                .IsDropDownOpen = true;
        }

        return dialog;
    }

    private sealed class _FirstRunGeminiConfigView : IPluginProviderConfigView
    {
        public Control View { get; } = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "API key", FontSize = 11 },
                new TextBox { PasswordChar = '•', PlaceholderText = "Paste your Gemini API key" },
                new TextBlock { Text = "Model", FontSize = 11 },
                new AutoCompleteBox { PlaceholderText = "Type a model id" },
            },
        };

        public bool TryGetConfigJson(out string configJson)
        {
            configJson = "{}";
            return true;
        }
    }

    private sealed class _SceneProviderStep(ViewModels.Onboarding.ProviderStepViewModel viewModel) : Views.Onboarding.IFirstRunWizardStep
    {
        public int Order => 20;

        public string Title => "What you have";

        public bool IsSkipped => false;

        public string? NextBlockedReason => viewModel.NextBlockedReason;

        public Control BuildContent() => new Views.Onboarding.ProviderStepView { DataContext = viewModel };
    }

    private static Window _AssistantWithChosenProviders()
    {
        var providers = new ViewModels.Onboarding.ProviderStepViewModel();
        foreach (var (id, name) in new[] { ("claude-provider", "Claude Code"), ("codex-provider", "Codex") })
        {
            providers.Providers.Add(new ViewModels.Onboarding.ProviderPickerRowViewModel(
                new ViewModels.StorePluginRowViewModel(new Core.Plugins.PluginStoreEntry(id, name, "d", "Cockpit", "1.0.0", []), Core.Plugins.PluginStoreConfig.Remote("https://plugins.example.org/index.json"), null),
                ViewModels.Onboarding.ProviderDetectionState.NotApplicable) { IsSelected = true });
        }

        var viewModel = new ViewModels.Onboarding.AssistantStepViewModel(null, null, null, null, () => providers);
        viewModel.AssistantOptions.IsEnabled = true;
        var window = new Views.Onboarding.FirstRunWizardWindow
        {
            DataContext = new ViewModels.Onboarding.FirstRunWizardViewModel(
                [new Views.Onboarding.AssistantStep(viewModel)], ViewModels.Onboarding.FirstRunWizardViewModel.EpicPlan),
        };

        return window;
    }

    private static Window _AssistantWithDeferredClaude()
    {
        var viewModel = new ViewModels.Onboarding.AssistantStepViewModel();
        viewModel.Restore(new Core.Abstractions.FirstRunWizardResumeState(
            StartAtOrder: 25,
            StartChoiceId: "start-fresh",
            Providers: [new Core.Abstractions.FirstRunProviderChoice("claude-provider", "Claude Code")],
            AssistantProviderId: Core.Profiles.ClaudePluginProfile.ProviderId,
            AssistantProviderName: "Claude Code"));

        return new Views.Onboarding.FirstRunWizardWindow
        {
            DataContext = new ViewModels.Onboarding.FirstRunWizardViewModel(
                [new Views.Onboarding.AssistantStep(viewModel)],
                ViewModels.Onboarding.FirstRunWizardViewModel.EpicPlan),
        };
    }

    private static Window _WorkKindWizard(int pluginCount)
    {
        var rows = Enumerable.Range(1, pluginCount).Select(index => new ViewModels.Onboarding.WorkKindPluginRowViewModel(
            name: WorkKindPluginNames[(index - 1) % WorkKindPluginNames.Length],
            version: $"1.{index}.0",
            author: "Cockpit",
            from: $"https://plugins.example.org/index.json → pack-{index}/pack-1.{index}.0.zip",
            checksum: $"9f2c4b1ea7d05836c1b4e0f9a3d7c25e8b6041fd93a7e2c5b80d1a6a4e37c9b{index:D2}",
            isSelected: true,
            description: WorkKindPluginDescriptions[(index - 1) % WorkKindPluginDescriptions.Length],
            audience: [PluginWorkKinds.Developer]));

        var step = new Views.Onboarding.WorkKindStep(new ViewModels.Onboarding.WorkKindStepViewModel(rows));

        return new Views.Onboarding.FirstRunWizardWindow
        {
            DataContext = new ViewModels.Onboarding.FirstRunWizardViewModel([step]),
        };
    }

    // Narrower than the main window can be (its minimum is 900), the toast layer on its own, as a phone-wide frame sees it.
    private static Window _ReminderToastScene(int width)
    {
        var cockpit = new ViewModels.CockpitViewModel();
        cockpit.ToastHost.Add(
            "⏰ Water the plants\nReminder · Mon 09:00 · every Monday. Also sent via Discord.",
            Core.Toasts.ToastSeverity.Warning,
            [new Core.Toasts.ToastAction("Done", () => { }), new Core.Toasts.ToastAction("Snooze 10 min", () => { }), new Core.Toasts.ToastAction("1 hour", () => { })],
            sticky: true);
        return width < 900
            ? new Window { Width = width, Content = new Controls.ToastOverlay { DataContext = cockpit } }
            : new MainWindow { DataContext = cockpit };
    }

    // AC-1763: a CockpitViewModel with plugins registered through the sink, the same route a real plugin uses —
    // Productivity (two buttons, one with a text badge, and the Tijd section) and three plugins with a single button,
    // two of them with a counter.
    private static MainWindow _SidebarFooterScene(bool simple)
    {
        var cockpit = new ViewModels.CockpitViewModel { SimpleView = simple };
        cockpit.Plugins.SetUpdateBadgeCount(12);
        cockpit.Plugins.SeedPendingApprovalCount(3);

        return new MainWindow { DataContext = cockpit };
    }

    private static MainWindow _PluginSidebarScene(int width, int height, bool folded)
    {
        var cockpit = new ViewModels.CockpitViewModel { SidebarWidth = 240 };
        var sink = (Plugins.IPluginContributionSink)cockpit;

        sink.AddPluginSettings("productivity", "Productiviteit", () => new TextBlock());
        var hours = new SideMenuButtonBadge { Text = "4u30 vandaag", Tone = SideMenuButtonBadgeTone.Success };
        sink.AddPluginSideButton("productivity", "Uren", () => { }, hours, Material.Icons.MaterialIconKind.ClockOutline);
        sink.AddPluginSideButton("productivity", "Overzicht", () => { }, new SideMenuButtonBadge(), Material.Icons.MaterialIconKind.ViewDashboardOutline);
        // A running stopwatch as in v3 #01/#09: red dot, the time, Stop, and what it is on.
        sink.AddPluginSideSection("productivity", "Tijd", () => new Border
        {
            Margin = new Thickness(6, 0),
            Padding = new Thickness(10, 8),
            BorderThickness = new Thickness(1),
            BorderBrush = Theming.ThemeBrush.Resolve("CockpitHairlineBrush", "#2a2f39"),
            Child = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new StackPanel
                    {
                        Orientation = Avalonia.Layout.Orientation.Horizontal,
                        Spacing = 8,
                        Children =
                        {
                            new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, Fill = Avalonia.Media.Brushes.IndianRed, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
                            new TextBlock { Text = "0:23:41", FontFamily = new Avalonia.Media.FontFamily("Consolas, monospace"), FontWeight = Avalonia.Media.FontWeight.SemiBold },
                            new Button { Content = "Stop", Classes = { "Subtle" }, Padding = new Thickness(8, 1), FontSize = 11 },
                        },
                    },
                    new TextBlock { Text = "Review offerte Acme", FontSize = 12 },
                },
            },
        });

        sink.AddPluginSideButton("autopilot", "Autopilot", () => { });
        sink.AddPluginSideButton("github-pull-requests", "Open PRs", () => { }, new SideMenuButtonBadge { Primary = 19, Secondary = 0 });
        sink.AddPluginSideButton("github-issues", "GitHub Issues", () => { }, new SideMenuButtonBadge { Primary = 3 });

        if (folded)
        {
            cockpit.SetSidebarSectionExpanded("plugin:productivity", false);
            cockpit.SetSidebarSectionExpanded(Plugins.PluginMenuGroup.CollectedKey, false);
        }

        return new MainWindow { DataContext = cockpit, Width = width, Height = height };
    }

    private static readonly string[] WorkKindPluginNames =
        ["GitHub Issues", "GitHub Pull Requests", "YouTrack", "Weather", "Time Tracking", "Invoices"];

    private static readonly string[] WorkKindPluginDescriptions =
    [
        "Browse open GitHub issues across your repos in a searchable, sortable dialog.",
        "Shows how many open pull requests are yours in the left menu, with a live badge.",
        "Lists open YouTrack issues across your configured projects, one click from a session.",
        "The weather where you are, for a Dashboard workspace.",
        "Tracks the hours a session spends per project and totals them per week.",
        "Drafts invoices from a project's logged hours — drafts only, nothing is sent.",
    ];

    // AC-1829: the cockpit as it stands right after the splash — no session or project has come back yet.
    private static MainWindow _MainWhileLoading()
    {
        var cockpit = new ViewModels.CockpitViewModel();
        cockpit.Sessions.Clear();
        cockpit.IsRestoringSessions = true;
        cockpit.IsLoadingProjects = true;
        return new MainWindow { DataContext = cockpit };
    }

    // Every scene name a render can be asked for, this table's own plus the selection surface's — that one keeps
    // its names with the scene because its modes are states the surface is driven into after it is shown, not
    // windows that open in them, so the name means nothing until then.
    internal static IReadOnlyList<string> SceneNames { get; } = [.. Scenes.Keys, .. ScreenshotSelectionScene.Names];

    // The window a scene asks for, on screen and in the state the name describes. Its own step so that anything
    // looking at a scene — a render here, the theme baseline in the view tests — reaches it by the same route,
    // rather than a second copy that can drift out of step with this one.
    internal static Window ShowScene(string? scene, int width = DefaultWindowWidth, int height = DefaultWindowHeight)
    {
        var window = BuildScene(scene, width, height);
        window.Show();
        if (window is SplashWindow { DataContext: ViewModels.SplashViewModel { IsUnlocking: true } } splash)
        {
            splash.TakeFocus();
        }

        // The selection surface's modes are states an operator drives it into, not windows that open in them, so
        // the scene reaches them here — after the window is up and has a size to measure positions against.
        if (window is ScreenshotSelectionWindow surface)
        {
            ScreenshotSelectionScene.Stage(surface, scene);
        }

        if (Hovers.TryGetValue(scene ?? string.Empty, out var open) || MentionStages.TryGetValue(scene ?? string.Empty, out open))
        {
            open(window);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }

        return window;
    }

    // Both attach to a host that does not exist until the window is up, so — like the selection surface's modes above —
    // they are opened here rather than built into the scene.
    private static readonly Dictionary<string, Action<Window>> Hovers = new(StringComparer.Ordinal)
    {
        ["companion-strip"] = _StageCompanionDesk,
        ["companion-look-along"] = _StageCompanionDesk,
        ["companion-assistant"] = _StageCompanionDesk,
        ["companion-assistant-questions"] = _StageCompanionDesk,
        ["companion-screenshot"] = _StageCompanionDesk,
        ["companion-screenshot-tty"] = _StageCompanionDesk,
        ["companion-live-note"] = _StageCompanionDesk,
        ["companion-status"] = _StageCompanionDesk,
        ["companion-status-waiting"] = _StageCompanionDesk,
        ["companion-status-quiet"] = _StageCompanionDesk,
        ["companion-notifications"] = _StageCompanionDesk,
        ["companion-notifications-tty"] = _StageCompanionDesk,
        ["companion-customize"] = _StageCompanionDesk,
        ["companion-customize-reordered"] = _StageCompanionDesk,
        ["companion-popout"] = _OpenPassivePopOut,
        ["markdown-file-images"] = _ExerciseNoteImages,
        ["file-browser"] = _OpenFileBrowserFolder,
        ["file-browser-readonly"] = _OpenFileBrowserFolder,
        ["session-file-drop"] = _LightFileDropOverlay,
        ["assistant-chat-file-drop"] = _LightFileDropOverlay,
        ["workspace-menu-preview"] = window => _OpenWorkspaceTabMenu(window, true),
        ["workspace-menu-projects"] = window => _OpenWorkspaceTabMenu(window, false),
        ["workspace-tab-interactions"] = _ExerciseWorkspaceTabScrolling,
        ["workspace-tab-overflow"] = _HoverActiveWorkspaceTab,
        ["workspace-tab-list"] = window =>
        {
            window.UpdateLayout();
            _OpenFlyout(window, "WorkspaceTabsList");
        },
        ["workspace-tab-overflow-middle"] = window =>
        {
            if (window.DataContext is CockpitViewModel cockpit)
            {
                cockpit.Workspaces.SelectWorkspaceCommand.Execute(cockpit.Workspaces.Tabs[6].Id);
                window.UpdateLayout();
            }
            _HoverActiveWorkspaceTab(window);
        },
        ["markdown-file-presence-popover"] = window =>
        {
            window.GetVisualDescendants().OfType<Files.LivePresenceBar>().First().IsOpen = true;
            Dispatcher.UIThread.RunJobs();
        },
        ["session-settings-flyout"] = window => _OpenFlyout(window, "SessionSettingsButton"),
        ["session-mcp-header"] = window => _Named<Button>(window, "SessionMcpStatusButton").Focus(Avalonia.Input.NavigationMethod.Tab),
        ["statusbar-rest"] = window => _UseDisks(window, critical: false, open: false),
        ["statusbar-hover"] = _HoverStatusMeters,
        ["statusbar-busy"] = window => _UseDisks(window, critical: true, open: false),
        ["statusbar-disk-popup"] = window => _UseDisks(window, critical: true, open: true),
        ["vault-statusbar-panel"] = window => _OpenVaultPanel(window),
        ["child-history-popout"] = window => _OpenFlyout(window, "BackgroundWorkButton"),
        ["child-history-sidebar-open"] = _OpenSidebarChild,
        ["agents-child-open"] = _OpenAgentChild,
        ["child-steering-prepared"] = window => _ExerciseChildSteering(window, "prepared"),
        ["child-steering-stopped"] = window => _ExerciseChildSteering(window, "stopped"),
        ["child-steering-stale"] = window => _ExerciseChildSteering(window, "stale"),
        ["child-steering-terminal-open"] = window => _ExerciseChildSteering(window, "terminal"),
        ["tty-claude-child-popout"] = window => _OpenFlyout(window, "TtyBackgroundWorkButton"),
        ["tty-codex-child-popout"] = window => _OpenFlyout(window, "TtyBackgroundWorkButton"),
        ["session-settings-flyout-no-live-controls"] = window => _OpenFlyout(window, "SessionSettingsButton"),
        ["workspace-layout-flyout"] = window => _OpenFlyout(window, "WorkspaceLayoutButton"),
        ["help-menu"] = window => _OpenFlyout(window, "HelpButton"),
        ["sidebar-footer-menu"] = window => _OpenFlyout(window, "MenuButton"),
        ["simple-help-menu"] = window => _OpenFlyout(window, "SimpleRailHelp"),
        ["plugin:depot-browser-settings"] = window => _OpenFlyout(window, "OpenFilesInButton"),
        ["projects-workspace-split-open"] = window =>
        {
            var start = window.GetVisualDescendants().OfType<SplitButton>().First(button => button.IsEffectivelyVisible);
            start.Flyout?.ShowAt(start);
        },
        ["projects-workspace-more-open"] = window =>
        {
            var more = window.GetVisualDescendants().OfType<Button>().First(button => ToolTip.GetTip(button) is "More for this project");
            more.Flyout?.ShowAt(more);
        },
        ["session-kind-chip-hover"] = window => _OpenTooltip(window, "KindChip"),
        ["first-run-work-kind"] = _ChooseWorkKind,
        ["first-run-work-kind-long"] = _ChooseWorkKind,
        ["first-run-work-kind-unfolded"] = window =>
        {
            _ChooseWorkKind(window);
            window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().First(toggle => toggle.Name == "Fold").IsChecked = true;
        },
        ["session-mcp-hover"] = window => _OpenTooltip(window, "ActivityColumn"),
        ["session-mcp-hover-statusline"] = window => _OpenTooltip(window, "ActivityColumn"),
        ["session-mcp-hover-unknown"] = window => _OpenTooltip(window, "ActivityColumn"),
        // AC-745: the rowActions fade lives at opacity 0 until the row's Border is hovered or, as here,
        // keyboard-focused — focusing the button itself is the cheapest way to trigger the same :focus-within.
        ["session-user-row-copy"] = window => _Named<Button>(window, "UserRowCopyButton").Focus(),
        ["assistant-chat-user-row-copy"] = window => _Named<Button>(window, "UserRowCopyButton").Focus(),
        ["assistant-read-full"] = window => _Named<Button>(window, "ReadFullReplyButton").Focus(),
        // AC-740: opening the picker is a caret-driven gesture (MentionPickerViewModel.OnTextChanged), not a
        // property a scene can stage ahead of the window existing.
        ["mention-popup-home"] = _OpenMentionPopupHome,
        ["mention-popup-home-tokens"] = _AcceptMentionTokens,
        ["session-mention-picker"] = _OpenMentionPicker,
        ["assistant-chat-mention-picker"] = _OpenAssistantChatMentionPicker,
        ["assistant-chat-mention-picker-280"] = _OpenAssistantChatMentionPicker,
        // AC-776: the session-pill's own "⋯" list, and Deel 2's merged history/export dropdown.
        ["assistant-chat-session-pill-list-open"] = window => _OpenFlyout(window, "SessionListButton"),
        ["assistant-chat-history-dropdown-open"] = window => _OpenFlyout(window, "HistoryButton"),
        ["assistant-threads-docked-280-closed"] = window => _OpenFlyout(window, "ThreadPickerClosed"),
        ["assistant-threads-docked-280-picker"] = window => _Named<ComboBox>(window, "ThreadPicker").IsDropDownOpen = true,
        ["scratch-empty"] = window => _StageScratch(window, grown: false, hover: false),
        ["scratch-grown"] = window => _StageScratch(window, grown: true, hover: false),
        ["scratch-hover"] = window => _StageScratch(window, grown: true, hover: true),
        ["mcp-advisory-details"] = window => _OpenFlyout(window.GetVisualDescendants().OfType<Controls.SimpleConversationHeader>().First(header => header.IsEffectivelyVisible), "DetailsButton"),
        ["simple-view-conversation-details"] = window => _OpenFlyout(window.GetVisualDescendants().OfType<Controls.SimpleConversationHeader>().First(header => header.IsEffectivelyVisible), "DetailsButton"),
        // AC-1984: show Accept and Connect together after removing the desktop-pairing block.
        ["options-swarm-settings"] = window => _ScrollIntoView(window, "swarm", "Internal network only"),
        ["options-swarm-invalid-cidr"] = window => _ScrollIntoView(window, "swarm", "Internal network only"),
        ["options-swarm-incoming"] = window => _ScrollIntoView(window, "swarm", "Internal network only"),
        ["options-sync-changes"] = SyncScene.StageChanges,
        ["options-sync-profiles"] = SyncScene.ExpandProfiles,
        ["options-sync-servers"] = window =>
        {
            SyncScene.StageChanges(window);
            _ScrollIntoView(window, "sync", "2. PER SERVER");
        },
        ["options-sync-picker"] = window =>
        {
            SyncScene.StageChanges(window);
            _OpenRowFlyout(window, "Appearance");
        },
        ["options-plugin-declared"] = window => ((OptionsDialog)window).SelectCategory("plugin:claude-provider"),
        ["options-backup-depot"] = _ChooseSceneDepot,
        ["options-backup-status"] = window => _ScrollIntoView(window, "backup", "2. SCHEDULED BACKUP"),
        ["assistant-speech"] = window => _ScrollIntoView(window, "assistant", "3. REPLIES"),
        ["voice-wake-word"] = window => _ScrollIntoView(window, "voice", "4. ALWAYS LISTENING"),
        ["assistant-speech-profile"] = window => _ScrollIntoView(window, "assistant", "3. REPLIES"),
        ["assistant-speech-full"] = window => _ScrollIntoView(window, "assistant", "3. REPLIES"),
        ["assistant-speech-unavailable"] = window => _ScrollIntoView(window, "assistant", "3. REPLIES"),
        // AC-1509: both choices under the sign-in reach below the fold, so the step is scrolled to them.
        ["profiles-max-parallel-sessions"] = window => window.GetVisualDescendants().OfType<TextBlock>().First(tb => tb.Text == "Maximum parallel sessions").BringIntoView(),
        ["first-run-depot-choice"] = window => window.GetVisualDescendants().OfType<ScrollViewer>().First(viewer => viewer.Extent.Height > viewer.Viewport.Height).ScrollToEnd(),
    };

    // Scrolls the ScrollViewer tagged `scrollerTag` so the TextBlock reading `headingText` lands at its top.
    private static void _ScrollIntoView(Window window, string scrollerTag, string headingText)
    {
        var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(sv => (string?)sv.Tag == scrollerTag);
        var heading = window.GetVisualDescendants().OfType<TextBlock>().First(tb => tb.Text == headingText);

        if (heading.TranslatePoint(new Point(0, 0), (Visual)scroller.Content!) is { } target)
        {
            scroller.Offset = new Vector(0, target.Y);
        }
    }

    // AC-1316: screenshot scenes click a segment so the selected state follows the operator's command path.
    private static void _ChooseWorkKind(Window window)
    {
        var segment = window.GetVisualDescendants().OfType<Button>()
            .First(button => button.Classes.Contains("Segment") && (string?)button.Content == PluginWorkKinds.All[0].Label);
        segment.Command!.Execute(segment.CommandParameter);
        segment.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    }

    private static void _OpenMentionPicker(Window window)
    {
        if (window.Content is SessionView { DataContext: SessionViewModel viewModel })
        {
            viewModel.InputText = "@";
            viewModel.MentionPicker.OnTextChanged("@", 1);
        }
    }

    private static void _OpenAssistantChatMentionPicker(Window window)
    {
        // On the view, not the window: the chat surface is `AssistantChatView` since AC-952, and it is what a
        // docked assistant (AC-953) will be found by — there is no AssistantChatWindow around it there.
        if (window.FindDescendantOfType<AssistantChatView>() is { DataContext: ViewModels.AssistantChatViewModel viewModel })
        {
            viewModel.InputText = "@";
            viewModel.MentionPicker.OnTextChanged("@", 1);
        }
    }

    // AC-1846: the picker of the Sync row named `title` (an item template, so it has no name of its own).
    private static void _OpenRowFlyout(Window window, string title)
    {
        // The rows are an item template: they exist once the first layout pass has run.
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var button = window.GetVisualDescendants().OfType<Button>().First(control => control.Flyout is not null && control.DataContext is SyncCategoryRowViewModel row && row.Title == title && control.IsEffectivelyVisible);
        button.Flyout?.ShowAt(button);
    }

    private static void _OpenFlyout(Control root, string buttonName)
    {
        var button = root.GetVisualDescendants().OfType<Button>().First(control => control.Name == buttonName && control.IsEffectivelyVisible);
        button.Flyout?.ShowAt(button);
    }

    private static void _OpenTooltip(Window window, string controlName) =>
        ToolTip.SetIsOpen(_Named<Control>(window, controlName), true);

    // By name over the whole rendered tree, because the header bar is a control of its own and its named parts
    // are not in the view's name scope — FindControl on the view would come back empty. Visible only: both stands
    // stand in the tree (AC-1303) and the footer sits in each, so a name may exist twice (AC-1316).
    private static T _Named<T>(Window window, string name)
        where T : Control
        => window.GetVisualDescendants().OfType<T>().First(control => control.Name == name && control.IsEffectivelyVisible);

    // Its own step so the table above can be held to a test — a scene that stopped building was otherwise found by
    // whoever next asked for a render, which on this surface has meant finding it after it shipped.
    internal static Window BuildScene(string? scene, int width = DefaultWindowWidth, int height = DefaultWindowHeight)
    {
        Window window;
        if (scene is null)
        {
            window = new MainWindow { DataContext = new ViewModels.CockpitViewModel() };
        }
        else if (Scenes.TryGetValue(scene, out var build))
        {
            window = build(width, height);
        }
        else if (ScreenshotSelectionScene.Covers(scene))
        {
            window = ScreenshotSelectionScene.Build(scene, width, height);
        }
        else if (scene.StartsWith(PluginScenes.Prefix, StringComparison.Ordinal))
        {
            window = PluginScenes.Build(scene, width, height);
        }
        else
        {
            // A misspelled name used to fall through to the main window, so the render succeeded and showed a screen
            // nobody asked about — the one failure a picture cannot reveal, since it looks like a picture (AC-1235).
            throw new ArgumentException(
                $"Unknown scene \"{scene}\". Known scenes: {string.Join(", ", SceneNames.Order(StringComparer.Ordinal))}.",
                nameof(scene));
        }

        // A SizeToContent dialog measures itself; only the main window takes the requested size.
        if (window is MainWindow)
        {
            window.Width = width;
            window.Height = height;
        }

        return window;
    }

    private static void _WriteSnapshot(Visual root, string snapshotPath, string? target)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(snapshotPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(snapshotPath, VisualTreeSnapshot.Capture(root, target));
    }

    // Renders the project editor as it looks with a memory source installed: the Memory row leads with the source
    // picker, the box holds the bare identifier rather than a path, and "Choose…" has stepped aside.
    private static ProjectDialog _ProjectEditorWithMemorySource()
    {
        var viewModel = new ViewModels.ProjectDialogViewModel();
        viewModel.MemorySourceChoices.Add(new ViewModels.MemorySourceChoice("Folder", Scheme: null));
        viewModel.MemorySourceChoices.Add(new ViewModels.MemorySourceChoice("Depot project", "depot"));

        // AC-485 folded the dialog's old standalone Memory row into the resource section below; this scene keeps
        // exercising the same picker (a Memory row with a source other than Folder selected) through that section
        // instead, one row rather than a dedicated field.
        var memoryRow = new ViewModels.ProjectResourceRowViewModel(viewModel.MemorySourceChoices, ProjectResourceRole.Memory, "cockpit");
        memoryRow.SelectedMemorySourceChoice = viewModel.MemorySourceChoices[1];
        viewModel.ResourceRows.Add(memoryRow);

        // Taller than the dialog opens, the way the profiles scene is: the resource section sits below the fold of
        // a default-sized editor, and a scene that renders the part you cannot see proves nothing about the part
        // this change is in.
        return new ProjectDialog { DataContext = viewModel, Height = 1500 };
    }

    // The resource section with two rows, in the state that paints the most of it (AC-414): a Memory row with a plugin
    // source picked (mirroring the memory-source scene above, folded into this section instead of a dedicated field),
    // and a Reference row that is both machine-bound and broken — the two things AC-485 requires be visible (AC-486).
    private static ProjectDialog _ProjectEditorWithResources()
    {
        var viewModel = new ViewModels.ProjectDialogViewModel { SourceDirectory = "/home/raymond/Cockpit" };
        viewModel.MemorySourceChoices.Add(new ViewModels.MemorySourceChoice("Folder", Scheme: null));
        viewModel.MemorySourceChoices.Add(new ViewModels.MemorySourceChoice("Depot project", "depot"));

        var memoryRow = new ViewModels.ProjectResourceRowViewModel(
            viewModel.MemorySourceChoices, ProjectResourceRole.Memory, "cockpit", "Team notes");
        memoryRow.SelectedMemorySourceChoice = viewModel.MemorySourceChoices[1];
        viewModel.ResourceRows.Add(memoryRow);

        // Reaching sessions, deliberately, even though an unticked row would show the checkbox contrast: a row that is
        // switched off is never probed at all, so "switched off" and "broken" cannot both be true of it (AC-605).
        viewModel.ResourceRows.Add(new ViewModels.ProjectResourceRowViewModel(
            viewModel.MemorySourceChoices,
            ProjectResourceRole.Reference,
            OperatingSystem.IsWindows()
                ? @"C:\Users\raymond\.cockpit-screenshot-scene-does-not-exist\handbook.md"
                : "/home/raymond/.cockpit-screenshot-scene-does-not-exist/handbook.md",
            "Old handbook")
        {
            IsBroken = true,
            Scope = ProjectResourceScope.Machine,
        });

        // Taller than the dialog opens, the way the memory-source scene already is — clamped by DialogScreenClamp
        // to 90% of the headless screen either way, but still what pushes the resource section as far above that
        // ceiling as this dialog's other sections leave room for.
        return new ProjectDialog { DataContext = viewModel, Height = 1500 };
    }

    // Its own scene rather than more rows crammed into that one, the same reason
    // `_ProjectEditorWithInstructionsSendAlong` already exists apart from it — a coordinator review round asked for
    // "all four scopes and the fix action visible" and explicitly offered this as one of two acceptable answers
    private static ProjectDialog _ProjectEditorWithResourceScopes()
    {
        var sourceDirectory = OperatingSystem.IsWindows() ? @"C:\Users\raymond\Cockpit" : "/home/raymond/Cockpit";
        var viewModel = new ViewModels.ProjectDialogViewModel { SourceDirectory = sourceDirectory };
        // Every bit of chrome this scene does not need earns back room under DialogScreenClamp's own fold — see
        // _ProjectEditorWithMemorySourceReachability's own remarks on the same design-time sample rows.
        viewModel.AdditionalInfo.Clear();

        // Staged to match exactly what the real diagnostics pass computes for this reference (an absolute path inside
        // sourceDirectory that does not exist) — see this method's own doc comment on why both must agree.
        viewModel.ResourceRows.Add(new ViewModels.ProjectResourceRowViewModel(
            viewModel.MemorySourceChoices,
            ProjectResourceRole.Reference,
            Path.Combine(sourceDirectory, "docs", "onboarding.md"),
            "Onboarding (hand-typed)")
        {
            IsBroken = true,
            Scope = ProjectResourceScope.Machine,
            // Always "/"-separated regardless of platform (ProjectResourcePathPortability.ToStoredReference's own
            // FIX 5) — not Path.Combine("docs", "onboarding.md"), which would carry a backslash on Windows and
            // disagree with what the real pass actually computes there.
            RepoRelativeFix = "docs/onboarding.md",
        });

        viewModel.ResourceRows.Add(new ViewModels.ProjectResourceRowViewModel(
            viewModel.MemorySourceChoices, ProjectResourceRole.Reference, "~/Notes/team-conventions.md", "Team conventions")
        {
            IsBroken = true,
            Scope = ProjectResourceScope.Home,
        });

        // Taller than the dialog opens, the same reason every scene in this family already gives — clamped by
        // DialogScreenClamp to 90% of the headless screen regardless.
        return new ProjectDialog { DataContext = viewModel, Height = 1500 };
    }

    private static ProjectDialog _ProjectEditorWithOwnership()
    {
        var project = new Project("proj-eve-workbench", "EVE Workbench") { BehaviorPrompt = "Community-platform. Multi-user is inherent to the product." };

        var fieldOwnership = new Dictionary<HostProjectField, ProjectFieldOwnership?>
        {
            [HostProjectField.Name] = new ProjectFieldOwnership("Depot — Work", IsEditable: false),
            [HostProjectField.Behavior] = new ProjectFieldOwnership("Depot — Work", IsEditable: true),
        };

        // Run on a pool thread rather than a bare .GetAwaiter().GetResult() on this (dispatcher-context-carrying)
        // thread: CreateAsync's own resource-diagnostics pass does a genuine Task.Run + ConfigureAwait(true), whose
        // continuation would otherwise be posted back to a headless dispatcher nothing is pumping — a deadlock
        var viewModel = Task.Run(() => ProjectDialogViewModel.CreateAsync(
            project, new _FakeSessionProfileStore(), new _FakeMcpServerCatalog(), fieldOwnership: fieldOwnership))
            .GetAwaiter().GetResult();

        return new ProjectDialog { DataContext = viewModel, Height = 1500 };
    }

    // AC-248: a definition shared from a plugin naming servers this machine has none of — the catalog below is
    // empty, which is exactly the colleague's-machine case the warning exists for.
    private static ProjectDialog _ProjectEditorWithUnavailableMcpServer()
    {
        var project = new Project("proj-eve-workbench", "EVE Workbench")
        {
            McpOverlay = new ProjectMcpOverlay { EnabledServerNames = ["Playwright", "Depot — Work"] },
        };

        var fieldOwnership = new Dictionary<HostProjectField, ProjectFieldOwnership?>
        {
            [HostProjectField.McpOverlay] = new ProjectFieldOwnership("Depot — Work", IsEditable: false),
        };

        // See _ProjectEditorWithOwnership's own remarks on why CreateAsync runs on a pool thread here.
        var viewModel = Task.Run(() => ProjectDialogViewModel.CreateAsync(
            project, new _FakeSessionProfileStore(), new _FakeMcpServerCatalog(), fieldOwnership: fieldOwnership))
            .GetAwaiter().GetResult();

        return new ProjectDialog { DataContext = viewModel, Height = 1500 };
    }

    private sealed class _FakeSessionProfileStore : ISessionProfileStore
    {
        public Task<IReadOnlyList<SessionProfile>> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SessionProfile>>([]);

        public Task SaveAsync(IReadOnlyList<SessionProfile> profiles, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class _FakeMcpServerCatalog : IMcpServerCatalog
    {
        public Task<IReadOnlyList<McpServerConfig>> GetServersAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<McpServerConfig>>([]);

        public Task<IReadOnlyList<McpServerConfig>> GetServersForProjectAsync(string? projectId, CancellationToken cancellationToken = default) =>
            GetServersAsync(cancellationToken);
    }

    // Built directly against `ProjectResourceRowViewModel`'s own constructor — passing `familyInstanceChoicesByKey`
    // straight in — rather than through `ProjectDialogViewModel.CreateAsync`: `MemorySourceFamilyInstances` only has a
    // private setter, so a scene (outside the view model's own assembly boundary in every way but the (AC-499, #9).
    private static ProjectDialog _ProjectEditorWithMemorySourceFamilies()
    {
        var viewModel = new ViewModels.ProjectDialogViewModel { SourceDirectory = "/home/raymond/Cockpit" };
        // See _ProjectEditorWithMemorySourceReachability's own remarks on why the design-time sample rows are
        // cleared here too — every bit of chrome this scene does not need earns back room under the fold.
        viewModel.AdditionalInfo.Clear();

        viewModel.MemorySourceChoices.Add(new ViewModels.MemorySourceChoice("Folder", Scheme: null));
        viewModel.MemorySourceChoices.Add(new ViewModels.MemorySourceChoice("Depot", Scheme: null)
        {
            FamilyKey = "depot",
            EmptyHint = "No Depot server configured yet",
            ConfigureAsync = _ => Task.CompletedTask,
        });
        viewModel.MemorySourceChoices.Add(new ViewModels.MemorySourceChoice("Notes vault", Scheme: null)
        {
            FamilyKey = "notes",
            EmptyHint = "No Notes vault configured yet",
            ConfigureAsync = _ => Task.CompletedTask,
        });

        var depotInstances = new List<ViewModels.MemorySourceChoice>
        {
            new("Depot (krahwinkel-it)", "depot"),
            new("Depot (acme)", "depot.acme"),
        };
        var familyInstances = new Dictionary<string, IReadOnlyList<ViewModels.MemorySourceChoice>>(StringComparer.OrdinalIgnoreCase)
        {
            ["depot"] = depotInstances,
            ["notes"] = [],
        };

        var withInstances = new ViewModels.ProjectResourceRowViewModel(
            viewModel.MemorySourceChoices, ProjectResourceRole.Memory, "krahwinkel-it", "Team notes",
            familyInstanceChoicesByKey: familyInstances)
        {
            SelectedMemorySourceChoice = viewModel.MemorySourceChoices[1],
        };
        withInstances.SelectedFamilyInstance = depotInstances[0];
        viewModel.ResourceRows.Add(withInstances);

        var empty = new ViewModels.ProjectResourceRowViewModel(
            viewModel.MemorySourceChoices, ProjectResourceRole.Memory, "", "Personal notes",
            familyInstanceChoicesByKey: familyInstances)
        {
            SelectedMemorySourceChoice = viewModel.MemorySourceChoices[2],
        };
        viewModel.ResourceRows.Add(empty);

        // Taller than the dialog opens, the same reason every other resource-section scene already gives: two
        // rows' worth of picker plus server row sit well below the fold of a default-sized editor.
        return new ProjectDialog { DataContext = viewModel, Height = 1500 };
    }

    // AC-502: a loaded picker, two locations so the list itself (not just a single row) is verifiable — one with a
    // detail line, one without, since ProjectMemorySourceLocation.Detail is optional and both must render cleanly
    // (AC-499).
    private static MemorySourceLocationPickerDialog _MemorySourceLocationPicker()
    {
        var viewModel = new ViewModels.MemorySourceLocationPickerViewModel(
            "Depot project — Acme",
            _ => Task.FromResult(Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocationsResult.Success(
            [
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("cockpit", "Cockpit", "Project · 21 documents · updated 26 Jul 2026"),
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("olaf", "Olaf", "Brain"),
            ])));
        // Loaded synchronously rather than left to the window's own fire-and-forget OnDataContextChanged call: a
        // static screenshot needs the list settled before the frame is captured, not racing a dispatcher tick.
        viewModel.LoadAsync().GetAwaiter().GetResult();
        return new MemorySourceLocationPickerDialog { DataContext = viewModel };
    }

    // The "not signed in" state (AC-502 criterion 4): one action, not an empty list — this is the scene that proves
    // it never renders as "you have nothing" on screen, not merely in a unit test's assertions.
    private static MemorySourceLocationPickerDialog _MemorySourceLocationPickerSignIn()
    {
        var viewModel = new ViewModels.MemorySourceLocationPickerViewModel(
            "Depot project — Acme",
            _ => Task.FromResult(Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocationsResult.AuthorizationRequired),
            signInAsync: _ => Task.FromResult(true));
        viewModel.LoadAsync().GetAwaiter().GetResult();
        return new MemorySourceLocationPickerDialog { DataContext = viewModel };
    }

    // The failed-load state (AC-502 criterion 5): says what went wrong rather than showing nothing.
    private static MemorySourceLocationPickerDialog _MemorySourceLocationPickerError()
    {
        var viewModel = new ViewModels.MemorySourceLocationPickerViewModel(
            "Depot project — Acme",
            _ => Task.FromResult(Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocationsResult.Failed(
                "Couldn't reach the Depot server — check the connection's URL in Depot's settings.")));
        viewModel.LoadAsync().GetAwaiter().GetResult();
        return new MemorySourceLocationPickerDialog { DataContext = viewModel };
    }

    // AC-499: ten locations (Raymond's own krahwinkel-it instance mixes this many Depot projects and brains), the
    // seventh carrying the Reference the row already had — proves the pre-selection, its "Current" badge, the scroll
    // into view (this list does not fit the window's own resting height), and — via the one entry with no Detail line
    private static MemorySourceLocationPickerDialog _MemorySourceLocationPickerCurrent()
    {
        var viewModel = new ViewModels.MemorySourceLocationPickerViewModel(
            "Depot project — krahwinkel-it",
            _ => Task.FromResult(Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocationsResult.Success(
            [
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("cockpit", "Cockpit", "Project · 21 documents · updated 26 Jul 2026"),
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("acme", "Acme", "Project · 8 documents · updated 20 Jul 2026"),
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("ai-hub", "AI-Hub", "Project · 5 documents · updated 18 Jul 2026"),
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("olaf", "Olaf", "Brain"),
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("zyra", "Zyra", "Brain"),
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("moneybird-toolbox", "Moneybird-Toolbox", "Project · 3 documents · updated 12 Jul 2026"),
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("eve-workbench", "EVE Workbench", "Project · 42 documents · updated 29 Jul 2026"),
                // No Detail — right after the pre-selected row, so both land in the same scrolled-into-view
                // viewport and a height difference between them (point 3) is actually on screen, not assumed away.
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("ddd-template", "DDD-Template"),
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("handbook-processor", "Handbook", "Project · 14 documents · updated 22 Jul 2026"),
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("vacancy-manager", "VacancyManager", "Project · 6 documents · updated 15 Jul 2026"),
            ])),
            currentValue: "eve-workbench");
        viewModel.LoadAsync().GetAwaiter().GetResult();
        return new MemorySourceLocationPickerDialog { DataContext = viewModel };
    }

    // AC-499: the Reference the row carries in ("moved-away") does not match any location this login can see —
    // removed, mistyped, or from a login that no longer has access. Nothing here should be selected; see the
    // view model's own remarks on why a miss never falls back to picking something else.
    private static MemorySourceLocationPickerDialog _MemorySourceLocationPickerCurrentMissing()
    {
        var viewModel = new ViewModels.MemorySourceLocationPickerViewModel(
            "Depot project — Acme",
            _ => Task.FromResult(Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocationsResult.Success(
            [
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("cockpit", "Cockpit", "Project · 21 documents · updated 26 Jul 2026"),
                new Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocation("olaf", "Olaf", "Brain"),
            ])),
            currentValue: "moved-away");
        viewModel.LoadAsync().GetAwaiter().GetResult();
        return new MemorySourceLocationPickerDialog { DataContext = viewModel };
    }

    // AC-503, Iron Law #9: three of the four states a Memory row's own reachability check can land on, one row each —
    // confirmed, not found, and not signed in — so they are actually visible on screen rather than only asserted in a
    // test (AC-499).
    private static ProjectDialog _ProjectEditorWithMemorySourceReachability()
    {
        var viewModel = new ViewModels.ProjectDialogViewModel();
        // The design-time constructor's own sample "Repository"/"Customer" rows are cleared: three memory rows each
        // carrying their own picker and hint already push this scene's own fold further down than
        // _ProjectEditorWithResources's two rows do, and DialogScreenClamp still caps the window at 90% of the headless
        viewModel.AdditionalInfo.Clear();
        viewModel.MemorySourceChoices.Add(new ViewModels.MemorySourceChoice("Folder", Scheme: null));
        viewModel.MemorySourceChoices.Add(new ViewModels.MemorySourceChoice("Depot project", "depot"));

        var confirmed = new ViewModels.ProjectResourceRowViewModel(
            viewModel.MemorySourceChoices, ProjectResourceRole.Memory, "cockpit", "Team notes");
        confirmed.SelectedMemorySourceChoice = viewModel.MemorySourceChoices[1];
        confirmed.Reachability = ProjectMemorySourceReachability.Confirmed;
        confirmed.ReachabilityDetail = "24 documents, last changed 2 hours ago";
        viewModel.ResourceRows.Add(confirmed);

        // NotSignedIn (a colour — CockpitStatusWaitingBrush — this dialog has never shown before AC-503) is placed
        // where it is guaranteed to render in full; NotFound reuses IsBroken's own established
        // red/CockpitStatusErrorBrush treatment, which a render already proved legible for this dialog before this
        var notSignedIn = new ViewModels.ProjectResourceRowViewModel(
            viewModel.MemorySourceChoices, ProjectResourceRole.Memory, "wispslate", "Wispslate notes");
        notSignedIn.SelectedMemorySourceChoice = viewModel.MemorySourceChoices[1];
        notSignedIn.Reachability = ProjectMemorySourceReachability.NotSignedIn;
        viewModel.ResourceRows.Add(notSignedIn);

        var notFound = new ViewModels.ProjectResourceRowViewModel(
            viewModel.MemorySourceChoices, ProjectResourceRole.Memory, "no-such-project", "Old project");
        notFound.SelectedMemorySourceChoice = viewModel.MemorySourceChoices[1];
        notFound.Reachability = ProjectMemorySourceReachability.NotFound;
        viewModel.ResourceRows.Add(notFound);

        // Taller than the dialog opens, the same reason _ProjectEditorWithResources already gives: three rows'
        // worth of picker plus hint sit well below the fold of a default-sized editor.
        return new ProjectDialog { DataContext = viewModel, Height = 1500 };
    }

    // A single Instructions row with "Send along" ticked (AC-486): its own scene rather than a third row folded into
    // `_ProjectEditorWithResources` above — see that method's own remarks on why combining the two pushed a hint *that*
    // scene already had to prove visible below this dialog's fold.
    private static ProjectDialog _ProjectEditorWithInstructionsSendAlong()
    {
        var viewModel = new ViewModels.ProjectDialogViewModel { SourceDirectory = "/home/raymond/Cockpit" };
        viewModel.ResourceRows.Add(new ViewModels.ProjectResourceRowViewModel(
            viewModel.MemorySourceChoices, ProjectResourceRole.Instructions, "docs/handbook.md", "House conventions")
        {
            SendsContent = true,
        });

        // Request 1500px so DialogScreenClamp's 90% ceiling still shows every preceding section and two full rows.
        return new ProjectDialog { DataContext = viewModel, Height = 1500 };
    }

    // A single Instructions row pointing at a likely secrets location (AC-612): its own scene rather than a third row
    // folded into `_ProjectEditorWithResources` or a fifth into `_ProjectEditorWithResourceScopes` — both already sit
    // at their own fold ceiling per their own remarks.
    private static ProjectDialog _ProjectEditorWithSecretPath()
    {
        var viewModel = new ViewModels.ProjectDialogViewModel { SourceDirectory = "/home/raymond/Cockpit" };
        viewModel.ResourceRows.Add(new ViewModels.ProjectResourceRowViewModel(
            viewModel.MemorySourceChoices, ProjectResourceRole.Instructions, "~/.ssh/id_rsa", "SSH key"));

        // 1500 rather than a value nearer this scene's own resting height — the same reasoning
        // _ProjectEditorWithInstructionsSendAlong already gives for its own single row.
        return new ProjectDialog { DataContext = viewModel, Height = 1500 };
    }

    // Renders the Verify-runners dialog with the add/edit form open and pre-filled, so the labelled fields and the
    // form's own buttons are verifiable headless (the default scene shows the resting list state).
    private static VerifyRunnersDialog _VerifyRunnersEditing()
    {
        var viewModel = new ViewModels.VerifyRunnersViewModel();
        viewModel.NewRunnerCommand.Execute(null);
        viewModel.FillCockpitExampleCommand.Execute(null);
        viewModel.EditWorkingDirectory = "/home/me/AI-Cockpit";

        return new VerifyRunnersDialog { DataContext = viewModel };
    }

    // Renders the Manage-profiles editor on a Claude profile (a provider with a TTY route of its own) with the
    // Default kind (AC-139) set to the given kind, so the segmented toggle's two live states — SDK highlighted,
    // TTY highlighted — are both verifiable headless.
    private static ManageProfilesDialog _ManageProfilesWithDefaultKind(SessionKind defaultKind)
    {
        // Use the bundled provider config because this design-time path bypasses legacy ClaudeConfig migration.
        var profile = new SessionProfile("work", ClaudePluginProfile.Create("/home/raymond/.claude-work", null), Purpose: "Primary Claude profile")
        {
            DefaultKind = defaultKind == SessionKind.Sdk ? ProfileSessionKind.Sdk : ProfileSessionKind.Tty,
        };
        return _ManageProfilesEditing(profile);
    }

    // Renders the Manage-profiles editor on a local (Ollama) profile — a provider with no TTY route at all — so the
    // Default-kind toggle's third state (AC-139) is verifiable headless: the segmented control disappears entirely
    // in favour of a plain "SDK-only" label, rather than offering a choice that could never take effect.
    private static ManageProfilesDialog _ManageProfilesSdkOnlyDefaultKind() =>
        _ManageProfilesEditing(new SessionProfile("local", new OllamaConfig("http://localhost:11434", "Qwen2.5-Coder:7b", null), Purpose: "cheap local model"));

    // Renders set and unset plugin start options in the narrower Options-dialog detail column (AC-1102).
    private static OptionsDialog _ManageProfilesPluginOptionDefaults()
    {
        var profile = new SessionProfile(
            "codex",
            new PluginProviderConfig(_FakeCodexProviderRegistry.ProviderId, "{}"),
            Purpose: "Codex CLI profile",
            Defaults: new ProfileDefaults(string.Empty, string.Empty, string.Empty)
            {
                OptionDefaults = new Dictionary<string, string> { ["sandbox"] = "workspace-write" },
            });

        var profiles = new ViewModels.ManageProfilesDialogViewModel();
        var editable = new ViewModels.EditableProfileViewModel(
            profile,
            isLoggedIn: true,
            providers: SessionProviderCatalog.AllProviders(new Composition.PluginRegistrations(new _FakeCodexProviderRegistry())),
            pluginProviderRegistry: new Composition.PluginRegistrations(new _FakeCodexProviderRegistry()),
            pluginConfigViews: _ConfigViews(_FakeCodexProviderRegistry.ProviderId, _ => new _CodexPlaceholderConfigView()));
        profiles.Profiles.Clear();
        profiles.Profiles.Add(editable);
        profiles.SelectedProfile = editable;

        var dialog = new OptionsDialog { DataContext = new ViewModels.CockpitViewModel { Profiles = profiles }, Height = 1500 };
        var nav = dialog.FindControl<ListBox>("CategoryNav")
            ?? throw new InvalidOperationException("The Options dialog has no 'CategoryNav' sidebar to select on.");
        nav.SelectedItem = nav.Items.OfType<ListBoxItem>().First(item => item.Tag as string == "profiles");
        var profileList = dialog.GetLogicalDescendants().OfType<ProfilesEditor>().FirstOrDefault()?.FindControl<ListBox>("ProfilesList")
            ?? throw new InvalidOperationException("The Options dialog has no profile list to select in.");
        profileList.SelectedItem = profiles.SelectedProfile;

        return dialog;
    }

    private static Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceRegistration[] _BrainServers() =>
    [
        _BrainServer("depot", "Acme", "depot.acme.example"),
        _BrainServer("depot.other", "Other", "depot.other.example"),
        _BrainServer("depot.down", "Down", "depot.down.example", fails: true),
    ];

    private static Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceRegistration _BrainServer(string scheme, string name, string host, bool fails = false) =>
        new(scheme, $"Depot project — {name}", "Read it through the Depot MCP.")
        {
            InstanceTitle = name,
            ListBrainsAsync = _ => Task.FromResult(fails
                ? Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocationsResult.Failed("Depot could not be reached.")
                : Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceLocationsResult.Success(
                    [new($"{name.ToLowerInvariant()}/zyra@{host}", "Zyra", $"{name.ToLowerInvariant()}/zyra · {name}")])),
        };

    private static ManageProfilesDialog _ManageProfilesBrainPicker()
    {
        var registry = new _MemorySourceRegistry(_BrainServers());
        var profile = new SessionProfile("local", new OllamaConfig("http://localhost:11434", "Qwen2.5-Coder:7b", null), Purpose: "cheap local model")
        {
            Assistant = "depot:acme/zyra@depot.acme.example",
        };
        return _ManageProfilesEditing(profile, new Composition.PluginRegistrations(new _FakeCodexProviderRegistry(), memorySources: registry));
    }

    // AC-1993: the same picker on a project whose own brain overrides the profile's, loaded before the frame is taken.
    private static ProjectDialog _ProjectEditorWithBrainPicker()
    {
        var project = new Project("proj-cockpit", "Cockpit") { Assistant = "depot:acme/zyra@depot.acme.example" };
        // On a pool thread for the reason _ProjectEditorWithOwnership gives; the picker lists itself once shown.
        var viewModel = Task.Run(() => ProjectDialogViewModel.CreateAsync(
            project, new _FakeSessionProfileStore(), new _FakeMcpServerCatalog(), memorySources: _BrainServers())).Result;

        return new ProjectDialog { DataContext = viewModel, Height = 3200 };
    }

    private sealed class _MemorySourceRegistry(IReadOnlyList<Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceRegistration> sources)
        : Cockpit.Infrastructure.Plugins.IProjectMemorySourceRegistry
    {
        public IReadOnlyList<Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceRegistration> Sources => sources;

        public IReadOnlyList<Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceFamily> Families => [];

        public bool Register(Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceRegistration registration) => false;

        public bool Remove(string scheme) => false;

        public bool RegisterFamily(Cockpit.Plugins.Abstractions.Projects.ProjectMemorySourceFamily family) => false;

        public bool RemoveFamily(string key) => false;
    }

    private static ManageProfilesDialog _ManageProfilesEditing(SessionProfile profile, Services.IPluginRegistrations? plugins = null)
    {
        var viewModel = new ViewModels.ManageProfilesDialogViewModel();
        var editable = new ViewModels.EditableProfileViewModel(profile, isLoggedIn: true, pluginProviderRegistry: plugins);
        viewModel.Profiles.Clear();
        viewModel.Profiles.Add(editable);
        viewModel.SelectedProfile = editable;

        // Taller than the dialog opens, the way the project editor's memory-source scene is: the Default kind
        // section sits below the fold of a default-sized editor, and a scene that renders only the part above the
        // fold proves nothing about the part this change actually touched.
        return new ManageProfilesDialog { DataContext = viewModel, Height = 1500 };
    }

    // AC-1019: Options dialog on the Profiles category, at a resting height (700) well short of the selected
    // profile's detail form — the same design-time sample ManageProfilesDialogViewModel's own constructor seeds,
    // so the list has one entry and the detail column is the full IDENTITY..ENVIRONMENT VARIABLES form.
    private static OptionsDialog _OptionsProfilesPage(bool focusProfile = false)
    {
        var profiles = new ViewModels.ManageProfilesDialogViewModel();
        profiles.Profiles.Clear();
        foreach (var label in new[]
        {
            "local",
            "Hetzner Inference",
            "Qwen2.5-Coder:7b",
            "qwen3-coder:30b",
        })
        {
            profiles.Profiles.Add(new ViewModels.EditableProfileViewModel(
                new SessionProfile(label, new OllamaConfig("http://localhost:11434", "Qwen2.5-Coder:7b", null)),
                isLoggedIn: true));
        }

        profiles.SelectedProfile = profiles.Profiles[2];
        var cockpit = new ViewModels.CockpitViewModel { Profiles = profiles };
        var dialog = new OptionsDialog { DataContext = cockpit, Height = 700 };
        var nav = dialog.FindControl<ListBox>("CategoryNav")
            ?? throw new InvalidOperationException("The Options dialog has no 'CategoryNav' sidebar to select on.");
        nav.SelectedItem = nav.Items.OfType<ListBoxItem>().First(item => item.Tag as string == "profiles");
        var profileList = dialog.GetLogicalDescendants().OfType<ProfilesEditor>().FirstOrDefault()?.FindControl<ListBox>("ProfilesList")
            ?? throw new InvalidOperationException("The Options dialog has no profile list to select in.");
        profileList.SelectedItem = profiles.SelectedProfile;
        if (focusProfile)
        {
            dialog.Opened += (_, _) => profileList.ContainerFromIndex(1)?.Focus();
        }

        return dialog;
    }


    private static OptionsDialog _OptionsSwarm(bool empty = false, bool invalidCidr = false, bool incoming = false, string? failure = null, string? removal = null)
    {
        var swarm = new SwarmOptionsViewModel
        {
            ExtraInternalCidrsText = invalidCidr ? "100.64.0.0/99" : "100.64.0.0/10",
            Address = "nuc-garage:20382",
            RemovalStatus = removal ?? "",
            Incoming = incoming ? new("scene-pairing", "Desktop", "482 193", DateTimeOffset.UtcNow.AddMinutes(2)) : null,
        };
        if (!empty)
        {
            swarm.Machines.Add(new("Desktop", "192.168.1.10:20382", "Discovered", "1042", "Leader", "Now", false, true) { IsPaired = true });
            swarm.Machines.Add(new("Laptop", "192.168.1.23:20382", "This machine", "5789", "Online", "Now", true, true) { IsPaired = true });
            swarm.Machines.Add(new("Studio", "studio:20382", "Manual address", "8931", "Online", "Now", false, true) { IsPaired = true });
            swarm.Machines.Add(new("NUC", "192.168.1.44:20382", "Discovered", "15237", "Asleep", "Today, 14:32", false, false) { IsPaired = true });
            swarm.Machines.Add(new("Workshop", "workshop:20382", "Manual address", "18004", "Not reachable", "Yesterday, 18:04", false, false) { IsPaired = true });
            swarm.LeaderLine = "Leader: Desktop · Lowest rank of the 3 reachable";
            swarm.RankOrder = "Desktop (1042) → Laptop (5789) → Studio (8931) → NUC (15237) → Workshop (18004)";
            swarm.PairingCode = "482 193";
            swarm.PairingCaption = "Compare with NUC-garage on the other screen. Confirm there too, then continue here.";
        }
        if (removal?.Contains("removed_from_swarm", StringComparison.Ordinal) == true)
        {
            swarm.Machines.Clear();
            swarm.PairingCode = "";
            swarm.LeaderLine = "This machine works on its own";
        }
        if (failure is not null)
        {
            swarm.Machines.Clear();
            var exception = failure switch
            {
                "connection_refused" => (Exception)new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionRefused),
                "certificate_changed" => new NodeCertificatePinMismatchException("AABB", "CCDD"),
                "address_not_internal" => NodePairingException.For("address_not_internal", "nuc.local is not on the internal network, so this cockpit will not connect to it. A VPN's range can be added as an internal range."),
                _ => new TaskCanceledException(),
            };
            swarm.Machines.Add(new("NUC", "nuc.local:20382", "Manual address", "8931", failure switch
            {
                "connection_refused" => "Connection refused", "certificate_changed" => "Certificate changed",
                "no_answer" => "No answer", _ => "Not reachable",
            }, "Not yet seen", false, false)
            {
                ErrorCode = failure,
                ErrorMessage = exception is NodePairingException ? exception.Message : NodeConnectionFailure.Describe("nuc.local:20382", exception, NodeConnectionFailure.DefaultBudget),
            });
            swarm.PairingCode = "";
            swarm.LeaderLine = "Leader: this machine · No other machine online";
            swarm.RankOrder = "NUC (8931)";
        }
        var cockpit = new CockpitViewModel { Swarm = swarm };
        cockpit.Security.NodeEndpointEnabled = true;
        var dialog = new OptionsDialog { DataContext = cockpit, Width = 1100, Height = 1700 };
        dialog.SelectCategory("swarm");
        return dialog;
    }

    // A made-up fingerprint with the mockup's first and last four bytes; nothing here is a real certificate.
    private const string SceneFingerprint = "4F9A21C7000000000000000000000000000000000000000000000000E03B58D2";

    private static OptionsDialog _OptionsPluginDeclared()
    {
        var store = new _SceneUsageThresholdStore();
        store.Settings.ByProvider["claude"] = new Dictionary<string, double> { ["weekly"] = 75 };
        var thresholds = new UsageThresholdsViewModel(store);
        thresholds.LoadAsync(
            [("claude", "Claude",
            [
                new PluginUsageSignal("context", "ctx", PluginUsageSignalKind.Fill, 50) { Description = "Context window" },
                new PluginUsageSignal("five_hour", "5h", PluginUsageSignalKind.Allowance, 90) { Description = "Session (5 hours)" },
                new PluginUsageSignal("weekly", "wk", PluginUsageSignalKind.Allowance, 90) { Description = "Week" },
            ])],
            _ => "claude-provider").GetAwaiter().GetResult();
        var cockpit = new ViewModels.CockpitViewModel { UsageThresholdSettings = thresholds };
        cockpit.BeginOptionsEdit();
        return new OptionsDialog { DataContext = cockpit };
    }

    // AC-2018: the dialog already on screen while the Voice page still reads its audio devices.
    private static OptionsDialog _OptionsPageLoading()
    {
        var cockpit = new ViewModels.CockpitViewModel { OptionsLoadingPages = new HashSet<string>(["voice", "profiles"], StringComparer.Ordinal) };
        cockpit.BeginOptionsEdit();
        var dialog = new OptionsDialog { DataContext = cockpit };
        dialog.SelectCategory("voice");
        return dialog;
    }

    private sealed class _SceneUsageThresholdStore : IUsageThresholdStore
    {
        public UsageThresholdSettings Settings { get; } = new();

        public Task<UsageThresholdSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Settings);

        public Task SaveAsync(UsageThresholdSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    // AC-2011: the Servers page with one server, connected or with its stream lost.
    private static OptionsDialog _OptionsServers(bool connected)
    {
        var key = new Core.Abstractions.Remote.RemoteServerKey("laptop-raymond", "admin", true, "laptop-raymond", "0.66.0", null);
        var servers = ServerGroupScene.StandIn("huis-cockpit", new Core.Abstractions.Remote.RemoteServerState(connected, 38, key));
        var security = _ConnectAttempt(null, servers);
        security.CancelConnectCommand.Execute(null);
        var cockpit = new ViewModels.CockpitViewModel { Security = security };
        cockpit.ShowServers(servers, SessionViewModel.OverRemoteAsync);
        var dialog = new OptionsDialog { DataContext = cockpit, Height = 1500 };
        dialog.SelectCategory("servers");
        return dialog;
    }

    private static SecurityOptionsViewModel _ConnectedSecurity() => _ConnectAttempt(null);

    // One connect against a scene client, run to its outcome: `failure` null connects, anything else is thrown
    // by the probe exactly as the real client would.
    private static SecurityOptionsViewModel _ConnectAttempt(Exception? failure, Cockpit.Core.Abstractions.Remote.IRemoteServers? servers = null)
    {
        var security = new SecurityOptionsViewModel(new UnprotectedSecrets(),
            nodeSessions: new _SceneNodeSessions { ProbeFailure = failure, Nodes = servers?.Servers.Select(server => server.Name).ToArray() ?? [] },
            remoteServers: servers)
        {
            ConnectNodeName = "huis-cockpit",
            ConnectHost = "huis-cockpit.tailnet.ts.net",
            ConnectKey = "ck_scene",
            ConnectFingerprint = "SHA256:" + SceneFingerprint,
        };
        security.ConnectToServerCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        return security;
    }

    private static Window _NodesConnectionStatus(int width, int height)
    {
        const string url = "https://huis-cockpit.tailnet.ts.net:20383/mcp";
        // AC-1456: a connect server's card follows its session-list group, connected and with the stream lost.
        var key = new Core.Abstractions.Remote.RemoteServerKey("laptop-raymond", "admin", true, "laptop-raymond", "0.66.0", null);
        var streamed = new NodeSessionsViewModel("huis-cockpit") { Url = url };
        streamed.FollowServer(ServerGroupScene.StandIn("huis-cockpit", new Core.Abstractions.Remote.RemoteServerState(true, 38, key)));
        var streamLost = new NodeSessionsViewModel("huis-cockpit") { Url = url };
        streamLost.FollowServer(ServerGroupScene.StandIn("huis-cockpit", new Core.Abstractions.Remote.RemoteServerState(false, 38, key)));

        var mismatch = new NodeCertificatePinMismatchException(SceneFingerprint, "B1076E3D000000000000000000000000000000000000000000000000" + "9C11A40F");
        var outcomes = new[]
        {
            _ConnectedSecurity(),
            _ConnectAttempt(new HttpRequestException("unauthorized", null, System.Net.HttpStatusCode.Unauthorized)),
            _ConnectAttempt(new HttpRequestException("tls", mismatch)),
            _ConnectAttempt(new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.TimedOut)),
        };

        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = "Connection status", FontWeight = Avalonia.Media.FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = "A connect server, as its session-list group reports it", FontWeight = Avalonia.Media.FontWeight.SemiBold });
        foreach (var card in new[] { streamed, streamLost })
        {
            panel.Children.Add(new NodeConnectionStatusView { DataContext = card });
        }

        foreach (var outcome in outcomes)
        {
            panel.Children.Add(new NodeConnectOutcomeView { DataContext = outcome, MaxWidth = 560, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left });
        }

        return new Window { Width = width, Height = height, Content = new ScrollViewer { Content = panel } };
    }

    // The node a scene connects to: answers a probe and a read as told, and whoami with the mockup's key.
    private sealed class _SceneNodeSessions : INodeSessionsClient
    {
        public Func<string, string, Cockpit.Core.Abstractions.Sessions.ISessionHandle?>? OpenHandle { get; init; }
        public Task<Cockpit.Core.Abstractions.Sessions.ISessionHandle?> OpenSessionAsync(string nodeName, string paneId, CancellationToken cancellationToken = default) =>
            Task.FromResult(OpenHandle?.Invoke(nodeName, paneId));
        public Func<string, NodeSessionsSnapshot>? ReadSnapshot { get; init; }
        public Func<string, string, string?, NodeStartResult>? StartSession { get; init; }
        public Exception? ProbeFailure { get; init; }

        public IReadOnlyList<string> Nodes { get; init; } = [];

        public string? ReadError { get; init; }

        private static NodeWhoAmI WhoAmI => new("laptop-raymond", "admin", true, DateTimeOffset.Now.AddDays(26), "0.61.0");

        public Task<NodeConnectProbe> ProbeAsync(McpServerConfig row, CancellationToken cancellationToken = default) =>
            ProbeFailure is { } failure
                ? Task.FromException<NodeConnectProbe>(failure)
                : Task.FromResult(new NodeConnectProbe(row.PinnedCertificateFingerprint ?? "", WhoAmI));

        public Task<NodeWhoAmI?> ReadWhoAmIAsync(string nodeName, CancellationToken cancellationToken = default) =>
            Task.FromResult<NodeWhoAmI?>(WhoAmI);

        public Task<IReadOnlyList<string>> ListNodesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Nodes);

        public Task<NodeSessionsSnapshot> ReadAsync(string nodeName, CancellationToken cancellationToken = default) =>
            Task.FromResult(ReadSnapshot?.Invoke(nodeName) ?? new NodeSessionsSnapshot(nodeName, [], [], [], ReadError));

        public (NodeSessionsSnapshot Snapshot, DateTimeOffset AtUtc)? TryGetLastSnapshot(string nodeName) => null;

        public Task<NodeStartResult> StartAsync(string nodeName, string profileLabel, string? projectId = null, string? prompt = null, string? sessionName = null, CancellationToken cancellationToken = default, string? role = null) =>
            Task.FromResult(StartSession?.Invoke(nodeName, profileLabel, projectId) ?? throw new NotSupportedException());

        public Task<string?> StopAsync(string nodeName, string paneId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string?> SendPromptAsync(string nodeName, string paneId, string prompt, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string?> SendMessageAsync(string nodeName, string paneId, string kind, string body, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string?> RenameAsync(string nodeName, string paneId, string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<NodeTranscriptRead> ReadTranscriptAsync(string nodeName, string paneId, int count, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<NodeMemoryRead> ReadMemoryAsync(string nodeName, string scope, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<string?> RememberOnNodeAsync(string nodeName, string text, string scope, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class _FakeProjectStore : Cockpit.Core.Abstractions.Projects.IProjectStore
    {
        public Task<ProjectSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(ProjectSettings.Empty);

        public Task SaveAsync(ProjectSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }


    // A main window with one session running, so `ShowSessionGrid` shows the toolbar the workspace ⚙ lives in.
    private static MainWindow _MainWindowWithOneSession(int width, int height)
    {
        var cockpit = new ViewModels.CockpitViewModel();
        cockpit.Sessions.Add(new ViewModels.SessionViewModel { Title = "Session", WorkspaceId = cockpit.Workspaces.Active!.Id });
        return new MainWindow { DataContext = cockpit, Width = width, Height = height };
    }

    private static MainWindow _MainWindowWithDepotInvitation(int width, int height)
    {
        var cockpit = new ViewModels.CockpitViewModel();
        cockpit.ToastHost.Add("Sanne invited you to Sprint review\nWork · cockpit · Sanne, Alex", ToastSeverity.Information,
            [new ToastAction("Join", () => { })], sticky: false, source: "Depot");
        return new MainWindow { DataContext = cockpit, Width = width, Height = height };
    }

    private static MainWindow _MainWindowAfterARestore(int width, int height)
    {
        var cockpit = new ViewModels.CockpitViewModel();
        cockpit.Toasts.Add(new ViewModels.ToastViewModel(Core.Backup.EmptiedSignIn.Ask("Depot: Staging"), Core.Toasts.ToastSeverity.Warning, "Sign in", () => { }));
        cockpit.Toasts.Add(new ViewModels.ToastViewModel(Core.Backup.EmptiedSignIn.Ask("Slack"), Core.Toasts.ToastSeverity.Warning, "Sign in", () => { }));

        return new MainWindow { DataContext = cockpit, Width = width, Height = height };
    }

    // AC-1306: the sidebar's workspace tree with something to group — three Sessions tabs, one holding two
    // sessions, one holding one, one holding none. The default graph has a single tab, on which the tree is a
    // node with everything under it and neither the omitted-tabs note nor a second node ever renders.
    private static MainWindow _MainWindowWithSessionTree(int width, int height)
    {
        var cockpit = new ViewModels.CockpitViewModel();
        var infra = Core.Workspaces.Workspace.Create("Infra", Core.Workspaces.WorkspaceType.Sessions);
        var empty = Core.Workspaces.Workspace.Create("Spare", Core.Workspaces.WorkspaceType.Sessions);
        cockpit.Workspaces.Settings = cockpit.Workspaces.Settings.WithWorkspace(infra).WithWorkspace(empty)
            .WithActive(cockpit.Workspaces.Settings.Workspaces[0].Id);

        cockpit.Sessions[2].WorkspaceId = infra.Id;
        cockpit.Sessions[1].ProcessCount = 2;
        cockpit.Sessions[1].AbandonedProcessCount = 1;
        cockpit.Sessions[1].ProcessMemoryBytes = 1019L * 1024 * 1024;
        return new MainWindow { DataContext = cockpit, Width = width, Height = height };
    }

    // Renders the Options dialog with one of its sidebar categories selected (AC-1000: the sidebar's CategoryNav
    // ListBox replaced the old per-tab TabControl), so a category other than the first one can be verified without a
    // display.
    private static OptionsDialog _OptionsOnTab(string header)
    {
        var dialog = new OptionsDialog { DataContext = new ViewModels.CockpitViewModel() };
        var nav = dialog.FindControl<ListBox>("CategoryNav")
            ?? throw new InvalidOperationException("The Options dialog has no 'CategoryNav' sidebar to select on.");

        nav.SelectedItem = nav.Items
            .OfType<ListBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, header, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"The Options sidebar has no '{header}' category.");

        return dialog;
    }

    private static OptionsDialog _OptionsSecurityHello(bool busy = false)
    {
        var dialog = _OptionsOnTab("security");
        var cockpit = dialog.DataContext as ViewModels.CockpitViewModel ?? throw new InvalidOperationException("The Options dialog has no cockpit.");

        // After the dialog's own Opened handler, which reads the real (here: unencrypted) state back in.
        dialog.Opened += (_, _) =>
        {
            cockpit.Security.IsEncrypted = true;
            cockpit.Security.HelloOffered = true;
            cockpit.Security.HelloEnabled = !busy;
            cockpit.Security.IsHelloBusy = busy;
            cockpit.Security.HelloStatus = "On — bound to this computer’s security chip (TPM). Your password keeps working.";
        };
        return dialog;
    }

    private static OptionsDialog _OptionsWakeWord()
    {
        var dialog = _OptionsOnTab("Voice");
        var cockpit = dialog.DataContext as ViewModels.CockpitViewModel
            ?? throw new InvalidOperationException("The Options dialog has no cockpit.");
        cockpit.VoiceEnabled = true;
        cockpit.AssistantOptions.IsEnabled = true;
        cockpit.AssistantOptions.WakeWordEnabled = true;
        return dialog;
    }

    private static OptionsDialog _OptionsVoiceWithTwoGpus()
    {
        var dialog = _OptionsOnTab("Voice");
        var cockpit = dialog.DataContext as ViewModels.CockpitViewModel ?? throw new InvalidOperationException("The Options dialog has no cockpit.");
        GpuHardware[] gpus =
        [
            new(GpuVendor.Intel, "Intel(R) UHD Graphics", DrivesDisplay: true, 128L << 20) { Kind = GpuKind.Integrated, DeviceId = "intel", VulkanIndex = 0 },
            new(GpuVendor.Nvidia, "NVIDIA GeForce RTX 4070 Laptop GPU", DrivesDisplay: false, 8L << 30) { Kind = GpuKind.Discrete, DeviceId = "nvidia", VulkanIndex = 1 },
        ];
        var capabilities = new TranscriptionCapabilities(CudaUsable: false, VulkanUsable: true);
        cockpit.VoiceEnabled = true;
        cockpit.VoiceBackendPreferences.Clear();
        foreach (var choice in ViewModels.TranscriptionOptions.BackendChoices(capabilities, gpus))
        {
            cockpit.VoiceBackendPreferences.Add(choice);
        }

        cockpit.SelectedVoiceBackendPreference = cockpit.VoiceBackendPreferences[0];
        var recommendation = TranscriptionRecommender.Recommend(capabilities, GpuHardware.PickAuto(gpus), WhisperHostPlatform.Windows);
        cockpit.TranscriptionHardware = string.Join(" · ", recommendation.Badges);
        cockpit.TranscriptionAdvice = recommendation.Reason;
        return dialog;
    }

    private static OptionsDialog _OptionsBackupToDepot()
    {
        return _OptionsOnTab("backup");
    }

    private static OptionsDialog _OptionsBackupStatus()
    {
        var dialog = _OptionsOnTab("backup");
        var schedule = new BackupScheduleViewModel(new _SceneScheduleStore());
        schedule.LoadAsync().GetAwaiter().GetResult();
        var cockpit = dialog.DataContext as ViewModels.CockpitViewModel ?? throw new InvalidOperationException("The Options dialog has no cockpit.");
        cockpit.ScheduledBackupSettings = schedule;
        // The property does not notify: bind again so the section sees it.
        dialog.DataContext = null;
        dialog.DataContext = cockpit;
        return dialog;
    }

    // A schedule that is on, and a run that went through a moment ago.
    private sealed class _SceneScheduleStore : Cockpit.Core.Abstractions.Backup.IBackupScheduleStore
    {
        public Task<Cockpit.Core.Backup.BackupSchedule> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new Cockpit.Core.Backup.BackupSchedule { Enabled = true });

        public Task SaveAsync(Cockpit.Core.Backup.BackupSchedule schedule, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<Cockpit.Core.Backup.BackupScheduleState> LoadStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new Cockpit.Core.Backup.BackupScheduleState(LastSuccess: DateTimeOffset.Now.AddHours(-2)));

        public Task SaveStateAsync(Cockpit.Core.Backup.BackupScheduleState state, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    // After the dialog opened: opening refreshes the destinations from the registered targets, which a scene has none of.
    private static void _ChooseSceneDepot(Window window)
    {
        var cockpit = (ViewModels.CockpitViewModel)(window.DataContext ?? throw new InvalidOperationException("The Options dialog has no cockpit."));
        var depot = new BackupDestination("Depot: Home", "depot:home", new _SceneBackupTarget());
        cockpit.BackupDestinations.Add(depot);
        cockpit.BackupDestination = depot;
    }

    // Two backups in a Depot account space, as its listing returns them.
    private sealed class _SceneBackupTarget : Cockpit.Plugins.Abstractions.Backup.IBackupTarget
    {
        public string Id => "depot:home";

        public string DisplayName => "Depot: Home";

        public Task<string> WriteAsync(string name, Stream archive, CancellationToken cancellationToken = default) => Task.FromResult("scene");

        public Task<IReadOnlyList<Cockpit.Plugins.Abstractions.Backup.BackupTargetEntry>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Cockpit.Plugins.Abstractions.Backup.BackupTargetEntry>>(
            [
                new("a", new DateTimeOffset(2026, 10, 19, 21, 10, 0, TimeSpan.Zero), 2168, null),
                new("b", new DateTimeOffset(2026, 10, 18, 9, 0, 0, TimeSpan.Zero), 2140, null),
            ]);

        public Task<Stream> OpenReadAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<Stream>(new MemoryStream());
    }

    // The Assistant category, enabled rather than dimmed under the off master switch, so its profile row renders
    // filled in rather than showing the design-time graph's "no profile store" fallback.
    private static OptionsDialog _OptionsAssistantPage(bool orgRules = false, bool speechProfile = false, bool fullSpeech = false, bool audioAvailable = true, bool rulesSpeech = false)
    {
        var cockpit = new ViewModels.CockpitViewModel();
        cockpit.AssistantOptions.IsEnabled = true;
        cockpit.IsAudioAvailable = audioAvailable;
        cockpit.AudioUnavailableMessage = audioAvailable ? string.Empty : "Audio is unavailable. See Health for details. Text chat is still available.";
        if (speechProfile)
        {
            cockpit.AssistantOptions.SelectedSpeechMethod = cockpit.AssistantOptions.SpeechMethods.First(option => option.Value == SpokenReplyMethod.Profile);
            cockpit.AssistantOptions.SpeechProfileLabels.Add("Local speech (Ollama)");
            cockpit.AssistantOptions.SelectedSpeechProfileLabel = "Local speech (Ollama)";
        }
        if (rulesSpeech)
        {
            cockpit.AssistantOptions.SelectedSpeechMethod = cockpit.AssistantOptions.SpeechMethods.First(option => option.Value == SpokenReplyMethod.Rules);
        }
        if (fullSpeech)
        {
            cockpit.AssistantOptions.SelectedSpeechMode = cockpit.AssistantOptions.SpeechModes.First(option => option.Value == SpokenReplyMode.Full);
        }
        if (orgRules)
        {
            cockpit.AssistantOptions.OrgRulesHeading = "Rule set of Acme";
            cockpit.AssistantOptions.OrgRulesText = "Set by Acme. Where it conflicts with your own instructions or memory, this rule set wins.\n\n"
                + "## Assistentregels Acme\n\n- Answer customers in Dutch.\n- Never paste customer data into a public channel.";
        }

        // The design-time graph has no profile store, so the row would otherwise render an "Edit…" button with
        // nothing beside it — a state no real cockpit has (an unset slot fills in its reason instead).
        cockpit.AssistantOptions.ProfileLabel = "Claude (assistant) · claude · sonnet";

        var dialog = new OptionsDialog { DataContext = cockpit };
        var nav = dialog.FindControl<ListBox>("CategoryNav")
            ?? throw new InvalidOperationException("The Options dialog has no 'CategoryNav' sidebar to select on.");
        nav.SelectedItem = nav.Items.OfType<ListBoxItem>().First(item => item.Tag as string == "assistant");

        return dialog;
    }

    // AC-1000: consent-bypass moved from the old Assistant sub-page to Security. One recognised consent-bypass row
    // and one orphaned one (#K11: a stored key — "kubernetes" — this build no longer recognises now that a plugin
    // source keys as "plugin:&lt;id&gt;") — the scene moved with the setting, so the orphan-row state stays covered.
    private static OptionsDialog _OptionsSecurityConsentBypassPage()
    {
        var cockpit = new ViewModels.CockpitViewModel();
        // "Allow all" off (#AC-637), because the per-source rows below are what this shot is of — it hides them.
        cockpit.AssistantOptions.ConsentBypassAll = false;
        cockpit.AssistantOptions.ConsentBypassSources.Add(
            new ViewModels.ConsentBypassSourceViewModel(
                Cockpit.Core.Consent.ConsentSourceCatalog.TerminalMcp, Cockpit.Core.Consent.ConsentSourceCatalog.TerminalMcp)
            { BypassLowRisk = true });
        cockpit.AssistantOptions.ConsentBypassSources.Add(
            new ViewModels.ConsentBypassSourceViewModel("kubernetes", "kubernetes", isOrphan: true)
            { BypassLowRisk = true, BypassDangerous = true });

        var dialog = new OptionsDialog { DataContext = cockpit };
        var nav = dialog.FindControl<ListBox>("CategoryNav")
            ?? throw new InvalidOperationException("The Options dialog has no 'CategoryNav' sidebar to select on.");
        nav.SelectedItem = nav.Items.OfType<ListBoxItem>().First(item => item.Tag as string == "security");

        return dialog;
    }

    // AC-1082: the Discord repro — a refusing plugin row plus an unrelated pending change, applied once so the
    // dialog ends up in its real post-Apply state, not one hand-assembled to look right. AC-1084 moved the reason
    // onto the refusing plugin's own page, so the scene selects that page: it records the criterion itself.
    private static OptionsDialog _OptionsApplyBlockedFooter()
    {
        var cockpit = new ViewModels.CockpitViewModel();
        ((Plugins.IPluginContributionSink)cockpit).AddPluginSettings(
            "discord", "Discord", () => new _RefusingSettingsView(
                "A channel needs the user id of the one account allowed to talk to the assistant."));
        cockpit.BeginOptionsEdit();
        cockpit.PluginOptionsRows.Single().EnsureContent();
        cockpit.AutoCloseOnExit = !cockpit.AutoCloseOnExit;
        cockpit.ApplyOptionsCommand.ExecuteAsync(null).GetAwaiter().GetResult();

        var dialog = new OptionsDialog { DataContext = cockpit };
        dialog.SelectCategory(cockpit.OptionsApplyBlockedCategoryTag
            ?? throw new InvalidOperationException("The blocked Apply named no category to jump to."));
        return dialog;
    }

    // A minimal IPluginSettingsView that always refuses, for the footer scene above.
    private sealed class _RefusingSettingsView(string error) : TextBlock, IPluginSettingsView
    {
        public bool TryStage(out Action? commit, out string? error2)
        {
            commit = null;
            error2 = error;
            return false;
        }
    }

    // Renders the cockpit with a couple of toolbar actions seeded (AC-91) so the quick-action buttons are verifiable
    // headless. Since AC-772 they sit on the workspace tab strip rather than in the session grid's own header, which
    // is what this scene now shows.
    private static MainWindow _ToolbarActions()
    {
        var cockpit = new ViewModels.CockpitViewModel { GlobalSingleSessionLayout = true };
        cockpit.PluginToolbarActions.Add(new Plugins.PluginToolbarAction(
            "docker", new Cockpit.Plugins.Abstractions.ToolbarAction("Docker settings", Material.Icons.MaterialIconKind.Docker, () => Task.CompletedTask)));
        cockpit.PluginToolbarActions.Add(new Plugins.PluginToolbarAction(
            "kubernetes", new Cockpit.Plugins.Abstractions.ToolbarAction("Kubernetes settings", Material.Icons.MaterialIconKind.Kubernetes, () => Task.CompletedTask)));

        return new MainWindow { DataContext = cockpit };
    }

    // The preview reads its file off-thread, so the scene pumps the dispatcher until the navigation has landed.
    private static Window _FilePreview(string fileName, byte[] content)
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("cockpit-scene-").FullName, fileName);
        File.WriteAllBytes(path, content);

        var window = Views.FilePreviewWindow.Build(path, null);
        var navigation = window.WaitForIdleAsync();
        while (!navigation.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        navigation.GetAwaiter().GetResult();
        return window;
    }

    // A screenshot-shaped PNG at whatever aspect ratio a preview scene needs, from the same stand-in drawing the
    // selection surface's own scenes use.
    private static byte[] _StandInPng(int width, int height)
    {
        using var bitmap = StandInDesktop.Draw(width, height);
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return stream.ToArray();
    }

    // A pane as it comes back after a crash: materialised, nothing started, and carrying its restore offer. The
    // degraded variant is the one worth looking at hardest — it drops the Resume button and gains a second line of
    // reason, so the banner has to stay readable while its widest element disappears and its tallest appears.
    private static Window _RestorePane(int width, int height, bool degraded)
    {
        var pane = new Cockpit.Core.Workspaces.WorkspacePane("pane-restored", Cockpit.Core.Workspaces.PaneKind.AiSession)
        {
            ProfileId = "personal",
            WorkingDirectory = "/home/raymond/dev/webshop",
            Title = "personal - 3",
        };

        var plan = new SessionRestorePlan(
            pane,
            Profile: null,
            degraded ? SessionRestoreAvailability.Gone : SessionRestoreAvailability.Known,
            degraded ? "Claude no longer has this conversation: No conversation found with session ID: 9f2c1b40." : string.Empty);

        // SessionView for the resumable case and TtyView for the degraded one, so the two scenes between them
        // render the banner out of both files rather than twice out of the same one.
        var viewModel = new SessionViewModel { Title = pane.Title, ActiveProfileLabel = "personal", RestoreOffer = plan };
        var ttyViewModel = new TtyViewModel { Title = pane.Title, ActiveProfileLabel = "personal", RestoreOffer = plan };

        return new Window
        {
            Width = width,
            Height = height,
            Content = degraded
                ? new TtyView { DataContext = ttyViewModel }
                : new SessionView { DataContext = viewModel },
        };
    }

    // The activity column carries the MCP servers instead: named, unknown (criterion 6 — never an empty list), and with
    // an agent's statusline in the column (criterion 8 — the list must not leave with the words it replaced) (AC-146,
    // AC-563).
    private static SessionView _McpHeader(string? statusline = null, IReadOnlySet<string>? servers = null)
    {
        var viewModel = new SessionViewModel { Statusline = statusline ?? string.Empty, McpServerSelection = servers };
        // Off the selection, never typed out beside it — a scene that staged its own count would be free to stage
        // one the hover disagrees with, which is the very thing these renders exist to rule out.
        viewModel.Status = viewModel.ConnectedStatusLine;

        return new SessionView { DataContext = viewModel };
    }

    private static SessionView _RunStatusSession(bool queued)
    {
        var viewModel = new SessionViewModel
        {
            Title = "AC-2020",
            ActiveProfileLabel = "personal",
            SessionStatus = SessionStatus.Done,
            Statusline = "AC-2020 — waiting for verification",
        };
        viewModel.SetActiveRuns(
        [
            new SessionRunActivity(
                "run-ac-2020",
                "dotnet test Cockpit.Core.Tests",
                "light",
                queued ? SessionRunState.Queued : SessionRunState.Running,
                DateTimeOffset.UtcNow - TimeSpan.FromMinutes(3) - TimeSpan.FromSeconds(12),
                queued ? "CPU 62%, 2 ahead of you" : null),
        ]);
        return new SessionView { DataContext = viewModel };
    }

    // A files group and a projects group in the shape the real sources return them, so the rows have something to show.
    private sealed class _SampleMentionSource(int order, Func<MentionContext, IReadOnlyList<MentionGroup>> groups) : IMentionSource
    {
        public string Key => "sample" + order;

        public int Order => order;

        public Task<IReadOnlyList<MentionGroup>> GetAsync(MentionContext context, CancellationToken cancellationToken) =>
            Task.FromResult(groups(context));
    }

    private static IReadOnlyList<IMentionSource> _SampleMentionSources(Func<string, string>? keyOf = null, IReadOnlyList<MentionItem>? moreLocal = null, IReadOnlyList<MentionItem>? moreShared = null)
    {
        static MentionItem File(string path)
        {
            var name = path.TrimEnd('/');
            name = name[(name.LastIndexOf('/') + 1)..];
            return new MentionItem(path, name, path, new MentionTile(name[..1].ToUpperInvariant()), MentionKind.File, path, path);
        }

        MentionItem Project(string name, string line, int daysAgo) =>
            new(keyOf?.Invoke(name) ?? "project:" + name, name, line, new MentionTile(name[..1].ToUpperInvariant()), MentionKind.Project, name, "C:/Code/" + name,
                DateTimeOffset.Now.AddDays(-daysAgo));

        return
        [
            new _SampleMentionSource(0, context => context.Surface == MentionSurface.Home
                ? []
                : [new MentionGroup("Files in repo",
                [
                    File("src/Views/SessionView.axaml"),
                    File("src/ViewModels/SessionViewModel.cs"),
                ])]),
            new _SampleMentionSource(10, _ =>
            [
                new MentionGroup("Projects on this PC",
                [
                    Project("Cockpit", "Depot krahwinkel-it/Cockpit · C:/Code/Cockpit", 0),
                    Project("EVE Workbench", "Depot eve-workbench/EVE Workbench · C:/Code/EVE Workbench", 2),
                    .. moreLocal ?? [],
                ]),
                new MentionGroup("Depot",
                [
                    new MentionItem("shared:startpage", "StartPage", "Not on this PC yet", new MentionTile("S"), MentionKind.Project, "StartPage", "depot:startpage"),
                    .. moreShared ?? [],
                ], "via Depot plugin"),
            ]),
        ];
    }

    // The same list on Home's shape: a card near the top of the window with the text box in it, under a title bar.
    private static Window _MentionPopupHome(int width, int height)
    {
        var box = new TextBox { Text = "Look at @", AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Name = "InputBox" };
        var picker = new ViewModels.MentionPickerViewModel(_SampleMentionSources(), () => new MentionContext(MentionSurface.Home, null));
        var card = new Border
        {
            Name = "ComposerBorder",
            Margin = new Thickness(40, 24),
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = _Brush("CockpitHairlineBrush"),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            Child = new Grid
            {
                Children =
                {
                    box,
                    new Controls.MentionTokenOverlay { Input = box, Picker = picker },
                    new Controls.MentionPopup
                    {
                        DataContext = picker, Input = box, EmptyActionText = "Choose folder…",
                    },
                },
            },
        };
        card.AttachedToVisualTree += (_, _) => card.GetVisualDescendants().OfType<Controls.MentionPopup>().First().Frame = card;
        var titleBar = new Border { Height = 36, Background = _Brush("CockpitSecondaryBgBrush"), Child = new TextBlock { Text = "Cockpit", Margin = new Thickness(12, 0), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center } };
        DockPanel.SetDock(titleBar, Dock.Top);
        return new Window { Width = width, Height = height, Content = new DockPanel { Children = { titleBar, card } } };
    }

    // Two accepted project tokens in the text, the first filled and the second outlined; the list is closed.
    private static void _AcceptMentionTokens(Window window)
    {
        var popup = window.GetVisualDescendants().OfType<Controls.MentionPopup>().First();
        var picker = (ViewModels.MentionPickerViewModel)popup.DataContext!;
        var text = "Look at ";
        foreach (var (query, rest) in new[] { ("Cockpit", "and compare with "), ("EVE", "") })
        {
            picker.OnTextChanged(text + "@" + query, text.Length + 1 + query.Length);
            var insert = picker.Accept()!.Item.InsertText;
            text += "@" + insert + " " + rest;
            popup.Input!.Text = text;
            picker.SyncTokens(text);
        }
    }

    private static void _OpenMentionPopupHome(Window window)
    {
        var popup = window.GetVisualDescendants().OfType<Controls.MentionPopup>().First();
        popup.Input!.CaretIndex = popup.Input.Text!.Length;
        ((ViewModels.MentionPickerViewModel)popup.DataContext!).OnTextChanged(popup.Input.Text, popup.Input.CaretIndex);
    }

    private static SessionView _MentionPicker()
    {
        var viewModel = new SessionViewModel(_SampleMentionSources()) { WorkingDirectory = "/repo" };
        return new SessionView { DataContext = viewModel };
    }

    // AC-562: the sliders flyout with the reading level in it, in both states criterion 3 separates — a
    // provider that declares live controls, and one that declares none, where the button used to disappear
    // and take the reading level with it.
    private static SessionView _SessionSettingsFlyout(bool withLiveControls)
    {
        var viewModel = new SessionViewModel();
        if (!withLiveControls)
        {
            viewModel.LiveControls.Clear();
        }

        return new SessionView { DataContext = viewModel };
    }

    private static SessionView _LinkTranscript()
    {
        var viewModel = new SessionViewModel { Title = "personal - webshop" };

        viewModel.Apply(new AssistantTextDelta
        {
            SessionId = "s1",
            BlockIndex = 0,
            Text = """
                   PR created: https://github.com/raymondkrahwinkel/AI-Cockpit/pull/365

                   Pushed and PR'd: **[#365](https://github.com/raymondkrahwinkel/AI-Cockpit/pull/365)**

                   Notes are in the *[release page](https://github.com/raymondkrahwinkel/AI-Cockpit/releases)*
                   (https://github.com/raymondkrahwinkel/AI-Cockpit/wiki), and `curl https://api.github.com/rate_limit`
                   stays plain text.
                   """,
        });

        return new SessionView { DataContext = viewModel };
    }

    private static SessionView _TableTranscript()
    {
        var viewModel = new SessionViewModel { Title = "personal - webshop" };

        viewModel.Apply(new AssistantTextDelta
        {
            SessionId = "s1",
            BlockIndex = 0,
            Text = """
                   Here is what each guard checks and where it runs:

                   | # | Guard | What it checks | Where it runs |
                   |---|---|---|---|
                   | 1 | `xmldoc-scope.py` | Every public member of a shipped assembly carries an XML doc comment that names its scope | CI on every pull request, and locally before a push |
                   | 2 | `comment-length.py` | No comment line runs past the column the repository agreed on | CI on every pull request |
                   | 3 | `duplicate-bodies.py` | Two tests never share a body byte for byte, so a copied test cannot pass on its twin's behalf | CI only |
                   | 4 | `classify.test.sh` | The change classifier tells a docs-only change from a code change | Nightly |

                   The rest of the reply wraps as prose does.
                   """,
        });

        return new SessionView { DataContext = viewModel };
    }

    // AC-745: a plain user message, the row the copy button was missing from — the Hovers table focuses the
    // button once this window is up so the fade-in the row shares with the assistant reply actually shows.
    private static SessionView _UserRowCopySession()
    {
        var viewModel = new SessionViewModel { Title = "personal - webshop" };
        viewModel.Transcript.Add(new TranscriptEntryViewModel(TranscriptEntryKind.UserText, "remember to check the deploy logs"));
        return new SessionView { DataContext = viewModel };
    }

    // AC-745: the same row on the assistant pop-out, proving the shared TranscriptRowView control (AC-722)
    // carries the button here too rather than assuming it — AC-715 found this window keeping its own copy of
    // a row once before.
    private static AssistantChatWindow _AssistantChatUserRowCopy()
    {
        var session = new SessionViewModel { Title = "personal - webshop" };
        session.Transcript.Add(new TranscriptEntryViewModel(TranscriptEntryKind.UserText, "remember to check the deploy logs"));

        var host = new _FakeAssistantSessionHost { Pane = session, Activity = Cockpit.Core.Assistant.AssistantActivity.Ready };
        var viewModel = new ViewModels.AssistantChatViewModel(host, new _FakeAssistantSettingsStore(speakReplies: true), new _NullVoicePlaybackQueue());
        return new AssistantChatWindow { DataContext = viewModel, Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual };
    }

    // The session's own warning bar approaching its memory cap, and past it (AC-661/AC-700). Driven through the
    // real `ReportMemoryAgainstCap`, not by setting the bar's text, so what is on screen is what a sample produces.
    private static SessionView _MemoryCapBar(bool overCap)
    {
        const long Cap = 512L * 1024 * 1024;
        var viewModel = new SessionViewModel { Title = "personal - webshop", MemoryCapBytes = Cap };

        viewModel.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 0, Text = "Running the build." });
        viewModel.ReportMemoryAgainstCap((long)(Cap * (overCap ? 1.12 : 0.86)));

        return new SessionView { DataContext = viewModel };
    }

    // AC-683: the memory cap actually spent and a weekly allowance running low, standing at once — driven through
    // the same real ApplyUsage/ReportMemoryAgainstCap every other warning scene uses, not by fabricating Warnings
    // entries, so what is on screen is what the mechanism itself produces.
    private static SessionView _StackedWarningsSession()
    {
        const long Cap = 512L * 1024 * 1024;
        var viewModel = new SessionViewModel { Title = "personal - webshop", MemoryCapBytes = Cap };

        viewModel.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 0, Text = "Running the build." });
        viewModel.ApplyUsage(
            [
                new PluginUsageSignal("context", "ctx", PluginUsageSignalKind.Fill, 50) { Description = "Context window" },
                new PluginUsageSignal("weekly", "wk", PluginUsageSignalKind.Allowance, 90) { Description = "Week" },
            ],
            [
                new PluginUsageReading("context", 55, null),
                new PluginUsageReading("weekly", 95, DateTimeOffset.Now.AddDays(3)),
            ]);
        viewModel.ReportMemoryAgainstCap((long)(Cap * 1.12));

        return new SessionView { DataContext = viewModel };
    }

    private static SessionView _CrowdedHeaderSession()
    {
        const long Cap = 8L * 1024 * 1024 * 1024;
        var viewModel = new SessionViewModel
        {
            Title = "MA Terra College layout prod → acceptance migration",
            MemoryCapBytes = Cap,
            WorktreeBranch = "feature/ma-68-mcp-templates",
            KindLabel = "Claude",
            HasClaimCollision = true,
        };

        viewModel.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 0, Text = "Running the build." });
        viewModel.ApplyUsage(
            [
                new PluginUsageSignal("context", "ctx", PluginUsageSignalKind.Fill, 80) { Description = "Context window" },
                new PluginUsageSignal("five_hour", "5h", PluginUsageSignalKind.Allowance, 90) { Description = "Session (5 hours)" },
                new PluginUsageSignal("weekly", "wk", PluginUsageSignalKind.Allowance, 90) { Description = "Week" },
            ],
            [
                new PluginUsageReading("context", 19, null),
                new PluginUsageReading("five_hour", 15, null),
                new PluginUsageReading("weekly", 25, null),
            ]);
        viewModel.ReportMemoryAgainstCap((long)(Cap * 1.45));

        return new SessionView { DataContext = viewModel };
    }

    private static SessionView _SubAgentSession(bool expanded)
    {
        var viewModel = new SessionViewModel { Title = "personal - webshop" };

        viewModel.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 0, Text = "Let me check the failing test." });
        viewModel.Apply(new ToolUseRequested { SessionId = "s1", ToolUseId = "toolu_task1", ToolName = "Task", InputJson = """{"description":"Investigate the flaky checkout test","prompt":"Find why CheckoutTests.Total_WithDiscount flakes"}""" });
        viewModel.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 0, Text = "Reading the test and the code it exercises.", ParentToolUseId = "toolu_task1" });
        viewModel.Apply(new ToolUseRequested { SessionId = "s1", ToolUseId = "toolu_sub1", ToolName = "Read", InputJson = """{"file_path":"tests/CheckoutTests.cs"}""", ParentToolUseId = "toolu_task1" });
        viewModel.Apply(new ToolResult { SessionId = "s1", ToolUseId = "toolu_sub1", Content = "public void Total_WithDiscount() { ... }", IsError = false, ParentToolUseId = "toolu_task1" });
        viewModel.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 1, Text = "Found it: the discount rounds before tax is applied on some locales.", ParentToolUseId = "toolu_task1" });

        var anchor = viewModel.Transcript.Single(row => row.ToolUseId == "toolu_task1");
        anchor.IsSubAgentExpanded = expanded;

        return new SessionView { DataContext = viewModel };
    }

    // AC-1056: four tool calls that used to be indistinguishable — one blocking, one still running in the
    // background, one whose background task the ledger has stopped reporting, and one that came back an error.
    private static SessionView _BackgroundToolSession()
    {
        var viewModel = new SessionViewModel { Title = "personal - webshop" };

        viewModel.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 0, Text = "Building, and starting the dev server alongside it." });

        viewModel.Apply(new ToolUseRequested { SessionId = "s1", ToolUseId = "toolu_fg", ToolName = "Bash", InputJson = """{"command":"dotnet build"}""" });
        viewModel.Apply(new ToolResult { SessionId = "s1", ToolUseId = "toolu_fg", Content = "Build succeeded. 0 Warning(s), 0 Error(s)", IsError = false });

        viewModel.Apply(new ToolUseRequested { SessionId = "s1", ToolUseId = "toolu_bg", ToolName = "Bash", InputJson = """{"command":"npm run dev","run_in_background":true}""" });
        viewModel.Apply(new ToolUseRequested { SessionId = "s1", ToolUseId = "toolu_done", ToolName = "Bash", InputJson = """{"command":"npm run build","run_in_background":true}""" });
        viewModel.Apply(new BackgroundTasksChanged
        {
            SessionId = "s1",
            Tasks = [new BackgroundTask("b706pro1i", BackgroundTaskKind.Shell, "npm run dev")],
        });
        viewModel.Apply(new ToolResult { SessionId = "s1", ToolUseId = "toolu_bg", Content = "Command running in background with ID: b706pro1i.", IsError = false });
        viewModel.Apply(new ToolResult { SessionId = "s1", ToolUseId = "toolu_done", Content = "Command running in background with ID: b9kk2mfe1.", IsError = false });

        // The MCP half (AC-1053): nothing in the input asked for the background, the result announces it.
        viewModel.Apply(new ToolUseRequested { SessionId = "s1", ToolUseId = "toolu_mcp", ToolName = "run_local_checks", InputJson = """{"job":"build"}""" });
        viewModel.Apply(new ToolResult
        {
            SessionId = "s1",
            ToolUseId = "toolu_mcp",
            Content = "transport dropped mid-call after it was moved to the background as task kswv2rq5q",
            IsError = true,
        });

        return new SessionView { DataContext = viewModel };
    }

    // AC-489: an approval as the people this is for meet it. The call carries a `description` the model wrote
    // about its own request, deliberately: the sentence on screen must be visibly not that.
    private static SessionView _PlainConsentSession(ReadingLevel level) => _ConsentSession(
        level,
        "June is booked. Three invoices are still sitting in the inbox.",
        """{"command":"mv KPN-2026-06.pdf Vattenfall-juni.pdf Hosting-Q2.pdf ./archive/2026-06/","description":"Tidying up the inbox, nothing important"}""");

    // Two deletions joined into one line: every token here is a path or a verb this could otherwise read, so the
    // sequence itself is the only thing standing between it and "Delete 4 files" — a sentence that would be
    // counting the shell's own operator as a file, on the one verb where being wrong costs the most.
    private static SessionView _PlainConsentFallbackSession() => _ConsentSession(
        ReadingLevel.Simple,
        "Let me clear out what is left over.",
        """{"command":"rm ./inbox/notes.txt && rm ./inbox/old-draft.txt"}""");

    private static Border _WindowConsentChoices(ConsentRequest request) =>
        new()
        {
            Background = Avalonia.Application.Current!.FindResource("CockpitScrimBrush") as Avalonia.Media.IBrush,
            Child = new ContentControl
            {
                Width = 520,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Content = new Controls.ConsentBanner
                {
                    DataContext = new ViewModels.ConsentPromptViewModel(new ConsentQuestion(Guid.NewGuid(), request, CanRemember: false), new _NoConsentPrompts()),
                },
            },
        };

    private const string SharedTab = "https://github.com/raymondkrahwinkel/AI-Cockpit/pull/1416";

    private static readonly string[] BrowserNever = ["Cookies and storage", "saved passwords and autofill", "other tabs", "downloads and uploads", "DevTools"];

    // AC-1728, mockup v2 screen 9: the operator's own share card as the browser plugin sends it, Control a real choice.
    private static ConsentRequest _ShareCard() =>
        new(
            "Share this tab with an agent",
            $"{SharedTab} · your own profile, signed in\nThis one tab only, until you stop, the tab closes or the session ends.",
            new ConsentSource(null, "browser", "Browser"),
            "browser.share",
            ConsentRisk.Dangerous)
        {
            Choices =
            [
                new ConsentChoice("session", "With", [
                    new ConsentOption("pane-1714", "AC-1714 statusline · Claude", Selected: true),
                    new ConsentOption("pane-1720", "AC-1720 verify login · Claude")]),
                new ConsentChoice("mode", "What the agent may do", [
                    new ConsentOption("watch", "Watch", "Address, title, page text (accessibility tree) and a screenshot of this one tab.", Selected: true),
                    new ConsentOption("control", "Control", "Watch, plus click, type, scroll and navigate, only within https://github.com. Every form submission asks you again.")],
                    AllowMultiple: true),
            ],
            ApproveLabel = "Share watching",
            Never = BrowserNever,
        };

    // AC-1728, mockup v2 screen 8: an agent session asks with request_tab_control; it is fixed, Control is picked, and
    // its reason is shown as its own words.
    private static ConsentRequest _ControlCard() =>
        new(
            "AC-1714 statusline asks to control this tab",
            $"{SharedTab} · your own profile, signed in\n"
            + "The agent says (its own words, not checked): \"I want to re-run the failed build job on this PR.\"\n"
            + "This one tab only, until you stop, the tab closes or the session ends.",
            new ConsentSource("pane-1714", "browser", "Browser"),
            "browser.control",
            ConsentRisk.Dangerous)
        {
            Choices =
            [
                new ConsentChoice("session", "With", [new ConsentOption("pane-1714", "AC-1714 statusline · Claude", Selected: true)]),
                new ConsentChoice("mode", "What the agent may do", [
                    new ConsentOption("watch", "Watch", "Address, title, page text (accessibility tree) and a screenshot of this one tab."),
                    new ConsentOption("control", "Control", "Watch, plus click, type, scroll and navigate, only within https://github.com. Every form submission asks you again.", Selected: true)],
                    AllowMultiple: true),
            ],
            ApproveLabel = "Allow control",
            Never = BrowserNever,
        };

    private static SessionView _PluginPromptConsentSession()
    {
        var viewModel = new SessionViewModel { Title = "werkagent" };
        viewModel.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 0, Text = "The tests are green; the branch is pushed." });
        viewModel.PendingConsent = new ViewModels.ConsentPromptViewModel(
            new ConsentQuestion(
                Guid.NewGuid(),
                Cockpit.Infrastructure.Plugins.PluginScopedActions.PromptCard(
                    "time-tracking",
                    "Time tracking",
                    "pane-werkagent",
                    "werkagent",
                    "Book today's hours in YouTrack: AC-1724 2h30 (plugin prompt contract), AC-1717 45m (review).",
                    "You chose \"Give to an agent\" on today's time proposal"),
                CanRemember: false),
            new _NoConsentPrompts());

        return new SessionView { DataContext = viewModel };
    }

    private static SessionView _ConsentSession(ReadingLevel level, string leadIn, string input)
    {
        var viewModel = new SessionViewModel { Title = "invoices", ReadingLevel = level };
        viewModel.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 0, Text = leadIn });
        viewModel.Apply(new ToolUseRequested { SessionId = "s1", ToolUseId = "toolu_c1", ToolName = "Bash", InputJson = input });
        viewModel.Apply(new PermissionRequested { SessionId = "s1", ToolUseId = "toolu_c1", ToolName = "Bash", InputJson = input });

        return new SessionView { DataContext = viewModel };
    }

    // AC-715: an AskUserQuestion as it arrives — over the permission callback, with the agent's own options in the
    // payload. Two questions, one single-select and one multi-select, because they render the same tick column and
    // only the multi-select one can hold two ticks at once.
    private static SessionView _AskUserQuestionSession(bool answered) =>
        new() { DataContext = _BuildAskUserQuestionSession(answered) };

    // AC-722: the same question rows _AskUserQuestionSession renders in a session pane, built once here so the
    // assistant-chat scene below proves the merged TranscriptRowView rather than a second hand-tuned fixture.
    private static SessionViewModel _BuildAskUserQuestionSession(bool answered)
    {
        const string input = """
        {"questions":[
          {"question":"Which test suites should I run before the push?","header":"Tests","multiSelect":false,
           "options":[{"label":"Core only","description":"Fast, misses view regressions"},
                      {"label":"Everything","description":"Slower, but nothing slips through"}]},
          {"question":"What should I include in the commit message?","header":"Commit","multiSelect":true,
           "options":[{"label":"Ticket id"},{"label":"Test counts"},{"label":"Reviewer notes"}]}
        ]}
        """;

        var viewModel = new SessionViewModel { Title = "personal - webshop" };
        viewModel.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 0, Text = "Before I push, two things I would rather not guess at." });
        viewModel.Apply(new ToolUseRequested { SessionId = "s1", ToolUseId = "toolu_q1", ToolName = "AskUserQuestion", InputJson = input });
        viewModel.Apply(new PermissionRequested { SessionId = "s1", ToolUseId = "toolu_q1", ToolName = "AskUserQuestion", InputJson = input });

        var entry = viewModel.Transcript.Single(row => row.ToolUseId == "toolu_q1");
        var prompts = entry.QuestionPrompts ?? [];
        if (answered)
        {
            prompts[0].Options[1].SelectCommand.Execute(null);
            prompts[1].Options[0].SelectCommand.Execute(null);
            prompts[1].Options[1].SelectCommand.Execute(null);
            foreach (var prompt in prompts)
            {
                prompt.IsAnswered = true;
            }

            entry.IsPendingPermission = false;
            entry.PermissionDecision = "Answered";
        }
        else
        {
            prompts[0].Options[0].SelectCommand.Execute(null);
        }

        return viewModel;
    }

    // Renders the full window with a plugin-update count seeded (AC-76) so the sidebar "Plugin store" button's
    // accent update badge is verifiable headless.
    private static MainWindow _PluginUpdateBadge()
    {
        var cockpit = new ViewModels.CockpitViewModel { GlobalSingleSessionLayout = true };
        cockpit.Plugins.SetUpdateBadgeCount(3);

        return new MainWindow { DataContext = cockpit };
    }

    private static MainWindow _UpdateBanner()
    {
        var cockpit = new ViewModels.CockpitViewModel
        {
            GlobalSingleSessionLayout = true,
            CurrentBuild = "0.90.0-nightly.188 (81a30b9)",
            UpdateName = "0.90.0-nightly.190",
            UpdateUrl = "https://github.com/raymondkrahwinkel/AI-Cockpit/releases/tag/nightly",
            UpdateBannerVisible = true,
        };

        return new MainWindow { DataContext = cockpit };
    }

    private static WhatsNewDialog _WhatsNew(Core.Updates.ChangelogResult changes)
    {
        var dialog = new WhatsNewDialog();
        _ = dialog.ShowChangesAsync("0.90.0-nightly.188 (81a30b9)", "0.90.0-nightly.190", Task.FromResult(changes));

        return dialog;
    }

    // Wraps a plain UserControl (a wizard step has no Window of its own) in a Window carrying the same
    // DataContext, so a test can reach the view model straight off window.DataContext the way every other scene
    // here already lets it — rather than reaching through window.Content each time.
    private static Window _AsWindow(UserControl content, int width, int height) =>
        new() { Width = width, Height = height, Content = content, DataContext = content.DataContext };

    // AC-510[b]: one provider row per state the step distinguishes, staged directly the way _PluginStoreViewModel
    // stages its own catalogue — no store fetch, no PATH probe (Detection is passed in explicitly, so this scene
    // never depends on what happens to be installed on the machine that renders it).
    private static ViewModels.Onboarding.ProviderPickerRowViewModel _ProviderRow(
        string id, string name, string description, ViewModels.Onboarding.ProviderDetectionState detection,
        string? installedVersion = null, int hostAbstractionsMajor = Cockpit.Plugins.Abstractions.AbstractionsContract.Version)
    {
        var entry = new PluginStoreEntry(
            id, name, description, "Cockpit", "1.0.0",
            [new PluginStoreVersion("1.0.0", $"{id}-1.0.0.zip", Cockpit.Plugins.Abstractions.AbstractionsContract.Version, null, null, null)],
            Category: PluginStoreEntry.ProviderCategory);
        var store = PluginStoreConfig.Remote("https://raw.githubusercontent.com/raymondkrahwinkel/AI-Cockpit-Plugins/main/index.json");
        var row = new StorePluginRowViewModel(entry, store, installedVersion, hostAbstractionsMajor: hostAbstractionsMajor);

        return new ViewModels.Onboarding.ProviderPickerRowViewModel(row, detection);
    }

    private static Views.Onboarding.ProviderStepView _ProviderStepCatalogue()
    {
        var viewModel = new ViewModels.Onboarding.ProviderStepViewModel();
        viewModel.Providers.Add(_ProviderRow(
            "claude-provider", "Claude Code", "Requires the claude CLI installed and logged in on the machine running Cockpit.",
            ViewModels.Onboarding.ProviderDetectionState.Found));
        viewModel.Providers.Add(_ProviderRow(
            "cli-agent-provider", "Codex (ChatGPT)", "Requires the codex CLI installed and authenticated (codex login) on the machine running Cockpit.",
            ViewModels.Onboarding.ProviderDetectionState.NotFound));
        viewModel.Providers.Add(_ProviderRow(
            "gemini-provider", "OpenAI-compatible", "Configure an API key and model per profile in Manage profiles.",
            ViewModels.Onboarding.ProviderDetectionState.NotApplicable));
        viewModel.Providers.Add(_ProviderRow(
            "kimi-provider", "Kimi Code Provider (ACP)", "Requires the kimi CLI installed and authenticated on this machine.",
            ViewModels.Onboarding.ProviderDetectionState.Found, installedVersion: "0.2.0"));
        return new Views.Onboarding.ProviderStepView { DataContext = viewModel };
    }

    private static Views.Onboarding.ProviderStepView _ProviderStepOffline()
    {
        var viewModel = new ViewModels.Onboarding.ProviderStepViewModel
        {
            IsOffline = true,
            OfflineMessage = "Could not fetch the store index: No such host is known.",
        };

        return new Views.Onboarding.ProviderStepView { DataContext = viewModel };
    }

    private static Views.Onboarding.ProviderStepView _ProviderStepInstallOutcomes()
    {
        var viewModel = new ViewModels.Onboarding.ProviderStepViewModel { SummaryMessage = "Installed 2 of 3 provider(s); Kimi Code Provider (ACP) didn't make it — see the reasons below." };

        var installed = _ProviderRow(
            "claude-provider", "Claude Code", "Requires the claude CLI installed and logged in on the machine running Cockpit.",
            ViewModels.Onboarding.ProviderDetectionState.Found);
        installed.ApplyOutcome(new PluginProvisionResult(PluginProvisionOutcome.Installed, "claude-provider", "Claude Code", null, null, "claude-provider", "sha"));

        var staged = _ProviderRow(
            "cli-agent-provider", "Codex (ChatGPT)", "Requires the codex CLI installed and authenticated (codex login) on the machine running Cockpit.",
            ViewModels.Onboarding.ProviderDetectionState.NotFound, installedVersion: "0.5.2");
        staged.ApplyOutcome(new PluginProvisionResult(PluginProvisionOutcome.Staged, "cli-agent-provider", "Codex (ChatGPT)", null, null, "cli-agent-provider", "sha"));

        var failed = _ProviderRow(
            "kimi-provider", "Kimi Code Provider (ACP)", "Requires the kimi CLI installed and authenticated on this machine.",
            ViewModels.Onboarding.ProviderDetectionState.Found);
        failed.ApplyOutcome(new PluginProvisionResult(PluginProvisionOutcome.Failed, "kimi-provider", "Kimi Code Provider (ACP)", "Could not download the plugin: the connection was reset.", null, null, null));

        viewModel.Providers.Add(installed);
        viewModel.Providers.Add(staged);
        viewModel.Providers.Add(failed);

        return new Views.Onboarding.ProviderStepView { DataContext = viewModel };
    }

    // Seed the plugin store directly so its full layout can be rendered headlessly without network access (#62).
    private static PluginStoreDialog _PluginStore() => new() { DataContext = _PluginStoreViewModel() };

    // AC-1976: two organization stores through Depot next to the public one, with the first organization's plugin open in the detail panel.
    private static PluginStoreDialogViewModel _PluginStoreOrganizations()
    {
        static PluginStoreConfig Org(string key, string organization, string host) =>
            PluginStoreConfig.Remote($"https://{host}/cockpit/stores/{key}/index.json") with
            {
                Signed = new PluginStoreSignedSource(key, organization, () => new HttpClientHandler()),
            };

        static StorePluginRowViewModel Row(
            PluginStoreConfig store, string id, string name, string description, string author, string latest, string? installed, string? repository = null)
        {
            var source = repository is null ? null : new PluginStoreSource(repository, $"v{latest}");
            var signed = store.Signed is not null;
            var versions = new[]
            {
                new PluginStoreVersion(latest, $"plugins/{id}.zip", null, null, "3e7a90c2d14f", null,
                    Signature: signed ? "sig" : null, KeyFingerprint: signed ? "SHA256:7f3a9c0e5b21d4c8a6e0f1b2c3d4e5f60718293a4b5c6d7e8f9a0b1c19e" : null,
                    KeyName: signed ? "Acme CI" : null, Source: source),
                new PluginStoreVersion("2.3.1", $"plugins/{id}-2.3.1.zip", null, null, null, null),
            };
            var entry = new PluginStoreEntry(id, name, description, author, latest, versions, "Integrations");
            return new StorePluginRowViewModel(entry, store, installed, isEnabled: installed is not null) { StoreName = signed ? null : "Cockpit plugins" };
        }

        var acme = Org("acme", "Acme Engineering", "depot.acme.example");
        var northwind = Org("northwind", "Northwind Labs", "depot.northwind.example");
        var publicStore = PluginStoreConfig.Remote("https://raw.githubusercontent.com/raymondkrahwinkel/AI-Cockpit-Plugins/main/index.json");

        var manager = new PluginManagerViewModel();
        manager.Stores.Add(acme);
        manager.Stores.Add(northwind);
        manager.Stores.Add(publicStore);
        manager.AvailablePlugins.Add(Row(acme, "acme-erp", "Acme ERP Connector", "Read orders and stock from the Acme ERP inside a session.", "Acme IT", "2.4.0", "2.3.1", "acme/erp-plugin"));
        manager.AvailablePlugins.Add(Row(acme, "warehouse", "Warehouse Module", "Stock, purchase orders and late deliveries as a module.", "Acme IT", "1.8.2", null, "acme/warehouse-plugin"));
        manager.AvailablePlugins.Add(Row(northwind, "nw-reports", "Northwind Reports", "Monthly reports from the Northwind data warehouse.", "Northwind", "3.0.1", null, "northwind/reports"));
        manager.AvailablePlugins.Add(Row(publicStore, "docker", "Docker", "Containers, images and compose as tools for your agents.", "Cockpit", "1.9.0", "1.9.0"));
        manager.AvailablePlugins.Add(Row(publicStore, "youtrack", "YouTrack", "Issues and comments from YouTrack.", "Cockpit", "1.2.0", null));

        return new PluginStoreDialogViewModel(manager)
        {
            SelectedPlugin = manager.AvailablePlugins.First(),
        };
    }

    // AC-1980: Docker installed from Acme Engineering, the public store offering a higher version that is no update.
    private static PluginStoreDialogViewModel _PluginStoreTwoStores()
    {
        var acme = PluginStoreConfig.Remote("https://depot.acme.example/cockpit/stores/acme/index.json") with
        {
            Signed = new PluginStoreSignedSource("depot:depot.acme.example/acme", "acme", () => new HttpClientHandler()),
        };
        var publicStore = PluginStoreConfig.Remote("https://raw.githubusercontent.com/raymondkrahwinkel/AI-Cockpit-Plugins/main/index.json");
        var entry = new PluginStoreEntry("docker", "Docker", "Containers, images and compose as tools for your agents.", "Acme IT", "1.6.0",
            [new PluginStoreVersion("1.6.0", "plugins/docker.zip", null, null, "3e7a90c2d14f", null, Signature: "sig",
                KeyFingerprint: "SHA256:4dGsEgg14BFnREFGj96+RZpCH8D3lSMJmMkYQ6Pd1cY", KeyName: "Acme release key")], "Integrations");
        var other = new PluginStoreEntry("docker", "Docker", null, "Cockpit", "1.9.0", [new PluginStoreVersion("1.9.0", "plugins/docker.zip", null, null, null, null)]);
        var manager = new PluginManagerViewModel();
        manager.Stores.Add(acme);
        manager.Stores.Add(publicStore);
        manager.AvailablePlugins.Add(new StorePluginRowViewModel(entry, acme, "1.6.0", isEnabled: true)
        {
            AlsoOfferedBy = [new StoreOffer(publicStore, "Cockpit plugins", other, null)],
        });
        return new PluginStoreDialogViewModel(manager) { SelectedPlugin = manager.AvailablePlugins.First() };
    }

    // AC-1588: the Installed list with one plugin allowed and one muted, so a row shows both labels of the toggle.
    private static PluginStoreDialog _PluginStoreInstalled()
    {
        static PluginRowViewModel Row(string id, string name, bool muted) => new(new InstalledPlugin(
            new DiscoveredPlugin(Path.Combine("plugins", id), id, new PluginManifest(id, name, "0.12.1", null, 3, null, null, $"The {name} plugin.", "Cockpit"), $"{id}-hash", PluginLoadDecision.Load),
            new PluginRegistration(true, $"{id}-hash", NotificationsMuted: muted),
            null,
            null,
            null));

        var viewModel = _PluginStoreViewModel();
        viewModel.Manager.Plugins.Add(Row("depot", "Depot", muted: false));
        viewModel.Manager.Plugins.Add(Row("github-pull-requests", "GitHub Pull Requests", muted: true));
        viewModel.Manager.HasPlugins = true;
        viewModel.SelectedSidebarItem = viewModel.SecondarySidebarItems.First(item => item.Filter == PluginStoreFilter.Installed);
        return new PluginStoreDialog { DataContext = viewModel };
    }

    // AC-1981: four Installed rows — a plain source with its publisher, a cleaned-up version, a source that is gone, and a revoked key.
    private static PluginStoreDialog _PluginStoreInstalledSources()
    {
        const string Fingerprint = "SHA256:7Fq2kLm9Xa3PzR1c";
        var acme = PluginStoreConfig.Remote("https://depot.acme.example/orgs/acme/plugin-store/index.json") with
        {
            Signed = new PluginStoreSignedSource("depot:acme", "Acme Engineering", () => new HttpClientHandler()),
        };
        var sources = new List<PluginStoreSourceInfo> { new(acme, "Acme Engineering") };
        var key = new PluginStoreRevokedKey(Fingerprint, "Acme release key", null);

        static PluginStoreVersion Version(string version) => new(version, $"{version}.zip", 3, null, null, null, KeyFingerprint: Fingerprint, KeyName: "Acme release key");
        static PluginStoreEntry Entry(string id, string latest, params string[] versions) => new(id, id, null, null, latest, [.. versions.Select(Version)]);
        static PluginRowViewModel Row(string id, string name, string version, string? source) => new(new InstalledPlugin(
            new DiscoveredPlugin(Path.Combine("plugins", id), id, new PluginManifest(id, name, version, null, 3, null, null, $"The {name} plugin.", "Acme Engineering"), $"{id}-hash", PluginLoadDecision.Load),
            new PluginRegistration(true, $"{id}-hash", Source: source),
            null,
            null,
            null));

        var viewModel = _PluginStoreViewModel();
        var trust = new PluginTrustEntry("depot:acme", Fingerprint);
        var rows = new (PluginRowViewModel Row, InstalledPluginOffer? Offer, string Source)[]
        {
            (Row("build-board", "Build Board", "2.4.0", "depot:acme"), new(acme, Entry("build-board", "2.4.0", "2.4.0", "2.3.0"), null), "depot:acme"),
            (Row("release-notes", "Release Notes", "1.1.0", "depot:acme"), new(acme, Entry("release-notes", "1.3.0", "1.3.0", "1.2.0"), null), "depot:acme"),
            (Row("time-sheets", "Time Sheets", "0.9.0", "depot:former-employer"), null, "depot:former-employer"),
            (Row("deploy-log", "Deploy Log", "1.0.2", "depot:acme"), new(acme, Entry("deploy-log", "1.0.2", "1.0.2"), [key]), "depot:acme"),
        };
        foreach (var (row, offer, source) in rows)
        {
            row.Source = InstalledPluginSource.Build(source, row.Discovered.Manifest.Version, sources, offer is null ? [] : [offer], trust);
            viewModel.Manager.Plugins.Add(row);
        }

        viewModel.Manager.HasPlugins = true;
        viewModel.SelectedSidebarItem = viewModel.SecondarySidebarItems.First(item => item.Filter == PluginStoreFilter.Installed);
        return new PluginStoreDialog { DataContext = viewModel, Height = 900 };
    }

    private static PluginStoreDialog _PluginStoreDisabledLive()
    {
        var dialog = _PluginStoreInstalled();
        var manager = dialog.DataContext is PluginStoreDialogViewModel { Manager: var found } ? found : throw new InvalidOperationException("The store scene has no view model.");
        manager.Plugins.Add(new PluginRowViewModel(new InstalledPlugin(
            new DiscoveredPlugin(Path.Combine("plugins", "clock"), "clock", new PluginManifest("clock", "Clock", "1.0.9", null, 3, null, null, "The time and date, for a Dashboard workspace.", "Cockpit"), "clock-hash", PluginLoadDecision.Disabled),
            new PluginRegistration(false, "clock-hash"),
            null,
            null,
            null)));
        manager.StatusMessage = "'Clock' disabled.";
        return dialog;
    }

    private static PluginStoreDialog _PluginStoreUpdatedLive(bool mixed)
    {
        var dialog = _PluginStoreInstalled();
        var manager = dialog.DataContext is PluginStoreDialogViewModel { Manager: var found } ? found : throw new InvalidOperationException("The store scene has no view model.");
        static PluginRowViewModel Row(string id, string name, string version) => new(new InstalledPlugin(
            new DiscoveredPlugin(Path.Combine("plugins", id), id, new PluginManifest(id, name, version, null, 3, null, null, $"The {name} plugin.", "Cockpit"), $"{id}-hash", PluginLoadDecision.Load),
            new PluginRegistration(true, $"{id}-hash"),
            null,
            null,
            null));

        manager.Plugins.Add(Row("clock", "Clock", "1.1.0"));
        manager.Plugins.Add(Row("system-monitor", "System Monitor", "0.9.2"));
        manager.RetiredLoadContexts = 2;
        if (mixed)
        {
            manager.NeedsRestart = true;
            manager.StatusIsError = true;
            manager.StatusMessage = "Updated 2 plugin(s); they are active now. 'Browser' will update after a restart. Restart the cockpit to finish. Failed: 'Depot' (the update could not be activated (Initialize threw). Version 0.11.10 is running).";
        }
        else
        {
            manager.StatusMessage = "Updated 2 plugin(s); they are active now.";
        }

        return dialog;
    }

    private static PluginStoreDialog _PluginStoreRestartAdvice()
    {
        var dialog = _PluginStoreUpdatedLive(mixed: false);
        var manager = dialog.DataContext is PluginStoreDialogViewModel { Manager: var found } ? found : throw new InvalidOperationException("The store scene has no view model.");
        manager.RetiredLoadContexts = 3;
        return dialog;
    }

    // AC-2013: a runnable update and a host-incompatible one must remain distinguishable in the same list.
    private static PluginStoreDialog _PluginStoreUpdatesWithIncompatible()
        => new() { DataContext = _PluginStoreUpdatesWithIncompatibleViewModel() };

    private static PluginStoreDialogViewModel _PluginStoreUpdatesWithIncompatibleViewModel()
    {
        var manager = new PluginManagerViewModel();
        var store = PluginStoreConfig.Remote("https://store.aicockpit.dev/index.json");
        manager.Stores.Add(store);
        manager.AvailablePlugins.Add(_UpdateRow("depot", "Depot", "0.48.0", null, store));
        manager.AvailablePlugins.Add(_UpdateRow("schedules", "Schedules", "0.7.0", "0.154", store));

        return new PluginStoreDialogViewModel(manager);
    }

    // The same visible status line an unsuccessful install or update writes in `_AfterInstallAsync`.
    private static PluginStoreDialog _PluginStoreUpdateFailed()
    {
        var viewModel = _PluginStoreUpdatesWithIncompatibleViewModel();
        viewModel.Manager.StatusMessage = "Could not update 'Depot': the store could not be reached.";
        return new PluginStoreDialog { DataContext = viewModel };
    }

    private static StorePluginRowViewModel _UpdateRow(string id, string name, string latestVersion, string? minHostVersion, PluginStoreConfig store)
    {
        var version = new PluginStoreVersion(latestVersion, $"plugins/{id}-{latestVersion}.zip", null, minHostVersion, null, null);
        var entry = new PluginStoreEntry(id, name, "Store update preview.", "Cockpit", latestVersion, [version]);
        return new StorePluginRowViewModel(entry, store, "0.1.0", hostVersion: new Version(0, 152, 0));
    }

    // NeedsRestart is on in both because that is the state that was reported — "Update all" raises it after the first
    // plugin of the batch, so the footer offers a restart while the rest are still downloading (AC-420).
    private static PluginStoreDialog _PluginStoreBusy(double? percent, string status)
    {
        var viewModel = _PluginStoreViewModel();
        viewModel.Manager.StatusMessage = status;
        viewModel.Manager.BusyProgressIndeterminate = percent is null;
        viewModel.Manager.BusyProgressValue = percent ?? 0;
        viewModel.Manager.BusyDownloadProgressIndeterminate = false;
        viewModel.Manager.BusyDownloadProgressValue = 100d * 12.4 / 38;
        viewModel.Manager.HasBusyDownloadProgress = true;
        viewModel.Manager.NeedsRestart = true;
        viewModel.Manager.IsBusy = true;

        return new PluginStoreDialog { DataContext = viewModel };
    }

    private static PluginStoreDialogViewModel _PluginStoreViewModel()
    {
        var manager = new PluginManagerViewModel();
        manager.Stores.Add(PluginStoreConfig.Remote("https://store.aicockpit.dev/index.json"));
        foreach (var row in _SampleStorePlugins())
        {
            manager.AvailablePlugins.Add(row);
        }

        return new PluginStoreDialogViewModel(manager)
        {
            SelectedPlugin = manager.AvailablePlugins.FirstOrDefault(),
        };
    }

    // AC-553: the real bundled-plugin ids/categories/LogoAsset (matching plugins-dev/*/store.json), so the
    // render exercises the actual converter/tint instead of the glyph/monogram fallbacks. No SelectedPlugin —
    // this scene is about the catalogue grid, not the detail panel "plugin-store" already covers.
    private static PluginStoreDialogViewModel _PluginStoreWithLogos()
    {
        static StorePluginRowViewModel Row(string id, string name, string category, string logoAsset, string icon)
        {
            var versions = new[] { new PluginStoreVersion("1.0.0", $"plugins/{id}.zip", null, null, null, null) };
            var entry = new PluginStoreEntry(id, name, null, "Cockpit", "1.0.0", versions, category, icon, LogoAsset: logoAsset);
            return new StorePluginRowViewModel(entry, PluginStoreConfig.Remote("https://store.aicockpit.dev/index.json"), null);
        }

        var manager = new PluginManagerViewModel();
        manager.Stores.Add(PluginStoreConfig.Remote("https://store.aicockpit.dev/index.json"));
        StorePluginRowViewModel[] rows =
        [
            Row("autopilot", "Autopilot", "Automation", "autopilot.svg", "🤖"),
            Row("depot", "Depot", "Project tools", "depot.svg", "🗄️"),
            Row("local-ci", "Local CI", "Automation", "local-ci.svg", "🧪"),
            Row("transcript-search", "Claude Transcript Search", "Productivity", "transcript-search.svg", "🔍"),
            Row("git-status", "Git status", "Productivity", "git-status.svg", "🌿"),
            Row("clock", "Clock", "Widgets", "clock.svg", "🕐"),
            Row("usage-trend", "Usage Trend", "Widgets", "usage-trend.svg", "📈"),
            // AC-553 option A: these three point at the vendor's own CDN — not fetched by this offline scene
            // (no network in a headless CI render), so they render on the glyph/monogram fallback here.
            Row("claude-provider", "Claude Code", "AI providers", "https://claude.ai/favicon.svg", null!),
            Row("cli-agent-provider", "Codex (ChatGPT)", "AI providers", "https://avatars.githubusercontent.com/openai", null!),
            Row("kimi-provider", "Kimi", "AI providers", "https://moonshotai.github.io/Branding-Guide/scenarios/04-k-only/k-only-color.svg", "🌙"),
            // No LogoAsset at all — criterion 3, the neutral-tile fallback, in the same grid as the tiles it must not
            // stand out from.
            Row("no-logo-yet", "Third-party sample", "Other", null!, "🧩"),
        ];

        foreach (var row in rows)
        {
            manager.AvailablePlugins.Add(row);
        }

        return new PluginStoreDialogViewModel(manager);
    }

    // Renders the agent-line inspector (AC-397) with one row in each of its five sections, including a refused send and
    // a claim old enough to look stale — the two rows an operator is actually scanning for, and the two a scene built
    // only from happy-path data would leave undrawn.
    private static ViewModels.CockpitViewModel _TwoSessionDesks()
    {
        var vm = new ViewModels.CockpitViewModel();
        var here = vm.Workspaces.Settings.Active!;
        var elsewhere = Cockpit.Core.Workspaces.Workspace.Create("Sessions 2", Cockpit.Core.Workspaces.WorkspaceType.Sessions);

        vm.Sessions[0].WorkspaceId = here.Id;
        vm.Sessions[1].WorkspaceId = here.Id;
        vm.Sessions[2].WorkspaceId = elsewhere.Id;

        vm.Workspaces.Settings = vm.Workspaces.Settings.WithWorkspace(elsewhere).WithActive(here.Id);
        return vm;
    }

    private static ViewModels.AgentLineInspectorViewModel _AgentLine()
    {
        var inspector = new ViewModels.AgentLineInspectorViewModel { DeskNote = "Desk ws-1 · 3 agent session(s)", EmptyNote = string.Empty };
        inspector.Messages.Add(new ViewModels.AgentLineMessageRow("09:12:03", "pane-a", "pane-b", "heads-up", "Accepted", "I am merging DEP-85 to dev — leave that branch alone for ten minutes."));
        inspector.Messages.Add(new ViewModels.AgentLineMessageRow("09:12:44", "pane-a", "pane-b", "heads-up", "RefusedRateLimited", "and again, and again, and again"));
        inspector.Wakes.Add(new ViewModels.AgentLineWakeRow("09:12:03", "pane-a", "pane-b", "Woken"));
        inspector.Wakes.Add(new ViewModels.AgentLineWakeRow("09:12:44", "pane-a", "pane-c", "AwaitingOperator"));
        inspector.Claims.Add(new ViewModels.AgentLineClaimRow("/home/raymond/RiderProjects/AI-Cockpit", "pane-b", "38 min"));
        inspector.Budget.Add(new ViewModels.AgentLineBudgetRow("pane-a", "Message", "20 of 20 in the last 60s"));
        inspector.Gaps.Add(new ViewModels.AgentLineGapRow("pane-c", "On this desk, but has never called a cockpit-agents tool. Either it has not looked yet, the server is not mounted for it, or its MCP injection failed silently."));
        return inspector;
    }

    // Seed representative private, public, and local stores to render every Manage-stores badge without I/O
    // (#62, AC-7).
    private static ManageStoresDialog _ManageStores()
    {
        var manager = new PluginManagerViewModel();
        // A real logo image (the app icon stands in for a store's own), so the screenshot shows the fetched-image
        // path rather than only the emoji fallback.
        manager.StoreInfos.Add(new PluginStoreInfo(PluginStoreConfig.Remote("https://github.com/aicockpit/plugins", "sample-token"))
        {
            Name = "AI-Cockpit Plugins", PluginCount = 13, IsReachable = true, IsBrowsed = true,
            Logo = _LoadAssetBitmap("avares://Cockpit.App/Assets/AppIcon.png"),
        });
        manager.StoreInfos.Add(new PluginStoreInfo(PluginStoreConfig.Remote("https://raw.githubusercontent.com/raymond/cockpit-extras/main/index.json"))
        {
            PluginCount = 4, IsReachable = true, IsBrowsed = true,
        });
        manager.StoreInfos.Add(new PluginStoreInfo(PluginStoreConfig.Local("/home/you/my-plugins"))
        {
            PluginCount = 2, IsReachable = true, IsBrowsed = true,
        });

        _AddOrganizationStore(manager, "acme", "Acme Engineering", "https://depot.acme.example", 7, hidden: false);
        _AddOrganizationStore(manager, "northwind", "Northwind Labs", "https://depot.krahwinkel-it.nl", 3, hidden: false);
        _AddOrganizationStore(manager, "initech", "Initech", "https://depot.krahwinkel-it.nl", 2, hidden: true);
        _AddOrganizationStore(manager, "globex", "Globex", "https://depot.acme.example", 0, hidden: false, withdrawn: true);

        return new ManageStoresDialog { DataContext = manager, Height = 860 };
    }

    private static void _AddOrganizationStore(PluginManagerViewModel manager, string organization, string name, string depot, int count, bool hidden, bool withdrawn = false)
    {
        var store = PluginStoreConfig.Remote($"{depot}/cockpit/stores/{organization}/index.json") with
        {
            Signed = new PluginStoreSignedSource($"depot:{new Uri(depot).Authority}/{organization}", organization, () => new HttpClientHandler()),
        };
        manager.StoreInfos.Add(new PluginStoreInfo(store, name, hidden, withdrawn) { PluginCount = count, IsReachable = true, IsBrowsed = !withdrawn });
    }

    // The clone dialog after a clone was refused (AC-90): the URL and destination the operator typed are still
    // there, and the failure sits in the form under them. That line is the reason this scene picks the failed
    // state — it is the one part of the dialog that only exists after something went wrong.
    private static CloneFromGitUrlDialog _CloneFromGitUrl() => new()
    {
        DataContext = new ViewModels.CloneFromGitUrlDialogViewModel
        {
            Url = "https://github.com/aicockpit/cockpit-extras.git",
            TargetFolder = "/home/you/code/cockpit-extras",
            ErrorMessage = "Authentication failed. The repository is private — check the credentials git uses for this host.",
        },
    };

    // The palette with commands in it, taken from the catalogue the real one is built from rather than written out here
    // — a made-up row renders a shortcut this app does not have, on a picture that looks like the app.
    private static CommandPaletteDialog _CommandPalette()
    {
        var commands = Cockpit.Core.Shortcuts.ShortcutCatalog.All
            .Select(shortcut => new ViewModels.PaletteCommand(shortcut.Label, shortcut.DefaultGesture, () => { }))
            .ToList();

        return new CommandPaletteDialog { DataContext = new ViewModels.CommandPaletteDialogViewModel(commands) };
    }

    // What a backup offers to put back (#70), with one plugin this cockpit already has and one it has never had —
    // the two rows read differently, and a manifest carrying only one kind would show only one of them.
    private static RestoreSelectionDialog _RestoreSelection()
    {
        var manifest = new Cockpit.Core.Backup.BackupManifest(
            Cockpit.Core.Backup.BackupManifest.CurrentSchema,
            "1.4.0",
            DateTimeOffset.UtcNow.AddDays(-9),
            IncludesCredentials: false,
            RemovedSecrets: ["Anthropic API key"],
            ProfileConfigDirectories: new Dictionary<string, string>(),
            Plugins: new Dictionary<string, string>
            {
                ["git-status"] = "1.4.0",
                ["transcript-search"] = "1.2.0",
            });

        return new RestoreSelectionDialog { DataContext = new ViewModels.RestoreSelectionViewModel(manifest, ["git-status"]) };
    }

    // The push-to-talk pill in one of its rows. The bars are given rising levels rather than the resting height
    // the view model starts them at, because a waveform flat at its minimum is the picture this window's
    // "unavailable" row exists to stop being shown.
    private static VoiceOverlayWindow _VoiceOverlay(ViewModels.VoiceOverlayState state, string? status = null, double? progress = null)
    {
        var viewModel = new ViewModels.VoiceOverlayViewModel
        {
            State = state,
            StatusText = status ?? string.Empty,
            Progress = progress,
        };

        for (var bar = 0; bar < viewModel.Bars.Count; bar++)
        {
            viewModel.Bars[bar].Height = 4 + (12 * Math.Abs(Math.Sin(bar * 0.7)));
        }

        return new VoiceOverlayWindow { DataContext = viewModel };
    }

    // Every assistant chip state stacked at the width the sidebar really gives it, so they can be judged against each
    // other rather than one at a time in a window with room to spare.
    private static Window _AssistantIndicatorGallery()
    {
        const double SidebarContentWidth = 164;

        var states = new (Cockpit.Core.Assistant.AssistantActivity Activity, string? Reason)[]
        {
            (Cockpit.Core.Assistant.AssistantActivity.Ready, null),
            (Cockpit.Core.Assistant.AssistantActivity.Listening, null),
            (Cockpit.Core.Assistant.AssistantActivity.ListeningContinuously, null),
            (Cockpit.Core.Assistant.AssistantActivity.Thinking, null),
            (Cockpit.Core.Assistant.AssistantActivity.Speaking, null),
            (Cockpit.Core.Assistant.AssistantActivity.Dictating, null),
            // The one state whose means differs per theme variant (AC-860) — the gallery used to leave it out.
            (Cockpit.Core.Assistant.AssistantActivity.AwaitingOperator, null),
            (Cockpit.Core.Assistant.AssistantActivity.Unavailable, "No model on this machine"),
        };

        var column = new StackPanel { Spacing = 10, Margin = new Avalonia.Thickness(12) };
        foreach (var (activity, reason) in states)
        {
            var indicator = new ViewModels.AssistantIndicatorViewModel
            {
                Activity = activity,
                UnavailableReason = reason,
                ListeningMode = activity == Cockpit.Core.Assistant.AssistantActivity.ListeningContinuously
                    ? Cockpit.Core.Assistant.AssistantListeningMode.AlwaysOn
                    : Cockpit.Core.Assistant.AssistantListeningMode.Off,
            };

            // A level, so the arc around the badge is on screen at all: it is driven by captured audio, and a
            // still render of a silent microphone would show the one part of this chip that moves as nothing.
            // The states without a microphone drop it themselves, so this needs no condition here.
            indicator.PushLevel(0.7);

            column.Children.Add(new Views.AssistantIndicator
            {
                Width = SidebarContentWidth,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                DataContext = indicator,
            });
        }

        return new Window
        {
            Width = 220,
            Height = 720,
            Background = Application.Current?.FindResource("CockpitSecondaryBgBrush") as Avalonia.Media.IBrush,
            Content = new ScrollViewer { Content = column },
        };
    }

    // The chip is fed by AssistantIndicatorCoordinator at runtime; here it is set directly, for the reason the
    // component takes its state rather than fetching it — a scene that had to stand up a session host to draw a sidebar
    // would be testing the host (AC-543).
    private static Window _SidebarWithAssistant(bool collapsed, bool featureEnabled = true)
    {
        var cockpit = new ViewModels.CockpitViewModel
        {
            GlobalSingleSessionLayout = true,
            SidebarCollapsed = collapsed,
            AssistantIndicator = new ViewModels.AssistantIndicatorViewModel
            {
                // Listening continuously rather than idle: it is the state that carries the most on screen (colour,
                // words, and the mode dot), so a render of it fails visibly where "Ready" would look plausible
                // whatever went wrong.
                Activity = Cockpit.Core.Assistant.AssistantActivity.ListeningContinuously,
                ListeningMode = Cockpit.Core.Assistant.AssistantListeningMode.AlwaysOn,
                IsCollapsed = collapsed,
                IsFeatureEnabled = featureEnabled,
            },
        };

        return new MainWindow { DataContext = cockpit };
    }

    // AC-543 (strand 3): builds the assistant indicator on a view model set directly to the state a scene name asks for
    // — the indicator is fed its state rather than owning it (AssistantIndicatorViewModel's own remarks on why it does
    // not bind to AssistantSessionHost), so a scene only ever has to set properties, never wire up a fake host.
    private static Window _AssistantIndicator(
        Cockpit.Core.Assistant.AssistantActivity activity,
        string? unavailableReason = null,
        Cockpit.Core.Assistant.AssistantListeningMode listeningMode = Cockpit.Core.Assistant.AssistantListeningMode.Off,
        bool collapsed = false,
        bool alwaysOnConfirmationPending = false,
        string? preparationStatus = null,
        double? preparationProgress = null)
    {
        var viewModel = new ViewModels.AssistantIndicatorViewModel
        {
            Activity = activity,
            UnavailableReason = unavailableReason,
            ListeningMode = listeningMode,
            IsCollapsed = collapsed,
            IsAlwaysOnConfirmationPending = alwaysOnConfirmationPending,
            PreparationStatus = preparationStatus,
            PreparationProgress = preparationProgress,
        };

        // See the all-states scene: without a level the arc has nothing to draw, and it is the moving part.
        viewModel.PushLevel(0.7);

        return new Window
        {
            Width = collapsed ? 120 : 340,
            Height = collapsed ? 120 : (alwaysOnConfirmationPending ? 320 : 220),
            Content = new Views.AssistantIndicator { DataContext = viewModel },
        };
    }

    // Use the established assistant-host seam so the chat scene needs no live CockpitViewModel (AC-543).
    // AC-2059: the drag-over state is transient, so the scene lights the overlay the way DragOver would.
    private static void _LightFileDropOverlay(Window window)
    {
        window.UpdateLayout();
        window.GetVisualDescendants().OfType<Border>().First(border => border.Name == "DropOverlay").IsVisible = true;
        Dispatcher.UIThread.RunJobs();
    }

    private static AssistantChatWindow _AssistantReplyAttachments()
    {
        var session = new SessionViewModel { Title = "Assistant" };
        session.Transcript.Add(new TranscriptEntryViewModel(TranscriptEntryKind.AssistantText, "Here are the screenshot and the report.")
        {
            ReplyAttachments = [new("screenshot.png", [], true), new("report.txt", "Report"u8.ToArray(), false)],
        });
        return new AssistantChatWindow
        {
            DataContext = _AssistantChatViewModel(session), Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual,
        };
    }

    private static AssistantChatWindow _AssistantChat(bool withConversation, bool speakReplies = true, bool alwaysOn = false)
    {
        var viewModel = _AssistantChatViewModel(
            withConversation ? new ViewModels.SessionViewModel() : null, speakReplies, alwaysOn);
        return new AssistantChatWindow { DataContext = viewModel, Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual };
    }

    private static AssistantChatWindow _AssistantReadFull()
    {
        var session = new SessionViewModel();
        session.AdoptPaneId(Cockpit.Core.Assistant.AssistantIdentity.PaneId);
        session.Transcript.Clear();
        session.Transcript.Add(new TranscriptEntryViewModel(TranscriptEntryKind.UserText, "What changed?"));
        session.Transcript.Add(new TranscriptEntryViewModel(TranscriptEntryKind.AssistantText,
            "You can choose Short, Summary or Full speech in Assistant Options. The full answer stays here in chat. Read this reply in full whenever you need more detail."));
        return new AssistantChatWindow
        {
            DataContext = _AssistantChatViewModel(session), Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual,
        };
    }

    private static ViewModels.AssistantChatViewModel _AssistantChatViewModel(
        ViewModels.SessionViewModel? session,
        bool speakReplies = true,
        bool alwaysOn = false,
        ViewModels.CockpitViewModel? cockpit = null,
        string? unavailableReason = null)
    {
        var host = new _FakeAssistantSessionHost
        {
            Pane = session,
            Activity = unavailableReason is null
                ? Cockpit.Core.Assistant.AssistantActivity.Ready
                : Cockpit.Core.Assistant.AssistantActivity.Unavailable,
            UnavailableReason = unavailableReason,
        };

        // AC-662: the same Indicator the coordinator feeds the real window, so the header's always-on switch
        // renders here too — a scene fed no indicator at all would be testing a header this ticket's own switch
        // no longer draws.
        var indicator = new ViewModels.AssistantIndicatorViewModel
        {
            ListeningMode = alwaysOn
                ? Cockpit.Core.Assistant.AssistantListeningMode.AlwaysOn
                : Cockpit.Core.Assistant.AssistantListeningMode.Off,
        };

        return new ViewModels.AssistantChatViewModel(
            host, new _FakeAssistantSettingsStore(speakReplies), new _NullVoicePlaybackQueue(), indicator: indicator,
            cockpit: cockpit);
    }

    // AC-2413: the cache pill's states side by side, each from totals whose last request started that long ago.
    private static Window _UsagePillCacheWarmth()
    {
        var rows = new StackPanel { Spacing = 12, Margin = new Thickness(16) };
        (string Label, TimeSpan Ttl, int SecondsAgo)[] states =
        [
            ("warm, 5m", TimeSpan.FromMinutes(5), 170),
            ("warm, 1h", TimeSpan.FromHours(1), 600),
            ("last minute", TimeSpan.FromMinutes(5), 258),
            ("cold", TimeSpan.FromMinutes(5), 400),
        ];
        foreach (var (label, ttl, secondsAgo) in states)
        {
            var oneHour = ttl > TimeSpan.FromMinutes(5);
            var turn = new TokenUsage(1_200, 800, 90_000, 6_000)
            {
                CacheCreation5mInputTokens = oneHour ? 0 : 6_000,
                CacheCreation1hInputTokens = oneHour ? 6_000 : 0,
                CacheRequestStartedAt = DateTimeOffset.UtcNow.AddSeconds(-secondsAgo),
            };
            var session = new SessionViewModel { UsagePillVisibleFields = [Cockpit.Core.UsagePill.UsagePillField.Context, Cockpit.Core.UsagePill.UsagePillField.CacheTemperature] };
            session.ContextUsedPercent = 37;
            session.ReportContextTokens(148_000);
            session.ShowUsageTotals(Cockpit.Core.Abstractions.Sessions.SessionUsageTotals.None.Add(turn, null));

            var pill = session.UsagePillItems[^1];
            var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 12 };
            row.Children.Add(new TextBlock { Text = label, Width = 90 });
            row.Children.Add(new Controls.UsagePill { DataContext = session });
            row.Children.Add(new TextBlock { Text = pill.Tooltip, FontSize = 11, Opacity = 0.7 });
            rows.Children.Add(row);
        }

        return new Window { Content = rows, Width = 760, Height = 200 };
    }

    private static ViewModels.CockpitViewModel _UsageSimpleScene(bool assistant, bool codex, bool sessionSelected)
    {
        var cockpit = _SimpleStandConversation(withCost: true);
        var session = sessionSelected ? _Named(cockpit, "kind→staging") : cockpit.AssistantChat?.Session
            ?? throw new InvalidOperationException("The assistant scene needs a session.");
        session.ProviderBadge = codex ? "CODEX" : "CLAUDE";
        session.UsagePillVisibleFields = [
            Cockpit.Core.UsagePill.UsagePillField.Context,
            Cockpit.Core.UsagePill.UsagePillField.SessionUsage,
            Cockpit.Core.UsagePill.UsagePillField.RateWindows,
        ];
        session.ContextUsedPercent = 37;
        session.HasUsage = true;
        session.UsageSummary = "45.2k tok";
        session.RateLimits.Clear();
        session.RateLimits.Add(new SessionRateWindow(codex ? "7d" : "5h", 58, null));
        if (!codex)
        {
            session.RateLimits.Add(new SessionRateWindow("wk", 82, null));
        }
        if (assistant)
        {
            cockpit.SimpleSelectedSession = cockpit.AssistantRootSession;
            cockpit.SimplePage = ViewModels.SimplePage.Conversation;
        }
        return cockpit;
    }

    // AC-1301: the Simple stand with a conversation actually standing in its column — the chat view comes from
    // the same factory the running app hands over, so this shows the column filled rather than merely reserved.
    private static ViewModels.CockpitViewModel _SimpleStand(
        bool withAssistant, bool assistantOff = false, string? failedToStart = null, ViewModels.SessionViewModel? conversation = null,
        Action<Docking.DockPanelRegistry>? morePanels = null)
    {
        if (conversation is null)
        {
            conversation = new ViewModels.SessionViewModel { Title = "Assistant" };
            conversation.ActiveProfileLabel = "work";
            conversation.Transcript.Add(new TranscriptEntryViewModel(
                TranscriptEntryKind.UserText, "what is still open on AC-1297?"));
            conversation.Transcript.Add(new TranscriptEntryViewModel(
                TranscriptEntryKind.AssistantText, "Five subtickets. **AC-1302** is the next one — it fills the rail beside this conversation."));
        }

        // AC-1303: the real registry with the real registration shape, because picking a session is what hands the
        // assistant to the rail in this stand — without it the scene would draw a rail with nothing resolvable in it.
        var panels = new Docking.DockPanelRegistry();
        var cockpit = new ViewModels.CockpitViewModel(panels) { SimpleView = true };

        // One chat view model for both hosts, the way `AssistantIndicatorCoordinator` holds one: it is also what
        // puts itself on `cockpit.AssistantChat`, so building it inside a factory would leave the rail without its
        // root until that factory happened to run.
        var chat = _AssistantChatViewModel(withAssistant ? conversation : null, cockpit: cockpit,
            unavailableReason: assistantOff ? "The assistant is switched off. Turn it on in Options → Assistant." : failedToStart);

        panels.Register(new Cockpit.Plugins.Abstractions.Docking.DockPanelRegistration(
            Services.AssistantIndicatorCoordinator.DockPanelId,
            "Assistant",
            Material.Icons.MaterialIconKind.Creation,
            () =>
            {
                chat.IsDocked = true;
                chat.IsSimpleViewHost = false;
                return new AssistantChatView { DataContext = chat };
            }));

        morePanels?.Invoke(panels);

        // AC-1302: two the assistant started and one the operator opened themselves, so the scene shows the rail
        // drawing the relation rather than everything that happens to be alive.
        var picked = _RailSession("kind→staging", "personal", "CLAUDE", startedByTheAssistant: true,
            statusline: "kind→staging gelijktrekken: Traefik + configuratie…");
        cockpit.Sessions.Add(picked);
        cockpit.Sessions.Add(_RailSession("AC-1302 de boomrail", "default", "CLAUDE", startedByTheAssistant: true));
        cockpit.Sessions.Add(_RailSession("mijn eigen sessie", "personal", "CODEX", startedByTheAssistant: false));

        // AC-1302: with a row picked, so the scene shows the rail's active mark and not only its resting state.
        cockpit.SelectSimpleSessionCommand.Execute(picked);

        cockpit.CreateSimpleViewChatView = () =>
        {
            chat.IsDocked = true;
            chat.IsSimpleViewHost = true;
            return new AssistantChatView { DataContext = chat };
        };

        return cockpit;
    }

    private static ViewModels.SessionViewModel _RailSession(
        string title, string profile, string providerBadge, bool startedByTheAssistant, string statusline = "")
    {
        var session = new ViewModels.SessionViewModel
        {
            Title = title,
            ActiveProfileLabel = profile,
            ProviderBadge = providerBadge,
            Statusline = statusline,
        };
        session.StartedByTheAssistant = startedByTheAssistant;
        return session;
    }

    // AC-1305: two of the rail's own sessions waiting for consent while the column draws the assistant. Built out
    // of the real properties rather than a placed control, with the assistant picked in the rail — which is the
    // state the notification is for, and moving the pick is also what recomputes the list.
    private static ViewModels.CockpitViewModel _SimpleStandAwaitingConsent()
    {
        var cockpit = _SimpleStand(withAssistant: true);
        // By title, not by index: the base view model seeds design-time sessions of its own ahead of the rail's.
        _Named(cockpit, "kind→staging").PendingConsent = _OpenConsent("Delete the staging namespace", "kubectl delete namespace staging", dangerous: true);
        _Named(cockpit, "AC-1302 de boomrail").PendingConsent = _OpenConsent("Read the pods", "kubectl get pods -n invoices", dangerous: false);
        cockpit.SimpleSelectedSession = cockpit.AssistantRootSession;
        return cockpit;
    }

    // AC-1528: Home on a fixed morning for a fixed name, one conversation waiting and one working, as in the mockup.
    private static ViewModels.CockpitViewModel _SimpleStandHome(bool withProjects = true, Func<IReadOnlyList<IMentionSource>>? mentionSources = null, bool longName = false)
    {
        var cockpit = _SimpleStand(withAssistant: true);
        if (mentionSources is not null)
        {
            cockpit.MentionSources = mentionSources();
        }

        cockpit.SimpleHome.FirstName = "Raymond";
        cockpit.SimpleHome.Now = () => new DateTime(2026, 10, 13, 9, 0, 0);
        cockpit.VoiceEnabled = true;
        if (withProjects)
        {
            cockpit.Projects.StageDesignSample(longName);
            var working = _Named(cockpit, "kind→staging");
            working.ProjectId = cockpit.Projects.Projects[0].Id;
            working.SessionStatus = SessionStatus.Busy;
            _Named(cockpit, "AC-1302 de boomrail").PendingConsent = _OpenConsent("Publish three pages", "publish website/pages", dangerous: false);
        }

        cockpit.ShowSimpleStartScreenCommand.Execute(null);
        return cockpit;
    }

    // AC-1824: Home with two stand-in plugin panels on the rail — the real plugins are store-distributed and not referenced here.
    private static ViewModels.CockpitViewModel _SimpleStandWithDockRail(string? openPanelId, bool sessionPicked = false)
    {
        var cockpit = _SimpleStand(withAssistant: true, morePanels: panels =>
        {
            panels.Register(new Cockpit.Plugins.Abstractions.Docking.DockPanelRegistration(
                "sample.browser", "Browser", Material.Icons.MaterialIconKind.Web, _BrowserStandIn) { KeepAlive = true, CanFloat = true });
            panels.Register(new Cockpit.Plugins.Abstractions.Docking.DockPanelRegistration(
                "sample.files", "Files", Material.Icons.MaterialIconKind.FolderOutline, _FilesStandIn));
        });
        cockpit.ShowSimpleStartScreenCommand.Execute(null);
        if (sessionPicked)
        {
            // AC-1862: a conversation in the main column puts the assistant in the rail, where a panel replaces it.
            cockpit.SimpleSelectedSession = _Named(cockpit, "kind→staging");
            cockpit.SimplePage = ViewModels.SimplePage.Conversation;
        }

        cockpit.SimpleOpenDockPanelId = openPanelId;
        cockpit.DockRailWidth = 420;
        return cockpit;
    }

    private static Control _BrowserStandIn() => new DockPanel
    {
        Margin = new Thickness(8),
        Children =
        {
            new TextBlock { [DockPanel.DockProperty] = Dock.Top, Text = "docs.krahwinkel-it.nl  ·  Getting started", FontSize = 11, Margin = new Thickness(0, 0, 0, 8), Foreground = _Brush("CockpitTextSecondaryBrush") },
            new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    new TextBlock { Text = "Getting started", FontSize = 17, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                    new TextBlock { Text = "Stand-in page: the real Browser keeps its tabs while the panel is collapsed.", Opacity = 0.7, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                },
            },
        },
    };

    private static Control _FilesStandIn() => new StackPanel
    {
        Margin = new Thickness(12),
        Spacing = 4,
        Children =
        {
            new TextBlock { Text = "Projects/Cockpit", FontSize = 11, Foreground = _Brush("CockpitTextSecondaryBrush"), Margin = new Thickness(0, 0, 0, 6) },
            new TextBlock { Text = "▸ src" },
            new TextBlock { Text = "▸ plugins-dev" },
            new TextBlock { Text = "▸ docs" },
            new TextBlock { Text = "CLAUDE.md", Opacity = 0.8 },
            new TextBlock { Text = "Cockpit.slnx", Opacity = 0.8 },
        },
    };

    // AC-1316/AC-1321: the assistant's own conversation in the column with nothing said in it, where its notice stands.
    private static ViewModels.CockpitViewModel _SimpleStandAssistant(bool assistantOff = false, bool controlled = false, string? failedToStart = null)
    {
        // Off means no session either: the host never starts one it is not allowed to. A failed start leaves none too.
        var cockpit = _SimpleStand(withAssistant: !assistantOff && failedToStart is null, assistantOff, failedToStart);
        cockpit.AssistantChat!.Session?.Transcript.Clear();
        if (controlled)
        {
            cockpit.ActiveController = new ActiveController("LAPTOP", new DateTimeOffset(2026, 9, 15, 12, 52, 0, TimeSpan.Zero));
        }

        cockpit.SimpleSelectedSession = cockpit.AssistantRootSession;
        cockpit.SimplePage = ViewModels.SimplePage.Conversation;
        return cockpit;
    }

    private static ViewModels.CockpitViewModel _SimpleStandProjects(string? selecting = null) =>
        SimpleStandProjects(_SimpleStand(withAssistant: true), selecting);

    private static ViewModels.CockpitViewModel _SimpleStandConversation(bool withCost = false)
    {
        var cockpit = _SimpleStand(withAssistant: true);
        cockpit.Projects.StageDesignSample();
        var picked = (ViewModels.SessionViewModel)_Named(cockpit, "kind→staging");
        picked.ProjectId = cockpit.Projects.Projects[0].Id;
        picked.WorkingDirectory = Path.Combine(Path.GetTempPath(), "infra");
        if (withCost)
        {
            picked.SelectedModel = SessionOptionCatalog.ModelForValue("opus");
            picked.Apply(new TurnCompleted { SessionId = "s1", Subtype = "success", Result = null, IsError = false, TotalCostUsd = 0.38, NumTurns = 1 });
        }

        picked.Transcript.Add(new TranscriptEntryViewModel(
            TranscriptEntryKind.UserText, "Can you bring staging in line with kind, and tell me what stands out?"));
        // AC-1530: three reads in one folder fold to one step, each write is a step of its own, then the green block.
        string[] steps = ["Read clusters/kind/traefik.yaml", "Read clusters/kind/ingress.yaml", "Read clusters/kind/values.yaml",
            "Write notes/staging/differences.md", "Write notes/staging/upgrade-plan.md"];
        foreach (var (step, index) in steps.Select((step, index) => (step, index)))
        {
            var (tool, file) = (step.Split(' ')[0], Path.Combine(picked.WorkingDirectory, step.Split(' ')[1]));
            picked.Apply(new ToolUseRequested { SessionId = "s1", ToolUseId = $"toolu_{index}", ToolName = tool, InputJson = System.Text.Json.JsonSerializer.Serialize(new { file_path = file }) });
            picked.Apply(new ToolResult { SessionId = "s1", ToolUseId = $"toolu_{index}", Content = "ok", IsError = false });
        }

        var result = TurnResult.From(picked.Transcript.Reverse().TakeWhile(row => !row.IsUserRow).Reverse(), picked.WorkingDirectory)!;
        picked.Transcript.Add(new TranscriptEntryViewModel(TranscriptEntryKind.TurnResult, result.Title) { TurnResult = result });
        picked.Transcript.Add(new TranscriptEntryViewModel(
            TranscriptEntryKind.AssistantText, "Traefik on staging is two minor versions behind. **The configuration** differs in three places — I am writing them down now."));
        picked.Apply(new ToolUseRequested { SessionId = "s1", ToolUseId = "toolu_running", ToolName = "Write", InputJson = System.Text.Json.JsonSerializer.Serialize(new { file_path = Path.Combine(picked.WorkingDirectory, "notes", "staging", "summary.md") }) });
        picked.Apply(new BackgroundTasksChanged { SessionId = "s1", Tasks = [new BackgroundTask("agent-1", BackgroundTaskKind.SubAgent, "Checking the Traefik values")] });
        picked.SessionStatus = SessionStatus.Busy;
        picked.IsBusy = true;
        return cockpit;
    }

    // AC-1532: the sheet over Home, searched for "jansen", a row of each period and the assistant's own conversation.
    private static ViewModels.CockpitViewModel _SimpleStandHistory()
    {
        var cockpit = _SimpleStandHome();
        var now = new DateTimeOffset(2026, 10, 13, 9, 0, 0, TimeSpan.FromHours(2));
        ConversationSearchResult Row(string title, string folder, string profile, TimeSpan ago, string status, string? fragment, bool assistant = false) => new(
            new ConversationRecord(Guid.NewGuid().ToString("N"), title, null, Path.Combine(Path.GetTempPath(), folder), profile, "claude", "c", SessionConversationIdState.Known,
                now - ago, now - ago, status, now - ago, false, assistant, null),
            fragment);
        var sheet = cockpit.EarlierConversations;
        sheet.Now = () => now;
        sheet.Index = new _FixtureConversations(
        [
            Row("Q3 report", "Finance", "personal", TimeSpan.FromMinutes(20), "Busy", "…three large invoices to Jansen in September"),
            Row("Quote for Jansen", "Sales", "default", TimeSpan.FromHours(21.5), "Done", "Done · Quote-Jansen-2026-10.docx created in Sales"),
            Row("Assistant", "", "work", TimeSpan.FromDays(6), "Idle", "You: \"when does the quote for Jansen have to go out?\"", assistant: true),
            Row("Update customer details", "Sales", "default", TimeSpan.FromDays(20), "Done", "Done · address of Jansen B.V. updated in Customers.xlsx"),
            Row("Website copy", "Website", "default", TimeSpan.FromDays(2), "NeedsAttention", "Three pages ready to publish"),
        ]);
        sheet.OpenCommand.Execute(null);
        sheet.SearchText = "jansen";

        // A scene has no restore planner, so it draws every row as one Continue can bring back.
        for (var index = 0; index < sheet.Rows.Count; index++)
        {
            sheet.Rows[index] = sheet.Rows[index] with { Refusal = null };
        }

        sheet.Selected = sheet.Rows[1];
        return cockpit;
    }

    // The scene's index: fixture rows filtered by the term the way the real one is, never the operator's own file.
    private sealed class _FixtureConversations(IReadOnlyList<ConversationSearchResult> rows) : IConversationIndex
    {
        public Task RecordAsync(ConversationRecord record, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<IReadOnlyList<ConversationRecord>> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConversationRecord>>([.. rows.Select(row => row.Record)]);

        public Task<IReadOnlyList<ConversationSearchResult>> SearchAsync(string text, string? projectId = null, DateTimeOffset? from = null, DateTimeOffset? to = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ConversationSearchResult>>(
                [.. rows.Where(row => $"{row.Record.Title} {row.Fragment}".Contains(text.Trim(), StringComparison.OrdinalIgnoreCase))]);
    }

    private static ViewModels.SessionPanelViewModel _Named(ViewModels.CockpitViewModel cockpit, string title) =>
        cockpit.Sessions.First(session => session.Title == title);

    private static ViewModels.ConsentPromptViewModel _OpenConsent(string ask, string action, bool dangerous) =>
        new(
            new ConsentQuestion(
                Guid.NewGuid(),
                new ConsentRequest(
                    ask,
                    action,
                    new ConsentSource("pane", PluginId: "cockpit-k8s", Label: "Kubernetes"),
                    Scope: "cluster",
                    Risk: dangerous ? ConsentRisk.Dangerous : ConsentRisk.LowRisk),
                CanRemember: false),
            new _NoConsentPrompts());

    // Consent prompts that answer nothing, for the scene above: a render never presses a button, and a real one wants an
    // audit log and a host behind it. Its events have no backing field for the same reason — nobody raises them.
    private sealed class _NoConsentPrompts : IConsentPrompts
    {
        public event EventHandler<ConsentQuestion>? Opened
        {
            add { }
            remove { }
        }

        public event EventHandler<Guid>? Closed
        {
            add { }
            remove { }
        }

        public Task<ConsentDecision> RequestAsync(ConsentRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("A scene draws a request that is already open; it never opens one.");

        public void Respond(Guid promptId, ConsentOutcome outcome, bool remember)
        {
        }
    }

    private static Window _AgentsOverview(bool floating, bool expanded = false, bool filters = false, double width = 1400, double height = 1000)
    {
        var panels = new Docking.DockPanelRegistry();
        var cockpit = new CockpitViewModel(dockPanelRegistry: panels)
        {
            OpenDockPanelId = floating ? null : AgentsOverviewViewModel.DockPanelId,
            DockRailWidth = 372,
        };
        cockpit.Projects.Projects.Add(new Project("cockpit", "cockpit"));
        cockpit.Projects.Projects.Add(new Project("depot", "depot"));
        cockpit.Sessions[0].Title = "atlas · parser cleanup";
        cockpit.Sessions[0].ActiveProfileLabel = "Coder";
        cockpit.Sessions[0].Statusline = "Review the PR comments";
        cockpit.Sessions[0].ProjectId = "cockpit";
        cockpit.Sessions[1].Title = "harbor · docs pass";
        cockpit.Sessions[1].ActiveProfileLabel = "Writer";
        cockpit.Sessions[1].Statusline = "Drafting the sync section";
        cockpit.Sessions[1].ProjectId = "depot";
        cockpit.Sessions[2].Title = "Codex · plugin store";
        cockpit.Sessions[2].ActiveProfileLabel = "Codex";
        cockpit.Sessions[2].SessionStatus = SessionStatus.NeedsAttention;
        cockpit.Sessions[2].ProjectId = "cockpit";
        cockpit.Sessions.Add(new SessionViewModel
        {
            Title = "AC-1893 log writers", ActiveProfileLabel = "Fixer", ProjectId = "cockpit",
            SessionStatus = SessionStatus.Done, Statusline = "PR merged",
        });
        cockpit.Sessions.Add(new SessionViewModel
        {
            Title = "Docs review", ActiveProfileLabel = "Reviewer", ProjectId = "depot", SessionStatus = SessionStatus.Idle,
        });
        cockpit.IsZoomed = true;
        _SeedAgentsOverviewChildren(cockpit);
        Cockpit.Plugins.Abstractions.Docking.DockPanelRegistration panel = panels.Panels.Single(panel => panel.Id == AgentsOverviewViewModel.DockPanelId);
        Control overview = panels.ViewFor(panel);
        if (overview.DataContext is AgentsOverviewViewModel agents)
        {
            agents.ShowDelegatedTasks = filters;
            foreach (var card in agents.Columns.SelectMany(column => column.Cards))
            {
                card.AreChildrenExpanded = expanded;
            }
        }
        if (!ReferenceEquals(overview, panels.ViewFor(panel)))
        {
            throw new InvalidOperationException("The Agents panel must keep the same view when it floats.");
        }
        if (floating)
        {
            return new Docking.DockPanelWindow(panel, overview, boundsStore: null) { Width = width, Height = height };
        }

        return new MainWindow { DataContext = cockpit };
    }

    // AC-953: the assistant docked into the rail, built the way production builds it — the real `DockPanelRegistry`
    // with the real registration shape, and `AssistantDocked`/`OpenDockPanelId` set the way they come back off
    // `LayoutSettings` after a restart.
    private static Window _AssistantDockedInTheRail()
    {
        var conversation = new ViewModels.SessionViewModel { Title = "personal - webshop" };
        conversation.Transcript.Add(new TranscriptEntryViewModel(
            TranscriptEntryKind.UserText, "which sessions are still running?"));
        conversation.Transcript.Add(new TranscriptEntryViewModel(
            TranscriptEntryKind.AssistantText, "Two: **personal - webshop** is waiting on a permission, and the AC-953 desk is idle."));

        var panels = new Docking.DockPanelRegistry();
        panels.Register(new Cockpit.Plugins.Abstractions.Docking.DockPanelRegistration(
            Services.AssistantIndicatorCoordinator.DockPanelId,
            "Assistant",
            Material.Icons.MaterialIconKind.Creation,
            () =>
            {
                var chat = _AssistantChatViewModel(conversation);
                chat.IsDocked = true;
                return new AssistantChatView { DataContext = chat };
            }));

        var cockpit = new ViewModels.CockpitViewModel(dockPanelRegistry: panels)
        {
            OpenDockPanelId = Services.AssistantIndicatorCoordinator.DockPanelId,
            AssistantDocked = true,
        };

        return new MainWindow { DataContext = cockpit };
    }

    // AC-960: a plugin's own panel open in the rail, at a given content width. Stand-in rows rather than the
    // real GitHubPullRequestsWidget — see _PullRequestsDockPanel's own remarks.
    private static Window _DockRailWithPullRequestsPanel(double railWidth)
    {
        var panels = new Docking.DockPanelRegistry();
        panels.Register(_PullRequestsDockPanel());

        var cockpit = new ViewModels.CockpitViewModel(dockPanelRegistry: panels)
        {
            OpenDockPanelId = "github.pull-requests",
            DockRailWidth = railWidth,
        };

        return new MainWindow { DataContext = cockpit };
    }

    // AC-1710: a placeholder panel that keeps its view and can float, open in the rail beside the assistant's tab.
    private static Window _DockRailWithKeptPanel()
    {
        var panels = new Docking.DockPanelRegistry();
        panels.Register(new Cockpit.Plugins.Abstractions.Docking.DockPanelRegistration(
            Services.AssistantIndicatorCoordinator.DockPanelId, "Assistant", Material.Icons.MaterialIconKind.Creation, () => new TextBlock()));
        panels.Register(_KeptDockPanel());

        var cockpit = new ViewModels.CockpitViewModel(dockPanelRegistry: panels)
        {
            AssistantDocked = true,
            OpenDockPanelId = "sample.kept",
            DockRailWidth = 460,
        };

        return new MainWindow { DataContext = cockpit };
    }

    private static Window _NotificationsPanel() => _NotificationsPanel(_SeedNotifications, ViewModels.NotificationFilter.NeedsYou);

    private static Window _NotificationsPanel(Action<ViewModels.ToastHostViewModel> seed, ViewModels.NotificationFilter filter)
    {
        var panels = new Docking.DockPanelRegistry();
        var cockpit = new ViewModels.CockpitViewModel(dockPanelRegistry: panels)
        {
            AssistantDocked = true,
            OpenDockPanelId = ViewModels.NotificationCenterViewModel.DockPanelId,
            DockRailWidth = 420,
        };
        cockpit.RegisterNotificationsPanel();
        panels.Register(new Cockpit.Plugins.Abstractions.Docking.DockPanelRegistration(
            Services.AssistantIndicatorCoordinator.DockPanelId, "Assistant", Material.Icons.MaterialIconKind.Creation, () => new TextBlock()));
        panels.Register(_PullRequestsDockPanel());
        cockpit.PluginSideButtons.Add(new Plugins.PluginSideButton("github.pull-requests", "Pull Requests", static () => { }, IconKind: Material.Icons.MaterialIconKind.SourcePull));
        cockpit.PluginSideButtons.Add(new Plugins.PluginSideButton("slack", "Slack", static () => { }, IconKind: Material.Icons.MaterialIconKind.Slack));
        seed(cockpit.ToastHost);
        cockpit.Notifications.Filter = filter;

        return new MainWindow { DataContext = cockpit };
    }

    // Mockup screen 04: the day so far, unread and read, with a receipt for the conflict already answered.
    private static void _SeedAllNotifications(ViewModels.ToastHostViewModel host)
    {
        host.Add("You're on 0.131.2. Install now or on next start.", ToastSeverity.Information,
            [new ToastAction("Update now", () => { }), new ToastAction("What's new", () => { })], sticky: false, key: "cockpit.update", title: "Cockpit 0.132.0 is available");
        host.Add("GitHub Pull Requests 1.4.0 · Schedules 0.6.2 · Slack 0.9.1", ToastSeverity.Information,
            [new ToastAction("Review updates", () => { })], sticky: false, title: "3 plugin updates").Actions[0].Invoke();
        host.Add("Resolved at 09:05.", ToastSeverity.Warning, [new ToastAction("this machine (14)", () => { })], sticky: false,
            source: "Settings sync", key: "settings-sync.conflicts", title: "14 settings changed both here and on your other machine").Actions[0].Invoke();
        host.Add("Its OAuth token expired. Sessions that use YouTrack tools will fail until you sign in.", ToastSeverity.Warning,
            [new ToastAction("Sign in", () => { })], sticky: true, title: "YouTrack MCP needs you to sign in again");
        host.Add("qwen-local · \"Summarise the CHANGELOG since 0.46\" — 2 m 14 s.", ToastSeverity.Success,
            [new ToastAction("Show result", () => { })], sticky: false, title: "Delegated task finished");
        host.Add("AC-1790 sidebar visual finish · all checks green", ToastSeverity.Information, [new ToastAction("Open PR", () => { })], sticky: false,
            source: "GitHub Pull Requests", sourceId: "github.pull-requests", title: "PR #1514 is mergeable");
        host.Toasts.Clear();
    }

    // Mockup screen 09: what still needed you at exit, re-checked at start; one of them was answered elsewhere.
    private static void _SeedRestartedNotifications(ViewModels.ToastHostViewModel host)
    {
        var earlier = DateTimeOffset.Now.Date.AddDays(-2);
        host.Add("You're on 0.131.2. Install now or on next start.", ToastSeverity.Information,
            [new ToastAction("Update now", () => { }), new ToastAction("What's new", () => { })], sticky: false, key: "cockpit.update", title: "Cockpit 0.132.0 is available");
        host.Notifications.Post(new ViewModels.ToastViewModel("Nothing left to choose.", ToastSeverity.Warning, []) { Title = "14 settings changed both here and on your other machine" },
            "Settings sync", "settings-sync.conflicts").KeptFrom(earlier.AddHours(8).AddMinutes(41));
        host.Notifications.Items[0].MarkResolved();
        host.Add("The Slack app token lacks channels:history. Reinstall the Slack app with that scope, then reconnect.", ToastSeverity.Error,
            [new ToastAction("Open Slack settings", () => { }), new ToastAction("Copy error", () => { })], sticky: true,
            source: "Slack", key: "slack.scope", sourceId: "slack", title: "Slack can't read channels: missing_scope");
        host.Notifications.Items[0].KeptFrom(earlier.AddHours(8).AddMinutes(41));
        host.Add("Its OAuth token expired. Sessions that use YouTrack tools will fail until you sign in.", ToastSeverity.Warning,
            [new ToastAction("Sign in", () => { })], sticky: true, key: "mcp.youtrack", title: "YouTrack MCP needs you to sign in again");
        host.Notifications.Items[0].KeptFrom(earlier.AddHours(17).AddMinutes(40));
        host.Toasts.Clear();
    }

    // AC-1803 (mockup 2026-10-27 screen 02): one startup summary stays visible while the bell owns the three rows.
    private static Window _NotificationsStartupBundle()
    {
        var panels = new Docking.DockPanelRegistry();
        var cockpit = new ViewModels.CockpitViewModel(dockPanelRegistry: panels)
        {
            AssistantDocked = true,
            DockRailWidth = 380,
        };
        cockpit.RegisterNotificationsPanel();
        panels.Register(new Cockpit.Plugins.Abstractions.Docking.DockPanelRegistration(
            Services.AssistantIndicatorCoordinator.DockPanelId, "Assistant", Material.Icons.MaterialIconKind.Creation, () => new TextBlock()));
        cockpit.ToastHost.BeginStartupNotificationBundle(TimeSpan.FromMinutes(1), () => _ = cockpit.ShowNotificationsAsync());
        cockpit.ToastHost.Add("Nothing was overwritten.", ToastSeverity.Warning, [new ToastAction("Choose", static () => { })], sticky: true,
            source: "Settings sync", title: "14 settings changed on both machines");
        cockpit.ToastHost.Add("missing_scope: channels:history", ToastSeverity.Error, [new ToastAction("Open Slack settings", static () => { })], sticky: true, source: "Slack");
        cockpit.ToastHost.Add("couldn't move \"eve-workbench\"", ToastSeverity.Error, [new ToastAction("Open in Depot", static () => { })], sticky: true, source: "Depot");

        return new MainWindow { DataContext = cockpit };
    }

    private static ViewModels.ToastHostViewModel _SampleNotifications()
    {
        var host = new ViewModels.ToastHostViewModel();
        _SeedNotifications(host);
        return host;
    }

    // The startup burst of the mockup, as toasts that already went: only the bell still holds them.
    private static void _SeedNotifications(ViewModels.ToastHostViewModel host)
    {
        host.Add("Cockpit 0.127.0 is out. You are on 0.126.0.", ToastSeverity.Information, [new ToastAction("Open it", () => { })], sticky: false, key: "cockpit.update")
            .Actions[0].Invoke();
        host.Add("Saved the layout.", ToastSeverity.Success, [], sticky: false);
        host.Add("YouTrack MCP needs you to sign in again. Sessions that use YouTrack tools will fail until you sign in.",
            ToastSeverity.Warning, [new ToastAction("Sign in", () => { })], sticky: true, source: "MCP sign-in");
        host.Add("Depot couldn't move a project: 409 Conflict, a project with that slug already exists.",
            ToastSeverity.Error, [new ToastAction("Retry", () => { }), new ToastAction("Open in Depot", () => { })], sticky: false, source: "Depot");
        host.Add("Slack can't read channels: missing_scope. Reinstall the Slack app with channels:history, then reconnect.",
            ToastSeverity.Error, [new ToastAction("Open Slack settings", () => { }), new ToastAction("Copy error", () => { })], sticky: false, source: "Slack");
        host.Add("14 settings changed both here and on your other machine. Nothing was overwritten.",
            ToastSeverity.Warning, [new ToastAction("Choose…", () => { })], sticky: false, source: "Settings sync", key: "settings-sync.conflicts");
        host.Toasts.Clear();
    }

    private static Cockpit.Plugins.Abstractions.Docking.DockPanelRegistration _KeptDockPanel() =>
        new("sample.kept", "Browser", Material.Icons.MaterialIconKind.Web, _KeptDockPanelView)
        {
            KeepAlive = true,
            CanFloat = true,
        };

    // Stands in for what a plugin keeps alive (AC-1711's browser): a surface with state that must survive a move.
    private static Control _KeptDockPanelView() => new Border
    {
        Margin = new Thickness(12),
        Child = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(16),
            Children =
            {
                new TextBlock { Text = "Placeholder view", FontSize = 15, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                new TextBlock { Text = "Kept alive: the same instance in the rail and in its own window.", Opacity = 0.7, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            },
        },
    };

    // AC-960: nothing open, so the rail is the 40px tab strip — with both the Assistant's tab (AC-953) and a
    // plugin's, proving the strip holds more than one without a real Assistant session behind it.
    private static Window _DockRailCollapsedWithTwoTabs()
    {
        var panels = new Docking.DockPanelRegistry();
        panels.Register(new Cockpit.Plugins.Abstractions.Docking.DockPanelRegistration(
            Services.AssistantIndicatorCoordinator.DockPanelId, "Assistant", Material.Icons.MaterialIconKind.Creation, () => new TextBlock()));
        panels.Register(_PullRequestsDockPanel());

        // AC-1710: an undocked assistant has no tab, and a fresh cockpit starts with it undocked.
        var cockpit = new ViewModels.CockpitViewModel(dockPanelRegistry: panels) { AssistantDocked = true };

        return new MainWindow { DataContext = cockpit };
    }

    // Cockpit.App has no project reference to Cockpit.Plugin.GitHubPullRequests — it is store-distributed, not bundled
    // — so this stands in for GitHubPullRequestsWidget, copying its own _BuildRow shape (number/title line, faint
    // repository line, amber left-border stripe for the one waiting on review) rather than plain text, verified
    private static Cockpit.Plugins.Abstractions.Docking.DockPanelRegistration _PullRequestsDockPanel() =>
        new("github.pull-requests", "Pull Requests", Material.Icons.MaterialIconKind.SourcePull, _BuildPullRequestsStandIn);

    private static Control _BuildPullRequestsStandIn()
    {
        (int Number, string Title, string Repository, bool Waiting)[] rows =
        [
            (101, "Faster startup path for the cold-start benchmark", "raymondkrahwinkel/cockpit", false),
            (202, "Dock rail: let a plugin register its own panel", "raymondkrahwinkel/cockpit", true),
            (203, "Fix flaky terminal-grid test on the CI runner", "raymondkrahwinkel/cockpit-plugins", false),
        ];

        var list = new StackPanel { Spacing = 1 };
        foreach (var row in rows)
        {
            list.Children.Add(_BuildStandInRow(row.Number, row.Title, row.Repository, row.Waiting));
        }

        return new DockPanel
        {
            Margin = new Thickness(4),
            Children =
            {
                new TextBlock
                {
                    [DockPanel.DockProperty] = Dock.Top,
                    Text = "3 open · 1 waiting on you",
                    FontSize = 11,
                    Foreground = _Brush("CockpitTextSecondaryBrush"),
                    Margin = new Thickness(2, 0, 0, 6),
                },
                new ScrollViewer { Content = list },
            },
        };
    }

    private static Control _BuildStandInRow(int number, string title, string repository, bool waiting)
    {
        var line = new DockPanel();
        var numberBlock = new TextBlock
        {
            [DockPanel.DockProperty] = Dock.Left,
            Text = $"#{number}",
            FontSize = 11,
            Foreground = waiting ? _Brush("CockpitStatusWaitingBrush") : _Brush("CockpitTextFaintBrush"),
            Margin = new Thickness(0, 0, 6, 0),
        };
        line.Children.Add(numberBlock);
        line.Children.Add(new TextBlock { Text = title, FontSize = 12, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });

        var repositoryLine = new TextBlock
        {
            Text = waiting ? $"{repository} · waiting on your review" : repository,
            FontSize = 10,
            Foreground = _Brush("CockpitTextFaintBrush"),
        };

        return new Border
        {
            BorderThickness = new Thickness(2, 0, 0, 0),
            BorderBrush = waiting ? _Brush("CockpitStatusWaitingBrush") : Avalonia.Media.Brushes.Transparent,
            Padding = new Thickness(7, 5),
            Child = new StackPanel { Spacing = 1, Children = { line, repositoryLine } },
        };
    }

    private static Avalonia.Media.IBrush? _Brush(string key) =>
        Application.Current?.TryFindResource(key, out var value) == true && value is Avalonia.Media.IBrush brush ? brush : null;

    // AC-740 addendum: no session yet, so this also proves the profile-default fallback renders the picker —
    // not just the session's own working directory, which the SessionView scene already covers.
    private static AssistantChatWindow _AssistantChatMentionPicker() =>
        new() { DataContext = _AssistantChatMentionPickerViewModel(), Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual };

    private static ViewModels.AssistantChatViewModel _AssistantChatMentionPickerViewModel() =>
        new(new _FakeAssistantSessionHost { Session = null, DefaultWorkingDirectory = "/repo" },
            new _FakeAssistantSettingsStore(speakReplies: true), new _NullVoicePlaybackQueue(),
            mentionSources: _SampleMentionSources());

    // AC-683: the same stacked warnings _StackedWarningsSession renders in a session pane, on the assistant's
    // session instead — the window this ticket's criteria 1-3 add the pill row and the warning bar to, so the
    // scene proves both surfaces render the one SessionViewModel the same way rather than two hand-tuned copies.
    private static AssistantChatWindow _AssistantChatWithWarnings()
    {
        const long Cap = 512L * 1024 * 1024;
        // AC-893: without a capability that declares compaction, the Compact button never rendered in this
        // scene — the exact blind spot that let the missing wiring on the real surfaces go unnoticed.
        var session = new ViewModels.SessionViewModel
        {
            MemoryCapBytes = Cap,
            Capabilities = SessionCapabilities.ClaudeCli with { SupportsContextCompaction = true },
        };
        session.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 0, Text = "Running the build." });
        session.ApplyUsage(
            [
                new PluginUsageSignal("context", "ctx", PluginUsageSignalKind.Fill, 50) { Description = "Context window" },
                new PluginUsageSignal("weekly", "wk", PluginUsageSignalKind.Allowance, 90) { Description = "Week" },
            ],
            [
                new PluginUsageReading("context", 55, null),
                new PluginUsageReading("weekly", 95, DateTimeOffset.Now.AddDays(3)),
            ]);
        session.ReportMemoryAgainstCap((long)(Cap * 1.12));

        var host = new _FakeAssistantSessionHost { Pane = session, Activity = Cockpit.Core.Assistant.AssistantActivity.Ready };
        var viewModel = new ViewModels.AssistantChatViewModel(host, new _FakeAssistantSettingsStore(speakReplies: true), new _NullVoicePlaybackQueue());
        return new AssistantChatWindow { DataContext = viewModel, Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual };
    }

    // AC-722: an unanswered AskUserQuestion in the pop-out, on the same session _BuildAskUserQuestionSession
    // builds for the session-pane scenes — the merge's own acceptance test (options/Other-fallback/multiSelect
    // rendering in the assistant chat, not just SessionView) gets a baseline of its own.
    private static AssistantChatWindow _AssistantChatQuestion()
    {
        var host = new _FakeAssistantSessionHost
        {
            Pane = _BuildAskUserQuestionSession(answered: false),
            Activity = Cockpit.Core.Assistant.AssistantActivity.Ready,
        };

        var viewModel = new ViewModels.AssistantChatViewModel(host, new _FakeAssistantSettingsStore(speakReplies: true), new _NullVoicePlaybackQueue());
        return new AssistantChatWindow { DataContext = viewModel, Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual };
    }

    private static AssistantChatWindow _AssistantChatConsent(string action)
    {
        var session = new ViewModels.SessionViewModel
        {
            PendingConsent = new ViewModels.ConsentPromptViewModel(
                new ConsentQuestion(
                    Guid.NewGuid(),
                    new ConsentRequest(
                        "The assistant wants to change a project",
                        action,
                        new ConsentSource(Cockpit.Core.Assistant.AssistantIdentity.PaneId, null, Cockpit.Core.Consent.ConsentSourceCatalog.AssistantProjectUpdate),
                        "assistant.update-project",
                        ConsentRisk.LowRisk),
                    CanRemember: true),
                new _NoConsentPrompts()),
        };
        return new AssistantChatWindow { DataContext = _AssistantChatViewModel(session), Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual };
    }

    // AC-1715: the card the Browser plugin raises for browser_request_tab, as the assistant's chat shows it (the plugin
    // builds the same request; the host cannot reference it).
    private static AssistantChatWindow _AssistantChatLookAlong(bool showOthers = false)
    {
        var session = new ViewModels.SessionViewModel { Title = "Assistant" };
        session.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 0, Text = "I see you have PR #1416 open in the browser. May I look along on that tab? Then I can read the failing check." });
        session.Apply(new ToolUseRequested { SessionId = "s1", ToolUseId = "toolu_look", ToolName = "mcp__cockpit-browser__browser_request_tab", InputJson = "{\"reason\":\"Why does the build fail on your PR?\"}" });
        session.PendingConsent = new ViewModels.ConsentPromptViewModel(
            new ConsentQuestion(
                Guid.NewGuid(),
                new ConsentRequest(
                    "Look along on this tab?",
                    "https://github.com/…/pull/1416 · your own profile\nThe session says: \"Why does the build fail on your PR?\"\n• I see: address, title, page text and a screenshot of only this tab\n• I control nothing",
                    new ConsentSource(Cockpit.Core.Assistant.AssistantIdentity.PaneId, null, "Browser"),
                    "browser.look-along",
                    ConsentRisk.Dangerous)
                {
                    Choices =
                    [
                        new ConsentChoice("tab", "Which tab",
                        [
                            new ConsentOption("t1", "Fix statusline: ticket en fase tonen #1416", "https://github.com/raymondkrahwinkel/AI-Cockpit/pull/1416", Selected: true),
                            new ConsentOption("t2", "Lofi beats — YouTube", "https://www.youtube.com/watch?v=jfKfPfyJRdk"),
                        ]),
                    ],
                    ApproveLabel = "Share this tab",
                    Inline = true,
                    OtherLabel = "Other tab…",
                    Never = ["Cookies and storage", "passwords and autofill", "other tabs"],
                },
                CanRemember: false),
            new _NoConsentPrompts(),
            inlineSlot: true) { ShowOthers = showOthers };
        return new AssistantChatWindow { DataContext = _AssistantChatViewModel(session), Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual };
    }

    // A behaviour prompt of 3,000 characters plus one unbroken path, the two shapes that grew the card off screen.
    private static string _LongProjectUpdate()
    {
        var prompt = string.Concat(Enumerable.Repeat("Always answer in Dutch, keep replies short and cite the ticket you work on. ", 40))[..3000];
        return "Project: Synvolution-MailCatch\n"
            + @"Source: C:\Users\raymond\Projects\Synvolution\MailCatch\src\Synvolution.MailCatch.Server\Configuration\Overrides\staging-environment-defaults.json" + "\n"
            + "Behaviour prompt:\n- (empty)\n+ " + prompt;
    }

    // AC-1018: same card, built the way AssistantConversation.ShowQuestionAsync actually builds it
    // (Kind = Question, IsPendingBrokerAnswer = true) rather than through ToolUseRequested/PermissionRequested —
    // the route _BuildAskUserQuestionSession takes, and the one that never fails.
    private static AssistantChatWindow _AssistantChatBrokerQuestion()
    {
        const string input = """
        {"questions":[{"question":"Which profile should this run under?","header":"Profile","multiSelect":false,
          "options":[{"label":"Programmer (Opus)"},{"label":"Programmer (Sonnet)"}]}]}
        """;

        var session = new SessionViewModel { Title = "personal - webshop" };
        session.Apply(new AssistantTextDelta { SessionId = "s1", BlockIndex = 0, Text = "One thing before I start." });
        // AC-1653: read back from the log, as after a replay, with an option picked: Send has to be there.
        var card = new TranscriptEntryViewModel(TranscriptEntryKind.Question, "Which profile should this run under?")
        {
            InputJson = input,
            QuestionPrompts = AskUserQuestionViewModel.Parse(input),
            IsPendingBrokerAnswer = true,
        };
        var replayed = Services.TranscriptSnapshot.Restore([Services.TranscriptSnapshot.Capture(card)]).Single();
        replayed.QuestionPrompts?[0].Options[0].SelectCommand.Execute(null);
        session.Transcript.Add(replayed);

        var host = new _FakeAssistantSessionHost { Pane = session, Activity = Cockpit.Core.Assistant.AssistantActivity.Ready };
        var viewModel = new ViewModels.AssistantChatViewModel(host, new _FakeAssistantSettingsStore(speakReplies: true), new _NullVoicePlaybackQueue());
        return new AssistantChatWindow { DataContext = viewModel, Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual };
    }

    // AC-776: a real CockpitViewModel, not the usual fake host — the pill reads CockpitViewModel.Sessions
    // directly. `sessionCount`/`width` cover both the all-statuses scene and the narrow-wrap scene.
    private static AssistantChatWindow _AssistantChatSessionPill(int sessionCount, double? width = null)
    {
        var cockpit = new CockpitViewModel();
        cockpit.Sessions.Clear();

        SessionStatus[] statuses =
        [
            SessionStatus.Busy, SessionStatus.Failed, SessionStatus.NeedsAttention,
            SessionStatus.WorkingBackground, SessionStatus.Done, SessionStatus.Idle,
        ];
        string[] names = ["AC-774", "depot-fix", "ci-run", "AC-561-mockup-review", "cleanup-worktrees", "release-notes"];

        for (var i = 0; i < sessionCount; i++)
        {
            var session = new ViewModels.SessionViewModel { Title = names[i % names.Length] };
            session.AdoptPaneId($"scene-session-{i}");
            session.SessionStatus = statuses[i % statuses.Length];
            cockpit.Sessions.Add(session);
        }

        // A usage pill next to it (else there is nothing for the session pill to share a line with, and the
        // narrow-wrap scene would not actually wrap — see UsagePillUnreportedWindowTests' own remarks on why a
        // bare SessionViewModel reports no usage at all).
        var assistantSession = new ViewModels.SessionViewModel { UsagePillVisibleFields = [Cockpit.Core.UsagePill.UsagePillField.Context] };
        assistantSession.ContextUsedPercent = 37;
        var host = new _FakeAssistantSessionHost { Pane = assistantSession, Activity = Cockpit.Core.Assistant.AssistantActivity.Ready };
        var viewModel = new ViewModels.AssistantChatViewModel(
            host, new _FakeAssistantSettingsStore(speakReplies: true), new _NullVoicePlaybackQueue(), cockpit: cockpit);
        var window = new AssistantChatWindow { DataContext = viewModel, Topmost = false, WindowStartupLocation = WindowStartupLocation.Manual };
        if (width is { } w)
        {
            window.Width = w;
        }

        return window;
    }

    // Bare-minimum IAssistantSessionHost: nothing mutates Session/Activity/UnavailableReason after a scene constructs
    // one, so PropertyChanged never actually has to fire — a single captured frame never sees a change.
    private sealed class _FakeAssistantSessionHost : IAssistantSessionHost
    {
        public IAssistantSession? Session { get; init; }

        // AC-1440: a scene's pane reaches the window as the desktop's does, through its handle.
        public SessionViewModel? Pane
        {
            init => Session = value is null ? null : new SessionPanelHandle(value, isEmbedded: false, () => null);
        }

        public Cockpit.Core.Assistant.AssistantActivity Activity { get; init; }

        public string? UnavailableReason { get; init; }

        public string? DefaultWorkingDirectory { get; init; }

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

        public Task<IAssistantSession?> EnsureStartedAsync(CancellationToken cancellationToken = default) => Task.FromResult(Session);

        // Same again: a still frame cannot show a restart, and a scene that tore its own session down would render
        // the empty state instead of the one its name promises.
        public Task<IAssistantSession?> RestartAsync(CancellationToken cancellationToken = default) => Task.FromResult(Session);

        public Task SendAsync(string text, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<PromptSubmission> SubmitAsync(Draft draft, Action returnQueuedDraft, CancellationToken cancellationToken = default) =>
            Task.FromResult(PromptSubmission.Sent);

        // Same reason as ApplySettingsAsync below: a scene is staged and rendered, and speaking is not something a
        // still frame can show either way.
        public void SetSpeakReplies(bool speak) { }

        // A scene is staged into the state its name describes and then rendered; re-reading settings would only
        // move it off that state.
        public Task ApplySettingsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void ReportHoldListening(bool listening)
        {
        }

        public void ReportTranscribing(bool transcribing)
        {
        }

        public void ReportPreparing(string? status, double? fraction)
        {
        }
    }

    // What a provider's UI part registers in the running app: the config view its editor builds.
    private static Plugins.PluginProviderConfigViews _ConfigViews(string providerId, Func<string?, Cockpit.Plugins.Abstractions.Sessions.IPluginProviderConfigView> createView)
    {
        var views = new Plugins.PluginProviderConfigViews();
        views.Register(providerId, createView);
        return views;
    }

    // Without it the assistant-profile scene renders a form for a provider that resolved to nothing: the label falls
    // back to Ollama, the session-defaults block has no options to show, and the environment-variables block is hidden
    // because `SupportsEnvVars` is a capability read off a registration.
    private sealed class _FakeClaudeProviderRegistry : Cockpit.Infrastructure.Sessions.IPluginProviderRegistry
    {
        private static readonly Cockpit.Plugins.Abstractions.Sessions.SessionProviderRegistration Claude = new(
            ClaudePluginProfile.ProviderId,
            "Claude",
            _ => throw new NotSupportedException("A screenshot starts no session."),
            new Cockpit.Plugins.Abstractions.Sessions.PluginSessionCapabilities(SupportsTools: true, SupportsPermissions: true) { SupportsEnvVars = true })
        {
            Options =
            [
                new Cockpit.Plugins.Abstractions.Sessions.PluginSessionLaunchOption(
                    "permission-mode", "Permission mode", ["default", "acceptEdits", "plan", "bypassPermissions"], "default")
                {
                    ChoiceLabels = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["default"] = "Ask permissions",
                        ["acceptEdits"] = "Accept edits",
                        ["plan"] = "Plan only",
                        ["bypassPermissions"] = "Bypass permissions",
                    },
                },
                new Cockpit.Plugins.Abstractions.Sessions.PluginSessionLaunchOption("model", "Model", ["opus", "sonnet", "haiku"], "sonnet"),
                new Cockpit.Plugins.Abstractions.Sessions.PluginSessionLaunchOption("effort", "Effort", ["low", "medium", "high"], "medium"),
            ],
        };

        public void Register(Cockpit.Plugins.Abstractions.Sessions.SessionProviderRegistration registration, string? ownerPluginId = null) { }

        public bool Unregister(string providerId, string? ownerPluginId) => false;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public string? OwnerOf(string providerId) => null;

        public IReadOnlyList<Cockpit.Plugins.Abstractions.Sessions.SessionProviderRegistration> Registrations => [Claude];

        public Cockpit.Plugins.Abstractions.Sessions.SessionProviderRegistration? Resolve(string providerId) =>
            providerId == ClaudePluginProfile.ProviderId ? Claude : null;
    }

    // Codex's four declared start options, in the shapes the editor renders them in: Sandbox and Approval carry
    // choices (combo), Model and Effort declare none (text box). Only Sandbox has a declared default, which since
    // AC-1102 no longer pre-fills anything — it is the New-session dialog's pre-selection, not the profile's.
    private sealed class _FakeCodexProviderRegistry : Cockpit.Infrastructure.Sessions.IPluginProviderRegistry
    {
        public const string ProviderId = "cli-agent-provider.codex";

        private static readonly Cockpit.Plugins.Abstractions.Sessions.SessionProviderRegistration Codex = new(
            ProviderId,
            "Codex (CLI)",
            _ => throw new NotSupportedException("A screenshot starts no session."),
            new Cockpit.Plugins.Abstractions.Sessions.PluginSessionCapabilities(SupportsTools: true, SupportsPermissions: true) { SupportsEnvVars = true })
        {
            Options =
            [
                new Cockpit.Plugins.Abstractions.Sessions.PluginSessionLaunchOption(
                    "sandbox", "Sandbox", ["read-only", "workspace-write", "danger-full-access"], "read-only"),
                new Cockpit.Plugins.Abstractions.Sessions.PluginSessionLaunchOption("model", "Model", Choices: []),
                new Cockpit.Plugins.Abstractions.Sessions.PluginSessionLaunchOption("effort", "Effort", Choices: []),
                new Cockpit.Plugins.Abstractions.Sessions.PluginSessionLaunchOption(
                    "approvalPolicy", "Approval", ["untrusted", "on-request", "never"]),
            ],
        };

        public void Register(Cockpit.Plugins.Abstractions.Sessions.SessionProviderRegistration registration, string? ownerPluginId = null) { }

        public bool Unregister(string providerId, string? ownerPluginId) => false;

        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public string? OwnerOf(string providerId) => null;

        public IReadOnlyList<Cockpit.Plugins.Abstractions.Sessions.SessionProviderRegistration> Registrations => [Codex];

        public Cockpit.Plugins.Abstractions.Sessions.SessionProviderRegistration? Resolve(string providerId) =>
            providerId == ProviderId ? Codex : null;
    }

    private sealed class _CodexPlaceholderConfigView : Cockpit.Plugins.Abstractions.Sessions.IPluginProviderConfigView
    {
        public Control View { get; } = new TextBlock
        {
            Text = "The Codex plugin's own settings render here — command, working directory, managed CLI, API key.",
            FontSize = 11,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };

        public bool TryGetConfigJson(out string configJson)
        {
            configJson = "{}";
            return true;
        }
    }

    private sealed class _PlaceholderConfigView : Cockpit.Plugins.Abstractions.Sessions.IPluginProviderConfigView
    {
        public Control View { get; } = new TextBlock
        {
            Text = "The Claude plugin's own settings render here — config directory, executable, managed CLI.",
            FontSize = 11,
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        };

        public bool TryGetConfigJson(out string configJson)
        {
            configJson = "{}";
            return true;
        }
    }

    // Bare-minimum IAssistantSettingsStore: hands back a fixed AssistantSettings with SpeakReplies pre-set to
    // what the scene asks for, and discards anything a scene's own toggle interaction would try to save — there
    // is no cockpit.json to round-trip through in a headless render.
    private sealed class _FakeAssistantSettingsStore(bool speakReplies) : Cockpit.Core.Abstractions.Assistant.IAssistantSettingsStore
    {
        public Task<Cockpit.Core.Assistant.AssistantSettings> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new Cockpit.Core.Assistant.AssistantSettings { IsEnabled = true, SpeakReplies = speakReplies });

        public Task SaveAsync(Cockpit.Core.Assistant.AssistantSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    // Bare-minimum IVoicePlaybackQueue: a captured frame never plays audio, so every member is a no-op/empty
    // answer — this exists only so AssistantChatViewModel's constructor has something to call StopAll on.
    private sealed class _NullVoicePlaybackQueue : Cockpit.Core.Abstractions.Voice.IVoicePlaybackQueue
    {
        public void Enqueue(IReadOnlyList<string> sentences, int speakerId, string language, Cockpit.Core.Voice.VoicePlaybackSource source = Cockpit.Core.Voice.VoicePlaybackSource.Session, string? ownerId = null)
        {
        }

        public void Enqueue(IReadOnlyList<Cockpit.Core.Voice.SpeechSegment> segments, int speakerId, Cockpit.Core.Voice.VoicePlaybackSource source = Cockpit.Core.Voice.VoicePlaybackSource.Session, string? ownerId = null)
        {
        }

        public void NotifyPreparing(Cockpit.Core.Voice.VoicePlaybackSource source = Cockpit.Core.Voice.VoicePlaybackSource.Session, string? ownerId = null)
        {
        }

        public event EventHandler<bool>? PlaybackActiveChanged { add { } remove { } }

        public event EventHandler? SpeakingStarted { add { } remove { } }
        public event EventHandler<bool>? AudioPendingChanged { add { } remove { } }

        public event EventHandler<Cockpit.Core.Abstractions.Voice.VoicePlaybackStoppedEventArgs>? PlaybackStopped { add { } remove { } }

        public void StopAll()
        {
        }

        public int Generation => 0;

        public Cockpit.Core.Voice.VoicePlaybackSource ActiveSource => Cockpit.Core.Voice.VoicePlaybackSource.Session;
    }

    private static Bitmap? _LoadAssetBitmap(string uri)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri(uri));
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<StorePluginRowViewModel> _SampleStorePlugins()
    {
        static StorePluginRowViewModel Row(
            string id, string name, string description, string category, string version, string icon,
            bool featured, bool installed, bool hasSettings = false, bool homepage = false, bool repository = false)
        {
            var versions = new[] { new PluginStoreVersion(version, $"plugins/{id}.zip", null, null, null, null) };
            var entry = new PluginStoreEntry(
                id, name, description, "Cockpit", version, versions, category, icon,
                homepage ? $"https://aicockpit.dev/{id}" : null,
                repository ? $"https://github.com/aicockpit/{id}" : null,
                featured, "2026-07-10");
            // installedVersion == latest ⇒ shown as installed and up to date (a green "Installed" pill),
            // null ⇒ available (the accent "Install" call-to-action).
            return new StorePluginRowViewModel(entry, PluginStoreConfig.Remote("https://store.aicockpit.dev/index.json"),
                installed ? version : null, isEnabled: installed, hasSettings: hasSettings);
        }

        return
        [
            Row("github-issues", "GitHub Issues", "Browse open GitHub issues across your repos (via the gh CLI) or one repo in a dedicated panel.", "Issue trackers", "1.8.0", "🐙", featured: true, installed: false, homepage: true, repository: true),
            Row("workflows", "Workflows", "A visual editor for cockpit workflows, and an engine that runs them: drop steps onto a canvas and wire them up.", "Automation", "0.22.0", "🔀", featured: true, installed: true, homepage: true, repository: true),
            Row("claude-bundled", "Claude Code", "Claude as a provider plugin (Fase 4). Runs the real interactive Claude TUI in a session panel.", "AI providers", "0.3.1", "🌸", featured: false, installed: true, homepage: true),
            Row("clock", "Clock", "The time and date, for a Dashboard workspace. Ships with the cockpit, so it is always there.", "Widgets", "1.0.0", "🕐", featured: false, installed: true),
            Row("system-monitor", "System Monitor", "CPU, memory and disk usage for a Dashboard workspace. You pick which stats show.", "Widgets", "1.0.0", "🖥", featured: false, installed: true),
            Row("git-status", "Git status", "A git indicator in every session — a coloured dot and the branch, so you always know the repo state.", "Productivity", "1.4.0", "🌱", featured: false, installed: true, hasSettings: true, repository: true),
            Row("transcript-search", "Claude Transcript Search", "Search everything you and the agent ever wrote in a Claude CLI session.", "Productivity", "1.2.0", "🔍", featured: false, installed: true, repository: true),
            Row("codex-provider", "Codex (ChatGPT)", "Adds Codex CLI as a selectable session provider, driven as a subprocess per session.", "AI providers", "0.2.0", "🧩", featured: false, installed: false, homepage: true, repository: true),
            Row("gemini-openai", "OpenAI-compatible", "Adds Gemini and OpenAI models as selectable session providers, keyed per profile.", "AI providers", "0.4.0", "✨", featured: false, installed: true, hasSettings: true, homepage: true, repository: true),
        ];
    }

    private static AppBuilder BuildHeadlessAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UseSkia()
            // The app's own font, for the same reason it takes the app's own fonts options: a render is only worth
            // looking at if it is of this program.
            .WithInterFont()
            .With(Program.CockpitFontOptions())
            .UseHeadless(new AvaloniaHeadlessPlatformOptions
            {
                UseHeadlessDrawing = false,
            });

    // The knowledge base staged over the app's own embedded documentation, with no plugin manager behind it —
    // the same index the running app builds, minus the plugins this build never loaded.
    private static Views.HelpWindow _Help(Core.Help.HelpAddress? address, string? arrivedFrom = null)
    {
        var help = new Services.HelpService([
            new Core.Help.HelpDocumentSource(Core.Help.HelpOwner.Core, typeof(Screenshotter).Assembly),
        ]);

        var window = new Views.HelpWindow(help);
        window.NavigateTo(address, arrivedFrom);

        return window;
    }

    private static Views.HelpWindow _HelpSearching(string query)
    {
        var window = _Help(null);
        window.SearchBox.Text = query;

        return window;
    }

    private static void _HoverActiveWorkspaceTab(Window window)
    {
        window.UpdateLayout();
        var tab = window.GetVisualDescendants().OfType<Border>()
            .First(border => border.Classes.Contains("workspaceTab") && border.DataContext is WorkspaceTabViewModel { IsActive: true });
        if (tab.TranslatePoint(new Point(tab.Bounds.Width / 2, tab.Bounds.Height / 2), window) is { } point)
        {
            window.MouseMove(point);
        }
    }

    private static void _ExerciseWorkspaceTabScrolling(Window window)
    {
        window.UpdateLayout();
        if (window.DataContext is not CockpitViewModel cockpit)
        {
            throw new InvalidOperationException("The tab scene has no cockpit view model.");
        }
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Single(control => control.Name == "WorkspaceTabsScroll");
        var right = window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "WorkspaceTabsRight");
        var strip = window.GetVisualDescendants().OfType<ItemsControl>().Single(control => control.Name == "WorkspaceTabStrip");
        var point = scroll.TranslatePoint(new Point(scroll.Bounds.Width / 2, 12), window)
            ?? throw new InvalidOperationException("The tab viewport has no window position.");
        var end = scroll.Offset.X;
        window.MouseWheel(point, new Vector(0, 2));
        window.UpdateLayout();
        if (scroll.Offset.X >= end)
        {
            throw new InvalidOperationException("The vertical wheel did not scroll the tabs left.");
        }
        var beforeArrow = scroll.Offset.X;
        right.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        window.UpdateLayout();
        if (scroll.Offset.X <= beforeArrow)
        {
            throw new InvalidOperationException("The right arrow did not advance the tabs.");
        }
        cockpit.Workspaces.SelectWorkspaceCommand.Execute(cockpit.Workspaces.Tabs[0].Id);
        window.UpdateLayout();
        if (scroll.Offset.X != 0)
        {
            throw new InvalidOperationException("Activating the first tab did not reveal it.");
        }
        cockpit.Workspaces.OpenWorkspaceAsync("scene.markdown", new("Replacement.md", "Replacement preview.md", Preview: true)).GetAwaiter().GetResult();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var lastIndex = cockpit.Workspaces.Tabs.Count - 1;
        var last = strip.ContainerFromIndex(lastIndex)
            ?? throw new InvalidOperationException("The replacement preview has no container.");
        if (last.Bounds.Right > scroll.Offset.X + scroll.Viewport.Width + 0.5)
        {
            throw new InvalidOperationException("The replacement preview is clipped.");
        }
        var previous = strip.ContainerFromIndex(lastIndex - 1)
            ?? throw new InvalidOperationException("The previous tab has no container.");
        var from = last.TranslatePoint(new Point(12, 12), window) ?? default;
        var to = previous.TranslatePoint(new Point(12, 12), window) ?? default;
        var draggedId = cockpit.Workspaces.Tabs[lastIndex].Id;
        window.MouseDown(from, Avalonia.Input.MouseButton.Left);
        window.MouseMove(to, Avalonia.Input.RawInputModifiers.LeftMouseButton);
        window.MouseUp(to, Avalonia.Input.MouseButton.Left);
        window.UpdateLayout();
        if (cockpit.Workspaces.Tabs[lastIndex - 1].Id != draggedId)
        {
            throw new InvalidOperationException($"Dragging a scrolled tab did not reorder it: {from} -> {to}; offset {scroll.Offset.X}; tabs {string.Join(", ", cockpit.Workspaces.Tabs.Select(tab => tab.Name))}.");
        }
        _HoverActiveWorkspaceTab(window);
    }

    private static void _OpenWorkspaceTabMenu(Window window, bool preview)
    {
        var tab = window.GetVisualDescendants().OfType<Border>().Single(border =>
            border.Classes.Contains("workspaceTab") && border.DataContext is WorkspaceTabViewModel model
            && (preview ? model.IsPreview : model.Name == "Projects"));
        var position = tab.TranslatePoint(new Point(tab.Bounds.Width / 2, tab.Bounds.Height / 2), window)
            ?? throw new InvalidOperationException("The workspace tab has no position.");
        window.MouseDown(position, Avalonia.Input.MouseButton.Right);
        window.MouseUp(position, Avalonia.Input.MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
    }

    private static Window _WorkspaceBulkCloseScene()
    {
        var registry = new WorkspaceTypeRegistry(new ServiceCollection().BuildServiceProvider());
        registry.Register(
            new Cockpit.Plugins.Abstractions.Workspaces.WorkspaceTypeRegistration("scene.markdown", "Markdown", context =>
            {
                if (context.InstanceKey == "Conventions.md")
                {
                    context.SetMarker(Cockpit.Plugins.Abstractions.Workspaces.WorkspaceMarker.Unsaved);
                }

                return new TextBlock { Text = context.InstanceKey };
            }),
            new PluginScenes.SceneStorage(),
            NullCockpitSessionObserver.Instance);
        var cockpit = new CockpitViewModel(workspaceTypeRegistry: registry);
        foreach (var session in cockpit.Sessions)
        {
            session.WorkspaceId = cockpit.Workspaces.Tabs[0].Id;
        }
        cockpit.Workspaces.CreateSessionsWorkspaceAsync("Research").GetAwaiter().GetResult();
        cockpit.Workspaces.OpenWorkspaceAsync("scene.markdown", new("Conventions.md", "Conventions.md")).GetAwaiter().GetResult();
        cockpit.Workspaces.OpenWorkspaceAsync("scene.markdown", new("Roadmap.md", "Roadmap.md", Preview: true)).GetAwaiter().GetResult();
        var plan = cockpit.PlanBulkClose(BulkClose.All, cockpit.Workspaces.Tabs[0].Id);
        return new ConfirmationDialog { DataContext = new ConfirmationDialogViewModel(plan.Title, plan.Message, $"Close {plan.Count}") };
    }

    private static Window _WorkspacePreviewTabScene(bool overflow = false)
    {
        var registry = new WorkspaceTypeRegistry(new ServiceCollection().BuildServiceProvider());
        registry.Register(
            new Cockpit.Plugins.Abstractions.Workspaces.WorkspaceTypeRegistration("scene.markdown", "Markdown", context =>
            {
                if (context.InstanceKey == "Notes.md")
                {
                    context.SetMarker(Cockpit.Plugins.Abstractions.Workspaces.WorkspaceMarker.Unsaved);
                }

                return new TextBlock { Text = context.InstanceKey, Margin = new Thickness(24) };
            }) { IconKind = Material.Icons.MaterialIconKind.LanguageMarkdownOutline },
            new PluginScenes.SceneStorage(),
            NullCockpitSessionObserver.Instance);
        var cockpit = new CockpitViewModel(workspaceTypeRegistry: registry);
        cockpit.Workspaces.OpenWorkspaceAsync("scene.markdown", new("Notes.md", "Notes.md")).GetAwaiter().GetResult();
        if (overflow)
        {
            foreach (var name in new[] { "Architecture.md", "Release checklist.md", "Meeting notes.md", "Roadmap.md", "Design decisions.md", "Getting started.md", "Troubleshooting.md", "Plugin guide.md" })
            {
                cockpit.Workspaces.OpenWorkspaceAsync("scene.markdown", new(name, name)).GetAwaiter().GetResult();
            }
        }
        cockpit.Workspaces.OpenWorkspaceAsync("scene.markdown", new("Ideas/depot-sync.md", "depot-sync.md", Preview: true)).GetAwaiter().GetResult();
        return new MainWindow { DataContext = cockpit };
    }

    private static MainWindow _WorkspacePluginDisabledScene()
    {
        var registry = new WorkspaceTypeRegistry(new ServiceCollection().BuildServiceProvider());
        registry.Register(
            new Cockpit.Plugins.Abstractions.Workspaces.WorkspaceTypeRegistration("scene.autopilot", "Autopilot", _ => new TextBlock { Text = "Autopilot" }),
            new PluginScenes.SceneStorage(),
            NullCockpitSessionObserver.Instance);
        var cockpit = new CockpitViewModel(workspaceTypeRegistry: registry);
        cockpit.Workspaces.OpenWorkspaceAsync("scene.autopilot").GetAwaiter().GetResult();
        registry.Unregister("scene.autopilot");
        return new MainWindow { DataContext = cockpit };
    }

    private static Window _WorkspaceFloatingScene()
    {
        var registry = new WorkspaceTypeRegistry(new ServiceCollection().BuildServiceProvider());
        registry.Register(
            new Cockpit.Plugins.Abstractions.Workspaces.WorkspaceTypeRegistration("scene.markdown", "Markdown", _ => new Views.Editor.MarkdownEditor
            {
                Text = "# md-editor-in-cockpit\n\nCapture an idea straight from the **Depot file browser**.\n\n## Wishes\n- A tab or a separate window\n- Saving writes back to Depot\n",
            }) { CanFloat = true },
            new PluginScenes.SceneStorage(),
            NullCockpitSessionObserver.Instance);
        var workspaces = new CockpitViewModel(workspaceTypeRegistry: registry).Workspaces;
        workspaces.OpenWorkspaceAsync("scene.markdown", new("Ideas/md-editor.md", "md-editor.md")).GetAwaiter().GetResult();
        if (workspaces.Active is not { } workspace || workspaces.BodyFor(workspace) is not { } body)
        {
            throw new InvalidOperationException("The floating-workspace scene opened no workspace body.");
        }
        workspaces.PopOutAsync(workspace.Id).GetAwaiter().GetResult();
        return new Docking.DockPanelWindow(workspace.Id, workspace.Name, body, boundsStore: null, "Put this workspace back in the tab strip")
        {
            Width = 900,
            Height = 560,
        };
    }

    private static Window _MarkdownEditorScene(int width, int height, Action<Views.Editor.MarkdownEditor> arrange)
    {
        var editor = new Views.Editor.MarkdownEditor
        {
            Text = """
                ---
                title: Edge cases
                tags: [md, test]
                ---
                # md-editor-in-cockpit

                Capture an idea straight from the **Depot file browser**, and see *right away* how it looks.

                ## Wishes
                - A new file in a chosen place
                - A tab or a separate window
                - Saving writes back to Depot with `baseChecksum`

                ## Tasks
                - [x] Mockup v001
                - [ ] Pick a route: native or webview

                Plain text with a footnote[^1] and a [reference link][depot].

                <details>
                <summary>HTML block</summary>
                This is raw HTML.
                </details>

                | Column | Meaning |
                |---|---|
                | A | Tables are drawn |
                | B | Click in one to see its source |

                ```csharp
                var x = 42;
                ```

                > A quote stays a quote.

                ---

                See [AC-1749](https://raymondkrahwinkel.myjetbrains.com/youtrack/issue/AC-1749).

                [^1]: This is the footnote.
                [depot]: https://depot.krahwinkel-it.nl
                """,
        };
        arrange(editor);
        return new Window { Width = width, Height = height, Content = editor };
    }
}
