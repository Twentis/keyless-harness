using Microsoft.Extensions.DependencyInjection;
// Bridge between the agent and a running Blender or Roblox Studio.
// The app (through its add-on / plugin) asks this server for code to run and sends the result back.
//
//   keyless bridge serve                      start the bridge (keep it running)
//   keyless bridge status                     show which apps are connected
//   keyless bridge run blender script.py      run a Python file inside Blender
//   keyless bridge run roblox script.luau     run a Luau file inside Roblox Studio
//   keyless bridge run blender --code "print(bpy.app.version_string)"
//
// Options: --port <n> (default 8791, or KEYLESS_BRIDGE_PORT), --timeout <sec> (default 60, for run).

using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using KeylessHarness.Core;

namespace KeylessHarness;

public static class Bridge
{
    static readonly string[] APPS = { "blender", "roblox" };

    public static int Run(string[] argv)
    {
        var cli = new Cli(argv);
        var port = (int)Js.NumOr(JsonValue.Create(cli.Opt("--port", Environment.GetEnvironmentVariable("KEYLESS_BRIDGE_PORT") ?? "8791")), 8791);
        var timeout = Math.Max(1, Js.NumOr(JsonValue.Create(cli.Opt("--timeout", "60")), 60));
        var code = cli.Opt("--code", null);
        var cmd = cli.At(0);
        var rest = cli.Argv.Skip(1).ToList();
        switch (cmd)
        {
            case "serve": Serve(port); return 0;
            case "status": return Status(port).GetAwaiter().GetResult();
            case "run": return RunCode(port, rest, code, timeout).GetAwaiter().GetResult();
            default:
                Console.WriteLine("Usage: keyless bridge serve | status | run <blender|roblox> <file> [--code \"<text>\"] [--timeout <sec>] [--port <n>]");
                return cmd != null ? 1 : 0;
        }
    }

    // ───────────── server ─────────────
    sealed class AppState { public readonly Queue<JsonObject> Queue = new(); public Action<JsonObject> Waiter; public long LastSeen; public int Busy; }

