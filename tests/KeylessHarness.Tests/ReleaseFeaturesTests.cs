using System.Net;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

public class ReleaseFeaturesTests
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    static JsonObject RpcReq(int id, string method, JsonObject @params = null) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["method"] = method,
        ["params"] = @params ?? new JsonObject(),
    };

    static string ResultText(JsonObject rpcRes) =>
        Js.Str(Js.Path(rpcRes, "result", "content", 0, "text"));

    [Fact]
    public void No_project_default_workspace_and_protected_paths()
    {
        var home = Directory.CreateTempSubdirectory("kh-np-").FullName;
        try
        {
            var app = new App();
            var a = Args.Parse(new[] { "--window", "--no-tunnel", "--no-open", "--no-log" }, out _);
            T.Run(() => { app.Init(a, home); return Task.CompletedTask; });

            Assert.Null(app.ActiveProject);
            Assert.Equal(app.DefaultWorkspaceDir(), app.ROOT);
            Assert.True(Directory.Exists(app.ROOT));
            Assert.Contains(".keyless", app.ROOT, StringComparison.OrdinalIgnoreCase);

            Assert.True(app.IsProtectedPath(Path.Combine(app.CONFIG_DIR, "config.json")));
            Assert.True(app.IsProtectedPath(app.PROJECTS_FILE));
            Assert.True(app.IsProtectedPath(app.GLOBAL_INSTRUCTIONS_FILE));
            Assert.False(app.IsProtectedPath(Path.Combine(app.DefaultWorkspaceDir(), "notes.txt")));

            var customWs = Path.Combine(home, "custom-ws");
            var (ok, err) = T.Run(() => app.UpdateSettingsFromUi(new JsonObject { ["defaultWorkspaceDir"] = customWs }, true));
            Assert.True(ok, err);
            Assert.Equal(Path.GetFullPath(customWs), app.ROOT);
            Assert.True(Directory.Exists(customWs));
        }
        finally
        {
            try { Directory.Delete(home, true); } catch { }
        }
    }

    [Fact]
    public void Projects_crud_hot_switch_and_chat_isolation()
    {
        using var app = new TestApp("--auto");
        var dirA = Path.Combine(app.HomeDir, "projA");
        Directory.CreateDirectory(dirA);
        File.WriteAllText(Path.Combine(dirA, "keep.txt"), "keep", Js.Utf8);

        T.Run(() =>
        {
            var (ok, err, pA) = app.CreateProject("Alpha", dirA, "Use TypeScript", "auto", "hybrid", true);
            Assert.True(ok, err);
            Assert.NotNull(pA);
            Assert.Equal(pA.Id, app.activeProjectId);
            Assert.Equal(Path.GetFullPath(dirA), app.ROOT);
            Assert.Equal("auto", app.EffectiveMode);
            Assert.Equal("hybrid", app.EffectiveCodeMode);
            Assert.Contains(app.Emitted, e => e.type == "divider" && Js.Str(e.data["text"]).Contains("Alpha"));

            app.NewChat("Alpha work");
            var chatA = app.chats.First(c => c.Id == app.curChat);
            Assert.Equal(pA.Id, chatA.ProjectId);

            var sw = app.SwitchProject(null);
            Assert.True(sw.ok, sw.error);
            Assert.Null(app.activeProjectId);
            Assert.Equal(app.DefaultWorkspaceDir(), app.ROOT);
            Assert.Equal("off", app.EffectiveCodeMode);

            var upd = app.UpdateProject(pA.Id, new JsonObject { ["name"] = "Alpha2", ["codeMode"] = "strict" });
            Assert.True(upd.ok, upd.error);
            Assert.True(app.SwitchProject(pA.Id).ok);
            Assert.Equal("strict", app.EffectiveCodeMode);
            Assert.Equal("Alpha2", app.ActiveProject?.Name);

            Assert.True(app.DeleteProject(pA.Id));
            Assert.Null(app.activeProjectId);
            Assert.Equal(app.DefaultWorkspaceDir(), app.ROOT);
            Assert.Null(chatA.ProjectId);
            Assert.True(File.Exists(Path.Combine(dirA, "keep.txt")));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Global_project_instructions_claude_compat_rules_and_workflows()
    {
        using var app = new TestApp("--auto");
        await App.Loop.InvokeAsync(async () =>
        {
            app.WriteGlobalInstructionsRaw("GLOBAL_RULE_42");
            await File.WriteAllTextAsync(Path.Combine(app.ROOT, "KEYLESS.md"), "PROJECT_KEYLESS_88", Js.Utf8);
            await File.WriteAllTextAsync(Path.Combine(app.ROOT, "CLAUDE.md"), "CLAUDE_COMPAT_99", Js.Utf8);
            Directory.CreateDirectory(Path.Combine(app.ROOT, ".keyless", "rules"));
            await File.WriteAllTextAsync(Path.Combine(app.ROOT, ".keyless", "rules", "style.md"), "STYLE_RULE_77", Js.Utf8);
            Directory.CreateDirectory(Path.Combine(app.ROOT, ".keyless", "workflows"));
            await File.WriteAllTextAsync(Path.Combine(app.ROOT, ".keyless", "workflows", "ship.md"), "# Ship checklist\n1. Run tests\n2. Tag release", Js.Utf8);

            var ctx = ToolCtx.None;
            var res = await app.HandleRpc(RpcReq(1, "tools/call", new JsonObject { ["name"] = "get_instructions", ["arguments"] = new JsonObject() }), ctx);
            var txt = ResultText(res);
            Assert.Contains("## Global instructions", txt);
            Assert.Contains("GLOBAL_RULE_42", txt);
            Assert.Contains("## Project instructions", txt);
            Assert.Contains("PROJECT_KEYLESS_88", txt);
            Assert.Contains("CLAUDE_COMPAT_99", txt);
            Assert.Contains("STYLE_RULE_77", txt);
            Assert.Contains("### Project rule: style.md", txt);

            app.ApplySettings(new JsonObject { ["readClaudeMd"] = false }, true);
            var res2 = await app.HandleRpc(RpcReq(2, "tools/call", new JsonObject { ["name"] = "get_instructions", ["arguments"] = new JsonObject() }), ctx);
            var txt2 = ResultText(res2);
            Assert.Contains("PROJECT_KEYLESS_88", txt2);
            Assert.DoesNotContain("CLAUDE_COMPAT_99", txt2);

            var wfs = app.WorkflowsSnapshot();
            Assert.Contains(wfs.OfType<JsonObject>(), w => Js.Str(w["name"]) == "ship");
            var expanded = app.ExpandWorkflowCommand("/ship v2.0");
            Assert.NotNull(expanded);
            Assert.Contains("[Workflow /ship]", expanded);
            Assert.Contains("Run tests", expanded);
            Assert.Contains("v2.0", expanded);
        });
    }

    [Fact]
    public async Task Code_mode_visibility_search_and_sandbox_execution()
    {
        using var app = new TestApp("--auto");
        await App.Loop.InvokeAsync(async () =>
        {
            var ctx = ToolCtx.None;

            // off: all regular tools, no search_tools / execute_code
            Assert.Equal("off", app.EffectiveCodeMode);
            var offNames = app.VisibleMcpTools().Select(t => t.Name).ToHashSet();
            Assert.Contains("wait_for_user_message", offNames);
            Assert.Contains("read_file", offNames);
            Assert.DoesNotContain("search_tools", offNames);
            Assert.DoesNotContain("execute_code", offNames);
            var blocked = await app.HandleRpc(RpcReq(1, "tools/call", new JsonObject { ["name"] = "search_tools", ["arguments"] = new JsonObject { ["query"] = "file" } }), ctx);
            Assert.True(Js.Truthy(Js.Path(blocked, "result", "isError")));

            // hybrid: 6 tools
            app.ApplySettings(new JsonObject { ["codeMode"] = "hybrid" }, true);
            var hybNames = app.VisibleMcpTools().Select(t => t.Name).ToHashSet();
            Assert.Equal(6, hybNames.Count);
            Assert.Contains("wait_for_user_message", hybNames);
            Assert.Contains("search_tools", hybNames);
            Assert.Contains("execute_code", hybNames);

            // strict: 2 tools
            app.ApplySettings(new JsonObject { ["codeMode"] = "strict" }, true);
            var strRpc = await app.HandleRpc(RpcReq(2, "tools/list"), ctx);
            var listed = ((JsonArray)Js.Path(strRpc, "result", "tools")!).OfType<JsonObject>().Select(x => Js.Str(x["name"])).ToList();
            Assert.Equal(2, listed.Count);
            Assert.Contains("search_tools", listed);
            Assert.Contains("execute_code", listed);

            // search_tools works
            var searchRes = await app.HandleRpc(RpcReq(3, "tools/call", new JsonObject { ["name"] = "search_tools", ["arguments"] = new JsonObject { ["query"] = "file" } }), ctx);
            Assert.False(Js.Truthy(Js.Path(searchRes, "result", "isError")));
            Assert.Contains("read_file", ResultText(searchRes));

            // execute_code AST guard & sandbox
            Assert.True(App.HasBin("python") || App.HasBin("python3") || App.HasBin("py"), "Python 3 must be detected on PATH");
            {
                var badAst = await app.HandleRpc(RpcReq(4, "tools/call", new JsonObject
                {
                    ["name"] = "execute_code",
                    ["arguments"] = new JsonObject { ["code"] = "import os\nreturn os.getcwd()" }
                }), ctx);
                Assert.True(Js.Truthy(Js.Path(badAst, "result", "isError")));

                await File.WriteAllTextAsync(Path.Combine(app.ROOT, "cm.txt"), "hello-codemode", Js.Utf8);
                var okRun = await app.HandleRpc(RpcReq(5, "tools/call", new JsonObject
                {
                    ["name"] = "execute_code",
                    ["arguments"] = new JsonObject { ["code"] = "txt = keyless.read_file(path='cm.txt')\nreturn 'hello-codemode' in txt" }
                }), ctx);
                Assert.False(Js.Truthy(Js.Path(okRun, "result", "isError")));
                var parsed = JsonNode.Parse(ResultText(okRun))!;
                Assert.True(Js.Truthy(parsed["ok"]));
                Assert.True(Js.Truthy(parsed["result"]));
            }
        });
    }

    [Fact]
    public async Task File_undo_view_image_and_agent_desktop_registered()
    {
        using var app = new TestApp("--auto");
        await App.Loop.InvokeAsync(async () =>
        {
            var ctx = ToolCtx.None;
            var target = Path.Combine(app.ROOT, "demo.txt");

            var w = await app.HandleRpc(RpcReq(1, "tools/call", new JsonObject { ["name"] = "write_file", ["arguments"] = new JsonObject { ["path"] = "demo.txt", ["content"] = "v1" } }), ctx);
            Assert.False(Js.Truthy(Js.Path(w, "result", "isError")));
            var wEv = app.Emitted.Last(e => e.type == "file").data;
            var createId = Js.Str(wEv["changeId"]);
            Assert.NotEmpty(createId);

            var ed = await app.HandleRpc(RpcReq(2, "tools/call", new JsonObject { ["name"] = "edit_file", ["arguments"] = new JsonObject { ["path"] = "demo.txt", ["old_string"] = "v1", ["new_string"] = "v2" } }), ctx);
            Assert.False(Js.Truthy(Js.Path(ed, "result", "isError")));
            Assert.Equal("v2", await File.ReadAllTextAsync(target));
            var editId = Js.Str(app.Emitted.Last(e => e.type == "file").data["changeId"]);
            Assert.NotEmpty(editId);
            Assert.NotEqual(createId, editId);

            var lc = await app.HandleRpc(RpcReq(3, "tools/call", new JsonObject { ["name"] = "list_changes", ["arguments"] = new JsonObject() }), ctx);
            Assert.Contains(editId, ResultText(lc));

            var u1 = await app.HandleRpc(RpcReq(4, "tools/call", new JsonObject { ["name"] = "undo_change", ["arguments"] = new JsonObject { ["id"] = editId } }), ctx);
            Assert.False(Js.Truthy(Js.Path(u1, "result", "isError")));
            Assert.Equal("v1", await File.ReadAllTextAsync(target));
            Assert.Equal("restored", Js.Str(app.Emitted.Last(e => e.type == "file").data["verb"]));

            var (ok2, _) = await app.UndoFileChange(createId, false);
            Assert.True(ok2);
            Assert.False(File.Exists(target));

            // 1x1 PNG image view test
            var pngBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=");
            await File.WriteAllBytesAsync(Path.Combine(app.ROOT, "dot.png"), pngBytes);
            var imgRes = await app.HandleRpc(RpcReq(5, "tools/call", new JsonObject { ["name"] = "view_image", ["arguments"] = new JsonObject { ["path"] = "dot.png" } }), ctx);
            Assert.False(Js.Truthy(Js.Path(imgRes, "result", "isError")));
            var contentArr = (JsonArray)Js.Path(imgRes, "result", "content")!;
            Assert.Contains(contentArr.OfType<JsonObject>(), c => Js.Str(c["type"]) == "image" && Js.Str(c["mimeType"]) == "image/png");

            if (OperatingSystem.IsWindows())
                Assert.True(app.TOOL_MAP.ContainsKey("agent_desktop"));
        });
    }

    [Fact]
    public async Task Http_project_instructions_undo_endpoints_and_ui_cleanliness()
    {
        using var app = new TestApp("--auto");
        var port = T.FreePort();
        app.args.Port = port;
        var server = app.MakeServer(IPAddress.Loopback, port);
        await server.StartAsync();
        try
        {
            var uiBase = $"http://127.0.0.1:{port}/ui/{app.UI_TOKEN}";
            var html = await Http.GetStringAsync(uiBase);
            var uiHtml = html.Split("<script id=\"i18n\"")[0];
            Assert.Contains("No Project", uiHtml);
            Assert.Contains("Instructions", uiHtml);
            Assert.Contains("Code Mode", uiHtml);
            Assert.Contains("Connect an agent", uiHtml);
            Assert.Contains("data-theme=\"keyless\"", uiHtml);
            Assert.DoesNotContain("id=\"bgc\"", uiHtml);
            Assert.DoesNotContain("wmshine", uiHtml);
            Assert.DoesNotContain("Liquid glass", uiHtml);
            Assert.DoesNotContain("\u26a0", uiHtml);
            Assert.DoesNotContain("\U0001f310", uiHtml);
            Assert.DoesNotContain("\u2728", uiHtml);

            var projDir = Path.Combine(app.HomeDir, "http-proj");
            var cr = await Http.PostAsync(uiBase + "/api/projects/create", new StringContent(Js.Stringify(new JsonObject
            {
                ["name"] = "WebProj",
                ["root"] = projDir,
                ["codeMode"] = "hybrid",
                ["switchTo"] = true,
            }), Js.Utf8, "application/json"));
            Assert.Equal(200, (int)cr.StatusCode);

            var projsJson = JsonNode.Parse(await Http.GetStringAsync(uiBase + "/api/projects"))!;
            Assert.Single((JsonArray)projsJson["projects"]!);

            var insPost = await Http.PostAsync(uiBase + "/api/instructions", new StringContent(Js.Stringify(new JsonObject
            {
                ["globalText"] = "HTTP_GLOBAL_RULE",
                ["projectText"] = "HTTP_PROJ_RULE",
                ["readClaudeMd"] = false,
            }), Js.Utf8, "application/json"));
            Assert.Equal(200, (int)insPost.StatusCode);

            var insGet = JsonNode.Parse(await Http.GetStringAsync(uiBase + "/api/instructions"))!;
            Assert.Equal("HTTP_GLOBAL_RULE", Js.Str(insGet["globalText"]));
            Assert.Equal("HTTP_PROJ_RULE", Js.Str(insGet["projectText"]));
            Assert.False(Js.Truthy(insGet["readClaudeMd"]));
            Assert.True(Js.Truthy(insGet["hasGlobal"]));
            Assert.True(Js.Truthy(insGet["hasProject"]));
            Assert.False(string.IsNullOrEmpty(Js.Str(insGet["projectId"])));
        }
        finally
        {
            await server.StopAsync();
        }
    }

    [Fact]
    public async Task Instructions_meta_light_syntax_and_ru_dict()
    {
        using var app = new TestApp("--auto");
        await App.Loop.InvokeAsync(async () =>
        {
            var metaEmpty = app.InstructionsPayload();
            Assert.False(Js.Truthy(metaEmpty["hasGlobal"]));
            Assert.False(Js.Truthy(metaEmpty["hasProject"]));
            Assert.NotNull(metaEmpty["rulesCount"]);
            Assert.Equal(0, (int)Js.Num(metaEmpty["rulesCount"]));
            Assert.Equal("", Js.Str(metaEmpty["projectId"]));

            app.WriteGlobalInstructionsRaw("GLOBAL_TEST");
            Directory.CreateDirectory(Path.Combine(app.ROOT, ".keyless", "rules"));
            await File.WriteAllTextAsync(Path.Combine(app.ROOT, ".keyless", "rules", "r1.md"), "R1", Js.Utf8);
            await File.WriteAllTextAsync(Path.Combine(app.ROOT, ".keyless", "rules", "r2.md"), "R2", Js.Utf8);

            var meta = app.InstructionsPayload();
            Assert.True(Js.Truthy(meta["hasGlobal"]));
            Assert.Equal(2, (int)Js.NumOr(meta["rulesCount"], 0));
        });

        try
        {
            KeylessHarness.Desktop.UiKit.ApplyTheme("light", "", false, null);
            Assert.True(KeylessHarness.Desktop.UiKit.IsLightTheme);
            var kwLight = ((Avalonia.Media.SolidColorBrush)KeylessHarness.Desktop.Syntax.Keyword).Color;
            var inlineLight = ((Avalonia.Media.SolidColorBrush)KeylessHarness.Desktop.Syntax.InlineCode).Color;
            Assert.Equal(Avalonia.Media.Color.Parse("#CF222E"), kwLight);
            Assert.Equal(Avalonia.Media.Color.Parse("#7C4A03"), inlineLight);

            KeylessHarness.Desktop.UiKit.ApplyTheme("keyless", "", false, null);
            Assert.False(KeylessHarness.Desktop.UiKit.IsLightTheme);
            var kwDark = ((Avalonia.Media.SolidColorBrush)KeylessHarness.Desktop.Syntax.Keyword).Color;
            Assert.Equal(Avalonia.Media.Color.Parse("#FF7B72"), kwDark);
        }
        finally
        {
            KeylessHarness.Desktop.UiKit.ApplyTheme("keyless", "", false, null);
        }

        var langWas = Loc.Lang;
        Loc.Lang = "ru"; // in English the web dictionary is empty
        string ruJson;
        try { ruJson = Loc.Json; } finally { Loc.Lang = langWas; }
        var ru = JsonNode.Parse(ruJson) as JsonObject;
        Assert.NotNull(ru);
        foreach (var k in new[] { "Pure Monochrome", "Agent · live — Keyless Harness", "Searching tools", "Desktop UI automation", "Dismiss", "{0} rules", "Delete the skill /{0}?" })
            Assert.True(ru.ContainsKey(k), $"Missing key in ru.json: {k}");
        Assert.Contains("switched_project", App.AGENT_PROMPT);
    }

    [Fact]
    public void FindBin_honors_pathext_and_FindPython_skips_broken_stub()
    {
        var tmp = Directory.CreateTempSubdirectory("kh-bin-");
        try
        {
            var dir1 = Path.Combine(tmp.FullName, "dir1");
            var dir2 = Path.Combine(tmp.FullName, "dir2");
            Directory.CreateDirectory(dir1);
            Directory.CreateDirectory(dir2);

            if (OperatingSystem.IsWindows())
            {
                // Extensionless Unix shim in dir1 must be ignored on Windows; .exe in dir1 wins over .cmd in dir1
                File.WriteAllText(Path.Combine(dir1, "onlyunix"), "#!/bin/sh\n");
                File.WriteAllText(Path.Combine(dir1, "tool"), "#!/bin/sh\n");
                File.WriteAllText(Path.Combine(dir1, "tool.cmd"), "@echo off\r\n");
                File.WriteAllText(Path.Combine(dir1, "tool.exe"), "");

                var fakePath = $"\"{dir1}\";{dir2}";
                Assert.Equal(Path.Combine(dir1, "tool.exe"), App.FindBin("tool", fakePath, ".COM;.EXE;.BAT;.CMD"), ignoreCase: true);
                Assert.Equal(Path.Combine(dir1, "tool.cmd"), App.FindBin("tool", fakePath, ".CMD;.EXE"), ignoreCase: true);
                Assert.Equal(Path.Combine(dir1, "tool.exe"), App.FindBin("tool.exe", fakePath, ".COM;.EXE"), ignoreCase: true);
                Assert.Null(App.FindBin("onlyunix", fakePath, ".COM;.EXE"));

                // Broken 0-byte python.exe stub (like unbacked WindowsApps alias) in dir1 must be skipped in favor of real Python
                File.WriteAllText(Path.Combine(dir1, "python.exe"), "");
                var realPy = App.FindPython();
                Assert.NotNull(realPy);
                var combinedPath = $"{dir1};{Environment.GetEnvironmentVariable("PATH")}";
                var resolved = App.FindPython(combinedPath, Environment.GetEnvironmentVariable("PATHEXT"));
                Assert.NotNull(resolved);
                Assert.NotEqual(Path.Combine(dir1, "python.exe"), resolved.Value.bin);
            }
            else
            {
                File.WriteAllText(Path.Combine(dir1, "tool"), "#!/bin/sh\n");
                Assert.Equal(Path.Combine(dir1, "tool"), App.FindBin("tool", dir1));
            }
        }
        finally
        {
            try { tmp.Delete(true); } catch { }
        }
    }
}
