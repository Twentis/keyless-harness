using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// P-15 / B27 in the Desktop window: middle-mouse scrolling as in a browser. Pressing the wheel button over a scroller puts an anchor there and the content
/// scrolls away from it, faster the farther the pointer is; the content is never dragged along with the pointer. Holding the button and letting go ends it;
/// a short wheel click leaves it on until any click, Esc, focus loss or closing.
/// The window needs the Avalonia platform and cannot be built here, so the rules are checked on the plain-number state machine (MiddleScrollMachine, MiddleScrollMath)
/// and the wiring is read from the sources.
/// </summary>
public class MiddleScrollTests
{
    static string Src(string rel) => File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/" + rel));
    static ScrollMetrics M(double extentW, double extentH, double viewW, double viewH, bool canX = true, bool canY = true) => new(extentW, extentH, viewW, viewH, canX, canY);

    /// <summary>Auto-scroll left on by a wheel click at (100, 100); the pointer is now at (px, py).</summary>
    static MiddleScrollMachine Auto(double px, double py)
    {
        var m = new MiddleScrollMachine();
        m.Press(true, 100, 100);
        Assert.Equal(MiddleScrollPhase.AutoScrolling, m.Release(true));
        m.Move(px, py);
        return m;
    }

    /// <summary>The wheel button held at (100, 100) and the pointer moved to (px, py) without letting go.</summary>
    static MiddleScrollMachine Held(double px, double py)
    {
        var m = new MiddleScrollMachine();
        m.Press(true, 100, 100);
        m.Move(px, py);
        return m;
    }

    // ── which scroller ──

    [Fact]
    public void Taller_content_overflows_downwards()
    {
        var m = M(300, 1000, 300, 400);
        Assert.True(m.Overflows);
        Assert.Equal(600, m.MaxY);
        Assert.Equal(0, m.MaxX);
        Assert.True(m.ScrollsY);
        Assert.False(m.ScrollsX);
    }

    [Fact]
    public void Wider_content_overflows_sideways()
    {
        var m = M(900, 200, 300, 200);
        Assert.True(m.Overflows);
        Assert.Equal(600, m.MaxX);
        Assert.Equal(0, m.MaxY);
        Assert.True(m.ScrollsX);
        Assert.False(m.ScrollsY);
    }

    [Fact]
    public void Content_that_fits_does_not_overflow()
    {
        Assert.False(M(300, 400, 300, 400).Overflows);
        Assert.False(M(100, 100, 300, 400).Overflows); // smaller than the view
        Assert.False(M(0, 0, 0, 0).Overflows);         // a scroller that has not been measured yet
    }

    [Fact]
    public void A_rounding_crumb_is_not_an_overflow()
    {
        Assert.False(M(300, 400.3, 300, 400).Overflows);
        Assert.True(M(300, 401, 300, 400).Overflows);
    }

    [Fact]
    public void An_axis_that_is_switched_off_does_not_count()
    {
        var noX = M(900, 200, 300, 200, canX: false);
        Assert.False(noX.Overflows);
        Assert.Equal(0, noX.MaxX);
        var noY = M(300, 900, 300, 200, canY: false);
        Assert.False(noY.Overflows);
        Assert.Equal(0, noY.MaxY);
    }

    [Fact]
    public void The_nearest_scroller_with_something_to_scroll_is_taken()
    {
        var chain = new[] { "code block", "message list", "window body" }; // nearest first
        var got = MiddleScrollMath.FirstScrollable(chain, s => s == "code block" ? M(300, 100, 300, 100) : M(300, 900, 300, 400));
        Assert.Equal("message list", got); // the code block fits, so the list around it scrolls
        got = MiddleScrollMath.FirstScrollable(chain, _ => M(300, 900, 300, 400));
        Assert.Equal("code block", got);
    }

