using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using KeylessHarness.Core;

namespace KeylessHarness;

/// <summary>
/// The REST API for your own programs: /api/v1/… with an API key (Authorization: Bearer nck_… or X-API-Key).
/// Scripts and services can send messages to the agent, read the chat and the events (long-poll or SSE),
/// call the same tools the agent has (files, commands, the web) and answer confirmations.
/// Keys are created in the window (API) and stored only as a SHA-256 hash. A key works on this PC; over the internet
/// (the ngrok tunnel) only when that is allowed for it. "read" keys can only look.
/// </summary>
public partial class App
{
    public sealed class ApiKey
    {
        public string Id, Name, Prefix, Hash, Scope = "full";
        public bool Internet;
        public long Created, LastUsed;
        public AgentSlot Slot;               // how the key appears when it calls tools (labels, file claims)
        public readonly List<long> Calls = new();
    }

    public readonly List<ApiKey> apiKeys = new();
    const string API_PREFIX = "/api/v1";
    const int API_RATE_PER_MIN = 300;

    /// <summary>Tools that only make sense inside an agent's listen loop, or that talk to the user as the agent.</summary>
    static readonly HashSet<string> API_DENIED = new() { "wait_for_user_message", "send_message", "ask_user", "log_thought", "log_search", "set_model", "get_instructions", "use_skill", "team_status", "team_message", "team_board", "claim_files", "show_html", "search_tools", "execute_code" };
    /// <summary>What a read-only key may call.</summary>
    static readonly HashSet<string> API_READ = new() { "read_file", "list_dir", "search_files", "find_files", "job_status", "memory_read", "system_info", "list_changes", "get_git_status", "view_image" };

    static string Sha256Hex(string s) => Convert.ToHexString(SHA256.HashData(Js.Utf8.GetBytes(s))).ToLowerInvariant();

    void LoadApiKeys()
    {
        apiKeys.Clear();
        if (ReadConfig()["apiKeys"] is not JsonArray list) return;
        foreach (var k in list)
        {
            var hash = Js.Str(Js.Get(k, "hash"));
            if (hash.Length != 64) continue;
            apiKeys.Add(new ApiKey
            {
                Id = Js.Str(Js.Get(k, "id")), Name = Js.Str(Js.Get(k, "name"), "key"), Prefix = Js.Str(Js.Get(k, "prefix")), Hash = hash,
                Scope = Js.Str(Js.Get(k, "scope")) == "read" ? "read" : "full", Internet = Js.Truthy(Js.Get(k, "internet")),
                Created = (long)Js.NumOr(Js.Get(k, "created"), 0), LastUsed = (long)Js.NumOr(Js.Get(k, "lastUsed"), 0),
            });
        }
    }

    void SaveApiKeys() => WriteConfig(new JsonObject
    {
        ["apiKeys"] = Js.Arr(apiKeys.Select(k => (JsonNode)new JsonObject
        {
            ["id"] = k.Id, ["name"] = k.Name, ["prefix"] = k.Prefix, ["hash"] = k.Hash, ["scope"] = k.Scope,
            ["internet"] = k.Internet, ["created"] = k.Created, ["lastUsed"] = k.LastUsed,
        })),
    });

    /// <summary>The keys as the window shows them (never the key itself).</summary>
    public JsonArray ApiKeyList() => Js.Arr(apiKeys.Select(k => (JsonNode)new JsonObject
    {
        ["id"] = k.Id, ["name"] = k.Name, ["prefix"] = k.Prefix, ["scope"] = k.Scope, ["internet"] = k.Internet, ["created"] = k.Created, ["lastUsed"] = k.LastUsed,
    }));

    /// <summary>Creates a key and returns it. This is the only time the full key exists outside the caller's program.</summary>
    public (string key, string error) CreateApiKey(string name, string scope, bool internet)
    {
        name = Regex.Replace((name ?? "").Trim(), @"\s+", " ");
        if (name.Length == 0) name = "key " + (apiKeys.Count + 1);
        if (name.Length > 40) name = name[..40];
        if (apiKeys.Count >= 50) return (null, "Up to 50 keys");
        var secret = "nck_" + Js.RandomB64Url(32);
        var k = new ApiKey
        {
            Id = Js.RandomB64Url(6), Name = name, Prefix = secret[..10], Hash = Sha256Hex(secret),
            Scope = scope == "read" ? "read" : "full", Internet = internet, Created = Js.Now(),
        };
        apiKeys.Add(k);
        SaveApiKeys();
        Sys("success", $"API key \"{name}\" created ({(k.Scope == "read" ? "read only" : "full access")}{(internet ? ", also over the internet" : ", this PC only")})");
        return (secret, null);
    }

