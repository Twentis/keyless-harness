using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Core;
using static KeylessHarness.Desktop.UiKit;
using static KeylessHarness.Desktop.RawText;

namespace KeylessHarness.Desktop;

/// <summary>The keyless desktop window: one window, panels open on top of it.</summary>
public sealed class MainWindow : Window, IPanelHost
{
    const int REPLAY_MAX = 400;
    const int LIVE_MAX = 400;

    readonly KeylessHarness.App _app;
    readonly FeedCallbacks _cb;

    // layout
    readonly Border _sidebar;
    readonly Control _showSide;
    readonly StackPanel _chatList;
    readonly TextBlock _title;
    readonly Ellipse _dot, _sideDot;
    readonly TextBlock _status, _sideStatus;
    readonly ContentControl _banner;
    readonly Control _welcome;
    readonly ScrollViewer _feedScroll;
    readonly StackPanel _feed;
    readonly Button _jumpBottomBtn;
    readonly Border _jumpBottomBadge;
    readonly TextBlock _jumpBottomCount;
    readonly DispatcherTimer _jumpScrollTimer;
    double _jumpFromY, _jumpToY;
    int _jumpStep;
    int _unreadBelow;
    readonly Border _live;
    readonly TextBlock _liveText;
    readonly Button _liveStop;
    readonly StackPanel _questions;
    readonly StackPanel _approvals;
    readonly WrapPanel _chips;
    readonly ContentControl _quoteHost = new() { IsVisible = false, Margin = new Thickness(12, 10, 12, 0) }; // P-4: the quote above the input
    string _quote; // P-4: goes with the next message
    readonly TextBox _input;
    readonly TextBlock _queue;
    readonly TextBlock _folder, _mode;
    readonly TextBlock _projName, _cmLabel, _wProj, _wRoot, _wCm, _wInstr, _wWf;
    readonly Button _chatProjBtn, _chatAllBtn, _cmBtn;
    readonly Border _acBox;
    readonly StackPanel _acList;
    readonly Border _searchBox;
    readonly TextBox _search;
    readonly TextBlock _searchCount;
    readonly Grid _overlay;
    readonly Border _sheet;
    readonly TextBlock _sheetTitle;
    readonly ContentControl _sheetBody;
    readonly Border _sheetFooter;
    readonly Border _toast;
    readonly TextBlock _toastText;

    // state
    JsonObject _state = new();
    PanelSpec _panel;
    Control _focusBeforePanel; // what had the keyboard before the sheet opened: it gets it back on close
    double _fontSize = 14, _uiScale = 1.0;
    string _appliedThemeKey = "";
    readonly ScaleTransform _zoom = new(1, 1);
    bool _showThoughts = true, _welcomeAsked;
    bool _soundEnabled = true;
    int _lastApprovalCount;
    string _bannerKey = "";
    string _tunnelError;
    string _dismissedUpdateVer = "";
    readonly Button _stUpdate;
    readonly TextBlock _stUpdateText;
    readonly Border _topCtxPill;
    readonly TextBlock _topCtxText;
    readonly Ellipse _topCtxDot;
    int _pulseStep;
    long _workStarted;
    readonly List<JsonObject> _thoughts = new(), _log = new();
    readonly List<(Control ctrl, string text, bool thought)> _items = new();
    readonly Dictionary<int, CommandCard> _commands = new();
    readonly List<(string path, string name, long size)> _attached = new();
    // skills of the next message: picked by the user, applied by themselves (preview), removed by the user
    readonly List<string> _pinned = new();
    readonly HashSet<string> _dismissed = new();
    readonly WrapPanel _skillChips;
    readonly DispatcherTimer _skillTimer, _acTimer;
    int _skillSeq, _acSeq, _acIdx;
    bool _chatAll;
    readonly Dictionary<string, (long t, List<(string name, bool dir, long size)> entries)> _filesCache = new();
    sealed record AcItem(string Icon, string Label, string Desc, string Tag, string Insert, int Start, int Len, bool KeepOpen);
    List<AcItem> _acItems = new();
    readonly Dictionary<string, Control> _approvalCards = new();
    readonly Dictionary<string, Control> _questionCards = new();
    readonly DispatcherTimer _tick, _scrollTimer;
    bool _scrollPending, _scrollPosted;
    readonly MiddleScroll _middleScroll; // P-15: pan with the wheel button held, auto-scroll on a wheel click

    // P-16: the user's own messages as checkpoints of the chat: a pill in the top bar (position, Prev / Next, a list) and Alt+Up / Alt+Down
    readonly CheckpointList<Control> _checkpoints = new();
    const double CheckpointColumnWidth = 44; // 40px checkpoint rail plus its 4px left margin
    const double TopBarLeftReservation = 240; // title and show-sidebar area before the right cluster
    readonly Border _cpNav, _composerRail, _bannerRail;
    readonly Canvas _cpRail; // P-52: one mark per user message, at its place in the chat
    readonly TextBlock _cpLabel;
    readonly Button _cpPrev, _cpNext;
    readonly DispatcherTimer _cpFlashTimer;
    bool _cpPosted;
    Border _cpFlash; IBrush _cpFlashBrush; // the message that is lit up after a jump, and the background it gets back
    const double CheckpointGap = 12; // a jump leaves this much room above the message
    readonly StackPanel _hostedPills;
    readonly Border _hudPill;
    readonly TextBlock _hudLabel;
    string _hostedPillsKey = "";
    // P-25: transient live streaming bubble for hosted agents
    Border _streamCard; TextBlock _streamHead, _streamThink, _streamBody;
    CancellationTokenSource _toastCts;

    // live pane ("what the agent is writing"), status bar
    readonly LivePane _livePane;
    readonly List<LivePane> _panes = new();
    readonly ColumnDefinition _liveCol;
    readonly GridSplitter _splitter;
    LiveWindow _liveWin;
    bool _liveOn = false, _liveAuto = false;
    double _liveWidth = 460;
    readonly PreviewPane _previewPane;
    readonly ColumnDefinition _previewCol;
    readonly GridSplitter _previewSplitter;
    double _previewWidth = 460;
    public PreviewPane PreviewPane => _previewPane;
    readonly List<JsonObject> _liveRecent = new();
    string _liveAction = "";
    int _spin;
    static readonly string[] Spinner = { "○", "◔", "◑", "◕", "●" };
    readonly TextBlock _liveSpin;
    // B26-m: bottom status bar removed (status in topbar/sidebar, folder & mode in ComposerFoot, update badge in sidebar).

    // team: several agents in this chat
    readonly Dictionary<string, IBrush> _agentColors = new();
    bool _team;
    string _target; // who a message without an @mention goes to (null: the lead)
    readonly Button _targetBtn;
    readonly TextBlock _sideName;
    IBrush AgentBrush(string name) => !string.IsNullOrEmpty(name) && _agentColors.TryGetValue(name, out var b) ? b : null;

    public TopLevel Top => this;

    public MainWindow(KeylessHarness.App app, Func<int, string, IPreviewHost> previewHostFactory = null)
    {
        _app = app;
        Title = Loc.T("Keyless Harness");
        Width = 1240; Height = 820; MinWidth = 820; MinHeight = 560;
        Background = Bg;
        Icon = UiKit.WindowIcon;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ToastSink = Toast;

        _cb = new FeedCallbacks
        {
            Copy = t => SafeAsync(() => UiKit.Copy(this, t)),
            Quote = q => Safe(() => SetQuote(q)),
            Answer = a => Send(a, false),
            OpenShared = (fid, folder) => SafeAsync(() => OpenShared(fid, folder)),
            ResolveShared = fid => _app.SharedFilePath(fid),
            OpenPreview = p => Safe(() => OpenPreviewPath(p)),
            OpenFile = p => OpenPanel(Panels.Files(_app, this, p)),
            FontSize = () => _fontSize,
            AgentColor = AgentBrush,
            UndoFile = id => SafeAsync(async () =>
            {
                var (ok, msg) = await Core.GetAsync(() => _app.UndoFileChange(id, false));
                Toast(msg);
                if (ok) CoreDo(() => _app.ScheduleState());
            }),
        };

        // ── sidebar ──
        var brand = new DockPanel { Margin = new Thickness(14, 14, 8, 12) };
        var hide = IconBtn(Ic.Sidebar, "Hide sidebar", () => SetSidebar(false));
        DockPanel.SetDock(hide, Dock.Right);
        brand.Children.Add(hide);
        var brandName = new TextBlock { FontFamily = Mono, FontSize = 14, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        brandName.Inlines!.Add(new Avalonia.Controls.Documents.Run("Keyless") { Foreground = Text });
        brandName.Inlines!.Add(new Avalonia.Controls.Documents.Run(" Harness") { Foreground = Accent });
        brand.Children.Add(Row(AppIcon(26), brandName));

        var newChat = Btn("New chat", () => CoreDo(() => _app.NewChat(null)), null, Ic.Plus);
        newChat.Name = "NewChatBtn";
        newChat.Height = 32;
        newChat.Background = AccentBg;
        newChat.BorderBrush = AccentLine;
        newChat.BorderThickness = new Thickness(1);
        newChat.CornerRadius = new CornerRadius(RadiusButton);
        newChat.Foreground = Text;
        newChat.FontWeight = FontWeight.Medium;
        newChat.HorizontalAlignment = HorizontalAlignment.Stretch;
        newChat.HorizontalContentAlignment = HorizontalAlignment.Left;
        newChat.Margin = new Thickness(8, 0, 8, 4);
        newChat.Padding = new Thickness(10, 0);

        var nav = new StackPanel { Spacing = 1, Margin = new Thickness(6, 0) };
        nav.Children.Add(NavBtn(Ic.Folder, "Files", () => OpenPanel(Panels.Files(_app, this, null))));
        nav.Children.Add(NavBtn(Ic.Book, "Skills", () => OpenPanel(Panels.Skills(_app, this))));
        nav.Children.Add(NavBtn(Ic.FileText, "Instructions", () => OpenPanel(Panels.Instructions(_app, this))));
        nav.Children.Add(NavBtn(Ic.Brain, "Memory", () => OpenPanel(Panels.Memory(_app, this))));
        nav.Children.Add(NavBtn(Ic.Gear, "Settings", ShowSettings));
        var teamNav = NavBtn(Ic.Layers, "Team", ShowTeam);
        teamNav.Name = "TeamNavBtn";
        nav.Children.Add(teamNav);
        nav.Children.Add(NavBtn(Ic.Agent, "API agents", ShowHostedAgents));
        nav.Children.Add(NavBtn(Ic.Link, "Connect an agent", ShowConnect));
        nav.Children.Add(NavBtn(Ic.Code, "API", () => OpenPanel(Panels.Api(_app, this))));

        _projName = T("No Project", 12.5, Text, FontWeight.Medium);
        var projPickBtn = new Button
        {
            Content = Row(Icon(Ic.Folder, 14, Accent), _projName, Icon(Ic.ChevronDown, 12, Text3)),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(10, 6),
        };
        projPickBtn.Classes.Add("nav");
        projPickBtn.Click += (_, _) => Safe(() => ProjectMenu(projPickBtn));
        var projRow = new DockPanel { Margin = new Thickness(10, 6, 10, 2) };
        var projAddBtn = IconBtn(Ic.Plus, "Projects", () => OpenPanel(Panels.Projects(_app, this)), 14);
        projAddBtn.Margin = new Thickness(4, 0, 0, 0);
        DockPanel.SetDock(projAddBtn, Dock.Right);
        projRow.Children.Add(projAddBtn);
        projRow.Children.Add(projPickBtn);

        _chatProjBtn = Btn("Project", () => Safe(() => SetChatFilter(false)), "link");
        _chatAllBtn = Btn("All", () => Safe(() => SetChatFilter(true)), "link");
        _chatProjBtn.FontSize = 11; _chatAllBtn.FontSize = 11;
        _chatProjBtn.Padding = new Thickness(7, 1); _chatAllBtn.Padding = new Thickness(7, 1);
        _chatProjBtn.CornerRadius = new CornerRadius(5); _chatAllBtn.CornerRadius = new CornerRadius(5);
        var chatFilterRow = Row(_chatProjBtn, _chatAllBtn);
        ((StackPanel)chatFilterRow).Spacing = 1;
        var chatFilter = new Border
        {
            Name = "ChatFilterSeg",
            Background = Surface,
            BorderBrush = Edge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(RadiusPill),
            Padding = new Thickness(1),
            Child = chatFilterRow,
        };
        var chatsHead = new DockPanel { Margin = new Thickness(14, 10, 10, 6) };
        DockPanel.SetDock(chatFilter, Dock.Right);
        chatsHead.Children.Add(chatFilter);
        chatsHead.Children.Add(T("Chats", 12, Text3, FontWeight.Medium));
        _chatList = new StackPanel { Spacing = 1, Margin = new Thickness(6, 0, 6, 6) };

        _sideDot = new Ellipse { Width = 8, Height = 8, Fill = Text3 };
        _sideStatus = T("not connected", 11.5, Text3);
        var agentInfo = new StackPanel { Spacing = 1 };
        _sideName = T("Agent", 13, Text, FontWeight.Medium);
        agentInfo.Children.Add(_sideName);
        agentInfo.Children.Add(FlexRow(_sideStatus, _sideDot, _sideStatus));
        var agentBadge = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Background = Surface2, BorderBrush = Edge2, BorderThickness = new Thickness(1), Child = Icon(Ic.Agent, 15, Accent) };
        var agentBtn = new Button
        {
            Content = FlexRow(agentInfo, agentBadge, agentInfo),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 8),
            Margin = new Thickness(6, 4, 6, 10),
        };
        agentBtn.Classes.Add("nav");
        ToolTip.SetTip(agentBtn, "Activity, thoughts, background jobs, session");
        agentBtn.Click += (_, _) => Safe(ShowAgent);

