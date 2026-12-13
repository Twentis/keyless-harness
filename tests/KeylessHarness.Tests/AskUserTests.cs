using System.Text.Json.Nodes;
using KeylessHarness.Core;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-22 (part 1): Structured interactive ask_user polls — single/multi-select, Other, batches &amp; HTTP API.</summary>
public class AskUserTests
{
    static async Task<(int status, JsonObject json)> CallQuestionApi(TestApp env, string sub, JsonObject body)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "POST";
        ctx.Response.Body = new MemoryStream();
        await env.HandleQuestionsApi(ctx, "POST", sub, body);
        ctx.Response.Body.Position = 0;
        var text = await new StreamReader(ctx.Response.Body).ReadToEndAsync();
        return (ctx.Response.StatusCode, JsonNode.Parse(text) as JsonObject ?? new JsonObject());
    }

    [Fact]
    public void ParseAskUserItems_supports_legacy_single_question_and_structured_batches()
    {
        var legacy = App.ParseAskUserItems(new JsonObject
        {
            ["question"] = "Pick a color",
            ["options"] = new JsonArray("Red", "Blue", "Red"),
        });
        Assert.Single(legacy);
        Assert.Equal("q1", legacy[0].Id);
        Assert.Equal("Pick a color", legacy[0].Prompt);
        Assert.Equal(new[] { "Red", "Blue" }, legacy[0].Options);
        Assert.False(legacy[0].MultiSelect);
        Assert.True(legacy[0].AllowOther);

        var batch = App.ParseAskUserItems(new JsonObject
        {
            ["questions"] = new JsonArray
            {
                new JsonObject { ["id"] = "db", ["prompt"] = "Database?", ["options"] = new JsonArray("Postgres", "SQLite"), ["allow_other"] = false },
                new JsonObject { ["id"] = "feat", ["prompt"] = "Extras?", ["options"] = new JsonArray("Auth", "Logs"), ["multi_select"] = true },
            },
        });
        Assert.Equal(2, batch.Count);
        Assert.Equal("db", batch[0].Id);
        Assert.False(batch[0].AllowOther);
        Assert.True(batch[1].MultiSelect);
        Assert.True(batch[1].AllowOther);
    }

    [Fact]
    public async Task AskUser_resolves_multi_select_and_other_via_AnswerQuestion_and_http_api()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();

        var callTask = env.CallTool("ask_user", new JsonObject
        {
            ["question"] = "Which modules?",
            ["options"] = new JsonArray("Auth", "Billing", "Metrics"),
            ["multi_select"] = true,
            ["allow_other"] = true,
            ["timeout_seconds"] = 10,
        }, new ToolCtx());

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline && env.pendingQuestions.Count == 0)
            await Task.Delay(15);

        Assert.Single(env.pendingQuestions);
        var qid = env.pendingQuestions[0].Qid;
        Assert.Single(env.QuestionsSnapshot());

        // Reject empty answer cleanly
        var (stEmpty, _) = await CallQuestionApi(env, "/api/question/answer", new JsonObject { ["qid"] = qid });
        Assert.Equal(400, stEmpty);

        // Answer with two selected options + Other custom text
        var (stOk, jOk) = await CallQuestionApi(env, "/api/question/answer", new JsonObject
        {
            ["qid"] = qid,
            ["selected"] = new JsonArray("Auth", "Metrics"),
            ["other"] = "Audit trail",
        });
        Assert.Equal(200, stOk);
        Assert.True(Js.Truthy(jOk["ok"]));
        Assert.Empty(env.pendingQuestions);

        var mcpRes = await callTask;
        Assert.False(Js.Truthy(mcpRes["isError"]));
        var txt = Js.Str(Js.Path(mcpRes, "content", 0, "text"));
        Assert.Contains("Auth", txt);
        Assert.Contains("Metrics", txt);
        Assert.Contains("Audit trail", txt);
        Assert.Contains(env.Emitted, e => e.type == "user" && Js.Str(e.data["text"]).Contains("Audit trail"));
    }

    [Fact]
    public async Task AskUser_multi_question_batch_and_dismiss_work_cleanly()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();

        var call1 = env.CallTool("ask_user", new JsonObject
        {
            ["questions"] = new JsonArray
            {
                new JsonObject { ["id"] = "lang", ["prompt"] = "Language?", ["options"] = new JsonArray("C#", "Rust") },
                new JsonObject { ["id"] = "ci", ["prompt"] = "CI?", ["options"] = new JsonArray("GitHub Actions", "None") },
            },
            ["timeout_seconds"] = 10,
        }, new ToolCtx());

        while (env.pendingQuestions.Count == 0) await Task.Delay(15);
        var qid1 = env.pendingQuestions[0].Qid;
        var (ok1, err1, _) = env.AnswerQuestion(qid1, new JsonObject
        {
            ["answers"] = new JsonArray
            {
                new JsonObject { ["id"] = "lang", ["selected"] = new JsonArray("C#") },
                new JsonObject { ["id"] = "ci", ["selected"] = new JsonArray("GitHub Actions") },
            },
        });
        Assert.True(ok1, err1);
        var r1 = await call1;
        var t1 = Js.Str(Js.Path(r1, "content", 0, "text"));
        Assert.Contains("C#", t1);
        Assert.Contains("GitHub Actions", t1);

        // Dismiss test
        var call2 = env.CallTool("ask_user", new JsonObject { ["question"] = "Skip me?", ["timeout_seconds"] = 10 }, new ToolCtx());
        while (env.pendingQuestions.Count == 0) await Task.Delay(15);
        var qid2 = env.pendingQuestions[0].Qid;
        var (stDis, _) = await CallQuestionApi(env, "/api/question/dismiss", new JsonObject { ["qid"] = qid2, ["reason"] = "later" });
        Assert.Equal(200, stDis);
        var r2 = await call2;
        Assert.Contains("dismissed", Js.Str(Js.Path(r2, "content", 0, "text")));
    }

    [Fact]
    public void Desktop_and_Web_wire_interactive_question_cards_and_web_live_job_streaming()
    {
        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        var ru = File.ReadAllText(T.RepoFile("src/KeylessHarness/Resources/ru.json"));

        Assert.Contains("void SyncQuestions(JsonArray list)", mw);
        Assert.Contains("_app.AnswerQuestion(qid, payload)", mw);
        Assert.Contains("_app.DismissQuestion(qid", mw);
        Assert.Contains("id=\"questions\"", ui);
        Assert.Contains("function syncQuestions(list)", ui);
        Assert.Contains("/api/question/answer", ui);
        Assert.Contains("/api/question/dismiss", ui);
        Assert.Contains("case 'job_output':", ui);
        Assert.Contains("case 'job_end':", ui);
        Assert.Contains("\"Send answer\"", ru);
    }

    [Fact]
    public async Task AskUser_duplicate_answer_id_does_not_throw_500()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();
        var call = env.CallTool("ask_user", new JsonObject
        {
            ["questions"] = new JsonArray { new JsonObject { ["id"] = "q1", ["prompt"] = "Pick?", ["options"] = new JsonArray("A", "B") } },
            ["timeout_seconds"] = 10,
        }, new ToolCtx());
        while (env.pendingQuestions.Count == 0) await Task.Delay(15);
        var qid = env.pendingQuestions[0].Qid;
        var (st, _) = await CallQuestionApi(env, "/api/question/answer", new JsonObject
        {
            ["qid"] = qid,
            ["answers"] = new JsonArray
            {
                new JsonObject { ["id"] = "q1", ["selected"] = new JsonArray("A") },
                new JsonObject { ["id"] = "q1", ["selected"] = new JsonArray("B") },
            },
        });
        Assert.Equal(200, st);
        var r = await call;
        Assert.Contains("B", Js.Str(Js.Path(r, "content", 0, "text")));
    }
}
