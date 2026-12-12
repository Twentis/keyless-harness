using KeylessHarness.Core;

namespace KeylessHarness;

public sealed class Args
{
    public int Port = (int)Js.NumOr(Env("KEYLESS_PORT"), 8787);
    public string Root = Directory.GetCurrentDirectory();
    public bool Tunnel = true;
    public string Mode = "ask";
    public bool AllowAnywhere, FullAccess, ResetToken;
    public string PublicUrl = Environment.GetEnvironmentVariable("KEYLESS_PUBLIC_URL") is { Length: > 0 } u ? u : null;
    public string NgrokToken = Environment.GetEnvironmentVariable("NGROK_AUTHTOKEN") is { Length: > 0 } t ? t : null;
    /// <summary>ngrok, cloudflare or tailscale (null: the one saved in Settings).</summary>
    public string TunnelProvider = Environment.GetEnvironmentVariable("KEYLESS_TUNNEL") is { Length: > 0 } tp ? tp : null;
    /// <summary>Token of a named Cloudflare tunnel (empty: a quick *.trycloudflare.com tunnel).</summary>
    public string CloudflareToken = Environment.GetEnvironmentVariable("KEYLESS_CLOUDFLARE_TOKEN") is { Length: > 0 } ct ? ct : null;
    public int WaitSeconds = (int)Js.NumOr(Env("KEYLESS_WAIT_SECONDS"), 30);
    public bool Ui = true, Open = true;
    /// <summary>"en" or "ru" (null: the system language, or the one saved in Settings).</summary>
    public string Lang = Environment.GetEnvironmentVariable("KEYLESS_LANG") is { Length: > 0 } l ? l : null;
    public bool? Window;
    public bool Auth, Lan, Remote;
    public bool Log = true, ShowThoughts = true, Guard = true;
    public string CodeMode;
    public int ApproveTimeout = 75;
    public bool RootGiven;
    public readonly List<string> Given = new();

    static System.Text.Json.Nodes.JsonNode Env(string k) => Environment.GetEnvironmentVariable(k) is { Length: > 0 } v ? System.Text.Json.Nodes.JsonValue.Create(v) : null;

    public bool Has(string flag) => Given.Contains(flag);

    /// <summary>Parses the command line. Returns null and an exit code when the program should stop right away.</summary>
    public static Args Parse(string[] argv, out int? exit)
    {
        exit = null;
        var a = new Args();
        a.Given.AddRange(argv);
        // --help prints before the app starts, so the language is picked here as well
        for (var i = 0; i + 1 < argv.Length; i++) if (argv[i] == "--lang") { a.Lang = argv[i + 1]; break; }
        Loc.Lang = Loc.Pick(a.Lang, null);
        for (int i = 0; i < argv.Length; i++)
        {
            var k = argv[i];
            string V() => ++i < argv.Length ? argv[i] : null;
            switch (k)
            {
                case "--port": a.Port = (int)Js.NumOfString(V()); break;
                case "--root": a.Root = Path.GetFullPath(V() ?? "."); a.RootGiven = true; break;
                case "--no-tunnel": a.Tunnel = false; break;
                case "--auto": a.Mode = "auto"; break;
                case "--allow-anywhere": a.AllowAnywhere = true; break;
                case "--full-access": a.FullAccess = true; break;
                case "--reset-token": a.ResetToken = true; break;
                case "--public-url": a.PublicUrl = V(); break;
                case "--ngrok-token": a.NgrokToken = V(); break;
                case "--tunnel": a.TunnelProvider = V(); break;
                case "--cloudflare-token": a.CloudflareToken = V(); break;
                case "--wait": a.WaitSeconds = (int)Js.NumOfString(V()); break;
                case "--no-ui": a.Ui = false; break;
                case "--open": a.Open = true; break;
                case "--no-open": a.Open = false; break;
                case "--window": a.Window = true; break;
                case "--no-window": a.Window = false; break;
                case "--auth": a.Auth = true; break;
                case "--lan": a.Lan = true; break;
                case "--no-log": a.Log = false; break;
                case "--hide-thoughts": a.ShowThoughts = false; break;
                case "--lang": a.Lang = V(); break;
                case "--code-mode":
                    { var cm = (V() ?? "").Trim().ToLowerInvariant(); if (cm is "off" or "hybrid" or "strict") a.CodeMode = cm; break; }
                case "--no-guard": a.Guard = false; break;
                case "--approve-timeout":
                    { var n = Js.NumOfString(V()); a.ApproveTimeout = (int)Math.Max(10, Math.Min(n == 0 || double.IsNaN(n) ? 75 : n, 90)); break; }
                case "--print-prompt": Console.Out.Write(Embedded.AgentPrompt + "\n"); exit = 0; return null;
                case "-h": case "--help": PrintHelp(); exit = 0; return null;
                default:
                    Console.Error.WriteLine($"Unknown option: {k}");
                    PrintHelp();
                    exit = 1;
                    return null;
            }
        }
        return a;
    }

    public static void PrintHelp() => Console.WriteLine(Loc.Block($@"keyless {App.Version}

Usage: keyless [options]
       keyless bridge serve|status|run …   (the bridge of the ""connect"" skill)

  --root <dir>        agent working directory (default: current directory)
  --port <port>       local port (default 8787)
  --auto              do not ask for confirmation on commands and file writes
  --allow-anywhere    allow access outside the working directory
  --full-access       full access to the PC: any folder, no confirmations (dangerous)
  --no-tunnel         do not start a tunnel (localhost only)
  --tunnel <name>     tunnel for MCP: ngrok (default), cloudflare or tailscale
  --cloudflare-token <tok>  token of a named Cloudflare tunnel (with --public-url)
  --ngrok-token <tok> ngrok authtoken (not needed after `ngrok config add-authtoken`)
  --public-url <url>  fixed public address: an ngrok domain or a named Cloudflare tunnel's hostname
  --wait <sec>        how long to wait for a message per call (default 30)
  --reset-token       generate a new secret access key
  --no-open           do not open the web UI on start
  --window            open the native desktop window (default in the app)
  --no-window         run in console mode without the desktop window
  --lan               let devices on the same Wi-Fi/local network open the web UI (e.g. a phone)
  --no-ui             disable the web UI
  --hide-thoughts     do not show the agent's thoughts in the console (/think on to enable)
  --lang <en|ru>      interface language (default: the system language)
  --code-mode <m>     MCP tool mode: off (default), hybrid (6 tools) or strict (2 tools)
  --no-log            do not save the session log to ~/.keyless/logs
  --no-guard          disable the protection against the agent disconnecting itself (not recommended)
  --approve-timeout <sec>  how long to wait for a confirmation (10–90, default 75)
  --print-prompt      print the initial prompt for the agent and exit
"));
}

/// <summary>Settings saved in config.json (the "S" object of the Node version).</summary>
public sealed class Settings
{
    public bool FullAccess, Memory = true, ConfirmCommands = true, ConfirmWrites = true, AutoSafe;
    public int CommandTimeout = 60;
    public List<string> DenyPatterns = new();
    public List<string> DisabledSkills = new();
}
