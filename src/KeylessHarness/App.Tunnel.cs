using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── Tunnel: ngrok, Cloudflare Tunnel or Tailscale Funnel ───────────────────────────
    public static readonly string[] TunnelProviders = { "ngrok", "cloudflare", "tailscale", "auto" };

    public static string NormalizeTunnel(string p) => (p ?? "").Trim().ToLowerInvariant() switch
    {
        "cloudflare" or "cloudflared" or "cf" or "trycloudflare" => "cloudflare",
        "tailscale" or "funnel" or "ts" => "tailscale",
        "auto" or "automatic" => "auto",
        _ => "ngrok",
    };

    /// <summary>The tunnel actually started (Automatic resolves to one of the others).</summary>
    string tunnelActive;
    bool tailscaleReady, tailscalePreparing, tailscaleInstallTried, funnelPageOpened;

    public string TunnelLabel => (tunnelActive ?? args.TunnelProvider) switch { "cloudflare" => "Cloudflare Tunnel", "tailscale" => "Tailscale Funnel", "auto" => "automatic tunnel", _ => "ngrok" };

    // ngrok is used from NGROK, then from the copy keyless downloaded itself, then from PATH
    static string NGROK_PKG => $"{Platform}-{Arch}" switch
    {
        "win32-x64" => "windows-amd64.zip", "win32-arm64" => "windows-arm64.zip", "darwin-x64" => "darwin-amd64.zip",
        "darwin-arm64" => "darwin-arm64.zip", "linux-x64" => "linux-amd64.tgz", "linux-arm64" => "linux-arm64.tgz", _ => null,
    };
    // cloudflared is a single file on GitHub releases for these systems (macOS: brew install cloudflared)
    static string CLOUDFLARED_PKG => $"{Platform}-{Arch}" switch
    {
        "win32-x64" => "cloudflared-windows-amd64.exe", "linux-x64" => "cloudflared-linux-amd64", "linux-arm64" => "cloudflared-linux-arm64", _ => null,
    };
    const string NGROK_HELP = "Install it:\nWindows: winget install --id Ngrok.Ngrok\nmacOS:   brew install ngrok\nLinux:   https://ngrok.com/download\n…or choose another tunnel in Settings, or start with --no-tunnel and use your own way of publishing.";
    const string CLOUDFLARED_HELP = "Install cloudflared:\nWindows: winget install --id Cloudflare.cloudflared\nmacOS:   brew install cloudflared\nLinux:   https://developers.cloudflare.com/cloudflare-one/connections/connect-networks/downloads/\n…or choose another tunnel in Settings.";
    const string TAILSCALE_HELP = "Install Tailscale from https://tailscale.com/download, sign in on this PC (tailscale up) and allow Funnel for it in the Tailscale admin console (https://tailscale.com/kb/1223/funnel). …or choose another tunnel in Settings.";
    string TunnelHelp => (tunnelActive ?? args.TunnelProvider) switch { "cloudflare" => CLOUDFLARED_HELP, "tailscale" => TAILSCALE_HELP, _ => NGROK_HELP };

    bool ngrokDownloadTried, cloudflaredDownloadTried;
    int tunnelRetries;
    CancellationTokenSource tunnelRetryTimer;
    const int TUNNEL_RETRIES = 10;

    // Started from Finder or the app menu, PATH holds only the system folders: also look where these tools usually get installed
    static string[] NgrokDirs => OperatingSystem.IsMacOS() ? new[] { "/opt/homebrew/bin", "/usr/local/bin" }
        : OperatingSystem.IsLinux() ? new[] { "/usr/local/bin", "/usr/bin", "/snap/bin", Path.Combine(Home, ".local", "bin"), Path.Combine(Home, "bin") } : Array.Empty<string>();
    static string[] CloudflaredDirs => OperatingSystem.IsWindows()
        ? new[] { @"C:\Program Files (x86)\cloudflared", @"C:\Program Files\cloudflared", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links") }
        : NgrokDirs;
    static string[] TailscaleDirs => OperatingSystem.IsWindows() ? new[] { @"C:\Program Files\Tailscale", @"C:\Program Files (x86)\Tailscale" }
        : OperatingSystem.IsMacOS() ? new[] { "/opt/homebrew/bin", "/usr/local/bin", "/Applications/Tailscale.app/Contents/MacOS" } : NgrokDirs;

    string CloudflaredLocal => Path.Combine(Path.GetDirectoryName(NGROK_LOCAL)!, OperatingSystem.IsWindows() ? "cloudflared.exe" : "cloudflared");

    /// <summary>A tool from its environment variable, then from our own copy, then from PATH and the usual folders; just the name when not found.</summary>
    static string FindTool(string name, string envVar, string local, string[] dirs)
    {
        if (Environment.GetEnvironmentVariable(envVar) is { Length: > 0 } e) return e;
        if (local != null && File.Exists(local)) return local;
        var file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(x => x.Length > 0).Concat(dirs))
        {
            var p = Path.Combine(d, file);
            if (File.Exists(p)) return p;
            if (OperatingSystem.IsMacOS() && name == "tailscale" && File.Exists(Path.Combine(d, "Tailscale"))) return Path.Combine(d, "Tailscale");
        }
        return name; // not found: the start fails with "not found"
    }

    string FindNgrok() => FindTool("ngrok", "NGROK", NGROK_LOCAL, NgrokDirs);

    async Task DownloadNgrok()
    {
        var dir = Path.GetDirectoryName(NGROK_LOCAL)!;
        Directory.CreateDirectory(dir);
        using var http = new HttpClient(SimpleHandler(proxy)) { Timeout = TimeSpan.FromMinutes(5) };
        var r = await http.GetAsync($"https://bin.equinox.io/c/bNyj1mQVY4c/ngrok-v3-stable-{NGROK_PKG}");
        if (!r.IsSuccessStatusCode) throw new Exception($"HTTP {(int)r.StatusCode}");
        var bytes = await r.Content.ReadAsByteArrayAsync();
        await Task.Run(() =>
        {
            using var ms = new MemoryStream(bytes);
            if (NGROK_PKG.EndsWith(".zip")) { using var z = new ZipArchive(ms); z.ExtractToDirectory(dir, true); }
            else { using var gz = new GZipStream(ms, CompressionMode.Decompress); TarFile.ExtractToDirectory(gz, dir, true); }
        });
        if (!File.Exists(NGROK_LOCAL)) throw new Exception("ngrok was not in the archive");
        // unzip does not always keep the executable bit
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(NGROK_LOCAL, (UnixFileMode)0b111_101_101);
    }

    async Task DownloadCloudflared()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CloudflaredLocal)!);
        using var http = new HttpClient(SimpleHandler(proxy)) { Timeout = TimeSpan.FromMinutes(5) };
        var r = await http.GetAsync($"https://github.com/cloudflare/cloudflared/releases/latest/download/{CLOUDFLARED_PKG}");
        if (!r.IsSuccessStatusCode) throw new Exception($"HTTP {(int)r.StatusCode}");
        var tmp = CloudflaredLocal + ".part";
        await File.WriteAllBytesAsync(tmp, await r.Content.ReadAsByteArrayAsync());
        File.Move(tmp, CloudflaredLocal, true);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(CloudflaredLocal, (UnixFileMode)0b111_101_101);
    }

    /// <summary>The public https address in one line of the tunnel's output, or null.</summary>
    public static string TunnelUrlIn(string provider, string line) => provider switch
    {
        "cloudflare" => Regex.Match(line, @"https://(?!api\.)[a-z0-9-]+\.trycloudflare\.com\b") is { Success: true } m ? m.Value : null, // not the service address in error messages
        "tailscale" => Regex.Match(line, @"https://[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)*\.ts\.net(:\d+)?") is { Success: true } m ? m.Value : null,
        _ => Regex.IsMatch(line, "msg=\"?started tunnel\"?") && Regex.Match(line, @"\burl=(https://[^\s""]+)") is { Success: true } m ? m.Groups[1].Value : null,
    };

    void StartTunnel()
    {
        EventLoop.Clear(tunnelRetryTimer);
        tunnelRetryTimer = null;
        var chosen = args.TunnelProvider = NormalizeTunnel(args.TunnelProvider);
        // Automatic: Tailscale when it is installed, ngrok when there is a token, otherwise a Cloudflare quick tunnel (no account needed)
        var provider = chosen != "auto" ? chosen
            : FindTool("tailscale", "TAILSCALE", null, TailscaleDirs) != "tailscale" ? "tailscale"
            : !string.IsNullOrEmpty(args.NgrokToken) ? "ngrok" : "cloudflare";
        tunnelActive = provider;
        var label = TunnelLabel;
        var local = $"http://127.0.0.1:{args.Port}";
        string bin; List<string> targs; Dictionary<string, string> extraEnv = null;
        string fixedUrl = null; // a named Cloudflare tunnel: the address is set in the Cloudflare dashboard
        switch (provider)
        {
            case "cloudflare":
                bin = FindTool("cloudflared", "CLOUDFLARED", CloudflaredLocal, CloudflaredDirs);
                if (!string.IsNullOrEmpty(args.CloudflareToken))
                {
                    if (string.IsNullOrEmpty(args.PublicUrl)) { Sys("error", "A named Cloudflare tunnel needs its public address: put the hostname of the tunnel (https://…) in Settings → Connection → Public address, or remove the token to use a quick tunnel."); return; }
                    targs = new List<string> { "tunnel", "--no-autoupdate", "run" };
                    extraEnv = new Dictionary<string, string> { ["TUNNEL_TOKEN"] = args.CloudflareToken }; // not on the command line, so it does not show up in the process list
                    fixedUrl = args.PublicUrl;
                }
                else targs = new List<string> { "tunnel", "--no-autoupdate", "--url", local };
                break;
            case "tailscale":
                bin = FindTool("tailscale", "TAILSCALE", null, TailscaleDirs);
                targs = new List<string> { "funnel", "--yes", local }; // foreground: the funnel goes away when the process stops
                break;
            default:
                bin = FindNgrok();
                targs = new List<string> { "http", local, "--log", "stdout", "--log-format", "logfmt" };
                if (!string.IsNullOrEmpty(args.PublicUrl)) { targs.Add("--url"); targs.Add(args.PublicUrl); }
                // the token goes through the environment so it does not show up in the process list
                if (!string.IsNullOrEmpty(args.NgrokToken)) extraEnv = new Dictionary<string, string> { ["NGROK_AUTHTOKEN"] = args.NgrokToken };
                break;
        }
        // Tailscale sets itself up first: installed with winget on Windows when missing, started and signed in (the sign-in page opens by itself)
        if (provider == "tailscale" && !tailscaleReady)
        {
            if (tailscalePreparing) return;
            tailscalePreparing = true;
            var tsBin = bin;
            Loop.Post(async () =>
            {
                try { await PrepareTailscale(tsBin); }
                catch (Exception err) { Sys("error", $"Tailscale setup: {err.Message}. {TAILSCALE_HELP}"); }
                finally { tailscalePreparing = false; }
                tailscaleReady = true; // start the funnel anyway: its own messages say what is still missing
                if (!shuttingDown && tunnelProc == null) StartTunnel();
            });
            return;
        }
        var env = ChildProc.BaseEnv(ProxyEnv(extraEnv));
        Sys("info", fixedUrl != null || (provider == "ngrok" && !string.IsNullOrEmpty(args.PublicUrl)) ? $"Starting the {label} at {args.PublicUrl}…" : $"Starting the {label}…");
        var announced = false; var errorShown = false; var authFailed = false;
        var buf = "";
        void Announce(string url)
        {
            if (announced) return;
            announced = true; tunnelRetries = 0;
            PUBLIC_URL = url.TrimEnd('/');
            PrintConnectInfo();
        }
        void Error(string text, bool auth = false)
        {
            if (errorShown) return;
            errorShown = true;
            if (auth) authFailed = true;
            Sys("error", text);
        }
        void OnData(string d)
        {
            buf += d;
            var lines = Regex.Split(buf, @"\r?\n");
            buf = lines[^1];
            foreach (var s in lines.Take(lines.Length - 1))
            {
                if (fixedUrl != null) { if (Regex.IsMatch(s, "Registered tunnel connection", RegexOptions.IgnoreCase)) Announce(fixedUrl); }
                else if (TunnelUrlIn(provider, s) is { } url) { Announce(url); continue; }
                switch (provider)
                {
                    case "ngrok":
                        if (Regex.Match(s, @"ERR_NGROK_\d+") is { Success: true } e)
                        {
                            var auth = Regex.IsMatch(e.Value, @"ERR_NGROK_(105|107|4018)\b");
                            Error($"ngrok error {e.Value}" + (auth
                                ? ": an authtoken is required or it is wrong. Copy it from https://dashboard.ngrok.com/get-started/your-authtoken and paste it in Settings → Connection (web UI), or start with --ngrok-token <token>."
                                : $". See https://ngrok.com/docs/errors/{e.Value.ToLowerInvariant()}"), auth);
                        }
                        break;
                    case "cloudflare":
                        if (Regex.IsMatch(s, @"Unauthorized|invalid (tunnel )?token|token is (not valid|invalid)|failed to (unmarshal|parse) .*token", RegexOptions.IgnoreCase))
                            Error("Cloudflare did not accept the tunnel token. Copy it again from the Cloudflare dashboard (Networks → Tunnels → your tunnel), or remove it in Settings to use a quick tunnel.", true);
                        else if (Regex.IsMatch(s, @"failed to (request|create) quick tunnel|429 Too Many Requests", RegexOptions.IgnoreCase))
                            Error($"Cloudflare could not create a quick tunnel: {Js.Slice(s.Trim(), 0, 300)}");
                        break;
                    case "tailscale":
                        if (Regex.Match(s, @"https://login\.tailscale\.com/\S+") is { Success: true } lm)
                        {
                            if (!funnelPageOpened) { funnelPageOpened = true; OpenInSystemShell(lm.Value); }
                            Error($"Tailscale asks to allow Funnel for this PC: the page {lm.Value} opened in the browser. Allow it there, and the tunnel comes up by itself (or on the next retry).");
                        }
                        else if (Regex.IsMatch(s, @"not logged in|NeedsLogin|logged out|is Tailscale running|failed to connect to local Tailscale|access denied|funnel (is )?not (available|enabled)|requires", RegexOptions.IgnoreCase))
                            Error($"Tailscale: {Js.Slice(s.Trim(), 0, 300)}. {TAILSCALE_HELP}");
                        break;
                }
            }
        }
        ChildProc proc;
        try { proc = ChildProc.Start(ChildProc.Psi(bin, targs, null, env), OnData); }
        catch (Exception e)
        {
            var notFound = ChildProc.IsNotFound(e);
            if (notFound && provider == "ngrok" && NGROK_PKG != null && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NGROK")) && !ngrokDownloadTried)
            {
                ngrokDownloadTried = true;
                Sys("warn", "ngrok is not installed. Downloading it from ngrok.com, this takes a moment…");
                Loop.Post(async () =>
                {
                    try { await DownloadNgrok(); if (!shuttingDown && tunnelActive == "ngrok") StartTunnel(); }
                    catch (Exception err) { Sys("error", $"Could not download ngrok ({err.Message}). {NGROK_HELP}"); }
                });
            }
            else if (notFound && provider == "cloudflare" && CLOUDFLARED_PKG != null && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLOUDFLARED")) && !cloudflaredDownloadTried)
            {
                cloudflaredDownloadTried = true;
                Sys("warn", "cloudflared is not installed. Downloading it from github.com/cloudflare/cloudflared, this takes a moment…");
                Loop.Post(async () =>
                {
                    try { await DownloadCloudflared(); if (!shuttingDown && tunnelActive == "cloudflare") StartTunnel(); }
                    catch (Exception err) { Sys("error", $"Could not download cloudflared ({err.Message}). {CLOUDFLARED_HELP}"); }
                });
            }
            else if (notFound) Sys("error", $"{(provider == "cloudflare" ? "cloudflared" : provider)} not found. {TunnelHelp}");
            else Sys("error", $"{label} error: {e.Message}");
            return;
        }
        tunnelProc = proc;
        Loop.Post(async () =>
        {
            var code = await proc.Exited;
            await Task.WhenAny(proc.Closed, Task.Delay(500));
            if (tunnelProc != proc) return; // replaced by a restart
            tunnelProc = null;
            if (shuttingDown) return;
            Sys("warn", $"{label} exited (code {code})");
            if (authFailed) return; // a missing or wrong token will not fix itself
            if (tunnelRetries >= TUNNEL_RETRIES)
            {
                Sys("error", $"The {label} did not come back after {TUNNEL_RETRIES} attempts. Check the internet connection and the tunnel settings, then restart the tunnel or keyless.");
                return;
            }
            var delay = (int)Math.Min(2000 * Math.Pow(2, tunnelRetries), 30_000);
            tunnelRetries++;
            PUBLIC_URL = args.PublicUrl;
            Sys("info", $"Reconnecting the {label} in {delay / 1000} s (attempt {tunnelRetries} of {TUNNEL_RETRIES})…");
            tunnelRetryTimer = Loop.SetTimeout(delay, () => { tunnelRetryTimer = null; if (!shuttingDown && tunnelProc == null) StartTunnel(); });
        });
    }

    /// <summary>Installs Tailscale on Windows when it is missing, then makes sure it runs and is signed in.</summary>
    async Task PrepareTailscale(string bin)
    {
        if (bin == "tailscale" && OperatingSystem.IsWindows() && !tailscaleInstallTried && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TAILSCALE")))
        {
            tailscaleInstallTried = true;
            Sys("warn", "Installing Tailscale with winget (Windows may ask for permission)…");
            var (code, _) = await RunTool("winget", new[] { "install", "--id", "Tailscale.Tailscale", "-e", "--silent", "--accept-package-agreements", "--accept-source-agreements" }, 600_000, null);
            bin = FindTool("tailscale", "TAILSCALE", null, TailscaleDirs);
            if (bin == "tailscale") throw new Exception($"winget could not install it (exit code {code})");
            Sys("success", "Installed Tailscale");
        }
        if (bin == "tailscale") return; // not found: the start reports it with the install help
        var (_, st) = await RunTool(bin, new[] { "status", "--json" }, 15_000, null);
        var state = Regex.Match(st, "\"BackendState\"\\s*:\\s*\"(\\w+)\"") is { Success: true } m ? m.Groups[1].Value : "";
        if (state == "Running") return;
        Sys("info", "Starting Tailscale on this PC; if it needs a sign-in, the page opens in the browser…");
        var opened = false;
        await RunTool(bin, new[] { "up" }, 300_000, line =>
        {
            if (opened || Regex.Match(line, @"https://login\.tailscale\.com/\S+") is not { Success: true } lm) return;
            opened = true;
            OpenInSystemShell(lm.Value);
            Sys("warn", $"Sign in to Tailscale in the browser to finish the setup: {lm.Value}");
        });
        Sys("success", "Tailscale is ready");
    }

    /// <summary>Runs a helper program to the end (or the timeout) and returns its exit code and output.</summary>
    async Task<(int code, string output)> RunTool(string bin, IEnumerable<string> argv, int timeoutMs, Action<string> onLine)
    {
        var sb = new System.Text.StringBuilder(); var buf = "";
        ChildProc p;
        try
        {
            p = ChildProc.Start(ChildProc.Psi(bin, argv, null, ChildProc.BaseEnv(ProxyEnv())), d =>
            {
                lock (sb)
                {
                    sb.Append(d); buf += d;
                    var parts = Regex.Split(buf, @"\r?\n"); buf = parts[^1];
                    foreach (var l in parts.Take(parts.Length - 1)) onLine?.Invoke(l);
                }
            });
        }
        catch (Exception e) when (ChildProc.IsNotFound(e)) { return (-1, ""); }
        if (await Task.WhenAny(p.Exited, Task.Delay(timeoutMs)) != p.Exited) { p.KillTree(); return (-2, sb.ToString()); }
        await Task.WhenAny(p.Closed, Task.Delay(500));
        lock (sb) { if (buf.Length > 0) onLine?.Invoke(buf); return (p.Exited.Result, sb.ToString()); }
    }

    public void RestartTunnel()
    {
        tunnelRetries = 0;
        EventLoop.Clear(tunnelRetryTimer);
        tunnelRetryTimer = null;
        var old = tunnelProc;
        tunnelProc = null;
        PUBLIC_URL = args.PublicUrl;
        old?.Kill();
        ScheduleState();
        Loop.SetTimeout(800, () => { if (!shuttingDown && tunnelProc == null) StartTunnel(); }); // let the old session close first
    }


    /// <summary>Opens a file or folder in the OS file manager (no browser engine).</summary>
    public static void OpenInSystemShell(string target)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", new[] { target }) { UseShellExecute = false });
        }
        catch
        {
            if (OperatingSystem.IsWindows())
            {
                try { Process.Start(new ProcessStartInfo("explorer.exe", target) { UseShellExecute = false }); }
                catch { }
            }
        }
    }
}

