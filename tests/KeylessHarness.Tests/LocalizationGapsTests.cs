using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Media;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// B24, the gaps in the Russian interface of the desktop window: strings put together by hand that never reached the dictionary
/// (" · 12 s", "→ lead", the Code Mode badge, "created" / "Created"), data (names, paths, titles) that UiKit.T ran through the dictionary
/// by accident, and Loc.Json that sent the Russian dictionary to an English page. The window needs the Avalonia platform and cannot be built here,
/// so the decisions are checked on the helpers (UiText, RawText) and the wiring is read from the sources.
/// </summary>
public class LocalizationGapsTests
{
    static string Src(string rel) => File.ReadAllText(T.RepoFile("src/KeylessHarness/" + rel));
    static string Desk(string file) => Src("Desktop/" + file);
    static JsonObject Ru() => (JsonObject)JsonNode.Parse(Src("Resources/ru.json"))!;
    static string RuValue(string key) => Ru()[key]!.GetValue<string>();

    /// <summary>Loc.Lang is global: set it for the body and put it back.</summary>
    static void InLang(string lang, Action body)
    {
        var was = Loc.Lang;
        Loc.Lang = lang;
        try { body(); }
        finally { Loc.Lang = was; }
    }

    static readonly string[] Verbs = { "read", "appended", "overwritten", "created", "edited", "moved", "deleted", "restored", "downloaded" };

    // ── Loc.Json ──

    [Fact]
    public void The_web_dictionary_is_empty_when_the_language_is_not_Russian()
        => InLang("en", () => Assert.Equal("{}", Loc.Json));

    [Fact]
    public void The_web_dictionary_is_the_whole_ru_json_in_Russian()
        => InLang("ru", () =>
        {
            var d = (JsonObject)JsonNode.Parse(Loc.Json)!;
            Assert.Equal(Ru().Count, d.Count);
            Assert.Equal(RuValue("created"), d["created"]!.GetValue<string>());
            Assert.DoesNotContain("</", Loc.Json); // it sits inside a script tag
        });

    // ── P-40/P-41 telemetry HUD and Turn Inspector (#49 P3) ──

    static readonly string[] TelemetryKeys =
    {
        "{0} active", "Think {0}s \u00b7 Tools {1}s", "{0} calls", "Cache {0}%", "think {0}ms ->",
        "Think / Tool:", "Rate:", "{0}/10s, {1}/60s (in-flight {2})", "Cache Hit:", "Tokens:",
        "{0} cached / {1} uncached / {2} out", "Cost:", "MCP I/O:",
        "tools/list {0} B (Code Mode saves {1} B)", "instructions {0} B", "{0} calls ({1} B)",
    };

    [Fact]
    public void Telemetry_hud_and_inspector_strings_are_in_ru_json_with_their_placeholders()
    {
        var ru = Ru();
        foreach (var key in TelemetryKeys)
        {
            Assert.True(ru.ContainsKey(key), key);
            var v = ru[key]!.GetValue<string>();
            Assert.NotEqual(key, v);
            for (var i = 0; i < 3; i++)
                Assert.Equal(key.Contains("{" + i + "}"), v.Contains("{" + i + "}"));
        }
    }

    [Fact]
    public void The_desktop_telemetry_hud_follows_the_language()
    {
        var tel = new JsonObject
        {
            ["timing"] = new JsonObject { ["inFlight"] = 2, ["modelThinkTimeMs"] = 1500, ["toolTimeMs"] = 2500 },
            ["usage"] = new JsonObject { ["cacheHitPct"] = 40 },
        };
        InLang("en", () => Assert.StartsWith("2 active \u00b7 Think ", HostedPanelHelpers.FormatTelemetryHud(tel)));
        InLang("ru", () =>
        {
            var hud = HostedPanelHelpers.FormatTelemetryHud(tel);
            Assert.StartsWith(RuValue("{0} active").Replace("{0}", "2"), hud);
            Assert.EndsWith(RuValue("Cache {0}%").Replace("{0}", "40"), hud);
            Assert.DoesNotContain("active", hud);
            Assert.DoesNotContain("Cache", hud);
        });
    }

