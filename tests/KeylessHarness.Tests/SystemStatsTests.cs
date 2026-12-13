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
}
