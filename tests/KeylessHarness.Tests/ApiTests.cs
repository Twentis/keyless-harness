using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>The REST API for your own programs (/api/v1) on a real server.</summary>
public class ApiTests
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    sealed class RealApp : App, IDisposable
    {
        readonly string home = Directory.CreateTempSubdirectory("keyless-api-").FullName;
        public RealApp()
        {
            var a = Args.Parse(new[] { "--no-tunnel", "--no-open", "--no-window", "--no-log", "--auto", "--wait", "5" }, out _);
            a.Root = Path.Combine(home, "work");
            Directory.CreateDirectory(a.Root);
            Init(a, home);
        }
        public void Dispose() { try { Directory.Delete(home, true); } catch { } }
    }

    static async Task<(int status, JsonObject body)> Req(HttpMethod m, string url, string key, JsonNode body = null, (string k, string v)? header = null)
    {
        var r = new HttpRequestMessage(m, url);
        if (key != null) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (header is { } h) r.Headers.Add(h.k, h.v);
        if (body != null) r.Content = new StringContent(Js.Stringify(body), Js.Utf8, "application/json");
        var res = await Http.SendAsync(r);
        return ((int)res.StatusCode, Js.Parse(await res.Content.ReadAsStringAsync()) as JsonObject);
    }

    static async Task WithServer(Func<RealApp, string, Task> body)
    {
        using var app = new RealApp();
        var port = T.FreePort();
        app.args.Port = port;
        var server = app.MakeServer(IPAddress.Loopback, port);
        await server.StartAsync();
        try { await body(app, $"http://127.0.0.1:{port}/api/v1"); }
        finally { await server.StopAsync(); }
    }

    static string NewKey(App app, string scope, bool internet = false) => T.Run(async () => app.CreateApiKey("test " + scope, scope, internet).key);

    [Fact]
    public Task Without_a_valid_key_nothing_is_answered() => WithServer(async (app, api) =>
    {
        Assert.Equal(401, (await Req(HttpMethod.Get, api + "/status", null)).status);
        Assert.Equal(401, (await Req(HttpMethod.Get, api + "/status", "nck_wrong")).status);
        // the MCP token is not an API key
        Assert.Equal(401, (await Req(HttpMethod.Get, api + "/status", app.TOKEN)).status);
    });

    [Fact]
    public Task A_full_key_talks_to_the_agent_and_reads_the_chat() => WithServer(async (app, api) =>
    {
        var key = NewKey(app, "full");
        var (st, idx) = await Req(HttpMethod.Get, api, key);
        Assert.Equal(200, st);
        Assert.Contains("/messages", Js.Stringify(idx!["endpoints"]));

        var (s2, sent) = await Req(HttpMethod.Post, api + "/messages", key, new JsonObject { ["text"] = "build it" });
        Assert.Equal(200, s2);
        Assert.True(Js.Truthy(sent!["ok"]));
        Assert.Contains(app.Lead.Inbox, m => m.Text == "build it");

        var (_, msgs) = await Req(HttpMethod.Get, api + "/messages", key);
        var user = ((JsonArray)msgs!["messages"]!).Last()!;
        Assert.Equal("build it", Js.Str(user["text"]));
        Assert.Equal("api:test full", Js.Str(user["source"]));

        // long-poll: the call waits for the agent's answer
        var since = (long)Js.Num(sent["eid"]);
        var poll = Req(HttpMethod.Get, api + $"/events?since={since}&wait=20&types=agent", key);
        await Task.Delay(300);
        Assert.False(poll.IsCompleted);
        T.Run(async () => app.Emit("agent", new JsonObject { ["text"] = "done" }));
        var (_, ev) = await poll;
        var got = Assert.Single((JsonArray)ev!["events"]!);
        Assert.Equal("done", Js.Str(got!["text"]));
    });

    [Fact]
    public Task Tools_can_be_called_directly() => WithServer(async (app, api) =>
    {
        var key = NewKey(app, "full");
        var (_, w) = await Req(HttpMethod.Post, api + "/tools/write_file", key, new JsonObject { ["path"] = "hello.txt", ["content"] = "hi from a script" });
        Assert.True(Js.Truthy(w!["ok"]), Js.Stringify(w));
        var (_, r) = await Req(HttpMethod.Post, api + "/tools/read_file", key, new JsonObject { ["path"] = "hello.txt" });
        Assert.Contains("hi from a script", Js.Str(r!["text"]));
        var (_, c) = await Req(HttpMethod.Post, api + "/tools/run_command", key, new JsonObject { ["command"] = "echo api-ok" });
        Assert.Contains("api-ok", Js.Str(c!["text"]));
        var (_, f) = await Req(HttpMethod.Get, api + "/files?path=hello.txt", key);
        Assert.Equal("hi from a script", Js.Str(f!["text"]));
        // tools of the agent's listen loop are not offered
        Assert.Equal(404, (await Req(HttpMethod.Post, api + "/tools/wait_for_user_message", key, new JsonObject())).status);
        var (_, list) = await Req(HttpMethod.Get, api + "/tools", key);
        Assert.Contains("run_command", Js.Stringify(list));
        Assert.DoesNotContain("send_message", Js.Stringify(list));
    });

    [Fact]
    public Task A_read_key_can_only_look() => WithServer(async (app, api) =>
    {
        var key = NewKey(app, "read");
        Assert.Equal(200, (await Req(HttpMethod.Get, api + "/status", key)).status);
        Assert.Equal(403, (await Req(HttpMethod.Post, api + "/messages", key, new JsonObject { ["text"] = "x" })).status);
        Assert.Equal(403, (await Req(HttpMethod.Post, api + "/tools/write_file", key, new JsonObject { ["path"] = "a.txt", ["content"] = "x" })).status);
        Assert.Equal(403, (await Req(HttpMethod.Post, api + "/stop", key)).status);
        Assert.Equal(200, (await Req(HttpMethod.Post, api + "/tools/list_dir", key, new JsonObject { ["path"] = "." })).status);
        Assert.False(File.Exists(Path.Combine(app.ROOT, "a.txt")));
    });

    [Fact]
    public Task A_local_key_is_refused_through_a_proxy_and_revoking_works() => WithServer(async (app, api) =>
    {
        var key = NewKey(app, "full");
        Assert.Equal(403, (await Req(HttpMethod.Get, api + "/status", key, null, ("X-Forwarded-For", "203.0.113.9"))).status);
        // only the hash is stored
        var cfg = File.ReadAllText(Path.Combine(app.CONFIG_DIR, "config.json"));
        Assert.DoesNotContain(key, cfg);
        var id = T.Run(async () => Js.Str(app.ApiKeyList()[0]!["id"]));
        Assert.True(T.Run(async () => app.RevokeApiKey(id)));
        Assert.Equal(401, (await Req(HttpMethod.Get, api + "/status", key)).status);
    });

    [Fact]
    public Task Events_stream_as_server_sent_events() => WithServer(async (app, api) =>
    {
        var key = NewKey(app, "read");
        var req = new HttpRequestMessage(HttpMethod.Get, api + "/stream?types=agent");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", res.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await res.Content.ReadAsStreamAsync());
        Assert.StartsWith(":", await reader.ReadLineAsync());
        T.Run(async () => app.Emit("agent", new JsonObject { ["text"] = "streamed" }));
        string line;
        var deadline = DateTime.Now.AddSeconds(10);
        do { line = await reader.ReadLineAsync(); } while (line != null && !line.StartsWith("data:") && DateTime.Now < deadline);
        Assert.Contains("streamed", line);
    });
}
