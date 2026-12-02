# AI-Cockpit

On desktop, Options › 1Password installs the official `op` CLI (2.23.0 or later) into Cockpit's managed CLI directory.
The plugin verifies 1Password's detached PGP signature against its pinned signing key, plus Windows
Authenticode and publisher identity, before the shared installer makes the executable available.
The existing managed CLI updater keeps it current; Options shows the version, update controls and a retry
with the manual install page after a failure. This does not install anything system-wide.

`cockpit-operator-phone.notify_operator_phone` lets the assistant and live agent sessions ping connected phones
with a title (80 characters), short text (240), urgency (`normal` or `important`) and target (`assistant` or a
live pane id). The host supplies the sender name and limits each sender to three pings per minute. Never put
secrets or transcript in these fields. Depot delivers through the encrypted relay; the result counts streams
accepting a queued ping, not device delivery. There is no offline backlog or extra consent click.

Profiles have `GuardrailMode` (`Strict`, `Warn`, `Off`) and `GuardrailAllowedPaths` in
`cockpit.json`, editable under Manage profiles and Options. New profiles default to
`Strict`; existing entries without the mode default to `Warn`. Allowed paths default
to an empty list and must be absolute or start with `~/` (one per line in the editor).
They cannot contain the platform's path-list separator. Mode travels in the settings
carrier; paths stay local. Invalid or machine-specific paths imported from elsewhere
are skipped at launch with a log warning. Apply and Cancel stage both fields with the whole profile.
Organisation profiles may supply `guardrailMode`; policy.permissions.minimumGuardrailMode
can only make the effective mode stricter, without rewriting the local choice.
Every agent launch receives `COCKPIT_GUARD_MODE` and `COCKPIT_GUARD_ROOTS` (joined with
`Path.PathSeparator`): its working directory/worktree, session scratch, allowed paths
and `<CLAUDE_CONFIG_DIR>/plans` (default `~/.claude/plans`). Profile variables cannot
override these values. AC-2246 supplies this policy; enforcement follows in the other
AC-1908 tickets. Existing coding-tool confinement remains active.

Strict Claude profiles enable Claude Code's OS sandbox on Linux and macOS on TTY
and SDK, with the session write roots as literal `sandbox.filesystem.allowWrite`
paths. `autoAllowBashIfSandboxed` is enabled and `allowUnsandboxedCommands` is
disabled; bypass remains available. `permissions.allow: ["WebFetch(domain:*)"]`
allows all sandbox network hosts (Claude Code 2.1.186+); the runtime rejects a bare
`*` in `sandbox.network.allowedDomains`. `failIfUnavailable` is false: a launch
warning explains that commands run without OS isolation when it is unavailable.
The server image includes bubblewrap and socat. Windows, Warn and Off are unchanged.

Strict Codex profiles use `workspace-write` on TTY and app-server, including session
scratch, allowed paths and the repository's git common directory as writable roots,
with network access enabled. An explicit `read-only` choice remains read-only.
Warn and Off keep the profile's existing sandbox. Approval policy and the Windows
sandbox implementation are unchanged.

