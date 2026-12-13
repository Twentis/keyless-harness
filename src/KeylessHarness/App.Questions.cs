using System.Text.Json.Nodes;
using KeylessHarness.Core;
using Microsoft.AspNetCore.Http;

namespace KeylessHarness;

/// <summary>
/// P-22: Interactive ask_user questionnaires — single-select, multi-select, optional "Other" free-text
/// and multi-question batches, exposed in Snapshot()["questions"], Desktop cards and Web /api/question/*.
/// </summary>
public partial class App
{
    public sealed class QuestionItem
    {
        public string Id = "q1";
        public string Prompt = "";
        public List<string> Options = new();
        public bool MultiSelect;
        public bool AllowOther = true;
        public string Placeholder = "";
    }

    public sealed class PendingQuestion
    {
        public string Qid = "";
        public string Agent = "";
        public string ChatId = "";
        public long CreatedAt;
        public List<QuestionItem> Items = new();
        public TaskCompletionSource<JsonObject> Tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public readonly List<PendingQuestion> pendingQuestions = new();
    int questionSeq;

    static JsonObject QuestionItemJson(QuestionItem q) => new()
    {
        ["id"] = q.Id,
        ["prompt"] = q.Prompt,
        ["options"] = Js.StrArr(q.Options),
        ["multiSelect"] = q.MultiSelect,
        ["allowOther"] = q.AllowOther,
        ["placeholder"] = q.Placeholder,
    };

    public static JsonObject PendingQuestionJson(PendingQuestion pq)
    {
        var first = pq.Items.FirstOrDefault();
        return new JsonObject
        {
            ["qid"] = pq.Qid,
            ["agent"] = pq.Agent,
            ["chatId"] = pq.ChatId,
            ["at"] = pq.CreatedAt,
            ["text"] = first?.Prompt ?? "",
            ["options"] = Js.StrArr(first?.Options ?? new List<string>()),
            ["multiSelect"] = first?.MultiSelect ?? false,
            ["allowOther"] = first?.AllowOther ?? true,
            ["questions"] = Js.Arr(pq.Items.Select(q => (JsonNode)QuestionItemJson(q))),
        };
    }

    public JsonArray QuestionsSnapshot() =>
        Js.Arr(pendingQuestions.Select(pq => (JsonNode)PendingQuestionJson(pq)));

    /// <summary>Parses either legacy ask_user(question, options, multi_select, allow_other) or multi-question questions:[...].</summary>
    public static List<QuestionItem> ParseAskUserItems(JsonObject a)
    {
        var items = new List<QuestionItem>();
        if (a?["questions"] is JsonArray arr && arr.Count > 0)
        {
            int idx = 0;
            foreach (var node in arr.OfType<JsonObject>().Take(6))
            {
                idx++;
                var prompt = Js.Str(node["prompt"], Js.Str(node["question"])).Trim();
                if (prompt.Length == 0) continue;
                var opts = node["options"] is JsonArray o
                    ? o.Select(x => Js.Str(x).Trim()).Where(x => x.Length > 0).Distinct().Take(10).ToList()
                    : new List<string>();
                var id = Js.Str(node["id"]).Trim();
                if (id.Length == 0) id = $"q{idx}";
                var multi = Js.Truthy(node["multi_select"]) || Js.Truthy(node["multiSelect"]) || Js.Str(node["response_type"]) == "multi_select";
                var allowOther = !node.ContainsKey("allow_other") && !node.ContainsKey("allowOther")
                    ? true
                    : Js.Truthy(node["allow_other"]) || Js.Truthy(node["allowOther"]);
                items.Add(new QuestionItem
                {
                    Id = id,
                    Prompt = Js.Slice(prompt, 0, 500),
                    Options = opts,
                    MultiSelect = multi,
                    AllowOther = allowOther,
                    Placeholder = Js.Slice(Js.Str(node["placeholder"]).Trim(), 0, 120),
                });
            }
        }
        if (items.Count == 0)
        {
            var prompt = Js.Str(a?["question"], Js.Str(a?["prompt"])).Trim();
            var opts = a?["options"] is JsonArray o
                ? o.Select(x => Js.Str(x).Trim()).Where(x => x.Length > 0).Distinct().Take(10).ToList()
                : new List<string>();
            var multi = Js.Truthy(a?["multi_select"]) || Js.Truthy(a?["multiSelect"]);
            var allowOther = a == null || (!a.ContainsKey("allow_other") && !a.ContainsKey("allowOther"))
                ? true
                : Js.Truthy(a["allow_other"]) || Js.Truthy(a["allowOther"]);
            items.Add(new QuestionItem
            {
                Id = "q1",
                Prompt = Js.Slice(prompt, 0, 500),
                Options = opts,
                MultiSelect = multi,
                AllowOther = allowOther,
                Placeholder = Js.Slice(Js.Str(a?["placeholder"]).Trim(), 0, 120),
            });
        }
        return items;
    }

