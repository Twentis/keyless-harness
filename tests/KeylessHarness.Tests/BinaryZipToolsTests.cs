using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-42: Chunked base64 binary I/O, safe zip creation/extraction (Zip-Slip &amp; Zip-Bomb), and window screenshot schema.</summary>
public class BinaryZipToolsTests
{
    static JsonObject ParseToolJson(JsonObject mcpRes)
    {
        var txt = Js.Str(Js.Path(mcpRes, "content", 0, "text"));
        var idx = txt.IndexOf('{');
        Assert.True(idx >= 0, txt);
        return JsonNode.Parse(txt[idx..]) as JsonObject ?? new JsonObject();
    }

    [Fact]
    public async Task Write_and_read_file_base64_roundtrip_with_chunked_pagination()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();
        env.S.FullAccess = true; // bypass interactive approval in unit test

        var raw = new byte[120];
        for (int i = 0; i < raw.Length; i++) raw[i] = (byte)(i * 2);

        // Write first 70 bytes (create), append remaining 50 bytes
        var w1 = await env.CallTool("write_file_base64", new JsonObject
        {
            ["path"] = "blob.bin",
            ["base64"] = Convert.ToBase64String(raw, 0, 70),
            ["mode"] = "create",
        }, new ToolCtx());
        Assert.False(Js.Truthy(w1["isError"]), Js.Str(Js.Path(w1, "content", 0, "text")));

        // Mode=create rejects existing file
        var wDup = await env.CallTool("write_file_base64", new JsonObject
        {
            ["path"] = "blob.bin",
            ["base64"] = Convert.ToBase64String(raw, 0, 10),
            ["mode"] = "create",
        }, new ToolCtx());
        Assert.True(Js.Truthy(wDup["isError"]));

        var w2 = await env.CallTool("write_file_base64", new JsonObject
        {
            ["path"] = "blob.bin",
            ["base64"] = Convert.ToBase64String(raw, 70, 50),
            ["mode"] = "append",
        }, new ToolCtx());
        Assert.False(Js.Truthy(w2["isError"]));
        Assert.Equal(120, (int)Js.Num(ParseToolJson(w2)["total_bytes"]));

