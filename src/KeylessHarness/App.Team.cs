using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;

namespace KeylessHarness;

/// <summary>
/// One AI agent connected to keyless. Each agent has its own link (/mcp/&lt;key&gt;/&lt;name&gt;), so it has its own
/// message queue, its own wait_for_user_message call, its own session and its own share of the rate limit.
/// </summary>
public sealed class AgentSlot
{
    public string Name, Role, Color;
    public bool Joined; // came in through a link with an unknown name (not set up in the team)
    public bool IsApi;  // a program calling tools through the REST API (App.Api.cs), not an agent of the team
    public App.HostedRuntime Hosted; // P-14: in-process API/local LLM runtime attached to this slot
    public string ParentAgent, ModelTag; // P-21: non-null for a model sub-slot sharing ParentAgent's MCP key
    public bool MultiModel; // P-21: when true, this agent's MCP key distributes connections by model
    public string ActiveModel; // P-21: active model sub-slot receiving @<agent> messages
    public readonly Dictionary<string, string> SessionModelMap = new(); // P-21: Mcp-Session-Id -> modelTag
    public string ClientName;
    /// <summary>This agent's own MCP key (nca_…): /mcp/&lt;key&gt; or Authorization: Bearer &lt;key&gt; is always this agent and nobody else.</summary>
    public string Key;
    /// <summary>MCP sessions seen on this agent's link recently (id → last call), to notice two programs sharing one link.</summary>
    public readonly Dictionary<string, long> McpSessions = new();
    public long ClashWarned;
    /// <summary>How long this agent was silent before the current request (ms).</summary>
    public long IdleMs = long.MaxValue;
    public readonly List<App.InMsg> Inbox = new();
    public Waiter Waiter;
    public App.Unanswered Unanswered;
    public long LastWork, LastSeen;
    public (string name, long secs, long at)? LastAbort;
    public readonly App.SessionState Session = new();
    public string State = "offline";
    public string ActiveChatId;
    public string LastTool;
    public int InFlight;
    public bool StopRequested;
    public readonly List<long> CallTimes = new();
    public long RateNoted;
}

public partial class App
{
    // ─────────────────────────── The team ───────────────────────────
    /// <summary>All agents; the first one is the lead (it gets the user's messages that mention nobody).</summary>
    public readonly List<AgentSlot> agents = new() { new AgentSlot { Name = "agent", Color = AgentColors[0] } };
    static readonly AsyncLocal<AgentSlot> _cur = new();
    static readonly string[] AgentColors = { "#BDBDBD", "#86EFAC", "#FDBA74", "#F0ABFC", "#FDE68A", "#FCA5A5", "#D9F99D", "#E7E5E4" };
    static readonly Regex AgentNameRe = new(@"^[a-z0-9_-]{1,24}$");

    /// <summary>The first agent of the team: the one whose link has no name in it, and the lead whenever it is online.</summary>
    public AgentSlot FirstAgent => agents[0];

    /// <summary>
    /// P-46: the agent acting as lead (gets the user's messages without an @mention, the board reports, the lead's say).
    /// It is <see cref="FirstAgent"/>, unless FirstAgent is offline while a teammate is online: then the first online teammate in the
    /// team order takes over, and FirstAgent takes the role back as soon as it is online again. "Offline" already comes with a
    /// grace of 2-3 minutes without calls (the watchdog), so a short break does not hand the role around.
    /// </summary>
    public AgentSlot Lead
    {
        get
        {
            var home = agents[0];
            if (agents.Count < 2 || home.State != "offline") return home;
            return agents.FirstOrDefault(a => !a.IsApi && a.ParentAgent == null && a.State != "offline") ?? home;
        }
    }

    /// <summary>The agent whose MCP request is being handled; the first agent outside a request.</summary>
    public AgentSlot Cur => _cur.Value ?? FirstAgent;
    /// <summary>The agent of the current request, or null outside one (UI, timers).</summary>
    public AgentSlot CurExplicit => _cur.Value;
    public bool TeamMode => agents.Count > 1;

    public void SetCurrentAgent(AgentSlot a) => _cur.Value = a;

    public void WithAgent(AgentSlot a, Action f)
    {
        var prev = _cur.Value;
        _cur.Value = a;
        try { f(); } finally { _cur.Value = prev; }
    }

    public string TeamState() =>
        agents.Any(a => a.State == "working") ? "working" : agents.Any(a => a.State == "listening") ? "listening" : "offline";

    /// <summary>The agent of a link: no name is the lead; an unknown name joins the team.</summary>
    public AgentSlot AgentFor(string name)
    {
        if (string.IsNullOrEmpty(name)) return FirstAgent; // the main link always belongs to the first agent, whoever leads
        name = Uri.UnescapeDataString(name).Trim().ToLowerInvariant();
        if (!AgentNameRe.IsMatch(name)) return null;
        var a = agents.FirstOrDefault(x => x.Name == name);
        if (a != null) return a;
        if (removedAgents.Contains(name)) return null; // removed in the team settings: its old link does not bring it back
        a = new AgentSlot { Name = name, Joined = true, Key = NewAgentKey(), Color = AgentColors[agents.Count % AgentColors.Length] };
        agents.Add(a);
        SaveTeamConfig(); // keep the joined agent and its key: a restart must not cut it off
        Sys("success", $"Agent \"{name}\" joined the team ({agents.Count} agents). Messages to it: @{name}");
        Lead.Session.TeamNews = true; // the lead learns about its new teammate (team section only)
        ScheduleState();
        return a;
    }

    /// <summary>Agents removed in the team settings: a link with such a name does not create the agent again.</summary>
    readonly HashSet<string> removedAgents = new();

