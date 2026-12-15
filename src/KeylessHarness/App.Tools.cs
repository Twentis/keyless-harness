using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;

namespace KeylessHarness;

public sealed class ToolResult
{
    public string Text; public bool IsError; public (string data, string mimeType)? Image;
    public ToolResult(string text, bool isError = false) { Text = text; IsError = isError; }
}

public sealed class ToolCtx
{
    public CancellationToken Signal;
    public bool SuppressFileEvents;
    /// <summary>P-26: MCP _meta.progressToken supplied by the client for notifications/progress.</summary>
    public JsonNode ProgressToken;
    /// <summary>P-26: optional callback pushing MCP notifications/progress (progress, total, message).</summary>
    public Func<double, double?, string, Task> ReportProgress;
    public static readonly ToolCtx None = new();
}

public partial class App
{
    static string Arg(JsonObject a, string k, string def = null) => a[k] is null ? def : Js.Str(a[k]);

    static int Count(string text, string sub)
    {
        int n = 0, i = 0;
        while ((i = text.IndexOf(sub, i, StringComparison.Ordinal)) >= 0) { n++; i += sub.Length; }
        return n;
    }

    static string ReplaceFirst(string text, string o, string n)
    {
        var i = text.IndexOf(o, StringComparison.Ordinal);
        return i < 0 ? text : text[..i] + n + text[(i + o.Length)..];
    }

    static bool HasZero(byte[] b) { var n = Math.Min(8000, b.Length); for (int i = 0; i < n; i++) if (b[i] == 0) return true; return false; }

    static readonly Dictionary<string, string> IMAGE_TYPES = new() { ["png"] = "image/png", ["jpg"] = "image/jpeg", ["jpeg"] = "image/jpeg", ["gif"] = "image/gif", ["webp"] = "image/webp" };
    static string ImageType(string file) => IMAGE_TYPES.GetValueOrDefault(Path.GetExtension(file).TrimStart('.').ToLowerInvariant());

    static FileSystemInfo StatOrThrow(string abs)
    {
        if (Directory.Exists(abs)) return new DirectoryInfo(abs);
        if (File.Exists(abs)) return new FileInfo(abs);
        throw new FileNotFoundException($"ENOENT: no such file or directory, stat '{abs}'");
    }

    // ─────────────────────────── Processes ───────────────────────────
    static Dictionary<string, string> SafeEnv(JsonNode e)
    {
        var r = new Dictionary<string, string>();
        if (e is JsonObject o)
            foreach (var kv in o)
                if (Regex.IsMatch(kv.Key, "^[A-Za-z_][A-Za-z0-9_]*$") && kv.Key != "KEYLESS_TOKEN") r[kv.Key] = Js.Str(kv.Value);
        return r;
    }

