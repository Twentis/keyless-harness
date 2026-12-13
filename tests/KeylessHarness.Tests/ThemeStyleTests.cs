using System.Text.Json.Nodes;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>B23 (Desktop menus/buttons/selection/splitter + Web color-scheme &amp; update block) and B24-web (#lanPair &amp; UiHtml lang cache).</summary>
public class ThemeStyleTests
{
    [Fact]
    public void Desktop_styles_menus_context_menus_and_menu_items_from_palette()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/UiKit.cs"));
        Assert.Contains("app.Resources[\"MenuFlyoutPresenterBackground\"] = Surface;", ui);
        Assert.Contains("app.Resources[\"MenuFlyoutPresenterBorderBrush\"] = Edge2;", ui);
        Assert.Contains("app.Resources[\"MenuFlyoutItemBackgroundPointerOver\"] = Hover;", ui);
        Assert.Contains("app.Resources[\"MenuFlyoutItemBackgroundPressed\"] = Surface2;", ui);
        Assert.Contains("app.Resources[\"MenuFlyoutSeparatorBackground\"] = Edge;", ui);
        Assert.Contains("OfType<MenuFlyoutPresenter>()", ui);
        Assert.Contains("OfType<ContextMenu>()", ui);
        Assert.Contains("OfType<MenuItem>()", ui);
        Assert.Contains("OfType<MenuItem>().Class(\":pointerover\").Template().OfType<Border>().Name(\"PART_LayoutRoot\")", ui);
        Assert.Contains("OfType<MenuItem>().Class(\":pressed\").Template().OfType<Border>().Name(\"PART_LayoutRoot\")", ui);
        Assert.Contains("OfType<MenuItem>().Class(\":disabled\")", ui);
    }

    [Fact]
    public void Desktop_styles_button_pressed_and_disabled_caret_selection_and_gridsplitter()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/UiKit.cs"));
        Assert.Contains("OfType<Button>().Class(\":pressed\").Template().OfType<ContentPresenter>()", ui);
        Assert.Contains("OfType<Button>().Class(\":disabled\")", ui);
        Assert.Contains("OfType<Button>().Class(\"primary\").Class(\":pressed\").Template().OfType<ContentPresenter>()", ui);
        Assert.Contains("OfType<Button>().Class(\"primary\").Class(\":disabled\").Template().OfType<ContentPresenter>()", ui);
        Assert.Contains("OfType<Button>().Class(\"danger\").Class(\":pressed\").Template().OfType<ContentPresenter>()", ui);
        Assert.Contains("OfType<Button>().Class(\"tab\").Class(\":pressed\").Template().OfType<ContentPresenter>()", ui);
        Assert.Contains("(TextBox.CaretBrushProperty, Accent)", ui);
        Assert.Contains("(TextBox.SelectionBrushProperty, AccentLine)", ui);
        Assert.Contains("(TextBox.SelectionForegroundBrushProperty, Text)", ui);
        Assert.Contains("OfType<SelectableTextBlock>()", ui);
        Assert.Contains("(SelectableTextBlock.SelectionBrushProperty, AccentLine)", ui);
        Assert.Contains("OfType<GridSplitter>()", ui);
        Assert.Contains("OfType<GridSplitter>().Class(\":pointerover\").Template().OfType<Border>()", ui);
        Assert.Contains("OfType<GridSplitter>().Class(\":pressed\").Template().OfType<Border>()", ui);
    }

    [Fact]
    public void Web_sets_color_scheme_for_presets_and_custom_themes_and_fixes_update_block()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        var lf = ui.Replace("\r\n", "\n");
        foreach (var theme in new[] { "mono", "slate", "hc", "nord", "catppuccin" })
            Assert.Contains($"[data-theme=\"{theme}\"]{{\n  color-scheme:dark;", lf);
        Assert.Contains("[data-theme=\"light\"]{\n  color-scheme:light;", lf);
        Assert.Contains("rootStyle.colorScheme = light ? 'light' : 'dark';", ui);
        Assert.Contains("<h5 id=\"s_upd_sec\">Updates</h5>", ui);
        Assert.DoesNotContain("class=\"s-h\"", ui);
        Assert.DoesNotContain("var(--code)", ui);
        Assert.DoesNotContain("var(--red)", ui);
        Assert.Contains("background:var(--term)", ui);
        Assert.Contains("st === 'error' ? 'var(--bad)'", ui);
    }

    [Fact]
    public void Web_lanPair_strings_go_through_tr_and_exist_in_ru_json()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        var keys = new[]
        {
            "On the phone, connected to the same Wi-Fi, open {0} and enter the code {1}. The code works once and is valid for {2} minutes. Switch off VPN on the phone: with VPN on, it usually cannot reach devices on your Wi-Fi.",
            "This PC has no local network address right now. Is Wi-Fi connected?",
            "Code {0} \u2014 works once, {1} minutes.",
            "Over the internet: in the Keyless Harness remote app (or any browser) open {0} and enter the same code.",
        };
        var ru = JsonNode.Parse(File.ReadAllText(T.RepoFile("src/KeylessHarness/Resources/ru.json"))) as JsonObject;
        Assert.NotNull(ru);
        foreach (var k in keys)
        {
            Assert.Contains($"tr('{k}'", ui);
            Assert.True(ru!.ContainsKey(k), $"Missing ru.json key: {k}");
            Assert.False(string.IsNullOrWhiteSpace(ru[k]?.GetValue<string>()));
        }
    }

    [Fact]
    public void Web_UiHtml_cache_updates_when_Loc_Lang_changes()
    {
        var was = Loc.Lang;
        try
        {
            Loc.Lang = "en";
            var enHtml = KeylessHarness.App.UiHtml;
            Assert.Contains("<script id=\"i18n\" type=\"application/json\">{}</script>", enHtml);

            Loc.Lang = "ru";
            var ruHtml = KeylessHarness.App.UiHtml;
            Assert.DoesNotContain("<script id=\"i18n\" type=\"application/json\">{}</script>", ruHtml);
            Assert.Contains("\u041f\u043e\u0434\u043a\u043b\u044e\u0447\u0438\u0442\u044c \u0442\u0435\u043b\u0435\u0444\u043e\u043d", ruHtml);

            Loc.Lang = "en";
            var enAgain = KeylessHarness.App.UiHtml;
            Assert.Contains("<script id=\"i18n\" type=\"application/json\">{}</script>", enAgain);
        }
        finally
        {
            Loc.Lang = was;
        }
    }
}
