using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>B31: a chat title reaches agents as a label, not as a user message.</summary>
public class ChatTitleTests
{
    static string Text(JsonObject r) => string.Join("\n", ((JsonArray)r["content"]!).Select(c => Js.Str(c!["text"])));

    static JsonObject Call(TestApp app, AgentSlot who, string tool, JsonObject args) => T.Run(async () =>
    {
        app.SetCurrentAgent(who);
        return await app.CallTool(tool, args, ToolCtx.None);
    });

    const string FirstMessage = "@agent можно ли добавить в keyless вставку новой функции для чатов";
    static string Words(int n) => string.Join(" ", Enumerable.Repeat("слово", n));

    [Fact]
    public void Auto_title_drops_the_leading_mention_and_cuts_at_a_word_boundary()
    {
        using var app = new TestApp();
        T.Run(async () => app.PushUserMessage(FirstMessage));
        var title = app.ChatCur().Title;
        Assert.DoesNotContain("@agent", title);
        Assert.Equal("можно ли добавить в keyless вставку\u2026", title);
        Assert.True(title.Length <= 40);
    }

    [Fact]
    public void AgentContext_exposes_chat_title_not_chat_and_keeps_it_a_label()
    {
        using var app = new TestApp();
        app.ChatCur().Title = "@agent " + Words(20);
        var ctx = (JsonObject)JsonNode.Parse(app.AgentContext())!;
        Assert.Null(ctx["chat"]);
        var title = Js.Str(ctx["chat_title"]);
        Assert.Equal(Words(9) + "\u2026", title);
        Assert.DoesNotContain("@agent", title);
        Assert.True(title.Length <= 60);
    }

    [Fact]
    public void Connected_notice_marks_the_title_as_a_label_not_the_user_message()
    {
        using var app = new TestApp();
        app.ChatCur().Title = "@agent " + Words(20);
        var text = Text(Call(app, app.Lead, "list_dir", new JsonObject()));
        Assert.Contains("Current chat title (a label, not a message): \"", text);
        Assert.DoesNotContain("Current keyless chat:", text);
        Assert.DoesNotContain("@agent", text);
        Assert.Contains("\"" + Words(9) + "\u2026\"", text);
    }

    [Fact]
    public void Handoff_marks_the_title_as_a_label_not_the_user_message()
    {
        using var app = new TestApp();
        app.ChatCur().Title = "@agent " + Words(20);
        app.Recent = () => new List<JsonObject>
        {
            new() { ["role"] = "user", ["content"] = "hello" },
            new() { ["role"] = "assistant", ["content"] = "hi" },
        };
        var h = app.HandoffSnapshot(app.Lead);
        Assert.True(h.HasState);
        var text = Text(Call(app, app.Lead, "list_dir", new JsonObject()));
        Assert.Contains("; chat title (a label, not a message): \"" + Words(9) + "\u2026\"", text);
        Assert.DoesNotContain("@agent", text);
    }

    [Fact]
    public void Chat_events_carry_chat_title_and_no_leading_mention()
    {
        using var app = new TestApp();
        T.Run(async () => app.NewChat("@agent Новая задача"));
        var text = Text(Call(app, app.Lead, "wait_for_user_message", new JsonObject()));
        var ev = JsonNode.Parse(text[text.IndexOf('{')..])!["events"]![0]!;
        Assert.Equal("new_chat", Js.Str(ev["event"]));
        Assert.Equal("Новая задача", Js.Str(ev["chat_title"]));
        Assert.Null(ev["chat"]);
    }

    [Fact]
    public void Mention_only_title_becomes_a_plain_new_chat_label()
    {
        Assert.Equal("New chat", App.AgentChatTitle("@agent", 60));
        Assert.Equal("hello world", App.AgentChatTitle("@agent:model,   hello\n world", 60));
        Assert.Equal("", App.AgentChatTitle(null, 60));
    }

    [Fact]
    public void Titles_never_split_a_surrogate_pair()
    {
        using var app = new TestApp();
        var emoji = "abc " + string.Concat(Enumerable.Repeat("\U0001F600", 30));
        Assert.Equal("abc\u2026", App.AgentChatTitle(emoji, 10));
        T.Run(async () => app.NewChat(new string('a', 59) + "\U0001F600tail"));
        Assert.Equal(new string('a', 59), app.ChatCur().Title);
        var renamed = false;
        T.Run(async () => renamed = app.RenameChat(app.curChat, new string('b', 59) + "\U0001F600tail"));
        Assert.True(renamed);
        Assert.Equal(new string('b', 59), app.ChatCur().Title);
        Assert.False(char.IsHighSurrogate(app.ChatCur().Title[^1]));
    }
}
