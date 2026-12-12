using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Microsoft.AspNetCore.Builder;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>B9: joined agents survive a restart, and an OAuth sign-in can be bound to a non-lead agent.</summary>
public class TeamOAuthTests
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    static string B64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static async Task<(WebApplication server, string root, string clientId, string redirect)> StartClient(TestApp app)
    {
        var port = T.FreePort();
        app.args.Port = port;
        var server = app.MakeServer(IPAddress.Loopback, port);
        await server.StartAsync();
        var root = $"http://127.0.0.1:{port}";
        var redirect = "http://127.0.0.1:49124/oauth/callback";
        using var r = await Http.PostAsync(root + "/oauth/register", new StringContent(Js.Stringify(new JsonObject
        {
            ["client_name"] = "Team OAuth client",
            ["redirect_uris"] = new JsonArray(JsonValue.Create(redirect)),
            ["token_endpoint_auth_method"] = "none",
        }), Js.Utf8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var data = (JsonObject)JsonNode.Parse(await r.Content.ReadAsStringAsync())!;
        return (server, root, Js.Str(data["client_id"]), redirect);
    }

    static string AuthorizeUrl(string root, string client, string redirect, string resource, string challenge, string state, string agent = null) =>
        root + "/oauth/authorize?response_type=code"
        + "&client_id=" + Uri.EscapeDataString(client)
        + "&redirect_uri=" + Uri.EscapeDataString(redirect)
        + "&state=" + Uri.EscapeDataString(state)
        + "&code_challenge=" + Uri.EscapeDataString(challenge)
        + "&code_challenge_method=S256"
        + "&resource=" + Uri.EscapeDataString(resource)
        + "&scope=mcp%3Atools"
        + (agent == null ? "" : "&agent=" + Uri.EscapeDataString(agent));

    static async Task<string> CodeFor(string root, string requestId)
    {
        var status = JsonNode.Parse(await Http.GetStringAsync(root + "/oauth/authorize/status?id=" + Uri.EscapeDataString(requestId)))!;
        Assert.Equal("approved", Js.Str(status["status"]));
        var callback = new Uri(Js.Str(status["location"]));
        return callback.Query.TrimStart('?').Split('&').Select(x => x.Split('=', 2))
            .ToDictionary(x => Uri.UnescapeDataString(x[0]), x => x.Length > 1 ? Uri.UnescapeDataString(x[1]) : "")["code"];
    }

    static async Task<JsonObject> Exchange(string root, string client, string redirect, string verifier, string resource, string code)
    {
        using var r = await Http.PostAsync(root + "/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["client_id"] = client, ["code"] = code,
            ["redirect_uri"] = redirect, ["code_verifier"] = verifier, ["resource"] = resource,
        }));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (JsonObject)JsonNode.Parse(await r.Content.ReadAsStringAsync())!;
    }

    static async Task<HttpResponseMessage> Initialize(string root, string access)
    {
        using var mcp = new HttpRequestMessage(HttpMethod.Post, root + "/mcp")
        {
            Content = new StringContent(Js.Stringify(new JsonObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize",
                ["params"] = new JsonObject { ["protocolVersion"] = "2025-03-26", ["clientInfo"] = new JsonObject { ["name"] = "team-oauth-test" } },
            }), Js.Utf8, "application/json"),
        };
        mcp.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        return await Http.SendAsync(mcp);
    }

    [Fact]
    public void A_joined_agent_keeps_its_name_key_and_link_across_a_restart()
    {
        using var app = new TestApp();
        AgentSlot joined = null;
        T.Run(async () => { joined = app.AgentFor("helper"); });
        Assert.NotNull(joined);
        Assert.True(joined.Joined);
        Assert.True(app.TeamMode);
        var key = joined.Key;
        Assert.NotNull(key);

        var restartArgs = Args.Parse(new[] { "--no-tunnel", "--no-open", "--no-window", "--no-log", "--port", app.args.Port.ToString(), "--root", app.ROOT }, out _);
        var restarted = new App();
        restarted.Init(restartArgs, app.HomeDir);

        var again = restarted.agents.FirstOrDefault(a => a.Name == "helper");
        Assert.NotNull(again);
        Assert.True(again.Joined); // still a joined agent, not silently promoted to a configured member
        Assert.Equal(key, again.Key); // the old link (its own nca_ key) still works
        Assert.Same(again, restarted.AgentByKey(key));
        Assert.True(restarted.TeamMode);
    }

    [Fact]
    public void A_configured_team_is_still_loaded_and_joined_agents_appear_only_once()
    {
        using var app = new TestApp();
        T.Run(async () => { app.AgentFor("helper"); });
        var cfg = app.ReadConfig();
        Assert.Equal(2, ((JsonArray)cfg["team"]!).Count); // the lead plus the joined agent
        Assert.Contains(((JsonArray)cfg["team"]!).OfType<JsonObject>(), t => Js.Truthy(t["joined"]));

        var restartArgs = Args.Parse(new[] { "--no-tunnel", "--no-open", "--no-window", "--no-log", "--port", app.args.Port.ToString(), "--root", app.ROOT }, out _);
        var restarted = new App();
        restarted.Init(restartArgs, app.HomeDir);
        Assert.Equal(2, restarted.agents.Count);
        Assert.Single(restarted.agents, a => a.Name == "helper");
    }

    [Fact]
    public async Task An_oauth_sign_in_can_name_a_non_lead_agent_and_its_grant_survives_a_restart()
    {
        using var app = new TestApp();
        AgentSlot helper = null;
        T.Run(async () => { helper = app.AgentFor("helper"); });
        var (server, root, client, redirect) = await StartClient(app);
        try
        {
            var resource = root + "/mcp";
            var verifier = B64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

            // A per-agent sign-in link names the agent; the approval card shows it for confirmation.
            var page = await Http.GetAsync(AuthorizeUrl(root, client, redirect, resource, challenge, "team-state-1", "helper"));
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            var requests = (JsonArray)T.Run(() => Task.FromResult((JsonArray)app.Snapshot()["oauthApprovals"]!));
            var request = requests.Single()!;
            var requestId = Js.Str(request["id"]);
            Assert.Equal("helper", Js.Str(request["agent"]));
            var choices = (JsonArray)request["agents"]!;
            Assert.Equal(2, choices.Count);
            Assert.Contains(choices.OfType<JsonObject>(), c => Js.Str(c["name"]) == "helper" && !Js.Truthy(c["lead"]));

            // Approving without choosing another agent keeps the requested one.
            using var approve = await Http.PostAsync(root + $"/ui/{app.UI_TOKEN}/api/oauth/resolve",
                new StringContent(Js.Stringify(new JsonObject { ["id"] = requestId, ["allow"] = true }), Js.Utf8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

            var token = await Exchange(root, client, redirect, verifier, resource, await CodeFor(root, requestId));
            using var mcp = await Initialize(root, Js.Str(token["access_token"]));
            Assert.Equal(HttpStatusCode.OK, mcp.StatusCode);

            var clients = (JsonArray)T.Run(() => Task.FromResult((JsonArray)app.Snapshot()["oauthClients"]!));
            var connected = clients.Single()!;
            Assert.True(Js.Truthy(connected["authorized"]));
            Assert.Equal("helper", Js.Str(connected["agent"]));

            // The joined agent and its OAuth grant both survive a restart instead of dropping the client.
            var restartArgs = Args.Parse(new[] { "--no-tunnel", "--no-open", "--no-window", "--no-log", "--port", app.args.Port.ToString(), "--root", app.ROOT }, out _);
            var restarted = new App();
            restarted.Init(restartArgs, app.HomeDir);
            Assert.NotNull(restarted.agents.FirstOrDefault(a => a.Name == "helper"));
            var afterRestart = (JsonArray)restarted.Snapshot()["oauthClients"]!;
            Assert.Equal("helper", Js.Str(afterRestart.Single()!["agent"]));
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task The_approval_can_rebind_a_sign_in_to_another_agent()
    {
        using var app = new TestApp();
        T.Run(async () => { app.AgentFor("helper"); });
        var (server, root, client, redirect) = await StartClient(app);
        try
        {
            var resource = root + "/mcp";
            var verifier = B64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

            // No agent in the link: the client asks for the lead by default.
            await Http.GetAsync(AuthorizeUrl(root, client, redirect, resource, challenge, "team-state-2"));
            var requests = (JsonArray)T.Run(() => Task.FromResult((JsonArray)app.Snapshot()["oauthApprovals"]!));
            var requestId = Js.Str(requests.Single()!["id"]);
            Assert.Equal(app.Lead.Name, Js.Str(requests.Single()!["agent"]));

            // The approval card sends the agent it picked (same override a temporal UI selector uses).
            Assert.True(T.Run(() => Task.FromResult(app.ResolveOAuthRequest(requestId, true, "test", "helper"))));
            var token = await Exchange(root, client, redirect, verifier, resource, await CodeFor(root, requestId));
            using var mcp = await Initialize(root, Js.Str(token["access_token"]));
            Assert.Equal(HttpStatusCode.OK, mcp.StatusCode);
            Assert.Equal("helper", Js.Str(((JsonArray)T.Run(() => Task.FromResult((JsonArray)app.Snapshot()["oauthClients"]!))).Single()!["agent"]));

            // An unknown agent is refused instead of silently falling back to the lead.
            var nextVerifier = B64Url(RandomNumberGenerator.GetBytes(32));
            var nextChallenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(nextVerifier)));
            await Http.GetAsync(AuthorizeUrl(root, client, redirect, resource, nextChallenge, "team-state-3", "helper"));
            var next = T.Run(() => Task.FromResult((JsonArray)app.Snapshot()["oauthApprovals"]!)).Single()!;
            Assert.False(T.Run(() => Task.FromResult(app.ResolveOAuthRequest(Js.Str(next["id"]), true, "test", "ghost"))));
            Assert.Equal("pending", Js.Str((JsonNode.Parse(await Http.GetStringAsync(root + "/oauth/authorize/status?id=" + Uri.EscapeDataString(Js.Str(next["id"]))))!)["status"]));
        }
        finally { await server.StopAsync(); }
    }
}
