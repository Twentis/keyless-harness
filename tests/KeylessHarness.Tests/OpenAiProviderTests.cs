using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;
using KeylessHarness.Llm;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-14: OpenAI-compatible provider tests using a fake HttpMessageHandler (no network).</summary>
public class OpenAiProviderTests
{
    sealed class FakeHandler : HttpMessageHandler
    {
        readonly Func<HttpRequestMessage, string, int, HttpResponseMessage> _responder;
        public readonly List<(HttpMethod Method, string Url, string Auth, string Body)> Calls = new();

        public FakeHandler(Func<HttpRequestMessage, string, int, HttpResponseMessage> responder) => _responder = responder;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content != null ? await req.Content.ReadAsStringAsync(ct) : null;
            Calls.Add((req.Method, req.RequestUri!.ToString(), req.Headers.Authorization?.ToString(), body));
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
    public void Factory_creates_openai_provider_and_rejects_unknown()
    {
        var p = LlmProviders.Create("OpenAI", new LlmEndpoint { BaseUrl = "http://localhost:11434/v1" });
        Assert.IsType<OpenAiProvider>(p);
        Assert.Equal("openai", p.Id);
        Assert.Throws<ArgumentException>(() => LlmProviders.Create("unknown", new LlmEndpoint()));
    }

    [Fact]
    public async Task Complete_sends_system_tools_messages_tool_images_and_parses_reply()
    {
        var h = new FakeHandler((_, _, _) => JsonResp(HttpStatusCode.OK, """
        {
          "choices": [{
            "finish_reason": "tool_calls",
            "message": {
              "role": "assistant",
              "content": "Checking file",
              "tool_calls": [{
                "id": "call_2",
                "type": "function",
                "function": { "name": "read_file", "arguments": "{\"path\":\"README.md\"}" }
              }]
            }
          }],
          "usage": {
            "prompt_tokens": 120,
            "completion_tokens": 35,
            "prompt_tokens_details": { "cached_tokens": 40 }
          }
        }
        """));

        using var provider = new OpenAiProvider(new LlmEndpoint { BaseUrl = "https://example.test/v1/", Key = "sk-test", Handler = h });
        var req = new LlmRequest
        {
            Model = "gpt-5",
            System = "You are helpful.",
            MaxOutputTokens = 1024,
            Effort = "medium",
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
                new()
                {
                    Role = "user",
                    Text = "Look at this",
                    Images = new List<LlmImage> { new() { Data = "AQID", MimeType = "image/jpeg" } },
                },
                new()
                {
                    Role = "assistant",
                    Text = "Let me inspect",
                    ToolCalls = new List<LlmToolCall>
                    {
                        new() { Id = "call_1a", Name = "view_image", Args = new JsonObject { ["path"] = "a.png" } },
                        new() { Id = "call_1b", Name = "list_dir", Args = new JsonObject { ["path"] = "." } },
                    },
                },
                new()
                {
                    Role = "tool",
                    ToolCallId = "call_1a",
                    Text = "image loaded",
                    Images = new List<LlmImage> { new() { Data = "iVBOR", MimeType = "image/png" } },
                },
                new()
                {
                    Role = "tool",
                    ToolCallId = "call_1b",
                    Text = "README.md",
                },
            },
        };

        var reply = await provider.Complete(req, CancellationToken.None);

        Assert.Single(h.Calls);
        Assert.Equal(HttpMethod.Post, h.Calls[0].Method);
        Assert.Equal("https://example.test/v1/chat/completions", h.Calls[0].Url);
        Assert.Equal("Bearer sk-test", h.Calls[0].Auth);

        var sent = (JsonObject)JsonNode.Parse(h.Calls[0].Body)!;
        Assert.Equal("gpt-5", Js.Str(sent["model"]));
        Assert.Equal(1024, (int)Js.Num(sent["max_tokens"]));
        Assert.Equal("medium", Js.Str(sent["reasoning_effort"]));

        var tools = (JsonArray)sent["tools"]!;
        Assert.Single(tools);
        Assert.Equal("function", Js.Str(tools[0]!["type"]));
        Assert.Equal("read_file", Js.Str(tools[0]!["function"]!["name"]));

        // Messages: system, user(+image), assistant(+2 calls), tool 1a, tool 1b, then user(tool image) — never interleaved!
        var msgs = (JsonArray)sent["messages"]!;
        Assert.Equal(6, msgs.Count);
        Assert.Equal("system", Js.Str(msgs[0]!["role"]));
        Assert.Equal("user", Js.Str(msgs[1]!["role"]));
        Assert.Equal("data:image/jpeg;base64,AQID", Js.Str(msgs[1]!["content"]![1]!["image_url"]!["url"]));
        Assert.Equal("assistant", Js.Str(msgs[2]!["role"]));
        Assert.Equal(2, ((JsonArray)msgs[2]!["tool_calls"]!).Count);
        Assert.Equal("tool", Js.Str(msgs[3]!["role"]));
        Assert.Equal("call_1a", Js.Str(msgs[3]!["tool_call_id"]));
        Assert.Equal("tool", Js.Str(msgs[4]!["role"]));
        Assert.Equal("call_1b", Js.Str(msgs[4]!["tool_call_id"]));
        Assert.Equal("user", Js.Str(msgs[5]!["role"]));
        Assert.Equal("data:image/png;base64,iVBOR", Js.Str(msgs[5]!["content"]![0]!["image_url"]!["url"]));