    async Task<ToolResult> ToolAskUserStructured(JsonObject a, ToolCtx ctx)
    {
        var items = ParseAskUserItems(a);
        var qid = "q-" + (++questionSeq);
        var chatId = ResolveEmitChatId("question");
        var pq = new PendingQuestion
        {
            Qid = qid,
            Agent = Cur.Name,
            ChatId = chatId,
            CreatedAt = Js.Now(),
            Items = items,
        };
        pendingQuestions.Add(pq);
        var ev = PendingQuestionJson(pq);
        EmitToChat(chatId, "question", ev);
        SetAgentState("listening");
        ScheduleState();

        var secs = WaitSecondsFor(a);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx?.Signal ?? CancellationToken.None);
        var timer = Loop.SetTimeout(secs * 1000, () => pq.Tcs.TrySetResult(null));
        using var cancelReg = cts.Token.Register(() => pq.Tcs.TrySetResult(null));

        // Also allow answering via normal chat message (wait_for_user_message inbox) if user types in chat box instead of clicking the card!
        var waitTask = WaitForInboxMessageForQuestion(pq, cts.Token);
        JsonObject resolved = null;
        try
        {
            var winner = await Task.WhenAny(pq.Tcs.Task, waitTask);
            if (winner == pq.Tcs.Task)
                resolved = await pq.Tcs.Task;
            else
                resolved = await waitTask;
        }
        finally
        {
            EventLoop.Clear(timer);
            cts.Cancel();
            pendingQuestions.Remove(pq);
            ScheduleState();
        }

        if (resolved == null)
        {
            if (ctx?.Signal.IsCancellationRequested == true) return new ToolResult("aborted");
            return new ToolResult(NO_MESSAGES + " (the user has not answered the question yet; call wait_for_user_message to keep listening).");
        }
        return new ToolResult(Js.Stringify(resolved));
    }

