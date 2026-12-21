using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness;

public sealed class Tool
{
    public string Name, Description, Platform;
    public bool Quiet, NoThought, NoReminder;
    public JsonObject InputSchema;
    public Func<JsonObject, ToolCtx, Task<ToolResult>> Handler;
}

public partial class App
{
    public List<Tool> TOOLS = new();
    public Dictionary<string, Tool> TOOL_MAP = new();

    /// <summary>Tool names, descriptions and schemas come from Resources/tools.json; the handlers are here.</summary>
    void BuildTools()
    {
        var spec = JsonNode.Parse(Embedded.Text("tools.json"))!;
        var note = spec["step_note"] ?? spec["thought"]!;
        var handlers = new Dictionary<string, Func<JsonObject, ToolCtx, Task<ToolResult>>>
        {
            ["wait_for_user_message"] = (a, c) => ToolWait(a, c, false),
            ["send_message"] = ToolSendMessage,
            ["log_thought"] = ToolThought,
            ["run_command"] = ToolRunCommand,
            ["job_status"] = ToolJobStatus,
            ["job_kill"] = ToolJobKill,
            ["read_file"] = ToolReadFile,
            ["write_file"] = ToolWriteFile,
            ["edit_file"] = ToolEditFile,
            ["list_dir"] = ToolListDir,
            ["search_files"] = ToolSearchFiles,
            ["memory_read"] = ToolMemoryRead,
            ["memory_add"] = ToolMemoryAdd,
            ["memory_forget"] = ToolMemoryForget,
            ["multi_edit"] = ToolMultiEdit,
            ["move_path"] = ToolMovePath,
            ["delete_path"] = ToolDeletePath,
            ["ask_user"] = ToolAskUser,
            ["log_search"] = ToolLogSearch,
            ["fetch_url"] = ToolFetchUrl,
            ["http_request"] = ToolHttpRequest,
            ["web_search"] = ToolWebSearch,
            ["read_file_base64"] = ToolReadFileBase64,
            ["write_file_base64"] = ToolWriteFileBase64,
            ["make_zip"] = ToolMakeZip,
            ["extract_zip"] = ToolExtractZip,
            ["download_file"] = ToolDownloadFile,
            ["share_file"] = ToolShareFile,
            ["show_html"] = ToolShowHtml,
            ["use_skill"] = ToolUseSkill,
            ["find_files"] = ToolFindFiles,
            ["set_model"] = (a, c) => Task.FromResult(new ToolResult(HandleMcpSetModel(Js.Str(a["model"])))),
            ["get_instructions"] = (a, c) => Task.FromResult(new ToolResult(Instructions())),
            ["system_info"] = ToolSystemInfo,
            ["system_stats"] = ToolSystemStats,
            ["team_status"] = ToolTeamStatus,
            ["team_message"] = ToolTeamMessage,
            ["team_board"] = ToolTeamBoard,
            ["claim_files"] = ToolClaimFiles,
            ["search_tools"] = ToolSearchTools,
            ["execute_code"] = ToolExecuteCode,
            ["list_changes"] = ToolListChanges,
            ["undo_change"] = ToolUndoChange,
            ["view_image"] = ToolViewImage,
            ["get_git_status"] = ToolGetGitStatus,
            ["list_themes"] = ToolListThemes,
            ["manage_theme"] = ToolManageTheme,
        };
        foreach (var kv in OsHandlers()) handlers[kv.Key] = kv.Value;
        TOOLS = new List<Tool>();
        foreach (var t in spec["tools"]!.AsArray())
        {
            var platform = Js.StrOrNull(t["platform"]);
            if (platform != null && platform != Platform) continue;
            var name = Js.Str(t["name"]);
            var tool = new Tool
            {
                Name = name, Platform = platform,
                Quiet = Js.Truthy(t["quiet"]), NoThought = Js.Truthy(t["noThought"]), NoReminder = Js.Truthy(t["noReminder"]),
                Description = Js.Str(t["description"]), // short and factual: the platform resends tool descriptions with every request
                InputSchema = (JsonObject)t["inputSchema"]!.DeepClone(),
                Handler = handlers.TryGetValue(name, out var h) ? h : (_, _) => Task.FromResult(new ToolResult($"Not implemented: {name}", true)),
            };
            if (!tool.NoThought)
            {
                tool.InputSchema["properties"] ??= new JsonObject();
                tool.InputSchema["properties"]!["step_note"] = note.DeepClone();
            }
            TOOLS.Add(tool);
        }
        TOOL_MAP = TOOLS.ToDictionary(t => t.Name);
    }

