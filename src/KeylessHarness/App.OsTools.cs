using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── macOS / Linux / Windows tools ───────────────────────────
    // Each set is registered only on its own system. Programs are started directly (no shell), so arguments need no escaping.
    public sealed record ArgvResult(int Code, string Out);

    public static async Task<ArgvResult> RunArgv(string bin, IEnumerable<string> argv = null, string input = null, int timeout = 30, IDictionary<string, string> env = null)
    {
        var e = ChildProc.BaseEnv(env);
        e["KEYLESS_CHILD"] = "1";
        var sb = new StringBuilder();
        ChildProc c;
        try
        {
            c = ChildProc.Start(ChildProc.Psi(bin, argv, null, e), d => { if (sb.Length < 400_000) sb.Append(Terminal.StripAnsi(d)); }, false, input);
        }
        catch (Exception ex) { return new ArgvResult(-1, ChildProc.IsNotFound(ex) ? $"{bin} is not installed" : $"Failed to start {bin}: {ex.Message}"); }
        var t = Loop.SetTimeout(Math.Min(timeout, 95) * 1000, c.KillTree);
        var code = await c.Exited;
        // xclip & co. stay in the background and keep the pipes open: do not wait for them to close
        await Task.WhenAny(c.Closed, Task.Delay(300));
        await Task.Yield();
        EventLoop.Clear(t);
        return new ArgvResult(code, sb.ToString());
    }

    static string[] PathExts(string pathExtEnv = null) =>
        (pathExtEnv ?? Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(e => (e.StartsWith('.') ? e : "." + e).ToLowerInvariant())
            .ToArray();

    /// <summary>Yields every matching executable path for <paramref name="b"/> on PATH (honoring PATHEXT on Windows).</summary>
    public static IEnumerable<string> FindBins(string b, string pathEnv = null, string pathExtEnv = null)
    {
        if (string.IsNullOrWhiteSpace(b)) yield break;
        var win = OperatingSystem.IsWindows();
        var exts = win ? PathExts(pathExtEnv) : Array.Empty<string>();
        var hasKnownExt = win && exts.Any(e => b.EndsWith(e, StringComparison.OrdinalIgnoreCase));
        foreach (var rawDir in (pathEnv ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var d = rawDir.Trim().Trim('"');
            if (d.Length == 0) continue;
            if (!win || hasKnownExt)
            {
                string direct = null;
                try
                {
                    var p = Path.Combine(d, b);
                    if (File.Exists(p)) direct = p;
                }
                catch { }
                if (direct != null) { yield return direct; continue; }
            }
            if (!win) continue;
            foreach (var ext in exts)
            {
                if (b.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) continue;
                string withExt = null;
                try
                {
                    var p = Path.Combine(d, b + ext);
                    if (File.Exists(p)) withExt = p;
                }
                catch { }
                if (withExt != null) { yield return withExt; break; }
            }
        }
    }

    public static string FindBin(string b, string pathEnv = null, string pathExtEnv = null) =>
        FindBins(b, pathEnv, pathExtEnv).FirstOrDefault();

    public static bool HasBin(string b) => FindBin(b) != null;

    static ToolResult ArgvRes(ArgvResult r, string okText = null)
    {
        if (r.Code == 0) { var t = okText ?? Truncate(r.Out); return new ToolResult(t.Length > 0 ? t : "OK"); }
        var o = Truncate(r.Out);
        return new ToolResult($"exit_code: {r.Code}\n{(o.Length > 0 ? o : "(no output)")}", true);
    }

    // http(s)/mailto links go as they are; anything else is a path inside the allowed folders
    string OpenTarget(string target) => Regex.IsMatch(target, "^(https?|mailto):", RegexOptions.IgnoreCase) ? target : ResolveSafe(target);
    static string Need(JsonObject a, string name) { var v = Js.StrOrNull(a[name]); if (string.IsNullOrEmpty(v)) throw new Exception($"The {name} parameter is required"); return v; }
    static readonly Regex SERVICE_RE = new(@"^[A-Za-z0-9_@.:-]+$"), PACKAGE_RE = new(@"^[A-Za-z0-9_.+:@-]+$");

    // PowerShell gets the script as -EncodedCommand; user values go only through NC_* environment variables, so nothing needs escaping
    static async Task<ArgvResult> Pwsh(IEnumerable<string> lines, IDictionary<string, string> env = null, int timeout = 30)
    {
        var script = string.Join("\n", new[] { "$ErrorActionPreference = \"Stop\"", "$ProgressPreference = \"SilentlyContinue\"", "[Console]::OutputEncoding = [Text.Encoding]::UTF8" }.Concat(lines));
        var r = await RunArgv("powershell.exe", new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) }, null, timeout, env);
        // PowerShell writes its progress ("Preparing modules for first use") to stderr as CLIXML: drop it
        return r with { Out = Regex.Replace(r.Out, @"#< CLIXML\s*<Objs[\s\S]*?</Objs>", "").Trim() };
    }

    // a GUI program keeps running on its own: do not wait for it
    static async Task<ToolResult> LaunchDetached(string bin, IEnumerable<string> argv)
    {
        Process p;
        try
        {
            var psi = ChildProc.Psi(bin, argv);
            psi.UseShellExecute = false;
            psi.Environment["KEYLESS_CHILD"] = "1";
            p = Process.Start(psi);
        }
        catch (Exception e) { return new ToolResult(ChildProc.IsNotFound(e) ? $"{bin} not found" : e.Message, true); }
        await Task.Delay(700);
        return new ToolResult($"Started: {bin} (pid {p?.Id})");
    }

    static int ToPid(JsonNode v)
    {
        var n = Js.Num(v);
        if (double.IsNaN(n) || n != Math.Floor(n) || n <= 0) throw new Exception("pid must be a positive whole number");
        return (int)n;
    }

    string ShotFile(JsonObject a) => ResolveSafe(Arg(a, "path") is { Length: > 0 } p ? p : $"screenshot-{Js.Now()}.png");

    static readonly HashSet<string> AD_READ_ONLY = new(StringComparer.OrdinalIgnoreCase)
    {
        "list-apps", "list-windows", "list-displays", "list-surfaces",
        "snapshot", "find", "get", "is", "screenshot", "status", "permissions",
        "version", "--version", "-v", "--help", "-h", "skills", "clipboard-get", "trace", "wait",
    };

    static string ResolveAgentDesktop()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrEmpty(appData))
        {
            var native = Path.Combine(appData, "npm", "node_modules", "agent-desktop", "bin", "agent-desktop-win32-x64.exe");
            if (File.Exists(native)) return native;
            var npmCmd = Path.Combine(appData, "npm", "agent-desktop.cmd");
            if (File.Exists(npmCmd)) return npmCmd;
        }
        if (FindBin("agent-desktop") is { } adBin) return adBin;
        var agyCmd = Path.Combine(Home, ".gemini", "antigravity", "bin", "agent-desktop.cmd");
        if (File.Exists(agyCmd)) return agyCmd;
        return null;
    }

    static List<string> SplitArgv(string raw)
    {
        var args = new List<string>();
        var cur = new System.Text.StringBuilder();
        char quote = '\0';
        bool inToken = false;
        for (int i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (quote != '\0')
            {
                if (ch == '\\' && i + 1 < raw.Length && raw[i + 1] == quote) { cur.Append(quote); i++; }
                else if (ch == quote) quote = '\0';
                else cur.Append(ch);
                inToken = true;
            }
            else if (ch is '"' or '\'') { quote = ch; inToken = true; }
            else if (char.IsWhiteSpace(ch)) { if (inToken) { args.Add(cur.ToString()); cur.Clear(); inToken = false; } }
            else { cur.Append(ch); inToken = true; }
        }
        if (inToken) args.Add(cur.ToString());
        return args;
    }

    async Task<ToolResult> WinAgentDesktop(JsonObject a, ToolCtx _)
    {
        var raw = Need(a, "command").Trim();
        if (raw.StartsWith("agent-desktop ", StringComparison.OrdinalIgnoreCase)) raw = raw[14..].TrimStart();
        else if (raw.Equals("agent-desktop", StringComparison.OrdinalIgnoreCase)) raw = "--help";
        var argv = SplitArgv(raw);
        if (argv.Count == 0) throw new Exception("Empty command");
        var bin = ResolveAgentDesktop();
        if (bin == null) return new ToolResult("agent-desktop CLI is not installed on this PC. Install via: npm install -g agent-desktop", true);

        var sub = argv.FirstOrDefault(x => !x.StartsWith('-')) ?? argv[0];
        var headed = argv.Any(x => x.Equals("--headed", StringComparison.OrdinalIgnoreCase));
        if (headed || !AD_READ_ONLY.Contains(sub))
            await Approve("Desktop UI: agent-desktop", raw, "command");

        var timeout = (int)Math.Clamp(Js.NumOr(a["timeout"], 30), 1, 95);
        return ArgvRes(await RunArgv(bin, argv, null, timeout));
    }

    static readonly (string bin, Func<string, string[]> argv)[] LINUX_SHOT =
    {
        ("gnome-screenshot", f => new[] { "-f", f }),
        ("spectacle", f => new[] { "-b", "-n", "-f", "-o", f }),
        ("grim", f => new[] { f }),
        ("scrot", f => new[] { f }),
        ("maim", f => new[] { f }),
        ("import", f => new[] { "-window", "root", f }),
    };

    static (string bin, string[] argv)? ClipboardCmd(bool write)
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) && HasBin(write ? "wl-copy" : "wl-paste")) return write ? ("wl-copy", Array.Empty<string>()) : ("wl-paste", new[] { "--no-newline" });
        if (HasBin("xclip")) return ("xclip", new[] { "-selection", "clipboard", write ? "-i" : "-o" });
        if (HasBin("xsel")) return ("xsel", new[] { "--clipboard", write ? "--input" : "--output" });
        return null;
    }

    static readonly (string pm, Dictionary<string, string[]> cmds)[] PKG =
    {
        ("apt-get", new() { ["search"] = new[] { "apt-cache", "search" }, ["info"] = new[] { "apt-cache", "show" }, ["install"] = new[] { "apt-get", "install", "-y" } }),
        ("dnf", new() { ["search"] = new[] { "dnf", "search" }, ["info"] = new[] { "dnf", "info" }, ["install"] = new[] { "dnf", "install", "-y" } }),
        ("pacman", new() { ["search"] = new[] { "pacman", "-Ss" }, ["info"] = new[] { "pacman", "-Si" }, ["install"] = new[] { "pacman", "-S", "--noconfirm" } }),
        ("zypper", new() { ["search"] = new[] { "zypper", "search" }, ["info"] = new[] { "zypper", "info" }, ["install"] = new[] { "zypper", "--non-interactive", "install" } }),
    };

    Dictionary<string, Func<JsonObject, ToolCtx, Task<ToolResult>>> OsHandlers() => new()
    {
        // ── macOS
        ["mac_open"] = async (a, _) =>
        {
            var target = Arg(a, "target"); var app = Arg(a, "app");
            if (string.IsNullOrEmpty(target) && string.IsNullOrEmpty(app)) throw new Exception("Give target or app");
            var argv = new List<string>();
            if (!string.IsNullOrEmpty(app)) { argv.Add("-a"); argv.Add(app); }
            if (Js.Truthy(a["reveal"])) argv.Add("-R");
            if (!string.IsNullOrEmpty(target)) argv.Add(OpenTarget(target));
            await Approve("Open on the Mac", $"open {string.Join(" ", argv)}");
            return ArgvRes(await RunArgv("open", argv), $"Opened: {string.Join(" ", argv)}");
        },
        ["mac_notify"] = async (a, _) => ArgvRes(await RunArgv("osascript", new[] { "-e", "on run argv", "-e", "display notification (item 2 of argv) with title (item 1 of argv)", "-e", "end run", Arg(a, "title", "keyless"), Need(a, "text") }), "Notification shown"),
        ["mac_clipboard"] = async (a, _) =>
        {
            if (Arg(a, "action") == "write")
            {
                var text = Arg(a, "text", "");
                await Approve("Replace the clipboard", Js.Slice(text, 0, 500), "write");
                return ArgvRes(await RunArgv("pbcopy", null, text), "Copied to the clipboard");
            }
            await Approve("Read the clipboard");
            var r = await RunArgv("pbpaste");
            var t = Truncate(r.Out);
            return ArgvRes(r, t.Length > 0 ? t : "(the clipboard is empty)");
        },
        ["mac_screenshot"] = async (a, _) =>
        {
            var file = ShotFile(a);
            await Approve("Take a screenshot", file, "write");
            return ArgvRes(await RunArgv("screencapture", new[] { "-x", file }), $"Saved: {file}");
        },
        ["mac_applescript"] = async (a, _) =>
        {
            var script = Need(a, "script");
            await Approve("Run AppleScript", script, "command", true);
            return ArgvRes(await RunArgv("osascript", null, script, 60));
        },

        // ── Linux
        ["linux_open"] = async (a, _) =>
        {
            var t = OpenTarget(Need(a, "target"));
            await Approve("Open", t);
            return ArgvRes(await RunArgv("xdg-open", new[] { t }), $"Opened: {t}");
        },
        ["linux_notify"] = async (a, _) => ArgvRes(await RunArgv("notify-send", new[] { Arg(a, "title", "keyless"), Need(a, "text") }), "Notification shown"),
        ["linux_clipboard"] = async (a, _) =>
        {
            var write = Arg(a, "action") == "write";
            var c = ClipboardCmd(write);
            if (c == null) return new ToolResult("No clipboard tool found: install wl-clipboard (Wayland) or xclip (X11).", true);
            var text = Arg(a, "text", "");
            await Approve(write ? "Replace the clipboard" : "Read the clipboard", write ? Js.Slice(text, 0, 500) : "", write ? "write" : "command");
            var r = await RunArgv(c.Value.bin, c.Value.argv, write ? text : null);
            var t = Truncate(r.Out);
            return ArgvRes(r, write ? "Copied to the clipboard" : t.Length > 0 ? t : "(the clipboard is empty)");
        },
        ["linux_service"] = async (a, _) =>
        {
            var action = Arg(a, "action"); var user = Js.Truthy(a["user"]);
            if (!new[] { "list", "status", "start", "stop", "restart" }.Contains(action)) throw new Exception("action: list, status, start, stop or restart");
            var bas = (user ? new[] { "--user" } : Array.Empty<string>()).Concat(new[] { "--no-pager", "--no-ask-password" }).ToList();
            if (action == "list") return ArgvRes(await RunArgv("systemctl", bas.Concat(new[] { "list-units", "--type=service" })));
            var name = Need(a, "name");
            if (!SERVICE_RE.IsMatch(name)) throw new Exception("Invalid service name");
            if (action != "status") await Approve($"systemctl {action}", $"{(user ? "--user " : "")}{name}", "command", true);
            var r = await RunArgv("systemctl", bas.Concat(new[] { action, name }));
            // status exits with 3 for a stopped service: that is still a normal answer
            return action == "status" && r.Code == 3 ? new ToolResult(Truncate(r.Out)) : ArgvRes(r, $"{action}: {name} OK");
        },
        ["linux_packages"] = async (a, _) =>
        {
            var action = Arg(a, "action");
            var found = PKG.FirstOrDefault(x => HasBin(x.pm));
            var pm = found.pm;
            if (action == "detect") return new ToolResult(pm != null ? $"Package manager: {pm}" : "No apt-get, dnf, pacman or zypper found");
            if (pm == null) return new ToolResult("No supported package manager found", true);
            if (action == null || !found.cmds.TryGetValue(action, out var cmd)) throw new Exception("action: detect, search, info or install");
            var name = Need(a, "name");
            if (!PACKAGE_RE.IsMatch(name)) throw new Exception("Invalid package name");
            if (action != "install") return ArgvRes(await RunArgv(cmd[0], cmd.Skip(1).Append(name), null, 60));
            await Approve("Install a package", $"{pm}: {name}", "command", true);
            var r = await RunArgv("sudo", new[] { "-n" }.Concat(cmd).Append(name), null, 95);
            if (r.Code != 0 && Regex.IsMatch(r.Out, "password is required", RegexOptions.IgnoreCase))
                return new ToolResult($"sudo needs a password, which keyless cannot type. Ask the user to run in a terminal: sudo {string.Join(" ", cmd.Append(name))}", true);
            return ArgvRes(r, $"Installed: {name}\n\n{Truncate(r.Out, 3000)}");
        },
        ["linux_screenshot"] = async (a, _) =>
        {
            var file = ShotFile(a);
            var tools = LINUX_SHOT.Where(x => HasBin(x.bin)).ToList();
            if (tools.Count == 0) return new ToolResult("No screenshot tool found. Install one, e.g. gnome-screenshot, grim (Wayland) or scrot (X11).", true);
            await Approve("Take a screenshot", file, "write");
            var fails = new List<string>();
            foreach (var (bin, argv) in tools)
            {
                var r = await RunArgv(bin, argv(file), null, 20);
                if (r.Code == 0 && File.Exists(file)) return new ToolResult($"Saved: {file} ({bin})");
                var t = Truncate(r.Out, 300);
                fails.Add($"{bin}: {(t.Length > 0 ? t : $"exit_code {r.Code}")}");
            }
            return new ToolResult($"Could not take a screenshot:\n{string.Join("\n", fails)}", true);
        },
        ["linux_launch"] = async (a, _) =>
        {
            var app = Need(a, "app");
            if (a["args"] is not null && a["args"] is not JsonArray) throw new Exception("args must be a list of strings");
            var argv = ((a["args"] as JsonArray) ?? new JsonArray()).Select(x => Js.Str(x)).ToList();
            var desktop = !app.Contains('/') && !HasBin(app) && HasBin("gtk-launch");
            await Approve("Start a program", string.Join(" ", new[] { app }.Concat(argv)));
            return desktop ? await LaunchDetached("gtk-launch", new[] { app }.Concat(argv)) : await LaunchDetached(app, argv);
        },
        ["linux_processes"] = async (a, _) =>
        {
            if (Arg(a, "action") == "kill")
            {
                var id = ToPid(a["pid"]);
                var who = (await RunArgv("ps", new[] { "-o", "pid=,comm=", "-p", id.ToString() })).Out.Trim();
                if (who.Length == 0) return new ToolResult($"No process with pid {id}", true);
                await Approve("Stop a process", who, "command", true);
                return ArgvRes(await RunArgv("kill", new[] { Js.Truthy(a["force"]) ? "-KILL" : "-TERM", id.ToString() }), $"Stopped: {who}");
            }
            var r = await RunArgv("ps", new[] { "-eo", "pid,comm,%cpu,%mem,args", "--sort=-%cpu" });
            if (r.Code != 0) return ArgvRes(r);
            var rows = r.Out.Split('\n').Where(x => x.Length > 0).ToList();
            if (rows.Count == 0) return new ToolResult("");
            var q = Arg(a, "name", "").ToLowerInvariant();
            return new ToolResult(string.Join("\n", new[] { rows[0] }.Concat(rows.Skip(1).Where(s => q.Length == 0 || s.ToLowerInvariant().Contains(q)).Take(50))));
        },

        // ── Windows
        ["win_open"] = async (a, _) =>
        {
            var t = Need(a, "target");
            var cmdArgs = Arg(a, "args", "");
            var admin = Js.Truthy(a["admin"]);
            var file = Regex.IsMatch(t, "^(https?|mailto):", RegexOptions.IgnoreCase) || !Regex.IsMatch(t, @"[\\/]") ? t : ResolveSafe(t);
            await Approve(admin ? "Start as administrator" : "Open", string.Join(" ", new[] { file, cmdArgs }.Where(x => x.Length > 0)), "command", admin);
            return ArgvRes(await Pwsh(new[]
            {
                "$a = @{ FilePath = $env:NC_FILE; WorkingDirectory = $env:NC_DIR; PassThru = $true }",
                "if ($env:NC_ARGS) { $a.ArgumentList = $env:NC_ARGS }",
                "if ($env:NC_ADMIN -eq \"1\") { $a.Verb = \"RunAs\" }",
                "$p = Start-Process @a",
                "if ($p) { \"Started: $($p.ProcessName) (pid $($p.Id))\" } else { \"Opened\" }",
            }, new Dictionary<string, string> { ["NC_FILE"] = file, ["NC_DIR"] = ResolveSafe("."), ["NC_ARGS"] = cmdArgs, ["NC_ADMIN"] = admin ? "1" : "" }));
        },
        ["win_screenshot"] = async (a, _) =>
        {
            var file = ShotFile(a);
            var win = Arg(a, "window").Trim();
            await Approve(win.Length > 0 ? $"Take a window screenshot ({win})" : "Take a screenshot", file, "write");
            if (win.Length == 0)
            {
                return ArgvRes(await Pwsh(new[]
                {
                    "Add-Type -AssemblyName System.Windows.Forms, System.Drawing",
                    // without this a scaled display (125%, 150%) gives only part of the screen
                    "Add-Type -Name Dpi -Namespace NC -MemberDefinition \"[DllImport(\"\"user32.dll\"\")] public static extern bool SetProcessDPIAware();\"",
                    "[NC.Dpi]::SetProcessDPIAware() | Out-Null",
                    "$b = [System.Windows.Forms.SystemInformation]::VirtualScreen",
                    "$bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height",
                    "$g = [System.Drawing.Graphics]::FromImage($bmp)",
                    "$g.CopyFromScreen($b.Left, $b.Top, 0, 0, $bmp.Size)",
                    "$bmp.Save($env:NC_FILE, [System.Drawing.Imaging.ImageFormat]::Png)",
                    "$g.Dispose(); $bmp.Dispose()",
                    "\"Saved: $($env:NC_FILE) ($($b.Width)x$($b.Height))\"",
                }, new Dictionary<string, string> { ["NC_FILE"] = file }));
            }
            // P-42: Capture a specific top-level window by title substring, process name, or PID
            return ArgvRes(await Pwsh(new[]
            {
                "Add-Type -AssemblyName System.Windows.Forms, System.Drawing",
                "Add-Type -Namespace NC -Name WinShot -MemberDefinition '",
                "  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }",
                "  [DllImport(\"user32.dll\")] public static extern bool SetProcessDPIAware();",
                "  [DllImport(\"user32.dll\")] public static extern bool GetWindowRect(IntPtr h, out RECT r);",
                "  [DllImport(\"user32.dll\")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);",
                "  [DllImport(\"dwmapi.dll\")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int sz);",
                "'",
                "[NC.WinShot]::SetProcessDPIAware() | Out-Null",
                "$q = $env:NC_WIN",
                "$procs = Get-Process | Where-Object { $_.MainWindowHandle -ne 0 -and $_.MainWindowTitle }",
                "$hit = $procs | Where-Object { $_.Id.ToString() -eq $q -or $_.ProcessName.IndexOf($q, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or $_.MainWindowTitle.IndexOf($q, [StringComparison]::OrdinalIgnoreCase) -ge 0 } | Select-Object -First 1",
                "if (-not $hit) { $avail = ($procs | Select-Object -First 12 | ForEach-Object { \"$($_.ProcessName): $($_.MainWindowTitle)\" }) -join '; '; throw \"Window not found: $q. Visible: $avail\" }",
                "$h = $hit.MainWindowHandle",
                "$r = New-Object NC.WinShot+RECT",
                "$hr = [NC.WinShot]::DwmGetWindowAttribute($h, 9, [ref]$r, [System.Runtime.InteropServices.Marshal]::SizeOf($r))",
                "if ($hr -ne 0 -or ($r.Right - $r.Left) -le 0) { [NC.WinShot]::GetWindowRect($h, [ref]$r) | Out-Null }",
                "$w = [Math]::Max(1, $r.Right - $r.Left); $ht = [Math]::Max(1, $r.Bottom - $r.Top)",
                "$bmp = New-Object System.Drawing.Bitmap $w, $ht",
                "$g = [System.Drawing.Graphics]::FromImage($bmp)",
                "$hdc = $g.GetHdc(); $ok = [NC.WinShot]::PrintWindow($h, $hdc, 2); $g.ReleaseHdc($hdc)",
                "if (-not $ok) { $g.CopyFromScreen($r.Left, $r.Top, 0, 0, $bmp.Size) }",
                "$bmp.Save($env:NC_FILE, [System.Drawing.Imaging.ImageFormat]::Png)",
                "$g.Dispose(); $bmp.Dispose()",
                "\"Saved: $($env:NC_FILE) ($($w)x$($ht)) · window: $($hit.MainWindowTitle)\"",
            }, new Dictionary<string, string> { ["NC_FILE"] = file, ["NC_WIN"] = win }));
        },
        ["win_clipboard"] = async (a, _) =>
        {
            if (Arg(a, "action") == "write")
            {
                var t = Need(a, "text");
                if (t.Length > 30000) throw new Exception("The text is too long (max 30 000 characters)");
                await Approve("Replace the clipboard", Js.Slice(t, 0, 500), "write");
                return ArgvRes(await Pwsh(new[] { "Set-Clipboard -Value $env:NC_TEXT" }, new Dictionary<string, string> { ["NC_TEXT"] = t }), "Copied to the clipboard");
            }
            await Approve("Read the clipboard");
            var r = await Pwsh(new[] { "$c = Get-Clipboard -Raw", "if ($c) { $c }" });
            var o = Truncate(r.Out);
            return ArgvRes(r, o.Length > 0 ? o : "(the clipboard is empty)");
        },
        ["win_notify"] = async (a, _) => ArgvRes(await Pwsh(new[]
        {
            "Add-Type -AssemblyName System.Windows.Forms, System.Drawing",
            "$n = New-Object System.Windows.Forms.NotifyIcon",
            "$n.Icon = [System.Drawing.SystemIcons]::Information",
            "$n.Visible = $true",
            "$n.ShowBalloonTip(8000, $env:NC_TITLE, $env:NC_TEXT, \"Info\")",
            "Start-Sleep -Seconds 6",
            "$n.Dispose()",
        }, new Dictionary<string, string> { ["NC_TITLE"] = Arg(a, "title", "keyless"), ["NC_TEXT"] = Need(a, "text") }, 20), "Notification shown"),
        ["win_processes"] = async (a, _) =>
        {
            var action = Arg(a, "action");
            if (action == "kill")
            {
                var id = ToPid(a["pid"]);
                var env = new Dictionary<string, string> { ["NC_PID"] = id.ToString() };
                var who = await Pwsh(new[] { "$p = Get-Process -Id ([int]$env:NC_PID)", "\"$($p.ProcessName) (pid $($p.Id)) $($p.MainWindowTitle)\"" }, env);
                if (who.Code != 0) return new ToolResult($"No process with pid {id}", true);
                await Approve("Stop a process", who.Out.Trim(), "command", true);
                return ArgvRes(await Pwsh(new[] { "Stop-Process -Id ([int]$env:NC_PID) -Force" }, env), $"Stopped: {who.Out.Trim()}");
            }
            return ArgvRes(await Pwsh(new[]
            {
                "$q = $env:NC_NAME",
                "$p = Get-Process | Where-Object { -not $q -or $_.ProcessName -like \"*$q*\" -or $_.MainWindowTitle -like \"*$q*\" }",
                "if ($env:NC_WIN -eq \"1\") { $p = $p | Where-Object { $_.MainWindowTitle } }",
                "$p | Sort-Object CPU -Descending | Select-Object -First 50 Id, ProcessName, @{n=\"CPU_s\"; e={[math]::Round($_.CPU, 1)}}, @{n=\"RAM_MB\"; e={[math]::Round($_.WorkingSet64 / 1MB)}}, MainWindowTitle | Format-Table -AutoSize | Out-String -Width 220",
            }, new Dictionary<string, string> { ["NC_NAME"] = Arg(a, "name", ""), ["NC_WIN"] = action == "windows" ? "1" : "" }));
        },
        ["win_apps"] = async (a, _) => ArgvRes(await Pwsh(new[]
        {
            "$keys = \"HKLM:\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\*\", \"HKLM:\\Software\\WOW6432Node\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\*\", \"HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\*\"",
            "$q = $env:NC_NAME",
            "Get-ItemProperty $keys -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -and (-not $q -or $_.DisplayName -like \"*$q*\") } | Sort-Object DisplayName -Unique | Select-Object -First 150 DisplayName, DisplayVersion, Publisher | Format-Table -AutoSize | Out-String -Width 220",
        }, new Dictionary<string, string> { ["NC_NAME"] = Arg(a, "name", "") })),
        ["agent_desktop"] = WinAgentDesktop,
    };
}
