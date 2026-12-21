// keyless — a Claude Code-style agent bridge: an AI agent works on your PC over MCP.
// Starts a local MCP server, publishes it through an ngrok tunnel
// and gives the AI agent access to your PC: files, commands, a chat in the console and in a web UI.
// The C# port of src/server.js: the same behaviour, files and web UI, one self-contained program.

using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    /// <summary>The version from Directory.Build.props (the same one the installer and the build tool use).</summary>
    public static readonly string Version = typeof(App).Assembly.GetName().Version is { } v
        ? $"{v.Major}.{v.Minor}.{v.Build}"
        : "0.0.0";
    public static readonly string[] SupportedProtocols = { "2025-06-18", "2025-03-26", "2024-11-05" };
    public const string STOP = "\u0000__STOP__";

    // NO_MESSAGES: the first words of the "silence" reply produced by ToolWait().
    public const string NO_MESSAGES = "No new messages";
    public const int MIN_POLL_MS = 10_000;
    public const int LISTEN_POLLS = 3;
    public static readonly string AGENT_PROMPT = Embedded.AgentPrompt;

    public static EventLoop Loop { get; set; } = new();

    // ─────────────────────────── Models ───────────────────────────
    public string currentModel = "MCP";

    /// <summary>MCP-only mode: the external agent's model is chosen on its side. Returns "MCP" or null for unknown values.</summary>
    public object SetModel(string name, bool fromMcp = false)
    {
        if (fromMcp) return currentModel;
        var requested = (name ?? "").Trim();
        if (requested.Equals("auto", StringComparison.OrdinalIgnoreCase) || requested.Equals("mcp", StringComparison.OrdinalIgnoreCase))
        {
            currentModel = "MCP";
            ScheduleState();
            return currentModel;
        }
        return null;
    }

    // ─────────────────────────── Arguments, config ───────────────────────────
    public Args args;
    public string CONFIG_DIR, CONFIG_FILE, THEME_FILE, CHATS_FILE, MEMORY_FILE, RUN_FILE, USER_SKILLS, BUILTIN_SKILLS, NGROK_LOCAL;
    public string ROOT, SHARE_DIR, UPLOAD_DIR;
    public string MODE;
    public string PUBLIC_URL;
    public string themePreset = "keyless";
    public bool useSystemAccent = false;
    public double uiScale = 1.0;
    public bool showThoughts;
    /// <summary>Program notices (errors, warnings, connections) in the chat; off by default: they go to the activity log only.</summary>
    public bool systemInChat;
    public bool autoCheckUpdates = true;
    public bool soundNotifications = true;
    public string TOKEN;                // the MCP access key; stored in config.json
    public readonly string UI_TOKEN = Js.RandomB64Url(16); // new on every launch
    public bool NGROK_TOKEN_GIVEN;
    public readonly Settings S = new();
    public List<string> PROTECTED_PATHS = new();
    public static bool SEA => Embedded.Release;

    public JsonObject ReadConfig()
    {
        try { return JsonNode.Parse(File.ReadAllText(CONFIG_FILE)) as JsonObject ?? new JsonObject(); } catch { return new JsonObject(); }
    }

    /// <summary>Merges the patch into config.json; a null value removes the key (like undefined in JSON.stringify).</summary>
    public void WriteConfig(JsonObject patch)
    {
        var cfg = ReadConfig();
        foreach (var kv in patch.ToList())
        {
            if (kv.Value is null) cfg.Remove(kv.Key);
            else cfg[kv.Key] = kv.Value.DeepClone();
        }
        Js.WriteAllTextPrivateSync(CONFIG_FILE, Js.Stringify(cfg, true));
    }

    /// <summary>Started as an app (own window) there is no "current folder": use the one saved in Settings, or a folder in Documents.</summary>
    string AppRoot()
    {
        var saved = Js.StrOrNull(ReadConfig()["root"]);
        try { if (saved != null && Directory.Exists(saved)) return saved; } catch { }
        var home = Home;
        var docs = Path.Combine(home, "Documents");
        var dir = Path.Combine(Directory.Exists(docs) ? docs : home, "keyless");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string Home => Environment.GetEnvironmentVariable(OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME") is { Length: > 0 } h
        ? h : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string Platform => OperatingSystem.IsWindows() ? "win32" : OperatingSystem.IsMacOS() ? "darwin" : OperatingSystem.IsLinux() ? "linux" : Environment.OSVersion.Platform.ToString().ToLowerInvariant();
    public static string Arch => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture switch
    {
        System.Runtime.InteropServices.Architecture.X64 => "x64",
        System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
        System.Runtime.InteropServices.Architecture.X86 => "ia32",
        var a => a.ToString().ToLowerInvariant(),
    };
    public static readonly int Pid = Environment.ProcessId;
    public static string ExecPath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "keyless");

    // ─────────────────────────── Settings (saved in config.json) ───────────────────────────
    static readonly HashSet<string> SAFE_CMDS = new() { "ls", "dir", "pwd", "echo", "cat", "type", "head", "tail", "wc", "whoami", "hostname", "date", "which", "where", "tree", "findstr", "grep", "rg", "file", "stat", "df", "du", "ps", "uname" };

    public static bool IsSafeCommand(string cmd)
    {
        var t = (cmd ?? "").Trim();
        if (t.Length == 0 || Regex.IsMatch(t, @"[;&|<>`$()\n\r]")) return false;
        var parts = Regex.Split(t, @"\s+");
        var b = Regex.Replace(parts[0].ToLowerInvariant(), @"\.exe$", "");
        var r = parts.Skip(1).ToArray();
        if (b == "git") return r.Length > 0 && new[] { "status", "log", "diff", "branch", "show", "remote", "rev-parse", "ls-files" }.Contains(r[0]);
        if (new[] { "node", "python", "python3", "npm" }.Contains(b)) return r.Length == 1 && Regex.IsMatch(r[0], "^(-v|--version)$");
        return SAFE_CMDS.Contains(b);
    }

    public string ReadThemeCss()
    {
        try
        {
            if (!File.Exists(THEME_FILE)) return "";
            var s = File.ReadAllText(THEME_FILE);
            return s.Length > 65536 ? s[..65536] : s;
        }
        catch { return ""; }
    }

    public void WriteThemeCss(string css)
    {
        try
        {
            var t = css ?? "";
            if (t.Length > 65536) t = t[..65536];
            if (string.IsNullOrWhiteSpace(t))
            {
                if (File.Exists(THEME_FILE)) File.Delete(THEME_FILE);
            }
            else
            {
                Js.WriteAllTextPrivateSync(THEME_FILE, t);
            }
        }
        catch { }
    }

    public static string ReadWindowsAccent()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            static string FromAbgr(object v)
            {
                if (v is int iv) { var u = (uint)iv; return $"#{(u & 0xFF):X2}{((u >> 8) & 0xFF):X2}{((u >> 16) & 0xFF):X2}"; }
                if (v is long lv) { var u = (uint)lv; return $"#{(u & 0xFF):X2}{((u >> 8) & 0xFF):X2}{((u >> 16) & 0xFF):X2}"; }
                return null;
            }
            return FromAbgr(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null))
                ?? FromAbgr(Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentColorMenu", null));
        }
        catch { return null; }
    }

    public JsonObject CurrentSettings() => new()
    {
        ["mode"] = _globalMode ?? MODE, ["confirmCommands"] = S.ConfirmCommands, ["confirmWrites"] = S.ConfirmWrites, ["autoSafe"] = S.AutoSafe, ["memory"] = S.Memory,
        ["approveTimeout"] = args.ApproveTimeout, ["waitSeconds"] = args.WaitSeconds, ["commandTimeout"] = S.CommandTimeout,
        ["allowAnywhere"] = args.AllowAnywhere, ["fullAccess"] = S.FullAccess, ["showThoughts"] = showThoughts, ["systemInChat"] = systemInChat, ["autoCheckUpdates"] = autoCheckUpdates, ["soundNotifications"] = soundNotifications,
        ["themePreset"] = themePreset, ["useSystemAccent"] = useSystemAccent, ["uiScale"] = uiScale, ["proxy"] = proxy, ["lang"] = Loc.Lang,
        ["codeMode"] = _globalCodeMode ?? codeMode, ["readClaudeMd"] = readClaudeMd, ["defaultWorkspaceDir"] = defaultWorkspaceDir ?? "",
        ["denyPatterns"] = Js.StrArr(S.DenyPatterns), ["disabledSkills"] = Js.StrArr(S.DisabledSkills),
    };

    public void ApplySettings(JsonObject o, bool persist, bool silent = false)
    {
        int N(JsonNode v, int lo, int hi, int d) => (int)Math.Max(lo, Math.Min(Js.NumOr(v, d), hi));
        var mode = Js.StrOrNull(o["mode"]);
        if (mode == "ask" || mode == "auto") { _globalMode = mode; MODE = ActiveProject?.Mode is "ask" or "auto" ? ActiveProject.Mode : mode; }
        if (o.ContainsKey("fullAccess")) S.FullAccess = Js.Truthy(o["fullAccess"]);
        if (o.ContainsKey("confirmCommands")) S.ConfirmCommands = Js.Truthy(o["confirmCommands"]);
        if (o.ContainsKey("confirmWrites")) S.ConfirmWrites = Js.Truthy(o["confirmWrites"]);
        if (o.ContainsKey("autoSafe")) S.AutoSafe = Js.Truthy(o["autoSafe"]);
        if (o.ContainsKey("memory")) S.Memory = Js.Truthy(o["memory"]);
        if (o.ContainsKey("approveTimeout")) args.ApproveTimeout = N(o["approveTimeout"], 10, 90, 75);
        if (o.ContainsKey("waitSeconds")) args.WaitSeconds = N(o["waitSeconds"], 5, 90, 30);
        if (o.ContainsKey("commandTimeout")) S.CommandTimeout = N(o["commandTimeout"], 1, 95, 60);
        if (o.ContainsKey("allowAnywhere")) args.AllowAnywhere = Js.Truthy(o["allowAnywhere"]);
        if (o.ContainsKey("showThoughts")) showThoughts = Js.Truthy(o["showThoughts"]);
        if (o.ContainsKey("systemInChat")) systemInChat = Js.Truthy(o["systemInChat"]);
        if (o.ContainsKey("autoCheckUpdates")) autoCheckUpdates = Js.Truthy(o["autoCheckUpdates"]);
        if (o.ContainsKey("soundNotifications")) soundNotifications = Js.Truthy(o["soundNotifications"]);
        var lang = Js.StrOrNull(o["lang"])?.Trim().ToLowerInvariant();
        if (lang is "en" or "ru") Loc.Lang = lang;
        var tp = Js.StrOrNull(o["themePreset"])?.Trim();
        if (!string.IsNullOrEmpty(tp) && tp.Length <= 40) themePreset = tp;
        if (o.ContainsKey("useSystemAccent")) useSystemAccent = Js.Truthy(o["useSystemAccent"]);
        if (o.ContainsKey("proxy")) ApplyProxy(Js.Str(o["proxy"])); // P-13: web tools, updates and tunnels
        if (o.ContainsKey("uiScale")) uiScale = Math.Round(Math.Max(0.75, Math.Min(Js.NumOr(o["uiScale"], 1.0), 1.50)), 2);
        var cm = Js.StrOrNull(o["codeMode"])?.Trim().ToLowerInvariant();
        if (cm is "off" or "hybrid" or "strict") { _globalCodeMode = cm; codeMode = ActiveProject?.CodeMode is "off" or "hybrid" or "strict" ? ActiveProject.CodeMode : cm; }
        if (o.ContainsKey("readClaudeMd")) readClaudeMd = Js.Truthy(o["readClaudeMd"]);
        if (o.ContainsKey("defaultWorkspaceDir"))
        {
            var dw = Js.Str(o["defaultWorkspaceDir"]).Trim();
            defaultWorkspaceDir = dw.Length > 0 ? dw : null;
            if (activeProjectId == null && (args.Window == true || !args.RootGiven) && !string.IsNullOrEmpty(CONFIG_DIR))
                ApplyWorkspaceDir(DefaultWorkspaceDir());
        }
        if (o.ContainsKey("customCss") && o["customCss"] is not null) WriteThemeCss(Js.Str(o["customCss"]));
        if (o["disabledSkills"] is JsonArray ds) S.DisabledSkills = ds.Select(x => Js.Str(x)).Take(200).ToList();
        if (o["denyPatterns"] is JsonArray dp) S.DenyPatterns = dp.Select(x => Js.Str(x).Trim()).Where(x => x.Length > 0).Take(50).ToList();
        if (persist)
        {
            try
            {
                var cfg = ReadConfig();
                cfg["lang"] = Loc.Lang;
                cfg["settings"] = CurrentSettings();
                Js.WriteAllTextPrivateSync(CONFIG_FILE, Js.Stringify(cfg, true));
            }
            catch { }
        }
        if (!silent) { ScheduleState(); UpdatePrompt(); }
    }

    // ─────────────────────────── State ───────────────────────────
    public sealed class InMsg
    {
        public string Text, At, Skill, ChatId; public bool Reset; public JsonArray Files;
        public string From; // another agent of the team (team_message), null for the user
        public List<string> Skills; // skills attached to this message (picked by the user or applied by themselves)
        public List<string> AutoSkills; // the part of Skills that applied by themselves: the agent gets their names, not their text
        public string Quote; // P-4: a fragment of the chat the user quoted with this message (NormQuote), null when none
    }
    public sealed class Job
    {
        public string Id, Command, Cwd, ChatId, AgentName; public ChildProc Child; public string Output = ""; public int? ExitCode; public bool Running = true, Killed; public long StartedAt;
    }
    public sealed class Approval
    {
        public string Aid, Title, Details; public TaskCompletionSource Tcs; public CancellationTokenSource Timer;
    }
    public sealed class SessionState
    {
        public bool Active, Lost, Briefed; public long EndingUntil, StartedAt; public int Disconnects, Nudges;
        /// <summary>The team changed since the last brief: the next result carries the team section only (not the whole prompt).</summary>
        public bool TeamNews;
        /// <summary>B32: a one-time role note for the next tool result (the old stand-in learns the lead role moved back).</summary>
        public string LeadNote;
        public long BriefedAt, RemindedAt;
    }
    public sealed class Unanswered
    {
        public List<InMsg> Msgs; public string ChatId; public long At; public int Prompts; public bool Replied;
        public bool Seen, Redelivered; // Seen: the agent made another call after getting them; Redelivered: handed over again once after a lost reply
    }

    // Per-agent state lives in AgentSlot (App.Team.cs): every connected agent has its own queue, wait call and session.
    // These properties are the state of the agent whose request is being handled (Cur), or the lead agent elsewhere.
    public List<InMsg> inbox => Cur.Inbox;              // messages waiting for the agent
    public Waiter waiter { get => Cur.Waiter; set => Cur.Waiter = value; } // the current wait_for_user_message call
    public readonly List<Approval> pendingApprovals = new();
    public readonly Dictionary<string, Job> jobs = new();
    int jobSeq, cmdSeq, approvalSeq;
    public string agentState { get => Cur.State; set => Cur.State = value; } // offline | listening | working
    public long lastSeen { get => Cur.LastSeen; set => Cur.LastSeen = value; }
    public string lastTool { get => Cur.LastTool; set => Cur.LastTool = value; }
    public int inFlight { get => Cur.InFlight; set => Cur.InFlight = value; }
    public string clientName { get => Cur.ClientName; set => Cur.ClientName = value; }
    public ChildProc tunnelProc;
    public SessionState session => Cur.Session;
    public bool shuttingDown;

    public App() { }

    /// <summary>Keeps the chats, logs and settings of the old notion-code: moves ~/.notion-code to ~/.keyless once.</summary>
    static void MigrateLegacyData(string home)
    {
        var oldDir = Path.Combine(home, ".notion-code");
        var newDir = Path.Combine(home, ".keyless");
        try
        {
            if (Directory.Exists(newDir) || !Directory.Exists(oldDir)) return;
            try { Directory.Move(oldDir, newDir); }
            catch { CopyTree(oldDir, newDir); } // a running old instance keeps some files open
        }
        catch { }
    }

    static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) { try { File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true); } catch { } }
        foreach (var d in Directory.GetDirectories(from)) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
    }

    /// <summary>Reads the command line, the config and the saved chats and memory. Starts nothing.</summary>
    public void Init(Args a, string home = null)
    {
        args = a;
        home ??= Home;
        MigrateLegacyData(home);
        CONFIG_DIR = Path.Combine(home, ".keyless");
        CONFIG_FILE = Path.Combine(CONFIG_DIR, "config.json");
        THEME_FILE = Path.Combine(CONFIG_DIR, "theme.css");
        PROJECTS_FILE = Path.Combine(CONFIG_DIR, "projects.json");
        GLOBAL_INSTRUCTIONS_FILE = Path.Combine(CONFIG_DIR, "KEYLESS.md");
        CHATS_FILE = Path.Combine(CONFIG_DIR, "chats.json");
        MEMORY_FILE = Path.Combine(CONFIG_DIR, "memory.json");
        RUN_FILE = Path.Combine(CONFIG_DIR, "running.json");
        USER_SKILLS = Path.Combine(CONFIG_DIR, "skills");
        BUILTIN_SKILLS = Path.Combine(CONFIG_DIR, "builtin-skills");
        NGROK_LOCAL = Path.Combine(CONFIG_DIR, "bin", OperatingSystem.IsWindows() ? "ngrok.exe" : "ngrok");
        Loc.Lang = Loc.Pick(args.Lang, Js.StrOrNull(ReadConfig()["lang"]));

        // Own window by default: the Windows app and the macOS keyless.app (started from Finder, no terminal).
        // The Linux desktop entry passes --window itself.
        args.Window ??= (SEA || (OperatingSystem.IsWindows() && !Terminal.TtyOut)) && (OperatingSystem.IsWindows() || (OperatingSystem.IsMacOS() && ExecPath.Contains(".app/Contents/MacOS/")));
        LoadProjects();
        defaultWorkspaceDir = Js.StrOrNull(ReadConfig()["settings"]?["defaultWorkspaceDir"]) ?? Js.StrOrNull(ReadConfig()["defaultWorkspaceDir"]);
        if (args.Window == true && !args.RootGiven)
        {
            if (ActiveProject != null && Directory.Exists(ActiveProject.Root)) args.Root = ActiveProject.Root;
            else { activeProjectId = null; args.Root = DefaultWorkspaceDir(); }
        }
        NGROK_TOKEN_GIVEN = !string.IsNullOrEmpty(args.NgrokToken);
        if (string.IsNullOrEmpty(args.NgrokToken)) args.NgrokToken = Js.StrOrNull(ReadConfig()["ngrokToken"]);
        // the tunnel for MCP: --tunnel / KEYLESS_TUNNEL first, then the one chosen in Settings; ngrok by default
        // nothing chosen and no ngrok token: pick a working tunnel by itself (Tailscale, then Cloudflare quick tunnel)
        var tp = args.TunnelProvider ?? Js.StrOrNull(ReadConfig()["tunnelProvider"]);
        args.TunnelProvider = tp == null && string.IsNullOrEmpty(args.NgrokToken) ? "auto" : NormalizeTunnel(tp);
        if (string.IsNullOrEmpty(args.CloudflareToken)) args.CloudflareToken = Js.StrOrNull(ReadConfig()["cloudflareToken"]);
        if (string.IsNullOrEmpty(args.PublicUrl)) args.PublicUrl = Js.StrOrNull(ReadConfig()["publicUrl"]);
        var envTok = Environment.GetEnvironmentVariable("KEYLESS_TOKEN");
        var savedTok = Js.StrOrNull(ReadConfig()["token"]);
        if (args.ResetToken || string.IsNullOrEmpty(savedTok))
        {
            savedTok = Js.RandomB64Url(24);
            args.ResetToken = false;
            WriteConfig(new JsonObject { ["token"] = savedTok });
        }
        TOKEN = !string.IsNullOrEmpty(envTok) ? envTok : savedTok;
        // LAN and remote access are switched in Settings and remembered; --lan still turns LAN on for one launch
        if (!args.Lan) args.Lan = Js.Truthy(ReadConfig()["lan"]);
        args.Remote = Js.Truthy(ReadConfig()["remoteAccess"]);

        ROOT = TrimSep(Path.GetFullPath(args.Root));
        LoadTeam();
        EnsureAgentKeys(); // every agent has its own MCP key
        LoadModelGroups(); // P-21: restore multi-model MCP routes under agent keys
        LoadHostedAgents(); // P-14: attach saved hosted LLM agents to their slots
        LoadOAuthState();
        LoadApiKeys();
        MODE = args.Mode;
        _globalMode = MODE;
        if (!string.IsNullOrEmpty(args.CodeMode)) codeMode = args.CodeMode;
        _globalCodeMode = codeMode;
        PUBLIC_URL = args.PublicUrl;
        showThoughts = args.ShowThoughts;
        SHARE_DIR = Path.Combine(ROOT, ".keyless", "files");
        UPLOAD_DIR = Path.Combine(ROOT, ".keyless", "uploads");

        var saved = (ReadConfig()["settings"] as JsonObject)?.DeepClone() as JsonObject ?? new JsonObject();
        if (args.Has("--auto")) saved.Remove("mode");
        if (args.Has("--allow-anywhere")) saved.Remove("allowAnywhere");
        if (args.Has("--full-access")) saved.Remove("fullAccess");
        if (args.Has("--approve-timeout")) saved.Remove("approveTimeout");
        if (args.Has("--wait") || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KEYLESS_WAIT_SECONDS"))) saved.Remove("waitSeconds");
        if (args.Has("--hide-thoughts")) saved.Remove("showThoughts");
        if (args.Has("--code-mode")) saved.Remove("codeMode");
        ApplySettings(saved, false, true);
        if (args.FullAccess) S.FullAccess = true;
        if (!string.IsNullOrEmpty(args.CodeMode)) codeMode = args.CodeMode;
        MODE = EffectiveMode;
        codeMode = EffectiveCodeMode;

        // The program's own files: the agent may read them but not change them
        PROTECTED_PATHS = (SEA ? new[] { ExecPath, CONFIG_DIR } : new[] { ExecPath, TrimSep(AppContext.BaseDirectory), CONFIG_DIR, Path.Combine(TrimSep(AppContext.BaseDirectory), "..", "..", "..") })
            .Select(p => TrimSep(Path.GetFullPath(p))).Append(TrimSep(Path.GetFullPath(BUILTIN_SKILLS))).Distinct().ToList();

        RebuildSkillDirs();
        LoadChats();
        LoadMemory();
        BuildTools();
    }

    public static string TrimSep(string p)
    {
        if (string.IsNullOrEmpty(p)) return p;
        var t = Path.TrimEndingDirectorySeparator(p);
        return t.Length == 0 ? p : t;
    }

    public static string Resolve(string baseDir, string p) => TrimSep(Path.GetFullPath(Path.Combine(baseDir, p)));
    public string Rel(string abs) { var r = Path.GetRelativePath(ROOT, abs); return r.Length == 0 ? "." : r; }
    public string Posix(string abs) => Rel(abs).Replace(Path.DirectorySeparatorChar, '/');

    public static bool IsInside(string parent, string abs)
    {
        var r = Path.GetRelativePath(parent, abs);
        return r == "." || (!(r == ".." || r.StartsWith(".." + Path.DirectorySeparatorChar)) && !Path.IsPathRooted(r));
    }
}
