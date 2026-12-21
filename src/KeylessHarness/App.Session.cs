using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;

namespace KeylessHarness;

/// <summary>A pending wait_for_user_message call. Resolve(null) means "replaced by a newer call".</summary>
public sealed class Waiter
{
    public readonly TaskCompletionSource<List<App.InMsg>> Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Action Cleanup;
    public void Resolve(List<App.InMsg> msgs) { Cleanup?.Invoke(); Tcs.TrySetResult(msgs); }
}

public partial class App
{
    // ─────────────────────────── Message queue ───────────────────────────
    /// <summary>P-4: the longest quote that travels with a message; longer selections are cut with an ellipsis.</summary>
    public const int QUOTE_MAX = 4000;

    /// <summary>P-4: a quoted fragment as it travels with a message: line breaks normalised, trimmed, at most QUOTE_MAX
    /// characters. Null when there is nothing to quote.</summary>
    public static string NormQuote(string q)
    {
        q = (q ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (q.Length == 0) return null;
        return q.Length > QUOTE_MAX ? q[..QUOTE_MAX].TrimEnd() + "\u2026" : q;
    }

    public void PushUserMessage(string text, string source = "console", JsonArray files = null, string skill = null, IEnumerable<string> pinnedSkills = null, IEnumerable<string> excludeSkills = null, string quote = null)
    {
        quote = text == STOP ? null : NormQuote(quote);
        // the skills of this message: picked in the window (or "/name"), plus the ones that fit by themselves
        var skills = text == STOP ? new List<(string name, bool auto, string why)>()
            : SkillsFor(text, files?.Select(f => Js.Str(Js.Get(f, "name"))), (skill != null ? new[] { skill } : Array.Empty<string>()).Concat(pinnedSkills ?? Enumerable.Empty<string>()), excludeSkills);
        var cc = ChatCur();
        if (cc != null && cc.Title == "New chat" && text != STOP)
        {
            var t = !string.IsNullOrEmpty(text) ? text : Js.Str(Js.Path(files, 0, "name"), "New chat");
            var label = AgentChatTitle(t.Length > 0 ? t : "New chat", 40); cc.Title = label.Length > 0 ? label : "New chat"; ScheduleState();
        }
        var targets = text == STOP ? agents.ToList() : RouteUserMessage(text);
        // B32 (owner): every agent of the team sees the owner's message; to/for_you in the message tell who it is for.
        var deliver = text == STOP ? agents.ToList() : TeamMode ? agents.Where(a => !a.IsApi).ToList() : targets;
        if (text != STOP)
        {
            var ev = new JsonObject { ["text"] = text, ["source"] = source, ["queued"] = deliver.All(t => t.Waiter == null) };
            if (files != null) ev["files"] = files.DeepClone();
            if (quote != null) ev["quote"] = quote;
            if (skill != null) ev["skill"] = skill;
            if (skills.Count > 0) ev["skills"] = Js.Arr(skills.Select(s => (JsonNode)new JsonObject { ["name"] = s.name, ["auto"] = s.auto, ["why"] = s.why }));
            if (TeamMode) ev["to"] = Js.StrArr(targets.Select(t => t.Name));
            Emit("user", ev);
        }
        var msg = new InMsg { Text = text, At = Js.IsoNow(), ChatId = curChat, Files = files?.DeepClone() as JsonArray, Skill = skill, Skills = skills.Select(s => s.name).ToList(), AutoSkills = skills.Where(s => s.auto).Select(s => s.name).ToList(), Quote = quote };
        foreach (var t in deliver)
        {
            t.Inbox.Add(msg); // one message object shared by the recipients: QueueCount counts it once
            Deliver(t);
        }
        UpdatePrompt();
    }

    public void Deliver() => Deliver(Cur);

    public static void Deliver(AgentSlot a)
    {
        if (a.Waiter != null && a.Inbox.Count > 0)
        {
            var w = a.Waiter;
            a.Waiter = null;
            var msgs = a.Inbox.ToList(); a.Inbox.Clear();
            w.Resolve(msgs);
        }
    }

    public Task<List<InMsg>> WaitForMessages(int timeoutMs, CancellationToken signal)
    {
        var a = Cur; // timer and abort callbacks run outside this request: they must touch this agent, not the lead
        if (a.Inbox.Count > 0) { var m = a.Inbox.ToList(); a.Inbox.Clear(); return Task.FromResult(m); }
        a.Waiter?.Resolve(null); // the previous call is replaced by the new one
        var w = new Waiter();
        var timer = Loop.SetTimeout(timeoutMs, () => { if (a.Waiter == w) a.Waiter = null; w.Resolve(new List<InMsg>()); });
        var reg = signal.CanBeCanceled ? signal.Register(() => Loop.Post(() => { if (a.Waiter == w) a.Waiter = null; w.Resolve(new List<InMsg>()); })) : default;
        w.Cleanup = () => { EventLoop.Clear(timer); reg.Dispose(); };
        a.Waiter = w;
        return w.Tcs.Task;
    }

    // ─────────────────────────── Stop button and messages sent mid-task ───────────────────────────
    public bool stopRequested { get => Cur.StopRequested; set => Cur.StopRequested = value; }
    readonly HashSet<ChildProc> runningCommands = new(); // foreground commands, so Stop can end the one in progress
    const string STOP_TEXT = "\n\n[keyless] Stop was pressed in the keyless window: the current request is cancelled, and further working calls for it are not executed.";

    public bool InterruptTask(string source = "console")
    {
        if (agents.All(a => a.State != "working") && runningCommands.Count == 0 && pendingApprovals.Count == 0) return false;
        foreach (var a in agents) { a.StopRequested = true; a.Unanswered = null; } // every agent of the team stops; the request is not picked up again
        foreach (var child in runningCommands.ToList()) child.KillTree();
        foreach (var item in pendingApprovals.ToList()) ResolveApproval(item, "n", "the user pressed Stop", source);
        Sys("warn", "Stop requested. The agent is told at its next step; a command in progress was ended.");
        ScheduleState();
        return true;
    }

    /// <summary>Sends a message from the user directly to the MCP agent queue.</summary>
    public Task<(bool ok, string error)> SendUserMessage(string text, string source, JsonArray files = null, string skill = null, IEnumerable<string> pinnedSkills = null, IEnumerable<string> excludeSkills = null, string quote = null)
    {
        PushUserMessage(text, source, files, skill, pinnedSkills, excludeSkills, quote);
        return Task.FromResult((true, (string)null));
    }

    /// <summary>Text added to a tool result: the Stop notice, or messages the user sent while the agent was working.</summary>
    string AfterCall(string name)
    {
        if (stopRequested) return STOP_TEXT;
        if (!session.Active || new[] { "wait_for_user_message", "ask_user", "set_model", "get_instructions" }.Contains(name)) return "";
        // Program notices and /stop keep their place in the queue: they are handled by wait_for_user_message
        if (inbox.Count == 0 || inbox.Any(m => m.Reset || m.Text == STOP)) return "";
        var msgs = inbox.ToList(); inbox.Clear();
        BindAgentChat(msgs);
        var pending = unanswered != null && !unanswered.Replied ? unanswered.Msgs : new List<InMsg>();
        unanswered = new Unanswered { Msgs = pending.Concat(msgs).TakeLast(10).ToList(), ChatId = Cur.ActiveChatId ?? curChat, At = Js.Now(), Prompts = 0, Replied = false, Seen = true }; // they arrived inside the result of a working call
        UpdatePrompt();
        // data, not prose: messages that arrived while this call was running
        return "\n\n[keyless] " + Js.Stringify(new JsonObject { ["new_messages"] = MsgsJson(msgs) });
    }

    /// <summary>
    /// A message as data: who sent it, when, the text, attached files and skills. Skills that applied by themselves come as a
    /// name and description only (use_skill loads them); the text of a skill comes along only when the user picked it.
    /// </summary>
    JsonObject MsgJson(InMsg m)
    {
        var o = new JsonObject { ["time"] = m.At, ["from"] = m.From != null ? "agent:" + m.From : "user", ["text"] = m.Text ?? "" };
        if (m.From == null)
        {
            var to = UserMessageTo(m.Text ?? "");
            o["to"] = to;
            o["for_you"] = MessageFor(Cur, to);
        }
        else o["agent"] = m.From;
        if (m.Quote != null) o["quote"] = m.Quote; // P-4: the fragment of the chat the user is replying to
        if (m.Files is { Count: > 0 })
            o["files"] = Js.Arr(m.Files.Select(f => (JsonNode)new JsonObject { ["path"] = Js.Str(Js.Get(f, "path")), ["size"] = FmtSize(Js.NumOr(Js.Get(f, "size"), 0)) }));
        var names = m.Skills is { Count: > 0 } ? m.Skills : m.Skill != null ? new List<string> { m.Skill } : new List<string>();
        if (names.Count > 0)
        {
            var all = LoadSkills();
            var list = new JsonArray();
            foreach (var n in names)
            {
                if (!all.TryGetValue(n, out var sk)) continue;
                var auto = m.AutoSkills?.Contains(n) == true;
                var so = new JsonObject { ["name"] = sk.Name, ["description"] = sk.Description, ["picked_by_user"] = !auto };
                if (!auto) so["text"] = sk.Body;
                list.Add(so);
            }
            if (list.Count > 0) o["skills"] = list;
        }
        return o;
    }
    JsonArray MsgsJson(IEnumerable<InMsg> msgs) => Js.Arr(msgs.Select(m => (JsonNode)MsgJson(m)));

    // ─────────────────────────── Resuming after a failed run on the agent platform's side ───────────────────────────
    // The agent platform sometimes kills the agent's run with its own error ("Max retries reached", 500). We cannot see or prevent
    // that, and the agent then comes back to listening (after a Retry in its chat) as if the request were finished. So we
    // remember what the user asked until the agent answers it, and hand it over again when the agent listens without having answered.
    static readonly long RESUME_AFTER_MS = (long)(Js.NumOr(EnvNum("KEYLESS_RESUME_AFTER"), 120) * 1000);
    const int RESUME_MAX = 3;
    // An agent that has a request and makes no calls is usually just busy on its own side, so it gets much longer.
    static readonly long BUSY_LIMIT_MS = (long)(Js.NumOr(EnvNum("KEYLESS_BUSY_MINUTES"), 10) * 60_000);
    public Unanswered unanswered { get => Cur.Unanswered; set => Cur.Unanswered = value; }
    long lastWork { get => Cur.LastWork; set => Cur.LastWork = value; }
    (string name, long secs, long at)? lastAbort { get => Cur.LastAbort; set => Cur.LastAbort = value; }
    // Calls that neither answer the user nor count as work on the request
    public static readonly HashSet<string> NEUTRAL_TOOLS = new() { "wait_for_user_message", "log_thought", "log_search", "set_model", "get_instructions", "system_info", "memory_read", "memory_add", "memory_forget", "job_status", "use_skill" };
    // Calls that do not show that the last messages reached the agent (B12): what it calls by itself after (re)connecting,
    // and execute_code, whose inner calls are noted one by one (App.CodeMode.cs)
    static readonly HashSet<string> NOT_SEEN_TOOLS = new() { "wait_for_user_message", "execute_code", "get_instructions", "system_info", "team_status", "search_tools", "memory_read", "set_model" };

    static JsonNode EnvNum(string k) => Environment.GetEnvironmentVariable(k) is { Length: > 0 } v ? JsonValue.Create(v) : null;

    void NoteToolCall(string name)
    {
        if (unanswered != null && !NOT_SEEN_TOOLS.Contains(name)) unanswered.Seen = true; // a real call: the reply that carried them got through
        if (name == "execute_code") return; // the snippet's own calls decide (Replied, lastWork)
        if (name == "send_message" || name == "ask_user" || name == "team_message") { if (unanswered != null) unanswered.Replied = true; return; }
        if (NEUTRAL_TOOLS.Contains(name)) return;
        lastWork = Js.Now();
        if (unanswered != null) unanswered.Replied = false; // a status update followed by more work is not the answer yet
    }
    bool ResumeStale() => unanswered != null && !unanswered.Replied && Js.Now() - Math.Max(unanswered.At, lastWork) >= RESUME_AFTER_MS;
    bool ResumeDue() => ResumeStale() && unanswered.Prompts < RESUME_MAX;
    /// <summary>The agent got messages but listens again without any other call in between: the reply that carried them most
    /// likely never reached it (the platform cut the call and keyless did not notice). They are handed over again, once.</summary>
    bool LostDelivery() => unanswered != null && !unanswered.Replied && !unanswered.Seen && !unanswered.Redelivered;

    void BindAgentChat(IEnumerable<InMsg> msgs)
    {
        var list = msgs?.Where(m => !m.Reset && !string.IsNullOrEmpty(m.ChatId)).ToList();
        if (list == null || list.Count == 0) return;
        var chosen = list.LastOrDefault(m => m.From == null) ?? list.Last();
        if (chats.Any(c => c.Id == chosen.ChatId)) Cur.ActiveChatId = chosen.ChatId;
    }

    ToolResult ResumeReply(bool lost = false)
    {
        if (!string.IsNullOrEmpty(unanswered.ChatId) && chats.Any(c => c.Id == unanswered.ChatId)) Cur.ActiveChatId = unanswered.ChatId;
        if (lost) unanswered.Redelivered = true; else unanswered.Prompts++;
        unanswered.At = Js.Now();
        SetAgentState("working");
        if (lost) Sys("warn", "The agent is listening again without having seen the last messages (the agent platform probably cut that call) — handing them over again");
        else Sys("warn", $"The agent came back without answering your request (its run was probably interrupted on the agent platform's side) — handing the request over again ({unanswered.Prompts}/{RESUME_MAX})");
        return new ToolResult(Js.Stringify(new JsonObject
        {
            ["status"] = "unanswered",
            ["note"] = lost ? "These messages were already handed over, but that reply most likely did not reach you (the call was cut on the agent platform's side). " + (unanswered.Msgs.Any(m => m.From != null) ? "Answer the user with send_message and teammates (from agent:<name>) with team_message." : "Answer them with send_message.") : "These messages from the keyless window have no send_message reply yet; an earlier run probably ended with an error on the agent platform's side (e.g. \"Max retries reached\" or 500). Work already done is still on disk; job_status lists background jobs.",
            ["messages"] = MsgsJson(unanswered.Msgs),
        }));
    }

    // ─────────────────────────── Session: protection against self-disconnecting ───────────────────────────

    static readonly Regex FAREWELL_RE = new(@"(good ?bye|\bbye\b|see you (later|soon|next time)|talk to you later|have a (great|good|nice) (day|one)|signing off|ending (the |this )?(session|chat|conversation)|(the |this )?session (is )?(over|ended|complete)|до свидания|до встречи|всего доброго|завершаю (сессию|работу|диалог))", RegexOptions.IgnoreCase);

    void TouchSession()
    {
        if (session.Active || Js.Now() < session.EndingUntil) return;
        var restored = session.Lost;
        session.Active = true;
        session.Lost = false;
        session.StartedAt = Js.Now();
        session.Briefed = false;
        currentModel = "MCP";
        var who = TeamMode ? $"Agent \"{Cur.Name}\"" : "The agent";
        Sys("success", restored ? $"{who} is back online — session restored" : TeamMode ? $"{who} is online" : "Session started — the agent is online");
        ScheduleState();
    }

    void EndSession()
    {
        unanswered = null;
        session.Active = false;
        session.Lost = false;
        session.EndingUntil = Js.Now() + 120_000;
        Sys("success", "Session ended by the /stop command");
        ScheduleState();
    }

    /// <summary>Commands that would cut the connection to the agent: killing the program itself, the tunnel, shutting down the PC.</summary>
    public string SelfKillReason(string command)
    {
        if (!args.Guard) return null;
        var cmd = (command ?? "").ToLowerInvariant();
        if (Regex.IsMatch(cmd, @"\b(shutdown|logoff|restart-computer|stop-computer|poweroff|reboot|halt)\b"))
            return "shutting down, rebooting or logging out would cut the connection to the agent";
        if (!Regex.IsMatch(cmd, @"\b(taskkill|tskill|pkill|killall|kill|stop-process|spps|wmic|fuser)\b")) return null;
        if (Regex.IsMatch(cmd, @"\b(node|node\.exe|nodejs|ngrok|ngrok\.exe|keyless|keyless\.exe|server\.js|dotnet|dotnet\.exe)\b"))
            return "the command could terminate keyless or the ngrok tunnel";
        var pids = new[] { Pid, ParentPid(), tunnelProc?.Pid ?? 0 }.Where(p => p > 0).Select(p => p.ToString());
        foreach (var p in pids) if (Regex.IsMatch(cmd, $"(^|[^0-9]){p}([^0-9]|$)")) return $"the command terminates process {p}, which is keyless or its tunnel";
        if (Regex.IsMatch(cmd, $"(^|[^0-9]){args.Port}([^0-9]|$)")) return $"the command frees port {args.Port}, which keyless runs on";
        if (Regex.IsMatch(cmd, @"kill\s+(-\S+\s+)*(-1|0|\$\$|\$ppid)(\s|$|;)")) return "the command terminates a process group that includes keyless";
        return null;
    }

    static int? _ppid;
    static int ParentPid()
    {
        if (_ppid.HasValue) return _ppid.Value;
        try
        {
            if (OperatingSystem.IsLinux())
            {
                var stat = File.ReadAllText($"/proc/{Pid}/stat");
                var after = stat[(stat.LastIndexOf(')') + 2)..].Split(' ');
                _ppid = int.Parse(after[1]);
            }
            else _ppid = 0;
        }
        catch { _ppid = 0; }
        return _ppid.Value;
    }

    public bool IsProtectedPath(string abs)
    {
        if (!args.Guard) return false;
        var norm = TrimSep(Path.GetFullPath(abs));
        // Always protect keyless's own data files and built-in skills, even if the user sets defaultWorkspaceDir near ~/.keyless
        foreach (var own in new[] { CONFIG_FILE, THEME_FILE, PROJECTS_FILE, CHATS_FILE, MEMORY_FILE, RUN_FILE, GLOBAL_INSTRUCTIONS_FILE, BUILTIN_SKILLS, USER_SKILLS, NGROK_LOCAL })
        {
            if (!string.IsNullOrEmpty(own) && IsInside(own, norm)) return true;
        }
        if (!string.IsNullOrEmpty(CONFIG_DIR))
        {
            var dw = DefaultWorkspaceDir();
            if (IsInside(dw, norm) && norm != TrimSep(Path.GetFullPath(CONFIG_DIR))) return false;
        }
        return PROTECTED_PATHS.Any(p => IsInside(p, norm));
    }

    Exception GuardBlock(string what, string reason)
    {
        Sys("guard", $"The protection blocked an agent action: {what}\nReason: {reason}");
        return new Exception($"Action blocked by the keyless protection: {reason}. " +
            "The connection to the user must stay active. For your own processes use job_kill or terminate them by their specific PID " +
            $"(keyless PID: {Pid}{(tunnelProc != null ? $", {TunnelLabel}: {tunnelProc.Pid}" : "")} — do not touch these).");
    }

    // ─────────────────────────── Confirmations ───────────────────────────
    /// <summary>force: ask even in auto mode (only full access skips it).</summary>
    public virtual Task Approve(string title, string details = "", string kind = "command", bool force = false)
    {
        if (S.FullAccess || (!force && (MODE == "auto" || (kind == "command" && !S.ConfirmCommands) || (kind == "write" && !S.ConfirmWrites)))) return Task.CompletedTask;
        if (CurExplicit is { IsApi: true } api) title = $"[API · {api.Name[4..]}] {title}"; // a program asks through the REST API
        else if (TeamMode && CurExplicit != null) title = $"[{Cur.Name}] {title}"; // in a team: which agent asks
        var item = new Approval { Aid = (++approvalSeq).ToString(), Title = title, Details = details ?? "", Tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        item.Timer = Loop.SetTimeout(args.ApproveTimeout * 1000, () => ResolveApproval(item, "timeout"));
        pendingApprovals.Add(item);
        Emit("approval", new JsonObject { ["aid"] = item.Aid, ["title"] = title, ["details"] = item.Details });
        UpdatePrompt();
        return item.Tcs.Task;
    }

    public bool ResolveApproval(Approval item, string answer, string reason = "", string source = "console")
    {
        var idx = pendingApprovals.IndexOf(item);
        if (idx < 0) return false;
        EventLoop.Clear(item.Timer);
        if (answer == "a")
        {
            MODE = "auto";
            var all = pendingApprovals.ToList(); pendingApprovals.Clear();
            Emit("approval_done", new JsonObject { ["aid"] = item.Aid, ["result"] = "a", ["source"] = source });
            foreach (var it in all)
            {
                EventLoop.Clear(it.Timer);
                if (it != item) Emit("approval_done", new JsonObject { ["aid"] = it.Aid, ["result"] = "y", ["source"] = source, ["silent"] = true });
                it.Tcs.TrySetResult();
            }
        }
        else
        {
            pendingApprovals.RemoveAt(idx);
            if (answer == "y")
            {
                Emit("approval_done", new JsonObject { ["aid"] = item.Aid, ["result"] = "y", ["source"] = source });
                item.Tcs.TrySetResult();
            }
            else if (answer == "timeout")
            {
                Emit("approval_done", new JsonObject { ["aid"] = item.Aid, ["result"] = "timeout", ["source"] = source });
                item.Tcs.TrySetException(new Exception($"The user did not confirm the action in time ({args.ApproveTimeout} s). Ask for permission via send_message or try again later."));
            }
            else
            {
                Emit("approval_done", new JsonObject { ["aid"] = item.Aid, ["result"] = "n", ["reason"] = reason, ["source"] = source });
                item.Tcs.TrySetException(new Exception("The user denied the action." + (reason.Length > 0 ? $" User comment: {reason}" : "")));
            }
        }
        UpdatePrompt();
        return true;
    }

    void AnswerApprovalLine(string line)
    {
        var item = pendingApprovals[0];
        var ans = line.Trim();
        var low = ans.ToLowerInvariant();
        if (new[] { "y", "yes", "д", "да", "+" }.Contains(low)) ResolveApproval(item, "y");
        else if (new[] { "a", "all", "все", "всё" }.Contains(low)) ResolveApproval(item, "a");
        else
        {
            var reason = new[] { "n", "no", "н", "нет", "-", "" }.Contains(low) ? "" : Regex.Replace(ans, @"^(n|no|нет)[\s,:.-]*", "", RegexOptions.IgnoreCase);
            ResolveApproval(item, "n", reason);
        }
    }

    // ─────────────────────────── Paths ───────────────────────────
    public string ResolveSafe(string p = ".")
    {
        var raw = Regex.Replace(p ?? ".", @"^~(?=$|[\\/])", Home.Replace("$", "$$"));
        var abs = Resolve(ROOT, raw.Length == 0 ? "." : raw);
        if (!args.AllowAnywhere && !S.FullAccess)
        {
            if (!IsInside(ROOT, abs))
                throw new Exception($"A path outside the working directory is not allowed: {abs}. Working directory: {ROOT}. (The user can enable Full access in Settings or start the program with --allow-anywhere / --full-access.)");
        }
        return abs;
    }
}
