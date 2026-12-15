using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;
using KeylessHarness.Llm;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-25: SSE streaming for OpenAI &amp; Anthropic providers, Ollama/LM Studio tok/s, TTFT and live phases.</summary>
public class HostedStreamingTests
{
    sealed class MockHandler : HttpMessageHandler
    {
        readonly Func<HttpRequestMessage, int, HttpResponseMessage> _fn;
        int _calls;
        public readonly List<string> RequestBodies = new();
        public MockHandler(Func<HttpRequestMessage, int, HttpResponseMessage> fn) => _fn = fn;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content != null ? await request.Content.ReadAsStringAsync(ct) : "";
            RequestBodies.Add(body);
            return _fn(request, _calls++);
        }
    }

    sealed class FakeStreamingProvider : ILlmProvider
    {
        public string Id => "openai";
        public Task<LlmReply> Complete(LlmRequest req, CancellationToken ct) => CompleteStream(req, null, ct);
        public Task<LlmReply> CompleteStream(LlmRequest req, Action<LlmStreamDelta> onDelta, CancellationToken ct)
        {
            onDelta?.Invoke(new LlmStreamDelta("thinking", "planning..."));
            onDelta?.Invoke(new LlmStreamDelta("text", "Hello "));
            onDelta?.Invoke(new LlmStreamDelta("text", "streaming world!"));
            return Task.FromResult(new LlmReply
            {
                Text = "Hello streaming world!",
                Thinking = "planning...",
                StopReason = "stop",
                Usage = new LlmUsage { InputTokens = 120, OutputTokens = 18, TtftMs = 85, DurationMs = 420, TokensPerSec = 53.7 },
            });
        }
        public Task<List<string>> ListModels(CancellationToken ct) => Task.FromResult(new List<string> { "mock-1" });
    }

    static HttpResponseMessage SseResp(string sse) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(sse, Encoding.UTF8, "text/event-stream"),
    };

    [Fact]
    public async Task OpenAi_CompleteStream_parses_reasoning_text_tool_calls_usage_and_ollama_timings()
    {
        var sse = string.Join("\n\n", new[]
        {
            "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"step 1\"}}]}",
            "data: {\"choices\":[{\"delta\":{\"content\":\"Hel\"}}]}",
            "data: {\"choices\":[{\"delta\":{\"content\":\"lo!\"}}]}",
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"function\":{\"name\":\"read_file\",\"arguments\":\"{\\\"pa\"}}]}}]}",
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"th\\\":\\\"README.md\\\"}\"}}]},\"finish_reason\":\"tool_calls\"}]}",
            "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":210,\"completion_tokens\":40,\"prompt_tokens_details\":{\"cached_tokens\":50}},\"eval_count\":40,\"eval_duration\":500000000}",
            "data: [DONE]",
        }) + "\n\n";

        var mh = new MockHandler((_, _) => SseResp(sse));
        using var prov = new OpenAiProvider(new LlmEndpoint { BaseUrl = "http://localhost:11434/v1", Handler = mh, MaxRetries = 0 });
        var deltas = new List<LlmStreamDelta>();

        var reply = await prov.CompleteStream(new LlmRequest { Model = "qwen2.5", Messages = new() { new() { Role = "user", Text = "hi" } } }, d => deltas.Add(d), CancellationToken.None);

        Assert.Equal("step 1", reply.Thinking);
        Assert.Equal("Hello!", reply.Text);
        Assert.Equal("tool_calls", reply.StopReason);
        Assert.Single(reply.ToolCalls);
        Assert.Equal("call_1", reply.ToolCalls[0].Id);
        Assert.Equal("read_file", reply.ToolCalls[0].Name);
        Assert.Equal("README.md", Js.Str(reply.ToolCalls[0].Args["path"]));
        Assert.Equal(210, reply.Usage.InputTokens);
        Assert.Equal(40, reply.Usage.OutputTokens);
        Assert.Equal(50, reply.Usage.CachedInputTokens);
        Assert.Equal(80.0, reply.Usage.TokensPerSec); // 40 / 0.5s from Ollama eval_count/eval_duration
        Assert.True(reply.Usage.TtftMs >= 1);
        Assert.Contains(deltas, d => d.Kind == "thinking" && d.Text == "step 1");
        Assert.Contains(deltas, d => d.Kind == "text" && d.Text == "Hel");
        Assert.Contains(deltas, d => d.Kind == "tool_start" && d.ToolName == "read_file");
        Assert.Contains("\"stream\":true", mh.RequestBodies[0]);
        Assert.Contains("\"include_usage\":true", mh.RequestBodies[0]);
    }

    [Fact]
    public async Task OpenAi_CompleteStream_falls_back_when_stream_options_rejected_and_reads_lmstudio_timings()
    {
        var jsonFallback = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"done\"},\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":5},\"timings\":{\"predicted_per_second\":62.45}}";
        var mh = new MockHandler((_, call) =>
        {
            if (call == 0)
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":{\"message\":\"unknown field stream_options\"}}", Encoding.UTF8, "application/json") };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(jsonFallback, Encoding.UTF8, "application/json") };
        });
        using var prov = new OpenAiProvider(new LlmEndpoint { BaseUrl = "http://localhost:1234/v1", Handler = mh, MaxRetries = 0 });

        var reply = await prov.CompleteStream(new LlmRequest { Model = "local", Messages = new() { new() { Role = "user", Text = "ping" } } }, null, CancellationToken.None);

        Assert.Equal("done", reply.Text);
        Assert.Equal(62.45, reply.Usage.TokensPerSec);
        Assert.Equal(2, mh.RequestBodies.Count);
        Assert.DoesNotContain("stream_options", mh.RequestBodies[1]);
    }

    [Fact]
    public async Task Anthropic_CompleteStream_preserves_thinking_signature_text_and_tool_use_in_raw()
    {
        var sse = string.Join("\n\n", new[]
        {
            "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":300,\"cache_read_input_tokens\":120}}}",
            "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"thinking\",\"thinking\":\"\"}}",
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"let me check\"}}",
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"signature_delta\",\"signature\":\"sig_abc123\"}}",
            "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":1,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}",
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"All good.\"}}",
            "event: content_block_start\ndata: {\"type\":\"content_block_start\",\"index\":2,\"content_block\":{\"type\":\"tool_use\",\"id\":\"tu_9\",\"name\":\"list_dir\"}}",
            "event: content_block_delta\ndata: {\"type\":\"content_block_delta\",\"index\":2,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"path\\\":\\\".\\\"}\"}}",
            "event: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"},\"usage\":{\"output_tokens\":25}}",
            "event: message_stop\ndata: {\"type\":\"message_stop\"}",
        }) + "\n\n";

        var mh = new MockHandler((_, _) => SseResp(sse));
        using var prov = new AnthropicProvider(new LlmEndpoint { BaseUrl = "https://api.anthropic.com", Key = "k", Handler = mh, MaxRetries = 0 });
        var deltas = new List<LlmStreamDelta>();

        var reply = await prov.CompleteStream(new LlmRequest { Model = "claude-sonnet", Messages = new() { new() { Role = "user", Text = "check" } } }, d => deltas.Add(d), CancellationToken.None);

        Assert.Equal("let me check", reply.Thinking);
        Assert.Equal("All good.", reply.Text);
        Assert.Equal("tool_use", reply.StopReason);
        Assert.Single(reply.ToolCalls);
        Assert.Equal("tu_9", reply.ToolCalls[0].Id);
        Assert.Equal("list_dir", reply.ToolCalls[0].Name);
        Assert.Equal(".", Js.Str(reply.ToolCalls[0].Args["path"]));
        Assert.Equal(420, reply.Usage.InputTokens); // review #15: input_tokens 300 + cache_read 120
        Assert.Equal(120, reply.Usage.CachedInputTokens);
        Assert.Equal(25, reply.Usage.OutputTokens);
        Assert.True(reply.Usage.TokensPerSec > 0);
        // Verbatim thinking + signature preserved in Raw for Anthropic multi-turn replay!
        var rawArr = reply.Raw as JsonArray;
        Assert.NotNull(rawArr);
        Assert.Equal("sig_abc123", Js.Str(Js.Path(rawArr, 0, "signature")));
        Assert.Contains(deltas, d => d.Kind == "thinking");
        Assert.Contains(deltas, d => d.Kind == "text");
        Assert.Contains(deltas, d => d.Kind == "tool_start" && d.ToolName == "list_dir");
    }

    [Fact]
    public async Task HostedRuntime_records_telemetry_and_emits_live_agent_stream_events()
    {
        T.Run(() => Task.CompletedTask); // ensure App.Loop is running for Loop.Post agent_stream events
        using var env = new TestApp();
        env.HostedProviderFactory = (_, _) => new FakeStreamingProvider();
        var (ok, err, rt) = env.SaveHostedAgent(new JsonObject
        {
            ["name"] = "streamer",
            ["provider"] = "openai",
            ["baseUrl"] = "http://localhost:11434/v1",
            ["model"] = "mock-1",
            ["enabled"] = false,
        });
        Assert.True(ok, err);

        env.HostedWaitTimeoutSec = 5;
        try
        {
            env.StartHostedAgent(rt);
            var d1 = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < d1 && rt.Slot.Waiter == null) await Task.Delay(20);
            await env.SendUserMessage("@streamer hello", "desktop");
            var d2 = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < d2 && rt.Usage.Requests == 0) await Task.Delay(25);
            await Task.Delay(100); // let final Loop.Post agent_stream flush
        }
        finally
        {
            env.StopAllHostedAgents(saveUsage: false);
        }

        Assert.Equal(1, rt.Usage.Requests);
        Assert.Equal(85, rt.LastTtftMs);
        Assert.Equal(420, rt.LastDurationMs);
        Assert.Equal(53.7, rt.LastTokensPerSec);
        Assert.Contains(env.Emitted, e => e.type == "agent_stream");
        var snap = env.HostedAgentJson(rt);
        Assert.Equal(85, (long)Js.Num(Js.Path(snap, "telemetry", "ttftMs")));
        Assert.Equal(53.7, Js.Num(Js.Path(snap, "telemetry", "tokensPerSec")));
    }

    sealed class StallingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) { }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            return 0;
        }
    }

    [Fact]
    public async Task ReadSseEventsAsync_enforces_idle_timeout_and_max_event_size()
    {
        using var stalled = new StallingStream();
        var ex = await Assert.ThrowsAsync<LlmException>(async () =>
        {
            await foreach (var _ in LlmProviders.ReadSseEventsAsync(stalled, CancellationToken.None, idleTimeout: TimeSpan.FromMilliseconds(80)))
            { }
        });
        Assert.Contains("Stream stalled", ex.Message);

        var bigBytes = Encoding.UTF8.GetBytes("data: " + new string('x', 500) + "\n\n");
        using var bigStream = new MemoryStream(bigBytes);
        var exBig = await Assert.ThrowsAsync<LlmException>(async () =>
        {
            await foreach (var _ in LlmProviders.ReadSseEventsAsync(bigStream, CancellationToken.None, maxEventChars: 200))
            { }
        });
        Assert.Contains("exceeded", exBig.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OpenAi_CompleteStream_throws_on_stream_error_and_synthesizes_missing_tool_call_id()
    {
        var errSse = "data: {\"error\":{\"message\":\"upstream overloaded\"}}\n\n";
        using var errProv = new OpenAiProvider(new LlmEndpoint
        {
            BaseUrl = "http://localhost:11434/v1",
            Handler = new MockHandler((_, _) => SseResp(errSse)),
            MaxRetries = 0,
        });
        var ex = await Assert.ThrowsAsync<LlmException>(() =>
            errProv.CompleteStream(new LlmRequest { Model = "m", Messages = new() { new() { Role = "user", Text = "hi" } } }, null, CancellationToken.None));
        Assert.Contains("upstream overloaded", ex.Message);

        var noIdSse = string.Join("\n\n", new[]
        {
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"name\":\"list_dir\",\"arguments\":\"{\\\"path\\\":\\\".\\\"}\"}}]},\"finish_reason\":\"tool_calls\"}]}",
            "data: [DONE]",
        }) + "\n\n";
        using var idProv = new OpenAiProvider(new LlmEndpoint
        {
            BaseUrl = "http://localhost:11434/v1",
            Handler = new MockHandler((_, _) => SseResp(noIdSse)),
            MaxRetries = 0,
        });
        var reply = await idProv.CompleteStream(new LlmRequest { Model = "m", Messages = new() { new() { Role = "user", Text = "hi" } } }, null, CancellationToken.None);
        Assert.Single(reply.ToolCalls);
        Assert.Equal("call_0", reply.ToolCalls[0].Id);
        Assert.Equal("list_dir", reply.ToolCalls[0].Name);
    }

    [Fact]
    public void Real_Emit_skips_history_for_agent_stream_and_LoadChats_strips_legacy_stream_events()
    {
        var home = Directory.CreateTempSubdirectory("keyless-stream-real-").FullName;
        try
        {
            var cfgDir = Path.Combine(home, ".keyless");
            var workDir = Path.Combine(home, "work");
            Directory.CreateDirectory(cfgDir);
            Directory.CreateDirectory(workDir);

            // Seed a bloated legacy chats.json containing agent_stream frames
            var legacy = new JsonObject
            {
                ["current"] = "c1",
                ["chats"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = "c1",
                        ["title"] = "Legacy",
                        ["created"] = 1,
                        ["updated"] = 1,
                        ["events"] = new JsonArray
                        {
                            new JsonObject { ["type"] = "user", ["text"] = "hi", ["eid"] = 1, ["at"] = 1 },
                            new JsonObject { ["type"] = "agent_stream", ["text"] = new string('x', 5000), ["eid"] = 2, ["at"] = 2 },
                            new JsonObject { ["type"] = "agent", ["text"] = "hello", ["eid"] = 3, ["at"] = 3 },
                        },
                    },
                },
            };
            File.WriteAllText(Path.Combine(cfgDir, "chats.json"), Js.Stringify(legacy));

            var app = new App();
            var args = Args.Parse(new[] { "--no-tunnel", "--no-open", "--no-window", "--no-log", "--root", workDir }, out _);
            app.Init(args, home);

            Assert.DoesNotContain(app.history, e => Js.Str(e["type"]) == "agent_stream");
            Assert.Equal(2, app.history.Count);
            Assert.DoesNotContain("agent_stream", File.ReadAllText(Path.Combine(cfgDir, "chats.json")));

            var liveSeen = new List<string>();
            app.OnUiEvent += ev => liveSeen.Add(Js.Str(ev["type"]));
            app.Emit("agent_stream", new JsonObject { ["id"] = "s1", ["text"] = "partial", ["done"] = false });

            Assert.Single(liveSeen, "agent_stream");
            Assert.DoesNotContain(app.history, e => Js.Str(e["type"]) == "agent_stream");
            app.SaveChats();
            Assert.DoesNotContain("agent_stream", File.ReadAllText(Path.Combine(cfgDir, "chats.json")));
        }
        finally
        {
            try { Directory.Delete(home, true); } catch { }
        }
    }
}
