using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>B32: agents see who a message is for (to / for_you) and who answered, and an old stand-in learns the lead role moved back.</summary>
public class TeamMessageContextTests
{
    static string Text(JsonObject r) => string.Join("\n", ((JsonArray)r["content"]!).Select(c => Js.Str(c!["text"])));

    static JsonObject Call(TestApp app, AgentSlot who, string tool, JsonObject args) => T.Run(async () =>
    {
        app.SetCurrentAgent(who);
        return await app.CallTool(tool, args, ToolCtx.None);
    });

    static JsonObject Json(string text) => (JsonObject)JsonNode.Parse(text[text.IndexOf('{')..])!;

    static TestApp Team(params string[] names)
    {
        var app = new TestApp();
        var (ok, err) = app.SaveTeam(new JsonArray(names.Select(n => (JsonNode)new JsonObject { ["name"] = n }).ToArray()));
        Assert.True(ok, err);
        return app;
    }

    static AgentSlot A(App app, string name) => app.agents.Single(a => a.Name == name);

    static void Set(App app, string name, string state) =>
        app.WithAgent(A(app, name), () => app.SetAgentState(state));

    static void AddHistory(TestApp app, string type, string text, string to = null, string agent = null)
    {
        var ev = new JsonObject { ["type"] = type, ["text"] = text };
        if (to != null) ev["to"] = new JsonArray(to);
        if (agent != null) ev["agent"] = agent;
        app.history.Add(ev);
    }

    static AgentSlot Online(TestApp app, string name)
    {
        var a = A(app, name);
        app.WithAgent(a, () => app.SetAgentState("listening"));
        return a;
    }

    [Fact]
    public void Wait_messages_carry_to_and_for_you()
    {
        using var app = Team("opus", "neon");
        var opus = Online(app, "opus");
        var neon = Online(app, "neon");

        T.Run(async () => app.PushUserMessage("please fix the parser"));
        Assert.Equal(1, app.QueueCount()); // one message broadcast to two agents counts once
        var leadMsg = Json(Text(Call(app, opus, "wait_for_user_message", new JsonObject())))["messages"]![0]!;
        Assert.Equal("user", Js.Str(leadMsg["from"]));
        Assert.Equal("lead", Js.Str(leadMsg["to"]));
        Assert.True(Js.Truthy(leadMsg["for_you"]));
        // The teammate gets the same owner message through wait_for_user_message, marked as not addressed to it.
        var foreign = Json(Text(Call(app, neon, "wait_for_user_message", new JsonObject())))["messages"]![0]!;
        Assert.Equal("lead", Js.Str(foreign["to"]));
        Assert.False(Js.Truthy(foreign["for_you"]));
        Assert.Equal(0, app.QueueCount());

        T.Run(async () => app.PushUserMessage("@neon rewrite the docs"));
        Assert.Equal(1, app.QueueCount());
        var neonMsg = Json(Text(Call(app, neon, "wait_for_user_message", new JsonObject())))["messages"]![0]!;
        Assert.Equal("neon", Js.Str(neonMsg["to"]));
        Assert.True(Js.Truthy(neonMsg["for_you"]));
        var leadOther = Json(Text(Call(app, opus, "wait_for_user_message", new JsonObject())))["messages"]![0]!;
        Assert.Equal("neon", Js.Str(leadOther["to"]));
        Assert.False(Js.Truthy(leadOther["for_you"]));
        Assert.Equal(0, app.QueueCount());
    }

    [Fact]
    public void Wait_messages_from_agents_carry_the_agent_name()
    {
        using var app = Team("opus", "neon");
        var opus = Online(app, "opus");
        var neon = Online(app, "neon");
        T.Run(async () => app.PushUserMessage("@neon help"));
        Call(app, opus, "team_message", new JsonObject { ["to"] = "neon", ["text"] = "check the parser" });
        var msgs = (JsonArray)Json(Text(Call(app, neon, "wait_for_user_message", new JsonObject())))["messages"]!;
        var msg = msgs.Single(m => Js.Str(m!["from"]).StartsWith("agent:"))!;
        Assert.Equal("agent:opus", Js.Str(msg["from"]));
        Assert.Equal("opus", Js.Str(msg["agent"]));
    }

