using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>The C# counterpart of tests/agent-features.test.cjs.</summary>
public class AgentFeaturesTests
{
    [Fact]
    public void App_is_MCP_only_without_direct_models()
    {
        using var app = new TestApp();
        Assert.Equal("MCP", app.currentModel);
        Assert.Null(app.SetModel("GPT-4o"));
        Assert.Null(app.SetModel("deepseek/deepseek-v4.1-flash"));
        Assert.Equal("MCP", app.SetModel("GPT-4o", true));
        Assert.Equal("MCP", app.SetModel("Auto"));
        Assert.Equal("MCP", app.SetModel("MCP"));
        Assert.Empty((JsonArray)app.Snapshot()["modelGroups"]!);
        Assert.Null(app.Snapshot()["account"]);
    }

    [Fact]
    public void Current_chat_context_is_bounded_redacted_and_honours_disabled_memory()
    {
        using var app = new TestApp();
        var fakeToken = "cfat_" + new string('A', 32);
        for (int i = 0; i < 50; i++) app.history.Add(new JsonObject { ["type"] = i % 2 == 1 ? "agent" : "user", ["text"] = "entry-" + i + " " + new string('x', 4000) });
        app.history.Add(new JsonObject { ["type"] = "user", ["text"] = "Your API Token\n" + fakeToken });
        app.MemAdd("project fact", null);
        var recent = app.RecentChatMessages();
        Assert.True(recent.Count <= 40);
        Assert.True(recent.Sum(e => Js.Str(e["content"]).Length) <= 32000);
        Assert.Contains("[REDACTED]", Js.Str(recent[^1]["content"]));
        Assert.DoesNotContain(fakeToken, app.AgentContext());
        Assert.Contains("project fact", app.AgentContext());
        app.S.Memory = false;
        Assert.DoesNotContain("project fact", app.AgentContext());
    }

    [Fact]
    public void Visible_memory_contains_global_and_current_chat_entries_only()
    {
        using var app = new TestApp();
        app.memory = new List<App.MemEntry> { new() { Text = "global" }, new() { Text = "A", Chat = "a" }, new() { Text = "B", Chat = "b" } };
        app.curChat = "a";
        Assert.Equal(new[] { "global", "A" }, app.VisibleMem().Select(m => m.Text));
        app.curChat = "b";
        Assert.Equal(new[] { "global", "B" }, app.VisibleMem().Select(m => m.Text));
    }

    [Fact]
    public void Version_and_inline_ui_remain_valid()
    {
        Assert.Equal(typeof(App).Assembly.GetName().Version.ToString(3), App.Version);
        var html = File.ReadAllText(T.RepoFile("src", "KeylessHarness", "Web", "ui.html"));
        Assert.Matches(@"<script(?:\s[^>]*)?>[\s\S]*?</script>", html);
        Assert.Contains("id=\"modelName\">MCP<", html);
        Assert.DoesNotContain("s_plans", html);
        Assert.DoesNotContain("s_redeem", html);
        Assert.Equal(html, Embedded.Text("ui.html"));
    }
}
