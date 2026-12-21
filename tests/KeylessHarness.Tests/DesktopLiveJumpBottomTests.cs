using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Core;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-51: live headless tests for the floating jump-to-bottom button and unread counter.</summary>
public class DesktopLiveJumpBottomTests
{
    /// <summary>Runs the real dispatcher loop (RunJobs alone does not fire DispatcherTimers, and the smooth scroll is one).</summary>
    static void Pump(int ms = 120)
    {
        var frame = new DispatcherFrame();
        var render = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(8) };
        render.Tick += (_, _) => Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        render.Start();
        DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(Math.Max(1, ms)));
        Dispatcher.UIThread.PushFrame(frame);
        render.Stop();
        Dispatcher.UIThread.RunJobs();
    }

    static string FindRepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "KeylessHarness.sln"))) d = d.Parent;
        return d?.FullName ?? AppContext.BaseDirectory;
    }

    [AvaloniaFact]
    public void Live_JumpBottom_appears_on_scroll_up_counts_unread_and_scrolls_to_bottom()
    {
        T.Run(() => Task.CompletedTask);
        var prevLang = Loc.Lang;
        try
        {
            using var env = new TestApp();
            Loc.Lang = "en";
            // 40 messages in the history, so the feed opens several screens tall (as after a restart)
            for (int i = 0; i < 40; i++)
                env.history.Add(new JsonObject { ["type"] = i % 2 == 0 ? "user" : "agent", ["agent"] = "assistant", ["text"] = $"Message #{i}: lorem ipsum dolor sit amet, consectetur adipiscing elit.\nSecond line of message #{i}.", ["at"] = 1700000000000L + i * 1000 });
            var w = new MainWindow(env) { Width = 1240, Height = 820 };
            w.Show();
            try
            {
                Pump(260);
                w.ClosePanel();
                Pump(80);

                Pump(160);

                var sv = w.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is StackPanel sp && sp.Children.Count >= 40);
                var btn = w.GetVisualDescendants().OfType<Button>().First(b => b.Name == "JumpBottomBtn");
                // the button is hidden at first, so its content is not in the visual tree yet: take it from the button itself
                var badge = ((StackPanel)btn.Content).Children.OfType<Border>().First(b => b.Name == "JumpBottomBadge");
                var cnt = (TextBlock)badge.Child;
                Assert.Equal("JumpBottomCount", cnt.Name);
                  Assert.Same(UiKit.AccentInk, cnt.Foreground);
                  Assert.Equal(new CornerRadius(UiKit.RadiusPill), badge.CornerRadius);

                var maxY = Math.Max(0, sv.Extent.Height - sv.Viewport.Height);
                Assert.True(maxY > sv.Viewport.Height * 1.5, $"Expected tall feed, maxY={maxY}, vp={sv.Viewport.Height}");

                // 1. At bottom: button is hidden
                sv.Offset = new Vector(0, maxY);
                Pump(80);
                Assert.False(btn.IsVisible);
                Assert.False(badge.IsVisible);

                // 2. Scroll up >1 screen: button appears, badge still hidden (0 unread)
                sv.Offset = new Vector(0, 0);
                Pump(80);
                Assert.True(btn.IsVisible);
                Assert.False(badge.IsVisible);

                // 3. New live messages arrive while scrolled up: unread count increments
                w.Append(new JsonObject { ["type"] = "agent", ["agent"] = "assistant", ["text"] = "Fresh reply #1 while user reads history", ["at"] = 1700000090000L }, true, replay: false);
                w.Append(new JsonObject { ["type"] = "agent", ["agent"] = "assistant", ["text"] = "Fresh reply #2 while user reads history", ["at"] = 1700000091000L }, true, replay: false);
                Pump(100);
                Assert.True(btn.IsVisible);
                Assert.True(badge.IsVisible);
                Assert.Equal("2", cnt.Text);

                // Save visual verification shot
                var outDir = Path.Combine(FindRepoRoot(), "bin", "p51-check");
                Directory.CreateDirectory(outDir);
                using (var bmp = new RenderTargetBitmap(new PixelSize(1240, 820), new Vector(96, 96)))
                {
                    bmp.Render(w);
                    bmp.Save(Path.Combine(outDir, "p51-desktop.png"));
                }

                // 4. Click button: smoothly scrolls to bottom, resets unread, hides button
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(320);
                var newMaxY = Math.Max(0, sv.Extent.Height - sv.Viewport.Height);
                Assert.True(sv.Offset.Y >= newMaxY - 20, $"Expected near bottom after click: offset={sv.Offset.Y}, maxY={newMaxY}");
                Assert.False(btn.IsVisible);
                Assert.False(badge.IsVisible);

                // 5. New message at bottom: auto-scrolls and keeps button hidden
                w.Append(new JsonObject { ["type"] = "agent", ["agent"] = "assistant", ["text"] = "Reply at bottom", ["at"] = 1700000092000L }, true, replay: false);
                Pump(120);
                Assert.False(btn.IsVisible);
            }
            finally { w.Close(); }
        }
        finally
        {
            Loc.Lang = prevLang;
        }
    }
}