    void LoadTeam()
    {
        if (ReadConfig()["removedAgents"] is JsonArray rm) foreach (var x in rm) { var n = Js.Str(x).Trim().ToLowerInvariant(); if (AgentNameRe.IsMatch(n)) removedAgents.Add(n); }
        if (ReadConfig()["team"] is not JsonArray list || list.Count == 0) return;
        var slots = new List<AgentSlot>();
        foreach (var t in list)
        {
            var n = Js.Str(Js.Get(t, "name")).Trim().ToLowerInvariant();
            if (!AgentNameRe.IsMatch(n) || slots.Any(s => s.Name == n) || removedAgents.Contains(n)) continue;
            var k = Js.StrOrNull(Js.Get(t, "key"));
            if (k != null && (!k.StartsWith(AGENT_KEY_PREFIX) || slots.Any(s => s.Key == k))) k = null; // a damaged or repeated key gets replaced
            // Joined agents (came in through their own link) are saved too, so their link, queue history and OAuth
            // sign-ins survive a restart instead of disappearing until they connect again.
            slots.Add(new AgentSlot { Name = n, Role = Js.StrOrNull(Js.Get(t, "role")), Key = k, Joined = Js.Truthy(Js.Get(t, "joined")), Color = AgentColors[slots.Count % AgentColors.Length] });
        }
        if (slots.Count == 0) return;
        agents.Clear(); agents.AddRange(slots);
    }

    /// <summary>Sets up the team from the UI: [{name, role}], the first one is the lead. Connected agents keep their state.</summary>
    public (bool ok, string error) SaveTeam(JsonArray list)
    {
        var wanted = new List<(string name, string role, string was)>();
        foreach (var t in list ?? new JsonArray())
        {
            var n = Js.Str(Js.Get(t, "name")).Trim().ToLowerInvariant();
            if (n.Length == 0) continue;
            if (!AgentNameRe.IsMatch(n)) return (false, $"\"{n}\": a name is 1–24 letters (a–z), digits, - or _");
            if (wanted.Any(w => w.name == n)) return (false, $"\"{n}\" is in the list twice");
            // "was": the name this row had before, so a renamed agent keeps its key, session, queue, tasks and files
            var was = Js.Str(Js.Get(t, "was")).Trim().ToLowerInvariant();
            if (was.Length > 0 && wanted.Any(w => w.was == was)) return (false, $"\"{was}\" is renamed twice");
            wanted.Add((n, Js.Str(Js.Get(t, "role")).Trim(), was));
        }
        if (wanted.Count == 0) wanted.Add(("agent", "", ""));
        // rows with "was" take their old agent first; the other rows match by name among the agents left
        var slots = new AgentSlot[wanted.Count];
        for (int i = 0; i < wanted.Count; i++)
            if (wanted[i].was.Length > 0) slots[i] = agents.FirstOrDefault(x => x.Name == wanted[i].was && !x.IsApi && !slots.Contains(x));
        for (int i = 0; i < wanted.Count; i++)
            slots[i] ??= agents.FirstOrDefault(x => x.Name == wanted[i].name && !slots.Contains(x)) ?? new AgentSlot { Name = wanted[i].name };
        ApplyRenames(slots.Select((a, i) => (a, wanted[i].name)).ToList());
        var next = new List<AgentSlot>();
        for (int i = 0; i < wanted.Count; i++)
        {
            var (n, r, _) = wanted[i]; var a = slots[i];
            a.Role = r.Length > 0 ? r : null; a.Joined = false;
            removedAgents.Remove(n); // added again: welcome back
            a.Key ??= NewAgentKey(); // a new agent gets its own key; existing and renamed agents keep theirs
            next.Add(a);
        }
        // programs on the REST API and model sub-slots of kept parents stay
        foreach (var a in agents) if (!next.Contains(a) && (a.IsApi || (a.ParentAgent != null && next.Any(p => p.Name == a.ParentAgent)))) next.Add(a);
        for (int i = 0; i < next.Count; i++) next[i].Color = AgentColors[i % AgentColors.Length];
        // agents left out of the list are removed for real, even while they are online
        foreach (var a in agents.Where(a => !next.Contains(a)).ToList()) Kick(a);
        agents.Clear(); agents.AddRange(next);
        foreach (var a in agents) a.Session.TeamNews = true; // everyone gets the new team with its next result (team section only)
        SaveTeamConfig();
        Sys("success", agents.Count > 1 ? $"Team: {string.Join(", ", agents.Select(a => a.Name))} (lead: {Lead.Name})" : "One agent, team mode off");
        ScheduleState();
        return (true, null);
    }

    /// <summary>Renames one agent in place: it keeps its link, key, session, queue, color, tasks, files and OAuth sign-ins.</summary>
    public (bool ok, string error) RenameAgent(string oldName, string newName)
    {
        var o = (oldName ?? "").Trim().ToLowerInvariant();
        var n = (newName ?? "").Trim().ToLowerInvariant();
        var a = agents.FirstOrDefault(x => x.Name == o && !x.IsApi);
        if (a == null) return (false, $"No agent \"{oldName}\"");
        if (!AgentNameRe.IsMatch(n)) return (false, $"\"{n}\": a name is 1-24 letters (a-z), digits, - or _");
        if (n == o) return (true, null);
        if (agents.Any(x => x.Name == n)) return (false, $"\"{n}\" is already the name of another agent");
        ApplyRenames(new List<(AgentSlot, string)> { (a, n) });
        foreach (var x in agents) x.Session.TeamNews = true; // everyone (the renamed agent too) learns the new name
        SaveTeamConfig();
        ScheduleState();
        return (true, null);
    }

