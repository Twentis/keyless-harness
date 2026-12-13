using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>ID-2: delete_path with trash: true moves a file or a folder to the Recycle Bin.</summary>
public class TrashTests
{
    static string Text(JsonObject r) => string.Join("\n", ((JsonArray)r["content"]!).Select(c => Js.Str(c!["text"])));

    static string Call(TestApp app, JsonObject args) => T.Run(async () =>
    {
        app.SetCurrentAgent(app.Lead);
        var text = Text(await app.CallTool("delete_path", args, ToolCtx.None));
        // the first result of a session starts with a one-line "Connected" notice
        return text.StartsWith("[keyless]") ? text[(text.IndexOf("\n\n", StringComparison.Ordinal) + 2)..] : text;
    });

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
        if (!OperatingSystem.IsWindows()) return; // the Recycle Bin is a place of Windows
        using var app = new TestApp("--auto");
        var path = FileIn(app, "old-notes.txt");

        var text = Call(app, new JsonObject { ["path"] = path, ["trash"] = true });

        Assert.Contains("Recycle Bin", text);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_folder_with_its_contents_goes_to_the_recycle_bin()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var app = new TestApp("--auto");
        var dir = Path.Combine(app.ROOT, "old-dir");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "a.txt"), "a");

        var text = Call(app, new JsonObject { ["path"] = dir, ["recursive"] = true, ["trash"] = true });

        Assert.Contains("Recycle Bin", text);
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
    public void Trash_on_another_system_says_it_is_windows_only()
    {
        if (OperatingSystem.IsWindows()) return; // nothing to check here: Windows has the Recycle Bin
        using var app = new TestApp("--auto");
        var path = FileIn(app, "x.txt");

        var text = Call(app, new JsonObject { ["path"] = path, ["trash"] = true });

        Assert.Contains("Windows", text);
        Assert.True(File.Exists(path));
    }
}
