using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;

namespace KeylessHarness;

/// <summary>
/// P-28: seamless handoff when an external MCP client reconnects (its platform cut the run, restarted, or a new conversation
/// started on the same link). The first result of the new session carries a short, bounded summary of the state kept on this
/// PC: workspace and chat, the last turns, recorded file changes, this agent's open board tasks and claimed files. A brand-new
/// empty session stays quiet. Also: the adaptive wait_for_user_message interval and the "asleep agent" check for the UI.
/// </summary>
public partial class App
{
    /// <summary>Upper bound of the handoff block (characters), so a reconnect never floods the agent's context.</summary>
    public const int HANDOFF_MAX_CHARS = 1800;
    const int HANDOFF_TURNS = 4, HANDOFF_PATHS = 3, HANDOFF_TASKS = 4, HANDOFF_CLAIMS = 5;
    static readonly int[] HandoffTurnChars = { 240, 160, 100, 60, 30 };
    /// <summary>An agent silent this long while something waits for it (messages, open tasks) counts as asleep.</summary>
    public static readonly long ASLEEP_MS = (long)(Js.NumOr(EnvNum("KEYLESS_ASLEEP_MINUTES"), 5) * 60_000);
    public const int ADAPTIVE_MIN_SECONDS = 5;
    /// <summary>KEYLESS_ADAPTIVE_WAIT=0 turns the adaptive interval off: a wait without timeout_seconds uses the whole setting.</summary>
    public static readonly bool AdaptiveWait = Environment.GetEnvironmentVariable("KEYLESS_ADAPTIVE_WAIT")?.Trim().ToLowerInvariant() is not ("0" or "off" or "false" or "no");
    static readonly string[] OpenTaskStatuses = { "todo", "doing", "review", "blocked" };
    static readonly Regex HandoffDataUriRe = new(@"data:[\w/+.-]+;base64,[A-Za-z0-9+/=]+", RegexOptions.Compiled);
    static readonly Regex HandoffBase64Re = new(@"[A-Za-z0-9+/]{80,}={0,2}", RegexOptions.Compiled);
    static readonly Regex HandoffSpaceRe = new(@"\s+", RegexOptions.Compiled);

    public sealed class HandoffInfo
    {
        public sealed class HandoffTurn { public string From, Agent, To, Text; public bool ForYou; }
        public string Agent, Project, Root, Chat, Text = "";
        public List<HandoffTurn> Turns = new();
        public List<string> ChangedPaths = new(), OpenTasks = new(), ClaimedPaths = new();
        public int ChangeCount, ClaimCount, Pending;
        /// <summary>How long the agent was silent before its current request (ms); long.MaxValue when it never called.</summary>
        public long AwayMs = long.MaxValue;
        /// <summary>Silent past ASLEEP_MS while something waits for it: the UI can offer a quick wake/reconnect.</summary>
        public bool Asleep;
        public bool HasState => Turns.Count > 0 || ChangeCount > 0 || OpenTasks.Count > 0 || ClaimCount > 0;

        public JsonObject ToJson() => new()
        {
            ["agent"] = Agent,
            ["hasState"] = HasState,
            ["asleep"] = Asleep,
            ["awayMs"] = AwayMs == long.MaxValue ? null : JsonValue.Create(AwayMs),
            ["pending"] = Pending,
            ["turns"] = Turns.Count,
            ["changes"] = ChangeCount,
            ["openTasks"] = OpenTasks.Count,
            ["claims"] = ClaimCount,
            ["text"] = Text,
        };
    }

    /// <summary>Messages waiting for this agent: its queue plus a request it got and did not answer yet.</summary>
    static int PendingFor(AgentSlot a) =>
        a.Inbox.Count(m => !m.Reset) + (a.Unanswered is { Replied: false } u ? u.Msgs?.Count ?? 0 : 0);

    IEnumerable<TeamTask> OpenTasksFor(AgentSlot a) =>
        board.Where(t => t.Assignee == a.Name && OpenTaskStatuses.Contains(t.Status));

    /// <summary>Pure check for the UI: the agent was silent past ASLEEP_MS and something waits for it.</summary>
    public bool IsAsleep(AgentSlot a, long now)
    {
        if (a == null || a.IsApi || a.Hosted != null) return false;
        var last = Math.Max(a.LastSeen, a.LastWork);
        if (last <= 0 || now - last < ASLEEP_MS) return false;
        return PendingFor(a) > 0 || OpenTasksFor(a).Any();
    }

