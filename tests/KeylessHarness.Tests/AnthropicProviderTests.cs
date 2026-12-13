using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;
using KeylessHarness.Llm;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-14: Anthropic Messages provider tests using a fake HttpMessageHandler (no network).</summary>
public class AnthropicProviderTests
{
    sealed class FakeHandler : HttpMessageHandler
    {
        readonly Func<HttpRequestMessage, string, int, HttpResponseMessage> _responder;
        public readonly List<(HttpMethod Method, string Url, string ApiKey, string Version, string Body)> Calls = new();

        public FakeHandler(Func<HttpRequestMessage, string, int, HttpResponseMessage> responder) => _responder = responder;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content != null ? await req.Content.ReadAsStringAsync(ct) : null;
            var key = req.Headers.TryGetValues("x-api-key", out var kv) ? kv.FirstOrDefault() : null;
            var ver = req.Headers.TryGetValues("anthropic-version", out var vv) ? vv.FirstOrDefault() : null;
            Calls.Add((req.Method, req.RequestUri!.ToString(), key, ver, body));
            return _responder(req, body, Calls.Count);
        }
    }

    static HttpResponseMessage JsonResp(HttpStatusCode code, string json, TimeSpan? retryAfter = null)
    {
        var r = new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (retryAfter.HasValue) r.Headers.RetryAfter = new RetryConditionHeaderValue(retryAfter.Value);
        return r;
    }

    [Fact]
    public void Factory_creates_anthropic_provider()
    {
        var p = LlmProviders.Create("Anthropic", new LlmEndpoint { Key = "sk-ant-1" });
        Assert.IsType<AnthropicProvider>(p);
        Assert.Equal("anthropic", p.Id);
    }

    [Fact]
    public async Task Complete_merges_same_role_messages_sends_tool_results_with_images_and_parses_thinking_reply()
    {
        var h = new FakeHandler((_, _, _) => JsonResp(HttpStatusCode.OK, """
        {
          "stop_reason": "tool_use",
          "content": [
            { "type": "thinking", "thinking": "Step by step...", "signature": "sig_abc123" },
            { "type": "text", "text": "Reading the file now." },
            { "type": "tool_use", "id": "toolu_2", "name": "read_file", "input": { "path": "src/App.cs" } }
          ],
          "usage": {
            "input_tokens": 500,
            "output_tokens": 90,
            "cache_read_input_tokens": 300
          }
        }
        """));

        using var provider = new AnthropicProvider(new LlmEndpoint { BaseUrl = "https://api.anthropic.com", Key = "sk-ant-test", Handler = h });
        var req = new LlmRequest
        {
            Model = "claude-sonnet-4-5",
            System = "System rules.",
            MaxOutputTokens = 4096,
            Tools = new List<LlmTool>
            {
                new("read_file", "Read a file", new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["path"] = new JsonObject { ["type"] = "string" } },
                }),
            },
            Messages = new List<LlmMsg>
            {
                new() { Role = "user", Text = "First message" },
                new() { Role = "user", Text = "Second message" }, // consecutive user -> merged
                new()
                {
                    Role = "assistant",
                    Text = "Using two tools",
                    ToolCalls = new List<LlmToolCall>
                    {
                        new() { Id = "toolu_1a", Name = "view_image", Args = new JsonObject { ["path"] = "shot.png" } },
                        new() { Id = "toolu_1b", Name = "run_command", Args = new JsonObject { ["command"] = "false" } },
                    },
                },
                new()
                {
                    Role = "tool",
                    ToolCallId = "toolu_1a",
                    Text = "screenshot ok",
                    Images = new List<LlmImage> { new() { Data = "iVBOR", MimeType = "image/png" } },
                },
                new()
                {
                    Role = "tool",
                    ToolCallId = "toolu_1b",
                    Text = "exit code 1",
                    IsError = true,
                },
                new() { Role = "user", Text = "Continue please" }, // follows tool results -> merged into same user turn
            },
        };

        var reply = await provider.Complete(req, CancellationToken.None);

        Assert.Single(h.Calls);
        Assert.Equal(HttpMethod.Post, h.Calls[0].Method);
        Assert.Equal("https://api.anthropic.com/v1/messages", h.Calls[0].Url);
        Assert.Equal("sk-ant-test", h.Calls[0].ApiKey);
        Assert.Equal("2023-06-01", h.Calls[0].Version);

        var sent = (JsonObject)JsonNode.Parse(h.Calls[0].Body)!;
        Assert.Equal("System rules.", Js.Str(sent["system"]));
        Assert.Equal(4096, (int)Js.Num(sent["max_tokens"]));
        Assert.Null(sent["thinking"]);

        var tools = (JsonArray)sent["tools"]!;
        Assert.Single(tools);
        Assert.Equal("read_file", Js.Str(tools[0]!["name"]));
        Assert.NotNull(tools[0]!["input_schema"]);

        // Strict user/assistant/user alternation (3 messages total)
        var msgs = (JsonArray)sent["messages"]!;
        Assert.Equal(3, msgs.Count);
        Assert.Equal("user", Js.Str(msgs[0]!["role"]));
        Assert.Equal(2, ((JsonArray)msgs[0]!["content"]!).Count);

        Assert.Equal("assistant", Js.Str(msgs[1]!["role"]));
        Assert.Equal(3, ((JsonArray)msgs[1]!["content"]!).Count); // text + 2 tool_use

        Assert.Equal("user", Js.Str(msgs[2]!["role"]));
        var u2Blocks = (JsonArray)msgs[2]!["content"]!;
        Assert.Equal(3, u2Blocks.Count); // tool_result 1a, tool_result 1b, user text
        Assert.Equal("tool_result", Js.Str(u2Blocks[0]!["type"]));
        Assert.Equal("toolu_1a", Js.Str(u2Blocks[0]!["tool_use_id"]));
        var trContent = (JsonArray)u2Blocks[0]!["content"]!;
        Assert.Equal("text", Js.Str(trContent[0]!["type"]));
        Assert.Equal("image", Js.Str(trContent[1]!["type"]));
        Assert.Equal("iVBOR", Js.Str(trContent[1]!["source"]!["data"]));

        Assert.Equal("tool_result", Js.Str(u2Blocks[1]!["type"]));
        Assert.Equal("toolu_1b", Js.Str(u2Blocks[1]!["tool_use_id"]));
        Assert.True(Js.Truthy(u2Blocks[1]!["is_error"]));
        Assert.Equal("exit code 1", Js.Str(u2Blocks[1]!["content"]));

        Assert.Equal("text", Js.Str(u2Blocks[2]!["type"]));
        Assert.Equal("Continue please", Js.Str(u2Blocks[2]!["text"]));

        // Parsed reply keeps thinking out of Text, preserves it in Raw
        Assert.Equal("Reading the file now.", reply.Text);
        Assert.Equal("tool_use", reply.StopReason);
        Assert.Single(reply.ToolCalls);
        Assert.Equal("toolu_2", reply.ToolCalls[0].Id);
        Assert.Equal("read_file", reply.ToolCalls[0].Name);
        Assert.Equal("src/App.cs", Js.Str(reply.ToolCalls[0].Args["path"]));
        Assert.Equal(800, reply.Usage.InputTokens); // review #15: input_tokens 500 + cache_read 300 = the whole prompt
        Assert.Equal(90, reply.Usage.OutputTokens);
        Assert.Equal(300, reply.Usage.CachedInputTokens);
        var rawArr = Assert.IsType<JsonArray>(reply.Raw);
        Assert.Equal("sig_abc123", Js.Str(rawArr[0]!["signature"]));
    }

    [Fact]
    public async Task Replays_raw_thinking_blocks_only_when_raw_provider_matches_anthropic()
    {
        var h = new FakeHandler((_, _, _) =>
            JsonResp(HttpStatusCode.OK, "{\"stop_reason\":\"end_turn\",\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}"));

        using var provider = new AnthropicProvider(new LlmEndpoint { BaseUrl = "https://api.anthropic.com/v1", Key = "k", Handler = h });
        var anthropicRaw = new JsonArray
        {
            new JsonObject { ["type"] = "thinking", ["thinking"] = "deep thought", ["signature"] = "sig_keep" },
            new JsonObject { ["type"] = "text", ["text"] = "answer 1" },
        };
        var openaiRaw = new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = "openai text",
            ["reasoning_content"] = "must not leak",
        };

        var req = new LlmRequest
        {
            Model = "claude-sonnet-4-5",
            Messages = new List<LlmMsg>
            {
                new() { Role = "user", Text = "q1" },
                new() { Role = "assistant", Text = "answer 1", Raw = anthropicRaw, RawProvider = "anthropic" },
                new() { Role = "user", Text = "q2" },
                new()
                {
                    Role = "assistant",
                    Text = "openai text",
                    ToolCalls = new() { new() { Id = "call_x", Name = "list_dir", Args = new JsonObject { ["path"] = "." } } },
                    Raw = openaiRaw,
                    RawProvider = "openai",
                },
                new() { Role = "tool", ToolCallId = "call_x", Text = "dir listing" },
            },
        };

        await provider.Complete(req, CancellationToken.None);

        // Trailing /v1 in BaseUrl must not become /v1/v1/messages
        Assert.Equal("https://api.anthropic.com/v1/messages", h.Calls[0].Url);

        var msgs = (JsonArray)JsonNode.Parse(h.Calls[0].Body)!["messages"]!;
        // Turn 1 assistant replayed verbatim with thinking + signature
        var a1 = (JsonArray)msgs[1]!["content"]!;
        Assert.Equal("thinking", Js.Str(a1[0]!["type"]));
        Assert.Equal("sig_keep", Js.Str(a1[0]!["signature"]));
        Assert.Equal("answer 1", Js.Str(a1[1]!["text"]));

        // Turn 2 assistant had RawProvider="openai" -> rebuilt as Anthropic blocks
        var a2 = (JsonArray)msgs[3]!["content"]!;
        Assert.Equal("text", Js.Str(a2[0]!["type"]));
        Assert.Equal("openai text", Js.Str(a2[0]!["text"]));
        Assert.Equal("tool_use", Js.Str(a2[1]!["type"]));
        Assert.Equal("call_x", Js.Str(a2[1]!["id"]));
    }

    [Theory]
    [InlineData("low", 2048, 4096, 4096)]
    [InlineData("medium", 8192, 4096, 12288)]
    [InlineData("high", 24576, 4096, 28672)]
    [InlineData("high", 24576, 32000, 32000)]
    public async Task Effort_maps_to_thinking_budget_and_ensures_max_tokens_exceeds_budget(
        string effort, int wantBudget, int reqMaxOut, int wantMaxTokens)
    {
        var h = new FakeHandler((_, _, _) =>
            JsonResp(HttpStatusCode.OK, "{\"stop_reason\":\"end_turn\",\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}"));
        using var provider = new AnthropicProvider(new LlmEndpoint { Key = "k", Handler = h });

        await provider.Complete(new LlmRequest
        {
            Model = "claude-opus-4-5",
            Effort = effort,
            MaxOutputTokens = reqMaxOut,
            Messages = new() { new() { Role = "user", Text = "think" } },
        }, CancellationToken.None);

        var sent = (JsonObject)JsonNode.Parse(h.Calls[0].Body)!;
        Assert.Equal("enabled", Js.Str(sent["thinking"]!["type"]));
        Assert.Equal(wantBudget, (int)Js.Num(sent["thinking"]!["budget_tokens"]));
        Assert.Equal(wantMaxTokens, (int)Js.Num(sent["max_tokens"]));
        Assert.True((int)Js.Num(sent["max_tokens"]) > wantBudget);
    }

    [Fact]
    public async Task Retries_on_429_and_529_and_respects_retry_after()
    {
        var delays = new List<TimeSpan>();
        var h = new FakeHandler((_, _, n) => n switch
        {
            1 => JsonResp(HttpStatusCode.TooManyRequests, "{\"error\":{\"type\":\"rate_limit_error\",\"message\":\"slow down\"}}", TimeSpan.FromSeconds(4)),
            2 => JsonResp((HttpStatusCode)529, "{\"error\":{\"type\":\"overloaded_error\",\"message\":\"overloaded\"}}"),
            _ => JsonResp(HttpStatusCode.OK, "{\"stop_reason\":\"end_turn\",\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}"),
        });

        using var provider = new AnthropicProvider(new LlmEndpoint { Key = "k", MaxRetries = 3, Handler = h })
        {
            DelayOverride = (d, _) => { delays.Add(d); return Task.CompletedTask; },
        };

        var r = await provider.Complete(new LlmRequest { Model = "m", Messages = new() { new() { Role = "user", Text = "hi" } } }, CancellationToken.None);
        Assert.Equal("ok", r.Text);
        Assert.Equal(3, h.Calls.Count);
        Assert.Equal(TimeSpan.FromSeconds(4), delays[0]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, 401)]
    [InlineData(HttpStatusCode.Forbidden, 403)]
    public async Task Auth_errors_throw_llm_exception_with_auth_true_without_retrying(HttpStatusCode code, int expected)
    {
        var h = new FakeHandler((_, _, _) => JsonResp(code, "{\"error\":{\"type\":\"authentication_error\",\"message\":\"invalid x-api-key\"}}"));
        using var provider = new AnthropicProvider(new LlmEndpoint { Key = "sk-ant-secret", MaxRetries = 3, Handler = h });

        var ex = await Assert.ThrowsAsync<LlmException>(() =>
            provider.Complete(new LlmRequest { Model = "m", Messages = new() { new() { Role = "user", Text = "hi" } } }, CancellationToken.None));

        Assert.Equal(expected, ex.Status);
        Assert.True(ex.Auth);
        Assert.Contains("invalid x-api-key", ex.Message);
        Assert.DoesNotContain("sk-ant-secret", ex.Message);
        Assert.Single(h.Calls);
    }

    [Fact]
    public async Task ListModels_calls_v1_models_with_headers()
    {
        var h = new FakeHandler((_, _, _) => JsonResp(HttpStatusCode.OK, """
        { "data": [ { "id": "claude-opus-4-5" }, { "id": "claude-sonnet-4-5" } ] }
        """));
        using var provider = new AnthropicProvider(new LlmEndpoint { BaseUrl = "https://api.anthropic.com", Key = "sk-ant-1", Handler = h });

        var models = await provider.ListModels(CancellationToken.None);

        Assert.Single(h.Calls);
        Assert.Equal(HttpMethod.Get, h.Calls[0].Method);
        Assert.Equal("https://api.anthropic.com/v1/models", h.Calls[0].Url);
        Assert.Equal("sk-ant-1", h.Calls[0].ApiKey);
        Assert.Equal("2023-06-01", h.Calls[0].Version);
        Assert.Equal(new[] { "claude-opus-4-5", "claude-sonnet-4-5" }, models);
    }

    [Fact]
    public async Task Exhausted_5xx_retries_throw_llm_exception_and_ToMessage_roundtrips_thinking()
    {
        var delays = new List<TimeSpan>();
        var hFail = new FakeHandler((_, _, _) => JsonResp(HttpStatusCode.BadGateway, """{"error":{"message":"upstream down"}}"""));
        using var pFail = new AnthropicProvider(new LlmEndpoint { Key = "k", MaxRetries = 2, Handler = hFail })
        {
            DelayOverride = (d, _) => { delays.Add(d); return Task.CompletedTask; },
        };
        var ex = await Assert.ThrowsAsync<LlmException>(() =>
            pFail.Complete(new LlmRequest { Model = "m", Messages = new() { new() { Role = "user", Text = "hi" } } }, CancellationToken.None));
        Assert.Equal(502, ex.Status);
        Assert.False(ex.Auth);
        Assert.Equal(3, hFail.Calls.Count); // 1 initial + 2 retries
        Assert.Equal(2, delays.Count);

        // Verify reply.ToMessage(provider.Id) replays thinking + signature verbatim on the next turn
        var hRt = new FakeHandler((_, _, n) => n == 1
            ? JsonResp(HttpStatusCode.OK, """{"stop_reason":"tool_use","content":[{"type":"thinking","thinking":"plan","signature":"sig_rt"},{"type":"tool_use","id":"tu_1","name":"list_dir","input":{}}]}""")
            : JsonResp(HttpStatusCode.OK, """{"stop_reason":"end_turn","content":[{"type":"text","text":"done"}]}"""));
        using var pRt = new AnthropicProvider(new LlmEndpoint { Key = "k", Handler = hRt });
        var msgs = new List<LlmMsg> { new() { Role = "user", Text = "go" } };
        var r1 = await pRt.Complete(new LlmRequest { Model = "m", Messages = msgs }, CancellationToken.None);
        msgs.Add(r1.ToMessage(pRt.Id));
        msgs.Add(new LlmMsg { Role = "tool", ToolCallId = "tu_1", Text = "ok" });
        var r2 = await pRt.Complete(new LlmRequest { Model = "m", Messages = msgs }, CancellationToken.None);
        Assert.Equal("done", r2.Text);
        var sent2 = (JsonArray)JsonNode.Parse(hRt.Calls[1].Body)!["messages"]!;
        Assert.Equal("sig_rt", Js.Str(sent2[1]!["content"]![0]!["signature"]));
    }
}
