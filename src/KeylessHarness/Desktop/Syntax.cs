using System.Text.RegularExpressions;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using static KeylessHarness.Desktop.UiKit;

namespace KeylessHarness.Desktop;

/// <summary>
/// A small dependency-free syntax highlighter for the desktop UI. It is a port of the web UI's highlighter
/// (Web/ui.html, "code view"), so code looks the same in the browser and in the window.
/// Token classes: c comment, s string, n number, l literal, k keyword, f function, t type, p property, m meta.
/// </summary>
public static class Syntax
{
    public readonly record struct Tok(string Text, string Cls);

    sealed class Grammar
    {
        public Regex Re;
        public HashSet<string> Kw;
        public bool Ci;
        public bool Xml;
    }

    static HashSet<string> Words(string s) => new(s.Split(' ', StringSplitOptions.RemoveEmptyEntries));

    static readonly HashSet<string> LIT = Words("true false null undefined None True False nil NaN Infinity this self super");
    const string NUM = @"\b(?:0[xX][\da-fA-F_]+|0[bB][01_]+|\d[\d_]*(?:\.[\d_]+)?(?:[eE][+-]?\d+)?)\w*";
    const string DQ = @"""(?:\\[\s\S]|[^""\\\n])*""";
    const string SQ = @"'(?:\\[\s\S]|[^'\\\n])*'";
    const string END = @"(?![\s\S])";
    const string SLASH = @"//[^\n]*|/\*[\s\S]*?(?:\*/|" + END + ")";
    const string REGEX = @"(?<=(?:^|[=(,:;!&|?{\[\n]|\breturn|\btypeof)[ \t]*)/(?![/*\s])(?:\\.|\[(?:\\.|[^\]\\\n])*\]|[^/\\\n])+/[dgimsuvy]*";
    const RegexOptions RO = RegexOptions.Multiline | RegexOptions.CultureInvariant;

    static Grammar Lang(string c, string s, string kw, string m = "", bool ci = false) => new()
    {
        Re = new Regex($"(?<c>{c})|(?<s>{s}){(m.Length > 0 ? $"|(?<m>{m})" : "")}|(?<n>{NUM})|(?<w>[A-Za-z_$][\\w$]*)", RO),
        Kw = Words(kw),
        Ci = ci,
    };

    const string C_KW = "abstract as assert auto base bool boolean break byte case catch chan char checked class const constexpr continue data default defer delegate delete do double dynamic else enum event explicit export extends extern final finally fixed float fn for foreach friend func fun function get go goto if implements implicit import in init inline instanceof int interface internal is let lock long map match nameof namespace native new object operator out override package params partial private protected public range readonly record ref required return sealed select set short signed sizeof static string struct switch synchronized template throw throws try type typedef typename uint ulong union unsigned use using val var virtual void volatile when where while yield async await";

