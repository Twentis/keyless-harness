using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── Chats and long-term memory ───────────────────────────
    public sealed class Chat
    {
        public string Id, Title, ProjectId; public long Created, Updated; public int Unread; public List<JsonObject> Events = new();
    }
    public sealed class MemEntry
    {
        public string Id, Text, At, Updated, Chat;
        public JsonObject ToJson()
        {
            var o = new JsonObject { ["id"] = Id, ["text"] = Text, ["at"] = At };
            if (Updated != null) o["updated"] = Updated;
            if (Chat != null) o["chat"] = Chat;
            return o;
        }
    }

    public List<Chat> chats = new();
    public string curChat;
    CancellationTokenSource chatSaveTimer;
    public List<MemEntry> memory = new();

    Chat MkChat(string title = "New chat", string projectId = null) => new() { Id = Js.ShortId(), Title = title, ProjectId = projectId ?? activeProjectId, Created = Js.Now(), Updated = Js.Now() };
    public Chat ChatCur() => chats.FirstOrDefault(x => x.Id == curChat);

    static readonly Regex ChatLeadingMentionRe = new(@"^\s*(?:@[A-Za-z0-9_-]{1,24}(?::[A-Za-z0-9._-]{1,48})?\b[\s,;:\-\u2013\u2014]*\s*)+", RegexOptions.Compiled);

    static string SliceTitleSafe(string s, int max)
    {
        if (string.IsNullOrEmpty(s) || s.Length <= max) return s ?? "";
        var cut = s[..max];
        if (char.IsHighSurrogate(cut[^1])) cut = cut[..^1];
        return cut;
    }

    /// <summary>B31: a chat title as a label for an agent: no leading @mention, one line, cut at a word boundary with an ellipsis.</summary>
    public static string AgentChatTitle(string raw, int max = 60)
    {
        var s = Regex.Replace(raw ?? "", @"\s+", " ").Trim();
        if (s.Length == 0) return "";
        s = ChatLeadingMentionRe.Replace(s, "").Trim();
        if (s.Length == 0) return "New chat";
        if (max <= 0) return s;
        if (s.Length <= max) return s;
        var room = max - 1;
        if (room <= 0) return "\u2026";
        var cut = s[..room];
        if (char.IsHighSurrogate(cut[^1])) cut = cut[..^1];
        var sp = cut.LastIndexOf(' ');
        if (sp > 0) cut = cut[..sp];
        cut = cut.TrimEnd(' ', ',', ';', ':', '-', '\u2013', '\u2014');
        return cut.Length > 0 ? cut + "\u2026" : "\u2026";
    }

    void LoadChats()
    {
        var stripped = false;
        try
        {
            var d = JsonNode.Parse(File.ReadAllText(CHATS_FILE));
            if (d?["chats"] is JsonArray arr)
                chats = arr.OfType<JsonObject>().Select(x =>
                {
                    var raw = ((x["events"] as JsonArray) ?? new JsonArray()).OfType<JsonObject>().ToList();
                    var clean = raw.Where(e => Js.Str(e["type"]) != "agent_stream").Select(e => (JsonObject)e.DeepClone()).ToList();
                    if (clean.Count != raw.Count) stripped = true;
                    return new Chat
                    {
                        Id = Js.Str(x["id"]), Title = Js.Str(x["title"]), ProjectId = Js.StrOrNull(x["projectId"]), Created = (long)Js.NumOr(x["created"], 0), Updated = (long)Js.NumOr(x["updated"], 0),
                        Events = clean,
                    };
                }).ToList();
            curChat = Js.StrOrNull(d?["current"]);
        }
        catch { }
        if (chats.Count == 0) chats = new List<Chat> { MkChat() };
        if (ChatCur() == null) curChat = chats[0].Id;
        var cur = ChatCur();
        history.AddRange(cur.Events); cur.Events = new List<JsonObject>();
        evSeq = history.Aggregate(0L, (m, e) => Math.Max(m, (long)Js.NumOr(e["eid"], 0)));
        if (stripped) SaveChats();
    }

    public void SaveChats()
    {
        EventLoop.Clear(chatSaveTimer); chatSaveTimer = null;
        try
        {
            var parts = chats.Select(x =>
            {
                var evs = (x.Id == curChat ? history : x.Events);
                var tail = evs.Skip(Math.Max(0, evs.Count - 1000));
                return "{" + $"\"id\":{Js.Stringify(JsonValue.Create(x.Id))},\"title\":{Js.Stringify(JsonValue.Create(x.Title))},\"projectId\":{Js.Stringify(JsonValue.Create(x.ProjectId))},\"created\":{x.Created},\"updated\":{x.Updated},\"events\":{Js.ArrayJson(tail)}" + "}";
            });
            var text = "{\"current\":" + Js.Stringify(JsonValue.Create(curChat)) + ",\"chats\":[" + string.Join(",", parts) + "]}";
            Js.WriteAllTextPrivateSync(CHATS_FILE, text);
        }
        catch { }
    }

    void SaveChatsSoon() { if (chatSaveTimer == null && CHATS_FILE != null) chatSaveTimer = Loop.SetTimeout(1500, SaveChats); }

    public JsonArray ChatList() => Js.Arr(chats.Select(x => (JsonNode)new JsonObject { ["id"] = x.Id, ["title"] = x.Title, ["projectId"] = x.ProjectId, ["updated"] = x.Updated, ["unread"] = x.Id == curChat ? 0 : x.Unread }));

    void QueueNotice(string text)
    {
        foreach (var a in agents)
        {
            var pendingOther = a.Inbox.Any(m => !m.Reset && !string.IsNullOrEmpty(m.ChatId) && m.ChatId != curChat);
            var unansweredOther = !string.IsNullOrEmpty(a.ActiveChatId) && a.ActiveChatId != curChat
                && a.Unanswered != null && !a.Unanswered.Replied && a.Unanswered.ChatId == a.ActiveChatId;
            if (pendingOther || unansweredOther) continue;
            a.Unanswered = null;
            if (a.State != "working") a.ActiveChatId = curChat;
            a.Inbox.Add(new InMsg { Reset = true, Text = text, At = Js.IsoNow(), ChatId = curChat });
            Deliver(a);
        }
        UpdatePrompt();
    }

    void OpenChat(Chat target)
    {
        ChatCur().Events = history.Skip(Math.Max(0, history.Count - 1000)).ToList();
        history.Clear(); history.AddRange(target.Events); target.Events = new List<JsonObject>();
        curChat = target.Id; target.Updated = Js.Now(); target.Unread = 0;
        // Drop only stale chat-switch notices; keep queued user/team messages bound to their original chats
        foreach (var a in agents) a.Inbox.RemoveAll(m => m.Reset);
        BroadcastHistory(); ScheduleState(); UpdatePrompt(); SaveChatsSoon();
    }

    // Context is scoped to the active chat, bounded, and excludes common credential formats.
    static readonly Regex Redact1 = new(@"\b(?:AIza[\w-]{20,}|cfat_[\w-]{16,}|(?:sk|ghp|github_pat)[-_][\w-]{16,})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Redact2 = new(@"((?:api[ _-]?key|secret[ _-]?(?:access[ _-]?)?key|access[ _-]?key[ _-]?id|password|authorization|(?:access|refresh)[ _-]?token)\s*[:=]\s*[""']?)[^\s""',}]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Redact3 = new(@"((?:Your API Token|Secret Access Key|Access Key ID)\s*\r?\n\s*)\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Redact4 = new(@"\bBearer\s+[\w.~-]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string RedactContext(string value)
    {
        var s = value ?? "";
        s = Redact1.Replace(s, "[REDACTED]");
        s = Redact2.Replace(s, "$1[REDACTED]");
        s = Redact3.Replace(s, "$1[REDACTED]");
        s = Redact4.Replace(s, "Bearer [REDACTED]");
        return s;
    }

    /// <summary>P-4: a quote in the recent-messages context, as Markdown "> " lines (shortened: the full quote went with the message).</summary>
    public static string QuotedContext(string quote)
    {
        var q = Js.Slice(quote ?? "", 0, 1000) + ((quote ?? "").Length > 1000 ? "\u2026" : "");
        return string.Join("\n", q.Replace("\r\n", "\n").Split('\n').Select(l => "> " + l));
    }

    string AgentChatIdOrCur() => CurExplicit is { IsApi: false, ActiveChatId: { Length: > 0 } cid } && chats.Any(c => c.Id == cid) ? cid : curChat;
    Chat ChatById(string chatId) => !string.IsNullOrEmpty(chatId) ? chats.FirstOrDefault(x => x.Id == chatId) : ChatCur();
    IReadOnlyList<JsonObject> EventsOfChat(string chatId) => string.IsNullOrEmpty(chatId) || chatId == curChat ? history : (chats.FirstOrDefault(x => x.Id == chatId)?.Events ?? (IReadOnlyList<JsonObject>)Array.Empty<JsonObject>());

    public virtual List<JsonObject> RecentChatMessages() => RecentChatMessagesFor(curChat);

    public List<JsonObject> RecentChatMessagesFor(string chatId)
    {
        var evs = EventsOfChat(chatId);
        var selected = new List<JsonObject>();
        var remaining = 32000;
        for (int i = evs.Count - 1; i >= 0 && selected.Count < 40 && remaining > 0; i--)
        {
            var e = evs[i];
            var type = Js.Str(e["type"]);
            var text = Js.Str(e["text"]);
            if ((type != "user" && type != "agent") || text.Length == 0) continue;
            var rawText = text;
            if (type == "user" && Js.Str(e["quote"]) is { Length: > 0 } quote) text = QuotedContext(quote) + "\n\n" + text; // P-4
            var content = Js.Slice(RedactContext(text), 0, Math.Min(3000, remaining));
            if (content.Length == 0) continue;
            remaining -= content.Length;
            var row = new JsonObject { ["role"] = type == "user" ? "user" : "assistant", ["content"] = content };
            if (type == "user") row["to"] = UserMessageTo(rawText);
            else if (Js.StrOrNull(e["agent"]) is { Length: > 0 } author) row["agent"] = author;
            selected.Insert(0, row);
        }
        return selected;
    }

    /// <summary>The target chat as data (JSON): title, saved memory and recent messages (defaults to the agent's bound chat).</summary>
    public virtual string AgentContext()
    {
        var cid = AgentChatIdOrCur();
        var ch = ChatById(cid);
        var o = new JsonObject
        {
            ["chat_title"] = AgentChatTitle(ch?.Title, 60),
            ["project"] = ActiveProject?.Name ?? "No Project",
            ["root"] = ROOT,
        };
        if (S.Memory)
        {
            var entries = Js.Slice(RedactContext(string.Join("\n", VisibleMemFor(cid).TakeLast(60).Select(MemLine))), -16000);
            o["memory"] = Js.StrArr(entries.Split('\n').Where(l => l.Trim().Length > 0));
        }
        else o["memory"] = "disabled";
        var me = Cur;
        o["recent_messages"] = Js.Arr(RecentChatMessagesFor(cid).Select(m =>
        {
            var isUser = Js.Str(m["role"]) == "user";
            var entry = new JsonObject
            {
                ["from"] = isUser ? "user" : "agent",
                ["text"] = Js.Str(m["content"]),
            };
            if (isUser)
            {
                var to = Js.StrOrNull(m["to"]) ?? UserMessageTo(Js.Str(m["content"]));
                entry["to"] = to;
                entry["for_you"] = MessageFor(me, to);
            }
            else entry["agent"] = Js.StrOrNull(m["agent"]) ?? (TeamMode ? "agent" : me.Name);
            return (JsonNode)entry;
        }));
        return Js.Stringify(o, true);
    }

    public void NewChat(string title)
    {
        foreach (var ag in agents) ag.Session.Briefed = false;
        var t = SliceTitleSafe((title ?? "").Trim(), 60);
        var ch = MkChat(t.Length > 0 ? t : "New chat");
        chats.Insert(0, ch); OpenChat(ch);
        Emit("divider", new JsonObject { ["text"] = "New chat: agent context cleared" });
        QueueNotice(Js.Stringify(new JsonObject { ["event"] = "new_chat", ["chat_title"] = AgentChatTitle(ch.Title, 60) }));
    }

    public void SwitchChat(string id)
    {
        var t = chats.FirstOrDefault(x => x.Id == id);
        if (t == null || t.Id == curChat) return;
        if (t.ProjectId != activeProjectId && (t.ProjectId == null || projects.Any(p => p.Id == t.ProjectId)))
            SwitchProject(t.ProjectId, switchChat: false);
        // Viewing another chat only switches the UI view; it must NOT hijack agents, emit dividers, or wake listeners.
        OpenChat(t);
    }

    public void DeleteChat(string id)
    {
        if (chats.All(x => x.Id != id)) return;
        if (id == curChat) { var t = chats.FirstOrDefault(x => x.Id != id); if (t != null) SwitchChat(t.Id); else NewChat(null); }
        chats = chats.Where(x => x.Id != id).ToList();
        foreach (var a in agents)
        {
            if (a.ActiveChatId == id) a.ActiveChatId = null;
            a.Inbox.RemoveAll(m => m.ChatId == id);
            if (a.Unanswered?.ChatId == id) a.Unanswered = null;
        }
        ClearHostedChatState(id);
        if (memory.Any(m => m.Chat == id)) { memory = memory.Where(m => m.Chat != id).ToList(); SaveMemory(); }
        ScheduleState(); SaveChatsSoon();
    }

    public void ResetContext(bool compact)
    {
        session.Briefed = false;
        QueueNotice(Js.Stringify(new JsonObject { ["event"] = compact ? "compact_requested" : "context_reset", ["chat_title"] = AgentChatTitle(ChatCur()?.Title, 60) }));
        Emit("divider", new JsonObject { ["text"] = compact ? "Compacting context: the agent is saving what matters to memory" : "Agent context cleared" });
    }

    public bool RenameChat(string id, string title)
    {
        var ch = chats.FirstOrDefault(x => x.Id == id);
        var t = SliceTitleSafe(Regex.Replace(title ?? "", @"\s+", " ").Trim(), 60);
        if (ch == null || t.Length == 0) return false;
        ch.Title = t;
        ScheduleState(); SaveChatsSoon();
        return true;
    }

    public (string title, string md)? ExportChat(string id)
    {
        var ch = chats.FirstOrDefault(x => x.Id == (string.IsNullOrEmpty(id) ? curChat : id));
        if (ch == null) return null;
        var events = ch.Id == curChat ? history : ch.Events;
        return (ch.Title, $"# {ch.Title}\n\n" + string.Join("\n\n", events.Select(EventMd).Where(s => s != null)) + "\n");
    }

    // ─────────────────────────── Memory ───────────────────────────
    void LoadMemory()
    {
        try
        {
            memory = ((JsonNode.Parse(File.ReadAllText(MEMORY_FILE)) as JsonArray) ?? new JsonArray()).OfType<JsonObject>().Select(m => new MemEntry
            {
                Id = Js.Str(m["id"]), Text = Js.Str(m["text"]), At = Js.Str(m["at"]), Updated = Js.StrOrNull(m["updated"]), Chat = Js.StrOrNull(m["chat"]),
            }).ToList();
        }
        catch { memory = new List<MemEntry>(); }
    }

    void SaveMemory()
    {
        try { Js.WriteAllTextPrivateSync(MEMORY_FILE, Js.Stringify(MemoryJson(), true)); } catch { }
    }

    public JsonArray MemoryJson() => Js.Arr(memory.Select(m => (JsonNode)m.ToJson()));

    /// <summary>A chat sees global entries plus its own.</summary>
    public virtual IEnumerable<MemEntry> VisibleMem() => VisibleMemFor(curChat);
    public IEnumerable<MemEntry> VisibleMemFor(string chatId) => memory.Where(m => m.Chat == null || m.Chat == (chatId ?? curChat));
    public static string MemLine(MemEntry m) => $"#{m.Id} [{Js.Slice(m.Updated ?? m.At, 0, 10)}]{(m.Chat != null ? " [this chat]" : "")} {m.Text}";
    string MemText(IEnumerable<MemEntry> list = null)
    {
        var l = (list ?? VisibleMem()).ToList();
        return l.Count > 0 ? string.Join("\n", l.Select(MemLine)) : "(memory is empty)";
    }

    public MemEntry MemAdd(string text, string scope)
    {
        var t = Js.Slice((text ?? "").Trim(), 0, 800);
        if (t.Length == 0) throw new Exception("Empty entry");
        var targetChat = AgentChatIdOrCur();
        var chat = scope == "chat" && targetChat != null ? targetChat : null;
        var dup = memory.FirstOrDefault(x => x.Text == t && x.Chat == chat);
        if (dup != null) { dup.Updated = Js.IsoNow(); SaveMemory(); return dup; }
        if (memory.Count >= 500) throw new Exception("Memory is full (500 entries): delete outdated ones via memory_forget");
        var m = new MemEntry { Id = Js.ShortId(), Text = t, At = Js.IsoNow(), Chat = chat };
        memory.Add(m); SaveMemory(); Emit("memory", new JsonObject { ["action"] = "add", ["text"] = t, ["id"] = m.Id });
        return m;
    }

    public MemEntry MemForget(string id)
    {
        var key = Regex.Replace(id ?? "", "^#", "");
        var m = memory.FirstOrDefault(x => x.Id == key) ?? throw new Exception($"No entry #{id}");
        memory.Remove(m); SaveMemory(); Emit("memory", new JsonObject { ["action"] = "forget", ["text"] = m.Text, ["id"] = m.Id });
        return m;
    }

    ToolResult MemOff() => S.Memory ? null : new ToolResult("Memory is turned off by the user in the settings.");

    Task<ToolResult> ToolMemoryRead(JsonObject a, ToolCtx ctx)
    {
        if (MemOff() is { } off) return Task.FromResult(off);
        var q = Js.Str(a["query"]).ToLowerInvariant();
        var words = Regex.Split(q, @"\s+").Where(w => w.Length > 0).ToList();
        var l = VisibleMemFor(AgentChatIdOrCur()).Where(m => words.All(w => m.Text.ToLowerInvariant().Contains(w))).ToList();
        return Task.FromResult(new ToolResult($"Long-term memory ({l.Count}):\n{MemText(l)}"));
    }

    Task<ToolResult> ToolMemoryAdd(JsonObject a, ToolCtx ctx)
    {
        if (MemOff() is { } off) return Task.FromResult(off);
        var m = MemAdd(Js.Str(a["text"]), Js.StrOrNull(a["scope"]));
        return Task.FromResult(new ToolResult($"Remembered (#{m.Id}{(m.Chat != null ? ", this chat" : "")})"));
    }

    Task<ToolResult> ToolMemoryForget(JsonObject a, ToolCtx ctx)
    {
        if (MemOff() is { } off) return Task.FromResult(off);
        var m = MemForget(Js.Str(a["id"]));
        return Task.FromResult(new ToolResult($"Forgot: {Js.Slice(m.Text, 0, 80)}"));
    }
}
