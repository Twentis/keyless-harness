using System.Diagnostics;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>B8: wait_for_user_message can wait less than the waitSeconds setting (clients that cut calls at 30 s), never more.
/// P-1: the guide describes the listening loop, and the first result says when window messages are waiting.</summary>
public class WaitTimeoutTests
{
    static string Text(JsonObject r) => string.Join("\n", ((JsonArray)r["content"]!).Select(c => Js.Str(c!["text"])));

    static JsonObject Call(TestApp app, string tool, JsonObject args) => T.Run(async () =>
    {
        app.SetCurrentAgent(app.Lead);
        return await app.CallTool(tool, args, ToolCtx.None);
    });

    [Fact]
    public void Timeout_seconds_is_clamped_between_5_and_the_wait_setting()
    {
        using var app = new TestApp("--wait", "30");
        Assert.Equal(30, app.WaitSecondsFor(new JsonObject()));
        Assert.Equal(25, app.WaitSecondsFor(new JsonObject { ["timeout_seconds"] = 25 }));
        Assert.Equal(12, app.WaitSecondsFor(new JsonObject { ["timeout_seconds"] = 12.7 }));
        Assert.Equal(5, app.WaitSecondsFor(new JsonObject { ["timeout_seconds"] = 1 }));
        Assert.Equal(30, app.WaitSecondsFor(new JsonObject { ["timeout_seconds"] = 600 }));
        Assert.Equal(30, app.WaitSecondsFor(new JsonObject { ["timeout_seconds"] = -3 }));
        Assert.Equal(30, app.WaitSecondsFor(new JsonObject { ["timeout_seconds"] = "abc" }));
        Assert.Equal(30, app.WaitSecondsFor(null));
    }

    [Fact]
    public void A_short_timeout_returns_no_messages_early()
    {
        using var app = new TestApp("--wait", "30");
        Call(app, "list_dir", new JsonObject()); // the first call of a session carries the "Connected" line
        var sw = Stopwatch.StartNew();
        var text = Text(Call(app, "wait_for_user_message", new JsonObject { ["timeout_seconds"] = 5 }));
        sw.Stop();
        Assert.StartsWith(App.NO_MESSAGES, text);
        Assert.True(sw.Elapsed.TotalSeconds >= 4.5, $"returned after {sw.Elapsed.TotalSeconds:F1} s");
        Assert.True(sw.Elapsed.TotalSeconds < 15, $"returned after {sw.Elapsed.TotalSeconds:F1} s");
    }

    [Fact]
    public void A_long_timeout_never_waits_past_the_setting()
    {
        using var app = new TestApp("--wait", "5");
        Call(app, "list_dir", new JsonObject());
        var sw = Stopwatch.StartNew();
        var text = Text(Call(app, "wait_for_user_message", new JsonObject { ["timeout_seconds"] = 60 }));
        sw.Stop();
        Assert.StartsWith(App.NO_MESSAGES, text);
        Assert.True(sw.Elapsed.TotalSeconds < 15, $"returned after {sw.Elapsed.TotalSeconds:F1} s");
    }

    [Fact]
    public void A_message_still_arrives_with_timeout_seconds()
    {
        using var app = new TestApp("--wait", "30");
        T.Run(async () => app.PushUserMessage("hi with timeout"));
        var text = Text(Call(app, "wait_for_user_message", new JsonObject { ["timeout_seconds"] = 10 }));
        Assert.Contains("hi with timeout", text);
    }

    [Fact]
    public void The_schema_offers_timeout_seconds_and_the_description_stays_short()
    {
        using var app = new TestApp();
        var tool = app.TOOL_MAP["wait_for_user_message"];
        Assert.Equal("number", Js.Str(tool.InputSchema["properties"]!["timeout_seconds"]!["type"]));
        Assert.Null(tool.InputSchema["required"]);
        Assert.True(tool.Description.Length < 500);
    }

    [Fact]
    public void The_guide_describes_the_listening_loop()
    {
        Assert.Contains("## Listening", App.AGENT_PROMPT);
        Assert.Contains("Right after connecting, call wait_for_user_message", App.AGENT_PROMPT);
        Assert.Contains("/stop", App.AGENT_PROMPT);
        // the repo copy of the prompt is the same text
        var repo = File.ReadAllText(T.RepoFile("AGENT_PROMPT.md")).Replace("\r\n", "\n").Trim();
        Assert.Equal(App.AGENT_PROMPT.Replace("\r\n", "\n").Trim(), repo);
    }

    [Fact]
    public void The_first_result_says_how_many_messages_wait_in_the_window()
    {
        using var app = new TestApp();
        T.Run(async () => app.PushUserMessage("one"));
        T.Run(async () => app.PushUserMessage("two"));
        var text = Text(Call(app, "list_dir", new JsonObject()));
        Assert.Contains("[keyless] Connected", text);
        Assert.Contains("Waiting in the keyless window: 2 messages", text);
    }

    [Fact]
    public void No_queue_note_when_nothing_waits()
    {
        using var app = new TestApp();
        var text = Text(Call(app, "list_dir", new JsonObject()));
        Assert.Contains("[keyless] Connected", text);
        Assert.DoesNotContain("Waiting in the keyless window", text);
    }

    [Fact]
    public void Messages_from_a_cut_wait_come_again_once_when_the_agent_listens_again()
    {
        using var app = new TestApp("--wait", "30");
        Call(app, "list_dir", new JsonObject());
        T.Run(async () => app.PushUserMessage("lost one"));
        Assert.Contains("lost one", Text(Call(app, "wait_for_user_message", new JsonObject { ["timeout_seconds"] = 5 })));
        // the platform cut that call: the agent never saw the reply and simply listens again
        var again = Text(Call(app, "wait_for_user_message", new JsonObject { ["timeout_seconds"] = 5 }));
        Assert.Contains("lost one", again);
        Assert.Contains("unanswered", again);
        // only once: after that it is plain silence
        Assert.StartsWith(App.NO_MESSAGES, Text(Call(app, "wait_for_user_message", new JsonObject { ["timeout_seconds"] = 5 })));
    }

    [Fact]
    public void Messages_the_agent_acted_on_are_not_handed_over_again()
    {
        using var app = new TestApp("--wait", "30");
        Call(app, "list_dir", new JsonObject());
        T.Run(async () => app.PushUserMessage("seen one"));
        Assert.Contains("seen one", Text(Call(app, "wait_for_user_message", new JsonObject { ["timeout_seconds"] = 5 })));
        Call(app, "list_dir", new JsonObject());
        Assert.StartsWith(App.NO_MESSAGES, Text(Call(app, "wait_for_user_message", new JsonObject { ["timeout_seconds"] = 5 })));
    }
}
