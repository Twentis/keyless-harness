using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>What reaches the agent is data: messages and events as JSON, no prompts offered as user messages.</summary>
public class DataNotInstructionsTests
{
    static string Text(JsonObject r) => string.Join("\n", ((JsonArray)r["content"]!).Select(c => Js.Str(c!["text"])));

    static JsonObject Call(TestApp app, string tool, JsonObject args) => T.Run(async () =>
    {
        app.SetCurrentAgent(app.Lead);
        return await app.CallTool(tool, args, ToolCtx.None);
    });

    /// <summary>The JSON part of a result (the first result of a session starts with a one-line "Connected" notice).</summary>
    static JsonNode Json(string text) => JsonNode.Parse(text[text.IndexOf('{')..])!;

    static JsonObject Rpc(TestApp app, int id, string method, JsonObject p = null) => T.Run(async () =>
    {
        app.SetCurrentAgent(app.Lead);
        return await app.HandleRpc(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = p ?? new JsonObject() }, ToolCtx.None);
    });

    [Fact]
    public void Wait_returns_the_messages_as_json()
    {
        using var app = new TestApp();
        T.Run(async () => app.PushUserMessage("hello there"));
        var r = Json(Text(Call(app, "wait_for_user_message", new JsonObject())));
        Assert.Equal("messages", Js.Str(r["status"]));
        Assert.Equal("hello there", Js.Str(r["messages"]![0]!["text"]));
        Assert.Equal("user", Js.Str(r["messages"]![0]!["from"]));
    }

    [Fact]
    public void A_new_chat_is_an_event()
    {
        using var app = new TestApp();
        T.Run(async () => app.NewChat("second"));
        var text = Text(Call(app, "wait_for_user_message", new JsonObject()));
        Assert.Equal("new_chat", Js.Str(Json(text)["events"]![0]!["event"]));
        Assert.DoesNotContain("no longer apply", text);
        Assert.DoesNotContain("CONTEXT CLEARED", text);
    }

    [Fact]
    public void Skills_that_apply_by_themselves_come_without_their_text()
    {
        using var app = new TestApp();
        T.Run(async () => Embedded.UnpackSkills(app.BUILTIN_SKILLS));
        T.Run(async () => app.PushUserMessage("сделай коммит"));
        var skill = Json(Text(Call(app, "wait_for_user_message", new JsonObject())))["messages"]![0]!["skills"]![0]!;
        Assert.Equal("commit", Js.Str(skill["name"]));
        Assert.False(Js.Truthy(skill["picked_by_user"]));
        Assert.Null(skill["text"]);
    }

    [Fact]
    public void The_only_prompt_is_listen_and_the_guide_is_not_one()
    {
        using var app = new TestApp();
        var init = Rpc(app, 1, "initialize", new JsonObject { ["clientInfo"] = new JsonObject { ["name"] = "x" } });
        Assert.NotNull(init["result"]!["capabilities"]!["prompts"]);
        var prompts = (JsonArray)Rpc(app, 2, "prompts/list")["result"]!["prompts"]!;
        Assert.Equal("listen", Js.Str(Assert.Single(prompts)!["name"]));
        // the usage guide is never offered as a "user" message
        Assert.NotNull(Rpc(app, 3, "prompts/get", new JsonObject { ["name"] = "keyless-agent" })["error"]);
        var listen = Rpc(app, 4, "prompts/get", new JsonObject { ["name"] = "listen" })["result"]!;
        var text = Js.Str(listen["messages"]![0]!["content"]!["text"]);
        Assert.Contains("wait_for_user_message", text);
        Assert.True(text.Length < 300);
        Assert.DoesNotContain("## Listening", text);
    }

    [Fact]
    public void The_step_note_is_shown_and_the_old_thought_field_still_works()
    {
        using var app = new TestApp();
        Call(app, "list_dir", new JsonObject { ["step_note"] = "looking at the folder" });
        Call(app, "list_dir", new JsonObject { ["thought"] = "old field" });
        var notes = app.Emitted.Where(e => e.type == "thought").Select(e => Js.Str(e.data["text"])).ToList();
        Assert.Contains("looking at the folder", notes);
        Assert.Contains("old field", notes);
    }
}
