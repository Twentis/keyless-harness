using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace KeylessHarness.Desktop;

/// <summary>Where the middle-mouse scroll is (P-15).</summary>
public enum MiddleScrollPhase
{
    Idle,
    /// <summary>The wheel button is down and the pointer has not moved far yet: letting go now is a click that switches auto-scroll on.</summary>
    Pressed,
    /// <summary>The wheel button is down and the pointer moved: the content is dragged along with it (pan).</summary>
    Dragging,
    /// <summary>A click switched auto-scroll on: the content runs away from the anchor, faster the farther the pointer is from it.</summary>
    AutoScrolling,
}

/// <summary>What a mouse button going down did to the machine.</summary>
public enum MiddleScrollPress
{
    /// <summary>Not the wheel button, and nothing was running: not ours.</summary>
    Ignored,
    /// <summary>The wheel button went down: pan or auto-scroll may start.</summary>
    Started,
    /// <summary>Auto-scroll was running: this click ended it.</summary>
    Stopped,
}

/// <summary>What a scroller can do right now, as plain numbers (so the rules need no window).</summary>
public readonly record struct ScrollMetrics(double ExtentW, double ExtentH, double ViewW, double ViewH, bool CanX = true, bool CanY = true)
{
    /// <summary>How far it can scroll sideways (0 when that axis is switched off).</summary>
    public double MaxX => CanX ? Math.Max(0, ExtentW - ViewW) : 0;
    /// <summary>How far it can scroll down (0 when that axis is switched off).</summary>
    public double MaxY => CanY ? Math.Max(0, ExtentH - ViewH) : 0;
    /// <summary>Content is larger than the view on an axis that scrolls (a rounding crumb does not count).</summary>
    public bool Overflows => MaxX > MiddleScrollMath.Epsilon || MaxY > MiddleScrollMath.Epsilon;
}

/// <summary>The numbers of middle-mouse scrolling: dead zone, speed, clamping, which scroller to take.</summary>
public static class MiddleScrollMath
{
    /// <summary>Layout rounds sizes, so a difference below this is not an overflow.</summary>
    public const double Epsilon = 0.5;
    /// <summary>How far the pointer must move with the button down before a click becomes a drag.</summary>
    public const double DragThreshold = 6;
    /// <summary>Auto-scroll does not move while the pointer is this close to the anchor (on an axis).</summary>
    public const double DeadZone = 12;
    /// <summary>Pixels per second for each pixel beyond the dead zone.</summary>
    public const double Gain = 8;
    /// <summary>The fastest auto-scroll, pixels per second.</summary>
    public const double MaxSpeed = 2400;
    /// <summary>A timer tick longer than this (a stall) does not make the content jump.</summary>
    public const double MaxStep = 0.1;

    /// <summary>An offset inside [0, max].</summary>
    public static double Clamp(double value, double max)
        => double.IsNaN(value) ? 0 : Math.Clamp(value, 0, Math.Max(0, double.IsNaN(max) ? 0 : max));

    /// <summary>Auto-scroll speed on one axis (pixels per second, signed) for the pointer's distance from the anchor on that axis.</summary>
    public static double AutoSpeed(double delta)
    {
        var d = Math.Abs(delta);
        if (double.IsNaN(d) || d <= DeadZone) return 0;
        return Math.Sign(delta) * Math.Min(MaxSpeed, (d - DeadZone) * Gain);
    }

    /// <summary>The first of <paramref name="selfAndAncestors"/> (nearest first) that has something to scroll, or null.</summary>
    public static T FirstScrollable<T>(IEnumerable<T> selfAndAncestors, Func<T, ScrollMetrics> metrics) where T : class
    {
        if (selfAndAncestors == null) return null;
        foreach (var c in selfAndAncestors)
            if (c != null && metrics(c).Overflows) return c;
        return null;
    }
}

