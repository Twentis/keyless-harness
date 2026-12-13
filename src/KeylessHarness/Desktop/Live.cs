using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using KeylessHarness.Core;
using static KeylessHarness.Desktop.UiKit;

namespace KeylessHarness.Desktop;

/// <summary>
/// A monospace view that types its content in character by character, like someone writing in an editor.
/// Content is queued as pieces (text, a new line, an action); a timer reveals them, faster when more is waiting,
/// so the view never falls far behind the agent.
/// </summary>
public sealed class TypedView
{
    struct Piece
    {
        public string Text;
        public IBrush Fg;
        public bool Italic, Bold, NewLine;
        public string Gutter;
        public IBrush GutterFg, LineBg, LineMark;
        public Action Act;
    }

    public readonly Control Root;
    public bool Animate = true;
    public event Action<bool> TypingChanged;
    public bool IsTyping { get; private set; }
    public readonly StringBuilder Plain = new();

    readonly StackPanel _lines = new();
    readonly ScrollViewer _scroll;
    readonly Queue<Piece> _q = new();
    readonly DispatcherTimer _timer, _blink;
    readonly bool _wrap, _gutter, _idleCaret;
    readonly int _maxLines;
    readonly double _fs;
    long _pending;
    Piece? _active;
    int _off;
    TextBlock _cur;
    readonly List<(string t, IBrush fg, bool it, bool b)> _segs = new();
    bool _caretOn = true;
    bool _attached, _visible = true, _stopped, _scrollPosted;

    internal static bool ShouldBlink(bool stopped, bool attached, bool visible, bool isTyping, bool idleCaret) =>
        !stopped && attached && visible && (isTyping || idleCaret);