    static void Serve(int port)
    {
        const int POLL_MS = 15_000;   // how long an app's request is held when there is nothing to run
        const int ALIVE_MS = 30_000;  // an app that asked within this time counts as connected
        var loop = new EventLoop();
        loop.Start();
        var state = APPS.ToDictionary(a => a, _ => new AppState());
        var jobs = new Dictionary<string, Action<JsonObject>>();
        var nextId = 1;
        bool Connected(AppState s) => s.Waiter != null || s.Busy > 0 || Js.Now() - s.LastSeen < ALIVE_MS;

        async Task Json(HttpContext ctx, int code, JsonNode obj)
        {
            ctx.Response.StatusCode = code;
            ctx.Response.ContentType = "application/json";
            if (obj != null) await ctx.Response.WriteAsync(Js.Stringify(obj));
        }

        async Task<JsonObject> Body(HttpContext ctx) => JsonNode.Parse(await App.ReadBody(ctx, 5_000_000) is { Length: > 0 } t ? t : "{}") as JsonObject ?? new JsonObject();

        async Task Handler(HttpContext ctx)
        {
            // Only local programs may talk to the bridge. A web page cannot send the X-Bridge header
            // without permission, and the Host check stops addresses that only pretend to be local.
            var host = System.Text.RegularExpressions.Regex.Replace(ctx.Request.Headers.Host.ToString(), @":\d+$", "");
            if (!new[] { "127.0.0.1", "localhost", "[::1]" }.Contains(host) || ctx.Request.Headers.ContainsKey("origin") || ctx.Request.Headers["x-bridge"].ToString() != "1")
            { await Json(ctx, 403, new JsonObject { ["error"] = "forbidden" }); return; }
            var method = ctx.Request.Method;
            var path = ctx.Request.Path.Value;

            if (method == "GET" && path == "/status")
            {
                var o = new JsonObject();
                foreach (var a in APPS) o[a] = Connected(state[a]);
                await Json(ctx, 200, o); return;
            }

            if (method == "GET" && path == "/poll")
            {
                if (!state.TryGetValue(ctx.Request.Query["app"].ToString(), out var s)) { await Json(ctx, 400, new JsonObject { ["error"] = "unknown app" }); return; }
                s.LastSeen = Js.Now();
                if (s.Queue.Count > 0) { await Json(ctx, 200, s.Queue.Dequeue()); return; }
                s.Waiter?.Invoke(null); // a newer request replaces the old one
                var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
                Action<JsonObject> finish = null;
                var timer = loop.SetTimeout(POLL_MS, () => finish(null));
                finish = job =>
                {
                    EventLoop.Clear(timer);
                    if (s.Waiter == finish) s.Waiter = null;
                    s.LastSeen = Js.Now();
                    if (ctx.RequestAborted.IsCancellationRequested) { if (job != null) s.Queue.Enqueue(job); tcs.TrySetResult(null); return; }
                    tcs.TrySetResult(job);
                };
                s.Waiter = finish;
                using var reg = ctx.RequestAborted.Register(() => loop.Post(() => { if (s.Waiter == finish) { EventLoop.Clear(timer); s.Waiter = null; } tcs.TrySetResult(null); }));
                var job = await tcs.Task;
                if (ctx.RequestAborted.IsCancellationRequested) return;
                if (job != null) await Json(ctx, 200, job); else ctx.Response.StatusCode = 204;
                return;
            }

            if (method == "POST" && path == "/result")
            {
                var b = await Body(ctx);
                var id = Js.Str(b["id"]);
                var found = jobs.TryGetValue(id, out var done);
                done?.Invoke(new JsonObject { ["ok"] = Js.Truthy(b["ok"]), ["output"] = Js.Str(b["output"]) });
                await Json(ctx, 200, new JsonObject { ["received"] = found });
                return;
            }

            if (method == "POST" && path == "/run")
            {
                var b = await Body(ctx);
                var app = Js.Str(b["app"]);
                if (!state.TryGetValue(app, out var s)) { await Json(ctx, 400, new JsonObject { ["error"] = $"unknown app, use one of: {string.Join(", ", APPS)}" }); return; }
                var codeText = Js.StrOrNull(b["code"]);
                if (codeText == null || codeText.Trim().Length == 0) { await Json(ctx, 400, new JsonObject { ["error"] = "no code" }); return; }
                if (!Connected(s)) { await Json(ctx, 409, new JsonObject { ["error"] = "not connected" }); return; }
                var id = (nextId++).ToString();
                var ms = (int)(Math.Min(Math.Max(Js.NumOr(b["timeout"], 60), 1), 3600) * 1000);
                var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
                var timer = loop.SetTimeout(ms, () => tcs.TrySetResult(null));
                jobs[id] = r => { EventLoop.Clear(timer); tcs.TrySetResult(r); };
                s.Busy++;
                var job = new JsonObject { ["id"] = id, ["code"] = codeText };
                if (s.Waiter != null) s.Waiter(job); else s.Queue.Enqueue(job);
                var result = await tcs.Task;
                jobs.Remove(id);
                s.Busy--;
                var left = s.Queue.Where(j => Js.Str(j["id"]) != id).ToList();
                s.Queue.Clear(); foreach (var j in left) s.Queue.Enqueue(j);
                if (result == null) { await Json(ctx, 504, new JsonObject { ["error"] = "timeout" }); return; }
                await Json(ctx, 200, result);
                return;
            }
            await Json(ctx, 404, new JsonObject { ["error"] = "not found" });
        }

        WebApplication Make(IPAddress ip)
        {
            var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = Array.Empty<string>(), ContentRootPath = AppContext.BaseDirectory });
            b.Logging.ClearProviders();
        b.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostLifetime, NullLifetime>();
            b.WebHost.ConfigureKestrel(o => { o.AddServerHeader = false; o.Listen(ip, port); });
            var web = b.Build();
            web.Run(ctx => loop.InvokeAsync(async () =>
            {
                try { await Handler(ctx); }
                catch (Exception e) { try { if (!ctx.Response.HasStarted) await Json(ctx, 400, new JsonObject { ["error"] = e.Message }); } catch { } }
            }));
            return web;
        }

        try { Make(IPAddress.Loopback).StartAsync().GetAwaiter().GetResult(); }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.ToString().Contains("address already in use", StringComparison.OrdinalIgnoreCase) || e.InnerException is System.Net.Sockets.SocketException
                ? $"Port {port} is busy. The bridge may already be running (check: keyless bridge status), or use --port."
                : $"Bridge error: {e.Message}");
            Environment.Exit(1);
        }
        try { Make(IPAddress.IPv6Loopback).StartAsync().GetAwaiter().GetResult(); } catch { } // Roblox Studio may resolve "localhost" to IPv6; optional
        Console.WriteLine($"Bridge is running on http://127.0.0.1:{port}. Waiting for Blender and Roblox Studio. Stop with Ctrl+C.");
        Thread.Sleep(Timeout.Infinite);
    }

    // ───────────── client ─────────────
    static async Task<(int status, JsonNode data)> Call(int port, string method, string path, JsonNode body, int ms)
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        using var cts = new CancellationTokenSource(ms);
        var req = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{port}{path}");
        req.Headers.Add("X-Bridge", "1");
        if (body != null) req.Content = new StringContent(Js.Stringify(body), Js.Utf8, "application/json");
        try
        {
            var r = await http.SendAsync(req, cts.Token);
            return ((int)r.StatusCode, Js.Parse(await r.Content.ReadAsStringAsync(cts.Token)));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { return (504, new JsonObject { ["error"] = "timeout" }); }
        catch
        {
            Console.Error.WriteLine($"The bridge is not running on port {port}. Start it and keep it running: keyless bridge serve");
            Environment.Exit(3);
            return (0, null);
        }
    }

    static async Task<int> Status(int port)
    {
        var (_, data) = await Call(port, "GET", "/status", null, 5000);
        foreach (var a in APPS) Console.WriteLine($"{a}: {(Js.Truthy(Js.Get(data, a)) ? "connected" : "not connected")}");
        return 0;
    }

    static async Task<int> RunCode(int port, List<string> rest, string code, double timeout)
    {
        var app = rest.ElementAtOrDefault(0);
        var file = rest.ElementAtOrDefault(1);
        if (!APPS.Contains(app) || (file == null && code == null))
        {
            Console.Error.WriteLine("Usage: keyless bridge run <blender|roblox> <file>   or   keyless bridge run <blender|roblox> --code \"<text>\"");
            return 1;
        }
        if (code == null)
        {
            try { code = await File.ReadAllTextAsync(file); } catch (Exception e) { Console.Error.WriteLine($"Cannot read {file}: {e.Message}"); return 1; }
        }
        var (st, data) = await Call(port, "POST", "/run", new JsonObject { ["app"] = app, ["code"] = code, ["timeout"] = timeout }, (int)((timeout + 5) * 1000));
        if (st == 200)
        {
            var output = Js.Str(Js.Get(data, "output"));
            if (output.Trim().Length > 0) Console.WriteLine(output.TrimEnd());
            var ok = Js.Truthy(Js.Get(data, "ok"));
            if (!ok) Console.Error.WriteLine($"[{app}] the code failed");
            return ok ? 0 : 1;
        }
        if (st == 409)
        {
            Console.Error.WriteLine(app == "blender"
                ? "Blender is not connected. Open Blender with the keyless bridge add-on enabled (see the skill instructions), then try again."
                : "Roblox Studio is not connected. Open a place in Roblox Studio with the keyless plugin installed and its toolbar button on (see the skill instructions), then try again.");
            return 2;
        }
        if (st == 504)
        {
            Console.Error.WriteLine($"No answer from {app} in {Js.NumStr(timeout)} s. The code may still be running there, or a dialog is open in the app. Use --timeout for long tasks.");
            return 4;
        }
        Console.Error.WriteLine($"Bridge error: {Js.Str(Js.Get(data, "error"), st.ToString())}");
        return 1;
    }
}
