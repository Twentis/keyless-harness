using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>Several agents in one chat: routing, separate queues, team messages, the board and file claims.</summary>
public class TeamTests
{
    static TestApp Team()
    {
        var app = new TestApp("--auto");
        T.Run(async () =>
        {
            var (ok, err) = app.SaveTeam(new JsonArray(new JsonObject { ["name"] = "lead", ["role"] = "architect" }, new JsonObject { ["name"] = "backend", ["role"] = "API" }));
            Assert.True(ok, err);
        });
        return app;
    }

    static string Text(JsonObject r) => string.Join("\n", ((JsonArray)r["content"]!).Select(c => Js.Str(c!["text"])));

    static JsonObject Call(TestApp app, AgentSlot who, string tool, JsonObject args) => T.Run(async () =>
    {
        app.SetCurrentAgent(who);
        return await app.CallTool(tool, args, ToolCtx.None);
    });

    [Fact]
    public void One_agent_is_not_a_team_and_keeps_the_old_routing()
    {
        using var app = new TestApp();
        Assert.False(app.TeamMode);
        T.Run(async () => app.PushUserMessage("@someone hello"));
        Assert.Single(app.Lead.Inbox);
    }

    [Fact]
    public void User_messages_reach_every_agent_and_queue_counts_once()
    {
        using var app = Team();
        var lead = app.Lead; var backend = app.agents[1];
        Assert.True(app.TeamMode);
        Assert.Equal("lead", lead.Name);
        T.Run(async () => app.PushUserMessage("build the login page"));
        Assert.Single(lead.Inbox); Assert.Single(backend.Inbox);
        Assert.Equal(1, app.QueueCount());
        T.Run(async () => app.PushUserMessage("@backend add /api/login"));
        Assert.Equal(2, lead.Inbox.Count); Assert.Equal(2, backend.Inbox.Count);
        T.Run(async () => app.PushUserMessage("@all status?"));
        Assert.Equal(3, lead.Inbox.Count); Assert.Equal(3, backend.Inbox.Count);
        Assert.Equal(3, app.QueueCount());
    }

    [Fact]
    public async Task Each_agent_waits_on_its_own_queue()
    {
        using var app = Team();
        var lead = app.Lead; var backend = app.agents[1];
        Task<List<App.InMsg>> wl = null, wb = null;
        T.Run(async () =>
        {
            app.SetCurrentAgent(lead); wl = app.WaitForMessages(5000, CancellationToken.None);
            app.SetCurrentAgent(backend); wb = app.WaitForMessages(5000, CancellationToken.None);
        });
        Assert.False(wl.IsCompleted); Assert.False(wb.IsCompleted); // the second wait did not replace the first one
        T.Run(async () => app.PushUserMessage("@backend ping"));
        var got = await wb.WaitAsync(TimeSpan.FromSeconds(2));
        var gotLead = await wl.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.NotNull(got);
        Assert.NotNull(gotLead);
        Assert.Equal("@backend ping", got.Single().Text);
        Assert.Equal("@backend ping", gotLead.Single().Text);
    }

    [Fact]
    public void An_agent_joins_through_its_own_link_name()
    {
        using var app = new TestApp();
        AgentSlot qa = null;
        T.Run(async () => { qa = app.AgentFor("QA"); });
        Assert.Equal("qa", qa.Name);
        Assert.True(app.TeamMode);
        Assert.Null(app.AgentFor("bad name!"));
        Assert.Same(app.Lead, app.AgentFor(null));
    }

    [Fact]
    public void Team_messages_reach_the_teammate_marked_as_from_an_agent()
    {
        using var app = Team();
        var lead = app.Lead; var backend = app.agents[1];
        var r = Call(app, lead, "team_message", new JsonObject { ["to"] = "backend", ["text"] = "please add the endpoint" });
        Assert.False(Js.Truthy(r["isError"]), Text(r));
        var m = Assert.Single(backend.Inbox);
        Assert.Equal("lead", m.From);
        Assert.Contains(app.Emitted, e => e.type == "team" && Js.Str(e.data["from"]) == "lead");
        var bad = Call(app, lead, "team_message", new JsonObject { ["to"] = "nobody", ["text"] = "x" });
        Assert.True(Js.Truthy(bad["isError"]));
    }

