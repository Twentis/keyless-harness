using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── Code Mode (adapted from PC Bridge) ───────────────────────────
    public string codeMode = "off"; // "off" | "hybrid" | "strict"
    const int CM_DEFAULT_TIMEOUT = 60, CM_MAX_TIMEOUT = 300, CM_MAX_CALLS = 200, CM_MAX_CHARS = 20_000;

    static readonly HashSet<string> CM_HYBRID_DIRECT = new()
    {
        "wait_for_user_message", "send_message", "ask_user", "get_instructions", "search_tools", "execute_code",
    };
    static readonly HashSet<string> CM_STRICT_DIRECT = new() { "search_tools", "execute_code" };
    static readonly HashSet<string> CM_READ_ONLY = new()
    {
        "system_info", "system_stats", "list_themes", "list_dir", "find_files", "search_files", "read_file", "job_status",
        "memory_read", "team_status", "get_instructions", "use_skill", "fetch_url",
        "list_changes", "get_git_status", "view_image",
        "win_processes", "win_apps", "mac_open", "linux_processes", "linux_packages",
    };

    public IEnumerable<Tool> VisibleMcpTools() => EffectiveCodeMode switch
    {
        "strict" => TOOLS.Where(t => CM_STRICT_DIRECT.Contains(t.Name)),
        "hybrid" => TOOLS.Where(t => CM_HYBRID_DIRECT.Contains(t.Name)),
        _ => TOOLS.Where(t => t.Name != "search_tools" && t.Name != "execute_code"),
    };

    static string ClassifyTool(string name)
    {
        if (name is "read_file" or "write_file" or "edit_file" or "multi_edit" or "list_dir" or "find_files" or "search_files" or "move_path" or "delete_path" or "list_changes" or "undo_change" or "view_image") return "files";
        if (name is "get_git_status") return "git";
        if (name is "run_command" or "job_status" or "job_kill") return "terminal";
        if (name is "fetch_url" or "http_request" or "download_file" or "log_search") return "web";
        if (name.StartsWith("win_") || name.StartsWith("mac_") || name.StartsWith("linux_") || name == "agent_desktop") return "desktop";
        if (name.StartsWith("memory_")) return "memory";
        if (name.StartsWith("team_") || name == "claim_files") return "team";
        if (name is "wait_for_user_message" or "send_message" or "ask_user" or "log_thought" or "share_file" or "show_html" or "get_instructions") return "chat";
        if (name == "use_skill") return "skills";
        return "system";
    }

    static string ToolSignature(Tool t)
    {
        var props = t.InputSchema?["properties"] as JsonObject;
        var req = ((t.InputSchema?["required"] as JsonArray) ?? new JsonArray()).Select(x => Js.Str(x)).ToHashSet();
        if (props == null || props.Count == 0) return $"keyless.{t.Name}()";
        var parts = new List<string>();
        foreach (var kv in props)
        {
            if (kv.Key == "step_note") continue;
            var tp = Js.Str(kv.Value?["type"], "any");
            parts.Add(req.Contains(kv.Key) ? $"{kv.Key}: {tp}" : $"{kv.Key}?: {tp}");
        }
        return $"keyless.{t.Name}({string.Join(", ", parts)})";
    }

    Task<ToolResult> ToolSearchTools(JsonObject a, ToolCtx _)
    {
        var query = Arg(a, "query", "").Trim().ToLowerInvariant();
        var cat = Arg(a, "category", "").Trim().ToLowerInvariant();
        var detail = Arg(a, "detail", "summary").Trim().ToLowerInvariant();
        var tokens = query.Split(new[] { ' ', ',', '\t' }, StringSplitOptions.RemoveEmptyEntries);

        var catalog = TOOLS.Where(t => t.Name != "search_tools" && t.Name != "execute_code").ToList();
        var categories = catalog.Select(t => ClassifyTool(t.Name)).Distinct().OrderBy(x => x).ToList();
        var matched = new JsonArray();

        foreach (var t in catalog)
        {
            var c = ClassifyTool(t.Name);
            if (cat.Length > 0 && c != cat) continue;
            if (tokens.Length > 0)
            {
                var propsText = t.InputSchema?["properties"] is JsonObject po ? string.Join(" ", po.Select(kv => kv.Key)) : "";
                var hay = $"{t.Name} {c} {t.Description} {propsText}".ToLowerInvariant();
                if (!tokens.All(tok => hay.Contains(tok))) continue;
            }
            var item = new JsonObject
            {
                ["name"] = t.Name,
                ["signature"] = ToolSignature(t),
                ["category"] = c,
                ["read_only"] = CM_READ_ONLY.Contains(t.Name),
            };
            if (detail == "full")
            {
                item["doc"] = t.Description;
                item["inputSchema"] = t.InputSchema?.DeepClone();
            }
            else
            {
                item["summary"] = Js.Slice(t.Description, 0, 140);
            }
            matched.Add(item);
        }

        var res = new JsonObject
        {
            ["code_mode"] = EffectiveCodeMode,
            ["total_tools"] = catalog.Count,
            ["matched"] = matched.Count,
            ["categories"] = Js.StrArr(categories),
            ["tools"] = matched,
        };
        return Task.FromResult(new ToolResult(Js.Stringify(res, true)));
    }

    static readonly ConcurrentDictionary<string, bool> PYTHON3_CACHE = new(StringComparer.Ordinal);

    static void ApplySandboxEnv(ProcessStartInfo psi)
    {
        // Strip secrets/tokens from worker environment just like PC Bridge
        psi.Environment.Clear();
        foreach (var k in new[] { "SYSTEMROOT", "WINDIR", "TEMP", "TMP", "COMSPEC", "PATH", "HOME", "USERPROFILE" })
        {
            var val = Environment.GetEnvironmentVariable(k);
            if (!string.IsNullOrEmpty(val)) psi.Environment[k] = val;
        }
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
    }

    static bool IsPython3(string bin, string[] preArgs)
    {
        long ticks = 0;
        try { ticks = File.GetLastWriteTimeUtc(bin).Ticks; } catch { }
        var key = $"{bin}\0{ticks}\0{string.Join("\0", preArgs)}";
        if (PYTHON3_CACHE.ContainsKey(key)) return true;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = bin,
                WorkingDirectory = Path.GetTempPath(),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var arg in preArgs) psi.ArgumentList.Add(arg);
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("import sys; raise SystemExit(0 if sys.version_info[0] >= 3 else 1)");
            ApplySandboxEnv(psi);

            using var proc = Process.Start(psi);
            if (proc == null) return false;
            try { proc.StandardInput.Close(); } catch { }
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(3000))
            {
                try { proc.Kill(true); } catch { }
                return false;
            }
            Task.WaitAll(new Task[] { outTask, errTask }, 500);
            if (proc.ExitCode == 0)
            {
                PYTHON3_CACHE[key] = true;
                return true;
            }
        }
        catch { }
        return false;
    }

    internal static (string bin, string[] preArgs)? FindPython(string pathEnv = null, string pathExtEnv = null)
    {
        var candidates = OperatingSystem.IsWindows()
            ? new (string name, string[] preArgs)[] { ("python", Array.Empty<string>()), ("python3", Array.Empty<string>()), ("py", new[] { "-3" }) }
            : new (string name, string[] preArgs)[] { ("python3", Array.Empty<string>()), ("python", Array.Empty<string>()) };

        foreach (var (name, preArgs) in candidates)
        {
            foreach (var bin in FindBins(name, pathEnv, pathExtEnv))
            {
                if (IsPython3(bin, preArgs)) return (bin, preArgs);
            }
        }
        return null;
    }

    static readonly object _workerScriptLock = new();

    string EnsureWorkerScript()
    {
        var dir = !string.IsNullOrEmpty(CONFIG_DIR) ? Path.Combine(CONFIG_DIR, "bin") : Path.Combine(Path.GetTempPath(), "keyless-code-mode");
        var path = Path.Combine(dir, "code_worker.py");
        var src = Embedded.Text("code_worker.py") ?? throw new Exception("Embedded code_worker.py not found");
        lock (_workerScriptLock)
        {
            Directory.CreateDirectory(dir);
            if (!File.Exists(path) || File.ReadAllText(path, Encoding.UTF8) != src)
            {
                var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                File.WriteAllText(tmp, src, new UTF8Encoding(false));
                File.Move(tmp, path, overwrite: true);
            }
        }
        return path;
    }

    static JsonObject BuildToolInputFromRpc(Tool tool, JsonArray posArgs, JsonObject kwArgs)
    {
        var input = new JsonObject();
        var props = tool.InputSchema?["properties"] as JsonObject;
        if (posArgs != null && posArgs.Count > 0 && props != null)
        {
            var paramNames = props.Select(kv => kv.Key).Where(k => k != "step_note").ToList();
            for (int i = 0; i < posArgs.Count && i < paramNames.Count; i++)
                input[paramNames[i]] = posArgs[i]?.DeepClone();
        }
        if (kwArgs != null)
        {
            foreach (var kv in kwArgs)
                input[kv.Key] = kv.Value?.DeepClone();
        }
        return input;
    }

    static JsonNode ParseOrText(string raw)
    {
        var s = (raw ?? "").Trim();
        if (s.StartsWith("{") || s.StartsWith("["))
        {
            try { return JsonNode.Parse(s); } catch { }
        }
        return JsonValue.Create(raw ?? "");
    }

    async Task<ToolResult> ToolExecuteCode(JsonObject a, ToolCtx ctx)
    {
        var code = Need(a, "code");
        var timeoutSec = (int)Math.Clamp(Js.NumOr(a["timeout_sec"], CM_DEFAULT_TIMEOUT), 1, CM_MAX_TIMEOUT);
        var py = FindPython();
        if (py == null)
            return new ToolResult("Python 3 is required for Code Mode (`execute_code`), but was not found on PATH.", true);

        var workerPath = EnsureWorkerScript();
        var argv = py.Value.preArgs.Concat(new[] { "-I", "-X", "utf8", workerPath }).ToList();
        var psi = new ProcessStartInfo
        {
            FileName = py.Value.bin,
            WorkingDirectory = Path.GetTempPath(),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in argv) psi.ArgumentList.Add(arg);

        ApplySandboxEnv(psi);

        using var proc = Process.Start(psi) ?? throw new Exception("Failed to start Python sandbox worker");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.Signal);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutSec));
        using var reg = cts.Token.Register(() => { try { proc.Kill(true); } catch { } });

        var available = TOOLS.Where(t => t.Name != "search_tools" && t.Name != "execute_code").Select(t => t.Name).ToList();
        var reqLine = Js.Stringify(new JsonObject { ["code"] = code, ["tools"] = Js.StrArr(available) });
        var innerCtx = new ToolCtx { Signal = cts.Token, SuppressFileEvents = ctx.SuppressFileEvents };

        int calls = 0;
        var toolsUsed = new List<string>();
        var toolsUsedSet = new HashSet<string>();
        (string data, string mimeType)? lastImage = null;
        JsonObject doneMsg = null;

        try
        {
            try
            {
                await proc.StandardInput.WriteLineAsync(reqLine);
                await proc.StandardInput.FlushAsync();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                if (cts.IsCancellationRequested) throw new OperationCanceledException(cts.Token);
            }

            while (!cts.IsCancellationRequested)
            {
                var line = await proc.StandardOutput.ReadLineAsync(cts.Token);
                if (line == null) break;
                if (line.Length == 0) continue;
                JsonObject msg;
                try { msg = JsonNode.Parse(line) as JsonObject; }
                catch { continue; }
                if (msg == null) continue;

                var type = Js.Str(msg["type"]);
                if (type == "done") { doneMsg = msg; break; }
                if (type != "call") continue;

                var toolName = Js.Str(msg["name"]);
                JsonObject reply;
                if (calls >= CM_MAX_CALLS)
                {
                    reply = new JsonObject { ["ok"] = false, ["error"] = $"Maximum tool calls ({CM_MAX_CALLS}) exceeded in one execute_code snippet" };
                }
                else if (toolName is "execute_code" or "search_tools")
                {
                    reply = new JsonObject { ["ok"] = false, ["error"] = $"Tool '{toolName}' cannot be called from inside execute_code" };
                }
                else if (!TOOL_MAP.TryGetValue(toolName, out var tool))
                {
                    reply = new JsonObject { ["ok"] = false, ["error"] = $"Unknown tool: {toolName}" };
                }
                else
                {
                    calls++;
                    if (toolsUsedSet.Add(toolName)) toolsUsed.Add(toolName);
                    var toolInput = BuildToolInputFromRpc(tool, msg["args"] as JsonArray, msg["kwargs"] as JsonObject);
                    try
                    {
                        if (!tool.Quiet) Emit("tool", new JsonObject { ["name"] = toolName, ["input"] = toolInput.DeepClone() });
                        NoteToolCall(toolName); // B12: only the snippet's real calls show that the last messages reached the agent
                        var tr = await tool.Handler(toolInput, innerCtx);
                        if (tr.Image != null) lastImage = tr.Image;
                        reply = tr.IsError
                            ? new JsonObject { ["ok"] = false, ["error"] = tr.Text }
                            : new JsonObject { ["ok"] = true, ["result"] = ParseOrText(tr.Text) };
                    }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        reply = new JsonObject { ["ok"] = false, ["error"] = ex.Message };
                    }
                }
                if (cts.IsCancellationRequested) throw new OperationCanceledException(cts.Token);
                try
                {
                    await proc.StandardInput.WriteLineAsync(Js.Stringify(reply));
                    await proc.StandardInput.FlushAsync();
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    if (cts.IsCancellationRequested) throw new OperationCanceledException(cts.Token);
                    break;
                }
            }
            if (doneMsg == null && cts.IsCancellationRequested)
                throw new OperationCanceledException(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(true); } catch { }
            var err = new JsonObject
            {
                ["ok"] = false,
                ["error"] = ctx.Signal.IsCancellationRequested ? "Aborted" : $"Timeout after {timeoutSec}s",
                ["calls"] = calls,
                ["tools_used"] = Js.StrArr(toolsUsed),
            };
            return new ToolResult(Js.Stringify(err, true), true);
        }

        try { proc.StandardInput.Close(); } catch { }
        var stderr = "";
        try { stderr = (await proc.StandardError.ReadToEndAsync()).Trim(); } catch { }

        if (doneMsg == null)
        {
            var err = new JsonObject
            {
                ["ok"] = false,
                ["error"] = stderr.Length > 0 ? Js.Slice(stderr, 0, 2000) : "Sandbox worker exited unexpectedly",
                ["calls"] = calls,
                ["tools_used"] = Js.StrArr(toolsUsed),
            };
            return new ToolResult(Js.Stringify(err, true), true);
        }

        var ok = Js.Truthy(doneMsg["ok"]);
        var stdout = Js.Str(doneMsg["stdout"]);
        if (stdout.Length > CM_MAX_CHARS) stdout = stdout[..CM_MAX_CHARS] + "\n...[stdout truncated]";

        var outObj = new JsonObject
        {
            ["ok"] = ok,
            ["calls"] = calls,
            ["tools_used"] = Js.StrArr(toolsUsed),
        };
        if (ok)
        {
            var resNode = doneMsg["result"];
            var resStr = resNode is JsonValue ? Js.Str(resNode) : (resNode?.ToJsonString() ?? "");
            if (resStr.Length > CM_MAX_CHARS)
                outObj["result"] = resStr[..CM_MAX_CHARS] + "\n...[result truncated]";
            else
                outObj["result"] = resNode?.DeepClone();
        }
        else
        {
            outObj["error"] = Js.Str(doneMsg["error"], "Execution failed");
            var tb = Js.Str(doneMsg["traceback"]);
            if (tb.Length > 0) outObj["traceback"] = Js.Slice(tb, 0, 4000);
        }
        if (stdout.Length > 0) outObj["stdout"] = stdout;
        return new ToolResult(Js.Stringify(outObj, true), !ok) { Image = lastImage };
    }
}
