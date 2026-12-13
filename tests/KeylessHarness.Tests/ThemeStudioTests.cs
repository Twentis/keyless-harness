using System.Text.Json.Nodes;
using KeylessHarness.Core;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-8: Saved user themes, luminance-aware derived tokens, /api/themes/* and MCP chat tools.</summary>
public class ThemeStudioTests
{
    static async Task<(int status, JsonObject json)> CallThemesApi(TestApp env, string method, string sub, JsonObject body = null, bool lan = false)
    {
        var ctx = new DefaultHttpContext();
        ctx.Request.Method = method;
        ctx.Response.Body = new MemoryStream();
        await env.HandleThemesApi(ctx, method, sub, body, lan);
        ctx.Response.Body.Position = 0;
        var text = await new StreamReader(ctx.Response.Body).ReadToEndAsync();
        return (ctx.Response.StatusCode, JsonNode.Parse(text) as JsonObject ?? new JsonObject());
    }

    [Fact]
    public void NormalizeHex_and_derived_tokens_adapt_to_dark_and_light_palettes()
    {
        Assert.Equal("#AABBCC", App.NormalizeHexColor("#abc"));
        Assert.Equal("#123456", App.NormalizeHexColor(" #123456 "));
        Assert.Null(App.NormalizeHexColor("red"));
        Assert.Null(App.NormalizeHexColor("#123456; background: url(x)"));

        var dark = App.ResolveThemeTokens("keyless", new Dictionary<string, string> { ["bg"] = "#10140E", ["accent"] = "#F5A623" });
        Assert.Equal("#10140E", dark["bg"]);
        Assert.Equal("#F5A623", dark["accent"]);
        Assert.Equal("#07080D", dark["accent-ink"]);
        Assert.True(App.ColorLuminance(dark["bg"]) < 0.2);

        var light = App.ResolveThemeTokens("light", new Dictionary<string, string> { ["bg"] = "#F8F7F4", ["accent"] = "#2B44A8" });
        Assert.Equal("#FFFFFF", light["accent-ink"]);
        Assert.True(App.ColorLuminance(light["bg"]) > 0.9);
    }

    [Fact]
    public void Save_apply_persist_and_delete_user_theme_roundtrip()
    {
        using var env = new TestApp();
        var (ok, err, ut) = env.SaveUserTheme(new JsonObject
        {
            ["name"] = "Warm Olive",
            ["description"] = "Cozy dark olive workspace",
            ["base"] = "keyless",
            ["colors"] = new JsonObject { ["bg"] = "#121610", ["side"] = "#171C14", ["panel"] = "#1F261B", ["text"] = "#EEF2E6", ["accent"] = "#D4A359", ["edge"] = "#2F3A29" },
            ["css"] = ".card { border-radius: 10px; }",
        }, apply: true);
        Assert.True(ok, err);
        Assert.Equal("warm-olive", ut.Id);
        Assert.Equal("warm-olive", env.ActiveUserThemeId());
        var css = env.ReadThemeCss();
        Assert.Contains("/* @palette */", css);
        Assert.Contains("--bg: #121610;", css);
        Assert.Contains("--accent: #D4A359;", css);
        Assert.Contains(".card { border-radius: 10px; }", css);

        var a2 = Args.Parse(new[] { "--no-tunnel", "--no-open", "--no-window", "--no-log" }, out _);
        a2.Root = Path.Combine(env.HomeDir, "work");
        var app2 = new App();
        app2.Init(a2, env.HomeDir);
        var loaded = app2.FindUserTheme("warm-olive");
        Assert.NotNull(loaded);
        Assert.Equal("Warm Olive", loaded!.Name);
        Assert.Equal("#D4A359", loaded.Colors["accent"]);

        var (bOk, bErr) = env.ApplyThemeById("nord");
        Assert.True(bOk, bErr);
        Assert.Equal("nord", env.themePreset);
        Assert.DoesNotContain("/* @palette */", env.ReadThemeCss());
        Assert.Contains(".card { border-radius: 10px; }", env.ReadThemeCss());

        env.ApplyThemeById("warm-olive");
        var (dOk, dErr) = env.DeleteUserTheme("warm-olive");
        Assert.True(dOk, dErr);
        Assert.Null(env.FindUserTheme("warm-olive"));
        Assert.Equal("keyless", env.themePreset);
    }

    [Fact]
    public void Rejects_builtin_collisions_invalid_tokens_and_invalid_hex()
    {
        using var env = new TestApp();
        Assert.False(env.SaveUserTheme(new JsonObject { ["id"] = "nord", ["name"] = "Fake Nord" }).ok);
        Assert.False(env.DeleteUserTheme("keyless").ok);
        Assert.False(env.SaveUserTheme(new JsonObject { ["name"] = "BadHex", ["colors"] = new JsonObject { ["bg"] = "not-a-color" } }).ok);
        Assert.False(env.SaveUserTheme(new JsonObject { ["name"] = "BadTok", ["colors"] = new JsonObject { ["unknown-var"] = "#112233" } }).ok);
    }

    [Fact]
    public async Task Http_themes_api_serves_crud_and_blocks_lan_writes()
    {
        using var env = new TestApp();
        var (stGet, jGet) = await CallThemesApi(env, "GET", "/api/themes", lan: true);
        Assert.Equal(200, stGet);
        Assert.True(((JsonArray)jGet["themes"]!).Count >= 7);

        var (stLanPost, _) = await CallThemesApi(env, "POST", "/api/themes", new JsonObject { ["name"] = "LanTheme" }, lan: true);
        Assert.Equal(403, stLanPost);

        var (stPost, jPost) = await CallThemesApi(env, "POST", "/api/themes", new JsonObject
        {
            ["name"] = "Coral Night",
            ["colors"] = new JsonObject { ["bg"] = "#141016", ["accent"] = "#FF6B6B" },
            ["apply"] = true,
        });
        Assert.Equal(200, stPost);
        Assert.Equal("coral-night", Js.Str(jPost["activeUserTheme"]));

        var (stApply, _) = await CallThemesApi(env, "POST", "/api/themes/apply", new JsonObject { ["id"] = "slate" });
        Assert.Equal(200, stApply);
        Assert.Equal("slate", env.themePreset);
        Assert.Null(env.ActiveUserThemeId());

        var (stDel, _) = await CallThemesApi(env, "DELETE", "/api/themes/coral-night");
        Assert.Equal(200, stDel);
        Assert.Null(env.FindUserTheme("coral-night"));
    }

    [Fact]
    public async Task Mcp_chat_tools_list_create_update_export_and_delete_themes_live()
    {
        using var env = new TestApp();
        var ctx = new ToolCtx();

        var listed = await env.CallTool("list_themes", new JsonObject(), ctx);
        Assert.False(Js.Truthy(listed["isError"]));
        var listTxt = Js.Str(Js.Path(listed, "content", 0, "text"));
        Assert.Contains("catppuccin", listTxt);

        var created = await env.CallTool("manage_theme", new JsonObject
        {
            ["action"] = "create",
            ["name"] = "Antigravity Neon",
            ["base"] = "slate",
            ["colors"] = new JsonObject { ["bg"] = "#0A0D18", ["accent"] = "#7C5CFF", ["ok"] = "#34D399" },
        }, ctx);
        Assert.False(Js.Truthy(created["isError"]));
        Assert.Equal("antigravity-neon", env.ActiveUserThemeId());
        Assert.Contains("--accent: #7C5CFF;", env.ReadThemeCss());

        var updated = await env.CallTool("manage_theme", new JsonObject
        {
            ["action"] = "update",
            ["id"] = "antigravity-neon",
            ["colors"] = new JsonObject { ["accent"] = "#00E5FF" },
        }, ctx);
        Assert.False(Js.Truthy(updated["isError"]));
        Assert.Contains("--accent: #00E5FF;", env.ReadThemeCss());
        Assert.Contains("--bg: #0A0D18;", env.ReadThemeCss());

        var exported = await env.CallTool("manage_theme", new JsonObject { ["action"] = "export", ["id"] = "antigravity-neon" }, ctx);
        Assert.False(Js.Truthy(exported["isError"]));
        Assert.Contains("#00E5FF", Js.Str(Js.Path(exported, "content", 0, "text")));

        var deleted = await env.CallTool("manage_theme", new JsonObject { ["action"] = "delete", ["id"] = "antigravity-neon" }, ctx);
        Assert.False(Js.Truthy(deleted["isError"]));
        Assert.Null(env.FindUserTheme("antigravity-neon"));
    }
}
