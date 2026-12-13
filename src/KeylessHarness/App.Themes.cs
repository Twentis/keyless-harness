using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;
using KeylessHarness.Desktop;
using Microsoft.AspNetCore.Http;

namespace KeylessHarness;

/// <summary>
/// P-8: Custom theme studio — saved user themes (~/.keyless/themes/&lt;id&gt;.json), luminance-aware derived
/// palette tokens, HTTP /api/themes/* endpoints and MCP chat tools (list_themes, manage_theme).
/// </summary>
public partial class App
{
    public sealed class UserTheme
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Base { get; set; } = "keyless";
        public Dictionary<string, string> Colors { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public string Css { get; set; } = "";
        public long UpdatedAt { get; set; }
    }

    static readonly Regex ThemeIdRe = new(@"^[a-z0-9][a-z0-9_-]{0,39}$", RegexOptions.Compiled);
    static readonly Regex Hex3Re = new(@"^#([0-9a-fA-F]{3})$", RegexOptions.Compiled);
    static readonly Regex Hex6Re = new(@"^#([0-9a-fA-F]{6})$", RegexOptions.Compiled);

    static readonly string[] AllowedThemeTokens =
    {
        "bg", "side", "panel", "panel2", "term", "hover",
        "text", "muted", "faint",
        "accent", "accent-hi", "accent-ink", "accent-bg", "accent-line",
        "edge", "edge2", "line", "line2",
        "ok", "warn", "bad",
    };

    static readonly HashSet<string> AllowedThemeTokenSet = new(AllowedThemeTokens, StringComparer.OrdinalIgnoreCase);

    static readonly (string id, string label, Dictionary<string, string> colors)[] BuiltInThemeDefs =
    {
        ("keyless", "Keyless (#C3C6D7)", new(StringComparer.OrdinalIgnoreCase) { ["bg"] = "#060608", ["side"] = "#09090C", ["panel"] = "#111115", ["text"] = "#F5F5F7", ["accent"] = "#C3C6D7", ["edge"] = "#1F1F26", ["ok"] = "#3FD68A", ["warn"] = "#F5B83D", ["bad"] = "#F47272" }),
        ("mono", "Pure Monochrome", new(StringComparer.OrdinalIgnoreCase) { ["bg"] = "#000000", ["side"] = "#070707", ["panel"] = "#111111", ["text"] = "#FFFFFF", ["accent"] = "#EAEAEA", ["edge"] = "#262626", ["ok"] = "#3FD68A", ["warn"] = "#F5B83D", ["bad"] = "#F47272" }),
        ("slate", "Midnight Slate", new(StringComparer.OrdinalIgnoreCase) { ["bg"] = "#0B1120", ["side"] = "#0F172A", ["panel"] = "#162033", ["text"] = "#F1F5F9", ["accent"] = "#38BDF8", ["edge"] = "#24344D", ["ok"] = "#34D399", ["warn"] = "#FBBF24", ["bad"] = "#F87171" }),
        ("light", "Light / Paper", new(StringComparer.OrdinalIgnoreCase) { ["bg"] = "#FAFAFB", ["side"] = "#F2F3F6", ["panel"] = "#FFFFFF", ["text"] = "#111318", ["accent"] = "#3B5BDB", ["edge"] = "#E2E4EC", ["ok"] = "#1F9D55", ["warn"] = "#C27803", ["bad"] = "#D64545" }),
        ("hc", "High Contrast", new(StringComparer.OrdinalIgnoreCase) { ["bg"] = "#000000", ["side"] = "#000000", ["panel"] = "#0C0C0C", ["text"] = "#FFFFFF", ["accent"] = "#FFE066", ["edge"] = "#666666", ["ok"] = "#52FF99", ["warn"] = "#FFD43B", ["bad"] = "#FF6B6B" }),
        ("nord", "Nord", new(StringComparer.OrdinalIgnoreCase) { ["bg"] = "#242933", ["side"] = "#2E3440", ["panel"] = "#3B4252", ["text"] = "#ECEFF4", ["accent"] = "#88C0D0", ["edge"] = "#4C566A", ["ok"] = "#A3BE8C", ["warn"] = "#EBCB8B", ["bad"] = "#BF616A" }),
        ("catppuccin", "Catppuccin Mocha", new(StringComparer.OrdinalIgnoreCase) { ["bg"] = "#11111B", ["side"] = "#181825", ["panel"] = "#1E1E2E", ["text"] = "#CDD6F4", ["accent"] = "#B4BEFE", ["edge"] = "#313244", ["ok"] = "#A6E3A1", ["warn"] = "#F9E2AF", ["bad"] = "#F38BA8" }),
    };

