# Changelog

All notable changes to Keyless Harness are documented in this file.

## [0.6.3] - 2026-12-22

### Added
- **Agents first in `@` autocomplete (P-54, Web UI):** typing `@` lists team, MCP, model-slot and API/hosted agents (plus `@all` in team mode) above repository files; keyboard navigation unchanged.

### Changed
- **Local .NET SDK on PATH (P-53):** when `%LOCALAPPDATA%\Microsoft\dotnet-keyless` exists, Keyless prepends it to its own `PATH` at startup and to every child process (`run_command`, `execute_code`), without duplicates, so agents can call plain `dotnet` (`ChildProcPathTests`).
- **Desktop & Web UI audit and polish (P-55a, P-55b, P-55c, P-55d):** raised muted `--faint`/`Text3` contrast to WCAG AA (>=4.5:1) across presets, fixed broken `.qcard`/`#asleepBanner` CSS tokens and `#jumpBottom` badge contrast, aligned `.qcard`/`#asleepBanner` to 732 px, scaled fixed overlay offsets under `zoom`, wrapped narrow Desktop and Web rows/grids (`PaletteGrid`, `InstructionsGrid`, `LabeledRow`, `Team`/`Jobs`/`Changes`/`Projects`/`Api`, mobile topbar/menus), removed decorative code-header dots (`CodeHead`), and normalized uppercase headings to sentence case; follow-ups fixed Desktop preview-pane scaling, jump-bottom ink, pill widths/radii, toast wrapping, checkpoint-rail spacers on welcome and adaptive topbar reservation, plus the Web quote-button offset under zoom and the missing `API agent` translation (`DesktopUiAuditTests`, `DesktopResponsiveLayoutTests`).
- **TODO restructure (P-56):** reorganized `TODO.md` around bug/plan/idea sections, the owner inbox, milestones and ordered group queues, following `succubus-player/ROADMAP.md`.

### Fixed
- **Chat title as a label for agents (B31):** the chat title now arrives as `chat_title` with the leading `@mention` stripped and cut on a word boundary with an ellipsis; `AgentContext`, connection notices, handoff and queue notices no longer present the title as a fresh user request (`ChatTitleTests`).
- **Team message addressing (B32, B32b):** user messages and `recent_messages`/handoff now tell each agent who a message is for (`to`, `for_you`) and which agent replied; owner messages reach every team agent with `for_you=false` for the non-targets while the queue counts a broadcast message once; a replaced stand-in lead is told it is no longer acting lead (`TeamMessageContextTests`, `TeamTests`).
- **Releases link (B33):** the Releases button now opens the releases list (`/releases`) unless a newer version is available, instead of pinning the old release tag returned by the update check (`UpdateTests`).
- **Desktop topbar responsiveness & feed alignment (B30):** prevented the right topbar cluster (`_searchBox`, hosted, context, telemetry, and status pills) from overlapping left controls at `_uiScale > 1` or narrow widths (`FlexRow` + `MaxWidth`), and aligned `_banner` and `composer` with the feed past the 44 px checkpoint rail (`DesktopResponsiveLayoutTests`).

## [0.6.2] - 2026-12-16

### Added
- **Desktop ↔ Web UI parity (B26):** card `#main` 16px over `--bg`, sidebar 248px without right border, topbar 46px with neutral 1px line, `#ctxPill` in topbar, Team button, `Project | All` segment, New chat like Web, chat row actions on hover, Ctrl+L, pulsing dot, welcome like `.fresh-card`.
- **Show HTML preview via WebView2 (P-pv):** embedded HTML preview in a right-side panel (`PreviewPane` + `WebView2Host`), fallback to Edge window when WebView2 unavailable. Security: local page with token only, outbound links on user click only to public addresses, subframes checked, `file://` blocked. `THIRD-PARTY-NOTICES.txt` with WebView2 BSD-3-Clause notice shipped with the installer.
- **Floating Quote button in the Desktop feed (B26-i):** selecting text over a message shows the shadowed `Quote` button like the Web UI `#quoteBtn`; a selection over user messages works too (`DesktopLiveFeedQuoteTests`).

### Changed
- **Desktop middle-mouse scroll like a browser (B27):** MiddleScroll anchor + smooth auto-scroll from the anchor, faster the farther the cursor, dead zone 12 px, click = sticky mode, anchor indicator. Same in Web UI (`initMiddleScroll`).
- **Desktop toggles (B25):** `SwitchThumb` animates when toggled, aligned to the right of the row like Web.
- **Hosted Web UI field styles (B28):** `#hName/#hRole/#hBaseUrl/#hModel`, `input[type=number]` (84px), password and select brought to common field styles — border/background restored.