        // Parsed reply
        Assert.Equal("Checking file", reply.Text);
        Assert.Equal("tool_calls", reply.StopReason);
        Assert.Single(reply.ToolCalls);
        Assert.Equal("call_2", reply.ToolCalls[0].Id);
        Assert.Equal("read_file", reply.ToolCalls[0].Name);
        Assert.Equal("README.md", Js.Str(reply.ToolCalls[0].Args["path"]));
        Assert.Equal(120, reply.Usage.InputTokens);
        Assert.Equal(35, reply.Usage.OutputTokens);
        Assert.Equal(40, reply.Usage.CachedInputTokens);
        Assert.NotNull(reply.Raw);
    }

    [Fact]
    public async Task Reasoning_effort_400_retries_once_without_it_and_remembers()
    {
        var h = new FakeHandler((_, body, _) =>
        {
            var obj = (JsonObject)JsonNode.Parse(body)!;
            if (obj["reasoning_effort"] != null)
                return JsonResp(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"unknown field reasoning_effort\"}}");
            return JsonResp(HttpStatusCode.OK, "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"ok\"}}]}");
        });

        using var provider = new OpenAiProvider(new LlmEndpoint { BaseUrl = "http://localhost:11434/v1", Key = null, Handler = h });
        var req = new LlmRequest
        {
            Model = "qwen2.5",
            Effort = "high",
            Messages = new List<LlmMsg> { new() { Role = "user", Text = "hi" } },
        };

        var r1 = await provider.Complete(req, CancellationToken.None);
        Assert.Equal("ok", r1.Text);
        Assert.Equal(2, h.Calls.Count);
        Assert.Null(h.Calls[0].Auth); // no key -> no Authorization header
        Assert.Contains("reasoning_effort", h.Calls[0].Body);
        Assert.DoesNotContain("reasoning_effort", h.Calls[1].Body);

        // Second turn remembers that this server does not support reasoning_effort (no wasted 400).
        var r2 = await provider.Complete(req, CancellationToken.None);
        Assert.Equal("ok", r2.Text);
        Assert.Equal(3, h.Calls.Count);
        Assert.DoesNotContain("reasoning_effort", h.Calls[2].Body);
    }

    [Fact]
    public async Task Replays_raw_only_when_raw_provider_matches_openai()
    {
        var h = new FakeHandler((_, _, _) =>
            JsonResp(HttpStatusCode.OK, "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"done\"}}]}"));

        using var provider = new OpenAiProvider(new LlmEndpoint { BaseUrl = "https://example.test/v1", Handler = h });
        var req = new LlmRequest
        {
            Model = "gpt-5",
            Messages = new List<LlmMsg>
            {
                new() { Role = "user", Text = "step 1" },
                new()
                {
                    Role = "assistant",
                    Text = "from openai",
                    RawProvider = "openai",
                    Raw = new JsonObject
                    {
                        ["role"] = "assistant",
                        ["content"] = "from openai",
                        ["refusal"] = "none",
                        ["reasoning_content"] = "must be dropped on replay",
                    },
                },
                new() { Role = "user", Text = "step 2" },
                new()
                {
                    Role = "assistant",
                    Text = "from anthropic",
                    RawProvider = "anthropic",
                    Raw = new JsonArray { new JsonObject { ["type"] = "thinking", ["thinking"] = "claude thought", ["signature"] = "sig" } },
                },
                new() { Role = "user", Text = "step 3" },
            },
        };

        await provider.Complete(req, CancellationToken.None);
        var msgs = (JsonArray)JsonNode.Parse(h.Calls[0].Body)!["messages"]!;
        Assert.Equal("none", Js.Str(msgs[1]!["refusal"]));
        Assert.Null(msgs[1]!["reasoning_content"]); // stripped so DeepSeek / compatible servers never 400
        Assert.Equal("from anthropic", Js.Str(msgs[3]!["content"]));
        Assert.Null(msgs[3]!["signature"]);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("https://api.openai.com/v1", true)]
    [InlineData("https://API.OPENAI.COM/v1/", true)]
    [InlineData("https://openrouter.ai/api/v1", false)]
    [InlineData("http://localhost:11434/v1", false)]
    [InlineData("http://localhost:1234/v1", false)]
    public async Task Sends_max_completion_tokens_only_for_api_openai_com(string baseUrl, bool wantCompletionTokens)
    {
        var h = new FakeHandler((_, _, _) =>
            JsonResp(HttpStatusCode.OK, """{"choices":[{"finish_reason":"stop","message":{"role":"assistant","content":"ok"}}]}"""));
        using var provider = new OpenAiProvider(new LlmEndpoint { BaseUrl = baseUrl, Key = "k", Handler = h });

        await provider.Complete(new LlmRequest
        {
            Model = "gpt-5",
            MaxOutputTokens = 2048,
            Messages = new() { new() { Role = "user", Text = "hi" } },
        }, CancellationToken.None);

        var sent = (JsonObject)JsonNode.Parse(h.Calls[0].Body)!;
        if (wantCompletionTokens)
        {
            Assert.Equal(2048, (int)Js.Num(sent["max_completion_tokens"]));
            Assert.Null(sent["max_tokens"]);
        }
        else
        {
            Assert.Equal(2048, (int)Js.Num(sent["max_tokens"]));
            Assert.Null(sent["max_completion_tokens"]);
        }
    }

