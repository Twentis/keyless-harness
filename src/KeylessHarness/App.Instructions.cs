using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── Global & project instructions, rules, workflows ───────────────────────────
    public string GLOBAL_INSTRUCTIONS_FILE;
    public bool readClaudeMd = true;

    public string ReadGlobalInstructionsRaw()
    {
        try { return !string.IsNullOrEmpty(GLOBAL_INSTRUCTIONS_FILE) && File.Exists(GLOBAL_INSTRUCTIONS_FILE) ? File.ReadAllText(GLOBAL_INSTRUCTIONS_FILE) : ""; }
        catch { return ""; }
    }

    public void WriteGlobalInstructionsRaw(string text)
    {
        if (string.IsNullOrEmpty(GLOBAL_INSTRUCTIONS_FILE)) return;
        try
        {
            var t = text ?? "";
            if (string.IsNullOrWhiteSpace(t)) { if (File.Exists(GLOBAL_INSTRUCTIONS_FILE)) File.Delete(GLOBAL_INSTRUCTIONS_FILE); }
            else Js.WriteAllTextPrivateSync(GLOBAL_INSTRUCTIONS_FILE, t);
            ScheduleState();
        }
        catch { }
    }

    public string ProjectInstructionsFilePath()
    {
        if (string.IsNullOrEmpty(ROOT)) return null;
        var a = Path.Combine(ROOT, "KEYLESS.md");
        if (File.Exists(a)) return a;
        var b = Path.Combine(ROOT, ".keyless", "KEYLESS.md");
        return File.Exists(b) ? b : a;
    }

    public string ReadProjectInstructionsFileRaw()
    {
        try
        {
            var p = ProjectInstructionsFilePath();
            return p != null && File.Exists(p) ? File.ReadAllText(p) : "";
        }
        catch { return ""; }
    }

    static string ReadSafeText(string path, int maxChars = 16000)
    {
        try
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return "";
            var s = File.ReadAllText(path).Trim();
            return s.Length > maxChars ? s[..maxChars] + "\n...[truncated]" : s;
        }
        catch { return ""; }
    }

    static void AppendRulesDir(StringBuilder sb, string dir, string heading)
    {
        try
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            foreach (var f in Directory.GetFiles(dir, "*.md").OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Take(30))
            {
                var body = ReadSafeText(f, 6000);
                if (body.Length == 0) continue;
                sb.AppendLine($"### {heading}: {Path.GetFileName(f)}");
                sb.AppendLine(body);
                sb.AppendLine();
            }
        }
        catch { }
    }

    public string BuildGlobalInstructionsBlock()
    {
        var sb = new StringBuilder();
        var main = ReadSafeText(GLOBAL_INSTRUCTIONS_FILE, 12000);
        if (main.Length > 0) { sb.AppendLine(main); sb.AppendLine(); }
        if (readClaudeMd)
        {
            var claudeGlobal = Path.Combine(Home, ".claude", "CLAUDE.md");
            var claudeTxt = ReadSafeText(claudeGlobal, 12000);
            if (claudeTxt.Length > 0)
            {
                sb.AppendLine("### ~/.claude/CLAUDE.md");
                sb.AppendLine(claudeTxt);
                sb.AppendLine();
            }
        }
        AppendRulesDir(sb, Path.Combine(CONFIG_DIR, "rules"), "Global rule");
        var res = sb.ToString().Trim();
        return res.Length > 20000 ? res[..20000] + "\n...[truncated]" : res;
    }

    public string BuildProjectInstructionsBlock()
    {
        var sb = new StringBuilder();
        var inline = ActiveProject?.Instructions?.Trim() ?? "";
        if (inline.Length > 0) { sb.AppendLine(inline); sb.AppendLine(); }

        if (!string.IsNullOrEmpty(ROOT) && Directory.Exists(ROOT))
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void TryFile(string path, string label)
            {
                var full = Path.GetFullPath(path);
                if (!seen.Add(full)) return;
                var txt = ReadSafeText(full, 12000);
                if (txt.Length == 0) return;
                sb.AppendLine($"### {label}");
                sb.AppendLine(txt);
                sb.AppendLine();
            }
            TryFile(Path.Combine(ROOT, "KEYLESS.md"), "KEYLESS.md");
            TryFile(Path.Combine(ROOT, ".keyless", "KEYLESS.md"), ".keyless/KEYLESS.md");
            if (readClaudeMd)
            {
                TryFile(Path.Combine(ROOT, "AGENTS.md"), "AGENTS.md");
                TryFile(Path.Combine(ROOT, "CLAUDE.md"), "CLAUDE.md");
                AppendRulesDir(sb, Path.Combine(ROOT, ".claude", "rules"), "Claude rule");
            }
            AppendRulesDir(sb, Path.Combine(ROOT, ".keyless", "rules"), "Project rule");
        }
        var res = sb.ToString().Trim();
        return res.Length > 20000 ? res[..20000] + "\n...[truncated]" : res;
    }

    public JsonObject InstructionsPayload()
    {
        var claudeGlobal = Path.Combine(Home, ".claude", "CLAUDE.md");
        var claudeProj = !string.IsNullOrEmpty(ROOT) ? Path.Combine(ROOT, "CLAUDE.md") : null;
        var agentsProj = !string.IsNullOrEmpty(ROOT) ? Path.Combine(ROOT, "AGENTS.md") : null;
        int CountRules(string dir)
        {
            try { return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? Directory.GetFiles(dir, "*.md").Length : 0; }
            catch { return 0; }
        }
        var rulesCount = CountRules(Path.Combine(CONFIG_DIR, "rules"))
            + (!string.IsNullOrEmpty(ROOT) ? CountRules(Path.Combine(ROOT, ".keyless", "rules")) : 0)
            + (readClaudeMd && !string.IsNullOrEmpty(ROOT) ? CountRules(Path.Combine(ROOT, ".claude", "rules")) : 0);
        var globalRaw = ReadGlobalInstructionsRaw();
        var projFileRaw = ReadProjectInstructionsFileRaw();
        var projText = ActiveProject != null ? (ActiveProject.Instructions ?? "") : projFileRaw;
        return new JsonObject
        {
            ["globalText"] = globalRaw,
            ["globalPath"] = GLOBAL_INSTRUCTIONS_FILE,
            ["hasGlobal"] = !string.IsNullOrWhiteSpace(globalRaw),
            ["projectId"] = activeProjectId,
            ["projectName"] = ActiveProject?.Name ?? "No Project",
            ["projectText"] = projText,
            ["projectFileText"] = projFileRaw,
            ["projectFilePath"] = ProjectInstructionsFilePath(),
            ["hasProject"] = !string.IsNullOrWhiteSpace(projText) || !string.IsNullOrWhiteSpace(projFileRaw),
            ["rulesCount"] = rulesCount,
            ["readClaudeMd"] = readClaudeMd,
            ["claudeGlobalDetected"] = File.Exists(claudeGlobal),
            ["claudeProjectDetected"] = (!string.IsNullOrEmpty(claudeProj) && File.Exists(claudeProj)) || (!string.IsNullOrEmpty(agentsProj) && File.Exists(agentsProj)),
        };
    }

    public JsonArray WorkflowsSnapshot()
    {
        var list = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
        void Scan(string dir, string source)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir, "*.md").OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Take(40))
                {
                    var name = Path.GetFileNameWithoutExtension(f).Trim().ToLowerInvariant();
                    if (name.Length == 0) continue;
                    var raw = ReadSafeText(f, 8000);
                    var firstLine = raw.Split('\n').Select(l => l.Trim().TrimStart('#', ' ')).FirstOrDefault(l => l.Length > 0 && !l.StartsWith("---")) ?? "";
                    list[name] = new JsonObject
                    {
                        ["name"] = name,
                        ["source"] = source,
                        ["description"] = Js.Slice(firstLine, 0, 120),
                        ["body"] = raw,
                    };
                }
            }
            catch { }
        }
        Scan(Path.Combine(CONFIG_DIR, "workflows"), "user");
        if (!string.IsNullOrEmpty(ROOT))
        {
            Scan(Path.Combine(ROOT, ".keyless", "workflows"), "project");
            Scan(Path.Combine(ROOT, ".agent", "workflows"), "project");
        }
        return Js.Arr(list.Values);
    }

    public string ExpandWorkflowCommand(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.TrimStart().StartsWith("/")) return null;
        var rest = line.TrimStart()[1..];
        var m = System.Text.RegularExpressions.Regex.Match(rest, @"^([^\s]+)(?:\s+([\s\S]*))?$");
        if (!m.Success) return null;
        var cmd = m.Groups[1].Value.Trim().ToLowerInvariant();
        var arg = m.Groups[2].Value.Trim();
        foreach (var node in WorkflowsSnapshot())
        {
            if (node is JsonObject w && Js.Str(w["name"]) == cmd)
            {
                var body = Js.Str(w["body"]).Trim();
                return $"[Workflow /{cmd}]\n{body}" + (arg.Length > 0 ? $"\n\n{arg}" : "");
            }
        }
        return null;
    }
}
