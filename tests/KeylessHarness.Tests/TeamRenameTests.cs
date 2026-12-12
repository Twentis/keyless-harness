using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>Renaming an agent keeps its link, key, session, queue, tasks, claimed files and OAuth sign-ins.</summary>
public class TeamRenameTests
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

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

    static JsonObject Row(string name, string was = null, string role = null)
    {
        var o = new JsonObject { ["name"] = name };
        if (was != null) o["was"] = was;
        if (role != null) o["role"] = role;
        return o;
    }

    static JsonObject Call(TestApp app, AgentSlot who, string tool, JsonObject args) => T.Run(async () =>
    {
        app.SetCurrentAgent(who);
        return await app.CallTool(tool, args, ToolCtx.None);
    });

    [Fact]
    public void RenameAgent_keeps_key_queue_color_board_and_claims()
    {
        using var app = Team("lead", "backend");
        var backend = app.agents[1]; var key = backend.Key; var color = backend.Color;
        File.WriteAllText(Path.Combine(app.args.Root, "api.cs"), "// api");
        Call(app, app.Lead, "team_board", new JsonObject { ["action"] = "add", ["title"] = "API", ["assignee"] = "backend" });
        Call(app, backend, "claim_files", new JsonObject { ["paths"] = new JsonArray("api.cs") });
        Assert.NotEmpty(app.claims);
        T.Run(async () => app.PushUserMessage("@backend hello"));
        var queued = backend.Inbox.Count;
        Assert.True(queued > 0);

        var (ok, err) = T.Run(async () => app.RenameAgent("Backend", "API"));
        Assert.True(ok, err);

        Assert.Same(backend, app.agents[1]);
        Assert.Equal("api", backend.Name);
        Assert.Equal(key, backend.Key);
        Assert.Same(backend, app.AgentByKey(key));
        Assert.Equal(color, backend.Color);
        Assert.Equal(queued, backend.Inbox.Count);
        Assert.Equal("api", app.board.Single().Assignee);
        Assert.All(app.claims.Values, c => Assert.Equal("api", c.Agent));
        Assert.Null(T.Run(async () => app.AgentFor("backend"))); // the old name does not come back as a second agent
        Assert.Equal(2, app.agents.Count);
        T.Run(async () => app.PushUserMessage("@api ping"));
        Assert.Equal(queued + 1, backend.Inbox.Count);
        var saved = (JsonArray)app.ReadConfig()["team"]!;
        Assert.Contains(saved, x => Js.Str(x!["name"]) == "api" && Js.Str(x["key"]) == key);
        Assert.DoesNotContain(saved, x => Js.Str(x!["name"]) == "backend");
    }

    [Fact]
    public void RenameAgent_rejects_taken_invalid_and_unknown_names()
    {
        using var app = Team("lead", "backend");
        Assert.False(T.Run(async () => app.RenameAgent("backend", "lead")).ok);
        Assert.False(T.Run(async () => app.RenameAgent("backend", "bad name!")).ok);
        Assert.False(T.Run(async () => app.RenameAgent("nobody", "x")).ok);
        Assert.True(T.Run(async () => app.RenameAgent("backend", "backend")).ok);
        Assert.False(T.Run(async () => app.SaveTeam(new JsonArray(Row("lead"), Row("x", "backend"), Row("y", "backend")))).ok);
        Assert.Equal(new[] { "lead", "backend" }, app.agents.Select(a => a.Name));
    }

    [Fact]
    public void SaveTeam_with_was_renames_in_place_and_without_it_replaces_the_agent()
    {
        using var app = Team("lead", "backend");
        var backend = app.agents[1]; var key = backend.Key;
        T.Run(async () => Assert.True(app.SaveTeam(new JsonArray(Row("lead"), Row("api", "backend", "REST"))).ok));
        Assert.Same(backend, app.agents[1]);
        Assert.Equal("api", backend.Name);
        Assert.Equal("REST", backend.Role);
        Assert.Equal(key, backend.Key);

        // no "was": the old behaviour, the agent is removed and a new one with a new key takes its place
        T.Run(async () => Assert.True(app.SaveTeam(new JsonArray(Row("lead"), Row("web"))).ok));
        Assert.NotSame(backend, app.agents[1]);
        Assert.NotEqual(key, app.agents[1].Key);
        Assert.Null(backend.Key);
    }

    [Fact]
    public void SaveTeam_swaps_names_and_gives_a_freed_name_to_a_new_agent()
    {
        using var app = Team("lead", "a", "b");
        var a = app.agents[1]; var b = app.agents[2]; var ka = a.Key; var kb = b.Key;
        Call(app, app.Lead, "team_board", new JsonObject { ["action"] = "add", ["title"] = "task for a", ["assignee"] = "a" });

        T.Run(async () => Assert.True(app.SaveTeam(new JsonArray(Row("lead"), Row("b", "a"), Row("a", "b"))).ok));
        Assert.Equal("b", a.Name); Assert.Equal("a", b.Name);
        Assert.Equal(ka, a.Key); Assert.Equal(kb, b.Key);
        Assert.Equal("b", app.board.Single().Assignee); // the task follows the agent, not the name

        // rename "b" (the first agent) to "c" and add a brand new "b" in the same save
        T.Run(async () => Assert.True(app.SaveTeam(new JsonArray(Row("lead"), Row("c", "b"), Row("a"), Row("b"))).ok));
        Assert.Equal(4, app.agents.Count);
        Assert.Same(a, app.agents[1]); Assert.Equal("c", a.Name); Assert.Equal(ka, a.Key);
        Assert.Same(b, app.agents[2]); Assert.Equal(kb, b.Key);
        Assert.NotSame(a, app.agents[3]); Assert.Equal("b", app.agents[3].Name);
        Assert.NotEqual(ka, app.agents[3].Key);
        Assert.Equal("c", app.board.Single().Assignee);
    }

    static string B64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static async Task<(int status, JsonObject body)> PostJson(string url, JsonObject body)
    {
        using var r = await Http.PostAsync(url, new StringContent(Js.Stringify(body), Js.Utf8, "application/json"));
        return ((int)r.StatusCode, JsonNode.Parse(await r.Content.ReadAsStringAsync()) as JsonObject ?? new JsonObject());
    }

    static async Task<HttpStatusCode> Probe(string root, string access)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, root + "/mcp");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var r = await Http.SendAsync(req);
        return r.StatusCode; // 405 = signed in (GET is not used), 401 = not
    }

    [Fact]
    public async Task OAuth_sign_in_follows_a_renamed_agent()
    {
        var app = new TestApp();
        var port = T.FreePort();
        app.args.Port = port;
        var server = app.MakeServer(IPAddress.Loopback, port);
        await server.StartAsync();
        try
        {
            var root = $"http://127.0.0.1:{port}"; var resource = root + "/mcp";
            var redirect = "http://127.0.0.1:49123/oauth/callback";
            var (st, reg) = await PostJson(root + "/oauth/register", new JsonObject
            {
                ["client_name"] = "Rename test", ["redirect_uris"] = new JsonArray(JsonValue.Create(redirect)), ["token_endpoint_auth_method"] = "none",
            });
            Assert.Equal(201, st);
            var client = Js.Str(reg["client_id"]);
            var verifier = B64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            using (await Http.GetAsync(root + "/oauth/authorize?response_type=code&client_id=" + Uri.EscapeDataString(client)
                + "&redirect_uri=" + Uri.EscapeDataString(redirect) + "&state=s1&code_challenge=" + Uri.EscapeDataString(challenge)
                + "&code_challenge_method=S256&resource=" + Uri.EscapeDataString(resource) + "&scope=mcp%3Atools")) { }
            var requests = (JsonArray)T.Run(() => Task.FromResult((JsonArray)app.Snapshot()["oauthApprovals"]!));
            var requestId = Js.Str(requests.Single()!["id"]);
            Assert.Equal(200, (await PostJson(root + $"/ui/{app.UI_TOKEN}/api/oauth/resolve", new JsonObject { ["id"] = requestId, ["allow"] = true })).status);
            var status = JsonNode.Parse(await Http.GetStringAsync(root + "/oauth/authorize/status?id=" + Uri.EscapeDataString(requestId)))!;
            var query = new Uri(Js.Str(status["location"])).Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2))
                .ToDictionary(x => Uri.UnescapeDataString(x[0]), x => x.Length > 1 ? Uri.UnescapeDataString(x[1]) : "");
            using var tokenResponse = await Http.PostAsync(root + "/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["client_id"] = client, ["code"] = query["code"],
                ["redirect_uri"] = redirect, ["code_verifier"] = verifier, ["resource"] = resource,
            }));
            Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
            var access = Js.Str(JsonNode.Parse(await tokenResponse.Content.ReadAsStringAsync())!["access_token"]);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, await Probe(root, access));

            var lead = app.Lead;
            var (ok, err) = T.Run(async () => app.RenameAgent(lead.Name, "boss"));
            Assert.True(ok, err);
            Assert.Equal("boss", Js.Str(((JsonArray)app.ReadConfig()["oauthGrants"]!)[0]!["agentName"]));
            Assert.Equal(HttpStatusCode.MethodNotAllowed, await Probe(root, access)); // still signed in, as the same agent
        }
        finally { await server.StopAsync(); app.Dispose(); }
    }
}
