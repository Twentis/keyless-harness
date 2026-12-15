using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>The C# counterpart of tests/server-smoke.test.cjs, plus the account server and the full sign-in → MCP flow.</summary>
public class ServerTests
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    [Fact]
    public async Task Isolated_server_starts_unlocked_and_serves_ui_and_MCP_immediately()
    {
        using var app = new TestApp();
        var port = T.FreePort();
        app.args.Port = port;
        var server = app.MakeServer(IPAddress.Loopback, port);
        await server.StartAsync();
        try
        {
            Assert.Equal("keyless: ok", await Http.GetStringAsync($"http://127.0.0.1:{port}/health"));
            var ico = await Http.GetAsync($"http://127.0.0.1:{port}/favicon.ico");
            Assert.Equal(200, (int)ico.StatusCode);
            Assert.Equal("image/x-icon", ico.Content.Headers.ContentType?.MediaType);
            var png = await Http.GetAsync($"http://127.0.0.1:{port}/icon.png");
            Assert.Equal(200, (int)png.StatusCode);
            Assert.Equal("image/png", png.Content.Headers.ContentType?.MediaType);
            // OAuth discovery starts with a standards-compliant 401 challenge on the unkeyed MCP endpoint.
            var challenge = await Http.GetAsync($"http://127.0.0.1:{port}/mcp");
            Assert.Equal(401, (int)challenge.StatusCode);
            Assert.Contains("oauth-protected-resource", challenge.Headers.WwwAuthenticate.ToString());
            using var postChallenge = await Http.PostAsync($"http://127.0.0.1:{port}/mcp", new StringContent("{}", Js.Utf8, "application/json"));
            Assert.Equal(401, (int)postChallenge.StatusCode);
            Assert.Contains("oauth-protected-resource", postChallenge.Headers.WwwAuthenticate.ToString());
            using var mcpPreflight = new HttpRequestMessage(HttpMethod.Options, $"http://127.0.0.1:{port}/mcp");
            mcpPreflight.Headers.Add("Origin", "https://mcp-client.example");
            mcpPreflight.Headers.Add("Access-Control-Request-Method", "POST");
            using var mcpPreflightResponse = await Http.SendAsync(mcpPreflight);
            Assert.Equal(HttpStatusCode.NoContent, mcpPreflightResponse.StatusCode);
            Assert.Equal("*", mcpPreflightResponse.Headers.GetValues("Access-Control-Allow-Origin").Single());
            Assert.Equal(404, (int)(await Http.GetAsync($"http://127.0.0.1:{port}/ui/wrong-token")).StatusCode);
            // the tunnel's proxy headers never reach the web UI
            var viaTunnel = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/ui/{app.UI_TOKEN}");
            viaTunnel.Headers.Add("X-Forwarded-For", "203.0.113.5");
            Assert.Equal(404, (int)(await Http.SendAsync(viaTunnel)).StatusCode);
            var uiPage = await Http.GetStringAsync($"http://127.0.0.1:{port}/ui/{app.UI_TOKEN}");
            Assert.Contains("<html", uiPage);
            Assert.Contains("Connect an agent", uiPage);
            Assert.Contains("/manifest.webmanifest", uiPage);

            // Local /app redirects to the active UI token, while tunnel/proxy requests are blocked.
            using var noFollow = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };
            var appRedirect = await noFollow.GetAsync($"http://127.0.0.1:{port}/app");
            Assert.Equal(302, (int)appRedirect.StatusCode);
            Assert.Equal($"/ui/{app.UI_TOKEN}", appRedirect.Headers.Location?.ToString());

            var appViaTunnel = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/app");
            appViaTunnel.Headers.Add("X-Forwarded-For", "203.0.113.5");
            Assert.Equal(404, (int)(await noFollow.SendAsync(appViaTunnel)).StatusCode);

            // DNS rebinding: a page on another site that points its own name at 127.0.0.1 still sends that name as Host,
            // so it must not get the redirect that carries the UI token.
            var appRebound = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/app");
            appRebound.Headers.Host = $"evil.example:{port}";
            Assert.Equal(404, (int)(await noFollow.SendAsync(appRebound)).StatusCode);
            var appLocalhost = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/app");
            appLocalhost.Headers.Host = $"localhost:{port}";
            Assert.Equal(302, (int)(await noFollow.SendAsync(appLocalhost)).StatusCode);

            var manifestResp = await Http.GetAsync($"http://127.0.0.1:{port}/manifest.webmanifest");
            Assert.Equal(200, (int)manifestResp.StatusCode);
            var manifest = JsonNode.Parse(await manifestResp.Content.ReadAsStringAsync())!;
            Assert.Equal("/app", Js.Str(manifest["start_url"]));
            Assert.Equal("standalone", Js.Str(manifest["display"]));

            var swResp = await Http.GetAsync($"http://127.0.0.1:{port}/sw.js");
            Assert.Equal(200, (int)swResp.StatusCode);
            Assert.Equal("/", swResp.Headers.GetValues("Service-Worker-Allowed").Single());
        }
        finally { await server.StopAsync(); }
    }

    static async Task<(int status, JsonNode data)> Post(string url, JsonNode body)
    {
        var r = await Http.PostAsync(url, new StringContent(Js.Stringify(body), Js.Utf8, "application/json"));
        var t = await r.Content.ReadAsStringAsync();
        return ((int)r.StatusCode, Js.Parse(t));
    }

    [Fact]
    public async Task App_serves_MCP_without_accounts_or_limits_and_persists_settings()
    {
        using var app = new TestReal();
        var port = T.FreePort();
        app.args.Port = port;
        var server = app.MakeServer(IPAddress.Loopback, port);
        await server.StartAsync();
        try
        {
            var ui = $"http://127.0.0.1:{port}/ui/{app.UI_TOKEN}";
            var state = JsonNode.Parse(await Http.GetStringAsync(ui + "/api/state"))!;
            Assert.Null(state["account"]);
            Assert.Equal("MCP", Js.Str(state["model"]));
            Assert.Empty((JsonArray)state["modelGroups"]!);
            var mcp = Js.Str(state["mcpUrl"]);

            var (s, r) = await Post(mcp, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "initialize", ["params"] = new JsonObject { ["protocolVersion"] = "2025-03-26", ["clientInfo"] = new JsonObject { ["name"] = "xunit" } } });
            Assert.Equal("2025-03-26", Js.Str(r["result"]!["protocolVersion"]));
            (s, r) = await Post(mcp, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/list" });
            var names = ((JsonArray)r["result"]!["tools"]!).Select(t => Js.Str(t!["name"])).ToList();
            Assert.Contains("wait_for_user_message", names);
            Assert.Contains("http_request", names);
            Assert.DoesNotContain("start_agents", names);
            Assert.DoesNotContain("agents_status", names);

            // a working tool runs freely via MCP without any paid permit
            (s, r) = await Post(mcp, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 3, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "list_dir", ["arguments"] = new JsonObject() } });
            Assert.False(Js.Truthy(r["result"]!["isError"]));

            // a message from the web UI is delivered directly to the waiting MCP agent
            var wait = Post(mcp, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 4, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "wait_for_user_message", ["arguments"] = new JsonObject() } });
            await Task.Delay(500);
            (s, _) = await Post(ui + "/api/send", new JsonObject { ["text"] = "привет из теста" });
            Assert.Equal(200, s);
            var (ws, wr) = await wait;
            Assert.Contains("привет из теста", Js.Str(wr["result"]!["content"]![0]!["text"]));

            (s, r) = await Post(mcp, new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 5, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "write_file", ["arguments"] = new JsonObject { ["path"] = "x/hello.txt", ["content"] = "hi" } } });
            Assert.False(Js.Truthy(r["result"]!["isError"]));
            Assert.Equal("hi", File.ReadAllText(Path.Combine(app.ROOT, "x", "hello.txt")));

            // ngrokToken saved via settings persists to config.json
            (s, _) = await Post(ui + "/api/settings", new JsonObject { ["ngrokToken"] = "test-ngrok-tok" });
            Assert.Equal(200, s);
            Assert.Equal("test-ngrok-tok", Js.Str(app.ReadConfig()["ngrokToken"]));
        }
        finally { await server.StopAsync(); }
    }

    [Fact]
    public async Task ChildProc_starts_without_capture_without_throwing_encoding_error()
    {
        var bin = OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/true";
        var argv = OperatingSystem.IsWindows() ? new[] { "/c", "exit", "0" } : Array.Empty<string>();
        var proc = ChildProc.Start(ChildProc.Psi(bin, argv), null, false, null, false);
        Assert.Equal(0, await proc.Exited);
        using var direct = System.Diagnostics.Process.Start(ChildProc.Psi(bin, argv))!;
        await direct.WaitForExitAsync();
        Assert.Equal(0, direct.ExitCode);
    }

    /// <summary>The real account parts (no overrides), with an isolated home.</summary>
    sealed class TestReal : App, IDisposable
    {
        readonly string home = Directory.CreateTempSubdirectory("keyless-real-").FullName;
        public TestReal()
        {
            var a = Args.Parse(new[] { "--no-tunnel", "--no-open", "--no-window", "--no-log", "--auto", "--wait", "5" }, out _);
            a.Root = Path.Combine(home, "work");
            Directory.CreateDirectory(a.Root);
            Init(a, home);
        }
        public void Dispose() { try { Directory.Delete(home, true); } catch { } }
    }
}
