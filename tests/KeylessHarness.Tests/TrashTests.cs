using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>ID-2: delete_path with trash: true moves a file or a folder to the Recycle Bin.</summary>
public class TrashTests
{
    static string Text(JsonObject r) => string.Join("\n", ((JsonArray)r["content"]!).Select(c => Js.Str(c!["text"])));

    static (string text, bool isError) CallRaw(TestApp app, JsonObject args) => T.Run(async () =>
    {
        app.SetCurrentAgent(app.Lead);
        var r = await app.CallTool("delete_path", args, ToolCtx.None);
        var text = Text(r);
        // the first result of a session starts with a one-line "Connected" notice
        if (text.StartsWith("[keyless]")) text = text[(text.IndexOf("\n\n", StringComparison.Ordinal) + 2)..];
        return (text, Js.Truthy(r["isError"]));
    });

    static string Call(TestApp app, JsonObject args) => CallRaw(app, args).text;

    static string FileIn(TestApp app, string name, string text = "hello")
    {
        var path = Path.Combine(app.ROOT, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void The_tool_schema_offers_trash()
    {
        var tools = JsonNode.Parse(File.ReadAllText(T.RepoFile("src/KeylessHarness/Resources/tools.json")))!;
        var del = ((JsonArray)tools["tools"]!).Select(x => (JsonObject)x!).First(x => Js.Str(x["name"]) == "delete_path");
        var props = (JsonObject)del["inputSchema"]!["properties"]!;
        Assert.Equal("boolean", Js.Str(props["trash"]!["type"]));
        Assert.Contains("Recycle Bin", Js.Str(del["description"]));
    }

    [Fact]
    public void A_file_goes_to_the_recycle_bin_when_trash_is_true()
    {
        using var app = new TestApp("--auto");
        app.TrashPlatformOverride = () => true;
        string trashedPath = null; bool trashedDir = true;
        app.MoveToTrashOverride = (p, isDir) => { trashedPath = p; trashedDir = isDir; File.Delete(p); };
        var path = FileIn(app, "old-notes.txt");

        var (text, isErr) = CallRaw(app, new JsonObject { ["path"] = path, ["trash"] = true });

        Assert.False(isErr);
        Assert.Contains("Recycle Bin", text);
        Assert.Equal(Path.GetFullPath(path), trashedPath);
        Assert.False(trashedDir);
        Assert.False(File.Exists(path));
        Assert.Single(app.fileChanges);
    }

    [Fact]
    public void A_folder_with_its_contents_goes_to_the_recycle_bin()
    {
        using var app = new TestApp("--auto");
        app.TrashPlatformOverride = () => true;
        string trashedPath = null; bool trashedDir = false;
        app.MoveToTrashOverride = (p, isDir) => { trashedPath = p; trashedDir = isDir; Directory.Delete(p, true); };
        var dir = Path.Combine(app.ROOT, "old-dir");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "a.txt"), "a");

        var (text, isErr) = CallRaw(app, new JsonObject { ["path"] = dir, ["recursive"] = true, ["trash"] = true });

        Assert.False(isErr);
        Assert.Contains("Recycle Bin", text);
        Assert.Equal(Path.GetFullPath(dir), trashedPath);
        Assert.True(trashedDir);
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Without_trash_the_delete_stays_final_as_before()
    {
        using var app = new TestApp("--auto");
        var path = FileIn(app, "gone.txt");

        var text = Call(app, new JsonObject { ["path"] = path });

        Assert.StartsWith("Deleted:", text);
        Assert.DoesNotContain("Recycle Bin", text);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_folder_still_needs_recursive_even_with_trash()
    {
        using var app = new TestApp("--auto");
        var dir = Path.Combine(app.ROOT, "keep");
        Directory.CreateDirectory(dir);

        var text = Call(app, new JsonObject { ["path"] = dir, ["trash"] = true });

        Assert.Contains("recursive: true", text);
        Assert.True(Directory.Exists(dir));
    }

    [Fact]
    public void Trash_on_another_system_fails_before_approval_and_leaves_no_snapshot()
    {
        // --ask mode: if Approve() were called before the Windows check, this test would hang waiting for confirmation
        using var app = new TestApp();
        app.TrashPlatformOverride = () => false;
        var path = FileIn(app, "x.txt");

        var (text, isErr) = CallRaw(app, new JsonObject { ["path"] = path, ["trash"] = true });

        Assert.True(isErr);
        Assert.Contains("Windows", text);
        Assert.True(File.Exists(path));
        Assert.Empty(app.fileChanges);
    }

    [Fact]
    public void Failed_trash_discards_the_file_snapshot()
    {
        using var app = new TestApp("--auto");
        app.TrashPlatformOverride = () => true;
        app.MoveToTrashOverride = (_, _) => throw new Exception("Recycle Bin is disabled");
        var path = FileIn(app, "keep-me.txt", "important");

        var (text, isErr) = CallRaw(app, new JsonObject { ["path"] = path, ["trash"] = true });

        Assert.True(isErr);
        Assert.Contains("Recycle Bin is disabled", text);
        Assert.True(File.Exists(path));
        Assert.Empty(app.fileChanges);
    }

    [Fact]
    public void ValidateTrashPath_rejects_unc_and_trims_trailing_separator()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var app = new TestApp("--auto");

        var ex = Assert.Throws<Exception>(() => app.ValidateTrashPath(@"\\server\share\file.txt"));
        Assert.Contains("UNC", ex.Message);

        var longPath = Path.Combine(app.ROOT, new string('a', 130), new string('b', 130), "x.txt");
        var exLong = Assert.Throws<Exception>(() => app.ValidateTrashPath(longPath));
        Assert.Contains("260", exLong.Message);

        var dir = Path.Combine(app.ROOT, "sub") + Path.DirectorySeparatorChar;
        var norm = app.ValidateTrashPath(dir);
        Assert.DoesNotContain(norm[^1].ToString(), new[] { "\\", "/" });
    }

    [Fact]
    public void MoveToTrash_via_IFileOperation_fails_cleanly_on_missing_path_without_dialog()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var app = new TestApp("--auto");
        var missing = Path.Combine(app.ROOT, "does-not-exist-anywhere.txt");

        var ex = Assert.Throws<Exception>(() => App.MoveToTrash(missing, false));
        Assert.Contains("Recycle Bin", ex.Message);
    }

    [Fact]
    public void DescribeTrashHr_names_common_recycle_bin_refusals()
    {
        Assert.Contains("too large", App.DescribeTrashHr(unchecked((int)0x80270003)));
        Assert.Contains("disabled", App.DescribeTrashHr(unchecked((int)0x80270004)));
        Assert.Contains("too long", App.DescribeTrashHr(unchecked((int)0x800700CE)));
    }
}
