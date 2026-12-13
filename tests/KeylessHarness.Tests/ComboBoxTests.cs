using System.Text.RegularExpressions;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// P-19: the drop-downs of both surfaces use the app palette, and choosing a value is not stolen by the
/// label or the system popup. The checks are static: the desktop styles and the web CSS are the only
/// places the lists are defined, and the Fluent key list pins the resource names to Avalonia 11.2.3.
/// </summary>
public class ComboBoxTests
{
    // Every resource the Fluent 11.2.3 ComboBox and ComboBoxItem themes read (DynamicResource names from
    // Avalonia.Themes.Fluent/Controls/ComboBox.xaml and ComboBoxItem.xaml). A typo in UiKit.cs would be a
    // silently ignored setter, so the test refuses keys that Fluent does not know.
    static readonly string[] FluentComboBoxKeys =
    {
        "ComboBoxBackground", "ComboBoxBackgroundBorderBrushFocused", "ComboBoxBackgroundBorderBrushUnfocused",
        "ComboBoxBackgroundDisabled", "ComboBoxBackgroundPointerOver", "ComboBoxBackgroundPressed", "ComboBoxBackgroundUnfocused",
        "ComboBoxBorderBrush", "ComboBoxBorderBrushDisabled", "ComboBoxBorderBrushPointerOver", "ComboBoxBorderBrushPressed",
        "ComboBoxBorderThemeThickness", "ComboBoxDropDownBackground", "ComboBoxDropDownBorderBrush", "ComboBoxDropDownGlyphForeground",
        "ComboBoxDropDownGlyphForegroundDisabled", "ComboBoxDropDownGlyphForegroundFocused", "ComboBoxDropDownGlyphForegroundFocusedPressed",
        "ComboBoxDropdownBorderPadding", "ComboBoxDropdownBorderThickness", "ComboBoxDropdownContentMargin", "ComboBoxForeground",
        "ComboBoxForegroundDisabled", "ComboBoxForegroundFocused", "ComboBoxForegroundFocusedPressed", "ComboBoxMinHeight",
        "ComboBoxPadding", "ComboBoxPlaceHolderForeground", "ComboBoxPlaceHolderForegroundFocusedPressed", "ComboBoxThemeMinWidth",
        "ComboBoxItemForeground", "ComboBoxItemBackground", "ComboBoxItemThemePadding", "ComboBoxItemBackgroundPointerOver",
        "ComboBoxItemBorderBrushPointerOver", "ComboBoxItemForegroundPointerOver", "ComboBoxItemBackgroundDisabled",
        "ComboBoxItemBorderBrushDisabled", "ComboBoxItemForegroundDisabled", "ComboBoxItemBackgroundPressed",
        "ComboBoxItemBorderBrushPressed", "ComboBoxItemForegroundPressed", "ComboBoxItemBackgroundSelected",
        "ComboBoxItemBorderBrushSelected", "ComboBoxItemForegroundSelected", "ComboBoxItemBackgroundSelectedDisabled",
        "ComboBoxItemBorderBrushSelectedDisabled", "ComboBoxItemForegroundSelectedDisabled", "ComboBoxItemBackgroundSelectedPointerOver",
        "ComboBoxItemBorderBrushSelectedPointerOver", "ComboBoxItemForegroundSelectedPointerOver", "ComboBoxItemBackgroundSelectedPressed",
        "ComboBoxItemBorderBrushSelectedPressed", "ComboBoxItemForegroundSelectedPressed",
    };

