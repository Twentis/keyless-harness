# Changelog

All notable changes to Keyless Harness are documented in this file.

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
