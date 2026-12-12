using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-4: quoting a fragment of the chat. The quote travels with the message (history event, wait_for_user_message,
/// recent-messages context), is normalised and capped, and the Desktop and Web composers send it.</summary>
public class QuoteTests
{
    static string Text(JsonObject r) => string.Join("\n", ((JsonArray)r["content"]!).Select(c => Js.Str(c!["text"])));

    static JsonObject Call(TestApp app, string tool, JsonObject args) => T.Run(async () =>
    {
        app.SetCurrentAgent(app.Lead);
        return await app.CallTool(tool, args, ToolCtx.None);
    });

    static JsonObject LastUser(TestApp app) => app.Emitted.Last(e => e.type == "user").data;

    [Fact]
    public void A_quote_is_trimmed_normalised_and_capped()
    {
        Assert.Null(App.NormQuote(null));
        Assert.Null(App.NormQuote(""));
        Assert.Null(App.NormQuote(" \r\n\t "));
        Assert.Equal("a\nb\nc", App.NormQuote("  a\r\nb\rc  "));
        var longQ = App.NormQuote(new string('x', App.QUOTE_MAX + 500));
        Assert.Equal(App.QUOTE_MAX + 1, longQ.Length);
        Assert.EndsWith("\u2026", longQ);
    }

    [Fact]
    public void The_quote_goes_into_history_and_to_the_agent()
    {
        using var app = new TestApp("--wait", "10");
        T.Run(async () => app.PushUserMessage("why is this slow?", "web", quote: "  for (i = 0; i < n; i++) sleep(1)\r\n"));
        Assert.Equal("for (i = 0; i < n; i++) sleep(1)", Js.Str(LastUser(app)["quote"]));
        Assert.Equal("why is this slow?", Js.Str(LastUser(app)["text"]));
        var text = Text(Call(app, "wait_for_user_message", new JsonObject()));
        Assert.Contains("why is this slow?", text);
        Assert.Contains("\"quote\"", text);
        Assert.Contains("sleep(1)", text);
    }

    [Fact]
    public void A_message_without_a_quote_has_no_quote_field()
    {
        using var app = new TestApp("--wait", "10");
        T.Run(async () => app.PushUserMessage("plain message", "web", quote: "   "));
        Assert.Null(LastUser(app)["quote"]);
        var text = Text(Call(app, "wait_for_user_message", new JsonObject()));
        Assert.Contains("plain message", text);
        Assert.DoesNotContain("\"quote\"", text);
    }

    [Fact]
    public void SendUserMessage_passes_the_quote_along()
    {
        using var app = new TestApp();
        var (ok, _) = T.Run(async () => await app.SendUserMessage("explain", "desktop", quote: "line one\nline two"));
        Assert.True(ok);
        Assert.Equal("line one\nline two", Js.Str(LastUser(app)["quote"]));
    }

    [Fact]
    public void The_chat_context_shows_the_quote_as_markdown()
    {
        using var app = new TestApp();
        app.history.Add(new JsonObject { ["type"] = "agent", ["text"] = "Step 1\nStep 2" });
        app.history.Add(new JsonObject { ["type"] = "user", ["text"] = "why step 2?", ["quote"] = "Step 2\nmore" });
        var last = app.RecentChatMessages().Last();
        Assert.Equal("user", Js.Str(last["role"]));
        Assert.Equal("> Step 2\n> more\n\nwhy step 2?", Js.Str(last["content"]));
        Assert.Contains("> Step 2", app.AgentContext());
    }

    [Fact]
    public void A_long_quote_is_shortened_in_the_context()
    {
        var q = App.QuotedContext(new string('q', 3000));
        Assert.StartsWith("> ", q);
        Assert.True(q.Length < 1100, $"length {q.Length}");
        Assert.EndsWith("\u2026", q);
    }

    [Fact]
    public void The_web_ui_sends_the_quote_and_shows_it()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        Assert.Contains("id=\"qbar\"", ui);
        Assert.Contains("id=\"quoteBtn\"", ui);
        Assert.Contains("quote: q", ui);       // /api/send body
        Assert.Contains("class=\"uq\"", ui);   // the quote in a sent message
    }

    [Fact]
    public void The_desktop_composer_sends_the_quote()
    {
        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));
        Assert.Contains("Quote = q =>", mw);
        Assert.Contains("SetQuote(null)", mw);
        Assert.Contains("pinned, exclude, quote)", mw);
        var feed = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Feed.cs"));
        Assert.Contains("AddQuoteMenu", feed);
        Assert.Contains("QuoteBox(quote", feed);
    }
}