### Removed
- **Desktop bottom status bar:** removed, its data moved to the composer footer (`.cfoot`) like Web.

### Fixed
- **Test build warnings (MSB3277):** excluded unused `Microsoft.Web.WebView2.Wpf` / `Microsoft.Web.WebView2.WinForms` wrappers from the test project; test build now has 0 warnings.
- **Chat isolation (B29):** viewing or switching a chat in the sidebar only changes the view — it no longer marks the chat active, writes a `divider` or wakes the agent; `AgentContext`, recent messages, memory reads/writes and approvals are bound to the agent chat, and `HostedRuntime` keeps isolated state per chat (`ChatRoutingTests`, `HostedAgentTests`).

## [0.6.1] - 2026-12-13

Hotfix for Desktop startup crash in `0.6.0`.

### Fixed
- **Desktop startup crash (`InvalidCastException` in `ScrollBar`):** `ScrollBarTrackBorderThemeThickness` in `UiKit.ApplyStyles` was set to `new Thickness(0)` instead of `0.0` (`double`), crashing Avalonia's `Shape.StrokeThickness` binding during the initial layout pass. Added a regression guard in `ScrollbarTests`.
- **Linux/CI reliability (`ChildProc.Closed` & `FormatDriveName`):** Drain queued `EventLoop` stdout/stderr callbacks before completing `ChildProc.Closed` so fast commands never lose output; strip both `\` and `/` in `App.FormatDriveName` on Unix.

## [0.6.0] - 2026-12-13

### Added
- **Hosted API & local agents (P-14, P-25):** Built-in OpenAI-compatible (OpenAI, DeepSeek, Groq, OpenRouter, Ollama, LM Studio) and Anthropic providers with DPAPI key sealing, runtime loop, `/api/hosted` routes, Desktop & Web configuration panels, SSE token streaming, live thinking/tool phases, TTFT & tokens/sec telemetry (including Ollama/LM Studio timings), mid-stream SSE error handling, and `call_{index}` fallback tool IDs.
- **Multi-model MCP routing (P-21):** Route multiple models under one agent MCP key via `/mcp/<key>/<model>`, `?model=`, `X-Keyless-Model`, and `set_model` session binding, with Desktop & Web Team sheet route management and LAN URL redaction.
- **Context token breakdown & semantic auto-compaction (P-27):** Honest ASCII/Cyrillic token estimation across prompt, tools, messages, and memory with Desktop & Web tooltips, plus automatic LLM-driven context compaction with safe fallback.
- **Seamless MCP Handoff & adaptive wait (P-28):** Automatic Handoff packet on agent reconnect, adaptive `wait_for_user_message` pacing, and Desktop/Web asleep-agent banner.
- **Interactive `ask_user` polls (P-22):** Structured single-select, multi-select, custom "Other" input, and multi-question batch poll cards across Desktop and Web UI (`/api/question/answer`, `/api/question/dismiss`).
- **Live command output & MCP progress streaming (P-26):** Live `stdout`/`stderr` tags, throttled background `job_output`/`job_end` streaming in Desktop (`LivePane`) and Web UI, and MCP `notifications/progress` SSE events.
- **Built-in `web_search` tool (P-39):** Zero-key DuckDuckGo HTML/Lite search plus optional Tavily, Brave, Serper, and SearXNG backends routed through the P-13 proxy.
- **Telemetry ledger, Cache/Cost HUD & Turn Inspector (P-40, P-41):** MCP Context I/O ledger, Think vs. Tool duration split, token rates, Cache Hit %, session cost HUD, and interactive Turn Inspector (`/api/telemetry`) in Desktop and Web UI.
- **Window screenshot, chunked base64 I/O & safe zip tools (P-42):** `win_screenshot` with `window=` capture, `read_file_base64`, `write_file_base64`, `make_zip`, and `extract_zip` with Zip-Slip, Zip-Bomb, and symlink (`ReparsePoint`) protection.
- **Notification sounds (P-23):** Subtle in-memory 16-bit PCM WAV chimes on Desktop (`winmm`) and Web Audio chimes on Web with `soundNotifications` toggle and cooldown.
- **Saved themes backend (P-8, part 1):** User theme storage (`~/.keyless/themes/*.json`), luminance-aware derived palette engine, `/api/themes/*`, and `list_themes`/`manage_theme` MCP tools.
- **Middle-mouse scrolling & user-message checkpoints (P-15, P-16):** Hold-drag pan and click-toggle auto-scroll plus `i/N` anchor navigator (`Alt+Up`/`Alt+Down`, flyout jump list) in Desktop and Web UI.

### Changed
- **UI polish & parity (P-18, P-19, P-20, P-24):** Borderless full-bleed square app icon (`assets/keyless.png`, `assets/keyless.ico`), theme-aware dropdowns and 36x20 toggle switches, EN/RU language selector in Desktop & Web Settings, and `Ctrl+F` / `Ctrl+,` shortcuts.

### Fixed
- **Pre-release security & reliability hardening (`a07294c`):** Enforced `IsSecretPath` guards across `read_file`, `read_file_base64`, `make_zip`, and search; atomic `extract_zip` pre-pass with file claims, undo snapshots, partial cleanup, and `ReparsePoint` skip; SSE idle stall timeout, 4 MB event cap, and `WriteSseFrame` abort guard; `ask_user` duplicate-ID guard; `web_search` 2 MB response cap; `win_screenshot` window matching; `NotificationSounds` thread safety.
- **Hosted streaming & turn-loop hardening (`608d9b6`):** OpenAI and Anthropic streams that close before a terminal marker (`[DONE]`/`finish_reason` or `message_stop`/`stop_reason`) now raise `LlmException` instead of returning partial replies; early hosted turn exits (step limit, `wait_for_user_message`, Stop) emit error results for every remaining tool call so the next API request is not rejected; P-27 compaction fallback trims using the effective token estimate when no provider usage was reported yet; Anthropic `InputTokens` now includes `cache_read_input_tokens` and `cache_creation_input_tokens`; repeated OpenAI delta tool names are not duplicated; malformed JSON tool arguments are reported back to the model via `ArgsError` instead of executing tools with `{}`.
- **Code Mode non-CP1251 output (B25):** `code_worker.py` writes `ensure_ascii=True` JSON over stdout pipes so non-CP1251 characters no longer crash `execute_code` on Windows.
- **Desktop & Web UI stability, layout & i18n (B18–B24):** Fixed CommandCard badge overlap, `FlexRow` trimming, scaled `FitSheet`/`LivePane` layout (B18); Web `#team` overlay, skill save fields, and instructions load lock (B19); theme preset overwrite by stale `/* @palette */` blocks (B20); modal focus trapping, `Esc` sub-screen navigation, and drag-over handling (B21); UI-thread throttling, hidden-tab blink, and `Term.Poll` cleanup (B22); theme menu/selection/splitter contrast and `#lanPair` / `UiHtml` lang cache (B23); full Desktop/Web Russian localization with raw user-data protection (B24).

