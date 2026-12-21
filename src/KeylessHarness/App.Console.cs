using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;
using static KeylessHarness.Terminal;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── Console: styling ───────────────────────────
    public static string Indent(string text, string prefix = "  ") => string.Join("\n", (text ?? "").Split('\n').Select(l => prefix + l));
    public static int W() => Math.Max(40, Math.Min(Columns - 4, 110));
    public static string Hhmm(long t) => DateTimeOffset.FromUnixTimeMilliseconds(t).ToLocalTime().ToString("HH:mm:ss");

    public static List<string> Wrap(string text, int width)
    {
        var res = new List<string>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            if (raw.Length <= width) { res.Add(raw); continue; }
            var cur = "";
            foreach (var word in Regex.Split(raw, @"(\s+)"))
            {
                if (word.Length == 0) continue;
                if ((cur + word).Length > width && cur.Trim().Length > 0) { res.Add(cur.TrimEnd()); cur = word.TrimStart(); }
                else cur += word;
                while (cur.Length > width) { res.Add(cur[..width]); cur = cur[width..]; }
            }
            res.Add(cur);
        }
        return res;
    }

    public static string Box(IEnumerable<string> linesIn, Func<string, string> color = null, string title = "")
    {
        color ??= violet;
        var lines = linesIn.ToList();
        var inner = Math.Max(Math.Max(lines.Count == 0 ? 0 : lines.Max(l => StripAnsi(l).Length), StripAnsi(title).Length + 2), 30);
        var top = title.Length > 0
            ? color("╭─ ") + title + color(" " + new string('─', Math.Max(0, inner - StripAnsi(title).Length - 1)) + "╮")
            : color("╭" + new string('─', inner + 2) + "╮");
        var body = lines.Select(l => color("│ ") + l + new string(' ', Math.Max(0, inner - StripAnsi(l).Length)) + color(" │"));
        return string.Join("\n", new[] { top }.Concat(body).Append(color("╰" + new string('─', inner + 2) + "╯")));
    }

    public static string Truncate(string s, int max = 30000)
    {
        s ??= "";
        if (s.Length <= max) return s;
        var head = (int)Math.Floor(max * 0.3);
        return s[..head] + $"\n\n… [truncated {s.Length - max} characters] …\n\n" + s[^(max - head)..];
    }

    public static string FmtSize(double n)
    {
        if (n < 1024) return $"{Js.NumStr(n)} B";
        if (n < 1024.0 * 1024) return $"{(n / 1024).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} KB";
        if (n < 1024.0 * 1024 * 1024) return $"{(n / (1024.0 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} MB";
        return $"{(n / (1024.0 * 1024 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} GB";
    }

    public static string SummarizeArgs(JsonObject input) => string.Join("  ", (input ?? new JsonObject()).Select(kv =>
    {
        var s = Js.IsString(kv.Value) ? kv.Value.GetValue<string>() : Js.Stringify(kv.Value);
        s = Regex.Replace(s, @"\s+", " ");
        if (s.Length > 80) s = s[..77] + "…";
        return $"{kv.Key}={s}";
    }));

    public void Out(string text = "") => Terminal.Out(text);

    static string S_(JsonNode n) => Js.Str(n);

    public void RenderConsole(JsonObject ev)
    {
        var t = gray(Hhmm((long)Js.Num(ev["at"])));
        switch (S_(ev["type"]))
        {
            case "user":
                {
                    var src = S_(ev["source"]) == "web" ? gray(" · from the web UI") : "";
                    var q = Js.Truthy(ev["queued"]) ? gray(" · queued — the agent is busy or not connected") : "";
                    Out($"\n{bold(teal("❯ You"))} {t}{src}{q}\n" + string.Join("\n", Wrap(S_(ev["text"]), W() - 2).Select(l => "  " + l)));
                    break;
                }
            case "agent":
                {
                    var w = W() - 2;
                    var head = violet("╭─ ") + bold(violet("✦ Agent")) + " " + t + " " + violet(new string('─', Math.Max(0, w - 20)));
                    var body = Wrap(S_(ev["text"]), w).Select(l => violet("│ ") + l);
                    Out(string.Join("\n", new[] { "", head }.Concat(body).Append(violet("╰" + new string('─', Math.Min(w, 40))))));
                    break;
                }
            case "thought":
                {
                    if (!showThoughts) return;
                    var text = S_(ev["text"]);
                    var lines = text.Length > 0 ? Wrap(text, W() - 6) : new List<string>();
                    var rows = new List<string>();
                    if (lines.Count > 0) rows.Add(pink("  💭 ") + italic(lilac(lines[0])) + (Js.Truthy(ev["tool"]) ? gray($"  → {S_(ev["tool"])}") : ""));
                    foreach (var l in lines.Skip(1)) rows.Add("     " + italic(lilac(l)));
                    if (ev["plan"] is JsonArray plan && plan.Count > 0)
                    {
                        var doneN = (int)Js.NumOr(ev["done"], 0);
                        for (int i = 0; i < plan.Count; i++)
                        {
                            var s = S_(plan[i]);
                            rows.Add("     " + (i < doneN ? green("☑ ") + gray(s) : i == doneN ? yellow("▸ ") + bold(s) : gray("☐ ") + s));
                        }
                    }
                    if (rows.Count > 0) Out(string.Join("\n", rows));
                    break;
                }
            case "tool":
                Out(gray("  ⋯ ") + cyan(S_(ev["name"])) + gray(Js.Truthy(ev["summary"]) ? "  " + S_(ev["summary"]) : ""));
                break;
            case "command":
                Out("\n" + orange("  ╭─ $ ") + bold(S_(ev["command"])) + gray($"   {S_(ev["cwd"])}"));
                break;
            case "output":
                Out(gray(Indent(Regex.Replace(S_(ev["chunk"]), @"\r?\n$", ""), orange("  │ "))));
                break;
            case "command_end":
                {
                    var ok = Js.Num(ev["exit"]) == 0 && !Js.Truthy(ev["killed"]);
                    Out(orange("  ╰─ ") + (ok ? green("✓ done") : red("✗ error")) + gray($" · exit code {S_(ev["exit"])}{(Js.Truthy(ev["killed"]) ? " · stopped on timeout" : "")} · {S_(ev["secs"])} s"));
                    break;
                }
            case "job":
                {
                    var st = S_(ev["status"]);
                    Out(orange($"  ⚙ background #{S_(ev["jid"])} ") + (st == "started" ? S_(ev["command"]) + gray($"   {S_(ev["cwd"])}") : st == "killed" ? yellow("stopped") : gray($"finished, exit code {S_(ev["exitCode"])}")));
                    break;
                }
            case "file":
                {
                    var read = S_(ev["action"]) == "read";
                    var icon = read ? blue("  📄 ") : green("  ✎ ");
                    var verb = read ? blue(S_(ev["verb"])) : green(S_(ev["verb"]));
                    Out($"{icon}{verb} {bold(S_(ev["path"]))}{(Js.Truthy(ev["info"]) ? gray("  " + S_(ev["info"])) : "")}");
                    break;
                }
            case "question":
                {
                    var opts = (ev["options"] as JsonArray)?.Select((o, i) => orange($"{i + 1}. ") + S_(o)) ?? Enumerable.Empty<string>();
                    Out("\n" + Box(Wrap(S_(ev["text"]), W() - 6).Concat(opts), orange, bold(orange("Agent question"))));
                    break;
                }
            case "search":
                {
                    var res = (ev["results"] as JsonArray) ?? new JsonArray();
                    Out(teal("  🔎 ") + bold(S_(ev["query"])) + string.Concat(res.Select(r =>
                    {
                        var title = S_(Js.Get(r, "title")); var url = S_(Js.Get(r, "url"));
                        return "\n" + gray("     · " + Js.Slice(title.Length > 0 ? title : url, 0, 70) + "  " + Js.Slice(url, 0, 60));
                    })));
                    break;
                }
            case "error":
                Out(red($"  ✗ {S_(ev["text"])}"));
                break;
            case "system":
                {
                    var (col, ic) = S_(ev["level"]) switch
                    {
                        "success" => (green, "✓"), "warn" => (yellow, "⚠"), "error" => (red, "✗"), "guard" => (orange, "🛡"), _ => (gray, "•"),
                    };
                    Out(col($"  {ic} {S_(ev["text"]).Replace("\n", "\n    ")}"));
                    break;
                }
            case "panel":
                Out("\n" + Box(((ev["lines"] as JsonArray) ?? new JsonArray()).Select(x => S_(x)), violet, bold(S_(ev["title"]))));
                break;
            case "approval":
                {
                    var det = S_(ev["details"]).Split('\n').Take(20).Select(l => gray(Js.Slice(l, 0, W() - 6))).ToList();
                    var lines = new List<string> { bold(S_(ev["title"])) };
                    if (det.Count > 0 && StripAnsi(det[0]).Length > 0) { lines.Add(""); lines.AddRange(det); }
                    lines.Add("");
                    lines.Add(green("y") + " allow · " + red("n") + " deny (you can add a reason) · " + yellow("a") + " allow everything");
                    if (pendingApprovals.Count > 1) lines.Add(gray($"confirmations in the queue: {pendingApprovals.Count}"));
                    Out("\n" + Box(lines, yellow, bold(yellow("⚠ The agent asks for permission"))));
                    break;
                }
            case "oauth_request":
                {
                    var lines = new List<string>
                    {
                        bold(Loc.T("MCP client sign-in request")), "",
                        $"{Loc.T("Client")}: {S_(ev["client"])}",
                        $"{Loc.T("Callback host")}: {S_(ev["redirectHost"])}",
                        $"{Loc.T("Agent")}: {S_(ev["agent"])}",
                        Loc.T("Approve only if you started this sign-in and trust this client."), "",
                        green("y") + " " + Loc.T("allow once") + " · " + red("n") + " " + Loc.T("deny"),
                    };
                    Out("\n" + Box(lines, yellow, bold(yellow("⚠ " + Loc.T("Confirm login in keyless")))));
                    break;
                }
            case "oauth_decision":
                Out(Js.Str(ev["result"]) == "approved" ? green("  ✓ " + Loc.T("MCP client connected")) : red("  ✗ " + Loc.T("MCP sign-in denied")));
                break;
            case "approval_done":
                {
                    if (Js.Truthy(ev["silent"])) return;
                    var via = S_(ev["source"]) == "web" ? gray(" (web UI)") : "";
                    var r = S_(ev["result"]);
                    if (r == "y") Out(green("  ✓ allowed") + via);
                    else if (r == "a") Out(green("  ✓ allowed; auto mode until the end of the session (/mode ask restores confirmations)") + via);
                    else if (r == "timeout") Out(red("  ⏱ the confirmation time ran out — action denied"));
                    else Out(red("  ✗ denied") + (Js.Truthy(ev["reason"]) ? gray($": {S_(ev["reason"])}") : "") + via);
                    break;
                }
            case "connect":
                {
                    var lines = Js.Truthy(ev["public"])
                        ? new List<string> { green(bold("The server is reachable from the internet. MCP address for your agent:")), "", bold(S_(ev["url"])) }
                        : new List<string> { yellow("The tunnel is off. Local MCP address:"), "", bold(S_(ev["url"])) };
                    if (Js.Truthy(ev["bearer"]))
                        lines.AddRange(new[] { "", cyan(bold("Or connect with a Bearer token:")),
                            $"{gray("URL:")}           {bold(S_(ev["base"]))}",
                            $"{gray("Bearer token:")}  {bold(S_(ev["bearer"]))}",
                            $"{gray("Header:")}        Authorization: Bearer {S_(ev["bearer"])}" });
                    lines.AddRange(new[] { "", red("🔒 The address and the token give full access to your PC. Never show them to anyone."),
                        gray("Your AI agent's settings → add a custom MCP server (Streamable HTTP)"),
                        gray("Then tell the agent: \"Connect to keyless and listen to me\" (or pick its /listen prompt)."),
                        gray("Initial prompt for the agent instructions: /prompt or the button in the web UI.") });
                    Out("\n" + Box(lines, green, bold(green("Connection"))));
                    break;
                }
        }
    }

    // ─────────────────────────── Console prompt ───────────────────────────
    public void SetAgentState(string s)
    {
        if (agentState == s) return;
        agentState = s;
        UpdatePrompt();
        CheckLeadChange(); // P-46: an agent going offline or coming back may move the lead's role
    }

    public int QueueCount() => agents.SelectMany(a => a.Inbox).Where(m => m.Text != STOP && !m.Reset).Distinct().Count();

    public virtual void UpdatePrompt()
    {
        var label = pendingApprovals.Count > 0 ? yellow("◆ confirm y/n/a")
            : OAuthPendingCount > 0 ? yellow("◆ " + Loc.T("MCP login y/n"))
            : TeamState() == "working" ? cyan("◐ working")
            : TeamState() == "listening" ? green("● listening")
            : gray("○ not connected");
        var q = QueueCount();
        var extra = new[] { q > 0 ? $"queue {q}" : null, S.FullAccess ? "full access" : MODE == "auto" ? "auto" : null }.Where(x => x != null).ToList();
        Terminal.SetPrompt($"{label}{(extra.Count > 0 ? gray(" · " + string.Join(" · ", extra)) : "")} {violet("›")} ");
        ScheduleState();
    }
}