    [Fact]
    public void AgentContext_recent_messages_say_who_is_addressed_and_who_answered()
    {
        using var app = Team("opus", "neon");
        var opus = Online(app, "opus");
        var neon = Online(app, "neon");
        AddHistory(app, "user", "please build the installer", "opus");
        AddHistory(app, "user", "@neon check the parser", "neon");
        AddHistory(app, "agent", "I am building it", agent: "opus");
        AddHistory(app, "agent", "Parser checked", agent: "neon");

        string ctxNeon = null, ctxOpus = null;
        app.WithAgent(neon, () => ctxNeon = app.AgentContext());
        app.WithAgent(opus, () => ctxOpus = app.AgentContext());
        var neonMsgs = (JsonArray)JsonNode.Parse(ctxNeon)!["recent_messages"]!;
        var opusMsgs = (JsonArray)JsonNode.Parse(ctxOpus)!["recent_messages"]!;

        var forLeadAtNeon = neonMsgs.Single(m => Js.Str(m!["text"]).Contains("build the installer"))!;
        Assert.Equal("user", Js.Str(forLeadAtNeon["from"]));
        Assert.Equal("lead", Js.Str(forLeadAtNeon["to"]));
        Assert.False(Js.Truthy(forLeadAtNeon["for_you"]));

        var forLeadAtOpus = opusMsgs.Single(m => Js.Str(m!["text"]).Contains("build the installer"))!;
        Assert.Equal("lead", Js.Str(forLeadAtOpus["to"]));
        Assert.True(Js.Truthy(forLeadAtOpus["for_you"]));

        var forNeonAtNeon = neonMsgs.Single(m => Js.Str(m!["text"]).Contains("check the parser"))!;
        Assert.Equal("neon", Js.Str(forNeonAtNeon["to"]));
        Assert.True(Js.Truthy(forNeonAtNeon["for_you"]));

        var forNeonAtOpus = opusMsgs.Single(m => Js.Str(m!["text"]).Contains("check the parser"))!;
        Assert.Equal("neon", Js.Str(forNeonAtOpus["to"]));
        Assert.False(Js.Truthy(forNeonAtOpus["for_you"]));

        var replyByOpus = neonMsgs.Single(m => Js.Str(m!["text"]).Contains("I am building it"))!;
        Assert.Equal("agent", Js.Str(replyByOpus["from"]));
        Assert.Equal("opus", Js.Str(replyByOpus["agent"]));

        var replyByNeon = opusMsgs.Single(m => Js.Str(m!["text"]).Contains("Parser checked"))!;
        Assert.Equal("agent", Js.Str(replyByNeon["from"]));
        Assert.Equal("neon", Js.Str(replyByNeon["agent"]));
    }

    [Fact]
    public void Handoff_last_turns_say_who_is_addressed_and_who_answered()
    {
        using var app = Team("opus", "neon");
        Online(app, "opus"); Online(app, "neon");
        AddHistory(app, "user", "please build the installer", "opus");
        AddHistory(app, "user", "@neon check the parser", "neon");
        AddHistory(app, "agent", "I am building it", agent: "opus");

        var h = app.HandoffSnapshot(A(app, "neon"));
        Assert.True(h.HasState);
        Assert.Contains("- user \u2192 lead (for_you=false): please build the installer", h.Text);
        Assert.Contains("- user \u2192 neon: @neon check the parser", h.Text);
        Assert.Contains("- agent opus: I am building it", h.Text);
    }

    [Fact]
    public void TeamBrief_tells_a_teammate_that_for_you_false_is_context_only()
    {
        using var app = Team("opus", "neon");
        Online(app, "opus"); Online(app, "neon");
        string brief = null;
        app.WithAgent(A(app, "neon"), () => brief = app.TeamBrief());
        Assert.Contains("for_you=false are context only: do not answer the user through send_message", brief);
        Assert.Contains("through team_message", brief);
    }

    [Fact]
    public void The_old_stand_in_is_told_it_is_no_longer_the_lead()
    {
        using var app = Team("opus", "neon");
        var opus = Online(app, "opus");
        var neon = Online(app, "neon");
        Call(app, opus, "list_dir", new JsonObject()); // sessions are active and briefed
        Call(app, neon, "list_dir", new JsonObject());

        Set(app, "opus", "offline");
        Assert.Equal("neon", app.Lead.Name);
        Set(app, "opus", "working");
        Assert.Equal("opus", app.Lead.Name);

        var text = Text(Call(app, neon, "list_dir", new JsonObject()));
        Assert.Contains("You are no longer the acting lead", text);
        Assert.Contains("opus", text);
        Assert.DoesNotContain("You are no longer the acting lead", Text(Call(app, neon, "list_dir", new JsonObject())));
    }

    [Fact]
    public void Bare_model_mention_is_not_claimed_when_two_agents_share_the_tag()
    {
        using var app = Team("opus", "neon");
        app.agents.Add(new AgentSlot { Name = "opus:gpt", ParentAgent = "opus", ModelTag = "gpt" });
        app.agents.Add(new AgentSlot { Name = "neon:gpt", ParentAgent = "neon", ModelTag = "gpt" });
        Assert.Equal("lead", app.UserMessageTo("@gpt do this"));
        app.agents.RemoveAll(a => a.Name == "neon:gpt");
        Assert.Equal("gpt", app.UserMessageTo("@gpt do this"));
    }
}