    /// <summary>
    /// Gives agents new names in place: key, session, queue and waiting call stay; the board, file claims and OAuth
    /// sign-ins follow the agent. All renames are applied together, so two agents can even swap names.
    /// </summary>
    void ApplyRenames(List<(AgentSlot a, string to)> renames)
    {
        var map = new Dictionary<string, string>();
        foreach (var (a, to) in renames) if (agents.Contains(a) && a.Name != to) map[a.Name] = to;
        if (map.Count == 0) return;
        string M(string s) => s != null && map.TryGetValue(s, out var v) ? v : s;
        bool hostedRenamed = false, modelsRenamed = false;
        foreach (var (a, to) in renames)
        {
            if (!agents.Contains(a)) continue;
            var old = a.Name;
            a.Name = to;
            if (a.Hosted != null) { a.Hosted.Config.Name = to; hostedRenamed = true; }
            if (old != to)
            {
                foreach (var child in agents.Where(c => c.ParentAgent == old).ToList())
                {
                    var oldChild = child.Name;
                    child.ParentAgent = to;
                    child.Name = FormatModelSlotName(to, child.ModelTag);
                    map[oldChild] = child.Name;
                    modelsRenamed = true;
                }
            }
        }
        if (hostedRenamed) SaveHostedConfig();
        if (modelsRenamed) SaveModelGroupsConfig();
        foreach (var t in board) { t.Assignee = M(t.Assignee); t.By = M(t.By); }
        foreach (var c in claims.Values) c.Agent = M(c.Agent);
        RenameOAuthAgents(M);
        var taken = agents.Select(x => x.Name).Concat(renames.Select(r => r.to)).ToHashSet();
        foreach (var (o, n) in map)
        {
            removedAgents.Remove(n);
            if (!taken.Contains(o)) removedAgents.Add(o); // an old /mcp/<token>/<old> link must not bring back a second agent
            Sys("success", $"Agent \"{o}\" is now \"{n}\". Its link and key stay the same.");
        }
    }

    /// <summary>Removes one agent now: its link and key stop working, its session ends, its files and tasks are freed.</summary>
    public (bool ok, string error) RemoveAgent(string name)
    {
        var n = (name ?? "").Trim().ToLowerInvariant();
        var a = agents.FirstOrDefault(x => x.Name == n && !x.IsApi);
        if (a == null) return (false, $"No agent \"{name}\"");
        agents.Remove(a);
        Kick(a);
        // never an empty team: the last agent is replaced by a fresh one with a new link
        if (!agents.Any(x => !x.IsApi && x.ParentAgent == null)) { removedAgents.Remove("agent"); agents.Insert(0, new AgentSlot { Name = "agent", Key = NewAgentKey() }); }
        else if (agents[0].IsApi || agents[0].ParentAgent != null) { var first = agents.First(x => !x.IsApi && x.ParentAgent == null); agents.Remove(first); agents.Insert(0, first); }
        for (int i = 0; i < agents.Count; i++) agents[i].Color = AgentColors[i % AgentColors.Length];
        foreach (var x in agents) x.Session.TeamNews = true;
        SaveTeamConfig();
        Sys("success", $"Agent \"{a.Name}\" was removed. Its link no longer works.");
        ScheduleState();
        return (true, null);
    }

    /// <summary>Cuts an agent off: no key, the waiting call ends the session, claims and unfinished tasks go back to the team.</summary>
    void Kick(AgentSlot a)
    {
        if (a.Hosted != null)
        {
            var rt = a.Hosted;
            a.Hosted = null;
            StopHostedRuntime(rt, saveUsage: false);
            if (hostedAgents.Remove(rt)) SaveHostedConfig();
        }
        if (a.ParentAgent == null)
        {
            var kids = agents.Where(c => c.ParentAgent == a.Name).ToList();
            if (kids.Count > 0)
            {
                foreach (var c in kids) { agents.Remove(c); Kick(c); }
                SaveModelGroupsConfig();
            }
            a.SessionModelMap.Clear();
        }
        a.Key = null; a.McpSessions.Clear(); a.State = "offline";
        a.Inbox.Clear();
        a.Waiter?.Resolve(new List<InMsg> { new InMsg { Text = STOP, At = Js.IsoNow() } });
        foreach (var (p, c) in claims.ToList()) if (c.Agent == a.Name) claims.Remove(p);
        foreach (var t in board.Where(t => t.Assignee == a.Name && t.Status != "done")) { t.Assignee = null; if (t.Status == "doing") t.Status = "todo"; t.Updated = Js.Now(); }
        removedAgents.Add(a.Name);
    }

    public string AgentLink(string name, bool withKey)
    {
        var a = string.IsNullOrEmpty(name) ? FirstAgent : agents.FirstOrDefault(x => x.Name == name);
        if (withKey && a?.Key != null) return McpBase(CurrentBase()) + "/" + a.Key; // the agent's own link
        return (withKey ? McpUrl(CurrentBase()) : McpBase(CurrentBase())) + (a == null || a == FirstAgent ? "" : "/" + a.Name);
    }

    // ─────────────────────────── Each agent's own key ───────────────────────────
    public const string AGENT_KEY_PREFIX = "nca_";
    static string NewAgentKey() => AGENT_KEY_PREFIX + Js.RandomB64Url(24);

    /// <summary>The agent this key belongs to, or null. Every key is compared in constant time.</summary>
    public AgentSlot AgentByKey(string key)
    {
        if (string.IsNullOrEmpty(key) || !key.StartsWith(AGENT_KEY_PREFIX)) return null;
        AgentSlot hit = null;
        foreach (var a in agents) if (a.Key != null && Js.SafeEqual(a.Key, key)) hit = a;
        return hit;
    }

    /// <summary>Gives every agent without a key its own one; every key is saved in config.json, joined agents included.</summary>
    void EnsureAgentKeys()
    {
        var changed = false;
        foreach (var a in agents.Where(a => string.IsNullOrEmpty(a.Key) && a.ParentAgent == null && !a.IsApi)) { a.Key = NewAgentKey(); changed = true; }
        if (changed) SaveTeamConfig();
    }

