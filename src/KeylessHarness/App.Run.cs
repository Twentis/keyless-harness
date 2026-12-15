using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using KeylessHarness.Core;
using static KeylessHarness.Terminal;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── Commands ───────────────────────────
    void Panel(string title, IEnumerable<string> lines) => Emit("panel", new JsonObject { ["title"] = title, ["lines"] = Js.StrArr(lines) });

    public void HandleCommand(string line, string source = "console")
    {
        var parts = Regex.Split(line[1..], @"\s+");
        var cmd = parts[0];
        var arg = string.Join(" ", parts.Skip(1)).Trim();
        switch (cmd)
        {
            case "help": case "?":
                Panel("Commands", new[]
                {
                    "/mode ask|auto  — confirmations for commands and file writes",
                    "/think on|off   — show the agent's thoughts in the console",
                    "/ui             — web UI address (/open opens it in the browser)",
                    "/url            — address for connecting an agent",
                    "/prompt         — initial prompt for the agent",
                    "/new [title]    — new chat (the agent context is cleared)",
                    "/reset          — clear the agent context,  /compact — compact it, saving to memory",
                    "/memory         — agent memory,  /chats — list of chats",
                    "/status         — agent and server status",
                    "/jobs           — background processes,  /kill <id> — stop one",
                    "/cancel         — stop the agent's current task (the session stays open)",
                    "/lan            — address and one-time code for opening the web UI on a phone (needs --lan)",
                    "/skills         — list of skills,  /<skill> [text] — send a request with a skill",
                    "/log            — where the session log is stored",
                    "/model          — how to change the agent model",
                    "/clear          — clear the queue of unsent messages",
                    "/stop           — end the agent session",
                    "/exit           — quit the program",
                    "Any other text is a message to the agent.",
                });
                break;
            case "mode":
                if (arg == "ask" || arg == "auto") { MODE = arg; Sys("success", $"Confirmation mode: {MODE}"); UpdatePrompt(); }
                else Sys("info", $"Current mode: {MODE}. Usage: /mode ask | /mode auto");
                break;
            case "think":
                showThoughts = arg == "on" ? true : arg == "off" ? false : !showThoughts;
                Sys("success", $"Thoughts in the console: {(showThoughts ? "shown" : "hidden")} (in the web UI use the \"Show thoughts\" setting)");
                break;
            case "ui": Sys("info", args.Ui ? $"Web UI: {UiUrl()}" : "The web UI is disabled (--no-ui)"); break;
            case "open":
                if (args.Window == true) RequestFocusWindow();
                else if (args.Ui) { OpenInSystemShell(UiUrl()); Sys("info", "Opening the web UI…"); }
                break;
            case "url": PrintConnectInfo(); break;
            case "prompt": Panel("Initial prompt for the agent (paste it into its instructions)", AGENT_PROMPT.Split('\n')); break;
            case "log": Sys("info", LOG_FILE != null ? $"Session log: {LOG_FILE}" : "The log is disabled (--no-log)"); break;
            case "status":
                Panel("Status", new[]
                {
                    $"Agent:          {agentState}{(clientName != null ? $" ({clientName})" : "")}{(lastSeen > 0 ? $", last request {Math.Round((Js.Now() - lastSeen) / 1000.0)} s ago" : "")}",
                    $"Session:        {(session.Active ? "active" : session.Lost ? "connection lost (waiting for the agent)" : "none")} · disconnects: {session.Disconnects} · attempts to leave: {session.Nudges}",
                    $"Working dir:    {ROOT}{(S.FullAccess ? " (FULL ACCESS)" : args.AllowAnywhere ? " (access anywhere)" : "")}",
                    $"Confirmations:  {MODE}",
                    $"Link guard:     {(args.Guard ? "on" : "off")}",
                    $"Queue:          {QueueCount()}",
                    $"Background jobs: {jobs.Values.Count(j => j.Running)}",
                    $"Tunnel:         {PUBLIC_URL ?? "none"}",
                });
                break;
            case "jobs":
                Panel("Background jobs", jobs.Count > 0 ? jobs.Values.Select(j => $"#{j.Id} [{(j.Running ? "running" : $"exit code {j.ExitCode}")}] {j.Command}") : new[] { "No background jobs." });
                break;
            case "kill": if (!KillJob(arg)) Sys("warn", $"No job #{arg}"); break;
            case "model": Panel("Model", new[] { "The model is chosen on the agent's side — the program only receives tool calls.", "Choose it in your agent platform's settings." }); break;
            case "new": NewChat(arg); break;
            case "reset": ResetContext(false); break;
            case "compact": ResetContext(true); break;
            case "memory": Panel("Agent memory", MemText().Split('\n')); break;
            case "chats": Panel("Chats", chats.Select(x => $"{(x.Id == curChat ? "●" : " ")} {x.Id}  {x.Title}")); break;
            case "skills":
                {
                    var list = LoadSkills().Values.ToList();
                    Panel("Skills", list.Count > 0 ? list.Select(x => $"{(x.Enabled ? "●" : "○")} /{x.Name}  [{x.Source}]  {x.Description}") : new[] { "No skills yet. Create one in the web UI (Skills)." });
                    break;
                }
            case "lan": if (source == "console") _ = ShowPairing(); else Sys("info", "Use /lan in the console on the PC, or \"Connect a phone\" in the web UI there."); break;
            case "cancel": if (!InterruptTask(source)) Sys("info", "The agent is not working on anything right now."); break;
            case "clear": foreach (var ag in agents) { ag.Inbox.Clear(); ag.Unanswered = null; } Sys("success", "Queue cleared."); UpdatePrompt(); break;
            case "stop": PushUserMessage(STOP, source); Sys("warn", "The agent has been sent the signal to end the session."); break;
            case "exit": case "quit": Shutdown(); break;
            default:
                var sk = SkillOfLine(line);
                if (sk != null) _ = SendUserMessage(line, source, null, sk);
                else if (ExpandWorkflowCommand(line) is { } wfText) _ = SendUserMessage(wfText, source);
                else Sys("warn", $"Unknown command /{cmd}. /help lists the commands.");
                break;
        }
    }

    void OnConsoleLine(string line)
    {
        if (pendingApprovals.Count > 0) { AnswerApprovalLine(line); return; }
        if (OAuthPendingCount > 0 && AnswerOAuthLine(line)) return;
        var t = line.Trim();
        if (t.Length == 0) { UpdatePrompt(); return; }
        EraseLastLine();
        if (t.StartsWith("/")) { HandleCommand(t); return; }
        _ = SendUserMessage(t, "console");
    }

    WebApplication server;

    /// <summary>The process id recorded in running.json, or -1 when there is none or it cannot be read.</summary>
    int RunFilePid()
    {
        try { return (int)Js.NumOr((JsonNode.Parse(File.ReadAllText(RUN_FILE)) as JsonObject)?["pid"], -1); } catch { return -1; }
    }

    /// <summary>
    /// running.json belongs to another keyless that is still alive. A second copy in console mode (a test server, the web UI
    /// script on another port) must not take it over: the desktop window and start-webui.ps1 use it to find the running copy.
    /// </summary>
    bool RunFileOwnedByAnother()
    {
        var pid = RunFilePid();
        if (pid <= 0 || pid == Pid) return false;
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; } catch { return false; }
    }

    /// <summary>Ends keyless processes from older builds and the ngrok copy keyless downloaded itself.</summary>
    async Task CleanUpStaleCopies()
    {
        await Task.Run(() =>
        {
            var killed = 0;
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("keyless"))
            {
                try { if (p.Id != Pid) { p.Kill(true); killed++; } } catch { }
                finally { p.Dispose(); }
            }
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("ngrok"))
            {
                try
                {
                    var path = p.MainModule?.FileName;
                    if (path != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(NGROK_LOCAL), StringComparison.OrdinalIgnoreCase)) { p.Kill(true); killed++; }
                }
                catch { }
                finally { p.Dispose(); }
            }
            if (killed > 0) Thread.Sleep(700);
            if (killed > 0) Loop.Post(() => Sys("warn", $"Closed {killed} leftover keyless/ngrok process(es) from an earlier run."));
        });
    }

    public void Shutdown()
    {
        SaveChats();
        if (shuttingDown) return;
        shuttingDown = true;
        StopAllHostedAgents(saveUsage: true);
        Terminal.Write("\n" + gray("Shutting down…") + "\n");
        foreach (var j in jobs.Values) if (j.Running) j.Child?.KillTree();
        tunnelProc?.Kill();
        if (args.Ui && RunFilePid() == Pid) try { File.Delete(RUN_FILE); } catch { } // only our own record: another copy may own it
        foreach (var res in sseClients) res.End();
        try { logStream?.Flush(); logStream?.Dispose(); } catch { }
        _ = server?.StopAsync(new CancellationTokenSource(200).Token);
        foreach (var s in lanServers.Values) _ = s.StopAsync(new CancellationTokenSource(200).Token);
        try { OnShutdown?.Invoke(); } catch { }
        Task.Delay(300).ContinueWith(_ => Environment.Exit(0));
    }

    // ─────────────────────────── Connection watchdog ───────────────────────────
    // The agent must keep calling wait_for_user_message without breaks. If it left the loop without /stop,
    // we warn the user and keep messages in the queue until the agent comes back.
    void Watchdog() { foreach (var a in agents.ToList()) WithAgent(a, WatchdogOne); CheckLeadChange(); }

    void WatchdogOne()
    {
        var idle = Js.Now() - lastSeen;
        if (session.Active && inFlight == 0 && waiter == null)
        {
            var busy = unanswered != null && !unanswered.Replied; // it has a request it has not answered yet
            var limit = busy ? BUSY_LIMIT_MS : lastTool == "wait_for_user_message" ? 120_000 : 180_000;
            if (idle > limit)
            {
                session.Active = false;
                session.Lost = true;
                session.Disconnects++;
                SetAgentState("offline");
                var ago = idle < 600_000 ? $"{Math.Round(idle / 1000.0)} s" : $"{Math.Round(idle / 60_000.0)} min";
                var dropped = lastAbort is { } la && Js.Now() - la.at < Math.Max(300_000, limit) ? $"The agent platform dropped its last call ({la.name}) after {la.secs} s without waiting for the reply. " : "";
                Sys("warn", busy
                    ? $"No calls from the agent for {ago}, and your request has no answer yet. It may still be busy on its side. {dropped}" +
                      "If the agent's chat shows an error (such as \"Max retries reached\"), press Retry or write \"continue\" there: the request will be handed to the agent again automatically."
                    : $"The agent stopped listening (no calls for {ago}). {dropped}" +
                      "If the agent's chat shows an error (such as \"Max retries reached\"), press Retry or write \"continue\" there. Messages you send meanwhile stay in the queue.");
            }
        }
        if (!session.Active && agentState != "offline" && inFlight == 0 && idle > 120_000) SetAgentState("offline");
    }

    // ─────────────────────────── Startup ───────────────────────────
    public async Task Start()
    {
        Loop.OnError = e => { try { Emit("error", new JsonObject { ["text"] = $"Unhandled error: {e.Message}" }); } catch { } };
        Embedded.UnpackSkills(BUILTIN_SKILLS);
        OpenLog();
        Terminal.Write("\n" + Box(new[]
        {
            bold(violet("✦ keyless ")) + gray(Version),
            gray(Loc.T("an AI agent with access to your PC")),
            "",
            $"{gray(Loc.T("Working dir    "))} {ROOT}{(args.AllowAnywhere ? yellow(Loc.T(" (access anywhere)")) : "")}",
            $"{gray(Loc.T("Confirmations  "))} {(S.FullAccess ? yellow(Loc.T("off (FULL ACCESS)")) : MODE == "ask" ? green(Loc.T("on")) : yellow(Loc.T("off (--auto)")))}",
            $"{gray(Loc.T("Link guard     "))} {(args.Guard ? green(Loc.T("on")) : yellow(Loc.T("off (--no-guard)")))}",
            $"{gray(Loc.T("Thoughts       "))} {(showThoughts ? green(Loc.T("shown")) : gray(Loc.T("hidden (/think on)")))}",
            $"{gray(Loc.T("Log            "))} {(LOG_FILE != null ? gray(LOG_FILE) : gray(Loc.T("off")))}",
            "",
            gray(Loc.T("/help lists the commands")),
        }, violet) + "\n");

        Terminal.OnLine = l => Loop.Post(() => OnConsoleLine(l));
        Terminal.OnInterrupt = () => Loop.Post(Shutdown);
        Terminal.OnClose = () => { if (TtyIn) Loop.Post(Shutdown); };
        try { Console.CancelKeyPress += (_, e) => { e.Cancel = true; Loop.Post(Shutdown); }; } catch { }
        try { PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; Loop.Post(Shutdown); }); } catch { }

        // Desktop app: copies left over from older builds keep the port and the ngrok session busy. Only one desktop copy
        // can run (a mutex guards it), so any other keyless process here is stale: end it, and our own old ngrok too.
        if (args.Window == true) await CleanUpStaleCopies();

        var basePort = args.Port;
        Exception lastError = null;
        for (int attempt = 0; attempt < (args.Window == true && !args.Has("--port") ? 20 : 1); attempt++)
        {
            args.Port = basePort + attempt;
            server = MakeServer(IPAddress.Loopback, args.Port);
            try { await server.StartAsync(); lastError = null; break; }
            catch (Exception e)
            {
                lastError = e;
                var inUse = (e.InnerException as SocketException)?.SocketErrorCode == SocketError.AddressAlreadyInUse
                    || (e as SocketException)?.SocketErrorCode == SocketError.AddressAlreadyInUse
                    || e.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase);
                try { await server.DisposeAsync(); } catch { }
                server = null;
                if (!inUse) break;
            }
        }
        if (lastError != null)
        {
            var msg = (lastError.InnerException as SocketException)?.SocketErrorCode == SocketError.AddressAlreadyInUse || lastError.Message.Contains("in use", StringComparison.OrdinalIgnoreCase)
                ? $"Port {basePort} is already in use by another program. Start with --port <another port>."
                : $"The local server could not start: {lastError.Message}";
            Sys("error", msg);
            Program.ReportFatal(msg);
            await Task.Delay(200);
            Environment.Exit(1);
        }
        if (args.Port != basePort) Sys("warn", $"Port {basePort} was busy, using {args.Port} instead.");

        if (args.Ui && (args.Window == true || !RunFileOwnedByAnother())) try { Js.WriteAllTextPrivateSync(RUN_FILE, Js.Stringify(new JsonObject { ["pid"] = Pid, ["port"] = args.Port, ["url"] = UiUrl() })); } catch { }
        Sys("info", $"Local server: http://127.0.0.1:{args.Port}");
        if (args.Ui)
        {
            Sys("success", $"Web UI: {UiUrl()}   (this PC only; /open opens it)");
            // On Linux without a desktop session (SSH, a server) there is no browser to open.
            var desktop = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
            if (args.Window != true && args.Open && desktop)
            {
                OpenInSystemShell(UiUrl());
                Sys("info", "Opening the web UI (start with --no-open to turn this off)…");
            }
        }
        if (args.Lan) _ = Task.Run(async () => { await RefreshPrimaryIp(); Loop.Post(async () => { await SyncLanServers(); if (args.Ui) await ShowPairing(); ScheduleState(); }); });
        StartConnection();
        StartEnabledHostedAgents();
        UpdatePrompt();

        Loop.Every(15_000, async () => { if (args.Lan || lanServers.Count > 0) { await RefreshPrimaryIp(); await SyncLanServers(); } });
        Loop.Every(5000, async () => Watchdog());
        if (autoCheckUpdates) Loop.SetTimeout(4000, () => { if (autoCheckUpdates && !shuttingDown) _ = CheckForUpdatesAsync(manual: false); });
        if (args.Window != true || Terminal.TtyIn) Terminal.StartInput();
    }

    void StartConnection()
    {
        if (!args.Tunnel) PrintConnectInfo();
        else if (tunnelProc != null) PrintConnectInfo();
        else StartTunnel();
    }
}
