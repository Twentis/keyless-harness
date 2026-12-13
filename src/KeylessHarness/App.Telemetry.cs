using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness;

/// <summary>
/// P-40 &amp; P-41: MCP Context I/O Ledger (tools/list, get_instructions, CallTool weights, Code Mode savings),
/// Model Think Time vs Tool Time, sliding-window traffic rates (rate10s/rate60s/inFlight),
/// Cache Hit %, cached/uncached/output breakdown, tariff-based session cost &amp; Turn Inspector.
/// </summary>
public partial class App
{
    public sealed record ModelTariff(string Prefix, double InputPerM, double CachedInputPerM, double OutputPerM);

    public sealed class IoLedgerEntry
    {
        public int Seq;
        public long At;
        public string Agent = "";
        public string Tool = "";
        public int ReqBytes;
        public int ResBytes;
        public int ReqTokens;
        public int ResTokens;
        public long DurationMs;
        public long ThinkBeforeMs;
        public bool IsError;
    }

    public sealed class ToolTelemetryHandle
    {
        public string Tool = "";
        public string Agent = "";
        public long StartedAt;
        public int ReqBytes;
        public int ReqTokens;
        public long ThinkBeforeMs;
    }

    const int TURN_LOG_CAP = 200;
    const long THINK_MIN_MS = 50;
    const long THINK_MAX_MS = 120_000;

    readonly object telemetryGate = new();
    readonly List<IoLedgerEntry> turnLog = new();
    readonly List<long> callTimestamps = new();
    readonly Dictionary<string, (int count, long bytes, long durMs)> toolAgg = new(StringComparer.Ordinal);
    int telemetrySeq;
    int telemetryInFlight;
    long telemetryToolTimeMs;
    long telemetryThinkTimeMs;
    long telemetryLastToolEndAt;
    long telemetryToolsListBytes;
    long telemetryFullToolsBytes;
    long telemetryInstructionsBytes;
    long telemetryTotalCallBytes;
    long telemetryTotalCallTokens;
    int telemetryTotalCalls;

    static readonly ModelTariff[] ModelTariffs =
    {
        new("claude-opus-4", 15.0, 1.50, 75.0),
        new("claude-3-opus", 15.0, 1.50, 75.0),
        new("claude-sonnet-4", 3.0, 0.30, 15.0),
        new("claude-3-7-sonnet", 3.0, 0.30, 15.0),
        new("claude-3-5-sonnet", 3.0, 0.30, 15.0),
        new("claude-haiku-4", 0.80, 0.08, 4.0),
        new("claude-3-5-haiku", 0.80, 0.08, 4.0),
        new("gpt-5", 1.25, 0.125, 10.0),
        new("gpt-4.1-mini", 0.40, 0.10, 1.60),
        new("gpt-4.1-nano", 0.10, 0.025, 0.40),
        new("gpt-4.1", 2.00, 0.50, 8.00),
        new("gpt-4o-mini", 0.15, 0.075, 0.60),
        new("gpt-4o", 2.50, 1.25, 10.0),
        new("o4-mini", 1.10, 0.275, 4.40),
        new("o3-mini", 1.10, 0.55, 4.40),
        new("o3", 2.00, 0.50, 8.00),
        new("gemini-2.5-pro", 1.25, 0.31, 10.0),
        new("gemini-2.5-flash", 0.15, 0.0375, 0.60),
        new("deepseek-reasoner", 0.55, 0.14, 2.19),
        new("deepseek-chat", 0.27, 0.07, 1.10),
        new("qwen", 0.0, 0.0, 0.0),
        new("llama", 0.0, 0.0, 0.0),
        new("mistral", 0.0, 0.0, 0.0),
        new("gemma", 0.0, 0.0, 0.0),
    };

    public static ModelTariff LookupTariff(string model)
    {
        var m = (model ?? "").Trim().ToLowerInvariant();
        if (m.Contains('/')) m = m[(m.LastIndexOf('/') + 1)..];
        if (m.Contains(':')) m = m[..m.IndexOf(':')]; // local Ollama tag like llama3.2:latest
        foreach (var t in ModelTariffs)
            if (m.StartsWith(t.Prefix, StringComparison.Ordinal)) return t;
        return new ModelTariff("unknown", 0.0, 0.0, 0.0);
    }

    public static double ComputeCacheHitPct(long inputTokens, long cachedInputTokens)
    {
        if (inputTokens <= 0 || cachedInputTokens <= 0) return 0.0;
        var clamped = Math.Min(inputTokens, cachedInputTokens);
        return Math.Round(100.0 * clamped / inputTokens, 1);
    }

    public static double EstimateCostUsd(string model, long inputTokens, long cachedInputTokens, long outputTokens)
    {
        var tariff = LookupTariff(model);
        if (tariff.InputPerM <= 0 && tariff.OutputPerM <= 0) return 0.0;
        var cached = Math.Max(0, Math.Min(inputTokens, cachedInputTokens));
        var uncached = Math.Max(0, inputTokens - cached);
        var outTok = Math.Max(0, outputTokens);
        var usd = (uncached * tariff.InputPerM + cached * tariff.CachedInputPerM + outTok * tariff.OutputPerM) / 1_000_000.0;
        return Math.Round(usd, 6);
    }

