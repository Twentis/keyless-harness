using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using KeylessHarness.Core;
using KeylessHarness.Llm;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── Hosted agents (P-14, docs/hosted-agents.md) ───────────────────────────
    // A hosted agent lives inside keyless, talks to an HTTP LLM API (cloud or local) and drives its own
    // AgentSlot as an in-process MCP client (initialize once, then CallTool for wait_for_user_message,
    // tools, and send_message). Confirmations, rate limits, file claims, Stop, B12 and team news all
    // work identically to an external MCP agent.

    public sealed class HostedAgentConfig
    {
        public string Name = "";
        public string Role = "";
        public string Provider = "openai";      // "openai" | "anthropic"
        public string BaseUrl = LlmProviders.DefaultOpenAiBaseUrl;
        /// <summary>The active model: every request goes to it.</summary>
        public string Model = "";
        /// <summary>P-50: models kept for this provider and key; one of them is <see cref="Model"/>. Switching needs no restart.</summary>
        public List<string> Models = new();
        public string Effort;                   // null | "low" | "medium" | "high"
        public int ContextWindow = 32768;
        public int MaxOutputTokens = 4096;
        public int MaxSteps = 40;
        public bool Enabled = true;
        /// <summary>DPAPI-sealed API key ("dpapi:<base64>"), or null for keyless local models. Never exposed via API/Snapshot.</summary>
        public string SealedKey;
    }

    public sealed class HostedUsage
    {
        public long InputTokens;
        public long OutputTokens;
        public long CachedInputTokens;
        public long Requests;
    }

    public sealed class HostedChatState
    {
        public readonly List<LlmMsg> Messages = new();
        public readonly List<int> TurnStarts = new();
        public long LastInputTokens;
    }

    public sealed class HostedRuntime
    {
        public HostedAgentConfig Config = new();
        public AgentSlot Slot;
        public readonly HostedUsage Usage = new();
        public string ActiveChatId = "";
        public readonly Dictionary<string, HostedChatState> Chats = new();
        public HostedChatState ConvFor(string chatId)
        {
            var key = chatId ?? "";
            if (!Chats.TryGetValue(key, out var st)) { st = new HostedChatState(); Chats[key] = st; }
            return st;
        }
        public HostedChatState ActiveConv => ConvFor(ActiveChatId);
        public long LastInputTokens { get => ActiveConv.LastInputTokens; set => ActiveConv.LastInputTokens = value; }
        public string State = "stopped";        // stopped | starting | listening | thinking | working | error
        public string Phase = "stopped";        // P-25: stopped | idle | thinking | streaming | tool | error
        public string CurrentTool;
        public long LastTtftMs, LastDurationMs;
        public double LastTokensPerSec;
        public int Compactions;
        public string LastError;
        public List<LlmMsg> Messages => ActiveConv.Messages;
        public List<int> TurnStarts => ActiveConv.TurnStarts;
        public CancellationTokenSource Cts;
        public Task LoopTask;
        public long LastUsageSavedAt;
        public bool UsageDirty;
        public ILlmProvider Provider;
        public HttpMessageHandler Handler;
        public string HandlerProxy;
    }

    public readonly List<HostedRuntime> hostedAgents = new();

    /// <summary>Test hook: override provider creation (null uses LlmProviders.Create with proxy-aware SimpleHandler).</summary>
    internal Func<HostedAgentConfig, string, ILlmProvider> HostedProviderFactory;

    /// <summary>Test hook: wall-clock limit for a single hosted agent turn (default 15 min).</summary>
    internal TimeSpan HostedTurnWallCap = TimeSpan.FromMinutes(15);

    /// <summary>Test hook: delay function used for network-error backoff (5 s .. 60 s).</summary>
    internal Func<TimeSpan, CancellationToken, Task> HostedDelay = static (d, c) => Task.Delay(d, c);

    /// <summary>Wait timeout per wait_for_user_message poll inside the hosted loop (seconds).</summary>
    internal int HostedWaitTimeoutSec = 30;

    const double HOSTED_TRIM_RATIO = 0.85;
    const int HOSTED_TOOL_TRIM_CHARS = 2048;
    const int HOSTED_KEEP_RECENT_TURNS = 3;
    const long HOSTED_USAGE_SAVE_MS = 60_000;

    static string DefaultBaseUrlFor(string provider) =>
        provider == "anthropic" ? LlmProviders.DefaultAnthropicBaseUrl : LlmProviders.DefaultOpenAiBaseUrl;

    static bool IsLoopbackBaseUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return false;
        var h = u.Host.ToLowerInvariant();
        return h == "localhost" || h == "127.0.0.1" || h == "::1" || (IPAddress.TryParse(h, out var ip) && IPAddress.IsLoopback(ip));
    }

    static string NormalizeEffort(string raw, out string error)
    {
        error = null;
        var e = (raw ?? "").Trim().ToLowerInvariant();
        if (e.Length == 0 || e == "none" || e == "default") return null;
        if (e is "low" or "medium" or "high") return e;
        error = "effort must be empty, low, medium or high";
        return null;
    }

    static string NormalizeHostedProvider(string raw, out string error)
    {
        error = null;
        var p = (raw ?? "").Trim().ToLowerInvariant();
        if (p is "openai" or "anthropic") return p;
        error = "provider must be \"openai\" or \"anthropic\"";
        return null;
    }

    static string NormalizeHostedBaseUrl(string raw, string provider, out string error)
    {
        error = null;
        var s = (raw ?? "").Trim().TrimEnd('/');
        if (s.Length == 0) return DefaultBaseUrlFor(provider);
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https") || string.IsNullOrEmpty(u.Host))
        {
            error = "baseUrl must be an http:// or https:// URL";
            return null;
        }
        return s;
    }

    internal static JsonObject HostedUsageJson(HostedUsage u) => new()
    {
        ["inputTokens"] = u.InputTokens,
        ["outputTokens"] = u.OutputTokens,
        ["cachedInputTokens"] = u.CachedInputTokens,
        ["requests"] = u.Requests,
    };

    /// <summary>Public JSON view of one hosted agent. Never includes the API key (only hasKey).</summary>
    public JsonObject HostedAgentJson(HostedRuntime rt) => new()
    {
        ["name"] = rt.Config.Name,
        ["role"] = rt.Config.Role ?? "",
        ["provider"] = rt.Config.Provider,
        ["baseUrl"] = rt.Config.BaseUrl,
        ["model"] = rt.Config.Model,
        ["models"] = Js.Arr(rt.Config.Models.Select(m => (JsonNode)m)),
        ["effort"] = rt.Config.Effort,
        ["contextWindow"] = rt.Config.ContextWindow,
        ["maxOutputTokens"] = rt.Config.MaxOutputTokens,
        ["maxSteps"] = rt.Config.MaxSteps,
        ["enabled"] = rt.Config.Enabled,
        ["hasKey"] = !string.IsNullOrEmpty(rt.Config.SealedKey),
        ["state"] = rt.State,
        ["phase"] = rt.Phase,
        ["currentTool"] = rt.CurrentTool,
        ["compactions"] = rt.Compactions,
        ["telemetry"] = new JsonObject
        {
            ["ttftMs"] = rt.LastTtftMs,
            ["durationMs"] = rt.LastDurationMs,
            ["tokensPerSec"] = rt.LastTokensPerSec,
        },
        ["context"] = new JsonObject
        {
            ["used"] = rt.LastInputTokens,
            ["window"] = rt.Config.ContextWindow,
        },
        ["usage"] = HostedUsageJson(rt.Usage),
        ["lastError"] = rt.LastError,
    };

    public JsonArray HostedSnapshot() => Js.Arr(hostedAgents.Select(rt => (JsonNode)HostedAgentJson(rt)));

    // ─────────────────────────── Config load / save ───────────────────────────
    void LoadHostedAgents()
    {
        hostedAgents.Clear();
        if (ReadConfig()["hostedAgents"] is not JsonArray list || list.Count == 0) return;
        foreach (var item in list.OfType<JsonObject>())
        {
            var name = Js.Str(item["name"]).Trim().ToLowerInvariant();
            if (!AgentNameRe.IsMatch(name) || hostedAgents.Any(x => x.Config.Name == name)) continue;
            var provider = NormalizeHostedProvider(Js.Str(item["provider"], "openai"), out _);
            if (provider == null) continue;
            var baseUrl = NormalizeHostedBaseUrl(Js.Str(item["baseUrl"]), provider, out _);
            if (baseUrl == null) baseUrl = DefaultBaseUrlFor(provider);
            var model = Js.Str(item["model"]).Trim();
            if (model.Length == 0) continue;
            var effort = NormalizeEffort(Js.Str(item["effort"]), out _);
            var sealedKey = Js.StrOrNull(item["key"]);
            if (sealedKey != null && !sealedKey.StartsWith(Secrets.PREFIX, StringComparison.Ordinal)) sealedKey = null;

            var cfg = new HostedAgentConfig
            {
                Name = name,
                Role = Js.Str(item["role"]).Trim(),
                Provider = provider,
                BaseUrl = baseUrl,
                Model = model,
                Models = HostedModelList(item["models"], model),
                Effort = effort,
                ContextWindow = Math.Clamp((int)Js.NumOr(item["contextWindow"], 32768), 1024, 2_000_000),
                MaxOutputTokens = Math.Clamp((int)Js.NumOr(item["maxOutputTokens"], 4096), 64, 128_000),
                MaxSteps = Math.Clamp((int)Js.NumOr(item["maxSteps"], 40), 1, 200),
                Enabled = item["enabled"] is null || Js.Truthy(item["enabled"]),
                SealedKey = sealedKey,
            };

            var rt = new HostedRuntime { Config = cfg };
            if (item["usage"] is JsonObject u)
            {
                rt.Usage.InputTokens = Math.Max(0, (long)Js.NumOr(u["inputTokens"], 0));
                rt.Usage.OutputTokens = Math.Max(0, (long)Js.NumOr(u["outputTokens"], 0));
                rt.Usage.CachedInputTokens = Math.Max(0, (long)Js.NumOr(u["cachedInputTokens"], 0));
                rt.Usage.Requests = Math.Max(0, (long)Js.NumOr(u["requests"], 0));
            }
            AttachHostedSlot(rt);
            hostedAgents.Add(rt);
        }
    }

    AgentSlot AttachHostedSlot(HostedRuntime rt)
    {
        var name = rt.Config.Name;
        var slot = agents.FirstOrDefault(a => a.Name == name && !a.IsApi);
        if (slot == null)
        {
            removedAgents.Remove(name);
            slot = new AgentSlot
            {
                Name = name,
                Role = string.IsNullOrEmpty(rt.Config.Role) ? null : rt.Config.Role,
                Key = NewAgentKey(),
                Color = AgentColors[agents.Count % AgentColors.Length],
            };
            agents.Add(slot);
        }
        else if (!string.IsNullOrEmpty(rt.Config.Role))
        {
            slot.Role = rt.Config.Role;
        }
        slot.Hosted = rt;
        rt.Slot = slot;
        return slot;
    }

    readonly object _hostedCfgLock = new();

    void SaveHostedConfig()
    {
        lock (_hostedCfgLock)
        {
            SaveHostedConfigLocked();
        }
    }

    void SaveHostedConfigLocked()
    {
        var arr = new JsonArray();
        foreach (var rt in hostedAgents)
        {
            var c = rt.Config;
            var o = new JsonObject
            {
                ["name"] = c.Name,
                ["role"] = c.Role ?? "",
                ["provider"] = c.Provider,
                ["baseUrl"] = c.BaseUrl,
                ["model"] = c.Model,
                ["models"] = Js.Arr(c.Models.Select(m => (JsonNode)m)),
                ["effort"] = c.Effort,
                ["contextWindow"] = c.ContextWindow,
                ["maxOutputTokens"] = c.MaxOutputTokens,
                ["maxSteps"] = c.MaxSteps,
                ["enabled"] = c.Enabled,
                ["usage"] = HostedUsageJson(rt.Usage),
            };
            if (!string.IsNullOrEmpty(c.SealedKey)) o["key"] = c.SealedKey;
            arr.Add(o);
        }
        WriteConfig(new JsonObject { ["hostedAgents"] = arr });
    }

    void SaveHostedUsageIfDue(HostedRuntime rt, bool force = false)
    {
        if (!rt.UsageDirty) return;
        var now = Js.Now();
        if (!force && rt.LastUsageSavedAt > 0 && now - rt.LastUsageSavedAt < HOSTED_USAGE_SAVE_MS) return;
        rt.LastUsageSavedAt = now;
        rt.UsageDirty = false;
        SaveHostedConfig();
    }

    // ─────────────────────────── CRUD & lifecycle ───────────────────────────
    public (bool ok, string error, HostedRuntime runtime) SaveHostedAgent(JsonObject body, bool autoStart = true)
    {
        body ??= new JsonObject();
        var name = Js.Str(body["name"]).Trim().ToLowerInvariant();
        if (!AgentNameRe.IsMatch(name)) return (false, $"\"{name}\": a name is 1-24 letters (a-z), digits, - or _", null);

        var existing = hostedAgents.FirstOrDefault(x => x.Config.Name == name);
        var provider = NormalizeHostedProvider(Js.Str(body["provider"], existing?.Config.Provider ?? "openai"), out var pErr);
        if (pErr != null) return (false, pErr, null);

        var rawBase = body.ContainsKey("baseUrl") ? Js.Str(body["baseUrl"]) : (existing != null && existing.Config.Provider == provider ? existing.Config.BaseUrl : "");
        var baseUrl = NormalizeHostedBaseUrl(rawBase, provider, out var bErr);
        if (bErr != null) return (false, bErr, null);

        var model = (body.ContainsKey("model") ? Js.Str(body["model"]) : existing?.Config.Model ?? "").Trim();
        if (model.Length == 0) return (false, "model is required", null);
        if (model.Length > MaxHostedModelLength) return (false, "model name is too long", null);
        var models = HostedModelList(body.ContainsKey("models") ? body["models"] : existing != null ? Js.Arr(existing.Config.Models.Select(m => (JsonNode)m)) : null, model);

        string eErr = null;
        var effort = body.ContainsKey("effort")
            ? NormalizeEffort(Js.Str(body["effort"]), out eErr)
            : existing?.Config.Effort;
        if (eErr != null) return (false, eErr, null);

        var role = body.ContainsKey("role") ? Js.Str(body["role"]).Trim() : (existing?.Config.Role ?? "");
        var ctxWin = Math.Clamp((int)Js.NumOr(body["contextWindow"], existing?.Config.ContextWindow ?? 32768), 1024, 2_000_000);
        var maxOut = Math.Clamp((int)Js.NumOr(body["maxOutputTokens"], existing?.Config.MaxOutputTokens ?? 4096), 64, 128_000);
        var maxSteps = Math.Clamp((int)Js.NumOr(body["maxSteps"], existing?.Config.MaxSteps ?? 40), 1, 200);
        var enabled = body.ContainsKey("enabled") ? Js.Truthy(body["enabled"]) : (existing?.Config.Enabled ?? true);

        // key: missing -> keep old; "" -> remove; non-empty string -> DPAPI protect
        string sealedKey = existing?.Config.SealedKey;
        if (body.ContainsKey("key") && body["key"] is not null)
        {
            var rawKey = Js.Str(body["key"]).Trim();
            if (rawKey.Length == 0)
            {
                sealedKey = null;
            }
            else
            {
                try { sealedKey = Secrets.Protect(rawKey); }
                catch (Exception ex) { return (false, ex.Message, null); }
            }
        }

        // Reject colliding with a non-hosted agent only if the user explicitly created another non-hosted slot?
        // Per docs/hosted-agents.md: "A hosted agent is an ordinary AgentSlot with Hosted set" — upgrading an existing slot is fine.
        var rt = existing ?? new HostedRuntime();
        var wasRunning = rt.Cts != null && !rt.Cts.IsCancellationRequested;
        if (wasRunning) StopHostedRuntime(rt, saveUsage: false);

        rt.Config = new HostedAgentConfig
        {
            Name = name,
            Role = role,
            Provider = provider,
            BaseUrl = baseUrl,
            Model = model,
            Models = models,
            Effort = effort,
            ContextWindow = ctxWin,
            MaxOutputTokens = maxOut,
            MaxSteps = maxSteps,
            Enabled = enabled,
            SealedKey = sealedKey,
        };
        rt.LastError = null;
        DisposeHostedClient(rt);

        var slot = AttachHostedSlot(rt);
        slot.Role = role.Length > 0 ? role : null;
        if (existing == null) hostedAgents.Add(rt);

        SaveTeamConfig();
        SaveHostedConfig();
        foreach (var a in agents) a.Session.TeamNews = true;

        if (autoStart && rt.Config.Enabled) StartHostedAgent(rt);
        else { rt.State = "stopped"; slot.State = "offline"; }

        ScheduleState();
        return (true, null, rt);
    }

    public (bool ok, string error) DeleteHostedAgent(string name)
    {
        var n = (name ?? "").Trim().ToLowerInvariant();
        var rt = hostedAgents.FirstOrDefault(x => x.Config.Name == n);
        if (rt == null) return (false, $"No hosted agent \"{name}\"");

        StopHostedRuntime(rt, saveUsage: false);
        hostedAgents.Remove(rt);
        if (rt.Slot != null)
        {
            rt.Slot.Hosted = null;
            RemoveAgent(rt.Slot.Name);
        }
        SaveHostedConfig();
        ScheduleState();
        return (true, null);
    }

    public (bool ok, string error, HostedRuntime runtime) StartHostedAgentByName(string name)
    {
        var n = (name ?? "").Trim().ToLowerInvariant();
        var rt = hostedAgents.FirstOrDefault(x => x.Config.Name == n);
        if (rt == null) return (false, $"No hosted agent \"{name}\"", null);
        rt.Config.Enabled = true;
        rt.LastError = null;
        SaveHostedConfig();
        StartHostedAgent(rt);
        ScheduleState();
        return (true, null, rt);
    }

    public (bool ok, string error, HostedRuntime runtime) StopHostedAgentByName(string name)
    {
        var n = (name ?? "").Trim().ToLowerInvariant();
        var rt = hostedAgents.FirstOrDefault(x => x.Config.Name == n);
        if (rt == null) return (false, $"No hosted agent \"{name}\"", null);
        rt.Config.Enabled = false;
        StopHostedRuntime(rt, saveUsage: true);
        SaveHostedConfig();
        ScheduleState();
        return (true, null, rt);
    }

    public void StartEnabledHostedAgents()
    {
        foreach (var rt in hostedAgents.ToList())
            if (rt.Config.Enabled) StartHostedAgent(rt);
    }

    public void StopAllHostedAgents(bool saveUsage = true)
    {
        foreach (var rt in hostedAgents.ToList())
            StopHostedRuntime(rt, saveUsage: saveUsage);
    }

    public void StartHostedAgent(HostedRuntime rt)
    {
        if (rt == null) return;
        StopHostedRuntime(rt, saveUsage: false);
        if (rt.Slot == null) AttachHostedSlot(rt);
        var cts = new CancellationTokenSource();
        rt.Cts = cts;
        rt.LastError = null;
        rt.State = "starting";
        rt.LoopTask = RunHostedLoop(rt, cts.Token);
    }

    internal void StopHostedRuntime(HostedRuntime rt, bool saveUsage)
    {
        if (rt == null) return;
        var cts = rt.Cts;
        rt.Cts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
            try { cts.Dispose(); } catch { }
        }
        if (rt.Slot != null)
        {
            rt.Slot.Waiter?.Resolve(new List<InMsg>());
            rt.Slot.State = "offline";
            rt.Slot.Session.Active = false;
        }
        DisposeHostedClient(rt);
        rt.State = "stopped";
        rt.Phase = "stopped";
        rt.CurrentTool = null;
        if (saveUsage) SaveHostedUsageIfDue(rt, force: true);
    }

    static void DisposeHostedClient(HostedRuntime rt)
    {
        rt.Provider = null;
        if (rt.Handler != null)
        {
            try { rt.Handler.Dispose(); } catch { }
            rt.Handler = null;
        }
        rt.HandlerProxy = null;
    }

    ILlmProvider EnsureHostedProvider(HostedRuntime rt)
    {
        var effectiveProxy = IsLoopbackBaseUrl(rt.Config.BaseUrl) ? "" : (proxy ?? "");
        if (rt.Provider != null && rt.HandlerProxy == effectiveProxy) return rt.Provider;

        DisposeHostedClient(rt);
        var plainKey = Secrets.Unprotect(rt.Config.SealedKey);
        if (HostedProviderFactory != null)
        {
            rt.Provider = HostedProviderFactory(rt.Config, plainKey);
            rt.HandlerProxy = effectiveProxy;
            return rt.Provider;
        }

        var handler = SimpleHandler(effectiveProxy);
        rt.Handler = handler;
        rt.HandlerProxy = effectiveProxy;
        rt.Provider = LlmProviders.Create(rt.Config.Provider, new LlmEndpoint
        {
            BaseUrl = rt.Config.BaseUrl,
            Key = plainKey,
            Handler = handler,
            Timeout = TimeSpan.FromSeconds(300),
            MaxRetries = 3,
        });
        return rt.Provider;
    }

    // ─────────────────────────── In-process MCP client loop ───────────────────────────
    List<LlmTool> HostedTools() =>
        TOOLS
            .Where(t => t.Name != "search_tools" && t.Name != "execute_code")
            .Select(t => new LlmTool(t.Name, t.Description, (JsonObject)t.InputSchema.DeepClone()))
            .ToList();

    static (string text, List<LlmImage> images, bool isError) ParseMcpToolResult(JsonObject res)
    {
        var parts = new List<string>();
        var images = new List<LlmImage>();
        if (res?["content"] is JsonArray arr)
        {
            foreach (var c in arr.OfType<JsonObject>())
            {
                var kind = Js.Str(c["type"]);
                if (kind == "text") parts.Add(Js.Str(c["text"]));
                else if (kind == "image")
                {
                    var data = Js.Str(c["data"]);
                    var mime = Js.Str(c["mimeType"], "image/png");
                    if (data.Length > 0) images.Add(new LlmImage { Data = data, MimeType = mime });
                }
            }
        }
        return (string.Join("\n", parts), images, Js.Truthy(res?["isError"]));
    }

    async Task HostedInitialize(HostedRuntime rt, CancellationToken ct)
    {
        SetCurrentAgent(rt.Slot);
        var initMsg = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 1,
            ["method"] = "initialize",
            ["params"] = new JsonObject
            {
                ["protocolVersion"] = SupportedProtocols[0],
                ["clientInfo"] = new JsonObject
                {
                    ["name"] = $"hosted:{rt.Config.Provider}",
                    ["version"] = rt.Config.Model,
                },
            },
        };
        await HandleRpc(initMsg, new ToolCtx { Signal = ct });
    }

    async Task RunHostedLoop(HostedRuntime rt, CancellationToken ct)
    {
        try
        {
            await HostedInitialize(rt, ct);
            int backoffSec = 5;

            while (!ct.IsCancellationRequested && !shuttingDown)
            {
                rt.State = "listening";
                rt.Phase = "idle";
                rt.CurrentTool = null;
                ScheduleState();

                SetCurrentAgent(rt.Slot);
                var waitRes = await CallTool(
                    "wait_for_user_message",
                    new JsonObject { ["timeout_seconds"] = HostedWaitTimeoutSec },
                    new ToolCtx { Signal = ct });
                if (ct.IsCancellationRequested || shuttingDown) break;

                var (waitText, waitImages, _) = ParseMcpToolResult(waitRes);
                if (string.IsNullOrWhiteSpace(waitText) || waitText.StartsWith(NO_MESSAGES, StringComparison.Ordinal) || waitText == "aborted")
                    continue;

                // User sent /stop: reset conversation and re-initialize so the hosted agent stays available for next turn
                if (waitText.Contains("/stop", StringComparison.Ordinal) && !rt.Slot.Session.Active)
                {
                    ResetHostedConversation(rt);
                    await HostedInitialize(rt, ct);
                    continue;
                }

                // Check for program-only events (e.g. /new, /reset)
                if (TryExtractWaitJson(waitText, out var waitObj))
                {
                    if (HasResetEvent(waitObj["events"] as JsonArray))
                        ResetHostedConversation(rt, rt.Slot?.ActiveChatId);
                    if (Js.Str(waitObj["status"]) == "events")
                        continue;
                }

                var turnOutcome = await RunHostedTurn(rt, waitText, waitImages, ct);
                if (turnOutcome == HostedTurnOutcome.AuthError)
                {
                    // 401/403: pause the loop in error state until settings change or manual start
                    rt.Slot.State = "offline";
                    ScheduleState();
                    return;
                }
                if (turnOutcome == HostedTurnOutcome.NetworkError)
                {
                    var delay = TimeSpan.FromSeconds(backoffSec);
                    backoffSec = Math.Min(60, backoffSec * 2);
                    try { await HostedDelay(delay, ct); }
                    catch (OperationCanceledException) { break; }
                }
                else
                {
                    backoffSec = 5;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // clean stop
        }
        catch (Exception ex)
        {
            rt.State = "error";
            rt.LastError = ex.Message;
            if (rt.Slot != null) rt.Slot.State = "offline";
            Sys("error", $"Hosted agent \"{rt.Config.Name}\" crashed: {ex.Message}");
            ScheduleState();
        }
        finally
        {
            if (rt.State != "error")
            {
                rt.State = "stopped";
                if (rt.Slot != null) rt.Slot.State = "offline";
            }
            SaveHostedUsageIfDue(rt, force: true);
            ScheduleState();
        }
    }

    enum HostedTurnOutcome { Ok, Stopped, NetworkError, AuthError }

    static bool TryExtractWaitJson(string text, out JsonObject obj)
    {
        obj = null;
        if (string.IsNullOrEmpty(text)) return false;
        var idx = text.IndexOf('{');
        if (idx < 0) return false;
        obj = Js.Parse(text[idx..]) as JsonObject;
        return obj != null;
    }

    static bool HasResetEvent(JsonArray events)
    {
        if (events == null) return false;
        foreach (var ev in events)
        {
            var s = ev is JsonObject o ? Js.Str(o["event"], Js.Str(o["type"])) : Js.Str(ev);
            if (s.Contains("reset", StringComparison.OrdinalIgnoreCase) || s.Contains("new_chat", StringComparison.OrdinalIgnoreCase) || s.Contains("clear", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    static void ResetHostedConversation(HostedRuntime rt, string chatId = null)
    {
        if (string.IsNullOrEmpty(chatId))
        {
            rt.Chats.Clear();
            return;
        }
        if (rt.Chats.TryGetValue(chatId, out var conv))
        {
            conv.Messages.Clear();
            conv.TurnStarts.Clear();
            conv.LastInputTokens = 0;
        }
    }

    void ClearHostedChatState(string chatId)
    {
        if (string.IsNullOrEmpty(chatId)) return;
        foreach (var rt in hostedAgents) rt.Chats.Remove(chatId);
    }

    /// <summary>
    /// Runs one complete turn (user message -> 0..maxSteps tool calls -> reply).
    /// Publicly callable as internal helper for deterministic testing too.
    /// </summary>
    async Task<HostedTurnOutcome> RunHostedTurn(HostedRuntime rt, string userText, List<LlmImage> userImages, CancellationToken ct)
    {
        SetCurrentAgent(rt.Slot);
        var turnChatId = !string.IsNullOrEmpty(rt.Slot?.ActiveChatId) ? rt.Slot.ActiveChatId : (curChat ?? "");
        rt.ActiveChatId = turnChatId;
        var systemPrompt = Instructions();
        var tools = HostedTools();

        rt.TurnStarts.Add(rt.Messages.Count);
        rt.Messages.Add(new LlmMsg
        {
            Role = "user",
            Text = userText ?? "",
            Images = userImages ?? new List<LlmImage>(),
        });

        int steps = 0;
        bool sentMessage = false;
        var wall = Stopwatch.StartNew();

        while (!ct.IsCancellationRequested && !shuttingDown)
        {
            if (rt.Slot.StopRequested)
                return HostedTurnOutcome.Stopped;

            if (wall.Elapsed >= HostedTurnWallCap)
            {
                if (!sentMessage)
                    await SendHostedNotice(rt, "Stopped at the turn time limit.", ct);
                return HostedTurnOutcome.Ok;
            }

            if (steps >= rt.Config.MaxSteps)
            {
                if (!sentMessage)
                    await SendHostedNotice(rt, $"Stopped at the step limit ({rt.Config.MaxSteps} tool calls).", ct);
                return HostedTurnOutcome.Ok;
            }

            await CompactHostedContextIfNeededAsync(rt, systemPrompt, tools, ct);

            var provider = EnsureHostedProvider(rt);
            var req = new LlmRequest
            {
                Model = rt.Config.Model,
                System = systemPrompt,
                Messages = rt.Messages.ToList(),
                Tools = tools,
                Effort = rt.Config.Effort,
                MaxOutputTokens = rt.Config.MaxOutputTokens,
            };

            rt.State = "thinking";
            rt.Phase = "thinking";
            rt.CurrentTool = null;
            ScheduleState();

            // P-25: stream deltas off the EventLoop and push throttled agent_stream updates (~60 ms) onto the loop.
            var streamId = $"{rt.Config.Name}:{Js.Now()}:{steps}";
            var streamGate = new object();
            var streamText = new System.Text.StringBuilder();
            var streamThink = new System.Text.StringBuilder();
            string streamPhase = "thinking";
            string streamTool = null;
            long lastStreamEmit = 0;
            bool emittedStream = false;

            void PostStreamUpdate(bool force, bool done)
            {
                string snapText, snapThink, snapPhase, snapTool;
                lock (streamGate)
                {
                    var now = Js.Now();
                    if (!force && now - lastStreamEmit < 60) return;
                    lastStreamEmit = now;
                    snapText = streamText.ToString();
                    snapThink = streamThink.ToString();
                    snapPhase = streamPhase;
                    snapTool = streamTool;
                    if (!done && snapText.Length == 0 && snapThink.Length == 0 && snapTool == null) return;
                    emittedStream = true;
                }
                Loop.Post(() =>
                {
                    var phaseChanged = rt.Phase != snapPhase || rt.CurrentTool != snapTool;
                    if (!done) { rt.Phase = snapPhase; rt.CurrentTool = snapTool; }
                    EmitToChat(turnChatId, "agent_stream", new JsonObject
                    {
                        ["id"] = streamId,
                        ["agent"] = rt.Config.Name,
                        ["phase"] = snapPhase,
                        ["tool"] = snapTool,
                        ["text"] = snapText,
                        ["thinking"] = snapThink,
                        ["done"] = done,
                    });
                    if (phaseChanged) ScheduleState();
                });
            }

            void OnDelta(LlmStreamDelta d)
            {
                if (d == null) return;
                bool phaseSwitch = false;
                lock (streamGate)
                {
                    if (d.Kind == "thinking" && !string.IsNullOrEmpty(d.Text))
                    {
                        streamThink.Append(d.Text);
                        phaseSwitch = streamPhase != "thinking";
                        streamPhase = "thinking";
                    }
                    else if (d.Kind == "text" && !string.IsNullOrEmpty(d.Text))
                    {
                        streamText.Append(d.Text);
                        phaseSwitch = streamPhase != "streaming";
                        streamPhase = "streaming";
                    }
                    else if (d.Kind == "tool_start" && !string.IsNullOrEmpty(d.ToolName))
                    {
                        phaseSwitch = streamPhase != "tool" || streamTool != d.ToolName;
                        streamPhase = "tool";
                        streamTool = d.ToolName;
                    }
                }
                PostStreamUpdate(force: phaseSwitch, done: false);
            }

            LlmReply reply;
            try
            {
                // Run the HTTP stream off the single-threaded EventLoop so UI, SSE and other agents never block.
                reply = await Task.Run(() => provider.CompleteStream(req, OnDelta, ct), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return HostedTurnOutcome.Stopped;
            }
            catch (LlmException ex) when (ex.Auth)
            {
                rt.State = "error";
                rt.LastError = ex.Message;
                Sys("error", $"Hosted agent \"{rt.Config.Name}\" authentication error ({ex.Status}): {ex.Message}. Paused until settings change.");
                ScheduleState();
                return HostedTurnOutcome.AuthError;
            }
            catch (LlmException ex) when (ex.Status == 0)
            {
                rt.State = "error";
                rt.LastError = ex.Message;
                Sys("warn", $"Hosted agent \"{rt.Config.Name}\" network error: {ex.Message} (retrying with backoff)");
                ScheduleState();
                return HostedTurnOutcome.NetworkError;
            }
            catch (Exception ex)
            {
                rt.State = "error";
                rt.LastError = ex.Message;
                Sys("error", $"Hosted agent \"{rt.Config.Name}\" error: {ex.Message}");
                ScheduleState();
                return HostedTurnOutcome.Ok;
            }

            if (emittedStream) PostStreamUpdate(force: true, done: true);

            rt.LastError = null;
            if (reply.Usage != null)
            {
                if (reply.Usage.InputTokens > 0) rt.LastInputTokens = reply.Usage.InputTokens;
                if (reply.Usage.TtftMs > 0) rt.LastTtftMs = reply.Usage.TtftMs;
                if (reply.Usage.DurationMs > 0) rt.LastDurationMs = reply.Usage.DurationMs;
                if (reply.Usage.TokensPerSec > 0) rt.LastTokensPerSec = reply.Usage.TokensPerSec;
                rt.Usage.InputTokens += reply.Usage.InputTokens;
                rt.Usage.OutputTokens += reply.Usage.OutputTokens;
                rt.Usage.CachedInputTokens += reply.Usage.CachedInputTokens;
                rt.Usage.Requests++;
                rt.UsageDirty = true;
                SaveHostedUsageIfDue(rt);
            }
            ScheduleState();

            rt.Messages.Add(reply.ToMessage(provider.Id));

            if (reply.ToolCalls == null || reply.ToolCalls.Count == 0)
            {
                if (!sentMessage && !string.IsNullOrWhiteSpace(reply.Text) && !rt.Slot.StopRequested)
                {
                    SetCurrentAgent(rt.Slot);
                    await CallTool("send_message", new JsonObject { ["text"] = reply.Text }, new ToolCtx { Signal = ct });
                }
                return HostedTurnOutcome.Ok;
            }

            rt.State = "working";
            ScheduleState();

            for (int ti = 0; ti < reply.ToolCalls.Count; ti++)
            {
                var tc = reply.ToolCalls[ti];
                // Review #18: every tool call of this reply needs a tool result, even when the turn ends early; otherwise the
                // next request is rejected by the API (tool_use / tool_calls without a matching tool result).
                HostedTurnOutcome EndTurn(HostedTurnOutcome outcome, int from, string why)
                {
                    for (int j = from; j < reply.ToolCalls.Count; j++)
                        rt.Messages.Add(new LlmMsg { Role = "tool", ToolCallId = reply.ToolCalls[j].Id, Text = why, IsError = true });
                    return outcome;
                }

                if (ct.IsCancellationRequested || shuttingDown || rt.Slot.StopRequested)
                    return EndTurn(HostedTurnOutcome.Stopped, ti, "Not run: the turn was stopped.");

                if (steps >= rt.Config.MaxSteps)
                {
                    rt.Messages.Add(new LlmMsg { Role = "tool", ToolCallId = tc.Id, Text = "Step limit reached.", IsError = true });
                    if (!sentMessage)
                        await SendHostedNotice(rt, $"Stopped at the step limit ({rt.Config.MaxSteps} tool calls).", ct);
                    return EndTurn(HostedTurnOutcome.Ok, ti + 1, "Not run: step limit reached.");
                }

                // Do not nest wait_for_user_message inside a turn: end the turn so the outer loop listens.
                if (tc.Name == "wait_for_user_message")
                {
                    rt.Messages.Add(new LlmMsg { Role = "tool", ToolCallId = tc.Id, Text = "Listening for the next message." });
                    return EndTurn(HostedTurnOutcome.Ok, ti + 1, "Not run: the turn ended to listen for the next message.");
                }

                // Review #17: arguments the model sent as broken JSON are reported back instead of running the tool with {}.
                if (!string.IsNullOrEmpty(tc.ArgsError))
                {
                    steps++;
                    rt.Messages.Add(new LlmMsg { Role = "tool", ToolCallId = tc.Id, Text = tc.ArgsError, IsError = true });
                    continue;
                }

                steps++;
                rt.Phase = "tool";
                rt.CurrentTool = tc.Name;
                ScheduleState();
                SetCurrentAgent(rt.Slot);
                var toolRes = await CallTool(tc.Name, tc.Args ?? new JsonObject(), new ToolCtx { Signal = ct });
                var (text, images, isError) = ParseMcpToolResult(toolRes);

                rt.Messages.Add(new LlmMsg
                {
                    Role = "tool",
                    ToolCallId = tc.Id,
                    Text = text,
                    Images = images,
                    IsError = isError,
                });

                if (tc.Name == "send_message" && !isError)
                    sentMessage = true;

                // Stop button pressed: CallTool returns STOP_TEXT and sets StopRequested -> end turn now.
                if (rt.Slot.StopRequested || text.Contains(STOP_TEXT, StringComparison.Ordinal))
                    return EndTurn(HostedTurnOutcome.Stopped, ti + 1, "Not run: the turn was stopped.");
            }
        }

        return HostedTurnOutcome.Stopped;
    }

    async Task SendHostedNotice(HostedRuntime rt, string message, CancellationToken ct)
    {
        SetCurrentAgent(rt.Slot);
        await CallTool("send_message", new JsonObject { ["text"] = message }, new ToolCtx { Signal = ct });
    }

    // ─────────────────────────── Context trimming (docs/hosted-agents.md) ───────────────────────────
    /// <summary>
    /// Trims conversation history when the last reported input tokens passed 85% of contextWindow:
    /// 1) Cut tool results older than the last 3 turns to 2 KB.
    /// 2) Drop the oldest whole turns, always keeping the current turn.
    /// 3) Post one system line to the chat saying the context was trimmed.
    /// </summary>
    const int HOSTED_COMPACT_TRANSCRIPT_MAX = 24_000;
    const string HOSTED_COMPACT_SYSTEM =
        "You are compacting an ongoing coding-agent conversation so the agent can continue seamlessly without losing important state. " +
        "Write a dense, factual summary under 4 short headings:\n" +
        "1. Goal & Decisions\n2. Files & Commands Touched (exact paths)\n3. Completed Work\n4. Open Tasks & Constraints\n" +
        "Do not invent facts. Omit raw verbose command logs; keep exact file paths, error messages and pending actions.";

    internal static int EstimateHostedConversationTokens(HostedRuntime rt, string systemPrompt, List<LlmTool> tools)
    {
        int total = EstimateTokens(systemPrompt);
        if (tools != null)
        {
            foreach (var t in tools)
                total += EstimateTokens(t.Name) + EstimateTokens(t.Description) + EstimateTokens(Js.Stringify(t.Schema)) + 8;
        }
        foreach (var m in rt.Messages)
        {
            total += EstimateTokens(m.Text) + 6;
            if (m.ToolCalls != null)
                foreach (var tc in m.ToolCalls)
                    total += EstimateTokens(tc.Name) + EstimateTokens(Js.Stringify(tc.Args)) + 8;
        }
        return total;
    }

    static string BuildCompactionTranscript(IReadOnlyList<LlmMsg> msgs, int count)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < count && i < msgs.Count; i++)
        {
            var m = msgs[i];
            sb.Append('[').Append(m.Role).Append("] ");
            var txt = m.Text ?? "";
            if (m.Role == "tool" && txt.Length > 600) txt = txt[..600] + " ...";
            else if (txt.Length > 1500) txt = txt[..1500] + " ...";
            sb.AppendLine(txt);
            if (m.ToolCalls is { Count: > 0 })
            {
                foreach (var tc in m.ToolCalls)
                {
                    var a = Js.Stringify(tc.Args);
                    if (a.Length > 240) a = a[..240] + "...";
                    sb.Append("  -> tool ").Append(tc.Name).Append('(').Append(a).AppendLine(")");
                }
            }
            if (sb.Length >= HOSTED_COMPACT_TRANSCRIPT_MAX) break;
        }
        return sb.Length > HOSTED_COMPACT_TRANSCRIPT_MAX ? sb.ToString(0, HOSTED_COMPACT_TRANSCRIPT_MAX) : sb.ToString();
    }

    /// <summary>
    /// P-27: Semantic LLM-summary auto-compaction when context passes 85% of contextWindow.
    /// Summarizes older turns (preserving recent turns + current turn) via the agent's provider,
    /// and falls back cleanly to deterministic TrimHostedContextIfNeeded if summarization fails.
    /// </summary>
    internal async Task<bool> CompactHostedContextIfNeededAsync(HostedRuntime rt, string systemPrompt, List<LlmTool> tools, CancellationToken ct)
    {
        var win = rt.Config.ContextWindow;
        if (win <= 0) return false;
        var effective = rt.LastInputTokens > 0 ? rt.LastInputTokens : EstimateHostedConversationTokens(rt, systemPrompt, tools);
        if (effective < (long)Math.Ceiling(win * HOSTED_TRIM_RATIO))
            return false;

        if (rt.TurnStarts.Count <= 1)
            return TrimHostedContextIfNeeded(rt, effective);

        // Compact all turns older than the kept recent tail (always keeping at least the current turn)
        int keepTurns = rt.TurnStarts.Count > HOSTED_KEEP_RECENT_TURNS ? HOSTED_KEEP_RECENT_TURNS : 1;
        int compactTurns = rt.TurnStarts.Count - keepTurns;
        if (compactTurns <= 0) return TrimHostedContextIfNeeded(rt, effective);
        int compactUntil = rt.TurnStarts[compactTurns];
        if (compactUntil <= 0 || compactUntil >= rt.Messages.Count)
            return TrimHostedContextIfNeeded(rt, effective);

        var transcript = BuildCompactionTranscript(rt.Messages, compactUntil);
        if (string.IsNullOrWhiteSpace(transcript))
            return TrimHostedContextIfNeeded(rt, effective);

        try
        {
            var provider = EnsureHostedProvider(rt);
            var sumReq = new LlmRequest
            {
                Model = rt.Config.Model,
                System = HOSTED_COMPACT_SYSTEM,
                Messages = new List<LlmMsg>
                {
                    new() { Role = "user", Text = "Summarize these earlier turns for seamless continuation:\n\n" + transcript },
                },
                Tools = new List<LlmTool>(),
                MaxOutputTokens = Math.Min(1500, Math.Max(512, rt.Config.MaxOutputTokens)),
            };
            using var sumCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            sumCts.CancelAfter(TimeSpan.FromSeconds(45));
            var sumReply = await Task.Run(() => provider.Complete(sumReq, sumCts.Token), sumCts.Token);
            var summary = (sumReply?.Text ?? "").Trim();
            if (summary.Length == 0)
                return TrimHostedContextIfNeeded(rt, effective);

            if (sumReply.Usage != null)
            {
                rt.Usage.InputTokens += sumReply.Usage.InputTokens;
                rt.Usage.OutputTokens += sumReply.Usage.OutputTokens;
                rt.Usage.CachedInputTokens += sumReply.Usage.CachedInputTokens;
                rt.Usage.Requests++;
                rt.UsageDirty = true;
            }

            var summaryPair = new List<LlmMsg>
            {
                new() { Role = "user", Text = "[Compacted context summary of earlier turns — preserve these decisions, file paths and open tasks]\n" + summary },
                new() { Role = "assistant", Text = "Understood. I will continue from this compacted context summary." },
            };

            rt.Messages.RemoveRange(0, compactUntil);
            rt.Messages.InsertRange(0, summaryPair);
            rt.TurnStarts.RemoveRange(0, compactTurns);
            int shift = summaryPair.Count - compactUntil;
            for (int i = 0; i < rt.TurnStarts.Count; i++)
                rt.TurnStarts[i] += shift;
            rt.TurnStarts.Insert(0, 0);

            rt.Compactions++;
            rt.LastInputTokens = 0;
            Sys("info", $"[{rt.Config.Name}] Context compacted via LLM summary ({effective} / {win} tokens: {compactTurns} earlier turn(s) -> ~{EstimateTokens(summary)} tok summary).");
            ScheduleState();
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return TrimHostedContextIfNeeded(rt, effective);
        }
    }

    /// <param name="effectiveTokens">Review #13: the estimate that triggered compaction, so the fallback still trims when the
    /// provider has not reported input tokens yet (first step after a start, after a trim, or providers without usage).</param>
    internal bool TrimHostedContextIfNeeded(HostedRuntime rt, long effectiveTokens = 0)
    {
        var win = rt.Config.ContextWindow;
        var used = Math.Max(rt.LastInputTokens, effectiveTokens);
        if (win <= 0 || used < (long)Math.Ceiling(win * HOSTED_TRIM_RATIO))
            return false;

        bool changed = false;

        // 1. Cut tool results older than the last 3 turns to 2 KB (2048 chars).
        if (rt.TurnStarts.Count > HOSTED_KEEP_RECENT_TURNS)
        {
            int cutoff = rt.TurnStarts[rt.TurnStarts.Count - HOSTED_KEEP_RECENT_TURNS];
            for (int i = 0; i < cutoff && i < rt.Messages.Count; i++)
            {
                var m = rt.Messages[i];
                if (m.Role == "tool" && m.Text != null && m.Text.Length > HOSTED_TOOL_TRIM_CHARS)
                {
                    m.Text = m.Text[..HOSTED_TOOL_TRIM_CHARS] + "\n… (trimmed)";
                    changed = true;
                }
            }
        }

        // 2. Drop the oldest whole turns while always keeping the current (last) turn.
        if (rt.TurnStarts.Count > 1)
        {
            // Drop up to half of the older turns (at least 1), keeping the current turn intact.
            int olderTurns = rt.TurnStarts.Count - 1;
            int dropTurns = Math.Max(1, (olderTurns + 1) / 2);
            int dropUntil = rt.TurnStarts[dropTurns];
            if (dropUntil > 0 && dropUntil <= rt.Messages.Count)
            {
                rt.Messages.RemoveRange(0, dropUntil);
                rt.TurnStarts.RemoveRange(0, dropTurns);
                for (int i = 0; i < rt.TurnStarts.Count; i++)
                    rt.TurnStarts[i] -= dropUntil;
                changed = true;
            }
        }

        if (changed)
        {
            var prev = used;
            // Reset until the next reply reports the fresh exact input token count, so we don't double-trim on the same step.
            rt.LastInputTokens = 0;
            Sys("info", $"[{rt.Config.Name}] Context trimmed ({prev} / {win} tokens): dropped oldest turns and shortened older tool outputs.");
        }
        return changed;
    }

    const int MaxHostedModels = 20, MaxHostedModelLength = 128;

    /// <summary>P-50: the saved model list of a hosted agent: trimmed, unique, at most 20, and always with the active model first if it was missing.</summary>
    internal static List<string> HostedModelList(JsonNode raw, string active)
    {
        var list = new List<string>();
        foreach (var m in (raw as JsonArray ?? new JsonArray()).Select(x => Js.Str(x).Trim()))
            if (m.Length > 0 && m.Length <= MaxHostedModelLength && !list.Contains(m, StringComparer.Ordinal) && list.Count < MaxHostedModels) list.Add(m);
        active = (active ?? "").Trim();
        if (active.Length > 0 && !list.Contains(active, StringComparer.Ordinal))
        {
            if (list.Count >= MaxHostedModels) list.RemoveAt(list.Count - 1);
            list.Insert(0, active);
        }
        return list;
    }

    /// <summary>
    /// P-50: makes <paramref name="model"/> the active model of a hosted agent (adding it to its list when it is new). The same provider
    /// and key serve it, the next request already goes to it, and the conversation goes on: nothing restarts.
    /// </summary>
    public (bool ok, string error, HostedRuntime rt) SwitchHostedModel(string name, string model)
    {
        name = (name ?? "").Trim().ToLowerInvariant();
        var rt = hostedAgents.FirstOrDefault(x => x.Config.Name == name);
        if (rt == null) return (false, $"No API agent \"{name}\"", null);
        model = (model ?? "").Trim();
        if (model.Length == 0) return (false, "model is required", rt);
        if (model.Length > MaxHostedModelLength) return (false, "model name is too long", rt);
        if (rt.Config.Model == model) return (true, null, rt);
        var was = rt.Config.Model;
        rt.Config.Model = model;
        rt.Config.Models = HostedModelList(Js.Arr(rt.Config.Models.Select(m => (JsonNode)m)), model);
        SaveHostedConfig();
        Sys("info", $"Agent \"{name}\" now uses the model {model} (was {was}).");
        ScheduleState();
        return (true, null, rt);
    }

    // ─────────────────────────── HTTP routes (/api/hosted, this PC only) ───────────────────────────
    internal async Task HandleHostedApi(HttpContext ctx, string method, string sub, JsonObject body, bool lan)
    {
        if (lan)
        {
            await SendJson(ctx, 403, new JsonObject { ["ok"] = false, ["error"] = "Hosted agents are only available on the computer running Keyless Harness" });
            return;
        }

        method = (method ?? "").ToUpperInvariant();
        var route = (sub ?? "").Trim();
        if (route.StartsWith("/api/hosted", StringComparison.Ordinal)) route = route["/api/hosted".Length..];
        route = route.Trim('/');

        if (method == "GET" && route.Length == 0)
        {
            await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["agents"] = HostedSnapshot() });
            return;
        }

        if (!OriginOk(ctx))
        {
            await SendJson(ctx, 403, new JsonObject { ["ok"] = false, ["error"] = "Forbidden origin" });
            return;
        }

        if (method == "POST" && route.Length == 0)
        {
            var (ok, err, rt) = SaveHostedAgent(body ?? new JsonObject());
            if (!ok) { await SendJson(ctx, 400, new JsonObject { ["ok"] = false, ["error"] = err }); return; }
            await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["agent"] = HostedAgentJson(rt), ["agents"] = HostedSnapshot() });
            return;
        }

        if (method == "POST" && route == "test")
        {
            await HandleHostedTest(ctx, body ?? new JsonObject());
            return;
        }

        var parts = route.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (method == "DELETE" && parts.Length == 1)
        {
            var name = Uri.UnescapeDataString(parts[0]);
            var (ok, err) = DeleteHostedAgent(name);
            if (!ok) { await SendJson(ctx, 404, new JsonObject { ["ok"] = false, ["error"] = err }); return; }
            await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["agents"] = HostedSnapshot() });
            return;
        }

        if (method == "POST" && parts.Length == 2 && parts[1] == "model")
        {
            var (ok, err, rt) = SwitchHostedModel(Uri.UnescapeDataString(parts[0]), Js.Str(body?["model"]));
            if (!ok) { await SendJson(ctx, rt == null ? 404 : 400, new JsonObject { ["ok"] = false, ["error"] = err }); return; }
            await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["agent"] = HostedAgentJson(rt), ["agents"] = HostedSnapshot() });
            return;
        }

        if (method == "POST" && parts.Length == 2 && (parts[1] == "start" || parts[1] == "stop"))
        {
            var name = Uri.UnescapeDataString(parts[0]);
            var (ok, err, rt) = parts[1] == "start" ? StartHostedAgentByName(name) : StopHostedAgentByName(name);
            if (!ok) { await SendJson(ctx, 404, new JsonObject { ["ok"] = false, ["error"] = err }); return; }
            await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["agent"] = HostedAgentJson(rt), ["agents"] = HostedSnapshot() });
            return;
        }

        await SendJson(ctx, 404, new JsonObject { ["ok"] = false, ["error"] = "Not found" });
    }

    /// <summary>Tests a hosted endpoint and lists its available models (used by both /api/hosted/test and Desktop UI).</summary>
    public async Task<(bool ok, List<string> models, string error, int statusCode)> TestHostedModelsAsync(JsonObject body, CancellationToken ct = default)
    {
        body ??= new JsonObject();
        var name = Js.Str(body["name"]).Trim().ToLowerInvariant();
        var saved = name.Length > 0 ? hostedAgents.FirstOrDefault(x => x.Config.Name == name) : null;

        var providerId = NormalizeHostedProvider(Js.Str(body["provider"], saved?.Config.Provider ?? "openai"), out var pErr);
        if (pErr != null) return (false, new List<string>(), pErr, 400);

        var rawBase = body.ContainsKey("baseUrl") ? Js.Str(body["baseUrl"]) : (saved?.Config.BaseUrl ?? "");
        var baseUrl = NormalizeHostedBaseUrl(rawBase, providerId, out var bErr);
        if (bErr != null) return (false, new List<string>(), bErr, 400);

        string key = null;
        if (body.ContainsKey("key") && body["key"] is not null)
        {
            var k = Js.Str(body["key"]).Trim();
            key = k.Length > 0 ? k : null;
        }
        else if (saved != null)
        {
            key = Secrets.Unprotect(saved.Config.SealedKey);
        }

        var tmpCfg = new HostedAgentConfig { Name = name, Provider = providerId, BaseUrl = baseUrl, Model = saved?.Config.Model ?? "" };
        HttpMessageHandler handler = null;
        try
        {
            ILlmProvider provider;
            if (HostedProviderFactory != null)
            {
                provider = HostedProviderFactory(tmpCfg, key);
            }
            else
            {
                var effProxy = IsLoopbackBaseUrl(baseUrl) ? "" : (proxy ?? "");
                handler = SimpleHandler(effProxy);
                provider = LlmProviders.Create(providerId, new LlmEndpoint
                {
                    BaseUrl = baseUrl,
                    Key = key,
                    Handler = handler,
                    Timeout = TimeSpan.FromSeconds(30),
                    MaxRetries = 1,
                });
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            var models = await Task.Run(() => provider.ListModels(cts.Token), cts.Token);
            return (true, models ?? new List<string>(), null, 200);
        }
        catch (Exception ex)
        {
            return (false, new List<string>(), ex.Message, 200);
        }
        finally
        {
            try { handler?.Dispose(); } catch { }
        }
    }

    async Task HandleHostedTest(HttpContext ctx, JsonObject body)
    {
        var (ok, models, err, status) = await TestHostedModelsAsync(body, ctx.RequestAborted);
        var resp = new JsonObject { ["ok"] = ok, ["models"] = Js.StrArr(models) };
        if (err != null) resp["error"] = err;
        await SendJson(ctx, status, resp);
    }
}
