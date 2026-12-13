using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using KeylessHarness.Core;
using static KeylessHarness.Desktop.UiKit;
using static KeylessHarness.Desktop.RawText;

namespace KeylessHarness.Desktop;

/// <summary>What the live pane may ask of the program (all of it goes through the program's event loop).</summary>
public sealed class LiveHost
{
    public Func<string, Task<JsonObject>> ReadFile;
    public Func<string, Task<(string output, bool running, int? exit, bool found)>> JobOutput;
    public Action<string> KillJob;
    public Action<string, string> Approve;
    public Action<string> Answer;
    public Action<string> OpenFile;
    public Action<string> OpenUrl;
    public Action WantsOpen;
}

/// <summary>
/// "Agent · live": a side workspace that follows the agent. When it runs a command, a terminal opens;
/// when it writes, edits or reads a file, the editor shows it; a web search or a page opens the browser view;
/// a plan shows its progress; and the stream shows everything. Confirmations and questions can be answered here.
/// </summary>
public sealed class LivePane
{
    const int STREAM = 0, TERM = 1, CODE = 2, WEB = 3, PLAN = 4, TEAM = 5, NTABS = 6;
    static readonly string[] TabNames = { "Stream", "Terminal", "Code", "Web", "Plan", "Team" };
    static readonly string[] TabIcons = { Ic.Activity, Ic.Terminal, Ic.Code, Ic.Globe, Ic.Check, Ic.Layers };

    public readonly Control Root;
    public Action OnPopOut, OnClose;
    public LiveHost Host = new();
    public bool Follow = true, AutoOpen = true;
    public Action<bool> AutoOpenChanged;

    readonly bool _detached;
    readonly Button[] _tabs = new Button[NTABS];
    readonly Border[] _badges = new Border[NTABS];
    readonly Control[] _views = new Control[NTABS];
    int _tab = -1, _pendingTab = -1;
    readonly TextBlock _stateText;
    readonly Ellipse _stateDot;
    readonly StackPanel _banners = new() { Spacing = 6 };
    bool _loading, _paneVisible = true, _attached, _stopped;

