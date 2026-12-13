using System.Text.Json.Nodes;
using KeylessHarness.Core;
using KeylessHarness.Desktop;
using KeylessHarness.Llm;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-14 (part 3a) Desktop Hosted Agents UI &amp; helpers + P-21 Desktop Team filtering/routes.</summary>
public class HostedUiTests
{
    sealed class FakeListProvider : ILlmProvider
    {
        public string Id => "fake";
        readonly List<string> _models;
        public FakeListProvider(params string[] models) => _models = models.ToList();
        public Task<LlmReply> Complete(LlmRequest req, CancellationToken ct) => Task.FromResult(new LlmReply { Text = "ok" });
        public Task<List<string>> ListModels(CancellationToken ct) => Task.FromResult(_models);
    }

    [Fact]
    public void Presets_match_documented_endpoints_and_roundtrip_detection()
    {
        Assert.Equal("openai", HostedPanelHelpers.DetectPresetId("openai", "https://api.openai.com/v1"));
        Assert.Equal("anthropic", HostedPanelHelpers.DetectPresetId("anthropic", "https://api.anthropic.com/v1/"));
        Assert.Equal("openrouter", HostedPanelHelpers.DetectPresetId("openai", "https://openrouter.ai/api/v1"));
        Assert.Equal("ollama", HostedPanelHelpers.DetectPresetId("openai", "http://localhost:11434/v1"));
        Assert.Equal("lmstudio", HostedPanelHelpers.DetectPresetId("openai", "http://localhost:1234/v1"));
        Assert.Equal("custom", HostedPanelHelpers.DetectPresetId("openai", "http://192.168.1.5:8000/v1"));
    }

    [Fact]
    public void Token_and_context_formatters_classify_normal_warn_and_hot_levels()
    {
        Assert.Equal("512", HostedPanelHelpers.FormatTokens(512));
        Assert.Equal("1.5k", HostedPanelHelpers.FormatTokens(1500));
        Assert.Equal("32k", HostedPanelHelpers.FormatTokens(32000));
        Assert.Equal("1.2M", HostedPanelHelpers.FormatTokens(1_200_000));

        var ok = HostedPanelHelpers.FormatContext(new JsonObject { ["context"] = new JsonObject { ["used"] = 8000, ["window"] = 32000 } });
        Assert.NotNull(ok);
        Assert.Equal("", ok!.Value.Level);
        Assert.Equal(25, ok.Value.Percent);
        Assert.Contains("8.0k/32k", ok.Value.Text);

        var warn = HostedPanelHelpers.FormatContext(new JsonObject { ["context"] = new JsonObject { ["used"] = 24000, ["window"] = 32000 } });
        Assert.Equal("warn", warn!.Value.Level);

        var hot = HostedPanelHelpers.FormatContext(new JsonObject { ["context"] = new JsonObject { ["used"] = 30000, ["window"] = 32000 } });
        Assert.Equal("hot", hot!.Value.Level);

        var usage = HostedPanelHelpers.FormatUsage(new JsonObject { ["inputTokens"] = 12000, ["outputTokens"] = 3400, ["cachedInputTokens"] = 5000, ["requests"] = 7 });
        Assert.Contains("12k", usage);
        Assert.Contains("3.4k", usage);
        Assert.Contains("7", usage);
    }

    [Fact]
    public void BuildSavePayload_validates_required_fields_clamps_numbers_and_handles_key_keep_or_clear()
    {
        var (bad1, err1) = HostedPanelHelpers.BuildSavePayload("", "", "openai", "", "gpt-5", "", "32768", "4096", "40", true, "", false);
        Assert.Null(bad1);
        Assert.NotNull(err1);

        var (bad2, err2) = HostedPanelHelpers.BuildSavePayload("bot", "", "openai", "", "", "", "32768", "4096", "40", true, "", false);
        Assert.Null(bad2);
        Assert.NotNull(err2);

        // Leave key blank with clearSavedKey=false -> key omitted (keeps saved key)
        var (keep, keepErr) = HostedPanelHelpers.BuildSavePayload("LocalBot", "helper", "openai", "http://localhost:11434/v1", "qwen2.5", "high", "50", "9999999", "0", true, "", false);
        Assert.Null(keepErr);
        Assert.NotNull(keep);
        Assert.Equal("localbot", Js.Str(keep!["name"]));
        Assert.False(keep.ContainsKey("key"));
        Assert.Equal(1024, (int)Js.Num(keep["contextWindow"]));
        Assert.Equal(200_000, (int)Js.Num(keep["maxOutputTokens"]));
        Assert.Equal(1, (int)Js.Num(keep["maxSteps"]));

        // clearSavedKey=true -> explicit empty string clears stored key
        var (cleared, clrErr) = HostedPanelHelpers.BuildSavePayload("localbot", "", "openai", "", "qwen2.5", "", "32768", "4096", "40", false, "", true);
        Assert.Null(clrErr);
        Assert.True(cleared!.ContainsKey("key"));
        Assert.Equal("", Js.Str(cleared["key"]));
    }