    // ─────────────────────────── Rate limiter (MCP client limits) ───────────────────────────
    // Hosted agent platforms often count MCP calls like API requests, e.g. 180/min and 20 per 10 s for search/query tools.
    // Going over it ends in a 500 / "Max retries reached" on the platform's side. The agent waits for every reply before the
    // next call, so slowing OUR replies down keeps it under the limit. Margins are deliberate.
    const int RATE_SHORT_MS = 10_000, RATE_LONG_MS = 60_000, RATE_MAX_DELAY_MS = 15_000;
    static readonly int RATE_SHORT_MAX = (int)Js.NumOr(EnvNum("KEYLESS_RATE_10S"), 15);  // typical platform limit: 20 per 10 s
    static readonly int RATE_LONG_MAX = (int)Js.NumOr(EnvNum("KEYLESS_RATE_60S"), 150);  // typical platform limit: 180 per 60 s
    // per agent: each agent's connection has its own budget
    List<long> callTimes => Cur.CallTimes;
    long rateNoted { get => Cur.RateNoted; set => Cur.RateNoted = value; }

    public static async Task AbortableSleep(int ms, CancellationToken signal)
    {
        if (signal.IsCancellationRequested || ms <= 0) return;
        try { await Task.Delay(ms, signal); } catch (TaskCanceledException) { }
    }

    /// <summary>0 when the call may go now, otherwise how many ms are left until a slot frees up.</summary>
    long RateWaitMs(long now)
    {
        while (callTimes.Count > 0 && now - callTimes[0] >= RATE_LONG_MS) callTimes.RemoveAt(0);
        long wait = 0;
        if (callTimes.Count >= RATE_LONG_MAX) wait = callTimes[0] + RATE_LONG_MS - now;
        var recent = callTimes.Where(t => now - t < RATE_SHORT_MS).ToList();
        if (recent.Count >= RATE_SHORT_MAX) wait = Math.Max(wait, recent[0] + RATE_SHORT_MS - now);
        return Math.Max(0, wait);
    }

    /// <summary>true — the call may proceed; false — the budget is exhausted and the call must be rejected softly.</summary>
    async Task<bool> TakeRateSlot(CancellationToken signal)
    {
        var started = Js.Now();
        while (true)
        {
            var now = Js.Now();
            var wait = RateWaitMs(now);
            if (wait <= 0) { callTimes.Add(now); return true; }
            if (now - started + wait > RATE_MAX_DELAY_MS || signal.IsCancellationRequested) return false;
            if (now - rateNoted > 30_000)
            {
                rateNoted = now;
                Sys("warn", $"Too many calls from the agent — slowing down replies to stay under the MCP rate limit ({RATE_SHORT_MAX}/10 s, {RATE_LONG_MAX}/min)");
            }
            await AbortableSleep((int)wait + 25, signal);
        }
    }

    // ─────────────────────────── MCP (Streamable HTTP, JSON responses) ───────────────────────────
    const long REBRIEF_IDLE_MS = 10 * 60_000;

