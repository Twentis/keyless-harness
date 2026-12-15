using System.Text.RegularExpressions;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// B20: in the Desktop settings a picked theme preset did nothing while the custom CSS held an old generated /* @palette */ block:
/// the block is painted over the preset. Picking a preset now drops that block (the user's own rules stay),
/// and editing the palette boxes afterwards writes a fresh block that works again.
/// The settings panel itself needs the Avalonia platform, so the checks run on the helpers it uses (ThemeCss, UiKit.ResolveThemeVars)
/// and read Panels.cs for the wiring.
/// </summary>
public class ThemePaletteTests
{
    const string OldBlock = "/* @palette */\n:root {\n  --bg: #112233;\n  --side: #112244;\n  --panel: #112255;\n  --text: #EEEEEE;\n  --accent: #FF0000;\n  --line2: #333333;\n  --edge2: #333333;\n}\n/* @/palette */\n";
    const string OwnRules = ":root { --ok: #00AA00; }\n.card { border: 1px solid red; }";

    static Dictionary<string, string> Vars(string preset, string css = null) => UiKit.ResolveThemeVars(preset, css);

    [Fact]
    public void An_old_palette_block_paints_over_any_preset_which_was_the_bug()
    {
        var vars = Vars("slate", OldBlock + OwnRules);
        Assert.Equal("#112233", vars["bg"]);
        Assert.Equal("#FF0000", vars["accent"]);
        Assert.NotEqual(Vars("slate")["bg"], vars["bg"]);
    }

    [Fact]
    public void Picking_a_preset_drops_the_old_palette_block_so_the_preset_wins()
    {
        var css = ThemeCss.ForPickedPreset(OldBlock + OwnRules);
        Assert.DoesNotContain("@palette", css);
        var vars = Vars("slate", css);
        Assert.Equal("#0B0F17", vars["bg"]);
        Assert.Equal("#7DD3FC", vars["accent"]);
        Assert.Equal("#E6EDF7", vars["text"]);
    }

    [Fact]
    public void Every_preset_wins_over_the_old_block()
    {
        var css = ThemeCss.ForPickedPreset(OldBlock + OwnRules);
        foreach (var (id, _) in UiKit.ThemePresetList)
        {
            var plain = Vars(id);
            var picked = Vars(id, css);
            foreach (var k in new[] { "bg", "side", "panel", "text", "accent", "edge2" })
                Assert.True(plain[k] == picked[k], $"{id}: --{k} is {picked[k]}, the preset says {plain[k]}");
        }
    }

    [Fact]
    public void Picking_a_preset_keeps_the_users_own_rules()
    {
        var css = ThemeCss.ForPickedPreset(OldBlock + OwnRules);
        Assert.Equal(OwnRules, css);
        Assert.Equal("#00AA00", Vars("nord", css)["ok"]);
    }

    [Fact]
    public void Css_without_a_palette_block_is_left_exactly_as_it_is()
    {
        const string plain = "  :root { --accent: #123456; }  \n";
        Assert.Equal(plain, ThemeCss.ForPickedPreset(plain));
        Assert.Equal("", ThemeCss.ForPickedPreset(null));
        Assert.Equal("", ThemeCss.ForPickedPreset(""));
    }

    [Fact]
    public void A_palette_edit_after_picking_a_preset_works_and_is_dropped_by_the_next_pick()
    {
        var afterPick = ThemeCss.ForPickedPreset(OldBlock + OwnRules);
        var edited = ThemeCss.WithPalette(ThemeCss.StripPalette(afterPick), new[] { "  --bg: #010203;", "  --accent: #A0B0C0;" });

        var vars = Vars("slate", edited);
        Assert.Equal("#010203", vars["bg"]);
        Assert.Equal("#A0B0C0", vars["accent"]);
        Assert.Equal("#141B29", vars["panel"]); // not edited: still the preset's
        Assert.Equal("#00AA00", vars["ok"]);
        Assert.Single(Regex.Matches(edited, "@palette \\*/\\n:root")); // one block, not a pile
        Assert.EndsWith(OwnRules, edited);

        var next = Vars("nord", ThemeCss.ForPickedPreset(edited));
        Assert.Equal("#242933", next["bg"]);
        Assert.Equal("#88C0D0", next["accent"]);
    }

    [Fact]
    public void The_settings_panel_uses_the_helpers_when_a_preset_is_picked_and_the_palette_is_written()
    {
        var src = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Panels.cs"));
        var m = Regex.Match(src, @"theme\.SelectionChanged\s*\+=\s*\(_, _\)\s*=>\s*\{([\s\S]*?)\};");
        Assert.True(m.Success, "theme.SelectionChanged handler not found in Panels.cs");
        var body = m.Groups[1].Value;
        Assert.Contains("ThemeCss.ForPickedPreset(customCss.Text)", body);
        Assert.Contains("palDirty = false;", body);
        Assert.Contains("RefreshPalBoxes(CurVars());", body);
        Assert.Contains("PreviewTheme();", body);
        Assert.Contains("customCss.Text = ThemeCss.WithPalette(raw, lines);", src);
        Assert.Contains("static string StripPalBlock(string css) => ThemeCss.StripPalette(css);", src);
        Assert.DoesNotContain("theme.SelectionChanged += (_, _) => RefreshPalBoxes(CurVars());", src);
    }
}
