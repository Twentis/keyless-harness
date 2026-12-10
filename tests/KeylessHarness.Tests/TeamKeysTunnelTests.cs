using System.Net;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>Each agent's own MCP key, rules that keep agents out of each other's way, the tunnel choice and the shorter brief.</summary>
public class TeamKeysTunnelTests
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    static TestApp Team(params string[] names)
    {
        var app = new TestApp("--auto");
        T.Run(async () =>
        {
            var (ok, err) = app.SaveTeam(new JsonArray(names.Select(n => (JsonNode)new JsonObject { ["name"] = n }).ToArray()));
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
    public void Every_agent_has_its_own_key_and_it_survives_saving_the_team()
    {
        using var app = Team("lead", "backend");
        var lead = app.Lead; var backend = app.agents[1];
        Assert.StartsWith(App.AGENT_KEY_PREFIX, lead.Key);
        Assert.StartsWith(App.AGENT_KEY_PREFIX, backend.Key);
        Assert.NotEqual(lead.Key, backend.Key);
        Assert.Same(backend, app.AgentByKey(backend.Key));
        Assert.Null(app.AgentByKey(app.TOKEN));
        Assert.Null(app.AgentByKey(App.AGENT_KEY_PREFIX + "wrong"));
        var before = backend.Key;
        T.Run(async () => Assert.True(app.SaveTeam(new JsonArray(new JsonObject { ["name"] = "lead" }, new JsonObject { ["name"] = "backend", ["role"] = "API" })).ok));
        Assert.Equal(before, app.agents[1].Key);
        T.Run(async () => Assert.True(app.RegenerateAgentKey("backend").ok));
        Assert.NotEqual(before, app.agents[1].Key);
        Assert.Null(app.AgentByKey(before));
        var links = (JsonArray)T.Run(async () => app.Snapshot())["agentLinks"]!;
        Assert.Equal(2, links.Count);
        Assert.EndsWith("/mcp/" + app.agents[1].Key, Js.Str(links[1]!["url"]));
    }

    [Fact]
    public async Task An_agent_key_logs_in_as_that_agent_only()
    {
        using var app = Team("lead", "backend");
        var port = T.FreePort();
        app.args.Port = port;
        var server = app.MakeServer(IPAddress.Loopback, port);
        await server.StartAsync();
        try
        {
            var bas = $"http://127.0.0.1:{port}/mcp";
            var backend = app.agents[1];
            async Task<string> Status(HttpRequestMessage req)
            {
                req.Content = new StringContent(Js.Stringify(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "team_status", ["arguments"] = new JsonObject() } }), Js.Utf8, "application/json");
                var r = await Http.SendAsync(req);
                return ((int)r.StatusCode) + " " + await r.Content.ReadAsStringAsync();
            }
            Assert.Contains("You are agent \\\"backend\\\"", await Status(new HttpRequestMessage(HttpMethod.Post, $"{bas}/{backend.Key}")));
            var bearer = new HttpRequestMessage(HttpMethod.Post, bas);
            bearer.Headers.TryAddWithoutValidation("Authorization", "Bearer " + backend.Key);
            Assert.Contains("You are agent \\\"backend\\\"", await Status(bearer));
            // the agent key cannot be switched to another agent
            Assert.Contains("You are agent \\\"backend\\\"", await Status(new HttpRequestMessage(HttpMethod.Post, $"{bas}/{backend.Key}?agent=lead")));
            Assert.StartsWith("404", await Status(new HttpRequestMessage(HttpMethod.Post, $"{bas}/{App.AGENT_KEY_PREFIX}nope")));
            // the shared key keeps working for older links
            Assert.Contains("(lead)", await Status(new HttpRequestMessage(HttpMethod.Post, $"{bas}/{app.TOKEN}")));
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public void Teammates_do_not_take_over_each_others_tasks()
    {
        using var app = Team("lead", "front", "back");
        var lead = app.Lead; var front = app.agents[1]; var back = app.agents[2];
        Call(app, lead, "team_board", new JsonObject { ["action"] = "add", ["title"] = "API", ["assignee"] = "back" });
        var r = Call(app, front, "team_board", new JsonObject { ["action"] = "claim", ["id"] = 1 });
        Assert.Contains("assigned to back", Text(r));
        r = Call(app, front, "team_board", new JsonObject { ["action"] = "update", ["id"] = 1, ["status"] = "done" });
        Assert.Contains("belongs to back", Text(r));
        r = Call(app, front, "team_board", new JsonObject { ["action"] = "remove", ["id"] = 1 });
        Assert.Contains("only they or the lead", Text(r));
        r = Call(app, back, "team_board", new JsonObject { ["action"] = "claim", ["id"] = 1 });
        Assert.Contains("is yours", Text(r));
        r = Call(app, lead, "team_board", new JsonObject { ["action"] = "claim", ["id"] = 1 });
        Assert.Contains("in progress", Text(r)); // even the lead does not grab a task that is being done
    }

    [Fact]
    public void A_folder_with_someone_elses_file_cannot_be_moved_or_deleted()
    {
        using var app = Team("lead", "back");
        var dir = Path.Combine(app.ROOT, "x");
        app.agents[1].LastSeen = Js.Now(); // a claim of an agent that has been away for long expires by itself
        app.claims[Path.Combine(dir, "a.txt")] = new App.Claim { Agent = "back" };
        app.SetCurrentAgent(app.Lead);
        var e = Assert.ThrowsAny<Exception>(() => app.CheckClaim(dir));
        Assert.Contains("claimed by agent", e.Message);
        app.SetCurrentAgent(app.agents[1]);
        app.CheckClaim(dir); // its own file: fine
    }

    [Fact]
    public void Two_programs_on_one_link_are_noticed()
    {
        using var app = Team("lead", "back");
        var back = app.agents[1];
        var s1 = app.NoteMcpSession(back, true, null);
        var s2 = app.NoteMcpSession(back, true, null);
        Assert.NotEqual(s1, s2);
        Assert.Equal(0, back.ClashWarned);
        app.NoteMcpSession(back, false, s1);
        app.NoteMcpSession(back, false, s2);
        Assert.NotEqual(0, back.ClashWarned);
    }

    [Theory]
    [InlineData("ngrok", "t=2026 lvl=info msg=\"started tunnel\" obj=tunnels name=command_line addr=http://127.0.0.1:3000 url=https://ab12.ngrok-free.app", "https://ab12.ngrok-free.app")]
    [InlineData("cloudflare", "2026-11-27T00:00:00Z INF |  https://kingston-inside-best-graphic.trycloudflare.com                                  |", "https://kingston-inside-best-graphic.trycloudflare.com")]
    [InlineData("cloudflare", "ERR failed to request quick Tunnel: Post \"https://api.trycloudflare.com/tunnel\": EOF", null)]
    [InlineData("tailscale", "https://my-pc.tail1234.ts.net/", "https://my-pc.tail1234.ts.net")]
    [InlineData("tailscale", "To enable, visit: https://login.tailscale.com/f/funnel?node=abc", null)]
    public void The_public_address_is_read_from_the_tunnel_output(string provider, string line, string url)
    {
        Assert.Equal(url, App.TunnelUrlIn(provider, line));
    }

    [Fact]
    public void Tunnel_names_are_normalized()
    {
        Assert.Equal("cloudflare", App.NormalizeTunnel("Cloudflared"));
        Assert.Equal("tailscale", App.NormalizeTunnel("funnel"));
        Assert.Equal("ngrok", App.NormalizeTunnel(null));
        Assert.Equal("ngrok", App.NormalizeTunnel("something"));
        Assert.Equal("auto", App.NormalizeTunnel("Automatic"));
        Assert.Contains("auto", App.TunnelProviders);
    }

    [Fact]
    public void The_connected_notice_is_not_repeated_on_every_reconnect()
    {
        using var app = new TestApp("--auto");
        var lead = app.Lead;
        JsonObject Init() => T.Run(async () => { app.SetCurrentAgent(lead); return await app.HandleRpc(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize", ["params"] = new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "x" } } }, ToolCtx.None); });
        Init();
        Assert.Contains("[keyless] Connected", Text(Call(app, lead, "list_dir", new JsonObject())));
        lead.IdleMs = 2_000; Init(); // a platform that reconnects for every call
        Assert.DoesNotContain("[keyless] Connected", Text(Call(app, lead, "list_dir", new JsonObject())));
        lead.IdleMs = 11 * 60_000; Init(); // a real pause: most likely a new conversation
        Assert.Contains("[keyless] Connected", Text(Call(app, lead, "list_dir", new JsonObject())));
        // tool results carry a status line, not the guide; the guide is in `initialize` and get_instructions
        Assert.DoesNotContain("## Tools", Text(Call(app, lead, "list_dir", new JsonObject())));
        var init = Init();
        Assert.Equal(App.AGENT_PROMPT, Js.Str(init["result"]!["instructions"]));
        var wait = app.TOOLS.First(t => t.Name == "wait_for_user_message").Description;
        Assert.Contains("No new messages", wait);
        Assert.True(wait.Length < 500, $"description is {wait.Length} chars");
    }
}
