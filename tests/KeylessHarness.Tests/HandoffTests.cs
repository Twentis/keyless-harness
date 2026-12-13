using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-28: a compact handoff when an MCP client reconnects, the adaptive wait_for_user_message interval and the
/// asleep-agent check for the UI.</summary>
public class HandoffTests
{
    static string Text(JsonObject r) => string.Join("\n", ((JsonArray)r["content"]!).Select(c => Js.Str(c!["text"])));

    static JsonObject Call(TestApp app, AgentSlot who, string tool, JsonObject args) => T.Run(async () =>
    {
        app.SetCurrentAgent(who);
        return await app.CallTool(tool, args, ToolCtx.None);
    });

    static JsonObject Turn(string role, string text) => new() { ["role"] = role, ["content"] = text };

    static AgentSlot TeamWithHelper(TestApp app)
    {
        T.Run(async () => Assert.True(app.SaveTeam(new JsonArray(
            new JsonObject { ["name"] = "lead" },
            new JsonObject { ["name"] = "helper" })).ok));
        return app.agents[1];
    }

    [Fact]
    public void A_brand_new_empty_session_gets_no_handoff()
    {
        using var app = new TestApp();
        app.Recent = () => new List<JsonObject>();
        var text = Text(Call(app, app.Lead, "list_dir", new JsonObject()));
        Assert.Contains("[keyless] Connected", text);
        Assert.DoesNotContain("Handoff", text);
        var h = app.HandoffSnapshot(app.Lead);
        Assert.False(h.HasState);
        Assert.Equal("", h.Text);
        Assert.False(h.Asleep);
    }

    [Fact]
    public void A_reconnect_hands_over_turns_changes_tasks_and_claims()
    {
        using var app = new TestApp();
        var helper = TeamWithHelper(app);
        var blob = new string('A', 400);
        app.Recent = () => new List<JsonObject>
        {
            Turn("user", "very old request"),
            Turn("assistant", "very old reply"),
            Turn("user", "please fix the parser\n\nscreenshot: data:image/png;base64," + blob),
            Turn("assistant", "Fixed parser.cs, tests green. Raw dump " + blob),
            Turn("user", "now ship v0.6"),
            Turn("assistant", "Building the installer"),
        };
        Call(app, helper, "team_board", new JsonObject { ["action"] = "add", ["title"] = "Ship v0.6 installer", ["assignee"] = "helper" });
        Call(app, helper, "claim_files", new JsonObject { ["paths"] = new JsonArray("src/parser.cs") });
        app.fileChanges.Add(new App.FileChangeEntry { Id = "c1", Path = Path.Combine(app.HomeDir, "work", "src", "parser.cs"), Action = "edit", Time = Js.Now() });

        helper.Session.Briefed = false; // the platform reconnected: a new session on the same agent link
        var text = Text(Call(app, helper, "list_dir", new JsonObject()));
        Assert.Contains("[keyless] Connected", text);
        Assert.Contains("[keyless] Handoff", text);
        Assert.Contains("now ship v0.6", text);
        Assert.Contains("Building the installer", text);
        Assert.Contains("please fix the parser", text);
        Assert.DoesNotContain("very old request", text); // only the last few turns
        Assert.DoesNotContain(blob[..100], text);         // no base64 or raw blobs
        Assert.Contains("[data]", text);
        Assert.Contains("Recorded file changes: 1 (latest: src/parser.cs)", text);
        Assert.Matches(new Regex(@"Your open board tasks: #\d+ \[todo\] Ship v0\.6 installer"), text);
        Assert.Contains("Your claimed files: src/parser.cs", text);
        Assert.Contains("Resume point", text);

        var h = app.HandoffSnapshot(helper);
        Assert.True(h.HasState);
        Assert.True(h.Text.Length <= App.HANDOFF_MAX_CHARS, $"{h.Text.Length} chars");
        Assert.Equal(4, h.Turns.Count);
        Assert.Single(h.OpenTasks);
        Assert.Equal(1, h.ClaimCount);
        Assert.Equal(1, h.ChangeCount);

        // only the first result of the session carries it
        Assert.DoesNotContain("Handoff", Text(Call(app, helper, "list_dir", new JsonObject())));
    }

