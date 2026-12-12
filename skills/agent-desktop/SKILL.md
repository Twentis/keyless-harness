---
name: agent-desktop
title: Desktop UI Automation
description: Operate desktop applications on Windows through native UI Automation (UIA) accessibility trees using agent_desktop or the agent-desktop CLI without screenshots.
triggers: agent-desktop, agent_desktop, desktop app, window, gui, click button, uia, accessibility tree, окно, нажми кнопку, клик по окну, приложение на пк, автоматизация интерфейса
mode: auto
---

# agent-desktop (No-Screenshot Windows UI Automation)

Goal: observe and control native Windows applications (Win32, WPF, Chromium/Electron, UWP) using structured UI Automation JSON trees and stable element references (`@snapshot_id:element_id`) instead of pixel guessing.

## 1. How to invoke in Keyless Harness

1. **Preferred (`agent_desktop` MCP tool on Windows):**
   Call `agent_desktop` with `command` (subcommand + arguments, no leading `agent-desktop` prefix):
   - `agent_desktop(command: "list-windows")`
   - `agent_desktop(command: "snapshot --app \"Notepad.exe\" -i --compact")`
   - `agent_desktop(command: "click @s8f3k2p9:e8")`
   - `agent_desktop(command: "set-value @s8f3k2p9:e12 \"Hello world\"")`
   Read-only commands (`list-apps`, `list-windows`, `snapshot`, `find`, `get`, `is`, `screenshot`, `status`, `permissions`) run directly; mutating actions respect keyless confirmation settings.

2. **Shell fallback (`run_command`):**
   - In `cmd` (default Windows shell in `run_command`), `@ref` works directly: `agent-desktop click @s8f3k2p9:e1`
   - In **PowerShell** (`powershell` / `pwsh`), ALWAYS wrap `@ref` in single quotes because `@` is PowerShell's splatting operator: `agent-desktop click '@s8f3k2p9:e1'`
   - If `agent-desktop` CLI is missing on the machine, check `agent-desktop --version` or ask before installing globally (`npm install -g agent-desktop`).

## 2. Core Workflow

1. **Identify windows or apps**
   - `list-apps`
   - `list-windows`
2. **Snapshot the UI**
   - `snapshot --app "AppName.exe" -i --compact`
   - For dense apps (VS Code, browsers, Electron), inspect skeleton first: `snapshot --skeleton --app "AppName.exe" -i --compact`
   - Drill into a container: `snapshot --root @s8f3k2p9:e3 -i --compact`
3. **Act on `@ref` elements**
   - `click @s8f3k2p9:e8` (`double-click`, `right-click`, `hover`)
   - `set-value @s8f3k2p9:e12 "Text"` (semantic headless input) or `--headed type @s8f3k2p9:e12 "Text"`
   - `toggle @ref`, `check @ref`, `uncheck @ref`, `select @ref "Option"`
   - `expand @ref`, `collapse @ref`, `scroll-to @ref`
   - `press Control+S`
4. **Verify & handle edge cases**
   - Re-run `snapshot` or `get text @ref` / `get value @ref` after changes.
   - `STALE_REF`: UI changed — take a fresh `snapshot` and use the new `@ref`.
   - `AMBIGUOUS_TARGET`: narrow down with `find --role <role> --name "<name>" --exact`.
   - Minimized window: `restore --app "AppName.exe"`.

## 3. Detailed Guides

Load any guide via `use_skill(name: "agent-desktop", file: "references/<file>.md")`:
- `references/commands-observation.md` — `snapshot`, `find`, `get`, `is`, `--skeleton`, `--surface`
- `references/commands-interaction.md` — `click`, `type`, `set-value`, `scroll`, `press`, `--headed`
- `references/commands-system.md` — `launch`, `close-app`, window controls, `clipboard-*`, `wait`, `batch`
- `references/chromium-and-electron.md` — Chromium/Electron/WPF settle & depth tips
- `references/permissions-and-elevation.md` — Windows integrity levels & UIPI limits
- `references/shell-and-overlay.md` — taskbar, tray, Start menu, Action Center
- `references/troubleshooting.md` — fixing empty trees, DPI, `PERM_DENIED`
- `references/workflows.md` — end-to-end patterns and anti-patterns
