using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// P-17: the program draws its own thin scrollbars instead of the system ones, on both surfaces.
/// The checks are static: the desktop style and the web CSS are the only places the bars are defined.
/// </summary>
public class ScrollbarTests
{
    [Fact]
    public void The_desktop_keeps_a_thin_gutter_and_never_overlays_the_content()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/UiKit.cs"));
        Assert.Contains("(ScrollViewer.AllowAutoHideProperty, false)", ui);
        Assert.DoesNotContain("(ScrollViewer.AllowAutoHideProperty, true)", ui);
        Assert.Contains("app.Resources[\"ScrollBarSize\"] = 7.0;", ui);
    }

    [Fact]
    public void The_desktop_scrollbar_uses_the_theme_palette_and_full_size_thumbs()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/UiKit.cs"));
        Assert.Contains("app.Resources[\"ScrollBarPanningThumbBackground\"] = Edge2;", ui);
        Assert.Contains("app.Resources[\"ScrollBarThumbFillPointerOver\"] = Text3;", ui);
        Assert.Contains("app.Resources[\"ScrollBarThumbFillPressed\"] = Text2;", ui);
        Assert.Contains("app.Resources[\"ScrollBarTrackFillPointerOver\"] = Hover;", ui);
        Assert.Contains("app.Resources[\"ScrollBarTrackBorderThemeThickness\"] = 0.0;", ui);
        Assert.DoesNotContain("app.Resources[\"ScrollBarTrackBorderThemeThickness\"] = new Thickness(", ui);
        Assert.Contains("TransformOperations.Parse(\"scaleX(1)\")", ui);
        Assert.Contains("TransformOperations.Parse(\"scaleY(1)\")", ui);
        Assert.Contains("x.OfType<ScrollBar>().Template().OfType<Thumb>(), (TemplatedControl.CornerRadiusProperty, new CornerRadius(4))", ui);
        Assert.DoesNotContain("x.OfType<Thumb>(), (TemplatedControl.CornerRadiusProperty", ui); // sliders keep their own corners
    }

    [Fact]
    public void The_web_has_its_own_thin_scrollbars_in_chromium_and_firefox()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        Assert.Contains("@supports not selector(::-webkit-scrollbar){*{scrollbar-width:thin;scrollbar-color:var(--line2) transparent}}", ui);
        Assert.DoesNotContain("html{scrollbar-width:thin", ui); // it would disable the webkit bars in Chromium
        Assert.Contains("::-webkit-scrollbar{width:10px;height:10px}", ui);
        Assert.Contains("::-webkit-scrollbar-thumb{background:var(--line2);border-radius:8px;border:3px solid transparent", ui);
        Assert.Contains("::-webkit-scrollbar-thumb:hover{background:var(--faint)}", ui);
        Assert.Contains("::-webkit-scrollbar-thumb:active{background:var(--muted)}", ui);
        Assert.Contains("::-webkit-scrollbar-button{display:none", ui);
        Assert.Contains("::-webkit-scrollbar-track,::-webkit-scrollbar-corner{background:transparent}", ui);
        Assert.DoesNotContain("::-webkit-scrollbar{width:8px;height:8px}", ui);
    }
}
