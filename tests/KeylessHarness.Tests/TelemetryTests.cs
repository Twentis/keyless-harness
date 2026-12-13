using System.Text.Json.Nodes;
using KeylessHarness.Core;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-40 &amp; P-41 + P-28 UX: MCP Context I/O Ledger, Think/Tool time, rates, Cache Hit %, cost &amp; HUD/Turn Inspector.</summary>
public class TelemetryTests
{
    [Fact]
    public void CacheHitPct_and_EstimateCostUsd_follow_provider_tariffs_and_zero_for_local_models()
    {
        Assert.Equal(0.0, App.ComputeCacheHitPct(0, 0));
        Assert.Equal(75.0, App.ComputeCacheHitPct(1000, 750));
        Assert.Equal(100.0, App.ComputeCacheHitPct(500, 999)); // clamped

        // Claude Sonnet 4: $3/M uncached, $0.30/M cached, $15/M output
        var costSonnet = App.EstimateCostUsd("claude-sonnet-4-20250514", 1_000_000, 500_000, 100_000);
        // 0.5M * 3 + 0.5M * 0.30 + 0.1M * 15 = 1.5 + 0.15 + 1.5 = 3.15
        Assert.Equal(3.15, costSonnet, 3);

        // Local Ollama model = $0
        Assert.Equal(0.0, App.EstimateCostUsd("llama3.2:latest", 500_000, 100_000, 50_000));
        Assert.Equal(0.0, App.EstimateCostUsd("qwen2.5-coder:32b", 500_000, 0, 50_000));
    }

    [Fact]
    public async Task Telemetry_records_mcp_io_ledger_code_mode_savings_rates_and_turns()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();

        // Trigger tools/list and CallTool
        await env.HandleRpc(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list" }, new ToolCtx());
        await env.CallTool("get_instructions", new JsonObject(), new ToolCtx());
        await Task.Delay(70); // measurable Model Think Time (> 50ms)
        await env.CallTool("list_dir", new JsonObject { ["path"] = "." }, new ToolCtx());

        var snap = env.Snapshot();
        Assert.NotNull(snap["handoff"]);
        var tel = snap["telemetry"] as JsonObject;
        Assert.NotNull(tel);

        var io = tel["io"] as JsonObject;
        var timing = tel["timing"] as JsonObject;
        var turns = tel["turns"] as JsonArray;
        Assert.NotNull(io);
        Assert.NotNull(timing);
        Assert.NotNull(turns);

        Assert.True(Js.Num(io["toolsListBytes"]) > 0);
        Assert.True(Js.Num(io["fullToolsBytes"]) >= Js.Num(io["toolsListBytes"]));
        Assert.True(Js.Num(io["instructionsBytes"]) > 0);
        Assert.True(Js.Num(io["callsCount"]) >= 2);
        Assert.True(Js.Num(timing["rate10s"]) >= 2);
        Assert.True(Js.Num(timing["rate60s"]) >= 2);
        Assert.Equal(0, (int)Js.Num(timing["inFlight"]));
        Assert.True(Js.Num(timing["modelThinkTimeMs"]) >= 50);
        Assert.True(turns.Count >= 2);
        Assert.NotEmpty(io["topHeavy"] as JsonArray);

        var was = Loc.Lang;
        Loc.Lang = "en"; // the HUD goes through the dictionary now; the machine language must not decide this test
        try
        {
            var hud = HostedPanelHelpers.FormatTelemetryHud(tel);
            Assert.NotEmpty(hud);
            Assert.Contains("Think", hud);
        }
        finally { Loc.Lang = was; }
    }

    [Fact]
    public void Desktop_and_Web_wire_telemetry_hud_turn_inspector_and_asleep_banner()
    {
        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));
        var panels = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Panels.cs"));
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        var ru = File.ReadAllText(T.RepoFile("src/KeylessHarness/Resources/ru.json"));

        Assert.Contains("Panels.Telemetry(_app, this)", mw);
        Assert.Contains("\"asleep\" => Banner(", mw);
        Assert.Contains("public static PanelSpec Telemetry(", panels);
        Assert.Contains("id=\"hudPill\"", ui);
        Assert.Contains("id=\"telemetrySec\"", ui);
        Assert.Contains("id=\"asleepBanner\"", ui);
        Assert.Contains("Telemetry & Turn Inspector", ru);
    }
}
