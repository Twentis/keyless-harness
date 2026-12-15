using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using KeylessHarness.Core;

namespace KeylessHarness;

/// <summary>An open /events stream of the web UI. Writes are queued so the loop never waits for a slow client.</summary>
public sealed class SseClient
{
    readonly Channel<string> _ch = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    public bool LanClient, RemoteClient;
    public void Write(string s) => _ch.Writer.TryWrite(s);
    public void End() => _ch.Writer.TryComplete();

    public async Task Pump(Stream body, CancellationToken ct)
    {
        try
        {
            await foreach (var s in _ch.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                var b = Js.Utf8.GetBytes(s);
                await body.WriteAsync(b, ct).ConfigureAwait(false);
                await body.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        catch { }
    }
}

public partial class App
{
    // ─────────────────────────── Events (console + web + log) ───────────────────────────
    public readonly List<JsonObject> history = new();
    public const int HISTORY_MAX = 2500;
    public readonly HashSet<SseClient> sseClients = new();
    long evSeq;
    public event Action<JsonObject> OnUiEvent;
    public event Action<List<JsonObject>> OnUiHistory;
    public event Action<JsonObject> OnUiState;
    public event Action OnFocusWindow;
    public event Action OnShutdown;
    public void RequestFocusWindow() => OnFocusWindow?.Invoke();

    static readonly AsyncLocal<string> _emitChatOverride = new();

    string ResolveEmitChatId(string type)
    {
        if (_emitChatOverride.Value is { Length: > 0 } forced && chats.Any(c => c.Id == forced)) return forced;
        if (type is "user" or "divider" or "connect" or "approval" or "approval_done") return curChat;
        if (CurExplicit is { IsApi: false, ActiveChatId: { Length: > 0 } cid } && chats.Any(c => c.Id == cid)) return cid;
        return curChat;
    }

    public JsonObject EmitToChat(string targetChatId, string type, JsonObject data = null)
    {
        var prev = _emitChatOverride.Value;
        _emitChatOverride.Value = targetChatId;
        try { return Emit(type, data); }
        finally { _emitChatOverride.Value = prev; }
    }

    /// <summary>Records an event: the originating chat history, the console, the session log and the web UI.</summary>
    public virtual JsonObject Emit(string type, JsonObject data = null)
    {
        var ev = data ?? new JsonObject();
        ev["type"] = type;
        // in a team, everything an agent does is labelled with its name
        if (CurExplicit is { } who && TeamMode && ev["agent"] is null && type != "user") ev["agent"] = who.Name;
        ev["eid"] = ++evSeq;
        ev["at"] = Js.Now();

        var targetChatId = ResolveEmitChatId(type);
        if (!string.IsNullOrEmpty(targetChatId) && targetChatId != curChat)
        {
            if (type == "agent_stream") return ev;
            var bg = chats.FirstOrDefault(x => x.Id == targetChatId);
            if (bg != null)
            {
                bg.Events.Add(ev);
                if (bg.Events.Count > HISTORY_MAX) bg.Events.RemoveRange(0, bg.Events.Count - HISTORY_MAX);
                bg.Updated = Js.Now();
                SaveChatsSoon();
                try { WriteLog(ev); } catch { }
                if (type is "agent" or "question")
                {
                    bg.Unread++;
                    ScheduleState();
                }
                return ev;
            }
        }

        // Transient live-streaming frames replace an in-flight bubble and are ignored on replay,
        // so keeping them out of history/chats.json prevents quadratic save bloat.
        if (type == "agent_stream")
        {
            Broadcast("message", ev);
            try { OnUiEvent?.Invoke((JsonObject)ev.DeepClone()); } catch { }
            return ev;
        }

        history.Add(ev);
        SaveChatsSoon();
        if (history.Count > HISTORY_MAX) history.RemoveRange(0, history.Count - HISTORY_MAX);
        try { RenderConsole(ev); } catch { }
        try { WriteLog(ev); } catch { }
        Broadcast("message", ev);
        try { OnUiEvent?.Invoke((JsonObject)ev.DeepClone()); } catch { }
        return ev;
    }

    public JsonObject Sys(string level, string text) => Emit("system", new JsonObject { ["level"] = level, ["text"] = text });

    public void Broadcast(string ev, JsonNode data) => BroadcastRaw(ev, () => Js.Stringify(data), remote => Js.Stringify(ForClient(ev, data, true, remote)), ev == "message" && Js.Str(Js.Get(data, "type")) == "connect");

    void BroadcastRaw(string ev, Func<string> full, Func<bool, string> lan, bool secret)
    {
        if (sseClients.Count == 0) return;
        string payload = null, lanPayload = null, remotePayload = null;
        foreach (var res in sseClients)
        {
            try
            {
                if (!res.LanClient) { res.Write(payload ??= $"event: {ev}\ndata: {full()}\n\n"); continue; }
                if (secret) continue; // carries the access key
                var safe = res.RemoteClient ? (remotePayload ??= lan(true)) : (lanPayload ??= lan(false));
                res.Write($"event: {ev}\ndata: {safe}\n\n");
            }
            catch { }
        }
    }

    public void BroadcastHistory()
    {
        BroadcastRaw("history", () => Js.ArrayJson(history), _ => Js.ArrayJson(history.Where(e => Js.Str(e["type"]) != "connect")), false);
        try { OnUiHistory?.Invoke(history.Select(e => (JsonObject)e.DeepClone()).ToList()); } catch { }
    }

    bool stateScheduled;
    public virtual void ScheduleState()
    {
        if (stateScheduled) return;
        stateScheduled = true;
        Loop.Post(() =>
        {
            stateScheduled = false;
            var snap = Snapshot();
            Broadcast("state", snap);
            try { OnUiState?.Invoke((JsonObject)snap.DeepClone()); } catch { }
        });
    }

    public JsonObject Snapshot() => new()
    {
        ["version"] = Version,
        ["app"] = args.Window == true,
        ["hasNgrokToken"] = !string.IsNullOrEmpty(args.NgrokToken),
        ["agentState"] = TeamState(),
        ["team"] = TeamSnapshot(),
        ["mode"] = MODE,
        ["queue"] = QueueCount(),
        ["approvals"] = Js.Arr(pendingApprovals.Select(a => (JsonNode)new JsonObject { ["aid"] = a.Aid, ["title"] = a.Title, ["details"] = a.Details })),
        ["oauthApprovals"] = OAuthApprovalsJson(),
        ["oauthClients"] = OAuthClientsJson(),
        ["jobs"] = Js.Arr(jobs.Values.Select(j => (JsonNode)new JsonObject { ["jid"] = j.Id, ["command"] = j.Command, ["running"] = j.Running, ["exitCode"] = j.ExitCode, ["startedAt"] = j.StartedAt })),
        ["session"] = new JsonObject { ["active"] = agents.Any(a => a.Session.Active), ["lost"] = agents.Any(a => a.Session.Lost), ["startedAt"] = FirstAgent.Session.StartedAt, ["disconnects"] = agents.Sum(a => a.Session.Disconnects), ["nudges"] = agents.Sum(a => a.Session.Nudges) },
        ["client"] = FirstAgent.ClientName,
        ["lastSeen"] = agents.Max(a => a.LastSeen),
        ["mcpUrl"] = PUBLIC_URL != null ? McpUrl(PUBLIC_URL) : McpUrl($"http://127.0.0.1:{args.Port}"),
        ["mcpBase"] = McpBase(CurrentBase()),
        ["bearer"] = TOKEN,
        ["agentLinks"] = AgentLinksJson(),
        ["tunnel"] = PUBLIC_URL != null,
        ["tunnelProvider"] = args.TunnelProvider,
        ["tunnelLabel"] = TunnelLabel,
        ["hasCloudflareToken"] = !string.IsNullOrEmpty(args.CloudflareToken),
        ["publicUrl"] = args.PublicUrl ?? "",
        ["root"] = ROOT,
        ["activeProjectId"] = activeProjectId,
        ["activeProject"] = ActiveProject?.ToJson(),
        ["defaultWorkspaceDir"] = DefaultWorkspaceDir(),
        ["projects"] = ProjectsSnapshot(),
        ["workflows"] = WorkflowsSnapshot(),
        ["instructionsMeta"] = InstructionsPayload(),
        ["recentChanges"] = Js.Arr(fileChanges.AsEnumerable().Reverse().Take(15).Select(c => { var o = c.ToJson(); o["rel"] = Rel(c.Path); return (JsonNode)o; })),
        ["allowAnywhere"] = args.AllowAnywhere, ["fullAccess"] = S.FullAccess,
        ["guard"] = args.Guard,
        ["logFile"] = LOG_FILE,
        ["settings"] = CurrentSettings(),
        ["customCss"] = ReadThemeCss(),
        ["systemAccent"] = ReadWindowsAccent(),
        ["chats"] = ChatList(),
        ["chat"] = curChat,
        ["model"] = currentModel,
        ["stopping"] = agents.Any(a => a.StopRequested),
        ["lan"] = args.Lan,
        ["lanUrls"] = Js.StrArr(LanUrls()),
        ["remoteAccess"] = args.Remote,
        ["remoteUrl"] = args.Remote && PUBLIC_URL != null ? PUBLIC_URL.TrimEnd('/') : "",
        ["devices"] = RemoteDevices().Count,
        ["modelGroups"] = ModelGroupsSnapshot(),
        ["update"] = UpdateSnapshot(),
        ["context"] = ContextSnapshot(),
        ["hostedAgents"] = HostedSnapshot(),
        ["questions"] = QuestionsSnapshot(),
        ["telemetry"] = TelemetrySnapshot(),
        ["handoff"] = HandoffSnapshot(Cur).ToJson(),
        ["themes"] = ThemesSnapshot(),
        ["activeUserTheme"] = ActiveUserThemeId(),
    };

    // ─────────────────────────── Session log ───────────────────────────
    public string LOG_FILE;
    StreamWriter logStream;

    void OpenLog()
    {
        if (!args.Log) return;
        try
        {
            var dir = Path.Combine(CONFIG_DIR, "logs");
            Directory.CreateDirectory(dir);
            LOG_FILE = Path.Combine(dir, Js.IsoNow().Replace(':', '-').Replace('T', '-')[..19] + ".md");
            logStream = new StreamWriter(new FileStream(LOG_FILE, FileMode.Append, FileAccess.Write, FileShare.Read), Js.Utf8) { AutoFlush = true };
            logStream.Write($"# keyless — session {DateTime.Now:G}\n\nWorking directory: `{ROOT}`\n\n");
        }
        catch { LOG_FILE = null; logStream = null; }
    }

    void WriteLog(JsonObject ev)
    {
        if (logStream == null) return;
        var s = EventMd(ev);
        if (s != null) logStream.Write(s + "\n");
    }

    /// <summary>One event as Markdown: used for the session log and for exporting a chat.</summary>
    public static string EventMd(JsonObject ev)
    {
        var t = Hhmm((long)Js.Num(ev["at"]));
        string Str(string k) => Js.Str(ev[k]);
        switch (Str("type"))
        {
            case "user":
                {
                    var files = ev["files"] as JsonArray;
                    return $"### 🧑 You · {t}\n\n{Str("text")}\n{(files is { Count: > 0 } ? "\n📎 " + string.Join(", ", files.Select(x => Js.Str(Js.Get(x, "name")))) + "\n" : "")}";
                }
            case "agent": return $"### ✦ Agent · {t}\n\n{Str("text")}\n";
            case "thought":
                {
                    var done = (int)Js.NumOr(ev["done"], 0);
                    var plan = ev["plan"] is JsonArray p && p.Count > 0 ? "\n" + string.Join("\n", p.Select((s, i) => $"> - [{(i < done ? "x" : " ")}] {Js.Str(s)}")) : "";
                    return $"> 💭 {Str("text").Replace("\n", "\n> ")}{plan}\n";
                }
            case "command": return "```\n$ " + Str("command") + "\n```";
            case "command_end": return $"_exit code {Str("exit")} · {Str("secs")} s_\n";
            case "file": return Str("action") != "read" ? $"- ✎ {Str("verb")} `{Str("path")}`\n" : null;
            case "system": return Str("level") != "info" ? $"> {(Str("level") == "success" ? "✓" : "⚠")} {Str("text")}\n" : null;
            case "approval_done": return $"_confirmation: {Str("result")}{(Js.Truthy(ev["reason"]) ? $" ({Str("reason")})" : "")}_\n";
        }
        return null;
    }
}