    static readonly HashSet<string> BuiltInThemeIds = new(BuiltInThemeDefs.Select(x => x.id), StringComparer.OrdinalIgnoreCase);

    string ThemesDir => Path.Combine(CONFIG_DIR, "themes");

    public static bool IsBuiltInTheme(string id) => !string.IsNullOrWhiteSpace(id) && BuiltInThemeIds.Contains(id.Trim());

    public static string NormalizeThemeId(string raw)
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0) return "";
        s = Regex.Replace(s, @"[^a-z0-9_-]+", "-").Trim('-', '_');
        if (s.Length > 40) s = s[..40].TrimEnd('-', '_');
        return ThemeIdRe.IsMatch(s) ? s : "";
    }

    public static string NormalizeHexColor(string raw)
    {
        var s = (raw ?? "").Trim();
        var m6 = Hex6Re.Match(s);
        if (m6.Success) return "#" + m6.Groups[1].Value.ToUpperInvariant();
        var m3 = Hex3Re.Match(s);
        if (m3.Success)
        {
            var g = m3.Groups[1].Value.ToUpperInvariant();
            return $"#{g[0]}{g[0]}{g[1]}{g[1]}{g[2]}{g[2]}";
        }
        return null;
    }

    static (int r, int g, int b) ParseRgb(string hex)
    {
        var h = NormalizeHexColor(hex) ?? "#000000";
        return (
            int.Parse(h.AsSpan(1, 2), NumberStyles.HexNumber),
            int.Parse(h.AsSpan(3, 2), NumberStyles.HexNumber),
            int.Parse(h.AsSpan(5, 2), NumberStyles.HexNumber));
    }

    static string FormatRgb(int r, int g, int b)
        => $"#{Math.Clamp(r, 0, 255):X2}{Math.Clamp(g, 0, 255):X2}{Math.Clamp(b, 0, 255):X2}";

    public static double ColorLuminance(string hex)
    {
        var (r, g, b) = ParseRgb(hex);
        return (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
    }

    public static string MixHex(string a, string b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        var (ar, ag, ab) = ParseRgb(a);
        var (br, bg, bb) = ParseRgb(b);
        return FormatRgb(
            (int)Math.Round(ar + (br - ar) * t),
            (int)Math.Round(ag + (bg - ag) * t),
            (int)Math.Round(ab + (bb - ab) * t));
    }

    /// <summary>Expands a theme's core/partial colors into a complete harmonious token map (dark- or light-aware).</summary>
    public static Dictionary<string, string> ResolveThemeTokens(string basePreset, IDictionary<string, string> overrides)
    {
        var bDef = BuiltInThemeDefs.FirstOrDefault(x => string.Equals(x.id, basePreset, StringComparison.OrdinalIgnoreCase));
        var seed = bDef.colors ?? BuiltInThemeDefs[0].colors;
        var map = new Dictionary<string, string>(seed, StringComparer.OrdinalIgnoreCase);
        if (overrides != null)
        {
            foreach (var kv in overrides)
            {
                var h = NormalizeHexColor(kv.Value);
                if (h != null && AllowedThemeTokenSet.Contains(kv.Key))
                    map[kv.Key.ToLowerInvariant()] = h;
            }
        }

        var bg = map["bg"];
        var light = ColorLuminance(bg) > 0.55;
        var side = map.TryGetValue("side", out var sv) ? sv : MixHex(bg, light ? "#000000" : "#FFFFFF", light ? 0.04 : 0.03);
        var panel = map.TryGetValue("panel", out var pv) ? pv : MixHex(bg, light ? "#FFFFFF" : "#FFFFFF", light ? 0.85 : 0.06);
        var text = map.TryGetValue("text", out var tv) ? tv : (light ? "#111318" : "#F5F5F7");
        var accent = map.TryGetValue("accent", out var av) ? av : (light ? "#3B5BDB" : "#C3C6D7");
        var edge = map.TryGetValue("edge", out var ev) ? ev : MixHex(bg, text, light ? 0.14 : 0.14);

        map["bg"] = bg;
        map["side"] = side;
        map["panel"] = panel;
        map["text"] = text;
        map["accent"] = accent;
        map["edge"] = edge;

        if (!map.ContainsKey("panel2")) map["panel2"] = MixHex(panel, text, light ? 0.05 : 0.07);
        if (!map.ContainsKey("hover")) map["hover"] = MixHex(panel, text, light ? 0.08 : 0.11);
        if (!map.ContainsKey("term")) map["term"] = MixHex(bg, "#000000", light ? 0.03 : 0.25);
        if (!map.ContainsKey("muted")) map["muted"] = MixHex(text, bg, 0.34);
        if (!map.ContainsKey("faint")) map["faint"] = MixHex(text, bg, 0.58);
        if (!map.ContainsKey("accent-hi")) map["accent-hi"] = MixHex(accent, light ? "#000000" : "#FFFFFF", 0.20);
        if (!map.ContainsKey("accent-ink")) map["accent-ink"] = ColorLuminance(accent) > 0.48 ? "#07080D" : "#FFFFFF";
        if (!map.ContainsKey("accent-bg")) map["accent-bg"] = MixHex(bg, accent, light ? 0.12 : 0.16);
        if (!map.ContainsKey("accent-line")) map["accent-line"] = MixHex(bg, accent, 0.36);
        if (!map.ContainsKey("line")) map["line"] = edge;
        if (!map.ContainsKey("edge2")) map["edge2"] = MixHex(edge, text, 0.22);
        if (!map.ContainsKey("line2")) map["line2"] = map["edge2"];
        if (!map.ContainsKey("ok")) map["ok"] = light ? "#1F9D55" : "#3FD68A";
        if (!map.ContainsKey("warn")) map["warn"] = light ? "#C27803" : "#F5B83D";
        if (!map.ContainsKey("bad")) map["bad"] = light ? "#D64545" : "#F47272";
        return map;
    }

    public static string BuildThemeCss(UserTheme theme)
    {
        var tokens = ResolveThemeTokens(theme.Base, theme.Colors);
        var lines = new List<string>();
        foreach (var k in AllowedThemeTokens)
            if (tokens.TryGetValue(k, out var v))
                lines.Add($"  --{k}: {v};");
        return ThemeCss.WithPalette(theme.Css ?? "", lines);
    }

    string ThemeFilePath(string id) => Path.Combine(ThemesDir, id + ".json");

    public List<UserTheme> LoadUserThemes()
    {
        var list = new List<UserTheme>();
        if (string.IsNullOrEmpty(CONFIG_DIR) || !Directory.Exists(ThemesDir)) return list;
        foreach (var file in Directory.EnumerateFiles(ThemesDir, "*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var j = JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8)) as JsonObject;
                if (j == null) continue;
                var id = NormalizeThemeId(Js.Str(j["id"], Path.GetFileNameWithoutExtension(file)));
                if (id.Length == 0 || IsBuiltInTheme(id)) continue;
                var ut = new UserTheme
                {
                    Id = id,
                    Name = Js.Str(j["name"], id),
                    Description = Js.Str(j["description"]),
                    Base = IsBuiltInTheme(Js.Str(j["base"])) ? Js.Str(j["base"]).ToLowerInvariant() : "keyless",
                    Css = Js.Str(j["css"]),
                    UpdatedAt = (long)Js.NumOr(j["updatedAt"], 0),
                };
                if (j["colors"] is JsonObject co)
                {
                    foreach (var kv in co)
                    {
                        var h = NormalizeHexColor(Js.Str(kv.Value));
                        if (h != null && AllowedThemeTokenSet.Contains(kv.Key))
                            ut.Colors[kv.Key.ToLowerInvariant()] = h;
                    }
                }
                list.Add(ut);
            }
            catch { }
        }
        return list;
    }

    public UserTheme FindUserTheme(string id)
    {
        var norm = NormalizeThemeId(id);
        if (norm.Length == 0) return null;
        return LoadUserThemes().FirstOrDefault(t => string.Equals(t.Id, norm, StringComparison.OrdinalIgnoreCase));
    }

    static JsonObject ThemeToJson(UserTheme t)
    {
        var colors = new JsonObject();
        foreach (var kv in ResolveThemeTokens(t.Base, t.Colors)) colors[kv.Key] = kv.Value;
        var rawColors = new JsonObject();
        foreach (var kv in t.Colors) rawColors[kv.Key] = kv.Value;
        return new JsonObject
        {
            ["id"] = t.Id,
            ["name"] = t.Name,
            ["description"] = t.Description,
            ["base"] = t.Base,
            ["builtIn"] = false,
            ["colors"] = colors,
            ["rawColors"] = rawColors,
            ["css"] = t.Css ?? "",
            ["updatedAt"] = t.UpdatedAt,
            ["isLight"] = ColorLuminance(Js.Str(colors["bg"], "#060608")) > 0.55,
        };
    }

    public JsonArray ThemesSnapshot()
    {
        var arr = new JsonArray();
        foreach (var b in BuiltInThemeDefs)
        {
            var tok = ResolveThemeTokens(b.id, null);
            var co = new JsonObject();
            foreach (var kv in tok) co[kv.Key] = kv.Value;
            arr.Add(new JsonObject
            {
                ["id"] = b.id,
                ["name"] = b.label,
                ["description"] = "",
                ["base"] = b.id,
                ["builtIn"] = true,
                ["colors"] = co,
                ["isLight"] = ColorLuminance(tok["bg"]) > 0.55,
            });
        }
        foreach (var ut in LoadUserThemes()) arr.Add(ThemeToJson(ut));
        return arr;
    }

    public (bool ok, string error, UserTheme theme) SaveUserTheme(JsonObject body, bool apply = false)
    {
        if (body == null) return (false, "Invalid theme payload", null);
        var rawName = Js.Str(body["name"]).Trim();
        var rawId = Js.Str(body["id"]).Trim();
        if (rawId.Length == 0 && rawName.Length > 0) rawId = rawName;
        var id = NormalizeThemeId(rawId);
        if (id.Length == 0) return (false, "Theme id must use a-z, 0-9, -, _ (1-40 chars)", null);
        if (IsBuiltInTheme(id)) return (false, $"'{id}' is a built-in theme id; choose a different id", null);

        var existing = FindUserTheme(id);
        var name = rawName.Length > 0 ? rawName : (existing?.Name ?? id);
        if (name.Length > 60) name = name[..60];
        var desc = body.ContainsKey("description") ? Js.Str(body["description"]).Trim() : (existing?.Description ?? "");
        if (desc.Length > 200) desc = desc[..200];

        var baseId = body.ContainsKey("base") ? Js.Str(body["base"]).Trim().ToLowerInvariant() : (existing?.Base ?? "keyless");
        if (baseId.Length == 0) baseId = "keyless";
        if (!IsBuiltInTheme(baseId)) return (false, $"Unknown base preset '{baseId}'", null);

        var colors = existing != null
            ? new Dictionary<string, string>(existing.Colors, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (body["colors"] is JsonObject co)
        {
            foreach (var kv in co)
            {
                var k = kv.Key.Trim().TrimStart('-').ToLowerInvariant();
                if (!AllowedThemeTokenSet.Contains(k))
                    return (false, $"Unknown color token '--{k}'. Allowed: {string.Join(", ", AllowedThemeTokens)}", null);
                var val = Js.Str(kv.Value).Trim();
                if (val.Length == 0) { colors.Remove(k); continue; }
                var hex = NormalizeHexColor(val);
                if (hex == null) return (false, $"Invalid hex color '{val}' for '{k}' (use #RGB or #RRGGBB)", null);
                colors[k] = hex;
            }
        }

        var css = body.ContainsKey("css") ? Js.Str(body["css"]) : (existing?.Css ?? "");
        if (css.Length > 32_768) return (false, "Theme CSS exceeds 32 KB limit", null);
        css = ThemeCss.StripPalette(css).Trim();

        var ut = new UserTheme
        {
            Id = id,
            Name = name,
            Description = desc,
            Base = baseId,
            Colors = colors,
            Css = css,
            UpdatedAt = Js.Now(),
        };

        try
        {
            Directory.CreateDirectory(ThemesDir);
            var disk = new JsonObject
            {
                ["id"] = ut.Id,
                ["name"] = ut.Name,
                ["description"] = ut.Description,
                ["base"] = ut.Base,
                ["colors"] = new JsonObject(ut.Colors.Select(kv => new KeyValuePair<string, JsonNode>(kv.Key, JsonValue.Create(kv.Value)))),
                ["css"] = ut.Css,
                ["updatedAt"] = ut.UpdatedAt,
            };
            Js.WriteAllTextPrivateSync(ThemeFilePath(ut.Id), Js.Stringify(disk, true));
        }
        catch (Exception ex)
        {
            return (false, $"Failed to save theme: {ex.Message}", null);
        }

        if (apply)
        {
            var (aOk, aErr) = ApplyThemeById(ut.Id);
            if (!aOk) return (false, aErr, ut);
        }
        else
        {
            ScheduleState();
        }
        return (true, null, ut);
    }

    public (bool ok, string error) ApplyThemeById(string rawId)
    {
        var id = (rawId ?? "").Trim().ToLowerInvariant();
        if (id.Length == 0) return (false, "Theme id is required");

        if (IsBuiltInTheme(id))
        {
            var stripped = ThemeCss.ForPickedPreset(ReadThemeCss());
            ApplySettings(new JsonObject { ["themePreset"] = id, ["customCss"] = stripped }, persist: true);
            return (true, null);
        }

        var ut = FindUserTheme(id);
        if (ut == null) return (false, $"Theme '{id}' not found");
        var css = BuildThemeCss(ut);
        // Apply base preset + full generated palette CSS; themePreset stores the user theme's base preset or id
        // Keep base preset so Web [data-theme="..."] sets color-scheme correctly while @palette supplies exact tokens
        var isLight = ColorLuminance(ResolveThemeTokens(ut.Base, ut.Colors)["bg"]) > 0.55;
        var hostPreset = isLight ? "light" : ut.Base;
        ApplySettings(new JsonObject
        {
            ["themePreset"] = hostPreset,
            ["customCss"] = css,
        }, persist: true);
        // Remember the active user theme id in config for UI highlighting
        try
        {
            var cfg = ReadConfig();
            cfg["activeUserTheme"] = ut.Id;
            Js.WriteAllTextPrivateSync(CONFIG_FILE, Js.Stringify(cfg, true));
        }
        catch { }
        return (true, null);
    }

    public (bool ok, string error) DeleteUserTheme(string rawId)
    {
        var id = NormalizeThemeId(rawId);
        if (id.Length == 0) return (false, "Theme id is required");
        if (IsBuiltInTheme(id)) return (false, $"Built-in theme '{id}' cannot be deleted");
        var path = ThemeFilePath(id);
        if (!File.Exists(path)) return (false, $"Theme '{id}' not found");
        try { File.Delete(path); }
        catch (Exception ex) { return (false, $"Failed to delete theme: {ex.Message}"); }

        var active = ActiveUserThemeId();
        if (string.Equals(active, id, StringComparison.OrdinalIgnoreCase))
            ApplyThemeById("keyless");
        else
            ScheduleState();
        return (true, null);
    }

    public string ActiveUserThemeId()
    {
        var id = Js.Str(ReadConfig()["activeUserTheme"]).Trim();
        return id.Length > 0 && FindUserTheme(id) != null ? id : null;
    }

    static JsonObject ThemeErr(string e) => new() { ["ok"] = false, ["error"] = e };

    public async Task HandleThemesApi(HttpContext ctx, string method, string sub, JsonObject body, bool lan)
    {
        if (method == "GET" && (sub == "/api/themes" || sub == "/api/themes/"))
        {
            await SendJson(ctx, 200, new JsonObject
            {
                ["ok"] = true,
                ["themes"] = ThemesSnapshot(),
                ["activePreset"] = themePreset,
                ["activeUserTheme"] = ActiveUserThemeId(),
            });
            return;
        }
        if (lan)
        {
            await SendJson(ctx, 403, ThemeErr("Themes can only be changed on the PC running Keyless Harness"));
            return;
        }
        if (method == "POST" && (sub == "/api/themes" || sub == "/api/themes/"))
        {
            var apply = body != null && (!body.ContainsKey("apply") || Js.Truthy(body["apply"]));
            var (ok, err, ut) = SaveUserTheme(body, apply: apply);
            if (!ok) { await SendJson(ctx, 400, ThemeErr(err)); return; }
            await SendJson(ctx, 200, new JsonObject
            {
                ["ok"] = true,
                ["theme"] = ThemeToJson(ut),
                ["themes"] = ThemesSnapshot(),
                ["activePreset"] = themePreset,
                ["activeUserTheme"] = ActiveUserThemeId(),
            });
            return;
        }
        if (method == "POST" && sub == "/api/themes/apply")
        {
            var id = Js.Str(body?["id"]);
            if (IsBuiltInTheme(id))
            {
                try { var cfg = ReadConfig(); cfg.Remove("activeUserTheme"); Js.WriteAllTextPrivateSync(CONFIG_FILE, Js.Stringify(cfg, true)); } catch { }
            }
            var (ok, err) = ApplyThemeById(id);
            if (!ok) { await SendJson(ctx, 400, ThemeErr(err)); return; }
            await SendJson(ctx, 200, new JsonObject
            {
                ["ok"] = true,
                ["themes"] = ThemesSnapshot(),
                ["activePreset"] = themePreset,
                ["activeUserTheme"] = ActiveUserThemeId(),
            });
            return;
        }
        if (method == "DELETE" && sub.StartsWith("/api/themes/", StringComparison.Ordinal))
        {
            var id = Uri.UnescapeDataString(sub["/api/themes/".Length..]).Trim('/');
            var (ok, err) = DeleteUserTheme(id);
            if (!ok) { await SendJson(ctx, 400, ThemeErr(err)); return; }
            await SendJson(ctx, 200, new JsonObject
            {
                ["ok"] = true,
                ["themes"] = ThemesSnapshot(),
                ["activePreset"] = themePreset,
                ["activeUserTheme"] = ActiveUserThemeId(),
            });
            return;
        }
        await SendJson(ctx, 404, ThemeErr("Unknown themes endpoint"));
    }

    // ─────────────────────────── MCP tools (chat theme editing) ───────────────────────────
    Task<ToolResult> ToolListThemes(JsonObject _, ToolCtx __)
    {
        var res = new JsonObject
        {
            ["activePreset"] = themePreset,
            ["activeUserTheme"] = ActiveUserThemeId(),
            ["useSystemAccent"] = useSystemAccent,
            ["allowedColorTokens"] = Js.StrArr(AllowedThemeTokens),
            ["themes"] = ThemesSnapshot(),
        };
        return Task.FromResult(new ToolResult(Js.Stringify(res, true)));
    }

    Task<ToolResult> ToolManageTheme(JsonObject input, ToolCtx _)
    {
        var action = Js.Str(input["action"]).Trim().ToLowerInvariant();
        switch (action)
        {
            case "create":
            case "update":
            case "save":
                {
                    var apply = !input.ContainsKey("apply") || Js.Truthy(input["apply"]);
                    var (ok, err, ut) = SaveUserTheme(input, apply: apply);
                    if (!ok) return Task.FromResult(new ToolResult(err, true));
                    return Task.FromResult(new ToolResult(Js.Stringify(new JsonObject
                    {
                        ["ok"] = true,
                        ["applied"] = apply,
                        ["theme"] = ThemeToJson(ut),
                    }, true)));
                }
            case "apply":
                {
                    var id = Js.Str(input["id"]);
                    if (IsBuiltInTheme(id))
                    {
                        try { var cfg = ReadConfig(); cfg.Remove("activeUserTheme"); Js.WriteAllTextPrivateSync(CONFIG_FILE, Js.Stringify(cfg, true)); } catch { }
                    }
                    var (ok, err) = ApplyThemeById(id);
                    if (!ok) return Task.FromResult(new ToolResult(err, true));
                    return Task.FromResult(new ToolResult(Js.Stringify(new JsonObject
                    {
                        ["ok"] = true,
                        ["activePreset"] = themePreset,
                        ["activeUserTheme"] = ActiveUserThemeId(),
                    }, true)));
                }
            case "delete":
                {
                    var (ok, err) = DeleteUserTheme(Js.Str(input["id"]));
                    if (!ok) return Task.FromResult(new ToolResult(err, true));
                    return Task.FromResult(new ToolResult(Js.Stringify(new JsonObject { ["ok"] = true, ["deleted"] = Js.Str(input["id"]) }, true)));
                }
            case "export":
                {
                    var id = Js.Str(input["id"]).Trim().ToLowerInvariant();
                    var ut = FindUserTheme(id);
                    if (ut != null) return Task.FromResult(new ToolResult(Js.Stringify(ThemeToJson(ut), true)));
                    if (IsBuiltInTheme(id))
                    {
                        var found = ThemesSnapshot().OfType<JsonObject>().FirstOrDefault(x => Js.Str(x["id"]) == id);
                        if (found != null) return Task.FromResult(new ToolResult(Js.Stringify(found, true)));
                    }
                    return Task.FromResult(new ToolResult($"Theme '{id}' not found", true));
                }
            default:
                return Task.FromResult(new ToolResult("action must be one of: create, update, apply, delete, export", true));
        }
    }
}
