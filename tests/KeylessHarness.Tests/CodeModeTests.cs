using System.Diagnostics;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>Code Mode tests: UTF-8/Cyrillic (including capital I = D0 98), timeout cancellation without IOException, and parallel calls.</summary>
public class CodeModeTests
{
    static JsonObject Exec(TestApp app, string code, int? timeoutSec = null, AgentSlot who = null) => T.Run(async () =>
    {
        app.SetCurrentAgent(who ?? app.Lead);
        var args = new JsonObject { ["code"] = code };
        if (timeoutSec.HasValue) args["timeout_sec"] = timeoutSec.Value;
        var res = await app.CallTool("execute_code", args, ToolCtx.None);
        var text = string.Join("\n", ((JsonArray)res["content"]!).Select(c => Js.Str(c!["text"])));
        var brace = text.IndexOf('{');
        Assert.True(brace >= 0, "Expected JSON response, got: " + text);
        var json = JsonNode.Parse(text[brace..])!.AsObject();
        json["_isError"] = Js.Truthy(res["isError"]);
        return json;
    });

    [Fact]
    public void Execute_code_preserves_cyrillic_capital_I_and_unicode_across_stdin_stdout_and_rpc()
    {
        using var app = new TestApp("--auto", "--code-mode", "hybrid");
        // Includes capital Cyrillic I (\u0418 = UTF-8 D0 98, invalid byte 0x98 in cp1251), em-dash (\u2014), diamond (\u25c6)
        const string sample = "\u0418\u0432\u0430\u043d \u0438 \u0418\u0442\u043e\u0433 \u2014 \u043f\u0440\u043e\u0432\u0435\u0440\u043a\u0430 UTF-8 \u25c6";
        var py = $"msg = \"{sample}\"\nkeyless.send_message(msg)\nprint(msg)\nreturn msg";

        var r = Exec(app, py, timeoutSec: 15);
        Assert.True(Js.Truthy(r["ok"]), Js.Stringify(r));
        Assert.False(Js.Truthy(r["_isError"]));
        Assert.Equal(sample, Js.Str(r["result"]));
        Assert.Equal(sample + "\n", Js.Str(r["stdout"]));

        var sent = app.Emitted.Last(e => e.type == "agent").data;
        Assert.Equal(sample, Js.Str(sent["text"]));
        Assert.DoesNotContain('\ufffd', Js.Str(sent["text"]));
    }

    [Fact]
    public void Execute_code_preserves_cyrillic_in_team_message()
    {
        using var app = new TestApp("--auto", "--code-mode", "hybrid");
        T.Run(async () => Assert.True(app.SaveTeam(new JsonArray(
            new JsonObject { ["name"] = "lead" },
            new JsonObject { ["name"] = "helper" })).ok));
        const string note = "\u0418\u0442\u043e\u0433: \u0441\u043e\u043e\u0431\u0449\u0435\u043d\u0438\u0435 \u043a\u043e\u043c\u0430\u043d\u0434\u0435 \u0431\u0435\u0437 \u043a\u0440\u0430\u043a\u043e\u0437\u044f\u0431\u0440 \u2014 \u043e\u043a";
        var py = $"return keyless.team_message(to='helper', text='{note}')";

        var r = Exec(app, py, timeoutSec: 15, who: app.agents[0]);
        Assert.True(Js.Truthy(r["ok"]), Js.Stringify(r));
        var delivered = Assert.Single(app.agents[1].Inbox);
        Assert.Equal(note, delivered.Text);
        Assert.DoesNotContain('\ufffd', delivered.Text);
    }

    [Fact]
    public void Execute_code_timeout_cancels_active_tool_without_IOException()
    {
        using var app = new TestApp("--auto", "--code-mode", "hybrid");
        var sw = Stopwatch.StartNew();
        // wait_for_user_message defaults to >=5s; timeout_sec=1 must cancel inner ToolCtx and return clean timeout
        var r = Exec(app, "return keyless.wait_for_user_message()", timeoutSec: 1);
        sw.Stop();

        Assert.False(Js.Truthy(r["ok"]));
        Assert.True(Js.Truthy(r["_isError"]));
        Assert.Contains("Timeout after 1s", Js.Str(r["error"]));
        Assert.DoesNotContain("IOException", Js.Str(r["error"]));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Expected fast cancellation, took {sw.Elapsed}");
    }

    [Fact]
    public void Execute_code_timeout_during_python_sleep_returns_clean_error()
    {
        using var app = new TestApp("--auto", "--code-mode", "hybrid");
        var r = Exec(app, "import time\ntime.sleep(10)\nreturn 'late'", timeoutSec: 1);

        Assert.False(Js.Truthy(r["ok"]));
        Assert.True(Js.Truthy(r["_isError"]));
        Assert.Contains("Timeout after 1s", Js.Str(r["error"]));
    }

    [Fact]
    public async Task Parallel_execute_code_calls_and_cold_worker_extract_do_not_interfere()
    {
        using var app = new TestApp("--auto", "--code-mode", "hybrid");
        // Remove extracted worker to exercise concurrent cold-start extraction lock
        var worker = Path.Combine(app.CONFIG_DIR, "bin", "code_worker.py");
        if (File.Exists(worker)) File.Delete(worker);

        var tasks = Enumerable.Range(1, 4).Select(i => Task.Run(() =>
        {
            var payload = $"\u0418\u0442\u043e\u0433-{i}-\u0442\u0435\u0441\u0442";
            var py =
                $"import time\n" +
                $"keyless.write_file('p{i}.txt', '{payload}')\n" +
                $"time.sleep(0.15)\n" +
                $"txt = keyless.read_file('p{i}.txt')\n" +
                $"return '{payload}' if '{payload}' in txt else 'MISMATCH:' + txt";
            return (i, expected: payload, res: Exec(app, py, timeoutSec: 20));
        })).ToArray();

        var results = await Task.WhenAll(tasks);
        foreach (var (i, expected, res) in results)
        {
            Assert.True(Js.Truthy(res["ok"]), $"Parallel call #{i} failed: {Js.Stringify(res)}");
            Assert.Equal(expected, Js.Str(res["result"]));
        }
    }
}
