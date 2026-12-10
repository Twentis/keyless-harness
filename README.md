# Keyless Harness

[![CI](https://github.com/Twentis/keyless-harness/actions/workflows/ci.yml/badge.svg)](https://github.com/Twentis/keyless-harness/actions/workflows/ci.yml)

**An MCP harness for your PC.** It runs on your machine, starts an MCP server and gives any MCP client — a desktop agent, a web chat, a CLI — access to your files, terminal, browser and tools. No accounts, no OAuth, no API keys.

```
You (desktop window / browser / console) ⇄ keyless (your PC) ⇄ tunnel ⇄ AI agent (MCP)
```

## What it does

- **MCP server on your PC** — the agent works with real files and a real terminal, not a sandbox.
- **Any provider or client** — connect through MCP; the harness itself needs no keys.
- **Desktop, web and console** — an Avalonia window, a local web UI and a console mode.
- **Tunnels** — ngrok, Cloudflare or Tailscale; LAN pairing with a one-time code.
- **Tools and skills** — built-in tool schemas and `skills/` prompts; a bridge for Blender and Roblox Studio.
- **Multi-agent** — several agents can share one harness; `team_*` tools coordinate claims and messages.
- **Local data** — settings, chats and logs live in `~/.keyless`.
- **English and Russian** — `--lang ru`, `KEYLESS_LANG` or the `lang` setting; a Russian system starts in Russian.

## Localization

The interface (web UI, desktop window, console, `--help`) is translated by one dictionary, `src/KeylessHarness/Resources/ru.json` (`"English": "Русский"`). Add a key there and the string is translated everywhere it is used; nothing else to wire. The language is picked from `--lang`, `KEYLESS_LANG`, the `lang` setting, or the system locale.

## Requirements

- [.NET 8 SDK](https://dot.net) to run from source. Release builds are self-contained.
- Optional: `ngrok` (downloaded automatically on first use if missing) and an ngrok authtoken for a public tunnel.

## Install the release build

`keyless-setup.exe` installs for the current user into `%LOCALAPPDATA%\Programs\keyless` (no administrator rights). `keyless.exe` alone works too: it is one self-contained file.

## Run from source

```bash
dotnet run --project src/KeylessHarness -- --root D:\projects\my-app
```

Common flags:

| Flag | Meaning |
|---|---|
| `--root <dir>` | folder the agent may work in |
| `--no-open` | do not open the web UI |
| `--lan` | allow devices on the same Wi-Fi (one-time code) |
| `--no-ui` | disable the web UI |
| `--no-tunnel` | do not publish the MCP server |
| `--port <n>` | local port (default 8787) |
| `--auto` | no confirmations |
| `--allow-anywhere` | access the whole disk |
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
| `src/KeylessHarness/Resources` | agent prompt and MCP tool schemas |
| `skills/` | built-in skills, embedded into the binary |
| `tests/KeylessHarness.Tests` | xUnit tests |
| `tools/KeylessHarness.Build` | release builds and installers |
| `installer/` | NSIS installer script |

## License

MIT. See [LICENSE](LICENSE).

## History

Keyless Harness is a rework of the `notion-code` 1.0.1 codebase (C#/.NET 8).
