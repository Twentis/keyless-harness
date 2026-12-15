using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using KeylessHarness.Llm;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// P-14: hosted agents backend (App.Hosted.cs) — in-process MCP loop, tool execution, Stop,
/// step cap, context trimming, auth pause, network backoff, DPAPI key secrecy and /api/hosted routes.
/// </summary>
public class HostedAgentTests
{
    sealed class FakeProvider : ILlmProvider
    {
        public string Id { get; init; } = "openai";
        public readonly List<LlmRequest> Requests = new();
        public readonly ConcurrentQueue<Func<LlmRequest, CancellationToken, Task<LlmReply>>> Steps = new();
        public List<string> Models = new() { "qwen2.5-coder:14b", "llama3.2:latest" };
        public string LastKey;

        public void Enqueue(LlmReply reply) => Steps.Enqueue((_, _) => Task.FromResult(reply));
        public void Enqueue(Func<LlmRequest, CancellationToken, Task<LlmReply>> fn) => Steps.Enqueue(fn);

        public Task<LlmReply> Complete(LlmRequest req, CancellationToken ct)
        {
            Requests.Add(req);
            if (Steps.TryDequeue(out var fn)) return fn(req, ct);
            return Task.FromResult(new LlmReply { Text = "default reply", Usage = new LlmUsage { InputTokens = 10, OutputTokens = 5 } });
        }

        public Task<List<string>> ListModels(CancellationToken ct) => Task.FromResult(Models.ToList());
    }