**Known limitation (AC-2249):** Codex 0.167.0 protects the gitdir referenced by a
worktree's `.git` file, even when it is covered by writable roots. See
[`protocol/src/permissions.rs`, `default_read_only_subpaths_for_writable_root`](https://github.com/openai/codex/blob/rust-v0.167.0/codex-rs/protocol/src/permissions.rs).
On Windows with `unelevated`, all three local probes failed with `index.lock:
Permission denied`: without the git common directory, with it, and with both the
common directory and the exact worktree gitdir. Therefore Strict skips its sandbox
override in linked worktrees (`gitdir != common dir`) and keeps the profile's
sandbox, logging the reason once at launch so commits remain possible. Path guards
and detection from the other AC-1908 tickets remain the protection there; the Codex
OS sandbox is not tightened in that case. Ordinary checkouts and non-git folders
still receive the strict sandbox.

Assistant Options controls spoken answers independently of text chat. `assistant.speechMode`
(`Full`, `Summary`, `Short`; default `Short`), `assistant.speechMethod` (`Assistant`, `Profile`,
`Rules`; default `Assistant`) and `assistant.speechProfileLabel` (optional existing profile label)
are local `cockpit.json` settings, deliberately excluded from the settings carrier. Apply saves
them; Cancel discards edits. Older configurations without these keys use Short + Assistant.
Full streams speech; the shorter modes wait for the completed answer. AI shortening sends the
answer and profile context to the selected profile through a private generation route, with up to
three seconds of extra waiting. An unavailable, missing or unsafe profile falls back to built-in
shortening and reports why. The speech text never enters the chat, copy or export. Read full reply
aloud on an assistant answer stops current speech and private generation, then reads that answer
in full, regardless of the selected mode. Speech uses sentence language cues for Dutch, English
and German; short ambiguous sentences use the preceding language, starting each batch with the
configured read-aloud language. Adjacent sentences in the same language share one segment.

The host checks live sessions every 30 seconds for failed turns, unanswered permissions,
abandoned processes when a session is neither Busy nor WorkingBackground, and panes that disappear
before finishing. Plain terminals are excluded. It sends at most one inbox message per tick to the
assistant, with transcript context, and leaves each incident quiet
until it clears. An event armed through `watch_session` is handled by that watch instead.
`Notifications.MonitorMessagesPerHour` in `cockpit.json` caps these messages over a rolling hour
(default 12; nonpositive values use the default). Findings over the cap are held until room returns.
This preference travels with the Notifications settings carrier and is preserved by Options Apply/Cancel.

Profiles expose **Supports images: Auto / On / Off** near the model selector. `Profiles[].ImageInputMode`
in `cockpit.json` defaults to `Auto` when absent. `On` and `Off` override model facts across model changes;
`Auto` uses the service API, then an exact OpenRouter model reference, then off. Expired facts are unknown.
Images require a driver with image transport. The dialog and `model_options` show the effective result and source;
saving the profile refreshes its running sessions. This profile preference travels through the settings carrier;
projects remain excluded. Options stages it as part of the profile, so Cancel discards edits.

CI draait alleen op PR naar staging en bij een release; de poort voor main is scripts/local-gate.sh

[![License: Apache 2.0 + Commons Clause](https://img.shields.io/badge/License-Apache_2.0_%2B_Commons_Clause-blue.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4.svg)](https://dotnet.microsoft.com/)
[![Avalonia](https://img.shields.io/badge/Avalonia-12-8B44AC.svg)](https://avaloniaui.net/)

**Run several AI coding sessions side by side, in one window.** Each session runs under its own profile — and
with it its own provider, model, permission mode and transcript. Claude Code, a local Ollama or LM Studio model,
or a provider added by a plugin: they all run as panes in the same cockpit.

![The cockpit running a session: a streaming transcript with markdown, collapsible tool calls and a permission prompt, with the other sessions in the sidebar](docs/images/cockpit-session.png)

> **Status: 0.3.0, pre-1.0, in active development.** Expect breaking changes between commits; there are no
> releases yet. Deliberately still 0.x: under 1.0 semver promises nothing, which is the honest state of a thing
> whose plugin contract is still moving. Built and tested on Windows and Linux (Fedora).

### Test and build run limits

Options › Sessions stages this machine's maximum parallel heavy runs and CPU/memory ceilings until Apply;
Cancel discards edits. `heavyRuns` in `cockpit.json` also works on servers without a UI:
`MaxParallelRuns` defaults to `0` (automatic, the existing resource-based admission),
`CpuCeilingPercent` to `75`, and `MemoryCeilingPercent` to `85`.
A positive maximum adds a limit to the existing resource checks. With no run active, the first heavy run
can start regardless of these limits. Light and operator runs retain their existing admission rules.
Queued runs start strictly in arrival order, regardless of purpose or time spent waiting.
Light and operator-started runs still start immediately. Legacy `AgingMinutes` settings are ignored.
Queued runs show the reason in Test runs. Overload failures can lower the resource ceilings.
These settings stay on this machine and are excluded from the settings carrier.

## Why

Claude and Codex TTY child history uses the shared `plugins-dev/_shared/HookRelay` .NET helper.
Building either provider also builds and copies its `HookRelay/` subprocess. Store packages publish
this helper self-contained per RID, using the existing `store.json` subprocess pipeline. A normal
developer build uses the installed .NET SDK; an installed plugin needs no global `dotnet` command.
The native CLI asks once to trust the two Cockpit subagent hooks. Their command stays stable across
sessions; only the journal environment variable changes. Trust is never bypassed. A changed install
path or hook definition can require trust again. Claude's statusline and an explicit Codex resume id
can recover history without live hooks; an unbound Codex launch waits for its first trusted child hook.

The `cockpit-browser` endpoint supports session-owned tabs with `browser_open_tab(url, purpose)`
and `browser_list_tabs`. Use `browser_read_tab` (text/tree) and `browser_screenshot_tab` with the
returned opaque id. An authenticated session is required; each browser run has separate ownership.
`purpose=self` stays hidden; `purpose=operator` currently reports presentation `unavailable`.
Downloads are denied before navigation. AC-1839 ticket C must add redirect, popup, file-chooser
and protocol enforcement before ticket B's controls go live.

AC-1870's local gate is the Release solution, Browser plugin and Browser test-project builds with
`-warnaserror`, filtered `AgentOwnedTabTests` and existing `Agent*` isolation tests, the test-count
check, and local mutation/revert counterchecks. No full suite is required for this ticket.

Running more than one AI coding agent at once means a terminal per agent. Nothing tells you which one is waiting
for you, which one is still working, and which one finished ten minutes ago — you go and look. Each terminal is
its own island: its own login, its own MCP setup, its own scrollback.

The cockpit makes that one surface. Every session's status (busy / waiting / needs attention / done) is visible
at a glance, a session that needs you raises a toast — or pings you on Discord when you are away from the machine
— and switching between sessions is a keystroke. Profiles, MCP servers, permissions and shortcuts are configured
once and apply to whichever provider you start a session on.

## Providers

A profile's provider is chosen when the profile is created and fixed from then on, so the session UI renders
exactly the controls that provider supports — and no dead ones.

| Provider | Kind | Session modes | Notes |
|---|---|---|---|
| **Claude Code** (`claude` CLI) | built-in | SDK + TTY | Native tools, permission prompts, live model/effort switching |
| **Ollama** | built-in | SDK | Local models over the OpenAI-compatible `/v1` endpoint |
| **LM Studio** | built-in | SDK | Local models over the OpenAI-compatible `/v1` endpoint |
| **OpenAI-compatible** | plugin | SDK | Gemini, OpenAI, Groq, Mistral, Cerebras or any endpoint with a custom base URL |
| **Codex CLI** | plugin | SDK | Driven as a subprocess per turn (`codex exec --json`, resumed for follow-ups) |

Every provider — built-in or plugin — sits behind one internal session-driver seam and advertises its own
capabilities (tools, permissions, live model switch, vision, ...). Adding another one is a plugin, not a fork:
see the [plugin docs](#documentation).

## How it works

**Open** on a connected server starts an ordinary Cockpit window for that server
(`Cockpit --remote <server>`). Admin links open its Options › Servers category;
plugin settings links open that plugin's ordinary Options category, or the Plugin store
when its UI is unavailable. There is no separate admin panel. Connect keys, their scopes
and certificate pins stay unchanged. Swarm pairing and enabling the node endpoint remain
local to the server; remote internal-network exceptions must stay within private address space.

File-source plugins can register `IFileSourceProvider` through `ICockpitHost.AddFileSource`
(host 0.136.0, Abstractions 3.45.0). The host handles snapshot reads and conditional writes on the
plugin's existing channel, including remote server relays. The initial channel limits file content to
1 MiB. See the [file source contract](docs/plugins/FILE-SOURCES.md) for ownership and conflict semantics.

From host 0.191.0, plugins can create Sessions desks and rename their own desks by id. The host
stores the optional `Workspaces.Workspaces[].PluginOwnerId` field in `cockpit.json` so ownership
survives restarts. The field is local host state. See [session desks](docs/plugins/API-REFERENCE.md#session-desks).

Host 0.137.0 (Abstractions 3.45.0 / UI 3.17.0) adds host-owned Markdown file workspaces.
In Depot files, Open views a Markdown document, Edit enables changes, and New Markdown file opens a
draft in the chosen folder. Save or Ctrl+S writes with the original checksum. Pop out and Dock back
keep the same text and undo history. Closing warns about unsaved changes; unsaved text is not restored
after restart. A source conflict preserves local text for the later conflict-resolution flow.

Depot notes also display standalone relative Markdown images in previews, pinned tabs and the live
editor. Paths are relative to the note's folder in its project; source mode and saving preserve the
original Markdown. PNG, JPEG, GIF and WebP previews support up to 2 MiB and 16 megapixels per image.
Unavailable images show their alt text. Reload checks for replacements; signing out or changing a
connection clears private previews. This requires Depot's authenticated artifact-byte endpoint.

The cockpit does not talk to any model API of its own accord. A session is a driver: it spawns the provider's own
client, or speaks to the provider's own endpoint, under your own login and your own credentials — which the
cockpit never reads, stores or transmits.

**A Claude session** drives the **official Claude Code CLI**. In SDK mode `claude` runs as a headless child
process speaking `stream-json` over stdin/stdout; authentication is whatever your normal `claude /login` produced,
and the cockpit only ever checks that a login exists. Permission prompts work through the CLI's own extension
point: the cockpit registers itself as an MCP `--permission-prompt-tool`, so Claude asks the cockpit before
running a tool, exactly like the interactive CLI would ask in a terminal.

**A local-model or plugin session** speaks that provider's HTTP protocol (or runs its CLI), runs its own tool loop
against the MCP servers you enabled for it, and asks for approval through the same Allow/Deny UI.

### Session modes: SDK and TTY

Two ways to run a Claude session, picked per session in **+ New session** (defaults to TTY; forced to SDK for every
other provider, since only the Claude CLI has an interactive TUI):

- **SDK** — the headless mode: the cockpit parses the event stream and renders its own chat transcript (markdown,
  collapsible tool calls, copyable JSON results, live model/effort switch, Stop-to-interrupt).
- **TTY** — the *real* interactive `claude` terminal UI, embedded via a pseudo-console (ConPTY on Windows,
  `Porta.Pty` cross-platform) and rendered with an adjustable font. No stream-json parsing — you get the actual CLI
  experience inside a cockpit pane.

## MCP

- A **shared MCP-server registry** (Options → MCP servers) holds every configured server, each scoped to **All**
  sessions, **local-only** (Ollama/LM Studio), or **Claude-only**.
- **Per-session selection** — checkboxes in the New-session dialog pick which registered servers a given session
  actually gets.
- Two fan-out paths consume the registry: the **Claude fan-out** (serialized into `--mcp-config`, alongside the
  cockpit's own permission-prompt server), and a **local tool-loop** (a direct MCP client, stdio/HTTP) for
  local-model sessions.
- An **approval gate** wraps every tool the local tool-loop exposes, so a local-model session asks Allow/Deny
  through the same UI Claude's permission prompts use.
- **YouTrack MCP** — the YouTrack plugin registers each configured instance's JetBrains remote MCP endpoint into
  the shared registry automatically, so a session gets YouTrack tools with no manual server setup.

## Delegation — a session handing work to another profile

A running session can hand a task to a *different* profile through the cockpit's own **`cockpit-orchestrator`**
MCP server: an expensive model can pass the mechanical half to a local one, or a Claude session can ask a
Codex profile for a second opinion.

Every profile decides its own terms — whether it is a target at all, what it says it is good for, which work it
accepts, how many tasks at once, and whether it may delegate onwards. The rules live in the engine rather than
in the tool definitions, so they hold however it is reached. A profile that has not opted in is invisible: a
calling agent cannot delegate to what it cannot see.

- **Nothing runs unwatched.** Delegated tasks are listed live in the cockpit, with their output, and you can stop
  any of them. Invisible background agents are exactly what this project does not do.
- **A per-profile task timeout.** A delegated session has nobody watching it, so a model that loops or waits on
  something that never comes would hold the profile's slot and keep drawing on its provider until the app closed.
  A task that outruns its limit is stopped, reported *with the reason*, and its slot handed on.
- **An audit log** beside `cockpit.json` records what was delegated to which profile and how it ended, refusals
  and their reasons included — the task list only lives as long as the app does.

## Voice

- **STT (dictation):** Whisper.net transcription with automatic backend selection — CUDA, then CUDA12, then
  Vulkan, then CPU, honoring an explicit override. The order is per-platform and checked against the natives the
  runtime packages actually carry: **Vulkan is offered on Linux as well as Windows** (it ships `linux-x64`), and
  macOS gets the CPU tail alone, because its GPU path is Metal — which is not a separate runtime at all but rides
  inside the CPU one, already accelerated on Apple Silicon.
- **Nothing GPU-shaped is downloaded until a machine turns out to need it.** The GPU runtimes are fetched on
  first use rather than bundled for every platform, which took a self-contained `win-x64` publish from **1.8 GB to
  294 MB** (measured, both ways, on one machine). The model (`large-v3-turbo`, ~1.6 GB) is fetched on first
  dictation and cached, and unloads again after five minutes with nothing to transcribe — it is 1.5 GB resident,
  which is a lot to hold on a machine also running local models. Details and the measurements:
  [binary size & on-demand runtimes](docs/binary-size-and-on-demand-runtimes.md).
- **Open-mic mode:** continuous listening with Silero VAD-based endpointing (configurable silence timeout) — no
  push-to-talk needed.
- **Wake word:** Options → Voice can filter always-listening speech using the existing local transcription.
  Set comma-separated variants such as `Zyra, Zira`. The first matching whole word anywhere in an utterance
  is used, ignoring case, accents and punctuation. `Zara` and `Computers` do not match `Zyra` and `computer`.
  Only the text after the match is sent to the assistant; preceding text and utterances without
  a match are discarded without being logged. A match with nothing after it admits the next utterance for
  8 seconds by default.
  In `cockpit.json`, `Assistant.WakeWordEnabled` defaults to `false`, `Assistant.WakeWord` (the variant list) to `computer`,
  and `Assistant.WakeWordListeningSeconds` to `8` (1–30 seconds). These preferences stay local and are excluded
  from `SettingsCarrierWhitelist`, like the existing assistant voice settings. The indicator identifies the filter.
- **Push-to-talk:** a configurable key (default `F9`); optionally a **global hotkey** that works even when the
  cockpit isn't focused (a low-level keyboard hook on Windows, the XDG global-shortcuts portal on Wayland/Linux),
  paired with a small **desktop overlay** showing listening/transcribing state and a live waveform.
- **TTS (read-aloud):** replies can be read aloud via sherpa-onnx running **SupertonicTTS** — one multilingual voice
  speaks both Dutch and English, with automatic per-language pronunciation within a single reply, and a choice of
  reading verbatim, rewritten into natural speech, or summarized to the essence.
- **Audio ducking (Windows and Linux):** Options → Assistant → Speech can lower other apps while the assistant
  speaks. `Voice.DuckOtherAudioWhileSpeaking` defaults to `false` (no OS audio calls while off);
  `Voice.DuckingLevel` defaults to `0.4`, a fraction of Cockpit's OS session volume, clamped to 0–1.
  Cockpit at 80% with a 50% setting caps other apps on the same output at 40%; quieter apps stay quiet.
  Volumes return about 500 ms after speech ends, unless changed by the operator. `audio-ducking.json`
  journals original volumes before changing them and recovers them on the next enabled start after a crash.
  Missing streams stay journalled for a later recovery. These settings stay local and are excluded from
  `SettingsCarrierWhitelist`. macOS and machines without audio show a disabled option with an explanation.
- All voice features are **opt-in and fully local** — no audio leaves the machine.

## Plugins & plugin store

- Plugins are .NET assemblies loaded from `plugins/` under the config directory, each implementing one interface and
  contributing settings, sidebar buttons/sections, dialogs, **session providers**, **dashboard widgets**, shortcuts
  and/or MCP servers through a host facade.
- The host owns the operator's time entries and one persistent stopwatch in `own-time-entries.jsonl`; plugins use the
  shared `ICockpitTimeEntries` contract instead of keeping a second copy in plugin settings.
- A plugin can read the projects as id and name (`GetProjectsAsync`) and which project a session belongs to
  (`ICockpitUiHost.ActiveProjectId`, `GetSessionProjectIdAsync`), on the desktop and on a server alike.
- A plugin can hand a running session a prompt (`ICockpitActions.SendPromptToSessionAsync`), but only through the
  host's own confirmation card, which shows the plugin, the session, the reason and the text and is never skipped.
- **Install from zip**, then **Review & enable**. First load requires explicit **consent** (name/version/author/path/
  hash shown, "runs unsandboxed" warning); the entry assembly's **SHA-256** is pinned, so later tampering re-prompts.
- **Plugin store dialog:** categories, searchable cards, a detail panel with version history and rollback — reusing
  the same download → SHA-256-check → consent → enable pipeline as a manual zip install. A default store is
  pre-seeded ([AI-Cockpit-Plugins](https://github.com/raymondkrahwinkel/AI-Cockpit-Plugins)); add your own under
  Options → Plugins.
- A periodic **update check** raises a toast when a newer version of an installed plugin is available.
- Enabling/disabling/installing a plugin needs a **restart** (a loaded assembly can't be unloaded); a "Restart
  cockpit now" button appears once one is pending. Settings changes do not.
- **A crash while starting cannot lock you out.** Each start keeps `startup-attempt.json` in the state root until
  it has been up 30 s after the restore, or until it quits. A plugin is turned off only when two consecutive
  unfinished starts were both reopening its panel or tab; the sticky **Turn back on** notification explains why.
  This recovery state is separate from the operator's own disabled choice and stays on that machine. With no plugin
  named, the second unfinished start in a row starts in **safe mode** (as `--safe-mode`), and the next good start
  ends it.

## Workspaces & dashboards

![A Dashboard workspace with two Clock widgets, the workspace tab strip above it and the sidebar collapsed to its rail](docs/images/cockpit-dashboard.png)

A **workspace** is a named, persisted pane layout, switched from a strip of tabs above the grid. There are two
kinds, and the kind decides what a workspace can hold — so there are no dead controls, and widgets never end up
mixed into a grid of sessions:

- **💬 Sessions** — the work surface: your AI sessions (each optionally isolated in its own git worktree), plus
  plain terminal panes (`pwsh`/`bash`/…) beside them, arranged the way you left them.
- **📊 Dashboard** — a grid of **widgets**, for what you want to glance at rather than talk to.

On Windows, **New administrator terminal (separate window)** uses the standard UAC prompt for work such as `diskpart`. It is intentionally outside Cockpit's terminal panes; see [Administrator terminal](docs/elevated-terminal.md) for its security and lifecycle limits.

Tabs are reorderable by dragging and renamable in place; Ctrl+Shift+Left / Ctrl+Shift+Right walk between them.
Closing a workspace with running sessions asks first, and says what it is about to stop. A workspace can override
the global layout choice or follow it, which is its own setting rather than something Options decides for every
desk at once.

On a local Sessions workspace, use **Manager** in the tab or sidebar workspace context menu to choose an AI
session on that workspace. Cockpit saves the selection as the optional per-workspace `ManagerPaneId` in
`cockpit.json`. The assistant manages the workspace by default and takes over again if the chosen session
closes or moves to another workspace.

Widgets are dragged, dropped and resized freely on the dashboard's grid — drop one on another and they swap;
leave a hole and the next widget you add reuses it. Drag one onto another dashboard's tab and it moves there,
settings and all. Each placed instance keeps its own configuration, so two System Monitors side by side can watch
different things. A dashboard **exports to a file** and imports back, with credentials scrubbed on the way out.

Every widget comes from a plugin — the core owns the grid and the pane chrome and knows nothing about what a
widget shows. Two ship as worked references: **Clock** (with the app) and **System Monitor** (from the store).
See the [design note](docs/workspaces-widgets-terminals.md) and the
[SDK's widget section](docs/plugins/PLUGIN-SDK.md#widget-plugins--a-pane-on-a-dashboard-workspace).

## UI

![Options → Shortcuts: every action, including switching sessions, is rebindable](docs/images/cockpit-shortcuts.png)

- **Layout:** adaptive grid, single-session, or stacked-vertically — globally, or overridden per workspace; a
  **draggable sidebar** shows every session's live status, and a **«** collapses it to a slim rail.
- **Transcript:** markdown rendering (headings, syntax-coloured code blocks, tables, lists), tool calls collapse to
  headers with their results underneath, JSON results get a copy button, pasted images drop straight into the
  conversation.
- **Keyboard:** every app action — new session, zoom, transcript search, the command palette (Ctrl+K), the Agents palette (Ctrl+Shift+A), switching
  sessions (Ctrl+Up / Ctrl+Down) — is a **rebindable shortcut** in Options → Shortcuts, as are the ones plugins
  contribute. Clearing a gesture unbinds it. The Agents palette, a compact board of all your agents, can be switched
  off, and its dock-rail icon chosen, in Options → Agents overview; the key it is bound to now stands in the
  Agents panel's head, and the panel's floating window shows it under the name.
- **Notifications:** an OS toast when you're at the machine, or a **Discord webhook** when you're away (presence from
  idle time + lock state) — fired when a session starts needing attention. A session that has been finished and
  quiet for a while can announce that too, though it is off by default: the interesting moment is usually the
  answer, not the silence after it.
- **What a session is spending:** a TTY session's header shows how full its context window is and how much of the
  five-hour and weekly allowance is gone — three small bars that turn amber past 60% and red past 85%. The numbers
  come from Claude's own statusline, which is the only place the allowances are readable at all; a statusline you
  already configured keeps running underneath.
- **What the cockpit is spending:** it samples its own and each session's process tree, and says so when the total
  gets heavy — pointing at the largest session rather than just the number, because "close something" is only
  useful advice if you know what.
- **Resuming:** a new session can pick up an earlier conversation by id, and a plugin can register a **picker** so
  you search and choose one instead of typing an id.
- **Update check:** the cockpit looks for a newer build on the channel you pick (stable or nightly) and raises a
  toast. A check that could not run says so rather than reporting "up to date", which is a lie you would believe.
- **Transcript search** across sessions (a bundled plugin, not core), an **About** dialog, and minimize-to-tray on
  close.

## Security

Every session uses its own loopback MCP gateway, including a fresh installation without `cockpit.json`.
Codex SDK and TTY launches enable live MCP tool-list updates. For the `cockpit` gateway only,
profiles choosing `approvalPolicy=never` or `bypassPermissions` also approve native MCP tools;
stricter profiles keep Codex's approval prompts. Sandbox and approval-policy are unchanged.
Cockpit supplies one `cockpit` endpoint and a session key; upstream credentials and headers stay in Cockpit.
The in-process tool-loop uses the same live session set. Old gateway-switch settings are ignored.
If the gateway cannot start or its launch configuration cannot be prepared, the session reports a start
failure and Cockpit logs the cause. There is no direct-server fallback.
Live refresh and MCP-set restore use the gateway. The gateway's `call_tool`
uses the provider's canonical-name authorization and the session ceiling; calls needing permission
are refused and exposed at once under their `mcp__cockpit__` name for a direct call. Providers can implement
`IPluginMcpToolAuthorization` to authorize fallback calls without a prompt; Codex does so only in SDK sessions
whose thread runs `never` with `danger-full-access` or an external sandbox. Codex TTY sessions call the tool
directly, as Codex clients see it: `-` in the name reads `_`. When tools then read alike, the refusal gives
no call name and asks to find the tool by name. Their own name stays as it is, so per-tool rules in the Codex
config keep matching.
Unknown provider policies refuse fallback execution.
Stdio servers also run behind the gateway, with a separate process per session and the
session's working directory, profile variables and scratch directory. Host-controlled credentials are
removed. Windows uses a kill-on-close Job Object; Linux uses util-linux `setpriv` and `setsid`
(`/usr/bin`) plus `/bin/kill` to stop the upstream process group if Cockpit dies. Without these tools,
it logs one warning and starts upstream processes without the OS wrapper, relying on stdin closure.

Your API keys, MCP bearer tokens and the plugins' tokens live in `cockpit.json`. What the cockpit does about that:

- **Owner-only files.** `cockpit.json` and everything beside it is written `0600`, in a `0700` directory. Nothing
  credential-bearing is left where the umask puts it.
- **Encryption at rest, optional.** Options → Security encrypts every credential in the file (AES-256-GCM) with a
  key derived from a password you set. The cockpit then asks for it at startup. Nothing about that password is
  stored anywhere — which is what makes the file worthless to whoever copies it, and what makes forgetting it
  final. Turning it off is the exact reverse; there is a way back in that clears the credentials and keeps
  everything else.
- **Nothing half-written.** Every save is written whole and renamed into place, keeping the previous version as
  `.bak` — a crash cannot leave you with half a config, and an unreadable one is recovered rather than started
  over empty.
- **Backup and restore.** One zip holds the whole cockpit — settings, profiles, plugins and everything they
  stored — with the credentials **stripped by default**, so a backup is safe to keep where backups get kept
  (include them deliberately if you want them). A restore is destructive and therefore all-or-nothing: the
  archive is read and checked in full before anything is replaced.
- **Where the boundary actually is.** This protects the *file*, not a running cockpit: while it is unlocked the
  credentials are in memory and are handed to the sessions and tool servers that need them, and a plugin you
  installed runs **inside** the app with your rights and can read them. Plugin isolation is a type boundary, not a
  security one. The boundary is the install — which is why the store asks for consent and pins a checksum.
- **Consent for risky actions.** Beyond the install boundary, a shell command, a session hand-off with your
  rights, or arbitrary egress that a plugin or workflow step takes can be gated behind an explicit Approve/Deny
  prompt that shows the **literal action** — and a remembered approval is bound to that exact action from that
  exact source, so it never silently carries to a different action, a different plugin, or a dangerous action. A
  shared host-side facility the workflow and terminal integrations build on.

## Install / run

```
dotnet run --project src/Cockpit.App
```

Debug startup and the dev-plugin watcher refresh approved, installed plugins from
`plugins-dev/<plugin>/bin/Debug/net10.0/`, including subdirectories such as `Subprocess/` and `runtimes/`.
The same files are copied and hashed, so a changed child executable is refreshed and re-pinned too.
The host's shared contract assemblies are excluded at the plugin root; a child process keeps its own dependencies.

For a browser check without clicking, use the existing workspace restore: keep a `browser.tab` workspace in
`workspaces.workspaces` in the isolated state's `cockpit.json` and set `workspaces.activeWorkspaceId` to its id.
With the Browser plugin already approved and enabled, startup restores that active workspace and starts CEF.
Its existing plugin data can select a fixed page: `plugins.browser.data.startupMode` is the JSON string `"2"`
(Start page), and `plugins.browser.data.startPage` is a JSON-encoded URL string. For example, the stored value
`"\"https://example.com\""` opens that page. Edit an isolated config only while its dev-app is stopped.

Or build and launch the produced executable directly — the app is designed to run **detached**, with no attached
console: all logging goes to a file logger rather than stdout.

On Windows a build or publish of `Cockpit.App` also builds `src/Cockpit.Notify` and puts `Cockpit.Notify.exe`
beside the app. That small helper shows a plugin's silent notification and reports its click, which the
cross-platform app itself cannot hear. `src/Cockpit.Hello` is built the same way and puts `Cockpit.Hello.exe`
beside it: the Windows Hello unlock (KeyCredentialManager), which needs Windows 11 24H2 or later. Both helpers use
the same Windows SDK projection (`WindowsSdkPackageVersion` 10.0.26100.87), so a publish carries one
`Microsoft.Windows.SDK.NET.dll`; keep the two in step. Neither is in `Cockpit.slnx`, and Linux and macOS never build them.

Create a session via **+ New session**: pick a profile, permission mode, model and effort. Settings live in
**`cockpit.json`** — `%APPDATA%\Cockpit\cockpit.json` on Windows, `~/.config/Cockpit/cockpit.json` on Linux and
macOS. Profiles, layout, voice, shortcuts, always-allow rules, the MCP registry and plugin state all live in that
one file, alongside `plugins/`, `logs/` and the previous version of the config (`cockpit.json.bak`).

Op Windows staat **Voorkeur-GPU** onder Options › Algemeen. De standaard **Automatisch** geeft
voorrang aan een discrete GPU. De keuzelijst toont de gedetecteerde GPU’s op naam. Sla de keuze op
en herstart Cockpit. `Rendering.GpuDeviceName` in `cockpit.json` bevat de gekozen apparaatnaam
of een lege waarde voor **Automatisch**. Als de gekozen GPU ontbreekt, toont Options de terugval
naar Automatisch. De voorkeur is machinegebonden en blijft buiten de settings carrier.

De voorkeur geldt voor het Avalonia-venster, Chromium dat Cockpit voor agents start en Chromium
dat rechtstreeks als Verify-commando is ingesteld. Op Windows krijgen Verify-scripts
`COCKPIT_CHROMIUM_GPU_ARGS` mee als spatiegescheiden argumenten voor eigen Chromium-starts.
Gebruik die als `args` bij Playwright en laat eventuele conflicterende GPU-argumenten weg.
De Browser-plugin meldt software-rendering van agent-Chromium in het Cockpit-log.

Plugins can supply runtime plugin stores with request-time credentials. Manage stores shows these sources with
Hide/Show instead of Remove. `HiddenPluginStoreSources` is a string array of hidden source keys (default empty),
saved immediately by Manage stores; Options Apply/Cancel does not change it. This machine-local preference is
excluded from settings carriers. Runtime store descriptors and their tokens are never stored in config or backups.

Notification sounds are configured under `Notifications.NotificationSoundsEnabled`,
`NotificationSoundOnSessionFinished`, `NotificationSoundOnNeedsAttention`, `SessionFinishedSound`,
`NeedsAttentionSound`, `SessionFinishedCustomSoundPath`, `NeedsAttentionCustomSoundPath` and
`NotificationSoundVolume`. Custom files must be 16-bit PCM WAV files. The three bundled sounds come from
Kenney's CC0 **Interface Sounds** pack; its `License.txt` is shipped beside them.

The `debug` section accepts `uiFreezeThresholdSeconds` (default 5, minimum 2) and
`renderStallThresholdSeconds` (default 15, minimum 1). Invalid values use the defaults.
These warning thresholds take effect after restarting Cockpit; recovery thresholds stay unchanged.
On Windows, the first UI freeze warning in an episode also logs up to 40 managed stack frames
(type and method names only), at most once every five minutes. ClrMD uses an in-memory PSS snapshot;
no dump is written. Linux and macOS keep the counters and thread states without stack capture.

Each **Claude** profile can point at its own **`CLAUDE_CONFIG_DIR`** (e.g. a work vs. a personal account), so two
sessions can run under two different logins at the same time.

Every nightly and release ships **one thing per platform, and it is the thing you run** — no unpacking a zip of
loose DLLs and hunting for the executable:

| Platform | Download | Update |
|---|---|---|
| **Windows** | `AI-Cockpit-win-stable-Setup.exe` — installs per-user, or `…-Portable.zip` to unpack and run | From inside the app, once installed |
| **macOS** | one command, see below — or `ai-cockpit-*-macos-arm64.dmg` (Apple Silicon) / `ai-cockpit-*-macos-x64.dmg` (Intel) to drag by hand | Run the command again |
| **Linux** | `ai-cockpit-*-x86_64.AppImage` — one file, or the tarball for a server | Overwrite the AppImage |

None of them need a .NET runtime installed. Your settings live in `cockpit.json` (see below), not next to the
binary, so replacing the binary keeps everything — and so does switching between these forms.

Only a copy the Windows installer placed can update itself; a portable folder, a tarball or your distribution's
own package cannot, and the Updates tab says so rather than offering a button that would do nothing.

> **Upgrading a Windows install made with `ai-cockpit-…-win-x64-setup.exe`?** That installer put the cockpit in
> `Program Files`. The current one installs per-user and does not adopt that location, so the two are separate
> installations: run the new Setup once, then remove the old entry from **Settings → Apps**. Nothing of yours
> moves — everything lives in `%APPDATA%\Cockpit`, beside neither of them.

> **macOS — install with this, not with the .dmg:**
>
> ```
> curl -fsSL https://raw.githubusercontent.com/raymondkrahwinkel/AI-Cockpit/main/scripts/install-macos.sh | bash
> ```
>
> The installer selects the Apple Silicon (`arm64`) or Intel (`x64`) build for this Mac.
>
> The app is ad-hoc signed but not notarized, and Gatekeeper refuses a *quarantined* copy of such a bundle
> outright — "is damaged and can't be opened", with no "Open Anyway" to click. That flag is written by whatever
> program downloaded the file: a browser sets it, `curl` does not. So the command above installs a copy that
> never had one, and the app opens on a double-click. The nightly has no `.app.zip`, so this takes the latest stable; a nightly comes in through the in-app update channel.
>
> Took the `.dmg` and hit "is damaged" already? Remove *only* the quarantine flag:
>
> ```
> xattr -dr com.apple.quarantine /Applications/AI-Cockpit.app
> ```
>
> Not `xattr -cr`, which earlier versions of this README recommended: that clears *every* extended attribute,
> and `codesign` stores the signature of each managed .NET assembly in one — so it leaves the app unsigned
> ("code object is not signed at all"), which is the identity macOS hangs the microphone permission on.

### Linux

The **AppImage** is one file: make it executable and run it.

```
chmod +x AI-Cockpit-*-x86_64.AppImage
./AI-Cockpit-*-x86_64.AppImage
```

> An AppImage mounts itself with FUSE. On a distribution that ships only fuse3 (most of the recent ones do) you
> either install `libfuse2`, or run it with `--appimage-extract-and-run`, which unpacks to a temp directory and
> needs nothing at all. That is an AppImage thing, not a cockpit thing, and it is worth knowing before you
> conclude the build is broken: without FUSE it exits silently.

Prefer the tarball — for a server, or to feed a package build — and want the app in your application menu?
`scripts/install-linux.sh` publishes the app and adds a desktop entry with its icon. `scripts/package-appimage.sh`
builds the AppImage itself, from a publish directory or from scratch.

### macOS

macOS reads an app's identity from its bundle, so the cockpit ships as a real `.app` rather than a bare
executable (without one the menu bar reads "Avalonia Application" and the microphone permission prompt has
nothing to say):

```
scripts/package-macos.sh arm64 1.0.0        # or: x64
```

That publishes self-contained, assembles `artifacts/macos/AI-Cockpit.app`, stamps the version, builds the icon,
signs the bundle **ad-hoc** — enough to run and to grant microphone access on the machine that built it — and
wraps it in a **`.dmg`** with an Applications shortcut, which is how a macOS app is handed to a person: open,
drag, done. One bundle per architecture: a universal binary means lipo-ing every native library in the publish
output, not just the apphost.

> **Ad-hoc means Gatekeeper will object elsewhere.** A nightly is signed on the runner that built it and nowhere
> near a Developer ID. On a *quarantined* copy that is fatal — macOS calls it damaged and offers only the Trash;
> right-click → Open does not rescue an ad-hoc signature, which is why `scripts/install-macos.sh` avoids the
> flag rather than arguing with it. That is not a broken build; it is what an unnotarised app looks like.

`scripts/install-macos.sh` is the other side of that: it installs a *published* build rather than building one,
fetching the `.app.zip` with curl so the bundle never gets a quarantine flag to begin with.

For distribution, sign with a Developer ID and notarise (the script prints the exact commands):

```
CODESIGN_IDENTITY="Developer ID Application: … (TEAMID)" scripts/package-macos.sh arm64 1.0.0
```

Signing uses the hardened runtime with `src/Cockpit.App/Cockpit.entitlements` — the .NET JIT entitlements plus
`device.audio-input`, without which macOS refuses to even ask about the microphone. The app is deliberately
**not** sandboxed: it spawns the `claude` CLI and reads each profile's `~/.claude*` config directory.

> The bundle uses the generic icon until `src/Cockpit.App/Assets/AppIcon.png` (1024×1024) exists — the script
> says so rather than shipping a bundle that points at an icon that is not there.

### Requirements

| Requirement | When |
|---|---|
| **.NET SDK 10.0+** | always |
| **Claude Code CLI** (`claude`), installed and logged in | only for Claude profiles |
| **Ollama** or **LM Studio** running locally | only for those profiles |
| An API key | only for the plugin providers that need one (Gemini, OpenAI) |

You do **not** need a Claude subscription to use the cockpit — a local Ollama profile works on its own.

For UI development there is a headless verification mode that renders a window off-screen and writes a PNG (no
display needed) — the screenshots in this README are produced by it:

```
dotnet run --project src/Cockpit.App -- --screenshot out.png --scene session
```

The screenshot tool's own selection surface has scenes too: `screenshot-selection` for the resting surface, and
`screenshot-selection-region`, `screenshot-selection-window` and `screenshot-selection-redaction` for the states
it is dragged, keyed and clicked into. It covers the whole screen and takes every key, so it is the one window
that cannot be looked at by running the app.

Tests:

Test assemblies initialize one private scratch root per process, replacing any inherited
`COCKPIT_SCRATCH_ROOT`. Loading a test assembly again as a plugin keeps that root and any active test override.

```
dotnet test
```

## Documentation

- **[Workspaces, dashboards & widgets](docs/workspaces-widgets-terminals.md)** — the design note behind the
  workspace strip, the two workspace kinds, the dashboard grid and where widgets come from.
- **[Binary size & on-demand runtimes](docs/binary-size-and-on-demand-runtimes.md)** — why the publish is 294 MB
  instead of 1.8 GB, what is fetched when, and the measurements behind both.
- **[Diagram storage](docs/diagram-storage.md)** — where a diagram lives (the project's own memory), what it is
  called, why it gets no version history of its own, and what happens when two sessions save the same one.
- **[Plugin SDK guide](docs/plugins/PLUGIN-SDK.md)** — build a plugin: settings, sidebar, dialogs, session providers,
  dashboard widgets, shortcuts, MCP registration, packaging, install, and publishing your own plugin store.
- **[Plugin API reference](docs/plugins/API-REFERENCE.md)** — every method a plugin can call (`ICockpitHost`,
  `ICockpitActions`, `IPluginStorage`, `IPluginSettingsView`, the `Sessions` and `Mcp` namespaces), with signatures,
  parameters and short examples.
- **[Example store index](docs/plugins/example-store-index.json)** — a template for your own store's `index.json`.
- **Publishing store updates:** [Maintainer workflow](docs/plugins/AUTOMATED-PUBLISH.md#publishing-updates-after-a-nightly)
  prepares missing versions in one Linux batch and at most one Windows batch, then publishes one store PR.
- **Official plugin store:**
  [github.com/raymondkrahwinkel/AI-Cockpit-Plugins](https://github.com/raymondkrahwinkel/AI-Cockpit-Plugins) — the
  [`plugins-dev/`](plugins-dev) example plugins, published. UI plugins (GitHub Issues, GitHub Pull Requests,
  YouTrack, Git Status, GitHub Actions, Session Review, Prompt Library, Transcript Search), MCP plugins
  (Docker, Kubernetes), widgets (Clock, System Monitor), providers (OpenAI-compatible,
  CLI Agent/Codex), and **Workflows** — a canvas where flows are drawn and an engine that runs them, which
  other plugins contribute their own steps and triggers to. (Usage Trend is a bundled example widget under
  `plugins-dev/`, not yet published to the store; **Depot** — names a Depot project as a place a project's
  memory can live instead of a folder — lives under `plugins-dev/` too, but its `minHostVersion` (0.10.0) is
  ahead of the newest host release the publish workflow's gate has seen, so it cannot be published until an
  app release or nightly reaches that version.)
- **Scaffold a new plugin:** `dotnet new install ./templates/cockpit-plugin` then
  `dotnet new cockpit-plugin -n My.Plugin -o plugins-dev/My.Plugin`.

## How this project is built

This project is developed in an **AI-assisted workflow** — fittingly, since it is itself a tool for working with AI
agents. The direction, architecture decisions, feature choices and acceptance testing are human; the majority of the
implementation is written by AI agents orchestrated through Claude Code by the maintainer.

That workflow does not lower the bar — it *is* the bar this tool exists to support:

- every change is reviewed, must build with **zero warnings**, and ships with unit tests (xUnit; 1400+ and counting);
- `scripts/install-hooks.sh` installs the pre-push guards; plugin versions are checked from the newest fork point
  among `origin/main` and `origin/epic/*`, so worktree branches do not need tracking configuration;
- UI changes are verified visually against rendered screenshots before they land;
- features that touch a real CLI are verified end-to-end against a live process, not assumed from documentation;
- the maintainer signs off on every commit and takes full responsibility for the result.

If you find something that looks generated-and-unread, that is a bug in the process — please open an issue.

## Disclaimer

AI-Cockpit is an independent open-source project. It is **not affiliated with, endorsed by, or sponsored by**
Anthropic, OpenAI, Google, GitHub or any other provider. "Claude" and "Claude Code" are trademarks of Anthropic, PBC;
other names are the trademarks of their respective owners.

The cockpit launches each provider's own client under **your own login and subscription**; your use of a provider
through this tool is governed by your own agreement with that provider. The tool is **single-user by design**: a local
desktop app for driving your own sessions, not a service, proxy or account-sharing layer.
Personal subscriptions are for individual use and must not be shared with others. For shared use, use an API-key
profile under your own agreement with each provider. Each person needs their own provider login.

Profile backups never contain login tokens; sign in again after restoring a profile. Subscription profiles are not
accessible through other people's connect keys.

## Support

- **Found a bug or have a feature request?** [Open an issue](https://github.com/raymondkrahwinkel/AI-Cockpit/issues).
- **Security issue?** Don't open a public issue — follow [`SECURITY.md`](SECURITY.md) to report it privately.

## Contributing

Contributions are welcome, but the bar is high for a one-person project. **Read
[`CONTRIBUTING.md`](CONTRIBUTING.md) before opening a pull request.** By participating you agree to the
[Code of Conduct](CODE_OF_CONDUCT.md).

## Licence

AI-Cockpit is licensed under the **Apache License 2.0 with the Commons Clause** — you may use, modify and self-host it,
but you may not sell it — see [`LICENSE`](LICENSE). Copyright © 2026 Raymond Krahwinkel / Krahwinkel-IT.

The plugin SDK — the `Cockpit.Plugins.Abstractions` project — is licensed separately under the **MIT License** with no
Commons Clause, so anyone may build, distribute and sell plugins that depend on it. See
[`src/Cockpit.Plugins.Abstractions/LICENSE`](src/Cockpit.Plugins.Abstractions/LICENSE).

### Third-party model licences

Voice models are downloaded on first use and are **not** covered by AI-Cockpit's own licence:

- **SupertonicTTS** read-aloud weights (`sherpa-onnx-supertonic-3-tts-int8-*`) are released under the
  **OpenRAIL-M License**. Commercial use is permitted **with attribution** and subject to the licence's
  use-restrictions — read them before any commercial release. The sherpa-onnx runtime itself is Apache-2.0.
- **Whisper** (dictation) ggml models and the **Whisper.net** runtime carry their own upstream licences.

See [`NOTICE`](NOTICE) for the full third-party attribution list (models, runtimes and libraries).

## Scratch-folder and condition notifications

The `notifications` section in `cockpit.json` accepts `IgnoredHomeFolderPatterns`
(directory names, case-insensitive `*` and `?` wildcards). Defaults are
`["Config.Msi", "MSI*.tmp", "$Recycle.Bin", "System Volume Information"]`.
Set an empty array to disable exclusions. Restart Cockpit after editing the list.
Folder notifications say "Creator unknown"; filesystem events do not identify the creating session.
`ToastTimeoutSeconds` defaults to 5; positive values set the timeout for ordinary informational
and condition toasts. Nonpositive values fall back to 5. Timed-out messages remain in the bell.
Condition messages also close when resolved, and their actions become unavailable.


## Swarm recovery

Options > Swarm > **Leave / reset swarm** makes this machine standalone, including when it
was removed or has no reachable peers. It backs up `swarm-members.json` beside the original,
revokes swarm access keys and forgets swarm addresses. Sessions, projects, the node certificate
and other settings stay in place. Other machines keep their signed membership history.

When two machines have different swarm histories, choose which swarm to keep. Reset the
machine abandoning its history, then initiate pairing from that machine toward the retained
swarm. Compare the six digits and confirm on both screens. Pairing retains the receiver's
signed history and assigns the joining machine a fresh rank; it never silently replaces a
persisted local history. All participating machines need this lifecycle fix.

Turning **Accept connections** off and applying pauses swarm participation and leadership,
while keeping membership for later. Restart to change the listener itself. Use reset to leave.

For recovery on an older build: save work and exit Cockpit on **both** machines, including the
tray, before restarting either. In each instance's state root (`%APPDATA%\Cockpit` on Windows,
unless `COCKPIT_STATE_ROOT` overrides it), copy `cockpit.json` to a private backup and move only
`swarm-members.json` and its optional `.bak` to that backup. Retain `node-certificate.pfx`,
`node-discovery-id.txt` and all other files. Restart both, enable accepting connections on both,
and pair again. The older panel may still incorrectly label standalone as leader. Do not restore
the old membership log after pairing. This manual recovery keeps old node connections and keys;
the reset action in the fixed build also revokes swarm access.

### Publisher trust for plugin-provided stores

Plugin-provided stores require SSHSIG Ed25519 signatures (`cockpit-plugin-v1@krahwinkel-it.nl`, SHA-512), verified before extraction or consent. Signed downloads keep the HTTP client's timeout for their complete body and are limited to 512 MiB and the archive manifest must match the signed id and version. Ordinary unsigned stores keep their existing behavior.

`cockpit.json` holds publisher decisions in `PluginTrust`, keyed by normalized plugin id: each entry has `Source` and `KeyFingerprint`. This is consent metadata with no editable Options value; it is saved immediately and is excluded from automatic settings-carrier sync. Removing a plugin keeps its rule. When settings are selected for restore, local rules win and the archive fills missing rules only for the selected plugins. Malformed archive rules are ignored. An unattended install proceeds only for a known source and key. A source or key change requires confirmation; changing to an unsigned source removes the rule only after a successful install.

Revoked keys block installations and updates. Installed plugins keep running and receive a warning on each readable source-feed check. Revocations are not stored permanently: Cockpit follows the current feed (contract decision C remains open). A manually selected zip bypasses publisher verification and keeps the remembered publisher rule. A signature identifies its publisher, not whether code is safe; plugins run in-process, and on a first install the key comes from the same Depot.

`AssistantProfile.AssistantRole` stores the assistant's optional role separately from its provider profile. It is included in the settings carrier; projects remain machine-local. The Assistant Profile dialog stages this value until Save and applies it on the next assistant start. It is not an Options field, so `OptionsStaging` does not track it.

### Companion strip preferences

`Layout.CompanionStripLayout` stores `Order`, `HiddenIds`, `SeenIds`, `Titles` and
`PluginIds` by companion tool id. Customize strip applies changes immediately,
including while the main window is in the tray; Options Apply/Cancel does not
change them. The assistant stays first. New plugin tools wait under Available.
Unavailable tools keep their order and enabled state until forgotten, and return
to the same place when their plugin is enabled again. Titles and owning plugin ids
let the panel explain a missing tool and use the existing plugin consent flow.
These preferences stay on this machine, outside `SettingsCarrierWhitelist`,
because its installed companion tools can differ from another machine's.

### Stream silence timeout

OpenAI-compatible profiles offer **Stream silence timeout (s)** in session defaults.
Leave it empty for 600 seconds on loopback endpoints (including local LM Studio
and Ollama), or 120 seconds on remote endpoints. Values must be whole seconds from 30 to 3600.
The value is stored in `Profiles[].Defaults.OptionDefaults.streamSilenceTimeoutSeconds`,
staged with the profile for Apply/Cancel and included in the existing profile settings carrier.
`list_profiles` reports it with `SetOnProfile`; `start_agent` accepts
`options: {"streamSilenceTimeoutSeconds": "900"}` as a per-spawn override.
It changes no permissions. Every streamed update resets the timer; the first silence
adds a transcript note and retries once, and a second silence fails the turn.

Agents can create and update vault items with `vault_write` when **Allow agents to create and update items** is enabled in Options > 1Password or Options > Bitwarden. Each plugin stores `allowAgentWrites` in its own settings, off by default; the connected account must also permit writes. No extra approval is requested. Updates edit existing fields in place and never delete items. Choose source `command` to capture only stdout of one command run without a shell in the session directory, or `generate` to create a cryptographically random secret inside the tool (default 32 letters/digits; configurable length 1–1024 and a set of at least two distinct printable ASCII characters). Literal values are not accepted. No value, command stderr or provider output is returned. Every provider write attempt records the item name and session without a value. Bitwarden currently passes values to `bws` through local process arguments, visible to local process inspection.

`vault_run` also accepts `stdinReference`: it sends that one value plus a newline, closes stdin, and masks it alongside all env secrets. Env can be empty for stdin-only calls or supply a second secret to a local wrapper. Structured grants separately match channel, verification mode, variable, reference, exact command, stdin framing and optional `updateOnSuccess` destination; legacy grants require fresh approval. Env/file names must be ASCII identifiers. For rotation, generate a separate staged item first; `updateOnSuccess` copies the stdin value into an existing vault field only after exit 0 and successful stdin delivery. A shared per-native-item lock covers remote application and vault commit, including competing direct writes; stale target revisions refuse execution or commit and retain staging. The command must make a failed application atomic. If remote application succeeds but vault update or transport fails, keep the staged item for recovery; external clients are outside that lock and cross-system writes are not a transaction. No item is deleted automatically. Both command-source streams are bounded at 65,536 characters each; overflow terminates the command and refuses the write. Run output uses the same bound and is completely suppressed on overflow.

`scripts/vault-recipes.py` provides the reviewed stdin consumers: create/rotate MariaDB or PostgreSQL users, import one env-file field, atomically update owner-only config, make an HTTP call using curl config stdin, and run a container with a Linux `/dev/stdin` env-file. Deploy this nonsecret helper to a trusted path on the target and invoke it over SSH without a TTY; use the DB administrator/file owner's OS account. It suppresses consumer output and never passes raw passwords or tokens in argv. MariaDB uses its native password verifier; PostgreSQL uses psql's `\password` so plaintext is not put in SQL logs. Config files stay mode 0600 and preserve other keys with `--key`. On Linux the container recipe uses no temporary secret file. Windows requires Python 3.13+ and COCKPIT_SCRATCH: its temporary env-file is inside a private directory and removed on normal completion or failure; after a forced process kill, session scratch cleanup removes any remainder. Recipes accept nonempty single-line values; the generated alphanumeric default fits each recipe. Detailed call sequences and local verification are in Depot `Lessons/VaultWrites.md`.

The additional scenarios 7–13 are covered in [the vault recipes](docs/vault-recipes.md): predeclare `fieldNames` to write multiple fields from one private command-produced JSON object, inject exact multiline UTF-8 secrets through `files`, and use `verifyOnly` for success/failure probes and child-composed connection strings. Bitwarden bundle metadata comes only from a separate native note set by the multi-field path, never from scalar contents. `stdinNewline=false` preserves exact bytes for platform secret commands. On Windows, programs running as the current user can open vault files normally. The files live under `%LOCALAPPDATA%\Cockpit\runtime\vault` with verified current-user-only DACLs. Cockpit attempts cleanup when the command ends. On startup it retries abandoned directories whose owners are confirmed gone. Linux uses a private anonymous memfd/proc-fd path that the kernel releases on host death. macOS file injection and binary attachment APIs are explicitly unsupported. Output masks common base64/base64url and URL forms too; arbitrary derived or fragmented values require output suppression. Audit timestamps, sessions and item names remain value-free; the bounded audit is not a permanent history of external changes.
