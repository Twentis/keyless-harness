using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── Skills ───────────────────────────
    // A skill is a folder with a SKILL.md (front matter: name, description; then the instructions), the same layout
    // Claude Code uses. Later folders win when names repeat: built-in < project < the user's own.
    public sealed class Skill
    {
        public string Name, Title, Description, Body, Source, Dir, Overrides; public bool Enabled;
        /// <summary>Words and phrases (any language) that make the skill apply to a request by itself; "re:" starts a regex.</summary>
        public List<string> Triggers = new();
        /// <summary>File patterns (*.html, *.blend…): an attached or mentioned file like this makes the skill apply.</summary>
        public List<string> Globs = new();
        /// <summary>auto — applied by itself when it matches; suggest — only offered, the agent decides; (off = disabled)</summary>
        public string Mode = "suggest";
        public string Icon;
    }

    /// <summary>A skill that fits a request: why it fits and how strongly.</summary>
    public sealed record SkillMatch(Skill Skill, int Score, List<string> Why);

    List<(string dir, string source)> SKILL_DIRS = new();
    static readonly Regex SKILL_NAME_RE = new("^[a-z0-9][a-z0-9_-]{0,39}$");
    // "/name" is taken by a console command, so a skill cannot use it
    static readonly HashSet<string> RESERVED_NAMES = new() { "help", "mode", "think", "ui", "open", "url", "prompt", "log", "status", "jobs", "kill", "model", "new", "reset", "compact", "memory", "chats", "clear", "stop", "exit", "quit", "skills", "cancel", "lan" };

    static Skill ParseSkill(string file, string fallback, string source)
    {
        string raw;
        try { if (new FileInfo(file).Length > 200_000) return null; raw = File.ReadAllText(file); } catch { return null; }
        var m = Regex.Match(raw, @"^\uFEFF?---\r?\n([\s\S]*?)\r?\n---\r?\n?");
        var meta = new Dictionary<string, string>();
        var lists = new Dictionary<string, List<string>>();
        string lastKey = null;
        if (m.Success)
            foreach (var line in Regex.Split(m.Groups[1].Value, @"\r?\n"))
            {
                var item = Regex.Match(line, @"^\s+-\s+(.*)$"); // a YAML list item under the previous key
                if (item.Success && lastKey != null) { (lists.TryGetValue(lastKey, out var l) ? l : lists[lastKey] = new List<string>()).Add(Unquote(item.Groups[1].Value)); continue; }
                var kv = Regex.Match(line, @"^([A-Za-z_-]+):\s*(.*)$");
                if (!kv.Success) continue;
                lastKey = kv.Groups[1].Value.ToLowerInvariant();
                meta[lastKey] = Unquote(kv.Groups[2].Value);
            }
        List<string> ListOf(params string[] keys)
        {
            var r = new List<string>();
            foreach (var k in keys)
            {
                if (lists.TryGetValue(k, out var l)) r.AddRange(l);
                if (meta.TryGetValue(k, out var v) && v.Length > 0) r.AddRange(v.Trim('[', ']').Split(',').Select(Unquote));
            }
            return r.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().Take(80).ToList();
        }
        var name = Js.Slice(Regex.Replace(Regex.Replace((meta.GetValueOrDefault("name") is { Length: > 0 } n ? n : fallback).ToLowerInvariant(), "[^a-z0-9_-]+", "-"), "^-+|-+$", ""), 0, 40);
        if (!SKILL_NAME_RE.IsMatch(name)) return null;
        var body = (m.Success ? raw[m.Length..] : raw).Trim();
        var firstLine = body.Split('\n').FirstOrDefault(l => l.Trim().Length > 0 && !l.StartsWith("#")) ?? "";
        var triggers = ListOf("triggers", "keywords", "when");
        var mode = meta.GetValueOrDefault("mode")?.ToLowerInvariant();
        return new Skill
        {
            Name = name, Description = Js.Slice(meta.GetValueOrDefault("description") is { Length: > 0 } d ? d : firstLine, 0, 300), Body = body, Source = source,
            Title = meta.GetValueOrDefault("title") is { Length: > 0 } ti ? Js.Slice(ti, 0, 60) : null,
            Icon = meta.GetValueOrDefault("icon"),
            Triggers = triggers, Globs = ListOf("files", "globs"),
            Mode = mode is "auto" or "suggest" ? mode : triggers.Count > 0 ? "auto" : "suggest",
            Dir = Path.GetFileName(file).Equals("skill.md", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(file) : null,
        };
    }

    static string Unquote(string v) => Regex.Replace((v ?? "").Trim(), @"^([""'])(.*)\1$", "$2");

    public Dictionary<string, Skill> LoadSkills()
    {
        var map = new Dictionary<string, Skill>();
        var off = S.DisabledSkills;
        var modes = ReadConfig()["skillModes"] as JsonObject;
        foreach (var (dir, source) in SKILL_DIRS)
        {
            FileSystemInfo[] entries;
            try { entries = new DirectoryInfo(dir).GetFileSystemInfos(); } catch { continue; }
            foreach (var e in entries.OrderBy(x => x.Name, StringComparer.Ordinal).Take(200))
            {
                var sk = e is DirectoryInfo ? ParseSkill(Path.Combine(e.FullName, "SKILL.md"), e.Name, source)
                    : Regex.IsMatch(e.Name, @"\.md$", RegexOptions.IgnoreCase) ? ParseSkill(e.FullName, Regex.Replace(e.Name, @"\.md$", "", RegexOptions.IgnoreCase), source) : null;
                if (sk == null) continue;
                sk.Overrides = map.TryGetValue(sk.Name, out var prev) ? prev.Source : null;
                sk.Enabled = !off.Contains(sk.Name);
                if (modes?[sk.Name] is JsonNode mv && Js.Str(mv) is "auto" or "suggest") sk.Mode = Js.Str(mv);
                map[sk.Name] = sk;
            }
        }
        return map;
    }

    List<Skill> EnabledSkills() => LoadSkills().Values.Where(s => s.Enabled).ToList();

    /// <summary>"/name ..." typed by the user -> the name of an enabled skill, or null.</summary>
    public string SkillOfLine(string line)
    {
        line ??= "";
        var name = Regex.Split(Js.Slice(line, 1), @"\s+")[0].ToLowerInvariant();
        if (!line.StartsWith("/") || RESERVED_NAMES.Contains(name)) return null;
        return LoadSkills().TryGetValue(name, out var sk) && sk.Enabled ? sk.Name : null;
    }

    /// <summary>Skills not already attached to these messages, as data (name and description); use_skill loads one.</summary>
    JsonArray OtherSkills(IEnumerable<InMsg> msgs = null)
    {
        var attached = (msgs ?? Enumerable.Empty<InMsg>()).SelectMany(m => m.Skills ?? new List<string>()).ToHashSet();
        return Js.Arr(EnabledSkills().Where(s => !attached.Contains(s.Name))
            .Select(s => (JsonNode)new JsonObject { ["name"] = s.Name, ["description"] = s.Description }));
    }

    // ─────────────────────────── Choosing skills by themselves ───────────────────────────
    static string Norm(string s) => (s ?? "").ToLowerInvariant().Replace('ё', 'е');
    static readonly Regex FileMention = new(@"[\w./\\-]+\.[A-Za-z0-9]{1,8}\b");

    /// <summary>
    /// Skills that fit a request. A trigger matches at the start of a word, so a stem ("ошибк", "коммит", "deploy") covers its
    /// word forms; "re:" triggers are regular expressions. An attached or mentioned file that fits a skill's file patterns counts double.
    /// Only enabled skills; all modes (the caller decides what auto means).
    /// </summary>
    public List<SkillMatch> MatchSkills(string text, IEnumerable<string> files = null)
    {
        var t = Norm(text);
        var names = (files ?? Enumerable.Empty<string>()).Select(f => Path.GetFileName(f ?? "")).ToList();
        names.AddRange(FileMention.Matches(text ?? "").Select(m => Path.GetFileName(m.Value)));
        var result = new List<SkillMatch>();
        foreach (var sk in EnabledSkills())
        {
            var why = new List<string>(); var score = 0;
            foreach (var trig in sk.Triggers)
            {
                bool hit;
                if (trig.StartsWith("re:"))
                {
                    try { hit = Regex.IsMatch(t, trig[3..], RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(50)); } catch { hit = false; }
                }
                else
                {
                    var n = Norm(trig);
                    hit = n.Length > 1 && Regex.IsMatch(t, @"(?<![\p{L}\p{N}])" + Regex.Escape(n));
                }
                if (!hit) continue;
                score += trig.Contains(' ') ? 2 : 1;
                if (why.Count < 4) why.Add(trig.StartsWith("re:") ? "pattern" : trig);
            }
            foreach (var g in sk.Globs)
            {
                var re = GlobToRe(g);
                var f = names.FirstOrDefault(x => x.Length > 0 && re.IsMatch(x));
                if (f == null) continue;
                score += 2;
                if (why.Count < 4) why.Add(f);
            }
            if (score > 0) result.Add(new SkillMatch(sk, score, why));
        }
        return result.OrderByDescending(r => r.Score).ThenBy(r => r.Skill.Name).ToList();
    }

    const int AUTO_SKILLS_MAX = 2;

    /// <summary>The skills of a message: the ones the user picked, plus up to two that apply by themselves (minus the ones the user removed).</summary>
    public List<(string name, bool auto, string why)> SkillsFor(string text, IEnumerable<string> files, IEnumerable<string> pinned, IEnumerable<string> exclude)
    {
        var all = LoadSkills();
        var outL = new List<(string name, bool auto, string why)>();
        foreach (var p in pinned ?? Enumerable.Empty<string>())
        {
            var n = Regex.Replace((p ?? "").ToLowerInvariant(), "^/", "");
            if (all.TryGetValue(n, out var sk) && sk.Enabled && outL.All(o => o.name != n)) outL.Add((n, false, "picked"));
        }
        var ex = (exclude ?? Enumerable.Empty<string>()).Select(x => x.ToLowerInvariant()).ToHashSet();
        foreach (var m in MatchSkills(text, files).Where(m => m.Skill.Mode == "auto" && !ex.Contains(m.Skill.Name) && outL.All(o => o.name != m.Skill.Name)).Take(AUTO_SKILLS_MAX))
            outL.Add((m.Skill.Name, true, string.Join(", ", m.Why)));
        return outL;
    }

    /// <summary>Auto, suggest or off, from the window. Built-in skills keep their files; the choice is stored in the config.</summary>
    public void SetSkillMode(string name, string mode)
    {
        name = (name ?? "").ToLowerInvariant();
        var off = new HashSet<string>(S.DisabledSkills);
        if (mode == "off") off.Add(name);
        else
        {
            off.Remove(name);
            var modes = ReadConfig()["skillModes"] as JsonObject ?? new JsonObject();
            modes = (JsonObject)modes.DeepClone();
            modes[name] = mode == "auto" ? "auto" : "suggest";
            WriteConfig(new JsonObject { ["skillModes"] = modes });
        }
        ApplySettings(new JsonObject { ["disabledSkills"] = Js.StrArr(off) }, true);
    }

    async Task<ToolResult> ToolUseSkill(JsonObject a, ToolCtx ctx)
    {
        var skills = LoadSkills();
        var list = skills.Values.Where(s => s.Enabled).ToList();
        var name = Js.Str(a["name"]);
        var file = Js.Str(a["file"]);
        if (name.Length == 0) return new ToolResult(list.Count > 0 ? "Skills:\n" + string.Join("\n", list.Select(s => $"- {s.Name}: {s.Description}")) : "There are no skills. The user can create them in the web UI (Skills).");
        if (!skills.TryGetValue(Regex.Replace(name.ToLowerInvariant(), "^/", ""), out var sk) || !sk.Enabled)
            throw new Exception($"There is no skill \"{name}\". Available: {(list.Count > 0 ? string.Join(", ", list.Select(s => s.Name)) : "none")}");
        if (file.Length > 0)
        {
            if (sk.Dir == null) throw new Exception("This skill has no extra files");
            var abs = Resolve(sk.Dir, file);
            var r = Path.GetRelativePath(sk.Dir, abs);
            if (r == "." || r.StartsWith("..") || Path.IsPathRooted(r)) throw new Exception("The file must be inside the skill folder");
            var fi = new FileInfo(abs);
            if (!fi.Exists || fi.Length > 300_000) throw new Exception("Not a file, or larger than 300 KB");
            return new ToolResult($"{sk.Name}/{r.Replace(Path.DirectorySeparatorChar, '/')}\n\n{await File.ReadAllTextAsync(abs)}");
        }
        var extra = new List<string>();
        if (sk.Dir != null)
        {
            void Walk(string dir, int depth)
            {
                FileSystemInfo[] entries;
                try { entries = new DirectoryInfo(dir).GetFileSystemInfos(); } catch { return; }
                foreach (var e in entries.OrderBy(x => x.Name, StringComparer.Ordinal))
                {
                    if (extra.Count >= 40) return;
                    if (e is DirectoryInfo) { if (depth < 2) Walk(e.FullName, depth + 1); }
                    else if (e.FullName != Path.Combine(sk.Dir, "SKILL.md")) extra.Add(Path.GetRelativePath(sk.Dir, e.FullName).Replace(Path.DirectorySeparatorChar, '/'));
                }
            }
            Walk(sk.Dir, 0);
        }
        return new ToolResult($"SKILL \"{sk.Name}\". Follow these instructions for the current request (they add to your rules, they do not replace them):\n\n{sk.Body}" +
            (extra.Count > 0 ? $"\n\nFiles that come with this skill (read one with use_skill and the file parameter):\n{string.Join("\n", extra.Select(f => "- " + f))}\nSkill folder on this PC: {sk.Dir}\nProgram file: {ExecPath}" : ""));
    }

    public void SaveSkill(JsonObject b)
    {
        var name = Regex.Replace(Js.Str(b["name"]).Trim().ToLowerInvariant(), "^/", "");
        var was = Js.Str(b["was"]).ToLowerInvariant();
        var body = Js.Str(b["body"]);
        var description = Js.Str(b["description"]);
        if (!SKILL_NAME_RE.IsMatch(name)) throw new Exception("Name: 1 to 40 characters, only a-z, 0-9, \"-\" and \"_\"");
        if (RESERVED_NAMES.Contains(name)) throw new Exception($"\"{name}\" is a command name, pick another name");
        if (body.Trim().Length == 0) throw new Exception("The instructions are empty");
        if (body.Length > 100_000) throw new Exception("The instructions are too long (100 000 characters at most)");
        var skills = LoadSkills();
        if (name != was && skills.TryGetValue(name, out var existing) && existing.Source == "user") throw new Exception($"A skill named \"{name}\" already exists");
        Skill prev = null;
        if (was.Length > 0) skills.TryGetValue(was, out prev);
        if (prev == null) skills.TryGetValue(name, out prev);
        // the same name as a built-in or project skill: the user's copy overrides it (delete the copy to go back)
        var dir = Path.Combine(USER_SKILLS, name);
        var old = Path.Combine(USER_SKILLS, was);
        if (was.Length > 0 && was != name && SKILL_NAME_RE.IsMatch(was) && File.Exists(Path.Combine(old, "SKILL.md"))) Directory.Move(old, dir);
        // a new copy of a built-in or project skill takes its extra files (templates, add-ons) along
        if (!Directory.Exists(dir) && skills.TryGetValue(name, out var orig) && orig.Source != "user" && orig.Dir != null)
        {
            foreach (var f in Directory.EnumerateFiles(orig.Dir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(orig.Dir, f);
                if (rel.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)) continue;
                var to = Path.Combine(dir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to, true);
            }
        }
        Directory.CreateDirectory(dir);
        var desc = Js.Slice(Regex.Replace(description, @"\s+", " ").Trim(), 0, 300);
        string Line(string key, JsonNode v)
        {
            var items = (v is JsonArray a ? a.Select(x => Js.Str(x)) : Js.Str(v).Split(',')).Select(x => Regex.Replace(x, @"[\r\n,]+", " ").Trim()).Where(x => x.Length > 0).Distinct().Take(80).ToList();
            return items.Count > 0 ? $"{key}: {string.Join(", ", items)}\n" : "";
        }
        // B19: preserve existing metadata when a partial caller omits the key (explicit "" or [] still clears it)
        var title = (b.ContainsKey("title") && b["title"] is not null ? Js.Str(b["title"]) : (prev?.Title ?? "")).Trim();
        var triggersNode = b.ContainsKey("triggers") && b["triggers"] is not null ? b["triggers"] : (prev is { Triggers.Count: > 0 } ? Js.StrArr(prev.Triggers) : null);
        var filesNode = b.ContainsKey("files") && b["files"] is not null ? b["files"] : (prev is { Globs.Count: > 0 } ? Js.StrArr(prev.Globs) : null);
        var modeVal = b.ContainsKey("mode") && b["mode"] is not null ? Js.Str(b["mode"]) : (prev?.Mode ?? "");
        var mode = modeVal is "auto" or "suggest" ? $"mode: {modeVal}\n" : "";
        File.WriteAllText(Path.Combine(dir, "SKILL.md"),
            $"---\nname: {name}\n{(title.Length > 0 ? $"title: {Js.Slice(title, 0, 60)}\n" : "")}description: {desc}\n{Line("triggers", triggersNode)}{Line("files", filesNode)}{mode}---\n\n{body.Trim()}\n", Js.Utf8);
        ScheduleState();
    }

    public void DeleteSkill(string name)
    {
        name = (name ?? "").ToLowerInvariant();
        if (!SKILL_NAME_RE.IsMatch(name)) throw new Exception("No such skill");
        var dir = Path.Combine(USER_SKILLS, name);
        var flat = Path.Combine(USER_SKILLS, name + ".md");
        if (!Directory.Exists(dir) && !File.Exists(flat)) throw new Exception("Only your own skills can be deleted; built-in and project skills can be switched off");
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        try { File.Delete(flat); } catch { }
        ScheduleState();
    }
}