    public bool RevokeApiKey(string id)
    {
        var k = apiKeys.FirstOrDefault(x => x.Id == id);
        if (k == null) return false;
        apiKeys.Remove(k);
        SaveApiKeys();
        Sys("success", $"API key \"{k.Name}\" revoked");
        return true;
    }

    ApiKey ApiKeyOf(HttpContext ctx)
    {
        var raw = H(ctx, "x-api-key");
        if (string.IsNullOrEmpty(raw)) raw = Regex.Replace(H(ctx, "authorization") ?? "", @"^Bearer\s+", "", RegexOptions.IgnoreCase);
        if (string.IsNullOrEmpty(raw) || !raw.StartsWith("nck_")) return null;
        var h = Sha256Hex(raw.Trim());
        return apiKeys.FirstOrDefault(k => Js.SafeEqual(k.Hash, h));
    }

    static JsonObject ApiErr(string msg) => new() { ["ok"] = false, ["error"] = msg };

    AgentSlot ApiSlot(ApiKey k) => k.Slot ??= new AgentSlot { Name = "api-" + Regex.Replace(k.Name.ToLowerInvariant(), @"[^a-z0-9_-]+", "-").Trim('-'), IsApi = true, Color = "#9E9E9E" };

    /// <summary>Events that are not handed to programs: they carry the agent's access key.</summary>
    static bool ApiVisible(JsonObject ev) => Js.Str(ev["type"]) != "connect";