    [Fact]
    public void The_handoff_stays_bounded_with_a_lot_of_state()
    {
        using var app = new TestApp();
        var helper = TeamWithHelper(app);
        var words = string.Join(" ", Enumerable.Range(0, 1500).Select(i => "word" + i));
        app.Recent = () => Enumerable.Range(0, 40).Select(i => Turn(i % 2 == 0 ? "user" : "assistant", $"turn {i} {words}")).ToList();
        var root = Path.Combine(app.HomeDir, "work");
        for (var i = 0; i < 100; i++)
            app.fileChanges.Add(new App.FileChangeEntry { Id = "c" + i, Path = Path.Combine(root, "src", new string('d', 60), $"file{i}_{new string('x', 60)}.cs"), Action = "write", Time = Js.Now() + i });
        for (var i = 0; i < 10; i++)
            app.board.Add(new App.TeamTask { Id = 100 + i, Title = $"task {i} " + new string('t', 300), Assignee = "helper", Status = "doing", Updated = Js.Now() });
        for (var i = 0; i < 20; i++)
            app.claims[Path.Combine(root, "claimed", $"c{i}_{new string('y', 70)}.cs")] = new App.Claim { Agent = "helper", Until = 0 };
        Call(app, helper, "list_dir", new JsonObject()); // the helper is online

        var h = app.HandoffSnapshot(helper);
        Assert.True(h.HasState);
        Assert.True(h.Text.Length <= App.HANDOFF_MAX_CHARS, $"{h.Text.Length} chars");
        Assert.StartsWith("[keyless] Handoff", h.Text);
        Assert.Contains("turn 39", h.Text);
        Assert.Contains("Recorded file changes: 100", h.Text);
        Assert.Contains("file99_", h.Text);
        Assert.Contains("(+15 more)", h.Text);
        Assert.Contains("Resume point", h.Text);
        Assert.Equal(20, h.ClaimCount);
    }

    [Fact]
    public void Handoff_clean_drops_blobs_and_cuts_safely()
    {
        Assert.Equal("a b [data] c", App.HandoffClean("a\n\n  b data:image/jpeg;base64," + new string('Q', 200) + " c", 100));
        Assert.Equal("x [data]", App.HandoffClean("x " + new string('Z', 120), 100));
        Assert.Equal("abcd\u2026", App.HandoffClean("abcdefghij", 5));
        var emoji = "ab\U0001F600\U0001F600";
        var cut = App.HandoffClean(emoji, 4);
        Assert.False(char.IsHighSurrogate(cut[^2]));
        Assert.Equal("", App.HandoffClean(null, 10));
    }

    [Fact]
    public void The_adaptive_wait_starts_short_backs_off_and_resets_on_a_message()
    {
        if (!App.AdaptiveWait) return;
        using var app = new TestApp("--wait", "90");
        T.Run(async () =>
        {
            app.SetCurrentAgent(app.Lead);
            var none = new JsonObject();
            Assert.Equal(5, app.AdaptiveWaitSecondsFor(none));
            var expected = new[] { 10, 20, 40, 80, 90, 90 };
            foreach (var e in expected) { app.NoteWaitResult(false); Assert.Equal(e, app.AdaptiveWaitSecondsFor(none)); }
            // an explicit timeout_seconds is honoured exactly as before (B8)
            Assert.Equal(12, app.AdaptiveWaitSecondsFor(new JsonObject { ["timeout_seconds"] = 12 }));
            Assert.Equal(90, app.AdaptiveWaitSecondsFor(new JsonObject { ["timeout_seconds"] = 600 }));
            Assert.Equal(90, app.WaitSecondsFor(none));
            app.NoteWaitResult(true);
            Assert.Equal(5, app.AdaptiveWaitSecondsFor(none));
            Assert.Equal(0, app.IdlePollsOf(app.Lead));
        });
    }