        _stUpdateText = T("", 12, Accent, FontWeight.Medium);
        _stUpdate = new Button
        {
            Name = "SidebarUpdateBadge",
            Content = _stUpdateText,
            Background = AccentBg,
            BorderBrush = AccentLine,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(RadiusButton),
            Foreground = Accent,
            Padding = new Thickness(9, 5),
            Margin = new Thickness(8, 0, 8, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            IsVisible = false,
        };
        _stUpdate.Click += (_, _) => Safe(ShowSettings);

        var sideDock = new DockPanel();
        foreach (var (c, d) in new (Control, Dock)[] { (brand, Dock.Top), (newChat, Dock.Top), (nav, Dock.Top), (projRow, Dock.Top), (chatsHead, Dock.Top), (agentBtn, Dock.Bottom), (_stUpdate, Dock.Bottom) })
        { DockPanel.SetDock(c, d); sideDock.Children.Add(c); }
        sideDock.Children.Add(new ScrollViewer { Content = _chatList });
        _sidebar = new Border { Name = "Sidebar", Width = 248, Background = Side, BorderThickness = new Thickness(0), Child = sideDock };

        // ── top bar ──
        _showSide = IconBtn(Ic.Sidebar, "Show sidebar", () => SetSidebar(true));
        _showSide.IsVisible = false;
        _title = T("New chat", 13, Text, FontWeight.Medium);
        _title.FontFamily = Mono;
        _dot = new Ellipse { Width = 7, Height = 7, Fill = Text3 };
        _status = T("not connected", 12, Text2);
        var statusPill = new Border { Background = Surface, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(RadiusPill), Padding = new Thickness(10, 4), Child = Row(_dot, _status) };
        statusPill.PointerPressed += (_, _) => Safe(ShowAgent);
        statusPill.Cursor = new Cursor(StandardCursorType.Hand);

        _search = Input("", "Search in this chat");
        _search.Width = 220;
        _search.MaxWidth = 220;
        _search.TextChanged += (_, _) => Safe(ApplySearch);
        _searchCount = T("", 11.5, Text3);
        _searchBox = new Border { IsVisible = false, Child = Row(_search, _searchCount, IconBtn(Ic.X, "Close search", () => SetSearch(false), 14)) };
        var more = IconBtn(Ic.More, "More", null, 18);
        more.Flyout = MoreMenu();

        var liveBtn = IconBtn(Ic.PanelRight, "Agent · live pane (Ctrl+J)", () => SetLive(!_liveOn));
        liveBtn.Name = "LiveToggleBtn";
        // P-16: where the reader is among the user's own messages ("2/5"), Prev / Next, and a list to jump to any of them
        _cpPrev = IconBtn(Ic.Up, "Previous checkpoint (Alt+Up)", () => StepCheckpoint(-1), 14);
        _cpNext = IconBtn(Ic.Down, "Next checkpoint (Alt+Down)", () => StepCheckpoint(1), 14);
        _cpPrev.Width = _cpPrev.Height = _cpNext.Width = _cpNext.Height = 26;
        _cpLabel = Raw("", 11.5, Text2, FontWeight.Medium);
        _cpLabel.FontFamily = Mono;
        var cpMid = new Border { Background = Brushes.Transparent, Padding = new Thickness(6, 0), Cursor = new Cursor(StandardCursorType.Hand), Child = _cpLabel };
        ToolTip.SetTip(cpMid, Loc.T("User message checkpoints"));
        cpMid.PointerPressed += (_, e) => { if (e.GetCurrentPoint(cpMid).Properties.IsLeftButtonPressed) Safe(ShowCheckpointList); };
        // P-52: the checkpoints are a column on the left of the chat, as in Antigravity: Prev, the "2/5" label (a click opens the list),
        // one mark per user message at its place in the chat (a click jumps there), Next. Nothing of it is in the top bar any more.
        _cpRail = new Canvas { Name = "CheckpointRail", Width = 14, HorizontalAlignment = HorizontalAlignment.Center, Background = Brushes.Transparent, ClipToBounds = true };
        _cpRail.SizeChanged += (_, _) => Safe(RenderCheckpointRail);
        var railDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_cpPrev, Dock.Top); DockPanel.SetDock(cpMid, Dock.Top); DockPanel.SetDock(_cpNext, Dock.Bottom);
        cpMid.Padding = new Thickness(0, 4);
        _cpLabel.HorizontalAlignment = HorizontalAlignment.Center;
        _cpPrev.HorizontalAlignment = _cpNext.HorizontalAlignment = HorizontalAlignment.Center;
        railDock.Children.Add(_cpPrev); railDock.Children.Add(cpMid); railDock.Children.Add(_cpNext); railDock.Children.Add(_cpRail);
        _cpNav = new Border
        {
            Name = "CheckpointColumn",
            IsVisible = false, Background = Brushes.Transparent, Width = CheckpointColumnWidth,
            Padding = new Thickness(0, 8), Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Stretch,
            Child = railDock,
        };
        _hostedPills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
        _hudLabel = Raw("", 11, Text2, FontWeight.Medium);
        _hudLabel.FontFamily = Mono;
        _hudPill = new Border { IsVisible = false, Background = Surface, BorderBrush = Edge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(RadiusPill), Padding = new Thickness(8, 3), Cursor = new Cursor(StandardCursorType.Hand), VerticalAlignment = VerticalAlignment.Center, Child = _hudLabel };
        ToolTip.SetTip(_hudPill, Loc.T("Telemetry & Turn Inspector"));
        _hudPill.PointerPressed += (_, e) => { if (e.GetCurrentPoint(_hudPill).Properties.IsLeftButtonPressed) Safe(ShowTelemetry); };
        _topCtxDot = new Ellipse { Width = 7, Height = 7, Fill = Accent };
        _topCtxText = Raw("~0 tok · 0%", 11.5, Text2, FontWeight.Medium);
        _topCtxText.FontFamily = Mono;
        _topCtxPill = new Border
        {
            Name = "TopCtxPill",
            IsVisible = false,
            Background = Surface2,
            BorderBrush = Edge2,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(RadiusPill),
            Padding = new Thickness(8, 3),
            Cursor = new Cursor(StandardCursorType.Hand),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Row(_topCtxDot, _topCtxText),
        };
        _topCtxPill.PointerPressed += (_, e) => { if (e.GetCurrentPoint(_topCtxPill).Properties.IsLeftButtonPressed) Safe(ShowAgentContext); };

        var searchBtn = IconBtn(Ic.Search, "Search (Ctrl+F)", () => SetSearch(!_searchBox.IsVisible));
        var topRight = FlexRow(_searchBox, searchBtn, liveBtn, more, _hostedPills, _topCtxPill, _hudPill, statusPill);
        topRight.HorizontalAlignment = HorizontalAlignment.Right;
        var top = new DockPanel { Name = "TopBarInner", Height = 46, Margin = new Thickness(14, 0, 14, 0) };
        top.SizeChanged += (_, e) => topRight.MaxWidth = Math.Max(0, e.NewSize.Width - Math.Min(TopBarLeftReservation, e.NewSize.Width * 0.35));
        DockPanel.SetDock(topRight, Dock.Right);
        top.Children.Add(topRight);
        var titleTab = new Border
        {
            Name = "TitleTab",
            BorderThickness = new Thickness(0), Padding = new Thickness(2, 0, 4, 0), Height = 46,
            Margin = new Thickness(0, 0, 10, 0),
            Child = FlexRow(_title, Icon(Ic.Code, 14, Accent), _title),
        };
        top.Children.Add(FlexRow(titleTab, _showSide, titleTab));
        var topBar = new Border { Name = "TopBar", BorderBrush = Edge, BorderThickness = new Thickness(0, 0, 0, 1), Child = top };

