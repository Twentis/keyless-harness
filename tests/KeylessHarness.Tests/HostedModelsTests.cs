using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using KeylessHarness.Llm;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-50: several models on one provider and key in one API agent, with the active one switched without a new agent or a restart.</summary>
public class HostedModelsTests
{
    static App.HostedRuntime Make(TestApp app, JsonArray models = null, string model = "qwen2.5-coder:14b")
    {
        var body = new JsonObject { ["name"] = "local", ["provider"] = "openai", ["baseUrl"] = "http://localhost:11434/v1", ["model"] = model, ["enabled"] = false };
        if (models != null) body["models"] = models;
        var (ok, err, rt) = app.SaveHostedAgent(body);
        Assert.True(ok, err);
        return rt;
    }

    [Fact]
    public void The_model_list_is_trimmed_unique_capped_and_always_has_the_active_model()
    {
        var l = App.HostedModelList(new JsonArray(" a ", "b", "a", "", "c"), "d");
        Assert.Equal(new[] { "d", "a", "b", "c" }, l);
        Assert.Equal(new[] { "x" }, App.HostedModelList(null, "x"));
        var many = new JsonArray(Enumerable.Range(0, 30).Select(i => (JsonNode)$"m{i}").ToArray());
        var capped = App.HostedModelList(many, "new");
        Assert.Equal(20, capped.Count);
        Assert.Equal("new", capped[0]);
        Assert.DoesNotContain(new string('z', 200), App.HostedModelList(new JsonArray(new string('z', 200)), "a"));
    }

    [Fact]
    public void An_old_agent_with_one_model_gets_a_list_of_that_model()
    {
        using var app = new TestApp();
        var rt = Make(app);
        Assert.Equal(new[] { "qwen2.5-coder:14b" }, rt.Config.Models);
        Assert.Equal(new[] { "qwen2.5-coder:14b" }, ((JsonArray)app.HostedAgentJson(rt)["models"]!).Select(x => Js.Str(x)));
    }

    [Fact]
    public void Saved_models_are_kept_in_the_config_and_in_the_snapshot()
    {
        using var app = new TestApp();
        Make(app, new JsonArray("llama3.3", "deepseek-r1:32b"));
        var saved = ((JsonArray)app.ReadConfig()["hostedAgents"]!)[0]!;
        Assert.Equal(new[] { "qwen2.5-coder:14b", "llama3.3", "deepseek-r1:32b" }, ((JsonArray)saved["models"]!).Select(x => Js.Str(x)));
        Assert.Null(saved["models"]!.AsArray().FirstOrDefault(x => Js.Str(x).Contains("dpapi")));
        // saving again without "models" keeps the list
        var (ok, err, rt) = app.SaveHostedAgent(new JsonObject { ["name"] = "local", ["model"] = "qwen2.5-coder:14b" });
        Assert.True(ok, err);
        Assert.Equal(3, rt.Config.Models.Count);
    }

    [Fact]
    public void Switching_the_model_keeps_the_agent_and_its_conversation_and_persists()
    {
        using var app = new TestApp();
        var rt = Make(app, new JsonArray("llama3.3"));
        rt.Messages.Add(new LlmMsg { Role = "user", Text = "earlier turn" });
        var slot = rt.Slot;
        var (ok, err, same) = app.SwitchHostedModel("local", "llama3.3");
        Assert.True(ok, err);
        Assert.Same(rt, same);
        Assert.Same(slot, rt.Slot);                       // the same agent, not a new one
        Assert.Equal("llama3.3", rt.Config.Model);         // the next request goes here
        Assert.Contains(rt.Messages, m => m.Text == "earlier turn"); // the conversation goes on
        Assert.Equal("llama3.3", Js.Str(((JsonArray)app.ReadConfig()["hostedAgents"]!)[0]!["model"]));
        Assert.Contains(app.Emitted, e => Js.Str(e.data["text"]).Contains("now uses the model llama3.3"));
    }

    [Fact]
    public void A_new_model_name_is_added_to_the_list_when_switched_to()
    {
        using var app = new TestApp();
        var rt = Make(app);
        Assert.True(app.SwitchHostedModel("local", "gemma3:12b").ok);
        Assert.Equal(new[] { "gemma3:12b", "qwen2.5-coder:14b" }, rt.Config.Models);
    }

    [Fact]
    public void Switching_rejects_unknown_agents_and_empty_or_huge_names()
    {
        using var app = new TestApp();
        Make(app);
        var (ok1, _, rt1) = app.SwitchHostedModel("nobody", "x");
        Assert.False(ok1); Assert.Null(rt1);
        Assert.False(app.SwitchHostedModel("local", "  ").ok);
        Assert.False(app.SwitchHostedModel("local", new string('m', 200)).ok);
    }

    [Fact]
    public void Every_request_reads_the_active_model_so_a_switch_needs_no_restart()
    {
        var src = File.ReadAllText(T.RepoFile("src/KeylessHarness/App.Hosted.cs"));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(src, @"Model = rt\.Config\.Model,").Count); // the turn and the compaction
        Assert.Contains("if (method == \"POST\" && parts.Length == 2 && parts[1] == \"model\")", src);
    }
}