    string CodeModePromptNote() => EffectiveCodeMode switch
    {
        "strict" => "\n\n## Code Mode (strict)\nOnly `search_tools` and `execute_code` are exposed directly. Use `search_tools(query, category, detail)` to discover tools, and `execute_code(code, timeout_sec)` to run synchronous Python snippets calling `keyless.<tool>(...)`. Combine multi-step file reads, filtering, and loops into one `execute_code` script so only the final result enters context.",
        "hybrid" => "\n\n## Code Mode (hybrid)\nChat tools (`wait_for_user_message`, `send_message`, `ask_user`, `get_instructions`) are exposed alongside `search_tools` and `execute_code`. Discover all other PC/file/terminal/desktop tools via `search_tools(query, category, detail)` and invoke them synchronously as `keyless.<tool>(...)` inside `execute_code(code, timeout_sec)`.",
        _ => "",
    };

    /// <summary>The usage guide plus workspace, global/project instructions, team roles and current chat context (get_instructions).</summary>
    string Instructions()
    {
        var sb = new System.Text.StringBuilder(AGENT_PROMPT);
        sb.Append(CodeModePromptNote());
        sb.Append("\n\n## Active workspace\n");
        if (ActiveProject != null) sb.Append($"Project: {ActiveProject.Name}\nRoot: {ROOT}");
        else sb.Append($"Project: No Project\nWorkspace root: {ROOT}");
        var gi = BuildGlobalInstructionsBlock();
        if (gi.Length > 0) sb.Append("\n\n## Global instructions\n").Append(gi);
        var pi = BuildProjectInstructionsBlock();
        if (pi.Length > 0) sb.Append("\n\n## Project instructions\n").Append(pi);
        if (TeamMode) sb.Append("\n\n## Your team\n").Append(TeamBrief());
        sb.Append("\n\n## Current keyless chat (data, JSON; chat_title is a label, not a message)\n").Append(AgentContext());
        return sb.ToString();
    }

    /// <summary>The first result of a session: a status line, no instructions.</summary>
    string ConnectedNotice() =>
        $"[keyless] Connected to the user's PC. Current chat title (a label, not a message): \"{AgentChatTitle(ChatCur()?.Title, 60)}\". " +
        "Usage guide and chat context: get_instructions." + QueuedNote() +
        (TeamMode ? " " + TeamLine().TrimEnd() : "") + "\n\n" + HandoffNotice(); // P-28: state kept from before a reconnect

    /// <summary>Status, not an instruction: how many window messages wait for this agent (P-1: the first call of any tool
    /// tells the agent there is something to pick up with wait_for_user_message).</summary>
    string QueuedNote()
    {
        var n = inbox.Count(m => !m.Reset);
        return n == 0 ? "" : $" Waiting in the keyless window: {n} message{(n == 1 ? "" : "s")} (wait_for_user_message).";
    }