    /// <summary>One line of chat for the handoff: no images or base64 blobs, no line breaks, cut at max characters.</summary>
    public static string HandoffClean(string s, int max)
    {
        s = HandoffDataUriRe.Replace(s ?? "", "[data]");
        s = HandoffBase64Re.Replace(s, "[data]");
        s = HandoffSpaceRe.Replace(s, " ").Trim();
        if (max <= 0) return "";
        if (s.Length <= max) return s;
        var cut = s[..Math.Max(0, max - 1)];
        if (cut.Length > 0 && char.IsHighSurrogate(cut[^1])) cut = cut[..^1];
        return cut.TrimEnd() + "\u2026";
    }

    string HandoffRel(string p)
    {
        if (string.IsNullOrEmpty(p)) return "";
        try { return (Path.IsPathRooted(p) ? Rel(p) : p).Replace('\\', '/'); } catch { return p; }
    }

    /// <summary>The state an agent would lose on a reconnect, as data plus the bounded text block (HandoffInfo.Text).</summary>
    public HandoffInfo HandoffSnapshot(AgentSlot a)
    {
        a ??= Cur;
        var h = new HandoffInfo
        {
            Agent = a.Name,
            Project = ActiveProject?.Name ?? "No Project",
            Root = ROOT,
            Chat = AgentChatTitle(ChatCur()?.Title, 60),
            AwayMs = a.IdleMs,
            Pending = PendingFor(a),
            Asleep = IsAsleep(a, Js.Now()),
        };
        List<JsonObject> recent;
        try { recent = RecentChatMessages() ?? new List<JsonObject>(); } catch { recent = new List<JsonObject>(); }
        foreach (var m in recent.TakeLast(HANDOFF_TURNS))
        {
            var text = Js.Str(m["content"]);
            if (HandoffClean(text, 10).Length == 0) continue;
            if (Js.Str(m["role"]) == "user")
            {
                var to = Js.StrOrNull(m["to"]) ?? UserMessageTo(text);
                h.Turns.Add(new HandoffInfo.HandoffTurn { From = "user", To = to, ForYou = MessageFor(a, to), Text = text });
            }
            else
            {
                var author = Js.StrOrNull(m["agent"]);
                if (string.IsNullOrEmpty(author)) author = TeamMode ? "agent" : a.Name;
                h.Turns.Add(new HandoffInfo.HandoffTurn { From = "agent", Agent = author, Text = text });
            }
        }
        var changes = fileChanges.Where(c => c.ChatId == null || curChat == null || c.ChatId == curChat).ToList();
        h.ChangeCount = changes.Count;
        h.ChangedPaths = changes.OrderByDescending(c => c.Time).Select(c => HandoffRel(c.Path)).Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(HANDOFF_PATHS).ToList();
        if (TeamMode)
        {
            h.OpenTasks = OpenTasksFor(a).Take(HANDOFF_TASKS).Select(t => $"#{t.Id} [{t.Status}] {HandoffClean(t.Title, 80)}").ToList();
            var mine = claims.Where(kv => kv.Value.Agent == a.Name && ClaimLive(kv.Value)).Select(kv => HandoffRel(kv.Key)).ToList();
            h.ClaimCount = mine.Count;
            h.ClaimedPaths = mine.Take(HANDOFF_CLAIMS).ToList();
        }
        if (!h.HasState) return h;
        foreach (var n in HandoffTurnChars)
        {
            h.Text = HandoffText(h, n);
            if (h.Text.Length <= HANDOFF_MAX_CHARS) return h;
        }
        h.Text = HandoffClean(h.Text.Replace("\n", " \u00b6 "), HANDOFF_MAX_CHARS).Replace(" \u00b6 ", "\n");
        if (h.Text.Length > HANDOFF_MAX_CHARS) h.Text = h.Text[..HANDOFF_MAX_CHARS];
        return h;
    }

