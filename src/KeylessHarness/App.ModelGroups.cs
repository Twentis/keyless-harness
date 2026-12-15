using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;
using Microsoft.AspNetCore.Http;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── P-21: Multi-model MCP routing under one agent key ───────────────────────────
    // One Keyless agent has one MCP key (nca_…). When multi-model routing is enabled for that agent (or specific
    // model routes are configured), multiple neural networks / models can share the same MCP key without colliding:
    // each model gets its own AgentSlot ("<agent>:<model>") with its own inbox, waiter, session, state and rate budget.
    // Model selection arrives via:
    //   1. Path segment:  /mcp/<key>/<model>  (or /mcp/<model> with Authorization: Bearer <key>)
    //   2. Query string:  ?model=<model>
    //   3. HTTP header:   X-Keyless-Model: <model>  (or X-Model: <model>)
    //   4. MCP tool:      set_model(model="<model>") binds the active Mcp-Session-Id to that model sub-slot.

    static readonly Regex ModelTagRe = new(@"^[a-z0-9][a-z0-9._-]{0,47}$");
    static readonly AsyncLocal<string> _curMcpSid = new();
    public string CurMcpSessionId => _curMcpSid.Value;
    public void SetCurrentMcpSession(string sid) => _curMcpSid.Value = string.IsNullOrWhiteSpace(sid) ? null : sid.Trim();

    public static string NormalizeModelTag(string raw, out string error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = Uri.UnescapeDataString(raw).Trim().ToLowerInvariant();
        if (!ModelTagRe.IsMatch(s))
        {
            error = $"\"{raw}\": model name must be 1-48 characters (a-z, 0-9, '.', '-' or '_'), starting with a letter or digit";
            return null;
        }
        return s;
    }

    public static string FormatModelSlotName(string parentName, string modelTag) => $"{parentName}:{modelTag}";

    public IEnumerable<AgentSlot> ModelChildrenOf(string parentName) =>
        agents.Where(a => a.ParentAgent == parentName && !a.IsApi);

    public AgentSlot FindModelSlot(string parentName, string modelTag) =>
        agents.FirstOrDefault(a => a.ParentAgent == parentName && a.ModelTag == modelTag && !a.IsApi);

    AgentSlot EnsureModelSlot(AgentSlot parent, string modelTag, bool save = true)
    {
        var existing = FindModelSlot(parent.Name, modelTag);
        if (existing != null) return existing;
        var slot = new AgentSlot
        {
            Name = FormatModelSlotName(parent.Name, modelTag),
            ParentAgent = parent.Name,
            ModelTag = modelTag,
            Role = parent.Role,
            Color = AgentColors[agents.Count % AgentColors.Length],
            Key = null, // shares parent.Key; AgentByKey always resolves to the parent first
        };
        agents.Add(slot);
        if (string.IsNullOrEmpty(parent.ActiveModel)) parent.ActiveModel = modelTag;
        foreach (var a in agents) a.Session.TeamNews = true;
        if (save)
        {
            SaveModelGroupsConfig();
            Sys("success", $"Model \"{modelTag}\" connected under agent \"{parent.Name}\" (@{slot.Name})");
            ScheduleState();
        }
        return slot;
    }

    /// <summary>
    /// Resolves the effective AgentSlot for an incoming MCP request on <paramref name="parent"/>'s key.
    /// Returns (slot, null) on success, or (null, errorMessage) when a model tag is invalid or disallowed.
    /// </summary>
    public (AgentSlot slot, string error) ResolveModelSlot(AgentSlot parent, string requestedModel, string mcpSessionId)
    {
        if (parent == null) return (null, "Agent not found");

        string model = null;
        if (!string.IsNullOrWhiteSpace(requestedModel))
        {
            model = NormalizeModelTag(requestedModel, out var err);
            if (err != null) return (null, err);
        }
        else if (!string.IsNullOrEmpty(mcpSessionId) && parent.SessionModelMap.TryGetValue(mcpSessionId, out var bound))
        {
            model = bound;
        }

        if (string.IsNullOrEmpty(model)) return (parent, null);

        var existing = FindModelSlot(parent.Name, model);
        if (existing != null) return (existing, null);

        if (!parent.MultiModel)
            return (null, $"Multi-model routing is not enabled for agent \"{parent.Name}\". Enable it in Team / Model routing (POST /api/models/config) before connecting model \"{model}\" under the same MCP key.");

        var created = EnsureModelSlot(parent, model, save: true);
        return (created, null);
    }

    /// <summary>
    /// Handles MCP set_model(model=...) for P-21: when the current agent (or its parent) supports multi-model routing,
    /// binds the current Mcp-Session-Id to that model's sub-slot so subsequent calls route to it cleanly.
    /// </summary>
    public string HandleMcpSetModel(string rawModel)
    {
        var cur = Cur;
        var parent = cur.ParentAgent != null ? agents.FirstOrDefault(a => a.Name == cur.ParentAgent) : cur;
        if (parent != null && (parent.MultiModel || ModelChildrenOf(parent.Name).Any()))
        {
            var tag = NormalizeModelTag(rawModel, out var err);
            if (err != null) return $"Invalid model name: {err}";
            if (!string.IsNullOrEmpty(tag))
            {
                var slot = FindModelSlot(parent.Name, tag);
                if (slot == null && parent.MultiModel) slot = EnsureModelSlot(parent, tag, save: true);
                if (slot == null) return $"Model \"{tag}\" is not configured under agent \"{parent.Name}\".";
                var sid = CurMcpSessionId;
                if (!string.IsNullOrEmpty(sid)) parent.SessionModelMap[sid] = tag;
                SetCurrentAgent(slot);
                return $"Routed this MCP session to model \"{tag}\" under agent \"{parent.Name}\" (@{slot.Name}).";
            }
        }
        return $"Mode is {SetModel(rawModel, true)}; the model is chosen in your agent platform.";
    }

    /// <summary>Resolves messages targeted at a parent agent to its active model sub-slot when one is configured.</summary>
    AgentSlot ResolveGroupTarget(AgentSlot a)
    {
        if (a == null || a.ParentAgent != null) return a;
        var kids = ModelChildrenOf(a.Name).ToList();
        if (kids.Count == 0) return a;
        if (!string.IsNullOrEmpty(a.ActiveModel))
        {
            var act = kids.FirstOrDefault(k => k.ModelTag == a.ActiveModel);
            // P-49: an offline active model does not swallow the messages while another model or the plain link is online
            if (act != null && act.State != "offline") return act;
            if (act != null)
            {
                var other = kids.FirstOrDefault(k => k != act && k.State != "offline");
                if (other != null) return other;
                return a.State != "offline" ? a : act; // nobody else is there: it waits for the active model
            }
        }
        // Prefer an online model sub-slot if the parent itself is offline; otherwise keep parent.
        if (a.State == "offline")
        {
            var online = kids.FirstOrDefault(k => k.State != "offline");
            if (online != null) return online;
        }
        return a;
    }

    void LoadModelGroups()
    {
        if (ReadConfig()["modelGroups"] is not JsonArray arr) return;
        foreach (var item in arr.OfType<JsonObject>())
        {
            var parentName = Js.Str(item["agent"]).Trim().ToLowerInvariant();
            var parent = agents.FirstOrDefault(a => a.Name == parentName && !a.IsApi && a.ParentAgent == null);
            if (parent == null) continue;
            parent.MultiModel = Js.Truthy(item["multiModel"]);
            var active = NormalizeModelTag(Js.StrOrNull(item["activeModel"]), out _);
            if (item["models"] is JsonArray ms)
            {
                foreach (var mNode in ms)
                {
                    var tag = NormalizeModelTag(Js.Str(mNode), out _);
                    if (!string.IsNullOrEmpty(tag)) EnsureModelSlot(parent, tag, save: false);
                }
            }
            if (!string.IsNullOrEmpty(active) && FindModelSlot(parent.Name, active) != null)
                parent.ActiveModel = active;
        }
    }

    void SaveModelGroupsConfig()
    {
        var arr = new JsonArray();
        foreach (var parent in agents.Where(a => !a.IsApi && a.ParentAgent == null))
        {
            var kids = ModelChildrenOf(parent.Name).Select(k => k.ModelTag).Where(m => !string.IsNullOrEmpty(m)).Distinct().ToList();
            if (!parent.MultiModel && kids.Count == 0) continue;
            arr.Add(new JsonObject
            {
                ["agent"] = parent.Name,
                ["multiModel"] = parent.MultiModel,
                ["activeModel"] = parent.ActiveModel,
                ["models"] = Js.StrArr(kids),
            });
        }
        WriteConfig(new JsonObject { ["modelGroups"] = arr });
    }

    public JsonArray ModelGroupsSnapshot()
    {
        var arr = new JsonArray();
        var mcpBase = McpBase(CurrentBase());
        foreach (var parent in agents.Where(a => !a.IsApi && a.ParentAgent == null))
        {
            var kids = ModelChildrenOf(parent.Name).ToList();
            if (!parent.MultiModel && kids.Count == 0) continue;
            arr.Add(new JsonObject
            {
                ["agent"] = parent.Name,
                ["multiModel"] = parent.MultiModel,
                ["activeModel"] = parent.ActiveModel,
                ["models"] = Js.Arr(kids.Select(k => (JsonNode)new JsonObject
                {
                    ["model"] = k.ModelTag,
                    ["slot"] = k.Name,
                    ["state"] = k.State,
                    ["client"] = k.ClientName,
                    ["lastSeen"] = k.LastSeen,
                    ["queue"] = k.Inbox.Count(m => !m.Reset && m.Text != STOP),
                    ["url"] = parent.Key != null ? $"{mcpBase}/{parent.Key}/{k.ModelTag}" : null,
                })),
            });
        }
        return arr;
    }

    public (bool ok, string error) ConfigureModelGroup(JsonObject body)
    {
        var agentName = Js.Str(body["agent"]).Trim().ToLowerInvariant();
        var parent = string.IsNullOrEmpty(agentName)
            ? Lead
            : agents.FirstOrDefault(a => a.Name == agentName && !a.IsApi && a.ParentAgent == null);
        if (parent == null) return (false, $"No agent \"{agentName}\"");

        if (Js.IsBool(body["multiModel"])) parent.MultiModel = Js.Truthy(body["multiModel"]);

        if (body["models"] is JsonArray rawModels)
        {
            var wanted = new List<string>();
            foreach (var x in rawModels)
            {
                var raw = Js.Str(x).Trim();
                if (raw.Length == 0) continue;
                var tag = NormalizeModelTag(raw, out var err);
                if (err != null) return (false, err);
                if (!wanted.Contains(tag)) wanted.Add(tag);
            }
            // Remove model sub-slots not in the wanted list
            foreach (var old in ModelChildrenOf(parent.Name).Where(k => !wanted.Contains(k.ModelTag)).ToList())
            {
                agents.Remove(old);
                Kick(old);
            }
            foreach (var tag in wanted) EnsureModelSlot(parent, tag, save: false);
            if (parent.ActiveModel != null && !wanted.Contains(parent.ActiveModel))
                parent.ActiveModel = wanted.FirstOrDefault();
        }

        if (body.ContainsKey("activeModel"))
        {
            var rawAct = Js.StrOrNull(body["activeModel"]);
            if (string.IsNullOrWhiteSpace(rawAct)) parent.ActiveModel = null;
            else
            {
                var tag = NormalizeModelTag(rawAct, out var err);
                if (err != null) return (false, err);
                if (FindModelSlot(parent.Name, tag) == null)
                {
                    if (!parent.MultiModel) return (false, $"Model \"{tag}\" is not configured under \"{parent.Name}\"");
                    EnsureModelSlot(parent, tag, save: false);
                }
                parent.ActiveModel = tag;
            }
        }

        SaveModelGroupsConfig();
        ScheduleState();
        return (true, null);
    }

    public (bool ok, string error) SelectActiveModel(string agentName, string rawModel)
    {
        var n = (agentName ?? "").Trim().ToLowerInvariant();
        var parent = string.IsNullOrEmpty(n) ? FirstAgent : agents.FirstOrDefault(a => a.Name == n && !a.IsApi && a.ParentAgent == null);
        if (parent == null) return (false, $"No agent \"{agentName}\"");
        if (string.IsNullOrWhiteSpace(rawModel))
        {
            parent.ActiveModel = null;
            SaveModelGroupsConfig();
            ScheduleState();
            return (true, null);
        }
        var tag = NormalizeModelTag(rawModel, out var err);
        if (err != null) return (false, err);
        if (FindModelSlot(parent.Name, tag) == null) return (false, $"No model \"{tag}\" under agent \"{parent.Name}\"");
        parent.ActiveModel = tag;
        SaveModelGroupsConfig();
        ScheduleState();
        return (true, null);
    }

    public (bool ok, string error) RemoveModelSlot(string agentName, string rawModel)
    {
        var n = (agentName ?? "").Trim().ToLowerInvariant();
        var parent = agents.FirstOrDefault(a => a.Name == n && !a.IsApi && a.ParentAgent == null);
        if (parent == null) return (false, $"No agent \"{agentName}\"");
        var tag = NormalizeModelTag(rawModel, out var err);
        if (err != null) return (false, err);
        var slot = FindModelSlot(parent.Name, tag);
        if (slot == null) return (false, $"No model \"{tag}\" under agent \"{parent.Name}\"");
        agents.Remove(slot);
        Kick(slot);
        foreach (var k in parent.SessionModelMap.Where(kv => kv.Value == tag).Select(kv => kv.Key).ToList())
            parent.SessionModelMap.Remove(k);
        if (parent.ActiveModel == tag) // P-49: an online model takes over first
            parent.ActiveModel = (ModelChildrenOf(parent.Name).FirstOrDefault(k => k.State != "offline") ?? ModelChildrenOf(parent.Name).FirstOrDefault())?.ModelTag;
        foreach (var a in agents) a.Session.TeamNews = true;
        SaveModelGroupsConfig();
        ScheduleState();
        return (true, null);
    }

    internal async Task HandleModelsApi(HttpContext ctx, string method, string sub, JsonObject body, bool lan)
    {
        if (lan)
        {
            await SendJson(ctx, 403, new JsonObject { ["ok"] = false, ["error"] = "Model routing is only available on the computer running Keyless Harness" });
            return;
        }
        method = (method ?? "").ToUpperInvariant();
        var route = (sub ?? "").Trim();
        if (route.StartsWith("/api/models", StringComparison.Ordinal)) route = route["/api/models".Length..];
        route = route.Trim('/');

        if (method == "GET" && route.Length == 0)
        {
            await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["modelGroups"] = ModelGroupsSnapshot() });
            return;
        }
        if (!OriginOk(ctx))
        {
            await SendJson(ctx, 403, new JsonObject { ["ok"] = false, ["error"] = "Forbidden origin" });
            return;
        }
        if (method == "POST" && route == "config")
        {
            var (ok, err) = ConfigureModelGroup(body ?? new JsonObject());
            await SendJson(ctx, ok ? 200 : 400, ok
                ? new JsonObject { ["ok"] = true, ["modelGroups"] = ModelGroupsSnapshot() }
                : new JsonObject { ["ok"] = false, ["error"] = err });
            return;
        }
        if (method == "POST" && route == "select")
        {
            var (ok, err) = SelectActiveModel(Js.Str(body?["agent"]), Js.Str(body?["model"]));
            await SendJson(ctx, ok ? 200 : 400, ok
                ? new JsonObject { ["ok"] = true, ["modelGroups"] = ModelGroupsSnapshot() }
                : new JsonObject { ["ok"] = false, ["error"] = err });
            return;
        }
        var parts = route.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (method == "DELETE" && parts.Length == 2)
        {
            var (ok, err) = RemoveModelSlot(Uri.UnescapeDataString(parts[0]), Uri.UnescapeDataString(parts[1]));
            await SendJson(ctx, ok ? 200 : 404, ok
                ? new JsonObject { ["ok"] = true, ["modelGroups"] = ModelGroupsSnapshot() }
                : new JsonObject { ["ok"] = false, ["error"] = err });
            return;
        }
        await SendJson(ctx, 404, new JsonObject { ["ok"] = false, ["error"] = "Not found" });
    }
}