## [0.5.1] - 2026-12-13

Fixes from the review of 0.5.0.

### Fixed
- **Proxy login:** `user:pass@host:port` is now sent to the proxy (it used to answer 407). Agents see the proxy as `scheme://***@host:port` in `system_info`, and remote and LAN views get no proxy at all. An address without an explicit port is refused instead of quietly becoming port 80. Tunnel helpers (`ngrok`, `cloudflared`, `tailscale`) get the proxy environment, and saving the settings restarts the tunnel once.
- **Recycle Bin never deletes for good:** `delete_path` with `trash: true` now stops with an error when Windows would fall back to a permanent delete (for example on a drive without a Recycle Bin). The path is checked before the confirmation (Windows only, no network paths, fixed drives, under 260 characters), and the file snapshot is dropped when the delete fails.
- **`system_stats`:** the drive type is read before `IsReady`, the sample honours Stop, percentages stay within 0-100, the macOS page size comes from `vm_stat`, and Code Mode treats the tool as read-only.
- **Messages after a cut `wait_for_user_message`:** reading the guide, the team or `system_info` after a reconnect no longer counts as acting on the messages, and `execute_code` counts only through the keyless calls inside it (a `send_message` inside a snippet counts as the reply). Carried-over messages keep their count, the note points teammates to `team_message`, and `/listen` mentions the Code Mode strict call.
- **Desktop crash on re-render:** re-rendering the team list or Skills no longer throws "already has a visual parent".

## [0.5.0] - 2026-12-13

### Added
- **Proxy setting (P-13):** `http://`, `https://` or `socks5://` proxy in Desktop and Web Settings (`proxy` in `config.json`). Used by `fetch_url`, `http_request`, `download_file`, the update check, tool downloads and tunnels (`ngrok`, `cloudflared`, `tailscale` get `HTTP(S)_PROXY` / `ALL_PROXY`). Empty means the Windows system proxy, or a direct connection.
- **`/listen` MCP prompt (P-1):** the one MCP prompt keyless offers. Picking it in the agent's client (for example `/mcp__keyless__listen` in Claude Code) starts the listening loop. The usage guide is still never sent as a user message. The connect panels and the agent guide mention it.
- **Recycle Bin for `delete_path` (ID-2):** optional `trash: true` moves a file or folder to the Windows Recycle Bin (`SHFileOperationW`, no dialogs). Without it, deleting stays final, as before.
- **`system_stats` tool (ID-4):** read-only CPU load, RAM, fixed disks, uptime, battery and OS, with no administrator rights.