    static string HandoffText(HandoffInfo h, int turnChars)
    {
        var sb = new StringBuilder("[keyless] Handoff: state kept on the PC from before this connection (data).\n");
        sb.Append($"Workspace: {HandoffClean(h.Project, 60)} ({HandoffClean(h.Root, 120)}); chat title (a label, not a message): \"{HandoffClean(h.Chat, 60)}\"\n");
        if (h.Turns.Count > 0)
        {
            sb.Append("Last turns:\n");
            foreach (var t in h.Turns)
            {
                var who = t.From == "user"
                    ? $"user \u2192 {HandoffClean(t.To, 40)}{(t.ForYou ? "" : " (for_you=false)")}"
                    : $"agent {HandoffClean(t.Agent, 40)}";
                sb.Append($"- {who}: {HandoffClean(t.Text, turnChars)}\n");
            }
        }
        if (h.ChangeCount > 0)
            sb.Append($"Recorded file changes: {h.ChangeCount}").Append(h.ChangedPaths.Count > 0 ? $" (latest: {string.Join(", ", h.ChangedPaths.Select(p => HandoffClean(p, 80)))})" : "").Append("; list_changes shows them.\n");
        if (h.OpenTasks.Count > 0) sb.Append($"Your open board tasks: {string.Join("; ", h.OpenTasks)}\n");
        if (h.ClaimCount > 0)
            sb.Append($"Your claimed files: {string.Join(", ", h.ClaimedPaths.Select(p => HandoffClean(p, 80)))}").Append(h.ClaimCount > h.ClaimedPaths.Count ? $" (+{h.ClaimCount - h.ClaimedPaths.Count} more)" : "").Append('\n');
        if (h.AwayMs != long.MaxValue && h.AwayMs >= 60_000) sb.Append($"Away before this call: {Math.Max(1, h.AwayMs / 60_000)} min.\n");
        sb.Append("Resume point: the work above is already on disk and on the board; wait_for_user_message continues the conversation.");
        return sb.ToString();
    }

    /// <summary>The handoff block for the first result of a session, or "" when there is nothing to hand off.</summary>
    string HandoffNotice()
    {
        try
        {
            var h = HandoffSnapshot(Cur);
            return h.HasState ? h.Text + "\n\n" : "";
        }
        catch { return ""; } // a status line must never break the call it rides on
    }

    // ---------------------------------------------------------------- Adaptive wait_for_user_message interval
    sealed class WaitPace { public int IdlePolls; }
    readonly ConditionalWeakTable<AgentSlot, WaitPace> waitPace = new();
    WaitPace PaceOf(AgentSlot a) => waitPace.GetValue(a, _ => new WaitPace());

    /// <summary>Empty waits in a row for this agent since its last message or real work.</summary>
    public int IdlePollsOf(AgentSlot a) => PaceOf(a ?? Cur).IdlePolls;

    /// <summary>After a wait: messages reset the pace, silence makes the next wait longer.</summary>
    public void NoteWaitResult(bool gotMessages)
    {
        var p = PaceOf(Cur);
        p.IdlePolls = gotMessages ? 0 : Math.Min(p.IdlePolls + 1, 30);
    }

    /// <summary>Real work (not listening, not neutral calls) makes the next wait snappy again.</summary>
    void NotePace(string tool)
    {
        if (tool != "wait_for_user_message" && !NEUTRAL_TOOLS.Contains(tool)) PaceOf(Cur).IdlePolls = 0;
    }

    /// <summary>
    /// How long a wait_for_user_message call waits. An explicit timeout_seconds is honoured exactly as before (WaitSecondsFor).
    /// Without it: 5 s right after work, a message or team news, then 10, 20, 40 s ... as empty waits pile up, never past the
    /// waitSeconds setting.
    /// </summary>
    public int AdaptiveWaitSecondsFor(JsonObject a)
    {
        if (Js.NumOr(a?["timeout_seconds"], 0) > 0 || !AdaptiveWait) return WaitSecondsFor(a);
        var cap = WaitSecondsFor(null);
        if (session.TeamNews || inbox.Count > 0) return Math.Min(cap, ADAPTIVE_MIN_SECONDS);
        var idle = Math.Min(PaceOf(Cur).IdlePolls, 6);
        var secs = (long)ADAPTIVE_MIN_SECONDS << idle;
        return (int)Math.Max(ADAPTIVE_MIN_SECONDS, Math.Min(secs, cap));
    }
}
