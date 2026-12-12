using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-9 backend: team reads for every view, team changes only from this computer.</summary>
public class TeamApiTests
{
    static async Task<(int status, JsonObject body)> Call(TestApp app, string method, string sub, JsonObject body = null, bool lan = false)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Response.Body = new MemoryStream();
        var handled = T.Run(() => app.HandleTeamApi(ctx, method, sub, body ?? new JsonObject(), lan));
        Assert.True(handled);
        ctx.Response.Body.Position = 0;
        var text = await new StreamReader(ctx.Response.Body).ReadToEndAsync();
        return (ctx.Response.StatusCode, text.Length > 0 ? (JsonObject)JsonNode.Parse(text)! : new JsonObject());
    }

    static void SaveTwo(TestApp app) =>
        T.Run(async () =>
        {
            var (ok, error) = app.SaveTeam(new JsonArray(new JsonObject { ["name"] = "lead" }, new JsonObject { ["name"] = "backend", ["role"] = "API" }));
            Assert.True(ok, error);
        });

    static List<string> Names(JsonObject team) =>
        ((JsonArray)team["agents"]!).OfType<JsonObject>().Select(a => Js.Str(a["name"])).ToList();

    [Fact]
    public async Task Reading_the_team_returns_agents_board_and_local_links()
    {
        using var app = new TestApp();
        SaveTwo(app);
        var (status, body) = await Call(app, "GET", "/api/team");
        Assert.Equal(200, status);
        Assert.True(Js.Truthy(body["ok"]));
        Assert.True(Js.Truthy(body["writable"]));
        var team = (JsonObject)body["team"]!;
        Assert.Equal("lead", Js.Str(team["lead"]));
        Assert.Equal(new[] { "lead", "backend" }, Names(team));
        Assert.NotNull(team["board"]);
        var links = (JsonArray)body["links"]!;
        Assert.Equal(2, links.Count);
        Assert.Contains(links.OfType<JsonObject>(), l => Js.Str(l["name"]) == "backend" && Js.Str(l["key"]).StartsWith("nca_"));
        Assert.All(links.OfType<JsonObject>(), l => Assert.StartsWith("nca_", Js.Str(l["key"])));
    }

    [Fact]
    public async Task A_lan_view_sees_the_team_but_never_the_keys()
    {
        using var app = new TestApp();
        SaveTwo(app);
        var leadKey = app.Lead.Key;
        var backendKey = app.agents[1].Key;
        var (status, body) = await Call(app, "GET", "/api/team", lan: true);
        Assert.Equal(200, status);
        Assert.False(Js.Truthy(body["writable"]));
        Assert.Empty((JsonArray)body["links"]!);
        var text = Js.Stringify(body);
        Assert.DoesNotContain(leadKey, text);
        Assert.DoesNotContain(backendKey, text);
        Assert.Equal(new[] { "lead", "backend" }, Names((JsonObject)body["team"]!)); // the team itself is fine to read
    }

    [Fact]
    public async Task Team_changes_are_refused_from_a_lan_view()
    {
        using var app = new TestApp();
        SaveTwo(app);
        var requests = new[]
        {
            ("/api/team/save", new JsonObject { ["team"] = new JsonArray(new JsonObject { ["name"] = "other" }) }),
            ("/api/team/rename", new JsonObject { ["name"] = "backend", ["to"] = "api" }),
            ("/api/team/remove", new JsonObject { ["name"] = "backend" }),
            ("/api/team/rotate", new JsonObject { ["name"] = "backend" }),
        };
        foreach (var (sub, body) in requests)
        {
            var (status, result) = await Call(app, "POST", sub, body, lan: true);
            Assert.Equal(403, status);
            Assert.False(Js.Truthy(result["ok"]));
        }
        Assert.Equal(new[] { "lead", "backend" }, app.agents.Select(a => a.Name).ToArray());
        Assert.NotNull(app.agents[1].Key); // the key did not rotate
    }

    [Fact]
    public async Task Saving_a_team_from_this_computer_updates_the_agents()
    {
        using var app = new TestApp();
        var (status, body) = await Call(app, "POST", "/api/team/save", new JsonObject
        {
            ["team"] = new JsonArray(new JsonObject { ["name"] = "lead" }, new JsonObject { ["name"] = "backend", ["role"] = "API" }),
        });
        Assert.Equal(200, status);
        Assert.True(Js.Truthy(body["ok"]));
        Assert.Equal(new[] { "lead", "backend" }, Names((JsonObject)body["team"]!));
        Assert.Equal("backend", app.agents[1].Name);
        Assert.Equal("API", app.agents[1].Role);
    }

    [Fact]
    public async Task Renaming_rotating_and_removing_agents_work_through_the_api()
    {
        using var app = new TestApp();
        SaveTwo(app);

        var (renameStatus, renamed) = await Call(app, "POST", "/api/team/rename", new JsonObject { ["name"] = "backend", ["to"] = "api" });
        Assert.Equal(200, renameStatus);
        Assert.Equal(new[] { "lead", "api" }, Names((JsonObject)renamed["team"]!));
        Assert.Equal("api", app.agents[1].Name);

        var oldKey = app.agents[1].Key;
        var (rotateStatus, rotated) = await Call(app, "POST", "/api/team/rotate", new JsonObject { ["name"] = "api" });
        Assert.Equal(200, rotateStatus);
        Assert.True(Js.Truthy(rotated["ok"]));
        var newKey = app.agents[1].Key;
        Assert.NotEqual(oldKey, newKey);
        Assert.StartsWith("nca_", newKey);
        Assert.Null(app.AgentByKey(oldKey));
        Assert.Same(app.agents[1], app.AgentByKey(newKey));

        var (removeStatus, removed) = await Call(app, "POST", "/api/team/remove", new JsonObject { ["name"] = "api" });
        Assert.Equal(200, removeStatus);
        Assert.Equal(new[] { "lead" }, Names((JsonObject)removed["team"]!));
        Assert.Single(app.agents);
    }

    [Fact]
    public async Task Bad_requests_get_clear_errors_and_change_nothing()
    {
        using var app = new TestApp();
        SaveTwo(app);
        var (unknownGet, _) = await Call(app, "GET", "/api/team/nope");
        Assert.Equal(404, unknownGet);
        var (unknownPost, _) = await Call(app, "POST", "/api/team/nope", new JsonObject());
        Assert.Equal(404, unknownPost);
        var (wrongMethod, _) = await Call(app, "PUT", "/api/team/save");
        Assert.Equal(405, wrongMethod);
        var (noList, noListBody) = await Call(app, "POST", "/api/team/save", new JsonObject());
        Assert.Equal(400, noList);
        Assert.False(Js.Truthy(noListBody["ok"]));
        var (noName, _) = await Call(app, "POST", "/api/team/remove", new JsonObject());
        Assert.Equal(400, noName);
        var (noTarget, noTargetBody) = await Call(app, "POST", "/api/team/rename", new JsonObject { ["name"] = "backend" });
        Assert.Equal(400, noTarget);
        Assert.Contains("to", Js.Str(noTargetBody["error"]));
        var (unknownAgent, unknownAgentBody) = await Call(app, "POST", "/api/team/rotate", new JsonObject { ["name"] = "ghost" });
        Assert.Equal(400, unknownAgent);
        Assert.False(Js.Truthy(unknownAgentBody["ok"]));
        Assert.Equal(new[] { "lead", "backend" }, app.agents.Select(a => a.Name).ToArray());
    }
}
