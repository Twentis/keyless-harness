using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

public class DesktopResponsiveLayoutTests
{
    static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(ms));
        Dispatcher.UIThread.PushFrame(frame);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Topbar_cluster_stays_inside_available_width_and_content_columns_align()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();
        var w = new MainWindow(env) { Width = 900, Height = 700 };
        w.Show();
        try
        {
            Pump(160);
            w.ClosePanel();
            var top = w.GetVisualDescendants().OfType<DockPanel>().Single(x => x.Name == "TopBarInner");
            var flex = w.GetVisualDescendants().OfType<Grid>().First(g => g.Children.OfType<Border>().Any(b => b.Name == "TopCtxPill"));
            var title = w.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "TitleTab");
            Assert.True(flex.MaxWidth <= top.Bounds.Width - Math.Min(240, top.Bounds.Width * 0.35) + 1);
            Assert.True(flex.Bounds.Right <= top.Bounds.Right + 1);

            var banner = w.GetVisualDescendants().OfType<ContentControl>().First(c => c.Margin == new Thickness(24, 12, 24, 0));
            var composer = w.GetVisualDescendants().OfType<Border>().First(b => b.Name == "MainCard")
                .GetVisualDescendants().OfType<StackPanel>().First(p => p.Margin == new Thickness(24, 0, 24, 14));
            var feed = w.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is StackPanel sp && sp.Children.Count >= 0);
            var bannerPoint = banner.TranslatePoint(new Point(0, 0), w)!.Value;
            var composerPoint = composer.TranslatePoint(new Point(0, 0), w)!.Value;
            Assert.True(bannerPoint.X >= title.Bounds.Right);
            Assert.True(composerPoint.X >= bannerPoint.X);
            Assert.NotNull(feed);
        }
        finally { w.Close(); }
    }
}
