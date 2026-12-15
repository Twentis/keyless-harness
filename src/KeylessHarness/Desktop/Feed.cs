using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Core;
using static KeylessHarness.Desktop.UiKit;
using static KeylessHarness.Desktop.RawText;

namespace KeylessHarness.Desktop;

/// <summary>A running terminal command: output streams into it while the command runs.</summary>
public sealed class CommandCard
{
    public readonly Control Root;
    readonly SelectableTextBlock _out;
    readonly ScrollViewer _scroll;
    readonly Border _badge;
    readonly TextBlock _badgeText;
    readonly StringBuilder _buf = new();
    internal const int FlushIntervalMs = 60;
    readonly DispatcherTimer _flushTimer;
    bool _dirty;
    long _lastFlushMs;

    public CommandCard(string command, string cwd, string agent = null, IBrush agentColor = null)
    {
        _badgeText = T("● running", 11, Accent, FontWeight.Medium);
        _badgeText.FontFamily = Mono;
        _badge = new Border { Background = AccentBg, CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2), Child = _badgeText, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 0, 0, 0) };

        var head = new DockPanel();
        DockPanel.SetDock(_badge, Dock.Right);
        head.Children.Add(_badge);
        var prompt = T("$", 12.5, Green, FontWeight.Bold);
        prompt.FontFamily = Mono;
        prompt.VerticalAlignment = VerticalAlignment.Top;
        var cmd = new SelectableTextBlock { FontFamily = Mono, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        Syntax.Fill(cmd.Inlines!, Syntax.Lines(command, "sh"));
        var cmdRow = FlexRow(cmd, prompt, cmd);
        cmdRow.VerticalAlignment = VerticalAlignment.Top;
        head.Children.Add(cmdRow);

        _out = new SelectableTextBlock { FontFamily = Mono, FontSize = 12, Foreground = Text2, TextWrapping = TextWrapping.Wrap };
        _scroll = new ScrollViewer { MaxHeight = 260, Content = _out, IsVisible = false, Margin = new Thickness(0, 8, 0, 0) };

        var body = new StackPanel();
        body.Children.Add(head);
        if (!string.IsNullOrEmpty(agent)) cwd = $"{agent} · {cwd}";
        if (!string.IsNullOrEmpty(cwd)) { var c = Raw(cwd, 11, Text3); c.FontFamily = Mono; c.Margin = new Thickness(18, 2, 0, 0); body.Children.Add(c); }
        body.Children.Add(_scroll);
        _flushTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FlushIntervalMs) };
        _flushTimer.Tick += (_, _) => Safe(FlushOutput);
        Root = Card(body, Code, Edge, 12, 8);
        Root.DetachedFromVisualTree += (_, _) => _flushTimer.Stop();
    }

    static readonly Regex Ansi = new(@"\x1B(?:\[[0-9;?]*[ -/]*[@-~]|\][^\x07]*\x07|[@-Z\\-_])", RegexOptions.Compiled);
    public static string StripAnsi(string s) => Ansi.Replace(s ?? "", "").Replace("\r\n", "\n").Replace("\r", "");

    public void Append(string chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return;
        _buf.Append(StripAnsi(chunk));
        if (_buf.Length > 30_000) _buf.Remove(0, _buf.Length - 24_000);
        _dirty = true;
        var now = Environment.TickCount64;
        if (!_scroll.IsVisible || now - _lastFlushMs >= FlushIntervalMs) FlushOutput();
        else if (!_flushTimer.IsEnabled) _flushTimer.Start();
    }

    /// <summary>Applies buffered output to the TextBlock at most once per FlushIntervalMs (or immediately on Finish).</summary>
    public void FlushOutput()
    {
        _flushTimer.Stop();
        if (!_dirty) return;
        _dirty = false;
        _lastFlushMs = Environment.TickCount64;
        var text = _buf.ToString().TrimEnd('\r', '\n');
        _out.Text = text;
        _scroll.IsVisible = text.Length > 0;
        if (_scroll.IsVisible) _scroll.ScrollToEnd();
    }

    public void Stop() => _flushTimer.Stop();

    public void Finish(int code, string secs, bool killed)
    {
        FlushOutput();
        var ok = code == 0 && !killed;
        _badgeText.Text = (ok ? Loc.F("✓ exit 0 · {0} s", secs) : Loc.F("✗ exit {0}", code) + (killed ? " · " + Loc.T("timeout") : "") + Loc.F(" · {0} s", secs));
        _badgeText.Foreground = ok ? Green : Red;
        _badge.Background = ok ? GreenBg : RedBg;
    }
}

public sealed class FeedCallbacks
{
    public Action<string> Copy;
    public Action<string> Answer;
    public Action<string, bool> OpenShared;
    /// <summary>B26-d: resolves a shared attachment fid to its copy in SHARE_DIR (&lt;fid&gt;/&lt;name&gt;); ev["src"] is fallback.</summary>
    public Func<string, string> ResolveShared;
    public Action<string> OpenFile;
    public Action<string> OpenPreview;
    public Action<string> UndoFile;
    /// <summary>P-4: puts a quoted fragment above the input (right-click "Quote" on chat text, or Ctrl+Shift+Q).</summary>
    public Action<string> Quote;
    public Func<double> FontSize = () => 14;
    /// <summary>The colour of a team agent (by name); null outside a team.</summary>
    public Func<string, IBrush> AgentColor = _ => null;
}

/// <summary>Turns keyless events into chat controls. Program noise (server, tunnel) is kept out of the chat.</summary>
public static class Feed
{
    /// <summary>System notices that belong in the chat; the rest go to the activity log.</summary>
    /// <summary>Settings → "Show program notices in the chat". Off: errors, warnings and connections go to the activity log only.</summary>
    public static bool ShowSystem;

    public static bool IsChatSystem(string level, string text)
    {
        if (!ShowSystem) return false;
        if (level == "guard") return true;
        if (level == "info") return false;
        var t = (text ?? "").ToLowerInvariant();
        string[] noise = { "ngrok", "tunnel", "local server", "web ui", "/ui/", "settings saved", "local network", "remote access", "working folder", "lan:", "phone", "paired" };
        if (noise.Any(t.Contains)) return false;
        return true;
    }

    public static string SearchText(JsonObject ev)
    {
        var sb = new StringBuilder();
        foreach (var k in new[] { "text", "command", "path", "name", "summary", "query" }) sb.Append(Js.Str(ev[k])).Append(' ');
        return sb.ToString();
    }

    /// <summary>
    /// P-16: a message of the user is a checkpoint of the chat, which the navigator in the header jumps to. This is what it keeps of one:
    /// the text and when it was sent. Null for every other kind of event. The window registers the control it built for the message
    /// under these (MainWindow.Append), so the navigator can find it on screen; the feed itself stays as it was.
    /// </summary>
    public static (string text, long at)? UserCheckpoint(JsonObject ev)
    {
        if (ev == null || Js.Str(ev["type"]) != "user") return null;
        return (Js.Str(ev["text"]), (long)Js.NumOr(ev["at"], Js.Now()));
    }