    [Fact]
    public void The_telemetry_texts_go_through_the_dictionary_on_both_screens()
    {
        var web = Src("Web/ui.html");
        foreach (var key in new[] { "Think / Tool:", "Rate:", "Cache Hit:", "Tokens:", "Cost:", "MCP I/O:", "{0} active", "{0} cached / {1} uncached / {2} out", "think {0}ms ->" })
            Assert.Contains("tr('" + key + "'", web);
        Assert.DoesNotContain("<b>Rate:</b>", web);
        Assert.DoesNotContain("<b>Cache Hit:</b>", web);
        Assert.DoesNotContain("`${tm.inFlight} active`", web);
        Assert.Contains("Loc.F(\"think {0}ms ->\"", Desk("Panels.cs"));
        var helpers = Desk("HostedPanelHelpers.cs");
        Assert.Contains("Loc.F(\"{0} active\"", helpers);
        Assert.Contains("Loc.F(\"Cache {0}%\"", helpers);
        Assert.DoesNotContain("$\"Cache {", helpers);
    }

    // ── ru.json ──

    [Fact]
    public void The_new_words_are_in_ru_json_as_clean_Cyrillic()
    {
        var bytes = File.ReadAllBytes(T.RepoFile("src/KeylessHarness/Resources/ru.json"));
        var text = new UTF8Encoding(false, true).GetString(bytes); // throws on a byte that is not UTF-8
        Assert.DoesNotContain('\uFFFD', text);
        var ru = Ru();
        (string Key, string Value)[] words =
        {
            ("created", "\u0441\u043e\u0437\u0434\u0430\u043d"),
            ("overwritten", "\u043f\u0435\u0440\u0435\u0437\u0430\u043f\u0438\u0441\u0430\u043d"),
            ("appended", "\u0434\u043e\u043f\u0438\u0441\u0430\u043d"),
            ("edited", "\u0438\u0437\u043c\u0435\u043d\u0451\u043d"),
            ("moved", "\u043f\u0435\u0440\u0435\u043c\u0435\u0449\u0451\u043d"),
            ("deleted", "\u0443\u0434\u0430\u043b\u0451\u043d"),
            ("all", "\u0432\u0441\u0435"),
            ("taken", "\u0432\u0437\u044f\u0442\u043e"),
            ("Remote access is on: {0}", "\u0423\u0434\u0430\u043b\u0451\u043d\u043d\u044b\u0439 \u0434\u043e\u0441\u0442\u0443\u043f \u0432\u043a\u043b\u044e\u0447\u0451\u043d: {0}"),
        };
        foreach (var (key, want) in words) Assert.Equal(want, ru[key]!.GetValue<string>());
    }

