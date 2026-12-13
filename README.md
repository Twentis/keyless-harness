# Keyless Harness

[![CI](https://github.com/Twentis/keyless-harness/actions/workflows/ci.yml/badge.svg)](https://github.com/Twentis/keyless-harness/actions/workflows/ci.yml)

**An MCP harness for your PC.** It runs on your machine, starts an MCP server and gives any MCP client — a desktop agent, a web chat, a CLI — access to your files, terminal, browser and Windows UI automation tools. No provider account or model API key is required. OAuth-capable MCP clients can sign in through a browser and get access after you approve the request in Keyless Harness.

```
You (desktop window / browser / console) ⇄ Keyless Harness (your PC) ⇄ tunnel ⇄ AI agent (MCP)
```

## What it does

- **MCP server on your PC** — 54 Windows tools (67 schemas across platforms) for files, git, images, chunked base64/zip archives, terminal commands, built-in `web_search`, HTTP/web (with `http`/`https`/`socks5` proxy support), `system_stats`, and apps.
- **Any MCP client + built-in Hosted Agents** — connect external MCP clients without keys, or run OpenAI-compatible (OpenAI, DeepSeek, Groq, OpenRouter, Ollama, LM Studio) and Anthropic agents directly inside Keyless with DPAPI key sealing, live SSE streaming, TTFT/tok/s telemetry, semantic auto-compaction, and multi-model MCP routing.
- **Live execution, polls & telemetry** — structured `ask_user` poll cards, live `stdout`/`stderr` job streaming, seamless MCP Handoff on reconnect, Context I/O ledger, Cache/Cost HUD, Turn Inspector, notification chimes, middle-mouse scrolling, and user-message checkpoints.
- **Projects & No Project** — starts clean in `~/.keyless/workspace` (`No Project`, customizable), or switch between configured project folders with per-project confirmation/Code Mode overrides and isolated chat lists (`Project` / `All`).
- **Global & project instructions** — edit `~/.keyless/KEYLESS.md`, workspace/project `KEYLESS.md`, optional `CLAUDE.md` / `AGENTS.md` compatibility, `.keyless/rules/*.md`, and reusable `.keyless/workflows/*.md` invoked with `/name` + `@file` autocomplete.
- **Code Mode (`off` / `hybrid` / `strict`)** — shrink MCP tool schemas down to `search_tools` and `execute_code` (Python AST sandbox) or keep core chat tools in `hybrid` mode.
- **File snapshots & undo** — every file edit/create/delete saves a reversible snapshot (`list_changes` / `undo_change` or one-click `Undo` in the chat & live panel).
- **Desktop UI automation** — built-in `agent_desktop` tool (UI Automation via `@refs`, zero screenshots) plus 12 built-in `skills/` prompts (including `agent-desktop` and `unslop`).
- **Desktop, web and console** — native Avalonia window, local web UI, and console mode. Switch presets (`keyless`, `mono`, `slate`, `light`, `hc`, `nord`, `catppuccin`), custom palette swatches, Windows system accent tint, custom CSS (`~/.keyless/theme.css`), and zoom (`Ctrl+-` / `Ctrl+=` / `Ctrl+0`).
- **Tunnels & OAuth** — ngrok, Cloudflare Tunnel, Tailscale Funnel, or Automatic selection; OAuth 2.1 browser sign-in with explicit approval in Keyless Harness, plus LAN pairing codes and Bearer tokens.
- **Multi-agent** — several agents can share one harness; `team_*` tools coordinate roles, task boards, claims and messages.
- **English and Russian** — `--lang en|ru`, `KEYLESS_LANG` or the `lang` setting; Russian OS environments start in Russian.

## Localization

The interface (web UI, desktop window, console, `--help`) is translated by one dictionary, `src/KeylessHarness/Resources/ru.json` (`"English": "Русский"`). Add a key there and the string is translated everywhere it is used. The language is picked from `--lang`, `KEYLESS_LANG`, the `lang` setting, or the system locale.

## MCP OAuth sign-in

OAuth-capable MCP clients connect to the server URL ending in `/mcp` without a manually supplied Bearer token. Keyless publishes OAuth 2.1 discovery and dynamic client registration, requires Authorization Code + PKCE (S256), and pauses on a sign-in page until the user approves the request in the Keyless Harness desktop, local web UI, or a paired remote device. An unpaired LAN client cannot approve OAuth requests. The public browser page cannot approve its own request. Access is attached to the lead agent and grants the enabled MCP tools; active clients can be revoked in the web UI. The existing per-agent and shared Bearer links continue to work for clients without OAuth support.

Use a trusted HTTPS tunnel for remote access. The local loopback URL is also supported for clients on the same PC. OAuth over a direct `--lan` connection uses plain HTTP, so only use it on a trusted network.

## Requirements

- [.NET 8 SDK](https://dot.net) to run from source. Release builds are self-contained.
- Optional: Python 3 (`python` / `py`) if enabling Code Mode (`--code-mode hybrid|strict`).
- Optional: `ngrok` (downloaded automatically on first use if missing), `cloudflared`, or Tailscale for public tunnels.

## Install the release build

Download from [GitHub Releases](https://github.com/Twentis/keyless-harness/releases):
- `keyless-setup.exe` installs for the current user into `%LOCALAPPDATA%\Programs\keyless` (no administrator rights).
- `keyless.exe` works standalone as a single self-contained binary.
- macOS / Linux bundles (`keyless-<rid>.tar.gz`, `-app.tar.gz` / `-desktop.tar.gz`) are attached to releases as well.

## Run from source

```bash
# Default clean workspace (~/.keyless/workspace, No Project)
dotnet run --project src/KeylessHarness

# Or open directly in a folder with hybrid Code Mode
dotnet run --project src/KeylessHarness -- --root D:\projects\my-app --code-mode hybrid
```

Common flags:

| Flag | Meaning |
|---|---|
| `--root <dir>` | folder the agent may work in |
| `--code-mode <m>` | MCP tool exposure: `off` (default), `hybrid` (6 tools), or `strict` (2 tools) |
| `--no-open` | do not open the web UI |
| `--lan` | allow devices on the same Wi-Fi (one-time code) |
| `--tunnel <name>` | tunnel provider: `ngrok`, `cloudflare`, or `tailscale` |
| `--no-ui` | disable the web UI |
| `--no-tunnel` | do not publish the MCP server |
| `--port <n>` | local port (default 8787) |
| `--auto` | no confirmations |
| `--allow-anywhere` | access the whole disk |
| `--lang <en\|ru>` | interface language |
| `--window` / `--no-window` | force desktop window / console mode |

Run `--help` for the full list.

## Build

```bash
# Windows: dist/keyless.exe (and dist/keyless-setup.exe when NSIS is installed)
dotnet run --project tools/KeylessHarness.Build -- exe

# macOS / Linux
dotnet run --project tools/KeylessHarness.Build -- unix

# a build for this machine
dotnet run --project tools/KeylessHarness.Build -- local
```

## Tests

```bash
dotnet test
```

## Layout

| Path | What it is |
|---|---|
| `src/KeylessHarness` | the app: MCP server, tools, web UI server, tunnels, bridge, desktop UI |
| `src/KeylessHarness.Core` | shared JSON/text helpers |
| `src/KeylessHarness/Web` | embedded web UI (`ui.html`) |
| `src/KeylessHarness/Resources` | agent prompt, MCP tool schemas, Russian dictionary, Code Mode worker |
| `skills/` | built-in skills, embedded into the binary |
| `tests/KeylessHarness.Tests` | xUnit tests |
| `tools/KeylessHarness.Build` | release builds and installers |
| `installer/` | NSIS installer script |

## License

MIT. See [LICENSE](LICENSE).

## History

See [CHANGELOG.md](CHANGELOG.md). Keyless Harness began as a rework of the `notion-code` 1.0.1 codebase (C#/.NET 8).