/// <summary>
/// The state machine of middle-mouse scrolling, without any window: Idle -> Pressed -> Dragging (pan) -> Idle,
/// or Idle -> Pressed -> AutoScrolling (a click) -> Idle. Positions are in the scroller's own coordinates.
/// </summary>
public sealed class MiddleScrollMachine
{
    public MiddleScrollPhase Phase { get; private set; }
    /// <summary>Where the wheel button went down.</summary>
    public double AnchorX { get; private set; }
    public double AnchorY { get; private set; }
    /// <summary>The last pointer position seen.</summary>
    public double PointerX { get; private set; }
    public double PointerY { get; private set; }
    double _startX, _startY; // the scroller's offset when the button went down

    /// <summary>A mouse button went down. While auto-scroll runs any button ends it; otherwise only the wheel button starts something.</summary>
    public MiddleScrollPress Press(bool middle, double x, double y, double offsetX, double offsetY)
    {
        if (Phase == MiddleScrollPhase.AutoScrolling) { Stop(); return MiddleScrollPress.Stopped; }
        if (!middle) return MiddleScrollPress.Ignored;
        AnchorX = PointerX = x; AnchorY = PointerY = y;
        _startX = offsetX; _startY = offsetY;
        Phase = MiddleScrollPhase.Pressed;
        return MiddleScrollPress.Started;
    }

    /// <summary>
    /// The pointer moved. While the button is down and the pointer is past the threshold, returns true with the offset that keeps the content under the pointer
    /// (pan: the content follows the hand). In every other phase returns false.
    /// </summary>
    public bool Move(double x, double y, double maxX, double maxY, out double offsetX, out double offsetY)
    {
        offsetX = _startX; offsetY = _startY;
        if (Phase == MiddleScrollPhase.Idle) return false;
        PointerX = x; PointerY = y;
        if (Phase == MiddleScrollPhase.AutoScrolling) return false;
        var dx = x - AnchorX;
        var dy = y - AnchorY;
        if (Phase == MiddleScrollPhase.Pressed)
        {
            if (Math.Sqrt(dx * dx + dy * dy) < MiddleScrollMath.DragThreshold) return false;
            Phase = MiddleScrollPhase.Dragging;
        }
        offsetX = MiddleScrollMath.Clamp(_startX - dx, maxX);
        offsetY = MiddleScrollMath.Clamp(_startY - dy, maxY);
        return true;
    }

    /// <summary>A mouse button went up. The wheel button: a drag ends; a click without a drag switches auto-scroll on. Returns the phase after.</summary>
    public MiddleScrollPhase Release(bool middle)
    {
        if (!middle) return Phase;
        if (Phase == MiddleScrollPhase.Pressed) Phase = MiddleScrollPhase.AutoScrolling;
        else if (Phase == MiddleScrollPhase.Dragging) Phase = MiddleScrollPhase.Idle;
        return Phase;
    }

    /// <summary>
    /// A timer tick of auto-scroll after <paramref name="dtSeconds"/>: the new offset, clamped to [0, max]. Returns true when it differs from the current one.
    /// Nothing moves outside auto-scroll or while the pointer is in the dead zone.
    /// </summary>
    public bool Tick(double dtSeconds, double offsetX, double offsetY, double maxX, double maxY, out double newX, out double newY)
    {
        newX = offsetX; newY = offsetY;
        if (Phase != MiddleScrollPhase.AutoScrolling) return false;
        var dt = double.IsNaN(dtSeconds) ? 0 : Math.Clamp(dtSeconds, 0, MiddleScrollMath.MaxStep);
        newX = MiddleScrollMath.Clamp(offsetX + MiddleScrollMath.AutoSpeed(PointerX - AnchorX) * dt, maxX);
        newY = MiddleScrollMath.Clamp(offsetY + MiddleScrollMath.AutoSpeed(PointerY - AnchorY) * dt, maxY);
        return newX != offsetX || newY != offsetY;
    }

    /// <summary>Back to Idle from anywhere (Esc, the window lost focus or closed, the pointer capture was lost).</summary>
    public void Stop() => Phase = MiddleScrollPhase.Idle;
}

