using System.Diagnostics;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>ID-4: system_stats reports CPU, memory, disks, uptime and battery without changing anything.</summary>
public class SystemStatsTests
{
    static JsonObject Call(TestApp app) => T.Run(async () =>
    {
        app.SetCurrentAgent(app.Lead);
        var r = await app.CallTool("system_stats", new JsonObject(), ToolCtx.None);
        var text = string.Join("\n", ((JsonArray)r["content"]!).Select(c => Js.Str(c!["text"])));
        // the first result of a session starts with a one-line "Connected" notice
        if (text.StartsWith("[keyless]")) text = text[(text.IndexOf("\n\n", StringComparison.Ordinal) + 2)..];
        return JsonNode.Parse(text) as JsonObject ?? throw new Xunit.Sdk.XunitException("the result is not JSON: " + text);
    });

    [Fact]
    public void The_tool_is_in_the_tool_list_with_a_read_only_schema()
    {
        var tools = JsonNode.Parse(File.ReadAllText(T.RepoFile("src/KeylessHarness/Resources/tools.json")))!;
        var t = ((JsonArray)tools["tools"]!).Select(x => (JsonObject)x!).FirstOrDefault(x => Js.Str(x["name"]) == "system_stats");
        Assert.NotNull(t);
        Assert.Contains("CPU", Js.Str(t!["description"]));
        Assert.Empty((JsonObject)t["inputSchema"]!["properties"]!);
    }

    [Fact]
    public void Search_tools_marks_system_stats_as_read_only()
    {
        using var app = new TestApp("--auto", "--code-mode", "hybrid");
        var text = T.Run(async () =>
        {
            app.SetCurrentAgent(app.Lead);
            var r = await app.CallTool("search_tools", new JsonObject { ["query"] = "system_stats" }, ToolCtx.None);
            var s = string.Join("\n", ((JsonArray)r["content"]!).Select(c => Js.Str(c!["text"])));
            return s.StartsWith("[keyless]") ? s[(s.IndexOf("\n\n", StringComparison.Ordinal) + 2)..] : s;
        });
        var json = JsonNode.Parse(text) as JsonObject;
        Assert.NotNull(json);
        var entry = ((JsonArray)json!["tools"]!).Cast<JsonObject>().First(x => Js.Str(x["name"]) == "system_stats");
        Assert.True(Js.Truthy(entry["read_only"]));
    }

    [Fact]
    public void The_answer_has_the_expected_shape()
    {
        using var app = new TestApp("--auto");
        var o = Call(app);

        Assert.False(string.IsNullOrWhiteSpace(Js.Str(o["os"])));
        Assert.False(string.IsNullOrWhiteSpace(Js.Str(o["architecture"])));
        Assert.False(string.IsNullOrWhiteSpace(Js.Str(o["runtime"])));

        var cpu = o["cpu"] as JsonObject;
        Assert.NotNull(cpu);
        var load = Js.NumOr(cpu!["load_percent"], -1);
        Assert.InRange(load, 0, 100);
        Assert.Equal(Environment.ProcessorCount, (int)Js.NumOr(cpu["cores"], 0));

        var mem = o["memory"] as JsonObject;
        Assert.NotNull(mem);
        var total = (long)Js.NumOr(mem!["total_bytes"], 0);
        var free = (long)Js.NumOr(mem["free_bytes"], 0);
        Assert.True(total > 0, "memory total must be known");
        Assert.InRange(free, 0, total);

        var disks = o["disks"] as JsonArray;
        Assert.NotNull(disks);
        if (OperatingSystem.IsWindows())
        {
            Assert.NotEmpty(disks!);
            foreach (var d in disks!.Cast<JsonObject>())
            {
                Assert.False(string.IsNullOrWhiteSpace(Js.Str(d["name"])));
                var dt = (long)Js.NumOr(d["total_bytes"], 0);
                Assert.True(dt > 0);
                Assert.InRange((long)Js.NumOr(d["free_bytes"], 0), 0, dt);
                Assert.InRange(Js.NumOr(d["used_percent"], -1), 0, 100);
            }
        }

        Assert.True((long)Js.NumOr(o["uptime_seconds"], -1) >= 0);
        Assert.Contains("m", Js.Str(o["uptime"]));

        if (o["battery"] is JsonObject b)
        {
            Assert.InRange((int)Js.NumOr(b["percent"], -1), 0, 100);
            Assert.True(b["charging"] is JsonValue);
        }
    }