    [Fact]
    public void The_board_tells_the_assignee_and_the_lead()
    {
        using var app = Team();
        var lead = app.Lead; var backend = app.agents[1];
        Call(app, lead, "team_board", new JsonObject { ["action"] = "add", ["title"] = "API: /login", ["assignee"] = "backend" });
        var task = Assert.Single(app.board);
        Assert.Equal("backend", task.Assignee);
        Assert.Contains("assigned to you", Assert.Single(backend.Inbox).Text);
        Call(app, backend, "team_board", new JsonObject { ["action"] = "claim", ["id"] = task.Id });
        Assert.Equal("doing", task.Status);
        Call(app, backend, "team_board", new JsonObject { ["action"] = "update", ["id"] = task.Id, ["status"] = "done", ["note"] = "POST /api/login added" });
        Assert.Equal("done", task.Status);
        Assert.Contains(lead.Inbox, x => x.From == "backend" && x.Text.Contains("done"));
    }

    [Fact]
    public void A_claimed_file_cannot_be_changed_by_another_agent()
    {
        using var app = Team();
        var lead = app.Lead; var backend = app.agents[1];
        var r = Call(app, backend, "claim_files", new JsonObject { ["paths"] = new JsonArray("api") });
        Assert.Contains("claimed", Text(r));
        var w = Call(app, lead, "write_file", new JsonObject { ["path"] = "api/login.js", ["content"] = "x" });
        Assert.True(Js.Truthy(w["isError"]));
        Assert.Contains("claimed by agent \"backend\"", Text(w));
        var own = Call(app, backend, "write_file", new JsonObject { ["path"] = "api/login.js", ["content"] = "ok" });
        Assert.False(Js.Truthy(own["isError"]), Text(own));
        // releasing the folder leaves the file backend just wrote claimed for a while (auto claim)
        Call(app, backend, "claim_files", new JsonObject { ["paths"] = new JsonArray("api"), ["release"] = true });
        Assert.True(Js.Truthy(Call(app, lead, "write_file", new JsonObject { ["path"] = "api/login.js", ["content"] = "y" })["isError"]));
        Assert.False(Js.Truthy(Call(app, lead, "write_file", new JsonObject { ["path"] = "api/other.js", ["content"] = "y" })["isError"]));
        // releasing everything frees it too
        Call(app, backend, "claim_files", new JsonObject { ["release"] = true });
        Assert.False(Js.Truthy(Call(app, lead, "write_file", new JsonObject { ["path"] = "api/login.js", ["content"] = "z" })["isError"]));
    }

    [Fact]
    public void A_removed_agent_is_gone_and_does_not_rejoin_through_its_old_link()
    {
        using var app = Team();
        var backend = app.agents[1];
        var key = backend.Key;
        Call(app, backend, "claim_files", new JsonObject { ["paths"] = new JsonArray("api") });
        var r = T.Run(async () => app.RemoveAgent("backend"));
        Assert.True(r.ok, r.error);
        Assert.False(app.TeamMode);
        Assert.Null(app.AgentByKey(key));            // its own link stops working
        Assert.Null(app.AgentFor("backend"));        // and the shared link with its name does not bring it back
        Assert.Empty(app.claims);                    // its files are free again
        // added again in the team settings: it is back, with a new key
        T.Run(async () => Assert.True(app.SaveTeam(new JsonArray(new JsonObject { ["name"] = "lead" }, new JsonObject { ["name"] = "backend" })).ok));
        Assert.True(app.TeamMode);
        Assert.NotEqual(key, app.agents[1].Key);
    }

    [Fact]
    public void Saving_the_team_without_an_online_agent_removes_it()
    {
        using var app = Team();
        app.agents[1].State = "listening";
        T.Run(async () => Assert.True(app.SaveTeam(new JsonArray(new JsonObject { ["name"] = "lead" })).ok));
        Assert.Single(app.agents);
        Assert.Equal("lead", app.Lead.Name);
    }

    [Fact]
    public void Events_of_a_team_carry_the_agent_name_and_briefs_explain_the_roles()
    {
        using var app = Team();
        var backend = app.agents[1];
        string brief = null;
        T.Run(async () => { app.SetCurrentAgent(backend); brief = app.TeamBrief(); });
        Assert.Contains("You are a TEAMMATE", brief);
        Assert.Contains("lead", brief);
        T.Run(async () => { app.SetCurrentAgent(app.Lead); brief = app.TeamBrief(); });
        Assert.Contains("You are the LEAD", brief);
        Assert.Contains("backend", brief);
        var snap = T.Run(async () => app.Snapshot());
        Assert.Equal(2, ((JsonArray)snap["team"]!["agents"]!).Count);
    }
}