    void SaveTeamConfig() => WriteConfig(new JsonObject
    {
        // Joined agents are saved as well: a restart keeps their link and their OAuth sign-ins.
        ["team"] = Js.Arr(agents.Where(a => !a.IsApi && a.ParentAgent == null).Select(a => (JsonNode)new JsonObject { ["name"] = a.Name, ["role"] = a.Role ?? "", ["key"] = a.Key, ["joined"] = a.Joined })),
        ["removedAgents"] = Js.StrArr(removedAgents.Where(n => !agents.Any(a => a.Name == n)).Take(200)),
    });

    /// <summary>A new key for one agent: its old link and Bearer token stop working at once.</summary>
    public (bool ok, string error) RegenerateAgentKey(string name)
    {
        var n = (name ?? "").Trim().ToLowerInvariant();
        var a = agents.FirstOrDefault(x => x.Name == n);
        if (a == null) return (false, $"No agent \"{name}\"");
        a.Key = NewAgentKey();
        a.McpSessions.Clear();
        a.SessionModelMap.Clear();
        foreach (var c in ModelChildrenOf(a.Name)) c.McpSessions.Clear();
        SaveTeamConfig();
        Sys("success", $"Agent \"{a.Name}\" has a new key. Its old link no longer works: paste the new one into that agent's MCP settings.");
        ScheduleState();
        return (true, null);
    }

    /// <summary>Links for the window on this PC only (never for other devices and never through the API).</summary>
    JsonArray AgentLinksJson() => Js.Arr(agents.Where(a => a.Key != null && !a.IsApi).Select(a => (JsonNode)new JsonObject
    {
        ["name"] = a.Name, ["key"] = a.Key, ["url"] = McpBase(CurrentBase()) + "/" + a.Key, ["base"] = McpBase(CurrentBase()),
    }));

    /// <summary>
    /// Two programs on one agent's link take each other's messages (every wait_for_user_message replaces the previous one).
    /// Returns the session id for an initialize answer; warns the user (at most every 5 minutes) when two sessions are active at once.
    /// </summary>
    public string NoteMcpSession(AgentSlot a, bool initialize, string sid)
    {
        var now = Js.Now();
        if (initialize) sid = Guid.NewGuid().ToString();
        if (string.IsNullOrEmpty(sid)) return null;
        a.McpSessions[sid] = now;
        foreach (var k in a.McpSessions.Where(kv => now - kv.Value > 120_000).Select(kv => kv.Key).ToList()) a.McpSessions.Remove(k);
        var active = a.McpSessions.Count(kv => now - kv.Value < 75_000);
        if (!initialize && active >= 2 && now - a.ClashWarned > 300_000)
        {
            a.ClashWarned = now;
            Sys("warn", $"Two programs are connected through the link of agent \"{a.Name}\" at the same time: they take each other's messages. Give each agent its own link (Connect an agent → Team).");
        }
        return initialize ? sid : null;
    }

    static readonly Regex MentionRe = new(@"(?<![\w@])@([A-Za-z0-9_-]{1,24}(?::[A-Za-z0-9._-]{1,48})?)\b");

    /// <summary>Who gets a user message: the agents/models it @mentions, everyone for @all, otherwise the lead (or its active model).</summary>
    public List<AgentSlot> RouteUserMessage(string text)
    {
        if (!TeamMode) return new List<AgentSlot> { ResolveGroupTarget(Lead) };
        var names = MentionRe.Matches(text ?? "").Select(m => m.Groups[1].Value.ToLowerInvariant()).ToList();
        if (names.Any(n => n is "all" or "everyone" or "team")) return agents.Where(a => !a.IsApi).ToList();
        var hit = new List<AgentSlot>();
        foreach (var n in names)
        {
            var exact = agents.FirstOrDefault(a => a.Name == n);
            if (exact != null)
            {
                var target = exact.ParentAgent == null ? ResolveGroupTarget(exact) : exact;
                if (!hit.Contains(target)) hit.Add(target);
                continue;
            }
            // Unambiguous bare @<model> mention routes to that model sub-slot.
            var byModel = agents.Where(a => a.ModelTag == n).ToList();
            if (byModel.Count == 1 && !hit.Contains(byModel[0])) hit.Add(byModel[0]);
        }
        return hit.Count > 0 ? hit : new List<AgentSlot> { ResolveGroupTarget(Lead) };
    }

    /// <summary>B32: the addressee of a user message as a label: "lead", "all", or the @mentioned agent name(s).</summary>
    public string UserMessageTo(string text)
    {
        if (!TeamMode) return "you";
        var names = MentionRe.Matches(text ?? "").Select(m => m.Groups[1].Value.ToLowerInvariant()).ToList();
        if (names.Any(n => n is "all" or "everyone" or "team")) return "all";
        var hit = new List<string>();
        foreach (var n in names)
        {
            if (agents.Any(a => a.Name == n) || agents.Count(a => a.ModelTag == n) == 1) hit.Add(n);
        }
        return hit.Count > 0 ? string.Join(", ", hit.Distinct()) : "lead";
    }