    public ChildProc SpawnShell(string command, string cwd, JsonNode extraEnv, Action<string> onData, Action<string, bool> onStream = null)
    {
        var custom = Environment.GetEnvironmentVariable("KEYLESS_SHELL");
        var env = ChildProc.BaseEnv(SafeEnv(extraEnv));
        env["FORCE_COLOR"] = "0"; env["NO_COLOR"] = "1"; env["KEYLESS_CHILD"] = "1";
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows())
        {
            var shell = string.IsNullOrEmpty(custom) ? "cmd.exe" : custom;
            var cmd = string.IsNullOrEmpty(custom) ? $"chcp 65001 >nul & {command}" : command;
            psi = new ProcessStartInfo(shell) { WorkingDirectory = cwd };
            if (Regex.IsMatch(Path.GetFileName(shell), @"^cmd(\.exe)?$", RegexOptions.IgnoreCase)) psi.Arguments = $"/d /s /c \"{cmd}\"";
            else { psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(cmd); }
        }
        else
        {
            psi = new ProcessStartInfo(string.IsNullOrEmpty(custom) ? "/bin/sh" : custom) { WorkingDirectory = cwd };
            psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(command);
        }
        psi.StandardOutputEncoding = Js.Utf8; psi.StandardErrorEncoding = Js.Utf8;
        psi.Environment.Clear();
        foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
        return ChildProc.Start(psi, onData, onStream: onStream);
    }

    /// <summary>P-26: extracts the latest trimmed non-empty line for concise progress messages.</summary>
    internal static string LastNonEmptyLine(string text, int max = 160)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var lines = text.Split('\n');
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            var ln = lines[i].Trim();
            if (ln.Length > 0) return ln.Length <= max ? ln : ln[..(max - 1)] + "\u2026";
        }
        return "";
    }

    Action<string, string> OutputEmitter(int cid, string chatId, AgentSlot who)
    {
        var shown = 0;
        const int LIMIT = 16000;
        return (s, stream) =>
        {
            if (shown >= LIMIT) return;
            var chunk = s;
            if (shown + chunk.Length > LIMIT) chunk = chunk[..(LIMIT - shown)] + "\n\u2026 (truncated on screen, the agent gets the full output)";
            shown += chunk.Length;
            var ev = new JsonObject { ["cid"] = cid, ["chunk"] = chunk, ["stream"] = stream ?? "stdout" };
            if (who != null && TeamMode) ev["agent"] = who.Name;
            EmitToChat(chatId, "output", ev);
        };
    }

    // ─────────────────────────── Tools ───────────────────────────
    /// <summary>How long wait_for_user_message waits: the waitSeconds setting (5..90 s), or less when the client asks
    /// for less with timeout_seconds (clients that cut a call at 30 s; B8). Never longer than the setting.</summary>
    public int WaitSecondsFor(JsonObject a)
    {
        var cap = Math.Max(5, Math.Min(args.WaitSeconds, 90));
        var asked = Js.NumOr(a?["timeout_seconds"], 0);
        return asked > 0 ? Math.Max(5, Math.Min((int)Math.Floor(asked), cap)) : cap;
    }

    async Task<ToolResult> ToolWait(JsonObject a, ToolCtx ctx, bool fromAsk)
    {
        var secs = fromAsk ? WaitSecondsFor(a) : AdaptiveWaitSecondsFor(a); // P-28: adaptive when timeout_seconds is omitted
        var startedAt = Js.Now();
        SetAgentState("listening");
        if (!fromAsk)
        {
            if (unanswered?.Replied == true)
            {
                unanswered = null; // answered and back to listening: the request is finished
                if (!inbox.Any(m => !m.Reset && m.ChatId == Cur.ActiveChatId)) Cur.ActiveChatId = null;
            }
            if (inbox.Count == 0 && ResumeDue()) return ResumeReply();
            if (inbox.Count == 0 && LostDelivery()) return ResumeReply(lost: true);
        }
        var msgs = await WaitForMessages(secs * 1000, ctx.Signal);
        if (ctx.Signal.IsCancellationRequested)
        {
            if (msgs is { Count: > 0 }) inbox.InsertRange(0, msgs);
            return new ToolResult("aborted");
        }
        if (msgs == null)
        {
            // Replaced by a newer call (the platform retried, or two loops overlap). Answering at once made the loops ping-pong
            // and burst past the rate limit, so hold the reply for a while. The text starts with NO_MESSAGES on purpose.
            await AbortableSleep(Math.Max(0, MIN_POLL_MS - (int)(Js.Now() - startedAt)), ctx.Signal);
            return new ToolResult(NO_MESSAGES + " (this call was replaced by a newer wait_for_user_message call).");
        }
        if (!fromAsk) NoteWaitResult(msgs.Count > 0); // P-28: silence stretches the next wait, a message resets it
        if (msgs.Count == 0)
        {
            if (!fromAsk && ResumeDue()) return ResumeReply();
            return new ToolResult(NO_MESSAGES + " in the keyless window.");
        }
        SetAgentState("working");
        if (msgs.Any(m => m.Text == STOP))
        {
            EndSession();
            return new ToolResult("The user ended the keyless session with the /stop command.");
        }
        UpdatePrompt();
        // The answer is data (JSON): program events, then the messages. No instructions travel in it.
        var events = Js.Arr(msgs.Where(m => m.Reset).Select(m => (JsonNode)(Js.Parse(m.Text) ?? JsonValue.Create(m.Text))));
        var real = msgs.Where(m => !m.Reset).ToList();
        if (real.Count == 0)
        {
            var noticeChatId = msgs.LastOrDefault(m => m.Reset && !string.IsNullOrEmpty(m.ChatId))?.ChatId;
            if (!string.IsNullOrEmpty(noticeChatId) && chats.Any(c => c.Id == noticeChatId))
                Cur.ActiveChatId = noticeChatId;
            return new ToolResult(Js.Stringify(new JsonObject { ["status"] = "events", ["events"] = events }));
        }
        BindAgentChat(real);
        // Still unanswered from an interrupted run: show them again together with the new messages
        var pending = unanswered != null && (fromAsk || !unanswered.Replied) ? unanswered.Msgs : new List<InMsg>(); // a question to the user is not the answer
        var earlier = !fromAsk && (ResumeStale() || LostDelivery()) ? pending : new List<InMsg>();
        // Carried-over messages keep their resume count, so new messages do not restart the nagging (B12 review). Redelivered starts
        // fresh on purpose: the new messages were never handed over again, and losing them is worse than showing the old ones once more.
        unanswered = new Unanswered { Msgs = pending.Concat(real).TakeLast(10).ToList(), ChatId = Cur.ActiveChatId ?? curChat, At = Js.Now(), Prompts = pending.Count > 0 ? unanswered.Prompts : 0, Replied = false };
        var res = new JsonObject { ["status"] = "messages", ["source"] = "keyless window" };
        if (events.Count > 0) res["events"] = events;
        if (earlier.Count > 0) res["unanswered"] = MsgsJson(earlier);
        if (TeamMode) res["team"] = TeamLine().Trim();
        res["messages"] = MsgsJson(real);
        var other = OtherSkills(real);
        if (other.Count > 0) res["available_skills"] = other;
        return new ToolResult(Js.Stringify(res));
    }

    Task<ToolResult> ToolSendMessage(JsonObject p, ToolCtx ctx)
    {
        // Agents sometimes pass the text under another name (message, content, ...): without this the chat got an empty bubble.
        JsonNode raw = null;
        foreach (var k in new[] { "text", "message", "content", "body", "msg", "markdown" }) if (p[k] is not null) { raw = p[k]; break; }
        string msg;
        if (raw is JsonArray arr) msg = string.Join("\n", arr.Select(c => c is JsonObject o ? Js.Str(o["text"]) : Js.Str(c)));
        else if (raw is JsonObject ro) msg = ro["text"] is not null ? Js.Str(ro["text"]) : Js.Stringify(ro);
        else msg = Js.Str(raw);
        if (msg.Trim().Length == 0) throw new Exception("send_message: the text parameter is empty, the user saw nothing. Call send_message again with the message in the \"text\" field.");
        Emit("agent", new JsonObject { ["text"] = msg });
        if (TeamMode) TeamLog(Cur.Name, "user", msg, toUser: true);
        if (session.Active && FAREWELL_RE.IsMatch(msg))
        {
            session.Nudges++;
            Sys("guard", "The agent said goodbye without /stop — the keyless session stays open");
        }
        return Task.FromResult(new ToolResult("Message shown to the user."));
    }

    Task<ToolResult> ToolThought(JsonObject a, ToolCtx ctx)
    {
        var steps = a["plan"] is JsonArray plan ? Js.StrArr(plan.Select(s => Js.Str(s)).Where(s => s.Length > 0).Take(20)) : null;
        Emit("thought", new JsonObject { ["text"] = Js.Str(a["text"]), ["plan"] = steps, ["done"] = Math.Max(0, Js.NumOr(a["done"], 0)) });
        return Task.FromResult(new ToolResult("ok"));
    }

    async Task<ToolResult> ToolRunCommand(JsonObject a, ToolCtx ctx)
    {
        var command = Js.StrOrNull(a["command"]);
        if (string.IsNullOrEmpty(command)) throw new Exception("The command parameter is required");
        var blocked = SelfKillReason(command);
        if (blocked != null) throw GuardBlock(command, blocked);
        foreach (var pat in S.DenyPatterns)
        {
            bool hit;
            try { hit = Regex.IsMatch(command, pat, RegexOptions.IgnoreCase); } catch { hit = command.ToLowerInvariant().Contains(pat.ToLowerInvariant()); }
            if (hit)
            {
                Sys("guard", $"Command blocked by your rule \"{pat}\":\n{command}");
                throw new Exception($"The command is forbidden by the user's rule \"{pat}\". Do not bypass the ban; explain to the user what you wanted to do.");
            }
        }
        var cwd = Arg(a, "cwd");
        var dir = !string.IsNullOrEmpty(cwd) ? ResolveSafe(cwd) : ROOT;
        var background = Js.Truthy(a["background"]);
        if (!(S.AutoSafe && IsSafeCommand(command))) await Approve(background ? "Start a background process" : "Run a command", $"{command}\nfolder: {dir}");
        if (background) return await StartJob(command, dir, a["env"]);

        var cid = ++cmdSeq;
        var cmdChatId = ResolveEmitChatId("command");
        var cmdAgent = CurExplicit;
        EmitToChat(cmdChatId, "command", new JsonObject { ["cid"] = cid, ["command"] = command, ["cwd"] = dir });
        var timeout = (int)Math.Max(1, Math.Min(Js.NumOr(a["timeout_seconds"] ?? JsonValue.Create(S.CommandTimeout), 60), 95)) * 1000;
        var buf = new StringBuilder();
        var print = OutputEmitter(cid, cmdChatId, cmdAgent);
        var started = Js.Now();
        var lastLine = "";
        long lastProgAt = 0;
        var progSeq = 0;
        void MaybeReportProgress(bool force)
        {
            if (ctx?.ReportProgress == null) return;
            var now = Js.Now();
            if (!force && now - lastProgAt < 900) return;
            lastProgAt = now;
            progSeq++;
            var elapsed = Math.Round((now - started) / 1000.0, 1);
            var msg = string.IsNullOrEmpty(lastLine) ? $"running ({elapsed:0.0}s)" : $"[{elapsed:0.0}s] {lastLine}";
            _ = ctx.ReportProgress(progSeq, null, msg);
        }

        ChildProc child;
        try
        {
            child = SpawnShell(command, dir, a["env"], null, (d, isErr) =>
            {
                var s = Terminal.StripAnsi(d);
                if (buf.Length < 400_000) buf.Append(s);
                var ln = LastNonEmptyLine(s);
                if (ln.Length > 0) lastLine = ln;
                print(s, isErr ? "stderr" : "stdout");
                MaybeReportProgress(force: false);
            });
        }
        catch (Exception e)
        {
            EmitToChat(cmdChatId, "command_end", new JsonObject { ["cid"] = cid, ["exit"] = -1, ["secs"] = "0.0", ["killed"] = false });
            return new ToolResult($"Failed to start: {e.Message}", true);
        }
        var killed = false;
        var t = Loop.SetTimeout(timeout, () => { killed = true; child.KillTree(); });
        CancellationTokenSource progTimer = null;
        var cmdDone = false;
        if (ctx?.ReportProgress != null)
        {
            MaybeReportProgress(force: true);
            void TickProg() { if (cmdDone) return; MaybeReportProgress(force: false); progTimer = Loop.SetTimeout(1000, TickProg); }
            progTimer = Loop.SetTimeout(1000, TickProg);
        }
        runningCommands.Add(child);
        var code = await child.Closed;
        cmdDone = true;
        EventLoop.Clear(t);
        EventLoop.Clear(progTimer);
        runningCommands.Remove(child);
        var secs = ((Js.Now() - started) / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        EmitToChat(cmdChatId, "command_end", new JsonObject { ["cid"] = cid, ["exit"] = code, ["secs"] = secs, ["killed"] = killed });
        var outText = Truncate(buf.ToString());
        return new ToolResult($"exit_code: {code}{(killed ? $" (process stopped on timeout after {timeout / 1000} s — use background: true for long tasks)" : "")}\nduration: {secs}s\n\n{(outText.Length > 0 ? outText : "(no output)")}",
            killed || code != 0);
    }

    async Task<ToolResult> StartJob(string command, string dir, JsonNode env)
    {
        var id = (++jobSeq).ToString();
        var jobChatId = ResolveEmitChatId("job");
        var job = new Job { Id = id, Command = command, Cwd = dir, ChatId = jobChatId, AgentName = CurExplicit?.Name, StartedAt = Js.Now() };
        // P-26: coalesce live background job stdout/stderr into throttled job_output events (cap UI stream to 32 KB)
        var jobShown = 0;
        const int JOB_UI_LIMIT = 32_000;
        var pendingChunk = new StringBuilder();
        var pendingStream = "stdout";
        CancellationTokenSource flushT = null;

        void FlushJobChunk()
        {
            EventLoop.Clear(flushT); flushT = null;
            if (pendingChunk.Length == 0) return;
            var text = pendingChunk.ToString();
            pendingChunk.Clear();
            var jOut = new JsonObject { ["jid"] = id, ["chunk"] = text, ["stream"] = pendingStream };
            if (!string.IsNullOrEmpty(job.AgentName) && TeamMode) jOut["agent"] = job.AgentName;
            EmitToChat(job.ChatId, "job_output", jOut);
        }

        try
        {
            job.Child = SpawnShell(command, dir, env, null, (d, isErr) =>
            {
                var clean = Terminal.StripAnsi(d);
                job.Output += clean;
                if (job.Output.Length > 200_000) job.Output = job.Output[^150_000..];
                if (jobShown < JOB_UI_LIMIT && clean.Length > 0)
                {
                    var stName = isErr ? "stderr" : "stdout";
                    if (pendingChunk.Length > 0 && pendingStream != stName) FlushJobChunk();
                    pendingStream = stName;
                    var take = clean;
                    if (jobShown + take.Length > JOB_UI_LIMIT) take = take[..(JOB_UI_LIMIT - jobShown)] + "\n\u2026 (live view capped; use job_status for full tail)";
                    jobShown += take.Length;
                    pendingChunk.Append(take);
                    if (pendingChunk.Length >= 4096) FlushJobChunk();
                    else if (flushT == null) flushT = Loop.SetTimeout(100, FlushJobChunk);
                }
            });
        }
        catch (Exception e) { job.Output += $"\n[start error: {e.Message}]"; job.Running = false; }
        jobs[id] = job;
        if (job.Child != null)
            _ = Task.Run(async () => { var c = await job.Child.Closed; Loop.Post(() =>
            {
                FlushJobChunk();
                job.Running = false;
                job.ExitCode = c;
                var secs = ((Js.Now() - job.StartedAt) / 1000.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
                var endEv = new JsonObject { ["jid"] = id, ["exit"] = c, ["secs"] = secs, ["killed"] = job.Killed };
                if (!string.IsNullOrEmpty(job.AgentName) && TeamMode) endEv["agent"] = job.AgentName;
                EmitToChat(job.ChatId, "job_end", endEv);
                if (!job.Killed)
                {
                    var jEv = new JsonObject { ["jid"] = id, ["status"] = "exited", ["exitCode"] = c };
                    if (!string.IsNullOrEmpty(job.AgentName) && TeamMode) jEv["agent"] = job.AgentName;
                    EmitToChat(job.ChatId, "job", jEv);
                }
                ScheduleState();
            }); });
        EmitToChat(jobChatId, "job", new JsonObject { ["jid"] = id, ["status"] = "started", ["command"] = command, ["cwd"] = dir });
        ScheduleState();
        await Task.Delay(1500);
        var first = Truncate(job.Output, 4000);
        return new ToolResult($"Background job started, id: {id}. Status: {(job.Running ? "running" : $"finished (exit code {job.ExitCode})")}.\n" +
            $"First output:\n{(first.Length > 0 ? first : "(empty so far)")}\n\nCheck the output with job_status, stop it with job_kill.");
    }

    public bool KillJob(string id)
    {
        if (!jobs.TryGetValue(id ?? "", out var j)) return false;
        if (j.Running) { j.Killed = true; j.Child?.KillTree(); }
        EmitToChat(j.ChatId, "job", new JsonObject { ["jid"] = j.Id, ["status"] = "killed" });
        ScheduleState();
        return true;
    }

    async Task<ToolResult> ToolJobStatus(JsonObject a, ToolCtx ctx)
    {
        var id = Arg(a, "id");
        if (string.IsNullOrEmpty(id))
        {
            if (jobs.Count == 0) return new ToolResult("No background jobs.");
            return new ToolResult(string.Join("\n", jobs.Values.Select(j => $"#{j.Id} [{(j.Running ? "running" : $"finished, exit code {j.ExitCode}")}] {j.Command}  ({j.Cwd})")));
        }
        if (!jobs.TryGetValue(id, out var job)) throw new Exception($"No job #{id}");
        var until = Js.Now() + (long)(Math.Max(0, Math.Min(Js.NumOr(a["wait_seconds"], 0), 60)) * 1000);
        while (job.Running && Js.Now() < until) await Task.Delay(500);
        var n = (int)Math.Max(200, Math.Min(Js.NumOr(a["tail_chars"], 8000), 50000));
        var tail = Js.Slice(job.Output, -n);
        return new ToolResult($"#{job.Id} {(job.Running ? "running" : $"finished, exit code {job.ExitCode}")}\ncommand: {job.Command}\n\n{(tail.Length > 0 ? tail : "(no output)")}");
    }

    Task<ToolResult> ToolJobKill(JsonObject a, ToolCtx ctx)
    {
        var id = Arg(a, "id", "");
        if (!KillJob(id)) throw new Exception($"No job #{id}");
        return Task.FromResult(new ToolResult($"Job #{id} stopped."));
    }

    // ─────────────────────────── Files ───────────────────────────
    /// <summary>P1 review #1: files holding tokens, agent keys, or tunnel credentials that tools must never read or archive.</summary>
    internal bool IsSecretPath(string abs)
    {
        if (!args.Guard || string.IsNullOrEmpty(abs)) return false;
        var norm = TrimSep(Path.GetFullPath(abs));
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.IsNullOrEmpty(CONFIG_FILE) && string.Equals(norm, TrimSep(Path.GetFullPath(CONFIG_FILE)), cmp)) return true;
        if (!string.IsNullOrEmpty(RUN_FILE) && string.Equals(norm, TrimSep(Path.GetFullPath(RUN_FILE)), cmp)) return true;
        if (!string.IsNullOrEmpty(NGROK_LOCAL) && string.Equals(norm, TrimSep(Path.GetFullPath(NGROK_LOCAL)), cmp)) return true;
        return false;
    }

    async Task<ToolResult> ToolReadFile(JsonObject a, ToolCtx ctx)
    {
        var abs = ResolveSafe(Arg(a, "path"));
        if (IsSecretPath(abs)) throw GuardBlock($"reading {abs}", "this file stores the secret token that gives access to the PC");
        var st = StatOrThrow(abs);
        if (st is DirectoryInfo) throw new Exception("This is a directory — use list_dir");
        var size = ((FileInfo)st).Length;
        if (size > 20 * 1024 * 1024) throw new Exception($"The file is too large ({FmtSize(size)})");
        var buf = await File.ReadAllBytesAsync(abs);
        var mime = ImageType(abs);
        if (mime != null && size <= 4 * 1024 * 1024)
        {
            if (!ctx.SuppressFileEvents) Emit("file", new JsonObject { ["action"] = "read", ["verb"] = "read", ["path"] = Rel(abs), ["info"] = $"image · {FmtSize(size)}" });
            return new ToolResult($"Image {abs} ({FmtSize(size)}, {mime}). It is attached to this result as an image. If you cannot see it, your connection does not pass images through: say so instead of guessing what is in it.")
            { Image = (Convert.ToBase64String(buf), mime) };
        }
        if (HasZero(buf)) return new ToolResult($"Binary file ({FmtSize(size)}), contents not shown.");
        var lines = Regex.Split(Js.Utf8.GetString(buf), @"\r?\n");
        var start = (int)Math.Max(1, Js.NumOr(a["offset"], 1));
        var end = (int)Math.Min(lines.Length, start + Math.Max(1, Js.NumOr(a["limit"], 2000)) - 1);
        var body = string.Join("\n", lines.Skip(start - 1).Take(Math.Max(0, end - start + 1)).Select((l, i) => $"{(start + i).ToString().PadLeft(5)}  {l}"));
        if (!ctx.SuppressFileEvents) Emit("file", new JsonObject { ["action"] = "read", ["verb"] = "read", ["path"] = Rel(abs), ["info"] = $"lines {start}–{end} of {lines.Length}" });
        return new ToolResult($"{abs} — lines {start}-{end} of {lines.Length}\n{Truncate(body, 60000)}");
    }

    /// <summary>What the web UI's code view gets: enough to read the change, small enough to keep the chat history light.</summary>
    static List<string> CodePreview(IEnumerable<string> lines, int maxLines = 300, int maxChars = 24000)
    {
        var outL = new List<string>();
        var chars = 0;
        foreach (var l in lines)
        {
            if (outL.Count >= maxLines || (chars += l.Length + 1) > maxChars) break;
            outL.Add(l);
        }
        return outL;
    }

    static List<string> DiffSide(string sign, string text, int max)
    {
        var all = (text ?? "").Split('\n');
        var shown = CodePreview(all, max, 12000);
        var r = shown.Select(l => sign + " " + l).ToList();
        if (all.Length > shown.Count) r.Add($"… {all.Length - shown.Count} more line(s)");
        return r;
    }

    async Task<ToolResult> ToolWriteFile(JsonObject a, ToolCtx ctx)
    {
        var abs = ResolveSafe(Arg(a, "path"));
        if (IsProtectedPath(abs)) throw GuardBlock($"writing to {abs}", "these are files of the keyless program itself or its settings");
        CheckClaim(abs);
        var text = Arg(a, "content", "");
        var append = Js.Truthy(a["append"]);
        var exists = File.Exists(abs) || Directory.Exists(abs);
        var lines = text.Split('\n');
        var preview = string.Join("\n", lines.Take(15)) + (lines.Length > 15 ? $"\n… (+{lines.Length - 15} lines)" : "");
        await Approve($"{(append ? "Append to file" : exists ? "Overwrite file" : "Create file")} {abs}", preview, "write");
        var chgId = RecordFileSnapshot(abs, append ? "append" : exists ? "overwrite" : "create");
        Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
        if (append) await File.AppendAllTextAsync(abs, text, Js.Utf8); else await File.WriteAllTextAsync(abs, text, Js.Utf8);
        var bytes = Js.Utf8.GetByteCount(text);
        AutoClaim(abs);
        var ev = new JsonObject { ["action"] = "write", ["verb"] = append ? "appended" : exists ? "overwritten" : "created", ["path"] = Rel(abs), ["info"] = FmtSize(bytes), ["preview"] = string.Join("\n", CodePreview(lines)), ["lines"] = lines.Length };
        if (chgId != null) ev["changeId"] = chgId;
        Emit("file", ev);
        return new ToolResult($"OK: {abs} ({bytes} bytes)");
    }

    async Task<ToolResult> ToolEditFile(JsonObject a, ToolCtx ctx)
    {
        var abs = ResolveSafe(Arg(a, "path"));
        if (IsProtectedPath(abs)) throw GuardBlock($"changing {abs}", "these are files of the keyless program itself or its settings");
        CheckClaim(abs);
        var oldS = Arg(a, "old_string", "");
        var newS = Arg(a, "new_string", "");
        var replaceAll = Js.Truthy(a["replace_all"]);
        if (oldS.Length == 0) throw new Exception("old_string must not be empty");
        var text = await File.ReadAllTextAsync(abs);
        var count = Count(text, oldS);
        if (count == 0) throw new Exception("old_string was not found in the file. Re-read the file with read_file (mind indentation and line breaks).");
        if (count > 1 && !replaceAll) throw new Exception($"old_string occurs {count} times. Add context to make it unique, or set replace_all: true.");
        var diff = string.Join("\n", oldS.Split('\n').Take(10).Select(l => "- " + l).Concat(newS.Split('\n').Take(10).Select(l => "+ " + l)));
        await Approve($"Edit file {abs}{(replaceAll ? $" ({count} replacements)" : "")}", diff, "write");
        var chgId = RecordFileSnapshot(abs, "edit");
        var updated = replaceAll ? text.Replace(oldS, newS, StringComparison.Ordinal) : ReplaceFirst(text, oldS, newS);
        await File.WriteAllTextAsync(abs, updated, Js.Utf8);
        var fullDiff = string.Join("\n", DiffSide("-", oldS, 150).Concat(DiffSide("+", newS, 150)));
        AutoClaim(abs);
        var ev = new JsonObject { ["action"] = "edit", ["verb"] = "edited", ["path"] = Rel(abs), ["info"] = $"{(replaceAll ? count : 1)} replacement(s)", ["diff"] = fullDiff };
        if (chgId != null) ev["changeId"] = chgId;
        if (!replaceAll) ev["line"] = text[..text.IndexOf(oldS, StringComparison.Ordinal)].Split('\n').Length;
        Emit("file", ev);
        return new ToolResult($"OK: {abs}, replacements: {(replaceAll ? count : 1)}");
    }

    static readonly HashSet<string> SKIP_DIRS = new() { "node_modules", ".git", ".venv", "venv", "__pycache__", ".next", ".cache" };
    static readonly StringComparer NameCmp = StringComparer.Create(System.Globalization.CultureInfo.InvariantCulture, false);

    static List<FileSystemInfo> Entries(string dir) =>
        new DirectoryInfo(dir).GetFileSystemInfos().ToList();

    async Task<ToolResult> ToolListDir(JsonObject a, ToolCtx ctx)
    {
        var abs = ResolveSafe(Arg(a, "path", "."));
        var maxDepth = (int)Math.Max(1, Math.Min(Js.NumOr(a["depth"], 1), 5));
        var lines = new List<string>();
        const int MAX = 600;
        void Walk(string dir, int d, string prefix)
        {
            List<FileSystemInfo> entries;
            try { entries = Entries(dir); } catch (Exception e) { lines.Add($"{prefix}[no access: {(e is UnauthorizedAccessException ? "EACCES" : e is DirectoryNotFoundException ? "ENOENT" : e.GetType().Name)}]"); return; }
            entries.Sort((x, y) => (y is DirectoryInfo).CompareTo(x is DirectoryInfo) is var c && c != 0 ? c : NameCmp.Compare(x.Name, y.Name));
            foreach (var e in entries)
            {
                if (lines.Count >= MAX) return;
                if (e is DirectoryInfo)
                {
                    lines.Add($"{prefix}{e.Name}/{(SKIP_DIRS.Contains(e.Name) && d < maxDepth ? "  (skipped)" : "")}");
                    if (d < maxDepth && !SKIP_DIRS.Contains(e.Name)) Walk(e.FullName, d + 1, prefix + "  ");
                }
                else
                {
                    var size = "";
                    try { size = $"  ({FmtSize(((FileInfo)e).Length)})"; } catch { }
                    lines.Add($"{prefix}{e.Name}{size}");
                }
            }
        }
        if (!Directory.Exists(abs)) StatOrThrow(abs);
        Walk(abs, 1, "");
        if (lines.Count >= MAX) lines.Add($"… showing the first {MAX} entries");
        return new ToolResult($"{abs}\n{(lines.Count > 0 ? string.Join("\n", lines) : "(empty)")}");
    }

    public static Regex GlobToRe(string glob)
    {
        var re = Regex.Replace(glob, @"[.+^${}()|[\]\\]", "\\$0").Replace("*", ".*").Replace("?", ".");
        return new Regex($"^{re}$", RegexOptions.IgnoreCase);
    }

    async Task<ToolResult> ToolSearchFiles(JsonObject a, ToolCtx ctx)
    {
        var pattern = Arg(a, "pattern");
        if (string.IsNullOrEmpty(pattern)) throw new Exception("The pattern parameter is required");
        var abs = ResolveSafe(Arg(a, "path", "."));
        var ignoreCase = a["ignore_case"] is null || Js.Truthy(a["ignore_case"]);
        Regex re;
        try { re = new Regex(pattern, ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None, TimeSpan.FromSeconds(2)); }
        catch (Exception e) { throw new Exception($"Invalid regular expression: {e.Message}"); }
        var glob = Arg(a, "glob");
        var nameRe = !string.IsNullOrEmpty(glob) ? GlobToRe(glob) : null;
        var max = (int)Math.Max(1, Math.Min(Js.NumOr(a["max_results"], 200), 1000));
        var k0 = (int)Math.Max(0, Math.Min(Js.NumOr(a["context"], 0), 5));
        var results = new List<string>();
        var scanned = 0;
        void ScanFile(string full)
        {
            if (IsSecretPath(full)) return;
            byte[] buf;
            try { if (new FileInfo(full).Length > 2 * 1024 * 1024) return; buf = File.ReadAllBytes(full); } catch { return; }
            if (HasZero(buf)) return;
            scanned++;
            var lines = Regex.Split(Js.Utf8.GetString(buf), @"\r?\n");
            for (int i = 0; i < lines.Length && results.Count < max; i++)
            {
                bool hit;
                try { hit = re.IsMatch(lines[i]); } catch (RegexMatchTimeoutException) { hit = false; }
                if (!hit) continue;
                if (k0 == 0) { results.Add($"{Rel(full)}:{i + 1}: {Js.Slice(lines[i].Trim(), 0, 300)}"); continue; }
                results.Add($"{Rel(full)}:{i + 1}:");
                for (int k = Math.Max(0, i - k0); k <= Math.Min(lines.Length - 1, i + k0); k++) results.Add($"  {(k == i ? ">" : " ")} {k + 1}  {Js.Slice(lines[k], 0, 300)}");
            }
        }
        void Walk(string dir)
        {
            List<FileSystemInfo> entries;
            try { entries = Entries(dir); } catch { return; }
            foreach (var e in entries)
            {
                if (results.Count >= max) return;
                if (e is DirectoryInfo) { if (!SKIP_DIRS.Contains(e.Name)) Walk(e.FullName); continue; }
                if (nameRe != null && !nameRe.IsMatch(e.Name)) continue;
                ScanFile(e.FullName);
            }
        }
        var st = StatOrThrow(abs);
        await Task.Run(() => { if (st is DirectoryInfo) Walk(abs); else ScanFile(abs); });
        return new ToolResult($"Matches found: {results.Count}{(results.Count >= max ? " (limit)" : "")}, files scanned: {scanned}\n{string.Join("\n", results)}");
    }

    async Task<ToolResult> ToolMultiEdit(JsonObject a, ToolCtx ctx)
    {
        var abs = ResolveSafe(Arg(a, "path"));
        if (IsProtectedPath(abs)) throw GuardBlock($"changing {abs}", "these are files of the keyless program itself or its settings");
        CheckClaim(abs);
        if (a["edits"] is not JsonArray edits || edits.Count == 0) throw new Exception("A non-empty edits array is required");
        var text = await File.ReadAllTextAsync(abs);
        var diff = new List<string>(); var fullDiff = new List<string>();
        for (int i = 0; i < edits.Count; i++)
        {
            var e = edits[i] as JsonObject ?? new JsonObject();
            var o = Js.Str(e["old_string"]); var n = Js.Str(e["new_string"]);
            if (o.Length == 0) throw new Exception($"edits[{i}]: old_string is empty");
            var cnt = Count(text, o);
            if (cnt == 0) throw new Exception($"edits[{i}]: old_string not found (nothing was changed)");
            var all = Js.Truthy(e["replace_all"]);
            if (cnt > 1 && !all) throw new Exception($"edits[{i}]: old_string occurs {cnt} times — add context or replace_all (nothing was changed)");
            text = all ? text.Replace(o, n, StringComparison.Ordinal) : ReplaceFirst(text, o, n);
            diff.AddRange(o.Split('\n').Take(8).Select(l => "- " + l)); diff.AddRange(n.Split('\n').Take(8).Select(l => "+ " + l));
            if (fullDiff.Count < 400) { fullDiff.AddRange(DiffSide("-", o, 60)); fullDiff.AddRange(DiffSide("+", n, 60)); }
        }
        await Approve($"Apply {edits.Count} edits to {abs}", string.Join("\n", diff.Take(40)), "write");
        var chgId = RecordFileSnapshot(abs, "multi_edit");
        await File.WriteAllTextAsync(abs, text, Js.Utf8);
        AutoClaim(abs);
        var mev = new JsonObject { ["action"] = "edit", ["verb"] = "edited", ["path"] = Rel(abs), ["info"] = $"{edits.Count} edits", ["diff"] = string.Join("\n", fullDiff) };
        if (chgId != null) mev["changeId"] = chgId;
        Emit("file", mev);
        return new ToolResult($"OK: {abs}, edits: {edits.Count}");
    }

    async Task<ToolResult> ToolMovePath(JsonObject a, ToolCtx ctx)
    {
        var from = ResolveSafe(Arg(a, "from")); var to = ResolveSafe(Arg(a, "to"));
        foreach (var x in new[] { from, to }) { if (IsProtectedPath(x)) throw GuardBlock($"moving {x}", "these are files of the keyless program itself or its settings"); CheckClaim(x); }
        var isDir = Directory.Exists(from);
        if (!isDir && !File.Exists(from)) throw new Exception($"Not found: {from}");
        if (File.Exists(to) || Directory.Exists(to)) throw new Exception($"Already exists: {to}");
        await Approve($"Move {from}", $"to {to}", "write");
        if (!isDir) { RecordFileSnapshot(from, "move_from"); RecordFileSnapshot(to, "move_to"); }
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (isDir) Directory.Move(from, to); else File.Move(from, to);
        Emit("file", new JsonObject { ["action"] = "write", ["verb"] = "moved", ["path"] = Rel(to), ["info"] = $"from {Rel(from)}" });
        return new ToolResult($"OK: {from} → {to}");
    }

    async Task<ToolResult> ToolDeletePath(JsonObject a, ToolCtx ctx)
    {
        var abs = ResolveSafe(Arg(a, "path"));
        var recursive = Js.Truthy(a["recursive"]);
        var trash = Js.Truthy(a["trash"]); // ID-2: to the Recycle Bin instead of a final delete
        if (IsProtectedPath(abs) || abs == ROOT || abs == TrimSep(Path.GetPathRoot(abs)) || abs == Path.GetPathRoot(abs) || abs == TrimSep(Home)) throw GuardBlock($"deleting {abs}", "this folder or file must not be deleted");
        var st = StatOrThrow(abs);
        var dir = st is DirectoryInfo;
        if (dir && !recursive) throw new Exception("This is a directory: to delete it with its contents set recursive: true");
        if (trash) ValidateTrashPath(abs); // fail fast on non-Windows / UNC / non-fixed drives before prompting
        CheckClaim(abs);
        await Approve($"DELETE {(dir ? "directory" : "file")} {abs}", trash ? "goes to the Recycle Bin, it can be restored" : recursive && dir ? "with all its contents, no recycle bin" : "no recycle bin", "command");
        var size = dir ? "directory" : FmtSize(((FileInfo)st).Length); // read before the file is gone
        var chgId = !dir ? RecordFileSnapshot(abs, "delete") : null;
        try
        {
            if (trash) RunMoveToTrash(abs, dir);
            else if (dir) Directory.Delete(abs, true);
            else File.Delete(abs);
        }
        catch
        {
            if (chgId != null) DiscardFileSnapshot(chgId);
            throw;
        }
        var dev = new JsonObject { ["action"] = "write", ["verb"] = "deleted", ["path"] = Rel(abs), ["info"] = size + (trash ? " · Recycle Bin" : "") };
        if (chgId != null) dev["changeId"] = chgId;
        Emit("file", dev);
        return new ToolResult(trash ? $"Moved to the Recycle Bin: {abs}" : $"Deleted: {abs}");
    }

    Task<ToolResult> ToolAskUser(JsonObject a, ToolCtx ctx) => ToolAskUserStructured(a, ctx);

    Task<ToolResult> ToolLogSearch(JsonObject a, ToolCtx ctx)
    {
        var list = a["results"] is JsonArray r
            ? Js.Arr(r.Take(10).Select(x => (JsonNode)new JsonObject
            {
                ["title"] = Js.Slice(Js.Str(Js.Get(x, "title")), 0, 160), ["url"] = Js.Slice(Js.Str(Js.Get(x, "url")), 0, 500), ["snippet"] = Js.Slice(Js.Str(Js.Get(x, "snippet")), 0, 240),
            }))
            : new JsonArray();
        Emit("search", new JsonObject { ["kind"] = "search", ["query"] = Js.Slice(Arg(a, "query", ""), 0, 300), ["results"] = list });
        return Task.FromResult(new ToolResult("ok"));
    }

    async Task<ToolResult> ToolFindFiles(JsonObject a, ToolCtx ctx)
    {
        var pattern = Arg(a, "pattern");
        if (string.IsNullOrEmpty(pattern)) throw new Exception("The pattern parameter is required");
        var abs = ResolveSafe(Arg(a, "path", "."));
        var re = GlobToRe(pattern);
        var max = (int)Math.Max(1, Math.Min(Js.NumOr(a["max_results"], 200), 1000));
        var found = new List<string>();
        void Walk(string dir)
        {
            List<FileSystemInfo> entries;
            try { entries = Entries(dir); } catch { return; }
            foreach (var e in entries)
            {
                if (found.Count >= max) return;
                var isDir = e is DirectoryInfo;
                if (isDir && !SKIP_DIRS.Contains(e.Name)) Walk(e.FullName);
                if (re.IsMatch(e.Name)) found.Add(Rel(e.FullName) + (isDir ? "/" : ""));
            }
        }
        await Task.Run(() => Walk(abs));
        if (found.Count > max) found = found.Take(max).ToList();
        return new ToolResult($"Found: {found.Count}{(found.Count >= max ? " (limit)" : "")}\n{string.Join("\n", found)}");
    }

    Task<ToolResult> ToolSystemInfo(JsonObject a, ToolCtx ctx)
    {
        var gc = GC.GetGCMemoryInfo();
        var o = new JsonObject
        {
            ["platform"] = Platform,
            ["os"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            ["arch"] = Arch,
            ["hostname"] = Environment.MachineName,
            ["user"] = Environment.UserName,
            ["home"] = Home,
            ["workspace_root"] = ROOT,
            ["access_outside_root"] = args.AllowAnywhere || S.FullAccess, ["full_access"] = S.FullAccess,
            ["shell"] = Environment.GetEnvironmentVariable("KEYLESS_SHELL") is { Length: > 0 } sh ? sh : OperatingSystem.IsWindows() ? "cmd.exe" : Environment.GetEnvironmentVariable("SHELL") is { Length: > 0 } s2 ? s2 : "/bin/sh",
            ["runtime"] = ".NET " + Environment.Version,
            ["cpus"] = Environment.ProcessorCount,
            ["memory"] = $"{FmtSize(Math.Max(0, gc.TotalAvailableMemoryBytes - gc.MemoryLoadBytes))} free of {FmtSize(gc.TotalAvailableMemoryBytes)}",
            ["approval_mode"] = MODE,
            ["settings"] = CurrentSettings(),
            ["agent_memory"] = S.Memory ? MemText() : "off",
            ["keyless_pid"] = Pid,
            ["self_protection"] = args.Guard,
            ["local_time"] = DateTimeOffset.Now.ToString("ddd MMM dd yyyy HH:mm:ss 'GMT'zzz", System.Globalization.CultureInfo.InvariantCulture),
        };
        if (o["settings"] is JsonObject so) so["proxy"] = RedactProxy(proxy); // agents never get the proxy login (0.5.0 review #2)
        return Task.FromResult(new ToolResult(Js.Stringify(o, true)));
    }

    // ─────────────────────────── Web UI: files, uploads, chat tools ───────────────────────────
    public JsonObject UiListDir(string p)
    {
        var abs = ResolveSafe(string.IsNullOrEmpty(p) ? "." : p);
        var all = Entries(abs);
        var entries = all.Take(1000).Select(e =>
        {
            var dir = e is DirectoryInfo; long size = 0;
            try { if (!dir) size = ((FileInfo)e).Length; else size = 4096; } catch { }
            return (name: e.Name, path: Posix(e.FullName), dir, size);
        }).ToList();
        entries.Sort((x, y) => y.dir.CompareTo(x.dir) is var c && c != 0 ? c : NameCmp.Compare(x.name, y.name));
        string parent = null;
        var up = Path.GetDirectoryName(abs);
        if (up != null && TrimSep(up) != abs) { try { ResolveSafe(up); parent = Posix(up); } catch { } }
        return new JsonObject
        {
            ["path"] = Posix(abs), ["abs"] = abs, ["parent"] = parent,
            ["entries"] = Js.Arr(entries.Select(e => (JsonNode)new JsonObject { ["name"] = e.name, ["path"] = e.path, ["dir"] = e.dir, ["size"] = e.size })),
            ["truncated"] = all.Count > 1000,
        };
    }

    public async Task<JsonObject> UiReadFile(string p)
    {
        var abs = ResolveSafe(p);
        var st = StatOrThrow(abs);
        if (st is DirectoryInfo) throw new Exception("This is a folder");
        var size = ((FileInfo)st).Length;
        var b = new JsonObject { ["path"] = Posix(abs), ["name"] = Path.GetFileName(abs), ["dir"] = Posix(Path.GetDirectoryName(abs)!), ["size"] = size };
        var mime = ImageType(abs);
        if (mime != null && size <= 8 * 1024 * 1024) { b["image"] = $"data:{mime};base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(abs))}"; return b; }
        if (size > 5 * 1024 * 1024) { b["tooBig"] = true; return b; }
        var buf = await File.ReadAllBytesAsync(abs);
        if (HasZero(buf)) { b["binary"] = true; return b; }
        var text = Js.Utf8.GetString(buf);
        b["text"] = Js.Slice(text, 0, 300_000); b["truncated"] = text.Length > 300_000;
        return b;
    }

    static string ShareName(string n, int keep)
    {
        var s = Regex.Replace(Path.GetFileName(string.IsNullOrEmpty(n) ? "file" : n), @"[^\p{L}\p{N}._\- ()]+", "_");
        s = s.Length > keep ? s[^keep..] : s;
        return s.Length > 0 ? s : "file";
    }

    async Task EnsureIgnore()
    {
        var ignore = Path.Combine(ROOT, ".keyless", ".gitignore"); // keep uploads out of the project's git
        if (!File.Exists(ignore)) try { await File.WriteAllTextAsync(ignore, "*\n"); } catch { }
    }

    // Files the agent shares in the chat (share_file) are copied here; the chat shows a download card
    async Task<ToolResult> ToolShareFile(JsonObject a, ToolCtx ctx)
    {
        var p = Arg(a, "path");
        if (string.IsNullOrEmpty(p)) throw new Exception("The path parameter is required");
        var abs = ResolveSafe(p);
        var st = StatOrThrow(abs);
        if (st is DirectoryInfo) throw new Exception("This is a folder: pack it into a zip first, then share the zip");
        var size = ((FileInfo)st).Length;
        if (size > 1024L * 1024 * 1024) throw new Exception("The file is larger than 1 GB");
        var fid = Js.Base36(Js.Now()) + Js.RandomHex(4);
        var fname = ShareName(Arg(a, "name") is { Length: > 0 } nm ? nm : Path.GetFileName(abs), 120);
        var dir = Path.Combine(SHARE_DIR, fid);
        Directory.CreateDirectory(dir);
        await EnsureIgnore();
        File.Copy(abs, Path.Combine(dir, fname));
        Emit("attachment", new JsonObject { ["fid"] = fid, ["name"] = fname, ["size"] = size, ["src"] = Posix(abs), ["html"] = Regex.IsMatch(fname, @"\.html?$", RegexOptions.IgnoreCase) });
        return new ToolResult("Shared in the chat: " + fname + " (" + FmtSize(size) + "). The user sees a download card. Copy kept in " + Posix(dir));
    }

    // HTML pages for the side panel: a random token maps to the page's folder (read-only, so its CSS/JS/images load too)
    readonly Dictionary<string, string> previews = new();
    readonly List<string> previewOrder = new();

    public JsonObject PreviewUrl(string p)
    {
        var abs = ResolveSafe(p ?? "");
        if (!Regex.IsMatch(abs, @"\.html?$", RegexOptions.IgnoreCase)) throw new Exception("Only .html files open in the side panel");
        if (!File.Exists(abs)) throw new Exception("Not found: " + Posix(abs));
        var dir = Path.GetDirectoryName(abs)!;
        var tok = previews.FirstOrDefault(kv => kv.Value == dir).Key;
        if (tok == null)
        {
            tok = Js.RandomHex(12);
            previews[tok] = dir; previewOrder.Add(tok);
            if (previews.Count > 200) { previews.Remove(previewOrder[0]); previewOrder.RemoveAt(0); }
        }
        return new JsonObject { ["url"] = "/p/" + tok + "/" + Uri.EscapeDataString(Path.GetFileName(abs)), ["name"] = Path.GetFileName(abs), ["path"] = Posix(abs) };
    }

    Task<ToolResult> ToolShowHtml(JsonObject a, ToolCtx ctx)
    {
        var p = Arg(a, "path");
        if (string.IsNullOrEmpty(p)) throw new Exception("The path parameter is required");
        var r = PreviewUrl(p);
        Emit("preview", new JsonObject { ["path"] = Js.Str(r["path"]), ["name"] = Js.Str(r["name"]) });
        return Task.FromResult(new ToolResult("Opened in the side panel on the right: " + Js.Str(r["path"])));
    }

    // Files attached in the web UI go here, inside the working folder, so the agent's file tools can reach them
    public async Task<JsonObject> SaveUpload(JsonObject b)
    {
        byte[] buf;
        try { buf = Convert.FromBase64String(Js.Str(b["data"])); } catch { buf = Array.Empty<byte>(); }
        if (buf.Length == 0) throw new Exception("The file is empty");
        if (buf.Length > 20 * 1024 * 1024) throw new Exception("The file is larger than 20 MB");
        var safe = ShareName(Js.Str(b["name"]), 80);
        Directory.CreateDirectory(UPLOAD_DIR);
        await EnsureIgnore();
        var abs = Path.Combine(UPLOAD_DIR, $"{Js.Base36(Js.Now())}-{safe}");
        await File.WriteAllBytesAsync(abs, buf);
        return new JsonObject { ["path"] = Posix(abs), ["name"] = safe, ["size"] = buf.Length };
    }

    /// <summary>Paths sent with a message -> only files that really are in the upload folder.</summary>
    public JsonArray AttachedFiles(JsonNode list)
    {
        var outA = new JsonArray();
        foreach (var p in ((list as JsonArray) ?? new JsonArray()).Take(10))
        {
            var abs = Resolve(ROOT, Js.Str(p));
            var r = Path.GetRelativePath(UPLOAD_DIR, abs);
            if (r == "." || r.StartsWith("..") || Path.IsPathRooted(r)) continue;
            try
            {
                var fi = new FileInfo(abs);
                if (fi.Exists) outA.Add(new JsonObject { ["path"] = Posix(abs), ["name"] = Regex.Replace(Path.GetFileName(abs), "^[a-z0-9]+-", ""), ["size"] = fi.Length });
            }
            catch { }
        }
        return outA;
    }
}