### Fixed
- **Lost messages after a cut `wait_for_user_message`:** when the agent platform cuts a long call, the messages it carried are handed to the agent again (once) if it listens again without having acted on them.
- **`delete_path` on files:** the file size was read after the delete, so deleting any file failed with "Could not find file".

## [0.4.1] - 2026-12-12

### Fixed
- **Windows `PATH` / `PATHEXT` binary discovery (`App.HasBin` / `App.FindBin` / `App.FindBins`):** Honor `PATHEXT` (`.exe`, `.cmd`, `.bat`, `.com`), strip quotes around `PATH` entries, and ignore extensionless Unix shims on Windows. Fixes `execute_code` (Code Mode), `get_git_status`, and `PATH`-based `agent-desktop` lookup on Windows.
- **Python 3 detection (`App.FindPython`):** Iterate through all matching `python`, `python3`, and `py -3` binaries on `PATH` and probe Python 3 execution inside the sandbox environment so broken WindowsApps aliases or Python 2 binaries are skipped automatically.

## [0.4.0] - 2026-12-12

### Added
- **Code Mode (`off` / `hybrid` / `strict`):** Configurable via `--code-mode`, global Settings, or per-project overrides. Exposes `search_tools` and AST-validated Python `execute_code` (`Resources/code_worker.py`) driving `keyless.<tool>(...)` with server guardrails, confirmations, and snapshots intact.
- **Projects & `"No Project"` Workspace:** Opens in a clean default `~/.keyless/workspace` (`No Project`, customizable) instead of the launch folder, with project CRUD, hot switching (`switched_project`), per-project confirmation/Code Mode overrides, and `Project | All` chat filtering.
- **Global & Project Instructions + Workflows:** `~/.keyless/KEYLESS.md`, workspace/project `KEYLESS.md`, optional `CLAUDE.md` / `AGENTS.md` ingestion, `.keyless/rules/*.md`, and `.keyless/workflows/*.md` expanded via `/name` + `@file` composer autocomplete.
- **File Snapshots, Undo, Image View & Git Status:** Added `list_changes`, `undo_change`, `view_image`, and `get_git_status` MCP tools, REST `/api/undo`, one-click `Undo` buttons in chat and the Changes tab/section.
- **Desktop UI Automation (`agent_desktop`):** Integrated `agent-desktop` Accessibility-tree UI automation tool (`App.OsTools.cs`, `tools.json`, `skills/agent-desktop`) plus `skills/unslop`.
- **Theming, Custom Palette, System Accent & Zoom:** 7 theme presets (`keyless`, `mono`, `slate`, `light`, `hc`, `nord`, `catppuccin`), 6-swatch live palette editor synced via `/* @palette */`, Windows system accent toggle, custom CSS (`~/.keyless/theme.css`), and `Ctrl+-` / `Ctrl+=` / `Ctrl+0` interface zoom across Desktop and Web.

### Changed
- **Visual Identity & UI Polish (`unslop`):** New 25-degree split-star logo (`#F5F5F7` / `#C3C6D7`) across icon packs and UI; removed decorative canvas noise, floating blobs, glass blur effects, emoji clutter, and agent avatar badge duplication.
- **Desktop & Web Light Theme & i18n:** Theme-adaptive syntax highlighting in Desktop code/markdown views, dynamic Russian translation for live badges, modals, dialogs, and instructions (`ru.json`).

### Fixed
- `InstructionsPayload` now includes `hasGlobal`, `hasProject`, and `rulesCount`, and both Desktop/Web cleanly distinguish `"No Project"` workspaces from named projects in the instructions dialog.
- Settings palette swatches live-update on theme/system accent changes, sync `--line2`/`--edge2`, and clean up stale `/* @palette */` blocks when cleared.
- Instructions panel prevents premature saves before payload load completes.
- Tunnel status copy in Desktop/Web no longer hardcodes ngrok messaging when using Cloudflare, Tailscale, or Automatic providers.

## [0.3.0]
- Added OAuth 2.1 browser sign-in + PKCE for MCP clients (`1b88096`), multi-provider tunnels (ngrok, Cloudflare Tunnel, Tailscale Funnel), PC Bridge comparison (`docs/compare-pc-bridge.md`), and complete Russian localization across desktop, web, and console (`815b19c`, `906e9f4`).