    /// <summary>B32: whether a user message addressed to "to" is for this agent (the lead role included).</summary>
    public bool MessageFor(AgentSlot a, string to)
    {
        if (a == null) return false;
        if (!TeamMode) return true;
        if (to == "all") return true;
        var owner = a.ParentAgent != null ? agents.FirstOrDefault(x => x.Name == a.ParentAgent) ?? a : a;
        if (to == "lead") return owner == Lead;
        return to.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(n => string.Equals(n, a.Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(n, owner.Name, StringComparison.OrdinalIgnoreCase)
                || (a.ModelTag != null && string.Equals(n, a.ModelTag, StringComparison.OrdinalIgnoreCase)));
    }

    // ─────────────────────────── Board, file claims, team chat ───────────────────────────
    public sealed class TeamTask { public int Id; public string Title, Assignee, Status = "todo", Note, By; public long Updated; }
    public sealed class Claim { public string Agent; public long Until; public bool Auto; }

    public readonly List<TeamTask> board = new();
    public readonly Dictionary<string, Claim> claims = new();
    public readonly List<JsonObject> teamLog = new();
    int taskSeq;
    static readonly string[] TaskStatuses = { "todo", "doing", "review", "blocked", "done" };
    const long AUTO_CLAIM_MS = 10 * 60_000, STALE_AGENT_MS = 10 * 60_000;

    void TeamLog(string from, string to, string text, bool toUser = false)
    {
        teamLog.Add(new JsonObject { ["from"] = from, ["to"] = to, ["text"] = Js.Slice(text, 0, 2000), ["at"] = Js.Now(), ["toUser"] = toUser });
        if (teamLog.Count > 200) teamLog.RemoveAt(0);
    }

    bool ClaimLive(Claim c)
    {
        if (c.Until > 0 && Js.Now() > c.Until) return false;
        var owner = agents.FirstOrDefault(a => a.Name == c.Agent);
        return owner != null && !(owner.State == "offline" && Js.Now() - owner.LastSeen > STALE_AGENT_MS);
    }

    /// <summary>Throws when another agent of the team holds this path (or a folder around it).</summary>
    public void CheckClaim(string abs)
    {
        if (!TeamMode) return;
        var me = Cur.Name;
        foreach (var (path, c) in claims.ToList())
        {
            if (!ClaimLive(c)) { claims.Remove(path); continue; }
            if (c.Agent == me) continue;
            if (path != abs && IsInside(abs, path)) // moving or deleting a folder with someone else's file inside
                throw new Exception($"{Rel(abs)} contains {Rel(path)}, claimed by agent \"{c.Agent}\". Do not move or delete this folder: ask \"{c.Agent}\" with team_message first.");
            if (path == abs || IsInside(path, abs))
                throw new Exception($"{Rel(abs)} is claimed by agent \"{c.Agent}\"{(c.Auto ? " (it changed this file a few minutes ago)" : "")}. Do not change it: ask \"{c.Agent}\" with team_message to make the change or to release it (claim_files with release: true), or work on something else meanwhile.");
        }
    }

    /// <summary>After a write: the file stays the writer's for a while, so two agents do not overwrite each other.</summary>
    public void AutoClaim(string abs)
    {
        if (!TeamMode || CurExplicit == null) return;
        if (claims.TryGetValue(abs, out var c) && c.Agent == Cur.Name && !c.Auto) return; // an explicit claim stays
        claims[abs] = new Claim { Agent = Cur.Name, Until = Js.Now() + AUTO_CLAIM_MS, Auto = true };
        ScheduleState();
    }

    JsonObject TeamSnapshot()
    {
        foreach (var (p, c) in claims.ToList()) if (!ClaimLive(c)) claims.Remove(p);
        return new JsonObject
        {
            ["on"] = TeamMode,
            ["lead"] = Lead.Name,
            ["homeLead"] = FirstAgent.Name, // P-46: differs from lead while a teammate stands in
            ["agents"] = Js.Arr(agents.Select((a, i) =>
            {
                var o = new JsonObject
                {
                    ["name"] = a.Name, ["role"] = a.Role, ["color"] = a.Color, ["lead"] = i == 0, ["joined"] = a.Joined,
                    ["hosted"] = a.Hosted != null,
                    ["parent"] = a.ParentAgent, ["modelTag"] = a.ModelTag, ["multiModel"] = a.MultiModel, ["activeModel"] = a.ActiveModel,
                    ["state"] = a.State, ["client"] = a.ClientName, ["lastSeen"] = a.LastSeen, ["queue"] = a.Inbox.Count(m => !m.Reset && m.Text != STOP),
                    ["task"] = board.LastOrDefault(t => t.Assignee == a.Name && t.Status == "doing")?.Title,
                };
                if (a.Hosted != null)
                {
                    o["provider"] = a.Hosted.Config.Provider;
                    o["model"] = a.Hosted.Config.Model;
                    o["hostedState"] = a.Hosted.State;
                    o["context"] = new JsonObject { ["used"] = a.Hosted.LastInputTokens, ["window"] = a.Hosted.Config.ContextWindow };
                    o["usage"] = HostedUsageJson(a.Hosted.Usage);
                    o["lastError"] = a.Hosted.LastError;
                }
                return (JsonNode)o;
            })),
            ["board"] = Js.Arr(board.Select(t => (JsonNode)new JsonObject { ["id"] = t.Id, ["title"] = t.Title, ["assignee"] = t.Assignee, ["status"] = t.Status, ["note"] = t.Note, ["by"] = t.By, ["updated"] = t.Updated })),
            ["claims"] = Js.Arr(claims.Select(kv => (JsonNode)new JsonObject { ["path"] = Rel(kv.Key), ["agent"] = kv.Value.Agent, ["auto"] = kv.Value.Auto })),
            ["log"] = Js.Arr(teamLog.TakeLast(40).Select(x => x.DeepClone())),
        };
    }

    string Ago(long t) => t <= 0 ? "never" : $"{Math.Max(0, (Js.Now() - t) / 1000)} s ago";

    string BoardText()
    {
        if (board.Count == 0) return "(the board is empty)";
        return string.Join("\n", board.OrderBy(t => Array.IndexOf(TaskStatuses, t.Status)).ThenBy(t => t.Id)
            .Select(t => $"#{t.Id} [{t.Status}] {t.Title}{(t.Assignee != null ? $" — {t.Assignee}" : " — unassigned")}{(string.IsNullOrEmpty(t.Note) ? "" : $" ({t.Note})")}"));
    }

    /// <summary>The team section of an agent's brief (empty when only one agent works).</summary>
    public string TeamBrief()
    {
        if (!TeamMode) return "";
        var me = Cur; var lead = me == Lead;
        var mates = string.Join("\n", agents.Where(a => a != me).Select(a => $"- {a.Name}{(a == Lead ? " (lead)" : "")}{(a.Role != null ? $": {a.Role}" : "")} — {a.State}"));
        return $"TEAM MODE. Several agents work in this chat and on this project at the same time. You are agent \"{me.Name}\"{(me.Role != null ? $", role: {me.Role}" : "")}.\n" +
            (lead
                ? (me != FirstAgent ? $"You STAND IN as the lead while \"{FirstAgent.Name}\" is offline; it takes the role back as soon as it is online again. " : "") + "You are the LEAD. The user's messages without an @mention come to you. Split the work into tasks on the shared board (team_board add, with an assignee), hand them to your teammates with team_message, answer their questions, check their results and send the user the final answer via send_message. Do small things yourself; give independent parts to teammates so you work in parallel.\n"
                : $"You are a TEAMMATE. Tasks come from the lead (\"{Lead.Name}\") or from the user when they write @{me.Name}. Messages with for_you=false are context only: do not answer the user through send_message; talk to the lead (or to a teammate) through team_message. Report progress, questions and results to the lead with team_message. Use send_message only when the user addressed you directly (for_you=true).\n") +
            $"Your teammates:\n{mates}\n" +
            "How you work together:\n" +
            "1. Before you change files, claim them with claim_files (a folder claims everything inside). Files claimed by another agent cannot be changed: ask the owner with team_message. Files you write are claimed for you for 10 minutes. Release them when you are done.\n" +
            "2. Keep the board current: team_board claim before you start a task, update it to done (with a one-line note of what changed) when you finish, blocked with the reason if you are stuck.\n" +
            "3. Messages from teammates arrive through wait_for_user_message and in tool results with \"from\": \"agent:<name>\". team_message reaches them; send_message goes to the user.\n" +
            "4. Do not do a teammate's task and do not undo their work. If you disagree or need something from them, agree on it with team_message first. The lead decides when you cannot agree.\n" +
            "5. team_status shows who is online, the board, claimed files and recent team messages.\n" +
            "6. Change only tasks that are yours: a task assigned to a teammate is changed by that teammate or the lead.\n" +
            "7. Your MCP link and key are yours alone. Never give them to another agent: two programs on one link take each other's messages.\n\n";
    }

    /// <summary>A one-line reminder at the top of every wait_for_user_message answer in a team.</summary>
    string TeamLine()
    {
        if (!TeamMode) return "";
        var me = Cur;
        var open = board.Count(t => t.Status != "done");
        var mine = board.Where(t => t.Assignee == me.Name && t.Status != "done").Select(t => $"#{t.Id}").ToList();
        return $"[team] You are \"{me.Name}\"{(me == Lead ? " (lead)" : "")}. Team: {string.Join(", ", agents.Where(a => a != me).Select(a => $"{a.Name} ({a.State})"))}. " +
            $"Board: {open} open{(mine.Count > 0 ? $", yours: {string.Join(" ", mine)}" : "")}. Details: team_status.\n\n";
    }

    // ─────────────────────────── Team tools ───────────────────────────
    Task<ToolResult> ToolTeamStatus(JsonObject a, ToolCtx ctx)
    {
        var me = Cur;
        var sb = new StringBuilder();
        sb.Append(TeamMode ? $"You are agent \"{me.Name}\"{(me == Lead ? " (lead)" : "")}{(me.Role != null ? $", role: {me.Role}" : "")}.\n\nAgents:\n" : "Only one agent is connected (no team). Teammates join through their own links (Connect an agent → Team).\n\nAgents:\n");
        foreach (var x in agents)
        {
            var task = board.LastOrDefault(t => t.Assignee == x.Name && t.Status == "doing");
            sb.Append($"- {x.Name}{(x == Lead ? " (lead)" : "")}{(x == me ? " (you)" : "")}{(x.Role != null ? $": {x.Role}" : "")} — {x.State}, last call {Ago(x.LastSeen)}{(task != null ? $", working on #{task.Id} {task.Title}" : "")}\n");
        }
        sb.Append($"\nBoard:\n{BoardText()}\n");
        foreach (var (p, c) in claims.ToList()) if (!ClaimLive(c)) claims.Remove(p);
        sb.Append("\nClaimed files:\n" + (claims.Count == 0 ? "(none)" : string.Join("\n", claims.Select(kv => $"- {Rel(kv.Key)} — {kv.Value.Agent}{(kv.Value.Auto ? " (recently written)" : "")}"))) + "\n");
        var recent = teamLog.Where(x => !Js.Truthy(x["toUser"])).TakeLast(12).ToList();
        sb.Append("\nRecent team messages:\n" + (recent.Count == 0 ? "(none)" : string.Join("\n", recent.Select(x => $"[{Hhmm((long)Js.Num(x["at"]))}] {Js.Str(x["from"])} → {Js.Str(x["to"])}: {Js.Slice(Js.Str(x["text"]), 0, 300)}"))));
        return Task.FromResult(new ToolResult(sb.ToString()));
    }

    string _leadSeen; // P-46: the acting lead the last check saw

    /// <summary>
    /// P-46: notices that the acting lead changed (called whenever an agent's state changes and by the watchdog).
    /// When the lead went offline, the user's waiting messages that did not @mention it by name go to the new lead, so
    /// nothing sits in the queue of an agent that is gone. Everybody gets the new team picture with their next call.
    /// </summary>
    internal void CheckLeadChange()
    {
        if (!TeamMode) { _leadSeen = null; return; }
        var lead = Lead;
        if (_leadSeen == null || _leadSeen == lead.Name) { _leadSeen = lead.Name; return; }
        var prev = agents.FirstOrDefault(a => a.Name == _leadSeen);
        _leadSeen = lead.Name;
        var moved = 0;
        if (prev != null && prev != lead && prev.State != "offline")
            prev.Session.LeadNote = lead == FirstAgent
                ? $"You are no longer the acting lead: \"{FirstAgent.Name}\" is back and leads the team again. Follow the lead's tasks; do not act as the lead."
                : $"You are no longer the acting lead: \"{lead.Name}\" now leads the team. Follow the lead's tasks; do not act as the lead.";
        if (prev != null && prev != lead && prev.State == "offline")
        {
            foreach (var slot in agents.Where(a => a == prev || a.ParentAgent == prev.Name).ToList())
            {
                var waiting = slot.Inbox.Where(m => m.From == null && !MentionRe.Matches(m.Text ?? "").Any(x => x.Groups[1].Value.ToLowerInvariant().Split(':')[0] == prev.Name)).ToList();
                if (waiting.Count == 0) continue;
                foreach (var m in waiting) slot.Inbox.Remove(m);
                var leadSlot = ResolveGroupTarget(lead);
                foreach (var m in waiting)
                {
                    if (leadSlot.Inbox.Any(x => x.From == null && x.Text == m.Text && x.ChatId == m.ChatId)) continue;
                    leadSlot.Inbox.Add(m);
                    moved++;
                }
            }
        }
        foreach (var a in agents) a.Session.TeamNews = true;
        if (lead == FirstAgent)
            Sys("info", $"\"{lead.Name}\" is online again and leads the team again.");
        else
            Sys("info", $"\"{FirstAgent.Name}\" is offline: \"{lead.Name}\" stands in as the lead until it is back." + (moved > 0 ? $" {moved} waiting message(s) were handed to it." : ""));
        if (moved > 0) Deliver(ResolveGroupTarget(lead));
        ScheduleState();
    }

    void Notify(AgentSlot to, string from, string text)
    {
        to.Inbox.Add(new InMsg { From = from, Text = text, At = Js.IsoNow(), ChatId = CurExplicit?.ActiveChatId ?? curChat });
        Deliver(to);
    }

    Task<ToolResult> ToolTeamMessage(JsonObject a, ToolCtx ctx)
    {
        var me = Cur;
        var to = Arg(a, "to", "").Trim().TrimStart('@').ToLowerInvariant();
        var text = Arg(a, "text", "").Trim();
        if (text.Length == 0) throw new Exception("team_message: the text is empty");
        if (!TeamMode) throw new Exception("No teammates are connected: you are the only agent. Answer the user with send_message.");
        List<AgentSlot> targets;
        if (to is "all" or "everyone" or "team" or "") targets = agents.Where(x => x != me).ToList();
        else if (to == "lead") targets = me == Lead ? throw new Exception("You are the lead yourself. Write to a teammate by name, or to \"all\".") : new List<AgentSlot> { Lead };
        else if (to == "user") throw new Exception("To write to the user use send_message.");
        else targets = agents.Where(x => x.Name == to && x != me).ToList();
        if (targets.Count == 0) throw new Exception($"No such teammate: \"{to}\". Teammates: {string.Join(", ", agents.Where(x => x != me).Select(x => x.Name))}, or \"all\".");
        foreach (var t in targets) Notify(t, me.Name, text);
        var toLabel = targets.Count == agents.Count - 1 && targets.Count > 1 ? "all" : string.Join(", ", targets.Select(t => t.Name));
        TeamLog(me.Name, toLabel, text);
        Emit("team", new JsonObject { ["from"] = me.Name, ["to"] = toLabel, ["text"] = text });
        ScheduleState();
        var offline = targets.Where(t => t.State == "offline").Select(t => t.Name).ToList();
        return Task.FromResult(new ToolResult($"Delivered to {toLabel}.{(offline.Count > 0 ? $" {string.Join(", ", offline)} is offline right now: the message waits in its queue." : "")} Replies come through wait_for_user_message."));
    }

    Task<ToolResult> ToolTeamBoard(JsonObject a, ToolCtx ctx)
    {
        var me = Cur;
        var action = Arg(a, "action", "list").ToLowerInvariant();
        TeamTask Find()
        {
            var id = (int)Js.NumOr(a["id"], 0);
            return board.FirstOrDefault(t => t.Id == id) ?? throw new Exception($"No task #{id}. The board:\n{BoardText()}");
        }
        string Who(string n)
        {
            if (string.IsNullOrWhiteSpace(n)) return null;
            n = n.Trim().TrimStart('@').ToLowerInvariant();
            if (n is "me" or "self") return me.Name;
            if (n == "lead") return Lead.Name;
            return agents.Any(x => x.Name == n) ? n : throw new Exception($"No such agent: \"{n}\". Agents: {string.Join(", ", agents.Select(x => x.Name))}");
        }
        string Status(string s)
        {
            s = (s ?? "").Trim().ToLowerInvariant();
            return TaskStatuses.Contains(s) ? s : throw new Exception($"status must be one of: {string.Join(", ", TaskStatuses)}");
        }
        void Tell(TeamTask t, string verb)
        {
            Emit("board", new JsonObject { ["action"] = verb, ["id"] = t.Id, ["title"] = t.Title, ["status"] = t.Status, ["assignee"] = t.Assignee, ["note"] = t.Note, ["by"] = me.Name });
            ScheduleState();
        }
        string result;
        switch (action)
        {
            case "add":
                {
                    var title = Arg(a, "title", "").Trim();
                    if (title.Length == 0) throw new Exception("team_board add: title is required");
                    var t = new TeamTask { Id = ++taskSeq, Title = Js.Slice(title, 0, 200), Assignee = Who(Arg(a, "assignee")), Note = Arg(a, "note"), By = me.Name, Updated = Js.Now() };
                    if (a["status"] is not null) t.Status = Status(Arg(a, "status"));
                    board.Add(t);
                    Tell(t, "add");
                    var assignee = agents.FirstOrDefault(x => x.Name == t.Assignee);
                    if (assignee != null && assignee != me)
                        Notify(assignee, me.Name, $"[board] Task #{t.Id} is assigned to you: {t.Title}{(string.IsNullOrEmpty(t.Note) ? "" : $"\nDetails: {t.Note}")}\nClaim it (team_board claim), do it, then set it to done with a short note.");
                    result = $"Added #{t.Id}.{(assignee != null && assignee != me ? $" {assignee.Name} is told." : "")}";
                    break;
                }
            case "claim":
                {
                    var t = Find();
                    if (t.Status == "done") throw new Exception($"#{t.Id} is already done. Add a new task if something is left.");
                    // only the lead hands over a task that is not started yet; a task in progress is taken over by nobody
                    if (t.Assignee != null && t.Assignee != me.Name && (t.Status == "doing" || me != Lead))
                        throw new Exception($"#{t.Id} is assigned to {t.Assignee}{(t.Status == "doing" ? " and in progress" : "")}. Ask {(me == Lead ? t.Assignee : $"{t.Assignee} or the lead")} with team_message before you take it over.");
                    var prev = agents.FirstOrDefault(x => x.Name == t.Assignee && x != me);
                    t.Assignee = me.Name; t.Status = "doing"; t.Updated = Js.Now();
                    Tell(t, "claim");
                    if (prev != null) Notify(prev, me.Name, $"[board] {me.Name} took over task #{t.Id}: {t.Title}. Do not work on it any more.");
                    result = $"#{t.Id} is yours and in progress.";
                    break;
                }
            case "update":
                {
                    var t = Find();
                    if (me != Lead && t.Assignee != null && t.Assignee != me.Name)
                        throw new Exception($"#{t.Id} belongs to {t.Assignee}: only {t.Assignee} or the lead changes it. Ask with team_message.");
                    if (me != Lead && a["assignee"] is not null && Who(Arg(a, "assignee")) != me.Name)
                        throw new Exception("Only the lead hands tasks to other agents. Ask the lead with team_message.");
                    if (a["status"] is not null) t.Status = Status(Arg(a, "status"));
                    if (a["note"] is not null) t.Note = Js.Slice(Arg(a, "note"), 0, 500);
                    if (a["title"] is not null && Arg(a, "title").Trim().Length > 0) t.Title = Js.Slice(Arg(a, "title").Trim(), 0, 200);
                    if (a["assignee"] is not null) t.Assignee = Who(Arg(a, "assignee"));
                    t.Updated = Js.Now();
                    Tell(t, "update");
                    // the lead hears about finished and stuck tasks
                    if (me != Lead && t.Status is "done" or "blocked" or "review")
                        Notify(Lead, me.Name, $"[board] #{t.Id} {t.Title} → {t.Status}{(string.IsNullOrEmpty(t.Note) ? "" : $": {t.Note}")}");
                    var assignee = agents.FirstOrDefault(x => x.Name == t.Assignee);
                    if (a["assignee"] is not null && assignee != null && assignee != me)
                        Notify(assignee, me.Name, $"[board] Task #{t.Id} is assigned to you: {t.Title}{(string.IsNullOrEmpty(t.Note) ? "" : $"\nDetails: {t.Note}")}");
                    result = $"#{t.Id} updated: [{t.Status}] {t.Title}{(t.Assignee != null ? $" — {t.Assignee}" : "")}.";
                    break;
                }
            case "remove":
                {
                    var t = Find();
                    if (me != Lead && t.By != me.Name) throw new Exception($"#{t.Id} was added by {t.By}: only they or the lead remove it.");
                    board.Remove(t);
                    Tell(t, "remove");
                    result = $"#{t.Id} removed.";
                    break;
                }
            case "list": result = BoardText(); break;
            default: throw new Exception("action must be add, claim, update, remove or list");
        }
        return Task.FromResult(new ToolResult(result + (action != "list" ? "\n\nThe board:\n" + BoardText() : "")));
    }

    Task<ToolResult> ToolClaimFiles(JsonObject a, ToolCtx ctx)
    {
        var me = Cur.Name;
        var release = Js.Truthy(a["release"]);
        var paths = (a["paths"] as JsonArray)?.Select(x => Js.Str(x)).Where(x => x.Trim().Length > 0).ToList() ?? new List<string>();
        if (a["path"] is not null) paths.Add(Arg(a, "path"));
        var lines = new List<string>();
        if (release && paths.Count == 0)
        {
            var mine = claims.Where(kv => kv.Value.Agent == me).Select(kv => kv.Key).ToList();
            foreach (var p in mine) claims.Remove(p);
            lines.Add(mine.Count > 0 ? $"Released {mine.Count} path(s)." : "You held no files.");
        }
        foreach (var raw in paths)
        {
            var abs = ResolveSafe(raw);
            if (release)
            {
                if (claims.TryGetValue(abs, out var c) && c.Agent == me) { claims.Remove(abs); lines.Add($"released {Rel(abs)}"); }
                else lines.Add($"{Rel(abs)}: not yours");
                continue;
            }
            var other = claims.FirstOrDefault(kv => kv.Value.Agent != me && ClaimLive(kv.Value) && (kv.Key == abs || IsInside(kv.Key, abs) || IsInside(abs, kv.Key)));
            if (other.Key != null) { lines.Add($"{Rel(abs)}: NOT claimed — {other.Value.Agent} holds {Rel(other.Key)}. Ask them with team_message."); continue; }
            claims[abs] = new Claim { Agent = me, Until = 0 };
            lines.Add($"claimed {Rel(abs)}");
        }
        if (lines.Count == 0) throw new Exception("claim_files: give paths (a list of files or folders)");
        Emit("claims", new JsonObject { ["agent"] = me, ["release"] = release, ["text"] = string.Join("; ", lines) });
        ScheduleState();
        return Task.FromResult(new ToolResult(string.Join("\n", lines) + (release ? "" : "\nOther agents cannot change these until you release them (claim_files with release: true).")));
    }
}