/// <summary>
/// Middle-mouse scrolling for a window (P-15). Hold the wheel button over a scroller and drag to pan it, or click the wheel button once to start auto-scroll from that point
/// (the farther the pointer from the anchor, the faster). Any click, Esc, the window losing focus or closing ends it.
/// Events are caught on the window while they tunnel down, so it works over the chat, the sidebar, panels, the terminal, files and diffs alike.
/// </summary>
public sealed class MiddleScroll : IDisposable
{
    readonly Window _w;
    readonly MiddleScrollMachine _m = new();
    readonly DispatcherTimer _timer;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    ScrollViewer _sv;
    IPointer _pointer;
    Cursor _hand, _all;
    Cursor _wCursor, _svCursor; // the cursors from before the mode started
    bool _cursorSet, _disposed;
    long _lastTicks;

    public MiddleScrollPhase Phase => _m.Phase;

    /// <summary>Switches middle-mouse scrolling on for <paramref name="window"/>; it stops by itself when the window closes.</summary>
    public static MiddleScroll Attach(Window window) => new(window);

    MiddleScroll(Window w)
    {
        _w = w ?? throw new ArgumentNullException(nameof(w));
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += OnTick;
        w.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        w.PointerCaptureLost += OnCaptureLost;
        w.Deactivated += OnDeactivated;
        w.Closed += OnClosed;
    }

    /// <summary>What a scroller can do now: its overflow and which axes scroll at all.</summary>
    public static ScrollMetrics Metrics(ScrollViewer sv) => new(
        sv.Extent.Width, sv.Extent.Height, sv.Viewport.Width, sv.Viewport.Height,
        sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled,
        sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled);

    /// <summary>The nearest scroller at or above <paramref name="source"/> that has something to scroll, or null.</summary>
    public static ScrollViewer FindScroller(Visual source)
        => source == null ? null : MiddleScrollMath.FirstScrollable(source.GetSelfAndVisualAncestors().OfType<ScrollViewer>(), Metrics);

    static (double x, double y) MaxOffset(ScrollViewer sv) { var m = Metrics(sv); return (m.MaxX, m.MaxY); }

    void OnPressed(object sender, PointerPressedEventArgs e)
    {
        if (_disposed) return;
        var middle = e.GetCurrentPoint(_w).Properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed;
        if (_m.Phase == MiddleScrollPhase.AutoScrolling)
        {
            // any click leaves auto-scroll; the wheel click that does it is not passed on, the others still reach what they were aimed at
            _m.Press(middle, 0, 0, 0, 0);
            End();
            if (middle) e.Handled = true;
            return;
        }
        if (!middle) return;
        var sv = FindScroller(e.Source as Visual);
        if (sv == null) return;
        var p = e.GetPosition(sv);
        _m.Press(true, p.X, p.Y, sv.Offset.X, sv.Offset.Y);
        _sv = sv;
        _pointer = e.Pointer;
        e.Pointer.Capture(_w); // so the drag goes on (and ends) even when the pointer leaves the window
        e.Handled = true;
    }

    void OnMoved(object sender, PointerEventArgs e)
    {
        if (_disposed || _m.Phase == MiddleScrollPhase.Idle || _sv == null) return;
        var holding = _m.Phase != MiddleScrollPhase.AutoScrolling;
        if (holding && !e.GetCurrentPoint(_w).Properties.IsMiddleButtonPressed) { Stop(); return; } // the release never came
        if (_sv.GetVisualRoot() == null) { Stop(); return; }
        var before = _m.Phase;
        var p = e.GetPosition(_sv);
        var (mx, my) = MaxOffset(_sv);
        if (_m.Move(p.X, p.Y, mx, my, out var x, out var y)) _sv.Offset = new Vector(x, y);
        if (before != _m.Phase) ShowCursor(); // the pointer moved far enough: now it is a drag
        if (holding) e.Handled = true;
    }

