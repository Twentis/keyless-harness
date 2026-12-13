using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using KeylessHarness.Core;

namespace KeylessHarness;

/// <summary>
/// Localization: one Russian dictionary (Resources/ru.json, "English" -> "Русский") and the
/// places that use it. The language comes from --lang, KEYLESS_LANG or the "lang" setting;
/// without one, a Russian Windows/macOS/Linux starts in Russian.
/// </summary>
public static class Loc
{
    /// <summary>"en" or "ru".</summary>
    public static string Lang = "en";
    public static bool Ru => Lang == "ru";

    /// <summary>The Tag of a TextBlock whose text is data (a name, a path, a title), not program text: <see cref="Walk"/> leaves it as it is.</summary>
    public const string RawTag = "i18n:raw";

    static Dictionary<string, string> _dict;
    static Dictionary<string, string> Dict => _dict ??= Load();

    static Dictionary<string, string> Load()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (Js.Parse(Embedded.Text("i18n/ru.json") ?? "{}") is not JsonObject o) return d;
            foreach (var kv in o)
                if (kv.Value is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrEmpty(s)) d[kv.Key] = s;
        }
        catch { }
        return d;
    }

    /// <summary>Translates a whole user-facing string; anything unknown stays as it is.</summary>
    public static string T(string en)
    {
        if (!Ru || string.IsNullOrEmpty(en)) return en;
        return Dict.TryGetValue(en, out var ru) ? ru : en;
    }

    /// <summary>Like <see cref="T"/>, with placeholders: Loc.F("{0} files", n).</summary>
    public static string F(string en, params object[] args)
    {
        var f = T(en);
        try { return string.Format(f, args); } catch { return f; }
    }

    /// <summary>The dictionary for the web UI (inside a script tag, so "<" + "/" is escaped). Empty unless the language is Russian: an English page has nothing to translate.</summary>
    public static string Json => !Ru ? "{}" : (Embedded.Text("i18n/ru.json") ?? "{}").Replace("</", "<\\/");

    /// <summary>Line-by-line translation for blocks of text: --help, console panels.</summary>
    public static string Block(string text)
    {
        if (!Ru || string.IsNullOrEmpty(text)) return text;
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var cr = lines[i].EndsWith('\r');
            var body = cr ? lines[i][..^1] : lines[i];
            var indent = body.Length - body.TrimStart().Length;
            lines[i] = body[..indent] + T(body[indent..]) + (cr ? "\r" : "");
        }
        return string.Join("\n", lines);
    }

    /// <summary>Translates the visible text of an already built window. Safe to call twice.</summary>
    public static void Walk(Visual root)
    {
        if (!Ru || root == null) return;
        try
        {
            switch (root)
            {
                case Window w when !string.IsNullOrEmpty(w.Title): w.Title = T(w.Title); break;
                case TextBlock { Tag: RawTag }: break;
                case TextBlock t when !string.IsNullOrEmpty(t.Text): t.Text = T(t.Text); break;
                case ContentControl c when c.Content is string s: c.Content = T(s); break;
                case TextBox tb when tb.Watermark is string wm: tb.Watermark = T(wm); break;
            }
            if (root is Control ctl && ToolTip.GetTip(ctl) is string tip) ToolTip.SetTip(ctl, T(tip));
            foreach (var child in root.GetVisualChildren()) Walk(child);
        }
        catch { }
    }

    /// <summary>--lang/KEYLESS_LANG/"lang" setting, else the system language.</summary>
    public static string Pick(string asked, string configured)
    {
        foreach (var v in new[] { asked, configured }) if (Normalize(v) is { } n) return n;
        return SystemLang();
    }

    // The program is built with InvariantGlobalization, so CultureInfo knows nothing about the system:
    // ask Windows for its UI language, and read LANG/LC_ALL elsewhere.
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern ushort GetUserDefaultUILanguage();

    static string SystemLang()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                const int LANG_RUSSIAN = 0x19;
                if ((GetUserDefaultUILanguage() & 0x3FF) == LANG_RUSSIAN) return "ru";
            }
            else
            {
                var l = Environment.GetEnvironmentVariable("LC_ALL") ?? Environment.GetEnvironmentVariable("LC_MESSAGES") ?? Environment.GetEnvironmentVariable("LANG") ?? "";
                if (l.StartsWith("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
            }
        }
        catch { }
        return "en";
    }

    static string Normalize(string v)
    {
        v = (v ?? "").Trim().ToLowerInvariant();
        if (v.StartsWith("ru")) return "ru";
        if (v.StartsWith("en")) return "en";
        return null;
    }
}