    static readonly Dictionary<string, Grammar> G = new()
    {
        ["js"] = Lang(SLASH, $"{REGEX}|{DQ}|{SQ}|`(?:\\\\[\\s\\S]|[^`\\\\])*`", "abstract as async await break case catch class const continue debugger declare default delete do else enum export extends finally for from function get if implements import in instanceof interface keyof let namespace new of private protected public readonly return set static switch throw try type typeof var void while with yield", @"@[\w.]+"),
        ["c"] = Lang(SLASH, $"{DQ}|{SQ}", C_KW, @"^[ \t]*#[ \t]*[a-z]+|@\w+"),
        ["rs"] = Lang(SLASH, $@"{DQ}|'(?:\\.|[^'\\\n])'", "as async await break const continue crate dyn else enum extern fn for if impl in let loop match mod move mut pub ref return static struct trait type unsafe use where while", @"#!?\[[^\]\n]*\]|'[a-z_]\w*"),
        ["py"] = Lang(@"#[^\n]*", $@"(?:\b[rRbBfFuU]{{1,2}})?(?:""""""[\s\S]*?(?:""""""|{END})|'''[\s\S]*?(?:'''|{END})|{DQ}|{SQ})", "and as assert async await break case class continue def del elif else except finally for from global if import in is lambda match nonlocal not or pass raise return try while with yield", @"^[ \t]*@[\w.]+"),
        ["sh"] = Lang(@"(?<![\w$\\{])#[^\n]*", @"""(?:\\[\s\S]|[^""\\])*""|'[^']*'", "if then else elif fi for while until do done case esac in function return exit export local readonly set unset source echo cd param begin end process foreach", @"\$\{[^}\n]*\}|\$(?:\w+|[@#?*!$-])"),
        ["rb"] = Lang(@"#[^\n]*", $"{DQ}|{SQ}", "alias and begin break case class def do else elsif end ensure for if in module next not or redo require rescue retry return then unless until when while yield", @"@{1,2}\w+"),
        ["lua"] = Lang($@"--\[\[[\s\S]*?(?:\]\]|{END})|--[^\n]*", $"{DQ}|{SQ}", "and break do else elseif end for function goto if in local not or repeat return then until while"),
        ["sql"] = Lang($@"--[^\n]*|/\*[\s\S]*?(?:\*/|{END})", $"'(?:''|[^'])*'|{DQ}", "add all alter and as asc begin between by case check column commit constraint create database default delete desc distinct drop else end exists foreign from group having if in index inner insert into is join key left like limit not on or order outer primary references right rollback select set table then union unique update values view when where with", "", true),
        ["json"] = new() { Re = new Regex($@"(?<p>{DQ}(?=\s*:))|(?<s>{DQ})|(?<c>{SLASH})|(?<n>-?{NUM})|(?<w>[A-Za-z_]\w*)", RO) },
        ["conf"] = new() { Re = new Regex($@"(?<c>(?<![^\s])[#;][^\n]*)|(?<m>^\[[^\]\n]+\])|(?<p>^[ \t-]*[\w.""'-]+(?=[ \t]*[:=](?:\s|$)))|(?<s>{DQ}|{SQ})|(?<n>{NUM})|(?<w>[A-Za-z_]\w*)", RO) },
        ["css"] = new() { Re = new Regex($@"(?<c>/\*[\s\S]*?(?:\*/|{END}))|(?<s>{DQ}|{SQ})|(?<m>@[\w-]+|#[\da-fA-F]{{3,8}}\b)|(?<p>(?<=[{{;]\s*|^\s*)[\w-]+(?=\s*:))|(?<n>-?\d*\.?\d+[a-z%]*)", RO) },
        ["md"] = new() { Re = new Regex(@"(?<k>^#{1,6} [^\n]*)|(?<c>^```[^\n]*)|(?<s>`[^`\n]+`)|(?<m>\*\*[^*\n]+\*\*)|(?<p>\[[^\]\n]+\]\([^)\n]+\))", RO) },
        ["xml"] = new() { Xml = true },
    };

    static readonly Dictionary<string, string> EXT = new()
    {
        ["js"] = "js", ["mjs"] = "js", ["cjs"] = "js", ["jsx"] = "js", ["ts"] = "js", ["tsx"] = "js",
        ["py"] = "py", ["pyw"] = "py",
        ["java"] = "c", ["kt"] = "c", ["kts"] = "c", ["c"] = "c", ["h"] = "c", ["cc"] = "c", ["cpp"] = "c", ["hpp"] = "c", ["cs"] = "c", ["go"] = "c", ["php"] = "c", ["swift"] = "c", ["dart"] = "c", ["scala"] = "c", ["groovy"] = "c", ["gradle"] = "c",
        ["rs"] = "rs", ["sh"] = "sh", ["bash"] = "sh", ["zsh"] = "sh", ["ps1"] = "sh", ["bat"] = "sh", ["cmd"] = "sh", ["dockerfile"] = "sh", ["makefile"] = "sh",
        ["rb"] = "rb", ["lua"] = "lua", ["luau"] = "lua", ["sql"] = "sql", ["json"] = "json", ["jsonc"] = "json",
        ["html"] = "xml", ["htm"] = "xml", ["xml"] = "xml", ["svg"] = "xml", ["vue"] = "xml", ["csproj"] = "xml", ["props"] = "xml", ["xaml"] = "xml", ["axaml"] = "xml",
        ["css"] = "css", ["scss"] = "css", ["less"] = "css",
        ["yml"] = "conf", ["yaml"] = "conf", ["toml"] = "conf", ["ini"] = "conf", ["cfg"] = "conf", ["conf"] = "conf", ["env"] = "conf", ["properties"] = "conf",
        ["md"] = "md",
    };
    static readonly Dictionary<string, string> ALIAS = new()
    {
        ["javascript"] = "js", ["typescript"] = "ts", ["python"] = "py", ["shell"] = "sh", ["console"] = "sh", ["powershell"] = "ps1", ["pwsh"] = "ps1",
        ["c++"] = "cpp", ["c#"] = "cs", ["csharp"] = "cs", ["golang"] = "go", ["rust"] = "rs", ["ruby"] = "rb", ["kotlin"] = "kt", ["markdown"] = "md", ["yml"] = "yaml",
    };
    static readonly Dictionary<string, string> LNAME = new()
    {
        ["js"] = "JavaScript", ["mjs"] = "JavaScript", ["cjs"] = "JavaScript", ["jsx"] = "JSX", ["ts"] = "TypeScript", ["tsx"] = "TSX", ["py"] = "Python", ["java"] = "Java", ["kt"] = "Kotlin",
        ["c"] = "C", ["h"] = "C", ["cpp"] = "C++", ["cs"] = "C#", ["go"] = "Go", ["rs"] = "Rust", ["php"] = "PHP", ["rb"] = "Ruby", ["sh"] = "Shell", ["bash"] = "Shell", ["ps1"] = "PowerShell",
        ["json"] = "JSON", ["html"] = "HTML", ["htm"] = "HTML", ["xml"] = "XML", ["svg"] = "SVG", ["css"] = "CSS", ["yml"] = "YAML", ["yaml"] = "YAML", ["toml"] = "TOML", ["md"] = "Markdown",
        ["sql"] = "SQL", ["swift"] = "Swift", ["lua"] = "Lua", ["luau"] = "Luau", ["dockerfile"] = "Dockerfile", ["makefile"] = "Makefile", ["csproj"] = "MSBuild", ["diff"] = "Diff", ["patch"] = "Diff",
    };

