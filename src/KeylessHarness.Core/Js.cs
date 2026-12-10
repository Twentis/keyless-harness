using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KeylessHarness.Core;

/// <summary>
/// Small helpers that give C# the JavaScript semantics the original program relied on:
/// truthiness, Number(), String(), JSON.stringify without escaping, base64url, timestamps.
/// </summary>
public static class Js
{
    public static readonly JsonSerializerOptions Opts = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static readonly JsonSerializerOptions Pretty = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, WriteIndented = true };
    public static readonly UTF8Encoding Utf8 = new(false);

    public static string Stringify(JsonNode n, bool pretty = false) => n is null ? "null" : n.ToJsonString(pretty ? Pretty : Opts);

    /// <summary>JSON array text from nodes that may already belong to another parent.</summary>
    public static string ArrayJson(IEnumerable<JsonNode> items) => "[" + string.Join(",", items.Select(i => Stringify(i))) + "]";

    public static JsonNode Parse(string text)
    {
        try { return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = false }); }
        catch { return null; }
    }

    public static JsonNode Clone(JsonNode n) => n?.DeepClone();

    public static bool IsString(JsonNode n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String;
    public static bool IsNumber(JsonNode n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number;
    public static bool IsBool(JsonNode n) => n is JsonValue v && (v.GetValueKind() == JsonValueKind.True || v.GetValueKind() == JsonValueKind.False);

    public static bool Truthy(JsonNode n)
    {
        if (n is null) return false;
        if (n is JsonValue v)
        {
            switch (v.GetValueKind())
            {
                case JsonValueKind.Null: case JsonValueKind.Undefined: case JsonValueKind.False: return false;
                case JsonValueKind.True: return true;
                case JsonValueKind.String: return v.GetValue<string>().Length > 0;
                case JsonValueKind.Number: { var d = NumberOf(v); return d != 0 && !double.IsNaN(d); }
            }
        }
        return true;
    }

    /// <summary>JavaScript Number(v). Missing values give NaN.</summary>
    public static double Num(JsonNode n)
    {
        if (n is null) return double.NaN;
        if (n is JsonValue v)
        {
            switch (v.GetValueKind())
            {
                case JsonValueKind.Number: return NumberOf(v);
                case JsonValueKind.True: return 1;
                case JsonValueKind.False: case JsonValueKind.Null: return 0;
                case JsonValueKind.String: return NumOfString(v.GetValue<string>());
            }
        }
        return double.NaN;
    }

    public static double NumberOf(JsonValue v)
    {
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        return double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture);
    }

    public static double NumOfString(string s)
    {
        s = (s ?? "").Trim();
        if (s.Length == 0) return 0;
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN;
    }

    /// <summary>The <c>Number(v) || fallback</c> idiom.</summary>
    public static double NumOr(JsonNode n, double fallback) { var d = Num(n); return d == 0 || double.IsNaN(d) ? fallback : d; }

    public static double Clamp(double v, double lo, double hi) => Math.Max(lo, Math.Min(v, hi));

    /// <summary>JavaScript String(v) (undefined/null give the fallback).</summary>
    public static string Str(JsonNode n, string fallback = "")
    {
        if (n is null) return fallback;
        if (n is JsonValue v)
        {
            switch (v.GetValueKind())
            {
                case JsonValueKind.String: return v.GetValue<string>();
                case JsonValueKind.True: return "true";
                case JsonValueKind.False: return "false";
                case JsonValueKind.Null: return fallback;
                case JsonValueKind.Number: return NumStr(NumberOf(v));
            }
        }
        if (n is JsonArray a) return string.Join(",", a.Select(x => Str(x)));
        return "[object Object]";
    }

    /// <summary>String value only when the node is a JSON string; null otherwise.</summary>
    public static string StrOrNull(JsonNode n) => IsString(n) ? n.GetValue<string>() : null;

    public static string NumStr(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (d == Math.Floor(d) && Math.Abs(d) < 1e21) return ((decimal)d).ToString(CultureInfo.InvariantCulture);
        return d.ToString("R", CultureInfo.InvariantCulture);
    }

    public static bool Bool(JsonNode n) => Truthy(n);

    public static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static string Iso(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    public static string IsoNow() => Iso(Now());
    public static long? ParseIso(string s) => DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d.ToUnixTimeMilliseconds() : null;
    /// <summary>new Date(t).toISOString().slice(0, 10)</summary>
    public static string Day(long ms) => Iso(ms)[..10];
    public static string Month(long ms) => Iso(ms)[..7];

    public static string ToLocale(double n) => n.ToString("#,0", CultureInfo.InvariantCulture);

    public static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static string B64Url(string s) => B64Url(Utf8.GetBytes(s));
    public static byte[] FromB64Url(string s)
    {
        s = (s ?? "").Replace('-', '+').Replace('_', '/');
        // Node's base64url decoder is lenient: stray characters are ignored
        var sb = new StringBuilder(s.Length + 3);
        foreach (var ch in s) if (char.IsLetterOrDigit(ch) && ch < 128 || ch == '+' || ch == '/') sb.Append(ch);
        while (sb.Length % 4 != 0) sb.Append('=');
        return Convert.FromBase64String(sb.ToString());
    }
    public static string FromB64UrlText(string s) => Utf8.GetString(FromB64Url(s));

    public static string RandomB64Url(int bytes) => B64Url(RandomNumberGenerator.GetBytes(bytes));
    public static string RandomHex(int bytes) => Convert.ToHexString(RandomNumberGenerator.GetBytes(bytes)).ToLowerInvariant();

    public static string Sha256Hex(string s) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(s ?? ""))).ToLowerInvariant();

    public static bool SafeEqual(string a, string b)
    {
        var x = Utf8.GetBytes(a ?? ""); var y = Utf8.GetBytes(b ?? "");
        return x.Length == y.Length && CryptographicOperations.FixedTimeEquals(x, y);
    }

    /// <summary>Math.random().toString(36).slice(2, 8)</summary>
    public static string ShortId()
    {
        const string a = "0123456789abcdefghijklmnopqrstuvwxyz";
        var b = RandomNumberGenerator.GetBytes(6);
        var sb = new StringBuilder();
        foreach (var x in b) sb.Append(a[x % 36]);
        return sb.ToString();
    }

    public static string Base36(long v)
    {
        const string a = "0123456789abcdefghijklmnopqrstuvwxyz";
        if (v == 0) return "0";
        var sb = new StringBuilder();
        while (v > 0) { sb.Insert(0, a[(int)(v % 36)]); v /= 36; }
        return sb.ToString();
    }

    public static string Slice(string s, int start, int end = int.MaxValue)
    {
        s ??= "";
        if (start < 0) start = Math.Max(0, s.Length + start);
        if (end < 0) end = Math.Max(0, s.Length + end);
        start = Math.Min(start, s.Length); end = Math.Min(end, s.Length);
        return end <= start ? "" : s[start..end];
    }

    public static JsonObject Obj(params (string k, JsonNode v)[] kv)
    {
        var o = new JsonObject();
        foreach (var (k, v) in kv) o[k] = v;
        return o;
    }

    public static JsonArray Arr(IEnumerable<JsonNode> items) { var a = new JsonArray(); foreach (var i in items) a.Add(i); return a; }
    public static JsonArray StrArr(IEnumerable<string> items) => Arr(items.Select(i => (JsonNode)JsonValue.Create(i)));

    public static JsonObject AsObj(JsonNode n) => n as JsonObject;
    public static JsonNode Get(JsonNode n, string key) => n is JsonObject o && o.TryGetPropertyValue(key, out var v) ? v : null;
    public static JsonNode Path(JsonNode n, params object[] keys)
    {
        foreach (var k in keys)
        {
            if (n is null) return null;
            n = k is int i ? (n is JsonArray a && i < a.Count ? a[i] : null) : Get(n, (string)k);
        }
        return n;
    }

    public static async Task WriteAllTextPrivate(string path, string text)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, text, Utf8);
        SetPrivate(path);
    }

    public static void WriteAllTextPrivateSync(string path, string text)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, Utf8);
        SetPrivate(path);
    }

    public static void SetPrivate(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
    }
}

/// <summary>The command-line option parser shared by the owner's tools (<c>--name value</c> pairs are taken out of argv).</summary>
public sealed class Cli
{
    public readonly List<string> Argv;
    public Cli(IEnumerable<string> argv) { Argv = argv.ToList(); }
    public string Opt(string name, string def)
    {
        var i = Argv.IndexOf(name);
        if (i < 0) return def;
        var v = i + 1 < Argv.Count ? Argv[i + 1] : null;
        Argv.RemoveRange(i, Math.Min(2, Argv.Count - i));
        return v;
    }
    public string At(int i) => i < Argv.Count ? Argv[i] : null;
}
