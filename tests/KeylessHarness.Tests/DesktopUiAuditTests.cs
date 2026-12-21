using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

public class DesktopUiAuditTests
{
    sealed class StubHost : IPanelHost
    {
        public TopLevel Top { get; }
        public StubHost(TopLevel top) => Top = top;
        public void Toast(string text) { }
        public void ClosePanel() { }
        public void OpenPanel(PanelSpec spec) { }
    }

    static double RelLum(Color c)
    {
        static double Ch(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
    }

    static double Contrast(string hexA, string hexB)
    {
        var la = RelLum(Color.Parse(hexA));
        var lb = RelLum(Color.Parse(hexB));
        var hi = Math.Max(la, lb);
        var lo = Math.Min(la, lb);
        return (hi + 0.05) / (lo + 0.05);
    }

    [Fact]
    public void Faint_text_clears_WCAG_AA_contrast_on_panel_and_panel2_across_all_presets()
    {
        foreach (var (id, _) in UiKit.ThemePresetList)
        {
            var vars = UiKit.ResolveThemeVars(id);
            Assert.True(Contrast(vars["faint"], vars["panel"]) >= 4.5, $"{id} faint on panel < 4.5:1");
            Assert.True(Contrast(vars["faint"], vars["panel2"]) >= 4.5, $"{id} faint on panel2 < 4.5:1");
        }
    }

    [Fact]
    public void Desktop_headers_and_code_blocks_follow_unslop_rules()
    {
        var feed = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Feed.cs"));
        Assert.DoesNotContain("\"#F47272\", \"#F5B83D\", \"#3FD68A\"", feed);

        var panels = T.DesktopSrc("Panels");
        Assert.DoesNotContain("Section(\"BOARD\")", panels);
        Assert.DoesNotContain("Section(\"CLAIMED FILES\")", panels);
        Assert.Contains("Section(\"Board\")", panels);
        Assert.Contains("Section(\"Claimed files\")", panels);

        var livePane = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/LivePane.cs"));
        Assert.DoesNotContain("Head(\"BOARD\")", livePane);
        Assert.DoesNotContain("Head(\"CLAIMED FILES\")", livePane);
        Assert.DoesNotContain("Head(\"AGENTS TALKING\")", livePane);
        Assert.DoesNotContain("T(\"THOUGHTS\"", livePane);
        Assert.DoesNotContain("FontStyle.Italic", livePane);
    }

    [AvaloniaFact]
    public void PaletteGrid_and_InstructionsGrid_collapse_cleanly_on_narrow_sheets()
    {
        T.Run(() => Task.CompletedTask);
        using var app = new TestApp();

        // 1. PaletteGrid switches from 3 columns to 2 columns below 480px
        var snap = T.Run(() => Task.FromResult(app.Snapshot()));
        var w1 = new Window { Width = 440, Height = 700, Background = UiKit.Surface };
        var spec1 = Panels.Settings(app, new StubHost(w1), snap, 14, _ => { });
        w1.Content = new ScrollViewer { Content = spec1.Body, Padding = new Thickness(18) };
        w1.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();

        var palGrid = w1.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "PaletteGrid");
        Assert.Equal(3, palGrid.ColumnDefinitions.Count); // *,8,*
        Assert.Equal(5, palGrid.RowDefinitions.Count);    // Auto,8,Auto,8,Auto
        spec1.OnClosed?.Invoke();
        w1.Close();

        // 2. InstructionsGrid switches from 2 columns to 1 column below 500px
        var w2 = new Window { Width = 460, Height = 700, Background = UiKit.Surface };
        var spec2 = Panels.Instructions(app, new StubHost(w2));
        w2.Content = new ScrollViewer { Content = spec2.Body, Padding = new Thickness(18) };
        w2.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();

        var insGrid = w2.GetVisualDescendants().OfType<Grid>().First(g => g.Name == "InstructionsGrid");
        Assert.Single(insGrid.ColumnDefinitions);
        Assert.Equal(3, insGrid.RowDefinitions.Count);
        w2.Close();
    }
}