    public LivePane(bool detached = false)
    {
        _detached = detached;
        _stream = new TypedView(wrap: true, gutter: false, maxLines: 3000, idleCaret: true);
        _code = new TypedView(wrap: false, gutter: true, maxLines: 6000);
        _stream.TypingChanged += _ => UpdateState();
        _code.TypingChanged += on => { UpdateState(); if (!on) TypingDone(CODE); };

        // ── header ──
        _stateDot = new Ellipse { Width = 7, Height = 7, Fill = Text3 };
        _stateText = T("idle", 11, Text3); _stateText.FontFamily = Mono;
        var title = T("Agent live", 12, Text2, FontWeight.SemiBold);
        var menu = IconBtn(Ic.More, "Options", null, 14);
        menu.Flyout = OptionsMenu();
        var actions = Row(
            IconBtn(Ic.Skip, "Show everything now (skip typing)", FlushAll, 14),
            menu,
            detached ? null : IconBtn(Ic.External, "Open in a separate window", () => OnPopOut?.Invoke(), 14),
            IconBtn(Ic.X, detached ? "Close the window" : "Hide the live pane (Ctrl+J)", () => OnClose?.Invoke(), 14));
        ((StackPanel)actions).Spacing = 0;
        var head = new DockPanel { Margin = new Thickness(12, 0, 6, 0), Height = 38 };
        DockPanel.SetDock(actions, Dock.Right);
        head.Children.Add(actions);
        head.Children.Add(FlexRow(_stateText, Icon(Ic.Activity, 14, Accent), title, _stateDot, _stateText));

        // ── tabs ──
        var tabRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0) };
        for (int i = 0; i < NTABS; i++)
        {
            var idx = i;
            _badges[i] = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = Accent, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
            var b = new Button { Content = Row(Icon(TabIcons[i], 12, Text3), T(TabNames[i], 11.5, null), _badges[i]) };
            ((StackPanel)b.Content).Spacing = 5;
            b.Classes.Add("tab");
            b.Click += (_, _) => Safe(() => Select(idx));
            _tabs[i] = b;
            tabRow.Children.Add(b);
        }
        var tabBar = new Border
        {
            BorderBrush = Edge, BorderThickness = new Thickness(0, 1, 0, 1),
            Child = new ScrollViewer { Content = tabRow, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled },
        };

        _views[STREAM] = _stream.Root;
        _views[TERM] = BuildTerminal();
        _views[CODE] = BuildCode();
        _views[WEB] = BuildWeb();
        _views[PLAN] = BuildPlan();
        _views[TEAM] = BuildTeam();
        var body = new Grid { Background = Code };
        foreach (var v in _views) { v.IsVisible = false; body.Children.Add(v); }

        var bannerHost = new Border { Padding = new Thickness(8, 8, 8, 0), Child = _banners, IsVisible = false };
        _banners.Children.CollectionChanged += (_, _) => bannerHost.IsVisible = _banners.Children.Count > 0;

        var dock = new DockPanel();
        foreach (var c in new Control[] { head, bannerHost, tabBar }) { DockPanel.SetDock(c, Dock.Top); dock.Children.Add(c); }
        dock.Children.Add(body);
        Root = new Border { Background = Side, BorderBrush = Edge, BorderThickness = new Thickness(detached ? 0 : 1, 0, 0, 0), Child = dock };
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => Safe(TickClock);
        Select(STREAM);
        ShowFileHeader(null);
        Root.DetachedFromVisualTree += (_, _) =>
        {
            _attached = false;
            _clock.Stop();
            foreach (var t in _terms) { t.Poll?.Stop(); t.Poll = null; }
        };
        Root.AttachedToVisualTree += (_, _) =>
        {
            if (_stopped) return;
            _attached = true;
            SyncVisibility();
        };
    }

    /// <summary>Updates visibility of this live pane so hidden tabs and hidden panes pause blink/clock timers.</summary>
    public void SetVisible(bool visible)
    {
        if (_paneVisible == visible) return;
        _paneVisible = visible;
        SyncVisibility();
    }

    void SyncVisibility()
    {
        _stream.SetVisible(_paneVisible && _tab == STREAM);
        _code.SetVisible(_paneVisible && _tab == CODE);
        foreach (var t in _terms) t.View.SetVisible(_paneVisible && _tab == TERM && t == _activeTerm);
        SyncClock();
    }

    void SyncClock()
    {
        if (_clock == null) return;
        var want = !_stopped && _attached && _paneVisible && _terms.Any(x => x.Running);
        if (want) { if (!_clock.IsEnabled) _clock.Start(); }
        else if (_clock.IsEnabled) _clock.Stop();
    }

    /// <summary>Stops every timer in this pane (blink, typing, clock and background-job Term.Poll) when the window closes.</summary>
    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        _clock.Stop();
        _stream.Stop();
        _code.Stop();
        foreach (var t in _terms)
        {
            t.Poll?.Stop();
            t.Poll = null;
            t.View.Stop();
        }
    }

    Flyout OptionsMenu()
    {
        var follow = new CheckBox { Content = Loc.T("Follow the agent (switch tabs by itself)"), IsChecked = Follow };
        follow.IsCheckedChanged += (_, _) => Follow = follow.IsChecked == true;
        var typing = new CheckBox { Content = Loc.T("Typing animation"), IsChecked = true };
        typing.IsCheckedChanged += (_, _) => Safe(() =>
        {
            var on = typing.IsChecked == true;
            foreach (var v in AllViews()) { v.Animate = on; if (!on) v.Flush(); }
        });
        var auto = new CheckBox { Content = Loc.T("Open this pane when the agent starts working"), IsChecked = AutoOpen };
        auto.IsCheckedChanged += (_, _) => { AutoOpen = auto.IsChecked == true; AutoOpenChanged?.Invoke(AutoOpen); };
        _autoBox = auto;
        var sp = new StackPanel { Spacing = 4, Width = 320, Margin = new Thickness(6) };
        sp.Children.Add(follow); sp.Children.Add(typing); if (!_detached) sp.Children.Add(auto);
        return new Flyout { Content = sp, Placement = PlacementMode.BottomEdgeAlignedRight };
    }
    CheckBox _autoBox;

    public void SetAutoOpen(bool on) { AutoOpen = on; if (_autoBox != null) _autoBox.IsChecked = on; }

    IEnumerable<TypedView> AllViews() => new[] { _stream, _code }.Concat(_terms.Select(t => t.View));

    void FlushAll() { foreach (var v in AllViews()) v.Flush(); }

    void Select(int i)
    {
        if (_tab == i) return;
        _tab = i;
        for (int k = 0; k < NTABS; k++) { _views[k].IsVisible = k == i; _tabs[k].Classes.Set("active", k == i); }
        _badges[i].IsVisible = false;
        if (_pendingTab == i) _pendingTab = -1;
        SyncVisibility();
    }

    /// <summary>Something happened in a tab: bring it to the front, unless the visible tab is still typing.</summary>
    void Activity(int tab, bool open = false)
    {
        if (open && !_loading) Host.WantsOpen?.Invoke();
        if (tab == _tab) return;
        if (!Follow || _loading) { _badges[tab].IsVisible = true; return; }
        if (Busy(_tab)) { _pendingTab = tab; _badges[tab].IsVisible = true; return; }
        Select(tab);
    }

    bool Busy(int tab) => tab == CODE ? _code.IsTyping : tab == TERM ? _activeTerm?.View.IsTyping == true : false;

    void TypingDone(int tab)
    {
        if (tab != _tab || _pendingTab < 0 || !Follow) return;
        var next = _pendingTab; _pendingTab = -1;
        Dispatcher.UIThread.Post(() => Safe(() => Select(next)), DispatcherPriority.Background);
    }

    string _agentLabel = "not connected";
    IBrush _agentColor = Text3;
    public void SetAgentState(string label, IBrush color) { _agentLabel = label; _agentColor = color; UpdateState(); }

    void UpdateState()
    {
        var typing = AllViews().Any(v => v.IsTyping);
        var running = _terms.Count(t => t.Running);
        var lbl = Loc.T(_agentLabel);
        _stateText.Text = typing ? Loc.T("typing…") : running > 0 ? $"{lbl} · {running} " + Loc.T("running") : lbl;
        _stateText.Foreground = typing ? Accent : _agentColor == Text3 ? Text3 : Text2;
        _stateDot.Fill = typing ? Accent : _agentColor;
    }

    // ───────────── confirmations & questions (answerable from here) ─────────────
    readonly Dictionary<string, Control> _approvalCards = new();
    Control _question;

    /// <summary>Mirrors the program's pending confirmations (from its state).</summary>
    public void SetApprovals(JsonArray list)
    {
        var ids = (list ?? new JsonArray()).Select(a => Js.Str(Js.Get(a, "aid"))).ToHashSet();
        foreach (var gone in _approvalCards.Keys.Where(k => !ids.Contains(k)).ToList()) { _banners.Children.Remove(_approvalCards[gone]); _approvalCards.Remove(gone); }
        foreach (var a in list ?? new JsonArray())
        {
            var aid = Js.Str(Js.Get(a, "aid"));
            if (_approvalCards.ContainsKey(aid)) continue;
            var sp = new StackPanel { Spacing = 8 };
            var hdr = new DockPanel();
            var shield = Icon(Ic.Shield, 14, Amber); shield.Margin = new Thickness(0, 2, 8, 0); shield.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(shield, Dock.Left);
            hdr.Children.Add(shield);
            hdr.Children.Add(T(Js.Str(Js.Get(a, "title")), 12.5, UiKit.Text, FontWeight.SemiBold, true));
            sp.Children.Add(hdr);
            var det = Js.Str(Js.Get(a, "details"));
            if (det.Length > 0) sp.Children.Add(Card(new ScrollViewer { MaxHeight = 110, Content = Sel(det, 11.5, Text2, mono: true) }, Code, Edge, 8, 6));
            var btns = new WrapPanel();
            foreach (var (txt, ans, cls) in new[] { ("Allow", "y", "primary"), ("Allow all", "a", (string)null), ("Deny", "n", "danger") })
            {
                var b = Btn(txt, () => Host.Approve?.Invoke(aid, ans), cls);
                b.Padding = new Thickness(10, 4); b.Margin = new Thickness(0, 0, 6, 0);
                btns.Children.Add(b);
            }
            sp.Children.Add(btns);
            var card = Card(sp, AmberBg, AmberLine, 10, 10);
            _approvalCards[aid] = card;
            _banners.Children.Add(card);
            if (!_loading) Host.WantsOpen?.Invoke();
        }
    }

    void ShowQuestion(JsonObject ev)
    {
        ClearQuestion();
        var sp = new StackPanel { Spacing = 8 };
        var asker = Js.Str(ev["agent"]);
        sp.Children.Add(Row(Icon(Ic.Info, 14, Amber), T(asker.Length > 0 ? Loc.F("{0} asks", asker) : "The agent asks", 12, Amber, FontWeight.SemiBold)));
        sp.Children.Add(Raw(Js.Str(ev["text"]), 12.5, UiKit.Text, wrap: true));
        if (ev["options"] is JsonArray opts && opts.Count > 0)
        {
            var wp = new WrapPanel();
            foreach (var o in opts)
            {
                var opt = Js.Str(o);
                var b = Btn(opt, () => { ClearQuestion(); Host.Answer?.Invoke((asker.Length > 0 ? "@" + asker + " " : "") + opt); });
                b.Padding = new Thickness(10, 4); b.Margin = new Thickness(0, 0, 6, 6);
                wp.Children.Add(b);
            }
            sp.Children.Add(wp);
        }
        var x = IconBtn(Ic.X, "Dismiss", ClearQuestion, 12);
        var d = new DockPanel();
        DockPanel.SetDock(x, Dock.Right); x.VerticalAlignment = VerticalAlignment.Top;
        d.Children.Add(x); d.Children.Add(sp);
        _question = Card(d, AmberBg, AmberLine, 10, 10);
        _banners.Children.Add(_question);
    }

    void ClearQuestion() { if (_question != null) { _banners.Children.Remove(_question); _question = null; } }

    // ───────────── events ─────────────
    /// <summary>Clears everything and shows the given history at once (no typing, no tab switching).</summary>
    public void Load(IEnumerable<JsonObject> events)
    {
        _loading = true;
        try
        {
            _stream.Clear(); _code.Clear(); _any = false; _outOpen = _outNl = false;
            _files.Clear(); _fileTabs.Children.Clear(); _shownPath = null; ShowFileHeader(null);
            foreach (var t in _terms) { t.Poll?.Stop(); t.Poll = null; t.View.Stop(); }
            _terms.Clear(); _termTabs.Children.Clear(); _termBody.Child = null; _activeTerm = null; ShowTermHeader();
            _teamChat.Children.Clear();
            _web.Children.Clear(); _plan = null; _planDone = 0; RenderPlan(); _thoughts.Children.Clear();
            ClearQuestion();
            var list = events.ToList();
            _stream.Instant(() => { foreach (var ev in list) Push(ev); });
            foreach (var v in AllViews()) v.Flush();
            for (int i = 0; i < NTABS; i++) _badges[i].IsVisible = false;
            // after a replay, show the tab of the last thing the agent did
            var last = list.LastOrDefault(e => TabOf(e) >= 0);
            if (last != null) Select(TabOf(last));
            SyncVisibility();
        }
        finally { _loading = false; }
    }

    static int TabOf(JsonObject ev)
    {
        var t = Js.Str(ev["type"]);
        return t switch
        {
            "command" or "output" or "command_end" or "job" or "job_output" or "job_end" => TERM,
            "file" => Js.Str(ev["verb"]) == "downloaded" ? WEB : CODE,
            "search" or "preview" => WEB,
            "thought" => ev["plan"] is JsonArray { Count: > 0 } ? PLAN : -1,
            "user" or "agent" or "question" => STREAM,
            "team" => TEAM,
            _ => -1,
        };
    }

    static string Time(JsonObject ev) => KeylessHarness.App.Hhmm((long)Js.NumOr(ev["at"], Js.Now()));

    public void Push(JsonObject ev)
    {
        var type = Js.Str(ev["type"]);
        if (type != "output") { _outOpen = false; _outNl = false; }
        StreamLine(ev, type);
        switch (type)
        {
            case "user": ClearQuestion(); Activity(STREAM); break;
            case "agent": Activity(STREAM); break;
            case "question": ShowQuestion(ev); Activity(STREAM, true); break;
            case "thought": Thought(ev); break;
            case "command": TermCommand(ev); break;
            case "output": TermOutput(ev); break;
            case "command_end": TermEnd(ev); break;
            case "job": TermJob(ev); break;
            case "job_output": TermJobOutput(ev); break;
            case "job_end": TermJobEnd(ev); break;
            case "file": FileEvent(ev); break;
            case "search": WebSearch(ev); break;
            case "preview": WebPreview(ev); break;
            case "team": TeamChat(ev); Activity(TEAM); break;
            case "board": case "claims": _badges[TEAM].IsVisible = _tab != TEAM; break;
        }
    }

    // ───────────── stream ─────────────
    readonly TypedView _stream;
    bool _outOpen, _outNl, _any;
    void Gap() { if (_any) _stream.Line(); _any = true; }

    /// <summary>The colour of a team agent; set by the window from the program's state.</summary>
    public Func<string, IBrush> AgentColor = _ => null;

    void StreamLine(JsonObject ev, string type)
    {
        var s = _stream;
        var who = Js.Str(ev["agent"]);
        void Tag() { if (who.Length > 0) s.Text(who + " ", AgentColor(who) ?? Accent, bold: true); }
        switch (type)
        {
            case "team":
                Gap();
                s.Line(); s.Text("⇄ ", Text3); s.Text(Js.Str(ev["from"]), AgentColor(Js.Str(ev["from"])) ?? Accent, bold: true); s.Text(" → ", Text3);
                s.Text(Js.Str(ev["to"]), AgentColor(Js.Str(ev["to"])) ?? Text2, bold: true); s.Text(" " + Time(ev), Text3);
                s.Line(); s.Text(Js.Str(ev["text"]), Text2);
                break;
            case "board":
                s.Line(); s.Text("▤ ", Syntax.Meta); s.Text($"#{Js.Str(ev["id"])} ", Text2);
                s.Text(UiText.BoardAction(Js.Str(ev["action"]), Js.Str(ev["status"]), "taken") + " ", Text3);
                s.Text(Js.Str(ev["title"]), UiKit.Text); if (Js.Str(ev["assignee"]).Length > 0) s.Text(" · " + Js.Str(ev["assignee"]), AgentColor(Js.Str(ev["assignee"])) ?? Text2);
                break;
            case "claims":
                s.Line(); s.Text("⚿ ", Amber); s.Text(Js.Str(ev["agent"]) + " ", AgentColor(Js.Str(ev["agent"])) ?? Text2, bold: true); s.Text(Js.Str(ev["text"]), Text3);
                break;
            case "user":
                Gap();
                { var src = Js.Str(ev["source"]); s.Line(); s.Text(src.StartsWith("api:") ? $"❯ API · {src[4..]} " : "❯ you ", Violet, bold: true); s.Text(Time(ev), Text3); }
                s.Line(); s.Text(Js.Str(ev["text"]), UiKit.Text);
                if (ev["files"] is JsonArray uf && uf.Count > 0) { s.Line(); s.Text("  + " + string.Join(", ", uf.Select(f => Js.Str(Js.Get(f, "name")))), Text3); }
                if (ev["skills"] is JsonArray us && us.Count > 0) { s.Line(); s.Text("  / " + string.Join(", ", us.Select(x => Js.Str(Js.Get(x, "name")) + (Js.Truthy(Js.Get(x, "auto")) ? " (" + Loc.T("auto") + ")" : ""))), Syntax.Meta); }
                break;
            case "agent":
                Gap();
                s.Line(); s.Text("◆ " + (who.Length > 0 ? who : Loc.T("agent")) + " ", who.Length > 0 ? AgentColor(who) ?? Accent : Accent, bold: true); s.Text(Time(ev), Text3);
                Markdown(Js.Str(ev["text"]));
                break;
            case "thought":
                {
                    foreach (var l in Js.Str(ev["text"]).Replace("\r\n", "\n").Split('\n')) { s.Line(); Tag(); s.Text("// " + l, Syntax.Comment, italic: true); }
                    if (ev["plan"] is JsonArray plan && plan.Count > 0)
                    {
                        var done = (int)Js.NumOr(ev["done"], 0);
                        for (int i = 0; i < plan.Count; i++)
                        {
                            s.Line();
                            s.Text(i < done ? "  [x] " : i == done ? "  [>] " : "  [ ] ", i < done ? Green : i == done ? Accent : Text3);
                            s.Text(Js.Str(plan[i]), i < done ? Text3 : i == done ? UiKit.Text : Text2);
                        }
                    }
                    break;
                }
            case "tool":
                s.Line(); Tag(); if (Js.Str(ev["source"]) == "api") s.Text($"API · {Js.Str(ev["key"])} ", Violet); s.Text("→ ", Blue); s.Text(Js.Str(ev["name"]), Syntax.Func); s.Text("  " + Js.Slice(Js.Str(ev["summary"]), 0, 200), Text3);
                break;
            case "command":
                s.Line(); Tag(); s.Text("$ ", Green, bold: true); s.Tokens(Syntax.Tokens(Js.Str(ev["command"]), "sh"));
                break;
            case "output":
                {
                    var chunk = CommandCard.StripAnsi(Js.Str(ev["chunk"]));
                    if (chunk.Length == 0) return;
                    if (!_outOpen || _outNl) s.Line();
                    _outOpen = true;
                    _outNl = chunk.EndsWith('\n');
                    s.Text(_outNl ? chunk[..^1] : chunk, Text2);
                    break;
                }
            case "command_end":
                {
                    var code = (int)Js.NumOr(ev["exit"], 0); var killed = Js.Truthy(ev["killed"]); var ok = code == 0 && !killed;
                    s.Line(); s.Text(ok ? Loc.F("✓ exit 0 · {0} s", Js.Str(ev["secs"], "0")) : Loc.F("✗ exit {0}", code) + (killed ? " · " + Loc.T("timeout") : "") + Loc.F(" · {0} s", Js.Str(ev["secs"], "0")), ok ? Green : Red);
                    break;
                }
            case "file":
                {
                    var read = Js.Str(ev["action"]) == "read"; var info = Js.Str(ev["info"]);
                    s.Line(); Tag(); s.Text(read ? "· " : "✎ ", read ? Text3 : Amber); s.Text(Loc.T(Js.Str(ev["verb"], "file")) + " ", read ? Text3 : Text2); s.Text(Js.Str(ev["path"]), read ? Text2 : UiKit.Text, bold: !read);
                    if (info.Length > 0) s.Text("  " + info, Text3);
                    break;
                }
            case "search":
                {
                    var fetch = Js.Str(ev["kind"]) == "fetch";
                    s.Line(); Tag(); s.Text("⌕ ", Blue); s.Text(Loc.T(fetch ? "opened" : "web search") + " ", Text2); s.Text(Js.Str(ev["query"]), Syntax.Str);
                    if (!fetch && ev["results"] is JsonArray res) s.Text("  " + Loc.F("{0} sources", res.Count), Text3);
                    break;
                }
            case "job":
                {
                    var st = Js.Str(ev["status"]);
                    s.Line(); s.Text("⧉ " + Loc.F("job #{0}", Js.Str(ev["jid"])) + " ", Blue);
                    s.Text(st == "started" ? Js.Str(ev["command"]) : st == "killed" ? Loc.T("stopped") : Loc.F("finished, exit {0}", Js.Str(ev["exitCode"])), Text2);
                    break;
                }
            case "memory":
                s.Line(); s.Text((Js.Str(ev["action"]) == "add" ? "+ " + Loc.T("Remembered") : "− " + Loc.T("Forgot")) + ": ", Syntax.Meta); s.Text(Js.Slice(Js.Str(ev["text"]), 0, 200), Text2);
                break;
            case "question":
                Gap();
                s.Line(); Tag(); s.Text("? ", Amber, bold: true); s.Text(Js.Str(ev["text"]), UiKit.Text);
                if (ev["options"] is JsonArray opts && opts.Count > 0) { s.Line(); s.Text("  " + string.Join("  ", opts.Select(o => $"[{Js.Str(o)}]")), Amber); }
                break;
            case "attachment":
                s.Line(); s.Text("⇩ " + Loc.T("shared") + " ", Blue); s.Text(Js.Str(ev["name"]), UiKit.Text);
                break;
            case "preview":
                s.Line(); s.Text("▣ " + Loc.T("page ready") + " ", Blue); s.Text(Js.Str(ev["path"]), UiKit.Text);
                break;
            case "approval":
                s.Line(); s.Text("⚑ " + Loc.T("needs your confirmation") + ": ", Amber); s.Text(Js.Str(ev["title"]), UiKit.Text);
                break;
            case "approval_done":
                {
                    if (Js.Truthy(ev["silent"])) break;
                    var r = Js.Str(ev["result"]);
                    s.Line(); s.Text(r is "y" or "a" ? "✓ " + Loc.T("allowed") : r == "timeout" ? "✗ " + Loc.T("not confirmed in time") : "✗ " + Loc.T("denied"), r is "y" or "a" ? Green : Red);
                    break;
                }
            case "error":
                s.Line(); s.Text("✗ " + Js.Str(ev["text"]), Red);
                break;
            case "system":
                {
                    var lvl = Js.Str(ev["level"]); var txt = Js.Str(ev["text"]);
                    if (!Feed.IsChatSystem(lvl, txt)) break;
                    s.Line(); s.Text((lvl == "success" ? "✓ " : "! ") + txt, lvl == "error" ? Red : lvl is "warn" or "guard" ? Amber : lvl == "success" ? Green : Text3);
                    break;
                }
            case "divider":
                Gap(); s.Line(); s.Text("──── " + Js.Str(ev["text"]) + " ────", Text3);
                break;
        }
    }

    static readonly Regex Fence = new(@"```([^\n`]*)\r?\n([\s\S]*?)```", RegexOptions.Compiled);
    static readonly Regex InlineRe = new(@"(`[^`\n]+`|\*\*[^*\n]+\*\*)", RegexOptions.Compiled);

    void Markdown(string md)
    {
        md ??= "";
        var s = _stream;
        int pos = 0;
        void Prose(string chunk)
        {
            foreach (var raw in chunk.Replace("\r\n", "\n").Trim('\n').Split('\n'))
            {
                s.Line();
                var h = Regex.Match(raw, @"^(#{1,4})\s+(.*)$");
                if (h.Success) { s.Text(h.Groups[1].Value + " ", Syntax.Keyword); s.Text(h.Groups[2].Value, UiKit.Text, bold: true); continue; }
                int p = 0;
                foreach (Match m in InlineRe.Matches(raw))
                {
                    if (m.Index > p) s.Text(raw[p..m.Index], UiKit.Text);
                    if (m.Value.StartsWith('`')) s.Text(m.Value[1..^1], Syntax.InlineCode);
                    else s.Text(m.Value[2..^2], UiKit.Text, bold: true);
                    p = m.Index + m.Length;
                }
                if (p < raw.Length) s.Text(raw[p..], UiKit.Text);
            }
        }
        foreach (Match m in Fence.Matches(md))
        {
            if (m.Index > pos) Prose(md[pos..m.Index]);
            var lang = m.Groups[1].Value.Trim();
            var (g, _) = Syntax.LangOf(lang);
            var diff = Syntax.IsDiff(lang);
            s.Line(); s.Text("```" + lang, Text3);
            foreach (var line in Syntax.Lines(m.Groups[2].Value.TrimEnd('\r', '\n'), diff ? null : g))
            {
                s.Line(null, null, Surface);
                if (diff) { var t = string.Concat(line.Select(x => x.Text)); s.Text(t, t.StartsWith('+') ? DiffAdd : t.StartsWith('-') ? DiffDel : Text2); }
                else s.Tokens(line);
            }
            s.Line(); s.Text("```", Text3);
            pos = m.Index + m.Length;
        }
        if (pos < md.Length) Prose(md[pos..]);
    }

    // ───────────── terminal: one session per command / background job ─────────────
    sealed class Term
    {
        public string Key, Command, Cwd;
        public TypedView View;
        public Button Tab;
        public Ellipse Dot;
        public bool Running = true, IsJob;
        public long Started;
        public string Status = "running";
        public IBrush StatusColor = Accent;
        public int Seen, JobLen;
        public bool Polling;
        public DispatcherTimer Poll;
        public bool OutNl;
    }

    readonly List<Term> _terms = new();
    Term _activeTerm;
    readonly StackPanel _termTabs = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    readonly Border _termBody = new();
    TextBlock _termTitle, _termStatus, _termEmpty;
    Button _termStop;
    readonly DispatcherTimer _clock;

    Control BuildTerminal()
    {
        _termTitle = T("", 12, UiKit.Text, FontWeight.Medium); _termTitle.FontFamily = Mono;
        _termStatus = T("", 11, Text3); _termStatus.FontFamily = Mono;
        _termStop = Btn("Stop", () => { if (_activeTerm is { IsJob: true, Running: true }) Host.KillJob?.Invoke(_activeTerm.Key[1..]); }, "danger");
        _termStop.Padding = new Thickness(8, 2); _termStop.IsVisible = false;
        ToolTip.SetTip(_termStop, "Stop this background job");
        var head = new DockPanel { Margin = new Thickness(12, 6, 8, 6) };
        var right = Row(_termStatus, _termStop);
        right.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(right, Dock.Right);
        head.Children.Add(right);
        head.Children.Add(FlexRow(_termTitle, Icon(Ic.Terminal, 13, Green), _termTitle));
        _termEmpty = T("No terminal yet.\nWhen the agent runs a command, a terminal opens here\nand its output streams in live.", 12, Text3, wrap: true);
        _termEmpty.FontFamily = Mono; _termEmpty.TextAlignment = TextAlignment.Center;
        _termEmpty.HorizontalAlignment = HorizontalAlignment.Center; _termEmpty.VerticalAlignment = VerticalAlignment.Center; _termEmpty.Margin = new Thickness(24);
        var area = new Grid();
        area.Children.Add(_termBody); area.Children.Add(_termEmpty);
        var tabs = new ScrollViewer { Content = _termTabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(6, 4, 6, 0) };
        var headB = new Border { BorderBrush = Edge, BorderThickness = new Thickness(0, 0, 0, 1), Background = Surface, Child = head };
        var dock = new DockPanel();
        DockPanel.SetDock(tabs, Dock.Top); DockPanel.SetDock(headB, Dock.Top);
        dock.Children.Add(tabs); dock.Children.Add(headB); dock.Children.Add(area);
        ShowTermHeader();
        return dock;
    }

    Term NewTerm(string key, string command, string cwd, bool job, string agent = "")
    {
        var t = new Term { Key = key, Command = command, Cwd = cwd, IsJob = job, Started = Js.Now(), View = new TypedView(wrap: true, gutter: false, maxLines: 4000) };
        t.View.Animate = _stream.Animate;
        t.View.TypingChanged += on => { UpdateState(); if (!on && t == _activeTerm) TypingDone(TERM); };
        t.Dot = new Ellipse { Width = 6, Height = 6, Fill = Accent };
        var name = command.Length > 28 ? command[..27] + "…" : command;
        t.Tab = new Button { Content = Row(t.Dot, Raw((job ? "⧉ " : "$ ") + name, 11.5, null)) };
        ((StackPanel)t.Tab.Content).Spacing = 6;
        t.Tab.Classes.Add("tab");
        ToolTip.SetTip(t.Tab, command);
        t.Tab.Click += (_, _) => Safe(() => ShowTerm(t));
        // the prompt, then the command is typed in
        var v = t.View;
        v.Line();
        if (!string.IsNullOrEmpty(agent)) { v.Text(agent, AgentColor(agent) ?? Accent, bold: true); v.Text(" @ ", Text3); }
        v.Text(string.IsNullOrEmpty(cwd) ? "~" : cwd, Text3); v.Text(job ? " (background)" : "", Text3);
        v.Line(); v.Text("$ ", Green, bold: true); v.Tokens(Syntax.Tokens(command, "sh"));
        _terms.Add(t);
        _termTabs.Children.Add(t.Tab);
        // keep the last 12 sessions; never drop a running one
        while (_terms.Count > 12)
        {
            var old = _terms.FirstOrDefault(x => !x.Running && x != t);
            if (old == null) break;
            old.Poll?.Stop(); old.Poll = null; old.View.Stop();
            _terms.Remove(old); _termTabs.Children.Remove(old.Tab);
        }
        ShowTerm(t);
        UpdateState();
        return t;
    }

    void ShowTerm(Term t)
    {
        _activeTerm = t;
        _termBody.Child = t.View.Root;
        foreach (var x in _terms) x.Tab.Classes.Set("active", x == t);
        ShowTermHeader();
        SyncVisibility();
    }

    void ShowTermHeader()
    {
        var t = _activeTerm;
        _termEmpty.IsVisible = t == null;
        if (t == null) { _termTitle.Text = Loc.T("terminal"); _termTitle.Foreground = Text3; _termStatus.Text = ""; _termStop.IsVisible = false; return; }
        _termTitle.Text = t.Command.Length > 60 ? t.Command[..59] + "…" : t.Command;
        _termTitle.Foreground = UiKit.Text;
        _termStatus.Text = t.Running ? Loc.T("running") + UiText.Elapsed(Math.Max(0, (Js.Now() - t.Started) / 1000)) : t.Status;
        _termStatus.Foreground = t.Running ? Accent : t.StatusColor;
        _termStop.IsVisible = t.IsJob && t.Running && Host.KillJob != null;
    }

    void TickClock()
    {
        if (_activeTerm is { Running: true }) ShowTermHeader();
        foreach (var t in _terms.Where(x => x.Running)) t.Dot.Opacity = t.Dot.Opacity < 1 ? 1 : 0.35; // a blinking dot while it runs
    }

    Term Find(string key) => _terms.LastOrDefault(t => t.Key == key);

    void TermCommand(JsonObject ev)
    {
        NewTerm("c" + Js.Str(ev["cid"]), Js.Str(ev["command"]), Js.Str(ev["cwd"]), false, Js.Str(ev["agent"]));
        Activity(TERM, true);
    }

    static void Out(Term t, string chunk)
    {
        chunk = CommandCard.StripAnsi(chunk);
        if (chunk.Length == 0) return;
        if (t.Seen == 0 || t.OutNl) t.View.Line();
        t.Seen += chunk.Length;
        t.OutNl = chunk.EndsWith('\n');
        t.View.Text(t.OutNl ? chunk[..^1] : chunk, Text2);
    }

    void TermOutput(JsonObject ev)
    {
        var t = Find("c" + Js.Str(ev["cid"]));
        if (t == null) return;
        Out(t, Js.Str(ev["chunk"]));
        if (t == _activeTerm && _tab != TERM) Activity(TERM);
    }

    void Finish(Term t, string status, IBrush color, bool ok)
    {
        if (!t.Running) return;
        t.Running = false; t.Status = status; t.StatusColor = color;
        t.Dot.Fill = color; t.Dot.Opacity = 1;
        t.Poll?.Stop(); t.Poll = null;
        t.View.Line(); t.View.Text((ok ? "✓ " : "✗ ") + status, color);
        if (t == _activeTerm) ShowTermHeader();
        UpdateState();
        SyncClock();
    }

    void TermEnd(JsonObject ev)
    {
        var t = Find("c" + Js.Str(ev["cid"]));
        if (t == null) return;
        var code = (int)Js.NumOr(ev["exit"], 0); var killed = Js.Truthy(ev["killed"]); var ok = code == 0 && !killed;
        Finish(t, ok ? Loc.F("exit 0 · {0} s", Js.Str(ev["secs"], "0")) : Loc.F("exit {0}", code) + (killed ? " · " + Loc.T("timeout") : "") + Loc.F(" · {0} s", Js.Str(ev["secs"], "0")), ok ? Green : Red, ok);
    }

    void TermJob(JsonObject ev)
    {
        var jid = Js.Str(ev["jid"]);
        var st = Js.Str(ev["status"]);
        if (st == "started")
        {
            var t = NewTerm("j" + jid, Js.Str(ev["command"]), Js.Str(ev["cwd"]), true, Js.Str(ev["agent"]));
            StartPoll(t, jid);
            Activity(TERM, true);
            return;
        }
        var job = Find("j" + jid);
        if (job == null) return;
        if (st == "killed") Finish(job, Loc.T("stopped"), Amber, false);
        else
        {
            var code = (int)Js.NumOr(ev["exitCode"], 0);
            PollOnce(job, jid, () => Finish(job, Loc.F("exit {0}", code), code == 0 ? Green : Red, code == 0));
        }
    }

    // P-26: consume live job_output / job_end events directly; StartPoll remains only as a catch-up safety net.
    void TermJobOutput(JsonObject ev)
    {
        var jid = Js.Str(ev["jid"]);
        var job = Find("j" + jid);
        if (job == null) return;
        var chunk = Js.Str(ev["chunk"]);
        if (chunk.Length == 0) return;
        Out(job, chunk);
        job.JobLen += chunk.Length;
    }

    void TermJobEnd(JsonObject ev)
    {
        var jid = Js.Str(ev["jid"]);
        var job = Find("j" + jid);
        if (job == null) return;
        job.Poll?.Stop(); job.Poll = null;
        var killed = Js.Truthy(ev["killed"]);
        if (killed) Finish(job, Loc.T("stopped"), Amber, false);
        else
        {
            var code = (int)Js.NumOr(ev["exit"], 0);
            Finish(job, Loc.F("exit {0}", code), code == 0 ? Green : Red, code == 0);
        }
    }

    void StartPoll(Term t, string jid)
    {
        if (_stopped || Host.JobOutput == null) return;
        t.Poll?.Stop();
        t.Poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        t.Poll.Tick += (_, _) => PollOnce(t, jid, null);
        t.Poll.Start();
        PollOnce(t, jid, null);
    }

    void PollOnce(Term t, string jid, Action then)
    {
        if (_stopped || Host.JobOutput == null) { then?.Invoke(); return; }
        if (t.Polling && then == null) return;
        t.Polling = true;
        SafeAsync(async () =>
        {
            try
            {
                var (output, running, exit, found) = await Host.JobOutput(jid);
                if (_stopped) return;
                if (!found) { t.Poll?.Stop(); t.Poll = null; if (_loading || then == null) Finish(t, Loc.T("finished"), Text3, true); then?.Invoke(); return; }
                output ??= "";
                if (output.Length > t.JobLen) Out(t, output[t.JobLen..]);
                t.JobLen = output.Length;
                if (!running && then == null) Finish(t, Loc.F("exit {0}", exit ?? 0), (exit ?? 0) == 0 ? Green : Red, (exit ?? 0) == 0);
                then?.Invoke();
            }
            finally { t.Polling = false; }
        });
    }

    // ───────────── code: the file the agent writes, edits or reads ─────────────
    readonly TypedView _code;
    readonly List<JsonObject> _files = new();
    readonly StackPanel _fileTabs = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    TextBlock _fileTitle, _fileLang, _fileStat, _codeEmpty;
    string _shownPath;

    Control BuildCode()
    {
        _fileTitle = T("", 12, UiKit.Text, FontWeight.Medium); _fileTitle.FontFamily = Mono;
        _fileLang = T("", 11, Accent); _fileLang.FontFamily = Mono;
        _fileStat = T("", 11, Text3); _fileStat.FontFamily = Mono;
        var openBtn = Btn("Open", () => { if (_shownPath != null) Host.OpenFile?.Invoke(_shownPath); }, "link");
        var head = new DockPanel { Margin = new Thickness(12, 6, 8, 6) };
        openBtn.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(openBtn, Dock.Right);
        head.Children.Add(openBtn);
        head.Children.Add(FlexRow(_fileTitle, Icon(Ic.Code, 13, Accent), _fileTitle, _fileLang, _fileStat));
        _codeEmpty = T("No file yet.\nFiles the agent creates, edits or reads open here.", 12, Text3, wrap: true);
        _codeEmpty.FontFamily = Mono; _codeEmpty.TextAlignment = TextAlignment.Center;
        _codeEmpty.HorizontalAlignment = HorizontalAlignment.Center; _codeEmpty.VerticalAlignment = VerticalAlignment.Center; _codeEmpty.Margin = new Thickness(24);
        var area = new Grid();
        area.Children.Add(_code.Root); area.Children.Add(_codeEmpty);
        var tabs = new ScrollViewer { Content = _fileTabs, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(6, 4, 6, 0) };
        var headB = new Border { BorderBrush = Edge, BorderThickness = new Thickness(0, 0, 0, 1), Background = Surface, Child = head };
        var dock = new DockPanel();
        DockPanel.SetDock(tabs, Dock.Top); DockPanel.SetDock(headB, Dock.Top);
        dock.Children.Add(tabs); dock.Children.Add(headB); dock.Children.Add(area);
        return dock;
    }

    void ShowFileHeader(JsonObject ev, string stat = null)
    {
        if (ev == null) { _fileTitle.Text = Loc.T("no file yet"); _fileTitle.Foreground = Text3; _fileLang.Text = ""; _fileStat.Text = ""; _codeEmpty.IsVisible = true; return; }
        var path = Js.Str(ev["path"]);
        _shownPath = path;
        _fileTitle.Text = path; _fileTitle.Foreground = UiKit.Text;
        _fileLang.Text = Syntax.LangOf(path).label;
        if (stat == null)
        {
            var diff = Js.Str(ev["diff"]);
            if (diff.Length > 0)
            {
                int a = 0, d = 0;
                foreach (var l in diff.Split('\n')) { if (Regex.IsMatch(l, @"^\+( |$)")) a++; else if (Regex.IsMatch(l, @"^-( |$)")) d++; }
                stat = $"{Loc.T(Js.Str(ev["verb"]))} · +{a} −{d}";
            }
            else stat = $"{Loc.T(Js.Str(ev["verb"]))} · {Js.Str(ev["info"])}";
        }
        _fileStat.Text = stat;
        _codeEmpty.IsVisible = false;
        RenderFileTabs();
    }

    void RenderFileTabs()
    {
        _fileTabs.Children.Clear();
        foreach (var f in _files)
        {
            var path = Js.Str(f["path"]);
            var name = System.IO.Path.GetFileName(path.TrimEnd('/', '\\'));
            var kind = Js.Str(f["action"]);
            var b = new Button { Content = Row(new Ellipse { Width = 6, Height = 6, Fill = kind == "read" ? Text3 : kind == "edit" ? Amber : Green }, Raw(name, 11.5, null)) };
            ((StackPanel)b.Content).Spacing = 6;
            b.Classes.Add("tab");
            if (path == _shownPath) b.Classes.Add("active");
            ToolTip.SetTip(b, $"{path} · {UiText.Verb(Js.Str(f["verb"]))}");
            var ev = f;
            b.Click += (_, _) => Safe(() => { if (Js.Str(ev["action"]) == "read") ShowRead(ev, true); else ShowFile(ev, false); });
            _fileTabs.Children.Add(b);
        }
    }

    void Remember(JsonObject ev)
    {
        var path = Js.Str(ev["path"]);
        _files.RemoveAll(f => Js.Str(f["path"]) == path);
        _files.Insert(0, ev);
        if (_files.Count > 10) _files.RemoveAt(_files.Count - 1);
    }

    void FileEvent(JsonObject ev)
    {
        var verb = Js.Str(ev["verb"]);
        if (verb == "downloaded") { WebDownload(ev); return; }
        var read = Js.Str(ev["action"]) == "read";
        if (read)
        {
            if (Js.Str(ev["info"]).StartsWith("image")) return;
            Remember(ev);
            if (_loading) { RenderFileTabs(); return; }
            if (_code.IsTyping) { RenderFileTabs(); return; } // do not interrupt code being written
            ShowRead(ev, false);
            Activity(CODE);
            return;
        }
        if (Js.Str(ev["diff"]).Length > 0 || Js.Str(ev["preview"]).Length > 0)
        {
            Remember(ev);
            ShowFile(ev, true);
            Activity(CODE, true);
        }
        else { Remember(ev); RenderFileTabs(); }
    }

    /// <summary>The agent read a file: open it in the editor and highlight the lines it read.</summary>
    void ShowRead(JsonObject ev, bool byUser)
    {
        if (Host.ReadFile == null) return;
        var path = Js.Str(ev["path"]);
        var info = Js.Str(ev["info"]);
        var m = Regex.Match(info, @"lines (\d+)[–-](\d+)");
        int from = m.Success ? int.Parse(m.Groups[1].Value) : 1, to = m.Success ? int.Parse(m.Groups[2].Value) : int.MaxValue;
        SafeAsync(async () =>
        {
            JsonObject j;
            try { j = await Host.ReadFile(path); } catch { return; }
            if (!byUser && _code.IsTyping) return;
            var text = Js.Str(j["text"]);
            if (Js.Truthy(j["binary"]) || Js.Truthy(j["tooBig"]) || j["image"] != null) return;
            var (g, _) = Syntax.LangOf(path);
            var lines = Syntax.Lines(text, g);
            _code.Clear();
            ShowFileHeader(ev, Loc.T("read") + " · " + info);
            _code.Instant(() =>
            {
                for (int i = 0; i < Math.Min(lines.Count, 5000); i++)
                {
                    var n = i + 1;
                    var inRange = n >= from && n <= to;
                    _code.Line(n.ToString(), inRange ? Text2 : Text3, inRange ? Surface : null, inRange ? Accent : null);
                    _code.Tokens(lines[i], inRange ? UiKit.Text : Text2);
                }
                if (lines.Count > 5000) { _code.Line(); _code.Text(Loc.F("… {0} more line(s)", lines.Count - 5000), Text3, italic: true); }
            });
            _code.ScrollToLine(from);
        });
    }

    /// <summary>Types the file into the editor: new content with line numbers, an edit as a diff.</summary>
    public void ShowFile(JsonObject ev, bool fromAgent)
    {
        var path = Js.Str(ev["path"]);
        var c = _code;
        if (!fromAgent) c.Clear();
        c.Do(() => { c.ClearLines(); ShowFileHeader(ev); });
        void Fill()
        {
            var (g, _) = Syntax.LangOf(path);
            var diff = Js.Str(ev["diff"]);
            if (diff.Length > 0)
            {
                var line = (int)Js.NumOr(ev["line"], 0);
                var run = new List<string>(); var sign = ""; int added = 0, removed = 0;
                void Flush()
                {
                    if (run.Count == 0) return;
                    foreach (var l in Syntax.Lines(string.Join("\n", run), sign.Length > 0 ? g : null))
                    {
                        var add = sign == "+"; var del = sign == "-";
                        var gut = add ? (line > 0 ? $"{line + added} +" : "+") : del ? (line > 0 ? $"{line + removed} −" : "−") : "";
                        if (add) added++; if (del) removed++;
                        c.Line(gut, add ? DiffAdd : del ? DiffDel : Text3, add ? DiffAddBg : del ? DiffDelBg : null, add ? Green : del ? Red : null);
                        c.Tokens(l, add || del ? UiKit.Text : Text3);
                    }
                    run.Clear();
                }
                foreach (var l in diff.Split('\n'))
                {
                    var sg = Regex.IsMatch(l, @"^\+( |$)") ? "+" : Regex.IsMatch(l, @"^-( |$)") ? "-" : "";
                    if (sg != sign) { Flush(); sign = sg; }
                    run.Add(sg.Length > 0 ? (l.Length > 2 ? l[2..] : "") : l);
                }
                Flush();
            }
            else
            {
                var preview = Js.Str(ev["preview"]);
                var appended = Js.Str(ev["verb"]) == "appended";
                var lines = Syntax.Lines(preview, g);
                for (int i = 0; i < lines.Count; i++) { c.Line(appended ? "+" : (i + 1).ToString(), appended ? DiffAdd : Text3); c.Tokens(lines[i]); }
                var total = (int)Js.NumOr(ev["lines"], 0);
                if (total > lines.Count) { c.Line(); c.Text(Loc.F("… {0} more line(s)", total - lines.Count), Text3, italic: true); }
            }
        }
        if (fromAgent && !_loading) Fill(); else c.Instant(Fill);
    }

    // ───────────── web: searches, opened pages, downloads, pages ready ─────────────
    readonly StackPanel _web = new() { Spacing = 10, Margin = new Thickness(10) };
    ScrollViewer _webScroll;
    TextBlock _webEmpty;

    Control BuildWeb()
    {
        _webScroll = new ScrollViewer { Content = _web };
        _webEmpty = T("No web activity yet.\nSearches and pages the agent opens show up here.", 12, Text3, wrap: true);
        _webEmpty.FontFamily = Mono; _webEmpty.TextAlignment = TextAlignment.Center;
        _webEmpty.HorizontalAlignment = HorizontalAlignment.Center; _webEmpty.VerticalAlignment = VerticalAlignment.Center; _webEmpty.Margin = new Thickness(24);
        _web.Children.CollectionChanged += (_, _) => _webEmpty.IsVisible = _web.Children.Count == 0;
        var g = new Grid();
        g.Children.Add(_webScroll); g.Children.Add(_webEmpty);
        return g;
    }

    /// <summary>A browser-like box: an address bar on top, the content below.</summary>
    Control WebBox(string icon, string bar, string time, Control content, IBrush barColor = null)
    {
        var t = T(time, 10.5, Text3); t.FontFamily = Mono;
        var b = T(bar, 11.5, barColor ?? Syntax.Str); b.FontFamily = Mono;
        var d = new DockPanel();
        t.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(t, Dock.Right); d.Children.Add(t);
        d.Children.Add(FlexRow(b, Icon(icon, 12, Text3), b));
        var addr = new Border { Background = Surface2, CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 4), Child = d };
        var sp = new StackPanel { Spacing = 8 };
        sp.Children.Add(addr);
        if (content != null) sp.Children.Add(content);
        return Card(sp, Surface, Edge, 8, 10);
    }

    void AddWeb(Control c)
    {
        _web.Children.Add(c);
        while (_web.Children.Count > 40) _web.Children.RemoveAt(0);
        Dispatcher.UIThread.Post(() => _webScroll.ScrollToEnd(), DispatcherPriority.Background);
    }

    Control Result(string title, string url, string snippet)
    {
        var sp = new StackPanel { Spacing = 2 };
        var tl = new Button { Content = Raw(title.Length > 0 ? title : url, 12.5, UiKit.Text, FontWeight.SemiBold, true), Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Left };
        tl.Classes.Add("link");
        if (url.Length > 0) { tl.Click += (_, _) => Safe(() => Host.OpenUrl?.Invoke(url)); ToolTip.SetTip(tl, url); }
        sp.Children.Add(tl);
        if (url.Length > 0) { var u = Raw(url, 11, Text3); u.FontFamily = Mono; sp.Children.Add(u); }
        if (snippet.Length > 0) sp.Children.Add(Raw(snippet, 11.5, Text2, wrap: true));
        return sp;
    }

    void WebSearch(JsonObject ev)
    {
        var fetch = Js.Str(ev["kind"]) == "fetch";
        var res = ev["results"] as JsonArray ?? new JsonArray();
        var list = new StackPanel { Spacing = 10 };
        foreach (var r in res.Take(12)) list.Children.Add(Result(Js.Str(Js.Get(r, "title")), Js.Str(Js.Get(r, "url")), Js.Str(Js.Get(r, "snippet"))));
        if (res.Count == 0) list.Children.Add(T(fetch ? "Page opened." : "No sources were logged.", 11.5, Text3));
        AddWeb(WebBox(fetch ? Ic.Globe : Ic.Search, (fetch ? "" : Loc.T("search") + ": ") + Js.Str(ev["query"]), Time(ev), list));
        Activity(WEB, true);
    }

    void WebDownload(JsonObject ev)
    {
        var path = Js.Str(ev["path"]);
        var open = Btn("Open", () => Host.OpenFile?.Invoke(path), "link");
        var d = new DockPanel();
        open.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(open, Dock.Right); d.Children.Add(open);
        var p = Raw(path, 12, UiKit.Text); p.FontFamily = Mono;
        d.Children.Add(FlexRow(p, Icon(Ic.Download, 13, Green), p, Raw(Js.Str(ev["info"]), 11, Text3)));
        AddWeb(WebBox(Ic.Download, "downloaded", Time(ev), d, Text2));
        Activity(WEB, true);
    }

    void WebPreview(JsonObject ev)
    {
        var path = Js.Str(ev["path"]);
        var open = Btn("Open", () => Host.OpenFile?.Invoke(path), "primary");
        open.Padding = new Thickness(10, 4);
        var d = new DockPanel();
        DockPanel.SetDock(open, Dock.Right); d.Children.Add(open);
        d.Children.Add(T("The agent made a page. Open it to view it.", 12, Text2, wrap: true));
        AddWeb(WebBox(Ic.File, path, Time(ev), d, UiKit.Text));
        Activity(WEB, true);
    }

    // ───────────── plan & thoughts ─────────────
    JsonArray _plan;
    int _planDone;
    readonly StackPanel _planList = new() { Spacing = 6 };
    readonly StackPanel _thoughts = new() { Spacing = 6 };
    TextBlock _planTitle;
    Border _planBar;
    Grid _planTrack;
    ScrollViewer _planScroll;

    Control BuildPlan()
    {
        _planTitle = T("No plan yet", 12, Text2, FontWeight.SemiBold); _planTitle.FontFamily = Mono;
        _planBar = new Border { Background = Green, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        _planTrack = new Grid { Height = 4, Children = { new Border { Background = Surface2, CornerRadius = new CornerRadius(2) }, _planBar } };
        _planTrack.SizeChanged += (_, _) => RenderPlanBar();
        var th = T("THOUGHTS", 10.5, Text3, FontWeight.SemiBold); th.FontFamily = Mono; th.Margin = new Thickness(0, 14, 0, 2);
        var sp = new StackPanel { Spacing = 8, Margin = new Thickness(14, 12) };
        sp.Children.Add(_planTitle); sp.Children.Add(_planTrack); sp.Children.Add(_planList); sp.Children.Add(th); sp.Children.Add(_thoughts);
        _planScroll = new ScrollViewer { Content = sp };
        RenderPlan();
        return _planScroll;
    }

    void RenderPlanBar()
    {
        var total = _plan?.Count ?? 0;
        _planBar.Width = total == 0 ? 0 : _planTrack.Bounds.Width * Math.Min(_planDone, total) / total;
    }

    void RenderPlan()
    {
        _planList.Children.Clear();
        var total = _plan?.Count ?? 0;
        _planTitle.Text = total == 0 ? Loc.T("No plan yet") : Loc.F("PLAN · {0} of {1} done", Math.Min(_planDone, total), total);
        _planTrack.IsVisible = total > 0;
        RenderPlanBar();
        for (int i = 0; i < total; i++)
        {
            var isDone = i < _planDone; var cur = i == _planDone;
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*") };
            g.Children.Add(isDone ? Icon(Ic.Check, 13, Green) : cur ? Icon(Ic.Chevron, 13, Accent) : (Control)T("·", 13, Text3));
            var tx = Raw(Js.Str(_plan[i]), 12.5, isDone ? Text3 : cur ? UiKit.Text : Text2, cur ? FontWeight.SemiBold : FontWeight.Normal, true);
            Grid.SetColumn(tx, 1);
            g.Children.Add(tx);
            _planList.Children.Add(g);
        }
    }

    void Thought(JsonObject ev)
    {
        var text = Js.Str(ev["text"]);
        if (text.Length > 0)
        {
            var c = new StackPanel { Spacing = 2 };
            var meta = T(Time(ev) + (Js.Str(ev["tool"]).Length > 0 ? " · " + Loc.F("before {0}", Js.Str(ev["tool"])) : ""), 10.5, Text3); meta.FontFamily = Mono;
            c.Children.Add(meta);
            var t = T(text, 12, Text2, wrap: true); t.FontStyle = FontStyle.Italic;
            c.Children.Add(t);
            _thoughts.Children.Add(new Border { BorderBrush = Edge2, BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(10, 2, 0, 2), Child = c });
            while (_thoughts.Children.Count > 60) _thoughts.Children.RemoveAt(0);
        }
        if (ev["plan"] is JsonArray plan && plan.Count > 0)
        {
            _plan = (JsonArray)plan.DeepClone();
            _planDone = (int)Js.NumOr(ev["done"], 0);
            RenderPlan();
            Activity(PLAN);
        }
        else if (_tab == PLAN) Dispatcher.UIThread.Post(() => _planScroll.ScrollToEnd(), DispatcherPriority.Background);
    }

    // ───────────── team: agents, the shared board, claimed files, agents talking ─────────────
    readonly StackPanel _teamAgents = new() { Spacing = 6 };
    readonly StackPanel _teamBoard = new() { Spacing = 4 };
    readonly StackPanel _teamClaims = new() { Spacing = 2 };
    readonly StackPanel _teamChat = new() { Spacing = 6 };
    TextBlock _teamTitle;
    ScrollViewer _teamScroll;
    string _teamKey = "";

    static TextBlock Head(string t) { var h = T(t, 10.5, Text3, FontWeight.SemiBold); h.FontFamily = Mono; h.Margin = new Thickness(0, 12, 0, 2); return h; }

    Control BuildTeam()
    {
        _teamTitle = T("One agent — no team yet", 12, Text2, FontWeight.SemiBold); _teamTitle.FontFamily = Mono;
        var hint = T("Several agents can work in this chat at once: each connects with its own link (Connect an agent → Team). " +
                     "Your messages go to the lead; @name writes to one agent, @all to everyone.", 11.5, Text3, wrap: true);
        var sp = new StackPanel { Spacing = 6, Margin = new Thickness(14, 12) };
        sp.Children.Add(_teamTitle); sp.Children.Add(hint); sp.Children.Add(_teamAgents);
        sp.Children.Add(Head("BOARD")); sp.Children.Add(_teamBoard);
        sp.Children.Add(Head("CLAIMED FILES")); sp.Children.Add(_teamClaims);
        sp.Children.Add(Head("AGENTS TALKING")); sp.Children.Add(_teamChat);
        _teamScroll = new ScrollViewer { Content = sp };
        return _teamScroll;
    }

    /// <summary>Mirrors the team part of the program's state.</summary>
    public void SetTeam(JsonObject team)
    {
        if (team == null) return;
        var key = Js.Stringify(new JsonObject { ["a"] = team["agents"]?.DeepClone(), ["b"] = team["board"]?.DeepClone(), ["c"] = team["claims"]?.DeepClone() });
        if (key == _teamKey) return;
        _teamKey = key;
        var agents = team["agents"] as JsonArray ?? new JsonArray();
        _teamTitle.Text = agents.Count > 1 ? Loc.F("TEAM · {0} agents · lead: {1}", agents.Count, Js.Str(team["lead"])) : Loc.T("One agent — no team yet");

        _teamAgents.Children.Clear();
        foreach (var a in agents)
        {
            var name = Js.Str(Js.Get(a, "name")); var st = Js.Str(Js.Get(a, "state"), "offline");
            var col = AgentColor(name) ?? Accent;
            var stColor = st == "working" ? Accent : st == "listening" ? Green : Text3;
            var top = new DockPanel();
            var stT = T(Loc.T(st) + (Js.NumOr(Js.Get(a, "queue"), 0) > 0 ? " · " + Loc.F("{0} waiting", Js.Str(Js.Get(a, "queue"))) : ""), 11, stColor); stT.FontFamily = Mono;
            stT.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(stT, Dock.Right); top.Children.Add(stT);
            var nm = new TextBlock { Text = name, FontSize = 12.5, FontFamily = Mono, Foreground = col, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            top.Children.Add(FlexRow(nm, new Ellipse { Width = 8, Height = 8, Fill = stColor }, nm,
                Js.Truthy(Js.Get(a, "lead")) ? Pill("lead", Text2) : null, Js.Truthy(Js.Get(a, "joined")) ? Pill("joined", Text3) : null));
            var c = new StackPanel { Spacing = 2 };
            c.Children.Add(top);
            var role = Js.Str(Js.Get(a, "role")); var task = Js.Str(Js.Get(a, "task"));
            if (role.Length > 0) c.Children.Add(Raw(role, 11.5, Text3, wrap: true));
            if (task.Length > 0) c.Children.Add(T("▸ " + task, 11.5, Text2, wrap: true));
            _teamAgents.Children.Add(new Border { BorderBrush = col, BorderThickness = new Thickness(2, 0, 0, 0), Background = Surface, CornerRadius = new CornerRadius(0, 8, 8, 0), Padding = new Thickness(10, 6), Child = c });
        }

        _teamBoard.Children.Clear();
        var board = (team["board"] as JsonArray ?? new JsonArray()).ToList();
        string[] order = { "doing", "review", "blocked", "todo", "done" };
        foreach (var t in board.OrderBy(t => Array.IndexOf(order, Js.Str(Js.Get(t, "status")))).ThenBy(t => Js.NumOr(Js.Get(t, "id"), 0)))
        {
            var st = Js.Str(Js.Get(t, "status")); var who = Js.Str(Js.Get(t, "assignee"));
            var stC = st switch { "done" => Green, "blocked" => Red, "review" => Amber, "doing" => Accent, _ => Text3 };
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto") };
            var id = T($"#{Js.Str(Js.Get(t, "id"))}", 11.5, Text3); id.FontFamily = Mono; id.Width = 30;
            var stT = T(st, 11, stC); stT.FontFamily = Mono; stT.Width = 56;
            var ti = Raw(Js.Str(Js.Get(t, "title")), 12, st == "done" ? Text3 : UiKit.Text, wrap: true);
            var wh = new TextBlock { Text = who.Length > 0 ? who : "\u2014", FontSize = 11, FontFamily = Mono, Foreground = who.Length > 0 ? AgentColor(who) ?? Text2 : Text3, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(stT, 1); Grid.SetColumn(ti, 2); Grid.SetColumn(wh, 3);
            g.Children.Add(id); g.Children.Add(stT); g.Children.Add(ti); g.Children.Add(wh);
            var note = Js.Str(Js.Get(t, "note"));
            if (note.Length > 0) ToolTip.SetTip(g, note);
            _teamBoard.Children.Add(g);
        }
        if (board.Count == 0) _teamBoard.Children.Add(T("No tasks yet. The lead puts them here (team_board).", 11.5, Text3, wrap: true));

        _teamClaims.Children.Clear();
        foreach (var c in team["claims"] as JsonArray ?? new JsonArray())
        {
            var who = Js.Str(Js.Get(c, "agent"));
            var p = Raw(Js.Str(Js.Get(c, "path")), 11.5, Text2); p.FontFamily = Mono;
            var w = new TextBlock { Text = who + (Js.Truthy(Js.Get(c, "auto")) ? " (" + Loc.T("recent write") + ")" : ""), FontSize = 11, FontFamily = Mono, Foreground = AgentColor(who) ?? Text2, VerticalAlignment = VerticalAlignment.Center };
            _teamClaims.Children.Add(FlexRow(p, Icon(Ic.Shield, 11, Amber), p, w));
        }
        if (_teamClaims.Children.Count == 0) _teamClaims.Children.Add(T("None.", 11.5, Text3));
    }

    void TeamChat(JsonObject ev)
    {
        var from = Js.Str(ev["from"]); var to = Js.Str(ev["to"]);
        var head = new TextBlock { FontFamily = Mono, FontSize = 11.5 };
        head.Inlines!.Add(new Avalonia.Controls.Documents.Run(from) { Foreground = AgentColor(from) ?? Accent, FontWeight = FontWeight.SemiBold });
        head.Inlines!.Add(new Avalonia.Controls.Documents.Run(" → ") { Foreground = Text3 });
        head.Inlines!.Add(new Avalonia.Controls.Documents.Run(to) { Foreground = AgentColor(to) ?? Text2, FontWeight = FontWeight.SemiBold });
        head.Inlines!.Add(new Avalonia.Controls.Documents.Run("  " + Time(ev)) { Foreground = Text3 });
        var c = new StackPanel { Spacing = 2 };
        c.Children.Add(head);
        c.Children.Add(Raw(Js.Str(ev["text"]), 12, Text2, wrap: true));
        _teamChat.Children.Add(new Border { BorderBrush = AgentColor(from) ?? Accent, BorderThickness = new Thickness(2, 0, 0, 0), Padding = new Thickness(10, 2, 0, 2), Child = c });
        while (_teamChat.Children.Count > 80) _teamChat.Children.RemoveAt(0);
        if (_tab == TEAM) Dispatcher.UIThread.Post(() => _teamScroll.ScrollToEnd(), DispatcherPriority.Background);
    }
}