    async Task<JsonObject> WaitForInboxMessageForQuestion(PendingQuestion pq, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (inbox.Count > 0)
            {
                var msgs = inbox.ToList();
                inbox.Clear();
                var text = string.Join("\n", msgs.Select(m => m.Text).Where(t => !string.IsNullOrEmpty(t))).Trim();
                var ans = new JsonArray();
                if (pq.Items.Count > 0)
                {
                    ans.Add(new JsonObject
                    {
                        ["id"] = pq.Items[0].Id,
                        ["prompt"] = pq.Items[0].Prompt,
                        ["selected"] = new JsonArray(),
                        ["other"] = text,
                        ["value"] = text,
                    });
                }
                var payload = new JsonObject
                {
                    ["status"] = "answered",
                    ["source"] = "chat",
                    ["qid"] = pq.Qid,
                    ["answers"] = ans,
                    ["summary"] = text,
                };
                pq.Tcs.TrySetResult(payload);
                return payload;
            }
            var w = new Waiter();
            using var reg = ct.Register(() => w.Resolve(null));
            Cur.Waiter = w;
            var list = await w.Tcs.Task;
            if (ReferenceEquals(Cur.Waiter, w)) Cur.Waiter = null;
            if (list is { Count: > 0 }) inbox.InsertRange(0, list);
        }
        return null;
    }

    /// <summary>Answers a pending interactive ask_user card from Desktop UI or Web /api/question/answer.</summary>
    public (bool ok, string error, JsonObject result) AnswerQuestion(string qid, JsonObject body)
    {
        var pq = pendingQuestions.FirstOrDefault(x => string.Equals(x.Qid, (qid ?? "").Trim(), StringComparison.Ordinal));
        if (pq == null) return (false, "Question is no longer active", null);

        var answersOut = new JsonArray();
        var summaryParts = new List<string>();

        if (body?["answers"] is JsonArray batch && batch.Count > 0)
        {
            var byId = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in batch.OfType<JsonObject>()) byId[Js.Str(x["id"])] = x;
            foreach (var item in pq.Items)
            {
                byId.TryGetValue(item.Id, out var raw);
                var (entry, text) = NormalizeSingleAnswer(item, raw);
                answersOut.Add(entry);
                if (text.Length > 0) summaryParts.Add(pq.Items.Count > 1 ? $"{item.Prompt}: {text}" : text);
            }
        }
        else if (pq.Items.Count > 0)
        {
            var (entry, text) = NormalizeSingleAnswer(pq.Items[0], body);
            answersOut.Add(entry);
            if (text.Length > 0) summaryParts.Add(text);
        }

        if (summaryParts.Count == 0)
            return (false, "Please choose an option or enter an answer", null);

        var summary = string.Join("\n", summaryParts);
        var result = new JsonObject
        {
            ["status"] = "answered",
            ["source"] = "card",
            ["qid"] = pq.Qid,
            ["answers"] = answersOut,
            ["summary"] = summary,
        };

        pendingQuestions.Remove(pq);
        EmitToChat(pq.ChatId, "user", new JsonObject { ["text"] = summary, ["qid"] = pq.Qid });
        pq.Tcs.TrySetResult(result);
        ScheduleState();
        return (true, null, result);
    }

    static (JsonObject entry, string display) NormalizeSingleAnswer(QuestionItem item, JsonObject raw)
    {
        var selected = new List<string>();
        if (raw?["selected"] is JsonArray selArr)
        {
            foreach (var s in selArr.Select(x => Js.Str(x).Trim()).Where(x => x.Length > 0))
                if (!selected.Contains(s)) selected.Add(s);
        }
        else if (raw?["option"] is not null)
        {
            var one = Js.Str(raw["option"]).Trim();
            if (one.Length > 0) selected.Add(one);
        }
        if (!item.MultiSelect && selected.Count > 1)
            selected = new List<string> { selected[0] };

        var other = item.AllowOther ? Js.Str(raw?["other"]).Trim() : "";
        var parts = new List<string>(selected);
        if (other.Length > 0) parts.Add(other);
        var value = string.Join(", ", parts);
        var entry = new JsonObject
        {
            ["id"] = item.Id,
            ["prompt"] = item.Prompt,
            ["selected"] = Js.StrArr(selected),
            ["other"] = other,
            ["value"] = value,
        };
        return (entry, value);
    }

    public (bool ok, string error) DismissQuestion(string qid, string reason = null)
    {
        var pq = pendingQuestions.FirstOrDefault(x => string.Equals(x.Qid, (qid ?? "").Trim(), StringComparison.Ordinal));
        if (pq == null) return (false, "Question is no longer active");
        pendingQuestions.Remove(pq);
        pq.Tcs.TrySetResult(new JsonObject
        {
            ["status"] = "dismissed",
            ["qid"] = pq.Qid,
            ["reason"] = (reason ?? "").Trim(),
        });
        ScheduleState();
        return (true, null);
    }

    public async Task HandleQuestionsApi(HttpContext ctx, string method, string sub, JsonObject body)
    {
        if (method == "POST" && sub == "/api/question/answer")
        {
            var (ok, err, res) = AnswerQuestion(Js.Str(body?["qid"]), body);
            if (!ok) { await SendJson(ctx, 400, new JsonObject { ["ok"] = false, ["error"] = err }); return; }
            await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["result"] = res, ["questions"] = QuestionsSnapshot() });
            return;
        }
        if (method == "POST" && sub == "/api/question/dismiss")
        {
            var (ok, err) = DismissQuestion(Js.Str(body?["qid"]), Js.Str(body?["reason"]));
            if (!ok) { await SendJson(ctx, 400, new JsonObject { ["ok"] = false, ["error"] = err }); return; }
            await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["questions"] = QuestionsSnapshot() });
            return;
        }
        await SendJson(ctx, 404, new JsonObject { ["ok"] = false, ["error"] = "Unknown question endpoint" });
    }
}