        // ── banner, feed, welcome ──
        _banner = new ContentControl { Margin = new Thickness(24, 12, 24, 0), MaxWidth = 860, HorizontalAlignment = HorizontalAlignment.Stretch };
        _feed = new StackPanel { Spacing = 10, Margin = new Thickness(24, 16, 24, 24), MaxWidth = 860 };
        _wProj = T("No Project", 11.5, Text, FontWeight.Medium);
        _wRoot = T("—", 11.5, Text3); _wRoot.FontFamily = Mono;
        _wCm = T("off", 11.5, Text, FontWeight.Medium);
        _wInstr = T("default", 11.5, Text, FontWeight.Medium);
        _wWf = T("0", 11.5, Text, FontWeight.Medium);
        _feedScroll = new ScrollViewer { Content = _feed, IsVisible = false };
        _feedScroll.ScrollChanged += (_, _) => { QueueCheckpointSync(); SyncJumpBottom(); }; // P-16 + P-51
        _welcome = BuildWelcome();
        _jumpBottomCount = new TextBlock { Name = "JumpBottomCount", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = AccentInk, VerticalAlignment = VerticalAlignment.Center };
        _jumpBottomBadge = new Border { Name = "JumpBottomBadge", Background = Accent, CornerRadius = new CornerRadius(RadiusPill), Padding = new Thickness(6, 1), IsVisible = false, Child = _jumpBottomCount };
        _jumpBottomBtn = new Button
        {
            Name = "JumpBottomBtn",
            MinWidth = 34,
            Height = 34,
            Padding = new Thickness(9, 0),
            CornerRadius = new CornerRadius(17),
            Background = Surface2,
            BorderBrush = Edge2,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 18, 14),
            Cursor = new Cursor(StandardCursorType.Hand),
            IsVisible = false,
            Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center, Children = { Icon(Ic.Down, 15, Text), _jumpBottomBadge } },
        };
        ToolTip.SetTip(_jumpBottomBtn, Loc.T("Jump to bottom"));
        _jumpBottomBtn.Click += (_, _) => Safe(JumpToBottomSmooth);
        var feedArea = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") }; // P-52: the checkpoint column, then the chat
        Grid.SetColumn(_welcome, 1); Grid.SetColumn(_feedScroll, 1); Grid.SetColumn(_jumpBottomBtn, 1);
        feedArea.Children.Add(_cpNav);
        feedArea.Children.Add(_welcome);
        feedArea.Children.Add(_feedScroll);
        feedArea.Children.Add(_jumpBottomBtn);

        // ── live bar & approvals ──
        _liveText = T("Working…", 12, Text2);
        _liveText.FontFamily = Mono;
        _liveSpin = T(Spinner[0], 14, Accent, FontWeight.Bold);
        _liveSpin.FontFamily = Mono;
        _liveStop = Btn("Stop", () => CoreDo(() => _app.InterruptTask("desktop")), "danger", Ic.Stop);
        _liveStop.Padding = new Thickness(10, 4);
        var liveRow = new DockPanel();
        DockPanel.SetDock(_liveStop, Dock.Right);
        liveRow.Children.Add(_liveStop);
        liveRow.Children.Add(Row(_liveSpin, _liveText));
        _live = new Border { IsVisible = false, Margin = new Thickness(24, 0, 24, 8), MaxWidth = 860, Padding = new Thickness(12, 6, 6, 6), Background = AccentBg, BorderBrush = AccentLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = liveRow };
        _questions = new StackPanel { Spacing = 8, Margin = new Thickness(24, 0, 24, 8), MaxWidth = 860 };
        _approvals = new StackPanel { Spacing = 8, Margin = new Thickness(24, 0, 24, 8), MaxWidth = 860 };

        // ── composer ──
        _chips = new WrapPanel { Margin = new Thickness(12, 10, 12, 0), IsVisible = false };
        _input = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 46, MaxHeight = 200,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(4, 12, 14, 4), FontSize = 13.5, FontFamily = Mono,
            Watermark = "Message the agent…  (Enter — send, Shift+Enter — new line)",
        };
        _input.Classes.Add("bare");
        _input.AddHandler(KeyDownEvent, OnInputKey, RoutingStrategies.Tunnel);
        _skillChips = new WrapPanel { Margin = new Thickness(12, 8, 12, 0), IsVisible = false };
        _skillTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        _skillTimer.Tick += (_, _) => { _skillTimer.Stop(); SafeAsync(UpdateSkillPreview); };
        _acTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _acTimer.Tick += (_, _) => { _acTimer.Stop(); SafeAsync(UpdateAc); };
        _input.TextChanged += (_, _) => { _skillTimer.Stop(); _skillTimer.Start(); _acTimer.Stop(); _acTimer.Start(); };
        _queue = T("", 11.5, Text3);
        var send = new Button { Content = Icon(Ic.Send, 16, AccentInk, 2.2), Width = 34, Height = 34, Padding = new Thickness(0), CornerRadius = new CornerRadius(10) };
        send.Classes.Add("primary");
        ToolTip.SetTip(send, "Send (Enter)");
        send.Click += (_, _) => Safe(SendComposer);
        _targetBtn = new Button { Content = T("→ lead", 11.5, Text2), Padding = new Thickness(8, 3), IsVisible = false };
        _targetBtn.Classes.Add("flat");
        _targetBtn.FontFamily = Mono;
        ToolTip.SetTip(_targetBtn, "Who gets your message. You can also write @name or @all in the text");
        _targetBtn.Click += (_, _) => Safe(TargetMenu);
        var skillBtn = IconBtn(Ic.Book, "Skills & workflows (/): pick one for this message", null);
        skillBtn.Click += (_, _) => SafeAsync(() => SkillsMenu(skillBtn));
        _cmLabel = T("MCP", 11.5, Text2);
        _cmBtn = new Button { Content = Row(Icon(Ic.Code, 13, Accent), _cmLabel), Padding = new Thickness(8, 3) };
        _cmBtn.Classes.Add("flat");
        ToolTip.SetTip(_cmBtn, "Code Mode status (open Settings)");
        _cmBtn.Click += (_, _) => Safe(ShowSettings);
        var tools = new DockPanel { Margin = new Thickness(8, 2, 8, 8) };
        var right = Row(_queue, send);
        DockPanel.SetDock(right, Dock.Right);
        tools.Children.Add(right);
        tools.Children.Add(Row(IconBtn(Ic.Attach, "Attach files (or drop them here)", () => SafeAsync(PickFiles)), skillBtn, _targetBtn, _cmBtn));
        var promptMark = Icon(Ic.Chevron, 14, Accent);
        promptMark.VerticalAlignment = VerticalAlignment.Top;
        promptMark.Margin = new Thickness(14, 14, 4, 0);
        var inputRow = new DockPanel();
        DockPanel.SetDock(promptMark, Dock.Left);
        inputRow.Children.Add(promptMark);
        inputRow.Children.Add(_input);

        _folder = T("", 11.5, Text3);
        _mode = T("", 11.5, Text3);
        var folderBtn = new Button { Name = "ComposerFolderBtn", Content = FlexRow(_folder, Icon(Ic.Folder, 13, Text3), _folder), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(4, 2) };
        folderBtn.Classes.Add("link");
        folderBtn.Click += (_, _) => Safe(() => KeylessHarness.App.OpenInSystemShell(_app.ROOT));
        ToolTip.SetTip(folderBtn, "Open the working folder");
        var modeBtn = new Button { Name = "ComposerModeBtn", Content = Row(Icon(Ic.Shield, 13, Text3), _mode), Padding = new Thickness(4, 2) };
        modeBtn.Classes.Add("link");
        modeBtn.Click += (_, _) => Safe(ShowSettings);
        ToolTip.SetTip(modeBtn, "Confirmation settings");
        var cfootRow = FlexRow(8, folderBtn, folderBtn, modeBtn);
        var cfoot = new Border
        {
            Name = "ComposerFoot",
            BorderBrush = Edge,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(10, 4, 10, 4),
            Child = cfootRow,
        };

        _acList = new StackPanel { Spacing = 1 };
        _acBox = new Border
        {
            IsVisible = false, Background = Surface, BorderBrush = Edge2, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(RadiusPill), Padding = new Thickness(4), Margin = new Thickness(0, 0, 0, 4),
            Child = new ScrollViewer { MaxHeight = 220, Content = _acList },
        };
        var box = new Border
        {
            Background = Surface, BorderBrush = Edge2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16),
            Child = new StackPanel { Children = { _quoteHost, _chips, _skillChips, inputRow, tools, cfoot } },
        };
        var composer = new StackPanel { Margin = new Thickness(24, 0, 24, 14), MaxWidth = 860, Spacing = 6 };
        composer.Children.Add(_acBox);
        composer.Children.Add(box);

        var bottom = new StackPanel { Children = { _live, _questions, _approvals, composer } };
        // P-52: align the outer banner and bottom blocks with the feed column after the checkpoint rail.
        var alignedBottom = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        _composerRail = new Border { Width = CheckpointColumnWidth, Background = Brushes.Transparent, IsVisible = false };
        Grid.SetColumn(_composerRail, 0);
        Grid.SetColumn(bottom, 1);
        alignedBottom.Children.Add(_composerRail);
        alignedBottom.Children.Add(bottom);
        var alignedBanner = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        _bannerRail = new Border { Width = CheckpointColumnWidth, Background = Brushes.Transparent, IsVisible = false };
        Grid.SetColumn(_bannerRail, 0);
        Grid.SetColumn(_banner, 1);
        alignedBanner.Children.Add(_bannerRail);
        alignedBanner.Children.Add(_banner);
        var main = new DockPanel { Background = Brushes.Transparent };
        DockPanel.SetDock(topBar, Dock.Top); DockPanel.SetDock(alignedBanner, Dock.Top); DockPanel.SetDock(alignedBottom, Dock.Bottom);
        main.Children.Add(topBar); main.Children.Add(alignedBanner); main.Children.Add(alignedBottom); main.Children.Add(feedArea);
        var mainCard = new Border
        {
            Name = "MainCard",
            Background = Surface,
            BorderBrush = Edge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(RadiusSheet),
            ClipToBounds = true,
            Margin = new Thickness(0, 4, 4, 4),
            Child = main,
        };

        // ── live pane on the right, resizable (B26-n: hidden by default until user opens it) ──
        _livePane = NewPane(false);
        _livePane.Root.Name = "LivePaneRoot";
        _livePane.Root.IsVisible = false;
        _liveCol = new ColumnDefinition(new GridLength(0)) { MinWidth = 0 };
        // ── P-pv: HTML preview pane on the right (WebView2 on Windows, EdgeAppHost fallback) ──
        _previewPane = new PreviewPane(hostFactory: previewHostFactory);
        _previewPane.Root.Margin = new Thickness(0, 4, 4, 4);
        _previewCol = new ColumnDefinition(new GridLength(0)) { MinWidth = 0 };
        _previewSplitter = new GridSplitter { Width = DesktopLayout.SplitterWidth, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns, IsVisible = false };
        _previewSplitter.DragCompleted += (_, _) => Safe(() =>
        {
            if (_previewCol.Width.Value > 0)
            {
                _previewWidth = Math.Clamp(_previewCol.Width.Value, 300, 1200);
                CoreDo(() => _app.WriteConfig(new JsonObject { ["desktopPreviewWidth"] = (int)Math.Round(_previewWidth) }));
            }
        });
        _previewPane.Closed += () => { _previewCol.Width = new GridLength(0); _previewCol.MaxWidth = double.PositiveInfinity; _previewSplitter.IsVisible = false; };

        var work = new Grid
        {
            Background = Bg,
            ColumnDefinitions =
            {
                new ColumnDefinition(GridLength.Star) { MinWidth = DesktopLayout.MainMinWidth },
                new ColumnDefinition(GridLength.Auto),
                _liveCol,
                new ColumnDefinition(GridLength.Auto),
                _previewCol,
            },
        };
        _splitter = new GridSplitter { Width = DesktopLayout.SplitterWidth, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns };
        _splitter.DragCompleted += (_, _) => Safe(() => { if (_liveCol.Width.Value > 0) _liveWidth = _liveCol.Width.Value; });
        Grid.SetColumn(_splitter, 1);
        Grid.SetColumn(_livePane.Root, 2);
        Grid.SetColumn(_previewSplitter, 3);
        Grid.SetColumn(_previewPane.Root, 4);
        work.Children.Add(mainCard);
        work.Children.Add(_splitter);
        work.Children.Add(_livePane.Root);
        work.Children.Add(_previewSplitter);
        work.Children.Add(_previewPane.Root);

        var layout = new DockPanel { Background = Bg };
        DockPanel.SetDock(_sidebar, Dock.Left);
        layout.Children.Add(_sidebar);
        layout.Children.Add(work);

        // ── overlay panel ──
        _sheetTitle = T("", 15, Text, FontWeight.SemiBold);
        var sheetHead = new DockPanel { Margin = new Thickness(20, 14, 12, 10) };
        var close = IconBtn(Ic.X, "Close (Esc)", ClosePanel);
        DockPanel.SetDock(close, Dock.Right);
        sheetHead.Children.Add(close);
        sheetHead.Children.Add(_sheetTitle);
        _sheetBody = new ContentControl { Margin = new Thickness(20, 4, 20, 20) };
        _sheetFooter = new Border { BorderBrush = Edge, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(16, 12) };
        var sheetDock = new DockPanel();
        DockPanel.SetDock(sheetHead, Dock.Top); DockPanel.SetDock(_sheetFooter, Dock.Bottom);
        sheetDock.Children.Add(sheetHead); sheetDock.Children.Add(_sheetFooter);
        sheetDock.Children.Add(new ScrollViewer { Content = _sheetBody });
        _sheet = new Border
        {
            Background = Surface, BorderBrush = Edge2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(RadiusSheet),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24),
            Child = sheetDock,
            Focusable = true, IsTabStop = false, FocusAdorner = null, // a sheet that opens takes the keyboard itself (OpenPanel), but is not a Tab stop
        };
        var backdrop = new Border { Background = Backdrop };
        backdrop.PointerPressed += (_, e) => { if (e.Source == backdrop) Safe(ClosePanel); };
        _overlay = new Grid { IsVisible = false };
        KeyboardNavigation.SetTabNavigation(_overlay, KeyboardNavigationMode.Cycle); // Tab and Shift+Tab stay inside the open sheet, they never walk out into the window underneath
        _overlay.Children.Add(backdrop);
        _overlay.Children.Add(_sheet);

        // ── toast ──
        _toastText = T("", 12.5, Text, FontWeight.Medium);
        _toast = new Border
        {
            IsVisible = false, IsHitTestVisible = false, Background = Surface2, BorderBrush = Edge2, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 9), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 112), MaxWidth = 480, Child = _toastText,
        };

        var root = new Grid();
        root.Children.Add(layout);
        root.Children.Add(_overlay);
        root.Children.Add(_toast);
        Content = new LayoutTransformControl { LayoutTransform = _zoom, Child = root };
        Opened += (_, _) => Loc.Walk(this); // the window also gets its text from UiKit.T, this catches the rest

        // drag & drop files
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DropEvent, (_, e) => SafeAsync(() => DropFiles(e)));
        AddHandler(DragDrop.DragOverEvent, (_, e) => { e.DragEffects = ModalNav.DropEffects(e.Data.Contains(DataFormats.Files)); e.Handled = true; }); // without it the cursor shows "not allowed" over the window

        AddHandler(KeyDownEvent, (_, e) => Safe(() => OnCheckpointKey(e)), RoutingStrategies.Tunnel); // P-16: Alt+Up / Alt+Down, also while the message box has the keyboard
        KeyDown += OnWindowKey;
        _middleScroll = MiddleScroll.Attach(this); // listens while events tunnel down the window, so it reaches every scroller in it
        SizeChanged += (_, _) => Safe(() => { FitSheet(); FitLivePane(); FitPreviewPane(); });

        _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        _tick.Tick += (_, _) => Safe(() =>
        {
            if (!_live.IsVisible)
            {
                if (_dot.Opacity < 1.0) { _dot.Opacity = 1.0; _sideDot.Opacity = 1.0; }
                return;
            }
            _pulseStep++;
            var pulse = 0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(_pulseStep * 0.45));
            _dot.Opacity = pulse;
            _sideDot.Opacity = pulse;
            _liveSpin.Text = Spinner[_spin = (_spin + 1) % Spinner.Length];
            var secs = Math.Max(0, (Js.Now() - _workStarted) / 1000);
            _liveText.Text = (_liveAction.Length > 0 ? _liveAction : Loc.T("working")) + UiText.Elapsed(secs);
        });
        _tick.Start();

        _cpFlashTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _cpFlashTimer.Tick += (_, _) => Safe(EndCheckpointFlash);

        _scrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _scrollTimer.Tick += (_, _) => Safe(() =>
        {
            _scrollTimer.Stop();
            if (!_scrollPending) return;
            _scrollPending = false;
            if (IsNearFeedBottom()) PostFeedScrollToEnd();
        });

        // P-51: smooth ease-out scroll to bottom when clicking JumpBottomBtn
        _jumpScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _jumpScrollTimer.Tick += (_, _) => Safe(() =>
        {
            const int totalSteps = 8;
            _jumpStep++;
            var targetY = Math.Max(0, _feedScroll.Extent.Height - _feedScroll.Viewport.Height);
            if (_jumpStep >= totalSteps || Math.Abs(targetY - _jumpFromY) < 4)
            {
                _jumpScrollTimer.Stop();
                _feedScroll.Offset = new Vector(_feedScroll.Offset.X, targetY);
                _feedScroll.ScrollToEnd();
                SyncJumpBottom();
                return;
            }
            var t = (double)_jumpStep / totalSteps;
            var ease = 1.0 - Math.Pow(1.0 - t, 3);
            _feedScroll.Offset = new Vector(_feedScroll.Offset.X, _jumpFromY + (targetY - _jumpFromY) * ease);
        });

        _app.OnUiEvent += OnEvent;
        _app.OnUiHistory += OnHistory;
        _app.OnUiState += OnState;
        _app.OnFocusWindow += OnFocus;
        Opened += (_, _) => Safe(DarkTitleBar);
        Closed += (_, _) =>
        {
            _tick.Stop();
            _scrollTimer.Stop();
            _skillTimer.Stop();
            _acTimer.Stop();
            _cpFlashTimer.Stop();
            _jumpScrollTimer.Stop();
            _middleScroll.Dispose();
            foreach (var c in _commands.Values) c.Stop();
            foreach (var p in _panes.ToList()) p.Stop();
            try { _liveWin?.Close(); } catch { }
            try { _previewPane.Dispose(); } catch { }
            _app.OnUiEvent -= OnEvent; _app.OnUiHistory -= OnHistory; _app.OnUiState -= OnState; _app.OnFocusWindow -= OnFocus;
        };

        SafeAsync(async () =>
        {
            var (snap, hist, fs, cfg) = await Core.Get(() => (_app.Snapshot(), _app.history.Select(e => (JsonObject)e.DeepClone()).ToList(), Js.NumOr(_app.ReadConfig()["desktopFontSize"], 14), _app.ReadConfig()));
            _fontSize = fs;
            if (cfg["desktopLiveWidth"] is not null) _liveWidth = Math.Clamp(Js.NumOr(cfg["desktopLiveWidth"], 460), 300, 1200);
            if (cfg["desktopPreviewWidth"] is not null) _previewWidth = Math.Clamp(Js.NumOr(cfg["desktopPreviewWidth"], 460), 300, 1200);
            _liveAuto = cfg["desktopLiveAuto"] is not null && Js.Truthy(cfg["desktopLiveAuto"]);
            foreach (var p in _panes) p.SetAutoOpen(_liveAuto);
            SetLive(cfg["desktopLivePane"] is not null && Js.Truthy(cfg["desktopLivePane"]), false);
            ApplyState(snap);
            Replay(hist);
            FocusInput();
        });
    }

    // ───────────── core → UI ─────────────
    void OnEvent(JsonObject ev) => UiKit.Ui(() => Append(ev, true));
    void OnHistory(List<JsonObject> list) => UiKit.Ui(() => Replay(list));
    void OnState(JsonObject s) => UiKit.Ui(() => ApplyState(s));
    void OnFocus() => UiKit.Ui(() => { if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); Topmost = true; Topmost = false; });

    void Replay(List<JsonObject> list)
    {
        foreach (var c in _commands.Values) c.Stop();
        _feed.Children.Clear(); _items.Clear(); _commands.Clear(); _thoughts.Clear();
        _checkpoints.Clear(); EndCheckpointFlash(); ClearStreamBubble(); _unreadBelow = 0; _jumpScrollTimer.Stop(); // P-16/P-25/P-51
        foreach (var ev in list.Skip(Math.Max(0, list.Count - REPLAY_MAX))) Append(ev, false, true);
        _liveRecent.Clear();
        _liveRecent.AddRange(list.Skip(Math.Max(0, list.Count - LIVE_MAX)));
        foreach (var p in _panes) p.Load(_liveRecent);
        UpdateWelcome();
        _checkpoints.Select(_checkpoints.Count - 1); // the chat opens at its end; the first scroll event corrects this to the message the view is really at
        UpdateCheckpointNav();
        ScrollToEnd(true);
    }

    internal void Append(JsonObject ev, bool live, bool replay = false)
    {
        var type = Js.Str(ev["type"]);
        if (!replay)
        {
            _liveRecent.Add(ev);
            if (_liveRecent.Count > LIVE_MAX) _liveRecent.RemoveAt(0);
            foreach (var p in _panes) { try { p.Push(ev); } catch (Exception e) { CrashLog.Write("live:" + type, e); } }
            TrackAction(ev);
        }
        if (type == "system" || type == "error")
        {
            _log.Add(ev);
            if (_log.Count > 500) _log.RemoveAt(0);
            if (live) TrackTunnel(Js.Str(ev["text"]));
        }
        if (type == "thought") { _thoughts.Add(ev); if (_thoughts.Count > 200) _thoughts.RemoveAt(0); }
        if (type == "output")
        {
            if (_commands.TryGetValue((int)Js.NumOr(ev["cid"], 0), out var c)) { c.Append(Js.Str(ev["chunk"])); if (live) ScrollToEnd(false); }
            return;
        }
        if (type == "command_end")
        {
            if (_commands.TryGetValue((int)Js.NumOr(ev["cid"], 0), out var c)) c.Finish((int)Js.NumOr(ev["exit"], 0), Js.Str(ev["secs"], "0"), Js.Truthy(ev["killed"]));
            return;
        }
        if (type == "agent_stream") { if (!replay) ApplyAgentStream(ev); return; }
        NotificationSounds.TryPlay(NotificationSounds.CueForEvent(type, live, replay, _soundEnabled));
        if (type == "agent") ClearStreamBubble();
        if (type == "approval" || type == "connect") return;
        if (type == "preview" && !replay) Safe(() => OpenPreviewPath(Js.Str(ev["path"])));

        Control ctrl; CommandCard cmd;
        try { (ctrl, cmd) = Feed.Build(ev, _cb); }
        catch (Exception e) { CrashLog.Write("feed:" + type, e); return; }
        if (ctrl == null) return;
        if (cmd != null) _commands[(int)Js.NumOr(ev["cid"], 0)] = cmd;
        var isThought = type == "thought";
        if (isThought) ctrl.IsVisible = _showThoughts;
        var wasNear = IsNearFeedBottom();
        _feed.Children.Add(ctrl);
        _items.Add((ctrl, Feed.SearchText(ev), isThought));
        if (!replay && !wasNear && !isThought)
        {
            _unreadBelow++;
            SyncJumpBottom();
        }
        var cp = Feed.UserCheckpoint(ev); // P-16: a message of the user is a checkpoint of the chat
        if (cp != null) _checkpoints.Add(cp.Value.text, cp.Value.at, ctrl);
        if (_items.Count > REPLAY_MAX * 2) { var oldest = _items[0].Item1; _feed.Children.RemoveAt(0); _items.RemoveAt(0); _checkpoints.Remove(oldest); }
        if (!replay)
        {
            UpdateWelcome();
            if (_searchBox.IsVisible) ApplySearch();
            if (cp != null) _checkpoints.Select(_checkpoints.Count - 1); // the view is about to jump to the end, where the new message is
            UpdateCheckpointNav();
            ScrollToEnd(type == "user");
        }
    }

    void TrackTunnel(string text)
    {
        // notices are no longer in the chat, so tunnel problems of every provider show in the banner
        var t = text.ToLowerInvariant();
        string[] bad = { "ngrok error", "could not download", "not found", "did not come back", "tailscale asks", "tailscale:", "tailscale setup", "sign in to tailscale", "cloudflare did not", "cloudflare could not", "tunnel error", "needs its public address" };
        string[] okStart = { "starting the ", "starting an ", "tailscale is ready" };
        if (okStart.Any(t.StartsWith)) _tunnelError = null;
        else if (bad.Any(t.Contains) && !t.StartsWith("tunnel for mcp")) _tunnelError = text;
        RenderBanner();
    }

    void UpdateWelcome()
    {
        var any = _feed.Children.Count > 0;
        _welcome.IsVisible = !any;
        _feedScroll.IsVisible = any;
    }

    bool IsNearFeedBottom() => _feedScroll.Offset.Y >= _feedScroll.Extent.Height - _feedScroll.Viewport.Height - 120;

    internal void SyncJumpBottom()
    {
        var maxY = Math.Max(0, _feedScroll.Extent.Height - _feedScroll.Viewport.Height);
        var dist = maxY - _feedScroll.Offset.Y;
        if (dist < 120) _unreadBelow = 0;
        var show = _feedScroll.IsVisible && _feedScroll.Viewport.Height > 0 && dist >= Math.Max(220, _feedScroll.Viewport.Height * 0.85);
        _jumpBottomBtn.IsVisible = show;
        _jumpBottomBadge.IsVisible = show && _unreadBelow > 0;
        _jumpBottomCount.Text = _unreadBelow > 99 ? "99+" : _unreadBelow.ToString();
    }

    void JumpToBottomSmooth()
    {
        _unreadBelow = 0;
        _jumpBottomBadge.IsVisible = false;
        _jumpBottomBtn.IsVisible = false;
        _jumpFromY = _feedScroll.Offset.Y;
        _jumpToY = Math.Max(0, _feedScroll.Extent.Height - _feedScroll.Viewport.Height);
        _jumpStep = 0;
        if (Math.Abs(_jumpToY - _jumpFromY) < 4) { _feedScroll.ScrollToEnd(); SyncJumpBottom(); return; }
        _jumpScrollTimer.Start();
    }

    void PostFeedScrollToEnd()
    {
        if (_scrollPosted) return;
        _scrollPosted = true;
        Dispatcher.UIThread.Post(() => { _scrollPosted = false; _feedScroll.ScrollToEnd(); }, DispatcherPriority.Background);
    }

    void ScrollToEnd(bool force)
    {
        if (force)
        {
            _scrollTimer.Stop();
            _scrollPending = false;
            PostFeedScrollToEnd();
            return;
        }
        if (!IsNearFeedBottom()) return;
        _scrollPending = true;
        if (!_scrollTimer.IsEnabled) _scrollTimer.Start();
    }

    // ------------- P-16: user-message checkpoints -------------

    /// <summary>Where the top of this message is, counted from the top of the whole chat; NaN when it has no place on screen (hidden by the search, or gone).</summary>
    double CheckpointTop(Control ctrl)
    {
        if (!ctrl.IsVisible || ctrl.Parent == null) return double.NaN;
        return ctrl.TranslatePoint(new Point(0, 0), _feedScroll) is { } p ? p.Y + _feedScroll.Offset.Y : double.NaN;
    }

    /// <summary>Scrolling (and streaming text growing the chat) is frequent, so "which message is the view at" is asked once per idle moment, not once per event.</summary>
    void QueueCheckpointSync()
    {
        if (_cpPosted || _checkpoints.Count == 0) return;
        _cpPosted = true;
        Dispatcher.UIThread.Post(() => { _cpPosted = false; Safe(SyncCheckpoints); }, DispatcherPriority.Background);
    }

    void SyncCheckpoints()
    {
        var n = _checkpoints.Count;
        if (n == 0) { UpdateCheckpointNav(); return; }
        var tops = new double[n];
        for (var i = 0; i < n; i++) tops[i] = CheckpointTop(_checkpoints.Items[i].Tag);
        if (_checkpoints.Sync(tops, _feedScroll.Offset.Y)) UpdateCheckpointNav();
        else RenderCheckpointRail(); // the chat grew or moved: the marks follow it
    }

    /// <summary>The pill shows only when the chat has a message of the user; Prev / Next are dimmed at the ends.</summary>
    void UpdateCheckpointNav()
    {
        var n = _checkpoints.Count;
        var cur = _checkpoints.Current;
        _cpNav.IsVisible = n > 0;
        _composerRail.IsVisible = n > 0;
        _bannerRail.IsVisible = n > 0;
        _cpLabel.Text = CheckpointMath.Label(cur, n);
        _cpPrev.IsEnabled = CheckpointMath.CanPrev(cur, n);
        _cpNext.IsEnabled = CheckpointMath.CanNext(cur, n);
        _cpPrev.Opacity = _cpPrev.IsEnabled ? 1 : 0.35;
        _cpNext.Opacity = _cpNext.IsEnabled ? 1 : 0.35;
        RenderCheckpointRail();
    }

    /// <summary>
    /// P-52: one mark per user message in the column, placed where the message is in the whole chat (like marks on a scroll bar),
    /// the current one longer and in the accent colour. Hovering shows what was written, a click jumps there.
    /// </summary>
    internal void RenderCheckpointRail()
    {
        _cpRail.Children.Clear();
        var n = _checkpoints.Count;
        var h = _cpRail.Bounds.Height;
        var extent = _feedScroll.Extent.Height;
        if (n == 0 || h <= 0 || extent <= 0) return;
        for (var i = 0; i < n; i++)
        {
            var at = i;
            var cp = _checkpoints.Items[i];
            var top = CheckpointTop(cp.Tag);
            if (double.IsNaN(top)) continue;
            var cur = i == _checkpoints.Current;
            var mark = new Border
            {
                Name = "CheckpointMark", Tag = at, Width = cur ? 14 : 9, Height = 4, CornerRadius = new CornerRadius(2),
                Background = cur ? Accent : Text3, Opacity = cur ? 1 : 0.7, Cursor = new Cursor(StandardCursorType.Hand),
            };
            ToolTip.SetTip(mark, (cp.Preview.Length > 0 ? cp.Preview : Loc.T("(attachment)")) + "  ·  " + KeylessHarness.App.Hhmm(cp.At)); // what the user wrote is data: not translated
            mark.PointerPressed += (_, e) => { if (e.GetCurrentPoint(mark).Properties.IsLeftButtonPressed) { e.Handled = true; Safe(() => JumpToCheckpoint(at)); } };
            Canvas.SetTop(mark, Math.Clamp(top / extent * (h - 4), 0, h - 4));
            Canvas.SetLeft(mark, cur ? 0 : 2.5);
            _cpRail.Children.Add(mark);
        }
    }

    /// <summary>Alt+Up / Alt+Down: the previous / next message of the user. It tunnels down the window, so it works while the message box has the keyboard (the box would use the keys to move its caret).</summary>
    void OnCheckpointKey(KeyEventArgs e)
    {
        if (e.Key != Key.Up && e.Key != Key.Down) return;
        if ((e.KeyModifiers & (KeyModifiers.Alt | KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) != KeyModifiers.Alt) return;
        if (_panel != null || _checkpoints.Count == 0) return; // under an open sheet the keys are not for the chat behind it
        e.Handled = true;
        StepCheckpoint(e.Key == Key.Up ? -1 : 1);
    }

    void StepCheckpoint(int delta)
    {
        var n = _checkpoints.Count;
        var cur = _checkpoints.Current;
        if (delta < 0 ? !CheckpointMath.CanPrev(cur, n) : !CheckpointMath.CanNext(cur, n)) return;
        var to = CheckpointMath.Step(cur, delta, n, k => !double.IsNaN(CheckpointTop(_checkpoints.Items[k].Tag)));
        if (to != cur) JumpToCheckpoint(to);
    }

    /// <summary>Scrolls so that the user message <paramref name="i"/> is at the top of the view, and lights it up for a moment.</summary>
    void JumpToCheckpoint(int i)
    {
        if (i < 0 || i >= _checkpoints.Count) return;
        var target = _checkpoints.Items[i].Tag;
        var y = CheckpointTop(target);
        if (double.IsNaN(y)) return;
        var max = Math.Max(0, _feedScroll.Extent.Height - _feedScroll.Viewport.Height);
        _scrollTimer.Stop(); _scrollPending = false; // the reader left the end of the chat: do not pull the view back down
        _feedScroll.Offset = new Vector(_feedScroll.Offset.X, Math.Clamp(y - CheckpointGap, 0, max));
        _checkpoints.Jump(i, _feedScroll.Offset.Y);
        UpdateCheckpointNav();
        FlashCheckpoint(target);
    }

    void FlashCheckpoint(Control target)
    {
        EndCheckpointFlash();
        var box = target as Border ?? target.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "UserBubble");
        if (box == null) return;
        _cpFlash = box; _cpFlashBrush = box.Background;
        box.Background = AccentBg;
        _cpFlashTimer.Start();
    }

    void EndCheckpointFlash()
    {
        _cpFlashTimer.Stop();
        if (_cpFlash == null) return;
        _cpFlash.Background = _cpFlashBrush;
        _cpFlash = null; _cpFlashBrush = null;
    }

    /// <summary>The list of all user messages: "#N", what was written, when. A click jumps to that message.</summary>
    void ShowCheckpointList()
    {
        if (_checkpoints.Count == 0) return;
        Flyout fly = null;
        Control here = null;
        var list = new StackPanel { Width = 360, Spacing = 1 };
        var head = T("User message checkpoints", 11.5, Text3, FontWeight.Medium);
        head.Margin = new Thickness(8, 2, 8, 6);
        list.Children.Add(head);
        for (var i = 0; i < _checkpoints.Count; i++)
        {
            var at = i;
            var row = CheckpointRow(at, _checkpoints.Items[at], at == _checkpoints.Current, () => { fly?.Hide(); JumpToCheckpoint(at); });
            if (at == _checkpoints.Current) here = row;
            list.Children.Add(row);
        }
        fly = new Flyout { Content = new ScrollViewer { MaxHeight = Math.Max(120, Bounds.Height / _uiScale - 180), Content = list }, Placement = PlacementMode.RightEdgeAlignedTop }; // P-52: the list opens next to the column
        fly.Opened += (_, _) => here?.BringIntoView();
        fly.ShowAt(_cpNav);
    }

    static Border CheckpointRow(int index, CheckpointList<Control>.Entry cp, bool current, Action go)
    {
        var num = Raw("#" + (index + 1), 11, Text3);
        num.FontFamily = Mono;
        num.MinWidth = 30;
        var text = cp.Preview.Length > 0 ? Raw(cp.Preview, 12.5, Text) : T("(attachment)", 12.5, Text3); // what the user wrote is data: it never goes through Loc
        var when = Raw(KeylessHarness.App.Hhmm(cp.At), 11, Text3);
        when.FontFamily = Mono;
        IBrush rest = current ? AccentBg : Brushes.Transparent;
        var row = new Border { Background = rest, CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 6), Cursor = new Cursor(StandardCursorType.Hand), Child = FlexRow(text, num, text, when) };
        row.PointerEntered += (_, _) => row.Background = Surface2;
        row.PointerExited += (_, _) => row.Background = rest;
        row.PointerPressed += (_, e) => { if (e.GetCurrentPoint(row).Properties.IsLeftButtonPressed) { e.Handled = true; Safe(go); } };
        return row;
    }

    void SetScale(double scale, bool persist)
    {
        var s = Math.Round(Math.Clamp(scale, 0.75, 1.50), 2);
        if (Math.Abs(s - _uiScale) > 0.001)
        {
            _uiScale = s;
            _zoom.ScaleX = s;
            _zoom.ScaleY = s;
            FitSheet();
            FitLivePane();
        }
        if (persist)
        {
            CoreDo(() => _app.ApplySettings(new JsonObject { ["uiScale"] = s }, true));
            Toast($"{Loc.T("Scale")} {(int)Math.Round(s * 100)}%");
        }
    }

    void ApplyState(JsonObject s)
    {
        _state = s;
        var stSettings = s["settings"] as JsonObject;
        var tp = Js.Str(stSettings?["themePreset"], "keyless");
        var usa = Js.Truthy(stSettings?["useSystemAccent"]);
        var sa = Js.Str(s["systemAccent"], "");
        var css = Js.Str(s["customCss"], "");
        var tk = $"{tp}\n{usa}\n{sa}\n{css}";
        if (tk != _appliedThemeKey)
        {
            _appliedThemeKey = tk;
            UiKit.ApplyTheme(tp, css, usa, sa);
            DarkTitleBar();
        }
        if (stSettings?["uiScale"] is not null) SetScale(Js.NumOr(stSettings["uiScale"], 1.0), false);
        var approvals = s["approvals"] as JsonArray ?? new JsonArray();
        var oauthApprovals = s["oauthApprovals"] as JsonArray ?? new JsonArray();
        var uiApprovals = new JsonArray();
        foreach (var a in approvals) uiApprovals.Add(a?.DeepClone());
        foreach (var a in oauthApprovals)
        {
            var id = Js.Str(Js.Get(a, "id"));
            uiApprovals.Add(new JsonObject { ["aid"] = "oauth:" + id, ["oauthId"] = id, ["oauth"] = true, ["agent"] = Js.Get(a, "agent")?.DeepClone(), ["agents"] = Js.Get(a, "agents")?.DeepClone(), ["title"] = Js.Get(a, "title")?.DeepClone(), ["details"] = Js.Get(a, "details")?.DeepClone() });
        }
        var st = approvals.Count + oauthApprovals.Count > 0 ? "approval" : Js.Str(s["agentState"], "offline");
        var (label, color) = st switch
        {
            "listening" => ("listening", Green),
            "working" => ("working", Accent),
            "approval" => ("needs your confirmation", Amber),
            _ => ("not connected", Text3),
        };
        _dot.Fill = color; _sideDot.Fill = color;
        _status.Text = Loc.T(label); _sideStatus.Text = Loc.T(label);
        // Status shown in topbar statusPill and sidebar agent block
        ApplyTeam(s["team"] as JsonObject);
        foreach (var p in _panes) { p.SetAgentState(label, color); p.SetApprovals(approvals); p.SetTeam(s["team"] as JsonObject); }

        var activeProj = s["activeProject"] as JsonObject;
        var pName = activeProj != null ? Js.Str(activeProj["name"]) : Loc.T("No Project");
        _projName.Text = pName;
        var cmVal = Js.Str(activeProj?["codeMode"], Js.Str(stSettings?["codeMode"], "off"));
        _cmLabel.Text = UiText.CodeModeBadge(cmVal);
        _wProj.Text = pName;
        _wRoot.Text = Js.Str(s["root"], "—");
        _wCm.Text = UiText.CodeModeValue(cmVal);
        var instrObj = s["instructions"] as JsonObject;
        var hasG = Js.Truthy(instrObj?["hasGlobal"]);
        var hasP = Js.Truthy(instrObj?["hasProject"]);
        var rulesN = (int)Js.NumOr(instrObj?["rulesCount"], 0);
        _wInstr.Text = (hasG || hasP || rulesN > 0)
            ? string.Join(" + ", new[] { hasG ? Loc.T("global") : null, hasP ? Loc.T("project") : null, rulesN > 0 ? Loc.F("{0} rules", rulesN) : null }.Where(x => x != null))
            : Loc.T("default");
        var wfArr = s["workflows"] as JsonArray;
        _wWf.Text = (wfArr?.Count ?? 0).ToString();
        SetChatFilter(_chatAll, false);

        var chats = s["chats"] as JsonArray;
        var chatId = Js.Str(s["chat"]);
        var cur = chats?.FirstOrDefault(c => Js.Str(Js.Get(c, "id")) == chatId);
        _title.Text = Js.Str(Js.Get(cur, "title"), Loc.T("New chat"));
        RenderChats(chats, chatId);

        if (s["settings"] is JsonObject sset && sset.ContainsKey("systemInChat")) Feed.ShowSystem = Js.Truthy(sset["systemInChat"]);
        if (stSettings != null && stSettings.ContainsKey("soundNotifications")) _soundEnabled = Js.Truthy(stSettings["soundNotifications"]);
        if (s["settings"] is JsonObject set && set.ContainsKey("showThoughts"))
        {
            var v = Js.Truthy(set["showThoughts"]);
            if (v != _showThoughts) { _showThoughts = v; ApplySearch(); }
        }

        if (st == "working") { if (!_live.IsVisible) { _workStarted = Js.Now(); _live.IsVisible = true; } }
        else _live.IsVisible = false;
        _liveStop.Content = Loc.T(Js.Truthy(s["stopping"]) ? "Stopping…" : "Stop");

        var q = (int)Js.NumOr(s["queue"], 0);
        _queue.Text = q > 0 ? Loc.F("{0} waiting", q) : "";
        var root = Js.Str(s["root"]);
        _folder.Text = activeProj != null ? Js.Str(activeProj["name"]) : Loc.T("No Project");
        ToolTip.SetTip(_folder, root);
        _mode.Text = Loc.T(Js.Truthy(s["fullAccess"]) ? "Full access" : Js.Str(s["mode"]) == "auto" ? "No confirmations" : "Asks before changes");

        if (Js.Truthy(s["tunnel"])) _tunnelError = null;
        SyncContextStatus(s["context"] as JsonObject);
        SyncHostedPills(s["hostedAgents"] as JsonArray);
        SyncUpdateStatus(s["update"] as JsonObject);
        if (uiApprovals.Count > _lastApprovalCount) NotificationSounds.TryPlay(NotificationSounds.CueForEvent("approval", live: true, replay: false, enabled: _soundEnabled));
        _lastApprovalCount = uiApprovals.Count;
        SyncApprovals(uiApprovals);
        SyncQuestions(s["questions"] as JsonArray ?? new JsonArray());
        var hudTxt = HostedPanelHelpers.FormatTelemetryHud(s["telemetry"] as JsonObject);
        _hudLabel.Text = hudTxt;
        _hudPill.IsVisible = hudTxt.Length > 0;
        RenderBanner();
        Title = uiApprovals.Count > 0 ? Loc.T("Confirmation needed — Keyless Harness") : Loc.T("Keyless Harness");

        if (!_welcomeAsked && st == "offline" && Js.Str(s["bearer"]).Length > 0)
        {
            _welcomeAsked = true;
            SafeAsync(async () =>
            {
                var shown = await Core.Get(() => Js.Truthy(_app.ReadConfig()["desktopWelcomeShown"]));
                if (shown) return;
                if (_panel == null) ShowWelcomeModal();
            });
        }
    }

    void ClearStreamBubble()
    {
        if (_streamCard != null) { _feed.Children.Remove(_streamCard); _streamCard = null; _streamHead = null; _streamThink = null; _streamBody = null; }
    }

    void ApplyAgentStream(JsonObject ev)
    {
        if (Js.Truthy(ev["done"])) { ClearStreamBubble(); return; }
        var ag = Js.Str(ev["agent"], "Agent");
        var phase = HostedPanelHelpers.FormatPhase(Js.Str(ev["phase"]), Js.Str(ev["tool"]), "streaming");
        var txt = Js.Str(ev["text"]);
        var th = Js.Str(ev["thinking"]);
        if (_streamCard == null)
        {
            _streamHead = Raw("", 11.5, Accent, FontWeight.SemiBold); _streamHead.FontFamily = Mono;
            _streamThink = Raw("", 12, Text3, wrap: true);
            _streamBody = Raw("", _fontSize, Text, wrap: true);
            var sp = new StackPanel { Spacing = 4, Children = { _streamHead, _streamThink, _streamBody } };
            _streamCard = Card(sp, Surface, AccentLine, 12, 9);
            _streamCard.Margin = new Thickness(0, 4, 0, 4);
            _feed.Children.Add(_streamCard);
            UpdateWelcome();
        }
        _streamHead.Text = $"{ag} \u00b7 {phase}";
        _streamThink.Text = th;
        _streamThink.IsVisible = _showThoughts && th.Length > 0;
        _streamBody.Text = txt;
        _streamBody.IsVisible = txt.Length > 0;
        ScrollToEnd(false);
    }

    void SyncHostedPills(JsonArray hosted)
    {
        var items = (hosted ?? new JsonArray()).OfType<JsonObject>().ToList();
        var key = items.Count == 0 ? "" : string.Join("|", items.Select(h =>
        {
            var c = HostedPanelHelpers.FormatContext(h);
            var tel = HostedPanelHelpers.FormatTelemetry(h["telemetry"] as JsonObject);
            return $"{Js.Str(h["name"])}:{Js.Str(h["state"])}:{Js.Str(h["phase"])}:{Js.Str(h["currentTool"])}:{c?.Text ?? ""}:{tel}:{Js.Str(h["model"])}";
        }));
        if (key == _hostedPillsKey) return;
        _hostedPillsKey = key;
        _hostedPills.Children.Clear();
        _hostedPills.IsVisible = items.Count > 0;
        foreach (var h in items)
        {
            var name = Js.Str(h["name"]);
            var st = Js.Str(h["state"], "stopped");
            var phase = Js.Str(h["phase"]);
            var curTool = Js.Str(h["currentTool"]);
            var phaseLbl = HostedPanelHelpers.FormatPhase(phase, curTool, st);
            var activePhase = phase is "thinking" or "streaming" or "tool";
            var ctx = HostedPanelHelpers.FormatContext(h);
            var tel = HostedPanelHelpers.FormatTelemetry(h["telemetry"] as JsonObject);
            var dotFill = st == "error" ? Red : activePhase ? Accent : st is "listening" or "idle" ? Green : Text3;
            var fg = ctx?.Level == "hot" ? Red : ctx?.Level == "warn" ? Amber : activePhase ? Accent : Text2;
            var text = activePhase
                ? $"{name} \u00b7 {phaseLbl}"
                : ctx != null ? $"{name} \u00b7 {ctx.Value.Text}" : $"{name} \u00b7 {phaseLbl}";
            var lbl = Raw(text, 11.5, fg);
            lbl.FontFamily = Mono;
            var pill = new Border
            {
                Background = Surface,
                BorderBrush = ctx?.Level == "hot" ? RedLine : ctx?.Level == "warn" ? AmberLine : activePhase ? AccentLine : Edge,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(RadiusPill),
                Padding = new Thickness(8, 3),
                Cursor = new Cursor(StandardCursorType.Hand),
                Child = Row(new Ellipse { Width = 6, Height = 6, Fill = dotFill }, lbl),
            };
            var usage = HostedPanelHelpers.FormatUsage(h["usage"] as JsonObject);
            var mod = Js.Str(h["model"]);
            ToolTip.SetTip(pill, string.Join("\n", new[] { mod, phaseLbl, tel, usage }.Where(x => !string.IsNullOrEmpty(x))));
            pill.PointerPressed += (_, e) => { if (e.GetCurrentPoint(pill).Properties.IsLeftButtonPressed) Safe(ShowHostedAgents); };
            _hostedPills.Children.Add(pill);
        }
    }

    void SyncContextStatus(JsonObject c)
    {
        if (c == null) { _topCtxPill.IsVisible = false; return; }
        var tok = (int)Js.NumOr(c["approxTokens"], 0);
        var pct = (int)Js.NumOr(c["pct"], 0);
        var msgs = (int)Js.NumOr(c["messages"], 0);
        var maxMsgs = (int)Js.NumOr(c["maxMessages"], 40);
        var msgChars = (int)Js.NumOr(c["messageChars"], 0);
        var mem = (int)Js.NumOr(c["memoryEntries"], 0);
        var maxMem = (int)Js.NumOr(c["maxMemoryEntries"], 60);
        var memChars = (int)Js.NumOr(c["memoryChars"], 0);
        var memOn = Js.Truthy(c["memoryEnabled"]);
        var tokStr = tok >= 1000 ? $"{tok / 1000.0:0.0}k" : tok.ToString();
        var tip = Loc.F("Context: ~{0} tokens ({1}%)", tokStr, pct)
            + "\n" + Loc.F("Messages: {0}/{1} ({2} chars)", msgs, maxMsgs, msgChars)
            + "\n" + (memOn ? Loc.F("Memory: {0}/{1} ({2} chars)", mem, maxMem, memChars) : Loc.T("Memory disabled"));
        if (c["breakdown"] is JsonObject bd)
            tip += "\n" + Loc.F("Prompt & tools ({0}): ~{1} + ~{2} tok (total ~{3})", (int)Js.NumOr(bd["toolsCount"], 0), (int)Js.NumOr(bd["promptTokens"], 0), (int)Js.NumOr(bd["toolsTokens"], 0), (int)Js.NumOr(c["totalTokens"], tok));
        _topCtxText.Text = $"~{tokStr} tok \u00b7 {pct}%";
        _topCtxText.Foreground = pct >= 90 ? Red : pct >= 70 ? Amber : Text2;
        _topCtxDot.Fill = pct >= 90 ? Red : pct >= 70 ? Amber : Accent;
        ToolTip.SetTip(_topCtxPill, tip);
        _topCtxPill.IsVisible = true;
    }

    void SyncUpdateStatus(JsonObject u)
    {
        if (u == null) { _stUpdate.IsVisible = false; return; }
        var st = Js.Str(u["state"]);
        var latest = Js.Str(u["latest"]);
        var pct = (int)Js.NumOr(u["progress"], 0);
        if (st == "downloading")
        {
            _stUpdateText.Text = Loc.F("Updating v{0} ({1}%)", latest, pct);
            _stUpdate.IsVisible = true;
        }
        else if (st == "installing")
        {
            _stUpdateText.Text = Loc.F("Installing v{0}...", latest);
            _stUpdate.IsVisible = true;
        }
        else if (Js.Truthy(u["hasUpdate"]) && latest.Length > 0)
        {
            _stUpdateText.Text = Loc.F("Update v{0}", latest);
            _stUpdate.IsVisible = true;
        }
        else _stUpdate.IsVisible = false;
    }

    // ───────────── banner ─────────────
    void RenderBanner()
    {
        var tunnel = Js.Truthy(_state["tunnel"]);
        var hasTok = Js.Truthy(_state["hasNgrokToken"]);
        var prov = Js.Str(_state["tunnelProvider"], "ngrok");
        var online = Js.Str(_state["agentState"], "offline") != "offline";
        var u = _state["update"] as JsonObject;
        var uState = Js.Str(u?["state"]);
        var uLatest = Js.Str(u?["latest"]);
        var uCanInstall = Js.Truthy(u?["canInstall"]);
        var showUpdate = u != null && ((uState == "available" && uLatest.Length > 0 && uLatest != _dismissedUpdateVer) || uState is "downloading" or "installing");

        var asleep = Js.Truthy((_state["handoff"] as JsonObject)?["asleep"]);
        var key = online
            ? (showUpdate ? $"upd:{uState}:{uLatest}:{(int)Js.NumOr(u?["progress"], 0)}" : asleep ? "asleep" : "online")
            : _tunnelError != null ? "err:" + _tunnelError
            : tunnel ? (showUpdate ? $"upd:{uState}:{uLatest}:{(int)Js.NumOr(u?["progress"], 0)}" : "ready")
            : (prov == "ngrok" && !hasTok) ? "token" : "starting";
        if (key == _bannerKey) return;
        _bannerKey = key;
        if (key.StartsWith("upd:", StringComparison.Ordinal))
        {
            if (uState == "downloading")
            {
                var pct = (int)Js.NumOr(u?["progress"], 0);
                _banner.Content = Banner(Ic.Download, Accent, AccentBg, AccentLine, Loc.F("Downloading Keyless Harness v{0} ({1}%)...", uLatest, pct));
            }
            else if (uState == "installing")
            {
                _banner.Content = Banner(Ic.Download, Accent, AccentBg, AccentLine, Loc.F("Installing Keyless Harness v{0} and restarting...", uLatest));
            }
            else
            {
                var actions = new List<Control>();
                if (uCanInstall) actions.Add(Btn("Install & restart", () => SafeAsync(async () => { var (ok, err) = await Core.GetAsync(() => _app.InstallUpdateAsync()); if (!ok && !string.IsNullOrEmpty(err)) Toast(err); }), "primary"));
                actions.Add(Btn("Details", ShowSettings));
                actions.Add(Btn("Later", () => { _dismissedUpdateVer = uLatest; _bannerKey = ""; RenderBanner(); }));
                _banner.Content = Banner(Ic.Download, Accent, AccentBg, AccentLine, Loc.F("Keyless Harness v{0} is available (current: v{1}).", uLatest, KeylessHarness.App.Version), actions.ToArray());
            }
            return;
        }
        _banner.Content = key switch
        {
            "online" => null,
            "asleep" => Banner(Ic.Activity, Amber, AmberBg, AmberLine, "The connected agent looks asleep — messages or tasks are waiting. Reconnect or nudge it; the Handoff summary is ready.",
                Btn("Copy wake prompt", () => SafeAsync(async () => { await UiKit.Copy(this, "Reconnect to Keyless Harness MCP and continue listening (wait_for_user_message); check the Handoff packet."); Toast("Wake prompt copied"); }), "primary")),
            "ready" => Banner(Ic.Link, Text2, Surface, Edge, "This PC is reachable. Add it to your AI agent as a custom MCP server and tell the agent to connect.",
                Btn("Connection details", ShowConnect, "primary"), Btn("Copy agent prompt", () => SafeAsync(() => UiKit.Copy(this, KeylessHarness.App.AGENT_PROMPT)))),
            "token" => TokenBanner(),
            "starting" => Banner(Ic.Activity, Amber, AmberBg, AmberLine, prov == "ngrok" ? "Starting the ngrok tunnel\u2026" : "Starting the tunnel\u2026"),
            _ => Banner(Ic.Alert, Red, RedBg, RedLine, _tunnelError,
                Btn("Retry", () => { _tunnelError = null; _bannerKey = ""; CoreDo(_app.RestartTunnel); RenderBanner(); }), Btn("Settings", ShowSettings)),
        };
    }

    Control Banner(string icon, IBrush fg, IBrush bg, IBrush line, string text, params Control[] actions)
    {
        var d = new DockPanel();
        if (actions.Length > 0) { var r = Row(actions); r.Margin = new Thickness(12, 0, 0, 0); DockPanel.SetDock(r, Dock.Right); d.Children.Add(r); }
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("26,*") };
        g.Children.Add(Icon(icon, 16, fg));
        var tx = T(text, 12.5, fg == Text2 ? Text : fg, wrap: true);
        Grid.SetColumn(tx, 1);
        g.Children.Add(tx);
        d.Children.Add(g);
        return Card(d, bg, line, 12, 12);
    }

    Control TokenBanner()
    {
        var tb = Input("", "Paste your ngrok authtoken", true, true);
        async Task Save()
        {
            var tok = (tb.Text ?? "").Trim();
            if (tok.Length < 10) { Toast("That doesn't look like an ngrok authtoken"); return; }
            var (ok, err) = await Core.GetAsync(() => _app.UpdateSettingsFromUi(new JsonObject { ["ngrokToken"] = tok }, false));
            Toast(ok ? "Token saved — starting the tunnel" : err);
        }
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; SafeAsync(Save); } };
        var sp = new StackPanel { Spacing = 10 };
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("26,*") };
        g.Children.Add(Icon(Ic.Info, 16, Amber));
        var tx = T("Your agent can't reach this PC yet. It needs a free ngrok authtoken — get it at dashboard.ngrok.com → Your Authtoken and paste it here.", 12.5, Amber, wrap: true);
        Grid.SetColumn(tx, 1);
        g.Children.Add(tx);
        sp.Children.Add(g);
        var row = new DockPanel { Margin = new Thickness(26, 0, 0, 0) };
        var btns = Row(Btn("Save", () => SafeAsync(Save), "primary"), Btn("Get a token", () => KeylessHarness.App.OpenInSystemShell("https://dashboard.ngrok.com/get-started/your-authtoken")));
        btns.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(btns, Dock.Right);
        row.Children.Add(btns);
        row.Children.Add(tb);
        sp.Children.Add(row);
        return Card(sp, AmberBg, AmberLine, 12, 12);
    }

    Control BuildWelcome()
    {
        var sp = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 580, Margin = new Thickness(24) };
        var wsCard = new StackPanel { Spacing = 10 };
        var wsTop = new DockPanel();
        _wProj.MaxWidth = 180;
        var projBadge = new Border { Background = Surface, BorderBrush = Edge2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(RadiusPill), Padding = new Thickness(8, 3), Child = _wProj, Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(projBadge, Dock.Right);
        wsTop.Children.Add(projBadge);
        var brandTitle = new TextBlock { FontSize = 20, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        brandTitle.Inlines!.Add(new Avalonia.Controls.Documents.Run("Keyless ") { Foreground = Text });
        brandTitle.Inlines!.Add(new Avalonia.Controls.Documents.Run("Harness") { Foreground = Accent });
        wsTop.Children.Add(FlexRow(brandTitle, AppIcon(28), brandTitle));
        wsCard.Children.Add(wsTop);
        wsCard.Children.Add(_wRoot);

        static Border MetaTag(string label, TextBlock val) => new()
        {
            Background = Surface,
            BorderBrush = Edge2,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(RadiusPill),
            Padding = new Thickness(8, 3),
            Margin = new Thickness(0, 0, 6, 4),
            Child = Row(T(label, 11.5, Text3), val),
        };
        var metaWrap = new WrapPanel { Orientation = Orientation.Horizontal };
        metaWrap.Children.Add(MetaTag("Code Mode:", _wCm));
        metaWrap.Children.Add(MetaTag("Instructions:", _wInstr));
        metaWrap.Children.Add(MetaTag("Workflows:", _wWf));
        wsCard.Children.Add(metaWrap);

        var btns = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var b in new[]
        {
            Btn("Projects", () => OpenPanel(Panels.Projects(_app, this)), null, Ic.Folder),
            Btn("Instructions", () => OpenPanel(Panels.Instructions(_app, this)), null, Ic.FileText),
            Btn("Settings", ShowSettings, null, Ic.Gear),
            Btn("Connect an agent", ShowConnect, "primary", Ic.Link),
        })
        {
            b.Margin = new Thickness(0, 2, 8, 4);
            btns.Children.Add(b);
        }
        wsCard.Children.Add(btns);
        var fresh = Card(wsCard, Code, Edge, 16, RadiusCard);
        fresh.Name = "FreshCard";
        sp.Children.Add(fresh);
        return new ScrollViewer
        {
            Content = sp,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
    }

    // ───────────── projects, chat filter, autocomplete & approvals ─────────────
    void SetChatFilter(bool all, bool rerender = true)
    {
        _chatAll = all;
        _chatProjBtn.Background = !all ? Surface2 : Brushes.Transparent;
        _chatProjBtn.Foreground = !all ? Text : Text3;
        _chatAllBtn.Background = all ? Surface2 : Brushes.Transparent;
        _chatAllBtn.Foreground = all ? Text : Text3;
        if (rerender) RenderChats(_state["chats"] as JsonArray, Js.Str(_state["chat"]));
    }

    void ProjectMenu(Control anchor)
    {
        var sp = new StackPanel { Width = 280 };
        var fly = new Flyout { Content = sp, Placement = PlacementMode.RightEdgeAlignedTop };
        var cur = Js.Str(_state["activeProjectId"]);
        void AddProj(string label, string id)
        {
            var on = (id ?? "") == cur;
            var b = new Button
            {
                Content = Row(Icon(Ic.Folder, 13, on ? Accent : Text3), Raw(label, 12.5, on ? Text : Text2, on ? FontWeight.SemiBold : FontWeight.Normal)),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6),
            };
            b.Classes.Add("nav");
            if (on) b.Classes.Add("active");
            b.Click += (_, _) => SafeAsync(async () =>
            {
                fly.Hide();
                var r = await Core.Get(() => _app.SwitchProject(id));
                if (r.ok) Toast(id == null ? "Switched to No Project" : Loc.F("Switched to {0}", label)); else Toast(r.error);
            });
            sp.Children.Add(b);
        }
        AddProj(Loc.T("No Project"), null);
        foreach (var p in (_state["projects"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
            AddProj(Js.Str(p["name"]), Js.Str(p["id"]));
        sp.Children.Add(Hr(4, 4));
        sp.Children.Add(Btn("Manage projects…", () => { fly.Hide(); OpenPanel(Panels.Projects(_app, this)); }, "nav", Ic.Plus));
        fly.ShowAt(anchor);
    }

    string _chatsKey = "";
    void RenderChats(JsonArray chats, string active)
    {
        var ap = Js.Str(_state["activeProjectId"]);
        var projs = (_state["projects"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().ToDictionary(p => Js.Str(p["id"]), p => Js.Str(p["name"]));
        var filtered = (chats ?? new JsonArray()).OfType<JsonObject>().Where(c => _chatAll || Js.Str(c["projectId"]) == ap).ToList();
        var key = _chatAll + "|" + ap + "|" + active + "|" + string.Join("|", filtered.Select(c => Js.Str(c["id"]) + ":" + Js.Str(c["title"]) + ":" + (int)Js.NumOr(c["unread"], 0)));
        if (key == _chatsKey) return;
        _chatsKey = key;
        _chatList.Children.Clear();
        foreach (var c in filtered)
        {
            var id = Js.Str(c["id"]);
            var pid = Js.Str(c["projectId"]);
            var title = Js.Str(c["title"], "New chat");
            var on = id == active;
            var unread = on ? 0 : (int)Js.NumOr(c["unread"], 0);
            var d = new DockPanel();
            var ptag = _chatAll ? (pid.Length > 0 && projs.TryGetValue(pid, out var projTagName) ? RawPill(projTagName, Text3) : Pill(pid.Length > 0 ? "project" : "No Project", Text3)) : null;
            var acts = Row(
                ptag,
                IconBtn(Ic.Pencil, "Rename", () => OpenPanel(Panels.Prompt(this, "Rename chat", title, v => CoreDo(() => _app.RenameChat(id, v)))), 13),
                IconBtn(Ic.Trash, "Delete", () => OpenPanel(Panels.Confirm(this, "Delete chat", Loc.F("Delete \u201c{0}\u201d? This can't be undone.", title), "Delete", () => CoreDo(() => _app.DeleteChat(id)))), 13));
            ((StackPanel)acts).Spacing = 0;
            foreach (var b in ((StackPanel)acts).Children.OfType<Button>()) { b.Width = 26; b.Height = 26; }
            acts.Name = "ChatRowActs";
            acts.Opacity = 0;
            DockPanel.SetDock(acts, Dock.Right);
            d.Children.Add(acts);
            Border unreadPill = null;
            if (unread > 0)
            {
                unreadPill = Pill(unread.ToString(), Accent, AccentBg);
                unreadPill.Margin = new Thickness(6, 0, 4, 0);
                DockPanel.SetDock(unreadPill, Dock.Right);
                d.Children.Add(unreadPill);
            }
            d.Children.Add(new TextBlock { Text = title == "New chat" ? Loc.T(title) : title, FontSize = 13, Foreground = (on || unread > 0) ? Text : Text2, FontWeight = (on || unread > 0) ? FontWeight.Medium : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
            var btn = new Button { Content = d, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 5, 4, 5), MinHeight = 32 };
            btn.Classes.Add("nav");
            if (on) btn.Classes.Add("active");
            btn.PointerEntered += (_, _) => acts.Opacity = 1;
            btn.PointerExited += (_, _) => acts.Opacity = 0;
            btn.Click += (_, _) => { if (!on) CoreDo(() => _app.SwitchChat(id)); };
            _chatList.Children.Add(btn);
        }
    }

    void SyncApprovals(JsonArray list)
    {
        var ids = list.Select(a => Js.Str(Js.Get(a, "aid"))).ToHashSet();
        foreach (var gone in _approvalCards.Keys.Where(k => !ids.Contains(k)).ToList()) { _approvals.Children.Remove(_approvalCards[gone]); _approvalCards.Remove(gone); }
        foreach (var a in list)
        {
            var aid = Js.Str(Js.Get(a, "aid"));
            if (_approvalCards.ContainsKey(aid)) continue;
            var isOAuth = Js.Truthy(Js.Get(a, "oauth"));
            var oauthId = Js.Str(Js.Get(a, "oauthId"));
            var oauthDefaultAgent = Js.Str(Js.Get(a, "agent"));
            var oauthAgents = (Js.Get(a, "agents") as JsonArray)?.Select(x => Js.Str(Js.Get(x, "name"))).Where(n => n.Length > 0).ToList() ?? new List<string>();
            ComboBox agentPick = null;
            if (isOAuth && oauthAgents.Count > 1)
            {
                agentPick = new ComboBox
                {
                    ItemsSource = oauthAgents,
                    SelectedIndex = Math.Max(0, oauthAgents.IndexOf(oauthDefaultAgent)),
                    MinWidth = 150,
                };
            }
            var reason = isOAuth ? null : Input("", "Why not? (optional)");
            if (reason != null) reason.Width = 220;
            void Answer(string ans)
            {
                var r = (reason?.Text ?? "").Trim();
                var chosenAgent = agentPick?.SelectedItem as string ?? (oauthDefaultAgent.Length > 0 ? oauthDefaultAgent : null);
                CoreDo(() =>
                {
                    if (isOAuth) _app.ResolveOAuthRequest(oauthId, ans == "y", "desktop", chosenAgent);
                    else { var item = _app.pendingApprovals.FirstOrDefault(x => x.Aid == aid); if (item != null) _app.ResolveApproval(item, ans, r, "desktop"); }
                });
            }
            var sp = new StackPanel { Spacing = 10 };
            sp.Children.Add(Row(Icon(Ic.Shield, 16, Amber), T(Js.Str(Js.Get(a, "title")), 13.5, Text, FontWeight.SemiBold, true)));
            var det = Js.Str(Js.Get(a, "details"));
            if (det.Length > 0) sp.Children.Add(Card(new ScrollViewer { MaxHeight = 150, Content = Sel(det, 12, Text2, mono: true) }, Code, Edge, 10, 8));
            if (agentPick != null) sp.Children.Add(Row(T(Loc.T("Sign in as agent") + ":", 12, Text2), agentPick));
            var btns = new WrapPanel();
            var buttons = isOAuth
                ? new[] { Btn("Allow", () => Answer("y"), "primary"), Btn("Deny", () => Answer("n"), "danger") }
                : new[] { Btn("Allow", () => Answer("y"), "primary"), Btn("Allow all this session", () => Answer("a")), (Control)reason, Btn("Deny", () => Answer("n"), "danger") };
            foreach (var b in buttons) { b.Margin = new Thickness(0, 0, 8, 4); btns.Children.Add(b); }
            sp.Children.Add(btns);
            var card = Card(sp, AmberBg, AmberLine, 14, 12);
            _approvalCards[aid] = card;
            _approvals.Children.Add(card);
        }
    }

    // P-22: Interactive ask_user poll cards (single-select, multi-select, optional "Other" input, multi-question batches)
    void SyncQuestions(JsonArray list)
    {
        var ids = list.Select(q => Js.Str(Js.Get(q, "qid"))).ToHashSet();
        foreach (var gone in _questionCards.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            _questions.Children.Remove(_questionCards[gone]);
            _questionCards.Remove(gone);
        }
        foreach (var q in list)
        {
            var qid = Js.Str(Js.Get(q, "qid"));
            if (qid.Length == 0 || _questionCards.ContainsKey(qid)) continue;
            var agent = Js.Str(Js.Get(q, "agent"));
            var items = Js.Get(q, "questions") as JsonArray;
            if (items == null || items.Count == 0)
            {
                items = new JsonArray
                {
                    new JsonObject
                    {
                        ["id"] = "q1",
                        ["prompt"] = Js.Str(Js.Get(q, "text")),
                        ["options"] = Js.Get(q, "options")?.DeepClone() ?? new JsonArray(),
                        ["multiSelect"] = Js.Truthy(Js.Get(q, "multiSelect")),
                        ["allowOther"] = !((q as JsonObject)?.ContainsKey("allowOther") == true) || Js.Truthy(Js.Get(q, "allowOther")),
                    }
                };
            }

            var sp = new StackPanel { Spacing = 8 };
            var hdr = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            hdr.Children.Add(T("Question", 11.5, Accent, FontWeight.SemiBold));
            if (agent.Length > 0) hdr.Children.Add(Raw(agent, 11, Text3));
            sp.Children.Add(hdr);

            var collectors = new List<Func<JsonObject>>();
            bool singleInstant = items.Count == 1 && !Js.Truthy(Js.Get(items[0], "multiSelect"));

            foreach (var it in items.OfType<JsonObject>())
            {
                var id = Js.Str(it["id"], "q1");
                var prompt = Js.Str(it["prompt"]);
                var multi = Js.Truthy(it["multiSelect"]);
                var allowOther = !it.ContainsKey("allowOther") || Js.Truthy(it["allowOther"]);
                var opts = (it["options"] as JsonArray)?.Select(x => Js.Str(x)).Where(x => x.Length > 0).ToList() ?? new List<string>();

                var qBox = new StackPanel { Spacing = 5 };
                if (prompt.Length > 0) qBox.Children.Add(Raw(prompt, 13.5, Text, FontWeight.Medium, wrap: true));

                var selected = new HashSet<string>(StringComparer.Ordinal);
                var optBtns = new List<(string opt, Button btn)>();
                TextBox otherBox = null;

                void RefreshOptStyles()
                {
                    foreach (var (o, b) in optBtns)
                    {
                        b.Classes.Clear();
                        b.Classes.Add(selected.Contains(o) ? "primary" : "btn");
                    }
                }

                if (opts.Count > 0)
                {
                    var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
                    foreach (var opt in opts)
                    {
                        var o = opt;
                        Button b = null;
                        b = Btn(o, () =>
                        {
                            if (multi)
                            {
                                if (!selected.Remove(o)) selected.Add(o);
                                RefreshOptStyles();
                            }
                            else
                            {
                                selected.Clear();
                                selected.Add(o);
                                RefreshOptStyles();
                                if (singleInstant && (otherBox == null || string.IsNullOrWhiteSpace(otherBox.Text)))
                                    SubmitQuestion(qid, collectors);
                            }
                        });
                        b.Tag = Loc.RawTag;
                        b.Margin = new Thickness(0, 0, 6, 6);
                        optBtns.Add((o, b));
                        wrap.Children.Add(b);
                    }
                    qBox.Children.Add(wrap);
                }

                if (allowOther)
                {
                    var ph = Js.Str(it["placeholder"]);
                    otherBox = new TextBox
                    {
                        Watermark = ph.Length > 0 ? ph : Loc.T("Other (optional)…"),
                        FontSize = 12.5,
                    };
                    otherBox.KeyDown += (_, e) =>
                    {
                        if (e.Key == Key.Enter && items.Count == 1)
                        {
                            e.Handled = true;
                            SubmitQuestion(qid, collectors);
                        }
                    };
                    qBox.Children.Add(otherBox);
                }

                collectors.Add(() => new JsonObject
                {
                    ["id"] = id,
                    ["selected"] = Js.StrArr(selected),
                    ["other"] = (otherBox?.Text ?? "").Trim(),
                });
                sp.Children.Add(qBox);
            }

            var actions = Row(
                Btn("Send answer", () => SubmitQuestion(qid, collectors), "primary"),
                Btn("Dismiss", () => SafeAsync(async () =>
                {
                    var (ok, err) = await Core.Get(() => _app.DismissQuestion(qid, "dismissed"));
                    if (!ok && err != null) Toast(err);
                })));
            sp.Children.Add(actions);

            var card = Card(sp, AccentBg, AccentLine, 14, 12);
            Loc.Walk(card);
            _questionCards[qid] = card;
            _questions.Children.Add(card);
        }
    }

    void SubmitQuestion(string qid, List<Func<JsonObject>> collectors) => SafeAsync(async () =>
    {
        var arr = new JsonArray();
        foreach (var c in collectors) arr.Add(c());
        var payload = new JsonObject { ["qid"] = qid, ["answers"] = arr };
        var (ok, err, _) = await Core.Get(() => _app.AnswerQuestion(qid, payload));
        if (!ok && err != null) Toast(err);
    });


    // ───────────── composer ─────────────
    void OnInputKey(object sender, KeyEventArgs e)
    {
        if (_panel != null) return; // a sheet is open: the message box underneath must not send, paste or complete anything
        if (_acBox.IsVisible && _acItems.Count > 0)
        {
            if (e.Key == Key.Down) { _acIdx = (_acIdx + 1) % _acItems.Count; RenderAc(); e.Handled = true; return; }
            if (e.Key == Key.Up) { _acIdx = (_acIdx - 1 + _acItems.Count) % _acItems.Count; RenderAc(); e.Handled = true; return; }
            if (e.Key == Key.Tab || (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))) { ApplyAc(_acItems[_acIdx]); e.Handled = true; return; }
            if (e.Key == Key.Escape) { HideAc(); e.Handled = true; return; }
        }
        if (e.Key == Key.V && (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
            && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            SafeAsync(PasteClipboardAsync);
            return;
        }
        if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { e.Handled = true; Safe(SendComposer); }
    }

    void HideAc() { _acBox.IsVisible = false; _acItems.Clear(); }
    void RenderAc()
    {
        if (_acItems.Count == 0) { HideAc(); return; }
        _acIdx = Math.Clamp(_acIdx, 0, _acItems.Count - 1);
        _acList.Children.Clear();
        for (int i = 0; i < _acItems.Count; i++)
        {
            var it = _acItems[i];
            var on = i == _acIdx;
            var d = new DockPanel();
            if (it.Tag.Length > 0) { var pill = Pill(it.Tag, Text3); DockPanel.SetDock(pill, Dock.Right); d.Children.Add(pill); }
            d.Children.Add(Row(Icon(it.Icon, 13, on ? Accent : Text3), Raw(it.Label, 12.5, on ? Text : Text2, on ? FontWeight.Medium : FontWeight.Normal), it.Desc.Length > 0 ? Raw(it.Desc, 11.5, Text3) : null));
            var b = new Button { Content = d, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 5) };
            b.Classes.Add("nav"); if (on) b.Classes.Add("active");
            b.Click += (_, _) => Safe(() => ApplyAc(it));
            _acList.Children.Add(b);
        }
        _acBox.IsVisible = true;
    }
    void ApplyAc(AcItem it)
    {
        var t = _input.Text ?? "";
        var s = Math.Clamp(it.Start, 0, t.Length);
        var e = Math.Clamp(it.Start + it.Len, s, t.Length);
        var ins = it.Insert + (it.KeepOpen ? "" : " ");
        _input.Text = t[..s] + ins + t[e..];
        _input.CaretIndex = s + ins.Length;
        if (it.KeepOpen) SafeAsync(UpdateAc); else HideAc();
        FocusInput();
    }
    async Task UpdateAc()
    {
        var seq = ++_acSeq;
        var text = _input.Text ?? "";
        var caret = Math.Clamp(_input.CaretIndex, 0, text.Length);
        var head = text[..caret];
        var slashM = System.Text.RegularExpressions.Regex.Match(head, @"^/([^\s]*)$");
        if (slashM.Success)
        {
            var q = slashM.Groups[1].Value.ToLowerInvariant();
            var items = await Core.Get(() =>
            {
                var res = new List<AcItem>();
                foreach (var node in _app.WorkflowsSnapshot().OfType<JsonObject>())
                {
                    var n = Js.Str(node["name"]);
                    if (q.Length == 0 || n.Contains(q, StringComparison.OrdinalIgnoreCase))
                        res.Add(new AcItem(Ic.FileText, "/" + n, Js.Str(node["description"]), "workflow", "/" + n, 0, caret, false));
                }
                foreach (var sk in _app.LoadSkills().Values.Where(x => x.Enabled))
                {
                    if (q.Length == 0 || sk.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                        res.Add(new AcItem(Ic.Book, "/" + sk.Name, sk.Description ?? "", "skill", "/" + sk.Name, 0, caret, false));
                }
                foreach (var cmd in new[] { "status", "compact", "reset", "new", "jobs" })
                    if (q.Length == 0 || cmd.Contains(q)) res.Add(new AcItem(Ic.Terminal, "/" + cmd, "", "cmd", "/" + cmd, 0, caret, false));
                return res.Take(10).ToList();
            });
            if (seq != _acSeq) return;
            _acItems = items; _acIdx = 0; RenderAc(); return;
        }
        var atM = System.Text.RegularExpressions.Regex.Match(head, @"(?:^|\s)@([^\s]*)$");
        if (atM.Success)
        {
            var tok = atM.Groups[1].Value;
            var start = caret - tok.Length - 1;
            var sl = tok.LastIndexOf('/');
            var dir = sl >= 0 ? (tok[..sl] is { Length: > 0 } dd ? dd : ".") : ".";
            var q = (sl >= 0 ? tok[(sl + 1)..] : tok);
            var prefix = sl >= 0 ? tok[..(sl + 1)] : "";
            var ents = await Core.Get(() =>
            {
                var key = (_app.ROOT ?? "") + "|" + dir;
                if (_filesCache.TryGetValue(key, out var c) && Js.Now() - c.t < 8000) return c.entries;
                try
                {
                    var j = _app.UiListDir(dir);
                    var list = (j["entries"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                        .Select(x => (name: Js.Str(x["name"]), dir: Js.Truthy(x["dir"]), size: (long)Js.NumOr(x["size"], 0))).ToList();
                    _filesCache[key] = (Js.Now(), list);
                    return list;
                }
                catch { return new List<(string name, bool dir, long size)>(); }
            });
            if (seq != _acSeq) return;
            _acItems = ents.Where(e => q.Length == 0 || e.name.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(10)
                .Select(e => new AcItem(e.dir ? Ic.Folder : Ic.Code, prefix + e.name + (e.dir ? "/" : ""), e.dir ? Loc.T("folder") : KeylessHarness.App.FmtSize(e.size), e.dir ? "dir" : "file", "@" + prefix + e.name + (e.dir ? "/" : ""), start, caret - start, e.dir)).ToList();
            _acIdx = 0; RenderAc(); return;
        }
        HideAc();
    }

    void ApplyTeam(JsonObject team)
    {
        var agents = team?["agents"] as JsonArray ?? new JsonArray();
        foreach (var a in agents) _agentColors[Js.Str(Js.Get(a, "name"))] = B(Js.Str(Js.Get(a, "color"), "#BDBDBD"));
        _team = agents.Count > 1;
        if (_target != null && _target != "all" && agents.All(a => Js.Str(Js.Get(a, "name")) != _target)) _target = null;
        _targetBtn.IsVisible = _team;
        ((TextBlock)_targetBtn.Content).Text = UiText.Target(_target, Js.Str(team?["lead"]));
        var online = agents.Count(a => Js.Str(Js.Get(a, "state"), "offline") != "offline");
        _sideName.Text = _team ? Loc.F("Team · {0} agents", agents.Count) : Loc.T("Agent");
        if (_team) _sideStatus.Text = Loc.F("{0} online · {1}", online, _status.Text);
    }

    void TargetMenu()
    {
        var team = _state["team"] as JsonObject;
        var sp = new StackPanel { Width = 240 };
        var fly = new Flyout { Content = sp, Placement = PlacementMode.TopEdgeAlignedLeft };
        void Item(string label, string target, IBrush color)
        {
            var b = new Button { Content = Row(new Ellipse { Width = 7, Height = 7, Fill = color }, Raw(label, 12.5, Text)), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            b.Classes.Add("nav");
            if (_target == target) b.Classes.Add("active");
            b.Click += (_, _) => Safe(() => { fly.Hide(); _target = target; ApplyTeam(team); FocusInput(); });
            sp.Children.Add(b);
        }
        var lead = Js.Str(team?["lead"], "lead");
        Item(Loc.F("{0} (lead) — default", lead), null, AgentBrush(lead) ?? Accent);
        foreach (var a in team?["agents"] as JsonArray ?? new JsonArray())
        {
            var n = Js.Str(Js.Get(a, "name"));
            if (n == lead) continue;
            Item($"@{n}{(Js.Str(Js.Get(a, "role")).Length > 0 ? " — " + Js.Str(Js.Get(a, "role")) : "")}", n, AgentBrush(n) ?? Accent);
        }
        Item(Loc.T("@all — everyone"), "all", Text2);
        fly.ShowAt(_targetBtn);
    }

    void SendComposer()
    {
        var text = (_input.Text ?? "").Trim();
        if (text.Length == 0 && _attached.Count == 0) return;
        // a chosen recipient, unless the text already names someone
        if (_team && _target != null && !System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<![\w@])@[A-Za-z0-9_-]+") && !text.StartsWith("/")) text = "@" + _target + " " + text;
        Send(text, true, _pinned.ToList(), _dismissed.ToList(), _quote);
        SetQuote(null);
        _input.Text = "";
        _attached.Clear();
        _pinned.Clear(); _dismissed.Clear();
        RenderChips();
        SafeAsync(UpdateSkillPreview);
    }

    /// <summary>P-4: puts a quote above the input (null removes it); it goes with the next message sent from the composer.</summary>
    void SetQuote(string q)
    {
        _quote = KeylessHarness.App.NormQuote(q);
        if (_quote == null) { _quoteHost.Content = null; _quoteHost.IsVisible = false; return; }
        var x = IconBtn(Ic.X, "Remove quote", () => SetQuote(null), 12);
        x.Width = 22; x.Height = 22; x.VerticalAlignment = VerticalAlignment.Top;
        _quoteHost.Content = Feed.QuoteBox(_quote, 12.5, x);
        _quoteHost.IsVisible = true;
        FocusInput();
    }

    void Send(string text, bool withFiles, List<string> pinned = null, List<string> exclude = null, string quote = null)
    {
        var paths = withFiles ? _attached.Select(a => a.path).ToList() : new List<string>();
        SafeAsync(async () =>
        {
            var (ok, err) = await Core.GetAsync(async () =>
            {
                var files = paths.Count > 0 ? _app.AttachedFiles(Js.StrArr(paths)) : null;
                var skill = _app.SkillOfLine(text);
                var wf = skill == null ? _app.ExpandWorkflowCommand(text) : null;
                if (text.StartsWith("/") && skill == null && wf == null) { _app.HandleCommand(text, "desktop"); return (true, (string)null); }
                return await _app.SendUserMessage(wf ?? text, "desktop", files is { Count: > 0 } ? files : null, skill, pinned, exclude, quote);
            });
            if (!ok && !string.IsNullOrEmpty(err)) Toast(err);
        });
    }

    /// <summary>Shows which skills the next message will carry, while you type.</summary>
    async Task UpdateSkillPreview()
    {
        var seq = ++_skillSeq;
        var text = _input.Text ?? "";
        var files = _attached.Select(a => a.name).ToList();
        var pinned = _pinned.ToList(); var dismissed = _dismissed.ToList();
        var (list, meta) = await Core.Get(() =>
        {
            var all = _app.LoadSkills();
            var l = text.Trim().Length == 0 && pinned.Count == 0 && files.Count == 0 ? new List<(string name, bool auto, string why)>() : _app.SkillsFor(text, files, pinned, dismissed);
            return (l, l.ToDictionary(x => x.name, x => all.TryGetValue(x.name, out var s) ? (s.Title ?? s.Name, "/") : (x.name, "/")));
        });
        if (seq != _skillSeq) return;
        _skillChips.Children.Clear();
        foreach (var (name, auto, why) in list)
        {
            var (title, icon) = meta[name];
            var n = name;
            var x = IconBtn(Ic.X, auto ? "Do not use this skill for this message" : "Remove", () =>
            {
                if (auto) _dismissed.Add(n); else _pinned.Remove(n);
                SafeAsync(UpdateSkillPreview);
            }, 11);
            x.Width = 20; x.Height = 20;
            var label = T($"{icon}{title}", 12, auto ? Text2 : Text, FontWeight.Medium);
            var row = Row(label, auto ? T("auto", 10.5, Text3) : null, x);
            ((StackPanel)row).Spacing = 5;
            var chip = new Border
            {
                Background = auto ? Surface2 : AccentBg, BorderBrush = auto ? Edge2 : AccentLine, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(RadiusPill), Padding = new Thickness(10, 2, 3, 2), Margin = new Thickness(0, 0, 6, 4), Child = row,
            };
            ToolTip.SetTip(chip, auto ? Loc.F("Added by itself because of: {0}", why) : Loc.T("You added this skill"));
            _skillChips.Children.Add(chip);
        }
        _skillChips.IsVisible = list.Count > 0;
    }

    async Task PickFiles()
    {
        var res = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Attach files", AllowMultiple = true });
        await AddFiles(res?.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).ToList() ?? new List<string>());
    }

    async Task DropFiles(DragEventArgs e)
    {
        var files = e.Data.GetFiles();
        if (files == null) return;
        await AddFiles(files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p) && File.Exists(p)).ToList());
    }

    async Task AddFiles(List<string> paths)
    {
        foreach (var p in paths)
        {
            if (_attached.Count >= 10) { Toast("Up to 10 files per message"); break; }
            var fi = new FileInfo(p);
            if (!fi.Exists) continue;
            if (fi.Length > 20 * 1024 * 1024) { Toast(Loc.F("{0} is larger than 20 MB", fi.Name)); continue; }
            var data = Convert.ToBase64String(await File.ReadAllBytesAsync(p));
            var r = await Core.GetAsync(() => _app.SaveUpload(new JsonObject { ["name"] = fi.Name, ["data"] = data }));
            _attached.Add((Js.Str(r["path"]), Js.Str(r["name"]), (long)Js.NumOr(r["size"], 0)));
        }
        RenderChips();
        FocusInput();
        SafeAsync(UpdateSkillPreview);
    }

    /// <summary>P-3: Ctrl+V pastes screenshots (PNG/CF_DIB) or copied files from the system clipboard as attachments.</summary>
    async Task PasteClipboardAsync()
    {
        var items = await ClipboardImages.ReadClipboardAsync(Clipboard, 20 * 1024 * 1024);
        if (items.Count == 0) return;
        var added = 0;
        string lastName = null;
        foreach (var item in items)
        {
            if (_attached.Count >= 10) { Toast("Up to 10 files per message"); break; }
            if (item.Bytes.Length > 20 * 1024 * 1024) { Toast(Loc.F("{0} is larger than 20 MB", item.Name)); continue; }
            var data = Convert.ToBase64String(item.Bytes);
            var r = await Core.GetAsync(() => _app.SaveUpload(new JsonObject { ["name"] = item.Name, ["data"] = data }));
            var name = Js.Str(r["name"], item.Name);
            _attached.Add((Js.Str(r["path"]), name, (long)Js.NumOr(r["size"], item.Bytes.Length)));
            added++;
            lastName = name;
        }
        if (added > 0)
        {
            RenderChips();
            FocusInput();
            SafeAsync(UpdateSkillPreview);
            Toast(added == 1 ? Loc.F("Pasted {0}", lastName) : Loc.F("Pasted {0} files", added));
        }
    }

    void RenderChips()
    {
        _chips.Children.Clear();
        _chips.IsVisible = _attached.Count > 0;
        for (int i = 0; i < _attached.Count; i++)
        {
            var idx = i;
            var a = _attached[i];
            var x = IconBtn(Ic.X, "Remove", () => { if (idx < _attached.Count) _attached.RemoveAt(idx); RenderChips(); }, 12);
            x.Width = 22; x.Height = 22;
            var chip = Card(Row(Icon(Ic.Attach, 13, Text3), T($"{a.name} · {KeylessHarness.App.FmtSize(a.size)}", 12, Text2), x), Surface2, Edge, 4, 8);
            chip.Padding = new Thickness(8, 2, 2, 2);
            chip.Margin = new Thickness(0, 0, 6, 4);
            _chips.Children.Add(chip);
        }
    }

    async Task SkillsMenu(Control anchor)
    {
        var (skills, wfs) = await Core.Get(() => (
            _app.LoadSkills().Values.Where(s => s.Enabled).Select(s => (s.Name, s.Description, s.Title, s.Mode)).ToList(),
            _app.WorkflowsSnapshot().OfType<JsonObject>().Select(w => (Name: Js.Str(w["name"]), Desc: Js.Str(w["description"]))).ToList()));
        var sp = new StackPanel { Width = 360 };
        var hint = T("Skills that fit your message are added by themselves. Pick a skill or workflow here, or type / in the box.", 11.5, Text3, wrap: true);
        hint.Margin = new Thickness(10, 4, 10, 6);
        sp.Children.Add(hint);
        Flyout fly = null;
        foreach (var (wname, wdesc) in wfs)
        {
            var c = new StackPanel { Spacing = 1 };
            c.Children.Add(Row(Raw("/" + wname, 13, Text, FontWeight.Medium), Pill("workflow", Accent, AccentBg)));
            if (!string.IsNullOrEmpty(wdesc)) c.Children.Add(Raw(wdesc, 11.5, Text3));
            var b = new Button { Content = c, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6) };
            b.Classes.Add("nav");
            b.Click += (_, _) => Safe(() => { fly?.Hide(); _input.Text = "/" + wname + " " + (_input.Text ?? ""); _input.CaretIndex = _input.Text.Length; FocusInput(); });
            sp.Children.Add(b);
        }
        foreach (var (name, desc, title, mode) in skills)
        {
            var c = new StackPanel { Spacing = 1 };
            c.Children.Add(Row(Raw("/" + (title ?? name), 13, Text, FontWeight.Medium), mode == "auto" ? Pill("auto", Text3) : null, _pinned.Contains(name) ? Pill("added", Green) : null));
            if (!string.IsNullOrEmpty(desc)) c.Children.Add(Raw(desc, 11.5, Text3));
            var b = new Button { Content = c, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6) };
            b.Classes.Add("nav");
            b.Click += (_, _) => Safe(() =>
            {
                fly?.Hide();
                if (!_pinned.Contains(name)) _pinned.Add(name);
                _dismissed.Remove(name);
                FocusInput();
                SafeAsync(UpdateSkillPreview);
            });
            sp.Children.Add(b);
        }
        if (skills.Count == 0 && wfs.Count == 0) sp.Children.Add(T("No skills are switched on.", 12.5, Text3));
        var manage = Btn("Manage skills", () => { fly?.Hide(); OpenPanel(Panels.Skills(_app, this)); }, "nav", Ic.Gear);
        manage.Margin = new Thickness(0, 4, 0, 0);
        sp.Children.Add(manage);
        fly = new Flyout { Content = new ScrollViewer { MaxHeight = Math.Max(120, Bounds.Height / _uiScale - 180), Content = sp }, Placement = PlacementMode.TopEdgeAlignedLeft };
        fly.ShowAt(anchor);
    }

    Flyout MoreMenu()
    {
        var sp = new StackPanel { Width = 240 };
        var fly = new Flyout { Content = sp, Placement = PlacementMode.BottomEdgeAlignedRight };
        void Item(string icon, string text, Action a)
        {
            var b = Btn(text, () => { fly.Hide(); a(); }, "nav", icon);
            sp.Children.Add(b);
        }
        Item(Ic.Plus, "New chat (Ctrl+N)", () => CoreDo(() => _app.NewChat(null)));
        Item(Ic.Download, "Export chat as Markdown", () => SafeAsync(ExportChat));
        Item(Ic.Copy, "Copy agent prompt", () => SafeAsync(() => UiKit.Copy(this, KeylessHarness.App.AGENT_PROMPT)));
        Item(Ic.PanelRight, "Agent · live pane (Ctrl+J)", () => SetLive(!_liveOn));
        Item(Ic.External, "Agent · live in a separate window", PopOutLive);
        Item(Ic.Activity, "Activity and session", ShowAgent);
        Item(Ic.Brain, "Compact context (save to memory)", () => CoreDo(() => _app.ResetContext(true)));
        Item(Ic.Trash, "Clear agent context", () => CoreDo(() => _app.ResetContext(false)));
        Item(Ic.X, "End the agent session", () => OpenPanel(Panels.Confirm(this, "End session", "The agent stops listening until you start it again from its own chat.", "End session", () => Send("/stop", false))));
        return fly;
    }

    async Task ExportChat()
    {
        var x = await Core.Get(() => _app.ExportChat(null));
        if (x == null) return;
        var name = string.Concat(x.Value.title.Select(ch => System.IO.Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
        var f = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = "Export chat", SuggestedFileName = (name.Length > 0 ? name : "chat") + ".md", DefaultExtension = "md" });
        if (f == null) return;
        await using var s = await f.OpenWriteAsync();
        await using var w = new StreamWriter(s, Js.Utf8);
        await w.WriteAsync(x.Value.md);
        Toast("Chat exported");
    }

    async Task OpenShared(string fid, bool folder)
    {
        var p = await Core.Get(() => _app.SharedFilePath(fid));
        if (string.IsNullOrEmpty(p)) { Toast("This file is no longer available"); return; }
        KeylessHarness.App.OpenInSystemShell(folder ? System.IO.Path.GetDirectoryName(p) : p);
    }

    // ───────────── search, sidebar, keys ─────────────
    void SetSearch(bool open)
    {
        _searchBox.IsVisible = open;
        if (open) _search.Focus(); else _search.Text = "";
        ApplySearch();
    }

    void ApplySearch()
    {
        var q = _searchBox.IsVisible ? (_search.Text ?? "").Trim() : "";
        int hits = 0;
        foreach (var (ctrl, text, thought) in _items)
        {
            var vis = (!thought || _showThoughts) && (q.Length == 0 || text.Contains(q, StringComparison.OrdinalIgnoreCase));
            ctrl.IsVisible = vis;
            if (vis && q.Length > 0) hits++;
        }
        _searchCount.Text = q.Length > 0 ? Loc.F("{0} found", hits) : "";
    }

    void SetSidebar(bool on) { _sidebar.IsVisible = on; _showSide.IsVisible = !on; FitLivePane(); FitPreviewPane(); }

    void OnWindowKey(object sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var modal = _panel != null; // under an open sheet these shortcuts would act on the window it covers and pull the keyboard into it (zoom stays)
        if (e.Key == Key.Escape) { if (_panel != null) { if (ModalNav.Escape(_panel, ex => CrashLog.Write("panel-back", ex)) == EscAction.Close) ClosePanel(); e.Handled = true; } else if (_searchBox.IsVisible) { SetSearch(false); e.Handled = true; } }
        else if (!modal && ctrl && e.KeyModifiers.HasFlag(KeyModifiers.Shift) && e.Key == Key.Q) { if (Feed.LastSelection is { } sel && (sel.SelectedText ?? "").Trim().Length > 0) SetQuote(sel.SelectedText); e.Handled = true; } // P-4
        else if (!modal && ctrl && e.Key == Key.F) { SetSearch(true); e.Handled = true; }
        else if (!modal && ctrl && e.Key == Key.N) { CoreDo(() => _app.NewChat(null)); e.Handled = true; }
        else if (!modal && ctrl && e.Key == Key.OemComma) { ShowSettings(); e.Handled = true; }
        else if (!modal && ctrl && e.Key == Key.J) { SetLive(!_liveOn); e.Handled = true; }
        else if (!modal && ctrl && e.Key == Key.L) { ClearFeedView(); e.Handled = true; }
        else if (ctrl && (e.Key == Key.OemPlus || e.Key == Key.Add)) { SetScale(_uiScale + 0.1, true); e.Handled = true; }
        else if (ctrl && (e.Key == Key.OemMinus || e.Key == Key.Subtract)) { SetScale(_uiScale - 0.1, true); e.Handled = true; }
        else if (ctrl && (e.Key == Key.D0 || e.Key == Key.NumPad0)) { SetScale(1.0, true); e.Handled = true; }
    }

    void ClearFeedView()
    {
        foreach (var c in _commands.Values) c.Stop();
        _feed.Children.Clear();
        _items.Clear();
        _commands.Clear();
        _checkpoints.Clear();
        EndCheckpointFlash();
        ClearStreamBubble();
        UpdateWelcome();
        UpdateCheckpointNav();
    }

    // ───────────── panels ─────────────
    void ShowTeam() => OpenPanel(Panels.Team(_app, this));
    void ShowHostedAgents() => OpenPanel(Panels.HostedAgents(_app, this));
    void ShowConnect() => OpenPanel(Panels.Connect(_app, this, ShowSettings));
    void ShowTelemetry() => OpenPanel(Panels.Telemetry(_app, this));
    void ShowAgentContext() => OpenPanel(Panels.Agent(_app, this, _thoughts.ToList(), _log.ToList(), initialTab: "Context"));

    void ShowWelcomeModal() => OpenPanel(BuildWelcomeModal());

    PanelSpec BuildWelcomeModal()
    {
        var snap = _state ?? new JsonObject();
        var body = new StackPanel { Name = "WelcomeModal", Spacing = 10 };
        body.Children.Add(T("For OAuth-capable MCP clients, use the server URL only; sign in in the browser and confirm the request in Keyless Harness. Other clients can use the URL + Bearer token or the single link.", 13, Text2, wrap: true));

        var steps = new StackPanel { Name = "WelcomeSteps", Spacing = 6, Margin = new Thickness(0, 2, 0, 4) };
        string[] stepLines =
        {
            "Configure a tunnel (ngrok token, Cloudflare, Tailscale or Auto) in Settings.",
            "In your AI agent's settings add a custom MCP server with the details from “Connect an agent”.",
            "Paste the agent prompt into its instructions and say “Connect to keyless and listen to me” (or pick the /listen prompt). Then write here.",
        };
        for (int i = 0; i < stepLines.Length; i++)
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("26,*") };
            var n = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(RadiusPill), Background = Surface2, BorderBrush = Edge, BorderThickness = new Thickness(1), Child = T((i + 1).ToString(), 11, Text2, FontWeight.SemiBold) };
            ((TextBlock)n.Child).HorizontalAlignment = HorizontalAlignment.Center;
            n.VerticalAlignment = VerticalAlignment.Top;
            g.Children.Add(n);
            var tx = T(stepLines[i], 12.5, Text2, wrap: true);
            Grid.SetColumn(tx, 1);
            g.Children.Add(tx);
            steps.Children.Add(g);
        }
        body.Children.Add(Card(steps, Code, Edge, 12, RadiusCard));

        Border CopyRow(string label, string shownVal, Func<string> getFull)
        {
            var valText = Raw(string.IsNullOrEmpty(shownVal) ? "—" : shownVal, 12, Text);
            valText.FontFamily = Mono;
            var copyBtn = Btn("Copy", () => SafeAsync(() => UiKit.Copy(this, getFull())), null, Ic.Copy);
            var row = FlexRow(valText, T(label, 12, Text3), valText, copyBtn);
            return Card(row, Code, Edge, 8, RadiusButton);
        }

        var baseUrl = Js.Str(snap["mcpBase"]);
        var bearer = Js.Str(snap["bearer"]);
        var maskedBearer = bearer.Length > 8 ? bearer[..4] + "••••••••" + bearer[^4..] : bearer;
        var singleUrl = Js.Str(snap["mcpUrl"]);
        var maskedSingle = baseUrl.Length > 0 && bearer.Length > 0 ? baseUrl.TrimEnd('/') + "/••••••••" : singleUrl;

        body.Children.Add(CopyRow("Server URL", baseUrl, () => Js.Str(_state["mcpBase"])));
        body.Children.Add(CopyRow("Bearer token", maskedBearer, () => Js.Str(_state["bearer"])));
        body.Children.Add(CopyRow("Single link", maskedSingle, () => Js.Str(_state["mcpUrl"])));

        var dontShow = new CheckBox
        {
            Name = "WelcomeDontShowAgain",
            Content = Loc.T("Don't show again"),
            IsChecked = true,
            Margin = new Thickness(0, 4, 0, 0),
        };
        body.Children.Add(dontShow);

        bool saved = false;
        void PersistChoice()
        {
            if (saved) return;
            saved = true;
            if (dontShow.IsChecked == true)
                CoreDo(() => _app.WriteConfig(new JsonObject { ["desktopWelcomeShown"] = true }));
        }

        var footer = Row(
            Btn("Settings", () => { PersistChoice(); ClosePanel(); ShowSettings(); }, null, Ic.Gear),
            Btn("Copy agent prompt", () => SafeAsync(() => UiKit.Copy(this, KeylessHarness.App.AGENT_PROMPT)), null, Ic.Copy),
            Btn("Done", () => { PersistChoice(); ClosePanel(); }, "primary"));
        ((StackPanel)footer).HorizontalAlignment = HorizontalAlignment.Right;

        return new PanelSpec
        {
            Title = "Connect an agent to Keyless Harness",
            Width = 580,
            Body = body,
            Footer = footer,
            OnClosed = PersistChoice,
        };
    }
    void ShowSettings() => OpenPanel(Panels.Settings(_app, this, _state, _fontSize, fs =>
    {
        _fontSize = fs;
        CoreDo(() => _app.WriteConfig(new JsonObject { ["desktopFontSize"] = fs }));
        SafeAsync(async () => Replay(await Core.Get(() => _app.history.Select(e => (JsonObject)e.DeepClone()).ToList())));
    }));
    void ShowAgent() => OpenPanel(Panels.Agent(_app, this, _thoughts.ToList(), _log.ToList()));

    public void OpenPanel(PanelSpec spec)
    {
        if (_panel != null) { try { _panel.OnClosed?.Invoke(); } catch { } }
        else _focusBeforePanel = FocusManager?.GetFocusedElement() as Control;
        _panel = spec;
        _sheetTitle.Text = Loc.T(spec.Title);
        _sheetBody.Content = spec.Body;
        // panels are built before they are shown: translate once the layout has created the visuals
        Dispatcher.UIThread.Post(() => Loc.Walk(_sheet), DispatcherPriority.Loaded);
        _sheetFooter.Child = spec.Footer;
        _sheetFooter.IsVisible = spec.Footer != null;
        _sheet.Width = spec.Width;
        FitSheet();
        _overlay.IsVisible = true;
        // the keyboard moves into the sheet: left in the message box underneath it would take typing and Enter
        Dispatcher.UIThread.Post(() => { if (_panel == spec && !ModalNav.Within(FocusManager?.GetFocusedElement() as Visual, _sheet)) _sheet.Focus(); }, DispatcherPriority.Loaded);
    }

    public void ClosePanel()
    {
        if (_panel == null) return;
        var p = _panel;
        _panel = null;
        var back = _focusBeforePanel; _focusBeforePanel = null;
        _overlay.IsVisible = false;
        _sheetBody.Content = null;
        _sheetFooter.Child = null;
        try { p.OnClosed?.Invoke(); } catch (Exception e) { CrashLog.Write("panel-close", e); }
        ModalNav.RestoreTarget<Control>(back, ModalNav.CanTakeFocus, _input).Focus();
    }

    /// <summary>Gives the message box the keyboard, unless a sheet is open: then the keyboard belongs to the sheet.</summary>
    void FocusInput() { if (_panel == null) _input.Focus(); }

    void FitSheet()
    {
        if (_panel == null) return;
        var (w, h) = DesktopLayout.SheetSize(Bounds.Width, Bounds.Height, _uiScale, _panel.Width);
        _sheet.MaxHeight = h;
        _sheet.Width = w;
    }

    void FitPreviewPane()
    {
        if (!_previewPane.IsOpen)
        {
            _previewCol.MaxWidth = double.PositiveInfinity;
            _previewCol.Width = new GridLength(0);
            _previewSplitter.IsVisible = false;
            return;
        }
        var available = Bounds.Width > 0 ? Bounds.Width / _uiScale : 1200;
        var reserved = DesktopLayout.MainMinWidth + DesktopLayout.SplitterWidth * 2 + (_sidebar.IsVisible ? _sidebar.Width : 0) + 12;
        var max = Math.Max(300, available - reserved);
        _previewCol.MaxWidth = max;
        _previewCol.Width = new GridLength(Math.Clamp(_previewWidth, 300, Math.Min(1200, max)));
        _previewSplitter.IsVisible = true;
    }

    void FitLivePane()
    {
        var docked = _liveOn && _liveWin == null;
        if (!docked)
        {
            _liveCol.MaxWidth = double.PositiveInfinity;
            _liveCol.Width = new GridLength(0);
            return;
        }
        var (w, maxW) = DesktopLayout.LivePaneWidth(Bounds.Width, _uiScale, _sidebar.IsVisible, _sidebar.Width, _liveWidth);
        _liveCol.MaxWidth = maxW;
        _liveCol.Width = new GridLength(w);
    }

    public void Toast(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (!Dispatcher.UIThread.CheckAccess()) { UiKit.Ui(() => Toast(text)); return; }
        var msg = Loc.T(text);
        _toastCts?.Cancel();
        var cts = _toastCts = new CancellationTokenSource();
        _toastText.Text = msg;
        _toast.IsVisible = true;
        DispatcherTimer.RunOnce(() => { if (!cts.IsCancellationRequested) _toast.IsVisible = false; }, TimeSpan.FromMilliseconds(Math.Clamp(msg.Length * 60, 1800, 6000)));
    }

    // ───────────── live pane ─────────────
    LivePane NewPane(bool detached)
    {
        var p = new LivePane(detached) { AgentColor = AgentBrush };
        p.Host = new LiveHost
        {
            ReadFile = rel => Core.GetAsync(() => _app.UiReadFile(rel)),
            JobOutput = jid => Core.Get(() => _app.jobs.TryGetValue(jid, out var j) ? (j.Output, j.Running, j.ExitCode, true) : ((string)null, false, (int?)null, false)),
            KillJob = jid => CoreDo(() => _app.KillJob(jid)),
            Approve = (aid, ans) => CoreDo(() => { var item = _app.pendingApprovals.FirstOrDefault(x => x.Aid == aid); if (item != null) _app.ResolveApproval(item, ans, "", "desktop"); }),
            Answer = a => Send(a, false),
            OpenFile = path => OpenPanel(Panels.Files(_app, this, path)),
            OpenUrl = url => { if (url.StartsWith("http://") || url.StartsWith("https://")) KeylessHarness.App.OpenInSystemShell(url); },
            WantsOpen = () => { if (_liveAuto && !_liveOn && _liveWin == null) SetLive(true, false); },
        };
        p.SetAutoOpen(_liveAuto);
        p.AutoOpenChanged = on => { _liveAuto = on; foreach (var x in _panes) if (x != p) x.SetAutoOpen(on); CoreDo(() => _app.WriteConfig(new JsonObject { ["desktopLiveAuto"] = on })); };
        if (_state["approvals"] is JsonArray ap) p.SetApprovals(ap);
        if (!detached) { p.OnClose = () => { SetLive(false); if (_liveAuto) Toast("Live pane hidden. It opens again when the agent acts — turn that off in its ⋯ menu"); }; p.OnPopOut = PopOutLive; }
        p.SetAgentState(_status?.Text ?? "not connected", _dot?.Fill ?? Text3);
        _panes.Add(p);
        return p;
    }

    internal void OpenPreviewPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        JsonObject r;
        try { r = _app.PreviewUrl(path); }
        catch (Exception ex) { Toast(ex.Message); return; }
        var rel = Js.Str(r["url"]);
        var name = Js.Str(r["name"]);
        var tok = PreviewNavPolicy.ExtractToken(rel);
        var port = _app.args.Port;
        var fullUrl = $"http://127.0.0.1:{port}{rel}";
        _previewPane.Open(fullUrl, name, port, tok);
        _previewSplitter.IsVisible = true;
        FitPreviewPane();
                _previewSplitter.IsVisible = true;
    }

    internal void PersistPreviewWidth(double width)
    {
        _previewWidth = Math.Clamp(width, 300, 1200);
        if (_previewPane.IsOpen) FitPreviewPane();
        _app.WriteConfig(new JsonObject { ["desktopPreviewWidth"] = (int)Math.Round(_previewWidth) });
    }

    void SetLive(bool on, bool save = true)
    {
        _liveOn = on;
        var docked = on && _liveWin == null;
        _livePane.Root.IsVisible = docked;
        _livePane.SetVisible(docked);
        _splitter.IsVisible = docked;
        FitLivePane();
        if (on && _liveWin != null) _liveWin.Activate();
        if (save) CoreDo(() => _app.WriteConfig(new JsonObject { ["desktopLivePane"] = on, ["desktopLiveWidth"] = Math.Round(_liveWidth) }));
    }

    void PopOutLive()
    {
        if (_liveWin != null) { _liveWin.Activate(); return; }
        var pane = NewPane(true);
        pane.Load(_liveRecent);
        _liveWin = new LiveWindow(pane);
        _liveWin.Closed += (_, _) => Safe(() => { pane.Stop(); _panes.Remove(pane); _liveWin = null; SetLive(_liveOn, false); });
        _liveWin.Show();
        SetLive(true, false);
    }

    /// <summary>What the agent is doing right now, for the "working" bar.</summary>
    void TrackAction(JsonObject ev)
    {
        string Short(string x, int n = 60) => x.Length > n ? x[..(n - 1)] + "…" : x;
        var type = Js.Str(ev["type"]);
        var a = type switch
        {
            "thought" => Loc.T("thinking"),
            "tool" => Js.Str(ev["name"]) is { Length: > 0 } n ? Loc.T(n.Replace('_', ' ')) : "",
            "command" => "$ " + Short(Js.Str(ev["command"])),
            "file" => Js.Str(ev["action"]) == "read" ? Loc.F("reading {0}", Short(Js.Str(ev["path"]))) : Loc.T(Js.Str(ev["verb"])) + " " + Short(Js.Str(ev["path"])),
            "search" => Js.Str(ev["kind"]) == "fetch" ? Loc.T("reading a web page") : Loc.T("searching the web"),
            "agent" => Loc.T("writing a reply"),
            "user" => Loc.T("reading your message"),
            _ => null,
        };
        if (a != null) _liveAction = a;
    }

    // ───────────── helpers ─────────────
    Button NavBtn(string icon, string text, Action a)
    {
        var b = Btn(text, a, "nav", icon);
        return b;
    }

    static void CoreDo(Action a) => SafeAsync(() => Core.Do(a));

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    void DarkTitleBar()
    {
        if (!OperatingSystem.IsWindows()) return;
        var h = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (h == IntPtr.Zero) return;
        try
        {
            int on = IsLightTheme ? 0 : 1;
            if (DwmSetWindowAttribute(h, 20, ref on, 4) != 0) DwmSetWindowAttribute(h, 19, ref on, 4); // dark caption (Win10 2004+ / older builds)
            int caption = Bg is SolidColorBrush sb ? (sb.Color.B << 16) | (sb.Color.G << 8) | sb.Color.R : 0x00000000;
            DwmSetWindowAttribute(h, 35, ref caption, 4);
        }
        catch { }
    }
}