    public static (Control ctrl, CommandCard cmd) Build(JsonObject ev, FeedCallbacks cb)
    {
        var r = BuildCore(ev, cb);
        if (cb.Quote != null && r.ctrl != null && Js.Str(ev["type"]) is "user" or "agent" or "team" or "question") AddQuoteMenu(r.ctrl, cb.Quote);
        if (cb.Quote != null && r.ctrl != null && Js.Str(ev["type"]) is "user" or "agent" or "team" or "question") AddQuoteButton(r.ctrl, cb.Quote);
        return r;
    }

    /// <summary>P-4: the chat text block where the user last selected something (for Ctrl+Shift+Q).</summary>
    public static SelectableTextBlock LastSelection;

    /// <summary>P-4: right-click on chat text offers "Quote" (the selection, or the whole block when nothing is selected) and "Copy".</summary>
    public static void AddQuoteMenu(Control root, Action<string> quote)
    {
        var blocks = root.GetLogicalDescendants().OfType<SelectableTextBlock>().ToList();
        if (root is SelectableTextBlock self) blocks.Insert(0, self);
        foreach (var tb in blocks)
        {
            var block = tb; var picked = "";
            var q = new MenuItem { Header = Loc.T("Quote") };
            q.Click += (_, _) => { if (picked.Length > 0) quote(picked); };
            var c = new MenuItem { Header = Loc.T("Copy") };
            c.Click += (_, _) => block.Copy();
            var fly = new MenuFlyout();
            fly.Items.Add(q); fly.Items.Add(c);
            fly.Opening += (_, _) => picked = QuoteText(block);
            block.ContextFlyout = fly;
            block.AddHandler(InputElement.PointerReleasedEvent, (_, _) => LastSelection = block, handledEventsToo: true);
        }
    }

    /// <summary>P-4: what "Quote" takes from a text block: the selection, or all of its text when nothing is selected.</summary>
    public static string QuoteText(SelectableTextBlock tb)
    {
        var sel = tb.SelectedText ?? "";
        if (sel.Trim().Length > 0) return sel.Trim();
        return ((tb.Inlines is { Count: > 0 } ins ? ins.Text : tb.Text) ?? "").Trim();
    }

    // ── B26-i: the floating "Quote" button over a selection (Web `#quoteBtn`) ──

    static Button _quoteBtn;
    static Border _quoteHost;
    static TopLevel _quoteTop;
    static SelectableTextBlock _quoteBlock;
    static Action<string> _quoteRun;
    static bool _quoteDismissHooked;
    internal static int QuoteHookCalls;

    static bool _quoteViewportPrimed;
    static Rect _quoteLastViewport;

    static void OnQuoteViewportChanged(object sender, EffectiveViewportChangedEventArgs e)
    {
        QuoteHookCalls++;
        if (!ReferenceEquals(_quoteBlock, sender)) return;
        // Avalonia raises an initial EffectiveViewportChanged right after subscribing; only hide when the viewport actually shifts.
        if (!_quoteViewportPrimed) { _quoteViewportPrimed = true; _quoteLastViewport = e.EffectiveViewport; return; }
        if (e.EffectiveViewport != _quoteLastViewport) HideQuote();
    }

    static void OnQuoteLayoutUpdated(object sender, EventArgs e)
    {
        QuoteHookCalls++;
        if (sender is not SelectableTextBlock tb || !ReferenceEquals(_quoteBlock, tb) || _quoteBtn == null) return;
        var l = TopLevel.GetTopLevel(tb) is { } t ? OverlayLayer.GetOverlayLayer(t) : null;
        if (l != null && PlaceQuote(tb, l, _quoteBtn)) _quoteBtn.IsVisible = true;
    }

    static void UnhookQuoteBlock()
    {
        _quoteViewportPrimed = false;
        if (_quoteBlock == null) return;
        _quoteBlock.EffectiveViewportChanged -= OnQuoteViewportChanged;
        _quoteBlock.LayoutUpdated -= OnQuoteLayoutUpdated;
    }

    /// <summary>
    /// B26-i: a small "Quote" button floats above a non-empty selection in a message, as `#quoteBtn` does in the
    /// web UI. A click hands the selection to <see cref="FeedCallbacks.Quote"/> and hides the button; an empty
    /// selection, a press anywhere else or a scroll hides it as well. The button lives in the window's overlay
    /// layer, so it does not move the message and stays above the cards.
    /// </summary>
    public static void AddQuoteButton(Control root, Action<string> quote)
    {
        if (root == null || quote == null) return;
        var blocks = root.GetLogicalDescendants().OfType<SelectableTextBlock>().ToList();
        if (root is SelectableTextBlock self) blocks.Insert(0, self);
        foreach (var block in blocks)
        {
            var tb = block;
            tb.PropertyChanged += (_, e) =>
            {
                if (e.Property != SelectableTextBlock.SelectionStartProperty && e.Property != SelectableTextBlock.SelectionEndProperty) return;
                if ((tb.SelectedText ?? "").Trim().Length > 0) ShowQuote(tb, quote);
                else if (ReferenceEquals(_quoteBlock, tb)) HideQuote();
            };
            // an empty click into the block drops the selection: the button goes with it
            tb.AddHandler(InputElement.PointerReleasedEvent, (_, _) =>
            {
                if (ReferenceEquals(_quoteBlock, tb) && (tb.SelectedText ?? "").Trim().Length == 0) HideQuote();
            }, handledEventsToo: true);
            // the feed was cleared or the message removed: nothing left to quote
            tb.DetachedFromVisualTree += (_, _) => { if (ReferenceEquals(_quoteBlock, tb)) HideQuote(); };
        }
    }

    /// <summary>B26-i: hides the floating quote button (testing and window cleanup use it too).</summary>
    public static void HideQuote()
    {
        UnhookQuoteBlock();
        if (_quoteBtn != null) _quoteBtn.IsVisible = false;
        if (_quoteHost != null) _quoteHost.IsVisible = false;
        _quoteBlock = null;
        _quoteRun = null;
    }