    static async Task WaitUntil(Func<bool> cond, int timeoutMs = 6000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!cond())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Timed out waiting for condition");
            await Task.Delay(25);
        }
    }

    static async Task<(int status, JsonObject body)> CallApi(TestApp app, string method, string sub, JsonObject body = null, bool lan = false)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Response.Body = new MemoryStream();
        await app.HandleHostedApi(ctx, method, sub, body ?? new JsonObject(), lan);
        ctx.Response.Body.Position = 0;
        var text = await new StreamReader(ctx.Response.Body).ReadToEndAsync();
        return (ctx.Response.StatusCode, text.Length > 0 ? (JsonObject)JsonNode.Parse(text)! : new JsonObject());
    }

    [Fact]
    public async Task End_to_end_turn_runs_tool_call_feeds_result_and_sends_reply()
    {
        using var app = new TestApp();
        File.WriteAllText(Path.Combine(app.ROOT, "hello.txt"), "hello hosted world");
        app.HostedWaitTimeoutSec = 5;

        var fake = new FakeProvider();
        fake.Enqueue(new LlmReply
        {
            Text = "",
            ToolCalls = new List<LlmToolCall>
            {
                new() { Id = "call_1", Name = "read_file", Args = new JsonObject { ["path"] = "hello.txt" } },
            },
            Usage = new LlmUsage { InputTokens = 120, OutputTokens = 25, CachedInputTokens = 20 },
            StopReason = "tool_calls",
        });
        fake.Enqueue(new LlmReply
        {
            Text = "The file says: hello hosted world.",
            Usage = new LlmUsage { InputTokens = 240, OutputTokens = 30, CachedInputTokens = 100 },
            StopReason = "stop",
        });

        app.HostedProviderFactory = (_, key) => { fake.LastKey = key; return fake; };

        var (ok, err, rt) = app.SaveHostedAgent(new JsonObject
        {
            ["name"] = "local-qwen",
            ["provider"] = "openai",
            ["baseUrl"] = "http://localhost:11434/v1",
            ["model"] = "qwen2.5-coder:14b",
            ["effort"] = "medium",
            ["contextWindow"] = 32768,
            ["enabled"] = true,
        }, autoStart: true);
        Assert.True(ok, err);

        try
        {
            await WaitUntil(() => rt.Slot.Waiter != null);
            var send = await app.SendUserMessage("@local-qwen read hello.txt", "desktop");
            Assert.True(send.ok, send.error);

            await WaitUntil(() => app.Emitted.Any(e => e.type == "agent" && Js.Str(e.data["text"]).Contains("hello hosted world")));

            Assert.Equal(2, fake.Requests.Count);
            Assert.DoesNotContain(fake.Requests[0].Tools, t => t.Name is "search_tools" or "execute_code");
            Assert.Contains(fake.Requests[0].Tools, t => t.Name == "read_file");
            Assert.False(string.IsNullOrWhiteSpace(fake.Requests[0].System));
            Assert.Equal("medium", fake.Requests[0].Effort);

            var toolMsg = fake.Requests[1].Messages.Last(m => m.Role == "tool");
            Assert.Equal("call_1", toolMsg.ToolCallId);
            Assert.Contains("hello hosted world", toolMsg.Text);

            Assert.Equal(240, rt.LastInputTokens);
            Assert.Equal(360, rt.Usage.InputTokens);
            Assert.Equal(55, rt.Usage.OutputTokens);
            Assert.Equal(120, rt.Usage.CachedInputTokens);
            Assert.Equal(2, rt.Usage.Requests);
        }
        finally
        {
            app.StopAllHostedAgents(saveUsage: false);
        }
    }

    [Fact]
    public async Task Turn_does_not_duplicate_reply_when_model_already_called_send_message()
    {
        using var app = new TestApp();
        app.HostedWaitTimeoutSec = 5;
        var fake = new FakeProvider();
        fake.Enqueue(new LlmReply
        {
            ToolCalls = new List<LlmToolCall>
            {
                new() { Id = "c1", Name = "send_message", Args = new JsonObject { ["text"] = "Explicit reply" } },
            },
            Usage = new LlmUsage { InputTokens = 50, OutputTokens = 10 },
        });
        fake.Enqueue(new LlmReply
        {
            Text = "Trailing summary that should not be sent twice",
            Usage = new LlmUsage { InputTokens = 70, OutputTokens = 10 },
        });
        app.HostedProviderFactory = (_, _) => fake;

        var (ok, err, rt) = app.SaveHostedAgent(new JsonObject
        {
            ["name"] = "helper",
            ["provider"] = "openai",
            ["model"] = "gpt-test",
            ["enabled"] = true,
        }, autoStart: true);
        Assert.True(ok, err);

        try
        {
            await WaitUntil(() => rt.Slot.Waiter != null);
            await app.SendUserMessage("@helper say hi", "desktop");
            await WaitUntil(() => fake.Requests.Count == 2 && rt.State == "listening");

            var agentMsgs = app.Emitted.Where(e => e.type == "agent").Select(e => Js.Str(e.data["text"])).ToList();
            Assert.Single(agentMsgs);
            Assert.Equal("Explicit reply", agentMsgs[0]);
        }
        finally
        {
            app.StopAllHostedAgents(saveUsage: false);
        }
    }

    [Fact]
    public async Task Stop_button_ends_turn_cleanly_without_running_further_tool_calls()
    {
        using var app = new TestApp();
        app.HostedWaitTimeoutSec = 5;
        var fake = new FakeProvider();
        fake.Enqueue((_, _) =>
        {
            app.InterruptTask("desktop");
            return Task.FromResult(new LlmReply
            {
                ToolCalls = new List<LlmToolCall>
                {
                    new() { Id = "c1", Name = "list_dir", Args = new JsonObject { ["path"] = "." } },
                    new() { Id = "c2", Name = "read_file", Args = new JsonObject { ["path"] = "x.txt" } },
                },
                Usage = new LlmUsage { InputTokens = 40, OutputTokens = 10 },
            });
        });
        app.HostedProviderFactory = (_, _) => fake;

        var (ok, err, rt) = app.SaveHostedAgent(new JsonObject
        {
            ["name"] = "stopper",
            ["provider"] = "openai",
            ["model"] = "gpt-test",
            ["enabled"] = true,
        }, autoStart: true);
        Assert.True(ok, err);

        try
        {
            await WaitUntil(() => rt.Slot.Waiter != null);
            await app.SendUserMessage("@stopper do long work", "desktop");
            await WaitUntil(() => fake.Requests.Count == 1 && rt.State == "listening");

            Assert.Single(fake.Requests);
            Assert.DoesNotContain(app.Emitted, e => e.type == "tool" && Js.Str(e.data["name"]) == "read_file");
        }
        finally
        {
            app.StopAllHostedAgents(saveUsage: false);
        }
    }

    [Fact]
    public async Task Step_cap_stops_turn_and_sends_limit_notice()
    {
        using var app = new TestApp();
        app.HostedWaitTimeoutSec = 5;
        var fake = new FakeProvider();
        for (int i = 0; i < 5; i++)
        {
            var idx = i;
            fake.Enqueue(new LlmReply
            {
                ToolCalls = new List<LlmToolCall>
                {
                    new() { Id = $"call_{idx}", Name = "system_info", Args = new JsonObject() },
                },
                Usage = new LlmUsage { InputTokens = 30, OutputTokens = 5 },
            });
        }
        app.HostedProviderFactory = (_, _) => fake;

        var (ok, err, rt) = app.SaveHostedAgent(new JsonObject
        {
            ["name"] = "capped",
            ["provider"] = "openai",
            ["model"] = "gpt-test",
            ["maxSteps"] = 2,
            ["enabled"] = true,
        }, autoStart: true);
        Assert.True(ok, err);

        try
        {
            await WaitUntil(() => rt.Slot.Waiter != null);
            await app.SendUserMessage("@capped loop forever", "desktop");
            await WaitUntil(() => app.Emitted.Any(e => e.type == "agent" && Js.Str(e.data["text"]).Contains("step limit", StringComparison.OrdinalIgnoreCase)));

            Assert.Equal(2, fake.Requests.Count);
        }
        finally
        {
            app.StopAllHostedAgents(saveUsage: false);
        }
    }

    [Fact]
    public void Context_trimming_shortens_old_tool_outputs_drops_oldest_turns_keeps_current_turn_and_notifies()
    {
        using var app = new TestApp();
        var (ok, err, rt) = app.SaveHostedAgent(new JsonObject
        {
            ["name"] = "trimmer",
            ["provider"] = "openai",
            ["model"] = "gpt-test",
            ["contextWindow"] = 2000,
            ["enabled"] = false,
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

        rt.LastInputTokens = 1600;
        Assert.False(app.TrimHostedContextIfNeeded(rt));

        rt.LastInputTokens = 1720;
        Assert.True(app.TrimHostedContextIfNeeded(rt));

        Assert.DoesNotContain(rt.Messages, m => m.Text == "turn-0 user message");
        Assert.Equal("current turn question", rt.Messages[^1].Text);
        Assert.All(rt.Messages.Where(m => m.Role == "tool" && m.ToolCallId == "tc_2"), m => Assert.True(m.Text.Length <= 2070));
        var recentTool = rt.Messages.First(m => m.ToolCallId == "tc_4");
        Assert.Equal(5000, recentTool.Text.Length);
        Assert.Contains(app.Emitted, e => e.type == "system" && Js.Str(e.data["text"]).Contains("Context trimmed"));
        Assert.Equal(0, rt.LastInputTokens);
    }

    [Fact]
    public async Task Auth_error_401_pauses_loop_in_error_state()
    {
        using var app = new TestApp();
        app.HostedWaitTimeoutSec = 5;
        var fake = new FakeProvider();
        fake.Enqueue((_, _) => throw new LlmException(401, "Invalid API key"));
        app.HostedProviderFactory = (_, _) => fake;

        var (ok, err, rt) = app.SaveHostedAgent(new JsonObject
        {
            ["name"] = "authfail",
            ["provider"] = "openai",
            ["model"] = "gpt-test",
            ["enabled"] = true,
        }, autoStart: true);
        Assert.True(ok, err);

        try
        {
            await WaitUntil(() => rt.Slot.Waiter != null);
            await app.SendUserMessage("@authfail hello", "desktop");
            await WaitUntil(() => rt.State == "error" && rt.LoopTask.IsCompleted);

            Assert.Contains("Invalid API key", rt.LastError);
            Assert.Equal("offline", rt.Slot.State);
            Assert.Single(fake.Requests);
        }
        finally
        {
            app.StopAllHostedAgents(saveUsage: false);
        }
    }

    [Fact]
    public async Task Network_error_backs_off_exponentially_from_5s_up_to_60s()
    {
        using var app = new TestApp();
        app.HostedWaitTimeoutSec = 5;
        var delays = new List<double>();
        app.HostedDelay = (d, ct) =>
        {
            delays.Add(d.TotalSeconds);
            if (delays.Count >= 5) app.StopAllHostedAgents(saveUsage: false);
            return Task.CompletedTask;
        };

        var fake = new FakeProvider();
        for (int i = 0; i < 6; i++)
            fake.Enqueue((_, _) => throw new LlmException(0, "Connection refused"));
        app.HostedProviderFactory = (_, _) => fake;

        var (ok, err, rt) = app.SaveHostedAgent(new JsonObject
        {
            ["name"] = "netretry",
            ["provider"] = "openai",
            ["model"] = "gpt-test",
            ["enabled"] = true,
        }, autoStart: true);
        Assert.True(ok, err);

        try
        {
            await WaitUntil(() => rt.Slot.Waiter != null);
            for (int i = 0; i < 5; i++)
            {
                await app.SendUserMessage($"@netretry ping {i}", "desktop");
                await WaitUntil(() => delays.Count > i);
            }
            Assert.Equal(new[] { 5.0, 10.0, 20.0, 40.0, 60.0 }, delays.Take(5).ToArray());
        }
        finally
        {
            app.StopAllHostedAgents(saveUsage: false);
        }
    }

    [Fact]
    public async Task Api_key_is_sealed_at_rest_never_exposed_and_supports_keep_or_clear()
    {
        if (!Secrets.Supported) return;
        using var app = new TestApp();
        const string secret1 = "sk-live-secret-alpha-999";
        const string secret2 = "sk-live-secret-beta-888";

        var (st1, res1) = await CallApi(app, "POST", "/api/hosted", new JsonObject
        {
            ["name"] = "cloud-ai",
            ["provider"] = "anthropic",
            ["model"] = "claude-sonnet-4-5",
            ["key"] = secret1,
            ["enabled"] = false,
        });
        Assert.Equal(200, st1);
        Assert.True(Js.Truthy(res1["agent"]!["hasKey"]));
        Assert.Null(res1["agent"]!["key"]);

        var snapJson = Js.Stringify(app.Snapshot());
        Assert.DoesNotContain(secret1, snapJson);
        Assert.DoesNotContain("dpapi:", snapJson);

        var (stGet, resGet) = await CallApi(app, "GET", "/api/hosted");
        Assert.Equal(200, stGet);
        var getJson = Js.Stringify(resGet);
        Assert.DoesNotContain(secret1, getJson);
        Assert.DoesNotContain("dpapi:", getJson);

        var cfgText = File.ReadAllText(app.CONFIG_FILE);
        Assert.DoesNotContain(secret1, cfgText);
        Assert.Contains("dpapi:", cfgText);

        var (st2, _) = await CallApi(app, "POST", "/api/hosted", new JsonObject
        {
            ["name"] = "cloud-ai",
            ["provider"] = "anthropic",
            ["model"] = "claude-sonnet-4-5",
            ["effort"] = "high",
            ["enabled"] = false,
        });
        Assert.Equal(200, st2);
        Assert.Equal(secret1, Secrets.Unprotect(app.hostedAgents.Single(x => x.Config.Name == "cloud-ai").Config.SealedKey));

        var (st3, _) = await CallApi(app, "POST", "/api/hosted", new JsonObject
        {
            ["name"] = "cloud-ai",
            ["provider"] = "anthropic",
            ["model"] = "claude-sonnet-4-5",
            ["key"] = secret2,
            ["enabled"] = false,
        });
        Assert.Equal(200, st3);
        Assert.Equal(secret2, Secrets.Unprotect(app.hostedAgents.Single(x => x.Config.Name == "cloud-ai").Config.SealedKey));

        var (st4, res4) = await CallApi(app, "POST", "/api/hosted", new JsonObject
        {
            ["name"] = "cloud-ai",
            ["provider"] = "anthropic",
            ["model"] = "claude-sonnet-4-5",
            ["key"] = "",
            ["enabled"] = false,
        });
        Assert.Equal(200, st4);
        Assert.False(Js.Truthy(res4["agent"]!["hasKey"]));
        Assert.Null(app.hostedAgents.Single(x => x.Config.Name == "cloud-ai").Config.SealedKey);
    }

    [Fact]
    public async Task Http_routes_reject_lan_and_support_test_start_stop_and_delete()
    {
        using var app = new TestApp();
        app.HostedWaitTimeoutSec = 5;
        string testedKey = null;
        var fake = new FakeProvider { Models = new List<string> { "model-a", "model-b" } };
        app.HostedProviderFactory = (_, key) => { testedKey = key; return fake; };

        var (lanGet, _) = await CallApi(app, "GET", "/api/hosted", lan: true);
        var (lanPost, _) = await CallApi(app, "POST", "/api/hosted", new JsonObject { ["name"] = "x", ["model"] = "m" }, lan: true);
        var (lanDel, _) = await CallApi(app, "DELETE", "/api/hosted/x", lan: true);
        Assert.Equal(403, lanGet);
        Assert.Equal(403, lanPost);
        Assert.Equal(403, lanDel);

        var createBody = new JsonObject
        {
            ["name"] = "ollama-coder",
            ["provider"] = "openai",
            ["baseUrl"] = "http://localhost:11434/v1",
            ["model"] = "model-a",
            ["enabled"] = false,
        };
        if (Secrets.Supported) createBody["key"] = "sk-saved-for-test";
        var (stCreate, _) = await CallApi(app, "POST", "/api/hosted", createBody);
        Assert.Equal(200, stCreate);

        var (stTest, resTest) = await CallApi(app, "POST", "/api/hosted/test", new JsonObject
        {
            ["name"] = "ollama-coder",
            ["provider"] = "openai",
            ["baseUrl"] = "http://localhost:11434/v1",
        });
        Assert.Equal(200, stTest);
        Assert.True(Js.Truthy(resTest["ok"]));
        var models = ((JsonArray)resTest["models"]!).Select(x => Js.Str(x)).ToList();
        Assert.Equal(new[] { "model-a", "model-b" }, models);
        if (Secrets.Supported) Assert.Equal("sk-saved-for-test", testedKey);

        var (stStart, _) = await CallApi(app, "POST", "/api/hosted/ollama-coder/start");
        Assert.Equal(200, stStart);
        await WaitUntil(() => app.hostedAgents.Single(x => x.Config.Name == "ollama-coder").State == "listening");

        var (stStop, resStop) = await CallApi(app, "POST", "/api/hosted/ollama-coder/stop");
        Assert.Equal(200, stStop);
        Assert.Equal("stopped", Js.Str(resStop["agent"]!["state"]));

        var (stDel, resDel) = await CallApi(app, "DELETE", "/api/hosted/ollama-coder");
        Assert.Equal(200, stDel);
        Assert.Empty((JsonArray)resDel["agents"]!);
        Assert.DoesNotContain(app.agents, a => a.Name == "ollama-coder");
    }

    [Fact]
    public async Task Hosted_agent_isolates_llm_conversation_between_chats()
    {
        using var app = new TestApp();
        app.HostedWaitTimeoutSec = 5;

        var fake = new FakeProvider();
        fake.Enqueue(new LlmReply { Text = "secret answer for A", Usage = new LlmUsage { InputTokens = 50, OutputTokens = 10 }, StopReason = "stop" });
        fake.Enqueue(new LlmReply { Text = "clean answer for B", Usage = new LlmUsage { InputTokens = 40, OutputTokens = 10 }, StopReason = "stop" });
        app.HostedProviderFactory = (_, _) => fake;

        var (ok, err, rt) = app.SaveHostedAgent(new JsonObject
        {
            ["name"] = "local-qwen",
            ["provider"] = "openai",
            ["baseUrl"] = "http://localhost:11434/v1",
            ["model"] = "qwen2.5-coder:14b",
            ["enabled"] = true,
        }, autoStart: true);
        Assert.True(ok, err);

        try
        {
            var chatAId = app.curChat;
            await WaitUntil(() => rt.Slot.Waiter != null);
            await app.SendUserMessage("@local-qwen question in A", "desktop");
            await WaitUntil(() => app.Emitted.Any(e => e.type == "agent" && Js.Str(e.data["text"]).Contains("secret answer for A")));

            app.NewChat("Chat B");
            var chatBId = app.curChat;
            Assert.NotEqual(chatAId, chatBId);
            await WaitUntil(() => rt.Slot.Waiter != null);
            await app.SendUserMessage("@local-qwen question in B", "desktop");
            await WaitUntil(() => app.Emitted.Any(e => e.type == "agent" && Js.Str(e.data["text"]).Contains("clean answer for B")));

            Assert.Equal(2, fake.Requests.Count);
            Assert.DoesNotContain(fake.Requests[1].Messages, m => m.Text.Contains("question in A") || m.Text.Contains("secret answer for A"));
            Assert.Contains(fake.Requests[1].Messages, m => m.Text.Contains("question in B"));
            Assert.Equal(2, rt.ConvFor(chatAId).Messages.Count);
            Assert.Equal(2, rt.ConvFor(chatBId).Messages.Count);
        }
        finally
        {
            app.StopAllHostedAgents();
        }
    }
}
