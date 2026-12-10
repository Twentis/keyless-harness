using System.Reflection;
using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness;

/// <summary>
/// Everything the program carries inside itself: the web UI, the agent prompt, the tool schemas,
/// the built-in skills and — in release builds made by tools/KeylessHarness.Build — the release marker.
/// </summary>
public static class Embedded
{
    static readonly Assembly Asm = typeof(Embedded).Assembly;

    public static string Text(string name)
    {
        using var s = Asm.GetManifestResourceStream(name);
        if (s == null) return null;
        using var r = new StreamReader(s, Js.Utf8);
        return r.ReadToEnd();
    }

    public static byte[] Bytes(string name)
    {
        using var s = Asm.GetManifestResourceStream(name);
        if (s == null) return null;
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    public static IEnumerable<string> Names(string prefix) =>
        Asm.GetManifestResourceNames().Where(n => n.Replace('\\', '/').StartsWith(prefix, StringComparison.Ordinal));

    static JsonObject _config;
    /// <summary>embedded.json: { release } or empty in development builds.</summary>
    public static JsonObject Config => _config ??= (Js.Parse(Text("embedded.json") ?? "{}") as JsonObject) ?? new JsonObject();

    /// <summary>A packed release (the counterpart of Node's single executable application).</summary>
    public static bool Release => Js.Truthy(Config["release"]);

    public static readonly string AgentPrompt = Text("AgentPrompt.md") ?? "";

    /// <summary>Unpacks the built-in skills; done on every start so they always match the program version.</summary>
    public static void UnpackSkills(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        foreach (var name in Names("skills/"))
        {
            var rel = name.Replace('\\', '/')["skills/".Length..];
            var abs = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
                File.WriteAllBytes(abs, Bytes(name));
            }
            catch { }
        }
    }
}
