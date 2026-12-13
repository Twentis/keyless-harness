using System.Text.Json.Nodes;
using KeylessHarness.Core;
using KeylessHarness.Llm;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-27: Honest ASCII/Cyrillic token estimation, ContextSnapshot breakdown and semantic LLM compaction.</summary>
public class ContextCompactionTests
{
    sealed class SummaryProvider : ILlmProvider
    {
        public string Id => "openai";
        public readonly Func<LlmRequest, LlmReply> Fn;
        public readonly List<LlmRequest> Requests = new();
        public SummaryProvider(Func<LlmRequest, LlmReply> fn) => Fn = fn;
        public Task<LlmReply> Complete(LlmRequest req, CancellationToken ct)
        {
            Requests.Add(req);
            return Task.FromResult(Fn(req));
        }
        public Task<List<string>> ListModels(CancellationToken ct) => Task.FromResult(new List<string> { "mock" });
    }

    [Fact]
    public void EstimateTokens_counts_ascii_at_4_chars_and_cyrillic_at_2_chars_per_token()
    {
        Assert.Equal(0, App.EstimateTokens(""));
        Assert.Equal(0, App.EstimateTokens(null));
        Assert.Equal(250, App.EstimateTokens(new string('a', 1000)));
        Assert.Equal(500, App.EstimateTokens(new string('а', 1000))); // Cyrillic: ~2 chars/token (2x ASCII weight)
        Assert.Equal(300, App.EstimateTokens(new string('x', 400) + new string('я', 400))); // 100 + 200
    }

    [Fact]
    public void ContextSnapshot_includes_prompt_and_tools_breakdown_and_reflects_code_mode_savings()
    {
        using var env = new TestApp();
        env.history.Add(new JsonObject { ["type"] = "user", ["text"] = "Привет мир!" });

        env.ApplySettings(new JsonObject { ["codeMode"] = "off" }, persist: false, silent: true);
        var snapOff = env.ContextSnapshot();
        var bdOff = snapOff["breakdown"] as JsonObject;
        Assert.NotNull(bdOff);
        var promptTok = (int)Js.Num(bdOff!["promptTokens"]);
        var toolsTokOff = (int)Js.Num(bdOff["toolsTokens"]);
        var toolsCntOff = (int)Js.Num(bdOff["toolsCount"]);
        Assert.True(promptTok > 100, $"Expected AGENT_PROMPT tokens > 100, got {promptTok}");
        Assert.True(toolsTokOff > 500, $"Expected tools/list schema tokens > 500, got {toolsTokOff}");
        Assert.Equal((int)Js.Num(snapOff["approxTokens"]) + (int)Js.Num(snapOff["overheadTokens"]), (int)Js.Num(snapOff["totalTokens"]));

        // Strict Code Mode hides direct tools behind search_tools/execute_code -> much lower toolsTokens!
        env.ApplySettings(new JsonObject { ["codeMode"] = "strict" }, persist: false, silent: true);
        var snapStrict = env.ContextSnapshot();
        var bdStrict = (JsonObject)snapStrict["breakdown"]!;
        Assert.True((int)Js.Num(bdStrict["toolsCount"]) < toolsCntOff);
        Assert.True((int)Js.Num(bdStrict["toolsTokens"]) < toolsTokOff);
    }

    [Fact]
    public async Task CompactHostedContextIfNeededAsync_summarizes_older_turns_and_preserves_recent_turn()
    {
        using var env = new TestApp();
        var prov = new SummaryProvider(_ => new LlmReply
        {
            Text = "1. Goal: refactor auth\n2. Files: src/Auth.cs\n3. Done: added tests\n4. Next: deploy",
            Usage = new LlmUsage { InputTokens = 400, OutputTokens = 35 },
        });
        env.HostedProviderFactory = (_, _) => prov;
        var (ok, err, rt) = env.SaveHostedAgent(new JsonObject
        {
            ["name"] = "compactor",
            ["provider"] = "openai",
            ["model"] = "mock",
            ["contextWindow"] = 10000,
            ["enabled"] = false,
        });
        Assert.True(ok, err);

        // Add 5 turns so turns 0..1 get summarized and recent 3 turns remain intact
        for (int i = 0; i < 5; i++)
        {
            rt.TurnStarts.Add(rt.Messages.Count);
            rt.Messages.Add(new LlmMsg { Role = "user", Text = $"Turn {i} request about src/Auth.cs" });
            rt.Messages.Add(new LlmMsg { Role = "assistant", Text = $"Turn {i} reply completed." });
        }
        rt.LastInputTokens = 9000; // 90% >= 85% threshold

        var compacted = await env.CompactHostedContextIfNeededAsync(rt, "sys", new List<LlmTool>(), CancellationToken.None);

        Assert.True(compacted);
        Assert.Single(prov.Requests);
        Assert.Equal(1, rt.Compactions);
        Assert.Equal(0, rt.LastInputTokens);
        Assert.Contains("Compacted context summary", rt.Messages[0].Text);
        Assert.Contains("src/Auth.cs", rt.Messages[0].Text);
        // Recent turn 4 is still preserved verbatim
        Assert.Contains(rt.Messages, m => m.Text == "Turn 4 request about src/Auth.cs");
        // Older turn 0 was replaced by the summary
        Assert.DoesNotContain(rt.Messages, m => m.Text == "Turn 0 request about src/Auth.cs");
    }

    [Fact]
    public async Task CompactHostedContextIfNeededAsync_falls_back_to_trim_if_summary_provider_fails()
    {
        using var env = new TestApp();
        env.HostedProviderFactory = (_, _) => new SummaryProvider(_ => throw new LlmException(500, "overload"));
        var (ok, err, rt) = env.SaveHostedAgent(new JsonObject
        {
            ["name"] = "fallbackbot",
            ["provider"] = "openai",
            ["model"] = "mock",
            ["contextWindow"] = 10000,
            ["enabled"] = false,
        });
        Assert.True(ok, err);

        for (int i = 0; i < 4; i++)
        {
            rt.TurnStarts.Add(rt.Messages.Count);
            rt.Messages.Add(new LlmMsg { Role = "user", Text = $"Old msg {i}" });
            rt.Messages.Add(new LlmMsg { Role = "assistant", Text = $"Old ans {i}" });
        }
        rt.LastInputTokens = 9200;

        var changed = await env.CompactHostedContextIfNeededAsync(rt, "sys", new List<LlmTool>(), CancellationToken.None);

        Assert.True(changed);
        Assert.Equal(0, rt.Compactions); // fell back to deterministic trim
        Assert.DoesNotContain(rt.Messages, m => m.Text == "Old msg 0");
        Assert.Contains(rt.Messages, m => m.Text == "Old msg 3");
    }
}