    [Fact]
    public void The_tool_answers_quickly_and_changes_nothing()
    {
        using var app = new TestApp("--auto");
        var sw = Stopwatch.StartNew();
        Call(app);
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed.TotalSeconds:0.0}s");
        Assert.DoesNotContain(app.Emitted, e => e.type == "file"); // read-only: no file events
    }

    [Fact]
    public void Percent_and_drive_name_helpers_handle_edge_cases()
    {
        Assert.Equal(0, App.Percent(10, 0));
        Assert.Equal(0, App.Percent(-50, 100));
        Assert.Equal(100, App.Percent(250, 100));
        Assert.Equal(33.3, App.Percent(1, 3));

        Assert.Equal("/", App.FormatDriveName("/"));
        Assert.Equal("C:", App.FormatDriveName(@"C:\"));
        Assert.Equal("/mnt/data", App.FormatDriveName("/mnt/data/"));
    }

    [Fact]
    public void Mac_battery_parser_does_not_treat_discharging_as_charging()
    {
        var dis = App.ParseMacBattery("Now drawing from 'Battery Power'\n -InternalBattery-0 (id=1)\t72%; discharging; 4:15 remaining");
        Assert.NotNull(dis);
        Assert.Equal(72, (int)Js.NumOr(dis!["percent"], -1));
        Assert.False(Js.Truthy(dis["charging"]));

        var chg = App.ParseMacBattery("Now drawing from 'AC Power'\n -InternalBattery-0 (id=1)\t85%; charging; 0:45 remaining");
        Assert.NotNull(chg);
        Assert.Equal(85, (int)Js.NumOr(chg!["percent"], -1));
        Assert.True(Js.Truthy(chg["charging"]));

        var acDis = App.ParseMacBattery("Now drawing from 'AC Power'\n -InternalBattery-0 (id=1)\t60%; discharging; 2:00 remaining");
        Assert.NotNull(acDis);
        Assert.False(Js.Truthy(acDis!["charging"]));

        Assert.Null(App.ParseMacBattery("Now drawing from 'AC Power' (no batteries)"));
    }

    [Fact]
    public void Mac_vm_stat_parser_uses_reported_or_system_page_size()
    {
        var arm = "Mach Virtual Memory Statistics: (page size of 16384 bytes)\nPages free: 100.\n";
        Assert.Equal(100L * 16384, App.ParseMacFreeBytes(arm, 4096));

        var intel = "Mach Virtual Memory Statistics: (page size of 4096 bytes)\nPages free: 100.\n";
        Assert.Equal(100L * 4096, App.ParseMacFreeBytes(intel, 16384));

        var noHeader = "Pages free: 50.\n";
        Assert.Equal(50L * 16384, App.ParseMacFreeBytes(noHeader, 16384));
    }

    [Fact]
    public void RunToolText_enforces_timeout_and_kills_hung_process()
    {
        var sw = Stopwatch.StartNew();
        var res = OperatingSystem.IsWindows()
            ? App.RunToolText("cmd.exe", new[] { "/c", "ping -n 6 127.0.0.1 >nul" }, timeoutMs: 250)
            : App.RunToolText("/bin/sh", new[] { "-c", "sleep 5" }, timeoutMs: 250);
        sw.Stop();
        Assert.Equal("", res);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2.5), $"hung for {sw.Elapsed.TotalSeconds:0.0}s");
    }

    [Fact]
    public void System_stats_respects_cancellation_token()
    {
        using var app = new TestApp("--auto");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var r = T.Run(async () =>
        {
            app.SetCurrentAgent(app.Lead);
            return await app.CallTool("system_stats", new JsonObject(), new ToolCtx { Signal = cts.Token });
        });
        Assert.True(Js.Truthy(r["isError"]));
    }
}
