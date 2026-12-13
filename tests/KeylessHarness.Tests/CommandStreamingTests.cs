using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-26: Live stdout/stderr streaming for run_command &amp; background jobs + MCP notifications/progress.</summary>
public class CommandStreamingTests
{
    [Fact]
    public async Task RunCommand_tags_stdout_and_stderr_streams_separately()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();
        env.ApplySettings(new JsonObject { ["mode"] = "auto" }, persist: false, silent: true);

        var cmd = OperatingSystem.IsWindows()
            ? "echo OUT_LINE && echo ERR_LINE 1>&2"
            : "echo OUT_LINE; echo ERR_LINE >&2";
        var res = T.Run(() => env.CallTool("run_command", new JsonObject { ["command"] = cmd }, new ToolCtx()));
        Assert.False(Js.Truthy(res["isError"]));

        var outputs = env.Emitted.Where(e => e.type == "output").ToList();
        Assert.NotEmpty(outputs);
        Assert.Contains(outputs, e => Js.Str(e.data["stream"]) == "stdout" && Js.Str(e.data["chunk"]).Contains("OUT_LINE"));
        Assert.Contains(outputs, e => Js.Str(e.data["stream"]) == "stderr" && Js.Str(e.data["chunk"]).Contains("ERR_LINE"));
    }

    [Fact]
    public async Task Background_job_emits_live_job_output_and_job_end_events()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();
        env.ApplySettings(new JsonObject { ["mode"] = "auto" }, persist: false, silent: true);

        var cmd = OperatingSystem.IsWindows()
            ? "echo BG_HELLO && echo BG_ERR 1>&2"
            : "echo BG_HELLO; echo BG_ERR >&2";
        var res = T.Run(() => env.CallTool("run_command", new JsonObject { ["command"] = cmd, ["background"] = true }, new ToolCtx()));
        Assert.False(Js.Truthy(res["isError"]));

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !env.Emitted.Any(e => e.type == "job_end"))
            await Task.Delay(30);

        var jobOuts = env.Emitted.Where(e => e.type == "job_output").ToList();
        Assert.NotEmpty(jobOuts);
        var joined = string.Concat(jobOuts.Select(e => Js.Str(e.data["chunk"])));
        Assert.Contains("BG_HELLO", joined);
        Assert.Contains("BG_ERR", joined);
        var jobEnd = env.Emitted.FirstOrDefault(e => e.type == "job_end");
        Assert.NotNull(jobEnd.data);
        Assert.Equal(0, (int)Js.Num(jobEnd.data["exit"]));
    }

    [Fact]
    public async Task RunCommand_invokes_ReportProgress_and_BuildProgressNotification_matches_mcp_spec()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();
        env.ApplySettings(new JsonObject { ["mode"] = "auto" }, persist: false, silent: true);

        var reports = new List<(double prog, double? total, string msg)>();
        var ctx = new ToolCtx
        {
            ProgressToken = JsonValue.Create("tok-42"),
            ReportProgress = (p, tot, m) => { reports.Add((p, tot, m)); return Task.CompletedTask; },
        };
        var res = T.Run(() => env.CallTool("run_command", new JsonObject { ["command"] = "echo PROGRESS_OK" }, ctx));
        Assert.False(Js.Truthy(res["isError"]));
        Assert.NotEmpty(reports);

        var frame = App.BuildProgressNotification(JsonValue.Create("tok-42"), 1, 10, "step 1");
        Assert.Equal("2.0", Js.Str(frame["jsonrpc"]));
        Assert.Equal("notifications/progress", Js.Str(frame["method"]));
        Assert.Equal("tok-42", Js.Str(Js.Path(frame, "params", "progressToken")));
        Assert.Equal(1, (int)Js.Num(Js.Path(frame, "params", "progress")));
        Assert.Equal(10, (int)Js.Num(Js.Path(frame, "params", "total")));
        Assert.Equal("step 1", Js.Str(Js.Path(frame, "params", "message")));
    }

    [Fact]
    public async Task End_to_end_http_mcp_streams_notifications_progress_over_sse_and_keeps_plain_json_without_token()
    {
        T.Run(() => Task.CompletedTask);
        var port = T.FreePort();
        using var env = new TestApp("--port", port.ToString());
        env.ApplySettings(new JsonObject { ["mode"] = "auto" }, persist: false, silent: true);

        var srv = env.MakeServer(IPAddress.Loopback, port);
        await srv.StartAsync();
        try
        {
            using var http = new HttpClient();
            var url = $"http://127.0.0.1:{port}/mcp/{env.Lead.Key}";

            // 1. With _meta.progressToken + Accept: text/event-stream -> SSE notifications/progress + final result
            var sseReq = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(
                    "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"run_command\",\"arguments\":{\"command\":\"echo SSE_PROG\"},\"_meta\":{\"progressToken\":\"p-7\"}}}",
                    Encoding.UTF8, "application/json"),
            };
            sseReq.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            using var r1 = await http.SendAsync(sseReq);
            Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
            Assert.Contains("text/event-stream", r1.Content.Headers.ContentType?.MediaType ?? "");
            var body1 = await r1.Content.ReadAsStringAsync();
            Assert.Contains("\"method\":\"notifications/progress\"", body1);
            Assert.Contains("\"progressToken\":\"p-7\"", body1);
            Assert.Contains("SSE_PROG", body1);

            // 2. Without progressToken -> plain application/json response (backwards-compatible)
            var jsonReq = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(
                    "{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"tools/call\",\"params\":{\"name\":\"run_command\",\"arguments\":{\"command\":\"echo PLAIN_JSON\"}}}",
                    Encoding.UTF8, "application/json"),
            };
            jsonReq.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
            using var r2 = await http.SendAsync(jsonReq);
            Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
            Assert.Contains("application/json", r2.Content.Headers.ContentType?.MediaType ?? "");
            var body2 = await r2.Content.ReadAsStringAsync();
            Assert.Contains("PLAIN_JSON", body2);
        }
        finally
        {
            await srv.StopAsync();
            await srv.DisposeAsync();
        }
    }
}