    /// <summary>A file path or a ``` fence tag → (grammar key or null, language name).</summary>
    public static (string g, string label) LangOf(string name)
    {
        var s = (name ?? "").Trim();
        var slash = Math.Max(s.LastIndexOf('/'), s.LastIndexOf('\\'));
        var b = (slash >= 0 ? s[(slash + 1)..] : s).ToLowerInvariant();
        var ext = b.Contains('.') ? b[(b.LastIndexOf('.') + 1)..] : b;
        if (ALIAS.TryGetValue(ext, out var al)) ext = al;
        var g = EXT.TryGetValue(ext, out var gg) ? gg : null;
        var label = LNAME.TryGetValue(ext, out var ln) ? ln : g != null ? ext.ToUpperInvariant() : "";
        return (g, label);
    }

    public static bool IsDiff(string fence) => fence?.Trim().ToLowerInvariant() is "diff" or "patch";

    /// <summary>Splits code into highlighted tokens. Unknown languages and very large inputs come back as one plain token.</summary>
    public static List<Tok> Tokens(string code, string g)
    {
        code ??= "";
        var list = new List<Tok>();
        if (g == null || !G.TryGetValue(g, out var L) || code.Length > 150_000) { list.Add(new Tok(code, "")); return list; }
        try
        {
            if (L.Xml) { Xml(code, list); return list; }
            Run(code, L, list);
        }
        catch (RegexMatchTimeoutException) { list.Clear(); list.Add(new Tok(code, "")); }
        return list;
    }

    static void Run(string code, Grammar L, List<Tok> list)
    {
        int last = 0;
        foreach (Match m in L.Re.Matches(code))
        {
            if (m.Length == 0) continue;
            var t = m.Value;
            string cls = m.Groups["c"].Success ? "c" : m.Groups["s"].Success ? "s" : m.Groups["n"].Success ? "n"
                : Has(m, "m") ? "m" : Has(m, "p") ? "p" : Has(m, "k") ? "k" : "";
            if (m.Groups["w"].Success)
            {
                var end = m.Index + t.Length;
                var after = code.Substring(end, Math.Min(3, code.Length - end));
                cls = L.Kw != null && L.Kw.Contains(L.Ci ? t.ToLowerInvariant() : t) ? "k"
                    : LIT.Contains(t) ? "l"
                    : Regex.IsMatch(after, @"^\s*\(") ? "f"
                    : Regex.IsMatch(t, @"^[A-Z]\w*[a-z]") ? "t" : "";
            }
            if (m.Index > last) list.Add(new Tok(code[last..m.Index], ""));
            list.Add(new Tok(t, cls));
            last = m.Index + t.Length;
        }
        if (last < code.Length) list.Add(new Tok(code[last..], ""));
    }

    static bool Has(Match m, string name) { var gr = m.Groups[name]; return gr != null && gr.Success; }

