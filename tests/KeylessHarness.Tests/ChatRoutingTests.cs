using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>Agent thoughts, commands, outputs and replies always go to the chat where the request came from.</summary>
public class ChatRoutingTests
{
    sealed class RealApp : App, IDisposable
    {
        public readonly string HomeDir = Directory.CreateTempSubdirectory("kh-chatroute-").FullName;
        public readonly List<JsonObject> LiveUiEvents = new();

        public RealApp(params string[] argv)
        {
            var a = Args.Parse(argv.Concat(new[] { "--auto", "--no-tunnel", "--no-open", "--no-window", "--no-log" }).ToArray(), out _);
            a.Root = Path.Combine(HomeDir, "work");
            Directory.CreateDirectory(a.Root);
            Init(a, HomeDir);
            OnUiEvent += ev => LiveUiEvents.Add(ev);
        }

        public void Dispose() { try { Directory.Delete(HomeDir, true); } catch { } }
    }

    static JsonObject Call(App app, AgentSlot who, string tool, JsonObject args) => T.Run(async () =>
    {
        app.SetCurrentAgent(who);
        return await app.CallTool(tool, args, ToolCtx.None);
    });

    static string Text(JsonObject r) => string.Join("\n", ((JsonArray)r["content"]!).Select(c => Js.Str(c!["text"])));

    [Fact]
    public void Agent_output_command_and_reply_stay_in_origin_chat_after_switch()
    {
        using var app = new RealApp();
        var chatAId = app.curChat;

        // User asks in Chat A and agent picks up the request
        T.Run(async () => app.PushUserMessage("run check in A"));
        var w = Text(Call(app, app.Lead, "wait_for_user_message", new JsonObject()));
        Assert.Contains("run check in A", w);
        Assert.Equal(chatAId, app.Lead.ActiveChatId);

        // User switches to a new Chat B while agent is still working on Chat A
        T.Run(async () => app.NewChat("Chat B"));
        var chatBId = app.curChat;
        Assert.NotEqual(chatAId, chatBId);
        app.LiveUiEvents.Clear();

        // Agent logs a thought, runs a command, and replies
        Call(app, app.Lead, "log_thought", new JsonObject { ["text"] = "working on A" });
        Call(app, app.Lead, "run_command", new JsonObject { ["command"] = "echo chat-a-marker" });
        Call(app, app.Lead, "send_message", new JsonObject { ["text"] = "answer for A" });

        // Chat B (currently active) must remain completely clean of Chat A's events
        Assert.DoesNotContain(app.history, e => Js.Str(e["text"]).Contains("answer for A") || Js.Str(e["text"]).Contains("working on A"));
        Assert.DoesNotContain(app.history, e => Js.Str(e["type"]) == "command");
        Assert.DoesNotContain(app.LiveUiEvents, e => Js.Str(e["text"]).Contains("answer for A"));

        // Chat A received thought, command, output, command_end, agent reply, and has unread = 1
        var chatA = app.chats.Single(c => c.Id == chatAId);
        Assert.Contains(chatA.Events, e => Js.Str(e["type"]) == "thought" && Js.Str(e["text"]) == "working on A");
        Assert.Contains(chatA.Events, e => Js.Str(e["type"]) == "command");
        Assert.Contains(chatA.Events, e => Js.Str(e["type"]) == "output" && Js.Str(e["chunk"]).Contains("chat-a-marker"));
        Assert.Contains(chatA.Events, e => Js.Str(e["type"]) == "command_end");
        Assert.Contains(chatA.Events, e => Js.Str(e["type"]) == "agent" && Js.Str(e["text"]) == "answer for A");
        Assert.Equal(1, chatA.Unread);

        var listBefore = app.ChatList();
        var metaA = listBefore.OfType<JsonObject>().Single(x => Js.Str(x["id"]) == chatAId);
        Assert.Equal(1, (int)Js.NumOr(metaA["unread"], 0));

        // Switching back to Chat A loads all events and clears unread badge
        T.Run(async () => app.SwitchChat(chatAId));
        Assert.Equal(0, chatA.Unread);
        Assert.Contains(app.history, e => Js.Str(e["type"]) == "agent" && Js.Str(e["text"]) == "answer for A");
    }

    [Fact]
    public void Queued_message_in_chat_A_survives_switch_to_chat_B_and_routes_back_to_A()
    {
        using var app = new RealApp();
        var chatAId = app.curChat;

        // Message queued while agent is not yet waiting
        T.Run(async () => app.PushUserMessage("queued request for A"));
        T.Run(async () => app.NewChat("Chat B"));

        var w = Text(Call(app, app.Lead, "wait_for_user_message", new JsonObject()));
        Assert.Contains("queued request for A", w);

        Call(app, app.Lead, "send_message", new JsonObject { ["text"] = "queued reply for A" });

        Assert.DoesNotContain(app.history, e => Js.Str(e["text"]).Contains("queued reply for A"));
        var chatA = app.chats.Single(c => c.Id == chatAId);
        Assert.Contains(chatA.Events, e => Js.Str(e["type"]) == "agent" && Js.Str(e["text"]) == "queued reply for A");
    }

