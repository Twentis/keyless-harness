using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── File Undo / Change History, Git Status & View Image ───────────────────────────
    public sealed class FileChangeEntry
    {
        public string Id, Path, Action, ChatId, BackupFile;
        public long Time;
        public bool ExistedBefore;

        public JsonObject ToJson() => new()
        {
            ["id"] = Id,
            ["path"] = Path,
            ["action"] = Action,
            ["chatId"] = ChatId,
            ["time"] = Time,
            ["existedBefore"] = ExistedBefore,
        };
    }

    public readonly List<FileChangeEntry> fileChanges = new();
    const int MAX_FILE_CHANGES = 100;

    string UndoDir => !string.IsNullOrEmpty(CONFIG_DIR) ? Path.Combine(CONFIG_DIR, "history", curChat ?? "default") : Path.Combine(Path.GetTempPath(), "keyless-undo");

    public string RecordFileSnapshot(string absPath, string action)
    {
        try
        {
            var existed = File.Exists(absPath);
            string backupPath = null;
            if (existed)
            {
                var fi = new FileInfo(absPath);
                if (fi.Length <= 2 * 1024 * 1024)
                {
                    Directory.CreateDirectory(UndoDir);
                    backupPath = Path.Combine(UndoDir, $"{Js.Now()}-{Js.ShortId()}.bak");
                    File.Copy(absPath, backupPath, true);
                }
            }
            var entry = new FileChangeEntry
            {
                Id = "chg_" + Js.ShortId(),
                Path = absPath,
                Action = action,
                ChatId = curChat,
                Time = Js.Now(),
                ExistedBefore = existed,
                BackupFile = backupPath,
            };
            fileChanges.Add(entry);
            while (fileChanges.Count > MAX_FILE_CHANGES)
            {
                var old = fileChanges[0];
                fileChanges.RemoveAt(0);
                try { if (old.BackupFile != null && File.Exists(old.BackupFile)) File.Delete(old.BackupFile); } catch { }
            }
            return entry.Id;
        }
        catch { return null; }
    }

    public async Task<(bool ok, string message)> UndoFileChange(string changeId = null, bool requireApproval = true)
    {
        FileChangeEntry entry;
        if (!string.IsNullOrWhiteSpace(changeId))
            entry = fileChanges.LastOrDefault(c => c.Id == changeId.Trim());
        else
            entry = fileChanges.LastOrDefault(c => c.ChatId == curChat) ?? fileChanges.LastOrDefault();

        if (entry == null) return (false, "No recorded file changes to undo");
        if (IsProtectedPath(entry.Path)) return (false, $"Protected path cannot be modified: {entry.Path}");

        if (requireApproval)
            await Approve($"Undo {entry.Action}: {Rel(entry.Path)}", entry.Path, "write");

        if (entry.ExistedBefore)
        {
            if (entry.BackupFile == null || !File.Exists(entry.BackupFile))
                return (false, $"Backup snapshot missing for {entry.Path}");
            Directory.CreateDirectory(Path.GetDirectoryName(entry.Path)!);
            File.Copy(entry.BackupFile, entry.Path, true);
        }
        else
        {
            if (File.Exists(entry.Path)) File.Delete(entry.Path);
        }

        fileChanges.Remove(entry);
        try { if (entry.BackupFile != null && File.Exists(entry.BackupFile)) File.Delete(entry.BackupFile); } catch { }
        Emit("file", new JsonObject { ["action"] = "undo", ["verb"] = "restored", ["path"] = Rel(entry.Path), ["rel"] = Rel(entry.Path), ["info"] = entry.ExistedBefore ? "restored snapshot" : "removed new file", ["undo"] = true });
        return (true, entry.ExistedBefore ? $"Restored {Rel(entry.Path)}" : $"Removed newly created {Rel(entry.Path)}");
    }

    Task<ToolResult> ToolListChanges(JsonObject a, ToolCtx _)
    {
        var limit = (int)Math.Clamp(Js.NumOr(a["limit"], 20), 1, MAX_FILE_CHANGES);
        var items = fileChanges.AsEnumerable().Reverse().Take(limit).Select(c =>
        {
            var o = c.ToJson();
            o["rel"] = Rel(c.Path);
            return (JsonNode)o;
        });
        return Task.FromResult(new ToolResult(Js.Stringify(new JsonObject { ["changes"] = Js.Arr(items) }, true)));
    }

    async Task<ToolResult> ToolUndoChange(JsonObject a, ToolCtx _)
    {
        var id = Arg(a, "id", "");
        var (ok, msg) = await UndoFileChange(id, true);
        return new ToolResult(msg, !ok);
    }

    async Task<ToolResult> ToolViewImage(JsonObject a, ToolCtx _)
    {
        var abs = ResolveSafe(Need(a, "path"));
        if (!File.Exists(abs)) throw new FileNotFoundException($"File not found: {abs}");
        var mime = ImageType(abs);
        if (mime == null) return new ToolResult($"Unsupported image format: {Path.GetExtension(abs)} (supported: png, jpg, gif, webp)", true);
        var bytes = await File.ReadAllBytesAsync(abs);
        if (bytes.Length > 5 * 1024 * 1024) return new ToolResult($"Image too large ({bytes.Length} bytes, max 5 MB)", true);
        return new ToolResult($"Image: {Rel(abs)} ({bytes.Length} bytes)", false) { Image = (Convert.ToBase64String(bytes), mime) };
    }

    async Task<ToolResult> ToolGetGitStatus(JsonObject a, ToolCtx _)
    {
        var dir = Arg(a, "path") is { Length: > 0 } p ? ResolveSafe(p) : ROOT;
        if (!HasBin("git")) return new ToolResult("git is not installed on PATH", true);
        var st = await RunArgv("git", new[] { "-C", dir, "status", "--short", "--branch" }, null, 15);
        if (st.Code != 0) return ArgvRes(st);
        var log = await RunArgv("git", new[] { "-C", dir, "log", "-1", "--oneline" }, null, 10);
        var sb = new StringBuilder();
        sb.AppendLine(st.Out.TrimEnd());
        if (log.Code == 0 && !string.IsNullOrWhiteSpace(log.Out))
            sb.AppendLine($"last_commit: {log.Out.Trim()}");
        return new ToolResult(sb.ToString().TrimEnd());
    }
}
