using System.Globalization;
using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness.Desktop;

/// <summary>Preset endpoint configuration for the Hosted Agents panel (P-14).</summary>
public readonly record struct HostedPreset(string Id, string Label, string Provider, string BaseUrl, int ContextWindow, int MaxOutputTokens);

/// <summary>Formatted context-usage pill for one hosted agent.</summary>
public readonly record struct HostedContextSummary(long Used, long Window, int Percent, string Level, string Text);

/// <summary>Pure Avalonia-free helpers for the Desktop Hosted Agents UI (P-14) and P-21 Team model groups.</summary>
public static class HostedPanelHelpers
{
    public static readonly HostedPreset[] Presets =
    {
        new("custom", "Custom", "openai", "", 32768, 4096),
        new("openai", "OpenAI (api.openai.com)", "openai", "https://api.openai.com/v1", 128000, 4096),
        new("anthropic", "Anthropic (api.anthropic.com)", "anthropic", "https://api.anthropic.com/v1", 200000, 8192),
        new("openrouter", "OpenRouter (openrouter.ai)", "openai", "https://openrouter.ai/api/v1", 128000, 4096),
        new("ollama", "Ollama (localhost:11434)", "openai", "http://localhost:11434/v1", 32768, 4096),
        new("lmstudio", "LM Studio (localhost:1234)", "openai", "http://localhost:1234/v1", 32768, 4096),
    };

    public static HostedPreset? FindPreset(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        foreach (var p in Presets) if (string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) return p;
        return null;
    }

    public static string DetectPresetId(string provider, string baseUrl)
    {
        var p = (provider ?? "").Trim().ToLowerInvariant();
        var u = (baseUrl ?? "").Trim().TrimEnd('/').ToLowerInvariant();
        foreach (var pr in Presets)
        {
            if (pr.Id == "custom") continue;
            if (pr.Provider == p && pr.BaseUrl.ToLowerInvariant() == u) return pr.Id;
        }
        return "custom";
    }

    public static string FormatTokens(long n)
    {
        if (n < 0) n = 0;
        if (n >= 1_000_000) return (n / 1_000_000.0).ToString("0.0", CultureInfo.InvariantCulture) + "M";
        if (n >= 10_000) return (n / 1_000.0).ToString("0", CultureInfo.InvariantCulture) + "k";
        if (n >= 1_000) return (n / 1_000.0).ToString("0.0", CultureInfo.InvariantCulture) + "k";
        return n.ToString(CultureInfo.InvariantCulture);
    }

    public static HostedContextSummary? FormatContext(JsonObject agent)
    {
        if (agent?["context"] is not JsonObject c) return null;
        var win = (long)Js.NumOr(c["window"], 0);
        if (win <= 0) return null;
        var used = Math.Max(0, (long)Js.NumOr(c["used"], 0));
        var pct = (int)Math.Clamp(Math.Round(used * 100.0 / win), 0, 100);
        var lvl = pct >= 90 ? "hot" : pct >= 70 ? "warn" : "";
        return new HostedContextSummary(used, win, pct, lvl, $"{FormatTokens(used)}/{FormatTokens(win)} \u00b7 {pct}%");
    }

    public static string FormatUsage(JsonObject usage)
    {
        if (usage == null) return "";
        var inp = (long)Js.NumOr(usage["inputTokens"], 0);
        var outp = (long)Js.NumOr(usage["outputTokens"], 0);
        var cached = (long)Js.NumOr(usage["cachedInputTokens"], 0);
        var reqs = (long)Js.NumOr(usage["requests"], 0);
        return Loc.F("Tokens: in {0} \u00b7 out {1} \u00b7 cached {2} \u00b7 reqs {3}",
            FormatTokens(inp), FormatTokens(outp), FormatTokens(cached), reqs);
    }