    [Fact]
    public void With_nothing_to_scroll_there_is_no_target()
    {
        Assert.Null(MiddleScrollMath.FirstScrollable(new[] { "a", "b" }, _ => M(100, 100, 100, 100)));
        Assert.Null(MiddleScrollMath.FirstScrollable(Array.Empty<string>(), _ => M(1, 100, 1, 10)));
        Assert.Null(MiddleScrollMath.FirstScrollable<string>(null, _ => M(1, 100, 1, 10)));
    }

    [Fact]
    public void A_scroll_viewer_reports_its_own_axes()
    {
        var sv = new ScrollViewer(); // default: sideways off, down on
        var m = MiddleScroll.Metrics(sv);
        Assert.False(m.CanX);
        Assert.True(m.CanY);
        Assert.False(m.Overflows); // nothing measured yet
        sv.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto;
        Assert.True(MiddleScroll.Metrics(sv).CanX);
        sv.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        Assert.False(MiddleScroll.Metrics(sv).CanY);
        sv.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden; // hidden bars still scroll
        Assert.True(MiddleScroll.Metrics(sv).CanY);
    }

    [Fact]
    public void Nothing_above_the_pointer_means_no_scroller()
    {
        Assert.Null(MiddleScroll.FindScroller(null));
        Assert.Null(MiddleScroll.FindScroller(new Border()));
        Assert.Null(MiddleScroll.FindScroller(new ScrollViewer())); // it exists but has nothing to scroll
    }

    [Fact]
    public void The_cursor_shows_the_axes_that_scroll()
    {
        Assert.Equal(StandardCursorType.SizeNorthSouth, MiddleScroll.CursorFor(M(300, 1000, 300, 400))); // a vertical list
        Assert.Equal(StandardCursorType.SizeWestEast, MiddleScroll.CursorFor(M(900, 200, 300, 200)));    // a wide code block
        Assert.Equal(StandardCursorType.SizeAll, MiddleScroll.CursorFor(M(900, 900, 300, 300)));         // both
    }