    // ─────────────────────────── /api/v1 ───────────────────────────
    async Task HandleApi(HttpContext ctx, string path)
    {
        var method = ctx.Request.Method;
        var key = ApiKeyOf(ctx);
        if (key == null) { await SendJson(ctx, 401, ApiErr("A valid API key is required: Authorization: Bearer nck_… (create one in the keyless window → API)")); return; }
        // this PC always; over the internet only through our own tunnel, and only when the key allows it
        var local = IsLocalRequest(ctx);
        if (!local && !(key.Internet && IsTunnelRequest(ctx))) { await SendJson(ctx, 403, ApiErr("This key works only on this PC. Allow it over the internet in the keyless window → API.")); return; }
        var now = Js.Now();
        key.Calls.RemoveAll(t => now - t > 60_000);
        if (key.Calls.Count >= API_RATE_PER_MIN) { await SendJson(ctx, 429, ApiErr($"Too many requests: {API_RATE_PER_MIN} per minute per key"), Hd(("Retry-After", "10"))); return; }
        key.Calls.Add(now);
        if (now - key.LastUsed > 60_000) { key.LastUsed = now; SaveApiKeys(); }
        SetCurrentAgent(ApiSlot(key)); // tools called through the API act (and are labelled) as this key

        var sub = path.Length > API_PREFIX.Length ? path[API_PREFIX.Length..].TrimEnd('/') : "";
        string Q(string k) => ctx.Request.Query.TryGetValue(k, out var v) ? v.ToString() : null;
        var full = key.Scope == "full";
        async Task<JsonObject> Body()
        {
            var t = await ReadBody(ctx, 20 * 1024 * 1024);
            if (t.Trim().Length == 0) return new JsonObject();
            return Js.Parse(t) as JsonObject ?? throw new Exception("The body must be a JSON object");
        }
        async Task<bool> NeedFull()
        {
            if (full) return true;
            await SendJson(ctx, 403, ApiErr("This key is read only"));
            return false;
        }

        try
        {
            switch (method, sub)
            {
                case ("GET", ""):
                    await SendJson(ctx, 200, ApiIndex(key));
                    return;
                case ("GET", "/status"):
                    {
                        var s = Snapshot();
                        await SendJson(ctx, 200, new JsonObject
                        {
                            ["ok"] = true, ["version"] = Version, ["agentState"] = s["agentState"]?.DeepClone(), ["queue"] = s["queue"]?.DeepClone(),
                            ["root"] = ROOT, ["mode"] = MODE, ["fullAccess"] = S.FullAccess, ["chat"] = new JsonObject { ["id"] = curChat, ["title"] = ChatCur()?.Title },
                            ["approvals"] = s["approvals"]?.DeepClone(), ["jobs"] = s["jobs"]?.DeepClone(), ["team"] = s["team"]?.DeepClone(),
                            ["key"] = new JsonObject { ["name"] = key.Name, ["scope"] = key.Scope },
                        });
                        return;
                    }
                case ("GET", "/messages"):
                    {
                        var limit = (int)Math.Clamp(Js.NumOr(Js.NumOfString(Q("limit") ?? "50"), 50), 1, 500);
                        var list = history.Where(e => Js.Str(e["type"]) is "user" or "agent" or "team" or "question").TakeLast(limit).Select(e => e.DeepClone());
                        await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["messages"] = Js.Arr(list) });
                        return;
                    }
                case ("POST", "/messages"):
                    {
                        if (!await NeedFull()) return;
                        var b = await Body();
                        var text = Js.Str(b["text"]).Trim();
                        if (text.Length == 0) { await SendJson(ctx, 400, ApiErr("text is required")); return; }
                        var to = Js.Str(b["to"]).Trim().TrimStart('@');
                        if (to.Length > 0 && !Regex.IsMatch(text, @"(?<![\w@])@[A-Za-z0-9_-]+")) text = "@" + to + " " + text;
                        var targets = RouteUserMessage(text);
                        PushUserMessage(text, "api:" + key.Name);
                        var last = history.LastOrDefault();
                        await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["to"] = Js.StrArr(targets.Select(t => t.Name)), ["eid"] = last?["eid"]?.DeepClone() });
                        return;
                    }
                case ("GET", "/events"):
                    {
                        var since = (long)Js.NumOr(Js.NumOfString(Q("since") ?? "0"), 0);
                        var wait = (int)Math.Clamp(Js.NumOr(Js.NumOfString(Q("wait") ?? "0"), 0), 0, 60);
                        var types = (Q("types") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
                        bool Want(JsonObject e) => ApiVisible(e) && (long)Js.NumOr(e["eid"], 0) > since && (types.Count == 0 || types.Contains(Js.Str(e["type"])));
                        var got = history.Where(Want).ToList();
                        if (got.Count == 0 && wait > 0)
                        {
                            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                            Action<JsonObject> on = e => { if (Want(e)) tcs.TrySetResult(); };
                            OnUiEvent += on;
                            try { await Task.WhenAny(tcs.Task, Task.Delay(wait * 1000, ctx.RequestAborted)); }
                            catch { }
                            finally { OnUiEvent -= on; }
                            got = history.Where(Want).ToList();
                        }
                        var lastEid = got.Count > 0 ? (long)Js.NumOr(got[^1]["eid"], since) : Math.Max(since, history.Count > 0 ? (long)Js.NumOr(history[^1]["eid"], 0) : 0);
                        await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["events"] = Js.Arr(got.TakeLast(1000).Select(e => e.DeepClone())), ["last"] = lastEid });
                        return;
                    }
                case ("GET", "/stream"):
                    await ApiStream(ctx, Q("types"));
                    return;
                case ("GET", "/tools"):
                    {
                        var tools = TOOLS.Where(t => !API_DENIED.Contains(t.Name) && (full || API_READ.Contains(t.Name)))
                            .Select(t =>
                            {
                                var schema = (JsonObject)t.InputSchema.DeepClone();
                                (schema["properties"] as JsonObject)?.Remove("step_note");
                                (schema["properties"] as JsonObject)?.Remove("thought");
                                return (JsonNode)new JsonObject { ["name"] = t.Name, ["description"] = Js.Slice(t.Description, 0, 600), ["inputSchema"] = schema };
                            });
                        await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["tools"] = Js.Arr(tools) });
                        return;
                    }
                case ("GET", "/files"):
                    {
                        var p = Q("path") ?? ".";
                        var abs = ResolveSafe(p);
                        await SendJson(ctx, 200, Directory.Exists(abs) ? UiListDir(p) : await UiReadFile(p));
                        return;
                    }
                case ("POST", "/stop"):
                    if (!await NeedFull()) return;
                    await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["stopped"] = InterruptTask("api") });
                    return;
                case ("GET", "/approvals"):
                    await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["approvals"] = Js.Arr(pendingApprovals.Select(a => (JsonNode)new JsonObject { ["aid"] = a.Aid, ["title"] = a.Title, ["details"] = a.Details })) });
                    return;
            }
            if (method == "POST" && sub.StartsWith("/tools/"))
            {
                var name = sub["/tools/".Length..];
                if (!TOOL_MAP.TryGetValue(name, out var tool) || API_DENIED.Contains(name)) { await SendJson(ctx, 404, ApiErr($"No such tool for the API: {name}. GET {API_PREFIX}/tools lists them.")); return; }
                if (!full && !API_READ.Contains(name)) { await SendJson(ctx, 403, ApiErr("This key is read only")); return; }
                var input = await Body();
                input.Remove("step_note"); input.Remove("thought");
                if (!tool.Quiet) Emit("tool", new JsonObject { ["name"] = name, ["summary"] = SummarizeArgs(input), ["source"] = "api", ["key"] = key.Name });
                try
                {
                    var r = await tool.Handler(input, new ToolCtx { Signal = ctx.RequestAborted });
                    var res = new JsonObject { ["ok"] = !r.IsError, ["isError"] = r.IsError, ["text"] = r.Text };
                    if (r.Image is { } img) res["image"] = new JsonObject { ["data"] = img.data, ["mimeType"] = img.mimeType };
                    await SendJson(ctx, 200, res);
                }
                catch (Exception e)
                {
                    Emit("error", new JsonObject { ["text"] = $"API · {key.Name} · {name}: {e.Message}" });
                    await SendJson(ctx, 200, new JsonObject { ["ok"] = false, ["isError"] = true, ["error"] = e.Message });
                }
                return;
            }
            if (method == "POST" && sub.StartsWith("/approvals/"))
            {
                if (!await NeedFull()) return;
                var aid = sub["/approvals/".Length..];
                var b = await Body();
                var ans = Js.Str(b["answer"]).ToLowerInvariant();
                if (ans is not ("y" or "n" or "a")) { await SendJson(ctx, 400, ApiErr("answer must be y (allow), a (allow everything this session) or n (deny)")); return; }
                var item = pendingApprovals.FirstOrDefault(x => x.Aid == aid);
                if (item == null) { await SendJson(ctx, 404, ApiErr("No such pending confirmation")); return; }
                ResolveApproval(item, ans, Js.Str(b["reason"]), "api:" + key.Name);
                await SendJson(ctx, 200, new JsonObject { ["ok"] = true });
                return;
            }
            await SendJson(ctx, 404, ApiErr($"Unknown endpoint: {method} {path}. GET {API_PREFIX} lists them."));
        }
        catch (Exception e)
        {
            await SendJson(ctx, e is FileNotFoundException or DirectoryNotFoundException ? 404 : 400, ApiErr(e is FileNotFoundException or DirectoryNotFoundException ? "Not found" : e.Message));
        }
    }

    /// <summary>Server-sent events: every new event as "event: message", a comment every 15 s to keep the line open.</summary>
    async Task ApiStream(HttpContext ctx, string typesQ)
    {
        var types = (typesQ ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
        var ch = Channel.CreateUnbounded<JsonObject>(new UnboundedChannelOptions { SingleReader = true });
        Action<JsonObject> on = e => { if (ApiVisible(e) && (types.Count == 0 || types.Contains(Js.Str(e["type"])))) ch.Writer.TryWrite(e); };
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "text/event-stream; charset=utf-8";
        ctx.Response.Headers["Cache-Control"] = "no-cache";
        ctx.Response.Headers["X-Accel-Buffering"] = "no";
        OnUiEvent += on;
        try
        {
            await ctx.Response.WriteAsync(": keyless event stream\n\n", ctx.RequestAborted);
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            while (!ctx.RequestAborted.IsCancellationRequested)
            {
                var read = ch.Reader.WaitToReadAsync(ctx.RequestAborted).AsTask();
                var done = await Task.WhenAny(read, Task.Delay(15_000, ctx.RequestAborted));
                if (done != read) { await ctx.Response.WriteAsync(": ping\n\n", ctx.RequestAborted); await ctx.Response.Body.FlushAsync(ctx.RequestAborted); continue; }
                if (!await read) break;
                while (ch.Reader.TryRead(out var e))
                    await ctx.Response.WriteAsync($"id: {Js.Str(e["eid"])}\nevent: {Js.Str(e["type"])}\ndata: {Js.Stringify(e)}\n\n", ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
        }
        catch { }
        finally { OnUiEvent -= on; }
    }

    JsonObject ApiIndex(ApiKey key)
    {
        JsonObject E(string m, string p, string what, string scope = "read") => new() { ["method"] = m, ["path"] = API_PREFIX + p, ["what"] = what, ["scope"] = scope };
        return new JsonObject
        {
            ["ok"] = true,
            ["name"] = "keyless API",
            ["version"] = Version,
            ["key"] = new JsonObject { ["name"] = key.Name, ["scope"] = key.Scope },
            ["auth"] = "Authorization: Bearer <key> or X-API-Key: <key>",
            ["endpoints"] = new JsonArray(
                E("GET", "/status", "agent state, queue, working folder, confirmations, background jobs, team"),
                E("GET", "/messages?limit=50", "the chat: messages of the user, the agents and between agents"),
                E("POST", "/messages", "send a message to the agent, like typing in the chat. Body: {\"text\": \"…\", \"to\": \"agent name (optional)\"}", "full"),
                E("GET", "/events?since=<eid>&wait=<sec>&types=agent,command", "events after an event id; with wait it long-polls up to 60 s"),
                E("GET", "/stream?types=…", "the same events as server-sent events (text/event-stream)"),
                E("GET", "/tools", "the tools this key may call, with their input schemas"),
                E("POST", "/tools/<name>", "call a tool directly (read_file, write_file, run_command, …). Body: the tool's arguments", "full (read-only tools: read)"),
                E("GET", "/files?path=.", "list a folder or read a file in the working folder"),
                E("GET", "/approvals", "pending confirmations"),
                E("POST", "/approvals/<aid>", "answer a confirmation. Body: {\"answer\": \"y\" | \"a\" | \"n\", \"reason\": \"…\"}", "full"),
                E("POST", "/stop", "the Stop button: the agents stop the current task", "full")),
        };
    }
}