    static void ShowQuote(SelectableTextBlock block, Action<string> quote)
    {
        var top = TopLevel.GetTopLevel(block);
        var layer = top == null ? null : OverlayLayer.GetOverlayLayer(top);
        if (layer == null) return;
        if (!ReferenceEquals(_quoteTop, top))
        {
            _quoteBtn = null;
            _quoteHost = null;
            _quoteTop = top;
            _quoteDismissHooked = false;
        }
        if (_quoteHost == null || _quoteHost.Parent == null)
        {
            var btn = new Button
            {
                Name = "QuoteBtn",
                Content = Loc.T("Quote"),
                FontSize = 12,
                Padding = new Thickness(10, 4),
                Background = Surface2,
                Foreground = Text,
                BorderBrush = Edge2,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Cursor = new Cursor(StandardCursorType.Hand),
            };
            btn.Click += (_, _) =>
            {
                var block = _quoteBlock;
                var picked = (block?.SelectedText ?? "").Trim();
                var run = _quoteRun;
                HideQuote();
                if (block != null) { block.SelectionStart = 0; block.SelectionEnd = 0; } // the highlight goes with it, as in the web UI
                if (picked.Length > 0) run?.Invoke(picked);
            };
            // Web `#quoteBtn` floats over the text with `box-shadow:0 2px 8px rgba(0,0,0,.25)`; the shadow is what
            // keeps it readable where it overlaps the line above, so the button gets the same elevation here.
            var host = new Border
            {
                Name = "QuoteHost",
                Child = btn,
                IsVisible = false,
                BoxShadow = BoxShadows.Parse("0 2 8 0 #40000000"),
                CornerRadius = new CornerRadius(8),
                IsHitTestVisible = true,
            };
            layer.Children.Add(host);
            _quoteBtn = btn;
            _quoteHost = host;
        }
        if (!_quoteDismissHooked && top != null)
        {
            _quoteDismissHooked = true;
            // a press anywhere but on the button drops it, exactly like a click outside the web button
            top.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
            {
                if (_quoteHost == null || !_quoteHost.IsVisible) return;
                var src = e.Source as Visual;
                if (src != null && src.GetSelfAndVisualAncestors().Contains(_quoteHost)) return;
                HideQuote();
            }, handledEventsToo: true);
        }
        if (!ReferenceEquals(_quoteBlock, block))
        {
            UnhookQuoteBlock();
            _quoteBlock = block;
            // B26-i: subscribe LayoutUpdated & EffectiveViewportChanged only on the active quoted block (O(1) per frame)
            _quoteBlock.EffectiveViewportChanged += OnQuoteViewportChanged;
            _quoteBlock.LayoutUpdated += OnQuoteLayoutUpdated;
        }
        _quoteRun = quote;
        _quoteHost.IsVisible = PlaceQuote(block, layer, _quoteHost);
        _quoteBtn.IsVisible = _quoteHost.IsVisible;
        // a fresh window reports no size until its first layout pass: place the button again once it is measured
        if (_quoteHost.IsVisible)
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_quoteBlock, block) && _quoteHost is { IsVisible: true }) PlaceQuote(block, layer, _quoteHost);
            }, DispatcherPriority.Loaded);
    }

    static bool PlaceQuote(SelectableTextBlock block, Canvas layer, Control host)
    {
        // SelectableTextBlock draws its text itself (it is a TextBlock, not a templated control), so the lines
        // of the selection come straight from its TextLayout. During a layout rebuild the layout is null for a
        // moment: then the button keeps its last spot and the LayoutUpdated hook calls us again.
        var layout = block.TextLayout;
        var origin = block.TranslatePoint(new Point(0, 0), layer);
        if (layout == null || origin == null) return false;
        host.Measure(Size.Infinity);
        var w = Math.Max(56, host.DesiredSize.Width);
        var h = Math.Max(20, host.DesiredSize.Height);
        var a = Math.Max(0, Math.Min(block.SelectionStart, block.SelectionEnd));
        var b = Math.Max(block.SelectionStart, block.SelectionEnd);
        var rects = b > a ? layout.HitTestTextRange(a, b - a).ToList() : new List<Rect>();
        if (rects.Count == 0) rects.Add(layout.HitTestTextPosition(a));
        var r = rects[0];
        foreach (var q in rects) r = r.Union(q); // the bounding box of the whole selection, as DOM Range.getBoundingClientRect
        var pt = block.TranslatePoint(new Point(block.Padding.Left + r.Left, block.Padding.Top + r.Top), layer);
        if (pt == null) return false;
        // Web `#quoteBtn`: top = rect.top > 44 ? rect.top - 36 : rect.bottom + 8, left = rect centre - half the button.
        // The button floats over the text, centred over the selection; over the first line it drops under it instead.
        var y = pt.Value.Y > 44 ? pt.Value.Y - h - 6 : pt.Value.Y + r.Height + 8;
        var x = pt.Value.X + r.Width / 2 - w / 2;
        // the overlay layer has no size until it is laid out for the first time: fall back to the window then
        var area = layer.Bounds;
        if (area.Width <= 0 || area.Height <= 0)
        {
            var client = TopLevel.GetTopLevel(block)?.ClientSize ?? default;
            area = client.Width > 0 && client.Height > 0 ? new Rect(client) : new Rect(0, 0, 1024, 768);
        }
        var maxX = Math.Max(8, area.Width - w - 8);
        var maxY = Math.Max(8, area.Height - h - 8);
        Canvas.SetLeft(host, Math.Clamp(x, 8, maxX));
        Canvas.SetTop(host, Math.Clamp(y, 8, maxY));
        return true;
    }

    /// <summary>P-4: a quoted fragment: a muted block with a bar on the left (in a sent message and above the input).</summary>
    public static Border QuoteBox(string quote, double fs, Control trailing = null)
    {
        var tb = new SelectableTextBlock { Text = quote ?? "", FontSize = fs, FontFamily = Sans, Foreground = Text2, TextWrapping = TextWrapping.Wrap, MaxLines = 6, TextTrimming = TextTrimming.CharacterEllipsis };
        Control body = tb;
        if (trailing != null)
        {
            var dp = new DockPanel();
            DockPanel.SetDock(trailing, Dock.Right);
            dp.Children.Add(trailing); dp.Children.Add(tb);
            body = dp;
        }
        return new Border { BorderBrush = Text3, BorderThickness = new Thickness(2, 0, 0, 0), Background = Surface2, CornerRadius = new CornerRadius(0, 6, 6, 0), Padding = new Thickness(10, 5, 6, 6), Child = body };
    }

    static (Control ctrl, CommandCard cmd) BuildCore(JsonObject ev, FeedCallbacks cb)
    {
        var type = Js.Str(ev["type"]);
        var time = KeylessHarness.App.Hhmm((long)Js.NumOr(ev["at"], Js.Now()));
        switch (type)
        {
            case "user": return (User(ev, time, cb), null);
            case "team": return (TeamMsg(ev, time, cb), null);
            case "board":
                {
                    var act = Js.Str(ev["action"]); var st = Js.Str(ev["status"]); var who = Js.Str(ev["assignee"]);
                    var what = UiText.BoardAction(act, st);
                    var byPart = Js.Str(ev["by"]) is { Length: > 0 } by ? " · " + Loc.F("by {0}", by) : "";
                    return (Mini(Ic.Check, Loc.F("Board #{0} {1}", Js.Str(ev["id"]), what), Js.Str(ev["title"]) + (who.Length > 0 ? $" · {who}" : "") + byPart, null, null, st == "done" ? Green : st == "blocked" ? Red : Text3), null);
                }
            case "claims": return (Mini(Ic.Shield, Loc.T(Js.Truthy(ev["release"]) ? "Released files" : "Claimed files") + " · " + Js.Str(ev["agent"]), Js.Slice(Js.Str(ev["text"]), 0, 160)), null);
            case "agent": return (Agent(ev, time, cb), null);
            case "thought": return (Thought(ev, time), null);
            case "command": { var c = new CommandCard(Js.Str(ev["command"]), Js.Str(ev["cwd"]), Js.Str(ev["agent"]), cb.AgentColor(Js.Str(ev["agent"]))); return (c.Root, c); }
            case "file": return (FileCard(ev, cb), null);
            case "tool": return (Mini(Ic.Wrench, (Js.Str(ev["source"]) == "api" ? $"API · {Js.Str(ev["key"])} · " : "") + Js.Str(ev["name"]), Js.Str(ev["summary"])), null);
            case "search": return (Search(ev), null);
            case "job":
                {
                    var st = Js.Str(ev["status"]);
                    var d = st == "started" ? Js.Str(ev["command"]) : st == "killed" ? Loc.T("stopped") : Loc.F("finished, exit {0}", Js.Str(ev["exitCode"]));
                    return (Mini(Ic.Layers, Loc.F("Background job #{0}", Js.Str(ev["jid"])), d), null);
                }
            case "memory": return (Mini(Ic.Brain, Js.Str(ev["action"]) == "add" ? "Remembered" : "Forgot", Js.Slice(Js.Str(ev["text"]), 0, 160)), null);
            case "question": return (Question(ev, cb), null);
            case "attachment": return (Attachment(ev, cb), null);
            case "preview": return (Mini(Ic.File, "Page ready", Js.Str(ev["path"]), () => (cb.OpenPreview ?? cb.OpenFile)?.Invoke(Js.Str(ev["path"])), "Open"), null);
            case "approval_done":
                {
                    if (Js.Truthy(ev["silent"])) return (null, null);
                    var r = Js.Str(ev["result"]);
                    var reason = Js.Str(ev["reason"]);
                    var (label, color) = r switch
                    {
                        "y" => ("Allowed", Green),
                        "a" => ("Allowed everything for this session", Green),
                        "timeout" => ("Not confirmed in time — denied", Red),
                        _ => ("Denied" + (reason.Length > 0 ? ": " + reason : ""), Red),
                    };
                    return (Mini(r is "y" or "a" ? Ic.Check : Ic.X, label, "", null, null, color), null);
                }
            case "system":
                {
                    var lvl = Js.Str(ev["level"]);
                    var txt = Js.Str(ev["text"]);
                    if (!IsChatSystem(lvl, txt)) return (null, null);
                    return (Notice(lvl, txt), null);
                }
            case "error": return ShowSystem ? (Notice("error", Js.Str(ev["text"])), null) : (null, null);
            case "panel": return (Panel(ev), null);
            case "divider": return (Divider(Js.Str(ev["text"])), null);
            default: return (null, null);
        }
    }

    /// <summary>A console-style header over a message: "❯ you · 12:30" or "◆ agent · 12:31".</summary>
    static Control Who(string mark, string name, IBrush color, string time, Control right = null, bool literalName = false)
    {
        var d = new DockPanel();
        if (right != null) { DockPanel.SetDock(right, Dock.Right); d.Children.Add(right); }
        var m = T(mark, 12, color, FontWeight.Bold); m.FontFamily = Mono;
        var n = new TextBlock { Text = literalName ? name : Loc.T(name), FontSize = 12, FontFamily = Mono, Foreground = color, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var t = T(time, 11, Text3); t.FontFamily = Mono;
        d.Children.Add(FlexRow(n, m, n, t));
        return d;
    }

    static Control User(JsonObject ev, string time, FeedCallbacks cb)
    {
        // B26: a right-aligned bubble like Web .user .bubble (panel2, line2, 12px, 10/14 padding), the time and routing under it
        var inner = new StackPanel { Spacing = 6 };
        var to = ev["to"] is JsonArray toA && toA.Count > 0 ? " → " + string.Join(", ", toA.Select(x => Js.Str(x))) : "";
        var src = Js.Str(ev["source"]);
        var metaText = (src.StartsWith("api:") ? "API · " + src[4..] + " · " : "") + time + to + (Js.Truthy(ev["queued"]) ? " · " + Loc.T("waiting for the agent") : "");
        var quote = Js.Str(ev["quote"]);
        if (quote.Length > 0) inner.Children.Add(QuoteBox(quote, cb.FontSize() - 1)); // P-4
        var text = Js.Str(ev["text"]);
        if (text.Length > 0) inner.Children.Add(Sel(text, cb.FontSize(), Text));
        if (ev["skills"] is JsonArray sks && sks.Count > 0)
        {
            var wp = new WrapPanel();
            foreach (var sk in sks)
            {
                var auto = Js.Truthy(Js.Get(sk, "auto"));
                var chip = new Border
                {
                    Background = auto ? Surface2 : AccentBg, CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 2), Margin = new Thickness(0, 0, 6, 4),
                    Child = T("/" + Js.Str(Js.Get(sk, "name")) + (auto ? " · " + Loc.T("auto") : ""), 11, auto ? Text3 : Text2),
                };
                if (auto) ToolTip.SetTip(chip, Loc.F("Applied by itself because of: {0}", Js.Str(Js.Get(sk, "why"))));
                wp.Children.Add(chip);
            }
            inner.Children.Add(wp);
        }
        if (ev["files"] is JsonArray files && files.Count > 0)
        {
            var wp = new WrapPanel();
            foreach (var f in files)
            {
                var chip = Card(Row(Icon(Ic.Attach, 12, Text3), T($"{Js.Str(Js.Get(f, "name"))} · {KeylessHarness.App.FmtSize(Js.NumOr(Js.Get(f, "size"), 0))}", 11.5, Text2)), Surface, Edge, 5, 7);
                chip.Margin = new Thickness(0, 0, 6, 4);
                wp.Children.Add(chip);
            }
            inner.Children.Add(wp);
        }
        var bubble = new Border
        {
            Name = "UserBubble",
            Background = Surface2,
            BorderBrush = Edge2,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(RadiusCard),
            Padding = new Thickness(14, 10, 14, 10),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = inner,
        };
        var meta = T(metaText, 11, Text3);
        meta.Name = "UserMeta";
        meta.FontFamily = Mono;
        meta.HorizontalAlignment = HorizontalAlignment.Right;
        return new StackPanel
        {
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(64, 8, 0, 0), // Web keeps the bubble within 85% of the column
            Children = { bubble, meta },
        };
    }

    /// <summary>Agents talking to each other: "backend → lead".</summary>
    static Control TeamMsg(JsonObject ev, string time, FeedCallbacks cb)
    {
        var from = Js.Str(ev["from"]); var to = Js.Str(ev["to"]);
        var fc = cb.AgentColor(from) ?? Accent; var tc = to == "all" ? Text2 : cb.AgentColor(to) ?? Text2;
        var head = new TextBlock { FontFamily = Mono, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        head.Inlines!.Add(new Run("⇄ ") { Foreground = Text3 });
        head.Inlines!.Add(new Run(from) { Foreground = fc, FontWeight = FontWeight.SemiBold });
        head.Inlines!.Add(new Run(" → ") { Foreground = Text3 });
        head.Inlines!.Add(new Run(to) { Foreground = tc, FontWeight = FontWeight.SemiBold });
        head.Inlines!.Add(new Run("  " + time) { Foreground = Text3 });
        var sp = new StackPanel { Spacing = 4 };
        sp.Children.Add(head);
        sp.Children.Add(Sel(Js.Str(ev["text"]), 12.5, Text2));
        return new Border
        {
            Background = Surface, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 7, 12, 8), Margin = new Thickness(24, 0, 0, 0), Child = sp,
        };
    }

    static Control Agent(JsonObject ev, string time, FeedCallbacks cb)
    {
        var text = Js.Str(ev["text"]);
        var col = new StackPanel { Spacing = 8 };
        var name = Js.Str(ev["agent"]);
        var color = name.Length > 0 ? cb.AgentColor(name) ?? Accent : Accent;
        col.Children.Add(Who("◆", name.Length > 0 ? name : "agent", color, time, literalName: name.Length > 0));
        col.Children.Add(Markdown(text, cb));
        var copyBtn = Btn("Copy", () => cb.Copy?.Invoke(text), "link", Ic.Copy);
        copyBtn.Name = "AgentCopyBtn";
        copyBtn.Padding = new Thickness(7, 2);
        var foot = new StackPanel { Name = "AgentFoot", Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 0, 0) };
        foot.Children.Add(copyBtn);
        col.Children.Add(foot);
        // B26: no side bar, as in Web .agent (the coloured name in the header still tells team agents apart)
        return new Border
        {
            Name = "AgentMsg",
            Padding = new Thickness(0, 4, 4, 6),
            Margin = new Thickness(0, 6, 0, 0),
            Child = col,
        };
    }

    // ── Markdown: headings, lists, paragraphs, **bold**, `code`, ``` blocks ```
    static readonly Regex Fence = new(@"```([^\n`]*)\r?\n([\s\S]*?)```", RegexOptions.Compiled);
    static readonly Regex InlineRe = new(@"(`[^`\n]+`|\*\*[^*\n]+\*\*)", RegexOptions.Compiled);

    public static Control Markdown(string md, FeedCallbacks cb)
    {
        md ??= "";
        var sp = new StackPanel { Spacing = 8 };
        var fs = cb.FontSize() + 0.5; // B26: 14px base -> 14.5px agent body (matches Web .agent .body)
        int pos = 0;
        foreach (Match m in Fence.Matches(md))
        {
            if (m.Index > pos) Prose(sp, md[pos..m.Index], fs);
            sp.Children.Add(CodeBlock(m.Groups[1].Value.Trim(), m.Groups[2].Value.TrimEnd('\r', '\n'), cb));
            pos = m.Index + m.Length;
        }
        if (pos < md.Length) Prose(sp, md[pos..], fs);
        if (sp.Children.Count == 0) sp.Children.Add(Sel(md, fs));
        return sp;
    }

    static void Prose(StackPanel sp, string chunk, double fs)
    {
        var para = new List<string>();
        void Flush()
        {
            var t = string.Join("\n", para).Trim();
            para.Clear();
            if (t.Length > 0) sp.Children.Add(Rich(t, fs, Text));
        }
        foreach (var raw in chunk.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Trim().Length == 0) { Flush(); continue; }
            var h = Regex.Match(line, @"^(#{1,4})\s+(.*)$");
            if (h.Success)
            {
                Flush();
                var lvl = h.Groups[1].Value.Length;
                var tb = Rich(h.Groups[2].Value, lvl == 1 ? fs + 4 : lvl == 2 ? fs + 2 : fs + 1, Text);
                tb.FontWeight = FontWeight.SemiBold;
                tb.Margin = new Thickness(0, 4, 0, 0);
                sp.Children.Add(tb);
                continue;
            }
            var li = Regex.Match(line, @"^(\s*)([-*•]|\d+[.)])\s+(.*)$");
            if (li.Success)
            {
                Flush();
                var indent = Math.Min(li.Groups[1].Value.Length / 2, 3) * 16;
                var marker = Regex.IsMatch(li.Groups[2].Value, @"\d") ? li.Groups[2].Value : "•";
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*"), Margin = new Thickness(indent, 0, 0, 0) };
                var mk = T(marker, fs, Text3);
                mk.VerticalAlignment = VerticalAlignment.Top;
                g.Children.Add(mk);
                var body = Rich(li.Groups[3].Value, fs, Text);
                Grid.SetColumn(body, 1);
                g.Children.Add(body);
                sp.Children.Add(g);
                continue;
            }
            para.Add(line);
        }
        Flush();
    }

    static SelectableTextBlock Rich(string text, double fs, IBrush fg)
    {
        var tb = new SelectableTextBlock { FontSize = fs, FontFamily = Sans, Foreground = fg, TextWrapping = TextWrapping.Wrap, LineHeight = Math.Round(fs * AgentLineHeightRatio, 2) };
        int pos = 0;
        foreach (Match m in InlineRe.Matches(text))
        {
            if (m.Index > pos) tb.Inlines!.Add(new Run(text[pos..m.Index]));
            var tok = m.Value;
            if (tok.StartsWith("`")) tb.Inlines!.Add(new Run(tok[1..^1]) { FontFamily = Mono, FontSize = fs - 1, Foreground = Syntax.InlineCode, Background = Surface2 });
            else tb.Inlines!.Add(new Run(tok[2..^2]) { FontWeight = FontWeight.SemiBold });
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) tb.Inlines!.Add(new Run(text[pos..]));
        return tb;
    }

    const double CodeFs = 12.5, CodeLh = 19;

    /// <summary>Highlighted code with a line-number gutter. One selectable text block, so the code can be selected and copied.</summary>
    public static Control CodeView(string code, string grammar, int firstLine = 1, string gutterSign = null)
    {
        var lines = Syntax.Lines(code, grammar);
        var gutter = new TextBlock
        {
            FontFamily = Mono, FontSize = CodeFs, LineHeight = CodeLh, Foreground = Text3, TextAlignment = TextAlignment.Right,
            Text = string.Join("\n", Enumerable.Range(0, lines.Count).Select(i => gutterSign ?? (firstLine + i).ToString())),
            Margin = new Thickness(10, 0, 12, 0), MinWidth = 22,
        };
        var body = new SelectableTextBlock { FontFamily = Mono, FontSize = CodeFs, LineHeight = CodeLh, Foreground = Text, TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(0, 0, 14, 0) };
        Syntax.Fill(body.Inlines!, lines);
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 8, 0, 10) };
        var sep = new Border { Width = 1, Background = Edge, HorizontalAlignment = HorizontalAlignment.Right };
        g.Children.Add(gutter);
        g.Children.Add(sep);
        Grid.SetColumn(body, 1);
        body.Margin = new Thickness(12, 0, 14, 0);
        g.Children.Add(body);
        return g;
    }

    /// <summary>Diff lines ("- old" / "+ new"): coloured rows, the code inside them highlighted.</summary>
    public static Control DiffView(string diff, string grammar, int line = 0)
    {
        var rows = new StackPanel();
        var run = new List<string>(); var sign = ""; int added = 0;
        void Flush()
        {
            if (run.Count == 0) return;
            var lines = Syntax.Lines(string.Join("\n", run), sign.Length > 0 ? grammar : null);
            for (int i = 0; i < lines.Count; i++)
            {
                var add = sign == "+"; var del = sign == "-";
                var gtext = add ? (line > 0 ? $"{line + added} +" : "+") : del ? "−" : "";
                if (add) added++;
                var gut = new TextBlock { Text = gtext, FontFamily = Mono, FontSize = 12, Foreground = add ? DiffAdd : del ? DiffDel : Text3, MinWidth = 56, TextAlignment = TextAlignment.Right, Margin = new Thickness(0, 0, 10, 0) };
                var tb = new SelectableTextBlock { FontFamily = Mono, FontSize = 12, Foreground = add || del ? Text : Text3 };
                foreach (var t in lines[i]) tb.Inlines!.Add(Syntax.RunOf(t, add || del ? Text : Text3));
                var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
                g.Children.Add(gut);
                Grid.SetColumn(tb, 1);
                g.Children.Add(tb);
                rows.Children.Add(new Border
                {
                    Background = add ? DiffAddBg : del ? DiffDelBg : Brushes.Transparent,
                    BorderBrush = add ? Green : del ? Red : Brushes.Transparent,
                    BorderThickness = new Thickness(2, 0, 0, 0),
                    Padding = new Thickness(0, 1, 8, 1),
                    Child = g,
                });
            }
            run.Clear();
        }
        foreach (var l in (diff ?? "").Split('\n'))
        {
            var s = Regex.IsMatch(l, @"^\+( |$)") ? "+" : Regex.IsMatch(l, @"^-( |$)") ? "-" : "";
            if (s != sign) { Flush(); sign = s; }
            run.Add(s.Length > 0 ? (l.Length > 2 ? l[2..] : "") : l);
        }
        Flush();
        return rows;
    }

    static (int add, int del) DiffStat(string diff)
    {
        int a = 0, d = 0;
        foreach (var l in (diff ?? "").Split('\n')) { if (Regex.IsMatch(l, @"^\+( |$)")) a++; else if (Regex.IsMatch(l, @"^-( |$)")) d++; }
        return (a, d);
    }

    /// <summary>The header of an editor-like box: three window dots, a name, a language and actions.</summary>
    static Control CodeHead(string title, string label, Control meta, params Control[] actions)
    {
        var d = new DockPanel { Margin = new Thickness(12, 7, 6, 7) };
        var right = Row(actions);
        DockPanel.SetDock(right, Dock.Right);
        d.Children.Add(right);
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        foreach (var c in new[] { "#F47272", "#F5B83D", "#3FD68A" }) dots.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, Fill = B(c), Opacity = 0.85 });
        var t = T(title, 12, Text2, FontWeight.Medium); t.FontFamily = Mono;
        var parts = new List<Control> { dots, t };
        if (!string.IsNullOrEmpty(label)) parts.Add(Pill(label, Accent, AccentBg));
        if (meta != null) parts.Add(meta);
        d.Children.Add(FlexRow(t, parts.ToArray()));
        return new Border { Background = Surface, BorderBrush = Edge, BorderThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(RadiusCard - 1, RadiusCard - 1, 0, 0), Child = d };
    }

    static Control CodeBlock(string lang, string code, FeedCallbacks cb)
    {
        var copy = Btn("Copy", () => cb.Copy?.Invoke(code), "link", Ic.Copy);
        copy.Name = "CodeCopyBtn";
        copy.Padding = new Thickness(7, 2);
        var isDiff = Syntax.IsDiff(lang);
        var (g, label) = Syntax.LangOf(lang);
        var lines = code.Split('\n').Length;
        var meta = T(lines == 1 ? "1 line" : Loc.F("{0} lines", lines), 11, Text3);
        var content = isDiff ? DiffView(code, null) : CodeView(code, g);
        var body = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 440,
            Content = content,
        };
        var sp = new StackPanel();
        sp.Children.Add(CodeHead(lang.Length > 0 ? lang : "code", isDiff ? "Diff" : label, meta, copy));
        sp.Children.Add(body);
        return new Border { Background = Code, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(RadiusCard), Child = sp };
    }

    static Control Thought(JsonObject ev, string time)
    {
        var text = Js.Str(ev["text"]);
        var tool = Js.Str(ev["tool"]);
        var plan = ev["plan"] as JsonArray;
        var done = (int)Js.NumOr(ev["done"], 0);
        var hasPlan = plan is { Count: > 0 };
        var title = hasPlan ? Loc.F("Plan · {0} of {1} done", Math.Min(done, plan.Count), plan.Count) : Loc.T("Thinking") + (tool.Length > 0 ? $" · {tool}" : "");
        var preview = Js.Slice(Regex.Replace(text, @"\s+", " "), 0, 90);

        var header = new DockPanel();
        var tm = T(time, 11, Text3);
        tm.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(tm, Dock.Right);
        header.Children.Add(tm);
        var titleT = T(title, 12.5, Text2, FontWeight.Medium);
        var prevT = hasPlan ? null : T(preview, 12, Text3);
        header.Children.Add(FlexRow(prevT ?? titleT, Icon(Ic.Thought, 14, Text3), titleT, prevT));

        return Collapsible(header, () =>
        {
            var body = new StackPanel { Spacing = 8 };
            if (text.Length > 0) body.Children.Add(Sel(text, 12.5, Text2));
            if (hasPlan)
            {
                for (int i = 0; i < plan.Count; i++)
                {
                    var isDone = i < done; var cur = i == done;
                    var g = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*") };
                    g.Children.Add(isDone ? Icon(Ic.Check, 13, Green) : cur ? Icon(Ic.Chevron, 13, Blue) : (Control)T("·", 13, Text3));
                    var tx = Raw(Js.Str(plan[i]), 12.5, isDone ? Text3 : cur ? Text : Text2, cur ? FontWeight.SemiBold : FontWeight.Normal, true);
                    Grid.SetColumn(tx, 1);
                    g.Children.Add(tx);
                    body.Children.Add(g);
                }
            }
            return body;
        }, hasPlan, Brushes.Transparent, Edge);
    }

    static Control FileCard(JsonObject ev, FeedCallbacks cb)
    {
        var verb = Js.Str(ev["verb"], "file");
        var path = Js.Str(ev["path"]);
        var info = Js.Str(ev["info"]);
        var diff = Js.Str(ev["diff"]);
        var preview = Js.Str(ev["preview"]);
        var read = Js.Str(ev["action"]) == "read";
        var chgId = Js.Str(ev["changeId"]);
        var isUndo = Js.Truthy(ev["undo"]);
        var label = UiText.VerbTitle(verb);
        if (diff.Length == 0 && preview.Length == 0)
        {
            if (chgId.Length > 0 && !isUndo && !read && cb.UndoFile != null)
            {
                var md = new DockPanel { Margin = new Thickness(2, 0) };
                var undoMini = Btn("Undo", null, "link");
                undoMini.Click += (_, _) => { undoMini.IsEnabled = false; undoMini.Content = Loc.T("Undone"); cb.UndoFile(chgId); };
                var macts = Row(undoMini, verb == "deleted" ? null : Btn("Open", () => cb.OpenFile?.Invoke(path), "link"));
                macts.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(macts, Dock.Right);
                md.Children.Add(macts);
                var mpath = Raw(path + (info.Length > 0 ? " · " + info : ""), 12, Text3);
                md.Children.Add(FlexRow(mpath, Icon(isUndo ? Ic.Undo : read ? Ic.File : Ic.Pencil, 13, Text3), T(label, 12.5, Text2, FontWeight.Medium), mpath));
                return md;
            }
            return Mini(isUndo ? Ic.Undo : read ? Ic.File : Ic.Pencil, label, path + (info.Length > 0 ? " · " + info : ""), read ? null : () => cb.OpenFile?.Invoke(path), read ? null : "Open");
        }

        var (g, langLabel) = Syntax.LangOf(path);
        Control stat;
        if (diff.Length > 0)
        {
            var (ad, de) = DiffStat(diff);
            var aT = T($"+{ad}", 11.5, Green, FontWeight.SemiBold); aT.FontFamily = Mono;
            var dT = T($"−{de}", 11.5, Red, FontWeight.SemiBold); dT.FontFamily = Mono;
            stat = Row(aT, dT);
        }
        else stat = info.Length > 0 ? T(info, 11.5, Text3) : null;

        var header = new DockPanel();
        Button undoBtn = null;
        if (chgId.Length > 0 && !isUndo && !read && cb.UndoFile != null)
        {
            undoBtn = Btn("Undo", null, "link");
            undoBtn.Click += (_, _) => { undoBtn.IsEnabled = false; undoBtn.Content = Loc.T("Undone"); cb.UndoFile(chgId); };
        }
        var open = Btn("Open", () => cb.OpenFile?.Invoke(path), "link");
        var hActions = Row(undoBtn, open);
        hActions.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(hActions, Dock.Right);
        header.Children.Add(hActions);
        var pathT = Raw(path, 12.5, Text, FontWeight.Medium); pathT.FontFamily = Mono;
        header.Children.Add(FlexRow(pathT, Icon(diff.Length > 0 ? Ic.Pencil : Ic.Code, 14, diff.Length > 0 ? Amber : Green), T(label, 12.5, Text2, FontWeight.Medium), pathT,
            langLabel.Length > 0 ? Pill(langLabel, Accent, AccentBg) : null, stat));

        var line = (int)Js.NumOr(ev["line"], 0);
        var total = (int)Js.NumOr(ev["lines"], 0);
        return Collapsible(header, () =>
        {
            Control inner;
            if (diff.Length > 0) inner = DiffView(diff, g, line);
            else
            {
                var sp = new StackPanel();
                sp.Children.Add(CodeView(preview, g, 1, verb == "appended" ? "+" : null));
                var shown = preview.Split('\n').Length;
                if (total > shown) { var more = T(Loc.F("… {0} more line(s) not shown here", total - shown), 11.5, Text3); more.Margin = new Thickness(12, 0, 0, 8); sp.Children.Add(more); }
                inner = sp;
            }
            return new Border
            {
                Background = Code,
                CornerRadius = new CornerRadius(8),
                BorderBrush = Edge, BorderThickness = new Thickness(1),
                Child = new ScrollViewer { MaxHeight = 360, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = inner },
            };
        }, false, Surface, Edge);
    }

    static Control Search(JsonObject ev)
    {
        var fetch = Js.Str(ev["kind"]) == "fetch";
        var q = Js.Str(ev["query"]);
        var res = ev["results"] as JsonArray;
        if (res is not { Count: > 0 }) return Mini(fetch ? Ic.Globe : Ic.Search, fetch ? "Opened page" : "Web search", q);
        var qT = Raw(q, 12, Text3);
        var header = FlexRow(qT, Icon(fetch ? Ic.Globe : Ic.Search, 14, Blue), T(fetch ? "Opened page" : Loc.F("Web search · {0} sources", res.Count), 12.5, Text2, FontWeight.Medium), qT);
        return Collapsible(header, () =>
        {
            var sp = new StackPanel { Spacing = 8 };
            foreach (var r in res)
            {
                var item = new StackPanel { Spacing = 2 };
                var title = Js.Str(Js.Get(r, "title")); var url = Js.Str(Js.Get(r, "url")); var snip = Js.Str(Js.Get(r, "snippet"));
                item.Children.Add(Raw(title.Length > 0 ? title : url, 12.5, Text, FontWeight.Medium, true));
                if (url.Length > 0) item.Children.Add(Sel(url, 11.5, Blue));
                if (snip.Length > 0) item.Children.Add(Raw(snip, 12, Text2, wrap: true));
                sp.Children.Add(item);
            }
            return sp;
        }, false, Brushes.Transparent, Edge);
    }

    static Control Question(JsonObject ev, FeedCallbacks cb)
    {
        var sp = new StackPanel { Spacing = 10 };
        var qa = Js.Str(ev["agent"]);
        sp.Children.Add(Row(Icon(Ic.Info, 15, Amber), T(qa.Length > 0 ? Loc.F("{0} asks", qa) : "The agent asks", 12.5, Amber, FontWeight.SemiBold)));
        sp.Children.Add(Sel(Js.Str(ev["text"]), cb.FontSize(), Text));
        if (ev["options"] is JsonArray opts && opts.Count > 0)
        {
            var wp = new WrapPanel();
            var all = new List<Button>();
            foreach (var o in opts)
            {
                var opt = Js.Str(o);
                var b = Btn(opt, null);
                b.Margin = new Thickness(0, 0, 8, 6);
                var asker = Js.Str(ev["agent"]);
                b.Click += (_, _) => Safe(() => { foreach (var x in all) x.IsEnabled = false; b.Classes.Add("primary"); cb.Answer?.Invoke((asker.Length > 0 ? "@" + asker + " " : "") + opt); });
                all.Add(b);
                wp.Children.Add(b);
            }
            sp.Children.Add(wp);
        }
        return Card(sp, AmberBg, AmberLine, 14, 12);
    }

    /// <summary>B26-d: max thumbnail side (px) and file size cap (bytes) for inline image previews in Feed.Attachment.</summary>
    public const int AttachmentPreviewMaxSide = 240;
    public const long AttachmentPreviewMaxBytes = 20L * 1024 * 1024;

    /// <summary>B26-d: prefers the immutable copy in SHARE_DIR (via ResolveShared(fid)) and falls back to ev["src"]/ev["path"].</summary>
    internal static string ResolveAttachmentPath(JsonObject ev, FeedCallbacks cb)
    {
        var fid = Js.Str(ev?["fid"]);
        if (fid.Length > 0 && cb?.ResolveShared != null)
        {
            try
            {
                var shared = cb.ResolveShared(fid);
                if (!string.IsNullOrWhiteSpace(shared) && File.Exists(shared))
                    return shared;
            }
            catch { }
        }
        var src = Js.Str(ev?["src"]);
        return src.Length > 0 ? src : Js.Str(ev?["path"]);
    }

    internal static bool IsPreviewableImage(string name)
    {
        var ext = Path.GetExtension(name ?? "");
        return ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".gif", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".webp", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// B26-d: safely decodes an image file down to at most <paramref name="maxSide"/> px on its longer side.
    /// Returns null for missing, oversized (> maxBytes), or corrupt files so callers fall back to the normal card.
    /// </summary>
    internal static Bitmap DecodeAttachmentPreview(string path, int maxSide = AttachmentPreviewMaxSide, long maxBytes = AttachmentPreviewMaxBytes)
    {
        if (string.IsNullOrWhiteSpace(path) || maxSide <= 0 || maxBytes <= 0) return null;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length <= 0 || fi.Length > maxBytes) return null;
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bmp = Bitmap.DecodeToWidth(fs, maxSide, BitmapInterpolationMode.MediumQuality);
            if (bmp == null) return null;
            if (bmp.PixelSize.Height > maxSide)
            {
                bmp.Dispose();
                fs.Position = 0;
                bmp = Bitmap.DecodeToHeight(fs, maxSide, BitmapInterpolationMode.MediumQuality);
            }
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    static Control Attachment(JsonObject ev, FeedCallbacks cb)
    {
        var fid = Js.Str(ev["fid"]);
        var name = Js.Str(ev["name"]);
        var d = new DockPanel();
        var btns = Row(Btn("Open", () => cb.OpenShared?.Invoke(fid, false), "primary"), Btn("Show in folder", () => cb.OpenShared?.Invoke(fid, true)));
        btns.Margin = new Thickness(10, 0, 0, 0);
        DockPanel.SetDock(btns, Dock.Right);
        d.Children.Add(btns);
        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(Raw(name, 13.5, Text, FontWeight.SemiBold));
        info.Children.Add(T(KeylessHarness.App.FmtSize(Js.NumOr(ev["size"], 0)), 11.5, Text3));
        var left = FlexRow(info, Icon(Ic.Download, 18, Text2), info);
        d.Children.Add(left);

        var src = ResolveAttachmentPath(ev, cb);
        if (!IsPreviewableImage(name) || string.IsNullOrWhiteSpace(src))
            return Card(d, Surface, Edge, 12);

        var previewBox = new Border
        {
            Name = "AttachmentPreviewBox",
            IsVisible = false,
            CornerRadius = new CornerRadius(RadiusButton),
            ClipToBounds = true,
            BorderBrush = Edge,
            BorderThickness = new Thickness(1),
            Background = Code,
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxWidth = AttachmentPreviewMaxSide,
            MaxHeight = AttachmentPreviewMaxSide,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(previewBox, Loc.T("Open"));
        previewBox.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(previewBox).Properties.IsLeftButtonPressed)
            {
                e.Handled = true;
                cb.OpenShared?.Invoke(fid, false);
            }
        };

        Bitmap loaded = null;
        bool detached = false;
        previewBox.DetachedFromVisualTree += (_, _) =>
        {
            detached = true;
            if (previewBox.Child is Image im) im.Source = null;
            loaded?.Dispose();
            loaded = null;
        };

        _ = Task.Run(() => DecodeAttachmentPreview(src)).ContinueWith(t =>
        {
            var bmp = t.IsCompletedSuccessfully ? t.Result : null;
            if (bmp == null) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (detached) { bmp.Dispose(); return; }
                loaded = bmp;
                var img = new Image
                {
                    Name = "AttachmentPreviewImg",
                    Source = bmp,
                    MaxWidth = AttachmentPreviewMaxSide,
                    MaxHeight = AttachmentPreviewMaxSide,
                    Stretch = Stretch.Uniform,
                };
                RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
                previewBox.Child = img;
                previewBox.IsVisible = true;
            });
        }, TaskScheduler.Default);

        var col = new StackPanel { Spacing = 10 };
        col.Children.Add(d);
        col.Children.Add(previewBox);
        return Card(col, Surface, Edge, 12);
    }

    static Control Notice(string level, string text)
    {
        var (ic, fg, bg, line) = level switch
        {
            "error" => (Ic.Alert, Red, RedBg, RedLine),
            "warn" => (Ic.Alert, Amber, AmberBg, AmberLine),
            "guard" => (Ic.Shield, Amber, AmberBg, AmberLine),
            "success" => (Ic.Check, Green, Brushes.Transparent, Brushes.Transparent),
            _ => (Ic.Info, Text2, Brushes.Transparent, Brushes.Transparent),
        };
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("24,*") };
        var i = Icon(ic, 14, fg);
        i.VerticalAlignment = VerticalAlignment.Top;
        i.Margin = new Thickness(0, 2, 0, 0);
        g.Children.Add(i);
        var tx = Sel(text, 12.5, level == "success" ? Text2 : fg);
        Grid.SetColumn(tx, 1);
        g.Children.Add(tx);
        return new Border { Background = bg, BorderBrush = line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(RadiusButton), Padding = new Thickness(level == "success" ? 2 : 12, level == "success" ? 0 : 8), Child = g };
    }

    static Control Mini(string icon, string title, string detail, Action action = null, string actionText = null, IBrush iconColor = null)
    {
        var d = new DockPanel { Margin = new Thickness(2, 0) };
        if (action != null)
        {
            var b = Btn(actionText ?? "Open", action, "link");
            b.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(b, Dock.Right);
            d.Children.Add(b);
        }
        var titleT = T(title, 12.5, Text2, FontWeight.Medium);
        var detailT = detail.Length > 0 ? Raw(detail, 12, Text3) : null;
        d.Children.Add(FlexRow(detailT ?? titleT, Icon(icon, 13, iconColor ?? Text3), titleT, detailT));
        return d;
    }

    static Control Panel(JsonObject ev)
    {
        var lines = ((ev["lines"] as JsonArray) ?? new JsonArray()).Select(x => Js.Str(x));
        var sp = new StackPanel { Spacing = 6 };
        sp.Children.Add(T(Js.Str(ev["title"]), 13, Text, FontWeight.SemiBold));
        sp.Children.Add(Sel(string.Join("\n", lines), 12, Text2, mono: true));
        return Card(sp, Surface, Edge, 14);
    }

    static Control Divider(string text)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Margin = new Thickness(0, 10) };
        var a = new Border { Height = 1, Background = Edge, VerticalAlignment = VerticalAlignment.Center };
        var l = T(text, 11.5, Text3); l.Margin = new Thickness(12, 0);
        var b = new Border { Height = 1, Background = Edge, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(l, 1); Grid.SetColumn(b, 2);
        g.Children.Add(a); g.Children.Add(l); g.Children.Add(b);
        return g;
    }
}