    // ── the numbers ──

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(-5)]
    [InlineData(MiddleScrollMath.DeadZone)]
    [InlineData(-MiddleScrollMath.DeadZone)]
    public void Auto_scroll_does_not_move_in_the_dead_zone(double delta) => Assert.Equal(0, MiddleScrollMath.AutoSpeed(delta));

    [Fact]
    public void Auto_scroll_speed_counts_from_the_edge_of_the_dead_zone_and_has_a_sign()
    {
        Assert.Equal(10 * MiddleScrollMath.Gain, MiddleScrollMath.AutoSpeed(MiddleScrollMath.DeadZone + 10), 6);
        Assert.Equal(-10 * MiddleScrollMath.Gain, MiddleScrollMath.AutoSpeed(-MiddleScrollMath.DeadZone - 10), 6);
    }

    [Fact]
    public void The_farther_the_pointer_the_faster_up_to_a_limit()
    {
        Assert.True(MiddleScrollMath.AutoSpeed(100) > MiddleScrollMath.AutoSpeed(50));
        Assert.True(MiddleScrollMath.AutoSpeed(50) > MiddleScrollMath.AutoSpeed(20));
        Assert.Equal(MiddleScrollMath.MaxSpeed, MiddleScrollMath.AutoSpeed(100_000));
        Assert.Equal(-MiddleScrollMath.MaxSpeed, MiddleScrollMath.AutoSpeed(-100_000));
        Assert.Equal(0, MiddleScrollMath.AutoSpeed(double.NaN));
    }

    [Fact]
    public void An_offset_is_kept_inside_the_scroller()
    {
        Assert.Equal(0, MiddleScrollMath.Clamp(-5, 100));
        Assert.Equal(100, MiddleScrollMath.Clamp(150, 100));
        Assert.Equal(50, MiddleScrollMath.Clamp(50, 100));
        Assert.Equal(0, MiddleScrollMath.Clamp(5, -3));  // nothing to scroll
        Assert.Equal(0, MiddleScrollMath.Clamp(double.NaN, 10));
        Assert.Equal(0, MiddleScrollMath.Clamp(5, double.NaN));
    }

    // ── press and hold (B27: auto-scroll from the anchor, not a pan) ──

    [Fact]
    public void Other_buttons_do_not_start_anything()
    {
        var m = new MiddleScrollMachine();
        Assert.Equal(MiddleScrollPress.Ignored, m.Press(false, 10, 10));
        Assert.Equal(MiddleScrollPhase.Idle, m.Phase);
        Assert.False(m.Running);
        Assert.Equal(MiddleScrollPhase.Idle, m.Release(false));
        Assert.False(m.Move(50, 50));
        Assert.False(m.Tick(0.05, 10, 10, 1000, 1000, out _, out _));
    }

    [Fact]
    public void The_wheel_button_going_down_puts_the_anchor_there_and_starts_at_once()
    {
        var m = new MiddleScrollMachine();
        Assert.Equal(MiddleScrollPress.Started, m.Press(true, 120, 80));
        Assert.Equal(MiddleScrollPhase.Pressed, m.Phase);
        Assert.True(m.Running);
        Assert.Equal(120, m.AnchorX);
        Assert.Equal(80, m.AnchorY);
    }

    [Fact]
    public void A_small_move_is_still_a_press_and_nothing_moves_yet()
    {
        var m = new MiddleScrollMachine();
        m.Press(true, 100, 100);
        Assert.False(m.Move(103, 104)); // 5 px: under the threshold
        Assert.Equal(MiddleScrollPhase.Pressed, m.Phase);
        Assert.False(m.Tick(0.05, 0, 300, 0, 1000, out _, out var y)); // inside the dead zone
        Assert.Equal(300, y);
    }

    [Fact]
    public void Moving_away_with_the_button_held_scrolls_from_the_anchor_like_a_browser()
    {
        var m = Held(100, 100 + MiddleScrollMath.DeadZone + 50); // 50 below the dead zone
        Assert.Equal(MiddleScrollPhase.Holding, m.Phase);
        Assert.True(m.Tick(0.05, 200, 300, 500, 1000, out var x, out var y));
        Assert.Equal(200, x);
        Assert.Equal(300 + 50 * MiddleScrollMath.Gain * 0.05, y, 6); // the content goes down (the offset grows): it runs, it is not dragged
        m.Tick(0.05, 200, y, 500, 1000, out _, out var y2);
        Assert.True(y2 > y); // and it keeps going while the pointer stays put
    }

    [Fact]
    public void Holding_above_the_anchor_scrolls_up()
    {
        var m = Held(100, 100 - MiddleScrollMath.DeadZone - 50);
        Assert.True(m.Tick(0.05, 0, 300, 0, 1000, out _, out var y));
        Assert.True(y < 300);
    }

    [Fact]
    public void The_move_itself_never_sets_the_offset()
    {
        var m = new MiddleScrollMachine();
        m.Press(true, 100, 100);
        Assert.True(m.Move(100, 150));  // true only because the phase changed: a press became a hold
        Assert.False(m.Move(100, 300)); // later moves only change the speed
        Assert.Equal(300, m.PointerY);
        Assert.Equal(100, m.AnchorY);   // the anchor stays where the button went down
    }

    [Fact]
    public void Letting_go_after_a_hold_ends_it()
    {
        var m = Held(100, 160);
        Assert.Equal(MiddleScrollPhase.Idle, m.Release(true));
        Assert.False(m.Running);
        Assert.False(m.Tick(0.05, 0, 0, 1000, 1000, out _, out _));
    }

    [Fact]
    public void Another_button_changes_nothing_while_the_wheel_is_held()
    {
        var m = new MiddleScrollMachine();
        m.Press(true, 100, 100);
        Assert.Equal(MiddleScrollPhase.Pressed, m.Release(false));
        m.Move(100, 160);
        Assert.Equal(MiddleScrollPhase.Holding, m.Release(false));
        Assert.Equal(MiddleScrollPress.Ignored, m.Press(false, 5, 5));
        Assert.Equal(MiddleScrollPress.Ignored, m.Press(true, 5, 5)); // a second wheel press does not move the anchor
        Assert.Equal(100, m.AnchorX);
        Assert.Equal(MiddleScrollPhase.Holding, m.Phase);
    }

    // ── click: auto-scroll stays on ──

    [Fact]
    public void A_wheel_click_without_moving_leaves_auto_scroll_on_at_the_anchor()
    {
        var m = new MiddleScrollMachine();
        m.Press(true, 100, 100);
        m.Move(102, 101); // a twitch
        Assert.Equal(MiddleScrollPhase.AutoScrolling, m.Release(true));
        Assert.Equal(100, m.AnchorX);
        Assert.Equal(100, m.AnchorY);
    }

    [Fact]
    public void Nothing_moves_in_the_dead_zone()
    {
        var m = Auto(100 + MiddleScrollMath.DeadZone, 100 - MiddleScrollMath.DeadZone);
        Assert.False(m.Tick(0.016, 50, 50, 1000, 1000, out var x, out var y));
        Assert.Equal(50, x);
        Assert.Equal(50, y);
    }

    [Fact]
    public void A_pointer_below_the_anchor_scrolls_down_in_proportion_to_the_time()
    {
        var m = Auto(100, 100 + MiddleScrollMath.DeadZone + 50); // 50 beyond the dead zone: 50 * Gain px/s
        Assert.True(m.Tick(0.05, 50, 50, 1000, 1000, out var x, out var y));
        Assert.Equal(50, x);
        Assert.Equal(50 + 50 * MiddleScrollMath.Gain * 0.05, y, 6);
        m.Tick(0.1, 50, 50, 1000, 1000, out _, out var y2);
        Assert.Equal(50 + 50 * MiddleScrollMath.Gain * 0.1, y2, 6); // twice the time, twice the way
    }

    [Fact]
    public void A_pointer_above_scrolls_up_and_left_right_work_the_same()
    {
        var up = Auto(100, 100 - MiddleScrollMath.DeadZone - 50);
        up.Tick(0.05, 50, 50, 1000, 1000, out var x, out var y);
        Assert.Equal(50, x);
        Assert.Equal(50 - 50 * MiddleScrollMath.Gain * 0.05, y, 6);

        var right = Auto(100 + MiddleScrollMath.DeadZone + 50, 100);
        right.Tick(0.05, 50, 50, 1000, 1000, out x, out y);
        Assert.Equal(50 + 50 * MiddleScrollMath.Gain * 0.05, x, 6);
        Assert.Equal(50, y);

        var left = Auto(100 - MiddleScrollMath.DeadZone - 50, 100);
        left.Tick(0.05, 50, 50, 1000, 1000, out x, out _);
        Assert.Equal(50 - 50 * MiddleScrollMath.Gain * 0.05, x, 6);
    }

    [Fact]
    public void The_dead_zone_is_per_axis()
    {
        var m = Auto(100 + 5, 100 + MiddleScrollMath.DeadZone + 50); // sideways: inside; down: outside
        m.Tick(0.05, 50, 50, 1000, 1000, out var x, out var y);
        Assert.Equal(50, x);
        Assert.True(y > 50);
    }

    [Fact]
    public void The_farther_the_pointer_the_faster_it_goes()
    {
        Auto(100, 160).Tick(0.05, 0, 0, 1000, 1000, out _, out var near);
        Auto(100, 300).Tick(0.05, 0, 0, 1000, 1000, out _, out var far);
        Assert.True(far > near && near > 0);
    }

    [Fact]
    public void A_stalled_tick_does_not_make_the_content_jump()
    {
        var m = Auto(100, 100 + MiddleScrollMath.DeadZone + 50);
        m.Tick(5, 0, 0, 1000, 1000, out _, out var stalled);
        m.Tick(MiddleScrollMath.MaxStep, 0, 0, 1000, 1000, out _, out var capped);
        Assert.Equal(capped, stalled, 6);
        m.Tick(-1, 0, 0, 1000, 1000, out _, out var back); // a clock that went backwards
        Assert.Equal(0, back);
        m.Tick(double.NaN, 0, 0, 1000, 1000, out _, out var nan);
        Assert.Equal(0, nan);
    }

    [Fact]
    public void Auto_scroll_stops_at_the_ends()
    {
        var down = Auto(100, 600);
        Assert.True(down.Tick(0.1, 995, 995, 1000, 1000, out _, out var y));
        Assert.Equal(1000, y);
        Assert.False(down.Tick(0.1, 1000, 1000, 1000, 1000, out _, out y)); // already at the bottom: nothing to set
        Assert.Equal(1000, y);
        var up = Auto(100, -400);
        Assert.True(up.Tick(0.1, 3, 3, 1000, 1000, out _, out y));
        Assert.Equal(0, y);
        Assert.False(up.Tick(0.1, 0, 0, 1000, 1000, out _, out _));
    }

    [Fact]
    public void An_axis_with_nothing_to_scroll_stays_put()
    {
        var m = Auto(600, 600); // far right and far down
        Assert.True(m.Tick(0.1, 0, 10, 0, 1000, out var x, out var y)); // no sideways room
        Assert.Equal(0, x);
        Assert.True(y > 10);
    }

    [Fact]
    public void Moving_the_pointer_in_auto_scroll_only_changes_the_speed()
    {
        var m = Auto(100, 100);
        Assert.False(m.Move(100, 400));
        Assert.Equal(MiddleScrollPhase.AutoScrolling, m.Phase);
        Assert.Equal(400, m.PointerY);
        Assert.True(m.Tick(0.05, 0, 0, 1000, 1000, out _, out var y));
        Assert.True(y > 0);
    }

    [Theory]
    [InlineData(MiddleScrollPhase.Pressed)]
    [InlineData(MiddleScrollPhase.Holding)]
    [InlineData(MiddleScrollPhase.AutoScrolling)]
    public void The_timer_moves_the_content_in_every_running_phase(MiddleScrollPhase phase)
    {
        var m = new MiddleScrollMachine();
        m.Press(true, 100, 100);
        if (phase == MiddleScrollPhase.AutoScrolling) m.Release(true);
        if (phase == MiddleScrollPhase.Holding) m.Move(100, 400);
        else m.Move(100, 104); // keeps a press a press
        if (phase == MiddleScrollPhase.AutoScrolling) m.Move(100, 400);
        Assert.Equal(phase, m.Phase);
        var moved = m.Tick(0.05, 10, 10, 1000, 1000, out _, out var y);
        Assert.Equal(phase != MiddleScrollPhase.Pressed, moved); // a press is still inside the dead zone
        Assert.Equal(phase != MiddleScrollPhase.Pressed, y > 10);
    }

    // ── leaving the mode ──

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Any_click_ends_auto_scroll_and_does_not_start_another(bool wheel)
    {
        var m = Auto(100, 400);
        Assert.Equal(MiddleScrollPress.Stopped, m.Press(wheel, 300, 300));
        Assert.Equal(MiddleScrollPhase.Idle, m.Phase);
        Assert.False(m.Tick(0.05, 0, 0, 1000, 1000, out _, out _));
    }

    [Fact]
    public void Stop_leaves_every_phase()
    {
        var m = new MiddleScrollMachine();
        m.Press(true, 1, 1);
        m.Stop();
        Assert.Equal(MiddleScrollPhase.Idle, m.Phase);
        m.Press(true, 1, 1);
        m.Move(1, 100);
        Assert.Equal(MiddleScrollPhase.Holding, m.Phase);
        m.Stop();
        Assert.Equal(MiddleScrollPhase.Idle, m.Phase);
        var a = Auto(1, 1);
        a.Stop();
        Assert.Equal(MiddleScrollPhase.Idle, a.Phase);
        Assert.False(a.Tick(0.05, 0, 0, 10, 10, out _, out _));
    }

    [Fact]
    public void After_it_ended_it_can_start_again_from_a_new_anchor()
    {
        var m = Auto(100, 400);
        m.Stop();
        Assert.Equal(MiddleScrollPress.Started, m.Press(true, 20, 30));
        Assert.Equal(20, m.AnchorX);
        Assert.Equal(30, m.AnchorY);
        Assert.Equal(MiddleScrollPhase.AutoScrolling, m.Release(true));
        m.Move(20, 30);
        Assert.False(m.Tick(0.05, 5, 6, 1000, 1000, out _, out _)); // the pointer is on the anchor: the dead zone
    }

    // ── wiring ──

    [Fact]
    public void The_main_window_switches_it_on_and_stops_it_when_it_closes()
    {
        var mw = Src("MainWindow.cs");
        Assert.Contains("readonly MiddleScroll _middleScroll;", mw);
        Assert.Contains("_middleScroll = MiddleScroll.Attach(this);", mw);
        Assert.Matches(@"\n\s+Closed \+= \(_, _\) =>\s*\{[^}]*_middleScroll\.Dispose\(\);", mw);
    }

    [Fact]
    public void The_live_window_has_it_too_and_stops_it_when_it_closes()
    {
        var live = Src("Live.cs");
        Assert.Contains("readonly MiddleScroll _middleScroll;", live);
        Assert.Contains("_middleScroll = MiddleScroll.Attach(this);", live);
        Assert.Contains("Closed += (_, _) => _middleScroll.Dispose();", live);
        Assert.Contains("Closed += (_, _) => pane.Stop();", live); // the pane still stops with its window (B22)
    }

    [Fact]
    public void Every_window_of_the_desktop_app_has_middle_mouse_scrolling()
    {
        var all = Directory.GetFiles(T.RepoFile("src/KeylessHarness/Desktop"), "*.cs").Select(File.ReadAllText).ToList();
        var windows = all.Sum(s => Regex.Matches(s, @"class \w+ : Window\b").Count);
        var attached = all.Sum(s => Regex.Matches(s, @"MiddleScroll\.Attach\(this\)").Count);
        Assert.True(windows >= 2); // the main window and the live window
        Assert.Equal(windows, attached); // one per window: two would scroll twice as fast
    }

    [Fact]
    public void It_listens_on_the_window_while_events_tunnel_down_so_it_works_over_everything()
    {
        var ms = Src("MiddleScroll.cs");
        foreach (var ev in new[] { "PointerPressedEvent, OnPressed", "PointerMovedEvent, OnMoved", "PointerReleasedEvent, OnReleased", "KeyDownEvent, OnKey" })
            Assert.Contains("w.AddHandler(InputElement." + ev + ", RoutingStrategies.Tunnel, handledEventsToo: true);", ms);
        Assert.Contains("FirstScrollable(source.GetSelfAndVisualAncestors().OfType<ScrollViewer>(), Metrics)", ms); // the nearest scroller above the pointer that has overflow
    }

    [Fact]
    public void B27_a_held_wheel_button_never_drags_the_content()
    {
        var ms = Src("MiddleScroll.cs");
        var onMoved = Regex.Match(ms, @"void OnMoved\(object sender, PointerEventArgs e\)\s*\{(?<body>[\s\S]*?)\n    \}").Groups["body"].Value;
        Assert.NotEmpty(onMoved);
        Assert.DoesNotContain("_sv.Offset", onMoved); // a move only changes the speed; the timer moves the content
        Assert.DoesNotContain("Dragging", ms);
        Assert.DoesNotContain("StandardCursorType.Hand", ms); // no grab hand: it is not a pan
        Assert.Matches(@"_m\.Press\(true, p\.X, p\.Y\);[\s\S]*?StartAuto\(\);", ms); // auto-scroll starts at the press, not at the release
    }

    [Fact]
    public void An_anchor_mark_shows_where_the_wheel_went_down_and_goes_away_with_the_mode()
    {
        var ms = Src("MiddleScroll.cs");
        Assert.Matches(@"void StartAuto\(\)\s*\{[^}]*ShowAnchor\(\);", ms);
        Assert.Contains("AdornerLayer.GetAdornerLayer(_sv)", ms);
        Assert.Contains("IsHitTestVisible = false", ms); // the mark never takes the pointer
        Assert.Matches(@"void End\(\)\s*\{[^}]*HideAnchor\(\);", ms);
    }

    [Fact]
    public void It_ends_on_Esc_focus_loss_closing_and_a_lost_pointer()
    {
        var ms = Src("MiddleScroll.cs");
        Assert.Matches(@"e\.Key != Key\.Escape\) return;\s*Stop\(\);\s*e\.Handled = true;", ms); // Esc must not also close the open panel
        Assert.Contains("w.Deactivated += OnDeactivated;", ms);
        Assert.Contains("void OnDeactivated(object sender, EventArgs e) => Stop();", ms);
        Assert.Contains("w.Closed += OnClosed;", ms);
        Assert.Contains("void OnClosed(object sender, EventArgs e) => Dispose();", ms);
        Assert.Contains("w.PointerCaptureLost += OnCaptureLost;", ms);
        Assert.Contains("if (_sv.GetVisualRoot() == null || !_sv.IsEffectivelyVisible) { Stop(); return; }", ms); // its scroller went away on a timer tick
    }

    [Fact]
    public void The_timer_starts_in_one_place_and_never_outlives_the_mode()
    {
        var ms = Src("MiddleScroll.cs");
        Assert.Single(Regex.Matches(ms, @"_timer\.Start\(\)")); // only StartAuto starts it
        Assert.Matches(@"void StartAuto\(\)\s*\{[^}]*_timer\.Start\(\);", ms);
        Assert.Matches(@"void End\(\)\s*\{\s*_timer\.Stop\(\);", ms);                 // every way out goes through End
        Assert.Matches(@"public void Stop\(\)\s*\{\s*_m\.Stop\(\);\s*End\(\);", ms);
        Assert.Matches(@"public void Dispose\(\)\s*\{\s*if \(_disposed\) return;\s*Stop\(\);", ms);
        Assert.Contains("_timer.Tick -= OnTick;", ms);
        foreach (var ev in new[] { "PointerPressedEvent, OnPressed", "PointerMovedEvent, OnMoved", "PointerReleasedEvent, OnReleased", "KeyDownEvent, OnKey" })
            Assert.Contains("_w.RemoveHandler(InputElement." + ev + ");", ms);
        Assert.Contains("_w.Deactivated -= OnDeactivated;", ms);
        Assert.Contains("_w.Closed -= OnClosed;", ms);
    }

    [Fact]
    public void The_cursor_changes_while_it_runs_and_goes_back()
    {
        var ms = Src("MiddleScroll.cs");
        Assert.Contains("StandardCursorType.SizeNorthSouth", ms);
        Assert.Contains("StandardCursorType.SizeAll", ms);
        Assert.Matches(@"void End\(\)\s*\{\s*_timer\.Stop\(\);\s*RestoreCursor\(\);\s*ReleaseCapture\(\);", ms);
        Assert.Contains("_w.Cursor = _wCursor;", ms); // what it was before
    }

    [Fact]
    public void Only_the_wheel_click_that_ends_auto_scroll_is_swallowed()
    {
        var ms = Src("MiddleScroll.cs");
        Assert.Contains("if (middle) e.Handled = true;", ms);
        Assert.Matches(@"if \(!middle\) return;\s*var sv = FindScroller", ms); // a left or right press over a quiet window is not ours
    }

    [Fact]
    public void The_rules_do_not_need_a_window()
    {
        var ms = Src("MiddleScroll.cs");
        var rules = ms.Substring(0, ms.IndexOf("public sealed class MiddleScroll : IDisposable", StringComparison.Ordinal));
        foreach (var word in new[] { "ScrollViewer", "Dispatcher", "Visual", "Window", "Cursor" })
            Assert.DoesNotContain(word, rules.Substring(rules.IndexOf("namespace", StringComparison.Ordinal))); // the state machine and the numbers are plain C#
    }
}