    [Fact]
    public void ru_json_has_no_key_twice()
    {
        var keys = Regex.Matches(Src("Resources/ru.json"), "^\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*:", RegexOptions.Multiline)
            .Select(m => m.Groups[1].Value).ToList();
        Assert.True(keys.Count > 500);
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Every_verb_the_server_sends_is_in_ru_json_in_both_cases()
    {
        var verbs = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.GetFiles(T.RepoFile("src/KeylessHarness"), "App*.cs"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), "\\[\"verb\"\\]\\s*=\\s*([^,}]+)"))
                foreach (Match s in Regex.Matches(m.Groups[1].Value, "\"([a-z]+)\"")) verbs.Add(s.Groups[1].Value);
        Assert.True(verbs.Count >= Verbs.Length, "verbs found: " + string.Join(", ", verbs));
        foreach (var v in Verbs) Assert.Contains(v, verbs);
        var ru = Ru();
        foreach (var v in verbs)
        {
            Assert.True(ru.ContainsKey(v), $"ru.json has no \"{v}\"");
            var cap = char.ToUpperInvariant(v[0]) + v[1..];
            Assert.True(ru.ContainsKey(cap), $"ru.json has no \"{cap}\"");
        }
    }

    // ── UiText ──

    [Fact]
    public void Elapsed_time_follows_the_language()
    {
        InLang("en", () => Assert.Equal(" \u00b7 7 s", UiText.Elapsed(7)));
        InLang("ru", () =>
        {
            Assert.Equal(string.Format(RuValue(" \u00b7 {0} s"), 7), UiText.Elapsed(7));
            Assert.NotEqual(" \u00b7 7 s", UiText.Elapsed(7));
        });
    }

    [Fact]
    public void The_composer_target_names_the_lead_all_or_an_agent()
    {
        InLang("en", () =>
        {
            Assert.Equal("\u2192 lead", UiText.Target(null, ""));
            Assert.Equal("\u2192 gemini-neon", UiText.Target(null, "gemini-neon"));
            Assert.Equal("\u2192 all", UiText.Target("all", "gemini-neon"));
            Assert.Equal("\u2192 opus", UiText.Target("opus", "gemini-neon"));
        });
        InLang("ru", () =>
        {
            Assert.Equal("\u2192 " + RuValue("lead"), UiText.Target(null, ""));
            Assert.Equal("\u2192 gemini-neon", UiText.Target(null, "gemini-neon")); // a name stays a name
            Assert.Equal("\u2192 " + RuValue("all"), UiText.Target("all", "gemini-neon"));
            Assert.Equal("\u2192 opus", UiText.Target("opus", "gemini-neon"));
        });
    }

    [Fact]
    public void The_code_mode_badge_and_value_follow_the_language()
    {
        InLang("en", () =>
        {
            Assert.Equal("MCP \u00b7 Strict", UiText.CodeModeBadge("strict"));
            Assert.Equal("MCP \u00b7 Hybrid", UiText.CodeModeBadge("hybrid"));
            Assert.Equal("MCP", UiText.CodeModeBadge("off"));
            Assert.Equal("hybrid", UiText.CodeModeValue("hybrid"));
        });
        InLang("ru", () =>
        {
            Assert.Equal(RuValue("MCP \u00b7 Strict"), UiText.CodeModeBadge("strict"));
            Assert.Equal(RuValue("MCP \u00b7 Hybrid"), UiText.CodeModeBadge("hybrid"));
            Assert.Equal("MCP", UiText.CodeModeBadge("off"));
            foreach (var m in new[] { "off", "hybrid", "strict" })
            {
                Assert.Equal(RuValue(m), UiText.CodeModeValue(m));
                Assert.NotEqual(m, UiText.CodeModeValue(m));
            }
        });
    }

    [Fact]
    public void A_file_verb_and_its_title_form_are_translated()
    {
        InLang("en", () =>
        {
            foreach (var v in Verbs)
            {
                Assert.Equal(v, UiText.Verb(v));
                Assert.Equal(char.ToUpperInvariant(v[0]) + v[1..], UiText.VerbTitle(v));
            }
        });
        InLang("ru", () =>
        {
            foreach (var v in Verbs)
            {
                var cap = char.ToUpperInvariant(v[0]) + v[1..];
                Assert.Equal(RuValue(v), UiText.Verb(v));
                Assert.Equal(RuValue(cap), UiText.VerbTitle(v));
                Assert.NotEqual(v, UiText.Verb(v));
                Assert.NotEqual(cap, UiText.VerbTitle(v));
            }
        });
    }

    [Fact]
    public void A_verb_that_is_missing_makes_an_empty_title_not_a_crash()
        => Assert.Equal("", UiText.VerbTitle(""));

    [Fact]
    public void A_board_action_is_a_word_or_an_arrow_with_a_translated_status()
    {
        InLang("en", () =>
        {
            Assert.Equal("added", UiText.BoardAction("add", ""));
            Assert.Equal("took", UiText.BoardAction("claim", ""));
            Assert.Equal("taken", UiText.BoardAction("claim", "", "taken"));
            Assert.Equal("removed", UiText.BoardAction("remove", ""));
            Assert.Equal("\u2192 done", UiText.BoardAction("update", "done"));
        });
        InLang("ru", () =>
        {
            Assert.Equal(RuValue("added"), UiText.BoardAction("add", ""));
            Assert.Equal(RuValue("took"), UiText.BoardAction("claim", ""));
            Assert.Equal(RuValue("taken"), UiText.BoardAction("claim", "", "taken"));
            Assert.Equal(RuValue("removed"), UiText.BoardAction("remove", ""));
            Assert.Equal("\u2192 " + RuValue("done"), UiText.BoardAction("update", "done"));
            Assert.Equal("\u2192 " + RuValue("blocked"), UiText.BoardAction("update", "blocked"));
        });
    }

    // ── data is not program text ──

    [Fact]
    public void T_translates_a_string_that_is_a_key_and_Raw_does_not()
        => InLang("ru", () =>
        {
            Assert.Equal(RuValue("Skills"), UiKit.T("Skills").Text);
            var raw = RawText.Raw("Skills");
            Assert.Equal("Skills", raw.Text);
            Assert.Equal(Loc.RawTag, raw.Tag);
        });

    [Fact]
    public void Raw_looks_like_T()
    {
        var fg = new SolidColorBrush(Colors.Red);
        var a = UiKit.T("x", 12.5, fg, FontWeight.SemiBold, true);
        var b = RawText.Raw("x", 12.5, fg, FontWeight.SemiBold, true);
        Assert.Equal(a.FontSize, b.FontSize);
        Assert.Equal(a.FontWeight, b.FontWeight);
        Assert.Equal(a.FontFamily, b.FontFamily);
        Assert.Equal(a.TextWrapping, b.TextWrapping);
        Assert.Equal(a.TextTrimming?.ToString(), b.TextTrimming?.ToString());
        Assert.Same(a.Foreground, b.Foreground);
        Assert.Equal("", RawText.Raw(null).Text);
    }

    [Fact]
    public void A_raw_pill_keeps_its_text_where_a_pill_translates_it()
        => InLang("ru", () =>
        {
            Assert.Equal(RuValue("Skills"), ((TextBlock)UiKit.Pill("Skills").Child!).Text);
            Assert.Equal("Skills", ((TextBlock)RawText.RawPill("Skills").Child!).Text);
        });

    [Fact]
    public void Walk_translates_program_text_and_leaves_raw_text_alone()
        => InLang("ru", () =>
        {
            var plain = new TextBlock { Text = "Skills" };
            var raw = RawText.Raw("Skills");
            var pill = RawText.RawPill("Skills");
            Loc.Walk(new StackPanel { Children = { plain, raw, pill } });
            Assert.Equal(RuValue("Skills"), plain.Text);
            Assert.Equal("Skills", raw.Text);
            Assert.Equal("Skills", ((TextBlock)pill.Child!).Text);
        });

    // ── the wiring, read from the sources ──

    static readonly string[] DesktopFiles = { "MainWindow.cs", "Feed.cs", "Panels.cs", "LivePane.cs" };

    [Fact]
    public void No_elapsed_time_is_written_in_English_by_hand()
    {
        foreach (var f in DesktopFiles) Assert.DoesNotMatch("\\$\"[^\"]*\\{[^}]*\\} s\"", Desk(f));
        Assert.Contains("UiText.Elapsed(", Desk("MainWindow.cs"));
        Assert.Contains("UiText.Elapsed(", Desk("LivePane.cs"));
    }

    [Fact]
    public void The_composer_and_the_code_mode_go_through_UiText()
    {
        var main = Desk("MainWindow.cs");
        Assert.Contains("UiText.Target(_target,", main);
        Assert.Contains("UiText.CodeModeBadge(cmVal)", main);
        Assert.Contains("UiText.CodeModeValue(cmVal)", main);
        Assert.DoesNotContain("_wCm.Text = cmVal;", main);
    }

    [Fact]
    public void The_board_and_the_claims_in_the_feed_and_the_live_pane_are_translated()
    {
        Assert.Contains("UiText.BoardAction(", Desk("Feed.cs"));
        Assert.Contains("UiText.BoardAction(", Desk("LivePane.cs"));
        Assert.DoesNotContain("Loc.T(what)", Desk("Feed.cs"));
        Assert.Contains("Loc.T(Js.Truthy(ev[\"release\"]) ? \"Released files\" : \"Claimed files\")", Desk("Feed.cs"));
        Assert.Contains("UiText.VerbTitle(verb)", Desk("Feed.cs"));
    }

    [Fact]
    public void Names_paths_titles_and_messages_do_not_go_through_T()
    {
        // each of these is a project, a skill, a path, a search hit or a message that came from outside the program
        string[] data =
        {
            "T(cwd,", "T(defDir,", "T(snip,", "T(snippet,", "T(role,", "T(c.Rel,", "T(sk.Name,", "T(it.Label,", "T(it.Desc,",
            "T(wdesc,", "T(Js.Str(plan[i])", "T(Js.Str(_plan[i])", "T(Js.Str(p[\"name\"])", "T(Js.Str(p[\"root\"])", "T(q,",
            "T(Js.Str(Js.Get(c, \"path\"))", "T(Js.Str(ev[\"info\"])", "T(Js.Str(ev[\"text\"])", "T(label, 12.5, on ?",
        };
        foreach (var f in DesktopFiles)
        {
            var text = Desk(f);
            foreach (var d in data)
                Assert.False(Regex.IsMatch(text, "(?<![A-Za-z0-9_.])" + Regex.Escape(d)), $"{f} still passes data through T: {d}");
        }
        Assert.Contains("Raw(", Desk("Feed.cs"));
        Assert.Contains("Raw(", Desk("Panels.cs"));
        Assert.Contains("Raw(", Desk("LivePane.cs"));
        Assert.Contains("Raw(", Desk("MainWindow.cs"));
    }
}