    public static (JsonObject payload, string error) BuildSavePayload(
        string name, string role, string provider, string baseUrl, string model,
        string effort, string ctxText, string maxOutText, string maxStepsText,
        bool enabled, string rawKey, bool clearSavedKey)
    {
        var nm = (name ?? "").Trim().ToLowerInvariant();
        if (nm.Length == 0) return (null, Loc.T("Name is required"));
        var md = (model ?? "").Trim();
        if (md.Length == 0) return (null, Loc.T("Model is required"));

        int ParseInt(string s, int fallback, int min, int max)
            => int.TryParse((s ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, min, max) : fallback;

        var eff = (effort ?? "").Trim().ToLowerInvariant();
        var body = new JsonObject
        {
            ["name"] = nm,
            ["role"] = (role ?? "").Trim(),
            ["provider"] = string.IsNullOrWhiteSpace(provider) ? "openai" : provider.Trim().ToLowerInvariant(),
            ["baseUrl"] = (baseUrl ?? "").Trim(),
            ["model"] = md,
            ["effort"] = eff.Length > 0 ? eff : null,
            ["contextWindow"] = ParseInt(ctxText, 32768, 1024, 2_000_000),
            ["maxOutputTokens"] = ParseInt(maxOutText, 4096, 256, 200_000),
            ["maxSteps"] = ParseInt(maxStepsText, 40, 1, 200),
            ["enabled"] = enabled,
        };
        var k = (rawKey ?? "").Trim();
        if (k.Length > 0) body["key"] = k;
        else if (clearSavedKey) body["key"] = "";
        return (body, null);
    }

    /// <summary>P-25: formats TTFT and tokens/sec telemetry into a concise pill string (empty when unavailable).</summary>
    public static string FormatTelemetry(JsonObject telemetry)
    {
        if (telemetry == null) return "";
        var ttft = (long)Js.NumOr(telemetry["ttftMs"], 0);
        var tps = Js.NumOr(telemetry["tokensPerSec"], 0);
        var parts = new List<string>(2);
        if (ttft > 0)
            parts.Add(ttft >= 1000
                ? "TTFT " + (ttft / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "s"
                : $"TTFT {ttft}ms");
        if (tps > 0)
            parts.Add(tps.ToString("0.0", CultureInfo.InvariantCulture) + " tok/s");
        return string.Join(" \u00b7 ", parts);
    }

    /// <summary>P-25: human phase label ("thinking", "streaming", "tool: read_file", or fallback state).</summary>
    /// <summary>P-40/P-41: Compact 1-line HUD summary for Desktop &amp; Web topbar pill.</summary>
    public static string FormatTelemetryHud(JsonObject tel)
    {
        if (tel == null) return "";
        var timing = tel["timing"] as JsonObject;
        var usage = tel["usage"] as JsonObject;
        var io = tel["io"] as JsonObject;
        var parts = new List<string>();
        var thinkMs = (long)Js.NumOr(timing?["modelThinkTimeMs"], 0);
        var toolMs = (long)Js.NumOr(timing?["toolTimeMs"], 0);
        var rate60 = (int)Js.NumOr(timing?["rate60s"], 0);
        var inFl = (int)Js.NumOr(timing?["inFlight"], 0);
        var cachePct = Js.NumOr(usage?["cacheHitPct"], 0);
        var cost = Js.NumOr(usage?["estimatedCostUsd"], 0);
        var calls = (int)Js.NumOr(io?["callsCount"], 0);
        if (inFl > 0) parts.Add(Loc.F("{0} active", inFl));
        if (thinkMs > 0 || toolMs > 0) parts.Add(Loc.F("Think {0}s · Tools {1}s", $"{thinkMs / 1000.0:0.0}", $"{toolMs / 1000.0:0.0}"));
        else if (calls > 0) parts.Add(Loc.F("{0} calls", calls));
        if (rate60 > 0) parts.Add($"{rate60}/m");
        if (cachePct > 0) parts.Add(Loc.F("Cache {0}%", $"{cachePct:0.#}"));
        if (cost >= 0.0005) parts.Add($"${cost:0.###}");
        return string.Join(" · ", parts);
    }

    public static string FormatPhase(string phase, string currentTool, string fallbackState)
    {
        var p = (phase ?? "").Trim().ToLowerInvariant();
        if (p == "tool" && !string.IsNullOrWhiteSpace(currentTool))
            return $"{Loc.T("tool")}: {currentTool}";
        if (p is "thinking" or "streaming" or "tool")
            return Loc.T(p);
        return Loc.T(string.IsNullOrWhiteSpace(fallbackState) ? "stopped" : fallbackState);
    }

    /// <summary>Filters top-level team agents, excluding P-21 model sub-slots (which belong under their parent's model-group block).</summary>
    public static List<JsonObject> TopLevelAgents(JsonArray agents) =>
        (agents ?? new JsonArray()).OfType<JsonObject>()
            .Where(a => Js.Str(a["parent"]).Length == 0)
            .ToList();
}
