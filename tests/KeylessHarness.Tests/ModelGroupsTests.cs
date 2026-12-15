using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-21: distribute multiple neural networks / models under one agent's MCP key.</summary>
public class ModelGroupsTests
{
    static async Task<(int status, JsonObject json)> CallModelsApi(TestApp env, string method, string sub, JsonObject body = null, bool lan = false)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Response.Body = new MemoryStream();
        await env.HandleModelsApi(ctx, method, sub, body, lan);
        ctx.Response.Body.Position = 0;
        var text = await new StreamReader(ctx.Response.Body).ReadToEndAsync();
        var json = JsonNode.Parse(text) as JsonObject ?? new JsonObject();
        return (ctx.Response.StatusCode, json);
    }

    [Fact]
    public void Disabled_multi_model_rejects_unknown_model_tags_and_keeps_plain_key_working()
    {
        using var env = new TestApp();
        var parent = env.Lead;

        var (plain, plainErr) = env.ResolveModelSlot(parent, null, null);
        Assert.Null(plainErr);
        Assert.Same(parent, plain);

        var (blocked, err) = env.ResolveModelSlot(parent, "claude-opus", null);
        Assert.Null(blocked);
        Assert.NotNull(err);
        Assert.Contains("not enabled", err, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Enabling_multi_model_routes_distinct_models_to_isolated_slots_without_session_clash()
    {
        using var env = new TestApp();
        var parent = env.Lead;
        var (ok, cfgErr) = env.ConfigureModelGroup(new JsonObject { ["agent"] = parent.Name, ["multiModel"] = true });
        Assert.True(ok, cfgErr);

        var (s1, e1) = env.ResolveModelSlot(parent, "claude-sonnet", null);
        var (s2, e2) = env.ResolveModelSlot(parent, "gemini-pro", null);
        Assert.Null(e1); Assert.Null(e2);
        Assert.NotNull(s1); Assert.NotNull(s2);
        Assert.NotSame(s1, s2);
        Assert.Equal($"{parent.Name}:claude-sonnet", s1.Name);
        Assert.Equal($"{parent.Name}:gemini-pro", s2.Name);
        Assert.Equal(parent.Name, s1.ParentAgent);
        Assert.Equal("claude-sonnet", s1.ModelTag);
        Assert.Null(s1.Key);
        Assert.Same(parent, env.AgentByKey(parent.Key));

        // Active sessions on two different models under the same key must NOT trigger a clash warning
        var sid1 = env.NoteMcpSession(s1, true, null);
        var sid2 = env.NoteMcpSession(s2, true, null);
        env.NoteMcpSession(s1, false, sid1);
        env.NoteMcpSession(s2, false, sid2);
        Assert.Equal(0, s1.ClashWarned);
        Assert.Equal(0, s2.ClashWarned);
        Assert.Equal(0, parent.ClashWarned);

        var (bad, badErr) = env.ResolveModelSlot(parent, "../bad space!", null);
        Assert.Null(bad);
        Assert.NotNull(badErr);
    }

    [Fact]
    public void Set_model_binds_the_current_mcp_session_to_a_model_sub_slot()
    {
        using var env = new TestApp();
        var parent = env.Lead;
        env.ConfigureModelGroup(new JsonObject { ["agent"] = parent.Name, ["multiModel"] = true });

        env.SetCurrentAgent(parent);
        env.SetCurrentMcpSession("sess-alpha");
        var reply = env.HandleMcpSetModel("gpt-5");
        Assert.Contains("gpt-5", reply);
        Assert.Equal($"{parent.Name}:gpt-5", env.Cur.Name);

        var (resolved, err) = env.ResolveModelSlot(parent, null, "sess-alpha");
        Assert.Null(err);
        Assert.NotNull(resolved);
        Assert.Equal($"{parent.Name}:gpt-5", resolved.Name);

        env.SetCurrentAgent(parent);
        env.SetCurrentMcpSession("sess-beta");
        env.HandleMcpSetModel("claude-opus");
        var (resolved2, err2) = env.ResolveModelSlot(parent, null, "sess-beta");
        Assert.Null(err2);
        Assert.Equal($"{parent.Name}:claude-opus", resolved2.Name);
    }

    [Fact]
    public void Message_routing_supports_agent_colon_model_bare_model_and_active_model_switching()
    {
        using var env = new TestApp();
        env.SaveTeam(new JsonArray
        {
            new JsonObject { ["name"] = "codex", ["role"] = "dev" },
            new JsonObject { ["name"] = "helper", ["role"] = "qa" },
        });
        env.ConfigureModelGroup(new JsonObject
        {
            ["agent"] = "codex",
            ["multiModel"] = true,
            ["models"] = new JsonArray("gpt-5", "claude-opus"),
            ["activeModel"] = "gpt-5",
        });

        var r1 = env.RouteUserMessage("@codex:claude-opus review this");
        Assert.Single(r1);
        Assert.Equal("codex:claude-opus", r1[0].Name);

        var r2 = env.RouteUserMessage("@claude-opus check tests");
        Assert.Single(r2);
        Assert.Equal("codex:claude-opus", r2[0].Name);

        var r3 = env.RouteUserMessage("@codex run build");
        Assert.Single(r3);
        Assert.Equal("codex:gpt-5", r3[0].Name);

        var r4 = env.RouteUserMessage("default message");
        Assert.Single(r4);
        Assert.Equal("codex:gpt-5", r4[0].Name);

        var (selOk, selErr) = env.SelectActiveModel("codex", "claude-opus");
        Assert.True(selOk, selErr);
        var r5 = env.RouteUserMessage("@codex run build");
        Assert.Single(r5);
        Assert.Equal("codex:claude-opus", r5[0].Name);
    }

    [Fact]
    public void Parent_rename_key_rotation_and_removal_cascade_to_model_sub_slots()
    {
        using var env = new TestApp();
        env.SaveTeam(new JsonArray
        {
            new JsonObject { ["name"] = "lead", ["role"] = "" },
            new JsonObject { ["name"] = "worker", ["role"] = "code" },
        });
        env.ConfigureModelGroup(new JsonObject
        {
            ["agent"] = "worker",
            ["multiModel"] = true,
            ["models"] = new JsonArray("m1", "m2"),
        });

        var m1 = env.FindModelSlot("worker", "m1");
        Assert.NotNull(m1);
        env.NoteMcpSession(m1, true, null);
        Assert.NotEmpty(m1.McpSessions);

        var (rotOk, _) = env.RegenerateAgentKey("worker");
        Assert.True(rotOk);
        Assert.Empty(m1.McpSessions);

        var (renOk, renErr) = env.RenameAgent("worker", "builder");
        Assert.True(renOk, renErr);
        Assert.Equal("builder", m1.ParentAgent);
        Assert.Equal("builder:m1", m1.Name);
        Assert.NotNull(env.FindModelSlot("builder", "m2"));

        var (rmOk, rmErr) = env.RemoveAgent("builder");
        Assert.True(rmOk, rmErr);
        Assert.Empty(env.ModelChildrenOf("builder"));
        Assert.DoesNotContain(env.agents, a => a.ParentAgent == "builder");
    }

    [Fact]
    public void Model_groups_persist_across_restart_and_redact_urls_for_lan_clients()
    {
        using var env1 = new TestApp();
        var (ok, err) = env1.ConfigureModelGroup(new JsonObject
        {
            ["agent"] = env1.Lead.Name,
            ["multiModel"] = true,
            ["models"] = new JsonArray("sonnet", "gemini"),
            ["activeModel"] = "gemini",
        });
        Assert.True(ok, err);

        var snap = env1.Snapshot();
        var mgs = snap["modelGroups"] as JsonArray;
        Assert.NotNull(mgs);
        Assert.Single(mgs!);
        var firstUrl = Js.Str(Js.Path(mgs[0], "models", 0, "url"));
        Assert.Contains("/mcp/nca_", firstUrl);
        Assert.EndsWith("/sonnet", firstUrl);

        var lanSnap = KeylessHarness.App.ForClientSnapshot(snap, lan: true);
        var lanUrl = Js.StrOrNull(Js.Path(lanSnap, "modelGroups", 0, "models", 0, "url"));
        Assert.Null(lanUrl);

        // Fresh App reading the same HomeDir restores multiModel, sub-slots and activeModel
        var a2 = Args.Parse(new[] { "--no-tunnel", "--no-open", "--no-window", "--no-log" }, out _);
        a2.Root = Path.Combine(env1.HomeDir, "work");
        var app2 = new App();
        app2.Init(a2, env1.HomeDir);
        Assert.True(app2.Lead.MultiModel);
        Assert.Equal("gemini", app2.Lead.ActiveModel);
        Assert.NotNull(app2.FindModelSlot(app2.Lead.Name, "sonnet"));
        Assert.NotNull(app2.FindModelSlot(app2.Lead.Name, "gemini"));
    }

    [Fact]
    public async Task Http_models_api_manages_groups_and_rejects_lan()
    {
        using var env = new TestApp();
        var (stLan, jLan) = await CallModelsApi(env, "GET", "/api/models", lan: true);
        Assert.Equal(403, stLan);
        Assert.False(Js.Truthy(jLan["ok"]));

        var (stCfg, jCfg) = await CallModelsApi(env, "POST", "/api/models/config", new JsonObject
        {
            ["agent"] = env.Lead.Name,
            ["multiModel"] = true,
            ["models"] = new JsonArray("gpt-5", "o3"),
            ["activeModel"] = "gpt-5",
        });
        Assert.Equal(200, stCfg);
        Assert.True(Js.Truthy(jCfg["ok"]));
        Assert.Single((JsonArray)jCfg["modelGroups"]!);

        var (stSel, _) = await CallModelsApi(env, "POST", "/api/models/select", new JsonObject
        {
            ["agent"] = env.Lead.Name,
            ["model"] = "o3",
        });
        Assert.Equal(200, stSel);
        Assert.Equal("o3", env.Lead.ActiveModel);

        var (stDel, _) = await CallModelsApi(env, "DELETE", $"/api/models/{env.Lead.Name}/o3");
        Assert.Equal(200, stDel);
        Assert.Null(env.FindModelSlot(env.Lead.Name, "o3"));
        Assert.Equal("gpt-5", env.Lead.ActiveModel);
    }

    [Fact]
    public async Task End_to_end_http_mcp_distributes_path_query_and_header_models_on_same_key()
    {
        var port = T.FreePort();
        using var env = new TestApp("--port", port.ToString());
        env.ConfigureModelGroup(new JsonObject { ["agent"] = env.Lead.Name, ["multiModel"] = true });

        var srv = env.MakeServer(IPAddress.Loopback, port);
        await srv.StartAsync();
        try
        {
            using var http = new HttpClient();
            var key = env.Lead.Key;
            var initBody = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\",\"clientInfo\":{\"name\":\"test-client\",\"version\":\"1.0\"}}}";

            // 1. Path segment: /mcp/<key>/sonnet
            using var r1 = await http.PostAsync($"http://127.0.0.1:{port}/mcp/{key}/sonnet", new StringContent(initBody, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
            Assert.NotNull(env.FindModelSlot(env.Lead.Name, "sonnet"));

            // 2. Query string: /mcp/<key>?model=gemini
            using var r2 = await http.PostAsync($"http://127.0.0.1:{port}/mcp/{key}?model=gemini", new StringContent(initBody, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
            Assert.NotNull(env.FindModelSlot(env.Lead.Name, "gemini"));

            // 3. Header X-Keyless-Model + Bearer key on /mcp
            using var req3 = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/mcp");
            req3.Headers.Add("Authorization", $"Bearer {key}");
            req3.Headers.Add("X-Keyless-Model", "gpt-5");
            req3.Content = new StringContent(initBody, Encoding.UTF8, "application/json");
            using var r3 = await http.SendAsync(req3);
            Assert.Equal(HttpStatusCode.OK, r3.StatusCode);
            Assert.NotNull(env.FindModelSlot(env.Lead.Name, "gpt-5"));
        }
        finally
        {
            await srv.StopAsync();
            await srv.DisposeAsync();
        }
    }

    static (AgentSlot parent, AgentSlot a, AgentSlot b) TwoModels(TestApp env)
    {
        var parent = env.FirstAgent;
        Assert.True(env.ConfigureModelGroup(new JsonObject { ["agent"] = parent.Name, ["multiModel"] = true }).ok);
        var (a, _) = env.ResolveModelSlot(parent, "model-a", null);
        var (b, _) = env.ResolveModelSlot(parent, "model-b", null);
        Assert.True(env.SelectActiveModel(parent.Name, "model-a").ok);
        return (parent, a, b);
    }

    [Fact]
    public void P49_messages_go_to_the_active_model_while_it_is_online()
    {
        using var env = new TestApp();
        var (_, a, b) = TwoModels(env);
        a.State = "listening"; b.State = "listening";
        Assert.Same(a, env.RouteUserMessage("hello").Single());
    }

    [Fact]
    public void P49_an_offline_active_model_does_not_swallow_messages_while_another_model_is_online()
    {
        using var env = new TestApp();
        var (parent, a, b) = TwoModels(env);
        a.State = "offline"; b.State = "listening"; parent.State = "offline";
        Assert.Same(b, env.RouteUserMessage("hello").Single());
        b.State = "offline"; parent.State = "listening"; // only the plain link is there
        Assert.Same(parent, env.RouteUserMessage("hello").Single());
        parent.State = "offline"; // nobody: it waits for the active model
        Assert.Same(a, env.RouteUserMessage("hello").Single());
        Assert.Same(b, env.RouteUserMessage("@" + b.Name + " only you").Single()); // an explicit model mention still wins
    }

    [Fact]
    public void P49_removing_the_active_model_hands_the_role_to_an_online_model_first()
    {
        using var env = new TestApp();
        var (parent, a, b) = TwoModels(env);
        var (c, _) = env.ResolveModelSlot(parent, "model-c", null);
        b.State = "offline"; c.State = "listening";
        Assert.True(env.RemoveModelSlot(parent.Name, "model-a").ok);
        Assert.Equal("model-c", parent.ActiveModel);
    }
}