    static JsonObject TextResult(string text, bool isError) => new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = isError };

    public async Task<JsonObject> CallTool(string name, JsonNode rawInput, ToolCtx ctx)
    {
        if (name == null || !TOOL_MAP.TryGetValue(name, out var tool)) return TextResult($"Unknown tool: {name}", true);
        if ((name is "search_tools" or "execute_code") && EffectiveCodeMode == "off")
            return TextResult($"Tool '{name}' requires Code Mode to be enabled in Settings (--code-mode hybrid|strict).", true);
        if (!await TakeRateSlot(ctx.Signal))
        {
            if (ctx.Signal.IsCancellationRequested) return TextResult("aborted", false);
            var secs = Math.Max(5, (int)Math.Ceiling(RateWaitMs(Js.Now()) / 1000.0));
            // A soft answer instead of a hard error: the agent knows exactly what to do and nothing is executed.
            var text = (name == "wait_for_user_message" ? NO_MESSAGES + ": " : "") +
                $"RATE LIMIT: too many calls in a short time ({RATE_SHORT_MAX} per 10 s, {RATE_LONG_MAX} per minute on this connection). " +
                $"This call was not executed; a slot frees up in about {secs} s.";
            Sys("warn", $"Rate limit: rejected \"{name}\" softly, the agent was told to wait {secs} s");
            return TextResult(text, false);
        }
        TouchSession();
        var needBrief = session.Active && !session.Briefed;
        if (needBrief) { session.Briefed = true; session.BriefedAt = Js.Now(); session.TeamNews = false; }
        // One short status line instead of the whole guide: instructions travel in `initialize` and get_instructions,
        // tool results carry data only.
        var BRIEF = needBrief ? ConnectedNotice() : "";
        if (session.Active && !string.IsNullOrEmpty(session.LeadNote))
        {
            BRIEF += "[keyless] " + session.LeadNote + "\n\n";
            session.LeadNote = null;
            session.TeamNews = false;
        }
        if (!needBrief && session.TeamNews && session.Active)
        {
            session.TeamNews = false;
            if (TeamMode) BRIEF = "[keyless] The team changed. " + TeamLine().TrimEnd() + "\n\n";
        }
        if (stopRequested)
        {
            if (name == "wait_for_user_message" || name == "send_message") { stopRequested = false; ScheduleState(); } // it stopped: it reports or listens
            else if (!NEUTRAL_TOOLS.Contains(name)) return TextResult(BRIEF + "This call was NOT executed." + STOP_TEXT, false);
        }
        lastTool = name;
        NoteToolCall(name);
        NotePace(name); // P-28: real work makes the next adaptive wait short again
        var input = rawInput is JsonObject ro ? (JsonObject)ro.DeepClone() : new JsonObject();
        // "step_note" is the schema field; "thought" is still accepted from agents set up with older versions
        var noteNode = Js.IsString(input["step_note"]) ? input["step_note"] : input["thought"];
        var thought = Js.IsString(noteNode) ? noteNode!.GetValue<string>().Trim() : "";
        input.Remove("step_note"); input.Remove("thought");
        if (thought.Length > 0) Emit("thought", new JsonObject { ["text"] = thought, ["tool"] = name });
        if (name != "wait_for_user_message") SetAgentState("working");
        if (!tool.Quiet) Emit("tool", new JsonObject { ["name"] = name, ["summary"] = SummarizeArgs(input) });
        var tel = BeginToolTelemetry(name, input);
        try
        {
            var r = await tool.Handler(input, ctx);
            if (!NEUTRAL_TOOLS.Contains(name)) lastWork = Js.Now();
            var finalText = BRIEF + r.Text + AfterCall(name);
            EndToolTelemetry(tel, finalText, r.IsError);
            var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = finalText });
            if (r.Image is { } img) content.Add(new JsonObject { ["type"] = "image", ["data"] = img.data, ["mimeType"] = img.mimeType });
            return new JsonObject { ["content"] = content, ["isError"] = r.IsError };
        }
        catch (Exception e)
        {
            var errText = $"{BRIEF}Error: {e.Message}{AfterCall(name)}";
            EndToolTelemetry(tel, errText, true);
            Emit("error", new JsonObject { ["text"] = $"{name}: {e.Message}" });
            return TextResult(errText, true);
        }
    }

    static JsonObject RpcError(JsonNode id, int code, string message) => new() { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    /// <summary>P-26: builds a standard MCP JSON-RPC notifications/progress frame.</summary>
    public static JsonObject BuildProgressNotification(JsonNode token, double progress, double? total, string message)
    {
        var pr = new JsonObject
        {
            ["progressToken"] = token?.DeepClone(),
            ["progress"] = progress,
        };
        if (total.HasValue) pr["total"] = total.Value;
        if (!string.IsNullOrEmpty(message)) pr["message"] = message;
        return new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/progress", ["params"] = pr };
    }

    public async Task<JsonObject> HandleRpc(JsonNode msgNode, ToolCtx ctx)
    {
        if (msgNode is not JsonObject msg) return RpcError(null, -32600, "Invalid Request");
        var id = msg["id"];
        var method = Js.StrOrNull(msg["method"]);
        var p = msg["params"] as JsonObject;
        var isNotification = id is null;
        if (string.IsNullOrEmpty(method)) return null; // this is a client response — ignore it
        try
        {
            JsonNode result;
            switch (method)
            {
                case "initialize":
                    {
                        var requested = Js.StrOrNull(p?["protocolVersion"]);
                        clientName = Js.Str(Js.Path(p, "clientInfo", "name"), "MCP client");
                        if (clientName.Length == 0) clientName = "MCP client";
                        // Many platforms open a new MCP session for every call. The long brief comes again only after a real pause
                        // (most likely a new conversation on the agent's side), not on every reconnect.
                        if (Cur.IdleMs > REBRIEF_IDLE_MS || session.BriefedAt == 0) session.Briefed = false;
                        var ver = Js.Str(Js.Path(p, "clientInfo", "version"));
                        Sys("success", $"{clientName}{(ver.Length > 0 ? " " + ver : "")} connected{(TeamMode ? $" as agent \"{Cur.Name}\"" : "")}");
                        result = new JsonObject
                        {
                            ["protocolVersion"] = requested != null && SupportedProtocols.Contains(requested) ? requested : SupportedProtocols[0],
                            ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = true }, ["prompts"] = new JsonObject { ["listChanged"] = false } },
                            ["serverInfo"] = new JsonObject { ["name"] = "keyless", ["title"] = "keyless — PC access", ["version"] = Version },
                            ["instructions"] = AGENT_PROMPT + CodeModePromptNote(),
                        };
                        ScheduleState();
                        break;
                    }
                case "ping": result = new JsonObject(); break;
                case "tools/list":
                    result = new JsonObject { ["tools"] = Js.Arr(VisibleMcpTools().Select(t => (JsonNode)new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["inputSchema"] = t.InputSchema.DeepClone() })) };
                    RecordToolsListIo(result);
                    break;
                case "tools/call":
                    if (ctx != null && ctx.ProgressToken == null && p?["_meta"] is JsonObject meta && meta["progressToken"] is not null)
                        ctx.ProgressToken = meta["progressToken"]!.DeepClone();
                    result = await CallTool(Js.StrOrNull(p?["name"]), p?["arguments"], ctx);
                    break;
                case "resources/list": result = new JsonObject { ["resources"] = new JsonArray() }; break;
                case "resources/templates/list": result = new JsonObject { ["resourceTemplates"] = new JsonArray() }; break;
                // One prompt only, which the person picks by hand in their client (/listen): it starts the listening loop.
                // The usage guide itself still travels only in `initialize` and get_instructions, never as a "user" message.
                case "prompts/list": result = new JsonObject { ["prompts"] = new JsonArray { ListenPromptInfo() } }; break;
                case "prompts/get":
                    if (Js.StrOrNull(p?["name"]) != LISTEN_PROMPT) return isNotification ? null : RpcError(id, -32602, "Unknown prompt");
                    result = ListenPrompt();
                    break;
                default:
                    if (isNotification) return null;
                    return RpcError(id, -32601, $"Method not found: {method}");
            }
            return isNotification ? null : new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result };
        }
        catch (Exception e)
        {
            return isNotification ? null : RpcError(id, -32603, e.Message);
        }
    }

    public const string LISTEN_PROMPT = "listen";

    static JsonObject ListenPromptInfo() => new()
    {
        ["name"] = LISTEN_PROMPT,
        ["title"] = "Listen to the keyless window",
        ["description"] = "Connect to keyless and wait for messages from the keyless window until /stop.",
    };

    /// <summary>The text of /listen: what the person would otherwise type by hand. Only a request to start the loop;
    /// the rules of the loop stay in the guide from `initialize`.</summary>
    static JsonObject ListenPrompt() => new()
    {
        ["description"] = "Listen to the keyless window",
        ["messages"] = new JsonArray
        {
            new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonObject { ["type"] = "text", ["text"] = "Connect to keyless and listen to me: call wait_for_user_message now (with Code Mode strict: keyless.wait_for_user_message() inside execute_code) and keep listening as the keyless guide says, until I write /stop." },
            },
        },
    };
}