        // Read back in 50-byte chunks
        var got = new MemoryStream();
        long offset = 0;
        while (true)
        {
            var r = await env.CallTool("read_file_base64", new JsonObject
            {
                ["path"] = "blob.bin",
                ["offset"] = offset,
                ["max_bytes"] = 50,
            }, new ToolCtx());
            Assert.False(Js.Truthy(r["isError"]));
            var j = ParseToolJson(r);
            var chunk = Convert.FromBase64String(Js.Str(j["base64"]));
            got.Write(chunk, 0, chunk.Length);
            if (Js.Truthy(j["eof"])) break;
            offset = (long)Js.Num(j["next_offset"]);
        }
        Assert.Equal(raw, got.ToArray());
    }

    [Fact]
    public async Task MakeZip_and_ExtractZip_roundtrip_and_block_zip_slip_and_zip_bomb()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();
        env.S.FullAccess = true;

        var srcDir = Path.Combine(env.ROOT, "srcpkg");
        Directory.CreateDirectory(Path.Combine(srcDir, "sub"));
        File.WriteAllText(Path.Combine(srcDir, "a.txt"), "hello-a");
        File.WriteAllText(Path.Combine(srcDir, "sub", "b.txt"), "hello-b");

        var mk = await env.CallTool("make_zip", new JsonObject
        {
            ["output_path"] = "archive.zip",
            ["sources"] = new JsonArray("srcpkg"),
        }, new ToolCtx());
        Assert.False(Js.Truthy(mk["isError"]), Js.Str(Js.Path(mk, "content", 0, "text")));
        var mkJ = ParseToolJson(mk);
        Assert.Equal(2, (int)Js.Num(mkJ["entries"]));

        var ex = await env.CallTool("extract_zip", new JsonObject
        {
            ["zip_path"] = "archive.zip",
            ["dest_dir"] = "outpkg",
        }, new ToolCtx());
        Assert.False(Js.Truthy(ex["isError"]), Js.Str(Js.Path(ex, "content", 0, "text")));
        Assert.Equal("hello-a", File.ReadAllText(Path.Combine(env.ROOT, "outpkg", "a.txt")));
        Assert.Equal("hello-b", File.ReadAllText(Path.Combine(env.ROOT, "outpkg", "sub", "b.txt")));

        // Zip-Slip protection: craft archive containing ../../evil.txt
        var slipZip = Path.Combine(env.ROOT, "slip.zip");
        using (var z = ZipFile.Open(slipZip, ZipArchiveMode.Create))
        {
            var e = z.CreateEntry("../../evil.txt");
            using var sw = new StreamWriter(e.Open(), Encoding.UTF8);
            sw.Write("pwned");
        }
        var slipRes = await env.CallTool("extract_zip", new JsonObject
        {
            ["zip_path"] = "slip.zip",
            ["dest_dir"] = "safe_out",
        }, new ToolCtx());
        Assert.True(Js.Truthy(slipRes["isError"]));
        Assert.Contains("zip-slip", Js.Str(Js.Path(slipRes, "content", 0, "text")), StringComparison.OrdinalIgnoreCase);

        // Zip-Bomb size cap enforcement
        var bombZip = Path.Combine(env.ROOT, "bomb.zip");
        using (var z = ZipFile.Open(bombZip, ZipArchiveMode.Create))
        {
            var e = z.CreateEntry("big.txt");
            using var sw = new StreamWriter(e.Open(), Encoding.UTF8);
            sw.Write(new string('A', 4096));
        }
        var bombRes = await env.CallTool("extract_zip", new JsonObject
        {
            ["zip_path"] = "bomb.zip",
            ["dest_dir"] = "bomb_out",
            ["max_bytes"] = 1024,
        }, new ToolCtx());
        Assert.True(Js.Truthy(bombRes["isError"]));
        Assert.Contains("max_bytes", Js.Str(Js.Path(bombRes, "content", 0, "text")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void WinScreenshot_window_parameter_is_declared_in_schema_and_OsTools()
    {
        var tools = File.ReadAllText(T.RepoFile("src/KeylessHarness/Resources/tools.json"));
        var os = File.ReadAllText(T.RepoFile("src/KeylessHarness/App.OsTools.cs"));
        Assert.Contains("\"read_file_base64\"", tools);
        Assert.Contains("\"write_file_base64\"", tools);
        Assert.Contains("\"make_zip\"", tools);
        Assert.Contains("\"extract_zip\"", tools);
        Assert.Contains("DwmGetWindowAttribute", os);
        Assert.Contains("PrintWindow", os);
        Assert.Contains("OrdinalIgnoreCase", os);
    }

    [Fact]
    public async Task Secret_config_file_is_blocked_in_read_file_base64_and_make_zip()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();
        env.args.AllowAnywhere = true;
        env.S.FullAccess = true;

        var readRes = await env.CallTool("read_file_base64", new JsonObject { ["path"] = env.CONFIG_FILE }, new ToolCtx());
        Assert.True(Js.Truthy(readRes["isError"]));
        Assert.Contains("secret token", Js.Str(Js.Path(readRes, "content", 0, "text")), StringComparison.OrdinalIgnoreCase);

        var zipRes = await env.CallTool("make_zip", new JsonObject
        {
            ["output_path"] = "leak.zip",
            ["sources"] = new JsonArray(env.CONFIG_FILE),
        }, new ToolCtx());
        Assert.True(Js.Truthy(zipRes["isError"]));
        Assert.Contains("secret token", Js.Str(Js.Path(zipRes, "content", 0, "text")), StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(env.ROOT, "leak.zip")));

        // Packing parent folder skips CONFIG_FILE silently instead of leaking it
        var dirZip = await env.CallTool("make_zip", new JsonObject
        {
            ["output_path"] = "cfgdir.zip",
            ["sources"] = new JsonArray(env.CONFIG_DIR),
        }, new ToolCtx());
        Assert.False(Js.Truthy(dirZip["isError"]), Js.Str(Js.Path(dirZip, "content", 0, "text")));
        using var z = ZipFile.OpenRead(Path.Combine(env.ROOT, "cfgdir.zip"));
        Assert.DoesNotContain(z.Entries, e => e.Name.Equals("config.json", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ExtractZip_prepass_prevents_partial_writes_and_records_undo_snapshot()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();
        env.S.FullAccess = true;

        var dest = Path.Combine(env.ROOT, "prepass_out");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "existing.txt"), "original");

        // Archive with first a new file, then a colliding existing.txt
        var zPath = Path.Combine(env.ROOT, "collide.zip");
        using (var z = ZipFile.Open(zPath, ZipArchiveMode.Create))
        {
            using (var sw = new StreamWriter(z.CreateEntry("first.txt").Open())) sw.Write("should-not-be-written");
            using (var sw = new StreamWriter(z.CreateEntry("existing.txt").Open())) sw.Write("replaced");
        }
        var failRes = await env.CallTool("extract_zip", new JsonObject
        {
            ["zip_path"] = "collide.zip",
            ["dest_dir"] = "prepass_out",
            ["overwrite"] = false,
        }, new ToolCtx());
        Assert.True(Js.Truthy(failRes["isError"]));
        Assert.False(File.Exists(Path.Combine(dest, "first.txt"))); // atomic pre-pass left zero partial files!

        // Overwrite records undo snapshot
        var okRes = await env.CallTool("extract_zip", new JsonObject
        {
            ["zip_path"] = "collide.zip",
            ["dest_dir"] = "prepass_out",
            ["overwrite"] = true,
        }, new ToolCtx());
        Assert.False(Js.Truthy(okRes["isError"]));
        Assert.Equal("replaced", File.ReadAllText(Path.Combine(dest, "existing.txt")));
        var lc = await env.CallTool("list_changes", new JsonObject(), new ToolCtx());
        Assert.Contains("existing.txt", Js.Str(Js.Path(lc, "content", 0, "text")));
    }
}
