using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-5 backend: the context meter reports exactly what the agent receives.</summary>
public class ContextTests
{
    static void Add(TestApp app, string type, string text) =>
        app.history.Add(new JsonObject { ["type"] = type, ["text"] = text });

    static int N(JsonObject o, string key) => (int)Js.NumOr(o[key], 0);

    [Fact]
    public void A_fresh_chat_reports_empty_context_and_the_limits()
    {
        using var app = new TestApp();
        var s = app.ContextSnapshot();
        Assert.Equal(0, N(s, "messages"));
        Assert.Equal(40, N(s, "maxMessages"));
        Assert.Equal(0, N(s, "messageChars"));
        Assert.Equal(32000, N(s, "maxMessageChars"));
        Assert.Equal(0, N(s, "memoryEntries"));
        Assert.Equal(60, N(s, "maxMemoryEntries"));
        Assert.Equal(0, N(s, "memoryChars"));
        Assert.Equal(16000, N(s, "maxMemoryChars"));
        Assert.Equal(0, N(s, "totalChars"));
        Assert.Equal(48000, N(s, "maxChars"));
        Assert.Equal(0, N(s, "approxTokens"));
        Assert.Equal(0, N(s, "pct"));
        Assert.True(Js.Truthy(s["memoryEnabled"])); // memory is on by default
    }

    [Fact]
    public void Message_usage_matches_the_messages_the_agent_receives()
    {
        using var app = new TestApp();
        var before = app.history.Count;
        Add(app, "user", "hello");
        Add(app, "agent", "hi there");
        Add(app, "tool", "a tool result is not part of the chat context");
        Add(app, "system", "a system line is not part of the chat context either");
        var recent = app.RecentChatMessages();
        var s = app.ContextSnapshot();
        Assert.Equal(2, recent.Count);
        Assert.Equal(2, N(s, "messages"));
        Assert.Equal(recent.Sum(m => Js.Str(m["content"]).Length), N(s, "messageChars"));
        Assert.Equal("hello".Length + "hi there".Length, N(s, "messageChars"));
        Assert.Equal(before + 4, N(s, "historyCount"));
        Assert.Equal(N(s, "messageChars") + N(s, "memoryChars"), N(s, "totalChars"));
    }

    [Fact]
    public void The_40_message_and_32000_character_limits_are_the_real_cut()
    {
        using var app = new TestApp();
        for (int i = 0; i < 45; i++) Add(app, i % 2 == 0 ? "user" : "agent", new string('x', 1000));
        var recent = app.RecentChatMessages();
        var s = app.ContextSnapshot();
        Assert.True(recent.Count <= 40);
        Assert.Equal(recent.Count, N(s, "messages"));
        Assert.True(N(s, "messageChars") <= 32000);
        Assert.Equal(32000, N(s, "messageChars")); // 32 full messages fill the character budget exactly
        Assert.Equal(32, N(s, "messages"));
        Assert.Equal(45, N(s, "historyCount"));
    }

    [Fact]
    public void Memory_usage_matches_the_memory_the_agent_receives_and_stops_at_60_entries()
    {
        using var app = new TestApp();
        for (int i = 0; i < 65; i++) app.memory.Add(new App.MemEntry { Id = "m" + i, Text = "fact " + i, At = "2026-01-01" });
        var ctx = (JsonObject)JsonNode.Parse(app.AgentContext())!;
        var lines = ((JsonArray)ctx["memory"]!).Select(x => Js.Str(x)).Where(l => l.Trim().Length > 0).ToList();
        var s = app.ContextSnapshot();
        Assert.Equal(60, lines.Count);
        Assert.Equal(lines.Count, N(s, "memoryEntries"));
        Assert.Equal(lines.Sum(l => l.Length), N(s, "memoryChars"));
        Assert.True(N(s, "memoryChars") <= 16000);
        Assert.True(Js.Truthy(s["memoryEnabled"]));
    }

    [Fact]
    public void Disabled_memory_takes_no_room_in_the_context()
    {
        using var app = new TestApp();
        app.memory.Add(new App.MemEntry { Id = "m1", Text = "remember me", At = "2026-01-01" });
        app.S.Memory = false;
        Add(app, "user", "hello");
        var s = app.ContextSnapshot();
        Assert.False(Js.Truthy(s["memoryEnabled"]));
        Assert.Equal(0, N(s, "memoryEntries"));
        Assert.Equal(0, N(s, "memoryChars"));
        Assert.Equal(N(s, "messageChars"), N(s, "totalChars"));
        var ctx = (JsonObject)JsonNode.Parse(app.AgentContext())!;
        Assert.Equal("disabled", Js.Str(ctx["memory"]));
    }

    [Fact]
    public void Tokens_and_percent_follow_the_total()
    {
        using var app = new TestApp();
        // Each message is capped at 3000 characters, so 8 x 1000 is exactly the 8000 characters measured here.
        for (int i = 0; i < 8; i++) Add(app, "user", new string('y', 1000));
        var s = app.ContextSnapshot();
        Assert.Equal(8000, N(s, "totalChars"));
        Assert.Equal(N(s, "totalChars") / 4, N(s, "approxTokens"));
        Assert.Equal(17, N(s, "pct")); // 8000 of 48000 is 16.7 percent
        Assert.InRange(N(s, "pct"), 1, 100);
    }
}