    [Fact]
    public void Real_work_resets_the_pace_and_neutral_calls_do_not()
    {
        if (!App.AdaptiveWait) return;
        using var app = new TestApp("--wait", "90");
        Call(app, app.Lead, "list_dir", new JsonObject());
        T.Run(async () => { app.SetCurrentAgent(app.Lead); for (var i = 0; i < 3; i++) app.NoteWaitResult(false); });
        Call(app, app.Lead, "get_instructions", new JsonObject());
        Assert.Equal(3, app.IdlePollsOf(app.Lead));
        Assert.Equal(40, T.Run(async () => { app.SetCurrentAgent(app.Lead); return app.AdaptiveWaitSecondsFor(new JsonObject()); }));
        Call(app, app.Lead, "list_dir", new JsonObject());
        Assert.Equal(0, app.IdlePollsOf(app.Lead));
        Assert.Equal(5, T.Run(async () => { app.SetCurrentAgent(app.Lead); return app.AdaptiveWaitSecondsFor(new JsonObject()); }));
    }

    [Fact]
    public void Waiting_messages_make_the_next_wait_short()
    {
        if (!App.AdaptiveWait) return;
        using var app = new TestApp("--wait", "60");
        T.Run(async () =>
        {
            app.SetCurrentAgent(app.Lead);
            for (var i = 0; i < 4; i++) app.NoteWaitResult(false);
            Assert.Equal(60, app.AdaptiveWaitSecondsFor(new JsonObject()));
            app.Lead.Session.TeamNews = true;
            Assert.Equal(5, app.AdaptiveWaitSecondsFor(new JsonObject()));
            app.Lead.Session.TeamNews = false;
            app.PushUserMessage("queued");
            Assert.Equal(5, app.AdaptiveWaitSecondsFor(new JsonObject()));
        });
    }

    [Fact]
    public void A_wait_without_timeout_after_work_returns_quickly_and_counts_as_idle()
    {
        if (!App.AdaptiveWait) return;
        using var app = new TestApp("--wait", "30");
        Call(app, app.Lead, "list_dir", new JsonObject());
        var sw = Stopwatch.StartNew();
        var text = Text(Call(app, app.Lead, "wait_for_user_message", new JsonObject()));
        sw.Stop();
        Assert.StartsWith(App.NO_MESSAGES, text);
        Assert.True(sw.Elapsed.TotalSeconds >= 4.5, $"returned after {sw.Elapsed.TotalSeconds:F1} s");
        Assert.True(sw.Elapsed.TotalSeconds < 12, $"returned after {sw.Elapsed.TotalSeconds:F1} s");
        Assert.Equal(1, app.IdlePollsOf(app.Lead));
    }

    [Fact]
    public void An_agent_is_asleep_only_when_silent_long_with_something_waiting()
    {
        using var app = new TestApp();
        var a = app.Lead;
        var now = Js.Now();
        Assert.False(app.IsAsleep(a, now)); // never connected
        a.LastSeen = now - App.ASLEEP_MS - 1000;
        Assert.False(app.IsAsleep(a, now)); // silent, but nothing waits for it
        T.Run(async () => app.PushUserMessage("wake up"));
        Assert.NotEmpty(a.Inbox);
        Assert.True(app.IsAsleep(a, now));
        Assert.True(Js.Truthy(app.HandoffSnapshot(a).ToJson()["asleep"]) || !app.IsAsleep(a, Js.Now()));
        a.LastSeen = now - 1000;
        Assert.False(app.IsAsleep(a, now)); // seen recently
        Assert.False(app.IsAsleep(null, now));
    }
}