    static readonly Regex XmlRe = new(@"(?<c><!--[\s\S]*?(?:-->|(?![\s\S])))|(?<e><(?<en>script|style)\b[^<>]*>)(?<in>[\s\S]*?)(?=</\k<en>\s*>|(?![\s\S]))|(?<t></?[A-Za-z!?][^<>]*>?)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex TagRe = new(@"(^</?[\w:.!?-]*)|(""[^""]*""|'[^']*')|([\w:@.-]+)(?==)|([^""'\s=]+|\s+|=)", RegexOptions.CultureInvariant);

    static void Tag(string t, List<Tok> list)
    {
        foreach (Match m in TagRe.Matches(t))
            list.Add(new Tok(m.Value, m.Groups[1].Success ? "k" : m.Groups[2].Success ? "s" : m.Groups[3].Success ? "p" : ""));
    }

    static void Xml(string code, List<Tok> list)
    {
        int last = 0;
        foreach (Match m in XmlRe.Matches(code))
        {
            if (m.Length == 0) continue;
            if (m.Index > last) list.Add(new Tok(code[last..m.Index], ""));
            if (m.Groups["c"].Success) list.Add(new Tok(m.Value, "c"));
            else if (m.Groups["e"].Success)
            {
                Tag(m.Groups["e"].Value, list);
                list.AddRange(Tokens(m.Groups["in"].Value, m.Groups["en"].Value.Equals("style", StringComparison.OrdinalIgnoreCase) ? "css" : "js"));
            }
            else Tag(m.Value, list);
            last = m.Index + m.Length;
        }
        if (last < code.Length) list.Add(new Tok(code[last..], ""));
    }

    /// <summary>The tokens of the code, split into lines (a token that spans lines is cut at every line break).</summary>
    public static List<List<Tok>> Lines(string code, string g)
    {
        var lines = new List<List<Tok>> { new() };
        foreach (var t in Tokens((code ?? "").Replace("\r\n", "\n").Replace('\r', '\n'), g))
        {
            var parts = t.Text.Split('\n');
            for (int i = 0; i < parts.Length; i++)
            {
                if (i > 0) lines.Add(new List<Tok>());
                if (parts[i].Length > 0) lines[^1].Add(new Tok(parts[i], t.Cls));
            }
        }
        return lines;
    }

    // ── Colours (mutable SolidColorBrush so dark/light themes keep syntax contrast legible) ──
    public static readonly IBrush Comment = B("#7D8590");
    public static readonly IBrush Str = B("#A5D6FF");
    public static readonly IBrush Num = B("#79C0FF");
    public static readonly IBrush Keyword = B("#FF7B72");
    public static readonly IBrush Func = B("#D2A8FF");
    public static readonly IBrush Type = B("#FFA657");
    public static readonly IBrush Prop = B("#7EE787");
    public static readonly IBrush Meta = B("#F2CC60");
    public static readonly IBrush InlineCode = B("#F0C987");

    public static void ApplyPalette(bool light)
    {
        static void Set(IBrush b, string hex) { if (b is SolidColorBrush sb) sb.Color = Avalonia.Media.Color.Parse(hex); }
        Set(Comment,    light ? "#6E7781" : "#7D8590");
        Set(Str,        light ? "#0A3069" : "#A5D6FF");
        Set(Num,        light ? "#0550AE" : "#79C0FF");
        Set(Keyword,    light ? "#CF222E" : "#FF7B72");
        Set(Func,       light ? "#8250DF" : "#D2A8FF");
        Set(Type,       light ? "#953800" : "#FFA657");
        Set(Prop,       light ? "#116329" : "#7EE787");
        Set(Meta,       light ? "#7C5800" : "#F2CC60");
        Set(InlineCode, light ? "#7C4A03" : "#F0C987");
    }

    public static IBrush BrushOf(string cls, IBrush plain = null) => cls switch
    {
        "c" => Comment,
        "s" => Str,
        "n" or "l" => Num,
        "k" => Keyword,
        "f" => Func,
        "t" => Type,
        "p" => Prop,
        "m" => Meta,
        _ => plain ?? Text,
    };

    public static Run RunOf(Tok t, IBrush plain = null)
    {
        var r = new Run(t.Text) { Foreground = BrushOf(t.Cls, plain) };
        if (t.Cls == "c") r.FontStyle = FontStyle.Italic;
        return r;
    }

    /// <summary>Adds highlighted runs to an inline collection; lines are separated by LineBreak.</summary>
    public static void Fill(InlineCollection inl, List<List<Tok>> lines, IBrush plain = null)
    {
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0) inl.Add(new LineBreak());
            foreach (var t in lines[i]) inl.Add(RunOf(t, plain));
        }
    }
}