    [Fact]
    public async Task Retries_on_429_and_5xx_honouring_retry_after()
    {
        var delays = new List<TimeSpan>();
        var h = new FakeHandler((_, _, n) => n switch
        {
            1 => JsonResp(HttpStatusCode.TooManyRequests, "{\"error\":{\"message\":\"rate limited\"}}", TimeSpan.FromSeconds(3)),
            2 => JsonResp(HttpStatusCode.ServiceUnavailable, "{\"error\":{\"message\":\"overloaded\"}}"),
            _ => JsonResp(HttpStatusCode.OK, "{\"choices\":[{\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"recovered\"}}]}"),
        });

        using var provider = new OpenAiProvider(new LlmEndpoint { BaseUrl = "https://example.test/v1", MaxRetries = 3, Handler = h })
        {
            DelayOverride = (d, _) => { delays.Add(d); return Task.CompletedTask; },
        };

        var r = await provider.Complete(new LlmRequest { Model = "m", Messages = new() { new() { Role = "user", Text = "hi" } } }, CancellationToken.None);
        Assert.Equal("recovered", r.Text);
        Assert.Equal(3, h.Calls.Count);
        Assert.Equal(2, delays.Count);
        Assert.Equal(TimeSpan.FromSeconds(3), delays[0]); // honoured Retry-After
        Assert.Equal(TimeSpan.FromSeconds(1), delays[1]); // 500ms * 2^1 exponential backoff on attempt 1
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, 401)]
    [InlineData(HttpStatusCode.Forbidden, 403)]
    public async Task Auth_errors_fail_immediately_with_auth_flag(HttpStatusCode code, int expected)
    {
        var h = new FakeHandler((_, _, _) => JsonResp(code, "{\"error\":{\"message\":\"bad api key\"}}"));
        using var provider = new OpenAiProvider(new LlmEndpoint { BaseUrl = "https://example.test/v1", Key = "sk-bad", MaxRetries = 3, Handler = h });

        var ex = await Assert.ThrowsAsync<LlmException>(() =>
            provider.Complete(new LlmRequest { Model = "m", Messages = new() { new() { Role = "user", Text = "hi" } } }, CancellationToken.None));

        Assert.Equal(expected, ex.Status);
        Assert.True(ex.Auth);
        Assert.Contains("bad api key", ex.Message);
        Assert.DoesNotContain("sk-bad", ex.Message);
        Assert.Single(h.Calls); // never retried
    }

    [Fact]
    public async Task Network_error_throws_llm_exception_with_status_zero()
    {
        var h = new FakeHandler((_, _, _) => throw new HttpRequestException("connection refused"));
        using var provider = new OpenAiProvider(new LlmEndpoint { BaseUrl = "http://localhost:11434/v1", Handler = h });

        var ex = await Assert.ThrowsAsync<LlmException>(() =>
            provider.Complete(new LlmRequest { Model = "m", Messages = new() { new() { Role = "user", Text = "hi" } } }, CancellationToken.None));

        Assert.Equal(0, ex.Status);
        Assert.False(ex.Auth);
        Assert.Contains("connection refused", ex.Message);
    }

    [Fact]
    public async Task ListModels_calls_models_endpoint_and_parses_ids()
    {
        var h = new FakeHandler((_, _, _) => JsonResp(HttpStatusCode.OK, """
        { "data": [ { "id": "gpt-5" }, { "id": "gpt-4.1" }, { "id": "gpt-5" } ] }
        """));
        using var provider = new OpenAiProvider(new LlmEndpoint { BaseUrl = "https://example.test/v1", Key = "k", Handler = h });

        var models = await provider.ListModels(CancellationToken.None);

        Assert.Single(h.Calls);
        Assert.Equal(HttpMethod.Get, h.Calls[0].Method);
        Assert.Equal("https://example.test/v1/models", h.Calls[0].Url);
        Assert.Equal(new[] { "gpt-5", "gpt-4.1" }, models);
    }
}
