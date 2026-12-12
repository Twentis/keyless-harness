using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── Projects & "No Project" workspace ───────────────────────────
    public sealed class ProjectEntry
    {
        public string Id, Name, Root, Instructions = "", Mode, CodeMode;
        public List<string> DisabledSkills = new();
        public long CreatedAt, UpdatedAt;

        public JsonObject ToJson() => new()
        {
            ["id"] = Id,
            ["name"] = Name,
            ["root"] = Root,
            ["instructions"] = Instructions ?? "",
            ["mode"] = Mode,
            ["codeMode"] = CodeMode,
            ["disabledSkills"] = Js.StrArr(DisabledSkills),
            ["createdAt"] = CreatedAt,
            ["updatedAt"] = UpdatedAt,
        };
    }

    public string PROJECTS_FILE;
    public string defaultWorkspaceDir;
    public List<ProjectEntry> projects = new();
    public string activeProjectId;
    string _globalMode, _globalCodeMode;

    public ProjectEntry ActiveProject => string.IsNullOrEmpty(activeProjectId) ? null : projects.FirstOrDefault(p => p.Id == activeProjectId);

    public string DefaultWorkspaceDir()
    {
        var raw = !string.IsNullOrWhiteSpace(defaultWorkspaceDir) ? defaultWorkspaceDir.Trim() : Path.Combine(CONFIG_DIR, "workspace");
        var expanded = ExpandHome(raw);
        var full = TrimSep(Path.GetFullPath(expanded));
        try { Directory.CreateDirectory(full); } catch { }
        return full;
    }

    static string ExpandHome(string p) => System.Text.RegularExpressions.Regex.Replace(p ?? "", @"^~(?=$|[\\/])", Home.Replace("$", "$$"));

    void LoadProjects()
    {
        projects.Clear();
        activeProjectId = null;
        if (string.IsNullOrEmpty(PROJECTS_FILE) || !File.Exists(PROJECTS_FILE)) return;
        try
        {
            var d = JsonNode.Parse(File.ReadAllText(PROJECTS_FILE)) as JsonObject;
            if (d?["projects"] is JsonArray arr)
            {
                foreach (var x in arr.OfType<JsonObject>())
                {
                    var id = Js.Str(x["id"]).Trim();
                    var name = Js.Str(x["name"]).Trim();
                    var root = Js.Str(x["root"]).Trim();
                    if (id.Length == 0 || name.Length == 0 || root.Length == 0) continue;
                    projects.Add(new ProjectEntry
                    {
                        Id = id,
                        Name = name,
                        Root = TrimSep(Path.GetFullPath(ExpandHome(root))),
                        Instructions = Js.Str(x["instructions"]),
                        Mode = Js.StrOrNull(x["mode"]),
                        CodeMode = Js.StrOrNull(x["codeMode"]),
                        DisabledSkills = ((x["disabledSkills"] as JsonArray) ?? new JsonArray()).Select(s => Js.Str(s)).Where(s => s.Length > 0).ToList(),
                        CreatedAt = (long)Js.NumOr(x["createdAt"], Js.Now()),
                        UpdatedAt = (long)Js.NumOr(x["updatedAt"], Js.Now()),
                    });
                }
            }
            var act = Js.StrOrNull(d?["activeProjectId"]);
            if (!string.IsNullOrEmpty(act) && projects.Any(p => p.Id == act)) activeProjectId = act;
        }
        catch { }
    }

    public void SaveProjects()
    {
        if (string.IsNullOrEmpty(PROJECTS_FILE)) return;
        try
        {
            var o = new JsonObject
            {
                ["activeProjectId"] = activeProjectId,
                ["projects"] = Js.Arr(projects.Select(p => (JsonNode)p.ToJson())),
            };
            Js.WriteAllTextPrivateSync(PROJECTS_FILE, Js.Stringify(o, true));
        }
        catch { }
    }

    public string EffectiveMode => ActiveProject?.Mode is "ask" or "auto" ? ActiveProject.Mode : (_globalMode ?? MODE);

    public string EffectiveCodeMode => ActiveProject?.CodeMode is "off" or "hybrid" or "strict" ? ActiveProject.CodeMode : (_globalCodeMode ?? codeMode);

    public void RebuildSkillDirs()
    {
        SKILL_DIRS = new List<(string dir, string source)>
        {
            (BUILTIN_SKILLS, "built-in"),
            (Path.Combine(ROOT, ".keyless", "skills"), "project"),
            (Path.Combine(ROOT, ".claude", "skills"), "project"),
            (USER_SKILLS, "user"),
        };
    }

    void ApplyWorkspaceDir(string dir)
    {
        ROOT = TrimSep(Path.GetFullPath(dir));
        try { Directory.CreateDirectory(ROOT); } catch { }
        SHARE_DIR = Path.Combine(ROOT, ".keyless", "files");
        UPLOAD_DIR = Path.Combine(ROOT, ".keyless", "uploads");
        RebuildSkillDirs();
        // Sync effective per-project overrides while keeping global settings intact
        _globalMode ??= MODE;
        _globalCodeMode ??= codeMode;
        MODE = EffectiveMode;
        codeMode = EffectiveCodeMode;
    }

    public JsonArray ProjectsSnapshot() => Js.Arr(projects.Select(p => (JsonNode)p.ToJson()));

    public (bool ok, string error, ProjectEntry project) CreateProject(string name, string root, string instructions = "", string mode = null, string codeModeOpt = null, bool switchTo = true)
    {
        var n = (name ?? "").Trim();
        var rRaw = (root ?? "").Trim();
        if (n.Length == 0) return (false, "Project name is required", null);
        if (rRaw.Length == 0) return (false, "Project folder is required", null);
        string full;
        try { full = TrimSep(Path.GetFullPath(ExpandHome(rRaw))); }
        catch (Exception e) { return (false, $"Invalid folder path: {e.Message}", null); }
        if (!Directory.Exists(full))
        {
            try { Directory.CreateDirectory(full); }
            catch (Exception e) { return (false, $"Cannot create folder: {e.Message}", null); }
        }
        var p = new ProjectEntry
        {
            Id = "proj_" + Js.ShortId(),
            Name = Js.Slice(n, 0, 80),
            Root = full,
            Instructions = instructions ?? "",
            Mode = mode is "ask" or "auto" ? mode : null,
            CodeMode = codeModeOpt is "off" or "hybrid" or "strict" ? codeModeOpt : null,
            CreatedAt = Js.Now(),
            UpdatedAt = Js.Now(),
        };
        projects.Insert(0, p);
        SaveProjects();
        if (switchTo) SwitchProject(p.Id);
        else ScheduleState();
        return (true, null, p);
    }

    public (bool ok, string error) UpdateProject(string id, JsonObject patch)
    {
        var p = projects.FirstOrDefault(x => x.Id == id);
        if (p == null) return (false, "Project not found");
        if (patch.ContainsKey("name"))
        {
            var n = Js.Str(patch["name"]).Trim();
            if (n.Length == 0) return (false, "Project name is required");
            p.Name = Js.Slice(n, 0, 80);
        }
        if (patch.ContainsKey("root"))
        {
            var rRaw = Js.Str(patch["root"]).Trim();
            if (rRaw.Length == 0) return (false, "Project folder is required");
            var full = TrimSep(Path.GetFullPath(ExpandHome(rRaw)));
            if (!Directory.Exists(full)) return (false, $"Folder not found: {full}");
            p.Root = full;
        }
        if (patch.ContainsKey("instructions")) p.Instructions = Js.Str(patch["instructions"]);
        if (patch.ContainsKey("mode"))
        {
            var m = Js.StrOrNull(patch["mode"])?.Trim();
            p.Mode = m is "ask" or "auto" ? m : null;
        }
        if (patch.ContainsKey("codeMode"))
        {
            var cm = Js.StrOrNull(patch["codeMode"])?.Trim();
            p.CodeMode = cm is "off" or "hybrid" or "strict" ? cm : null;
        }
        if (patch["disabledSkills"] is JsonArray ds)
            p.DisabledSkills = ds.Select(x => Js.Str(x)).Where(x => x.Length > 0).Take(200).ToList();
        p.UpdatedAt = Js.Now();
        SaveProjects();
        if (activeProjectId == p.Id) ApplyWorkspaceDir(p.Root);
        ScheduleState();
        UpdatePrompt();
        return (true, null);
    }

    public bool DeleteProject(string id)
    {
        var p = projects.FirstOrDefault(x => x.Id == id);
        if (p == null) return false;
        projects.Remove(p);
        foreach (var ch in chats.Where(c => c.ProjectId == id)) ch.ProjectId = null;
        SaveChatsSoon();
        if (activeProjectId == id)
        {
            activeProjectId = null;
            SaveProjects();
            SwitchProject(null);
        }
        else
        {
            SaveProjects();
            ScheduleState();
        }
        return true;
    }

    public (bool ok, string error) SwitchProject(string id, bool switchChat = true)
    {
        var targetId = string.IsNullOrWhiteSpace(id) || id == "none" ? null : id.Trim();
        ProjectEntry target = null;
        string targetDir;
        if (targetId != null)
        {
            target = projects.FirstOrDefault(p => p.Id == targetId);
            if (target == null) return (false, "Project not found");
            if (!Directory.Exists(target.Root)) return (false, $"Folder not found: {target.Root}");
            targetDir = target.Root;
        }
        else
        {
            targetDir = DefaultWorkspaceDir();
        }

        activeProjectId = targetId;
        SaveProjects();
        ApplyWorkspaceDir(targetDir);
        foreach (var ag in agents) ag.Session.Briefed = false;

        if (switchChat)
        {
            var cur = ChatCur();
            if (cur == null || cur.ProjectId != activeProjectId)
            {
                var match = chats.FirstOrDefault(c => c.ProjectId == activeProjectId);
                if (match != null) OpenChat(match);
                else
                {
                    var fresh = MkChat("New chat");
                    chats.Insert(0, fresh);
                    OpenChat(fresh);
                }
            }
        }
        var label = target != null ? $"{target.Name} ({target.Root})" : $"No Project ({targetDir})";
        Emit("divider", new JsonObject { ["text"] = $"Workspace: {label}" });
        QueueNotice(Js.Stringify(new JsonObject
        {
            ["event"] = "switched_project",
            ["project"] = target?.Name ?? "No Project",
            ["projectId"] = activeProjectId,
            ["root"] = ROOT,
            ["context"] = Js.Parse(AgentContext()),
        }));
        ScheduleState();
        UpdatePrompt();
        return (true, null);
    }
}
