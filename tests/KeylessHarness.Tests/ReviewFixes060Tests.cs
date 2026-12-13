using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using KeylessHarness.Llm;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>v0.6.0 release review fixes #13-#18: compaction fallback, early stream end, Anthropic usage, tool name and
/// argument parsing, and tool results for every call when a hosted turn ends early.</summary>
public class ReviewFixes060Tests
{
    sealed class MockHandler : HttpMessageHandler
    {
        readonly string _sse;
        public MockHandler(string sse) => _sse = sse;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_sse, Encoding.UTF8, "text/event-stream") });
    }

    sealed class FakeProvider : ILlmProvider
    {
        public string Id => "openai";
        public readonly List<LlmRequest> Requests = new();
        public readonly ConcurrentQueue<Func<LlmRequest, Task<LlmReply>>> Steps = new();
        public Task<LlmReply> Complete(LlmRequest req, CancellationToken ct)
        {
            Requests.Add(req);
            if (Steps.TryDequeue(out var fn)) return fn(req);
            return Task.FromResult(new LlmReply { Text = "default reply", StopReason = "stop", Usage = new LlmUsage { InputTokens = 10, OutputTokens = 5 } });
        }
        public Task<List<string>> ListModels(CancellationToken ct) => Task.FromResult(new List<string>());
    }

    static string Sse(params string[] events) => string.Join("\n\n", events) + "\n\n";

    static async Task WaitUntil(Func<bool> cond, int timeoutMs = 8000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!cond())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Timed out waiting for condition");
            await Task.Delay(25);
        }
    }

    static App.HostedRuntime FilledRuntime(TestApp app, string name)
    {
        var (ok, err, rt) = app.SaveHostedAgent(new JsonObject
        {
            ["name"] = name, ["provider"] = "openai", ["model"] = "gpt-test", ["contextWindow"] = 2000, ["enabled"] = false,
        }, autoStart: false);
        Assert.True(ok, err);
        for (int t = 0; t < 5; t++)
        {
            rt.TurnStarts.Add(rt.Messages.Count);
            rt.Messages.Add(new LlmMsg { Role = "user", Text = $"turn-{t} user message" });
            rt.Messages.Add(new LlmMsg { Role = "assistant", ToolCalls = new List<LlmToolCall> { new() { Id = $"tc_{t}", Name = "read_file" } } });
            rt.Messages.Add(new LlmMsg { Role = "tool", ToolCallId = $"tc_{t}", Text = new string((char)('a' + t), 5000) });
            rt.Messages.Add(new LlmMsg { Role = "assistant", Text = $"turn-{t} answer" });
        }
        rt.TurnStarts.Add(rt.Messages.Count);
        rt.Messages.Add(new LlmMsg { Role = "user", Text = "current turn question" });
        return rt;
    }

    // #13
    [Fact]
    public void Trim_uses_the_effective_estimate_when_no_usage_was_reported()
    {
        using var app = new TestApp();
        var rt = FilledRuntime(app, "trim-est");
        rt.LastInputTokens = 0;
        Assert.False(app.TrimHostedContextIfNeeded(rt));
        Assert.True(app.TrimHostedContextIfNeeded(rt, effectiveTokens: 1720));
        Assert.DoesNotContain(rt.Messages, m => m.Text == "turn-0 user message");
        Assert.Equal("current turn question", rt.Messages[^1].Text);
    }

    [Fact]
    public async Task A_failed_summary_still_falls_back_to_trimming_when_triggered_by_the_estimate()
    {
        using var app = new TestApp();
        var fake = new FakeProvider();
        fake.Steps.Enqueue(_ => throw new LlmException(500, "summary model down"));
        app.HostedProviderFactory = (_, _) => fake;
        var rt = FilledRuntime(app, "compact-fallback");
        rt.LastInputTokens = 0; // first step after a start: only the estimate is known
        var changed = await app.CompactHostedContextIfNeededAsync(rt, "system", new List<LlmTool>(), CancellationToken.None);
        Assert.True(changed);
        Assert.Single(fake.Requests);
        Assert.DoesNotContain(rt.Messages, m => m.Text == "turn-0 user message");
        Assert.Equal("current turn question", rt.Messages[^1].Text);
    }

    // #14
    [Fact]
    public async Task OpenAi_stream_cut_before_done_or_finish_reason_is_an_error()
    {
        var sse = Sse(
            "data: {\"choices\":[{\"delta\":{\"content\":\"partial\"}}]}",
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"c1\",\"function\":{\"name\":\"write_file\",\"arguments\":\"{\\\"path\\\":\\\"a\"}}]}}]}");
        using var prov = new OpenAiProvider(new LlmEndpoint { BaseUrl = "http://localhost:11434/v1", Handler = new MockHandler(sse), MaxRetries = 0 });
        var ex = await Assert.ThrowsAsync<LlmException>(() => prov.CompleteStream(new LlmRequest { Model = "m", Messages = new() { new() { Role = "user", Text = "hi" } } }, null, CancellationToken.None));
        Assert.Contains("ended early", ex.Message);
    }

    [Fact]
    public async Task OpenAi_stream_with_finish_reason_but_no_done_is_still_complete()
    {
        var sse = Sse("data: {\"choices\":[{\"delta\":{\"content\":\"ok\"},\"finish_reason\":\"stop\"}]}");
        using var prov = new OpenAiProvider(new LlmEndpoint { BaseUrl = "http://localhost:11434/v1", Handler = new MockHandler(sse), MaxRetries = 0 });
        var reply = await prov.CompleteStream(new LlmRequest { Model = "m", Messages = new() { new() { Role = "user", Text = "hi" } } }, null, CancellationToken.None);
        Assert.Equal("ok", reply.Text);
    }

    [Fact]
    public async Task Anthropic_stream_cut_before_stop_is_an_error()
    {
        var sse = Sse(
            "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":10}}}",
            "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}",
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"half\"}}");
        using var prov = new AnthropicProvider(new LlmEndpoint { BaseUrl = "https://api.anthropic.com", Key = "k", Handler = new MockHandler(sse), MaxRetries = 0 });
        var ex = await Assert.ThrowsAsync<LlmException>(() => prov.CompleteStream(new LlmRequest { Model = "claude", Messages = new() { new() { Role = "user", Text = "hi" } } }, null, CancellationToken.None));
        Assert.Contains("ended early", ex.Message);
    }

    // #15
    [Fact]
    public async Task Anthropic_input_tokens_include_cache_reads_and_writes()
    {
        var sse = Sse(
            "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":50,\"cache_read_input_tokens\":900,\"cache_creation_input_tokens\":50}}}",
            "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"hi\"}}",
            "event: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"},\"usage\":{\"output_tokens\":3}}",
            "event: message_stop\ndata: {\"type\":\"message_stop\"}");
        using var prov = new AnthropicProvider(new LlmEndpoint { BaseUrl = "https://api.anthropic.com", Key = "k", Handler = new MockHandler(sse), MaxRetries = 0 });
        var reply = await prov.CompleteStream(new LlmRequest { Model = "claude", Messages = new() { new() { Role = "user", Text = "hi" } } }, null, CancellationToken.None);
        Assert.Equal(1000, reply.Usage.InputTokens);
        Assert.Equal(900, reply.Usage.CachedInputTokens);
        Assert.Equal(90.0, App.ComputeCacheHitPct(reply.Usage.InputTokens, reply.Usage.CachedInputTokens));
    }

    // #16, #17
    [Fact]
    public async Task OpenAi_stream_tolerates_a_resent_tool_name_and_reports_broken_arguments()
    {
        var sse = Sse(
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"c1\",\"function\":{\"name\":\"read_file\",\"arguments\":\"{\\\"path\\\":\"}}]}}]}",
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"name\":\"read_file\",\"arguments\":\"\\\"a.txt\\\"}\"}}]}}]}",
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":1,\"id\":\"c2\",\"function\":{\"name\":\"list_dir\",\"arguments\":\"{not json\"}}]},\"finish_reason\":\"tool_calls\"}]}",
            "data: [DONE]");
        using var prov = new OpenAiProvider(new LlmEndpoint { BaseUrl = "http://localhost:8000/v1", Handler = new MockHandler(sse), MaxRetries = 0 });
        var reply = await prov.CompleteStream(new LlmRequest { Model = "m", Messages = new() { new() { Role = "user", Text = "hi" } } }, null, CancellationToken.None);
        Assert.Equal(2, reply.ToolCalls.Count);
        Assert.Equal("read_file", reply.ToolCalls[0].Name);
        Assert.Equal("a.txt", Js.Str(reply.ToolCalls[0].Args["path"]));
        Assert.Null(reply.ToolCalls[0].ArgsError);
        Assert.NotNull(reply.ToolCalls[1].ArgsError);
        Assert.Contains("not a valid JSON object", reply.ToolCalls[1].ArgsError);
    }

    [Fact]
    public void FromRawArgs_handles_empty_object_and_garbage()
    {
        Assert.Empty(LlmToolCall.FromRawArgs("1", "t", "").Args);
        Assert.Null(LlmToolCall.FromRawArgs("1", "t", "  ").ArgsError);
        Assert.Equal("x", Js.Str(LlmToolCall.FromRawArgs("1", "t", "{\"a\":\"x\"}").Args["a"]));
        Assert.NotNull(LlmToolCall.FromRawArgs("1", "t", "[1,2]").ArgsError);
        Assert.NotNull(LlmToolCall.FromRawArgs("1", "t", "{\"a\":").ArgsError);
    }

    // #18
    [Fact]
    public async Task Every_tool_call_gets_a_result_when_the_step_limit_ends_the_turn()
    {
        using var app = new TestApp();
        app.HostedWaitTimeoutSec = 5;
        var fake = new FakeProvider();
        fake.Steps.Enqueue(_ => Task.FromResult(new LlmReply
        {
            ToolCalls = new List<LlmToolCall>
            {
                new() { Id = "a1", Name = "list_dir", Args = new JsonObject() },
                new() { Id = "a2", Name = "list_dir", Args = new JsonObject() },
                new() { Id = "a3", Name = "list_dir", Args = new JsonObject() },
            },
            StopReason = "tool_calls",
            Usage = new LlmUsage { InputTokens = 50, OutputTokens = 5 },
        }));
        app.HostedProviderFactory = (_, _) => fake;
        var (ok, err, rt) = app.SaveHostedAgent(new JsonObject
        {
            ["name"] = "steps", ["provider"] = "openai", ["baseUrl"] = "http://localhost:11434/v1", ["model"] = "m",
            ["contextWindow"] = 32768, ["maxSteps"] = 1, ["enabled"] = true,
        }, autoStart: true);
        Assert.True(ok, err);
        try
        {
            await WaitUntil(() => rt.Slot.Waiter != null);
            var send = await app.SendUserMessage("@steps list it", "desktop");
            Assert.True(send.ok, send.error);
            await WaitUntil(() => rt.Messages.Count(m => m.Role == "tool") >= 3);
            foreach (var id in new[] { "a1", "a2", "a3" })
                Assert.Contains(rt.Messages, m => m.Role == "tool" && m.ToolCallId == id);
        }
        finally { app.StopHostedRuntime(rt, saveUsage: false); }
    }
}