    [Fact]
    public void Two_team_agents_in_different_chats_do_not_mix_replies()
    {
        using var app = new RealApp();
        T.Run(async () => Assert.True(app.SaveTeam(new JsonArray(
            new JsonObject { ["name"] = "lead" },
            new JsonObject { ["name"] = "helper" })).ok));
        var lead = app.agents[0];
        var helper = app.agents[1];

        var chatAId = app.curChat;
        T.Run(async () => app.PushUserMessage("lead work in A"));
        Assert.Contains("lead work in A", Text(Call(app, lead, "wait_for_user_message", new JsonObject())));

        // Switch to Chat B and message @helper
        T.Run(async () => app.NewChat("Chat B"));
        var chatBId = app.curChat;
        T.Run(async () => app.PushUserMessage("@helper helper work in B"));
        Assert.Contains("helper work in B", Text(Call(app, helper, "wait_for_user_message", new JsonObject())));

        // Both reply while Chat B is open
        Call(app, lead, "send_message", new JsonObject { ["text"] = "from lead to A" });
        Call(app, helper, "send_message", new JsonObject { ["text"] = "from helper to B" });

        // Chat B (open) only has helper's reply
        Assert.Contains(app.history, e => Js.Str(e["type"]) == "agent" && Js.Str(e["text"]) == "from helper to B");
        Assert.DoesNotContain(app.history, e => Js.Str(e["text"]).Contains("from lead to A"));

        // Chat A only has lead's reply
        var chatA = app.chats.Single(c => c.Id == chatAId);
        Assert.Contains(chatA.Events, e => Js.Str(e["type"]) == "agent" && Js.Str(e["text"]) == "from lead to A");
        Assert.DoesNotContain(chatA.Events, e => Js.Str(e["text"]).Contains("from helper to B"));
        Assert.NotEqual(chatAId, chatBId);
    }

    [Fact]
    public void Idle_agent_follows_new_chat_after_finishing_previous_request()
    {
        using var app = new RealApp();
        var chatAId = app.curChat;

        T.Run(async () => app.PushUserMessage("first task"));
        Text(Call(app, app.Lead, "wait_for_user_message", new JsonObject()));
        Call(app, app.Lead, "send_message", new JsonObject { ["text"] = "first done" });

        // User opens Chat B after agent sent a progress reply; a follow-up reply before wait still goes to Chat A
        T.Run(async () => app.NewChat("Chat B"));
        var chatBId = app.curChat;
        Call(app, app.Lead, "send_message", new JsonObject { ["text"] = "followup in A" });
        Assert.DoesNotContain(app.history, e => Js.Str(e["text"]).Contains("followup in A"));
        Assert.Contains(app.chats.Single(c => c.Id == chatAId).Events, e => Js.Str(e["text"]) == "followup in A");

        // Wait returns new_chat event and binds idle agent to Chat B
        var evText = Text(Call(app, app.Lead, "wait_for_user_message", new JsonObject()));
        Assert.Contains("new_chat", evText);
        Assert.Equal(chatBId, app.Lead.ActiveChatId);

        Call(app, app.Lead, "send_message", new JsonObject { ["text"] = "hello in B" });
        Assert.Contains(app.history, e => Js.Str(e["type"]) == "agent" && Js.Str(e["text"]) == "hello in B");
        Assert.NotEqual(chatAId, chatBId);
    }

    [Fact]
    public void Viewing_another_chat_does_not_switch_active_agent_chat_or_wake_listener()
    {
        using var app = new RealApp();
        var chatAId = app.curChat;
        T.Run(async () => app.NewChat("Chat B"));
        var chatBId = app.curChat;
        T.Run(async () => app.SwitchChat(chatAId));

        T.Run(async () => app.PushUserMessage("secret task in A"));
        Assert.Contains("secret task in A", Text(Call(app, app.Lead, "wait_for_user_message", new JsonObject())));
        Assert.Equal(chatAId, app.Lead.ActiveChatId);

        // Switching to Chat B just to read it must NOT bind Lead to B, queue switched_chat, or emit a divider into B
        T.Run(async () => app.SwitchChat(chatBId));
        Assert.Equal(chatAId, app.Lead.ActiveChatId);
        Assert.Empty(app.Lead.Inbox);
        Assert.DoesNotContain(app.history, e => Js.Str(e["type"]) == "divider" && Js.Str(e["text"]).Contains("received the latest messages"));

        // get_instructions called by Lead while user views Chat B must still see Chat A's context
        var instr = Text(Call(app, app.Lead, "get_instructions", new JsonObject()));
        Assert.Contains("secret task in A", instr);
    }
}