    [Fact]
    public void Every_desktop_combobox_resource_is_a_key_that_fluent_really_reads()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/UiKit.cs"));
        var keys = Regex.Matches(ui, "app\\.Resources\\[\"(ComboBox[A-Za-z]+)\"\\]")
            .Select(m => m.Groups[1].Value).ToHashSet();
        Assert.True(keys.Count >= 40, $"expected the whole drop-down palette, found {keys.Count} keys");
        foreach (var k in keys) Assert.Contains(k, FluentComboBoxKeys);
    }

    [Fact]
    public void The_desktop_popup_and_its_items_use_the_shared_palette()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/UiKit.cs"));
        // popup: the same surface and border as the other floating cards
        Assert.Contains("app.Resources[\"ComboBoxDropDownBackground\"] = Surface;", ui);
        Assert.Contains("app.Resources[\"ComboBoxDropDownBorderBrush\"] = Edge2;", ui);
        Assert.Contains("app.Resources[\"ComboBoxDropdownBorderPadding\"] = new Thickness(4);", ui);
        Assert.Contains("app.Resources[\"OverlayCornerRadius\"] = new CornerRadius(10);", ui);
        // text, arrow, hover and selected rows
        Assert.Contains("app.Resources[\"ComboBoxForeground\"] = Text;", ui);
        Assert.Contains("app.Resources[\"ComboBoxDropDownGlyphForeground\"] = Text3;", ui);
        Assert.Contains("app.Resources[\"ComboBoxItemBackgroundPointerOver\"] = Hover;", ui);
        Assert.Contains("app.Resources[\"ComboBoxItemForegroundSelected\"] = Text;", ui);
        Assert.Contains("app.Resources[\"ComboBoxItemBackgroundSelected\"] = AccentBg;", ui);
        Assert.Contains("app.Resources[\"ComboBoxItemThemePadding\"] = new Thickness(10, 6);", ui);
        // wide enough to feel like the buttons next to it
        Assert.Contains("app.Resources[\"ComboBoxMinHeight\"] = 34.0;", ui);
        Assert.Contains("(TemplatedControl.FontSizeProperty, 13.0)", ui);
    }

    [Fact]
    public void The_item_corner_radius_is_scoped_to_combobox_items()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/UiKit.cs"));
        Assert.Contains("Add(x => x.OfType<ComboBoxItem>(), (TemplatedControl.CornerRadiusProperty, new CornerRadius(6)));", ui);
        Assert.DoesNotContain("x.OfType<Thumb>(), (TemplatedControl.CornerRadiusProperty", ui); // sliders keep theirs
    }

    [Fact]
    public void The_web_select_has_its_own_arrow_and_popup_colours()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        Assert.Contains("select{appearance:none;-webkit-appearance:none;-moz-appearance:none;", ui);
        Assert.Contains("background-image:linear-gradient(45deg,transparent 50%,var(--faint) 50%),linear-gradient(135deg,var(--faint) 50%,transparent 50%)", ui);
        Assert.Contains("background-position:calc(100% - 15px) calc(50% + 1px),calc(100% - 10px) calc(50% + 1px)", ui);
        Assert.Contains("select:hover{border-color:var(--faint)}", ui);
        Assert.Contains("select:focus{outline:none;border-color:var(--accent);box-shadow:0 0 0 2px var(--accent-bg)}", ui);
        Assert.Contains("select:disabled{opacity:.55;cursor:default}", ui);
        Assert.Contains("select option{background:var(--panel);color:var(--text)}", ui);
        // the native option list follows the theme instead of staying white on dark presets
        Assert.Matches(":root,\\[data-theme=\"keyless\"\\]\\{\\s*color-scheme:dark;", ui);
        Assert.Matches("\\[data-theme=\"light\"\\]\\{\\s*color-scheme:light;", ui);
    }

    [Fact]
    public void No_label_wraps_a_select_so_choosing_an_option_is_not_replayed()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        // a label around a select re-dispatches the click, which closes the list right after a choice
        var wrapped = Regex.Matches(ui, "<label\\b[^>]*>(?:(?!</label>)[\\s\\S])*?<select\\b", RegexOptions.IgnoreCase);
        Assert.Empty(wrapped);
        // the rows that held the settings selects are still there, now as plain rows
        Assert.Contains("<div class=\"row\"><span>Mode</span><select id=\"s_mode\">", ui);
        Assert.Contains("<div class=\"row\"><span>Theme</span><select id=\"s_theme\">", ui);
        Assert.Contains("<div class=\"col\"><span>Tunnel for MCP</span><select id=\"s_tunnel\">", ui);
        Assert.Contains("<div class=\"oauth-as\">", ui);
    }

    [Fact]
    public void Every_settings_select_is_still_read_by_the_page()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        foreach (var id in new[] { "s_mode", "s_codemode", "s_tunnel", "s_fs", "s_theme" })
        {
            Assert.Contains($"id=\"{id}\"", ui);
            Assert.Contains($"S$('{id}').value", ui); // read on open or write on save
        }
        foreach (var id in new[] { "prjMode", "prjCodeMode" })
        {
            Assert.Contains($"id=\"{id}\"", ui);
            Assert.Contains($"$('#{id}').value", ui);
        }
        Assert.Contains("querySelector('[data-oauth-agent]')?.value", ui);
    }

    [Fact]
    public void The_rows_keep_their_layout_without_the_label()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        Assert.Contains(".row{display:flex;justify-content:space-between;align-items:center;", ui);
        Assert.Contains(".sh-body .row select{width:auto;max-width:56%;min-width:140px}", ui);
        Assert.Contains(".sh-body select{padding-right:30px}", ui); // room for the arrow
        Assert.Contains(".oauth-as select{background-color:var(--term);", ui);
    }
}