    public void RecordToolsListIo(JsonNode listResult)
    {
        var actualBytes = Encoding.UTF8.GetByteCount(Js.Stringify(listResult));
        var fullArr = Js.Arr(TOOLS.Select(t => (JsonNode)new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["inputSchema"] = t.InputSchema.DeepClone() }));
        var fullBytes = Encoding.UTF8.GetByteCount(Js.Stringify(new JsonObject { ["tools"] = fullArr }));
        lock (telemetryGate)
        {
            telemetryToolsListBytes = actualBytes;
            telemetryFullToolsBytes = Math.Max(fullBytes, actualBytes);
        }
    }

    public ToolTelemetryHandle BeginToolTelemetry(string name, JsonObject input)
    {
        var now = Js.Now();
        var reqJson = Js.Stringify(input ?? new JsonObject());
        var reqBytes = Encoding.UTF8.GetByteCount(reqJson);
        var reqTokens = EstimateTokens(reqJson);
        long thinkMs = 0;

        lock (telemetryGate)
        {
            telemetryInFlight++;
            callTimestamps.Add(now);
            PruneCallTimestamps(now);
            if (name != "wait_for_user_message" && telemetryLastToolEndAt > 0)
            {
                var gap = now - telemetryLastToolEndAt;
                if (gap >= THINK_MIN_MS && gap <= THINK_MAX_MS)
                {
                    thinkMs = gap;
                    telemetryThinkTimeMs += gap;
                }
            }
        }

        return new ToolTelemetryHandle
        {
            Tool = name ?? "",
            Agent = Cur?.Name ?? "",
            StartedAt = now,
            ReqBytes = reqBytes,
            ReqTokens = reqTokens,
            ThinkBeforeMs = thinkMs,
        };
    }

    public void EndToolTelemetry(ToolTelemetryHandle h, string resultText, bool isError)
    {
        if (h == null) return;
        var now = Js.Now();
        var durMs = Math.Max(0, now - h.StartedAt);
        var text = resultText ?? "";
        var resBytes = Encoding.UTF8.GetByteCount(text);
        var resTokens = EstimateTokens(text);

        lock (telemetryGate)
        {
            telemetryInFlight = Math.Max(0, telemetryInFlight - 1);
            if (h.Tool != "wait_for_user_message")
            {
                telemetryToolTimeMs += durMs;
                telemetryLastToolEndAt = now;
            }
            if (h.Tool == "get_instructions")
                telemetryInstructionsBytes += resBytes;

            telemetryTotalCalls++;
            telemetryTotalCallBytes += h.ReqBytes + resBytes;
            telemetryTotalCallTokens += h.ReqTokens + resTokens;

            toolAgg.TryGetValue(h.Tool, out var prev);
            toolAgg[h.Tool] = (prev.count + 1, prev.bytes + h.ReqBytes + resBytes, prev.durMs + durMs);

            turnLog.Add(new IoLedgerEntry
            {
                Seq = ++telemetrySeq,
                At = now,
                Agent = h.Agent,
                Tool = h.Tool,
                ReqBytes = h.ReqBytes,
                ResBytes = resBytes,
                ReqTokens = h.ReqTokens,
                ResTokens = resTokens,
                DurationMs = durMs,
                ThinkBeforeMs = h.ThinkBeforeMs,
                IsError = isError,
            });
            if (turnLog.Count > TURN_LOG_CAP)
                turnLog.RemoveRange(0, turnLog.Count - TURN_LOG_CAP);
        }
    }

    void PruneCallTimestamps(long now)
    {
        var cutoff = now - 60_000;
        while (callTimestamps.Count > 0 && callTimestamps[0] < cutoff)
            callTimestamps.RemoveAt(0);
    }

    public JsonObject TelemetrySnapshot()
    {
        var now = Js.Now();
        int rate10, rate60, inFlight, callsCount;
        long thinkMs, toolMs, listBytes, fullListBytes, instrBytes, totalCallBytes, totalCallTokens;
        List<IoLedgerEntry> recentTurns;
        List<IoLedgerEntry> topHeavy;
        List<(string tool, int count, long bytes, long durMs)> byTool;

        lock (telemetryGate)
        {
            PruneCallTimestamps(now);
            rate60 = callTimestamps.Count;
            rate10 = callTimestamps.Count(t => now - t <= 10_000);
            inFlight = telemetryInFlight;
            callsCount = telemetryTotalCalls;
            thinkMs = telemetryThinkTimeMs;
            toolMs = telemetryToolTimeMs;
            listBytes = telemetryToolsListBytes;
            fullListBytes = telemetryFullToolsBytes;
            instrBytes = telemetryInstructionsBytes;
            totalCallBytes = telemetryTotalCallBytes;
            totalCallTokens = telemetryTotalCallTokens;
            recentTurns = turnLog.TakeLast(40).ToList();
            topHeavy = turnLog.OrderByDescending(e => e.ReqBytes + e.ResBytes).Take(8).ToList();
            byTool = toolAgg.Select(kv => (kv.Key, kv.Value.count, kv.Value.bytes, kv.Value.durMs))
                .OrderByDescending(x => x.bytes).Take(12).ToList();
        }

        // Aggregate P-41 usage, cache hit %, cached/uncached/output & cost across Hosted Agents
        long sumIn = 0, sumCached = 0, sumOut = 0;
        double sumCost = 0.0;
        double maxCtxPct = 0.0;
        var byAgent = new JsonArray();
        foreach (var rt in hostedAgents)
        {
            var inp = Math.Max(0, rt.Usage.InputTokens);
            var cached = Math.Max(0, Math.Min(inp, rt.Usage.CachedInputTokens));
            var uncached = Math.Max(0, inp - cached);
            var outp = Math.Max(0, rt.Usage.OutputTokens);
            var cost = EstimateCostUsd(rt.Config.Model, inp, cached, outp);
            var ctxPct = rt.Config.ContextWindow > 0 ? Math.Round(100.0 * Math.Max(0, rt.LastInputTokens) / rt.Config.ContextWindow, 1) : 0.0;
            sumIn += inp;
            sumCached += cached;
            sumOut += outp;
            sumCost += cost;
            if (ctxPct > maxCtxPct) maxCtxPct = ctxPct;
            byAgent.Add(new JsonObject
            {
                ["name"] = rt.Config.Name,
                ["model"] = rt.Config.Model,
                ["phase"] = rt.Phase,
                ["inputTokens"] = inp,
                ["cachedTokens"] = cached,
                ["uncachedTokens"] = uncached,
                ["outputTokens"] = outp,
                ["cacheHitPct"] = ComputeCacheHitPct(inp, cached),
                ["contextWindow"] = rt.Config.ContextWindow,
                ["contextWindowPct"] = ctxPct,
                ["estimatedCostUsd"] = Math.Round(cost, 6),
                ["ttftMs"] = rt.LastTtftMs,
                ["tokensPerSec"] = rt.LastTokensPerSec,
            });
        }

        var sumUncached = Math.Max(0, sumIn - sumCached);
        var savedBytes = Math.Max(0, fullListBytes - listBytes);

        return new JsonObject
        {
            ["io"] = new JsonObject
            {
                ["codeMode"] = EffectiveCodeMode,
                ["toolsListBytes"] = listBytes,
                ["fullToolsBytes"] = fullListBytes,
                ["savedByCodeModeBytes"] = savedBytes,
                ["instructionsBytes"] = instrBytes,
                ["totalCallBytes"] = totalCallBytes,
                ["totalCallTokens"] = totalCallTokens,
                ["callsCount"] = callsCount,
                ["topHeavy"] = Js.Arr(topHeavy.Select(e => (JsonNode)new JsonObject
                {
                    ["seq"] = e.Seq,
                    ["tool"] = e.Tool,
                    ["agent"] = e.Agent,
                    ["bytes"] = e.ReqBytes + e.ResBytes,
                    ["tokens"] = e.ReqTokens + e.ResTokens,
                    ["durationMs"] = e.DurationMs,
                    ["isError"] = e.IsError,
                })),
                ["byTool"] = Js.Arr(byTool.Select(x => (JsonNode)new JsonObject
                {
                    ["tool"] = x.tool,
                    ["count"] = x.count,
                    ["bytes"] = x.bytes,
                    ["avgMs"] = x.count > 0 ? x.durMs / x.count : 0,
                })),
            },
            ["timing"] = new JsonObject
            {
                ["modelThinkTimeMs"] = thinkMs,
                ["toolTimeMs"] = toolMs,
                ["inFlight"] = inFlight,
                ["rate10s"] = rate10,
                ["rate60s"] = rate60,
            },
            ["usage"] = new JsonObject
            {
                ["inputTokens"] = sumIn,
                ["cachedTokens"] = sumCached,
                ["uncachedTokens"] = sumUncached,
                ["outputTokens"] = sumOut,
                ["cacheHitPct"] = ComputeCacheHitPct(sumIn, sumCached),
                ["contextWindowPct"] = maxCtxPct,
                ["estimatedCostUsd"] = Math.Round(sumCost, 6),
                ["byAgent"] = byAgent,
            },
            ["turns"] = Js.Arr(recentTurns.Select(e => (JsonNode)new JsonObject
            {
                ["seq"] = e.Seq,
                ["at"] = e.At,
                ["agent"] = e.Agent,
                ["tool"] = e.Tool,
                ["reqBytes"] = e.ReqBytes,
                ["resBytes"] = e.ResBytes,
                ["reqTokens"] = e.ReqTokens,
                ["resTokens"] = e.ResTokens,
                ["durationMs"] = e.DurationMs,
                ["thinkBeforeMs"] = e.ThinkBeforeMs,
                ["isError"] = e.IsError,
            })),
        };
    }
}
