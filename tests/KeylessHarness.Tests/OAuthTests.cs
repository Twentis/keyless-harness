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

public class OAuthTests
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    static async Task<(int status, JsonObject body)> PostJson(string url, JsonObject body)
    {
        using var r = await Http.PostAsync(url, new StringContent(Js.Stringify(body), Js.Utf8, "application/json"));
        var text = await r.Content.ReadAsStringAsync();
        return ((int)r.StatusCode, JsonNode.Parse(text) as JsonObject ?? new JsonObject());
    }

    static string B64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static async Task<(TestApp app, WebApplication server, string root, string clientId, string redirect)> StartClient()
    {
        var app = new TestApp();
        var port = T.FreePort();
        app.args.Port = port;
        var server = app.MakeServer(IPAddress.Loopback, port);
        await server.StartAsync();
        var root = $"http://127.0.0.1:{port}";
        var redirect = "http://127.0.0.1:49123/oauth/callback";
        var (status, data) = await PostJson(root + "/oauth/register", new JsonObject
        {
            ["client_name"] = "OAuth test client",
            ["redirect_uris"] = new JsonArray(JsonValue.Create(redirect)),
            ["token_endpoint_auth_method"] = "none",
        });
        Assert.Equal(201, status);
        Assert.Single((JsonArray)app.ReadConfig()["oauthClients"]!); // DCR survives restart; registrations are rate-limited/capped
        return (app, server, root, Js.Str(data["client_id"]), redirect);
    }

    static string AuthorizeUrl(string root, string client, string redirect, string resource, string challenge, string state) =>
        root + "/oauth/authorize?response_type=code"
        + "&client_id=" + Uri.EscapeDataString(client)
        + "&redirect_uri=" + Uri.EscapeDataString(redirect)
        + "&state=" + Uri.EscapeDataString(state)
        + "&code_challenge=" + Uri.EscapeDataString(challenge)
        + "&code_challenge_method=S256"
        + "&resource=" + Uri.EscapeDataString(resource)
        + "&scope=mcp%3Atools";

    [Fact]
    public async Task OAuth_sign_in_requires_trusted_approval_then_issues_agent_bound_tokens()
    {
        var (app, server, root, client, redirect) = await StartClient();
        try
        {
            // A saved tunnel URL must not replace the origin for a client using loopback.
            app.PUBLIC_URL = "https://keyless-oauth.example.test";
            var resource = root + "/mcp";
            var verifier = B64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            const string state = "state-test-94";

            var resourceMeta = JsonNode.Parse(await Http.GetStringAsync(root + "/.well-known/oauth-protected-resource"))!;
            Assert.Equal(resource, Js.Str(resourceMeta["resource"]));
            var resourceMetaByPath = JsonNode.Parse(await Http.GetStringAsync(root + "/.well-known/oauth-protected-resource/mcp"))!;
            Assert.Equal(resource, Js.Str(resourceMetaByPath["resource"]));
            var meta = JsonNode.Parse(await Http.GetStringAsync(root + "/.well-known/oauth-authorization-server"))!;
            Assert.Equal(root, Js.Str(meta["issuer"]));
            Assert.Equal(root + "/oauth/authorize", Js.Str(meta["authorization_endpoint"]));
            using var preflight = new HttpRequestMessage(HttpMethod.Options, root + "/oauth/register");
            preflight.Headers.Add("Origin", "https://mcp-client.example");
            preflight.Headers.Add("Access-Control-Request-Method", "POST");
            using var preflightResponse = await Http.SendAsync(preflight);
            Assert.Equal(HttpStatusCode.NoContent, preflightResponse.StatusCode);
            Assert.Equal("*", preflightResponse.Headers.GetValues("Access-Control-Allow-Origin").Single());
            var page = await Http.GetAsync(AuthorizeUrl(root, client, redirect, resource, challenge, state));
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            var html = await page.Content.ReadAsStringAsync();
            Assert.Contains("keyless", html, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("id=\"status\"", html);
            Assert.DoesNotContain("<form", html); // a public browser page must never approve itself

            var deniedSelfApproval = await Http.PostAsync(root + "/oauth/authorize", new StringContent("decision=allow"));
            Assert.Equal(HttpStatusCode.NotFound, deniedSelfApproval.StatusCode);

            var requests = (JsonArray)T.Run(() => Task.FromResult((JsonArray)app.Snapshot()["oauthApprovals"]!));
            Assert.Single(requests);
            var requestId = Js.Str(requests[0]!["id"]);
            Assert.Equal("OAuth test client", Js.Str(requests[0]!["client"]));
            Assert.DoesNotContain(requestId, Js.Stringify(app.Emitted.Last().data)); // browser ticket stays out of history/SSE

            // Explicit approval through the authenticated local keyless UI, not the public authorization endpoint.
            var (approveStatus, _) = await PostJson(root + $"/ui/{app.UI_TOKEN}/api/oauth/resolve", new JsonObject { ["id"] = requestId, ["allow"] = true });
            Assert.Equal(200, approveStatus);
            var statusText = await Http.GetStringAsync(root + "/oauth/authorize/status?id=" + Uri.EscapeDataString(requestId));
            var statusData = JsonNode.Parse(statusText)!;
            Assert.Equal("approved", Js.Str(statusData["status"]));
            var callback = new Uri(Js.Str(statusData["location"]));
            var callbackParams = callback.Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2)).ToDictionary(x => Uri.UnescapeDataString(x[0]), x => x.Length > 1 ? Uri.UnescapeDataString(x[1]) : "");
            Assert.Equal(state, callbackParams["state"]);
            var code = callbackParams["code"];
            Assert.StartsWith("klc_code_", code);

            using var wrongResource = await Http.PostAsync(root + "/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["client_id"] = client, ["code"] = code,
                ["redirect_uri"] = redirect, ["code_verifier"] = verifier, ["resource"] = root + "/other",
            }));
            Assert.Equal(HttpStatusCode.BadRequest, wrongResource.StatusCode);
            Assert.Contains("invalid_target", await wrongResource.Content.ReadAsStringAsync());

            using var wrongVerifier = await Http.PostAsync(root + "/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["client_id"] = client, ["code"] = code,
                ["redirect_uri"] = redirect, ["code_verifier"] = verifier + "x", ["resource"] = resource,
            }));
            Assert.Equal(HttpStatusCode.BadRequest, wrongVerifier.StatusCode);

            using var tokenResponse = await Http.PostAsync(root + "/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["client_id"] = client, ["code"] = code,
                ["redirect_uri"] = redirect, ["code_verifier"] = verifier, ["resource"] = resource,
            }));
            Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
            var token = JsonNode.Parse(await tokenResponse.Content.ReadAsStringAsync())!;
            var access = Js.Str(token["access_token"]);
            var refresh = Js.Str(token["refresh_token"]);
            Assert.StartsWith("kls_at_", access);
            Assert.StartsWith("kls_rt_", refresh);
            Assert.Equal("Bearer", Js.Str(token["token_type"]));
            using var codeReplay = await Http.PostAsync(root + "/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["client_id"] = client, ["code"] = code,
                ["redirect_uri"] = redirect, ["code_verifier"] = verifier, ["resource"] = resource,
            }));
            Assert.Equal(HttpStatusCode.BadRequest, codeReplay.StatusCode);

            using var mcp = new HttpRequestMessage(HttpMethod.Post, root + "/mcp")
            {
                Content = new StringContent(Js.Stringify(new JsonObject
                {
                    ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize",
                    ["params"] = new JsonObject { ["protocolVersion"] = "2025-03-26", ["clientInfo"] = new JsonObject { ["name"] = "oauth-test" } },
                }), Js.Utf8, "application/json"),
            };
            mcp.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var mcpResponse = await Http.SendAsync(mcp);
            Assert.Equal(HttpStatusCode.OK, mcpResponse.StatusCode);
            Assert.Equal("2025-03-26", Js.Str(JsonNode.Parse(await mcpResponse.Content.ReadAsStringAsync())!["result"]!["protocolVersion"]));
            using var wrongAudience = new HttpRequestMessage(HttpMethod.Get, root + "/mcp");
            wrongAudience.Headers.Host = "localhost:" + new Uri(root).Port;
            wrongAudience.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var wrongAudienceResponse = await Http.SendAsync(wrongAudience);
            Assert.Equal(HttpStatusCode.Unauthorized, wrongAudienceResponse.StatusCode);

            var cfg = app.ReadConfig();
            Assert.DoesNotContain(access, Js.Stringify(cfg));
            Assert.DoesNotContain(refresh, Js.Stringify(cfg));

            var restartArgs = Args.Parse(new[] { "--no-tunnel", "--no-open", "--no-window", "--no-log", "--port", app.args.Port.ToString(), "--root", app.ROOT }, out _);
            var restarted = new App();
            restarted.Init(restartArgs, app.HomeDir);
            Assert.Single((JsonArray)restarted.Snapshot()["oauthClients"]!); // registration and token hashes survive restart

            using var refreshedResponse = await Http.PostAsync(root + "/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["client_id"] = client, ["refresh_token"] = refresh,
            }));
            Assert.Equal(HttpStatusCode.OK, refreshedResponse.StatusCode);
            var refreshed = JsonNode.Parse(await refreshedResponse.Content.ReadAsStringAsync())!;
            Assert.NotEqual(refresh, Js.Str(refreshed["refresh_token"]));
            using var oldAccessStillValid = new HttpRequestMessage(HttpMethod.Get, root + "/mcp");
            oldAccessStillValid.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var oldAccessResponse = await Http.SendAsync(oldAccessStillValid);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, oldAccessResponse.StatusCode);
            using var replay = await Http.PostAsync(root + "/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["client_id"] = client, ["refresh_token"] = refresh, ["resource"] = resource,
            }));
            Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);

            var connected = (JsonArray)T.Run(() => Task.FromResult((JsonArray)app.Snapshot()["oauthClients"]!));
            Assert.Single(connected);
            var (revokeStatus, _) = await PostJson(root + $"/ui/{app.UI_TOKEN}/api/oauth/revoke-client", new JsonObject { ["clientId"] = client });
            Assert.Equal(200, revokeStatus);
            using var revokedAccess = new HttpRequestMessage(HttpMethod.Get, root + "/mcp");
            revokedAccess.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Js.Str(refreshed["access_token"]));
            using var revokedResponse = await Http.SendAsync(revokedAccess);
            Assert.Equal(HttpStatusCode.Unauthorized, revokedResponse.StatusCode);
            using var revokedOldAccess = new HttpRequestMessage(HttpMethod.Get, root + "/mcp");
            revokedOldAccess.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var revokedOldResponse = await Http.SendAsync(revokedOldAccess);
            Assert.Equal(HttpStatusCode.Unauthorized, revokedOldResponse.StatusCode);
        }
        finally { await server.StopAsync(); app.Dispose(); }
    }

    [Fact]
    public async Task OAuth_requires_pkce_and_exact_registered_redirect_uri_and_denial_issues_no_code()
    {
        var (app, server, root, client, redirect) = await StartClient();
        try
        {
            var resource = root + "/mcp";
            var verifier = B64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var badRedirect = await Http.GetAsync(AuthorizeUrl(root, client, redirect + "/attacker", resource, challenge, "state"));
            Assert.Equal(HttpStatusCode.BadRequest, badRedirect.StatusCode);

            var noPkce = root + "/oauth/authorize?response_type=code&client_id=" + Uri.EscapeDataString(client)
                + "&redirect_uri=" + Uri.EscapeDataString(redirect) + "&state=s&resource=" + Uri.EscapeDataString(resource);
            using var noPkceResponse = await Http.GetAsync(noPkce);
            Assert.Equal(HttpStatusCode.BadRequest, noPkceResponse.StatusCode);

            await Http.GetAsync(AuthorizeUrl(root, client, redirect, resource, challenge, "deny-state"));
            var requests = (JsonArray)T.Run(() => Task.FromResult((JsonArray)app.Snapshot()["oauthApprovals"]!));
            var requestId = Js.Str(requests[0]!["id"]);
            var (denyStatus, _) = await PostJson(root + $"/ui/{app.UI_TOKEN}/api/oauth/resolve", new JsonObject { ["id"] = requestId, ["allow"] = false });
            Assert.Equal(200, denyStatus);
            var denied = JsonNode.Parse(await Http.GetStringAsync(root + "/oauth/authorize/status?id=" + Uri.EscapeDataString(requestId)))!;
            Assert.Equal("denied", Js.Str(denied["status"]));
            Assert.Null(denied["code"]);
        }
        finally { await server.StopAsync(); app.Dispose(); }
    }

    [Fact]
    public async Task OAuth_revocation_accepts_public_clients_without_client_authentication()
    {
        var (app, server, root, client, redirect) = await StartClient();
        try
        {
            var resource = root + "/mcp";
            var verifier = B64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            await Http.GetAsync(AuthorizeUrl(root, client, redirect, resource, challenge, "revoke-state"));
            var requests = (JsonArray)T.Run(() => Task.FromResult((JsonArray)app.Snapshot()["oauthApprovals"]!));
            var requestId = Js.Str(requests[0]!["id"]);
            Assert.True(T.Run(() => Task.FromResult(app.ResolveOAuthRequest(requestId, true, "test"))));
            var status = JsonNode.Parse(await Http.GetStringAsync(root + "/oauth/authorize/status?id=" + Uri.EscapeDataString(requestId)))!;
            var callback = new Uri(Js.Str(status["location"]));
            var code = callback.Query.TrimStart('?').Split('&').Select(x => x.Split('=', 2)).ToDictionary(x => Uri.UnescapeDataString(x[0]), x => Uri.UnescapeDataString(x[1]))["code"];
            using var tokenResponse = await Http.PostAsync(root + "/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["client_id"] = client, ["code"] = code,
                ["redirect_uri"] = redirect, ["code_verifier"] = verifier, ["resource"] = resource,
            }));
            Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
            var token = JsonNode.Parse(await tokenResponse.Content.ReadAsStringAsync())!;
            var access = Js.Str(token["access_token"]);

            using var revoke = await Http.PostAsync(root + "/oauth/revoke", new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = access }));
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
            using var mcp = new HttpRequestMessage(HttpMethod.Get, root + "/mcp");
            mcp.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
            using var afterRevoke = await Http.SendAsync(mcp);
            Assert.Equal(HttpStatusCode.Unauthorized, afterRevoke.StatusCode);
        }
        finally { await server.StopAsync(); app.Dispose(); }
    }

}