    [Fact]
    public void TopLevelAgents_excludes_p21_model_sub_slots()
    {
        var arr = new JsonArray
        {
            new JsonObject { ["name"] = "codex", ["parent"] = null },
            new JsonObject { ["name"] = "codex:gpt-5", ["parent"] = "codex", ["modelTag"] = "gpt-5" },
            new JsonObject { ["name"] = "reviewer", ["parent"] = "" },
        };
        var top = HostedPanelHelpers.TopLevelAgents(arr);
        Assert.Equal(2, top.Count);
        Assert.Equal(new[] { "codex", "reviewer" }, top.Select(x => Js.Str(x["name"])).ToArray());
    }

    [Fact]
    public async Task TestHostedModelsAsync_returns_provider_models_and_validates_inputs()
    {
        using var env = new TestApp();
        env.HostedProviderFactory = (_, _) => new FakeListProvider("qwen2.5-coder:14b", "llama3.3");

        var (ok, models, err, status) = await env.TestHostedModelsAsync(new JsonObject
        {
            ["provider"] = "openai",
            ["baseUrl"] = "http://localhost:11434/v1",
        });
        Assert.True(ok, err);
        Assert.Equal(200, status);
        Assert.Equal(new[] { "qwen2.5-coder:14b", "llama3.3" }, models);

        var (badOk, _, badErr, badStatus) = await env.TestHostedModelsAsync(new JsonObject
        {
            ["provider"] = "bogus-provider",
            ["baseUrl"] = "http://localhost:11434/v1",
        });
        Assert.False(badOk);
        Assert.Equal(400, badStatus);
        Assert.NotNull(badErr);
    }

    [Fact]
    public void Panels_wires_HostedAgents_with_OnBack_and_P21_team_controls()
    {
        var panels = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Panels.cs"));
        Assert.Contains("public static PanelSpec HostedAgents(KeylessHarness.App app, IPanelHost host)", panels);
        Assert.Contains("host.OpenPanel(HostedAgents(app, host))", panels);
        Assert.Contains("app.TestHostedModelsAsync(req)", panels);
        Assert.Contains("OnBack = () => { if (!formBox.IsVisible) return false; ShowList(); return true; }", panels);
        Assert.Contains("HostedPanelHelpers.TopLevelAgents(rawAgents)", panels);
        Assert.Contains("Multi-model MCP key (distribute models on one key)", panels);
        Assert.Contains("app.ConfigureModelGroup(", panels);
        Assert.Contains("app.SelectActiveModel(", panels);
        Assert.Contains("app.RemoveModelSlot(", panels);
    }

    [Fact]
    public void FormatTelemetry_and_FormatPhase_handle_ms_seconds_toks_and_live_phases()
    {
        Assert.Equal("", HostedPanelHelpers.FormatTelemetry(null));
        Assert.Equal("TTFT 85ms \u00b7 53.7 tok/s", HostedPanelHelpers.FormatTelemetry(new JsonObject { ["ttftMs"] = 85, ["tokensPerSec"] = 53.7 }));
        Assert.Equal("TTFT 1.4s \u00b7 12.0 tok/s", HostedPanelHelpers.FormatTelemetry(new JsonObject { ["ttftMs"] = 1400, ["tokensPerSec"] = 12.0 }));

        Assert.Contains("read_file", HostedPanelHelpers.FormatPhase("tool", "read_file", "working"));
        Assert.False(string.IsNullOrWhiteSpace(HostedPanelHelpers.FormatPhase("streaming", null, "working")));
        Assert.False(string.IsNullOrWhiteSpace(HostedPanelHelpers.FormatPhase("thinking", null, "working")));
    }

    [Fact]
    public void Desktop_and_Web_wire_live_agent_stream_bubble_and_telemetry()
    {
        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));
        var panels = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Panels.cs"));
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));

        Assert.Contains("if (type == \"agent_stream\") { if (!replay) ApplyAgentStream(ev); return; }", mw);
        Assert.Contains("if (type == \"agent\") ClearStreamBubble();", mw);
        Assert.Contains("HostedPanelHelpers.FormatTelemetry(h[\"telemetry\"] as JsonObject)", mw);
        Assert.Contains("HostedPanelHelpers.FormatTelemetry(h[\"telemetry\"] as JsonObject)", panels);
        Assert.Contains("case 'agent_stream':", ui);
        Assert.Contains("function hostedTelemetryLine(tel)", ui);
        Assert.Contains("function hostedPhaseLabel(h)", ui);
    }
}

