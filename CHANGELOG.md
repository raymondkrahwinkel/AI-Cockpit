# Changelog

## Unreleased

- Starting a Strata profile whose model is missing now downloads it first and then starts the session, with downloaded GB, percentage, speed and phase in the profile settings, a toast and the status bar; the download keeps running when the settings close and can be cancelled. The model variant shows whether it is downloaded and the download button only works when it is not (Strata plugin 0.2.0).

- Strata profile settings show download progress and any error next to "Download selected model", and the button also works after reopening the settings (Strata plugin 0.1.2).

- AC-2515: Plugins can add MCP servers to a session while keeping the operator's MCP choices on its profile.

- Managed Strata installs and updates from the signed stable channel so newer models such as Qwen4 appear in the catalog (Strata plugin 0.1.1).

- AC-2485: Start and stop local Strata models with their Cockpit sessions, and install, update and download models from Strata profile settings (Strata plugin 0.1.0).

- The session monitor reports processes that survive a desktop session close after teardown completes, with each process's PID, parent PID, and executable path when available.

- AC-2490: Plugins can assign one of their live sessions to manage their own Sessions desk and clear the assignment to return it to the assistant (Plugin SDK 3.117.0, Cockpit 0.195.0).

- Choose US, EU, or a custom HTTPS address when adding a Bitwarden connection (Bitwarden 0.4.1).

- Sending in the assistant or session chat clears the text and image chips together. A failed send restores the draft once, and injected messages leave the operator's draft in place. The first message from Simple Home carries its images even if the session is still starting.

- Codex sessions no longer pick their own ChatGPT Depot app, which failed with "Connection failed"; Depot now comes only through the Cockpit gateway (Codex provider 0.17.3).

- AC-2455: Choose a manager from the sessions on a local workspace using the tab or sidebar menu. The sidebar shows who manages it, and the assistant takes over when the chosen session closes or moves away.

- Keep the assistant's conversation after context compaction and let it start when its old scratch directory is locked.

- AC-2147: bring the Browser host integration up to date with main, including the agent redirect boundary fix (Browser 0.12.20).

- AC-2158: wait for the development Browser host and its children before replacing or removing it, roll back incomplete subprocess packages, and remove stopped plugins immediately while keeping browser profiles and caches.

- AC-2157: give each Browser enable its own engine host and stop it during plugin teardown, keeping profiles and caches and leaving a cancelled application shutdown usable.

- AC-2156: mute and unmute each development Browser host tab independently, show its media playback status, and clear the sound indicator when the tab or engine stops.

- AC-2155: show select menus and open new-tab links in development Browser host tabs, keep popup clicks aligned across display scales, and clear menus when the tab or engine closes.

- AC-2154: compose non-Latin text in development Browser host tabs, position IME candidates at the caret across display scales, and cancel composition when the tab loses focus or closes.

- AC-2153: keep Browser host copy, cut, paste and typed text in the focused tab, refuse late keys after focus moves or the host stops, and retain accumulated touchpad scrolling.

- AC-2152: choose operator downloads and upload files in the Browser host through the normal file dialog; cancel pending choices and transfers on control changes or shutdown, and refuse downloads and file choosers while an agent controls the tab.

- AC-2151: tie an agent browser's endpoint to its own run, so a session left with an endpoint from before a restart or disable cannot reach another browser; stopping, a crash or disabling the plugin now cancels pending agent calls and network connections first and forgets that run's tabs.

- AC-2150: cancel pending shared-tab reads and consent when the Browser host stops, crashes or the session closes; a new host requires a fresh grant.

- AC-2149: let an agent act in a development Browser host tab only on the control the operator granted, decided in the engine host right before each action and on each held form submission, and never carried over to a new host.

- AC-2148: let readers of a development Browser host tab query only that tab through DevTools, answering closed or crashed tabs at once and refusing replayed or foreign calls.

- AC-2147: connect the development Browser host to tabs and Avalonia frames, retaining tab identity through moves and rejecting stale or crossed buffers.
- AC-2147: retain painted updates while a Browser frame is being received, then deliver them after acknowledgement without waiting for another paint.

- AC-2146: clean up the upcoming Linux Browser host and its children when their owner or engine host crashes.

- AC-2145: bind the upcoming Browser engine host and its children to the Windows owner lifetime, including owner and host crashes.

- AC-2144: add an isolated Browser engine launcher for the upcoming host-backed tabs, with private storage checks and restricted pipe inheritance.

- AC-2143: prepare a bounded private connection for the Browser engine host, rejecting stale generations and requests for unregistered tabs.

- AC-2459: Plugins can start a session in a project folder without inheriting the project from that folder (Plugin SDK 3.114.0). By default, the session still inherits the project.

- AC-2444: The Depot heartbeat now carries a fixed installation id, so Depot can keep a paired phone linked to this cockpit after a new sign-in (the Depot side follows in a DEP ticket). The id is sent only once it is saved, and a failed save is retried; plugins get the same with `IPluginStorage.SetAsync`, which throws `NotSupportedException` before storing anything where the storage cannot confirm a save, also during a settings Apply (Plugin SDK 3.113.0, Cockpit 0.192.0, Depot plugin 0.68.0). The warning that Depot's device list misses a saved phone is logged once per change instead of every five minutes, and no longer advises pairing again. `logs/connections.log` keeps the Depot plugin and OAuth sign-in lines with their date, survives a restart and rolls over once a day but never over a `connections.1.log` younger than 24 hours, so the pair holds at least the last 24 hours, and every generation is created owner-only; the start of an interactive sign-in is logged.

- AC-2445: The phone's Assistant chat shows the images of a message: the ones the operator sent with it, from the desktop or the phone, and the images the assistant attached. The Cockpit sends a display copy (JPEG, at most 1280 pixels a side) only when the phone asks for it, inside the encrypted relay. Images of a conversation restored after a restart are not kept, as on the desktop (Depot plugin 0.69.0, Plugin SDK 3.116.0, Cockpit 0.194.0).

- AC-2437: Plugins can read reported quota windows for a configured profile and list a project's repositories and YouTrack, GitHub and Depot links without starting a session (Plugin SDK 3.111.0, Cockpit 0.191.0).

- AC-2433: A Codex session no longer stops on its first MCP tool call through the Cockpit bridge. An SDK session that never asks and has full access runs the call right away. Every other session is told at once to call the tool directly, with its exact name unless another tool reads the same to Codex (Codex provider 0.17.2).

- AC-2434: Plugins can read a text file with its checksum and conditionally create or update it through a Depot memory source without starting a session. Available in Plugin SDK 3.110.0 and Cockpit 0.191.0.

- AC-2430: A session start can name the Claude Code plugins it loads, so a session carries less before its first turn. `start_agent` takes `options.plugins` (`name@marketplace`, comma-separated, or `none`), and plugins use `PluginSessionStartRequest.ProviderPlugins` (Plugin SDK 3.110.0, Cockpit 0.191.0, Claude provider 0.42.0). Profile hooks, the Cockpit guards and skills outside a plugin stay on, and no settings file is changed. Without the option nothing changes.

- AC-2435: A local session can reuse one OpenSSH connection per host for multiple commands. The status bar shows open connections and lets the operator close them. Connections close when their session ends.

- AC-2431: Plugins can list desks, create a Sessions desk by name, and rename their own desks by id. Ownership survives a Cockpit restart. Available in Plugin SDK 3.110.0 and Cockpit 0.191.0.

- AC-2391: The 1Password and Bitwarden plugins no longer hold up the thread they run on while Cockpit reads or writes their stored token in its settings file (up to 10 seconds when another write was busy). Plugins get asynchronous calls for their vault token; the old blocking calls keep working but are marked obsolete (1Password plugin 0.3.3, Bitwarden plugin 0.2.1, Plugin SDK 3.109.0).

- A code block in the chat with a line wider than the view now keeps its horizontal scrollbar below the text, so the last line stays visible, selectable and copyable. This covers tool results too; their scrollbars now stay visible instead of appearing on hover.

- AC-2413: The usage pill can show how long a session's prompt cache stays warm: "cache warm 2:10" counting down from 5 minutes or 1 hour since the last model request started, amber in the last minute, then "cache cold". The tooltip says what the next turn then re-writes to the cache. Only for providers that report that lifetime (Claude, SDK and terminal sessions), and nothing while a turn runs, when that start is unknown, or after a write that used both lifetimes. Turn it on under Options, "Cache warmth (time left)" in the usage pill section (off by default; Claude plugin 0.40.0, Plugin SDK 3.106.0).

- AC-2420: A compaction can now say what its summary has to keep. Claude profiles have an optional "Compact focus" field: both Compact buttons send it along (empty compacts as before). When the assistant compacts its own conversation it always asks to keep running sessions and watches, open questions, today's decisions and standing operator rules, and unfinished work (Claude plugin 0.39.0, Plugin SDK 3.105.0).

- AC-2407: The session usage tooltip shows the 5-minute and 1-hour cache-write token counts that Claude reports in SDK and terminal sessions (Claude plugin 0.38.0, Plugin SDK 3.104.0).

- The Linux Remote Admin checks run as four independent scenarios. They drive the Schedules clock directly and report the server PID, exit state and redacted console if startup or shutdown fails.

- AC-2411: The MCP line in New session now says what the tool schemas cost on the chosen provider. Claude and Codex load them on demand ("~3.2k tokens of tool schemas — loaded on demand (tool search)"). Local models count the always-mounted cockpit tools too, like the driver does: up to 30 tools everything goes with every turn, above that only the always-mounted and coding tools do and the rest sits behind tool search. When that per-turn part takes more than a tenth of the local model's context window, an amber hint says "Large tool prefix: deselect servers you don't need". Other providers, or a count that is still running or unknown, keep the neutral "tools only" wording and no hint.

- AC-2418: After two compactions of one conversation the assistant no longer compacts it again: the next time its context fills up it starts a new conversation from its state note ("Fresh start after 2 compactions"). It also starts fresh when a compaction leaves the context above the threshold, even if the figure did not change. Set the number under Options › Assistant, "Fresh start after … compactions" (1-10, 0 turns the limit off).

- AC-2414: A session now warns when its context gets long. The usage warnings have a new "Context tokens" field per provider and for the Assistant (empty is off), next to the context percentage; whichever is passed first shows one line, "Context 72% (148.0k tokens) — long contexts cost more per turn and lose detail.", with "Compact now" where the provider can compact; the transcript then marks the compaction. It comes back only after the context has dropped below both limits. The Assistant shows no line, only the amber "ctx" figure, since it compacts on its own. The token count is what the last model request held (Claude, Codex SDK and OpenAI-compatible sessions), is unknown right after a compaction, and is now recorded in `assistant-context-events.jsonl` (Claude plugin 0.37.0, Codex 0.17.0, OpenAI-compatible 0.11.0, Grok 0.7.0, OpenRouter 0.7.0, Plugin SDK 3.103.0).

- AC-2409: Productivity › Overview has a new card "Cache hit per day and model" (day, model, tokens, cache hit rate), weighted over the turns that reported their cache; it reads "n/a" for models that report none (local models) and for usage recorded before this update (Productivity plugin 0.9.0, Plugin SDK 3.102.0).

- AC-2417: Before the assistant compacts its conversation or starts a fresh one, it is first asked to update its state note under five fixed headings (State, Open tasks, Decisions today, Running sessions and watches, Open questions). The request and the note appear in the assistant's panel; the reset waits for that turn for at most 3 minutes, and is put off when you send something or a question waits for you.

- AC-2406: Sessions on LM Studio, Ollama and OpenAI-compatible providers (OpenAI, Gemini, Grok, OpenRouter, Hetzner and other custom endpoints) now show their token usage in the session meter, with cache reads where the server reports them; where it does not, the cache hit rate in the tooltip reads "n/a" (OpenAI-compatible plugin 0.10.0, Grok 0.6.0, OpenRouter 0.6.0).

- AC-2421: A profile now says when a long conversation is cut down. Codex profiles have "Auto-compact at (tokens)" under Options: Codex then summarises the conversation at that size instead of at 90% of the model's window; empty means 45% of that window (135000 when the window is unknown), 0 leaves it to Codex, and an SDK session says in the transcript that it was compacted. Ollama and LM Studio profiles have "Start fresh at (% of context)" (55 by default, 0 is never): these models do not compact, and LM Studio silently drops older messages once its window is full, so past the line the next message starts a fresh conversation and the transcript says so. OpenAI-compatible endpoints get the same once their context window is filled in. These sessions now also show the context fill in the header.

- AC-2408: The session usage meter shows the cache hit rate ("45.2k tok · 87% cache · $0.0123") and its tooltip gives it for the session and the last turn ("n/a" when the provider reports nothing about its cache). Options › Usage pill has a new "Cache hit rate (cache %)" pill, off by default; from the third turn it turns amber below 40% and red below 20%, adjustable per provider under that provider's usage warnings.

- AC-2419: Cockpit records every compaction and fresh restart of the assistant in `assistant-context-events.jsonl` next to `usage-history.jsonl` (the last 10,000), and the divider in the assistant's transcript shows the context fill and the age of the state note. The tokens of a Claude compaction that Cockpit asks for (the assistant's own, or the Compact button) are now counted in the session usage meter too; before, they were missing. A compaction that is the very first turn of a resumed conversation still counts nothing (Claude plugin 0.36.4).

- AC-2405: The session usage tooltip shows the cache hit rate ("unknown" when the provider reports nothing about its cache). Codex token counts are now correct per turn: every model request of a turn is added up (before, only the last one was), and cached input and reasoning output are no longer counted twice. Codex totals are therefore much higher than before in turns with tool use (Codex plugin 0.15.0, Plugin SDK 3.101.0, Cockpit 0.189.0). Usage already on record keeps its old counts.

- AC-2410: What Cockpit hands a session now keeps a stable order, so a provider's prompt cache can reuse more of it. MCP tools and server instructions are listed by server and tool name whatever order the servers connected in, servers that are not connected are named after the others, and the assistant's hand-over note now follows what it remembers about you and this machine instead of sitting between the two.
- AC-2442: A plugin can read which brain the assistant works on (Plugin SDK 3.115.0, Cockpit 0.193.0): the provider and id, read fresh so it follows a profile change, or nothing when there is no brain. No secrets or other assistant settings are shared. It works in the desktop app and on the headless server.
- AC-2460: Options → Appearance has a Render mode on Windows: Automatic (the default, unchanged), ANGLE, OpenGL (WGL) or Software. A change offers Later or Restart now and applies at the next start; the startup log names the mode in use, and a mode that fails falls back to Automatic with a notice. The choice is backed up and synced with your settings.

- AC-2401: The window freezes less. Cockpit now writes file permissions only when they are wrong, instead of rewriting them over a whole folder tree on every save. Closing a session, saving settings, refreshing the swarm sidebar and showing a desktop notification no longer do their file and process work on the window's thread.

- AC-2402: Cockpit prepares settings while Avalonia starts and shows the login as soon as it is ready. The startup log includes host, plugin and UI timings and a single timeline through the first login frame.

- AC-2428: Plugin session starts and MCP preflight match a configured brain name such as `Zyra` to its registered address.

- AC-2427: A plugin can start successive sessions in its run worktree. Embedded Autopilot panes share the writer lease until the last pane closes, and ordinary sessions need exclusive access.

- AC-2424: Apply & Close in Options no longer fails now and then with "Could not read the cockpit configuration while the lock was held for 10s". A settings read inside the Apply batch waited on the write lock that the same batch held while its first write was still loading; it now waits for that load instead.

- AC-2423: A session start no longer reports an empty list of mounted MCP servers while they are still connecting. The planned servers come back marked unconfirmed (mcpServersConfirmed false) until every server has connected or failed; an empty list now means nothing is mounted.

- AC-2394: A plugin can name the brain of the session it starts (Plugin SDK 3.100.0, Cockpit 0.188.0). Cockpit accepts it only when exactly one registered memory source serves that brain and the project and profile name no other brain. It then becomes the session's full brain (instruction, brain option and MCP context), and its Depot server is always allowed. Any other server stays within the plugin's allowance. Decision (Raymond, 27-11): a profile without a preselection (no list, or an empty list) allows every server Cockpit offers, for plugin starts and for ordinary session starts alike. McpSetPolicy, the delegation ceiling, disabled and internal servers and missing OAuth sign-ins still apply.

- AC-2392: The approval card for a vault command now fits the window with a long command. It starts with a summary (host, program, vault references, the agent's reason), shortens long arguments such as a base64 payload to their size with a button to show the full text, and always keeps Cancel and Run in view. A card that closes without a choice (the wait ran out or the call was cancelled) now tells the agent there was no answer instead of reporting a refusal, and Run without a valid pick keeps the card open instead of counting as a refusal.

- AC-2393: Options › Vault › Permissions has "Ask before every vault_run", on by default. Turned off, an agent's vault command runs without a card; item grants, output masking, verify-only and update-on-success still apply, and every such run is in the vault audit with its masked, shortened command and its result. The setting is stored encrypted on this machine only, is not carried by settings sync, and can only be changed in Options.

- AC-2390: A vault command that hung (for example several vault_write calls at once) no longer freezes Cockpit or leaves every other Cockpit tool call waiting until a restart. A value command for vault_write now stops after 120 s and says a password manager may be waiting to be unlocked. Saving the conversation index no longer briefly freezes the window.

- AC-2387: Plugin SDK 3.99.0 lists available models and per-model efforts for a Cockpit profile, including Codex and LM Studio. It distinguishes an unknown catalog from a verified empty list. The API requires Cockpit 0.186.0.

- Windows vault commands can use private files with standard readers such as OpenSSH, Python and npm. Cockpit stores them in LocalAppData and cleans up abandoned files at startup.

- Pluginupdates kunnen direct worden gepubliceerd als de beschikbare host voldoet en de minimaal vereiste hostversie niet is verhoogd.

- The 1Password vault lists SSH private key references for use as OpenSSH files in vault commands.

- AC-2369: Options › Algemeen biedt Automatisch en de gedetecteerde GPU’s op naam. De keuze geldt voor Cockpit en voor door Cockpit gestarte agentbrowsers. Een ontbrekende GPU valt zichtbaar terug op Automatisch. Laadanimaties stoppen zodra hun placeholders verborgen zijn.

- AC-2361: Saving a private file no longer changes permissions on an existing shared parent directory, fixing workspace saves on Linux. Vault runtime directories remain private.

- AC-2361: Agents can create and update 1Password and Bitwarden items when the provider's default-off write setting and account permissions allow it. Values come from private command output or internal generation; updates never delete items. Vault commands can use stdin, private files and multiple fields, verify credentials without output, and safely stage rotations with revision checks. Windows private storage now enforces verified owner-only permissions. Bitwarden 0.2.0 and 1Password 0.3.0 require Cockpit 0.184.0; 1Password installs op 2.23.0 or newer.

- AC-2364: A vault connection (1Password, Bitwarden) is no longer removed when Cockpit reads credential encryption as off. A settings save could make that reading happen while encryption was on, which wiped the connection. An unavailable vault now only refuses use; only Disconnect removes a connection, together with its grants. Turning encryption off is refused while a vault is connected. A forgotten-password reset says it removes vault connections and keeps a dated copy of the encrypted cockpit.json.

- Cockpit checks existing managed and PATH copies of the 1Password CLI before installing it, shows the exact version and path in Options, and keeps managed copies updated after signature verification. The masked service-account field stays within the available width, and “Turn on encryption” opens Security even when Options is already open.

- Projectless sessions on the headless server can enter their scratch directory before switching to the agent user. Closing a server terminal session now also removes it from the session list and desk.

- The desktop status bar shows notifications, CPU/RAM, disk space and managed worktrees from left to right, followed by secrets only while in use.
- Server profiles keep offering provider login while sign-in health is unknown or a check fails; failed checks log the profile, provider and exception.

- Bundled plugins now update at startup when the shipped version is newer and compatible, while preserving operator installs, version choices and removals. Remote server windows now show available plugin updates and report restart progress, reloading plugins when the server returns.
- Local files defaults to this computer even when no folders have been added. An unavailable server source no longer replaces the local empty state, and remote file errors show their HTTP status without exposing private exception details.

- A scheduled one-off task that is created or edited shortly before its time now runs at that time. Before, the schedule was only noticed at the next half-minute check, and a time that passed in between was missed for good.

- AC-2357: Options › Assistant has an option "The assistant always picks a fitting agent (role)", on by default. While it is on, the assistant cannot start a session without a fitting role from the project's brain, not even with none: the start is refused with the available roles and the assistant tells you why. A brain without roles still starts a session without one. A project can set a default role, which a session gets when the assistant names none.

- AC-2353: A session's process and memory figures no longer include unrelated processes. On Windows a process id reused by a stranger (a service host, the desktop shell) was counted, with everything beneath it, as the session's own; the meter could read 265 processes and 13 GB for a session of about 12 processes.

- AC-2352: The assistant now has the exact parameter names of its core tools (start_agent, send_prompt, stop_agent, remember, create_reminder and more) in its prompt, so it no longer guesses them and fails on the first call.

- AC-2351: A session whose MCP server (such as the Depot gateway) fails to connect now says so to the agent in its server instructions instead of silently having no tools. A connect that times out is logged and reported as "Connection timed out" instead of "Needs a sign-in", and the log records how long each server took to connect.

- AC-2403: Swarm removal delivery stops when a peer confirms the pairing is invalid. Other removal failures and unreachable local HTTP MCP servers retry less often and log once per failure episode.

- AC-2350: Options › Voice has a "Keep speech models loaded" option. When on, speech recognition and the voice load in the background after Cockpit starts and stay in memory, so the first dictation starts without waiting for the model. Off by default; it uses more memory.

- AC-2333: Vault security fixes. A plugin that takes over another provider's id no longer gets that provider's stored token. Turning encryption off no longer leaves the vault's data readable in `cockpit.json.bak`. A revoke, closed or reopened vault, or ended session now also stops a run that was already approved but had not started yet, and an approval that arrives after a revoke no longer brings the permission back. "Revoke for this session" now also stops a project grant in that session, and the status bar shows every grant that still applies. Everything a vault command starts is ended when the command returns or times out, including children that outlived it; when Cockpit cannot contain a command that way, it does not start it. A failed revoke no longer crashes Cockpit; the row stays so you can try again.

- AC-2348: New 1Password plugin connects one 1Password vault to the vault, through a service account and the `op` CLI. Under Options › PLUGINS › 1Password you test a token, see which vaults it can read, and connect only when it reads exactly one; a token that reads more is refused and nothing is saved. Agents can use only items of that vault, and the token reaches `op` only through its environment. While credential encryption is off the page is blocked, with a button to Options › Security (1Password 0.1.1).

- AC-2347: Options › Vault shows the providers and their items, who holds which permission (with Revoke) and an audit of names only. The status bar gets a "Secrets in use" meter that opens a panel to revoke per session or everywhere. While credential encryption is off, the Vault page shows only a block with a Turn on encryption button, and it opens normally as soon as encryption is on, without a restart. The vault's consent card now explains each choice.

- AC-2346: Agents get the `cockpit-vault` MCP once a vault provider is installed. `vault_list` shows items by name only; `vault_run` runs one command with a secret in its environment after you approve it on a card (once, for this session, or always for the project), and replaces the secret in the command's output with `[vault: <name>]`. A grant covers exactly that command; anything else asks again. With credential encryption off or locked, the agent is told to ask you and a toast leads to Options › Security.

- AC-2336: Plugins can connect a password manager to Cockpit's new vault. The vault only stores a provider's sign-in while credential encryption is on and unlocked; when encryption is turned off, Cockpit removes the vault data and says so, with a button to Options › Security.

- AC-2332: OpenAI-compatible profiles can set and override the stream silence timeout (30?3600 seconds). Loopback endpoints default to 600 seconds, remote endpoints to 120; a silent request is retried once with a transcript note before a clearer error ends the turn.

- AC-2290: Workflows in a remote window keeps flows and run history on the server, including after reopening the editor. Windows command steps now accept quoted file paths. Import and Export keep the client file picker for exchanging flow files with the server (Workflows 0.36.5).

- AC-2289: Schedules in a remote window stays on its server, including profiles and working folders. Reminders can be created, snoozed and marked done through the same server channel; open screens refresh missed changes after reconnect.

- AC-2288: New terminal in a remote Cockpit window opens a shell on the server, not on this machine, and a server session can start in a terminal (TTY) with the server's profile and MCP. A shell needs an admin key and an organisation policy that allows terminal and shell access; a TTY session follows the key's session scope. Every keystroke is checked against the key again, so a revoked key types nothing more and its shells close. A dropped connection reattaches to the same terminal without starting a second one. Terminal contents are never logged.

- AC-2280: Profiles and Assistant Options in a remote window edit the server's profiles and assistant with the ordinary editors. Duplicate and Copy from keep saved secrets on the server; login status, brains and roles come from the server. Editing leaves the assistant's current holder and the local Cockpit configuration unchanged.

- AC-2286: remote windows use the server's workspaces and session placement. Create, rename, select and close workspaces, move sessions, and reopen the window with the same server layout. Changes reach other connected windows; closing a workspace with sessions is refused. Workspace management requires an admin key.

- AC-2282: Options › MCP Servers in a remote Cockpit window edits the server's own MCP registry: add, change and remove HTTP and stdio servers, which run on the server, and sign an OAuth server in there with the browser step on this machine. Admin keys only, every change audited. A stored API key or header value is never shown again; sent back unchanged it stays, but not once the URL changes. The cockpit's own servers and the server's node connections stay off the page and are never overwritten. A session whose MCP gateway cannot be prepared now says why in a short line (such as a timeout or an upstream HTTP status), also in a remote window.

- AC-2283: remote Cockpit windows load trusted plugin UI without starting local plugin engines or an MCP listener. Ordinary plugin menus, dialogs and workspaces use the server's storage and actions; missing or mismatched UI shows why it is unavailable. Files and Worktrees use the server's project paths, including guarded saves and confirmed removal.

- AC-2281: Projects in a remote Cockpit window are the server's projects, in the ordinary Projects page and project editor. New project clones its git URL on the server with the server's own git credentials; editing changes name, category, description, profile, behavior and the worktree switch; Remove takes the project off the server. Start on a project opens the server's start card with that project and its profile picked. A project's links, plugin fields, MCP choice, extra rows and password stay on the server and never reach the window. Changes need an admin key.

- AC-2279: Options › Security, Swarm and Servers in a remote Cockpit window manage the server itself. That covers agent terminal and shell access, the swarm's machines, leader and rank-return choice, removing a machine, leaving the swarm, and the server's own connect keys. Admin keys only, every change audited. A new extra internal network range must lie inside private address space. Pairing, encryption and screen lock stay on each device's own screen.

- AC-2285: a server serves its projects' files and worktrees by project and relative path only: browse, read, save, create, rename and delete, plus listing, creating and removing a project's worktrees. A save made on an outdated version is refused and overwrites nothing. A path that leaves the project, or a link that points outside it, is refused. Sessions on a server show their worktree branch, and their file paths are no longer opened or previewed on this machine.

- AC-2278: Options in a remote Cockpit window reads and saves the server's run limits, session behavior, clone/worktree roots, notifications, shell and diagnostics. Presentation stays on the client; webhook secrets remain on the server.

- AC-2277: Open on a connected server starts its own Cockpit window, with ordinary navigation and session start on that server. The window starts no local backend; Options remain read-only until their server adapters are connected.

- AC-2319: each paired phone in Depot settings shows a SHA-256 key fingerprint to compare with the phone's status sheet (Depot 0.66.0).

- AC-2318: the start-up splash now plays the Wispslate entrance: the W arcs in with its streaks, the colour gradient runs once through the logo, then the name and the steps appear. It keeps moving while the main window is built, follows light and dark, and is a still image when Windows animation effects are off. The splash stays at least 1.4 s so the entrance is seen (host 0.180.2).

- AC-2301: paired phones can request byte-bounded older transcript pages without replacing the conversation (Depot 0.65.5, host 0.180.1, SDK 3.93.0).

- AC-2312: a live Depot note that an agent edits while it is open no longer stays on "Not confirmed in Depot yet" with phantom "lines only in this Cockpit". Depot's saver now confirms the version the text is saved as, so formatting the note editor writes differently (tables, lists) no longer blocks the confirmation, and Retry sync says why when it cannot confirm yet (host 0.180.0, plugin SDK 3.92.0, Depot 0.65.4).

- AC-2307: connected phones receive updated image support as soon as the assistant's capabilities change, including after a session replacement. Logs record capability decisions and each mobile Status value with its reason (host 0.179.1, SDK 3.91.0, Depot 0.65.3).

- AC-2310: assistant MCP connections retain their brain scope and stay cached until their configuration or sign-in changes, preventing repeated reconnects and log flooding.

- AC-2308: plugin updates share one Linux build batch and at most one Windows batch after a nightly, then publish together in one store PR. A failed plugin gate leaves the other updates publishable; the manual publisher now lists all 36 plugins.

- AC-2304: the Depot gateway has its own sign-in so it cannot overwrite the Depot connection's authorization. A refused sign-in is remembered until its credential changes, without repeated warnings or sign-in toasts (Depot 0.65.1).

- AC-2298: assistants and agent sessions can deliberately ping a connected phone with their verified session name and a target to open. Pings are limited to three per sender per minute and use the encrypted mobile relay (host 0.179.0, SDK 3.90.0, Depot 0.65.0).

- AC-2296/AC-2297: paired phones show session mail as collapsible cards with sender names and answer assistant question cards through the device-bound operator channel. Closed cards retain their answer or resolution (host 0.178.0, plugin SDK 3.89.0, Depot 0.64.0).

- Fixed paired phones staying offline after signing in to Depot again: the mobile relay reconnects without restarting Cockpit and keeps the saved phone keys (Depot plugin 0.62.2).
- AC-2275: paired phones can send tasks from the session overview and start or stop agent sessions on a chosen desk through the authenticated operator channel. Retried starts reuse the host result (host 0.177.0, plugin SDK 3.88.0, Depot 0.63.0).
- AC-2275: externally submitted tasks are refused while a session needs attention or has an open permission or question, so task text cannot approve a TTY permission dialog.

- AC-2273: paired phones can view waiting questions, SDK permissions and the Autopilot epic gate and send a device-bound, one-use decision. Epic approval opens the existing pull request gate; it grants no permission to merge.

- Fixed MCP tool calls with content annotations or resource icons failing during serialization; retained MCP SDK 2.3.0 pending an upstream fix.

- AC-2265: a paired phone can send images with a message to the assistant or to a session, in chunks inside the encrypted channel (JPEG, PNG or WebP, at most 4 per message and 8 MB each). A target that cannot see images still gets the text, and the phone is told why the images stayed behind. Plugins get `SendToSessionAsync(paneId, text, images)` with `SessionSendResult`, plus `AcceptsImages` on `OpenCockpitSession` and `IAssistantChannelGateway` (plugin SDK 3.86.0, host 0.175.0, Depot plugin 0.61.0).

- AC-2260: the Proxmox settings list shows which server is selected, a new server opens empty instead of taking another server's fields, every field has a label and a problem is flagged on its own row. A token without read permission now gets a clear message with the role it needs instead of empty lists, and Proxmox's own reason is passed on when a snapshot is refused (plugin 0.4.1).

- AC-2252: strict Claude profiles enable the OS sandbox on Linux and macOS for both TTY and SDK sessions, with session write paths, open network hosts and no unsandboxed retry. Missing sandbox support still permits startup with a warning. The server image includes bubblewrap and socat.

- AC-2251: path and process guard decisions appear as ordinary notifications with the session name, limited to one per session and target every five minutes.

- AC-2250: on Strict, a session may only stop processes in its own process tree (its Windows job, so a process it started with `Start-Process` still counts) and containers it started with `--label cockpit.pane=$COCKPIT_PANE_ID`. `dotnet build-server shutdown` and stopping by name (`taskkill /IM`, `Stop-Process -Name`, `pkill`, `killall`, a piped `Stop-Process`) are refused without an extra prompt, with a reason that says what is allowed; this covers Claude on TTY and SDK, the local-model `shell` tool and `start_run`. On Warn the command runs and the agent gets a warning.

- AC-2248: on Strict, a Claude session (TTY and SDK, bypass included) is refused, without an extra prompt, when it writes outside its worktree, its scratch folder and the profile's allowed paths with Write, Edit, MultiEdit or NotebookEdit, or with a recognisable shell write (`>`, `tee`, `cp`, `Set-Content` and the like). Interpreters such as `python -c` still get past the shell check. On Warn the write goes ahead and the agent is told it crossed the boundary.

- AC-2249: strict Codex profiles use workspace-write on TTY and app-server, with session write paths and network access; an explicit read-only choice stays read-only. Linked worktrees keep their profile's sandbox because Codex protects the worktree gitdir and otherwise blocks commits.

- AC-2247: coding tools and command working directories follow profile guardrails, including session scratch and allowed paths; strict mode also checks runs from sessions without a worktree.

- AC-2246: profiles can select Strict, Warn or Off guardrails and additional write paths. New profiles start on Strict; existing profiles start on Warn. Sessions receive their effective policy; enforcement follows in the remaining guardrail tickets.
- AC-2257: a paired phone can list this Cockpit's sessions with their statusline and state, read one session's transcript and its open permission questions, and send that session a message, all inside the encrypted channel; plugins get `PluginTranscriptEntry.Index` (plugin SDK 3.84.0, host 0.173.0).

- AC-2256: plugins can read each open session's statusline, whether it is a terminal and whether its transcript is readable, plus the tail of that transcript and its open permission questions through `Sessions.ReadTranscriptAsync` and `Sessions.ReadPendingPermissionsAsync` (plugin SDK 3.83.0, host 0.172.0).

- AC-2255: a phone paired from Settings › Depot now reaches this Cockpit: the Cockpit connects to the Depot relay right after pairing, instead of the phone reporting it offline and not paired.

- AC-717: opt in to lowering other apps during assistant speech on Windows and Linux, relative to Cockpit's mixer volume, with automatic restore and crash recovery. macOS shows the option as unavailable.

- AC-2242: the QR code in Pair phone is black on white in every theme, with a quiet zone of 4 modules, at least 240 px and sharp, so a phone camera can focus on it.

- AC-2241: the Depot panel without a server has an "Add Depot server" button that opens the Depot settings, and its project list is off with a "No Depot server" label instead of showing a dot.

- AC-2192: the mobile app and its phone pairing (Settings › Depot › Pair phone…) are experimental and carry an "Experimental" label, and may change or break between releases.

- AC-2238: a paired phone can page back through the whole assistant conversation, 50 rows at a time, also right after Cockpit restarted; plugins can read earlier assistant rows through `ReadRowsAsync` (plugin SDK 3.82.0, host 0.171.0).

- AC-2239: a phone pairing is saved only after both devices confirm their encryption keys; a changed QR key or missing confirmation leaves no new pairing or assistant access.

- AC-2227: a paired phone talks to your assistant in the same conversation as the chat window, end to end encrypted over Depot: messages from the phone go in as yours, the answer streams back, the phone can page back 50 rows at a time through what was said since Cockpit started, and a permission prompt or a question of the assistant shows on the phone as waiting for you on the desktop. With the chat closed, the phone gets a notification without any text. A forgotten phone gets nothing and can send nothing.

- AC-2224: pair your phone from Settings › Depot: "Pair phone…" on a signed-in connection shows a QR code that is valid for five minutes, and the phone is paired only once its end-to-end handshake checks out. "Paired phones" lists your phones with a Forget button, and links to Depot to unpair one there.

- AC-2222: groundwork for the mobile app: the Depot plugin can now encrypt the conversation between your phone and this Cockpit end to end, so Depot only relays bytes it cannot read. Nothing to see yet; pairing follows in a later release.

- AC-1788: Remote files supports WebDAV with Basic or bearer authentication, certificate pinning and conditional saves. HTTPS is recommended; HTTP carries a red warning.

- AC-1787: new plugin Remote files: add SFTP, FTPS or FTP servers under Options › Plugins › Remote files and browse, view and edit them in the Files browser. Test connection shows the server's host key or self-signed certificate and nothing of your login is sent until you trust it; a changed key is refused with the old and new fingerprint. Passwords, private keys and passphrases are stored as secrets and the page only shows whether one is set. FTP without encryption can be chosen but is never the default and carries a red warning. Each connection is read only until you allow writing. On a server, the connection runs from the server. The Files browser shows a refused server key as its own state with both fingerprints and a way to the connection settings (plugin SDK 3.81.0, host 0.170.0).

- AC-1786: new plugin Local files: add folders under Options › Plugins › Local files (or a Cockpit project folder as a shortcut) and browse, view and edit them in the Files browser. A folder is read only until you allow writing; nothing outside the added folders can be reached, a link that points outside shows Forbidden, and Cockpit's own state folder is always refused. On a server, an admin adds folders on the server's disk.

- AC-2236: plugins with a file source get a file browser in the dock rail without building their own: pick a connection (also on a managed server), open folders, click a Markdown file to preview it or Edit it, add a file or folder, upload up to 1 MiB and download any size. A read-only connection shows no New, Upload or Edit (plugin SDK 3.81.0, UI SDK 3.27.0, host 0.170.0).

- AC-1819: conversation details show the copyable scratch folder and its size; the disk indicator hover shows the total scratch size for this instance.

- AC-2235: closing a session no longer breaks `/tmp` in Git Bash for your other sessions; the scratch folder that Git Bash uses as `/tmp` is left in place instead of removed.

- AC-2220: a session whose brain is a Depot brain gets the Depot gateway filtered by that brain (`brain=<organization>/<slug>`) on every route: SDK, TTY, start_agent, delegation, the assistant and local models. The parameter sits on the upstream address behind the session gateway, so the agent never sees it; a project without a Depot brain, or with a brain on another Depot, keeps the unfiltered gateway.

- AC-2219: when the Depot gateway offers too many tools (Depot totals them over all your organizations: 40 tools or 22 KB for a warning, 80 or 44 KB for critical), the New session, project and profile MCP lists, Options › MCP Servers and a conversation's details say so beside the gateway, with a link to Depot's Performance page. Never a banner; nothing shows when Depot gives no figure or the load is fine.

- AC-2218: the Depot plugin shows the personal MCPs that still need your sign-in under Personal MCPs in the Depot settings, as a bell with an Authorize button, and as a step after the first-start sign-in with Later. Authorize opens Depot in the browser; when it is done the list updates, and running sessions get the new tools without a restart.

- AC-2217: the Depot plugin offers the Depot gateway as one extra MCP server per connection ("Depot gateway: <connection>") on the same sign-in, only on a Depot that lists the depot.gateway scope; an older or unreachable Depot keeps working exactly as before, without a gateway row or a message.

- AC-2216: plugins can let two MCP servers share one sign-in, refresh a server's tools in running sessions without a restart, and a server that refuses a sign-in for missing permissions now shows the usual sign-in notice.
- AC-2237: live recovery retries briefly when the saved note lags behind, keeping unconfirmed text protected.

- AC-2232: a maximized main window stays maximized after locking and unlocking Windows.

- AC-2233: the disk indicator in the status bar now uses the same hover background as CPU/RAM.

- AC-2190: the companion strip and its pop-outs now look like the approved mockup: a 44px strip with one assistant chip ("F10 to talk"), quiet icon buttons, a split screenshot button, hairlines between the groups, and pop-outs 6px from the strip with a shared head and close button. Customize strip reorders by dragging and has Reset, the notification cards show their age and answer pills, and a background agent is no longer also counted as running.
- AC-2209: the assistant can look at one whole display with `look_at_screen`, only after you start it on its card (display and 5, 10 or 30 minutes); while it runs the strip shows a cyan border, the time left and Stop, the display gets a cyan frame and a tab with the last look and Stop, and none of them are in what the assistant sees. Every look is one screenshot on its own call; there is no interval.
- AC-2207: Customize strip adds, removes and reorders companion tools while Cockpit stays in the tray; new tools wait under Available, and unavailable plugins keep their place with Enable and Forget.
- AC-2203: open the assistant conversation or its pending questions from the companion strip, and choose the assistant or selected agent as the screenshot recipient; the strip and its pop-outs stay out of captures.
- AC-2208: a plugin can embed the cockpit's live Markdown editor, with the people in the file and their carets, in its own view (plugin SDK 3.78.0, host 0.167.0).
- AC-2204: the companion strip shows running, waiting and background counts; its status panel lists agents and services and lets you select an agent while Cockpit stays in the tray.
- AC-2201: the companion strip gets a soft shadow, and a pop-out shell with one placement rule is in place for the strip's upcoming items.
- AC-2206: companion tool plugins can put a badge on their button and ask for their own pop-out (plugin SDK 3.76.0, host 0.165.0).
- AC-2205: the companion strip gets a bell with a panel for what waits on you: open questions and permissions can be answered right there (SDK sessions; a terminal session shows Open in Cockpit), and a finished agent waits there until you dismiss or open it.
- AC-2202: the companion strip lies horizontally or vertically, drags freely, can stay above other windows (on by default), and shows each tool as an icon button with its badge that opens the tool in a pop-out; the setting is remembered.
- AC-2230: with the speaker switched off, the assistant no longer reads a reply aloud, and a mute clicked while the assistant is still starting is no longer overwritten by the stored value; "Read full reply aloud" still speaks on request.

- AC-2211: agent browser actions wait for navigation or download feedback, and profile cleanup waits for browser shutdown even when a tab closes concurrently.

- AC-2215: project cards and waiting conversations on Home wrap a long title onto further lines instead of cutting it off.

- AC-2194: the project picker follows the approved compact row typography and selection stripe, and token marks leave the surrounding spaces clear.

- AC-2199: typing @ on Home picks the project the button shows (and removing it clears the button again); every other project mention goes into the prompt with its path or shared id, and the list now works the same on Home, in sessions and in the assistant panel.

- AC-2200: plugins can add their own suggestions to the chat's @-list under "Suggested by plugins"; a plugin source that fails or takes longer than two seconds is left out without holding up the rest.
- AC-2198: typing @ in a chat composer opens one shared list that hangs on the caret line at the composer's full width, groups files and projects per window, skips group headings with the arrow keys, and marks accepted project mentions in the text.
- AC-1981: the Installed tab shows each plugin's source and verified publisher, says when its version was cleaned up (with an update to the newest) or its source is no longer available, and shows a revoked publisher key; a restore reports a plugin whose source is not available instead of fetching it from another store.

- AC-1980: an installed plugin stays with the store it came from: a higher version in another store is no update (also not in Update all), the details show "Also offered by" with a Switch button that asks for consent again, and installations without a recorded store keep their consent.

- AC-1977: Manage plugin stores shows a row per organization with its Depot and plugin count, lets you hide or show it, and says "You are no longer a member" when the Depot no longer lists you; installed plugins keep running without updates.

- AC-1979: ask before trusting a changed plugin publisher key; Update all keeps the current version and explains why.

- AC-1976: the plugin store shows a "From <organization>" block per Depot organization on Discover, says on every row which store it comes from, and lists the source and publisher key of a plugin in its details.

- AC-2213: clear Speaking when queued audio drains while the assistant continues working, preserving open-mic pausing.

- AC-2169: keep session and assistant role pickers behind the frontend contract boundary.

- AC-2173: every session receives the pull request merge rule automatically; assistant briefs no longer repeat the standing work agreements.
- AC-2172: choose an optional role when starting a session or editing the Assistant Profile. The assistant keeps its role across provider changes and starts with a warning if the role cannot be loaded.

- AC-2171: the assistant explicitly chooses a role or none when starting sessions, including on paired nodes. Role refusals show the available choices; manual server starts and delegated tasks keep roles optional.

- AC-2170: sessions can carry an optional role from their brain on every provider route, keep that choice when copied or resumed, and resume with a warning if the role source is unavailable. Older memory plugins and servers continue to work without roles.
- AC-2212: the Simple rail now has a Plugins row above Settings and Help that opens the plugin store, with the same update and approval badges as the Panels sidebar.

- AC-2191: the Panels sidebar footer uses flat icon rows like the Simple rail, and the Menu and Help flyouts get the mention-picker look with icon rows (also in the Simple rail's Help).

- AC-2188: queued test runs start strictly in arrival order, without pre-merge priority or aging.

- AC-2189: inbox messages from other sessions now start collapsed to their header in the transcript, and run results keep a coloured one-line verdict; the toggle opens the full text.
- Centre the Simple/Panels switch on the main window's title bar, keeping it available down to the window's minimum width.
- Move the Simple/Panels switch to the title bar in both views and remove the Simple rail's More options shortcut.
- Keep connected sessions' MCP counts and status buttons current after live server or connection-issue changes, preserving other session statuses.
- AC-2119: the assistant now speaks the first sentences while the answer is still arriving, also for Short and Summary without AI, which now read the full answer; Short and Summary need an AI method to shorten.
- AC-2187: the assistant can tell which session you have selected: `list_sessions` marks it, following the Simple stand's own selection when that stand is showing.
- AC-2100: display relative Depot note images in Markdown file previews and editors without rewriting their source.

- AC-2168: keep test scratch isolation stable when plugin probes reload a test assembly.

- AC-2168: keep private speech out of synthesis and playback error logs, and stream completed sentences ending in short words without mistaking them for abbreviations.

- AC-2167: choose Full, Summary or Short assistant speech and its shortening method in Options, with Short + Assistant as the default, clear fallback notices and a Read full reply aloud action on each answer. Ambiguous speech keeps the configured read-aloud language.

- AC-2166: prepare private short speech through the assistant or a selected profile, with a three-second deadline and rule-based fallback for providers without an ephemeral route.
- AC-2165: prepare bounded short and summary speech per completed assistant reply, while full speech keeps streaming.
- Closing the main window exits Cockpit even after hiding the Companion or another helper window; closing to the tray still keeps it running.
- Desktop shutdown stops background services and awaits their final writes before disposing their dependencies.
- Enabling an installed plugin without consent now explains that permission for its current SHA is required instead of reporting it as missing.
- AC-2177: open a session's MCP servers from its header settings or connected-server count.

- AC-2178: keep existing plugins that register host services loading after an app update, and defer changes to those plugins until restart.

- AC-2164: keep opening prompts queued until the Claude or Codex terminal composer is ready, so workspace trust dialogs cannot consume them as delivered turns.
- AC-2069: Health recognises Codex, Kimi and opencode API keys supplied through session.env, with setup hints for each provider.
- AC-2103: Clear stale local-only warnings after live note recovery confirms the saved text, and offer Retry sync while unconfirmed edits remain protected.
- AC-555: remove the unsupported Docker endpoint setting, warn about ignored saved overrides, and require fresh consent when switching from a remote endpoint to the local daemon.
- AC-2058: preserve graceful SIGTERM shutdown on Linux/macOS when the Browser plugin is active.

- AC-241: Companion remembers a reachable position, uses native window dragging, and separates tools with an explicit empty state.
- AC-2174: set this machine's maximum parallel test/build runs and CPU/memory queue limits in Options › Sessions; queued runs explain when the parallel maximum is reached.

- Session done and Waiting for you sounds wait three seconds and stay silent if the session has moved on.

- AC-2117: reset swarm membership from any state, rejoin with fresh confirmation, show standalone/paused status and explain conflicting histories.

- A local smoke test (`scripts/linux-smoke.sh`, Docker or a VM) starts the packaged Linux AppImage on a screen without a GPU and opens every surface of the shipped plugins once, to catch crashes like the Browser tab one (AC-2038).
- Session monitoring preserves a closing through bookkeeping and tool-free wake turns, while still reporting abandoned work.
- Project-sharing checks run on the UI dispatcher, so test order cannot leave catalog updates waiting on an unpumped thread.

- A debug build is recognisable next to the installed one: "DEV" in its own title bar and a DEV bar over its window, taskbar and tray icon.
- Run Windows executables named with forward-slash paths correctly in tracked, shell and verify commands while preserving their arguments.

- Limit built-in MCP presets to the profile's selected servers; profiles without a selection retain their default servers.

- Start and release the desktop assistant on the UI thread when requested through the admin API, preventing an unusable registered assistant pane.

- Close pending MCP client calls promptly when their session key is revoked, while cancelling the upstream call.

- Refuse local model session starts when their MCP gateway is unavailable, including profile and preset selections, with the same clear error as plugin sessions.

- Keep MCP tools from different servers uniquely named in local model sessions, including after live additions, so calls and permissions reach the intended server.

- Explain exact per-spawn MCP selections and live set changes to the assistant, and report the servers a spawned session actually connected with a confirmation flag.

- Add MCP servers to running operator-managed sessions from the session dialog, with OAuth sign-in and the same audited admin route for remote sessions. Assistant-managed sets keep removal available and explain why additions go through the assistant.

- Enable live MCP tool discovery in Codex sessions and follow unattended profiles' existing permission choice for tool approval on the Cockpit gateway.

- Use one session MCP gateway for every session by default, keeping upstream credentials in Cockpit and showing a start failure when the gateway is unavailable. Remove the temporary switch and legacy direct-server route.

- Run stdio MCP servers behind the opt-in session gateway with their session working directory, environment and process lifetime.

- Update session MCP tools live, with search fallback, graceful removal and restored sets and delegation limits.

- Let the local assistant manage session MCP sets within delegation limits, with audited changes and an operator removal brake.

- Forward HTTP MCP tools through the opt-in session gateway, preserving images and instructions while isolating failed upstream servers.

- Add the opt-in foundation for a separate loopback MCP URL per session, with session-key isolation.

- Take over swarm leadership on this machine from the assistant chat or Options › Swarm, through the reachable current leader.

- Proxmox VE supports multiple named servers; MCP tools and the overview select one explicitly, and their tokens are scrubbed from settings exports.
- Proxmox Backup Server targets can show datastores and recent tasks, while agents can inspect backups and jobs and consent-gate verification or garbage collection.

All notable changes to Wispslate Cockpit are recorded here, newest first. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/); versions are the tag you release
(`v1.2.3` → `1.2.3`) — the same string the About dialog and the in-app updater read.

## How this file is kept

- **When a work item is finished**, add a bullet under `## [Unreleased]`, grouped under the matching
  heading. The wording is the same as the commit style in [CONTRIBUTING](CONTRIBUTING.md): the commit
  types map straight onto the sections here.

  | Commit type   | Section       |
  | ------------- | ------------- |
  | `added:`      | **Added**     |
  | `changed:`    | **Changed**   |
  | `fixed:`      | **Fixed**     |
  | `removed:`    | **Removed**   |
  | `refactored:` | **Changed**   |

- **On release** — pushing a `v*` tag — the CI rolls everything under `## [Unreleased]` into a dated
  version section and uses that text as the GitHub release notes. You don't edit released sections by
  hand afterwards, and you don't write the version heading yourself: the tag decides the version and
  the pipeline writes it.

- Keep entries operator-facing: describe what changed for the person running the cockpit, not the
  class that changed. **No internal tracker numbers** — a reader on GitHub cannot follow an `AC-…`, so it
  is only noise here; link a public GitHub issue instead, and only when one actually exists. The commit
  keeps the tracker reference; the changelog stays clean.

## [Unreleased]

- AC-2291: server Admin and plugin settings links open the ordinary Cockpit server window and its Options. The separate admin panel is gone; connect keys and the audit log remain under Servers. Existing connections, certificate pins and key scopes are preserved.

- AC-2284: the ordinary Plugin store in a remote Cockpit window installs, updates, disables and removes plugins on the server. Store sources and publisher trust stay behind Admin access; the matching running UI is cached separately without changing local plugins or configuration. Protected workspaces keep their contents when an automatic UI replacement must wait.

- AC-2287: remote SDK sessions support rename, scoped conversation search and resume, structured permission answers and verify screenshots. Resumes use the server's saved transcript and folder; names, status and session metadata survive reconnect.

- AC-2309: retain saved phone keys when Depot's grant-scoped device list omits them after signing in again; log pairing phases and outcomes without credentials or phone names (Depot plugin 0.65.2).

### Added

- Plugin-provided stores now verify publisher signatures before installation, remember publisher consent across removal and restore, and warn when the current feed revokes an installed plugin's key.

- The Depot plugin-store epic now includes the current host changes while retaining runtime stores and their credential protection.
- Plugins can offer stores with refreshed credentials alongside configured stores. Manage stores can hide these sources; their addresses and credentials stay out of backups.

- The assistant can attach files from its scratch folder and managed worktrees to replies, with image previews and file downloads in chat.
- Discord replies now carry files and images on the last message part, and display Markdown tables as aligned code blocks.
- The "live notes · Depot" line in the status bar is now a button: it opens a list of the live notes you may open, with the project and who is in them, and one click opens the note and joins it.
- The assistant can see the active tool and elapsed state for each SDK session it lists.

### Fixed

- Bitwarden connections can select US, EU, or a self-hosted server. US connections keep working when the local configuration folder is unavailable, and connection failures show the reason reported by the Bitwarden CLI (Bitwarden plugin 0.4.0).

- AC-2478: The diagnostics log measures UI-thread delays. Session process protection and notification sound settings load off the window's thread, and the Live note badge batches pending refreshes.

- Sessions that start directly in a project folder keep their no-isolation warning visible until an operator closes it.
- The local gate now uses the available Windows or Unix Python launcher for its guards.

- Plugin changes now require a restart only when the plugin declares it or a lifecycle operation fails; approving new capabilities resumes live updates.

- A plugin update marker now clears as soon as the approved version is confirmed on disk; disabling a provider in use names its session and finishes after it closes without offering an unnecessary restart.
- A plugin channel call that arrives during a live plugin update now waits for the replacement instead of failing because its action is briefly unavailable.
- Usage records keep the provider's actual model or effective launch model, including Codex spawn overrides, and leave unknown models unset. Thread tags label unknown projects explicitly.

- Simple sessions now use the same provider instructions as sessions started from Panels.
- A plugin is now turned off only after it is named in two interrupted starts in a row; Cockpit explains that recovery decision and offers to turn it back on.
- Discord final-answer relays now send a streamed answer as one message.
- Discord final-answer relays now post the answer when the assistant's turn ends, not when the next message arrives.
- Assistant image input stays available after a model is confirmed, including Discord attachments, and model capabilities refresh without restarting the session.
- Simple view now opens files and plugin workspaces in the main column, with open items to switch between them and guarded Back and Close actions.
- Files whose live session does not respond now show the saved snapshot after a short timeout instead of staying on Loading; existing files no longer show "New file" while opening.
- Depot notes containing bold inline code now open safely; unreadable notes show their source read-only with a recovery message instead of retrying forever.
- Simple view's Projects page now shows the same list as Projects in the normal view, including Depot projects, the detail pane and the options to add a project.
- Model choices no longer rank different quality score types as if they were comparable.

### Changed

- Assistant replies now start read-aloud while they stream, prepare a small bounded look-ahead buffer, and keep consecutive spoken pieces seamless.
- Simple session and assistant views now use the available window width instead of a fixed 720 px column.

### Removed

- The redundant AssistantReadGateway test, because AssistantReadMcpTools.Bounded is already covered by ReadTranscript_StripsTerminalControlSequences.
- The Fan-out plugin and its workspace, because it is no longer used.
- The GitHub Models provider plugin, because the service has been discontinued.

### Added

- "Update all" in the Plugin store now updates the plugins one by one while the cockpit runs; the ones that need a restart are collected in one "restart to finish" message, and one that fails keeps its old version running with the error shown while the others go on. A plugin update leaves the replaced version in memory until the next start: from three of them (Options → Sessions → "Advise a restart when …") the Plugin store and a server's plugin page offer "Restart to free memory".
- A plugin update that cannot finish starting no longer leaves a half-started version behind: a start that hangs for 30 seconds is given up on and the previous version comes back, a failing plugin screen counts as a failed update, and an update that can only start after a restart keeps the running version until then, with no extra approval. Settings of a server plugin say so when the server runs another version than this desktop, instead of opening against the wrong one.
- Updating a plugin, in the Plugin store, from a zip or on a server, now takes effect at once: the running version is switched off and the new one switched on, with the same settings and storage. If the new version fails to start, the previous version runs again, its files are put back and the error is shown. A plugin that asks for a restart, whose provider a session is using, or that has a workspace open which asks before it closes, still says "Restart needed" with the reason. An update that asks for more capabilities than the approved version waits for the restart and a new approval. Two plugin changes never run at the same time.
- Plugins now load from a verified copy in the Cockpit state folder (`plugin-shadow`), so a plugin's installed folder is never locked on Windows and an update to a plugin that does not ask for a restart is written in place at once. The copy is checked against the approved hash before anything loads, and copies of old versions are removed at the next start.
- Enabling a plugin in Options → Plugins, or on a server, now activates it at once. It says "Restart needed" with the reason when the plugin asks for it (`requiresRestart` in `plugin.json`) or cannot start live. Running sessions get new MCP tools at their next start.
- Disabling a plugin, in the Plugin store or on a server, now takes effect at once: its widgets, dialogs, panels and menu items go, and enabling it again brings them back. An open workspace of that plugin keeps its tab and says the plugin is disabled, and unsaved work asks first. It only says "Restart needed" when the plugin could not be unloaded.
- Live plugin activation prepares encrypted settings, runs startup tasks and makes contributed workflow steps available without a restart.
- Backend support for activating individual plugins while running, with a restart reason when their services need a new host container.
- Plugin MCP providers can join the running catalog without rebuilding the host container.
- When a plugin is disabled, a running session that still calls one of its MCP tools gets the error "plugin <name> is uitgeschakeld" and carries on; new sessions are no longer offered those tools.
- Removing a plugin, in Options → Plugins or on a server, now stops it at once and deletes its files on the next start. Disabling or removing a provider plugin while a session still runs on it asks for a restart and names the session.
- A workflow that uses a step from a disabled plugin is skipped with that reason, and a scheduled agent task whose provider plugin is disabled is skipped instead of failing.
- The assistant automatically hears about failed turns, unanswered permissions, abandoned processes and panes disappearing before finishing; reports are bundled and capped per hour.
- The assistant can consolidate its behaviour memory with a timestamped backup on each destination.
- Groq, Mistral, Cerebras and a Custom entry with your own base URL as session providers in the OpenAI-compatible plugin, each with a note on what works.
- Plugins can list search terms, so the store finds a plugin on names that are not in its description. Searching for Gemini, Grok or Hetzner now finds the OpenAI-compatible plugin.
- Grok image input is detected from the service's model metadata, including model aliases.
- Kimi and OpenCode sessions can receive image attachments when the selected model supports them.
- Per-profile image input selection (Auto, On or Off), with the effective capability and its source.

- Automatic Docker clean-up is now an option, on by default: Options → Sessions → "Automatically clean up Docker", and a Storage page in a server's admin dialog. Off, the cockpit prunes nothing by itself but keeps watching the disks and warns when space runs short; cleaning up and compacting by hand still work. A change applies without a restart.
- Each profile now has a "Maximum parallel sessions" setting (0 = unlimited, the default). A session or delegated task that would go over it is refused with the reason, whether it comes from the New-session dialog, the assistant, a plugin, a swarm node or the API; the New-session dialog shows the reason and disables Start. Open sessions and delegated tasks count together, and a restored session waits for a free place. The assistant sees the limit and the current count per profile.
- A new Agents palette opens the Agents board as a compact overlay with Ctrl+Shift+A (rebindable in Options → Shortcuts). Search and the Waiting-for-you filter are shared with the panel; arrows and Tab move, Enter opens the session, Ctrl+Enter opens it beside the others, Esc closes. It is on by default; Options → Agents overview switches the palette off (shortcut and icon then do nothing) and can add an icon to the dock rail. The key it is bound to now stands in the Agents panel's head and under the name in the panel's floating window, instead of a button in the title bar.
- The Agents panel now lists the sessions of your other swarm machines too, each with its machine badge, in the same columns. Clicking one opens it live ("Running on Desktop"). When a machine sleeps or cannot be reached, its cards stay, greyed, with "Last seen".
- Scheduled prompts can now run read-only in your assistant's conversation, with replies delivered through its existing channels. New tasks use the assistant by default; profile-based tasks keep their own delivery. An unavailable or busy assistant is skipped after ten minutes, and a withdrawn task cannot run later.
- The Agents panel now combines waiting, machine and project filters with search, remembers its own filter settings, and optionally shows delegated tasks. Done and Idle cards older than 24 hours are available through Show more.
- A tab an agent or the assistant opens for you (`browser_open_tab` with purpose `operator`) now appears at once in the Browser on the Agents side, labelled "Opened by <session>". After the session stops the tab stays, labelled "session stopped", and you can view, drive and close it. A tab the agent opens for itself does not take focus.
- The Depot "New Markdown file" dialog can now create a new folder: choose "New folder…" in the Folder list, pick the folder it goes in and type its name. The name is checked as you type, and the folder appears in the tree once the file is saved.
- Codex sessions accept pasted images; the text-only spark model says so and sends the text.

### Changed

- The Gemini / OpenAI Provider plugin is now called OpenAI-compatible. Existing profiles, including ones on a gateway such as Hetzner Inference, keep working unchanged.

### Fixed

- Disabling a plugin now stops its work right away: workflow and schedule runs, Local CI runs, the pull request poll, and the Slack and Discord connections. A stopped workflow or schedule run says so in its history.
- A running Autopilot run stops with a clear reason when the plugin behind its tracker is disabled, and a run that starts without its tracker says so.
- Browser now asks for a restart when you disable it, because its engine cannot start twice in one process.
- Docker, Kind, Kubernetes and Local CI show their running activities in the status bar again, with the Kill button.
- The Depot sync no longer warns after one slow check: it waits up to 30 seconds, tries three times within the same round, and only then says so once, without the "Open Depot settings" button. Not being signed in is still reported at once with that button, and an unchanged project logo is no longer downloaded again on every check.
- Plugin-store downloads now show their current byte progress, and disk status details include free, used and total space.

- Delegated tasks now receive their profile and project brain instructions alongside the standing session instructions.
- Saving a profile of the OpenAI-compatible plugin no longer drops its self-hosted setting.
- Docker storage compaction no longer waits for the assistant or idle sessions without background work. If active sessions do not acknowledge the pause within five minutes, the warning names them.
- Swarm takeover keeps the assistant's recent conversation within a bounded prompt, so long histories no longer prevent it from responding.
- Development plugin refresh now preserves child executables and other files in subdirectories, so opening the Browser no longer fails because its subprocess was dropped during a refresh.
- A plugin that crashes the cockpit while it starts no longer locks you out. When the previous start did not finish while a plugin's panel or tab was being reopened, the next start turns that plugin off, leaves its panel and tab closed, and says so with a "Turn back on" button. Two unfinished starts in a row with no plugin to blame start the cockpit in safe mode by itself; the start after a good one is normal again.
- Linux nightly browser checks now accept the rebinding fixture's hostname while preserving the single-resolution DNS-pinning assertions.

- The browser's share card only offers sessions with the browser tools and explains when none are available.

- Session run indicators now use the frontend contract boundary; settings migration checks follow the seven supported sync categories.
- Linking a project's Memory to Depot publishes its missing project definition, including existing links on refresh, and shows failures with a retry action.
- Workspace tab context menus keep their normal text color on inactive tabs, so Close no longer looks disabled.
- Ollama profiles now apply their context size through the native chat API, including tool follow-up requests, while retaining reasoning history and context protection.

- Sessions waiting for or running a test run now stay visibly active, show that run in their pane, and no longer receive false stalled nudges.

- Agent tabs now block local and LAN requests from page resources and WebSockets as well as navigation, with DNS resolution pinned to checked addresses and direct WebRTC UDP disabled; explicit network allowlist entries still work.

- Options opens straight away instead of after 5–7 seconds. Pages that still read their data (Voice, Profiles, MCP Servers, Swarm) show a loading state until it is in, and closing Options without changes is immediate. The plugin files are no longer read in full on every open, which got slower as the day went on.

- Agent browser live views now follow the Browser pane size, stay centered on the panel theme while resizing, and use the same viewport for agent screenshots.

- Local CI tools now find the calling pane's checkout from the backend, so background sessions can run checks before their pane has ever been opened. Errors now distinguish an unknown pane from a pane without a working directory.

- Open Depot Markdown files now show external MCP, REST and editor changes live without being reopened, while keeping local text in the existing merge flow.

- Update channel and startup checks now stay on the machine where they are configured instead of being synchronized.

- The Sync profile picker no longer blocks the next profile choice, and explains its server selections in the page.

- **AC-1883:** Agent-owned browser tabs now block local and private networks, including redirects and DNS answers, unless explicitly allowed in the Browser plugin's global network allowlist.

### Added

- Session-finished and needs-you events can now play a configurable quiet sound, with bundled CC0 choices, custom PCM WAV files, volume control and previews under **Options › Notifications**.

- A session in the sidebar now lists its sub-agents under a "N sub-agents · M running" line: each row shows the task, type, last tool and time, and clicking it opens that sub-agent's read-only transcript. The list opens on its own for the session you are in while a sub-agent runs; finished sub-agents fold into "+ N finished".

- Workflow session steps show a personal-subscription hint when the flow has an external trigger. Provider-use notices share the same wording throughout settings.

- Provider and profile settings show provider-owned terms notices and official links. Sharing, server and swarm settings explain individual subscription use; the README documents token-free profile backups and connect-key isolation (AC-2004).

### Changed

- The network listener no longer accepts the shared key from the old desktop pairing. Servers and swarm members connect with connect keys, as before; a desktop that still used the old pairing joins through Swarm instead.

- Connecting to a headless server now lives in **Options › Servers**, with one card per server for its status, Disconnect and Manage server. The Nodes page is gone: accepting connections is the switch under Swarm › This machine, the old shared key and discovery ranges for pairing desktops are no longer shown, and the encryption notes are now under Security.

### Fixed

- Markdown editor source switches now align with their saved state and Save button in both themes.

- Server images now follow a successful nightly's exact commit instead of every push to main; release tags and manual builds remain available, and Watchtower can keep following the same image tag.

- Server image validation now runs direct agent checks with the agent's home directory, so GitHub CLI configuration is read from the correct location without changing the separation between server and agent.

- Joining a swarm is no longer refused with "Migrate the existing node connections first." when this machine already has a connection to a server or another node. Those connections keep working beside the swarm. The automatic master/node-to-swarm migration is gone: a desktop that is still connected the old way joins through Options › Swarm like any other machine.

- The Claude and CLI agent provider plugins can be published to the store again: their hook relay now carries the Windows manifest the store's package check asks for. Claude provider 0.30.2, CLI agent provider 0.11.3.

- Sub-agents no longer keep a Running status after their owner fails, is interrupted or stops. Finished sub-agents keep their recorded status and details.

- Codex sub-agent steering requests identify the child's own turn, including resumed turns, instead of the parent's turn.

- Running the test suite no longer wipes the scratch folders (`C:\ck\…`) of the sessions that are open in your Cockpit: every test run now uses a scratch root of its own.

- On a laptop with two GPUs, dictation now transcribes on the dedicated GPU instead of the integrated one that drives the screen; Options › Voice offers each GPU by name, Auto names the one it picks, and the calibration says which GPU it measured.

- Model Intelligence no longer mixes up the quota of two Claude subscriptions used side by side, and unchanged quota readings are no longer stored over and over.

- A Codex session no longer silently loses an external MCP server that is slow to start: Codex now waits up to 60 seconds for each server instead of 30, and a server that still fails to start is reported in the session and in the log by name, with Codex's own reason.
- Plugin updates that need a newer Cockpit stay visibly disabled with their host-version requirement, while compatible updates remain available.

- The automatic plugin publish after a Nightly no longer fails for a plugin merged while that Nightly ran; it waits for the next Nightly with a notice, while a hand-fired publish still fails.

- The Depot dock's Notes tab loads live notes again after signing in, instead of asking to sign in forever; a refusal or an older Depot now says so instead of "Sign in".

- Assistant question-card resolution now reaches its gateway in the acting assistant's pane.

- Coding shell sessions fall back to Windows PowerShell when PowerShell 7 is unavailable.

- Browser-using agent sessions on a headless server now say that the agent browser is unavailable instead of silently providing no endpoint.

- Local-provider coding sessions keep their shell tool directly available when large tool sets use tool search.
- OpenRouter profiles now show their configured model and identify custom endpoints as self-hosted.

- Depot 0.45.5 includes checksums when opening files in the Depot browser.

- A plugin no longer freezes the cockpit while its backend works. Saving the settings of Depot, Kubernetes, Docker, Slack, Discord, Proxmox or Local CI waits for the save without holding the window. The Kubernetes settings load their clusters after the page is shown. The Git status badge starts watching a repository in the background, and the diagram, whiteboard and wireframe lists say "Loading…" while they read your memory folders. Plugins that use the new settings save need host 0.151.0. Browser now needs host 0.152.0 to identify a headless server.

- Depot 0.45.2 sends the note's opening account with saves and shows its email in the sign-in banner, falling back to its name on older servers (DEP-539).

- Private GitHub repositories can be cloned on a server after signing in under Server > Projects, using a device code or a write-only token; clones and fetches also honor the server's GitHub token secret.

### Changed

- A server or swarm no longer lets someone else's connect key start a profile on a personal subscription login (Claude Pro/Max, ChatGPT login for Codex, or a provider whose login is not known yet): the refusal says to use an API-key profile for shared use. API-key and local-model profiles stay shareable. Only a key issued as "For my own device" (and the bootstrap and swarm keys) reaches them, and only such a key can hold the assistant; an older key that held the assistant drops it. Provisioning refuses a manifest that hands out a Claude subscription token.

- Headless server management is now named Servers, beside Swarm in Options. Searching for Admin still finds it.

- changed: OpenAI-compatible provider plugins now ask models to verify tool-backed task results before ending a turn.

### Added

- **Choose a brain on a server.** A server's profiles and its assistant, under its Servers options, offer the same Brain dropdown, listing the brains of the server's own Depot connections, never this desktop's. Edit… on the server's Assistant page now opens the same Assistant Profile dialog as on this desktop; saving keeps every secret the server holds and restarts its assistant on the chosen brain. A server that cannot list brains yet keeps the stored value as it is; saving the assistant from Edit… needs the server on this version too.

- **Choose the assistant's brain.** Options › Assistant offers the same Brain dropdown as the profile editor. The assistant loads that brain from its next start, or right away with Save and restart, beside its built-in instructions and your extra ones rather than instead of them. Kimi and opencode get it as the first message of a new conversation.

- **Choose a brain per project.** The project editor's Assistant field becomes the same Brain dropdown once Depot is connected. None makes the project follow its profile's brain, a brain you pick goes before the profile's, and a name typed before stays as it was. It stays on this machine: it is never shared with a project and never comes along when someone else binds it.

- **Choose a brain per profile.** Once Depot is connected, the profile editor offers a Brain dropdown with None and every Depot brain, each with its address and server, so two brains with one name on two servers read apart. A new session loads exactly that brain and the brain choice in your own CLAUDE.md no longer applies; a project's own brain still goes first. A name typed before stays as it was. Kimi and opencode, which take no system prompt, get the brain as the first message of a new session; Stop while it loads also stops the task sent meanwhile. Depot 0.47.0 needs host 0.154.0.

- Provider sub-agents are visible in Background and Agents, with isolated read-only transcripts and requests through the existing parent. Claude 0.30.0, Codex 0.11.1 and the additive plugin SDK 3.60.0 carry the new child identity and transcript contracts.

- added: **a sync choice per profile.** On Options › Sync the Profiles row opens to one row per profile, and the profile page has a "Synchronise this profile" field: tick the servers a profile goes to, or leave it on "Same as Profiles". Nothing ticked keeps that profile on this machine; unticking never removes anything from a server (AC-1847).
- added: **Options › Sync.** One page decides which server each category of settings (profiles, plugins, notifications, shortcuts, session behaviour, usage, appearance, updates) is kept in step with: tick one or more per category, nothing ticked stays on this machine. A card per server shows what it receives and when it last synced; unticking never removes anything from the server. A settings conflict between two servers now shows one card per server (AC-1846).
- When two swarm leaders meet again after a network split, the higher rank steps down and both assistant conversations are merged without losing a message; a note state changed on both sides keeps the other version and asks once whether to compare or keep the newest.

- Options has a Swarm page for pairing your own Cockpits, checking machines and their leader, and setting internal network ranges and returning-machine behaviour.

- The sidebar has a "Waiting for you" filter above the sessions: it counts every session that needs you, on this machine and on connected servers, and when switched on lists them flat with a machine badge per row. Its state is kept across restarts.
- Schedules can manage a connected server: the switch right of its tabs picks This computer or a server, a banner says which server you are managing and its time, runs started there show live as Running…, and the editor offers that server's profiles and project folders. A server without Schedules, or with another version, says "Schedules not available" with the reason. Plugins can offer the same through the new host call for their server hosts.

- On Windows 11 24H2 or later, the encrypted keys and tokens can be unlocked with Windows Hello (face, fingerprint or PIN): turn it on under Options › Security, and the startup and screen-lock unlock offer it next to the password, which keeps working.

- Live notes mark an outside agent's changed lines with their name for up to ten minutes, show their saved version and temporary presence, and send the launching profile name to MCP servers that opt in.

- added: **a live Depot note opens in the editor as a tab.** Join in the Notes tab and Open in Cockpit in the new meeting note dialog now open the note
  in Cockpit's own Markdown editor instead of the browser, joined live: others' text and carets arrive as you type, and Pop out keeps
  the note live. A second Join on the same note brings its tab to the front. Your own avatar uses the name and colour Depot gives you
  when it sends them. Depot plugin 0.40.0.

- added: **Join in the Depot inbox, the Notes tab, the invitation toast and a `/n/…` link in a transcript all take the same route into a note.**
  Depot says what your account may do: an editor gets the note to edit, a viewer gets it read-only, and an account without a
  right gets a "Shared note" tab that shows neither the title nor the path, with a button to open the link in Depot. Not signed
  in yet: you are asked to sign in first, and nothing opens by itself. A note you joined from the inbox is marked read, and its
  card says "Joined" with a Show tab button, which brings the note's tab forward (Depot plugin 0.43.0).

- added: **a live note says when Depot is out of reach or your sign-in expired.** An amber banner says when the live
  connection dropped and when the next try is, with Retry; a green bar says how many offline lines were merged once it is back.
  An expired Depot sign-in offers Sign in again, and the note rejoins only as the same account: signed in as someone else,
  nothing is saved and your text stays in the editor. Closing a tab with text that is only in this Cockpit asks first
  (plugin SDK 3.53.0, Cockpit 0.150.0, Depot plugin 0.45.0).

- added: **live notes keep saving when their live connection drops.** Local edits are saved after three seconds of quiet,
  separate line changes are merged, and overlapping changes wait for your choice. Amber gutter marks and a footer count
  show lines that exist only in this Cockpit. A rebuilt room is joined afresh after your text is safely stored in the file.

- added: **a live Markdown file says who saved it last.** The status chip reads "Saved by {name} · hh:mm" with a dot in their
  colour, or "Not saved to Depot yet" until someone has saved since you joined (plugin SDK 3.49.0, Cockpit 0.146.0). The
  Depot plugin 0.39.0 can now be the one that saves a live note: it fills an empty note from the file, saves your typing after
  three seconds of quiet, and merges a change written outside the note (by the assistant, a sync or an upload) into it before
  it saves again, so nothing written from outside is lost. Depot notes go live in Cockpit in a later step.

- added: **other people in a live Markdown file, when the file source reports them.** Their carets and selections are drawn in the colour Depot gave them, with
  their first name on a small flag. Avatars in the header show who is in the file (an agent is a rounded square, someone who
  dropped offline fades); a click opens the list with role, what they are doing and where they are editing from (plugin SDK
  3.47.0, Cockpit 0.144.0). The Depot plugin 0.37.0 joins this up for a live Depot note: it
  reads and sends Depot's presence, with each caret mapped to the same character as in Depot's web editor. The editor shows
  it once the note is opened live from the plugin.

- added: **the Depot plugin can join a live note.** Its backend connects to a Depot note room with your Depot sign-in (the
  token stays in Cockpit), keeps the room's document in step, and joins again with no lost text when Depot closes the
  connection after a few minutes. The plugin reports whether the note is live, reconnecting, out of date, or needs you to sign
  in again, and it asks for a sign-in only once instead of retrying. Plugin Depot 0.34.0. The editor that shows it follows.

- added: **live Markdown files.** When a file source shares a file live, the Markdown workspace edits it as you
  type: others' changes appear without moving your cursor or selection, Ctrl+Z only takes back your own typing,
  and there is no Save. A green dot on the tab says the file is live; an amber dot says your changes are not
  shared yet (offline or signed out). Sources without live sharing work as before (plugin SDK 3.46.0).

- added: **a live note's text and the room stay in step both ways.** The Depot plugin now reads and writes a live note with
  Depot's own Markdown converter, so what Cockpit saves is byte for byte what the web saves. Typing changes only the block you
  type in, and what others type comes back as small text changes that leave the rest of your text alone. Plugin Depot 0.36.1.
  The editor that uses it follows.

- added: Depot note invitations show a toast with **Join**, and a silent desktop notification while Cockpit is in
  the background. Closing means Later and keeps the invitation unread. Repeated invitations for the same note and
  account show once per connection. Join opens the note in your browser until the native note editor is available.

- added: **the New meeting note dialog.** The same choices as in Depot: project (only those where you are Editor, defaulting to the Depot project of the active Cockpit project), topic with the file name as it will be made, folder, template and attendees. Cockpit sends only those choices; Depot writes the note from its template and sends the invitations. "Open in Cockpit" opens the new note in your browser for now. The button that opens it comes with the Notes tab (Depot plugin 0.33.0).
- added: **Notes in the Depot dock.** See live notes and their participants, join or watch, open a new meeting note,
  and browse recent Markdown notes. Invitations label only the matching connection's live note; the Inbox link,
  rail count and status text follow Depot's current list (Depot plugin 0.35.0, AC-1577).
- added: **dock badges can use the same semantic tones as side-menu badges.** `DockPanelBadge.Tone` keeps amber
  by default and supports green live counts and quiet counts; `SetStatusText(text, tone)` colours a plugin's status
  text the same way, while the original overload stays faint (UI SDK 3.21.0, Cockpit 0.142.0, AC-1577).

- added: **clearer self-hosted model pricing.** A provider can state that a configured model runs on its own hardware, so model choice shows "self-hosted / own hardware" instead of inventing a token price (plugin SDK 3.42.0).

- added: **a clearer notification center.** A notification can have a bold title with its text in grey underneath. Without
  a title it shows one line, as before. The startup toast now names up to three of what came in, each with its source,
  and says "+N more" for the rest. The panel groups its rows under "Still open from your last session", "Today" and
  "Earlier", and each group has its own **Clear read**, which removes only what you have read. The source tag shows the
  plugin's own icon. Plugins set the title with `PluginNotification.Title` (plugin SDK 3.41.0, Cockpit 0.132.0).

- added: **a save conflict in the Markdown editor no longer loses your text.** When the file changed in Depot since you opened it, nothing is written and a banner offers Compare (one column, red for lines only in Depot, green for lines only in yours, with who changed them), Reload, Merge (their new lines and yours, yours first where both changed the same lines) and Overwrite with mine. Depot files now also report who last changed them when Depot says so (plugin SDK 3.45.0, Depot plugin 0.30.0).
- added: **preview tabs and one tab per item for plugin workspaces.** A plugin can open a workspace for one item (a file,
  say): opening the same item again brings its tab forward instead of adding another. A preview tab has an italic title and a
  "preview" label, and the next preview replaces it in the same place; double-click it to keep it open. A plugin can also set
  its tab's title and mark it with a dot for unsaved changes. Plugins use `OpenWorkspaceAsync(typeId, WorkspaceOpenOptions)`
  (plugin SDK 3.45.0, plugin SDK UI 3.19.0, Cockpit 0.140.0).
- added: **a start-up screen.** Cockpit now opens a splash window straight away, before anything heavy loads, and shows the
  real steps of the start (settings, plugins, projects, sessions) instead of an empty desktop. A step that takes longer than
  4 seconds is marked slower than usual with a countdown, and after 12 seconds Cockpit opens without it and offers Retry;
  a failed step shows as a red step with a plain sentence. Plugins add their own step with `AddStartupStep` (plugin SDK
  3.38.0, Cockpit 0.130.0).
- added: **managed Claude and Codex CLIs on the headless server.** Install, Remove and auto-update in a server
  profile's settings now work there as on the desktop (no major jumps on their own). A managed version wins over the
  image's own copy; Remove falls back to it. The CLIs sit on a volume of their own (`cli`), and the agent's home is a
  volume too (`agent-home`), so a managed CLI and Claude's `.claude.json` outlive a new image. Sessions still run every
  CLI as `agent`; the server only downloads, checks the checksum and hands the copy over. Run
  `docker compose up -d` once with the new `compose.yaml`, or the two new volumes stay anonymous.

- added: **provider plugins can report what they know about their models.** Prices, peak windows, limits and quota
  state, each with its source and age, read without a session, also from a headless server. Nothing reports them yet;
  a provider that does not stays "unknown", never 0 (plugin SDK 3.38.0, Cockpit 0.130.0).
- added: **server admins can issue connect keys that never expire.** Server policy can disable permanent keys, and
  the Connect keys page and node tool make the choice explicit without changing the existing 30-day default.
- added: **a plugin can give a sidebar button its own icon** without a counter, through a new
  `AddSideMenuButton(title, onInvoke, iconKind)` overload (plugin SDK UI 3.12.0, Cockpit 0.126.0).
- added: **a price per profile in Productivity.** Usage a provider reports no cost for (Codex, a subscription) can
  get a dollar rate per million tokens in Productivity's settings; Overzicht names the profiles without one and
  where to set it. Plugins read the profile of a usage record as `CockpitUsageDelta.ProfileLabel` (host 0.125.0, SDK 3.34.0).

- added: **zoom and browser keys in the Browser tab.** Ctrl+plus, Ctrl+minus, Ctrl+0 and Ctrl+wheel zoom the page,
  and the zoom is kept per site, also after a restart. Alt+Left, Alt+Right, F5 and Ctrl+R go back, forward and reload.
- added: **plugins hear about an account change.** A plugin that contributes an OAuth MCP server can now subscribe to
  `McpServerAccountChanged` and drop what it cached about the previous account when someone signs in as another user
  or signs out. Only the plugin's own servers raise it, and it carries the server name, never a token.
- added: **sign out of a Depot connection.** A connection row in the Depot settings now has a "Sign out" button while
  it is signed in. It forgets the cockpit's token for that connection and keeps the connection itself, so signing in
  again is one click. Depot itself is not asked to revoke the token, and a session already running keeps its own until
  it expires.
- added: **the limits your organisation sets now hold.** When a provisioning manifest carries a `policy`, the cockpit
  keeps to it in every session, without rewriting your own settings: lift the policy and your own choices apply again.
  Sessions start at most in the permission mode it allows, delegated tasks stay under its ceiling, and approving every
  tool call can be switched off. Terminal and shell access for agents can be turned off. A profile on a provider or
  model the organisation does not list does not start and says why. "Drafts only, never send" can be put in every
  session's instructions, shown in Options as an instruction rather than a block. Scheduled backups can be made at
  least as often, kept at least as many and sent only to targets the organisation names, and keys and tokens can be
  kept out of every backup. Each limit is marked "Managed by <organisation>" where you would change it.
- added: When a Depot profile belongs to more than one organization during first-run setup, the cockpit now asks which organization to use before it applies any settings.
- added: agents can report booked or skipped hours to Uren · Week. Only the session that received the proposal can
  report it; the Agent column shows each result, skipped rows reopen, and bookings above the saved schedule stay red.
- added: Uren · Week can give its open proposal to an existing agent session or start one from a profile. The dialog
  previews the exact prompt, keeps the schedule limit and prior approval mandatory, and marks rows only after delivery;
  its visible destination follows the saved choice, and a failed status update cannot resend an already delivered prompt.
- added: Uren · Week, the hours proposal: per day the work schedule less your own entries, split over the projects in
  the proposal by measured time and rounded to 5, 15 or 30 minutes, never above the schedule. Own entries stand as
  their own rows, each line shows its status, earlier weeks keep the status of then, and "Kopieer als tabel" copies
  the grid as tab-separated text. Schedule, rounding and private projects live in Productivity's settings (0.3.0).
- added: a plugin's side-menu launcher can ask for a Material icon and set the tone of its badge (accent, success or
  neutral); Productivity uses both for its hours entry. Needs SDK 3.26.0 (UI 3.7.0) and host 0.115.0.
- added: Uren · Dag shows the time measured from your sessions beside your own entries: a strip of when you acted,
  your entries and your agents, the measured time per project, your time and agent time. Your time counts each
  minute once and gives it to the project you last acted on; an own entry over measured time wins it. The Uren badge
  now counts measured plus own time. Productivity 0.2.0 asks for `timeline.read-all`.
- added: plugins can open an existing session without changing or sending its input; a missing pane is reported.
- added: in the Browser plugin an agent session can ask to control a shared tab, and you can give it control yourself
  on the share card: it may then click, type, scroll and navigate in that one tab, only on that site. An amber line and
  a bar say who controls it and what it last did, **Stop** ends it at once, and your own click or key in the tab takes
  over until you **Give back**. Every form the tab would send waits for your **Send**, yours too while an agent
  controls it; a form to another site, or the tab leaving the site, is refused. Every action is logged, typed text only
  by its length.
- added: a plugin can ask its question as a card under the assistant's conversation instead of over it, with
  buttons to approve, pick another option or say no.
- changed: every MCP tool call in a conversation now shows by its server and tool, such as `browser.request_tab` or
  `agents.notify` instead of `mcp__cockpit-browser__browser_request_tab`, and the one a card belongs to says it
  "waits for your choice" while that card is open.
- added: plugins that offer a running-session picker can show each session's profile and whether it is busy, waiting,
  done or idle instead of making you choose from names alone.
- added: a plugin store can publish one zip per platform for a plugin with native parts. Cockpit downloads the one
  for your platform, and shows a plugin with no zip for it as incompatible ("No package for osx-arm64") instead of
  installing something that cannot start.
- added: an agent or the assistant can ask to look along on one of your browser tabs. A card appears in its own
  conversation with your active tab already picked; nothing is read until you approve, and a No or no answer reads
  nothing. After you approve it gets that tab's address, title and a screenshot at once, under the same stop-at-any-time
  sharing as any other shared tab.
- added: in the Browser plugin you can share the tab you are looking at with one agent session, after you pick that
  session on a card. The agent can then read only that tab (address, title, text and a screenshot), never cookies or
  other tabs; every read is logged, a bar says who is watching, and **Stop sharing** ends it at once. If the tab moves
  to another site, sharing pauses until you say to keep sharing there.
- added: a consent card can ask you to pick, for example which session and what an agent may do, and over the whole
  window when it belongs to no session. Such a card always waits for you: it is never remembered or skipped, and
  Escape or a timeout refuses it.
- added: a plugin can show one line of its own text in the status bar, such as the browser's "Browser · profile
  Raymond · 3 tabs", and replace or remove it as its state changes.
- added: a plugin's workspace can put its own buttons on the workspace tab strip, shown only while that workspace is
  active, so an action like **Dock in the rail** sits in the row above the workspace instead of inside it.
- added: a plugin you allow to (`timeline.read-all`) can read every session's timeline over a range: when it was
  busy, waiting or idle, what you did in it, its statuslines and what each turn spent, with day totals for anything
  older than 90 days. Without that permission in its manifest, it gets a refusal that names it.
- added: the session timeline and the usage history keep their raw lines for 90 days; older days are folded
  into one line per session and day (agent time, waiting time, operator actions, tokens, reported cost and turns)
  that stays. Your own time entries are never folded or removed.
- added: the Browser plugin lets you browse inside Cockpit with your own profile, as a tab or in the rail (also in its
  own window), with tabs, an address bar, sound and mute per tab. YouTube plays; a page that needs a video format the
  built-in browser lacks offers **Open in system browser**. The engine downloads once on first use. Off on macOS for now.
- added: a session that mounts Playwright MCP gets its own headless Chromium with an empty profile, handed over at launch
  on the SDK and the TTY route and on the headless server; it stops with the session and with the cockpit. The browser is
  Playwright's own, fetched on first use (checked against a pinned SHA-256), with Chrome or Edge as the fallback.
- added: the Browser's **Agents** side shows the tabs of the browsers your agents use, each with the session it belongs
  to, and a live picture of the tab you select (only while it is on screen). **Take over** lets you click and type in the
  tab while that session's browser calls are refused with a clear message until you **Give back**; **Stop agent** closes
  that session's browser, and its next browser call says you stopped it.
- added: a plugin can read your Cockpit projects by id and name, and which project the selected session belongs to,
  so it can keep a project instead of a folder name. In a plugin's settings for a server, it sees that server's projects.
- added: a plugin can bring its own dock panel into view (`OpenDockPanelAsync`), so a button like **Dock in the rail**
  opens the rail on it, or raises its window when it floats. A plugin cannot open another plugin's panel.
- added: a dock-rail panel from a plugin can keep its view while you collapse the rail or switch tabs, and can be
  undocked (⧉ in the rail header) into its own window with **⇤ Dock back** to return it. Whether it floats and where its
  window stood survive a restart. The assistant docks and undocks through the same mechanism, behaving as before.
- added: a plugin names what it asks for under `capabilities` in its `plugin.json`; the consent dialog and the plugin
  list say each one in plain words, and a name the cockpit does not know keeps the plugin from loading, with the
  reason in the plugin list. Your own time entries now go only to a plugin that asks for `time.entries`.
- added: a plugin's MCP tool can see who is calling it — your assistant, an ordinary session, or a remote caller
  with the connect key's name — as the cockpit verified it, so a tool meant only for you can refuse everyone else.
- added: a plugin can hand a running session a prompt, on SDK and terminal sessions alike, but only after you press
  Send on the cockpit's own confirmation card on that session. The card names the plugin, the session, its reason and
  the full text; it is never remembered and the consent bypass in Options does not skip it.
- added: the cockpit keeps a timeline per session in `session-timeline.jsonl`: when it went busy, idle or waiting on
  you, when you sent a message or answered a permission or question, and each statusline, with the project and the
  ticket it was on. What you sent or answered never goes in. A session left busy when the cockpit stopped is closed
  at the stop time on the next start.
- added: a session the assistant started that ends a turn without saying done, blocked or asking, gets one nudge
  to carry on; stalling again tells the assistant (`stalled`, with its last lines) instead of nudging twice. Ending on a
  notify, an open question or permission, or a run still going counts as a closing. Sessions you start yourself are left alone.
- added: every session the cockpit starts is told how a turn ends — done, blocked or a question, never an announced
  next step — that mail and run verdicts arrive in its inbox and wake it (so no sleep loops), and to look up a tool's
  schema when it fails unclearly. No briefing has to remember it any more; a project's own instructions still come first.
- added: **reminders** in Schedules, once or repeating. At its moment a reminder goes off as a cockpit notification
  with **Done**, **Snooze 10 min** and **1 hour**, also with the Schedules screen closed or hidden, and on every
  chosen channel, with buttons where the channel has them (Discord) or a text reply. One missed while the computer
  slept goes off when it is back, however late, saying "missed, was 09:00". Done on a repeating reminder opens the
  next occurrence; a channel without its plugin hands the reminder to the assistant. Agents create and manage them
  with the cockpit-schedules reminder tools.
- added: for plugin authors, `ICockpitHost.ShowToast` takes several `PluginToastAction` buttons and a sticky flag; the
  toast in the cockpit shows each as a button, the first one primary (Plugin SDK 3.15.0, host 0.100.0).
- added: for plugin authors, `StructuredQuestionJson.Parse` reads an AskUserQuestion payload into the channel question
  model, and `AnswerText` formats its answer consistently for the assistant (Plugin SDK 3.16.0, host 0.100.0).

- added: the **Schedules** screen, a plugin button under Plugins (Ctrl+Shift+S by default, changeable in Options →
  Shortcuts, and pinnable to the sidebar). Its tabs show the scheduled tasks with search, filters and a detail panel;
  an editor with a plain schedule builder or a cron, the next three runs, an agent prompt or a fixed message, and
  delivery to the installed channels with their targets; the run history with each run's output; and MCP &
  permissions. **Run now** shows "Running…" and then the outcome, and switching on a task that may change files asks
  whether it may run unattended.

- added: the MCP server **cockpit-schedules** in every Cockpit session, the assistant's and every agent's, on the desktop
  and the server: list, create, change, delete, switch on or off and run scheduled tasks, read their runs and output,
  and list the delivery channels. A profile leaves it out in its MCP selection. A task an agent creates or changes so
  that it may change files arrives switched off ("Needs your approval to enable"), and switching it on or running it
  over MCP asks you first; a run a task started may only read, and create reminders. The reminder tools answer "not
  available yet" until reminders arrive.

- added: a **Schedules** task delivers to Discord, in a direct message to you or in its channel, beside the cockpit
  notification. When the chosen medium's plugin is missing or the send fails, the message goes to the assistant
  instead and the run says so ("Discord: plugin not installed → handed to the assistant ✓"); only when that fails
  too does the run fail, with the reason. Discord also shows the assistant's questions with a button per option.
- added: for plugin authors, a chat channel can offer its sending half: `AssistantChannelContribution.Messages`
  (`IOperatorMessageChannel`, with its targets), and any plugin sends through an open channel with
  `ICockpitHost.SendOperatorMessageAsync`, listed in `OperatorMessageChannels`. A question sent along comes back to
  the sender's `onAnswer` under its correlation id, by button or text reply, once, from an allowed account only.
  Everything defaults to nothing (Plugin SDK 3.14.0, host 0.99.0).

- added: for plugin authors, the assistant channel contract carries questions. A question row from the assistant now
  comes with its options (single or multiple choice, and whether an answer in the operator's own words is welcome)
  and a correlation id, and `IAssistantChannelGateway.AnswerAsync` sends the choice back as the operator's answer,
  the same one the card in the app sends. A channel without buttons shows `FallbackPrompt()` ("Reply with 1, 2 or
  3"), and a reply such as "2" counts as that choice while the question waits. Rows can also carry named attachments.
  Everything defaults to nothing, so an existing channel plugin works unchanged (Plugin SDK 3.13.0, host 0.98.0).
- added: a **Schedules** task can hand a prompt to an agent profile, in a working directory that profile allows
  (`$VAR` and `%VAR%` expanded), and deliver its answer; an empty answer is nothing to deliver. A task that may change
  files asks you first when its schedule fires, unless you marked it **Run unattended**, and always when an agent
  starts it over MCP; unanswered for an hour, the run is skipped. A run you start yourself asks nothing. The run
  history keeps the id of the delegated task, whose transcript is in the delegated-tasks view.
- added: for plugin authors, `ICockpitActions.DelegateAsync` gains an overload with a `taskStarted` callback that
  receives the delegated task's id as soon as the task exists (Plugin SDK 3.12.0, host 0.97.0).
- added: heavy test runs and local CI gates now wait their turn in one queue for the whole machine. A run starts
  once the measured CPU, memory and free disk leave room for what that kind of run cost before, a gate before a
  merge goes ahead of an exploring run, and a session that closes gives its place back. The status bar's
  **Heavy runs** shows who runs and who waits, and why ("waiting: CPU 85%"). The ceilings are settings under
  `heavyRuns` in `cockpit.json` (75% CPU, 85% memory by default), and they step down on their own when a run fails
  with a database timeout on a busy machine. **Run local checks** now answers at once and delivers its verdict to
  the session's inbox.
- added: closed sessions' retained worktrees are checked again after fetching, with a visible reason when work
  must stay. Cleanup also removes missing worktree entries from other machines, session temp folders, and orphaned
  testcontainers, while preserving local work and compose projects used by a live pane (AC-1537).
- added: the assistant keeps one conversation but shows it per project. A rail beside the chat lists **Questions for
  you** (every open question and Allow/Deny, with a count), **All**, **General** and a thread per project; in All each
  row carries its project as a tag. Messages from other sessions arrive as cards with their sender, and status updates
  as one quiet line. The rail shows labels when there is room, icons when there is less (with « / » to choose, saved
  separately for the window and the dock), and a thread picker in a very narrow dock. A divider sets Questions and All
  apart from the threads (headed THREADS where labels show) and the threads from Overview, in the picker too.
- added: for plugin authors, `AgentMessage` (`Cockpit.Core.Abstractions.Agents`) gains `SubjectPaneId`, the pane a
  report is about when its sender is no pane, so it files under that pane's project; and `DockPanelRegistration`
  (`Cockpit.Plugins.Abstractions.Docking`, in the UI part) takes an optional `Badge`, a count on the panel's tab in the dock rail. Both
  default to nothing: a plugin that calls `Deliver` or registers a dock panel works unchanged.
- added: status updates that arrive one after another fold into one line, and Questions for you keeps what you
  answered today below the open questions.
- added: docked, the Assistant tab and the sidebar indicator count the questions waiting for you (a click on the count
  opens them), and a card beside the dock says when a question or a message arrives while the assistant is closed.
- added: a row can be dragged onto another thread in the rail (hold Ctrl to add it there as well), or moved with
  Move to project… from its grip or the M key; the toast offers Undo, and Ctrl+Z works while it stands.
- added: a project's thread can be closed, from its row in the rail (hover, the context menu or Delete) or by the
  assistant after you approve; it moves under Closed at the foot of the rail, keeps every row in All, and opens again by
  itself when something new arrives for that project. When a project has gone quiet the assistant suggests closing its
  thread in one light row you answer with Close or Keep open.
- added: the assistant can file its own turn under a project, split a prompt about two projects, answer in a block
  per project and ask a question about several projects at once, so each thread shows only its own part.

- added: a plugin on a server that this desktop does not have gets an **Install on this desktop** button under
  **Options · Server › Plugins**. It installs the plugin from this desktop's own plugin stores, with the usual checks
  and consent, and then asks to restart the cockpit so its screens load. Nothing is ever loaded from the server.
- added: **Sign in** on a Depot connection under Options · Server › Plugins › Settings now signs the server in through
  your browser. The server runs the sign-in and keeps the token; this desktop only opens the browser and passes back
  the one-time code, which is useless without what the server holds.
- added: **Options · Server › Profiles** is now the same profile screen as Options › Profiles, with every field it has:
  purpose, working folder, assistant, system prompt, memory cap, session defaults, default kind and view, delegation,
  MCP pre-selection, environment variables and the provider's own settings, all stored on the server. Model and MCP
  lists, the token estimate and the provider's checks come from the server. API keys and secret variables are
  write-only there; a provider sign-in runs on the server. A Claude profile's config folder and program are picked
  from what the server itself has.
- added: a plugin on a server can now be configured before it runs. Settings for a disabled plugin, or one waiting
  for a server restart, are saved on the server and used once it starts.
- added: Depot's own settings screen now also works for a server's Depot. Under **Options · Server › Plugins ›
  Depot › Settings** you see the server's connections with whether each is signed in, sign one in with an
  installation token, and remove one. Signing in through a browser is not offered there, because the server has none.
- added: a plugin installed on a server can now be configured from the desktop. **Options · Server › Plugins ›
  Settings** opens the same settings screen the plugin has under Options › Plugins, and Save stores it on the server.
  Keys and tokens are write-only there: the screen only shows that one is set, an untouched Save keeps it and an
  emptied field clears it. Every change shows in the server's audit log by setting name, never by value. The plugin
  has to be running on the server and installed on this desktop too.
- added: **Your settings follow you between machines through Depot.** With a Depot connection, the cockpit keeps your
  portable settings (profiles, projects, theme, shortcuts, notifications and the like, never credentials or paths on
  this machine) in your own account space, and picks up what you changed on another machine at the next start. A
  setting changed on both machines is never overwritten: you choose per setting which one stays. A change made while
  Depot cannot be reached is said once and sent when it can be reached again. Settings your organisation manages stay
  as it set them.

- added: **A managed start now opens the way your organisation chose.** When the provisioning manifest names a work kind, a
  reading level or the Simple view for the first start, the cockpit applies them as defaults: it opens in Simple, installs the
  plugins your stores recommend for that work kind, and gives the organisation's profiles that reading level. What it cannot
  apply (an unknown work kind, a reading level without a profile to put it on) is listed in the provisioning report.

- added: **Depot inbox** in the side menu, its badge the unread messages over every Depot connection, and an **Inbox**
  tab in the Depot panel. It updates live when Depot reports a change, shows one connection's inbox at a time with a
  filter per organization, and opens a message in Depot (**Open in Depot** for a note invitation, **Decide in Depot**
  for the rest) or marks it read. A sign-in that expired clears the list; a Depot that does not answer keeps the last
  list, dimmed. Each Depot connection asks for one more sign-in before its inbox shows.

- added: a plugin can keep an OAuth scope for the cockpit alone. No token a session or an agent gets carries it; Depot's
  inbox scope is the first, so an agent with the Depot connection cannot read your inbox.

- added: **Sign in to a Depot on the very first start.** The first-run wizard's "How do you want to start?" now offers
  **Sign in to a Depot** from the first launch on. Enter your Depot's address and sign in (your browser opens only when
  you click), then **restore your latest backup** from your Depot, or **set up from your profile and organisation**
  after you have seen what that installs. A Depot that does not set anything up for you simply does not offer the
  second choice. Offline or skipped, nothing about Depot is saved: you can connect later from the Depot settings.

- added: **Depot as a place for your backups.** Under Options → Backup, **Where to** now offers each Depot connection
  beside a file. A backup goes to your own account space in Depot, **Restore** lists what is there, and the scheduled
  backup can write there too. A backup that did not arrive whole is removed and reported, never listed; one larger than
  Depot accepts is refused with Depot's reason; a connection that is not signed in says so.

- added: a plugin can show a silent desktop notification, and clicking it brings the cockpit to the front at the
  place it is about. It never appears while the cockpit is the active window, and **Mute notifications** in a
  plugin's row under Options → Plugins switches it off for that plugin (UI SDK 3.20.0, Cockpit 0.141.0).
- added: a plugin can reach its own MCP server's other routes, such as a REST API or a live connection, with the
  sign-in the cockpit already holds for it. The token stays in the cockpit and only ever goes to that server's own address.
- added: an organisation can give the assistant a **rule set** through its provisioning manifest. It reaches the
  assistant ahead of what you asked it to remember, shows read-only under Options → Assistant, and leaves with the
  manifest. Your own memory is never written by it, and it is not in a backup or a memory export.

- added: a Depot-bound project whose check cannot get an answer, typically because the connection is not signed in,
  now says so once with a **Open Depot settings** button, instead of the Depot sync going silent.

- added: after a restore, the next start tells you which sign-ins came back empty and asks for each of them, with a
  **Sign in** button that opens that plugin's settings. A backup made with its credentials, or one with nothing left
  out, asks for nothing.

- added: **managed settings** from a provisioning manifest. A setting, plugin or profile an organisation locks is
  read-only in Options with "Managed by <organisation>", any change to it is refused and logged, and your own value is
  kept aside and comes back when the lock is lifted. Applying a manifest again no longer overwrites a value you chose
  yourself; it keeps yours and says the default changed. What is managed stays out of a backup.

- added: **Publish folder here…** in the Depot file browser. An Editor links a folder of the machine Cockpit runs on to
  a folder in the Depot project and presses **Publish now**: Cockpit shows what is new, changed, removed or skipped,
  asks, and then sends only what changed. A file that was changed in Depot since the last publication is a second
  question and is overwritten only on a yes. A file removed locally is moved to Depot's trash, and only if this link
  published it. Dot folders, links and files without an extension are left out, with at most 1000 files per run.
- added: **Upload** in the Depot file browser. An Editor picks one or more files and they land in the selected folder
  (the root when none is selected); text files become documents, everything else a file in the project. A path that
  already exists is replaced only after a yes, and Depot's reason shows when it refuses a file.

- added: a Depot change is now seen from the start and stays on the project card until you press **Sync now**, 
  instead of showing up 15 to 30 minutes late and vanishing at the next check. A server reports the flag in its project
  list and runs **Sync now** for a connected desktop, and its log says when Depot reported a change or a check started failing.
- added: the bundled **Schedules** plugin with its engine for scheduled tasks. A task has a cron schedule in a
  required time zone, fires each slot once, also across a restart or the daylight-saving switch, and either catches up
  once or logs the slots it missed while the machine slept. Its first action is a fixed cockpit notification; the
  management screen follows.
- added: **From Depot** on a server's Admin → Projects. It lists the Depot projects the server's own connection
  shares; **Add on <server>** clones the repository the project names and adds it as on the desktop, with its memory,
  MCP choice and behaviour. A project whose definition names no repository, or a URL carrying credentials, is refused.
- added: Admin → Profiles on a server opens a plugin provider's own settings, as Manage profiles does on the desktop,
  so a profile on, say, an OpenAI-compatible provider gets its base URL, model and API key from here. The key goes to
  the server and never comes back: the server only says that one is set. Saving with it left as is keeps it, and
  changing the base URL then asks for the key again. A new profile can now also pick a provider that has no profile
  yet. The provider's UI part must be installed on this desktop too.
- added: a **What's new** button on the update banner. It lists the changelog entries between the build you are on
  and the one on offer, so you can see what an update brings before you install it. When GitHub cannot be reached
  it says so, and updating still works.
- added: two MCP servers for a coding profile on an OpenAI-compatible provider: `cockpit-coding` (read with
  offset/limit, glob, grep, edit, write) and `cockpit-coding-shell` (one PowerShell or bash command, synchronous).
  Both stay inside the session's working directory; tick them in the profile's MCP checklist, and untick
  `filesystem` to keep whole-file reads out of the session. The shell needs shell access switched on in Options.
- added: the server image now has `curl`, so a flow's agent can call an HTTP API from its prompt.
- added: a Workflows step's Working directory can name a variable of the server's environment (`$NAME` or `${NAME}`),
  so one flow runs on the desktop and on the headless server; an unset variable fails the step and names it.
- added: `Cockpit --remote <server>` opens a separate window on one connected server, with its sessions, panes, Health
  and Admin. It keeps no state of its own on this machine, starts no local backend, and leaves the global hotkeys to
  the local cockpit.
- added: Depot connects with an installation token, as well as through the browser. On a server, where there is no
  browser, open **Admin → Plugins → Depot → Settings**, give the Depot address and a token you made in Depot under
  Account, and the server signs in. The token works once and is never stored; a token Depot refuses leaves no
  connection behind.
- added: a plugin can offer its own settings for a server in **Admin → Plugins**; what it changes happens on the
  server, and the audit names the plugin and the action, never what was sent.
- added: **Admin → Plugins** on a server offers "Restart the server now" after a plugin change. The server stops the
  way a `docker stop` stops it and compose (`restart: unless-stopped`) brings it back; with sessions running there,
  it asks first.

### Fixed

- fixed: **the assistant's conversation no longer goes blank or jumps while you scroll (AC-1880).** Scrolling through
  a long conversation, also while a reply streamed in and most of all since threads put short status lines beside
  long replies, could show an empty pane for a moment and pull the view back. A row the window has not shown yet
  now keeps the height it was first estimated at until it is drawn, so the rows above where you read no longer
  move under you. The same holds in a session's transcript.
- fixed: **the Projects page shows every connected Depot again.** A Depot whose team projects were all added or
  hidden already, or whose list could not be refreshed, used to vanish from "From your team". Each connection now keeps
  its own section: one with everything added says so in a single line, an unreachable one shows its "last known list"
  line, and a failing one shows why. A team project that has no Cockpit project definition yet now shows in its
  server's section too, saying so, instead of being left out without a word.
- fixed: **the status bar no longer flickers while you hover Managed worktrees, Delegated tasks or CPU/RAM.** Their
  tooltip opened over the pointer at the bottom of the screen, closed, and opened again; it now opens above the bar.

- fixed: **Schedules can no longer take the cockpit down when its reminder count arrives.** A count that came in
  while the Plugins button had no counter attached crashed the app; it is now skipped.

- fixed: **a Panels tab no longer shows through the Simple view.** With Uren, Overzicht, Projects, Autopilot, a
  dashboard or any other tab that is not a Sessions tab open, switching to Simple left that tab's content standing
  under Simple's own pages. It now steps aside, and switching back to Panels shows the same tab as you left it.
- fixed: **typing on a website in the Browser tab.** No character reached a page, so a search box such as YouTube's
  or a form stayed empty, and Enter sent no form. Letters, digits, accents (also through a dead key), Enter, Tab, the
  arrows and Ctrl+A, Ctrl+C and Ctrl+V all reach the page now, and only the browser's own keys stay in Cockpit.
- fixed: **Productivity shows project names, tickets and sessions instead of ids.** Uren › Dag named a project by its
  bare id and Snel vastleggen by the session's worktree folder; both now show the project's name, and a line saved
  with a worktree folder counts with its project. Each project and Agents actief fold open per session as project ·
  ticket · session name, and Overzicht's Agents table shows the ticket, the session name and the profile. An id that
  belongs to no project reads "Onbekend project (…)" with a tooltip (Productivity 0.7.0).

- fixed: **the Browser tab fits the page on a display scaled above 100%.** At 125% or 150% the page was drawn too
  large, so its right side, its scrollbars and the buttons at the bottom of a dialog fell outside the tab. Dragging a
  scrollbar past the edge of the tab and slow touchpad scrolling work too now.
- fixed: **a login in the Browser tab survives a crash.** Cookies reach disk as soon as a page has loaded, instead of
  only every half minute or when Cockpit closes normally.
- fixed: **the first download of the browser engine says what happens.** It shows how many MB are done, says the
  browser opens by itself afterwards without a restart, and a failed download has a "Try again" button.
- fixed: **Cockpit no longer freezes when a session ends while the browser is open.** With a browser tab open, the
  end of any session set off an endless chain of updates in the browser plugin (0.7.2) that kept the window from
  drawing or answering a click, until the status bar was hidden to save it. The status bar also no longer redraws a
  plugin's line when the text has not changed.
- fixed: **"Icons only" in the Assistant window is remembered.** The thread rail's choice was dropped every time the
  layout was saved, so it came back as icons plus labels after reopening the window or restarting the cockpit.
- fixed: **agents get their own browser on Ubuntu 24.04 again.** On Linux the agent browser now starts the
  installed Chrome before the downloaded headless shell, which Ubuntu's AppArmor stops from sandboxing, and a
  browser that fails to start says why in the log instead of leaving the session silently without one.
- fixed: **already available providers show up during first start.** Step 4 now offers bundled and approved installed
  provider plugins such as Claude and Codex even when step 3 did not install anything or request a restart.
- fixed: **you choose what powers the assistant during first start.** The assistant step now offers the providers you
  picked or installed, alongside Ollama and LM Studio, without choosing one for you. Its existing profile editor shows
  only the provider details needed there, and lets you finish setting up an installed provider later.
- fixed: **Claude Code carries through first start.** "Install and restart" now installs and asks for permission in
  the setup itself, returns to "Your assistant" with Claude Code selected, and creates that assistant profile once
  Claude Code has started; opening Options is no longer part of setup.
- fixed: **Claude Code is found in its native install location.** First start and new Claude sessions now find the
  launcher in `~/.local/bin` even when a GUI launch does not carry that directory on `PATH`.
- fixed: **the assistant step counts the providers you chose.** A provider ticked in "What you have" is listed on "Your
  assistant" with what is still to do (install it, approve it), instead of the page saying only Ollama and LM Studio are
  available. Plugins start after the setup, so such a provider can be picked as the assistant's profile once the cockpit has started.
- fixed: **Next waits for what you ticked in "What you have".** A provider you ticked and did not install holds Next, with
  "Press Install for what you ticked, or untick it."; Next itself never installs, and what a found CLI ticks for you counts too.
- fixed: **Next waits for a profile when the assistant is on.** With "Enable the assistant" ticked and no profile, Next is off
  and says why; Back, Skip and switching the assistant off still work.

- fixed: **the first start says what "Set up from my profile and organisation" installs.** The screen before "Set it up" names
  your organisation instead of an id and lists the plugins, profiles, projects and settings it brings, with counts and
  names. After "Set it up" it says what was set up, or why nothing was, and Next waits until you have made that choice.

- fixed: **a restored Depot connection asks for its sign-in once, and stays until you answer.** After a restore the
  notice names the connection, stays on screen with a **Sign in** button that opens the Depot settings, and the
  startup check no longer says it a second time. A cockpit that never was a node no longer asks for a node secret.
- fixed: **the Projects page reads Depot again after you sign in or switch account.** The red "Sign in to this Depot
  connection" line, or the other account's shared projects, no longer wait for Refresh.
- fixed: **searching Options no longer shows a raw error.** Typing in the Options search box could fill the left
  pane with a JSON exception when a plugin's token had been emptied by a credential-free backup restore or a
  forgotten-password reset. An emptied value now reads as not set, and a plugin page that cannot be opened says so in
  one line on its own page instead of breaking the search.
- fixed: **one sign-in message after a restore, not a string of toasts.** After restoring a backup the cockpit asks you to
  sign in again with one message and a Sign in button. A scheduled backup, the settings sync and the Depot check no longer
  add their own "sign-in needed" toast on top while that sign-in is pending. A failed backup still shows on the Backup page.
- fixed: **a Depot connection no longer shows the previous account's projects.** Signing in as someone else on the same
  connection, or signing out, now clears the project list the cockpit remembered for it. Before, with Depot unreachable,
  the last list of the account that had just left could still be shown as the "last known list".
- fixed: Options → Backup now says when and where the last scheduled backup went ("Last backup: 2026-10-24 12:00 to
  Depot: Staging."), where the line stayed empty after a run that succeeded. A run that happened since the cockpit
  started shows when Options opens, without a restart; a failure that is still standing is shown instead.
- fixed: startup no longer replaces `cockpit.json` once per bundled plugin when nothing changed, and batches
  first-install pins into one save, removing avoidable disk I/O and sharing-violation windows.
- fixed: a backup no longer fails with "The process cannot access the file" when it starts while the cockpit is
  saving its settings, for example right after start or a sign-in; it waits the save out and carries the settings whole.
- fixed: an idle assistant conversation no longer records a binding error while no inline consent card is open.
- fixed: Productivity 0.6.2 is ready for its first store release with its category, icon, project links and
  planning-and-tracking audience in place, and it can be selected in the manual publisher.
- fixed: a prompt supplied to `StartSessionAsync` is submitted as the new desktop session's first turn once its
  runtime is ready, instead of being left in the composer for an operator to send manually.
- fixed: Quit from the tray and the restart after an update now close Cockpit the same way as closing it from the desktop,
  so plugins that tidy up on the way out (the browser's engine) get to do that on every route.
- fixed: searching Options no longer leaves a plugin's field labels on screen without their boxes (the YouTrack
  instance cards showed only "Label", "Instance base URL" and "Permanent token"). A label now shows and hides with
  the field it names, and the hint below a card's last field goes with that field.
- fixed: a Codex session in a terminal pane now gets the project's instructions and the cockpit's standing ones;
  it used to start without any of them.
- fixed: tests that create temporary Git repositories no longer overwrite the identity of the repository running
  them when they inherit a Git repository override.
- fixed: the **Quick note** window closes again once the note is saved, as it did before; it stayed open after every
  successful save, which looked like the save had failed and invited a second, duplicate note.
- fixed: Options no longer gets stuck when a profile uses a provider plugin that is not installed or switched off: the
  profile editor kept losing that profile's provider, after which Options could neither keep track of changes nor close.
- fixed: the assistant docked beside the sessions or in the Simple view's own column no longer draws the rounded frame
  of its floating window inside that square edge, so there is one hairline where it meets the rest of the cockpit
  instead of two; the Simple column also starts right under the title bar instead of a strip lower, and right
  against the sidebar instead of a strip to its right.
- fixed: in the Simple reading level a run of tool calls to one server is one step ("Used depot 4 times") instead of a
  column of identical "Used depot" lines.
- fixed: the file preview dialog now keeps rendered markdown, source text and images the same distance from the
  dialog's edges as its header, instead of drawing markdown flush against the left edge.
- fixed: a plugin request to a server that does not fit what the plugin expects (empty, a missing field, a field of
  the wrong type) is now refused as an invalid request instead of being reported as a plugin failure.
- fixed: Proxmox's **Show fingerprint** now reads the certificate where the plugin connects from. For a server's
  Proxmox that is the server, not this desktop.
- fixed: a connected server now refreshes its displayed latency, and clearly shows when its regular answer times out.

- fixed: **From Depot** on a server offered "Add on <server>" for a Depot project whose definition names no repository, and only refused it afterwards. The button is now disabled with the reason beside it; the server still refuses such an add. Needs Cockpit 0.95.0; Depot 0.12.1.
- fixed: installing a plugin on a server no longer reports "Install failed." when it worked. It goes on to the
  consent step, which shows the server's own SHA-256 of the plugin, and the server pins only that hash.
- fixed: an approval card with a long request (a big behaviour prompt, a long message) now scrolls its content inside the card, so the title and Approve/Deny always stay on screen and clickable.
- fixed: closing the companion window with its X button, Alt+F4 or the taskbar now keeps it closed at the next start, like the menu toggle does.
- fixed: the selection no longer ping-pongs between two sessions when it changes twice in one tick; the focus move follows the current selection.
- fixed: **What's new** now opens on the changes at once. They are read when the update check finds a build, and only
  read at the click when that earlier read failed, with a "Reading the changelog…" line meanwhile.
- fixed: a list item that wraps onto an indented second line was cut in two on screen, the rest of the sentence
  landing outside the bullet. The wrapped line now stays in the item, in **What's new** and anywhere else lists render.
- fixed: a server's event stream sent the assistant's conversation to every connect key, while only the key
  that holds the assistant may read it. Other keys no longer receive the assistant's events.
- fixed: on Linux, two cockpits writing the same `cockpit.log` could overwrite each other's lines, leaving
  half lines, blank lines and lost entries. Each line now lands whole.
- fixed: on Windows, a session's agent and everything it started now stop when the Cockpit stops, crash included.
  Before, a crashed or restarted Cockpit left those agents working on their branch behind a pane that read Idle.
  Anything an older run left behind is stopped at the next start, with a notice that names the pane, and
  `stop_agent` now says when a pane had no running process.
- fixed: Cockpit no longer opens a browser tab by itself to sign in to an MCP server, such as a Depot connection
  whose sign-in has run out. It shows a notice that names the server, with a **Sign in** button. The page the
  browser lands on after signing in now names the server too, so it can't be mistaken for some other login.

- fixed: connecting to a server or pairing a node in Options → Security and then closing Options with Apply deleted
  the new connection from the saved list, so the assistant saw no node. The MCP servers list now keeps what was added
  while it was open, and `list_profiles` shows a node's profiles even before `list_sessions` has asked that node.
- fixed: on an OpenAI-compatible provider (a plugin provider, Ollama or LM Studio), a tool result that carried waiting
  inbox mail, such as `run_status` after `start_run`, reached the model as `Microsoft.Extensions.AI.AIContent[]`
  instead of the output. The model now gets the text of every part.
- fixed: picking OpenAI (or another plugin provider) for a new profile no longer shows an exception under the provider
  picker, Remove on that half-filled profile no longer crashes the cockpit, and a profile keeps the provider settings
  it was loaded with until its settings panel is filled in. A Gemini/OpenAI profile without a model now says so when
  a session starts.
- fixed: selected Options profiles now use the settings-navigation accent rail and visible keyboard focus; long
  profile names are ellipsized and show their full value on hover.
- fixed: an OpenAI-compatible session no longer fails with "maximum context length" after reading many large files in
  one turn. Each tool result is cut at 50 KiB or 2000 lines, older results are shortened once the conversation nears
  the model's context, and a turn that uses up its tool budget is asked to wrap up. The bounds are set per profile
  under `turnLimits` in the provider config, e.g. `"turnLimits": { "contextWindowTokens": 262144 }`.
- fixed: an update now waits until every Cockpit instance from this installation has closed, protecting running binaries.
- fixed: a server now refuses a state with encrypted credentials before it starts; protect its unencrypted state volume
  through the host and volume controls instead.
- fixed: a server's assistant conversation (its transcript and its prompt) is now refused for any connect key that does
  not hold the assistant; it used to answer every operate key. The assistant line of a server says what really happens:
  while this laptop holds the line the server's assistant stands down and you talk to your own, which steers the node.
  Cockpit 0.79.0.

### Changed

- changed: **the cockpit reads its settings file once instead of on every lookup.** It was read, parsed and
  decrypted again by every setting it served, 193 times before the main window showed; now once, and again only
  after a save or an edit to the file from outside.

- changed: **the Projects page is a list with a detail pane.** A toolbar across the top holds the search field,
  Refresh, the category chips, the Comfortable/Compact switch and + New project. Projects sit in one section per
  organisation and server — the heading always names the Depot server, so two servers with an organisation of the
  same name stay apart — with this machine's own projects in theirs; a server that cannot be reached gets its own
  section with the reason and Try again. Each row says where the project runs, when it was last opened and how it
  stands, and its columns follow the width of the list rather than the window. The selected project's details stand
  on the right, and the selection stays put when the list refreshes. The Cards, List and Continue layouts are gone.

- changed: **Depot files now keeps the tree full-width above a compact file detail.** Documents show only their first
  heading and paragraph; artifacts keep Download, Open and sharing controls without rendering an image or text preview
  inside the rail. Shared artifacts carry a link icon in the tree, in both light and dark themes. Depot plugin 0.22.0.
- changed: **the plugins in the sidebar are cards.** Each plugin that adds buttons and a section gets one foldable
  card named after it, with its settings gear in the header; plugins with a single button share one "Plugins · n" card.
  The cards stand at the bottom of the sidebar just above Plugin store, and in the Simple rail above Settings. The
  fold is remembered across restarts, and a folded card shows the sum of its counters. A row shows the plugin's own
  icon in the quieter secondary text colour, and a counter is a small amber pill. Depot, Schedules, GitHub Pull
  Requests, GitHub Issues, YouTrack, Autopilot, Workflows, Prompt Library, Transcript Search and Productivity bring
  their own icon, and Productivity's stopwatch sits straight under Overzicht.
- changed: **the nightly ships only the Velopack files.** The nightly release no longer carries the Linux tarball, the
  macOS `.app.zip` and `.dmg` or the AppImage; the in-app updater and the plugin SDK are unchanged, and a nightly now
  comes in through the update channel. Stable releases still ship those packages.
- changed: a Kimi or opencode session started on a model the agent does not offer, or refuses, now fails to start
  and says why, instead of quietly running on the agent's own default model. This also applies to a model chosen in
  the profile's launch options; a stale "Default model" in the provider's own settings is still skipped quietly.
- changed: plugins can now be told which MCP servers a session mounts (`SessionResourceRequest.McpServers`), and what a plugin puts in a session's environment, such as `GH_REPO`, now also reaches SDK sessions and sessions on the headless server, not only terminal panes.
- changed: Depot projects are linked as `organization/project` as soon as the Depot gives organizations, and links you
  made earlier are moved over on the first contact, with a line in the log. A Depot without organizations keeps working
  as before, and a link that matches no single project is left alone with a warning. Needs Cockpit 0.91.0; Depot 0.11.11.
- changed: the "running out" warnings for a provider (context window, 5-hour and weekly limits) moved from Options →
  Sessions to that provider's own plugin page under Options → Plugins, which Claude Code and Codex now have, with a
  gear in the plugin manager. Searching Options for a signal such as "Week" still finds them.
- changed: an OpenAI-compatible session (Gemini/OpenAI, GitHub Models, Grok, OpenRouter, Ollama, LM Studio) ends its
  turn when the model answers without a tool call, and nudges a model that stops on an announcement once instead of
  twice. A profile can set `turnLimits.maxContinuations` in its provider config to change that.
- changed: the Autopilot workspace and its settings reach the runs, the plan, the queue, the history and the templates
  only over Autopilot's own plugin channel, the first step to running Autopilot's backend on a server without a window.
  What you see and click is unchanged. Needs Cockpit 0.86.0; Autopilot 0.24.3.
- changed: Autopilot ships its workspace and settings in an assembly of their own, so its backend part names no window
  library and loads on a server without one. Nothing changes on screen. Autopilot 0.24.4.

### Removed

- removed: **pin to sidebar for plugins.** Plugins no longer float in a "Plugins ›" list, so there is nothing to pin
  to; the order you chose in the plugin store still decides which card comes first.
- removed: the Depot plugin no longer falls back to a Depot's MCP tools when that Depot is too old to list its
  projects over REST; such a Depot now says it is too old. The plugin itself talks to Depot over REST and the event
  channel only, and a session still gets the Depot MCP server as before. Depot 0.21.0.

### Added

- added: Options on a server has an Assistant page, right under Profiles, for an admin key: see whether the server's
  assistant runs and why not, turn it on or off, copy one of the server's profiles in (its secrets stay on the server)
  and change that profile's model, mode, MCP sets, variables and instructions field by field, after which the
  assistant restarts. Which sources may skip the consent card shows there, but can only be changed on the server
  itself. Every change is in the Audit log under the key that made it. Cockpit 0.88.0.
- added: an OpenRouter, Gemini, GitHub Models or Grok profile on a server can leave its API key empty and take it from
  the container secret instead: set `OPENROUTER_API_KEY`, `GEMINI_API_KEY`, `GITHUB_MODELS_TOKEN` or `XAI_API_KEY` in
  `session.env`. The Health tab then says "✓ API key from secret", and the profile screen accepts the empty key.
  The variable is only used for the provider's own host; a profile with another base URL needs its own key. A key
  typed into a profile still reads "✓ API key". Needs Cockpit 0.83.0; OpenRouter 0.4.0, Gemini 0.6.0, GitHub Models
  0.4.0 and Grok 0.3.0.
- added: the Health tab says how a profile is signed in, from what the CLI itself reports: "✓ Signed in · renews itself"
  for a Claude or Codex subscription login and "✓ API key" for a key, and plain "✓ Signed in" when the CLI says
  something Cockpit does not recognise. No credential is read, only the CLI's own status. The server's `/api/v1/health`
  carries it as an extra `credential` field per profile. Plugin SDK 3.4.0 (`CredentialKind`); Claude 0.26.0 and
  Codex 0.10.0 need Cockpit 0.83.0.
- added: a permission prompt in a pane on a server offers "Allow for this session" next to Allow once and Deny. The
  server then stops asking for that tool with that exact input until the session ends, and a key without the
  permission grant is refused as before. The button only shows when the server says it supports it (`/whoami`
  `allowsForSession`); an older server never sees it. On this machine "Always" now also holds for the rest of the
  session on Claude, where it used to act as a single allow. Cockpit 0.82.0.
- added: the headless server image keeps its own data. It declares a volume for the state, the clones and worktrees, the
  Claude and Codex logins, the SSH keys and the brain, so `docker run` without `-v`, Portainer or another compose no
  longer loses the certificate and its fingerprint on a new container. A bind-mount the server or the agent cannot
  write now stops the start with the owner to set, instead of failing later. `deploy/README.md` has a "Persistent data"
  section: what each volume holds, backup and restore, and bind-mounts. The image never contains a secret.
- added: local Ollama and LM Studio profiles now say whether their model server is reachable on the server Health tab.
  Cockpit 0.84.0.
- added: the headless server's compose file brings the assistant's brain along. A `brain-sync` service keeps an
  include list of the AI-OS tree (`Me.md`, `Me-Reference.md`, `Memory/`, `AGENTS/`) in sync with Nextcloud, so an agent
  session reads `~/Nextcloud/Notes/AI-OS/Me.md` as on the desktop and its notes reach the desktop again. A change on
  both sides keeps both versions, a failed sync is never repaired by a resync on its own, and the Nextcloud app
  password stays in that service: the cockpit container and its sessions never see it. Setup in `deploy/README.md`;
  compose now needs `secrets/brain-rclone.conf` (may be empty) and `brain-instructions.md` before it starts anything.
- added: the server's Health tab shows a Schedule column for each scheduled run, with the time zone in the heading
  (or after the schedule when the runs differ), and the sign-in without a browser counts down how long its code stays
  valid. The Workflows plugin (0.34.0) fills in the schedule, only when it could read it. Plugin SDK 3.3.0:
  `PluginHealthRow.Schedule` and `TimeZone`, `LoginFlowStep.ExpiresAt`; a plugin that sets any of them needs
  `minHostVersion` 0.77.0. Cockpit 0.77.0.
- added: Options on a server now opens on Projects: the server's projects with their folder there, and "clone onto
  the server" from a repository URL, a branch and a name. The server clones with its own git credentials, so none are
  sent from here, and a URL that carries a user name, password or token is refused; once done the page says where the
  clone landed, how large it is and how long it took. Remove takes a project off the server's list and leaves its
  folder. "+ Start on <server>" offers these projects, and a session started on one runs in its clone. On the backend
  API: `GET`, `POST`, `PATCH` and `DELETE /api/v1/projects`, all audited; an operate key may only list the projects in
  its scope, by id and name. Cockpit 0.75.0.
- added: Options on a server has a Profiles page. It lists the server's profiles with their sign-in, which only reads
  ("signed in", "sign-in expired", "key from secret"), and New profile, Edit and Remove. The editor changes model,
  permission mode, MCP sets and plain environment variables; a secret variable shows as "set on the server" and an API
  key never appears. A save sends only what you changed, so the secrets on the server stay where they are. A request
  that carries a credential, a program path or a variable that changes how programs load (`LD_PRELOAD`, `PATH`,
  `NODE_OPTIONS`, `BASH_ENV` and the like) is refused. Any key can list the profiles it may start through
  `/api/v1/profiles/startable`. The page shows its profile count in the dialog's navigation.
- added: a connect server's header line has a Health button that opens the server's health: an alarm when a provider
  login on the server has expired (with the runs that did not run since and the Discord message sent to you), the
  sign-in per profile, the server's version, uptime, assistant, Discord and connected keys, and the scheduled runs with
  Run now. A badge on the button counts the open alarms, and the header says "15 scheduled · Discord online". With an
  admin key, "Sign in again" signs the profile in without a browser: the link and code, or a field for the pasted code,
  appear in the tab and the sign-in itself stays on the server. An operate key sees the tab and Run now, and is told to
  ask an admin key to sign in.
- added: an admin can manage plugins on a connected server from its Options window. Installed plugins can be enabled,
  disabled, or removed for the next server restart; server store credentials remain on the server.
- added: you can work in a session pane on a connect server. The composer sends to the session there, and a permission
  prompt gets Allow once and Deny when the key may answer permissions; a key that may not sees the prompt with "This
  key may not answer permission prompts." and no buttons. While the group says Reconnecting the composer and the
  buttons are off and come back by themselves; nothing is queued on this laptop. `/api/v1/whoami` now also says
  `mayAnswerPermissions`.
- added: an admin key opens Options on the server it connects to, through Admin in the server's header line: the
  server's own connect keys and its access audit, with "Provider credentials never cross this connection." above every
  page. Issue a key with a capability and a scope, rotate one (a second key with the same scope, after which you revoke
  the old one), change the scope of an operate key, revoke a key, and lift a locked-out address. A new key is shown in
  full once, masked until you choose Show, and Done forgets it; the server keeps only its hash. The audit log lists
  the latest first and names the key that acted by its label. The same actions are on the backend API
  (`POST /api/v1/keys`, `DELETE /api/v1/keys/{prefix}`, `PUT /api/v1/keys/{prefix}/scope`, `GET /api/v1/audit`), for an
  admin key only. An operate key still sees Admin locked. Cockpit 0.72.0.
- added: a server you connected with a key now stands in the session list as a group of its own, beside "This laptop":
  its sessions as far as the key may see them (never a count of the rest), a header line with its connection,
  latency, version and uptime and a Disconnect, who holds the assistant, and "+ Start on <server>" with the server's
  own projects and profiles and a first message. A session there opens in the grid with a blue band and the server's
  name, read-only for now; stopping it asks once and ends it on the server. When the line drops the group says
  Reconnecting and the panes stay; it comes back by itself and nothing is shown twice. The status bar shows each
  server's connection, and the server's card in Options › Nodes follows the same connection instead of polling.
- added: the Health tab now shows every active scheduled workflow's latest structured outcome and next run in the
  schedule's time zone, and an operate key can run it immediately even when it has no manual trigger. Workflows
  0.33.0, needs cockpit 0.69.0.
- added: Discord reports whether its bot is online, its name, DM delivery and the time of the latest message. Discord
  1.6.0, needs cockpit 0.69.0.
- added: an operate connect key can read the server's health through `GET /api/v1/health`. It shows each profile's
  sign-in (signed in, expired or not checked, and when an expiry was announced), the server's version, image, start
  time, who holds the assistant, and the usable keys by label and capability, never a key prefix. It also shows the
  plugins' health rows, only for the projects the key may reach. A health row can offer an action, such as running a
  workflow now, which the key runs through `POST /api/v1/health/{section}/actions/{action}`. Running such an action is
  deliberately allowed for an operate key; changing anything still takes an admin key. A plugin that does not answer
  within ten seconds is reported as timed out. Every run and every refusal is recorded in the access audit. The anonymous `/healthz` is unchanged. Cockpit 0.69.0,
  plugin SDK 3.2.0.
- added: the Claude provider can run its CLI under a separate user that shares a group with the cockpit, the way the
  server image will: with `COCKPIT_AGENT_GROUP` set to that group's id, the MCP config, the prompt file and the
  statusline relay it hands the CLI are opened to that group and to no one else. Without it nothing changes. Stopping
  a session first asks the CLI to quit, so it also ends when it runs as another user, and a kill the system refuses
  no longer breaks the teardown. Claude provider 0.25.0.
- added: in the server image, agent sessions run as their own user. Claude and Codex, including their sign-ins, can no
  longer read the server's state, its secrets or its process, and still get the session's environment. The server
  reads their logins and transcripts. Clones and worktrees live under `/work`: the server sets both roots there
  itself when they are blank (`COCKPIT_CLONE_ROOT`, `COCKPIT_WORKTREE_ROOT`), and a root set in the settings stays.
  The secret files on the host may now be owner-only. `session.env` is now a required file (it may be empty) that
  reaches only the server and its sessions, no longer the container's environment. Cockpit 0.67.0.
- added: the server answers `GET /healthz` on its node port without a key, so Docker can tell whether it is
  healthy: 200 when every check holds, 503 when one does not, with only each check's name and whether it holds. The
  first check is the Workflows scheduler, which reads unhealthy once it misses two ticks. A sign-in that expired does
  not make the server unhealthy. The compose file uses it as the container's health check. Every other path still
  needs a key.
- added: plugins can report their own health to the cockpit, with a section of rows that carry only a status and
  a time. The Workflows plugin reports whether its scheduler still ticks, and now needs cockpit 0.65.0.
- added: a remote SDK pane can interrupt a turn, switch model and permission mode, share its queued prompts,
  render provider usage signals, and complete the server-hosted sign-in conversation without moving credentials.
- added: an admin connect key can sign a provider profile in on the server without a browser, through
  `POST /api/v1/profiles/{profile}/sign-in`: the server runs the provider's own sign-in and passes on only its link,
  its code and whether it waits for a pasted code (`…/sign-in/{flowId}/input`), and `GET …/sign-in/{flowId}` tells
  how it ended. The credential stays on the server; anything token-like in the provider's output is hidden, and its
  error text is never passed on. An operate key is refused, and the access audit records who signed which profile in.
- added: the cockpit checks every five minutes whether each provider profile is still signed in, and says so once
  when a sign-in expires and once when it is back: as a notification and in the inbox of the controlling cockpit.
- added: the cockpit without a window (the server) now sends a session waiting on a permission prompt and a session
  that is done to Discord, once each and in the same words as the desktop. The desktop's own notifications are unchanged.
- added: a cockpit can drive the sessions of another cockpit over its backend API: list, start and stop them,
  prompt them, answer their permission prompts and read their transcripts. One event stream carries each session's
  status, usage and tool calls along with its transcript rows, and a client that connects to a session that has
  already written rows gets each row exactly once. Those events follow the connect key's scope, as rows do.
  A remote start cannot pick its pane or resume a recorded conversation.
- added: the cockpit without a window (the server) now turns its node endpoint on by itself, since connect keys are its only way in, and exits with the reason when that endpoint does not listen (the port held, say) instead of reporting that it runs.
- added: a container image of the headless cockpit (Cockpit.Server) with a compose file for any Docker host: Node, the Claude Code and Codex CLIs, git, gh, ssh and ripgrep, no docker CLI and no window libraries, running as a non-root user on one port with its secrets as files. CI builds it, runs it as a container and checks that it answers with the connect key, keeps its certificate over a restart, refuses to start without the unlock secret and holds no secret in a layer or log, and that a held node port stops it instead of leaving a server that says it runs, then publishes it to GitHub Packages as `:sha-<commit>`. It is never deployed from a moving tag.
- added: an address that is locked out of the node endpoint after repeated failed attempts stays locked out when
  the cockpit restarts, and its next lockout still lasts twice as long. An admin connect key can see which addresses
  are locked out and lift a lockout, through the node tool `lift_connect_lockout` or
  `POST /api/v1/lockouts/{address}/lift`; the access audit records who lifted it. Lifting does not reset how long the
  next lockout of that address lasts.
- added: Options › Nodes shows each server's connection under its name: connected since when, how long a round
  trip took, whether it goes over Tailscale or your own network and which version the server runs; reconnecting,
  with the attempt and the seconds to the next one, while sessions on the server keep running; a key that has
  expired, with no further attempts and a way to enter a new one; or disconnected by you, with a way to connect
  again. A server's /whoami now also reports when the key expires, whether it holds the assistant, the server's
  version and when it started.
- added: Cockpit.Server, the cockpit as a program without a window, for running in a container. It unlocks the
  stored credentials from a password file, takes connect keys only (no LAN discovery and no pairing), loads the
  plugins without their UI parts, runs SDK sessions (a TTY profile is refused with the reason), and stops cleanly
  on SIGTERM within a stop budget of 8 seconds, which `COCKPIT_STOP_BUDGET_SECONDS` changes to match the
  container's stop grace period. A start that arrives while it stops is refused with the reason instead of left
  running.
- added: what the desktop asks of the cockpit's backend — starting a session, prompting it, seeing its replies on
  the event stream, answering a permission prompt, stopping it, and picking the stream up again from where a reader
  left off — is now checked by one set of tests that a remote backend will have to pass as well.
- added: a cockpit running without a window (the server) can now be stopped cleanly. Every session stops in
  parallel within one time budget, and one that does not stop in time has its process tree ended rather than left
  running. After that the listeners and the services stop. The sessions keep their record and worktree, as on the
  desktop.
- added: on a cockpit running without a window (the server), a session started with worktree isolation now gets a
  git worktree and branch of its own, the same as on the desktop, and stopping it removes both when they hold no
  work. Such a start used to be refused.
- added: on a cockpit running without a window (the server), plugins now hear what its sessions produce — the
  replies, each finished tool call with its result, and the images the current turn's message carried — so a
  plugin that watches for a pull-request link or attaches pasted images to a new issue works there as well.
- added: a cockpit running without a window (the server) loads every plugin's backend part, and turns away one
  whose backend part reaches for the user interface, naming the plugin and the reason in the plugin manager
  instead of failing later with a missing-file error.
- added: every change to the cockpit is now checked against a set of everyday routes, run end to end: the cockpit
  starting with all its bundled plugins and turning away one built for an older plugin contract; a session started
  from a project and a profile answering in its pane; a worktree session getting its own worktree and branch and
  losing both when closed; the open sessions and the active desk coming back after a restart; the assistant
  answering in its window and putting a session on another profile onto a desk; a task delegated to another profile
  coming back with its answer, read-only unless more was asked for; and a session started through a connect key or
  the backend API answering, visible only to keys that may see it.
- added: the backend API can list, read, start, prompt and stop sessions and answer their permission prompts
  (`/api/v1/sessions`), and read and prompt the assistant (`/api/v1/assistant`), with the same limits a connect
  key has on the node tools: a session outside the key's scope is not found, and a start outside it is refused
  with the reason. The event stream now carries each new or changed transcript row and a notice when sessions come
  and go, each only to keys allowed to see that session. Every change made over the API is written to the node
  access log, and prompting the assistant over the API leaves it available to its own operator.
- added: a connect key can be limited to certain profiles and projects, and a key only starts a profile that
  skips its approvals when it is allowed to. A key limited to some projects sees and reaches only the sessions in
  those projects. You can also stop a key from answering permission prompts. Set the
  limits when you issue the key or later with `set_connect_key_scope`. The change applies from the key's next
  call, even for a controller that is already connected, and `list_connect_keys` shows each key's scope. Existing
  keys keep every profile and project and can still answer permissions, but they can no longer start a bypass
  profile until you allow it. Pairing is unchanged.
- added: `GET /api/v1/projects/{id}/file` reads up to 1 MiB inside a project allowed by the connect key. Paths
  are checked against the project folder, including links that lead outside it. The event stream now sends a
  session's events only to keys allowed to see that session's profile and project.
- added: the first routes of the backend API on the node's HTTPS listener, for a connect key only: `GET /api/v1/whoami`
  (who the key is, any capability) and `GET /api/v1/keys` (the key list, admin only). The pairing secret, the app key
  and session tokens are refused, and a call over the API never counts as a controller holding the assistant.
- added: for plugin authors, the plugin SDK gains its window half next to the existing contract: a plugin can
  put its screens in a separate UI part (`Cockpit.Plugins.Abstractions.UI`, named by `uiAssembly` in
  `plugin.json`) that talks to its backend part only over the plugin's own channel, and a plugin can be only a UI
  part. Nothing changes for the plugins you have; they load exactly as before.
- added: for plugin authors, the eight built-in provider plugins (Claude, Codex, Gemini/OpenAI, GitHub Models,
  Grok, Kimi, opencode, OpenRouter) now ship their "add/edit profile" panel as a separate UI part, following
  GitStatus's own split; `ICockpitUiHost` gains `RemoveManagedCli` and the shared managed-CLI install panel moves
  there too, so a provider's config view never needs the backend host directly. Nothing changes for the profiles
  you already configured; they work exactly as before.
- added: the Discord plugin now talks to you in direct messages by default: leave the channel id blank and a DM
  from the one allowed account reaches the assistant and is answered in that DM. A channel stays available as an
  explicit choice (existing setups keep theirs), and a list of accounts or everyone still needs one. A message
  from anyone else is ignored and logged before any of its attachments is downloaded, and a refused button click
  is logged too. A new **Send me a Discord DM** flow step writes to that one account only — there is no recipient
  to fill in — and splits a long message at line breaks instead of cutting it off (length configurable up to
  Discord's 2000).
- added: a workflow's **Ask me first** step now asks through the same consent prompt as everything else, so it
  shows as a banner in the cockpit and as Approve/Deny buttons in a connected Discord or Slack channel. It waits
  60 minutes by default (a **Wait (minutes)** setting on the step); no answer in that time counts as no and the
  flow stops there, marked skipped. A chat channel relays such flow prompts now as well — never another
  session's, and no other plugin's.

- added: a Workflows schedule trigger now understands a weekday ("mon 09:00", "mon,fri 09:00"), a single date
  ("once 2026-10-01 09:00" — the flow switches itself off once it has run), and a time zone (an IANA id such as
  "Europe/Amsterdam"; left blank it keeps using this cockpit's own, so existing flows are unaffected). A flow
  the cockpit was not running to fire — a restart, a sleeping laptop — now runs once, late, within a settings
  window (default 60 minutes) and says so in its run; further outside that window it is logged as missed rather
  than run, and two restarts in a row never produce two runs for the same slot. A slot found while the previous
  run of that flow is still going is logged as skipped instead of silently dropped. The schedule's clock no
  longer depends on the desktop UI, so it keeps working headless.
- added: a network node can now be reached with a connect key instead of a pairing, so a node nobody sits at
  (a headless cockpit) can be connected to without anyone approving a request there. The first key comes from a
  secret at startup (`COCKPIT_CONNECT_KEY_FILE`, or `COCKPIT_CONNECT_KEY` as a fallback), must be `ck_` followed
  by at least 43 random characters, and is never passed on to a session; with an admin key a controller can issue further keys (operate or admin, always with an expiry), list
  them and revoke them. Keys are stored only as a hash and a short prefix, a revoked key is refused on its next
  call and any call it has in flight is cut off, and a revoked bootstrap key stays revoked across restarts. Every
  failed attempt gets the same answer, an address that keeps failing is locked out for a while, and attempts,
  node tool calls and key changes are written to `node-access-audit.jsonl`. The node also logs its certificate
  fingerprint at startup, and the profiles it lists now say which ones run without asking for approval.
- added: a "Connect to a server" option next to "Pair with another Cockpit" on the Security tab's Nodes page,
  for a headless node with nobody there to approve a pairing request. Type the address, the connect key it was
  set up with and the certificate fingerprint from its own startup log, and it is added exactly like a paired
  node — nothing is saved until that address, key and fingerprint actually work together.
- added: each cluster in the Kubernetes plugin's settings now has a consent mode — Always ask (unchanged),
  Read-free (reads go without a card anywhere on the cluster; secrets, Helm values/manifests and every change
  still ask) or All-free (changes go without a card too, but only in the cluster's allowed namespaces — outside
  them a change asks as before; an Argo CD sync, a Helm upgrade or rollback that touches cluster-scoped
  resources, and exec or port-forward — a shell or tunnel reaches other namespaces — always ask). It is tied to the kubeconfig and context the cluster points at, so re-pointing
  it resets it to Always ask; a kubeconfig file left on its current context always asks. A call that skipped its
  card says so in its result and in the consent audit log, and exec, port-forward and cluster-scoped access
  still refuse outright until turned on for the cluster. The Kind plugin gets a matching setting for the
  clusters it creates (Always ask by default).
- added: the Docker plugin's settings now offer a consent mode per daemon — Always ask (unchanged), Read-free
  (reads go without a card; a change still asks) or All-free (nothing asks on this daemon). It is tied to the
  daemon endpoint below it, so pointing the plugin at a different endpoint resets it to Always ask. A call that
  skipped its card this way says so in its result and in the consent audit log, and exec/run still refuse
  outright until the exec capability is turned on, in every mode.
- added: an Autopilot epic chain now runs a mid-epic gate every few merged subs (default 5, configurable) and an
  end gate once every sub is merged: it brings main into the collection branch first, runs the full suite on the
  pinned tip with TRX reports kept, reads the red set against a recorded suite run on main (red on both is the
  environment, red only on the tip is ours), checks that each merged sub's added test files are still on the tip,
  and reports each sub's added test count against the budget its ticket states. The gate repairs nothing; a
  finding mid-epic stops the chain and says why on the epic and in the cockpit-assistant's inbox. At the end of
  the epic the pull request to main is opened only on an explicit go — the assistant's `autopilot_merge_go` named
  after the epic, or the button on the Autopilot surface — whatever the run's merge mode was. The baseline is a
  suite run you record on `origin/main` yourself: its TRX files plus a `baseline.json` beside them naming the commit
  (`{"sha": "..."}`); a baseline that is missing or has no sha gives "no verdict" and holds the chain rather than
  classifying anything, and one recorded on an older main still classifies under a caveat the report names. The suite command,
  its timeout, the baseline directory and the sub interval are Autopilot settings (settings storage, no panel yet).
- added: an Autopilot epic chain now runs itself, strictly one sub at a time — once a sub has merged and the
  collection branch built green, the next Ready sub opens its own planning round in the same settle, so nobody has
  to click the epic again between subs. The chain stops, and says so on the epic and in the cockpit-assistant's
  inbox, when a run blocked or was stopped, a gate ran out of attempts, a step left commits stranded, nothing was
  merged or the merge did not land, the build on the new tip was red or gave no verdict, the next sub is paused
  or not Ready or cannot be told apart from an already-merged one, or more runs in a row needed a correction than
  the configurable tolerance allows (default 0, in Autopilot's settings storage — no panel yet). An epic whose
  subs are all merged ends the chain the same way.
- added: an Autopilot epic run now stops at a merge gate once both review gates pass and its pull request is up:
  the branch is measured (its build, HEAD, and `git diff --stat` against the epic's collection branch — where a
  deletion of another sub's files shows up) and that evidence lands in the cockpit-assistant's inbox as a second
  read. Per run you choose *explicit* (default: nothing is merged until a go from the "Merge go" button on the run
  or from the assistant's new `autopilot_merge_go` tool) or *automatic* (it lands as soon as the gates pass and
  the branch builds). On a go it rebases onto the collection branch, merges the pull request, builds the new tip
  with the configurable merge-build command and writes the exit code on the epic; a red tip holds the epic's next
  sub until the branch is fixed, and a green one moves the ticket to Test. Single-issue runs are unchanged.
- added: plugins can now put a message in the cockpit-assistant's inbox (`NotifyAssistantAsync`), and tracker
  plugins map a new "in test" work stage (YouTrack "Test", GitHub Issues label "in test").
- added: an Autopilot plan step can now set its own reasoning-effort level, checked against whatever levels the
  step's profile actually declares — an unknown level is rejected before the operator can approve the plan, and
  a profile that declares none simply ignores the field.
- added: an Autopilot epic run's next Ready sub now starts straight from its own ticket — its description
  becomes the CEO's brief and its acceptance-criteria section becomes the plan's acceptance — and, once the plan
  carries both required review gates, the run starts without waiting for a separate approval click: a ticket
  with acceptance criteria already carries its human sign-off. A sub with no acceptance section still opens the
  planning round as before. The heading(s) that count as an acceptance section are an Autopilot setting (default
  "Acceptatiecriteria"/"Acceptance criteria"), not fixed in code.

- added: an Autopilot epic run now forks its worktree from a collection branch derived from the epic itself,
  checks whether a sub already merged into that branch, and opens its pull request against it, instead of every
  sub going straight to main; an operator can opt back into the old behaviour globally in Autopilot's settings
  storage (no panel yet).

- added: a session can run one PowerShell command as administrator on Windows through the `cockpit-session`
  tool `run_elevated`; you first see a consent card with the exact command line, the working directory and the
  agent's reason, then Windows shows its usual UAC prompt, and the command's output comes back to the session.
  Every call asks again — nothing is remembered and the assistant's consent bypass does not cover it (AC-1335).
- added: when a session on a paired node stops on an Allow/Deny question, that question now appears in the
  controller's assistant conversation as the same row it would show locally, with the machine named on it,
  and clicking Allow or Deny there answers it on the node; a question already answered on the node says so
  instead of doing anything twice (AC-1324).
- added: the assistant's session list now also shows what is running on every paired node, with the machine
  named on every row, and says when a node cannot be reached instead of leaving it out (AC-1320).
- added: while a paired controller is connected, this cockpit's own assistant stands down and the assistant
  screen says which machine has taken over and since when; it comes back by itself within a minute of the
  controller going away (AC-1321).
- added: while a paired controller is connected, a message an agent on this machine sends to its assistant
  reaches the controller's assistant instead, marked with which node and which session it came from; if the
  controller drops away first, the message lands with this machine's own assistant and says so (AC-1322).
- added: the assistant now runs sessions on a paired node as it runs its own: it can start one there in a
  project and profile the node's operator allowed, and stop, prompt, message, rename and read the transcript
  of any session that node shows it, by the node address its session list already carries. A node that does not
  answer comes back as an error naming the machine, and nothing on this machine is touched. Only watching a
  session on a node is not possible — there is no event stream between two machines — and the refusal says
  what does work instead (AC-1323).
- added: the assistant's project and profile lists now say which machine each row is on and, for a project,
  every machine it is known to exist on — a project bound on both this cockpit and a paired node shows up once,
  naming both, never as two rows just because the names happen to match. Starting a session without saying which
  machine now refuses, naming both, when the project is also known to exist on a node; say the machine explicitly,
  or "local" for this one (AC-1326).
- added: the Simple view's left column now carries the same **Plugin store**, **Menu** and **Help** rows as the
  panels sidebar, so Options, Profiles, MCP servers and the command palette can be reached there without
  switching to Panels or remembering a shortcut.
- added: the cockpit now has a light theme beside the dark one, and a **Theme** choice in Options → Appearance to
  pick between them: **System** follows whatever your desktop is set to and changes with it, **Light** and **Dark**
  hold where you put them. Every screen, every dialog and the drawing tools — diagrams, whiteboard, wireframes,
  Mermaid — are painted from the same named colours in both, so nothing is legible in one and washed out in the
  other. What the window's own title bar and border do is still up to your desktop: that is the operating system's
  to paint, not Cockpit's, so on a light desktop the frame stays light even with **Dark** chosen.
- added: a project's jobs can now repeat — pick a week of the month and a weekday, and the job says when it last
  came round. A reminder only reminds: nothing starts on its own, and a reminder you were closed for is still
  there when you open up, showing the date it was actually due rather than today's.
- added: a job now keeps a history of its runs, so a job you started last week is still the same job with the same
  runs after you reword its prompt, and the agent's own progress note is kept beside the run and labelled as the
  agent's claim rather than as something Cockpit checked.
- added: a **Quick note** key — a desktop-wide hotkey (F7 by default, off until you switch it on under
  Options → Shortcuts) that opens a small note window over whatever you are doing, so a thought lands in a
  project's memory without Cockpit coming to the front and without a session starting. The window asks which
  project, most recently opened first, and only offers projects whose memory can actually take a note (a Depot
  project; a plain folder cannot yet). **Save** writes the note and starts nothing; **Save and start** is a
  separate button that also opens a session on that project with the note in its composer, unsent. A save that
  fails — Depot unreachable, or a sign-in needed — keeps your note in the window and says why. The same window is
  reachable as **Quick note** in the command palette. The desktop-wide keys work on Windows and Linux; on macOS
  the code to register them (screenshot, push-to-talk, quick note) without Accessibility permission is in this
  release but has not been tried on a Mac yet, so until it has, count on the command palette there.
- added: in the Simple stand, a session asking for your consent while you are looking at another conversation now
  says so, in a notification in the bottom-right corner. It names the session and the action it wants to take, and
  it offers two things: **Go there**, which makes that session the conversation you are looking at, where the
  Approve/Deny card is waiting; and **Ignore**, which only takes the notification off the screen. Ignoring answers
  nothing — the request stays open until you approve or deny it, so a command is never refused on your behalf
  without anyone having said no. Two sessions asking at the same time give you two notifications, stacked, and
  answering one leaves the other standing. A session already filling the conversation column raises no
  notification: its question is on the screen you are already looking at.

- added: the cockpit now has a second stand of the same window. **Simple** shows one conversation — the
  assistant's — filling the window beside the left column; **Panels** is the cockpit as it has always been, with
  the sidebar, the workspace strip, the sessions grid, the dock rail and the status bar all still there. Nothing
  was taken out of the panels stand to make room for the other one. A Simple/Panels switch sits low in the left
  column in both stands and changes what is on screen right now; which stand the cockpit *opens* in is a setting
  of its own, in Options → Appearance, and it stays on Panels unless you say otherwise. The stand is remembered
  for the machine, not per project, so switching project never changes the shape of the window. Each stand keeps
  its own selection, so switching there and back returns you to what you were looking at in that one.

- added: the Simple stand's left column now shows the sessions as a tree: the assistant at the top, and under it,
  indented, the sessions the assistant itself started. What each row says is what the sidebar already says of a
  session — the status dot in its status colour, the name, the provider, the profile, the status, and the line the
  agent set about what it is working on, which is left out entirely when the agent has nothing to report. Clicking
  a row picks that session. Only sessions the assistant started hang under it: one you opened yourself is still
  yours and stays out of that branch, even while it is running on the same workspace. With no assistant session
  there is no root to hang anything under, and the column lists the sessions flat instead.

- added: dragging a file in from the file manager and dropping it on a session pane or on the assistant chat —
  the floating window and the docked rail alike — puts its full path into the message box at the caret, leaving
  whatever you had already typed where it was. Drop several at once and they arrive space-separated, with any
  path that contains a space in quotes, the way a shell or an agent expects to read them; a folder drops as its
  own path. While a file hovers over the pane, the message box is washed in the accent colour, so it is clear
  where the path will land before you let go.

- added: the diagnostics line now reports wall-clock age beside running time. A laptop that has been asleep
  freezes the running-time counter but not the calendar, so a log spanning a night used to read as if the
  cockpit had only run for a few minutes — and any "per hour" figure read off it was wrong by that ratio.
  Both numbers are on the line now, and where they differ, that difference is the time the machine slept.

- added: an "Apply" button next to "Apply and Close" in Options. It writes exactly what its neighbour writes and
  leaves the window open, so a setting can be applied and tried before moving on to the next category. The page
  stays a staged one afterwards — the next change is held until you apply again, the same as in a freshly opened
  dialog — and a section that refuses is reported the same way either button asked for it.

- added: a layout that will not settle is now stopped instead of taking the whole window down with it. When the
  cockpit's freeze watch finds the same region still unmeasured three checks in a row — twenty seconds of no
  progress, on a window that is already not answering — that region is taken out of layout and everything else
  keeps working. You get a message saying it happened, and the region and the controls inside it are written to
  `layout-loops.log` next to the app log, so the fault can be reported without collecting a stack dump; a restart
  brings the region back. Before this, the same situation cost eleven minutes of a dead window and every session
  that had not been saved, because even the orderly shutdown needed the frozen part of the app. The bound is
  deliberately far above anything real work needs: the heaviest healthy layout measured stands still for a little
  over a tenth of a second, against the twenty seconds it takes to trip this. Set `COCKPIT_LAYOUT_CUTOFF_SAMPLES` to change how
  many checks it waits, or to `0` to switch it off and keep the old behaviour.

- added: an approval now asks in plain words — "Move 3 files into ./archive/2026-06" with the files listed under
  it — instead of only the command it stands for. The sentence is built from the call itself: its verb, its paths
  and its count, never from anything the agent wrote about its own request, so it cannot flatter or misdescribe
  what you are about to allow. The command is still there and always will be: folded behind "Show the command"
  where the transcript is set to Simple, and in the tool row it already had everywhere else. A call that cannot
  be restated exactly — a pipeline, a sequence, a flag, anything needing a shell to work out — gets no sentence
  at all and keeps the raw command, because an approval that names the wrong thing is worse than one you have to
  read carefully. Covers moving, copying, deleting and creating folders, and reading or changing a single file.

- added: one shared memory budget over everything the cockpit runs, instead of a separate cap per session that
  nothing ever added up — several sessions each staying politely under their own cap could still promise more
  memory than the machine has, and then the system picked which one to end. Set it in Options under Sessions as a
  percentage of this machine's memory; it defaults to 70%. Crossing it warns you once, names the heaviest session,
  and says how many processes the open sessions have lost the parent of, since those cost nothing to close. What a
  session left behind after it was closed is not counted yet. Nothing is closed automatically and no session is
  refused: the cockpit tells you, you decide.

- added: each session's sidebar row now says what its processes are doing — the CPU and memory of that session
  and everything it has spawned, and a count of the ones it has left behind. A session that has gone quiet
  because its agent finished looks exactly like one whose test run is still holding a gigabyte, and until now
  nothing on screen told those apart. A process the session started keeps counting even after whatever launched
  it exited, which is when the old figure used to drop to nothing. The same numbers are available to the voice
  assistant, so it can tell you about a session you are not looking at. A session with no local process of its
  own, such as one served over HTTP, shows nothing rather than a zero.

- added: `COCKPIT_STATE_ROOT` points an instance at a state directory of its own, so a second cockpit can run
  without touching the one you use. It moves everything, not just the settings file — configuration, logs,
  plugins, worktrees, clones, audit trails and caches all follow it, since an instance that looks isolated while
  one path still writes into your real state is worse than one that never claimed to be. Leave it unset and
  nothing changes. The path must be absolute; a relative one is refused at startup rather than resolved
  differently by each process.
- changed: the rule that only one cockpit runs at a time now covers one state directory rather than the whole
  machine, so two instances pointed at directories of their own start side by side and two sharing a directory
  still refuse — whichever way that directory is spelt. Without `COCKPIT_STATE_ROOT` nothing changes: every
  instance shares the one directory, so exactly one runs, as before.

- added: the plugin SDK now carries a named list of everything a plugin can ask the cockpit for — each
  entry with how much granting it would hand over, which SDK members it covers and the cockpit version it
  first appeared in. Nothing is asked or enforced yet; it is the vocabulary the later permission prompt
  will speak, and for now a plugin author's map of the whole API surface in the API reference.
- added: a session can now start a command — a test run, say — and end its own turn immediately instead of
  blocking on it; the verdict is delivered to its inbox once the command finishes or times out. Every process it
  leaves behind is ended too, a build server it spawned and left running included, whether the run finished
  cleanly or was cut off by its timeout. A run in progress shows in the status bar with a Kill only you can press.
- added: on Linux, a session warns you while it is stalling on memory — minutes before the system kills it. The
  warning reads the same meter the system's own out-of-memory daemon decides on, measured on that one session
  rather than on free memory, which says nothing once swap is full. It waits for the stall to hold for twenty
  seconds, so a heavy build starting stays quiet while the slow climb that precedes a kill does not. When it
  appears, closing any session — not necessarily the one that warned — is what keeps the rest alive.

- added: a Kind plugin, its own entry in the store, that spins up a disposable local kind cluster on your own
  machine (`kind_create`), lists what it made (`kind_list`) and tears one down again (`kind_delete`). A cluster you
  don't pin is torn down on its own when the session that made it closes, when the cockpit exits, or after a
  configurable lifetime (default 4 hours), so a forgotten one never lingers. Needs the `kind` binary and Docker or
  Podman already on the machine; a missing one is reported, not guessed at. It was part of the Kubernetes plugin
  before this release: if you used those three tools, install Kind alongside it — they are gone from the
  Kubernetes plugin, and a cluster you pinned there is yours to remove with `kind delete cluster`. With the
  Kubernetes plugin installed, a new cluster still registers itself there on its own, so its tools reach it with
  no kubeconfig to copy — and without that plugin nothing fails: `kind_create` hands you the kubeconfig path and
  context name and says it did not register anything.
- added: a project and a profile can now name the assistant a session runs as — Zyra, Aura, whoever you work
  with — as its own field instead of a sentence buried in the behaviour prompt. The project's answer wins where
  both name one, and a session started without a project still gets the profile's. It stays on this machine: it
  is never published with a shared project, and someone binding your project keeps their own assistant rather
  than inheriting yours. A behaviour prompt that was nothing but that instruction ("Gebruik Zyra") is moved into
  the new field for you the first time the project is read; one that also carries real project conventions is
  left exactly as it is, since there is no safe way to tell where the persona ends and the conventions begin.
- added: the session then starts with the choice stated and the question closed — it is told which assistant it
  is and, in so many words, not to ask which one to load or wait for an answer. Sessions used to stall on that
  question without it showing anywhere: a session waiting on a plain typed question reads as idle, not as one
  needing you, so it looks exactly like a session that has finished.
- added: adding a shared project now shows you its behaviour prompt and lets you change it before you accept it.
  It used to be copied across unseen, so the first you knew of an instruction you had taken on was finding it in
  the project settings afterwards.

- added: a new "Allow agents to run shell commands" toggle under Options → Security lets a session on a provider
  with no built-in shell of its own (every provider except Claude and the other CLI/ACP agents) run a command such
  as `rg`, `git`, `dotnet` or `python3` and read its exit code, output and errors — off by default, and gated by the
  session's own permission mode rather than a fixed list of allowed commands. The New-session dialog now also says,
  for such a profile, whether tool calls run unattended or ask for approval, and whether this comes along.
- added: agents can upgrade a Helm release. The chart is rendered with a helm dry run and the operator approves the
  literal manifest diff — what changes, resource by resource — before anything is applied; a cluster registered by
  pasting its config instead of a file path is refused rather than staging that config to disk. There is still no
  install or uninstall, and it is deliberately not full helm parity: no three-way merge and no chart hooks.
- added: hovering a session card in the sidebar now shows its full title and status line in a tooltip — both get
  cut off on the card itself at the default sidebar width, the title with no ellipsis at all, so this is the only
  way to read either in full. The same text is also available to screen readers without hovering.
- added: a tool call a session let go of to the background now says so in the transcript, and says how it is
  doing — "Background · running" while it is still going, "done" once it finishes, "failed" when it came back an
  error. A call the session is actually waiting on carries no badge at all, so the two are no longer the same
  line with the same dot, and you can check from your own screen whether a session let go of something or is
  sitting on it.

- added: the Options sidebar now sorts plugin settings into their own group instead of one flat PLUGINS list —
  Discord and Slack show under a new "Assistant Plugins" group, separate from tool plugins like Docker and
  Kubernetes.

- added: you can send the assistant a picture from Slack or Discord. Attach a screenshot of the error you are
  looking at, write your question underneath it, and both arrive as one message — the same thing pasting an
  image into the chat window does, from your phone. A picture on its own, with nothing typed, is a message too.
  Nothing is passed on quietly: whatever the file is called and whatever the platform says it is, the image is
  decoded here before it goes anywhere, and a file that is not an image, is too large, or is one of more than
  four on a single message is left behind — with a ⚠️ on your message in the channel saying so, and the text
  you wrote delivered regardless. If the assistant is running on a model that cannot see images at all, it says
  that in the conversation rather than dropping the picture without a word. Slack needs one extra permission
  for this, `files:read`; the plugin's setup page says what happens if you forget it.

- added: an in-app knowledge base — Help ▸ Documentation opens a window of its own, beside whatever you were
  working on, holding the app's own pages and every installed plugin's. It works with no connection and never
  describes a version you do not have: documentation travels inside the thing it documents. Search covers
  everything at once and lands on the section that answers, not the top of the page. A `?` next to a setting
  opens exactly the paragraph about it, with a banner saying where you came from when you arrive mid-article,
  and a reference that leads nowhere fails where you can see it instead of quietly opening something else.
  Documentation from a plugin is treated as text and nothing else: no markup is executed, and a picture asked
  for from an address on the internet is refused rather than fetched, so opening a page is never the moment a
  stranger's server learns you exist. Plugin authors ship pages by putting markdown in a `Docs` folder — there
  is no API to call, and a plugin that ships none behaves exactly as before. (AC-1033)

- added: sessions on the Gemini, OpenAI, Grok, OpenRouter and GitHub Models providers can now use their MCP
  tools. Those providers ran chat-only until now: however many servers the session header showed as connected,
  the model could not call a single tool. Every call is approved the same way a local-model session's is, shows
  in the transcript as its own row, and honours a delegated run's permission ceiling. Above roughly thirty tools
  the catalogue moves behind `search_tools`/`call_tool` instead of riding in every request, as it already does
  for Ollama and LM Studio.

- added: plugins can now contribute their own panel to the right-hand dock rail, alongside the Assistant. The
  GitHub Pull Requests plugin uses it first — your open PRs are now also reachable as a rail panel, next to the
  existing "Open PRs" button and its dialog.
- added: a session on a local model (Ollama, LM Studio) with more than thirty tools no longer sends every tool's
  schema in every request. It gets two tools instead — `search_tools` to find what it needs and `call_tool` to run
  it — while the servers that must always be reachable, such as the one carrying the session statusline, stay
  loaded as before. On a 38-tool session that took the per-request tool schemas from about 4,300 tokens down to
  about 600, which is the difference between usable and unusable on a model with a small context window. Sessions
  with thirty tools or fewer behave exactly as they did, and nothing about a profile has to change.
- added: the hover on a session's activity column now says how that session's tools reach the model — preloaded
  into every request, or searchable — under the list of servers it already showed.
- added: the floating assistant window can be docked by dragging it. Take it by its header and a band lights up
  along the right edge of the screen, where the dock rail lives; let go inside it and the assistant moves into the
  rail with the conversation, your unsent text, attachments and scroll position intact — the same handover the
  header's Dock button does. Let go anywhere else and the window simply stays where you dropped it, and Escape
  mid-drag puts it back where you picked it up. On Windows this window no longer takes part in Aero Snap, which is
  what the gesture costs.
- added: a wireframe screen can now carry states — empty, loading, error, or any other variant — that replace the
  content of one container while leaving the rest of the screen exactly as it is. Open one from a new "Base ·
  Empty · Loading · Error" strip in the toolbar; "+ State" makes a new one from the container you have selected.
  A change to the base screen shows up in every state automatically, since a state only ever replaces the one
  container it names. The overview lists a screen's states after its name rather than drawing them as extra
  boards. An agent reaches states through the same `add_component`/`remove_component`/`set_component_text` tools
  every other component uses — there is no new tool.
- added: diagram, whiteboard and wireframe windows now have a shared "Ask the agent…" action — in the diagram's and
  wireframe's toolbar, in the whiteboard's save bar — that sends whatever you type about the current selection (or
  about the surface as a whole with nothing selected) straight to the coupled session, with enough detail that the
  agent knows which surface and which object you mean. Every ask you send shows up in a strip on that surface with
  a timestamp and a "Handled" button; clicking one jumps back to what it was about. This replaces the diagram's and
  whiteboard's separate "Pin" button — the wireframe never had an equivalent before. Disabled with a tooltip when no
  session is coupled yet.
- added: a wireframe component can now carry a note — a requirement the drawing itself cannot show, like "disabled
  until both fields are filled in" or "max 3 lines, then truncate". Set it in the properties panel or clear it by
  emptying the field; it never changes the layout. Every noted component gets a small numbered marker (top-left,
  in both the overview and zoomed in), and the full texts list in a new column above the properties panel, grouped
  and numbered per screen — click a line, or a marker, to select the matching component; selecting a component also
  highlights its line in the list. A
  toolbar switch hides markers and list together, and shows them again; the source and what an agent reads back
  are unaffected either way. An agent sets, changes and clears a note the same way it does any other modifier.
- added: diagram, whiteboard and wireframe objects now have a right-click menu with the handlings that object
  supports — rename, delete, shape/attributes/cardinality, connect, whiteboard cut/copy/duplicate, wireframe
  move/reorder — plus "Ask the agent…", instead of only the toolbar and (on the whiteboard) the keyboard. The
  Menu key and Shift+F10 open the same menu on whatever is currently selected; right-clicking empty space still
  does nothing.
- added: the assistant can now put a clarifying question to you as a card in its chat window — radio buttons for
  one pick, checkboxes for several, and an "Other, namely…" row with a box for your own words when neither fits.
  It shows up at once and never blocks the conversation: answer by clicking, or just say it out loud like anything
  else. The same radio/checkbox look now also applies to the AskUserQuestion card in ordinary session panes.
- added: the whiteboard now has a colour swatch and an eraser. Picking a swatch recolours the current selection, or
  sets what the pencil, marker and next placed shape draw with; a sticky note and a pasted image are unaffected.
  The eraser sweeps away whole strokes and placed shapes while a button is held — never part of a stroke and never
  a pasted image, which still only goes through Select + Delete — and one sweep is one undoable step no matter how
  many objects it touched. An agent's own placements stay in the agent's fixed blue; there is no colour parameter
  on `place_on_whiteboard`.
- added: a wireframe now has a viewport — desktop, tablet or mobile — chosen from a toolbar button that shows the
  current size. Switching it changes the sheet the screen is measured against (960×640, 768×1024 or 390×844) so a
  layout that looked fine on desktop can be judged on a narrower one too; a wireframe that never sets one still
  renders exactly as it always did. The change is one undoable step, and an agent can read and set it as well.
- added: the Diagram, Whiteboard & Wireframe plugin's settings screen now has a checkbox per surface — "Skip
  Diagram consent", "Skip Whiteboard consent", "Skip Wireframe consent" — that lets that surface's open/read/edit
  tools run without an Approve/Deny prompt at all. All three are off by default, so a fresh install still asks
  every time; the whiteboard's own "let the SDK watch along" button keeps asking regardless of the checkboxes.
- added: the sidebar's plugin buttons now collapse behind a single "Plugins ›" flyout instead of stacking up as
  the plugin list grows — nothing is pinned top-level by default, so pin back whatever you use daily from a new
  switch next to its up/down arrows in the plugin manager. A small dot on the flyout button says something behind
  it changed without opening it.
- added: a project can now link more than one GitHub repository for issue tracking — add a row per repository in
  the project editor's GitHub repository field. The first one is the pin: it decides which repository new `gh`
  commands land in and which one the issues dialog opens on, and the session issue picker now shows the open
  issues from every linked repository instead of only the first.
- added: a project can now declare more than one repository — a web repo and an android repo, say, kept as one
  project even though they are separate git checkouts. The project editor's "Other repositories" section lets you
  add, label and remove them below the existing folder; a session starting on such a project picks which one to
  run in from the same folder quick-pick it already had. The assistant and its agents are told which repositories
  a project has, with their labels, so they never have to discover a second repository the hard way.
- added: a message sent while the agent is still working on a Claude-backed session pane or in the Assistant Chat
  now reaches it right away, instead of waiting behind a queued chip until the current turn finishes — handy for
  redirecting or correcting the agent mid-task. Stopping a turn now also cancels whatever you had queued behind it,
  on a CLI that supports it.
- added: a Depot-linked project's list row and card now show a small cloud icon when something changed on the
  Depot side since it was last checked here — a background check runs every 15 minutes, and a "Sync now" entry in
  the ⋯ menu forces an immediate recheck for that one project. Nothing is ever overwritten automatically; an
  unsaved local edit is always the operator's own call to resolve, the same as it already was on Save.
- added: the session badges next to ctx/5h/wk in the assistant chat window's header are now clickable — clicking
  one focuses that agent session and brings the main window to the front if it was minimized or behind others,
  instead of you having to find it yourself. The "⋯" list and its flyout, and the tooltip on each badge, work as
  before.
- added: a message in the assistant chat window can now be replied to — hovering a message shows a reply button,
  and the message you are replying to stays visible above the composer until you send or cancel it. Once sent,
  both the reply and the message it answered keep a small marker pointing at the other one, so you can jump
  between them even after the conversation has moved on, and the assistant is told explicitly which message you
  replied to instead of having to guess from what happens to sit nearby.
- added: a profile on the OpenRouter provider can now fetch its model list instead of you typing a vendor/model id
  from memory — a Fetch button next to the Model field asks the base URL you filled in which models it serves, the
  same behaviour the Gemini/OpenAI provider already has. When that endpoint serves no model list, or rejects the
  key, the field stays free text and a line underneath says what happened.
- added: a profile on the GitHub Models provider can now fetch its model list the same way — a Fetch button next
  to the Model field asks the base URL for its available models instead of you typing a namespaced model id from
  memory. When the endpoint serves no model list, or rejects the token, the field stays free text and a line
  underneath says what happened.
- added: a component in a wireframe can now be dragged to another place in the structure instead of only moved with
  the arrows or "Verplaats naar…". Select a component first, then drag it from the selection mark: a line shows which
  two components it will land between, an outline shows the container it will land in, and a container carries
  everything inside it along. The pointer already says "kan niet" for a drop that will be refused, Escape gives up the
  drag without changing anything, and letting go is one change you can take back in one go. Dragging anywhere else —
  the background, a component you have not selected — still pans the surface as before.

- added: a wireframe can now hold several screens in one file, so it sketches a whole site or app instead of a single
  page. The window shows them two ways: an overview with every screen side by side as a board with its name above it,
  and one screen filling the canvas when you step into it — double-click a board to go in, "← Overzicht" to come
  back, and zooming in or out far enough does the same. "+ Scherm" adds one and it can be removed like any other
  component, as long as it is not the last one. Wireframes written before this open and behave exactly as they did.
- added: a profile on the Gemini/OpenAI provider can now fetch its model list instead of you typing an id from
  memory — a Fetch button next to the Model field asks the base URL you filled in which models it serves, so a
  custom OpenAI-compatible gateway lists its own models just as api.openai.com does. When that endpoint serves no
  model list, or rejects the key, the field stays free text and a line underneath says what happened.
- added: the whiteboard can now be zoomed and panned, the same way diagrams and wireframes already could — a mouse
  wheel zooms, −/+/Fit buttons on the toolbar show the current level and fit everything on the board into view, and
  the middle mouse button drags the view around (left-drag still draws, selects and resizes, so panning needed a
  gesture of its own). The board itself is now a fixed 2400×1800 canvas rather than exactly the size of the window,
  so there is finally room to work with more than a couple of screenshots side by side. The snapshot shared with the
  agent still shows the whole board scaled to fit, never a crop of whatever happens to be on screen.
- added: the whiteboard now has its own clipboard — Ctrl+C copies the selected shape, sticky note, text, image or
  stroke, Ctrl+X cuts it, Ctrl+V pastes it back offset from where it was, and Ctrl+D duplicates it in place beside
  the original. Repeated pasting keeps fanning copies out instead of stacking them on the exact same spot. Pasting a
  screenshot from outside the app still works exactly as before — it only takes over Ctrl+V while the board's own
  clipboard is empty.
- added: a diagram connection can now carry a label from the operator's own Connect gesture (a box appears on the
  connection after the second click), an existing connection's label can be changed or removed afterwards
  (double-click it, or select it and choose Rename), and a node's shape — rectangle, rounded, diamond, stadium or
  subroutine — can be picked when adding it or changed afterwards from the toolbar's new Shape… action, with a grid of
  preview shapes rather than a syntax name to look up.
- added: a wireframe can now sketch a whole web or app screen, not only a settings form — cards, a modal dialog, a
  dropdown menu, a toggle, a slider, a multi-line field, a search box, an avatar, an icon, a badge, a progress bar, a
  breadcrumb trail, pagination and a numbered stepper, plus header, footer, sidebar and main as regions that say what
  part of the screen they are. The component picker on the wireframe window is now a palette grouped into Layout,
  Navigation, Input, Content and Feedback, each entry drawn as the shape it stands for instead of listed as a word.
- added: the Diagram plugin opens wireframe sketches in their own window now, alongside diagrams and whiteboards —
  "Nieuw wireframe" starts one bound to whatever session you already have running, the same coupling bar, activity
  strip and "agent connected" state the other two surfaces use, with zoom/pan for a wide screen layout and a
  collapsed, read-only box showing the wireframe's source text.
- added: wireframes can now be saved, renamed and reopened, the same way diagrams and whiteboards already were — an
  "Opslaan" button that shows where the file lives and flags unsaved changes, and a "Wireframes" list across every
  memory location that opens a saved one straight back into its own window.
- added: you can now change a wireframe by hand on the sketch itself, not only by asking the agent — click a
  component to take it, then change its wording (or double-click it), add one inside it or below it, remove it, and
  move it up, down or into another container. Every handling rewrites the wireframe's source text, which stays the
  truth and stays read-only, and lands in the activity strip beside the agent's own edits so either can be undone on
  its own. While you have a component under your hand the agent is refused on that one and told why, and keeps
  working on the rest of the wireframe. Dragging still pans the view: a wireframe places itself, so there is nothing
  to drop anywhere — free placement is what the whiteboard is for.
- added: a Send button next to the assistant chat window's message box, for anyone who would rather click than
  press Enter. Enter still works exactly as before.
- added: you can now change an ER diagram by hand, not only by asking the agent. On an `erDiagram` the toolbar
  offers entities instead of nodes: add one, rename it, remove it (which takes its attributes and its relationships
  with it), manage its attributes — type, name and an optional PK/FK/UK marker — from the entity itself, and draw a
  relationship by clicking two entities and choosing how many of each take part plus the verb the line reads by.
  Every handling lands in the activity strip and can be undone on its own, and while you have an entity under your
  hand the agent is refused on that one and keeps working on the rest.
- added: an agent can make the same per-object changes to an ER diagram, through tools of its own rather than the
  flowchart ones — an entity has no separate label, and a relationship cannot be drawn without two cardinalities
  and a label, so reusing the node tools would have meant parameters that mean nothing on half the diagram types.
  Calling a flowchart tool on an ER diagram (or the other way round) is refused with the names of the ones that
  do work there.
- added: a properties panel next to a selected wireframe component, so you can now set the same things the agent
  always could — primary, selected, checked and disabled as checkboxes (only shown where they mean something on
  that component), width and height as a 1-6 share-of-the-space choice with an explanation that it is a ratio and
  not pixels, alignment as left/center/right, and a value field, all applying straight away. You can also change
  what a component is — a label into a button, an input into a select — without losing its place, its text or its
  children, unless the new kind cannot hold what is already inside it, in which case it is refused and says why.
  The agent gets the matching `set_component_modifier` and `change_component_type` tools, going through the exact
  same edit as the panel does.
- added: a project's YouTrack link can now name several project prefixes at once — say EVE Workbench spans EWB, AT
  and EJ — add a row per prefix in the project editor, with its own "+ Add row"/remove controls. "Pick up AT-42"
  and "pick up EWB-123" both find the right project, the issues dialog and picker fetch every linked prefix's
  issues together instead of only the first, and two projects that would both claim the same prefix stay ambiguous
  rather than one winning by save order.
- added: closing the main window now asks for confirmation first if any session is running, instead of ending
  the app — and every session in it — on a single click. Cancelling leaves the window and all sessions open;
  confirming closes as before. A restart or an update-driven close still goes straight through without asking.
- added: "New diagram" and "New wireframe" now offer a template choice — each shown as a drawn preview of what it
  contains, "Blank" first and preselected — instead of only a name field. The diagram choice is flowchart or
  entities & relations (the two kinds you can still hand-edit afterwards); the wireframe choice adds six starting
  screens (login, settings, list + detail, dashboard, form, landing page) to the existing blank screen. The
  whiteboard is unchanged. On the diagram surface, "Insert sample" is now "Insert template…" and opens the same
  list instead of always inserting one fixed sample diagram.
- added: on a registered Kubernetes cluster, an agent can now read Helm releases straight from their release
  secrets — list them, read one's status, its revision history, the values it was installed with, and its full
  rendered manifest — with no `helm` binary needed. This always asks you to approve, the same as reading any
  other secret. Reading a resource's full details also now says when it was installed by Helm and which release
  owns it.
- added: an agent can now roll a Helm release back to an earlier revision on a registered Kubernetes cluster,
  without a `helm` binary — it applies the manifest that revision already stored in the cluster. The approval shows
  the literal diff (which resources are created, which are updated and on which lines, and which are deleted), so
  you decide on what actually changes rather than on a release name. It is deliberately not a full stand-in for
  `helm rollback`: it applies the stored manifest instead of merging it against what is live, it does not run the
  chart's rollback hooks, and it will not force a change past an immutable field — anything it refuses can still be
  done with `helm` itself, and the tool says so up front. There is still no way for an agent to install or
  uninstall a release.

### Changed

- changed: the bootstrap connect key can no longer be revoked, from the API or the node tools: it stays the emergency
  key, and you rotate it by replacing its secret and restarting the server.
- changed: the cockpit without a window (the server) now counts as "away", so the notifications it raises itself —
  a failing CI check or a pull request ready to merge on a session's branch, and an expired or restored sign-in —
  go to Discord when Discord notifications are on. They used to go nowhere but its log.
- changed: connecting to a server takes the host and the port in two fields, the port filled in. After the
  certificate check the fingerprint you entered is shown beside the server's, and the key is sent only once they
  match. Each outcome has its own message, and a wrong key and a locked-out address still get one and the same
  answer.
- changed: every screen of the desktop — the dialogs, the onboarding steps, the consent banner, the quick note and the
  file preview included — now reaches the cockpit's backend only through its published interfaces, the ones a remote
  backend will offer too. Nothing changes in how they look or work.
- changed: the desktop's background services — the update checks, the resource meter, the quick note and the plugin
  notices — reach the backend through those interfaces as well. Nothing changes in what they do.
- changed: the assistant's window now works through the same backend interface as the rest of the cockpit: the
  assistant it talks to is the same session the server side sees, and its conversation is drawn from the same
  event stream as every session pane. Nothing changes in how the window, its indicator or push-to-talk look or work.

- changed: every session the desktop starts — from the New-session dialog, a project's Start, Duplicate, a plugin,
  the assistant putting one on a desk, or Resume on a session brought back after a restart — now starts through the cockpit's one start path, the same one a cockpit
  without a window uses. Which project a session belongs to, its worktree, the record that brings it back after a
  restart and the project's "last opened" are settled there for every door alike, and a session started on the
  server now gets its project's folder, instructions and servers too. The dialog asking to run a session without a
  worktree, when none could be made, works as before.
- changed: the Projects page now adds, edits, shares and removes projects through the same backend interface a
  server will offer, and redraws from what that backend holds, so a project the assistant adds or changes shows on
  the page at once. A cockpit running without a window (the server) can now add and change projects itself; it used
  to refuse both. Nothing changes in how the Projects page looks or works.
- changed: the Security and Diagnostics pages of Options, and the node cards on them, now reach the node relays
  and the kept log paths through the cockpit's own contracts instead of its internals, a step toward the same pages
  working against a cockpit that runs elsewhere. Nothing changes in how these pages look or behave.
- changed: a chat session the desktop opens — a new one, one brought back after a restart, one a plugin embeds, and
  the assistant — is now put on the cockpit's own list of sessions first, and its pane appears because it is on that
  list. This is the route that later lets a session started elsewhere show up on the desktop. Nothing changes in how
  a pane looks or behaves.
- changed: the plugin manager and the plugin store now install, enable, disable and remove plugins, and read the
  installed plugins with what went wrong with them, through the same backend interface a server will offer, so a
  cockpit without a window manages its plugins the way the desktop does. A store whose logo is an SVG now shows
  that logo in the store dialogs instead of its default glyph.
- changed: a desktop session pane now steers its session — start and stop, Stop, the model, permission-mode and effort
  switches, the permission buttons and the send queue — through one session control rather than reaching into the
  session's runtime itself, the step that lets a pane later steer a session that runs elsewhere. Nothing changes in
  how a pane looks or behaves.
- changed: a desktop session pane now draws its conversation from the same event stream the backend API serves, and
  the rows on that stream carry everything a pane needs to draw them — a permission prompt still waiting, how a long
  reply was split, an output that was cut short — so a client reading the stream sees the transcript the desktop shows.
- changed: a session on a cockpit running without a window (the server), or one started over the backend API, now
  reports the same status a desktop pane shows — needs you, working in the background, failed or done — instead of
  only busy or idle, along with its running tool calls, background tasks, token use and cost.
- changed: plugins built for plugin contract 2 no longer load, and Plugins shows why ("Built for plugin contract version
  2, this cockpit provides 3"). Update them from Plugins; every plugin that ships with the cockpit is already
  rebuilt and needs this version or newer. For plugin authors: `Cockpit.Plugins.Abstractions` no longer references
  Avalonia, so a backend without a window can load a plugin's backend part. The window types and members moved to
  `Cockpit.Plugins.Abstractions.UI`, and the SDK packages are now `3.0.0`. Follow the migration steps in the
  plugin API reference.
- changed: for plugin authors, a backend part can now ask whether a session took its label or its name, through
  `ICockpitHost.SetSessionStatuslineAsync` and `ICockpitHost.SetSessionNameAsync` (cockpit 0.45.0 and later). The
  Workflows step that sets a session's status now fails, naming the session, when it took no status or not the
  name, instead of reporting success. Workflows now needs cockpit 0.45.0.
- changed: the Workflows steps "Send to session" and "Set session status" now act on the session you name in the
  step: its name, its pane id, or `{Start session.session}` after a step that started one. They no longer use
  whichever session happens to be selected, which a flow fired by a schedule does not have. A saved flow whose
  step names no session now fails with that reason instead of reaching a session you did not mean. Open the step
  and fill in Session. The "picked for a session" triggers of GitHub Issues and YouTrack hand on that session as
  `{session}`, and their ready-made flows already use it.
- changed: for plugin authors, Workflows now follows Git status into the two-part layout: a backend part (the
  engine, the flows, the runs and the MCP tools) and a UI part (the canvas and the editor) talking over the plugin's
  own channel. A backend part can now place text in a named session's input without sending it, through
  `ICockpitHost.InsertIntoSessionAsync`, which reports whether the session took it (cockpit 0.44.0 and later).
  Workflows, GitHub Issues and YouTrack now need cockpit 0.44.0.
- changed: for plugin authors, GitHub Issues and GitHub Pull Requests now follow Git status into the two-part
  layout too — a backend part and a UI part talking over the plugin's own channel. They look and work exactly as
  before.
- changed: for plugin authors, a plugin's backend part can now start the sessions its workspace shows and hold
  them by pane id, while the workspace places their live views. Autopilot's runs and its planning session now
  start this way; the Autopilot workspace looks and works as before.
- changed: for plugin authors, the YouTrack plugin now follows Git status into the two-part layout — a backend part
  and a UI part talking over the plugin's own channel. The issues dialog, the session header and the picker look
  and work exactly as before; "Add to prompt" goes to the session selected in the window, as it always did.
- changed: for plugin authors, nine integration plugins (Depot, Discord, Docker, Kind, Kubernetes, Proxmox, Slack,
  Local CI, GitHub Actions) now follow Git status into the two-part layout — a backend part and a UI part talking
  over the plugin's own channel. They look and work exactly as before.
- changed: a cockpit running without its window, the backend on its own, now loads the installed plugins and
  runs their background part: the providers, workflow steps and agent tools they add are there without a desktop.
  Anything a plugin would show in a window is left out there. On the desktop, plugins look and work as before. For
  plugin authors, the SDK no longer requires `AddSettings`, `AddSideMenuSection` and `ShowDialogAsync` to be
  implemented by a host.
- changed: the diagram, whiteboard and wireframe windows now reach their shared documents over the plugin's own
  channel instead of the cockpit's internals; they look and work as before. An agent asking a cockpit without a
  window to open one now hears that nothing opened, rather than being told it did.
- changed: for plugin authors, the plugin template now starts a plugin in two parts, a backend part and a UI
  part in its `UI/` folder that talk over the plugin's own channel, and the SDK release carries the UI half as its
  own package. Git status is the first plugin built that way; it looks and works exactly as before.
- changed: pairing now says what it grants — that the other cockpit's assistant becomes the assistant here while
  it is connected and can start, stop and steer sessions and read their transcripts — on the pairing request, on
  the paired-controller card under Options → Nodes and on the banner in the main window. The choice of which
  profiles and projects it may reach is the same as before and still bounds every call (AC-1323).
- changed: pairing no longer allows a chain. A cockpit that already controls one or more nodes now refuses an
  incoming pairing request, naming the node(s) to unpair first, and a cockpit that is itself already paired as a
  node now refuses to start "Pair with another Cockpit" before touching the network, naming the controller it
  already answers to (AC-1325).
- changed: the first-run question "What kind of work is this for?" now reads as a choice. The four kinds sit in one
  framed track as buttons — the same control as the Simple/Panels switch — instead of a row of labels that gave no
  sign they could be clicked, and a line above the list says what your pick did to it: which plugins were suggested,
  or that nothing is suggested for that kind yet so the ticks are yours to make. Each plugin now leads with what it
  does; what it may do, where it comes from and its checksum fold away per row rather than crowding the line, and
  the note that plugins run outside the sandbox is stated once instead of on every row.
- changed: the first-run provider list is now in two groups — **Found on this machine** first, then **Available to
  add** — so what you already have is not buried among what you do not.
- changed: the Simple stand no longer asks "which project" before you can type. The conversation column holds
  the assistant from the first moment — before it has started, and with it switched off, where it says so — and
  the project cards and starting points stand inside that conversation as an offer while nothing has been said,
  or when `+ New session` asks for them. The screen that stood in front of the conversation is gone; nothing on
  it was lost except the "Talk to your assistant" row, which the conversation itself replaces.
- changed: a session whose latest turn crashed is no longer indistinguishable from one that finished
  cleanly. Its status now reads as its own state instead of folding into "done" — which used to also mean a
  session could announce "session finished" after a turn that actually errored, as long as an earlier turn in
  the same session had succeeded; that false "finished" is gone. A session that still has a background shell
  running (a dev server, a test watch) also reports that fact on its own now, separately from whatever its
  status says, so the assistant and another agent trying to wake it are not told it is idle when it still has
  something running underneath it. The sidebar now shows "Failed" for a crashed session too, in the same
  colour as "needs attention" for now — a more considered label and colour of its own are a following change.
- changed: "Idle" and "Done" now say so when a background shell is still running underneath them — "Idle ·
  background work" / "Done · background work" — on the sidebar row, the simple stand and the focus-rail
  tile, instead of reading like nothing is happening while a long test run or dev server is still going.

- changed: a crashed session now sorts to the top of the sidebar next to the ones waiting on you, instead of
  sitting wherever it happened to be — the same place "needs attention" already pulls a session to. The
  assistant's own background watch on a session now also speaks up when that session crashes rather than
  staying quiet, and its message says so when the session still has something of its own running underneath it
  (a build, a test run) rather than reading as simply finished. A small clock icon next to a session's name in
  the sidebar now shows the same thing: work of its own still going even though the session has gone quiet.

- changed: **the log now records when the assistant chat changes host and when a terminal settles on a new size**,
  so a freeze can be placed on a timeline afterwards instead of resting on what you remember doing just before it.
  Each of the two leaves one line, not one per layout pass — a line per pass would both bury the log and allocate
  inside the very path you would be trying to read. Docking is recorded whichever way you do it, including the rail
  tab and a restart into a docked assistant, which left no trace at all before; bringing an already-floating window
  to the front records nothing, because nothing moved. A terminal resize is one line carrying the size it landed on,
  the sizes it passed through on the way, the display scale, and what the terminal process was told about it.

- changed: **28 tests have been removed from the suite so far as proven redundant, without losing any coverage.**
  Every one was cut only after the behaviour it asserted had been deliberately broken in the code and a *different*
  test went red in its place; none was dropped for merely looking duplicated, and none was dropped for being red or
  flaky. This round removed 3 more, measured on its own machine and run: 12,070 down to 12,067. The suite's overall
  size keeps moving for unrelated reasons — new tests land from ordinary feature work between rounds — so that
  total is not meant to be compared release to release; what stays constant is the proof behind every removal.
  This buys no measurable time and is not meant to: the 28 together run in about a millisecond. What it buys is a
  suite with less to read and keep.

- changed: **a session's memory cap now also covers the tool servers it started.** The cap is applied a few
  seconds after a session launches, and anything the agent had already started in those seconds — its MCP tool
  servers, which start immediately — stayed outside it and was counted against the cockpit itself instead. That
  was around 137 MB per session in the wrong place: uncapped, and making the cockpit's own memory look larger
  than it is. Those processes are now moved in with the session they belong to.

- changed: **a delegated task now runs read-only unless the session that started it asked for more.** Until now a
  task inherited whatever its target profile allowed, so a task handed a "read this and report back" prompt was
  given the right to rewrite the repository — and one did: it read for a while, decided on its own to start
  building, wrote 68 files, and its closing summary mentioned none of them. Telling a task in its prompt not to
  change anything is not what stops it; the cockpit is. An agent that wants a task to change files now says so
  (`requested_permission` on `delegate_task`), and a task that was not given that permission has its file writes
  and shell commands refused by the cockpit itself, with the reason handed back to the model. **This can break an
  existing delegation** that relied on inheriting the profile's ceiling: such a task now fails visibly, naming the
  calls that were refused, instead of quietly writing.
- changed: a delegated task now reports the paths that changed in its working directory as the cockpit itself
  found them, not as the task chose to describe them — visible on `get_task_status`, `get_task_result` and in the
  task list. A read-only task whose workspace changed anyway is reported as failed with those paths named, so a
  boundary that was got past is loud rather than invisible. Where the working directory is not a git checkout the
  report says it could not be established, which is deliberately not the same answer as "changed nothing".
- changed: a session whose provider has no tool loop at all now says so when you hover its MCP servers, rather
  than listing servers none of whose tools it can reach.


- changed: clicking the git badge in a session's header (the dot and branch name) now opens that session's Session
  review panel — its uncommitted changes as a file tree and a diff — instead of pasting a one-line status summary
  into the prompt. The summary is still on the badge's tooltip, and the review panel opens for the session whose
  badge you clicked rather than for whichever session happens to be selected. Without the Session Review plugin
  installed the badge is a plain indicator again, and says so by not offering the click.
- changed: the sidebar's "Menu" and "Help" buttons now open the same flush, right-hand pop-out as "Plugins ›"
  instead of their own separate dropdown — same items, same actions, just matching the rest of the sidebar's look.
  The hairline that used to sit above "Plugins ›" is gone too.
- changed: a plugin's assistant consent bypass in Options is now keyed per surface it asks from, not per plugin —
  a plugin with more than one thing it can ask about (an MCP tool and a settings gate, say) gets a separate switch
  for each, so ticking one no longer silently opens the others too. Because the key changed shape, an existing
  bypass you had switched on for such a plugin now reads as off until you tick it again; it is never read as on for
  something you never switched on, and the old row stays visible (marked as a leftover) so you can still switch it
  off if you had left it on.
- changed: the `cockpit-diagram` MCP tools now come from the Diagram, Whiteboard & Wireframe plugin instead of
  being built into the app — same tools, same behavior, same consent prompts, but a session or agent selection
  only offers `cockpit-diagram` when that plugin is installed and enabled.
- changed: the `cockpit-whiteboard` and `cockpit-wireframe` MCP tools now come from the Diagram, Whiteboard &
  Wireframe plugin instead of being built into the app — same tools, same behavior, same consent prompts, but a
  session or agent selection only offers them when that plugin is installed and enabled.
- changed: the rows in the assistant chat window's "Sessions" list (the "⋯" flyout next to the session badges) are
  now clickable just like the badges themselves — clicking a row focuses that agent session and brings the main
  window to the front, then closes the flyout so it doesn't linger over a window that just moved to the background.

### Fixed

- fixed: an agent adding a local-model profile or describing a delegation target while a profile is being changed
  over the admin API no longer saves over that change, or has its own saved over; the two now wait for each other.
- fixed: an agent's message to the assistant reaches a controller holding this machine by connect key only when that
  key's scope covers the agent's session, project included; a key without a pairing now gets that mail too, where it
  used to stay on this machine. Only the controller holding the machine can collect that mail, and only what its key
  reaches at that moment: another connect key is refused, and a key that took over or was narrowed does not get what
  was queued outside its scope. A controller whose key has run out or been revoked no longer counts as holding it.
- fixed: a reader of the backend event stream that resumes after a session has closed now still gets that
  session's last rows, if its connect key could see the session; a key that could not see it still gets none.
- fixed: OpenAI-compatible sessions (Gemini/OpenAI gateways such as Hetzner Inference, Grok, OpenRouter, GitHub
  Models, Ollama, LM Studio) no longer end their turn after a step or two and forget what they did: the next turn
  now sees the previous turn's tool calls and results, a turn that stops on an announced step is nudged on at most
  twice, a connection dropped mid-turn is retried, and the tool loop has an explicit bound.
- fixed: the YouTrack attach tool, handed a file path, now checks it against the working folder of the session
  that called it rather than the one currently selected in the window, so an agent can no longer attach a file
  from another session's folder, and one working in the background can attach from its own.
- fixed: the project editor's MCP servers list for a project shared through Depot now shows the servers this
  project's sessions actually start with. It used to show every server ticked, with "Pre-select" off, whenever the
  shared definition made no MCP choice, and a Save then quietly threw the project's own selection away.
- fixed: a session the assistant starts on a desk that is closed at that same moment is now refused, instead of
  starting anyway and running on a desk no tab shows any more.
- fixed: the Slack plugin no longer downloads a file sent by someone who is not allowed to talk to the assistant;
  who sent it is checked first.
- fixed: a plugin's saved setting or declared credential field name could be lost if you quit right after it was
  written — the write now finishes before the process closes instead of racing it.
- fixed: a session pane restored from your last run could briefly use the default usage-threshold settings
  instead of your saved ones, if restore happened to finish before those settings had loaded — restore now
  always waits for them first.
- fixed: an Autopilot epic run's next Ready sub now carries its own description and URL, on YouTrack and GitHub
  Issues both — previously only its title and stage came along, so a template placeholder like `{{issue.url}}`
  or `{{issue.description}}` resolved blank for an epic-picked sub even though the same placeholders fill in
  fine for a directly clicked issue.
- fixed: an assistant whose start cannot succeed on this machine — a provider plugin that is not installed, or a restored profile pointing at a CLI path from another OS — no longer restarts itself on every screen refresh until the cockpit freezes; it says why once under the Assistant label, and typing or saving the settings is what tries again
- fixed: a session that ended its turn while a command it started through one of its MCP servers (a
  Codex `ctx_execute`, say) was still running no longer counts as finished — `list_sessions` reports
  `hasOutstandingWork: true`, `watch_session` says it is still running and the finished toast waits, on the
  Claude, Codex and terminal routes alike; what a session actually left behind is still reported as such.
- fixed: a session no longer keeps flagging "needs attention" in the sidebar and to the assistant after its
  last open Allow/Deny question has been answered; it drops the moment the click lands rather than at the
  next message (AC-1324).
- fixed: a table in a reply — in a session pane or the assistant chat — was drawn at its full natural width
  and ran off the right edge of the pane with no way to reach the cut-off columns. It now fits the pane: the
  wider columns wrap their text, a column holding only a number or a short code name keeps its width, and a
  table that already fit looks exactly as it did.
- fixed: closing the cockpit could occasionally end in a hard crash instead of a normal exit when something
  went wrong on the UI thread during the last moments of shutdown. The cockpit now closes normally and
  writes what went wrong to `cockpit.log`, so the actual cause is visible instead of hidden behind the crash.
- fixed: the "assistant is switched off" and "no profile" notices sent you to Options → Voice, a page the
  switch left when the Assistant page was added. They now name Options → Assistant, and on the Simple stand's
  start screen the notice carries an "Open Options" button that lands on that page. While the assistant is
  off, the box says what to do first instead of inviting a message, the screenshot button — which had nothing
  to take the image and did nothing when pressed — stays out of the way until a session exists, and the
  "some consent cards are skipped" line in the assistant's header is worded for the operator and opens the same
  page.
- fixed: a message typed into the assistant while it was switched off, had no profile, or had just failed to
  start was cleared from the box before the assistant answered that it could not take it — the words were gone
  with no notice. They now stay in the box when nothing was sent.
- fixed: an agent-chat session no longer reads "Idle" or "Done" through a turn its assistant started on its own —
  a message that arrived just as the previous turn ended, or a finished background task waking it up. The sidebar,
  `list_sessions` and the busy-to-idle watch now see such a turn as working from its first output, so a test run
  inside it is no longer reported as a stopped session.
- fixed: a terminal session that sits quiet for two minutes while a tool or a slow MCP server answers no longer
  reads as "Done". The cockpit now looks at what the session actually has running: while it holds processes of its
  own beyond its shell, the pane goes on saying it is working, which is what an agent-chat pane in the same spot
  has always said. A session that is genuinely finished still turns Done — its own terminal does not count as
  work — and one running something that never ends, a dev server or a `tail -f`, turns Done after ten minutes of
  silence rather than sitting on "working" for good and asking every time you try to close it. A short command
  flickering past cannot flip the sidebar back and forth either: a session is called quiet only once two
  consecutive readings say so.

- fixed: the store's publish pipeline no longer drops a plugin's curated work-kind tag every time it republishes,
  which is why the first-run wizard's work-kind step had quietly gone back to showing every plugin unchecked
  with no recommendation. The generator now keeps that field the same way it already kept category, homepage and
  the others — from the plugin's own store.json if it sets one, otherwise from what the index already had.

- fixed: a security setting you save now really is saved. A background refresh landing while Options was open — a
  plugin declaring its credential fields, or any credential written in the clear — put the value from disk back over
  the box you had just ticked, and applying then wrote that old value out again; the tick survives that now, while
  Cancel still puts everything back the way it found it. Two node settings changed one after the other also used to
  overwrite each other, and the second one won regardless of what you did first. And a setting that cannot be
  written at all — an unreadable configuration file, a full disk — says so on the page it belongs to instead of
  disappearing into the log, with Apply staying open so the failure cannot pass for a save. The line clears itself
  as soon as a write succeeds.

- fixed: a Cockpit that cannot open its node port now says so on the Nodes tab, naming the port and that something
  else already holds it — a second Cockpit on the same machine is the usual reason. Before this the failure left
  nothing but a line in the log: the address field stayed empty, the page advised a restart, and restarting ran
  into exactly the same held port. The local half of that endpoint also survives now — a held network port used to
  take the machine's own connection to it down as well, because both listened on one socket set. Choose another
  port with `NodeEndpoint.Port` in `cockpit.json` and restart.

- fixed: turning on "Accept MCP connections from another Cockpit on this network" now says, right under the tick
  box, that the change has to be applied and Cockpit restarted before it starts listening — in that order. Until
  then the pairing address and the address below it were simply blank, with the only mention of a restart standing
  two steps further down the page, next to discovering other cockpits — so the step that needed it went
  unexplained. The two address fields now stay hidden until there is an address to copy, and the line explaining
  why takes their place.

- fixed: a paired node now survives being restarted. Its network ports were picked afresh by the operating system
  every launch, while the cockpit that paired with it kept calling the address it was given at pairing time — so
  the first restart of a node broke the coupling for good and the only way back was to pair again. Both listeners
  now sit on a fixed port, 52382 and the one above it, which you can change under `nodeEndpoint.port` in
  `cockpit.json` and which is also what you open on a firewall or publish from a container. Should a node move
  anyway, the controller looks it up on the network again, proves it is the same machine by the certificate it
  pinned, and quietly updates the address it had stored.

- fixed: a cockpit is now found on every network it is connected to, not just the one its machine happens to route
  through. Discovery joined the group on a single interface the kernel chose, so a node on the Wi-Fi stayed
  invisible to a cockpit reaching it over the cable, and the other way round.

- fixed: "Discover" now says what actually has to happen when nothing answers. The node switch only takes effect
  once that cockpit has been restarted, and the message pointed at the switch and the network without mentioning
  it — so the most common reason for an empty list was the one thing it did not name.

- fixed: closing one window beside the cockpit no longer takes the others with it. A window opened while another
  one was in front was attached to that window rather than to the cockpit, and closing the one in front closed
  everything hanging off it — two diagrams open, close either, and both disappeared. The second one was not just
  hidden: the agent that had it open was told there was no such diagram. Every window opened beside the cockpit is
  now attached to the cockpit itself, so each closes on its own.

- fixed: a window beside the cockpit is attached to it again after the screen has been unlocked. Locking the
  screen takes those windows out of sight and detached them on the way, so what came back was no longer tied to
  the cockpit at all: it stayed behind the cockpit instead of above it, and closing the cockpit left it standing.

- fixed: the cockpit no longer locks up at full CPU while a session tile visibly bounces. When the newest message
  in a transcript is taller than the space it has to fit in — which happens in the small tiles on the rail long
  before it happens in a full window — the view kept asking to scroll to a position past the end of what is
  actually there. Such a request can never land, so it was made again on the next frame, and every attempt laid
  out the window afresh: one core pinned, the tile jittering, and nothing else getting a turn. The view now never
  scrolls past the end it can actually reach. A message taller than its tile still cannot be shown in full, but it
  is left resting at the bottom instead of chased forever.

- fixed: the view no longer jumps up and back down while a reply is arriving. A bullet list, a numbered list, a
  table or one very long paragraph carries no blank line, so the whole thing used to arrive as a single
  transcript row — measured at up to four times the height of the window it had to fit in. While such a row
  grew, the panel kept re-guessing how tall the whole conversation was and repeatedly drew a completely
  different part of it: on one frame in eight the end of the answer was nowhere on screen, and the next frame
  put it back. Long blocks like these now arrive in parts, so the row that is still growing stays small. A
  numbered list that arrives in parts keeps counting where the part before it stopped instead of starting again
  at 1, and a table that arrives in parts keeps every part's columns lined up with the rest.

- fixed: the scrollbar no longer breaks up while a long code block is streaming in. A fenced code block has no
  blank line in it, so the whole block used to arrive as one enormous transcript row — and while that row grew,
  the scrollbar's handle jumped between lengths on almost every frame, at times collapsing to its smallest and
  springing back to three times that. Long code blocks now arrive in parts, drawn as one continuous block with
  one language label; copying any part of it still hands over the whole block. A table that arrives in one piece
  can still do this — it has no blank lines either, and is not covered by this change.

- fixed: the miniature rail no longer costs an extra measure of every tile each time it is resized. The panel
  handed each tile the exact size of the pane shown large, and it did so from inside the pass that was still
  laying the screen out — which asked that same pass to start over. It settled every time in practice, but a pane
  whose edge moved between two passes would have had the two chase each other with nothing to converge on: the
  same shape as the freeze during transcript scrolling, one screen over. The size is now handed over at the start
  of the next layout instead. The rail looks the same.

- fixed: the cockpit no longer freezes while a long assistant transcript is scrolled. Scrolling recycles the rows
  that have left the screen, and a row's formatted text was being rebuilt from scratch on its way out — for a row
  about to be thrown away, in the middle of the pass that was still laying the screen out. Enough of those and the
  pass never finished: the window stopped repainting and stopped answering, and only killing the cockpit outright
  ended it, which lost whatever the open sessions had not written down. The rebuild is now deferred and paid when
  the row is used again, so nothing on screen is stale and no work is done for a row nobody will see.

- fixed: `--screenshot`, the switch that renders a screen headless, now always either writes the image and names
  the file it wrote, or fails with a reason. It used to run behind the "only one cockpit at a time" check, so a
  render started while a cockpit was already running stood down without a word: exit code 0, nothing on screen,
  no image — and the notice it opened instead could hold the process until it was killed. It never needed to be
  behind that check at all, and now it is not: a render starts nothing, and touches neither your configuration
  nor your logs. A misspelled `--scene` name used to quietly render the main window instead, so a picture came
  back of a screen nobody asked about; it now fails and lists the names it knows.

- fixed: the memory figure in the status bar now counts the processes a session has left behind. It was reached
  by following parent links down from the cockpit, so a build server whose launcher had exited fell out of the
  total at exactly the moment it became worth reporting — on this machine that was gigabytes the sidebar showed
  beside the session while the status bar above it did not. Both meters now read the same processes, so the one
  figure the operator glances at is the honest one.

- fixed: a session that fails to start now says so, and why, instead of looking like one that is still coming up.
  A launch that died in a fraction of a second — the provider's own program missing, say — left the pane sitting
  there indistinguishable from a slow start, so the only thing to do was wait a minute and be told it timed out;
  the reason had been thrown away at the moment it was known. It is now written on the session, shown in its
  status and recorded in the log, along with the quieter case where a provider returned without ever bringing a
  session up and the pane still read "Session started." An automated run that hits this ends on the real reason
  rather than on a guess about its worktree.

- fixed: a session's transcript, status and progress no longer stall for as long as a runaway drawing pass keeps
  the window busy. Incoming updates used to pile up one at a time until drawing let up, however long that took;
  they now merge into the same row as they arrive, so the same stall costs a short delay in what you see instead
  of the window going quiet while it looks perfectly healthy.

- fixed: the cockpit no longer freezes for tens of seconds after a runaway layout pass. When the UI cut such a
  pass off, the drawing that should have followed was skipped and nothing asked for another one, so the window
  sat frozen — doing nothing at all, at almost no processor use — until some unrelated change happened to wake
  it. Measured stalls of 38 and 168 seconds, during which a session still streaming its reply kept every row it
  drew in memory instead of releasing them. The cockpit now asks for a new frame itself, so the same fault costs
  a brief stutter instead of a freeze.

- fixed: on Linux, a cockpit whose AppImage mount has gone away now says so and shuts down cleanly instead of
  dying without explanation. The mount an AppImage runs its own code from can stop serving while the app is
  still running; from then on the first piece of code that has not been loaded yet kills the process, which
  looked like a random crash and left a several-hundred-megabyte core file behind. The cockpit now checks its
  own mount every ten seconds and, when it is gone, writes one line saying what happened and to restart.

- fixed: the transcript no longer freezes the cockpit for seconds at a time while replies stream in. Keeping the
  newest row in view moved the viewport, and the layout that followed asked it to move again — over and over,
  until the toolkit cut the frame short. The cockpit stayed up, but the window stopped responding and a burst of
  those cuts allocated gigabytes for nothing. Both the session pane and the assistant chat window are fixed.

- fixed: the log of the run before last is kept as well — three runs back instead of one. After a freeze the
  usual reaction is to restart twice in quick succession, which used to overwrite the very log that held the
  freeze.

- fixed: when two of the cockpit's own parts come to depend on each other in a circle, startup now stops with a
  message naming the loop instead of hanging with no window and no error. Previously the wiring worked its way
  around such a loop forever and went quiet, which said nothing about where to look; the same mistake now reports
  itself in a fraction of a second. This is a safety net for the wiring in general, not a fix for one circle.

- fixed: the cockpit could hang while starting up, showing no window and no error — two of its own parts had come
  to depend on each other in a circle, the catalogue of MCP servers needing the delegation service and the
  delegation service needing the catalogue back. The wiring that builds the cockpit got stuck working its way
  around that loop instead of reporting it. The catalogue is now looked up at the moment it is actually used
  rather than when the delegation service is built, which breaks the circle without changing what either does.

- fixed: a session pane that is following the newest message no longer freezes the whole cockpit while a long
  answer streams in, and no longer drives memory use up by a gigabyte a minute while it does. Keeping the newest
  row in view used to re-run the window's entire layout for every single line that arrived; it now moves the view
  directly instead, which is around six times cheaper per line and leaves the tail exactly where it was.
- fixed: a local CI run that gets stuck on this machine — a hung container, a workflow waiting on something that
  never arrives — no longer keeps the container running forever. It is now cut off after 30 minutes, cleaned up
  the same way a run you stop yourself is, and reported as its own verdict rather than looking like a run you
  cancelled or one that simply never answered.

- fixed: the programs a session started no longer keep running forever after the cockpit is gone. A session that
  ran a build or a test suite leaves compiler and build servers parked behind it, and those survive a crash of the
  cockpit and get adopted by the system — where nothing links them back to the session that started them, so they
  sit on gigabytes of memory until someone happens to look. Closing a session now stops everything it started, and
  a start of the cockpit clears out what a run that ended badly left behind, before it opens anything of its own.
  On one machine that was 65 stray programs holding just under 4 GB. On Linux, which is the only platform that can
  hold a session's programs together; on macOS and Windows the cockpit now says at startup that it cannot, instead
  of leaving you to guess.

- fixed: on Linux, a session the system kills for memory pressure no longer disappears without a word. It used to
  leave nothing behind — no error, no notice, and nothing in the cockpit's own log — so the only way to find out
  was to notice the pane had gone quiet, sometimes with an hour of uncommitted work in its worktree. The session
  now says it was ended by the system rather than by anything you or the agent did, and repeats the system's own
  account of why. That is read from the system's log, not guessed from an exit code: when a session is killed this
  way there is no exit code to read.

- fixed: a cockpit whose window stops responding no longer eats every gigabyte the machine has. While the
  interface was stalled, each terminal pane kept reading its session's output into memory as fast as the program
  behind it could write, with nothing emptying it and nothing telling that program to slow down — operators saw
  memory climb in a straight line from a few hundred megabytes to fourteen gigabytes in under five minutes, on
  both Linux and macOS, until the machine had to be restarted. A pane now holds at most a few megabytes of
  waiting output and discards the oldest beyond that, which is output that would have scrolled out of view
  anyway; the log says once, per pane, that it is doing so.
- fixed: the log no longer blames a runaway heap on the interface toolkit. It used to say "a known Avalonia
  retention leak" whenever memory passed three gigabytes, which is a cause that check has no way of knowing and
  which sent two investigations after the wrong thing. It now reports what it measured and points at the dump.
- added: the cockpit can capture a heap dump the moment memory passes that alarm, so the next report says what
  was actually holding it instead of only how much. Off unless you ask for it, since the file is as large as the
  memory that triggered it: set `COCKPIT_HEAP_DUMP_ON_ALARM=1` and leave it set. The log names the file it wrote.
- fixed: the built-in assistant now starts in a fixed folder instead of an AppImage's own randomly-named mount
  folder, so its earlier conversation is found again after a restart instead of quietly starting a new one every
  time. A saved conversation id is also dropped, rather than reused, once the assistant's profile or working
  folder actually changes, and a state file that briefly fails to read no longer looks the same as "nothing was
  ever saved" — both used to throw the conversation away with nothing said about it.
- fixed: a local CI run that took a while no longer loses its result if the connection to the session that
  started it drops before it is delivered. The run itself used to be cancelled the moment that connection went
  away — discarding whatever it had built — even though nobody had actually asked to stop it; now only the
  status bar's Kill button can do that, and checking local CI status afterwards shows the real verdict instead
  of a false "cancelled".

- fixed: the Kubernetes, Docker and Proxmox plugins now show a multi-line approval — such as a Helm rollback's
  resource-by-resource diff — as actual separate lines instead of collapsing the whole thing into one line with
  visible `\n` markers standing in for the breaks. A line an agent supplies is still escaped on its own, so it can
  never fake a break of its own; only the plugin's own line breaks now render as real ones.

- fixed: a project logo added to a shared Depot project after this machine already bound it now arrives on its
  own, picked up the next time the background sync check runs (every 15 minutes, or "Sync now"). It never
  overwrites a logo you already set locally.

- fixed: a Slack message containing `&`, `<` or `>` no longer arrives with those characters HTML-escaped
  (`&amp;`, `&lt;`, `&gt;`) — Slack escapes exactly those three in its own message text, and the plugin now
  undoes it before the message reaches the assistant. Anything else Slack does not escape, such as quotes
  and apostrophes, is left untouched.

- fixed: a Slack message sent with a file attached no longer vanishes on the way in. Slack marks any message
  carrying a file as a special kind of message, and the plugin was throwing all of those away together with the
  genuine bot and system traffic — so the sentence you wrote under a screenshot never arrived either, with no
  error, no reaction and nothing in the log to say a message had ever been sent. Edits, deletions and "joined
  the channel" notices are still ignored, and the bot still does not answer its own posts. On Discord the same
  filter ran the other way round: a join or a pin arrived as an empty message and was forwarded as if someone
  had sent it, which it now is not.

- fixed: a session could go to "needs attention" for a tool waiting on your approval while the approval card was
  nowhere to be seen — it sits in the transcript, so scrolling up to read history left it below the fold with
  nothing on screen pointing at it. The round button in the corner of the transcript now says when something is
  waiting to be approved and takes you straight to it in one click, wherever the transcript happens to be
  scrolled. Scrolling up still pauses the follow the way it did; being asked something no longer moves the page
  out from under you. And a permission that arrives without the tool call it belongs to now gets a row of its own
  to approve, instead of leaving the session waiting on you with nothing to click.
- fixed: `read_whiteboard` handed the agent a screenshot as a base64 field inside its JSON reply — a quarter
  million characters for a board with real content on it, which a client with a token limit on tool results
  refused outright, even though the call itself reported success. The image now travels as its own picture
  attachment. The snapshot itself is also twice as large (1600×1200, up from 800×600), enough to keep a pasted
  screenshot's button captions readable rather than an indistinct blur.
- fixed: the cockpit grew by roughly 18 MB a minute and reached several gigabytes over a working day, with UI
  freezes of up to nineteen seconds as it went. Transcript rows that had scrolled out of view were never released:
  a styling rule kept every discarded row, and every icon in it, reachable for as long as the window stayed open.
  In a two-and-a-half-hour session that was about 5,400 dead rows and 95% of everything the app held in memory.
- fixed: an MCP server that failed to connect at session start used to vanish without a trace — no message, and
  the server quietly disappeared from your own checklist too, so it read as one you had never selected. The
  session header now names it and says why, and it stays checked in your selection so restarting the session
  tries it again instead of silently dropping it for good.
- fixed: a session on Gemini, Grok, OpenRouter or GitHub Models — the providers that run their tools through the
  cockpit's own tool loop — started up but then failed every single tool call with an unauthorized error. Starting
  such a session minted its access token twice, and the second mint silently invalidated the first, which the
  running session kept presenting on every call. Consent was granted and shown as allowed, but the call behind it
  never went through.
- fixed: a distributed build (nightly or release, Linux and macOS alike) could not produce a crash/heap dump —
  the packer that builds the installable/updatable package silently dropped `createdump`, and the collection tool
  reported "Complete" on an empty result instead of failing. Dumps now actually work on a real install.
- fixed: a long conversation no longer grows the cockpit's memory the way it used to. Every transcript row the
  assistant's chat or a session pane scrolled into view left a failed lookup behind — in a twelve-hour run that was
  eleven and a half thousand of them, 99% of every warning the app logged, and it tracked the heap climbing past
  6 GB. Rows now carry the session they belong to instead of searching for it while they are being built.
- fixed: the assistant's chat sat behind a dark dimming layer, and ignored every click, for as long as it took its
  session to start — which is several seconds, since the window deliberately opens before the session is up. The
  layer belongs to the consent card and should only appear when there is actually something to approve.
- fixed: the whiteboard's colour flyout now has a default swatch, so picking a colour is no longer a one-way trip —
  it resets whatever you draw or place next, and a selected object's own colour, back to its fixed default (yellow
  for a freehand stroke, blue for a placed shape). The swatch that is currently in effect is also outlined in the
  flyout, so you can see at a glance what you are about to draw or place with.
- fixed: the diagram and wireframe toolbars no longer run the save status ("No file yet", say) straight into the
  hint text next to it ("Click a component to edit it.") — the two now read as separate pieces of information,
  divided by a middle dot.
- fixed: pressing "Connect" with an empty label in an ER diagram's relationship flyout used to do nothing at all —
  no relationship, no message, the flyout just stayed open. The label is required (Mermaid has no sensible default
  for the line's text), so the field is now marked as such, and "Connect" stays disabled with a tooltip explaining
  why until you type something.
- fixed: a wireframe with lines that fail to parse no longer loses its error message the moment any change — such
  as "+ Screen" — makes at least one screen render. The warning now stays on screen for as long as the broken
  lines are still broken, next to whatever does render, and Save is blocked until they are fixed — previously the
  broken lines stayed in the source with no sign anything was wrong, and Save would write them to disk anyway.
- fixed: the diagram and wireframe toolbars no longer lose buttons at the window size they themselves open with —
  Export used to be completely hidden behind the zoom controls on a diagram, and the whole zoom group used to sit
  off screen on a wireframe, with nothing to show either was there. The toolbar now wraps onto a second row instead
  of clipping or painting over itself, and the hint and file-status text trim with an ellipsis (full text in the
  tooltip) rather than running into whatever sits next to them.
- fixed: six remaining non-English labels in the diagram and wireframe plugin — a shape picker's four shape
  names, two placeholder texts, a relationship label hint, a "Below" button, and a coupling bar's read timestamp —
  are now in English like the rest of the surface. A new test now checks every label, placeholder and header
  string in the plugin against a list of non-English function words, so a stray one fails the build instead of
  waiting for the next manual scan to catch it.
- fixed: a wireframe's note marker no longer paints over the first letters of the component's own text — "Email
  address" used to read as "①mail address" once a note was attached. The marker now sits fully to the left of the
  component instead of overlapping its first pixels, matching the flow marker's placement on the opposite corner.
- fixed: a wireframe's properties column no longer reserves a fixed 240px whether or not anything is selected —
  on the window's own default 960px width that pushed the drawing itself into three quarters of the available
  space for an empty column with nothing to show. The column is now narrower and always shows something, a
  short hint when nothing is selected, so the canvas keeps its extra room without the layout jumping around on
  every click.
- fixed: a brand-new, empty diagram no longer opens on a blank canvas zoomed to a meaningless 800% with no clue
  what to do next — a node-less diagram's rendered picture is close to zero-sized, which was clamping the
  fit-to-window zoom to its own maximum. An empty diagram now opens at 100% and shows the same kind of "here's
  what to do" hint the whiteboard already had, naming the exact toolbar buttons ("+ Node", "Insert template…",
  and "Ask the agent…" once a session is coupled) and disappearing the moment anything is on the diagram. Fixed
  the same overlay's text rendering off-centre while touching it — it was true for the whiteboard's own hint too.
- fixed: the diagram, wireframe and whiteboard coupling bar no longer lets a capability chip or a long session
  name paint over the action buttons on the right — the status text and chips now ellipsize with the full text
  in a tooltip, and the info group clips instead of overflowing.
- fixed: a session that fails because Claude's API is overloaded or unavailable now shows that reason on the
  failed-turn card ("API Error: 529 …") instead of the confusing, self-contradictory "Turn failed (success)" —
  a recognised outage renders as a temporary problem that resolves on its own, and an auth failure now offers a
  Login action instead of a Retry that would just fail again.
- fixed: a right-click on the whiteboard no longer starts drawing, erasing or dragging — the surface only ever
  meant its middle button to be the exception to a left-click drag, but nothing was actually filtering the rest.
- fixed: promoting a session out of the rail into focus could occasionally reflow its terminal history with an
  unwanted resize, caused by a sub-pixel rounding mismatch between the rail tile's and the focus pane's layout —
  the tile now reuses the focus pane's own, already-laid-out box instead of reconstructing an approximation of it,
  so the grid a session had in the rail is exactly the grid it keeps once promoted.
- fixed: the assistant's pop-out chat window now reopens at the position and size you last left it, instead of
  jumping back to the middle of the screen every time — closing and reopening it, or restarting the cockpit,
  both remember where it was. A saved spot that no longer lands on a connected screen falls back to the default
  centered size instead of opening somewhere unreachable.
- fixed: the main window no longer restores to a saved position that is barely reachable — a rectangle that
  only grazed a connected screen's edge, or that landed with its titlebar under a desktop panel/dock, used to
  count as "on a screen" and reopen there anyway. It now requires a meaningful, actually-grabbable overlap
  with the screen's usable area instead of a single pixel of its raw bounds.
- fixed: a chat message typed with Shift+Enter across several lines no longer arrives in the transcript as one
  run-on line — each line now shows on its own line, the way it was typed. Real markdown documents (assistant
  replies, file previews) are unaffected: a line-wrapped paragraph there still reads as one paragraph, as before.
- fixed: a longer message delivered into a running Claude terminal session from outside the pane — a
  `cockpit-agents notify`, a scheduled resume, or a session restored after a restart — no longer sometimes lands as
  a collapsed "Pasted text" placeholder that is never actually submitted. The text and the Enter that followed it
  could reach the terminal close enough together to be read as one paste instead of a typed prompt with a send; the
  Enter now always lands on its own.
- fixed: on Windows, dragging the main window or the assistant chat window to a screen edge now snaps/docks it
  again, matching the built-in behaviour every other borderless app on Windows has. Linux and macOS are unchanged.
- fixed: stopping a turn that was waiting on your Allow/Deny decision no longer leaves that row hanging. Interrupting
  now closes it out as cancelled, so the pane stops reporting "waiting for permission" for a decision nothing is
  listening for anymore — across every provider, with Claude and Codex additionally telling the agent itself that the
  request was withdrawn.
- fixed: starting a session with worktree isolation switched on, on a project whose folder turns out not to be a
  git repository (or has no folder set at all), no longer silently falls back to running unisolated. It now asks
  whether to run in that folder instead, the same as an isolation failure already did — closing the gap that let
  two sessions on the same project share one real checkout without either of you noticing.
- fixed: a terminal session sitting at an in-CLI question prompt (a commit confirmation, say) now shows as needing
  your attention instead of reading as busy or, after a couple of minutes, as done — the sidebar badge, the
  notification and the assistant's own session list all pick it up the same way they already do for a pending
  permission.
- fixed: adding a new profile and picking a provider plugin (OpenAI, say) no longer crashes the app. The login
  button's enabled-state check ran a beat too early and read the profile before its provider settings had caught
  up with your pick.
- fixed: the diagram, whiteboard and wireframe windows now speak English throughout — button labels, tooltips,
  toasts, placeholders and error messages that had been left in Dutch are translated, and the error text that
  reaches an agent through the wireframe editing tools no longer switches language mid-conversation.
- fixed: a session's header now names the MCP servers it really mounted instead of the ones ticked in the
  New-session checklist. The servers the cockpit mounts on its own — its status line and the agent-to-agent line,
  the pull-request tools in a git checkout, a project's own memory server — were never in that checklist, so a
  session that had them all along read as missing them; a server that failed to connect no longer counts either.
- fixed: MCP servers that answer the protocol's newer capability probe with an empty reply now connect anyway,
  instead of being skipped with a "could not be connected" warning and losing all of their tools for the session.
  This is what kept every YouTrack server out of sessions; the cockpit falls back to the older handshake for such
  a server and leaves well-behaved servers on the newer one.
- fixed: on a diagram type that cannot be edited object by object — a sequence, class or state diagram — the
  hand-edit buttons are now switched off and say why in their tooltip, naming the diagram's own type and pointing
  at the agent. They used to look available and only refuse once pressed.
- fixed: drawing on a whiteboard now shows the stroke as you draw it, not only after you let go of the mouse —
  a pencil or marker line and a dragged-out shape are both visible mid-gesture. The shape tool no longer drops
  a half-drawn shape into the document while it is still being sized either, so an agent reading the board
  mid-drag never sees a sliver that shouldn't exist yet.
- fixed: a delegated task's record — including its full result text — is no longer kept forever once it
  finishes. A long-running cockpit session that delegated many tasks would otherwise grow that list without
  bound; finished tasks are now cleared out an hour after they finished, well after any caller has had the
  chance to collect the answer.
- fixed: `cockpit.log` no longer grows without bound on a long-running session — it now rolls over to
  `cockpit.log.1` at 8 MB, keeping one prior generation instead of growing forever (most noticeable with
  diagnostic snapshots left on for days).
- fixed: on macOS the cockpit now notices when the system has stopped drawing it — locking the screen, letting the
  display sleep, switching to another Space or fully covering the window — and suspends its transcripts for as long
  as that lasts, instead of only doing so when the window is actually minimised. Minimising is the rare case on a
  Mac, so an agent streaming behind a locked screen used to pile up work nothing could clear, which is what made
  the cockpit grow to several gigabytes overnight. To be sure a merely overloaded machine is never mistaken for a
  stopped one, this waits for a full minute of no drawing at all, four times longer than the point at which the
  diagnostics log first mentions it. Windows and Linux are untouched: their drawing clock cannot be taken away by
  the system, so minimising already covers them.
- fixed: clicking a wireframe state chip for the first time no longer does nothing — the chip stayed unlit and the
  canvas kept showing the base screen until you clicked it again. A state gets its stable id the first time
  something selects it, and the click was reading that id before it had been assigned.
- fixed: the whiteboard colour flyout's active-swatch outline and clear-icon now follow the app's own theme colours
  instead of a fixed black and grey, so they stay legible and consistent with the rest of the cockpit under a
  repaint.
- fixed: the OpenAI-compatible provider (Gemini/OpenAI, used for OpenAI-compatible gateways such as Hetzner
  Inference) gave up on a slow model with a raw retry dump instead of a readable message — its network timeout
  is now configurable per profile, defaults to a much longer 600s so a reasoning model has room to think before
  its first token, and a timeout that still fires says so in plain language instead of four silent retries.

### Added

- added: the Gemini/OpenAI provider's profile editor now has its own Timeout (seconds) field, next to the API
  key/model/base URL. Leave it blank for the 600s default, or set a longer one for a slow model; a zero or
  negative value is rejected right in the field instead of being saved. A hand-edited config that still ends
  up with one falls back to the default rather than breaking the connection.

- added: a stroke or object drawn over a pasted image on the whiteboard now sticks to that image — move or resize
  the picture and the annotations move and scale with it, staying on the same spot. An annotation that hangs partly
  off the edge is never clipped. Deleting an image that has annotations on it now asks whether to remove them too
  or leave them behind on the board, instead of silently dragging them along or orphaning them.

- added: the diagnostics log now reports whether the cockpit's render clock is still alive. It stops on its own
  whenever nothing needs drawing, and normally wakes again by itself; if it ever stops and stays stopped — the
  shape a display that has gone to sleep can take — the log now says so, and says when it came back. The
  ten-second diagnostics line carries the measurement as `rclock=`, so a report of a cockpit growing in memory
  while nobody is looking at it can be settled from the log instead of guessed at.

- added: a diagram or whiteboard window now shows presence at a glance the moment an agent is coupled to it — a pip
  for the agent and one for you, coloured by what each of you is doing right now (idle, reading along, or actively
  writing), a one-line summary of what's happening, and a running count of changes made since you opened the window.
  With no agent coupled this whole strip is gone rather than sitting there empty.

- added: on a diagram, a fresh edit from the agent now gets its own cursor mark on the object it touched — glowing
  for a few seconds while it's fresh, then settling into a quieter outline once it's not. A new "Follow" toggle pans
  the view to follow wherever the agent edits next, without changing your zoom level; it switches itself off the
  moment you pan or zoom by hand, so it never fights your own navigation. On the whiteboard, a fresh agent action
  highlights the object it touched the same way selecting it yourself would.

- added: every hand-edit or agent edit on a diagram can now be undone from the activity strip — point at a line and
  "Terugdraaien" takes back exactly that one change, never "undo the last thing", so undoing an agent's edit from
  five minutes ago cannot discard what you did on a different node since. A reverted line stays in the strip, marked
  as reverted, not erased from the history — and the agent sees the change gone the next time it reads the diagram.
  On the whiteboard, the same button takes back one object an agent placed; taking back something it erased is not
  supported yet.

- added: an agent can now draw along on a whiteboard you have open — until now it could only look. It puts down one
  object at a time (a shape, a sticky note or a label), never replacing the board, and everything it places carries
  a "neergezet · agent" badge so you can always see which marks are yours and which are its. It cannot move, change
  or remove anything you drew or placed yourself; you can rub out anything it put there. Drawing is a separate
  Approve/Deny from reading: an agent that is already reading a board has to ask again before it may touch it, and
  the prompt says what it is about to put down.

- added: you can now edit a diagram on the picture itself — click a node to take it, double-click to rename it, add a
  node, draw a connection between two of them, remove what you no longer want, all without opening the source. The
  source stays the truth and stays read-only: it shows what your handling made of it. Dragging a node somewhere is
  deliberately not offered — Mermaid has no coordinates, so the next render would put it back; the whiteboard is where
  free placement lives, and the diagram says so when you try. While you have an object under your hand it is marked as
  yours and an agent's edit naming that object is refused with a reason it can retry on, while its work on any other
  object carries on beside yours — two of you in the same diagram at the same time, and neither one overwrites the
  other's change.

- added: a diagram now opens in its own window beside the cockpit — drag it, resize it, park it on a second screen —
  hooked up to the session you are already talking to instead of starting a fresh one of its own. One window per
  diagram: opening the same one again brings that window forward, and two diagrams from one session are two windows
  side by side. The Mermaid source behind the render is always one click away, collapsed under it behind a "toon
  bron" toggle rather than hidden entirely.

- added: a diagram window says which session it is working with, and keeps standing when that session ends — it
  tells you the session is gone and offers the open sessions to pick a new one from, rather than closing on you or
  quietly staying attached to something that is no longer there. The same way back out after you disconnect.

- added: an agent can now ask to read or edit a diagram you have open, gated behind Options → Security (off by
  default) and a separate Approve/Deny for reading and for editing — reading never quietly comes with editing.
  Reading always hands over the diagram exactly as it stands, including anything already in it, and an editing
  request shows how many lines change before you approve it, never a description the agent wrote itself. The panel
  shows which agent is connected and which of the two it holds; a diagram it is merely connected to, with neither
  granted yet, shows that too rather than looking untouched.

- added: a "New diagram" quick action next to Depot servers and Docker on the workspace tab strip — one screen
  asks for a name (prefilled, Enter is enough) and, optionally, lets you couple the session you already have open.
  Coupling here is not access: the session still has to ask for read or edit separately, the same as connecting
  any other way.

- added: the sessions running on a Cockpit you are paired with now show up under Options → Security, one card per
  node, and you can start and stop them from there — within the profiles and projects that machine's operator has
  ticked for you, and never outside them. They are kept in their own card, headed by the node's name, rather than
  mixed into your own session list, so a Stop can only ever land on the machine you are looking at. The assistant
  can do the same through its own separate tools, so it never confuses a session here with one over there.
  **What you start on a node keeps running there**: closing your Cockpit, losing the network or unpairing does not
  stop it — this is offloading work to another machine, not remote-controlling it.

- added: a paired Cockpit now starts able to use none of your profiles or projects — Options → Security shows a
  checklist under the pairing status where you tick exactly which ones it may reach. Unticking one takes effect
  immediately, without unpairing.

- added: a "Discover nodes on this network" button in Options → Security finds other Cockpits with the node
  switch on and lets you pair with one by picking it from the list instead of typing its address — same pairing
  handshake either way. A node is only found on its own local network by default; seeing it from further away
  needs an explicit CIDR whitelist entered on that node's Security tab, which also gates who may send it a
  pairing request at all.

- added: two Cockpits on the same network can now pair with each other instead of you copying an address and a key
  by hand. On the machine you want to reach, Options → Security shows a pairing address; type it on the other
  machine and both screens show the same six digits. Confirm on both sides and the pairing goes live — the
  controlling Cockpit adds that machine's session server for you and remembers its certificate, so nothing else can
  take its place at that address later. Either side can unpair, which immediately invalidates the key. A Cockpit
  that is already paired refuses a second one and says who it is paired with.

- added: a Cockpit instance can now optionally accept MCP connections from a second Cockpit on the same network,
  over TLS with a shared key — off by default, enable it under Options → Security. Turning it on takes effect the
  next time Cockpit starts. Turning it on opens exactly one MCP port: the session server a paired Cockpit uses to
  see and drive sessions here. Every other MCP endpoint stays on this machine's loopback and has no network
  address at all, so there is nothing for another device to reach them on.

  **What this costs:** a session running on the controlling Cockpit can no longer be given a node's individual
  MCP endpoints as ordinary registry entries — pairing adds one entry per node now, not one per endpoint. The
  Cockpit itself never used the others (the node card reads the session server alone), but if you had pointed a
  session at one of them by hand, re-pair and it will not come back. Say so and it can be looked at again.

- added: opencode as a session provider plugin, driven over the Agent Client Protocol via `opencode acp` — a
  second real agent alongside Claude, not just a chat window: real tool calls, permission prompts routed
  through the same consent card every session uses, and live usage/cost figures. Requires the opencode CLI
  installed (opencode.ai/docs), authenticated for most models.

- added: Grok (xAI) as a selectable session provider plugin — configure an xAI API key and a model id (e.g.
  `grok-4.6`) per profile in Manage profiles. Chat-only: no tool calls, file access or permission prompts, and no
  context/usage pill (Grok's endpoint reports neither).

- added: the first-run wizard's work-kind step now recommends plugins by the store index's new `audience` field
  instead of a placeholder — picking "Development" pre-ticks the plugins tagged for it plus every generic
  (untagged) plugin, and the AI-provider plugins no longer appear here since they are already chosen a step
  earlier.

- added: OpenRouter as a selectable session provider plugin — configure an OpenRouter API key and a
  vendor/model id (e.g. `anthropic/claude-sonnet-4.5`) per profile in Manage profiles. Chat-only: no tool
  calls, file access or permission prompts, and no context/usage pill (OpenRouter's endpoint reports neither).

- added: the context-usage warning threshold can now be set separately for the voice assistant, in Options next to
  the per-provider thresholds — a session running under the same profile the assistant uses keeps warning at the
  old number, so lowering the assistant's own threshold no longer changes anything for ordinary sessions.

- added: the voice assistant can now add a project your team shares to this machine, the same step the "Add to my
  projects…" card does on the Projects page — you tell it which folder here holds the project and which profile its
  sessions run under, and the name, behaviour, MCP choice and memory come with the project as they always did. It
  asks first, on a card that shows the folder, and it will not clone: the folder has to be there already. A project
  you have added once is not added a second time.

- added: the voice assistant can now create a brand-new local project itself, the same step "New project" on the
  Projects page does — a name, and optionally the folder its sessions run in, the profile, a behaviour prompt, which
  MCP servers it sees and whether it isolates in a worktree by default. It asks first, on a card that shows those
  choices, and it checks whether your team already shares a project under that name before adding a duplicate.

- added: the Depot plugin now contributes a "Depot settings" quick-action button to the global toolbar strip,
  alongside Docker's and Kubernetes's — it opens the same settings view the project editor's "Servers…" button does,
  reachable now from every workspace instead of only from a project's memory-source picker.

- added: the quick-action buttons plugins contribute now sit on the workspace tab strip, so they are reachable from
  every screen — the Projects page and a dashboard included, and from a Sessions workspace before it has a session in
  it. They used to appear only above an open session grid, which is what made a plugin's own settings unreachable
  from the screen you land on. A cockpit without plugins shows no strip at all and loses no height to it, and an
  action that fails now says so in the plugin diagnostics instead of doing nothing.

- added: the Projects page can be shown as cards or as a wide list — pick it on the page itself, and it is remembered
  for next time. The list fits about twice as many projects on a screen; the cards keep the bigger logo you find a
  project by.

- added: projects your team shares that you have not added yet now appear under "From your team" on the Projects page
  in either layout, marked "Ready to add", with the same wording and the same card the Manage-projects window shows.

- added: typing `@` in a session's prompt box, or the assistant's, now opens a fuzzy file-/folder-picker over that
  session's working directory — arrow keys to move, Tab or Enter to insert, Esc to close. The inserted path is
  always relative and forward-slash-separated, with a trailing slash on a folder. Nothing is scanned until the
  first `@`, and a session (or the assistant, before it has started one) without a known working directory yet
  simply leaves the picker closed rather than guessing.

- added: your own messages in a session's transcript now have a copy button too, matching the one that was already
  there under an assistant's reply — hover or focus the message to see it.

- added: a new "Log diagnostic snapshots" option under Debug settings writes one line to the log every ten
  seconds — memory, GC, handles, threads — so a slow leak or crash leaves a trail to look back on. Off by
  default. Separately, and always on regardless of that setting: if the app's UI freezes for more than a few
  seconds, that now gets logged too, along with a line once it recovers and how long it was stuck — previously a
  freeze left no trace at all.

- added: Local CI's settings page now has a "run without asking every time" option, off by default. On, a session's
  `run_local_checks` runs straight away instead of stopping for your approval on every single run — it still runs
  whatever the project's workflow says, in a container with this machine's Docker, so that part stays what it always
  was.

- added: when an agent stops to ask you something, the question and the answers it offers now appear as a card in
  the transcript with the choices as buttons — pick one (or several, where it allows that) and press Send, or type
  your own answer under "Other". Before, the same question arrived as a generic Allow/Deny prompt with the options
  buried in raw JSON, and allowing it approved the question without ever answering it.

- added: Autopilot's CEO can now validate each finished step on a different profile/model than it planned with —
  planning stays the strong reasoning model, validation (the part of a run that grows fastest and runs most often)
  can move to a cheaper one. Blank keeps today's behaviour: validation follows planning until you set it separately
  in the Autopilot settings.

- added: every session — including the voice assistant — now gets an active turn as soon as mail addressed to it is
  waiting, instead of only picking it up on its own next turn or tool call. On by default for everyone, and it costs
  nothing when nothing is waiting: a message no longer has to be marked urgent, and the recipient no longer has to
  have opted in to being woken, for it to be delivered promptly. The voice assistant in particular can now be reached
  this way at all — a spawned session that finishes, gets stuck or has something to report gives the assistant a
  turn on its own, without the operator having to ask for a status update to get it a turn.

- added: the voice assistant can start a session at settings the profile does not carry — "that profile, but at low
  effort" — instead of only ever getting the profile's own. Only the options it names change; everything else stays
  exactly what the profile was configured with. An option the profile's provider does not understand is refused with a
  reason rather than quietly passed to a command line that has no such flag, and so is a value that provider does not
  take. What a session is allowed to do to the machine is never part of this: the permission mode, and Codex's sandbox,
  stay whatever the profile says and are refused outright when asked for. A session that needs to run with different
  access runs under a profile that says so.

- added: the voice assistant is told when a session it started finishes, gets stuck or falls over, instead of asking
  again and again whether it has. It can now put a watch on a session and be messaged when that session stops
  working, when it is stopped on a permission nobody has clicked, when its pane disappears without ever having said
  anything, when it has written nothing for a while, or when a line matching something it asked about shows up. Each
  message carries the last few lines the session wrote, so "it stopped" arrives already saying whether that means
  finished or waiting on an answer. Nothing is watched unless the assistant asks for it, and a watch on a session
  that is quietly working costs nothing.

- added: a session provider now states which options it understands and what values they take — Claude its permission
  mode, model and effort levels, Codex its own sandbox modes. Until now only the New-session dialog knew Claude's
  vocabulary and nothing knew Codex's, so anything else asking "what can I set for this provider?" had to guess. A
  provider that reads no options states none, instead of being handed another provider's.

- added: the voice assistant can see what a profile is actually set to run at before it starts one — its permission
  mode, model and effort for a Claude profile, its sandbox for a Codex one, each with a readable label and a note of
  whether the profile chose it or the provider's default applies. It also names the provider a profile really runs on
  ("Claude", "Codex") instead of calling every plugin-backed profile "Plugin". Until now the only way to find out that
  a profile ran with permissions bypassed on the costliest model was to open `cockpit.json` yourself, which is not
  something the assistant can do at all.

- added: a pull request that has gone green and is still sitting there gets mentioned, once. The cockpit already told
  you when a branch went red; it stayed quiet about the opposite case, so a branch that passed everything and had
  nothing blocking it could sit unmerged all afternoon because whoever was watching it moved on. It says so only when
  the checks are all in, nothing is pending, no changes are requested and the merge itself is clear — and it says it
  once, not every five minutes until you get to it.
- added: a claim left behind by an agent session that crashed is cleaned up on its own. Agents mark the worktree or
  branch they are working on so the others keep off it, and that mark is dropped when a session closes normally.
  A session that never closed normally — a crash, a killed process — used to leave its mark standing, warning
  everybody off work nobody was doing. The cockpit now notices the owner is gone, drops the mark and tells the
  assistant it did, rather than quietly. A mark whose owner is still running is never touched, however old it is.

- added: the voice assistant can rename a session and a desk. It could already name a session at the moment it
  started one, but not afterwards — so "call that one Luna" meant leaving the conversation and doing it yourself in
  the sidebar. Both renames ask for your approval first, the same as starting or stopping a session does, and a name
  the assistant sets counts as one you chose: nothing later relabels it behind your back.
- added: the voice assistant remembers things you tell it. Say "remember that I'm called Raymond" or "prod means the
  release desk" and it writes that down, so the next conversation starts knowing it instead of starting from nothing.
  What it kept lives in a plain text file next to your settings — open it any time to read it, correct it, or throw
  a line out.
- added: the assistant hands itself over and starts again before its conversation gets too long to send. It runs all
  day and never used to let go of anything, so the exchange grew until the model would eventually refuse a question
  mid-sentence. It now keeps a short note of where things stand and, once its context is nearly full, picks that note
  up in a fresh conversation. You keep talking; it stops carrying the whole morning around.
- added: you hear that the assistant is doing something. It used to go quiet the moment it went looking — nothing
  between your question and the answer, which is indistinguishable from not having been heard. Now it says it is
  going to have a look, and on a long one it says it is still at it, less often as the wait goes on.
- added: the speech models load the moment you press the key, not when you have finished talking. Both the one that
  hears you and the one that answers, and for dictation into a session as well as for the assistant. Pressing the
  key is the promise that a transcription is coming, and the sentence you speak into it used to be time spent
  waiting afterwards.
- added: the voice assistant can hand a worktree it made for itself over to a running session, so that session owns
  it from then on and it is cleaned up when that session closes — for a worktree it made ahead of starting a
  session in it, or for handing one to a session that is already running.

- added: the CLIs the cockpit manages for you (Claude, Codex) now keep themselves up to date — the background check
  installs a newer version instead of only telling you one exists, and says afterwards what it moved. Each CLI has
  its own "Update automatically" tick-box in its managed-CLI block, on by default. A finished install now also
  leaves only the newest version behind rather than stacking old ones up on disk, the manual Update button
  included.

- added: the voice assistant can now start a session against a known project by its id, instead of relying only on
  the folder it happens to run in — the project's own working directory, default profile, worktree isolation,
  behaviour prompt, memory/resources and MCP selection are all applied the same way starting from the project's
  folder already did. Which profile actually ran is reported back, so a start that used the project's default is
  never a silent guess.

- added: the "+N image" label on a message you pasted images into is now clickable, opening a small preview
  window with previous/next navigation and a fit-to-window/actual-size toggle — the images used to be gone from
  view the moment you sent the message. Works the same in a session and in the assistant chat. The images stay
  available for as long as the cockpit keeps running; after a restart the label is shown but no longer opens
  anything, rather than failing.

- added: a "Compact" button next to Dismiss on the context-window warning, for a provider that supports it — click
  it to ask the provider to summarise the conversation and carry on, instead of waiting for it to happen on its own
  once the window is nearly full. Disabled while the session is already working, and it disappears again on its own
  once the summarise brings the window back under the warning line.

- added: the voice assistant can now see the projects your team shares that this machine has not added yet — the
  same list the Projects page shows under "From your team" — so it can point you at binding one instead of
  creating a duplicate when you ask it to set a project up. One connection being unreachable or signed out never
  hides what the others have to offer.

- added: you can now plant a pin on a diagram or whiteboard object with a question — it lands right away as a
  "📍 pin N" reference in the coupled session's chat, so the agent can answer without a second chat window. A pin
  stays attached to its object across a re-render, and a Pins panel lists every one with a "Close" button once
  it's been answered. Without a coupled session, planting a pin is switched off — the button says why.

### Changed

- changed: a wireframe now reads as a building drawing rather than as a half-finished screen: everything is drawn in
  greys with a single accent colour for whatever is marked as the primary action, and a component whose wording
  nobody has written yet shows placeholder lines saying how much room the text takes instead of sitting there empty.

- changed: the whiteboard now comes with the diagram plugin instead of being a plugin of its own — one install,
  one update, and both surfaces stay exactly what they were: a diagram is still Mermaid text an agent may be given
  permission to edit, a whiteboard is still a drawing an agent can only ever be shown. Whiteboards you already have
  open keep working. If you had both plugins installed, the cockpit offers once, after the update, to remove the
  old whiteboard plugin; keep it and nothing is taken away.

- changed: a second Cockpit reaching this one over the network now counts as one remote caller rather than as
  nothing in particular. It is never treated as one of your sessions: it cannot set a session's statusline, read an
  agent's mail, answer a permission prompt or reuse one you granted a session on this machine, and the assistant's own servers
  are no longer offered on the network at all. A connection that is turned away now says so with a reason, so the
  other end can tell "refused" from "no answer" instead of guessing.

- changed: the node cards under Options → Security now update on their own every 20 seconds, so a paired machine
  dropping out mid-task — or coming back — shows up without pressing Refresh. The message also says more than
  "could not reach it": a node that refuses the connection outright reads as looking stopped, one that answers
  with a certificate you never pinned is flagged as untrusted rather than treated as merely offline, and one that
  simply never responds says so as a possible timeout instead of guessing which of the three it was.

- changed: the Codex provider plugin is called "Codex (ChatGPT)" in the store instead of "CLI Agent Provider
  (Codex)" — it is now findable under the name of the thing you are installing rather than under how it happens to
  be built. Nothing else moves: an installed copy keeps working and updates as usual, and sessions still start the
  same `codex` command line tool.

- changed: a project card is quieter. One button carries on with the project, sharing stays visible beside it, and
  everything else — open folder, edit, start with something changed, the project's own links — moved under a single
  `⋯`. A project that still needs an assistant picked now says "Pick how it runs" in an ordinary button instead of
  announcing itself in the same loud blue as Start, which read as something being broken.

- changed: plainer wording on the Projects page and in the Manage-projects window. "Shared via …" is now "From your
  team", "Not set up yet" is "Ready to add", and a shared project you have not added yet offers "Add to my
  projects…" rather than the "Finish setting up…" a half-configured local project also used. The page no longer
  claims everything is already set up while a card underneath says otherwise.

- changed: the Manage-projects window and the Projects page now draw a project the same way, from one shared
  building block — so wording and layout stay in step instead of drifting apart between the two screens.

- changed: the Assistant Profile's instruction box adds to the assistant's own instructions rather than replacing
  them. Typing "your name is Zyra" used to silently switch off everything else it knows about talking to you — that
  it answers in your language, that it is being listened to rather than read, that it never treats a spoken "yes" as
  permission. If you do want to write its instructions from scratch, there is now an advanced tick-box for it that
  spells out what goes.
- changed: Autopilot's per-step opening brief — resent in full to every fresh step session — dropped a sentence
  repeated verbatim between its execution mandate and its closing instruction, and two filler transitions, without
  touching the guidance that keeps lighter models from analysing a step instead of building it.

- changed: the GitHub pull-requests MCP tools no longer show up as a checkbox in the New-session checklist or the
  project editor. A session started in a git repository now gets them automatically, with nothing to tick; a
  session started somewhere else does not get them at all. The assistant always has them, wherever it is asked
  something from.

### Removed

- removed: the counts across the top of the Projects page (projects / worked on / sessions open). They sat in front
  of the projects you came for and answered no question that screen raises.

### Fixed

- fixed: closing a session left the "agent connected" bar standing on any diagram or whiteboard it was working
  with, for an agent that no longer existed. Worse, that stale connection held the surface: no other session could
  be connected to it, and there was no agent left to disconnect. Closing a session now releases what it held on a
  diagram or a whiteboard, the way it already did for a terminal pane.
- fixed: on Linux, reopening the cockpit maximized restored the maximized flag but not the actual window state —
  it looked like a normal window and the maximize button needed two clicks before it would fill the screen. The
  window now comes up genuinely maximized from the start.
- fixed: an image preview could not be dragged around once zoomed in, whether by scrolling with Ctrl held or by
  switching to 1:1 — zooming grew the picture but the window never noticed it had grown, so there was nothing to
  pan to. Dragging now moves the picture under the cursor, stops at its edges, and the pointer shows a hand while
  it's possible and a fist while you're actually dragging. Fit-to-window is unaffected: at its normal size it
  still shows no scrollbars and can't be dragged.
- fixed: local CI kept saying Docker or act was missing after you had just installed it, until you reopened the
  local-CI settings screen or restarted the cockpit. It now checks again the next time it needs to know, without
  needing either — a working answer is still remembered so nothing gets re-checked once it's found.
- fixed: scrolling a session at the Focus reading level was jerky and used far more memory than the same session at
  Developer — the tool steps a fold collapses were still being built as rows, invisibly, so the transcript kept
  around nine hidden rows in memory for every one you can see. They are no longer built at all: measured over 600
  rows, that is 8 live rows instead of 71, 30 MB instead of 121 MB, and a scroll that no longer drifts under the
  scrollbar. Nothing changes on screen; expanding a run still brings its steps back exactly where they were.
- fixed: launching a new TTY session, and closing the main window, could freeze the whole app for a few seconds —
  both were doing blocking work (an MCP token renewal, a settings write) directly on the UI thread. Both now run
  off it, so neither can stall the interface anymore.
- fixed: a closed session pane's memory (its whole rendered view, not just its data) could be kept alive forever —
  the pane stayed subscribed to its own session for events it never dropped on close. Closing a session now lets
  it, and everything it drew, actually be freed.
- fixed: a signed-in MCP server no longer refuses calls for a couple of minutes near the end of every access
  token's life. The cockpit renews a token while it still has a margin left, but the renewal itself only ran
  once the token was dead to the second — so in the window between the two, an ordinary tool call came back as
  "the cockpit could not renew its sign-in", twice in a row, and then worked again minutes later once the token
  had properly expired. Sessions writing results to a server like Depot could lose that write to it.
- fixed: a signed-in MCP server now rides out a token endpoint that is briefly unavailable. The cockpit starts
  renewing ten minutes before a token runs out and keeps serving calls from the one it holds while it tries, so a
  server restarting or having a slow minute no longer reaches an agent at all — only an outage lasting the whole
  ten minutes does. A session start is deliberately stricter: it holds its credential for hours, so it still
  refuses one that will not last, rather than starting and losing the server later on.
- fixed: a server that hands out short-lived access tokens is no longer renewed on every single call. Renewing
  early only makes sense while the server's own tokens outlive the head start; where they do not, the cockpit
  falls back to renewing just before a call needs it. The head start returns on its own if that server starts
  issuing longer tokens.
- fixed: the assistant, a project-less session and the profile checklists can now be offered a project-bound
  server (a Depot connection, say) at all — previously it was only ever offered to sessions on the specific
  project it was bound to, so the assistant (which has no project) could never see or mount it, no matter how
  it was configured.
- fixed: a project with a Depot connection (or any other project-bound server) now shows it as a row in the
  project editor's server checklist, ticked by default — it used to be invisible there no matter how the
  project was configured, so there was no way to see it, let alone turn it off for that project. Unticking it
  and saving now sticks: reopening the project, or starting a session on it, keeps it off, while a project that
  is never resaved keeps mounting it exactly as before.

- fixed: once memory usage grew past a safety ceiling meant to skip a background compact under extreme load, the
  compactor stopped ever compacting again and repeated the same warning in the log several times a second,
  indefinitely. It now retries a compact periodically instead of giving up for good, and logs a single clear
  error — rather than an endless stream of warnings — if usage stays elevated.

- fixed: clicking the assistant button again while its chat window was already open, but minimized or sitting
  behind other windows, no longer left it there — it now comes to the front.

- fixed: the assistant no longer announces that an approval is waiting on your screen after that approval has
  already been handled, including when approvals are turned off altogether.

- fixed: the assistant no longer tells you a click is coming for starting/stopping a session, sending a message
  or a prompt into one, or exporting/importing its own memory, when you have switched that particular asking off.
  Each of those calls now also reports, after the fact, whether it actually asked, went through because you had
  switched it off, or went through because you had told it to remember your answer.

- fixed: a shared project's logo can now be changed by anyone with Editor access or better, instead of always
  showing as read-only. Picking a new logo (or removing it) now saves it to Depot too, so everyone bound to that
  project sees the same picture — a logo already in Depot also shows up automatically the moment you bind to that
  project, and sharing a project for the first time now takes its logo along.

- fixed: a project you shared to Depot now shows its "Shared" badge and "Stop sharing…" button right away on
  restart, instead of looking unshared until you open Manage projects. The badge now remembers the last known
  publish, so a slow, unreachable, or not-yet-signed-in connection no longer makes a genuinely shared project look
  local. Sharing the same project a second time no longer leaves a stale connection behind that made "Stop sharing"
  silently do nothing.

- fixed: the session header's usage indicator (context/5-hour/weekly) no longer drops a figure it already knew.
  A session that received an incomplete usage reading — before its first turn, right after a compaction, or
  simply because the reply arrived a beat late — used to have that missing figure blanked out instead of kept;
  it now keeps showing the last known value until a fresh one replaces it. The two requests behind the figures
  also now go out together instead of one after the other, and a session sitting idle gets a light 30-second
  catch-up so a late reply is not stuck showing nothing until the next turn.

- fixed: starting a terminal-route session with an opening message no longer sometimes leaves that message sitting
  typed but unsent, especially on a profile whose startup hooks take a few seconds. The message used to be handed
  to the terminal the instant its process existed, before the hosted CLI was actually reading input; now it waits
  until the CLI itself signals it is ready (falling back to a short fixed wait for one that never does), so the
  message always arrives as a submitted turn instead of text left in the composer.

- fixed: typing in the cockpit — the assistant's chat box most visibly — no longer stutters. The memory-reclaiming
  compact added recently decided purely on how large the managed heap was, so once a cockpit's ordinary working
  set stayed above that size it compacted again on every check: measured on a live instance, 133 pauses a minute of
  roughly a quarter-second each, freeing under a megabyte, which left the interface frozen more than half the time.
  A compact now waits until the heap has actually grown past what the previous one settled at, so it still catches
  a heap growing fast while it is cheap to compact, and stops repeating itself over memory that is genuinely in use.

- fixed: typing a file mention is no longer noticeably slower than typing anything else. Every keystroke inside an
  `@…` ranked the working directory twice over, and then threw away and rebuilt every row of the open suggestion
  list — measured at roughly 8.7 ms a keystroke against 1 ms for ordinary typing. It now ranks once and rewrites
  the list in place, leaving a row that has not changed alone: about 3.3 ms a keystroke on the same measurement.

- fixed: windows on macOS can be resized again. A recent change removed the border every window used to have and
  replaced the resizing it carried with the cockpit's own — which macOS supports in neither half, so every window
  there was stuck at the size it opened at. macOS keeps the platform's own resize border again; Windows and Linux
  are unaffected and keep the borderless look.

- fixed: the diagnostics report under Options → Debug scrolls sideways, so lines longer than the dialog is wide —
  paths, OS build strings — can be read instead of being cut off.

- fixed: the cockpit no longer lets resident memory climb into the gigabytes and stay there. On a workstation with
  plenty of free RAM, .NET only hands freed memory back to the operating system when it detects real memory
  pressure — which rarely happens here — so memory the garbage collector had already marked as dead kept being
  held onto (measured: resident memory reaching 10.3 GB, with only 3.5 GB of it actually live; separately measured
  climbing to 6.5 GB within about three hours of normal use). The cockpit now asks the runtime to conserve memory
  more aggressively, and checks its own memory use roughly five times a second — a check cheap enough not to
  matter — reclaiming memory the moment there is enough of it worth reclaiming, before it ever grows large enough
  for that to cause a noticeable pause. An earlier version of this checked far less often and could pause the whole
  app for minutes on a heap that had been allowed to grow unchecked; catching it early avoids that entirely.
- fixed: the "While you're talking" heading on the Assistant voice settings page no longer shows with nothing
  underneath it. Its rows were tied to push-to-talk dictation being on, a toggle that lives on the Transcribe page,
  so an operator with the assistant enabled but dictation off saw an empty heading; the heading and its rows now
  show and hide together, correctly gated on the assistant being enabled.
- fixed: a prompt over 62 characters — sent by the operator, a voice transcript, a scheduled resume, or a spawned
  session's opening message — could type into the running `claude` session but never submit, leaving it sitting in
  the composer looking sent. The CLI treats any stdin chunk of 64 bytes or more as a paste, so the Enter riding
  along inside that same write landed as a literal newline instead of registering as a key. The text now goes
  through the terminal's own paste mechanism (the same one already used for pasting a screenshot's path), with
  Enter written on its own right after.
- fixed: making a backup (or restoring one) no longer freezes the cockpit for as long as the archive takes to
  build or unpack. The window stays responsive — draggable, other tabs and sessions usable — while a backup with a
  realistic amount of stored data runs in the background.
- fixed: the "Share…" button for a project that was never actually published no longer opens the "Stop sharing?"
  confirmation instead of the publish flow. A project whose memory connection happens to start with the same prefix
  as a shared source (without ever having gone through Share) now correctly shows "Share…" and opens that flow when
  clicked, matching what the projects list already showed for it.
- fixed: the floating voice pill no longer shows "Reading aloud"/"Preparing" while the assistant reads out its own
  reply. That state already appeared on the assistant's own indicator chip, so the pill said the same thing twice —
  it now stays hidden for the assistant specifically, while read-aloud started from an ordinary session (F9 or the
  read-aloud button) still shows on the pill exactly as before.
- fixed: a link in your own chat message is now clickable, opening in your default browser like a link in the
  assistant's reply already did. It used to just sit there as plain text — your own bubble never had link detection
  at all, only the assistant's replies did.
- fixed: "Install on next start" now really waits for your next start. It used to launch the updater there and then,
  which gave your running cockpit sixty seconds before the updater stopped waiting and killed it — no warning, no
  message, the window simply gone, and on Windows sometimes no executable left for the Start-menu or taskbar shortcut
  to point at. The download now sits untouched until you next open the cockpit, which applies it before the window
  comes up. If the request cannot be saved you are told so instead of being promised an update that will not happen.
- fixed: the auth-expiry bar no longer flashes back after you've just signed in again through it. Signing in fed the
  bar's own status straight away, but the login gate behind it kept answering "logged out" from a reading taken
  before the sign-in, so the bar reappeared for a moment on the next check before correcting itself. A successful
  sign-in now updates that same reading immediately, so the bar stays gone.
- fixed: a proactive sign-in ("your login is about to expire") no longer loses the "open this link" button before you
  get a chance to click it. The button disappeared the moment the CLI printed its next line, even though the link
  itself was still what the sign-in needed — it now stays up for the whole attempt, and clicking it now also leaves a
  visible "Opened in your browser." note rather than only a hover tooltip.
- fixed: the placeholder text in the "paste the code here" field of an in-app sign-in was sitting off-centre instead
  of lining up with the field and the Submit button beside it.
- fixed: a session on a project whose memory lives in a plugin — a Depot project, say — now starts with that plugin's
  MCP server ticked, so it can actually reach the project knowledge the project points at. The server was offered to
  such a session but arrived unticked, and because the project editor's server checklist is the same for every project
  it had no row there either, so there was no way to switch it on other than per session, every session.
- fixed: "Move to workspace" in a session's right-click menu now actually opens its submenu and moves the session.
  It used to do nothing on click, with no submenu and no error. With only one Sessions workspace it now shows as
  disabled instead of silently doing nothing.
- fixed: the voice assistant no longer forgets the conversation when its context fills up. It used to start over from
  scratch at that point — everything you had said to it was gone, and all that carried across was its standing
  instruction, its memory file and whatever note it last wrote itself. On a provider that can summarise its own
  conversation (Claude), it now asks for exactly that instead, and carries on in the same conversation with the
  transcript intact. Starting over stays as the fallback: for a provider with no such mechanism, and for the case
  where summarising did not free enough room.
- fixed: a newly started session's usage pill no longer stays empty until its first turn finishes. Asking for the
  figures as the session starts was scoped to reopened sessions, on the assumption a fresh one has nothing to report
  yet — it does: the allowances are account-wide and the context window is in use from the system prompt onwards. A
  session you start and then leave working for half an hour now shows its pill from the outset instead of nothing.
- fixed: a resumed session's usage pill no longer sits empty until you send it a fresh message. The header only ever
  pulled the context/allowance figures at the end of a turn, so a reopened session — which already has real figures
  the moment it reconnects — showed nothing at all until you actually prompted it, indistinguishable from a provider
  that does not report usage. It now asks for those figures once as it reconnects, so the pill reflects the resumed
  conversation right away.
- fixed: dictation that produces nothing now says so instead of leaving you looking at a cockpit where nothing
  happened. Hold the key, talk, let go, and if the transcription failed or no speech was heard, the floating voice pill
  says which for a few seconds and then goes away on its own — where before it simply vanished the moment the answer
  came back empty, whichever of the two ways that happened. The same is true whichever key route you use: the in-window
  key had no way to report anything at all, so a first dictation that spent minutes downloading its speech model showed
  nothing while it did, and neither did one that failed at the end of it. Releasing the key without having started a
  recording — voice switched off for that session — no longer tries to end a hold that never began.
- fixed: a worktree is no longer emptied out from under the agent working in it. The periodic cleanup asks which
  sessions are alive and clears up the worktrees of the ones that are not — but it asked only the session grid, and a
  worktree the voice assistant made, or one belonging to a delegated task that runs without a pane, is owned by
  something the grid has never listed. Every one of those read as abandoned on every quarter-hour sweep, so a worktree
  with nothing uncommitted in it was handed back to git while an agent was still working there: the folder emptied, and
  its branch deleted if the work had already landed on the main branch. Uncommitted work was kept — that part of the
  rule always held — but committed and pushed work vanished from disk with no warning and nothing in the log naming a
  removal, because none was asked for.
- fixed: an agent could remove a worktree the voice assistant was actively working in by asking a different session to
  clean it up. Asking to remove a worktree checks whether its owner is still running before letting a session other
  than that owner take it — but the check asked the session grid, which never lists the voice assistant, so its
  worktrees always read as ownerless and any session's cleanup request could take them regardless of whether the
  assistant was still using it.
- fixed: a session running the Claude terminal no longer sits on "Idle" while it is plainly working. The cockpit
  worked out which conversation file such a session was writing by taking whichever one appeared on disk after the
  launch — and every other Claude on the machine writes one too, several of which are written once and never again.
  Pick one of those and the session goes quiet for the rest of its life: nothing arrives, so nothing ever corrects
  the status, and the dot stays on the value it had before it started. The session now says which file is its own
  and the cockpit reads that one, including after a `/clear` starts a fresh conversation in the same pane.
- fixed: the voice assistant can read the transcript of a session running in a terminal. It could only ever read the
  headless kind, so asking about any other session got "no AI session is running on that pane" — for a pane it had
  just listed as live, with a status line of its own. Two answers that cannot both be true, and no way to tell from
  the outside which one was wrong. A shell pane, which has no agent behind it, still answers that it has nothing.
- fixed: a local CI run that falls over before your code is reached no longer reports itself as a failed build. When
  the container engine or the network cannot hand over one of the actions a job sets itself up with, every job on the
  machine goes red in seconds without compiling a line — and "build failed" sends you looking through a change that
  was never built. Such a run now comes back as one that reached no verdict, says so in a sentence, and brings the
  engine's own message along. A step of your own that fails is still a plain failure.
- fixed: a keyboard shortcut you set to a combination another action already uses now actually fires. Nothing
  stopped two actions holding the same keys, and the one that ran was decided by where it happened to sit in the
  list — so the shortcut you had just set did nothing, with no sign anywhere that it had lost. A combination now
  belongs to one action: assign it somewhere else and the row that held it before gives it up, in front of you.
- fixed: warming up the speech model on a key press no longer costs you the wait it was meant to save. Two presses
  in quick succession, or a short sentence whose release arrived while the model was still loading, made the second
  one throw away the first and start the load again — so a cold start landed exactly where it hurts, after you had
  stopped speaking. A press also counts as using the transcriber now, so the housekeeping that unloads an idle one
  cannot reclaim the model you just warmed. The cockpit
  swallowed the click itself but not the release that belongs to it, and the terminal forwards a release to the
  running program whether or not it saw the press — so the agent in the terminal received a stray click over the
  same link and opened it a second time, on top of the tab the cockpit had already opened.
- fixed: "Create backup…" no longer fails with "the process cannot access the file … because it is being used by
  another process". The backup is built as a temporary file and then moved to the place you picked, and on Windows
  that move happened the instant the archive was closed — the same instant a virus scanner opens a newly written
  .zip to look inside it. The bigger the backup, the longer that scan, and the more reliably the move lost the
  race. It now waits for the file to be released instead of giving up on it. If something really is holding a file
  after several seconds, the message says which one and what to do about it, rather than naming an internal
  temporary file you have never seen.
- fixed: a long reply from a headless Claude session no longer eats the machine's memory. With a session streaming,
  the cockpit's memory use climbed by tens of megabytes a second — one report reached 25 GB and was about a minute
  from taking the machine down — and on Windows the window froze for seconds at a time. The reply's text was redrawn
  from scratch on every fragment that arrived, so the longer the answer got the more work each new fragment caused,
  and it kept accelerating instead of settling. Replies now repaint at a steady rate while they stream, the way
  terminal sessions already did, and each repaint only redraws the part of the reply that actually changed instead
  of the whole thing — so a long answer costs no more per fragment than a short one. This also silences a flood of
  internal warnings — thousands a second — that a session pane was writing to the system log the whole time.
- fixed: a headless Claude session now keeps following the newest message while it streams. Scrolling up left the
  view where you put it but never resumed on its own once you scrolled back down — the jump-to-newest button had to
  be clicked, and sometimes the view was pulled back down while you were still reading. The newest message also kept
  ending up partly hidden behind the composer. All three came from the same place: the transcript only keeps the
  messages you can see in memory and estimated the length of the rest, and the bottom of that estimate is a point
  the view can never actually reach. It now follows the last message itself rather than a computed position.
- fixed: a headless Claude session now shows the five-hour and weekly allowances in its usage pill, the same as a
  terminal session. It could only ever show the context window: the figures a terminal session reads out of Claude's
  status line have no equivalent for a headless one, and the usage events it does receive name the window but leave
  out how full it is until you are nearly at the limit. Cockpit now asks Claude for its own usage summary — which it
  answers locally, costing nothing and no tokens — and reads the figures from that. A reading older than fifteen
  minutes is dropped rather than shown, so the bar is never a stale number wearing a current face.
- fixed: a ticked usage window that no figure has arrived for now says so in the usage detail, instead of leaving the
  setting looking broken. The pill itself still stays empty — a window nobody reported is not "0% used".
- fixed: Ctrl+double-clicking a link in a terminal session opened the page twice.
- fixed: an MCP server that refuses a single call no longer reports your sign-in as expired. The cockpit renews the
  credential and sends the call once more; if that is refused too, it used to tell you the sign-in had run out and to
  authorize again from Settings — advice that cannot be right, because the token it just tried was issued seconds
  earlier. In practice the next call went through untouched, but a session reading "sign in again" stops and waits for
  something nobody needs to do. It now says the sign-in could not be confirmed and that sending the request again is
  the thing to try. A sign-in with nothing left to renew from is still reported as expired, because there it is.
- fixed: a worktree the voice assistant made for itself no longer stays "in use" forever once a session actually
  starts in it. The assistant is always shown as present, so handing such a worktree to the session running in it
  used to be refused the same way handing a live session's own worktree to someone else is — the folder just sat
  claimed by the assistant, unremovable and never cleaned up, however long ago the session it was made for had
  finished. It now changes hands the moment that session starts, so closing the session cleans the worktree up like
  any other one.
- fixed: the cockpit window (and every dialog, and the assistant's pop-out chat) no longer shows a thin margin
  around itself while not maximized. It came from the platform's own resize border, kept for edge/corner dragging
  but visible as an unwanted frame around the whole window; every window that used to have it now draws no
  decorations of its own at all and gets its resize edges and corners back through its own hit-testing instead.
  Maximized windows already looked right and are unchanged.

### Added

- added: a Claude session that runs headless (rather than as a terminal pane) can clear its context. A terminal
  session has `/clear`; a headless one had no way to reach it, so a session that filled up could only be closed and
  started again — which also cost you its name and its place in the workspace. "Clear context" in a session's
  right-click menu restarts that same pane on a new conversation: same name, same place, same profile, same folder
  and the same MCP servers, with an agent that remembers nothing from before. The transcript is kept, with a line
  across it marking where the agent's memory stops, and the context and token figures in the header start over
  rather than describing a conversation that is no longer running. It asks first, because it cannot be undone —
  and says that from there on the pane is a new conversation with a new id. Nothing is deleted: the conversation
  so far stays on disk and can still be resumed under its own id. Terminal sessions do not offer it; there you
  type `/clear`.
- added: a Claude session that runs headless (rather than as a terminal pane) now shows the usage pill in its header
  too — how full the context window is, plus the rolling five-hour and weekly allowances. Those figures used to
  appear only for terminal sessions, because they were read from Claude's status line, which a headless session
  never runs; they are now taken from the session's own output instead. They are the same numbers a terminal session
  shows, not an approximation. A window Claude does not report simply stays off the pill, so nothing ever reads as
  "0% used" when it really means "not reported".
- added: the Managed worktrees dialog can release a worktree from a session that only ever showed a restore offer
  and never actually started. A pane returning from a crash with nothing more than "resume or start fresh" used to
  hold its worktree indefinitely — no timeout, Remove and Reattach both greyed out until you started or closed that
  pane by hand. "Release" detaches the worktree from that offer (discarding it) without touching any files; Remove
  and Reattach become available right after, the same as for any other worktree a session has let go of.
- added: voice now leaves a trace you can read back. A dictation records how much audio it was, which backend ran
  it, whether the worker had to start up first and how long the transcription took; reading aloud records how long
  the model took to load once, and per turn how many sentences were spoken, in how long, and whether it was cut
  short. Until now "dictation feels slow" could not be answered with anything but an impression — the load that a
  cold start costs after an idle stretch is now visible as a number.

- added: the YouTrack dialog's status filter now lists every stage the project actually has, instead of only the ones
  that happened to appear in the first hundred issues it loaded. Picking a status also searches the whole project
  rather than filtering the loaded page, so a ticket that never made it into that page is still found. Stages that
  mean "finished" are left out, because the dialog only ever lists open work and offering one would always come back
  empty.
- added: searching in the YouTrack dialog reaches past the loaded page. When the list is capped, typing a search and
  pressing Enter (or clicking away) asks the server instead of filtering what is already on screen — so a ticket
  beyond the first hundred is findable rather than apparently missing.
- added: both the YouTrack and the GitHub Issues dialog now say when the list they show is capped, so "nothing found"
  cannot quietly mean "nothing found in the first hundred".
- added: the GitHub Issues dialog has a label filter, filled from the labels the repositories actually define rather
  than the labels that happen to appear in the loaded issues, and filtering by one searches all open issues instead
  of narrowing an already shortened list.
- added: the prompt-template and branch-name settings now say what each placeholder produces and show an example,
  in YouTrack, GitHub Issues, GitHub Pull Requests and Autopilot. The names were listed before; what they stand for
  was not — and two of them look alike and behave nothing alike.
- added: the open pull-request list keeps refreshing in the background, whether or not you are looking at it, and a
  view now draws the last known list immediately instead of waiting for a fetch. The list survives a restart, marked
  as older until the fresh one arrives.
- added: a plugin's left-menu button can carry a live counter, updated after registration without re-registering.
- added: Autopilot can now be started on an epic (an issue with subtasks), not just on a single issue. It reads the
  "depends on" order between the subtasks, picks the next one that's actually ready to work and not already merged,
  and runs the existing single-issue pipeline on just that one — stopping at a merge-ready PR exactly like before.
  You still merge every step yourself; the next subtask only opens once the previous one is actually on `main`. A
  subtask that isn't ready yet pauses the chain with a comment on the epic explaining which one and why, and
  progress is posted to the epic as each subtask settles, so you can follow the whole chain without opening every
  subtask.
- added: the Depot plugin now has a settings screen — connect one or more Depot instances by name and URL, with no
  auth fields to fill in: Depot has a single sign-in path, so each connection is handed to the cockpit's own MCP
  sign-in flow and the plugin never sees or stores a token. Renaming or removing a connection cleans up its old MCP
  registration so a stale entry never lingers, and every connection shows whether it's signed in right there in the
  row, with a Sign in button that opens the browser only when you click it.
- added: each Depot connection now offers its own memory source in the project editor's picker, so "Depot project —
  Wispslate" and "Depot project — Synvolution" show up as distinct choices instead of one shared "Depot project"
  entry that couldn't say which instance it meant. Adding, renaming or removing a connection takes effect
  immediately in the picker, no restart needed. Your first connection keeps working exactly as before under its
  existing project link.
- added: the project editor's "Choose…" button next to a Depot memory row now opens a picker of your Depot
  projects by name, instead of staying disabled and asking you to type a slug you can't see anywhere. Not signed in
  yet? One "Sign in" button, not an empty list. Couldn't reach Depot? It says so. Each entry also now says whether
  it's a Depot project or a Depot brain, so the two are no longer indistinguishable by name alone.
- added: a Memory row pointed at Depot now confirms the project you typed actually exists, the same way a broken
  file path is already flagged under a Reference row. Type a Depot project slug and, a moment later, you'll see a
  green confirmation naming what was found (with its kind), a red "could not be found" (also shown for one you
  don't have access to — Depot can't yet tell the two apart), an amber "not signed in" only when that's actually
  true, or a separate amber message when the check itself couldn't complete — network trouble, say — so you're
  never told to sign in again when you already are. Nothing is shown while the field is empty or while you're still
  typing.
- changed: a session on a project linked to a Depot connection is now offered only that connection's MCP server,
  not every configured Depot instance — and a project with no Depot connection gets none at all. It shows up
  ticked in the New-session checklist like any other plugin-offered server, so you still have the last word on
  whether it's used.
- added: an incompatible plugin now says so before you install it, not after. The plugin store's browse card shows
  a red "Incompatible" badge with the reason — a contract version it was built for, or a cockpit version it needs —
  and its Install/Update button is disabled; nothing is hidden from the catalogue, but a click that would only fail
  is. The host now also refuses the install itself when a plugin needs a newer cockpit, rather than letting it
  install and only refusing it the next time the cockpit starts.
- added: a project can now keep more than one memory location, plus standing instructions and reference material,
  each as its own row in the project editor — "Memory, instructions and reference" replaces the single Memory field.
  Add as many rows as you like, pick what each one is for, name it, and say whether a starting session is told
  about it ("Tell sessions" defaults on here, unlike the notes above it, because a memory or instructions row exists
  specifically to be handed to a session). Picking a file or folder from inside the project's own folder stores it
  relative to that folder, so the project definition still makes sense on a machine that has it checked out
  somewhere else; point it outside that folder and the row says plainly that the path is specific to this machine.
  A row whose reference cannot be found is shown as broken right there in the editor, rather than only failing
  silently when a session goes looking for it. Existing projects open with their memory location already in the
  list, in the same "Memory" role it always was. An instructions row can also be sent along in full rather than
  merely pointed at: tick "Send along" and the file's contents travel with the session, quoted and credited to where
  they came from, so a session obeys the conventions file instead of being told a path it may never open. Off unless
  you tick it, on instructions rows only — the cockpit never decides for itself that a file is safe to hand over,
  because a rule that judges that will eventually judge it wrong. Ticking it is a request rather than a promise:
  the contents still have to fit within what one project may contribute to a session's opening prompt, and the
  session is always told which of the two it actually got — the file, or only its location. A file too large, gone
  missing, or slow to read is reported as such instead of quietly arriving empty.
- added: terminal (TTY) sessions now show up in the usage history alongside SDK sessions — their token counts land
  in the same trail as every turn completes, so a session run straight in the terminal is no longer invisible to
  usage tracking. No cost figure is recorded for these, since the CLI's own transcript does not report one and the
  cockpit does not estimate one from tokens.
- added: an autonomous run now hands its reviewer proof instead of sending it off to look. When a step finishes, the
  cockpit asks git itself what changed in the run's worktree since that step started, and gives the reviewing session
  that account to judge the acceptance against — where before it was told to distrust the step's summary and go read
  the files, every single time. The step doing the work neither writes that account nor can alter it, which is the
  whole point: the side being checked no longer supplies the evidence it is checked on. It arrives fenced off and
  labelled as data, so a line sitting inside a diff cannot be read as an instruction to the reviewer. Alongside it the
  cockpit raises its own flags — a step reporting work while the worktree is unchanged, tests reported passing when
  nothing test-shaped was touched, a step already sent back once, a step whose earlier attempt ended without a verdict
  — and the reviewer is told to go and read the files whenever one of them fires. **Where there is nothing to observe,
  nothing changes:** a run in a plain folder with no repository, or a review gate whose deliverable is a judgement
  rather than a change, keeps the full inspection exactly as it was. The cheaper route is offered only where the
  cockpit can genuinely see what happened, and it says so rather than quietly settling for a summary. Tests still run
  where they always ran — there is no test run added per step.
- added: a Claude SDK session's sub-agents (the Agent/Task tool) are no longer a black box — their own tool calls,
  text and thinking now nest under the parent Task row instead of vanishing until the final result. Collapsed by
  default (a "N sub-agent events" line you expand), since a sub-agent can be chatty and that verbosity is not
  something you want dropped on you by default. A sub-agent's own narration never reaches read-aloud — only the
  session's own reply does. Requires a recent enough `claude` CLI to forward the extra detail; an older one simply
  starts the session without it, same as before.
- added: the update banner and the Options → Updates tab can now download and install a new build for you, on a
  copy the installer set up (a Windows install, or a Linux AppImage) — "Update now" downloads with a progress bar,
  confirms before restarting (naming any sessions still running, so nothing is cut off unannounced), and restarts
  straight into the new version; "Install on next start" downloads the same build but applies it quietly the next
  time you close the cockpit, so a running session is never interrupted. A copy that wasn't installed by the
  updater — a checkout, a tarball, a distribution's own package — keeps the plain "Open the release" link it always
  had; nothing is ever applied without an explicit click.
- added: the YouTrack plugin's "attach message images to an issue" tool can now attach an image file directly by
  path, not only images sent with the current message — so a screenshot pasted straight into a terminal pane, or
  an image an agent produced itself, can be attached even though it never rode along on a message. The path must
  point inside the terminal's own paste folder or the session's working directory, and the file must genuinely be
  an image (checked by its content, not by its name) — anything else is refused.
- added: an autonomous run now has a spending ceiling it cannot talk its way past. A session provider can state what
  its own models cost, cheapest first — the Claude provider now does, and any other provider can — and the planner is
  held to that ranking: unless you have set the cost strategy to quality-first, a step that is not a review gate has
  to run on the cheaper end of what its profile offers, and a plan that ignores it comes straight back to the planner
  naming the models that step may use instead. Review gates keep the full range, because a missed finding costs more
  than the tokens it would have saved. Prices are the provider's own **estimate** and are labelled as such wherever
  they appear: where a provider has no priced feed to read, the figures are compiled into it and can quietly go out of
  date — read them as proportions between models, never as a quote. What a session actually
  cost still comes from the provider itself, exactly as before. If you would rather the planner kept its free hand,
  set the cost strategy to quality-first and no ceiling applies.
- added: run history now shows which profile and model actually ran each step. While a run is live that sits on the
  step as a chip and vanishes when the run settles; now it survives, so you can open a finished run and see where its
  money went instead of inferring it from the plan you approved.
- added: your sessions come back after a crash. A cockpit that closed with agent sessions open — whether you
  closed it or it went down under you — starts again with those panes where you left them, on the right desk,
  under the right profile, in the right folder and worktree, each one carrying an offer to pick its conversation
  back up. **Nothing starts by itself.** A pane comes back idle and says so, with three buttons: resume the
  conversation, start a fresh one in the same place, or close the pane. That is deliberate — half a dozen agents
  quietly resuming the moment you open the cockpit would burn through tokens before you had looked at the screen,
  and would redo work you may already have merged. A restore is offered, never performed.
  When an earlier conversation cannot be picked up, the pane says which of the reasons it is instead of quietly
  starting something else: the provider keeps no conversation you can return to, the profile it ran under has
  been renamed or removed, its worktree is gone, or the provider was asked and no longer has that conversation —
  in which case it shows you what the provider actually said. A pane that fails to resume stays on screen with
  the reason instead of vanishing, which is what it used to do. Terminal panes are not restored yet.
- added: the cockpit now keeps a note of what each session pane was doing — its profile, its conversation, the
  folder and worktree it ran in, the permission mode it was on — in a `session-state.jsonl` next to your
  `cockpit.json`. Nothing reads it back yet, so nothing looks different; this is the record that makes bringing a
  session back after a crash possible at all. It is written the instant something changes, never on the way out:
  a note that is only saved when the cockpit closes cleanly is precisely the note that a crash never gets to
  write, and a crash is the whole reason it exists. It is a plain text file, one line per change, and a line that
  gets cut in half by a crash is skipped on the way back in rather than taking the rest of the file with it. On
  startup the log folds down to one line per pane so it does not grow forever. It drops nothing while doing so —
  panes themselves are not remembered across a restart yet, so there is no honest way to tell a pane that is gone
  from one the cockpit simply has not rebuilt, and guessing there would throw away the state this is for.
- added: a provider can now tell the cockpit which conversation a session is actually running under. On its own
  this changes nothing you can see — nothing is stored and nothing is reopened yet — but it closes the gap that
  made bringing a session back impossible: the cockpit could always ask a provider to pick up a named
  conversation, and had no way to learn that name in the first place unless you went and picked one out of the
  conversation search by hand. It works the same whether the cockpit drives the provider itself or the provider
  is a command-line agent running in a terminal, where the conversation has to be recognised rather than
  announced. A provider that has nothing you could return to now says so plainly instead of handing over an id
  that would fail the moment you used it — Gemini and GitHub Models keep a session's history only for as long as
  it is running, and admit it. On a terminal session the cockpit reports the conversation once, at startup, and
  stays quiet when it cannot tell two sessions' conversations apart: several agents can share one provider
  directory, and a confident guess there would be the wrong conversation attached to the wrong tab. Plugin
  authors: `IPluginSessionDriver.Conversation` falls back to the `SessionId` you already report, so a provider
  that is already built needs no change; a terminal provider receives a `ReportConversationId` callback on its
  launch context.
- added: the Local CI plugin now actually runs a workflow job, where it previously only told you whether it could.
  From a session's header you get the list of jobs in that project's `.github/workflows` — each with a Run button or
  the concrete reason it cannot run on this machine — and the one you pick runs in a container on your own Docker,
  against the checkout that session is working in, with the log filling while it happens and a Stop that leaves no
  container behind. The package cache and the .NET SDK live in volumes that survive between runs, which is what makes
  the second run worth doing: on this repository's own plugin job, 237 seconds cold against 131 warm. One run at a
  time, and the container gets half the machine's cores, because the machine it runs on is the one you are working on.

  A job runs whole or not at all. What the plugin will not run whole — a matrix, a runner that is not Linux, a job
  exchanging artifacts with another — it refuses with the reason instead of running the parts it understands, because
  a result that quietly skipped steps is more dangerous than no result: you would trust it. And nothing it reports
  ever says CI is green. act's own documentation warns that its images differ from GitHub's, so a pass here predicts
  the pull-request check rather than replacing it, and the wording says so.

- added: a session can run those checks on its own project and read the verdict back, so an agent can see whether its
  work stands up before it pushes. It cannot ask for a run anywhere else: the project is the calling session's, taken
  from the cockpit rather than from anything the agent supplies, and there is no path to pass. Every run asks you
  first, showing the exact command that will run — and on a failure the answer carries the tail of the log where the
  failing test is, not the whole of it. The last local run shows in that session's header.

- added: a project can be set to hold back its pull requests until a local run has passed on the commit that is
  checked out. Off everywhere until you turn it on, per checkout. A run that failed, never happened, could not happen
  because Docker was not there, or passed on an earlier commit all count as "not run" — never as a pass, which is the
  failure this kind of guard usually has. You can still open the pull request: the cockpit asks, shows the reason, and
  records your answer in the consent trail. Both places that open one — the workflow step and an Autopilot run at
  merge-ready — ask before they do, and an Autopilot run held back still pushes its branch and says why no pull
  request followed.

- added: an agent session sharing a tab with others can now agree to be woken, and a neighbour with something that
  cannot wait can ask for it. Waking is off for every session until that session turns it on for itself, and nothing
  a sender does can override that — the agreement is the permission. When it is on, a message a neighbour marks
  urgent starts a turn on that session instead of waiting for one, which is what makes "leave that branch alone"
  arrive in time rather than after the damage. Whether a session has agreed shows on its row when an agent lists who
  else is on the tab, so a sender can tell beforehand whether urgent means anything for that addressee.

  A wake never interrupts. A session that is working, or whose sub-agents are still running, is left alone and the
  message simply waits. A session with a permission question open in front of you is left alone too: nothing an agent
  calls urgent comes ahead of a decision you are standing at. The question is still there afterwards, and still
  answerable. Neither can a wake cross tabs — the cockpit re-checks that the two sessions still share one tab at the
  moment of waking, not just when the message was sent.

  A woken session is told plainly what happened: the turn opens with a block naming the session that caused it and
  saying that the cockpit started this turn, that you did not type it, and that being called urgent is the sender's
  opinion and not permission for anything. Every wake, and every wake that was refused with the reason it was
  refused, goes on the same trail the messages themselves are recorded on — a wake spends a turn you are paying for
  without you having asked, so it leaves a mark either way.

- added: the Plugin manager now tells you, per plugin, whether it actually loaded, its last error, and whether
  its MCP server contribution is still standing — three separate facts instead of one vague status line. A
  contribution that fails after a plugin has already started (its MCP server registration, say) is caught and
  attributed to that plugin instead of vanishing on a background task, and it no longer gets reported as "failed
  to load" — that wording is now reserved for a plugin that never actually started. The Plugin manager and the
  startup banner read the same underlying record, so the two can no longer tell a different story about the same
  plugin.
- added: a message from another agent now reaches a session on its own, instead of sitting there until that session
  happens to go and look. Whenever the session next takes a turn — because you typed something, or because a scheduled
  resume woke it — what is waiting for it rides out with that turn, a few messages at a time, in a block that says
  plainly that it came from another agent and not from you, and names the session it came from. Your own transcript
  says so too, next to what you typed, so an answer never arrives without a visible reason for it. A message rides on
  a turn that was going to happen anyway — the one thing that can start one is described further down, and only for a
  session that asked to be reachable that way.

  This works for the sessions the cockpit composes turns for. A session that is a command-line agent running inside a
  terminal cannot have it, and that is a real limit rather than an oversight: there the cockpit writes keystrokes and
  the program on the other side decides when a turn begins, so text nobody typed must never carry the Enter that would
  send it. Rather than leave that difference to be discovered, the roster now says per session which of the two it is,
  and so does the reply when one agent messages another — so a sender can tell "waiting to be collected" apart from
  "will be seen", instead of reading "delivered" and waiting for an answer that was never coming.

  At most five messages ride along on any one turn, and no more than about twelve thousand characters of them — both
  well under what a session gets when it asks for its own mail. This is text arriving on a turn you started and are
  paying for, so neither a backlog nor one very long message can bury what you actually typed; the character limit is
  counted on the text as it is really sent, since a message can take up several times its own length once it is marked
  up. The rest stay waiting, and the block says how many there are. A session with nothing waiting adds nothing
  whatsoever to its turns. And a message counts as read only once the turn carrying it has really gone out — if that
  send fails it goes back to waiting, rather than vanishing with its sender having been told it arrived.

- added: a fan-out workspace — one task, several agents working on it at once. You type the task, set up two to five
  arms (each an agent profile and, if you want, the angle that arm should take) and press Start. Every arm runs as its
  own session in its own git worktree, tiled side by side so you can watch them diverge. Vary the profile to put
  different providers on the same brief; vary the angle to get different takes out of one provider. It is the same run
  either way — the arms differ only in which field you filled in.

  The separate worktrees are what make the takes comparable afterwards: no two arms touch the same checkout, so none
  of them can spoil another's work. Closing the workspace ends every session it started, and those sessions never
  appear in the ordinary session grid — they live only on the fan-out's tiles. Comparing the arms side by side,
  picking a winner and cleaning up the ones you did not take is not here yet: for now a run is something you read and
  act on yourself.

- added: a project's memory can now point somewhere other than a folder. A plugin that keeps its own store of
  project knowledge can offer itself in the project editor's Memory row, next to "Folder" — pick it and the box asks
  for an identifier instead of a path, "Choose…" steps aside, and a session started on that project is told in
  plain language where its memory is and how to reach it, instead of just being handed a bare reference to make
  sense of on its own. A project pointing at a source whose plugin is not installed keeps its reference untouched;
  saving it does not lose or garble what it already pointed at.

- fixed: a delegated task that fails now tells you why. One failure finishes a task twice — first the refusal that
  knows the reason, then the turn's own ending, which reports failure without a reason of its own — and the second
  was overwriting the first, so every failed delegation came back with an empty error however plainly the provider
  had explained itself. A task that goes on to answer on a later turn still clears the failure it recovered from.

- fixed: a build published as a folder rather than a single file now carries the example workspace and Autopilot with
  it. Both were copied next to the executable but never into a publish, so that route handed over a cockpit missing
  two of the plugins it ships with — the single-file build was unaffected, which is why it went unnoticed.

- added: a Local CI plugin that answers, honestly, whether this machine could run your GitHub workflow jobs before
  anything tries. Its settings page reports Docker in three states rather than two — not installed, installed but the
  engine is not answering, and ready — because "Docker Desktop is not running" is the usual one and what you do about
  it is nothing like what you do about a missing install. It also checks the engine runs Linux containers, since a
  Windows-container engine is perfectly healthy and still cannot run a workflow image, and whether the act runtime is
  on PATH, naming the command to install it rather than failing at the first run. The cockpit does not ship act: it is
  a per-platform binary of tens of megabytes that is released far more often than the cockpit, so a bundled copy would
  be out of date between releases.

  It also reads the project's workflows and says, per job, either that it can run locally or the concrete reason it
  cannot — it uses a matrix, it needs a macos-latest runner, it exchanges artifacts with another job, it uses an action
  that only means something on GitHub. Only `actions/checkout` and `actions/setup-dotnet` are treated as free, because
  the working tree already is the checkout and the SDK is in the image. Anything the check does not recognise makes a
  job unrunnable rather than being ignored: a job that runs half of itself and comes out green is worse than one that
  never ran. This release only tells you; nothing is executed yet.

- added: Autopilot's history now says how many runs in a row settled merge-ready without anything having to be put
  right — the one figure that says whether a run can be left alone, rather than how much work it did. It shows above the
  history list and again on the toast when a run settles, so it reaches you at the moment it changes instead of only in
  a panel you would have to go and open.

  The count is strict on purpose, because a lenient one flatters itself. A step the review sent back and a step that ran
  out of attempts each count as a correction; a run that ended blocked or stopped, or that reached the end without the
  pull request it promised, is never counted as clean at all. A question the run raised and you answered does not count
  against it — that is the run doing what it is meant to do, and it is counted separately. Neither does merging it
  yourself; that is the gate, not a repair.

  Some corrections cannot be seen from the inside. If you changed the work yourself before merging it, right-click the
  step in the history and say so — a classification you set stays marked as yours, so a number that was adjusted by hand
  never reads as one the run arrived at on its own. Cost, tokens and duration are deliberately not repeated here; they
  are already recorded per run, and measuring the same thing twice only produces two figures that drift apart.

  One thing the count cannot see from where it stands: a review finding an agent repairs inside its own step, and then
  passes, looks exactly like a step that never needed anything. The figure is therefore a floor, not a verdict — which
  is why it can be corrected by hand. Update the Autopilot plugin from the store to get it.

- added: agent sessions sharing a tab can now say what they are working on. An agent claims a worktree, a branch or a
  file, and the next agent that reaches for the same one is told it is taken, by which session, and for how long — so
  two agents on one working tree find that out before the first edit instead of when it fails to compile. What is
  claimed also shows on each session's row when an agent lists who else is on the tab.

  It signals, it does not lock. Nothing stops an agent from working on a claimed resource, and nothing needs cleaning
  up afterwards: a claim is only its holder's to release, and everything a session holds is dropped when that session
  closes — including whatever the agent never got round to releasing. Resources are matched exactly as written, so agents have to
  agree on the spelling — the same worktree written two ways is two claims. Claims stay inside one tab: a session on
  another tab neither sees them nor is blocked by them, which also means two agents on different tabs reaching for the
  same folder still do not see each other.

- added: a line between a session's transcript and the box you type in. The transcript scrolls under that edge and its
  bottom row is cut off mid-letter, and with the same background on both sides and nothing drawn in between, that cut
  row read as a bar running underneath the pulsing "Thinking…" indicator rather than as a message scrolled out of
  view. The line makes the edge an edge, so what is scrolled away looks scrolled away.

- added: starting a new session from a YouTrack issue or a GitHub issue now opens the dialog with the cockpit project
  that issue belongs to already selected. It uses the link you set in the project editor under "Where it is tracked" —
  the YouTrack project, or the repository — so a dialog that already knows which ticket it is for no longer asks you to
  name the project by hand every time. The project brings its folder, profile, worktree default and MCP servers along,
  exactly as picking it yourself would, and all of it stays editable until you press Start.

  Nothing is guessed. If no project claims that tracker project or repository, the picker opens on "No project" as it
  always did, and it does the same when two projects claim the same one: a preselection you would stop reading is worse
  than none at all. Update the YouTrack and GitHub Issues plugins from the store to get it.

- added: the product icons now exist as a square set that can actually be used as an app icon and a favicon. The two
  files that came out of the logo sheet were separate renders — different canvases, a W drawn at different
  proportions in each — so neither was square and the pair did not read as one mark in two colours. They now share
  one geometry down to the pixel: lay the blue one over the teal one and only the colour differs. Each comes as a
  1024 master, a ladder from 16 to 512, and a `.ico`, in `brand/`.

  Two blemishes left over from cutting the icons out of that sheet are gone with them: a thin line above the W and
  a loose speck off to the right, both of which you would have seen once the mark was drawn large.

  The icon on the cockpit's own window is unchanged — it is drawn separately, from the same mark, and still shows
  those two blemishes. Moving it onto this set is a step of its own.

- added: every release and nightly now carries an installer and a portable build that an in-app update will be able
  to read — `AI-Cockpit-win-stable-Setup.exe`, `AI-Cockpit-linux-nightly-Portable.zip` and so on, with the platform
  and the channel in the name. They sit next to the downloads that were already there, which keep working exactly as
  before; nothing updates itself yet, and which of the two sets is the one to keep is still to be decided. If you are
  installing fresh today, the existing files remain the ones to use.

  The Windows download is no longer a single self-extracting .exe internally: an updater replaces an application
  folder, and a self-extracting file has nothing for it to replace. The portable .exe on the release page is
  unchanged and still a single file.

- added: a session can now see the other agent sessions sharing its desk. Until now an agent had no way of knowing it
  was not alone: two of them would end up on the same working tree and only find out when an edit stopped compiling.
  A new `cockpit-agents` server answers who else is on the workspace — their name, the profile they run under and the
  status line they last set — so an agent can look before it touches something shared.

  It only ever answers about the desk you are on. There is no argument naming a session, deliberately: the cockpit
  works out which pane asked from the connection itself, so an agent cannot reach another workspace by naming one,
  and a request the cockpit cannot attribute to a session is refused rather than guessed at.

  A pane that is on the desk but has never called in is listed as such instead of being left out. The difference
  matters: a server that silently failed to reach a session would otherwise look exactly like an empty desk, and
  nothing about that looks wrong. What it cannot tell you is *why* it never called — it may simply not have looked
  yet, or the server may not be mounted for it — so it says that rather than picking a cause.

- added: agents on the same desk can now send each other a message. An agent can notify another session it can see,
  with a short label and a body, and collect what was sent to it — so "I have the parser, leave it alone" is
  something one session can actually say to another instead of the two of them finding out by colliding. A message
  never interrupts anyone and never starts a turn by itself; how it reaches the other session, and how you can tell
  which way it will, is described above. The sender is stamped by the cockpit from the connection the request came in on, so an agent cannot send
  as someone else, cannot send to a session on another desk, and cannot send to itself. What arrives is marked as
  what it is — a note from another agent, not an instruction from you — and every attempt, delivered or refused, is
  written to an append-only log next to your settings that nothing in the app can erase. A message is capped at 2000
  characters and stripped of the terminal escape codes that could otherwise repaint or overwrite what the cockpit
  printed around it, and no session hands over more than 25 messages at a time — so a chatty or hostile neighbour
  cannot spend a session's whole context window, or its memory, on mail it never asked for.

- added: you can see whether you are signed in to an MCP server, and sign in from the servers dialog instead of
  having to start a session first. Each server that uses a browser sign-in now says "signed in" or "sign-in needed"
  in the list, with a button for each, and one for withdrawing the access again — which removes the token from the
  one place it is kept. Reading the status never goes near the network: it answers from what is stored, because a
  status is drawn for every server in the list and opening a dialog should not become an event on somebody else's
  server.

- changed: signing in to an MCP server is offered once that server is saved, and while its name is the one it is
  saved under. A sign-in is filed under the server's name, so a server that is not in the list yet — or whose name
  you are in the middle of retyping — has no name for it to be filed under; the dialog says which of the two it is
  rather than leaving a button that does nothing useful. Save the server, then sign in.

- changed: a saved server hidden because the cockpit already runs one by that name now says so when you open the
  dialog, instead of quietly disappearing from your settings the next time you save.

- changed: two MCP servers can no longer be saved under one name, and adding a server picks one that is free. A name
  is not a label here — it is how a server is identified to the agents and how its sign-in is filed — so a repeat
  used to mean one of them quietly did not exist: configured, ticked, and absent. A name already used by one of the
  cockpit's own servers is refused for the same reason.

- added: when you start a session with a server ticked that nobody has signed in to, the New-session dialog says so
  before the session begins rather than leaving you to find out at the first tool call. It says it and no more —
  starting anyway stays your call. The tool count beside such a server stays blank on purpose, since counting a
  server's tools would mean connecting to it and that must not open a browser; the hover text now says that is the
  reason, where it used to offer "offline, needs a sign-in, or its plugin isn't loaded" and leave you guessing.
- added: Autopilot starts an issue only once someone has put it on the stage that means "this is ready to be worked
  on" — `Ready` on YouTrack, the `ready` label on GitHub Issues — and refuses anything else with a note on the issue
  saying why. The reason it does not simply read the ticket and judge for itself: the ticket is the thing that gets
  out of date. Items sit in a backlog claiming a fix is impossible where the guard is already in the code, or calling
  a decision open that was taken weeks ago, and an agent reading that text has no way of knowing. A stage a person
  moved the item onto is a different kind of evidence, so that is what it keys on; its own judgement of whether the
  work fits one run still follows, and planning an epic now leaves out the children nobody has marked ready. An issue
  still marked `[Brainstorm]` is refused whatever stage it is on. Run safety in Autopilot's settings has a box per
  tracker for what that stage is called — empty one and that tracker starts from any stage, as before.
- added: that same "ready to be worked on" check now also reaches an epic's children. Planning an epic reads its
  child issues to fold them into one run, and a child the CEO names is checked against the tracker itself — its real
  title and stage, not the CEO's own description of it — before the plan is accepted; one still on `Backlog` or
  marked `[Brainstorm]` gets the plan turned down with the reason, the same as if you had clicked it yourself.
- added: a YouTrack project that calls its status field `Kanban State` has its status read like any other. The issue
  list already knew that name; the read behind it did not, so those projects showed no status at all.

- added: the Updates tab now says when this copy of AI-Cockpit cannot replace itself. Not every copy can: one
  unpacked from the tarball, run from a checkout, or installed by your distribution has no installer behind it to
  hand the new version to, and the honest answer is a sentence and the release page rather than a button that would
  quietly do nothing. A copy that was installed normally says nothing new — it simply does not show the line.

  Groundwork for in-app updates: the update machinery is now in place and asked, at startup, what kind of copy it is
  running as. Fetching and installing a newer build still comes later.

- added: an MCP server that wants a header of its own now works. Some do not take `Authorization: Bearer` at all —
  they want `X-Api-Key`, or a scheme other than Bearer — and until now there was no way to configure that, not even
  by pasting the value in by hand. An HTTP server in the MCP servers dialog has a small list of custom headers you
  can fill in, and they reach every session route: your own tool loop, and a Claude, Codex or Kimi session alike.
  The value is masked as you type and stored under the same protection as an API key, because a header like that is
  a credential in all but name — which is the whole reason the field exists.

  A token in a query parameter stays unsupported. The specification is explicit that a credential must not travel
  there, and a URL ends up in logs and proxies in a way a header does not.

  On the Codex route the value travels through the environment rather than the command line, the same way its bearer
  token already did: a process argument is readable by every other account on the machine.

- added: the cockpit keeps what your sessions spend. The token and cost figures beside a session's status used to live
  only as long as the session did — close it, or close the app, and what yesterday cost was simply gone. They are now
  written to `usage-history.jsonl` next to your settings as each turn finishes, so they survive a crash as well as an
  ordinary close. Every line carries the tokens split by kind (input, output, cache read, cache write), the cost, the
  turns, how long the session had been working, the model in effect and the profile it ran under. Sessions an agent
  started on your behalf are marked as such, and when the plugin driving them names its run — Autopilot does — every
  session that run opened carries the same name. That last part is what makes "what did that run cost" answerable at
  all: a run takes a fresh session per step, so the figure was never on any one of them.

- added: an MCP server that asks you to sign in through your browser now reaches every kind of session, not only the
  ones the cockpit drives itself. Until now such a server was handed to Claude, Codex or Kimi as a bare address with
  no credential on it: in a terminal session you could at least tell the agent to sign in again on its own account,
  and a scripted session had no way at all. The cockpit now keeps the token from that sign-in and hands it to
  whichever agent the session runs, the same way it has always handed over an API key. One sign-in, one place it is
  kept, and it survives closing the app — while the server's refresh still holds, it is renewed without asking you
  anything. Worth knowing where it now lives: the token sits in your settings next to the API keys and is covered by
  the same protection they are, which means encrypted once you have turned settings protection on, and readable in
  `cockpit.json` until you do. It is tied to the address it was obtained for, so pointing a server at a different
  host — or letting a project supply its own server under a name the registry already uses — asks you to sign in
  again rather than quietly sending one host's credential to another.

- added: a session that starts against a server nobody has signed in to says so before its first tool call, rather
  than the agent meeting a refusal later with nothing to act on. Starting a session never opens a browser by itself:
  if a token cannot be renewed quietly, the session starts without that server and tells you, and asking for the
  sign-in stays your move.

- added: you can pick the colour and the line weight a mark is drawn in. Under the marking tools there is a row of
  five inks — the accent, red, yellow, green and white — and three line weights. They apply to the next mark you
  place, not to what is already on the capture. The weight changes frames, arrows and freehand lines; a note's
  letters keep their size, because a label is there to be read and "thin" there is not a style but an unreadable
  one.

- added: the tools sit on two panels you can drag where you want them — what you are taking with, and what you are
  marking with. A panel you move stays where you put it instead of following your pointer to the screen it is on,
  which is what they do until you touch them.

- added: you can type a note onto a screenshot. Press T on the selection surface, click where the note should go
  and type — "expected 12 here", a name for the thing an arrow points at. Enter or Escape finishes the note and a
  further Escape cancels the capture, so the key that ends your typing is not the one that throws it away. While a
  note is open the surface's shortcuts stand down: typing the word "Window" types the word rather than picking a
  window, blanking your region and taking the shot. The note is drawn on a plate in the opposite shade, which is
  what keeps it readable wherever it lands. A note you typed nothing into leaves nothing behind.

- added: you can draw on a screenshot freehand. Press D on the selection surface and draw — round a thing, through
  a thing, along a path the boxes and arrows cannot describe. One line per press, and Ctrl+Z takes back the whole
  of it rather than the last few inches. What you get is the curve your hand made: a quick drag leaves the pointer's
  positions tens of pixels apart, and joining those with straight lines turns a circle into a polygon. It is drawn
  in whichever ink you picked, so what it has to stand out against is your call.

- added: you can highlight part of a screenshot without hiding it. Press H on the selection surface and drag a band
  over what should be read rather than skimmed. It works like a marker pen — the colour goes into the page and the
  text on it stays where it was, rather than being painted over at half strength, which costs most of what makes
  text readable. Over a dark terminal it works the other way up, lifting the band out of the background instead of
  pressing it in, because ink over paper and ink over a terminal are not the same operation. The surface reads what
  is under the band when you draw it and decides which of the two that is.

- added: you can point at one thing on a screenshot. Press P on the selection surface and drag from where the arrow
  should start to the thing it should point at — the head lands where you let go and turns to face that way, so an
  arrow can come in from an empty corner instead of lying across what it indicates. The whole arrow scales with its
  length, so a short one and a long one are the same shape at two sizes.
  Ctrl+Z takes the last one back, on the same list as everything else you have put on the capture.

- added: the selection surface tells you what it can do, instead of expecting you to know. A small panel sits at the
  top of it with the four tools on it — dragging a region, taking a whole window, taking everything, painting over
  what should not be sent — each showing its key, with the one you are in lit up, and each of them clickable: the
  mouse is already in your hand, because you are dragging with it. R is the way back to dragging a region from any
  of the others. The panel puts itself on the screen your pointer is on rather than in the middle of a desktop that
  spans three of them, and it stays where you left it: a row of tools that steps aside while you are reaching for it
  costs more than one that sits over a picture which is frozen anyway. The one thing it does take from you is that a
  drag cannot be started on the strip it occupies — through it and past it is fine.

- added: you can draw a frame around the part of a screenshot the agent should be looking at. Press O on the
  selection surface and drag one out; Ctrl+Z takes it back. It is drawn into the picture itself when you confirm,
  not laid over it — what reaches the model is one image, and a mark that is not in it is a mark it cannot see.

- changed: hiding something and framing something are now the same kind of thing, on one list with one Ctrl+Z.
  Before, a redaction box had its own undo that only worked while you were in redaction mode; now the last mark
  comes back whichever tool made it, and you no longer have to remember which one you were in to know what Ctrl+Z
  will take. Boxes still do exactly what they did — applied to the pixels, no copy underneath, nothing that can
  travel separately from the image. There is no redo: a mark is one drag, and a redo that mistakenly brought back
  a box you removed would be a leak rather than an inconvenience.

- added: you can paint over what should not leave your machine. Press B on the selection surface and drag a box over
  anything you would rather the model did not see — a token in a terminal, a mail address, a password manager open
  behind the window — and Ctrl+Z takes the last one back. The blocks are applied to the picture itself, not drawn on
  top of it, so what is sent is the only version there is: there is no copy underneath and nothing that could travel
  separately from it. It goes to a terminal session the same way it goes to a chat one.

- added: you can take a whole window instead of dragging its edges. On the selection surface, press W and the window
  under your pointer lights up; click it and that is what you get, cropped out of the capture already taken — nothing
  is asked of the window itself, and it is never brought to the front. Where two windows overlap you get the one on
  top. On Wayland the surface says plainly that this is not something the desktop will allow, rather than offering a
  key that does nothing: telling one application where another's windows are is exactly what Wayland was designed not
  to do.

- added: the screenshot tool now has a selection surface of its own, the same on every platform. Pressing the key
  freezes the screen and puts it in front of you: drag out the region you want, nudge its edges with the arrow keys
  when it needs to be exact (hold Shift to resize instead of move, Ctrl for larger steps), press A for everything,
  Enter to take it and Escape to change your mind. The region you took last time is waiting for you the next time,
  because the same panel tends to get grabbed over and over. Where your screens do not line up into a rectangle,
  the area between them is not offered — those pixels were never on any screen.

- added: a session can now name itself. An agent that picks up a ticket can propose the ticket as its session's name
  at the same moment it sets its status line, so the row in the sidebar reads "AC-312" instead of "default - 3" without
  you touching it. It is a proposal, not a claim: a session you named yourself keeps the name you gave it, and the
  agent is told the name stood rather than being left to think it renamed something.
- added: a flow can name the session it starts. The Start session step grows a "Session name" field, so a flow opening a
  session on a ticket opens it already called after that ticket instead of opening "Claude — 14:22" and renaming it a
  step later. Leave it empty and the profile and the clock name it as before.

- added: a plugin can now hand a session something as it starts — environment variables its process runs with, asked
  for per session so the answer can depend on the project that session belongs to. It reaches every provider alike, so
  a plugin contributes once instead of once per CLI. What a plugin sets sits on top of your profile's own variables
  and underneath the cockpit's and the provider's, and a variable on a key the cockpit owns (an Anthropic credential,
  a nested-agent marker) is refused and logged by name — the same rule your profile's variables already meet.
- added: the GitHub Issues plugin uses it first. A session started under a project you linked to a repository now runs
  with `GH_REPO` set to that repository, so a `gh` command the agent runs inside the session is about the repository
  the project is tracked in rather than whichever one its folder happens to be. Nothing changes for a session without
  a project, or for a project you never linked to a repository.
- added: an agent can work in a terminal you already have open — the one where you logged into that server by hand, or
  set up the environment it needs. Tell it to use `zsh-5` and it asks for that pane; you get an Approve/Deny prompt on
  the pane itself, and only after you approve can it read what the shell prints and type into it. The point is that you
  watch it happen: every keystroke lands in the visible terminal instead of a headless shell you only see the result of,
  and you can type alongside it or press Disconnect — which interrupts whatever is running and cuts the access there and
  then. It reads only what is printed from the moment you approved, never the scrollback above it, so a token you echoed
  earlier stays yours. One agent at a time per pane, and only the shells you opened are on offer — a pane holding
  another agent session is never one of them, whatever you call it. Off until you switch it on in Options: while it is
  off the tools are not handed to sessions at all, so for an agent the whole thing simply does not exist.
- added: reading a terminal and typing into it are asked separately. An agent that wants to watch a build finish gets
  a prompt asking exactly that, and cannot type; if it later wants to run something, you get a second prompt that says
  it is a widening. So "let it look" is a thing you can say, and the bar on the pane says which of the two you granted
  — "Agent reading" or "Agent connected". Disconnect on a watching agent no longer sends a Ctrl-C, which would have
  landed on whatever you were running yourself.
- added: an agent can run one command and wait for it, rather than typing and guessing when it is done. It only works
  where your shell publishes the standard shell-integration marks — fish 4 has them, bash, zsh and PowerShell need the
  small snippet your terminal ships, on the remote host too if you are over SSH — because those marks are how the shell
  says "finished, and this is the exit code". They are invisible, so nothing appears in your terminal that you did not
  run. Where they are missing, or where a full-screen program like an editor or a pager has the pane, it refuses and
  says why instead of typing into what is open or guessing from a lull in the output. It is still your terminal: if you
  run something yourself at the same moment, the agent may be told your command's result — which you can see happen.
- fixed: what an agent reads from a terminal now says when it has been cut short. A pane keeps a bounded amount of
  output, so a long or noisy command can push its own earlier lines out of reach; the agent is now told that happened
  instead of quietly reporting a build as clean when the errors scrolled away.
- fixed: your keystrokes and an agent's can no longer interleave into a garbled command line. Both go into the same
  terminal from different threads, and nothing kept them apart.
- added: a plugin's settings dialog can have sections, navigated from a rail down its left side — the same one the
  cockpit's own Options dialog has. Autopilot's settings use it first: its four groups (CEO, Cost & tokens, Run safety,
  Templates) are now four pages you pick between instead of one scroll several screens long. Nothing moved and nothing
  was renamed, Save still saves the lot at once, and a plugin that does not offer sections keeps the dialog it had.
- added: tying a ticket to a session you already have open now labels it. The session says what it is working on
  under its name, and takes the ticket as its name if you never gave it one of your own — so the row you are looking
  for in the sidebar reads "AC-310" instead of "default - 3". A name you chose stays yours, whether you typed it when
  you started the session, renamed it later, or a flow set it. Works from the issues dialog, from the picker in a
  session's own header, and for both YouTrack and GitHub issues.
- added: a project can say where it is tracked. The project editor grows a "Where it is tracked" section with a field
  per installed tracker plugin — YouTrack offers the projects on your configured instances, GitHub Issues offers the
  repositories `gh` can see — so you pick from a real list instead of typing a tag and finding out later it was
  misspelled. Typing still works for a repository you have no read access to, the lists load without holding up the
  editor, and a project stays linked to something a plugin you removed used to understand.
- added: the YouTrack and GitHub Issues dialogs open on the project or repository the session's project is linked to,
  instead of on everything you have. Change the filter and it stays changed — the link decides where you start, not
  where you have to stay.
- added: plugins can put a field on the project editor and read back what the operator picked
  (`ICockpitHost.AddProjectField` / `GetProjectFieldValueAsync`). The plugin describes the field and supplies the
  choices; the cockpit draws the row and stores the answer, so every tracker looks the same in the editor. Two plugins
  may share one key where they mean the same thing, which is how the GitHub plugins both offer "which repository".
- added: a project information row can hold a credential. Tick "Secret" and the value is stored encrypted and
  scrubbed from backups the same way a profile's secret environment variables are, masked in the editor and shown as
  dots wherever the project appears — and never told to a session, whatever the sharing tick says. So the repository
  URL, the customer, and the deploy token for that customer can finally live in one place.
- added: a project's information rows can be handed to its sessions. Tick "Tell sessions" on a row and a session
  started on that project is told it as it begins — the repository it lives in, who the customer is, whatever you
  decided is worth its knowing — under your own labels, so nothing is rephrased for you. Off per row and off for every
  row you already have: a row stays yours to read unless you say otherwise, and a project that keeps notes does not
  quietly make every session's instructions longer.
- added: a project can carry whatever else belongs with it — rows you name yourself, with the value beside them: the
  repository it lives in, the customer's website, who to ask. No field per kind of information, so a new kind costs
  nothing: add a row in the project editor, type a label, type a value. The rows show on the project's card and in
  the projects window; a web address there is a link you can click straight through to, and a long value is shown
  shortened with the whole of it on hover, so one project cannot leave a card towering over its neighbours.
  Passwords and tokens still belong in a profile, which stores them encrypted — these rows are plain text.
- added: Kimi Code as a session provider, installable from the store. One `kimi` process runs for the whole
  session and speaks its protocol to the cockpit rather than drawing a terminal, so streaming text and
  thinking, tool calls with real Allow/Deny prompts, switching model mid-session, cancelling a turn and
  resuming an earlier one all behave the way they do elsewhere — and the MCP servers the cockpit hosts are
  handed to it like any other provider gets them. You install and sign in to the `kimi` CLI yourself: put an
  API key in the provider's settings, or use its login button; the cockpit finds the CLI on your PATH or at a
  path you pin. Three things it cannot do, and says so rather than pretending: a turn that failed looks
  exactly like one that succeeded (Kimi reports no difference), there is no allowance or cost to show so you
  get a context percentage and nothing else, and a profile's system prompt or a project's instructions cannot
  be handed to it — a session started with one says so in the transcript instead of quietly dropping it.
- added: take a screenshot straight into a session. A button beside the composer — and, if you switch it on,
  a key that works while the cockpit has no focus — opens your desktop's own screenshot picker (Spectacle or
  your shell's on Linux, the Snip overlay on Windows, `screencapture` on macOS), so dragging a region, picking
  a window and grabbing the whole screen all work the way you already know them. What comes back is attached
  to the composer as a thumbnail, not sent: you type the sentence that goes with it and send when you mean to,
  and you can attach several or remove one before sending. macOS has no desktop-wide key at all, so the button
  is the way there; the settings say that too instead of offering a key that will not fire.
- added: screenshots work in a terminal session too. A terminal carries text and nothing else, but the agent
  running in it reads a file perfectly well — so the capture is written to one and its path is typed into the
  prompt, ready for you to add the sentence that goes with it. Your clipboard is left alone: whatever you had
  copied is still there afterwards. A session whose provider cannot see images at all still says so on the button
  and in a notice, rather than taking the screenshot and losing it.
- added: a warning when two desktop-wide keys want the same key. Push-to-talk and the screenshot key are
  registered together, so one of them would otherwise simply stop working the moment you gave them the same
  key — with nothing anywhere connecting the two. Options names both features and the key while you are
  typing it, not after saving.
- added: the plugin SDK is downloadable. Every release and nightly now carries the plugin contract as a NuGet
  package plus a zip of the bare assembly, so a plugin can be built in its own repository instead of inside
  this one — the guide's "Getting the SDK outside the repo" has the two lines of project setup that takes.
- added: the cockpit now says when a session is running out of something — its context window filling up, or a
  usage allowance nearly spent — in a bar above the session, once when it crosses the line rather than on every
  refresh. Each provider decides what its sessions can run out of and when it is worth mentioning, so the numbers
  come from whoever knows what the window means; you can override them per provider, or per profile for one you
  use differently.
- added: pick a session up again later. When an allowance is spent, the warning offers to continue the moment it
  rolls over — the time is taken from the provider's own reset, and the prompt is yours to edit before it is set.
  Any session can also be scheduled by hand from its context menu. It is one prompt at one moment, nothing that
  runs on by itself, and a waiting resume says so on the session until it fires or you cancel it. A resume whose
  moment passed while the cockpit was closed is reported rather than fired hours late, and one whose session has
  since been closed is reported too rather than sent somewhere it does not belong.
- changed: the bundled Claude provider needs this version of AI-Cockpit — it reports what a session is running out
  of through host abstractions that older builds do not have.

- added: projects — a reusable answer to what a session works on. A project holds a folder (picked or cloned), the
  profile its sessions run under, whether they are isolated in a git worktree, which MCP servers they get, and
  optional instructions for how to behave on that work, so a second codebase no longer means a second nearly
  identical profile. It can carry a logo and a memory location too, and it is managed in a window of its own.
- added: starting a session from a project — a Projects section in the sidebar whose ▶ starts one on the project's
  own defaults without a dialog, and a right-click menu for the slower routes (a pre-filled New-session dialog, the
  project's folder, its settings). Pick a project at the top of the New-session dialog to fill folder, profile,
  worktree choice and MCP selection in one go; every field stays changeable, and the dialog is unchanged for anyone
  with no projects.
- added: a Projects workspace — "What do you want to work on?" over your projects as cards, most recently worked on
  first, each showing its logo, what it is, when you last opened it and one Start button, with Open folder, Edit and
  a new-project button alongside. Above them: how many projects there are, how many you have actually worked on, and
  how many sessions are open. It is always there, as its own tab, and cannot be closed or opened twice. Built for
  someone who would rather not know what a profile or an MCP server is.
- added: one MCP-server list everywhere it appears — the profile editor, the New-session dialog and the project
  editor — collapsed by default behind a live "MCP servers · 8 of 11 selected" count, so a dozen checkboxes stop
  filling three dialogs that are about something else.
- changed: a project can no longer switch a server back on that you had turned off in the global MCP configuration —
  a project narrows what its sessions get, it never widens it.
- changed: projects are managed in a window of their own, reached from the sidebar or the overview, instead of a tab
  inside Options — a project is the work the cockpit is pointed at, not a setting of it.
- changed: the sidebar lists the five most recently worked-on projects rather than all of them, with the rest one
  click away in the overview.
- added: a memory location per project — a folder, kept apart from the source folder. A session starting on the
  project is told where it is, so it can look things up instead of being told again.
- changed: a project card offers "Finish setting up" instead of "Start" while the project names no profile. Start
  would have fallen through to the same dialog as the button beside it, which made the two look identical.
- added: a logo per project, from a file or a link — SVG included, which is what most logos are; it is stored as the
  picture it draws to. The cockpit keeps a copy of its own, so moving or renaming the original does not lose it, and
  the card shows the project's initial while it has none.
- added: standing instructions per profile — who a session is and where its memory lives — appended to whatever the
  provider's own system prompt says, with a project's instructions added under them when a session starts on one.
  Both apply; the more specific one is read last.
- changed: the cockpit-session server (which lets a session report what it is working on) is mounted into every
  session instead of being an item to tick, and is no longer offered in the MCP checklists — a status line going
  missing because a box was left unticked was a cost with nothing to weigh against it.
- added: an hourly background update re-check while the app is open, so a window left running for a workday still
  learns about a build cut hours after it opened — not just at startup. It reuses the same toast/banner and dedup as
  the startup check (a release is announced once, a dismissed build stays quiet), is gated by the same "check on
  startup" setting, and never surfaces an error toast for a background poll that could not reach GitHub.
- added: Autopilot templates — reusable goal/brief starting points for a run. Manage them in the Autopilot settings
  (a Templates section: create your own, edit any, delete your own, and reset a built-in or plugin one to its default),
  with placeholder help for the tokens you can use ({{issue.title}}, {{issue.url}}, {{input.…}} and more). When you
  start a run you pick a template or plan free; a chosen template's text — with its placeholders filled from the
  triggering issue — becomes the CEO's kickoff. The YouTrack and GitHub Issues plugins ship "Bug fix" and "Feature"
  templates out of the box.
- added: a startup banner and a persistent badge on the "Plugin store" button for plugins sitting at
  awaiting-approval — new, or their bytes changed since you last approved them — so that state is visible from
  the main window instead of only as a row in Plugin store → Installed. Both clear once every such plugin is
  approved or disabled; the banner can also be dismissed on its own.
- added: a persistent "Needs you" badge on the Autopilot bar while any run is waiting for your answer, so you
  notice a waiting run even when you are looking at another run or the history — not just the moment's toast.
  It clears once you answer.
- added: a "CEO is working…" cue in the Plan-with-the-CEO dialog while the CEO is planning, so a long
  planning turn no longer looks like the dialog is stuck — shown only on the CEO session, the rest of the
  app's sessions are unaffected. It is a bar across the top of the chat, the same accent bar the run shows
  when work returns to the CEO for validation.
- added: Autopilot takes a code run all the way to a merge-ready pull request — it commits the run's work on
  its branch, pushes it, and opens the PR for you (you still do the merge). When it cannot — a plain folder,
  no git remote, or no GitHub CLI — it says so up front and leaves the work on its branch to publish by hand.
- added: an Epic template for a YouTrack epic — it reads the epic's child issues (its "parent for" links) and
  plans them as one coherent run that lands as a single pull request naming every issue it closes.
- added: extended thinking is shown again at the Developer reading level — a dimmed, collapsible "Thinking"
  section that streams the model's reasoning as it comes, and stays hidden at Focus and Simple so those levels
  keep calm.
- changed: an autonomous Autopilot run no longer stops for permission prompts it has no one to answer — its own
  control tools are pre-authorized, and a run isolated in a throwaway worktree runs its work tools (edits, shell,
  git) without prompting, with the worktree as the boundary. A step that is slow because it is working hard is no
  longer mistaken for a stuck one and failed: the stall timer only trips when a step makes no tool progress at all.
- added: a "Stop run" button on a running Autopilot run, so you can end a run mid-flight instead of only
  intervening on a step or closing the whole workspace. A stopped run settles cleanly and is recorded in the
  history as "Stopped" — a neutral outcome, not a failure — with any unmerged work left as-is.
- added: an Autopilot run now raises a toast the moment it needs your answer, so you notice a run waiting on
  you even while you are working elsewhere in the app — before, it only showed inline on the run surface and
  was easy to miss.
- added: Autopilot — take a piece of work all the way to a merge-ready pull request. A CEO agent plans the
  run with you (from a YouTrack or GitHub issue, or a goal you type), resolves the open questions up front,
  and once you approve the plan it runs the steps autonomously — each in the run's own isolated git
  worktree, on the model you or the CEO pick for it, including free local models kept confined to that
  worktree. It reviews and security-reviews its own work behind hard gates before reporting merge-ready,
  posts progress and questions back on the source issue and moves its stage, and asks you when it hits a
  decision only you can make. You can queue several runs and see a history of what each did and why it
  passed or failed. You approve once and always do the merge yourself — Autopilot stops at merge-ready and
  never merges.
- added: SDK chat sessions now have a reading level — Developer, Focus or Simple — so one session can be read
  by a developer or handed to a non-technical viewer without changing what the agent does. Developer shows
  everything; Focus stays complete but calm (runs of auto-executed tool calls fold into one "N steps run" line
  you can expand, and the running cost moves onto the usage pill instead of a "$" figure); Simple drops the tool
  noise, the cost and the model chip and puts jargon in plain words. Tool calls that asked for your approval —
  waiting, or already allowed or denied — stay visible at every level, in human language at Simple ("✓ Changed a
  file — you approved this"). Pick the default per profile ("Default view"), override it when starting a session,
  or switch it live from the session header. Terminal (TTY) sessions are a raw terminal and have no reading level.
- added: the New-session dialog and the profile's MCP pre-selection now show a rough estimate of the prompt
  tokens the ticked MCP servers' tools add — a per-server figure and a live running total — so you can see a
  heavy selection heading toward a context limit before you start, instead of only hitting an error mid-turn.
  It counts the tools portion only (labelled as an estimate), is cached so it does not re-count on every tick,
  and a Refresh re-reads a server whose toolset changed. A server that can't be reached shows as unknown, with a
  hover that explains why (offline, needs a sign-in, or its plugin isn't loaded) rather than reading as a zero.
- added: when an agent delegates a task, it can now restrict that one task to a subset of the target
  profile's MCP servers — so a sub-agent runs with just the tools its job needs. It can only narrow within
  what the profile already allows, never grant more: asking for a server the profile does not have refuses
  the delegation outright. The available servers per profile are listed alongside the profiles, so the choice
  is an informed one.
- added: plugins can provide a whole workspace of their own — not just a widget in the dashboard grid,
  but the entire surface, drawn and driven by the plugin, picked from the workspace "+" menu beside
  Sessions and Dashboard. Such a workspace can embed a live session inside its own layout; and if the
  plugin that provides it is not installed, the workspace shows a placeholder and comes back intact once
  the plugin is.
- added: hover an assistant reply to copy it or have it read aloud, and a "starting…" banner appears
  while a session is still coming up — so long-running actions and a launching session both show they
  are working rather than sitting silent.
- added: a visual verify loop. An agent can run a command you register for a project (in the sidebar
  menu → Verify runners) that renders your UI, and gets it back as a text snapshot — control
  positions, colours and text — plus a screenshot for image-capable providers, so it checks its UI
  work against what actually rendered instead of guessing. Every run asks for your approval and shows
  the exact command; the agent can only trigger a command you registered, never write one.
- added: an awareness banner for unencrypted credentials. When your API keys and tokens are stored in
  the clear, a dismissible amber bar under the title bar offers to turn on encryption in one click
  (the same password flow as Options → Security). Dismissing it hides it until you add a new
  credential; turning encryption off brings it straight back. Turning it on now also scrubs the
  plaintext out of the backup and any recovery copies it leaves behind, so the credentials are not
  left readable next door.
- added: a project changelog. Every finished work item is recorded here, and each release turns the
  `[Unreleased]` section into that version's GitHub release notes, so it is clear from one release to
  the next what changed.
- added: a persistent update banner. A newer build is announced by a dismissible bar under the title
  bar — new version, current build, and an "Open release" button — instead of only a startup toast
  that auto-dismisses before the window has focus and is easy to miss. Dismissing hides it until a
  newer build is found.
- added: macOS release downloads now carry the Gatekeeper quarantine workaround in the release notes and the
  README. A downloaded `.app` is ad-hoc signed, so macOS quarantines it ("is damaged and can't be opened"); the
  fix is one command (`xattr -cr /Applications/AI-Cockpit.app`), now shown where a macOS downloader sees it
  instead of only in the packaging script's output.
- added: the Clone-from-a-Git-URL dialog now shows the folder it will clone into, pre-filled from the
  URL and editable, with a "Browse…" button to pick another location — so you can see and change where
  a repository lands before cloning. Below the field it names the default folder and where to change it.
- added: a Clone location setting (Options → Sessions) to change where repositories cloned from a URL
  are stored, alongside the existing Worktree location. Blank keeps the default under the app's config
  directory, and existing clones stay where they are.
- added: a profile can now pre-select which MCP servers a new session uses and a default working
  directory to launch it in — so a per-project profile opens with its servers already ticked and lands
  in its project folder, instead of setting both by hand every time. Both are set in Manage profiles and
  stay changeable when you start the session; left unset they keep today's behaviour (every enabled
  server, and no default folder).
- added: an option (Options → Sessions) to combine the messages you queue while the agent is working into
  a single follow-up, sent together when the turn finishes — so a few quick follow-ups reach the agent as
  one turn instead of each getting its own. Off by default, which keeps today's one-turn-per-message
  behaviour.
- added: "New session" on an issue in the YouTrack and GitHub Issues dialogs. It opens the ordinary New-session
  dialog with the issue's prompt and its number already filled in, so you still pick the profile and the folder
  yourself; the issue is tracked against the session the moment it starts. Cancelling starts and tracks nothing.
- added: an issue's description is now shown the way the cockpit shows any other text — headings, lists, links
  and code as they are meant to look, instead of the raw `##` and `**` the tracker stores.

- added: a plugin can say which of its windows there should only ever be one of, so asking for it again brings
  the open one forward instead of opening a second. Needed now that these windows no longer hold the cockpit and
  two of them can be up at once. The plugin decides, not the cockpit: all the cockpit is handed is a title, and
  two plugins can title different windows the same — YouTrack and GitHub Issues both call theirs "Track an issue
  in this session" while meaning different sessions. Plugin authors: `ShowDialogAsync` takes a
  `singleInstanceKey` overload, and a plugin using it needs a cockpit of 0.9.0 or newer.
- added: a scheduled resume whose session has since closed can now bring it back instead of only reporting it
  undelivered. If a crash restart brought the pane back as a restore offer that nobody had accepted yet, the
  resume that comes due reopens that earlier conversation itself and sends its prompt — silently, because a
  resume is scheduled precisely to run while you are away, and a toast says so when it happens. When there is
  nothing to reopen — the pane was closed on purpose, the provider keeps no resumable conversation, or nothing
  was ever brought back this run — the resume reports itself undelivered exactly as it always has. Terminal
  sessions are not covered yet: a terminal's connection comes up too late for this to trust safely, so a due
  resume against a terminal pane still reports undelivered rather than risk starting one for nothing.
- added: a plugin author running a DEBUG build from a dev checkout now gets a one-click reload after rebuilding
  a plugin under `plugins-dev` — a toast offers **Reload**, which brings the new build in and restarts, instead
  of a manual zip/install round-trip for every change. It only refreshes a plugin you already installed, and only
  on a dev checkout; a release build behaves exactly as before.
- added: a profile can now set its own default session Kind (SDK or TTY), so the New-session dialog's Kind toggle
  opens on the route you actually use it for instead of always starting on TTY. Only offered for a profile whose
  provider can run both routes; a provider with none (a local model, or a plugin that never registered a terminal
  route) shows "SDK-only" instead of a choice that could never take effect, and always starts SDK regardless of
  what is set here. Per session, the toggle in the New-session dialog still has the final word.
- added: a plugin can now contribute an MCP server that requires an OAuth sign-in, and one that only exists for a
  particular project — both previously only possible for a server added through the MCP-servers dialog itself. A
  plugin's OAuth-protected server now goes through the same loopback-browser sign-in and token refresh a
  dialog-configured one gets, instead of silently connecting with no authentication and no tools; and a project-
  scoped contribution shows up only for sessions started on that project, the same way the dialog's own per-project
  servers already do.
- added: a Memory row now asks two separate questions instead of one. The first dropdown is the kind of place the
  memory lives — a folder, or Depot — and when you pick a plugin's entry a second line appears asking which of its
  servers you mean, with a "Servers…" button beside it that opens that plugin's own settings. Have no servers set up
  yet? The line says so ("No Depot server configured yet") and offers the same button, so the way to add one is in
  front of you instead of on a screen the dialog never named.
- added: the spoken turn-start acknowledgement now plays in a terminal (TTY) session too, not only in a chat
  session — say something with auto-submit on and the cockpit answers back before the agent starts working,
  instead of leaving the conversation silent. It stays quiet under the same conditions as before: read-aloud off,
  or the acknowledgement mode set to Off.

### Changed

- changed: a profile whose Default kind is TTY no longer shows the "Default view" picker. The reading level only
  applies to an SDK session, so on a TTY profile it read as a setting that did nothing — the New-session dialog
  already hid the same row for a TTY session. Flip the profile to SDK and the picker comes back straight away. A
  provider that has no TTY route at all (Ollama, LM Studio, a plugin that registered none) always starts SDK, so
  it keeps showing the picker.
- changed: the actions on a worktree row are icons now instead of labels, leaving the row room for the branch,
  its state and its owner. Each name moved to the front of the button's tooltip. Release comes first, and only
  appears on a row where releasing is actually possible — the other two stay put while disabled, because their
  tooltip tells you why they cannot run right now.
- changed: the Managed worktrees dialog now names the session that claims a worktree — "in use · claimed by
  DEP-158" instead of the anonymous "in use · claimed by a pane" — and says whose it was after that session
  closes or crashes ("session gone · was DEP-158"). Falls back to the previous, unnamed wording when no name is
  known.
- changed: the GitHub Pull Requests plugin's always-visible list under the session list is now a left-menu button
  with a live badge — your own open PR count next to how many are waiting on your review ("3 / 2"). Clicking it
  opens the same dialog listing every open PR as before; the always-visible list still exists as the Dashboard
  widget, for a workspace given over to it. The "how many pull requests inline" setting is gone with the list it
  configured — the widget already has its own, per-pane count.
- changed: the usage-history trail no longer grows without bound. Once it reaches 8 MB it rolls over to a single
  backup file, so a long-lived install no longer accumulates hundreds of MB of usage records over time. Recent-usage
  views still read seamlessly across a rollover; the consent and delegation trails are unaffected and keep every
  record forever, as before.
- changed: a text field or dropdown you just clicked into no longer draws the same bright accent ring as one you
  tabbed to with the keyboard. The full ring is now reserved for keyboard focus, so it marks where the keyboard
  actually is rather than the last thing the pointer touched; a clicked field still gets its own quieter edge so
  it doesn't look untouched, just not as loud as the keyboard signal.
- changed: the accent colour is a darker blue. The white button label it carries measured under the accessibility
  floor for readable text against the previous shade; the new one, and its hover and pressed tints, all clear it.
  This is a deliberate move away from the accent shown in the app's earlier mockups, made for readability. The
  quieter ring on a field you clicked into is a tint of that accent, so it moved with it — it had been left behind
  on the old hue, which made the two blues on a focused field disagree by a shade nobody chose.
- changed: signing in to an MCP server in the MCP servers dialog no longer requires saving it by hand first. Sign in
  is offered as soon as the row itself is filled in — a name, plus a command or a URL — and clicking it now saves
  the whole dialog before it opens the browser, so a server you just added, or one you just renamed, signs in on
  the first click. That save is real: Cancel afterward will not undo it, and every other server you have changed in
  the dialog goes out with it too. Signing out is unaffected by an unsaved rename — it withdraws whatever access is
  already on file, under the name the server was last actually saved as, regardless of what you are mid-typing over
  it.

- changed: the Autopilot side-menu entry and workspace title now read "Autopilot" instead of "Autopilot (CEO)" —
  the suffix didn't distinguish anything and only added noise.
- changed: Autopilot now plans its review gates to spend verification where the verdict is. A gate reviews, its
  findings get fixed, and it reviews again until a round finds nothing — the rounds in between are asked to build
  incrementally and run the tests around the change, and only the round that finds nothing does the whole-project
  build with warnings as errors and the complete test suite. That last round is deliberately unchanged: it is what
  catches a fix that broke something outside an earlier round's test selection. In the first measured run a single
  item cost eight full build-and-test cycles, two of which carried a verdict.

  This lives in the plan the run's CEO writes rather than in a check the cockpit enforces. Each round is asked to
  report what it actually built and ran, and the same requirement goes into the gate's acceptance — so what a gate
  claims about its final round is something you can read back instead of assume.

- changed: Autopilot's code-review and security-review gates now read a finished diff at the same time instead of
  one after another, each on its own throwaway copy of the work so the two can never write over each other. When
  either finds something, one shared step applies both gates' findings before they check again; a gate that comes
  back clean the first time is done and never waits on the other.

- changed: the release page now tells you what your own machine is about to do about an unsigned download, for all
  three platforms rather than only macOS. Windows SmartScreen calls the publisher unknown, a downloaded AppImage has
  no executable bit, and Gatekeeper reports a perfectly good app as damaged — each refusal looks like a broken
  download and none of them say what to do next.

  **If you install the cockpit on Windows, there is a one-time step.** The old installer put it in `Program Files`;
  the new one installs per-user and does not adopt that copy. They are two separate installations, so the old one
  would go on running and never update — quietly, since it goes on checking and finds nothing it can reach. Run the
  new Setup once and remove the old entry from Settings → Apps. Nothing of yours moves: settings, plugins, projects
  and logs all live in `%APPDATA%\Cockpit`, beside neither installation.

- changed: the cockpit now looks for a newer build in the same place an update would come from, instead of asking
  GitHub's release list separately. Those were two answers to one question and free to disagree — a banner offering a
  build the updater could not see, or the other way round. There is one now.

  What it looks for is a feed named for your platform and your channel together, so a release carrying Windows, macOS
  and Linux packages side by side can never hand you somebody else's.

  Two things you may notice. The status line no longer prints the date a build was published: the feed is a list of
  packages and does not carry one, and an invented date is worse than none. And a copy that was not put there by the
  cockpit's installer — a checkout, a tarball, your distribution's own package — can no longer look for updates at
  all, where before it could look but not install. It now says so instead of quietly reporting nothing, and the
  Updates tab no longer promises to tell you about new builds it cannot see.

- changed: a nightly build stays on nightlies. If you had never picked a channel, the cockpit assumed stable — so a
  nightly you had downloaded on purpose, started for the first time, would offer you the latest stable as its "update".
  That is a downgrade wearing an upgrade's clothes. With no choice on record the channel now follows the build you are
  actually running, and a nightly looks for nightlies.

  Picking a channel yourself still wins, and now it sticks: once you touch that setting it is your decision and the
  build no longer overrides it. Changing anything else in the Updates tab leaves the channel alone — including in the
  first moments after startup, while the settings file is still being read.

  **One-time note if you have been running the cockpit already.** The old setting wrote a channel back on every start
  whether or not you had ever chosen one, so a stored value proved nothing about what you wanted — and treating it as
  a choice would have left the problem above in place for everyone who already had a config. It is read once as "not
  chosen", and the build decides again. If you had deliberately opted into nightlies on a stable build, tick that box
  one more time; it is permanent from then on.

- changed: while the plugin store is installing something, everything that changes what is installed is switched
  off rather than merely looking that way — enabling, disabling, removing, moving a plugin up or down the left
  menu, and adding or removing a workflow template. The layer the store draws over its catalogue while it works
  never stopped the keyboard, so those buttons were out of reach of the mouse and one Tab and a space bar away
  from doing exactly what they always did, halfway through an install.

  That layer has stopped blocking the mouse in turn. It says what the store is doing and no longer pretends to
  be a lock, so everything that changes nothing keeps working while you wait: reading the catalogue, opening a
  plugin's settings, switching between the lists in the sidebar, following a plugin's homepage or repository.

- changed: the header every dialog wears is lighter. Its name sat at heading size with a lot of room around it, which
  on a short dialog like Set status took two fifths of the window before you reached the first control, and on About
  left the header shouting over the dialog's own content. The name, the line under it and the room around them have
  all come down; the band and the hairline under it are unchanged, so a dialog still reads as having a head and a
  foot. Nothing was removed: every dialog keeps its name and its close button.

  One header, so this lands on all of them at once — including the ones a plugin puts up.

- changed: the cockpit is called **Wispslate Cockpit**, and now carries its own mark. The title bar shows the mark
  and the name — the maker's half at full strength, the product's half a step behind it — where an accent dot and
  the old name used to stand. That bar is the only place the main window states the name at all; the window title
  your taskbar reads, the tray, the About dialog and the app icon follow the same one.

  Everywhere else the cockpit goes back to calling itself "the cockpit", the way it already did in a few places:
  a settings page that names a product in every second sentence is advertising at someone who has already installed
  it. So "Restart the cockpit to activate it", not the brand again.

  Nothing you have configured moves. The settings directory, the config keys, your profiles, the worktree and
  container names and the repository all keep the names they have, so an existing install carries over untouched —
  the change is what you read, not what the machine reads.

- changed: the shortcut that zooms a session pane to full width is now Ctrl+Shift+M. It was Ctrl+B, which never
  arrived while a terminal had the keyboard — the shell claimed it first, as its tmux prefix or as
  backward-char — and a zoomed pane is exactly the moment a terminal has the keyboard, so the shortcut was
  unusable where it was meant to be used. Two modifiers get it past a focused terminal, the way the session and
  workspace switches already do. Not Ctrl+Shift+Z, which would read better: that is the platform's second Redo
  chord, and a two-modifier shortcut is taken before a text field sees it, so it would have eaten Redo in the
  prompt box. Not Ctrl+Alt+a-letter either — AltGr arrives as Ctrl+Alt, so on an ISO layout that combination is
  how you type a character (the Ctrl+Alt+arrows that move between panes are unaffected: an arrow types nothing).
  If you had ever saved your shortcuts, the old Ctrl+B is carried over for you; any other gesture
  you set is left as it is. Note that the carry-over goes by the gesture, not by when you set it, so binding zoom
  back to Ctrl+B does not stick — it is moved again on the next start, which is deliberate: Ctrl+B is a gesture
  that cannot reach the cockpit from a focused terminal.

- changed: the model list offered when you start a Claude session names a family rather than a release — "Opus", not
  "Opus 4.8". The value behind it is the CLI's own alias, which follows whatever that alias resolves to today, so a
  label carrying a version number could only ever go stale while the session it started ran on something else. The
  field stays free text, so a specific model or snapshot can still be pinned by typing it.

- changed: **Fable** can be picked from that list. It was reachable before only by typing it in by hand.

- changed: scroll bars follow the theme. The track, the thumb and the square where two bars meet were still drawn in
  the greys the underlying toolkit ships with, on nearly every scrollable surface in the app. The thumb sits several
  steps lighter than the groove it slides on, so it stays visible rather than merely correct.

- changed: the plugins are painted in the same colours as the rest of the cockpit. The repaint reached the app but
  not the plugins that draw their own surfaces, so several were still finished in the old orange: the prompt
  palette's search spark, the thin progress line above an issue list, the stripe down a workflow step. Buttons,
  labels and boxes inside a plugin now take their shape from the same place the app's do, so a plugin's dialog no
  longer reads as a window borrowed from another program.

- changed: the workflow canvas is retuned. A step's leading stripe says what kind of step it is, and the plain one
  used to be a muted blue — fine beside an orange accent, and a near-copy of the accent once that turned blue, so a
  trigger stopped standing out among ordinary steps. It is a neutral slate now. The dotted background, the wire
  labels and the ✕ that removes a connection follow the theme as well, instead of each holding a colour of its own.

- changed: buttons, text fields and dropdowns are drawn to one shape. A field and the picker beside it are now the
  same height with their text on the same line, so a form of labels and controls lines up instead of stepping. A
  field also sits a shade lighter than the window rather than cut into it, which reads as something you type in.
  Buttons answer the pointer by brightening their edge and only move their surface when you actually press them, so
  a row of them stays still while you cross it. A dismissing button — Cancel next to a confirm — carries no chrome
  until you hover it, which leaves one obvious answer in a dialog's footer.

- changed: a setting that is on or off is now a switch you can see the state of at a glance. "Isolate in a git
  worktree", in both the new-session dialog and the project editor, is a track the knob slides along instead of a
  tick box. Lists of options you pick from are still checkboxes, because a list is not a set of switches.

- changed: every dialog now says its name once, at the top, in a bar of its own. The name is at heading size with —
  where the dialog has one — a line under it saying what the dialog is for, so opening one tells you what you are
  looking at before you read a single field. Several dialogs used to print their name a second time inside their
  content, at a different size, directly under the bar that already said it; two others, the project editor and
  "Resume later", showed the operating system's title bar while every other window showed the cockpit's own. The
  main window keeps its single compact line, now with the accent dot in front of it.

- changed: the cockpit is blue. The accent that runs through buttons, links, focus rings and the active session's
  border moved from the old orange to a blue, and the surfaces behind it went a shade deeper, so a panel now reads as
  sitting on the window rather than beside it. A session that is busy is marked in cyan instead of blue, because blue
  is now the colour of everything you can click — the other status colours (amber waiting, green done, purple working
  in the background, red failed) are unchanged and still mean what they meant.
- changed: colours that had been written into individual screens — the markdown in a reply, the microphone level
  meter, the badge on an isolated session, the green and amber status lines in a provider's settings — are now taken
  from the theme like everything else. They were the places that would have stayed orange while the rest of the
  window turned blue.

- changed: taking a screenshot on macOS no longer opens the system crosshair. It reads every display straight away
  instead, so what comes back is the whole desktop rather than a region you had to drag first — the selection
  becomes the cockpit's own. Screen Recording permission is still asked for once by macOS; until you grant it,
  nothing is captured, and the cockpit now says that is what may have happened rather than assuming you cancelled.
- changed: taking a screenshot on Windows no longer opens the Snip overlay and no longer touches your clipboard.
  The cockpit used to launch Windows' own snipping tool and then watch the clipboard for a picture that had not been
  there before, because the overlay reports nothing back. That guesswork is gone, and with it the two-minute wait, the
  clipboard you had something else on being overwritten, and a snip that happened to match what you already copied
  being read as a cancel. It now reads the screen directly, in a moment.
- changed: taking a screenshot on Linux no longer opens your desktop's own screenshot dialog. Pressing the key used
  to hand you whichever form your desktop ships — on KDE an Area dropdown, a Delay spinner and a Take button, three
  clicks before anything was captured, and a different UI on every desktop. The cockpit now asks the desktop for the
  screen itself and gets it in a moment, with your consent asked once and remembered. A desktop that has no
  screenshot support at all now says so on the button instead of failing when you press it.
- changed: every link the cockpit opens for you — in a reply, in the terminal, on the About screen, in the plugin
  store, and the release page behind the update banner — now goes through one place, so all of them apply the same
  rule: only a plain web address is handed to your browser, and a browser that will not start never takes the
  cockpit down with it. The release page was the one that had no such check.
- changed: an Autopilot run started from a YouTrack or GitHub issue now moves that issue's stage itself as it
  progresses — to an in-progress stage when it starts, and a review stage when it reaches merge-ready —
  instead of relying on the CEO to move it by hand (which it did not always do, so a run could sit on the
  backlog while it worked). A blocked or stopped run is left where it is, and the final merge stage still
  stays yours. Each tracker maps these to its own stage names.
- changed: when an Autopilot worker gets stuck it now consults the run's CEO first, instead of interrupting
  you directly. The CEO — which has the plan and can read the code — answers most questions itself (a
  convention to follow, a reasonable default, a design call within the plan), relayed straight back to the
  worker so the run keeps going without you. Only a decision that genuinely needs you — an irreversible
  choice, a missing credential, a business preference — is escalated to you, and better phrased. A per-step
  limit stops a weak model looping on questions.
- changed: Autopilot is more reliable and faster to plan. An approved run no longer stops mid-way to ask a
  question it could answer itself — for anything the plan did not spell out, the step agent now makes a
  reasonable assumption that follows the codebase's existing conventions and notes it, keeping the run
  autonomous rather than waiting on you. The CEO also plans quicker: it is handed only the tools it needs
  instead of every tool in the cockpit, and searches the code deliberately (a scoped read) instead of
  sweeping the whole repository, so planning uses less context and stalls less.
- changed: an Autopilot run now lets you name the folder it works in, right where you name the run — pick a
  recent or pinned folder (the same ones the New-session dialog remembers) or browse to one. A run planned
  from a YouTrack or GitHub issue no longer needs a session open on a repository to know where to work, and
  the CEO can propose the folder for you to confirm. A folder that is a git repository still isolates each
  step in its own worktree; a plain folder — an admin task with no repository — now runs in it directly
  instead of failing at the first step.
- changed: a local model whose runtime can't do tool-calling no longer just fails a tool-enabled turn. When
  the model rejects the request because its chat template can't handle tools (seen with some LM Studio GGUFs),
  the session says so plainly and retries that turn once without tools, so a plain question still gets an
  answer — with a visible note that tools were off for that turn. Turn the profile's MCP servers off to stop
  offering them at all.
- changed: the plugins that ship with the cockpit (the Claude provider and the rest) are now ordinary,
  store-updatable plugins that simply come pre-installed. They are put in place once, the first time
  they appear, and after that a newer version arrives through the plugin store like any other plugin's —
  a new app build no longer replaces or rolls back the version you are running, and a plugin you
  uninstalled stays gone instead of quietly returning on the next start. If a provider plugin ever fails
  to load after an update — for example it is waiting for you to re-approve it because its files changed —
  the session now says so and points you to the plugin manager, instead of failing with a cryptic "no
  such provider" message.
- changed: the chat transcript (SDK and local-model sessions) got an identity and look pass — each
  reply shows the model's avatar and name and your own messages a "You" label, a fresh session shows a
  model card (name, provider, connected tools) instead of a bare "Ready" line, tool steps and thinking
  read as quiet chips, and a tool's allow/deny outcome now sits inline after the command instead of on
  a line below it.
- changed: the SDK session header is calmer — the model, effort and permission-mode pickers fold behind
  one settings icon, and Stop moved down beside the message box and only appears while the assistant is
  working.
- changed: a consent request now dims the whole session and shows the Approve/Deny card centred on top,
  instead of a small banner wedged above the terminal. The old banner changed the content's height when
  it appeared and cleared, so the terminal (or transcript) visibly jumped; it was also easy to miss. As
  a full-pane overlay nothing shifts underneath and it is unmistakable that the session is waiting on
  your decision (AC-47).
- changed: the Release workflow now builds its notes from the changelog and rolls `[Unreleased]` into
  the tagged version after a successful release, instead of publishing only the auto-generated commit
  list.
- changed: the New-session folder quick-pick is easier to keep tidy — each remembered folder has a ✕ to
  forget it, a divider separates your pinned favourites from the recent folders, and the recents list is
  capped at the five most recent (favourites stay unlimited and unaffected).
- changed: when message timestamps are on, the time for your own messages and for each tool step now sits on
  the same line as the "You" label or the tool name, instead of stacked on a separate line above the row — so
  the transcript reads tighter.
- changed: the YouTrack and GitHub Issues dialogs open wider, with a divider you can drag between the list and
  the details. The details side now leads with the issue itself — title, its state and repository as chips, a
  link button, and the description — with the actions in one fixed row that no longer rearranges itself
  depending on what happens to be installed or running. The prompt that will be handed to a session sits under a
  "Prompt preview" you open when you want it, rather than taking up half the panel on every issue you click.

### Fixed

- fixed: "Track an issue in this session" now shows only the issues from the YouTrack (or GitHub) project your
  project is actually linked to, instead of every project on the instance once that instance had no default
  project of its own. The full YouTrack and GitHub Issues dialogs already respected the link; the session picker
  quietly did not.
- fixed: clicking the tray icon after the cockpit's window had really closed took the whole app down. A closed
  window cannot be shown again, and the tray's Show did it anyway — from an event handler with nothing to catch
  the failure, so the process simply died. The cockpit now forgets a window once it is closed, which is what the
  tray click, the tray menu's Show and the screen lock each already checked for.
- fixed: the log no longer throws away the run you want to read. It is emptied at every start so the live one
  stays readable, which also meant starting the cockpit again to find out why it had vanished was itself what
  destroyed the evidence. The run before this one is now kept beside it as `cockpit.log.previous` — exactly one,
  overwritten each start, so nothing accumulates.
- fixed: a cockpit that is simply gone the next time you look now says so in its log. Every way the app itself
  ends — the window closing, Quit from the tray, Windows ending the session, the teardown that follows — writes a
  line as it goes, and the run starts with one naming its version, process id and arguments. A log that ends in
  ordinary activity with none of those lines after it means nothing inside the app asked to stop, which is the
  difference between the cockpit closing and the cockpit being ended from outside.
- fixed: a row in the Managed worktrees dialog no longer draws its owner and path underneath the buttons on its
  right — both lines now shrink and trim to the room the row actually has, with the full text on hover, so a long
  session name or a deep path cannot push anything out of view. The dialog is also wider, and keeps a minimum size
  so its buttons stay reachable when you make it smaller.
- fixed: an agent can now remove a worktree it made for itself, through its own "isolate this task" tool, even while
  its own session is still open — the guard that (rightly) refuses to remove the worktree a session is actually
  running in was refusing that case too, which made the tool's own "clean up when a task is done" description
  impossible to follow. The worktree a session runs in stays off limits either way, including to that session's own
  agent.
- fixed: a worktree an agent created for itself mid-session (through its own "isolate this task" tool) is now
  released when that session's pane closes, the same as a worktree the New-session dialog made. It used to sit on
  disk until the next cockpit restart, because closing a pane only ever released a worktree the pane itself had
  created.
- fixed: removing a worktree in Cockpit now really means it is gone from disk, not just off the list. A folder git
  can no longer recognise as a working tree — its own administration corrupted or pruned out from under it — is now
  deleted for real once Cockpit can prove nothing is lost: no uncommitted or untracked files, and no commit that
  exists only there. When that cannot be shown, the folder is left in place exactly as before, with the same notice
  explaining why.
- fixed: an agent can now clean up a worktree left behind by a session that has since crashed or closed, instead of
  only ever being able to touch worktrees from its own session. A worktree whose owning session is still running is
  still refused, as is one whose liveness cannot be determined at all.
- fixed: the log no longer claims every minute that the dictation worker was killed for being idle. It said so
  whether or not a worker was still running, so a single quiet stretch filled the log with the same line over and
  over — and the "5 min" in it stopped being true after the first one. The message now appears once per actual
  shutdown and states how long the worker really sat idle.
- fixed: when the dictation worker dies, the failure now carries the last lines the worker wrote about itself
  instead of only "the process exited unexpectedly". Model, runtime and out-of-memory complaints reach the log
  rather than a pipe nobody read, so a dictation that falls back to the slower CPU backend can be explained
  afterwards instead of guessed at. The same goes for the calibration run.
- fixed: a transcript cleanup that was cancelled because the recording itself was thrown away no longer reads as
  a warning. It is a normal outcome, and dressing it as a fault made real failures harder to spot.

- fixed: the project editor's server dropdown no longer requires closing and reopening the dialog to notice a
  server you just created (or removed) through the "Servers…" button. It now shows the new server immediately,
  keeps a selection you already made when other servers change around it, and falls back to no selection rather
  than a silently stale one if the server you had picked disappears.
- fixed: an MCP server you sign in to with a browser (Depot) no longer disappears from a running session when its
  access token expires. The session is now pointed at a local address the cockpit answers, and the cockpit puts a
  freshly renewed token on each call as it passes through — so the token's lifetime is no longer the session's
  lifetime, and a sign-in that has genuinely run out answers the call with a readable reason instead of taking the
  server and all its tools out of the session for good. As a side effect no access token is written into a session's
  config file any more.
- fixed: a session could start on a token that was minutes from expiring and lose that server minutes later. A
  session now starts on a token that will outlast the sitting, renewing it first when it will not. If a server's
  tokens are simply too short-lived for that and the local address could not be set up either, it is left out with
  the reason rather than added and lost while you are working.
- fixed: a server rejecting the cockpit's credential — a sign-in revoked at the other end, or two sessions racing to
  refresh — used to leave that credential in place, so every later call presented it again and the server was gone
  for the rest of the session. A rejection now renews the credential and sends the call once more.
- changed: when a server cannot be used, the cockpit now shows you a notification saying what is wrong and what to
  do about it — once, when it happens, rather than repeating on every call. A server that is simply unreachable no
  longer sends you through a sign-in that cannot help, a server you never signed in to is not described as one whose
  sign-in expired, and a server whose tokens are too short-lived says exactly that instead of asking you to sign in
  again for another one just like it.
- fixed: several sessions starting at once could each renew the same sign-in, which on a server that issues one-use
  refresh tokens can invalidate the authorization outright. One renewal now runs at a time and the others use its
  result.

- fixed: a session no longer reads as finished while work it started is still running. A sub-agent that outlives the
  turn keeps the session showing that it is working in the background, and a backgrounded shell holds the "session
  finished" notification back until it ends. The status used to flip to done the moment the main turn did, then
  flicker between working and done for the rest of it.

- fixed: opening the GitHub Issues dialog from a project that is linked to a repository now actually opens on that
  repository. It always fell back to showing every repository instead, so the link made no difference to what you saw.
  Narrowing the list by label no longer hides that repository either, so the preselection cannot be sidestepped.

- fixed: filtering GitHub issues by a label whose name contains a comma returned nothing. GitHub reads that
  parameter as a list, so the name was split into two labels that do not exist. Such a label is now matched locally
  instead, which cannot look beyond the first page of results — the list says so when it is capped.

- fixed: the YouTrack dialog built a broken query for a status field whose name contains a space, such as a board
  using "Kanban State". Only the value was quoted, so the field name fell apart and the filter quietly returned the
  wrong set.

- fixed: renaming an MCP server — or a Depot connection — no longer costs you its sign-in. The token was filed
  under the server's name, so saving a new name left the old sign-in behind: unreachable, still holding a refresh
  token, and the row reporting "sign-in needed" over a credential that was sitting right there. A server is now
  identified by something you can't edit, so the name is back to being just a label. Two servers pointing at the
  same host are covered too: swapping their names used to hand each one the other's credential, which meant a token
  could be presented to an endpoint it was never issued for. Nobody has to sign in again after updating — sign-ins
  you already have are carried over to the new arrangement on first launch.

- fixed: command output in a Linux terminal pane no longer comes out as a staircase. `ls`, `git status` and anything
  else that ends its lines with a plain newline was drawn one row down but never back at the left edge, so each line
  started where the previous one ended and long ones broke mid-word. The pane's terminal was being created without the
  line disciplines a terminal is supposed to have — echo, line editing, Ctrl-C as a signal and the newline translation
  were all switched off, and interactive shells only masked it by configuring the terminal for themselves. Windows was
  never affected.

- fixed: a pane's conversation no longer goes missing when the cockpit restarts. Panes came back after a crash, but
  resuming one was rarely on offer — starting a session wrote a blank conversation over the saved one, so the thread
  was still on disk yet unreachable, and every ordinary restart cost you the same thing. A saved conversation now
  survives any restart, crash or clean, and keeps surviving until the newly started session reports one of its own,
  so reaching for "Start fresh" by mistake no longer throws the old thread away. It is let go only when the new
  session runs under a different profile or working directory, where resuming it would have meant reopening a
  conversation somewhere it never ran.
- fixed: clicking "Choose…" next to a Depot memory row to pick a project could fail with `No enabled MCP server
  named "Depot: Depot"` even while signed in and with connections configured — picking a project (and the same
  reachability check a typed slug already got) now reaches a plugin's own server the same way the picker's
  acceptance check already did, without waiting for the project to be saved first.
- fixed: a Codex TTY session's status dot no longer gets stuck reading "idle" for the whole session — it now
  moves between busy and done as Codex actually works, the same as Claude's already did. The read-aloud feature
  also no longer speaks Codex's in-progress commentary, only its settled answer.
- fixed: a worktree whose repository folder had disappeared (a rare case, but one with no workaround once it
  happened) could no longer be removed from Managed worktrees — Remove failed with "Could not run 'git' — is it
  installed and on PATH?", a diagnosis that sent you checking your git install for a problem that was never there.
  Remove now drops it from the list; its folder is left on disk untouched and you're told so if it still held
  anything, so "removed" is never mistaken for "discarded". Reattaching such a worktree to a new session no longer
  fails either.
- fixed: an OAuth-protected MCP server (Depot, for example) used to need a fresh browser sign-in about once an
  hour, even at the start of a brand-new session — the server never handed out a refresh token, so there was
  nothing to renew with once the access token expired. The cockpit now asks for a refresh token whenever the
  server supports one, and one sign-in lasts until you sign out yourself. A server that never advertises the
  richer scope keeps working exactly as before. An optional per-server "OAuth scopes" field (next to the OAuth
  authority/client id fields) lets you override what gets requested for a server with its own requirements.
- fixed: two cockpit instances running at once (a development build alongside a packaged one, for example) no
  longer silently fight over the same global hotkey. Before this, both could report their push-to-talk or
  screenshot key as "armed" while only one of them — or neither, on some desktops — actually reacted to it, and
  closing the instance that did required restarting the other to get the key back. The cockpit now claims a
  hotkey for itself before arming it; an instance that loses that claim shows a toast saying another cockpit
  instance already has the key, rather than pretending it worked, and picks the key back up on its own the
  moment the other instance releases it — no restart needed.
- fixed: a delegated (headless) Claude session could end up with more MCP servers than intended — narrowing the
  request to fewer servers, or to one the profile advertised but could not actually mount, used to drop the
  `--mcp-config` flag entirely, and the `claude` CLI then fell back to its own full user/project configuration
  (including any claude.ai account connectors you have signed into, like mail or other write-capable services)
  instead of the empty set the narrowing actually produced. A headless session now always gets exactly the
  servers it resolved to, never more — an interactive session you drive yourself is unaffected and keeps
  layering the cockpit's servers on top of your own configuration as before. A profile that advertises a server
  it cannot actually reach now says so in the log instead of silently handing you fewer tools than promised.
- fixed: the window-picker test suite no longer fails depending on which windows happen to be open on the
  machine it runs on — it stopped asserting that no window is ever reported larger than the screen, which
  Windows never guaranteed in the first place (a window dragged partly off-screen legitimately has bounds
  sticking out), and relies instead on a deterministic check that an off-screen window is still cropped and
  offered correctly.
- fixed: several widgets (a markdown link, the mic level meter, a handful of plugin loading bars and canvas
  controls) had kept the accent's old, lighter shade in their own fallback colour instead of picking up the
  darker one the theme moved to — so they now draw the same accent as the rest of the cockpit again.
- fixed: a Claude SDK session started with no explicit model (Auto/default) showed an empty Model live-control,
  while effort and permission mode both showed theirs. The control now seeds itself from the model the session
  actually started under, reported once by the provider at connect time — it never overrides a model you
  picked yourself, and never talks a choice back to the provider that it did not make.
- fixed: an unticked checkbox now sits on the cockpit's own dark surface with its own hairline border, instead
  of a barely-there transparent box outlined in the operating system's default translucent white.
- fixed: a progress bar's groove — the plugin store's install/update bars and the voice overlay's model-download
  bar — now sits on the cockpit's own sunken-inset colour instead of a translucent white left over from the
  framework's default theme.
- fixed: a terminal session's and a local model's own tool loop now drop their per-session MCP credential when they
  end, the same way every other session already did. Left running for a long time without this, a cockpit would keep
  a growing pile of dead credentials in memory for panes that had long since closed.
- fixed: a plugin section's chevron, title and header border now fall back to the cockpit's own faint-text,
  primary-text and hairline colours if the theme lookup ever misses, instead of a plain grey or white that
  was never part of the palette.
- fixed: the Worktrees dialog's row buttons (Open folder, Reattach, Remove) and a code block's Copy button
  now actually dim to the theme's secondary/faint ink at rest and brighten on hover — three hover rules
  tried to set that colour and never reached the label, so all three looked like plain, undimmed text the
  whole time.
- fixed: the planning brief told the planner that a profile's model list ran from lighter and cheaper to heavier and
  more capable, while it actually ran the other way round. A planner following that instruction to "pick the cheapest
  model that can do the job" was reading the expensive end of the list — in a measured pilot run, 89% of every token
  spent went to the second-dearest of the four models on offer and the cheapest one was never reached for at all. The
  roster now follows the order the provider itself declares, and where a provider declares no order the brief says so
  rather than inventing one.
- fixed: the cost shown for a session was far too high, because the session's whole spend was counted again on
  every turn. The figure the CLI reports alongside each answer is what the session has cost so far, not what
  that one answer cost, so adding those figures up charged every earlier turn a second time — a two-turn
  session read about double its real cost, and a nine-turn one several times over. The meter beside the
  session status, its hover breakdown, and the usage trail written to disk now follow the newest reported
  total rather than a running sum. Token counts were never affected and are unchanged: those really are
  per-turn, which is precisely why a plausible token count could sit next to a wrong amount without anything
  looking odd. Figures already written to the usage trail stay as they are; the correction applies from here
  on, so a session you have open now will read differently from one recorded yesterday.

- fixed: a managed worktree whose folder was emptied but never deleted can be removed again. When a removal cleared
  the checkout but could not delete the folder itself — a handle Windows was still holding, say — what stayed behind
  was a row for a worktree that is no longer one. The panel called it "Uncommitted changes" about a folder holding
  nothing, "Clean up finished" skipped it because the folder was still there, and Remove failed every time with
  git's "is not a working tree", so the row could never be got rid of. Such a row now reads "No working copy", the
  sweep takes it along with the ones whose folder has gone, and removing it drops the entry and clears the empty
  folder out of the state directory. Closing a session no longer creates one either: teardown drops the record
  instead of keeping it for review. Anything still on disk in such a folder is left exactly where it is, and the
  branch survives the removal as it does every other one.

- fixed: the lock screen and an empty Sessions workspace still stood in for the brand with a tile carrying the
  letters "AI". Both now show the same mark the title bar and the About dialog carry.

- fixed: the working copy a delegated task is editing in is no longer treated as abandoned. A task you hand to
  another profile runs without a tab of its own, and the cockpit counted "which sessions are running" from the tabs
  alone — so a git worktree such a task made for itself looked like one whose owner had gone. Its row in the
  managed-worktrees panel showed as free: Remove was offered on it, "Clean up finished" swept it whenever it
  happened to be clean at that moment, and a new session started in that folder took it over. Each of those would
  have pulled the working directory out from under a sub-agent that was still running there. All three now see the
  task as running and leave the worktree alone, the same way they already did for a session with a tab.

  And once the task is done, the worktree is handed back there and then — when you stop it, when it runs past the
  time its profile allows, and once its session has sat unused long enough to close — instead of waiting for the
  next start of the cockpit to notice. What happens to it is what happens when you close a session tab yourself: a
  worktree with nothing left in it goes, taking its branch when that work has already landed on the branch it was
  forked from, and one that still holds uncommitted work is kept and listed for review.

  Two things follow from this that are worth knowing. A delegated agent can no longer delete its own worktree
  part-way through its task — the cockpit now counts that task as running, so worktrees it makes and finishes with
  along the way stay until the task ends, when they are cleaned up together. And a task the cockpit reports an
  error on keeps its worktree until the next start: that report does not always mean the session has ended, and
  removing a working copy out from under something still using it is the worse mistake of the two.

- fixed: a dialog can no longer put its own buttons out of reach. Configuring an MCP server whose name clashed with
  one the cockpit already runs left Cancel and Save off the right-hand edge of a window that could not be resized, so
  the server you had just filled in could not be saved. The cause was never the height it looked like: a message
  whose length comes from your data shared a column with the buttons, and a column does not clip, so the buttons
  were laid out past the edge and the window cut them off.

  Every dialog was then swept for the same shape, with each text it lays out driven far past any length it would
  really carry, and three more had it. Managing profiles pushed Cancel and Save out and squeezed Remove to
  nothing when a status message named several profiles, and did it again when asked to confirm removing one. The
  list of delegated tasks put Stop — the only way to end a running task — past the edge for a long enough task
  name. And a plugin asking you to confirm something could carry its own button off the dialog with a long
  enough label. Those texts now wrap and shorten, with the whole message on the tooltip, because the text is the
  one thing on such a row that can afford to give way.

- fixed: dialogs now fit the screen they open on. A dialog is centred on the cockpit with nothing to drag it back
  by, so one designed for a desktop opened with its buttons past the bottom edge of a 768-pixel laptop panel and
  there was no way to reach them. Three of them already shrank to fit — the plugin store, managing profiles and
  managing stores — while the rest, the project editor at 760 tall among them, did not. All of them do now,
  including the windows a plugin opens.

  A dialog that sizes itself to its content is capped rather than resized, since there is no size to shrink, and
  the form inside it scrolls. That settles what used to happen when something long arrived in one: a git error a
  page long in the clone dialog, a plugin's install path in the consent prompt, or a caller's explanation above
  the password boxes would grow the window off the bottom of the screen. A dialog with a size of its own is
  shrunk to fit and keeps no cap, so you can still drag it larger than the screen if that is what you want.
- fixed: Autopilot's "Needs you" state could leave you with no way to answer. With more than one run active, the
  pane could keep showing a still-running run's session while the badge lit up for a different run waiting on you —
  a notice with no path to the run it was about. The badge now takes you to the run that needs you, and clicking it
  again steps through the others if several do at once. The blockade panel also gets its own scrollbar, so a longer
  question — several numbered options plus advice — no longer overflows the pane and pushes the answer box out of
  reach.

- fixed: the transcript no longer stops following the newest message for no reason you did anything to cause. Showing
  the "Thinking…" indicator, the "starting" banner, a usage warning or a pending-resume notice all resize the
  transcript's own visible area without adding a single message to it — and that resize alone was read as if you had
  scrolled up by hand, since it moves the same numbers a real scroll does unless the box itself is checked too. A turn
  with several tool calls flips the "Thinking…" indicator on and off many times over, so the transcript could quietly
  give up on the newest message well before the turn had finished, with nothing you did to explain it. It keeps
  following now regardless of how many times those rows come and go; scrolling up on purpose still pauses it and
  scrolling back down still resumes it, exactly as before.

- fixed: the cockpit's audit trails are no longer readable by every account on the machine. The files recording
  which commands you approved, which prompts sub-agents were given, what one agent sent another, and what your
  sessions spent were created with whatever the system's default permissions said — on a stock Fedora, that means
  world-readable. They hold free text, so a command you approved or a prompt you sent could name a token, a path or
  a customer, and the value of such a record is exactly that nobody else can read it.

  New trails are created readable and writable by you alone. The trails already on disk are put right the next time
  the cockpit starts, so a machine that has been running it for a while does not stay open and does not need you to
  run `chmod` on our behalf. Only the cockpit's own trails are touched — a file it did not write keeps whatever
  permissions you gave it. On Windows this changes nothing: there are no permission bits of this kind, and the
  per-user application-data folder is the boundary that does the same job.

- fixed: an open window no longer stops the rest of the cockpit. Every session and pane lives in the one main
  window, so anything opened over it — projects, MCP servers, profiles, worktrees, the plugin store, options, a
  plugin's own issue list or workflow manager — took every running session down with it. An agent asking for
  permission could not be answered at all, because the place to answer it is a banner in the pane behind the
  window in front; the only way out was to close what you were working in and lose what you had typed into it.

  Those windows now open beside the cockpit instead of over it. You can read a running session, answer an agent,
  and go back to the window you left open with everything you had filled in still there. Asking for one that is
  already open brings that window to the front rather than stacking a copy that would save over the first — for
  the cockpit's own windows, and for a plugin's where the plugin says which of its windows are one of a kind.
  YouTrack's issue list is one; the issue picker it opens from a session's header is one *per session*, since
  two of them are about different sessions and folding them together would track the issue against the wrong
  one.

  What stays as it was, deliberately: confirming a removal, typing a password, trusting a plugin before it is
  installed, and choosing what a restore overwrites. Those are answered in seconds, and none of them may be left
  half-answered while something else carries on — so they still hold everything until you answer.

  Locking the screen still covers the whole application. The lock holds the main window, and these windows sit
  beside it rather than inside it, so they are taken off screen while it is up and put back — with their contents
  — once you have unlocked.

- fixed: a sign-in on an OAuth-protected MCP server no longer tells you to check a browser window that was never
  opened. When the server's own discovery went wrong, the cockpit stopped before it knew where to send you — and
  then reported it as a browser you had failed to finish with. The three ways a sign-in can stop now read
  differently: one that never reached a browser at all, one where the cockpit handed the sign-in over and nothing
  ever came back, and one where the browser did come back but no usable credential came with it — including when
  you decline the sign-in yourself. None of them shows what actually went wrong, which would risk putting the
  server's response on screen; each says where to find it.

  Each says only what the cockpit can see. Handing the address to your desktop is the last step it can observe —
  whether a window then appeared is not something it can know, and it no longer claims to. A sign-in that nothing
  takes now gives up and says so, instead of waiting indefinitely for a browser that will never answer.

  And the log is findable now. Several places in the cockpit send you to "the log" — a sign-in, a hotkey that could
  not be registered, a screenshot shortcut that did not take — and none of them, nor anything else in the app, ever
  said where it is. **System diagnostics** under Options now names the file, next to the crash logs it already
  listed, so the panel you were already meant to copy from carries the path too.

  The reason itself goes to the log, and the line that carries it has stopped saying the opposite of what happened:
  a sign-in you started and watched fail was recorded as routine background housekeeping, under a sentence stating
  the cockpit had not asked you — on the one path where asking is exactly what you did. It is a warning now, and it
  is written even when the sign-in fails quietly, so the log the message points you at is never empty.

- fixed: a plugin update could be applied while the cockpit was still running the plugin it replaces. An update is
  deliberately held back until the next start, because that is the one moment nothing is loaded — but the step that
  *reads* which plugins are installed was applying the held-back ones on its way past, and that read runs after
  every enable, disable or removal, and by itself every fifteen minutes while the cockpit looks for new versions.
  A plugin could therefore be swapped underneath itself, at a moment nobody asked for and with nothing said about
  it. Waiting updates and removals are now applied at startup and nowhere else, which is what they always claimed.

- fixed: removing a plugin that had an update waiting did not remove it. The waiting update was applied first, and
  applying it replaces the plugin's folder — the note recording the removal was inside that folder, so it went
  with it. The plugin came back at a version you had just decided not to keep, saying nothing. Removing a plugin
  now discards an update waiting for it.

  Changing your mind still works: installing a plugin again after asking for it to be removed cancels the removal.
  It comes back asking for your approval, the way anything whose bytes you have not approved does — it does not
  quietly return switched off, and it does not quietly return already trusted.

  A removal that could not be carried out also no longer undoes itself. Deleting the folder is best-effort — a file
  still open leaves it for the next start — and a plugin in that state was found and loaded again on every start
  after it. A plugin you removed now stays gone from the moment you remove it, whether or not its folder went.

- fixed: **Update all** ended a batch that lost a plugin with "the rest failed — see the message above", and there
  was no message above: the store shows one line at a time, so each failure had already been written over by the
  next plugin, then by the catalogue reloading, then by that summary. It names the plugins that failed instead.

- fixed: text boxes and dropdowns went back to the stock Fluent palette the moment you hovered or typed in them —
  a focused input turned black and grew a two-pixel ring, and a hovered picker took on a translucent dark fill,
  none of which are colours this theme uses. Hovering and focusing now leave a field's own fill and border alone.
  The most visible symptom was the Insert prompt search bar, which asks for no box at all and was drawn as one
  anyway.

- fixed: the flow name in the workflow editor answers to the pointer and to focus again. It is a text box you can
  type in rather than a label, and it had no way of saying so once the fix above took away the stock highlight it
  had been borrowing — so it now carries a border of its own that stays invisible until you reach for it. The
  toolbar it sits in is two pixels taller for that, and no longer changes height when you click into the name.

- fixed: the bottom row of a terminal pane could be drawn where the pane had no room to show it, so a session's
  last line was simply absent — and nothing said so. A task list that ends one entry early looks like a task list
  that ended. The terminal deliberately keeps its row count steady through the small height changes the surrounding
  chrome makes, instead of resizing the session every time a border thickens by a pixel; but it held steady in both
  directions, so a pane that had just become a fraction too short kept a row it no longer had the height to draw.
  It now only ever holds a row count the pane can actually show: growing into new space is still damped, losing
  space takes effect immediately.

  Zoomed all the way out, where a row of text is shorter than the margin being held steady, that margin now gives
  way to the row — otherwise the terminal would stop growing into space that opened up and leave a strip of the
  pane permanently unused.
- fixed: **Update all** in the plugin store offered to restart the cockpit as soon as the *first* plugin of the batch
  was done, while the rest were still downloading. Taking it up there restarted the app mid-batch, and the plugins
  that had not had their turn were silently left on their old version — with a banner that had just said the update
  was finished. The restart is now held back until the whole batch is over.

- fixed: a second plugin install could be started while one was already running — from the version picker in the
  detail panel, or from Install from zip, or from the catalogue on top of a zip install that was showing no sign
  of itself at all. They reach the same unpacking step, so two of them could unpack over each other into the same
  folder. Those buttons are now dead for as long as an install is in flight, and a zip install shows the same
  overlay as the rest instead of running invisibly.

  The last way in was the file picker. With **Install from zip** waiting on a file, nothing was running yet, so an
  install could still be started from the catalogue — and the two met when the picker came back with a path. The
  picker now holds the store dialog it was opened from, the way the picker for a store folder beside it already
  did, so the catalogue is out of reach behind it. Underneath that, unpacking is claimed by one install at a time,
  so whichever arrives second does not start rather than unpacking over the first.

  Underneath that, the "the store is working" signal used to be cleared by whichever step finished first. Every
  install ends by reloading the catalogue, and that reload cleared the signal while the install around it was
  still going — which let the restart offer and the install buttons come back mid-install. It now stays raised
  until the outermost piece of work is done.

- fixed: installing a plugin, or updating all of them, showed almost nothing while it happened — a line of text in
  the footer and a search box that stopped responding. The store now covers its catalogue while it works and says
  what it is doing: which plugin is being installed, and for **Update all**, how far through the batch it is. The
  footer line keeps working as before. There is no percentage for a single plugin, and deliberately so: the download
  arrives in one piece, so a bar claiming progress within it would be inventing it.

- fixed: the MCP servers dialog could put its Cancel and Save buttons out of reach, so a server you had just
  configured could not be saved. It happened whenever the dialog had something to tell you — the notice naming the
  servers it hid because the cockpit already runs one by that name — because that notice shared its space with the
  buttons and took as much width as its text wanted, pushing them off the edge and leaving the half-finished notice
  as the only thing still visible. The notice now wraps into the room that is left over and the buttons keep theirs,
  so neither the length of the message, the sign-in method a server uses, nor the number of custom headers you add
  can move them. The window can be resized now as well, since what it holds grows with the servers you add.

- fixed: in the New session dialog, a plugin's option label ran over the control beside it — "Permission mode" came
  out cut off and sitting on top of its own dropdown. The label column now sizes to the longest label the plugin
  declared instead of to a width chosen for a shorter one, and the rows still line up as a single column. A plugin
  that writes a sentence for a label gets an ellipsis and the full text on hover, rather than squeezing its own
  control off the row.

- fixed: radio buttons — the two that choose between a remote store and a local folder — drew in the system blue
  instead of the cockpit's accent. The two colours are close enough that it passed an eyeball test, and nothing
  connected them: the day the accent moves, that control would have stayed behind.

- fixed: the trails the cockpit keeps beside your settings — what you approved, what was delegated, what agents sent
  each other, what each session spent — are now created readable only by your own account. On Linux and macOS they
  were created at whatever the system default allowed, which on a stock Fedora means any account on the machine could
  read them, and those files hold the commands you approved and the prompts your agents were given.

- fixed: a release candidate could be published as if it were the release. Any tag beginning with a `v` started the
  full release build, so a `v1.2.3-rc.1` — or a typo like `v1.2` — produced a normal release that took over "latest"
  on GitHub, and consumed the pending release notes on its way out, leaving the real release that followed with
  nothing to show. Only a plain `v1.2.3` starts a release now; anything else stops the run before a release exists
  and before the notes are touched.

- fixed: a workflow run that failed was reported in the amber the cockpit uses for "waiting for you" rather than in
  red. A run that broke is not waiting for anybody, and in a list of runs the two looked the same.

- fixed: the file headers in a session's diff came out a flat grey instead of the theme's text colour. They asked
  for a colour that has never existed under that name, so the lookup could only ever miss and fall through to a
  value written beside it.

- fixed: the "needs you" badge, the "the CEO is working…" band and the number inside a step's dot were lettered in a
  near-black mixed for the old orange. They sit on bright fills, which is the one place the theme's white cannot be
  read — there is a colour for exactly that now, and it is the same one in all three places.

- fixed: the offer to pick a session up again when its allowance returns now actually appears. It was only ever made
  on the reading that first passed the warning line, and only if that reading already showed the allowance fully
  spent — but an allowance climbs to spent rather than arriving there, so by the time it read 100% the moment to
  offer had gone. In practice the button was reachable almost never. It is now offered as soon as the figure reads
  100%, however gradually it got there, and made once rather than on every poll so a prompt you are part-way through
  typing is not overwritten under your hands.

- fixed: the bar keeps the figure it is showing current. It used to quote whatever the number was at the moment the
  warning went up, so a week that went on filling from 91% to 100% still read 91% — understating exactly the thing
  you would be watching it for. Nothing reappears because of this: a bar you took down stays down.

- fixed: a warning that a newer one wrote over is no longer lost. The bar holds one sentence for every kind of usage
  it reports, so a context window filling up would take the place of a week that is nearly spent — and because each
  figure only speaks when it crosses its threshold, the week had already had its turn and said nothing more. Clear
  the context and the bar went quiet on both. It now keeps what each of them has to say for as long as each is still
  over its line, and falls back to the most recent one still standing rather than to nothing. Dismissing takes the
  whole bar down, including what it was covering — a bar that reappears by itself after you click it away reads as
  the click not having worked — and a figure that drops back and climbs again is news once more.

- fixed: a control you cannot use now looks like one. A disabled button or dropdown kept its label at full strength,
  so the only sign it was unavailable was that clicking did nothing — the theme was setting the faded colour on the
  control while the text was being coloured by a rule of its own that won. The same rule had quietly been undoing
  every other place a control tried to tint its own label.

- fixed: a dropdown you cannot change no longer stands out more than the fields you can. "Provider (fixed after
  creation)" in the profile editor was drawn lighter than the editable fields around it and stepped forward on the
  form; it now recedes behind them, which is what unavailable is supposed to look like.

- fixed: the grey prompt inside an empty field — "Send a message…", "No folder chosen yet…" — is the theme's own
  faint grey again. The rule meant to colour it named a part of the text box that no longer exists, so it had been
  doing nothing and every placeholder in the app was taking the default from the underlying toolkit.

- fixed: a ticked checkbox is drawn in the cockpit's blue rather than the operating system's. The two look alike
  today by coincidence, not by connection — the tick would have stayed behind the day the accent colour moved.

- fixed: a usage warning takes itself down once the thing it warned about is gone. Clearing a session empties the
  context and the very next reading says so, but the bar went on reading "Context is 50% used" until you dismissed
  it by hand — a notice about a window that no longer existed, and clicking it away was the only way out. A warning
  one signal raised is left standing when a different one goes quiet: a week that is nearly spent is exactly the
  warning you would want kept while the context bar comes and goes. Where a later warning had covered one that
  carries an offer to pick the session up again, the bar goes back to saying what that offer is for rather than
  emptying and taking its buttons off screen with it. The offer itself goes when its own allowance rolls over,
  since an allowance back at 5% has nothing to be picked up from; a resume you already scheduled stays, because
  that is a moment you committed to rather than one on offer, and a bar you dismissed stays dismissed.

- fixed: a resume you scheduled is actually sent when its moment arrives. The clock behind the feature was started on
  a thread that has no clock, so it never once ticked: the banner said "Resuming Mon 13:12", the moment came and went,
  and nothing was sent — for every scheduled resume since the feature shipped, not just some of them. Nothing said so
  either, which is why it could sit there unnoticed; a resume that is scheduled, sent, missed or cannot be delivered
  now writes a line you can go back and read.

- fixed: the "Resuming …" line on a session tells you what is actually waiting. It used to be written the moment you
  scheduled something and then never touched again, so it stayed up after the resume had fired and after it had been
  cancelled. It now follows the schedule itself, and appears on its own for a session that is handed a resume already
  waiting on it. Worth knowing what it still cannot do: a resume does not survive closing the cockpit, because the
  session it was aimed at is not reopened — one left over from a previous run reports that it could not be delivered.

- fixed: "Pick another moment", offered when a session has spent its allowance, opens on your own clock instead of on
  UTC. It was filling the pickers with the reset moment as the provider reported it, so anyone east of Greenwich saw a
  time hours too early — and taking the suggestion as it stood scheduled the resume before the allowance had actually
  returned, which is a resume that never fires, or fires straight away. A moment on one of the two nights the clocks
  change is now read at the time you picked rather than at midnight of that day, so an afternoon in late October is no
  longer an hour out.

- fixed: an agent that isolates itself in a worktree no longer moves the branch in the folder it pointed at. Starting
  a session yourself still brings your checkout forward with it — that is the point of it — but a session an agent
  opens against a folder it merely named now starts from the remote's tip and leaves that branch exactly where it
  was. The agent gets the same up-to-date base either way; what it no longer gets is the ability to rewrite a working
  tree in a repository nobody pointed it at. Where the branch holds commits that were never pushed, both kinds of
  session still start from those, because work that exists nowhere else belongs in what a session is built on.

- fixed: the message about a remote that could not be reached no longer repeats what your repository has written
  down as that remote. Git is happy to take a whole URL where a remote's name would go, and a URL can carry a token
  in it — which would have gone straight into a notification and into the answer an agent reads. Only the host part
  survives now, the same way git itself reports its own failures.

- fixed: a global shortcut you switched on that your desktop refused to register now says so in the settings
  screen. It used to read exactly like a shortcut you had never switched on — an empty line, no error — and the
  only sign anything was wrong was the key doing nothing when you pressed it.

- fixed: giving a project a new logo now shows the new one. Clearing the old picture and picking another left the
  card on the one you had just thrown away, because a logo is filed under its project's name and the cockpit went
  on showing the copy it had already read from that name.

- fixed: the picker for a project's logo now offers SVG files, and vector formats generally. It always accepted one
  — a logo that is a vector is drawn to a picture on the way in — but the dialog only listed photographs, so the
  file you wanted was greyed out unless you typed its path by hand.

- fixed: double-clicking while a marking tool is in hand no longer takes the shot. Two quick marks in the same spot
  are two marks; reading the second as "take it" handed over a screenshot you were still working on.

- fixed: pressing Region on the selection surface now puts down whichever marking tool you were holding, not only
  the one that paints over things. Framing something and then pressing Region left you still framing, with the row
  of tools quietly saying so.

- fixed: taking everything after you had picked up a marking tool now lights the Everything button again. What was
  marked out had not changed — it was already the whole capture — so nothing was said about it, and the button sat
  dark while everything was taken.

- fixed: a mark's thickness is now drawn at the size it will actually be. On a scaled display the preview drew
  frames heavier than what got burnt into the picture, so what you checked before sending was not quite what you
  sent.

- fixed: a run that asks for its agent's file tools to stay inside the folder it works in is now refused when the
  profile it runs on cannot promise that — not only when the run has a worktree of its own. Autopilot works this way
  when the folder is not a git repository, and the CEO that reviews a run's work does too: both asked for the folder
  to be the boundary and were answered yes, while nothing checked that the profile behind them honoured it. Three
  providers that ship — Kimi, Gemini and GitHub Models — never state that they keep file access inside the working
  directory, so a run pointed at one is now stopped and told which profile refused, where before it went ahead with an
  agent nobody was watching and the whole disk in reach. Claude and Codex do state it, and a local model states it once
  it is held to the folder, so runs on those are unaffected. A run that asks to be held to a folder but is given none
  is refused too: confinement to nothing is not confinement.
- fixed: the CEO that reviews an Autopilot run's work now runs on the run's own autonomy mode, rather than whatever
  permission mode its profile happened to have saved. A profile stored on the permission-bypassing mode used to hand
  that mode to the reviewer, which switched off the very confinement the run asks for it — so the reviewer read your
  work with more reach than the run it was reviewing.
- fixed: a run whose reviewing CEO never starts now fails the step and says why, instead of waiting for a verdict that
  can no longer come. The run would sit on its first step with the pipeline frozen and nothing on screen to explain it;
  it now reads like any other refusal, naming the profile that could not start.
- fixed: a session you isolate in its own worktree starts on the latest state of the branch it forks from, instead of
  on whatever your checkout last pulled. Nothing fetched before the worktree was made, so a folder you had not touched
  in a while quietly handed every session a base tens of commits old. The branch the session forks from is now fetched
  first and, where that is safe, fast-forwarded, so your own checkout comes along with it.
- fixed: your working tree is only ever fast-forwarded, and only when there is genuinely nothing in it to lose — never
  a merge, never a rebase. A branch with uncommitted changes, one holding commits that are not on the remote, or one
  where the update would land on something git is not keeping a copy of is left exactly as it was, and the session
  forks from it as it stands. That last case is worth spelling out: git declines to overwrite a file it does not
  track, but a file you have told it to *ignore* — the local config, the environment file, the one thing there is no
  second copy of anywhere — it replaces without a word. So the incoming paths are checked against what is actually
  sitting in your folder first, and anything in the way stops the update rather than being written over.
- fixed: you are told what happened to the branch rather than left to discover it. When your checkout was brought
  forward, a notification says so and by how much — it is your folder that moved, after all. When the session forked
  from something older than the remote instead, because the update was declined or the remote could not be reached, a
  notification names what it forked from and how far behind that is where that could be measured. It does not depend
  on the session actually starting: call the start off, or let it fail on a name already taken, and you are still told
  that your own branch is no longer where you left it. An agent that isolates itself through the worktree tool is
  handed the same sentence in the tool's answer. A branch that was already up to date, or that tracks nothing at all,
  stays silent.
- fixed: a worktree whose folder you deleted by hand can be removed from Managed worktrees again. git no longer knows
  such a tree, so it refused the removal and the row came straight back — with nothing on screen to say why. The row
  is now cleared away (the branch is kept, as always), "Clean up finished" sweeps one up too, and a removal git does
  refuse — a tree still on disk holding work — says what git said instead of looking like a button that does nothing.
  Closing a session whose folder went the same way no longer parks the entry in the panel either: with nothing left
  on disk to keep, it is let go at teardown rather than held for review that has nothing to review.
- fixed: a session a flow started could never be relabelled by a ticket you linked to it afterwards. Its name is put
  together from the profile and the clock — "Claude — 14:22" — which nobody chose, but it was treated as a name you
  had picked, so the link left it alone. It now stays open to being labelled, the same as a session that was never
  given a name at all.
- fixed: a session that starts without you opening the new-session window now knows which project it works on, so
  everything a project decides — the MCP servers it brings, what a plugin hands a session as it starts — reaches it
  too. Until now only sessions you started by hand had a project, which left it silent exactly where it mattered
  most: an agent running on its own. A delegated task takes the project of the session that delegated it; a run
  inside a workspace (an Autopilot step, a workflow) and a session a plugin starts take the project that owns the
  folder they run in, including when that folder is a worktree the cockpit cut for them. A folder no project claims
  still belongs to none, and a folder two projects claim equally is left alone rather than guessed at.
  Worth knowing: an autonomous run now inherits its project's environment as well, so a project linked to a
  repository other than the one its folder clones will point that run's `gh` commands at the linked one.
- fixed: starting a session from a GitHub issue names it after the repository the issue came from — `hello-world#42`
  rather than `#42`. Issue numbers only mean anything inside one repository, and the cross-repo view lists every repo
  you have, so two issues could put two identically named sessions in the sidebar with nothing on either to tell them
  apart. The name is still yours to change in the new-session dialog before anything starts.
- fixed: a session that produces events far faster than the cockpit can take them in no longer grows the cockpit's
  memory without limit. Each session now holds at most a few thousand unread events; past that, further ones are
  counted and the session's own transcript says how many went missing, so a gap is something you can see rather than
  something that quietly happened. Reaching this at all means something was already wrong — a normal turn stays far
  below it.
- fixed: right-clicking a session in the sidebar, or a workspace tab, no longer starts dragging it. Both strips
  armed their reorder on any mouse button, so opening the context menu and moving the pointer to what it opened —
  Rename, typically — quietly moved the session or the workspace to a different position on the way there. They
  now reorder on the left button only, and a drag lets go as soon as the button is up instead of staying stuck to
  the pointer until the next click lands somewhere.

- fixed: a finished session's worktree is cleaned up again once its work has landed. The panel judged this by
  walking history — which a squash merge rewrites — so a worktree whose pull request had been squashed stayed
  behind forever, "Clean up finished" could never sweep it, and every finished session left another one on the
  pile. It now asks whether removing the folder could actually lose anything: work that is in the base branch,
  or pushed to a remote, or already in the base under a rewritten commit, is safe to remove. The pill says what
  is genuinely left, "N commit(s) only here", instead of counting commits that live somewhere else too. It also
  no longer measures against a base branch that has not been pulled since the merge landed. A released
  worktree's branch is deleted only when its work is in the base branch itself — a branch that is safe merely
  because it was pushed is kept, since a remote can be force-pushed or its branch deleted.
- fixed: an Autopilot run whose autonomy mode was left on a permission-bypassing setting no longer has its
  Claude steps refused for "the profile does not confine to the worktree". The run now coerces that setting
  back to the safe "acceptEdits" mode for every step — the implementation step and both review gates alike —
  so a run started from an older saved setting proceeds instead of blocking on its first Claude step. The
  refusal message, when it does appear, now names the fix: switch the autonomy mode to "acceptEdits", or route
  steps that need autonomous shell to a Codex profile.
- fixed: the CEO can no longer plan an Autopilot step on a model the chosen profile cannot run — a model that
  is not one the profile offers, or any model on a local profile that pins its own. The plan is turned down at
  emit with a clear message so the CEO corrects it before you approve, and a mismatched step is caught again
  just before it runs instead of failing later with a misleading isolation error.
- fixed: the Autopilot run queue no longer stops starting queued runs after one fails to start — a run that
  errored while starting used to permanently consume a concurrency slot.
- fixed: answering an Autopilot run's blockade with an empty reply, or a step that reports an empty summary,
  no longer leaves the run stalled or shows the CEO a blank block.
- fixed: the three internal Autopilot endpoints (autopilot-plan, autopilot-run, autopilot-ceo) no longer
  appear in the New-session MCP checklist or a profile's MCP pre-selection. They are the cockpit's own
  endpoints that only an Autopilot run's own agents use, so an ordinary session should never see or tick
  them — a run still mounts them internally.
- fixed: an Autopilot step running on a free local model (qwen-coder via Ollama) no longer hangs the whole
  run. Some local models write their tool calls as plain text instead of the structured form the runtime
  can run, so the call was never executed and the step waited forever while appearing to "succeed". Those
  text tool-calls are now recognised and run like any other; a step that still goes silent is failed after a
  hard timeout instead of hanging indefinitely; and a tool-call that slips through as text surfaces as a
  clear error rather than a stuck run.
- fixed: an Autopilot run started from a YouTrack or GitHub issue moves that issue's stage as it progresses
  again — the stage and note calls were addressed to the wrong tool endpoint and silently did nothing, so a
  tracker-triggered run stopped keeping its issue in sync. The run name now also carries the ticket key
  ("AC-191 - …") in the queue and history instead of only the bare summary, so a tracker-triggered run is
  recognisable at a glance.
- fixed: the history and Browse buttons in the Autopilot run's working-directory row now line up with the
  text box beside them instead of stretching to different heights.
- fixed: an isolated Autopilot step on Claude is now genuinely confined to its worktree. If such a step is
  set to a bypass-permissions mode — which switches off the permission guard its confinement relies on — it
  is no longer allowed to run, because it could otherwise write outside its worktree (reachable via a
  malicious issue title/description). The default remains safe, and Codex, confined by a real OS sandbox, is
  unaffected in every mode.
- fixed: voice dictation now transcribes in a separate process, so a crash in the speech engine's native
  runtime — a bad model or a GPU backend the machine can't really use — no longer takes the whole cockpit
  down. The worker restarts on its own, and a crash while loading falls back to the CPU, so dictation
  degrades instead of failing outright.
- fixed: a finished worktree whose work was already merged no longer lingers in the Managed worktrees
  panel. Its commits were counted against the point it forked from, so once the branch was merged it still
  read as "N commit(s) ahead" forever and neither "Clean up finished" nor the automatic cleanup when a
  session closes would remove it — merged, session-gone trees just piled up. A worktree is now measured
  against its base branch's current tip, so a merged one reads as clean and is swept away, while one that
  still holds unmerged commits is kept for review as before.
- fixed: a delegated task now starts with only the MCP servers its profile has selected, instead of every
  enabled server. A profile's per-server pre-selection was honoured when you opened a session from the dialog
  but ignored when the same profile ran a delegated task, so a sub-agent could reach servers you had unticked
  for it; the delegation path now applies the profile's selection too (an unset selection still means all
  enabled, and a sub-agent still never gets the orchestrator unless its profile may delegate further).
- fixed: a local model (Ollama / LM Studio) that rejects a request no longer drops the turn silently. A failed
  request — an exceeded context window, a template the server can't parse — used to make the "thinking"
  indicator simply vanish with nothing shown; the session now surfaces a red error row with the server's actual
  reason (read from the response body), a genuine interrupt still ends cleanly with no error, and a turn that
  comes back with nothing at all leaves a visible notice instead of quietly nothing.
- fixed: the terminal no longer garbles lines that mix em-dashes, arrows or emoji. Characters like `—`, `→`
  and `✅` advance wider than a monospace cell, and they used to push the rest of the line off its columns —
  so `store` could read `stuore`, a version like `0.22.0→0.22.1` collapse into `0.22.0.0.22.1`, and checks
  run together — most visibly while scrolling a unicode-heavy transcript or diff. Each cell is now painted on
  its own column, so such output stays aligned.
- fixed: a Claude SDK session started after (or alongside) a terminal (TTY) session came up with none of
  its MCP servers — cockpit-hosted and your own alike — and with no error to show for it. Two Claude
  processes share one `~/.claude.json`, and the cockpit rewrote that file non-atomically before each launch;
  a launch that landed in the split-second the file was being truncated read it as corrupt, reset it to
  defaults, and lost the session's workspace trust — which silently disables every injected MCP server. The
  cockpit now updates that file atomically, skips the write entirely when nothing needs changing, and never
  replaces an unreadable file with an empty one, so interleaving TTY and SDK sessions keep their MCP servers.
- fixed: reordering sessions by dragging them in the left sidebar no longer rearranges the panes in the
  Sessions workspace. The sidebar strip and the workspace grid now keep their own order — drag the strip to
  sort your list, drag a pane's grip to arrange the grid — so tidying one never disturbs the other.
- fixed: closing a session no longer leaves a gap in the workspace grid. When you close one of three or four
  tiled sessions, the panes that remain re-flow to the tightest layout — two left fall back to a side-by-side
  (or stacked) pair instead of sitting in a 2×2 with an empty cell.
- fixed: the per-session MCP-server checklist is now honoured by both session kinds. A terminal (TTY)
  session ignored it and loaded every configured server regardless of what you ticked, while an SDK
  session got none of your cockpit-configured servers at all. Both now start with exactly the servers
  selected for that session, and unticking the orchestrator also stops that session from delegating.
- fixed: a session opened without the New-session dialog — a workflow or shortcut that starts one on a
  profile, or a session restored on startup — now uses that profile's saved MCP-server selection instead
  of starting with none. Only the dialog carried the selection before, so these launches (Claude and
  local-model alike) came up with their MCP servers missing; each session now logs which servers it
  connected, and warns when a selection resolves to none, so a missing selection is visible rather than silent.
- fixed: an agent — whether coupled to a terminal or running as a delegated sub-agent — can no longer reach
  another session's terminal, delegated tasks, worktree, working directory, status line or sent images by
  naming that session's id; every in-process tool now acts on the verified calling session, closing a
  cross-session information-disclosure and tampering gap.
- fixed: the "agent connected" bar on a terminal now shows the session's name instead of an internal id, and
  clears when you close the session that was driving it — it used to stay stuck on after that session was gone.
- fixed: reading a terminal no longer doubles a command's first letter (showing "lls" for "ls") when the shell
  redraws its input line — the plain-text view now applies the redraw instead of concatenating both drafts.
- fixed: pasting an image into a Claude SDK chat session was rejected with "provider does not support
  image input" even though Claude accepts images — the paste now attaches and is sent to the model.
- fixed: in a chat session, text the assistant writes after running a tool now appears below that tool
  in the order it happened, instead of jumping up above the tools it just used.
- fixed: the "Thinking…" indicator above the message box no longer switches off the moment the model starts
  reasoning — it stays lit until the reply actually begins, so a session no longer briefly reads as idle while
  it is still working toward its answer.
- fixed: a long item in a bulleted or numbered list in an assistant reply no longer runs off the edge and gets
  cut off — list items now wrap onto the next line like ordinary paragraphs.
- fixed: opening an issue in the YouTrack or GitHub Issues dialog no longer hangs the cockpit and eats memory
  until it is killed. The prompt preview now scrolls sideways for a long line instead of trying to re-wrap text
  whose own line breaks are part of it.
- fixed: the issue you were reading no longer disappears from under you. Typing in the filter, changing the
  state or repository filter, toggling "Assigned to me" and refreshing all keep the issue selected instead of
  dropping back to the placeholder.
- fixed: what an action reported on an issue — started, moved, added to the prompt — stays on screen instead of
  being wiped a moment later by the refresh the action itself triggered. It still clears when you move to
  another issue.
- fixed: "Add to prompt" now explains why it is greyed out when there is no session running, and comes back to
  life as soon as "New session" has started one — it used to stay inert until you clicked the issue again.
- fixed: pressing "New session" twice in a row no longer opens a second dialog, and a second session with it.
  The button goes inert until the dialog you already have is closed.
- fixed: starting a session from an issue now tells a workflow where that session works, so a flow that cuts a
  branch or a worktree when an issue is picked gets the folder instead of an empty path.
- fixed: "Open in browser" on a GitHub issue says so when the browser will not start, instead of silently doing
  nothing; the YouTrack side now checks the address it built from your instance URL is a web address at all
  before handing it to the desktop.
- fixed: a Memory row now always offers a place to choose from. Until now the whole picker was hidden unless some
  plugin had already registered a memory source, so a cockpit with none — or with the Depot plugin installed but no
  connection set up yet — showed a bare box and no way to see that anything other than a folder was possible. "Folder"
  is now always offered, and a plugin's entry appears beside it whether or not it has any servers configured yet.
- fixed: several sessions for the same OAuth-protected MCP server starting at once could occasionally redeem the same
  refresh token twice instead of sharing one renewal — risking the whole sign-in being revoked, since these servers
  invalidate a refresh token's previous grant the moment it rotates. The renewal and the bookkeeping that tracks it
  now happen as one step, closing the brief window where a session arriving at the wrong moment could miss that a
  renewal was already under way, or already done.

### Removed

- removed: the Git status button in the left menu and the dialog it opened, which tracked a hand-maintained list of
  repositories. The status indicator on each session — the one that follows the folder that session works in — stays
  exactly as it was, and the repository list in the plugin's settings is gone with the dialog it fed.
- removed: the collapsible "Thinking…" step is no longer shown in the chat transcript. The pulsing indicator
  above the message box already shows the model is working, so a separate reasoning line in the transcript
  added little.
- removed: two dropdown-picker theme rules that never painted anything — measured to have no effect in any
  state, so there is nothing to notice; pickers still look and behave exactly as before.
- removed: the legacy Inno Setup installer and the portable single-file `.exe` it was built from, along with the
  packaging scripts behind them — gone from both the release and nightly pages, so Windows now has exactly one
  installation form: the Velopack Setup and its Portable build. The release notes also gained a short section
  calling out the update-feed files (`RELEASES-*`, `releases.*.json`, `*-full.nupkg`) as machinery for the
  in-app updater, not something to download by hand.
