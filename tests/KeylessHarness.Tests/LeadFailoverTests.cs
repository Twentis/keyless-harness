using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-46: when the lead goes offline, the first online teammate in the team order stands in; the lead takes the role back when it returns.</summary>
public class LeadFailoverTests
{
    static TestApp Team(params string[] names)
    {
        var app = new TestApp();
        var (ok, err) = app.SaveTeam(new JsonArray(names.Select(n => (JsonNode)new JsonObject { ["name"] = n }).ToArray()));
        Assert.True(ok, err);
        return app;
    }

    static AgentSlot A(App app, string name) => app.agents.Single(a => a.Name == name);

    static void Set(App app, string name, string state)
    {
        app.WithAgent(A(app, name), () => app.SetAgentState(state));
    }

    [Fact]
    public void The_first_agent_leads_while_it_is_online()
    {
        using var app = Team("opus", "neon", "hydro");
        Set(app, "opus", "listening"); Set(app, "neon", "listening");
        Assert.Equal("opus", app.Lead.Name);
        Assert.Equal("opus", app.FirstAgent.Name);
    }

    [Fact]
    public void An_offline_lead_hands_the_role_to_the_first_online_teammate_in_team_order()
    {
        using var app = Team("opus", "neon", "hydro");
        Set(app, "hydro", "listening"); Set(app, "neon", "listening"); Set(app, "opus", "listening");
        Set(app, "opus", "offline");
        Assert.Equal("neon", app.Lead.Name); // neon comes before hydro in the team
        Assert.Equal("neon", app.RouteUserMessage("please continue").Single().Name);
        Assert.Equal("hydro", app.RouteUserMessage("@hydro check this").Single().Name); // an @mention still goes where it says
        Assert.Equal("opus", app.AgentFor("").Name); // the main link stays the first agent's
        Set(app, "neon", "offline");
        Assert.Equal("hydro", app.Lead.Name);
    }

    [Fact]
    public void With_nobody_online_the_messages_wait_for_the_first_agent()
    {
        using var app = Team("opus", "neon");
        Assert.Equal("opus", app.Lead.Name);
        Assert.Equal("opus", app.RouteUserMessage("hello").Single().Name);
    }

    [Fact]
    public void The_first_agent_takes_the_role_back_when_it_is_online_again()
    {
        using var app = Team("opus", "neon");
        Set(app, "opus", "listening"); Set(app, "neon", "listening");
        Set(app, "opus", "offline");
        Assert.Equal("neon", app.Lead.Name);
        Set(app, "opus", "working");
        Assert.Equal("opus", app.Lead.Name);
        Assert.Contains(app.Emitted, e => Js.Str(e.data["text"]).Contains("leads the team again"));
    }

    [Fact]
    public void Waiting_user_messages_of_the_lead_that_went_offline_go_to_the_stand_in()
    {
        using var app = Team("opus", "neon");
        Set(app, "opus", "listening"); Set(app, "neon", "listening");
        var opus = A(app, "opus"); var neon = A(app, "neon");
        opus.Inbox.Add(new App.InMsg { Text = "please build the installer", At = Js.IsoNow() });
        opus.Inbox.Add(new App.InMsg { Text = "@opus this one is for you only", At = Js.IsoNow() });
        opus.Inbox.Add(new App.InMsg { Text = "[board] #3 done", From = "neon", At = Js.IsoNow() });
        Set(app, "opus", "offline");
        Assert.Contains(neon.Inbox, m => m.Text == "please build the installer");
        Assert.DoesNotContain(opus.Inbox, m => m.Text == "please build the installer");
        Assert.Contains(opus.Inbox, m => m.Text == "@opus this one is for you only"); // addressed by name: it waits for opus
        Assert.Contains(opus.Inbox, m => m.From == "neon"); // teammates' messages stay with their addressee
        Assert.Contains(app.Emitted, e => Js.Str(e.data["text"]).Contains("stands in as the lead"));
    }

    [Fact]
    public void The_stand_in_is_told_in_its_brief_and_teammates_see_it_as_the_lead()
    {
        using var app = Team("opus", "neon", "hydro");
        Set(app, "opus", "listening"); Set(app, "neon", "listening"); Set(app, "hydro", "listening");
        Set(app, "opus", "offline");
        string neonBrief = null, hydroBrief = null;
        app.WithAgent(A(app, "neon"), () => neonBrief = app.TeamBrief());
        app.WithAgent(A(app, "hydro"), () => hydroBrief = app.TeamBrief());
        Assert.Contains("STAND IN as the lead while \"opus\" is offline", neonBrief);
        Assert.Contains("Tasks come from the lead (\"neon\")", hydroBrief);
        Assert.True(A(app, "hydro").Session.TeamNews);
    }
}
