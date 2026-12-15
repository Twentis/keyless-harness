using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Desktop;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(KeylessHarness.Tests.DesktopLiveApp))]

namespace KeylessHarness.Tests;

/// <summary>The real Desktop app class with its real styles, on the headless platform (a window without a screen).</summary>
public static class DesktopLiveApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<DesktopApp>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// B27 and B25 checked in a live window: real pointer input, the real DispatcherTimer and the real styles and transitions,
/// so nobody has to open the app by hand to see that the wheel button scrolls and the switch slides.
/// Frames are saved to bin/b27-check/ for a look.
/// </summary>
public class DesktopLiveTests
{
    static string Shots { get { var d = T.RepoFile("bin/b27-check"); Directory.CreateDirectory(d); return d; } }

    /// <summary>Lets timers, transitions and layout run for <paramref name="ms"/> of real time.</summary>
    static void Pump(int ms)
    {
        // RunJobs alone does not fire DispatcherTimers: run the real dispatcher loop for that long, with render ticks for transitions
        var frame = new DispatcherFrame();
        var render = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(8) };
        render.Tick += (_, _) => AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        render.Start();
        DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(Math.Max(1, ms)));
        Dispatcher.UIThread.PushFrame(frame);
        render.Stop();
        Dispatcher.UIThread.RunJobs();
    }

    static (Window w, ScrollViewer sv, MiddleScroll ms) ScrollWindow()
    {
        var list = new StackPanel();
        for (var i = 0; i < 300; i++) list.Children.Add(new TextBlock { Text = "row " + i, Height = 20 });
        var sv = new ScrollViewer { Content = list };
        var w = new Window { Width = 400, Height = 400, Content = sv };
        var ms = MiddleScroll.Attach(w);
        w.Show();
        Pump(50);
        return (w, sv, ms);
    }

    static int AnchorMarks(ScrollViewer sv) => AdornerLayer.GetAdornerLayer(sv)?.Children.Count ?? -1;

    [AvaloniaFact]
    public void B27_holding_the_wheel_button_scrolls_away_from_the_anchor_and_letting_go_stops_it()
    {
        var (w, sv, ms) = ScrollWindow();
        Assert.True(sv.Extent.Height > 5000, $"extent {sv.Extent.Height}, viewport {sv.Viewport.Height}");
        w.MouseDown(new Point(200, 200), MouseButton.Middle);
        Assert.True(ms.Phase == MiddleScrollPhase.Pressed, $"the press starts it, phase {ms.Phase}");
        Assert.True(AnchorMarks(sv) > 0, $"the anchor mark shows at the press ({AnchorMarks(sv)})");
        w.MouseMove(new Point(200, 320), RawInputModifiers.MiddleMouseButton);
        Pump(400);
        var y1 = sv.Offset.Y;
        Assert.True(y1 > 50, $"holding below the anchor scrolls down (a pan would stay at 0), got {y1}");
        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b27-hold.png"));
        Pump(300);
        var y2 = sv.Offset.Y;
        Assert.True(y2 > y1, $"it keeps going while the pointer stays still: {y1} -> {y2}");
        w.MouseUp(new Point(200, 320), MouseButton.Middle);
        Pump(50);
        var y3 = sv.Offset.Y;
        Pump(300);
        Assert.Equal(y3, sv.Offset.Y);
        Assert.Equal(0, AnchorMarks(sv));
        Assert.Equal(MiddleScrollPhase.Idle, ms.Phase);
        w.Close();
    }

    [AvaloniaFact]
    public void B27_a_wheel_click_leaves_auto_scroll_on_until_any_click_and_speed_follows_the_distance()
    {
        var (w, sv, ms) = ScrollWindow();
        w.MouseDown(new Point(200, 150), MouseButton.Middle);
        w.MouseUp(new Point(200, 150), MouseButton.Middle);
        Pump(200);
        Assert.Equal(MiddleScrollPhase.AutoScrolling, ms.Phase);
        Assert.Equal(0, sv.Offset.Y); // the pointer is on the anchor: the dead zone
        w.MouseMove(new Point(200, 190));
        Pump(400);
        var near = sv.Offset.Y;
        sv.Offset = new Vector(0, 0);
        w.MouseMove(new Point(200, 330));
        Pump(400);
        var far = sv.Offset.Y;
        Assert.True(near > 0, $"after a click it runs without the button held, got {near}");
        Assert.True(far > near * 2, $"the farther the pointer the faster: {near} vs {far}");
        w.MouseMove(new Point(200, 20));
        var up0 = sv.Offset.Y;
        Pump(300);
        Assert.True(sv.Offset.Y < up0, "above the anchor it scrolls up");
        w.MouseDown(new Point(200, 20), MouseButton.Left);
        w.MouseUp(new Point(200, 20), MouseButton.Left);
        Pump(50);
        var k = sv.Offset.Y;
        Pump(300);
        Assert.Equal(k, sv.Offset.Y);
        Assert.Equal(MiddleScrollPhase.Idle, ms.Phase);
        Assert.Equal(0, AnchorMarks(sv));
        w.Close();
    }

    [AvaloniaFact]
    public void B25_the_switch_thumb_slides_on_a_click_and_the_switch_sits_at_the_right_edge()
    {
        var cb = new CheckBox { Content = "Confirm risky actions" };
        var w = new Window { Width = 420, Height = 120, Content = new StackPanel { Margin = new Thickness(20), Children = { cb } } };
        w.Show();
        Pump(100);
        var thumb = cb.GetVisualDescendants().OfType<Border>().First(b => b.Name == "SwitchThumb");
        var track = cb.GetVisualDescendants().OfType<Border>().First(b => b.Name == "SwitchTrack");
        Assert.Equal(2, thumb.Margin.Left, 1);
        var trackX = track.TranslatePoint(new Point(0, 0), cb)!.Value.X;
        Assert.True(trackX + track.Bounds.Width > cb.Bounds.Width - 16, $"the switch is at the right edge of the row: track at {trackX}, row {cb.Bounds.Width}");
        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b25-off.png"));

        var p = cb.TranslatePoint(new Point(30, cb.Bounds.Height / 2), w)!.Value; // on the label, far from the switch: the whole row clicks
        w.MouseDown(p, MouseButton.Left);
        w.MouseUp(p, MouseButton.Left);
        Assert.True(cb.IsChecked == true);
        var between = false;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 400)
        {
            Pump(8);
            var m = thumb.Margin.Left;
            if (m > 3 && m < 17) between = true;
        }
        Assert.True(between, "the thumb passes through the middle: it slides, it does not jump");
        Assert.Equal(18, thumb.Margin.Left, 1);
        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b25-on.png"));
        w.Close();
    }
}