    void OnReleased(object sender, PointerReleasedEventArgs e)
    {
        if (_disposed || e.InitialPressMouseButton != MouseButton.Middle) return;
        if (_m.Phase is not (MiddleScrollPhase.Pressed or MiddleScrollPhase.Dragging)) return;
        e.Handled = true;
        if (_m.Release(true) == MiddleScrollPhase.AutoScrolling) { ReleaseCapture(); StartAuto(); }
        else End();
    }

    void OnCaptureLost(object sender, PointerCaptureLostEventArgs e)
    {
        // something else took the pointer in the middle of a drag; our own release in ReleaseCapture() comes with the phase already changed
        if (!_disposed && _m.Phase is MiddleScrollPhase.Pressed or MiddleScrollPhase.Dragging) Stop();
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (_disposed || _m.Phase == MiddleScrollPhase.Idle || e.Key != Key.Escape) return;
        Stop();
        e.Handled = true; // Esc only leaves the mode: it must not also close the panel under it
    }

    void OnDeactivated(object sender, EventArgs e) => Stop();

    void OnClosed(object sender, EventArgs e) => Dispose();

    void OnTick(object sender, EventArgs e) => UiKit.Safe(Tick);

    void Tick()
    {
        if (_disposed || _m.Phase != MiddleScrollPhase.AutoScrolling || _sv == null) { _timer.Stop(); return; }
        if (_sv.GetVisualRoot() == null || !_sv.IsEffectivelyVisible) { Stop(); return; } // the panel it belonged to closed
        var now = _clock.ElapsedTicks;
        var dt = (now - _lastTicks) / (double)Stopwatch.Frequency;
        _lastTicks = now;
        var (mx, my) = MaxOffset(_sv);
        if (_m.Tick(dt, _sv.Offset.X, _sv.Offset.Y, mx, my, out var x, out var y)) _sv.Offset = new Vector(x, y);
    }

    void StartAuto()
    {
        _lastTicks = _clock.ElapsedTicks;
        ShowCursor();
        _timer.Start();
    }

    void ShowCursor()
    {
        var c = _m.Phase == MiddleScrollPhase.Dragging ? (_hand ??= new Cursor(StandardCursorType.Hand))
              : _m.Phase == MiddleScrollPhase.AutoScrolling ? (_all ??= new Cursor(StandardCursorType.SizeAll))
              : null;
        if (c == null) return;
        if (!_cursorSet) { _wCursor = _w.Cursor; _svCursor = _sv?.Cursor; _cursorSet = true; }
        _w.Cursor = c;
        if (_sv != null) _sv.Cursor = c;
    }

    void RestoreCursor()
    {
        if (!_cursorSet) return;
        _cursorSet = false;
        _w.Cursor = _wCursor;
        if (_sv != null) _sv.Cursor = _svCursor;
    }

    void ReleaseCapture()
    {
        var p = _pointer;
        _pointer = null;
        try { if (p != null && ReferenceEquals(p.Captured, _w)) p.Capture(null); } catch { }
    }

    /// <summary>Leaves the mode: the timer stops, the cursor and the pointer go back.</summary>
    void End()
    {
        _timer.Stop();
        RestoreCursor();
        ReleaseCapture();
        _sv = null;
    }

    /// <summary>Leaves whatever is running (Esc, focus lost, the window closing).</summary>
    public void Stop()
    {
        _m.Stop();
        End();
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
        _timer.Tick -= OnTick;
        _w.RemoveHandler(InputElement.PointerPressedEvent, OnPressed);
        _w.RemoveHandler(InputElement.PointerMovedEvent, OnMoved);
        _w.RemoveHandler(InputElement.PointerReleasedEvent, OnReleased);
        _w.RemoveHandler(InputElement.KeyDownEvent, OnKey);
        _w.PointerCaptureLost -= OnCaptureLost;
        _w.Deactivated -= OnDeactivated;
        _w.Closed -= OnClosed;
        _hand?.Dispose();
        _all?.Dispose();
    }
}