    public TypedView(bool wrap, bool gutter, int maxLines = 3000, bool idleCaret = false, double fontSize = 12.5)
    {
        _wrap = wrap; _gutter = gutter; _maxLines = maxLines; _idleCaret = idleCaret; _fs = fontSize;
        _lines.Margin = new Thickness(0, 8, 0, 16);
        _scroll = new ScrollViewer
        {
            Content = _lines,
            HorizontalScrollBarVisibility = wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        Root = _scroll;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => Safe(Tick);
        _blink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _blink.Tick += (_, _) => Safe(() =>
        {
            if (!ShouldBlink(_stopped, _attached, _visible, IsTyping, _idleCaret) || !_scroll.IsEffectivelyVisible)
            {
                _blink.Stop();
                return;
            }
            _caretOn = !_caretOn;
            if (_cur != null) Render();
        });
        _scroll.PropertyChanged += (_, e) => { if (e.Property == Visual.IsVisibleProperty) SyncBlink(); };
        _scroll.DetachedFromVisualTree += (_, _) => { _attached = false; _timer.Stop(); _blink.Stop(); };
        _scroll.AttachedToVisualTree += (_, _) =>
        {
            _attached = true;
            SyncBlink();
            if (!_stopped && (_active != null || _q.Count > 0)) _timer.Start();
        };
    }

    /// <summary>Stops blinking when this tab or the live pane is hidden; resumes when visible again.</summary>
    public void SetVisible(bool visible)
    {
        if (_visible == visible) return;
        _visible = visible;
        SyncBlink();
    }

    public void Stop()
    {
        _stopped = true;
        _timer.Stop();
        _blink.Stop();
    }

    void SyncBlink()
    {
        var want = ShouldBlink(_stopped, _attached, _visible, IsTyping, _idleCaret) && _scroll.IsEffectivelyVisible;
        if (want)
        {
            if (!_blink.IsEnabled) { _caretOn = true; _blink.Start(); if (_cur != null) Render(); }
        }
        else if (_blink.IsEnabled)
        {
            _blink.Stop();
        }
    }

    // ── queueing ──
    public void Text(string text, IBrush fg = null, bool italic = false, bool bold = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        var parts = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0) Line();
            if (parts[i].Length == 0) continue;
            _q.Enqueue(new Piece { Text = parts[i].Replace("\t", "    "), Fg = fg ?? UiKit.Text, Italic = italic, Bold = bold });
            _pending += parts[i].Length;
        }
        Kick();
    }

    public void Tokens(IEnumerable<Syntax.Tok> toks, IBrush plain = null)
    {
        foreach (var t in toks) Text(t.Text, Syntax.BrushOf(t.Cls, plain), t.Cls == "c");
    }

    /// <summary>Starts a new line; the gutter shows a line number or a sign, LineBg tints the row, LineMark draws a bar on its left.</summary>
    public void Line(string gutter = null, IBrush gutterFg = null, IBrush lineBg = null, IBrush lineMark = null)
    {
        _q.Enqueue(new Piece { NewLine = true, Gutter = gutter, GutterFg = gutterFg, LineBg = lineBg, LineMark = lineMark });
        Kick();
    }

    /// <summary>Runs an action when the typing reaches this point (e.g. switch the file title at the right moment).</summary>
    public void Do(Action a) { _q.Enqueue(new Piece { Act = a }); Kick(); }

    public void Clear()
    {
        _q.Clear(); _active = null; _pending = 0;
        ClearLines();
        SetTyping(false);
        _timer.Stop();
    }

    public void ClearLines() { _lines.Children.Clear(); _cur = null; _segs.Clear(); Plain.Clear(); }

    /// <summary>Shows everything that is still queued at once.</summary>
    public void Flush() { Pump(int.MaxValue); }

    int _suspend;
    /// <summary>Queues many pieces at once and shows them without typing (a file the agent read, a replay).</summary>
    public void Instant(Action fill)
    {
        _suspend++;
        try { fill(); } finally { _suspend--; }
        Pump(int.MaxValue);
    }

    public void ScrollToLine(int line)
    {
        var y = Math.Max(0, (line - 4) * Math.Round(_fs * 1.5));
        Dispatcher.UIThread.Post(() => _scroll.Offset = new Vector(0, y), DispatcherPriority.Background);
    }

    void Kick()
    {
        if (_stopped || _suspend > 0) return;
        if (!Animate) { Pump(int.MaxValue); return; }
        if (!_timer.IsEnabled) _timer.Start();
        SetTyping(true);
    }

    void Tick()
    {
        // ~2 chars per frame when little is waiting; a big backlog drains in about 1.5 s
        var budget = (int)Math.Clamp(_pending / 90, 2, 6000);
        Pump(budget);
    }

    void Pump(int budget)
    {
        var follow = NearBottom();
        bool changed = false;
        while (budget > 0)
        {
            if (_active == null)
            {
                if (_q.Count == 0) break;
                _active = _q.Dequeue(); _off = 0;
            }
            var p = _active.Value;
            if (p.Act != null) { _active = null; try { p.Act(); } catch (Exception e) { CrashLog.Write("live-act", e); } continue; }
            if (p.NewLine) { _active = null; NewLine(p); changed = true; budget--; continue; }
            if (_cur == null) NewLine(new Piece());
            var take = Math.Min(budget, p.Text.Length - _off);
            if (take < p.Text.Length - _off && char.IsHighSurrogate(p.Text[_off + take - 1])) take++;
            var chunk = p.Text.Substring(_off, take);
            if (_segs.Count > 0 && _segs[^1].fg == p.Fg && _segs[^1].it == p.Italic && _segs[^1].b == p.Bold)
                _segs[^1] = (_segs[^1].t + chunk, p.Fg, p.Italic, p.Bold);
            else _segs.Add((chunk, p.Fg, p.Italic, p.Bold));
            Plain.Append(chunk);
            _off += take; budget -= take; _pending -= take; changed = true;
            if (_off >= p.Text.Length) _active = null;
        }
        var done = _active == null && _q.Count == 0;
        if (done) { _timer.Stop(); _pending = 0; SetTyping(false); }
        if (changed || done) Render();
        if (follow && changed && !_scrollPosted)
        {
            _scrollPosted = true;
            Dispatcher.UIThread.Post(() => { _scrollPosted = false; _scroll.ScrollToEnd(); }, DispatcherPriority.Background);
        }
    }

    bool NearBottom() => _scroll.Offset.Y >= _scroll.Extent.Height - _scroll.Viewport.Height - 60;

    void NewLine(Piece p)
    {
        if (_cur != null) Render(final: true);
        _segs.Clear();
        if (_lines.Children.Count > 0 || Plain.Length > 0) Plain.Append('\n');
        _cur = new TextBlock
        {
            FontFamily = Mono, FontSize = _fs, LineHeight = Math.Round(_fs * 1.5), Foreground = UiKit.Text,
            TextWrapping = _wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, MinHeight = Math.Round(_fs * 1.5),
        };
        Control row = _cur;
        if (_gutter)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            g.Children.Add(new TextBlock
            {
                Text = p.Gutter ?? "", FontFamily = Mono, FontSize = _fs - 0.5, LineHeight = Math.Round(_fs * 1.5), Foreground = p.GutterFg ?? Text3,
                TextAlignment = TextAlignment.Right, MinWidth = 52, Margin = new Thickness(6, 0, 10, 0),
            });
            Grid.SetColumn(_cur, 1);
            g.Children.Add(_cur);
            row = g;
        }
        _lines.Children.Add(new Border
        {
            Background = p.LineBg ?? Brushes.Transparent,
            BorderBrush = p.LineMark ?? Brushes.Transparent,
            BorderThickness = new Thickness(2, 0, 0, 0),
            Padding = new Thickness(_gutter ? 0 : 12, 0, 14, 0),
            Child = row,
        });
        while (_lines.Children.Count > _maxLines) _lines.Children.RemoveAt(0);
    }

    void Render(bool final = false)
    {
        if (_cur == null) return;
        var inl = _cur.Inlines ??= new InlineCollection();
        inl.Clear();
        foreach (var (t, fg, it, b) in _segs)
            inl.Add(new Run(t) { Foreground = fg, FontStyle = it ? FontStyle.Italic : FontStyle.Normal, FontWeight = b ? FontWeight.Bold : FontWeight.Normal });
        if (!final && (IsTyping || _idleCaret))
            inl.Add(new Run("▋") { Foreground = _caretOn ? Accent : Brushes.Transparent });
    }

    void SetTyping(bool on)
    {
        if (IsTyping == on) return;
        IsTyping = on;
        _caretOn = true;
        SyncBlink();
        try { TypingChanged?.Invoke(on); } catch { }
    }
}

/// <summary>The live pane in a window of its own (for a second monitor).</summary>
public sealed class LiveWindow : Window
{
    public readonly LivePane Pane;
    readonly MiddleScroll _middleScroll; // P-15: this window has its own scrollers (the pane tabs)

    public LiveWindow(LivePane pane)
    {
        Pane = pane;
        Title = Loc.T("Agent · live — Keyless Harness");
        Width = 640; Height = 760; MinWidth = 360; MinHeight = 300;
        Background = Side;
        Icon = UiKit.WindowIcon;
        Content = pane.Root;
        pane.OnClose = Close;
        _middleScroll = MiddleScroll.Attach(this);
        Closed += (_, _) => pane.Stop();
        Closed += (_, _) => _middleScroll.Dispose();
    }
}
