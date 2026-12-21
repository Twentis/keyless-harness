using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace KeylessHarness.Desktop;

/// <summary>Colours, fonts, vector icons and small control factories for the native desktop UI.</summary>
public static class UiKit
{
    // ── Palette (mutable SolidColorBrush so theme presets & CSS variables apply live) ──
    public static readonly IBrush Bg = B("#060608");
    public static readonly IBrush Side = B("#09090C");
    public static readonly IBrush Surface = B("#111115");
    public static readonly IBrush Surface2 = B("#18181E");
    public static readonly IBrush Hover = B("#22222A");
    public static readonly IBrush Code = B("#070709");
    public static readonly IBrush Edge = B("#1F1F26");
    public static readonly IBrush Edge2 = B("#2E2E38");
    public static readonly IBrush Text = B("#F5F5F7");
    public static readonly IBrush Text2 = B("#A1A1AD");
    public static readonly IBrush Text3 = B("#838390");
    public static readonly IBrush Green = B("#3FD68A");
    public static readonly IBrush Blue = B("#9E9E9E");
    public static readonly IBrush Amber = B("#F5B83D");
    public static readonly IBrush Red = B("#F47272");
    public static readonly IBrush Accent = B("#C3C6D7");      // primary UI accent
    public static readonly IBrush AccentHi = B("#DCE0F0");
    public static readonly IBrush AccentInk = B("#07080D");
    public static readonly IBrush AccentBg = B("#14151D");
    public static readonly IBrush AccentLine = B("#2E3142");
    public static readonly IBrush Violet = B("#D4D6E2");      // you
    public static readonly IBrush VioletBg = B("#12131A");
    public static readonly IBrush VioletLine = B("#2C2E3D");
    public static readonly IBrush AmberBg = B("#1A1408");
    public static readonly IBrush AmberLine = B("#4A3A17");
    public static readonly IBrush RedBg = B("#1C0D0E");
    public static readonly IBrush RedLine = B("#562528");
    static readonly IBrush DangerHover = B("#341A1C");
    public static readonly IBrush GreenBg = B("#08180F");
    public static readonly IBrush GreenLine = B("#1B4A33");
    public static readonly IBrush DiffAddBg = B("#0A1F12");
    public static readonly IBrush DiffDelBg = B("#240D10");
    public static readonly IBrush DiffAdd = B("#86DFA0");
    public static readonly IBrush DiffDel = B("#F59C95");
    public static readonly IBrush Backdrop = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0));

    public static readonly FontFamily Sans = new("fonts:Inter#Inter, Segoe UI, Arial");
    public static readonly FontFamily Mono = new("JetBrains Mono, Cascadia Code, Cascadia Mono, Consolas, SF Mono, Menlo, DejaVu Sans Mono, Courier New, monospace");

    // B26: shared visual scale tokens aligned with Web/ui.html
    public const double RadiusSheet = 16;
    public const double RadiusCard = 12;
    public const double RadiusButton = 8;
    public const double RadiusPill = 6;
    public const double BaseFontSize = 14.0;
    public const double AgentFontSize = 14.5;
    public const double AgentLineHeightRatio = 1.65;
    public const double IconBtnSize = 28.0;

    public static SolidColorBrush B(string hex) => new(Color.Parse(hex));

    // ── Icons (Lucide-style strokes on a 24×24 grid) ──
    public static class Ic
    {
        public const string Plus = "M12 5v14 M5 12h14";
        public const string Folder = "M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z";
        public const string File = "M14 3H7a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h10a2 2 0 0 0 2-2V8z M14 3v5h5";
        public const string Sparkle = "M12 3l1.9 5.6L19.5 10.5l-5.6 1.9L12 18l-1.9-5.6L4.5 10.5l5.6-1.9z";
        public const string Brain = "M9 4a3 3 0 0 0-3 3 3 3 0 0 0-2 5 3 3 0 0 0 2 5 3 3 0 0 0 3 3h0a3 3 0 0 0 3-3V7a3 3 0 0 0-3-3z M15 4a3 3 0 0 1 3 3 3 3 0 0 1 2 5 3 3 0 0 1-2 5 3 3 0 0 1-3 3h0a3 3 0 0 1-3-3";
        public const string Gear = "M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z M19 12l2-1-1-3-2 .3-1.3-1.3.3-2-3-1-1 2h-2l-1-2-3 1 .3 2L6 7.3 4 7 3 10l2 1v2l-2 1 1 3 2-.3 1.3 1.3-.3 2 3 1 1-2h2l1 2 3-1-.3-2 1.3-1.3 2 .3 1-3-2-1z";
        public const string Link = "M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1 M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1";
        public const string Attach = "M21 11l-8.5 8.5a5.5 5.5 0 0 1-7.8-7.8L13.2 3.2a3.7 3.7 0 0 1 5.2 5.2L9.9 16.9a1.8 1.8 0 0 1-2.6-2.6L15 6.6";
        public const string Search = "M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14z M20 20l-4-4";
        public const string More = "M5 12h.01 M12 12h.01 M19 12h.01";
        public const string Sidebar = "M4 5h16a1 1 0 0 1 1 1v12a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1z M9 5v14";
        public const string Send = "M12 19V5 M5 12l7-7 7 7";
        public const string Stop = "M7 7h10v10H7z";
        public const string X = "M6 6l12 12 M18 6L6 18";
        public const string Check = "M5 12l5 5 9-10";
        public const string Chevron = "M9 6l6 6-6 6";
        public const string ChevronDown = "M6 9l6 6 6-6";
        public const string Terminal = "M5 7l4 4-4 4 M11 17h8";
        public const string Pencil = "M15 5l4 4 M4 20l4-1 11-11-3-3L5 16z";
        public const string Trash = "M4 7h16 M10 11v6 M14 11v6 M6 7l1 13h10l1-13 M9 7V4h6v3";
        public const string Thought = "M9 18h6 M10 21h4 M12 3a6 6 0 0 0-3.5 10.9V16h7v-2.1A6 6 0 0 0 12 3z";
        public const string Globe = "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18z M3 12h18 M12 3c2.5 2.6 2.5 15.4 0 18 M12 3c-2.5 2.6-2.5 15.4 0 18";
        public const string Wrench = "M14.5 6.5a4 4 0 0 0 5 5l-8 8a2 2 0 0 1-3-3l8-8a4 4 0 0 0-2-2z";
        public const string Alert = "M12 4l9 16H3z M12 10v4 M12 17h.01";
        public const string Info = "M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18z M12 11v5 M12 8h.01";
        public const string Shield = "M12 3l8 3v6c0 4.5-3.5 7.7-8 9-4.5-1.3-8-4.5-8-9V6z";
        public const string Copy = "M9 9h11v11H9z M5 15H4V4h11v1";
        public const string Download = "M12 4v11 M7 10l5 5 5-5 M5 20h14";
        public const string Activity = "M3 12h4l3-8 4 16 3-8h4";
        public const string Back = "M15 6l-6 6 6 6";
        public const string Up = "M12 19V5 M6 11l6-6 6 6";
        public const string Down = "M12 5v14 M6 13l6 6 6-6";
        public const string Layers = "M12 3l9 5-9 5-9-5z M3 13l9 5 9-5";
        public const string Code = "M8 7l-5 5 5 5 M16 7l5 5-5 5 M14 4l-4 16";
        public const string PanelRight = "M4 5h16a1 1 0 0 1 1 1v12a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1z M15 5v14";
        public const string External = "M14 4h6v6 M20 4l-9 9 M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5";
        public const string Skip = "M5 5l9 7-9 7z M18 5v14";
        public const string Eye = "M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12z M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z";
        public const string Agent = "M9 3v2 M15 3v2 M9 19v2 M15 19v2 M3 9h2 M3 15h2 M19 9h2 M19 15h2 M6 5h12a1 1 0 0 1 1 1v12a1 1 0 0 1-1 1H6a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1z M9 9h6v6H9z";
        public const string Book = "M4 19.5v-15A2.5 2.5 0 0 1 6.5 2H19a1 1 0 0 1 1 1v18a1 1 0 0 1-1 1H6.5a1 1 0 0 1 0-5H20";
        public const string FileText = "M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z M14 2v4a2 2 0 0 0 2 2h4 M10 9H8 M16 13H8 M16 17H8";
        public const string Undo = "M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8 M3 3v5h5";
    }

    public static Control Icon(string data, double size = 16, IBrush stroke = null, double thickness = 1.8) => new Viewbox
    {
        Width = size,
        Height = size,
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        IsHitTestVisible = false,
        Child = new Canvas
        {
            Width = 24,
            Height = 24,
            Children =
            {
                new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse(data),
                    Stroke = stroke ?? Text2,
                    StrokeThickness = thickness,
                    StrokeLineCap = PenLineCap.Round,
                    StrokeJoin = PenLineJoin.Round,
                },
            },
        },
    };

    // ── App icon ──
    static Bitmap _bmp;
    static WindowIcon _winIcon;
    public static Bitmap AppBitmap
    {
        get
        {
            if (_bmp != null) return _bmp;
            try { var b = Embedded.Bytes("app-icon.png"); if (b != null) _bmp = new Bitmap(new MemoryStream(b)); } catch { }
            return _bmp;
        }
    }
    public static WindowIcon WindowIcon
    {
        get
        {
            if (_winIcon != null) return _winIcon;
            try { var b = Embedded.Bytes("app-icon.png"); if (b != null) _winIcon = new WindowIcon(new MemoryStream(b)); } catch { }
            return _winIcon;
        }
    }
    public static Control AppIcon(double size)
    {
        if (AppBitmap == null) return new Border { Width = size, Height = size, Background = Surface2, CornerRadius = new CornerRadius(size / 4) };
        var img = new Image { Source = AppBitmap, Width = size, Height = size, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
        return img;
    }

    // ── Text ──
    public static TextBlock T(string text, double size = BaseFontSize, IBrush fg = null, FontWeight weight = FontWeight.Normal, bool wrap = false) => new()
    {
        Text = Loc.T(text) ?? "",
        FontSize = size,
        FontFamily = Sans,
        Foreground = fg ?? Text,
        FontWeight = weight,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public static SelectableTextBlock Sel(string text, double size = BaseFontSize, IBrush fg = null, bool mono = false) => new()
    {
        Text = text ?? "",
        FontSize = size,
        FontFamily = mono ? Mono : Sans,
        Foreground = fg ?? Text,
        TextWrapping = TextWrapping.Wrap,
    };

    // ── Buttons (styled via classes in ApplyStyles) ──
    public static Button Btn(string text, Action onClick, string cls = null, string icon = null)
    {
        object content = Loc.T(text);
        if (icon != null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            sp.Children.Add(Icon(icon, 14, cls == "primary" ? AccentInk : Text2));
            if (!string.IsNullOrEmpty(text)) sp.Children.Add(new TextBlock { Text = Loc.T(text), VerticalAlignment = VerticalAlignment.Center });
            content = sp;
        }
        var b = new Button { Content = content };
        if (cls != null) foreach (var c in cls.Split(' ')) b.Classes.Add(c);
        if (onClick != null) b.Click += (_, _) => Safe(onClick);
        return b;
    }

    public static Button IconBtn(string icon, string tip, Action onClick, double size = 15)
    {
        var b = new Button { Content = Icon(icon, size, Text2), Width = IconBtnSize, Height = IconBtnSize, Padding = new Thickness(0), CornerRadius = new CornerRadius(RadiusButton) };
        b.Classes.Add("icon");
        ToolTip.SetTip(b, Loc.T(tip));
        if (onClick != null) b.Click += (_, _) => Safe(onClick);
        return b;
    }

    public static Border Card(Control child, IBrush bg = null, IBrush line = null, double pad = 12, double radius = RadiusCard) => new()
    {
        Background = bg ?? Surface,
        BorderBrush = line ?? Edge,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(radius),
        Padding = new Thickness(pad),
        Child = child,
    };

    public static Border Pill(string text, IBrush fg = null, IBrush bg = null) => new()
    {
        Background = bg ?? Surface2,
        CornerRadius = new CornerRadius(RadiusPill),
        Padding = new Thickness(7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = T(text, 11, fg ?? Text2, FontWeight.Medium),
    };

    public static Control Row(params Control[] items)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in items) if (i != null) sp.Children.Add(i);
        return sp;
    }

    /// <summary>
    /// B18: a horizontal row backed by a Grid where <paramref name="flexChild"/> gets a 1* (MinWidth=0) column
    /// and all other items get Auto columns. Unlike StackPanel (Row), this gives flexChild a finite width so
    /// TextTrimming.CharacterEllipsis and TextWrapping actually take effect in headers and cards.
    /// </summary>
    public static Grid FlexRow(Control flexChild, params Control[] items) => FlexRow(8, flexChild, items);

    public static Grid FlexRow(double spacing, Control flexChild, params Control[] items)
    {
        var g = new Grid { VerticalAlignment = VerticalAlignment.Center };
        int col = 0;
        bool any = false;
        foreach (var item in items)
        {
            if (item == null) continue;
            if (any && spacing > 0)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(spacing)));
                col++;
            }
            bool isFlex = ReferenceEquals(item, flexChild);
            g.ColumnDefinitions.Add(isFlex
                ? new ColumnDefinition(1, GridUnitType.Star) { MinWidth = 0 }
                : new ColumnDefinition(GridLength.Auto));
            Grid.SetColumn(item, col);
            g.Children.Add(item);
            col++;
            any = true;
        }
        return g;
    }

    public static Border Hr(double top = 8, double bottom = 8) => new() { Height = 1, Background = Edge, Margin = new Thickness(0, top, 0, bottom) };

    /// <summary>A header that toggles its body. Lighter and steadier than the Fluent Expander.</summary>
    public static Control Collapsible(Control header, Func<Control> bodyFactory, bool expanded = false, IBrush bg = null, IBrush line = null)
    {
        var chevron = new ContentControl { Content = Icon(expanded ? Ic.ChevronDown : Ic.Chevron, 13, Text3), Width = 16 };
        var bodyHost = new Border { Padding = new Thickness(12, 0, 12, 12), IsVisible = false };
        Control built = null;
        void Set(bool open)
        {
            if (open && built == null) { try { built = bodyFactory(); } catch (Exception e) { built = T("Could not show: " + e.Message, 12, Red, wrap: true); } bodyHost.Child = built; }
            bodyHost.IsVisible = open;
            chevron.Content = Icon(open ? Ic.ChevronDown : Ic.Chevron, 13, Text3);
        }
        var head = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(chevron, Dock.Left);
        chevron.Margin = new Thickness(0, 0, 6, 0);
        head.Children.Add(chevron);
        head.Children.Add(header);
        var btn = new Button { Content = head, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 8) };
        btn.Classes.Add("flat");
        bool open = false;
        btn.Click += (_, _) => { open = !open; Set(open); };
        if (expanded) { open = true; Set(true); }
        var stack = new StackPanel();
        stack.Children.Add(btn);
        stack.Children.Add(bodyHost);
        return new Border
        {
            Background = bg ?? Surface,
            BorderBrush = line ?? Edge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(RadiusCard),
            Child = stack,
        };
    }

    public static TextBox Input(string text = "", string watermark = "", bool password = false, bool mono = false) => new()
    {
        Text = text ?? "",
        Watermark = Loc.T(watermark),
        PasswordChar = password ? '•' : '\0',
        FontFamily = mono ? Mono : Sans,
    };

    // ── Safety: an exception in a click handler must never take the app down ──
    public static Action<string> ToastSink;

    public static void Safe(Action a)
    {
        try { a(); }
        catch (Exception e) { CrashLog.Write("ui-action", e); ToastSink?.Invoke("Error: " + e.Message); }
    }

    public static async void SafeAsync(Func<Task> a)
    {
        try { await a(); }
        catch (Exception e) { CrashLog.Write("ui-async", e); ToastSink?.Invoke("Error: " + e.Message); }
    }

    public static void Ui(Action a) => Dispatcher.UIThread.Post(() => Safe(a));

    public static async Task Copy(Visual v, string text)
    {
        try
        {
            var cb = TopLevel.GetTopLevel(v)?.Clipboard;
            if (cb != null) { await cb.SetTextAsync(text ?? ""); ToastSink?.Invoke("Copied"); return; }
        }
        catch (Exception e) { CrashLog.Write("clipboard", e); }
        ToastSink?.Invoke("Could not copy");
    }

    /// <summary>
    /// B25: ControlTemplate turning a native <see cref="CheckBox"/> into a 36x20 toggle switch.
    /// The label takes the free space on the left and the switch sits at the right edge of the row, the
    /// same way the web UI lays it out (<c>*,Auto</c>). The thumb slides with a transition, and every
    /// animated property (margin, brushes) is set by styles below, never as a local value here: a local
    /// value outranks a style setter, which is exactly why the thumb used to stay frozen.
    /// </summary>
    internal static IControlTemplate SwitchTemplate() => new FuncControlTemplate<CheckBox>((cb, scope) =>
    {
        var thumb = new Border
        {
            Name = "SwitchThumb",
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(7),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Transitions = new Transitions
            {
                new ThicknessTransition { Property = Layoutable.MarginProperty, Duration = TimeSpan.FromMilliseconds(160), Easing = new CubicEaseOut() },
                new BrushTransition { Property = Border.BackgroundProperty, Duration = TimeSpan.FromMilliseconds(160) },
            },
        };
        var track = new Border
        {
            Name = "SwitchTrack",
            Width = 36,
            Height = 20,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Child = thumb,
        };
        var content = new ContentPresenter
        {
            Name = "PART_ContentPresenter",
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Left,
            RecognizesAccessKey = true,
            [!ContentPresenter.ContentProperty] = cb[!ContentControl.ContentProperty],
            [!ContentPresenter.ContentTemplateProperty] = cb[!ContentControl.ContentTemplateProperty],
            [!ContentPresenter.MarginProperty] = cb[!TemplatedControl.PaddingProperty],
            [!ContentPresenter.ForegroundProperty] = cb[!TemplatedControl.ForegroundProperty],
        };
        content.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        var root = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Background = Brushes.Transparent,
        };
        Grid.SetColumn(content, 0);
        Grid.SetColumn(track, 1);
        root.Children.Add(track);
        root.Children.Add(content);
        scope.Register("SwitchTrack", track);
        scope.Register("SwitchThumb", thumb);
        scope.Register("PART_ContentPresenter", content);
        return root;
    });

    // ── Global styles ──
    public static void ApplyStyles(Application app)
    {
        app.RequestedThemeVariant = ThemeVariant.Dark;
        app.Styles.Add(new FluentTheme());
        // grey instead of the system's blue accent (check boxes, focus, selection)
        foreach (var (k, c) in new[] { ("SystemAccentColor", "#C3C6D7"), ("SystemAccentColorDark1", "#A9ADC2"), ("SystemAccentColorDark2", "#8E93AC"), ("SystemAccentColorDark3", "#6E738D"),
                                       ("SystemAccentColorLight1", "#CFD2E0"), ("SystemAccentColorLight2", "#DCE0F0"), ("SystemAccentColorLight3", "#ECEEF7") })
            app.Resources[k] = Color.Parse(c);
        var s = new Styles();

        void Add(Func<Selector, Selector> sel, params (AvaloniaProperty p, object v)[] setters)
        {
            var st = new Style(sel);
            foreach (var (p, v) in setters) st.Setters.Add(new Setter(p, v));
            s.Add(st);
        }

        Add(x => x.OfType<TextBlock>(), (TextBlock.FontFamilyProperty, Sans));
        Add(x => x.OfType<TextBox>(),
            (TemplatedControl.BackgroundProperty, Code), (TemplatedControl.BorderBrushProperty, Edge2),
            (TemplatedControl.ForegroundProperty, Text), (TemplatedControl.CornerRadiusProperty, new CornerRadius(8)),
            (TemplatedControl.FontSizeProperty, 13.0), (TemplatedControl.PaddingProperty, new Thickness(10, 7)),
            (TextBox.CaretBrushProperty, Accent), (TextBox.SelectionBrushProperty, AccentLine),
            (TextBox.SelectionForegroundBrushProperty, Text));
        Add(x => x.OfType<TextBox>().Class(":disabled"),
            (TemplatedControl.ForegroundProperty, Text3), (Visual.OpacityProperty, 0.55));
        Add(x => x.OfType<SelectableTextBlock>(),
            (SelectableTextBlock.SelectionBrushProperty, AccentLine),
            (SelectableTextBlock.SelectionForegroundBrushProperty, Text));

        // text boxes: no Fluent accent underline, a quiet focus border instead
        foreach (var state in new[] { ":focus", ":pointerover" })
            Add(x => x.OfType<TextBox>().Class(state).Template().OfType<Border>().Name("PART_BorderElement"),
                (Border.BackgroundProperty, Code), (Border.BorderBrushProperty, state == ":focus" ? AccentLine : Edge2), (Border.BorderThicknessProperty, new Thickness(1)));
        foreach (var state in new[] { "", ":focus", ":pointerover" })
            Add(x => (state.Length > 0 ? x.OfType<TextBox>().Class("bare").Class(state) : x.OfType<TextBox>().Class("bare")).Template().OfType<Border>().Name("PART_BorderElement"),
                (Border.BackgroundProperty, Brushes.Transparent), (Border.BorderThicknessProperty, new Thickness(0)));

        // default button
        Add(x => x.OfType<Button>(),
            (TemplatedControl.BackgroundProperty, Surface2), (TemplatedControl.ForegroundProperty, Text),
            (TemplatedControl.BorderBrushProperty, Edge2), (TemplatedControl.BorderThicknessProperty, new Thickness(1)),
            (TemplatedControl.CornerRadiusProperty, new CornerRadius(8)), (TemplatedControl.PaddingProperty, new Thickness(12, 6)),
            (TemplatedControl.FontSizeProperty, 13.0), (InputElement.CursorProperty, new Cursor(StandardCursorType.Hand)));
        Add(x => x.OfType<Button>().Class(":pointerover").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, Hover), (ContentPresenter.BorderBrushProperty, Edge2), (ContentPresenter.ForegroundProperty, Text));
        Add(x => x.OfType<Button>().Class(":pressed").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, Surface), (ContentPresenter.BorderBrushProperty, Text3), (ContentPresenter.ForegroundProperty, Text));
        Add(x => x.OfType<Button>().Class(":disabled"),
            (Visual.OpacityProperty, 0.45), (InputElement.CursorProperty, new Cursor(StandardCursorType.Arrow)));
        Add(x => x.OfType<Button>().Class(":disabled").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, Surface2), (ContentPresenter.BorderBrushProperty, Edge), (ContentPresenter.ForegroundProperty, Text3));

        // primary
        Add(x => x.OfType<Button>().Class("primary"),
            (TemplatedControl.BackgroundProperty, Accent), (TemplatedControl.ForegroundProperty, AccentInk),
            (TemplatedControl.BorderThicknessProperty, new Thickness(0)), (TemplatedControl.FontWeightProperty, FontWeight.SemiBold));
        Add(x => x.OfType<Button>().Class("primary").Class(":pointerover").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, AccentHi), (ContentPresenter.ForegroundProperty, AccentInk));
        Add(x => x.OfType<Button>().Class("primary").Class(":pressed").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, AccentBg), (ContentPresenter.BorderBrushProperty, Accent),
            (ContentPresenter.BorderThicknessProperty, new Thickness(1)), (ContentPresenter.ForegroundProperty, Accent));
        Add(x => x.OfType<Button>().Class("primary").Class(":disabled").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, Edge2), (ContentPresenter.ForegroundProperty, Text3));

        // danger
        Add(x => x.OfType<Button>().Class("danger"),
            (TemplatedControl.BackgroundProperty, RedBg), (TemplatedControl.ForegroundProperty, Red), (TemplatedControl.BorderBrushProperty, RedLine));
        Add(x => x.OfType<Button>().Class("danger").Class(":pointerover").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, DangerHover), (ContentPresenter.ForegroundProperty, Red), (ContentPresenter.BorderBrushProperty, RedLine));
        Add(x => x.OfType<Button>().Class("danger").Class(":pressed").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, RedBg), (ContentPresenter.ForegroundProperty, Red), (ContentPresenter.BorderBrushProperty, Red));
        Add(x => x.OfType<Button>().Class("danger").Class(":disabled").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, RedBg), (ContentPresenter.ForegroundProperty, Red), (ContentPresenter.BorderBrushProperty, RedLine));

        // flat / nav / icon
        foreach (var cls in new[] { "flat", "nav", "icon", "link" })
        {
            Add(x => x.OfType<Button>().Class(cls),
                (TemplatedControl.BackgroundProperty, Brushes.Transparent), (TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                (TemplatedControl.ForegroundProperty, Text2));
            Add(x => x.OfType<Button>().Class(cls).Class(":pointerover").Template().OfType<ContentPresenter>(),
                (ContentPresenter.BackgroundProperty, cls == "link" ? (IBrush)Brushes.Transparent : Hover), (ContentPresenter.ForegroundProperty, Text));
            Add(x => x.OfType<Button>().Class(cls).Class(":pressed").Template().OfType<ContentPresenter>(),
                (ContentPresenter.BackgroundProperty, cls == "link" ? (IBrush)Brushes.Transparent : Surface2), (ContentPresenter.ForegroundProperty, Text));
            Add(x => x.OfType<Button>().Class(cls).Class(":disabled").Template().OfType<ContentPresenter>(),
                (ContentPresenter.BackgroundProperty, Brushes.Transparent), (ContentPresenter.ForegroundProperty, Text3));
        }
        Add(x => x.OfType<Button>().Class("nav"),
            (TemplatedControl.PaddingProperty, new Thickness(10, 7)), (ContentControl.HorizontalContentAlignmentProperty, HorizontalAlignment.Left),
            (Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Stretch));
        Add(x => x.OfType<Button>().Class("nav").Class("active"), (TemplatedControl.BackgroundProperty, Surface2), (TemplatedControl.ForegroundProperty, Text));
        // editor-style tabs: a cyan line under the active one
        Add(x => x.OfType<Button>().Class("tab"),
            (TemplatedControl.BackgroundProperty, Brushes.Transparent), (TemplatedControl.BorderBrushProperty, Brushes.Transparent),
            (TemplatedControl.BorderThicknessProperty, new Thickness(0, 0, 0, 2)), (TemplatedControl.CornerRadiusProperty, new CornerRadius(0)),
            (TemplatedControl.PaddingProperty, new Thickness(10, 6)), (TemplatedControl.ForegroundProperty, Text3),
            (TemplatedControl.FontFamilyProperty, Mono), (TemplatedControl.FontSizeProperty, 11.5));
        Add(x => x.OfType<Button>().Class("tab").Class(":pointerover").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, Hover), (ContentPresenter.ForegroundProperty, Text), (ContentPresenter.BorderBrushProperty, Brushes.Transparent));
        Add(x => x.OfType<Button>().Class("tab").Class(":pressed").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, Surface2), (ContentPresenter.ForegroundProperty, Text), (ContentPresenter.BorderBrushProperty, Brushes.Transparent));
        Add(x => x.OfType<Button>().Class("tab").Class(":disabled").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, Brushes.Transparent), (ContentPresenter.ForegroundProperty, Text3));
        Add(x => x.OfType<Button>().Class("tab").Class("active"), (TemplatedControl.BorderBrushProperty, Accent), (TemplatedControl.ForegroundProperty, Text));
        Add(x => x.OfType<Button>().Class("tab").Class("active").Class(":pointerover").Template().OfType<ContentPresenter>(), (ContentPresenter.BorderBrushProperty, Accent));
        Add(x => x.OfType<Button>().Class("tab").Class("active").Class(":pressed").Template().OfType<ContentPresenter>(), (ContentPresenter.BorderBrushProperty, Accent));
        Add(x => x.OfType<Button>().Class("link"), (TemplatedControl.PaddingProperty, new Thickness(4, 2)), (TemplatedControl.FontSizeProperty, 12.0), (TemplatedControl.CornerRadiusProperty, new CornerRadius(RadiusPill)));
        Add(x => x.OfType<Button>().Class("flat"), (TemplatedControl.CornerRadiusProperty, new CornerRadius(RadiusButton)));
        Add(x => x.OfType<Button>().Class("icon"), (TemplatedControl.CornerRadiusProperty, new CornerRadius(RadiusButton)));

        // B25: render CheckBox controls as 36x20 switches while preserving native IsChecked / IsCheckedChanged
        // and keyboard semantics. The track colour, its border and the thumb offset come from these styles only,
        // so the :checked state can slide the thumb through the Transitions set in the template. The check box
        // stretches across its row: the label stays left, the switch lands on the right edge like in the web UI.
        Add(x => x.OfType<CheckBox>(),
            (TemplatedControl.TemplateProperty, SwitchTemplate()),
            (TemplatedControl.ForegroundProperty, Text), (TemplatedControl.FontSizeProperty, 13.0),
            (TemplatedControl.PaddingProperty, new Thickness(0, 0, 12, 0)),
            (TemplatedControl.MinHeightProperty, 30.0),
            (Layoutable.HorizontalAlignmentProperty, HorizontalAlignment.Stretch),
            (InputElement.CursorProperty, new Cursor(StandardCursorType.Hand)));
        Add(x => x.OfType<CheckBox>().Template().OfType<Border>().Name("SwitchTrack"),
            (Border.BackgroundProperty, Surface2), (Border.BorderBrushProperty, Edge2));
        Add(x => x.OfType<CheckBox>().Template().OfType<Border>().Name("SwitchThumb"),
            (Layoutable.MarginProperty, new Thickness(2, 0, 0, 0)), (Border.BackgroundProperty, Text));
        Add(x => x.OfType<CheckBox>().Class(":pointerover").Template().OfType<Border>().Name("SwitchTrack"),
            (Border.BorderBrushProperty, Text3));
        Add(x => x.OfType<CheckBox>().Class(":pressed").Template().OfType<Border>().Name("SwitchTrack"),
            (Border.BackgroundProperty, Hover), (Border.BorderBrushProperty, Text2));
        Add(x => x.OfType<CheckBox>().Class(":checked").Template().OfType<Border>().Name("SwitchTrack"),
            (Border.BackgroundProperty, Accent), (Border.BorderBrushProperty, Accent));
        Add(x => x.OfType<CheckBox>().Class(":checked").Template().OfType<Border>().Name("SwitchThumb"),
            (Layoutable.MarginProperty, new Thickness(18, 0, 0, 0)), (Border.BackgroundProperty, AccentInk));
        Add(x => x.OfType<CheckBox>().Class(":checked").Class(":pointerover").Template().OfType<Border>().Name("SwitchTrack"),
            (Border.BackgroundProperty, AccentHi), (Border.BorderBrushProperty, AccentHi));
        Add(x => x.OfType<CheckBox>().Class(":checked").Class(":pointerover").Template().OfType<Border>().Name("SwitchThumb"),
            (Border.BackgroundProperty, AccentInk));
        Add(x => x.OfType<CheckBox>().Class(":checked").Class(":pressed").Template().OfType<Border>().Name("SwitchTrack"),
            (Border.BackgroundProperty, AccentBg), (Border.BorderBrushProperty, Accent));
        Add(x => x.OfType<CheckBox>().Class(":indeterminate").Template().OfType<Border>().Name("SwitchTrack"),
            (Border.BackgroundProperty, AccentBg), (Border.BorderBrushProperty, Accent));
        Add(x => x.OfType<CheckBox>().Class(":indeterminate").Template().OfType<Border>().Name("SwitchThumb"),
            (Layoutable.MarginProperty, new Thickness(10, 0, 0, 0)), (Border.BackgroundProperty, Accent));
        Add(x => x.OfType<CheckBox>().Class(":focus-visible").Template().OfType<Border>().Name("SwitchTrack"),
            (Border.BorderBrushProperty, AccentLine));
        Add(x => x.OfType<CheckBox>().Class(":disabled"),
            (TemplatedControl.ForegroundProperty, Text3), (Visual.OpacityProperty, 0.55),
            (InputElement.CursorProperty, new Cursor(StandardCursorType.Arrow)));
        Add(x => x.OfType<ComboBox>(), (TemplatedControl.ForegroundProperty, Text), (TemplatedControl.FontSizeProperty, 13.0),
            (TemplatedControl.BackgroundProperty, Code), (TemplatedControl.BorderBrushProperty, Edge2), (TemplatedControl.CornerRadiusProperty, new CornerRadius(8)));

        // P-19: drop-downs follow the palette instead of Fluent's fixed greys. The closed box comes from
        // the setters above; these resources cover the popup, its items and the arrow, so switching a
        // theme preset repaints the lists too (the brushes are the shared mutable palette ones).
        app.Resources["ComboBoxForeground"] = Text;
        app.Resources["ComboBoxForegroundFocused"] = Text;
        app.Resources["ComboBoxForegroundFocusedPressed"] = Text;
        app.Resources["ComboBoxForegroundDisabled"] = Text3;
        app.Resources["ComboBoxBackground"] = Code;
        app.Resources["ComboBoxBackgroundPointerOver"] = Surface;
        app.Resources["ComboBoxBackgroundPressed"] = Surface2;
        app.Resources["ComboBoxBackgroundDisabled"] = Surface;
        app.Resources["ComboBoxBorderBrush"] = Edge2;
        app.Resources["ComboBoxBorderBrushPointerOver"] = Edge2;
        app.Resources["ComboBoxBorderBrushPressed"] = Text3;
        app.Resources["ComboBoxBorderBrushDisabled"] = Edge;
        app.Resources["ComboBoxBackgroundBorderBrushFocused"] = AccentLine;
        app.Resources["ComboBoxPlaceHolderForeground"] = Text3;
        app.Resources["ComboBoxPlaceHolderForegroundFocusedPressed"] = Text3;
        app.Resources["ComboBoxDropDownGlyphForeground"] = Text3;
        app.Resources["ComboBoxDropDownGlyphForegroundFocused"] = Text2;
        app.Resources["ComboBoxDropDownGlyphForegroundFocusedPressed"] = Text2;
        app.Resources["ComboBoxDropDownGlyphForegroundDisabled"] = Edge2;
        app.Resources["ComboBoxDropDownBackground"] = Surface;
        app.Resources["ComboBoxDropDownBorderBrush"] = Edge2;
        app.Resources["ComboBoxDropdownBorderThickness"] = new Thickness(1);
        app.Resources["ComboBoxDropdownBorderPadding"] = new Thickness(4);
        app.Resources["ComboBoxDropdownContentMargin"] = new Thickness(0);
        app.Resources["ComboBoxItemForeground"] = Text;
        app.Resources["ComboBoxItemBackground"] = Brushes.Transparent;
        app.Resources["ComboBoxItemForegroundPointerOver"] = Text;
        app.Resources["ComboBoxItemBackgroundPointerOver"] = Hover;
        app.Resources["ComboBoxItemForegroundPressed"] = Text;
        app.Resources["ComboBoxItemBackgroundPressed"] = Hover;
        app.Resources["ComboBoxItemForegroundDisabled"] = Text3;
        app.Resources["ComboBoxItemBackgroundDisabled"] = Brushes.Transparent;
        app.Resources["ComboBoxItemForegroundSelected"] = Text;
        app.Resources["ComboBoxItemBackgroundSelected"] = AccentBg;
        app.Resources["ComboBoxItemForegroundSelectedPointerOver"] = Text;
        app.Resources["ComboBoxItemBackgroundSelectedPointerOver"] = AccentBg;
        app.Resources["ComboBoxItemForegroundSelectedPressed"] = Text;
        app.Resources["ComboBoxItemBackgroundSelectedPressed"] = AccentBg;
        app.Resources["ComboBoxItemForegroundSelectedDisabled"] = Text3;
        app.Resources["ComboBoxItemBackgroundSelectedDisabled"] = AccentBg;
        app.Resources["ComboBoxItemThemePadding"] = new Thickness(10, 6);
        app.Resources["ComboBoxMinHeight"] = 34.0;
        app.Resources["OverlayCornerRadius"] = new CornerRadius(10);
        Add(x => x.OfType<ComboBoxItem>(), (TemplatedControl.CornerRadiusProperty, new CornerRadius(6)));

        // P-17: own thin scrollbars. AllowAutoHide=false keeps the bar in its own 7 px gutter, so it never
        // covers text; the palette brushes are shared, so a theme preset repaints the bar as well.
        app.Resources["ScrollBarSize"] = 7.0;
        app.Resources["ScrollBarPanningThumbBackground"] = Edge2;
        app.Resources["ScrollBarThumbFillPointerOver"] = Text3;
        app.Resources["ScrollBarThumbFillPressed"] = Text2;
        app.Resources["ScrollBarThumbFillDisabled"] = Edge;
        app.Resources["ScrollBarBackground"] = Brushes.Transparent;
        app.Resources["ScrollBarBackgroundPointerOver"] = Brushes.Transparent;
        app.Resources["ScrollBarTrackFill"] = Brushes.Transparent;
        app.Resources["ScrollBarTrackFillPointerOver"] = Hover;
        app.Resources["ScrollBarTrackStroke"] = Brushes.Transparent;
        app.Resources["ScrollBarTrackStrokePointerOver"] = Brushes.Transparent;
        app.Resources["ScrollBarTrackBorderThemeThickness"] = 0.0;
        // Fluent shrinks the thumb to a hairline until the pointer is over the bar; keep one calm width
        app.Resources["VerticalSmallScrollThumbScaleTransform"] = TransformOperations.Parse("scaleX(1)");
        app.Resources["HorizontalSmallScrollThumbScaleTransform"] = TransformOperations.Parse("scaleY(1)");
        Add(x => x.OfType<ScrollViewer>(), (ScrollViewer.AllowAutoHideProperty, false));
        Add(x => x.OfType<ScrollBar>(), (InputElement.CursorProperty, new Cursor(StandardCursorType.Arrow)));
        Add(x => x.OfType<ScrollBar>().Template().OfType<Thumb>(), (TemplatedControl.CornerRadiusProperty, new CornerRadius(4)));
        Add(x => x.OfType<ScrollBar>().Class(":vertical").Template().OfType<Thumb>(), (Layoutable.MinWidthProperty, 7.0), (Layoutable.MinHeightProperty, 24.0));
        Add(x => x.OfType<ScrollBar>().Class(":horizontal").Template().OfType<Thumb>(), (Layoutable.MinHeightProperty, 7.0), (Layoutable.MinWidthProperty, 24.0));
        Add(x => x.OfType<ToolTip>(), (TemplatedControl.BackgroundProperty, Surface2), (TemplatedControl.ForegroundProperty, Text), (TemplatedControl.BorderBrushProperty, Edge2));
        Add(x => x.OfType<FlyoutPresenter>(), (TemplatedControl.BackgroundProperty, Surface), (TemplatedControl.BorderBrushProperty, Edge2),
            (TemplatedControl.CornerRadiusProperty, new CornerRadius(10)), (TemplatedControl.PaddingProperty, new Thickness(6)));

        // B23: theme MenuFlyoutPresenter, ContextMenu, MenuItem and GridSplitter using the shared palette brushes.
        app.Resources["MenuFlyoutPresenterBackground"] = Surface;
        app.Resources["MenuFlyoutPresenterBorderBrush"] = Edge2;
        app.Resources["MenuFlyoutPresenterBorderThemeThickness"] = new Thickness(1);
        app.Resources["MenuFlyoutPresenterThemePadding"] = new Thickness(4);
        app.Resources["MenuFlyoutItemForeground"] = Text;
        app.Resources["MenuFlyoutItemBackground"] = Brushes.Transparent;
        app.Resources["MenuFlyoutItemForegroundPointerOver"] = Text;
        app.Resources["MenuFlyoutItemBackgroundPointerOver"] = Hover;
        app.Resources["MenuFlyoutItemForegroundPressed"] = Text;
        app.Resources["MenuFlyoutItemBackgroundPressed"] = Surface2;
        app.Resources["MenuFlyoutItemForegroundDisabled"] = Text3;
        app.Resources["MenuFlyoutItemBackgroundDisabled"] = Brushes.Transparent;
        app.Resources["MenuFlyoutSubItemForeground"] = Text;
        app.Resources["MenuFlyoutSubItemForegroundPointerOver"] = Text;
        app.Resources["MenuFlyoutSubItemBackgroundPointerOver"] = Hover;
        app.Resources["MenuFlyoutSubItemForegroundPressed"] = Text;
        app.Resources["MenuFlyoutSubItemBackgroundPressed"] = Surface2;
        app.Resources["MenuFlyoutSubItemForegroundDisabled"] = Text3;
        app.Resources["MenuFlyoutSeparatorBackground"] = Edge;
        Add(x => x.OfType<MenuFlyoutPresenter>(),
            (TemplatedControl.BackgroundProperty, Surface), (TemplatedControl.BorderBrushProperty, Edge2),
            (TemplatedControl.BorderThicknessProperty, new Thickness(1)), (TemplatedControl.CornerRadiusProperty, new CornerRadius(10)),
            (TemplatedControl.PaddingProperty, new Thickness(4)));
        Add(x => x.OfType<ContextMenu>(),
            (TemplatedControl.BackgroundProperty, Surface), (TemplatedControl.BorderBrushProperty, Edge2),
            (TemplatedControl.BorderThicknessProperty, new Thickness(1)), (TemplatedControl.CornerRadiusProperty, new CornerRadius(10)),
            (TemplatedControl.PaddingProperty, new Thickness(4)), (TemplatedControl.ForegroundProperty, Text));
        Add(x => x.OfType<MenuItem>(),
            (TemplatedControl.ForegroundProperty, Text), (TemplatedControl.BackgroundProperty, Brushes.Transparent),
            (TemplatedControl.CornerRadiusProperty, new CornerRadius(6)), (TemplatedControl.PaddingProperty, new Thickness(10, 6)),
            (TemplatedControl.FontSizeProperty, 12.5));
        Add(x => x.OfType<MenuItem>().Class(":pointerover").Template().OfType<Border>().Name("PART_LayoutRoot"),
            (Border.BackgroundProperty, Hover));
        Add(x => x.OfType<MenuItem>().Class(":selected").Template().OfType<Border>().Name("PART_LayoutRoot"),
            (Border.BackgroundProperty, Hover));
        Add(x => x.OfType<MenuItem>().Class(":pressed").Template().OfType<Border>().Name("PART_LayoutRoot"),
            (Border.BackgroundProperty, Surface2));
        Add(x => x.OfType<MenuItem>().Class(":disabled"),
            (TemplatedControl.ForegroundProperty, Text3), (Visual.OpacityProperty, 0.55));

        Add(x => x.OfType<GridSplitter>(),
            (TemplatedControl.BackgroundProperty, Edge));
        Add(x => x.OfType<GridSplitter>().Class(":pointerover").Template().OfType<Border>(),
            (Border.BackgroundProperty, AccentLine));
        Add(x => x.OfType<GridSplitter>().Class(":pressed").Template().OfType<Border>(),
            (Border.BackgroundProperty, Accent));

        app.Styles.Add(s);
    }

    public static readonly (string id, string label)[] ThemePresetList =
    {
        ("keyless", "Keyless (#C3C6D7)"),
        ("mono", "Pure Monochrome"),
        ("slate", "Midnight Slate"),
        ("light", "Light / Paper"),
        ("hc", "High Contrast"),
        ("nord", "Nord"),
        ("catppuccin", "Catppuccin Mocha"),
    };

    static void SetBrush(IBrush b, string hex)
    {
        if (b is SolidColorBrush sb && TryParseColor(hex, out var c)) sb.Color = c;
    }

    static bool TryParseColor(string raw, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim();
        if (s.StartsWith('#')) return Color.TryParse(s, out color);
        var m = System.Text.RegularExpressions.Regex.Match(s, @"^rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)(?:\s*,\s*([0-9.]+))?\s*\)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success) return false;
        byte r = (byte)Math.Clamp(int.Parse(m.Groups[1].Value), 0, 255);
        byte g = (byte)Math.Clamp(int.Parse(m.Groups[2].Value), 0, 255);
        byte bl = (byte)Math.Clamp(int.Parse(m.Groups[3].Value), 0, 255);
        byte a = 255;
        if (m.Groups[4].Success && double.TryParse(m.Groups[4].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var af))
            a = (byte)Math.Clamp((int)Math.Round(af * 255), 0, 255);
        color = Color.FromArgb(a, r, g, bl);
        return true;
    }

    public static bool IsLightTheme { get; private set; }

    static Color MixColor(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Clamp((int)Math.Round(a.R + (b.R - a.R) * t), 0, 255),
        (byte)Math.Clamp((int)Math.Round(a.G + (b.G - a.G) * t), 0, 255),
        (byte)Math.Clamp((int)Math.Round(a.B + (b.B - a.B) * t), 0, 255));

    static string HexOf(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    static double LumOf(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;

    public static Dictionary<string, string> ResolveThemeVars(string preset, string customCss = null, bool useSystemAccent = false, string systemAccentHex = null)
    {
        var p = (preset ?? "keyless").Trim().ToLowerInvariant();
        var vars = p switch
        {
            "mono" => new Dictionary<string, string> { ["bg"] = "#000000", ["side"] = "#050506", ["panel"] = "#0C0C0E", ["panel2"] = "#161618", ["term"] = "#060607", ["hover"] = "#1F1F23", ["edge"] = "#1A1A1E", ["edge2"] = "#2B2B31", ["text"] = "#F5F5F7", ["muted"] = "#A3A3AD", ["faint"] = "#82828D", ["accent"] = "#F5F5F7", ["accent-hi"] = "#FFFFFF", ["accent-ink"] = "#050506", ["accent-bg"] = "#141416", ["accent-line"] = "#34343A", ["ok"] = "#3FD68A", ["warn"] = "#F5B83D", ["bad"] = "#F47272" },
            "slate" => new Dictionary<string, string> { ["bg"] = "#0B0F17", ["side"] = "#0E141F", ["panel"] = "#141B29", ["panel2"] = "#1C2538", ["term"] = "#090D14", ["hover"] = "#243047", ["edge"] = "#1E293B", ["edge2"] = "#334155", ["text"] = "#E6EDF7", ["muted"] = "#94A3B8", ["faint"] = "#8093AC", ["accent"] = "#7DD3FC", ["accent-hi"] = "#BAE6FD", ["accent-ink"] = "#08101A", ["accent-bg"] = "#102133", ["accent-line"] = "#264666", ["ok"] = "#34D399", ["warn"] = "#FBBF24", ["bad"] = "#F87171" },
            "light" => new Dictionary<string, string> { ["bg"] = "#F6F6F8", ["side"] = "#EDEDF0", ["panel"] = "#FFFFFF", ["panel2"] = "#E6E7EC", ["term"] = "#F2F3F6", ["hover"] = "#DCDDE5", ["edge"] = "#DCDDE4", ["edge2"] = "#C5C7D2", ["text"] = "#111216", ["muted"] = "#525560", ["faint"] = "#626673", ["accent"] = "#4B5268", ["accent-hi"] = "#343949", ["accent-ink"] = "#FFFFFF", ["accent-bg"] = "#E8EAF0", ["accent-line"] = "#B7BCCB", ["ok"] = "#15803D", ["warn"] = "#B45309", ["bad"] = "#DC2626" },
            "hc" => new Dictionary<string, string> { ["bg"] = "#000000", ["side"] = "#000000", ["panel"] = "#0A0A0A", ["panel2"] = "#161616", ["term"] = "#000000", ["hover"] = "#262626", ["edge"] = "#4A4A4A", ["edge2"] = "#7A7A7A", ["text"] = "#FFFFFF", ["muted"] = "#E4E4E7", ["faint"] = "#A1A1AA", ["accent"] = "#FFD60A", ["accent-hi"] = "#FFE44D", ["accent-ink"] = "#000000", ["accent-bg"] = "#1F1A00", ["accent-line"] = "#806B00", ["ok"] = "#4ADE80", ["warn"] = "#FACC15", ["bad"] = "#FF6B6B" },
            "nord" => new Dictionary<string, string> { ["bg"] = "#242933", ["side"] = "#2E3440", ["panel"] = "#3B4252", ["panel2"] = "#434C5E", ["term"] = "#20242D", ["hover"] = "#4C566A", ["edge"] = "#3B4252", ["edge2"] = "#4C566A", ["text"] = "#ECEFF4", ["muted"] = "#D8DEE9", ["faint"] = "#A8C2DC", ["accent"] = "#88C0D0", ["accent-hi"] = "#8FBCBB", ["accent-ink"] = "#1D222B", ["accent-bg"] = "#2C3A47", ["accent-line"] = "#4C6A7B", ["ok"] = "#A3BE8C", ["warn"] = "#EBCB8B", ["bad"] = "#BF616A" },
            "catppuccin" => new Dictionary<string, string> { ["bg"] = "#11111B", ["side"] = "#181825", ["panel"] = "#1E1E2E", ["panel2"] = "#313244", ["term"] = "#11111B", ["hover"] = "#45475A", ["edge"] = "#313244", ["edge2"] = "#45475A", ["text"] = "#CDD6F4", ["muted"] = "#A6ADC8", ["faint"] = "#9A9EB8", ["accent"] = "#B4BEFE", ["accent-hi"] = "#CBA6F7", ["accent-ink"] = "#11111B", ["accent-bg"] = "#23253A", ["accent-line"] = "#4B507A", ["ok"] = "#A6E3A1", ["warn"] = "#F9E2AF", ["bad"] = "#F38BA8" },
            _ => new Dictionary<string, string> { ["bg"] = "#060608", ["side"] = "#09090C", ["panel"] = "#111115", ["panel2"] = "#18181E", ["term"] = "#070709", ["hover"] = "#22222A", ["edge"] = "#1F1F26", ["edge2"] = "#2E2E38", ["text"] = "#F5F5F7", ["muted"] = "#A1A1AD", ["faint"] = "#838390", ["accent"] = "#C3C6D7", ["accent-hi"] = "#DCE0F0", ["accent-ink"] = "#07080D", ["accent-bg"] = "#14151D", ["accent-line"] = "#2E3142", ["ok"] = "#3FD68A", ["warn"] = "#F5B83D", ["bad"] = "#F47272" },
        };

        // Parse :root { --name: value; } overrides from customCss so Desktop mirrors Web CSS tokens
        if (!string.IsNullOrWhiteSpace(customCss))
        {
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(customCss, @"--([a-zA-Z0-9_-]+)\s*:\s*([^;}\r\n]+)"))
            {
                var k = m.Groups[1].Value.ToLowerInvariant();
                var v = m.Groups[2].Value.Trim();
                if (TryParseColor(v, out _)) vars[k] = v;
            }
        }

        if (useSystemAccent)
        {
            var sysHex = !string.IsNullOrWhiteSpace(systemAccentHex) ? systemAccentHex : null;
            if (sysHex == null && Application.Current?.PlatformSettings?.GetColorValues() is { } cv)
                sysHex = HexOf(cv.AccentColor1);
            if (!string.IsNullOrWhiteSpace(sysHex) && TryParseColor(sysHex, out var ac) && TryParseColor(vars["bg"], out var bgc))
            {
                var light = LumOf(bgc) > 0.55;
                vars["accent"] = HexOf(ac);
                vars["accent-hi"] = HexOf(MixColor(ac, light ? Colors.Black : Colors.White, 0.2));
                vars["accent-bg"] = HexOf(MixColor(bgc, ac, light ? 0.12 : 0.16));
                vars["accent-line"] = HexOf(MixColor(bgc, ac, 0.36));
                vars["accent-ink"] = LumOf(ac) > 0.45 ? "#07080D" : "#FFFFFF";
            }
        }

        return vars;
    }

    public static void ApplyTheme(string preset, string customCss = null, bool useSystemAccent = false, string systemAccentHex = null)
    {
        var vars = ResolveThemeVars(preset, customCss, useSystemAccent, systemAccentHex);

        SetBrush(Bg, vars["bg"]);
        SetBrush(Side, vars["side"]);
        SetBrush(Surface, vars["panel"]);
        SetBrush(Surface2, vars["panel2"]);
        SetBrush(Code, vars["term"]);
        SetBrush(Hover, vars.GetValueOrDefault("hover", vars["panel2"]));
        SetBrush(Edge, vars.GetValueOrDefault("edge", vars.GetValueOrDefault("line", vars["panel2"])));
        SetBrush(Edge2, vars.GetValueOrDefault("edge2", vars.GetValueOrDefault("line2", vars["faint"])));
        SetBrush(Text, vars["text"]);
        SetBrush(Text2, vars["muted"]);
        SetBrush(Text3, vars["faint"]);
        SetBrush(Accent, vars["accent"]);
        SetBrush(AccentHi, vars.GetValueOrDefault("accent-hi", vars["accent"]));
        SetBrush(AccentInk, vars.GetValueOrDefault("accent-ink", "#07080D"));
        SetBrush(AccentBg, vars.GetValueOrDefault("accent-bg", vars["panel2"]));
        SetBrush(AccentLine, vars.GetValueOrDefault("accent-line", vars["edge2"]));
        SetBrush(Green, vars.GetValueOrDefault("ok", "#3FD68A"));
        SetBrush(Amber, vars.GetValueOrDefault("warn", "#F5B83D"));
        SetBrush(Red, vars.GetValueOrDefault("bad", "#F47272"));

        if (TryParseColor(vars["bg"], out var bgCol))
        {
            IsLightTheme = LumOf(bgCol) > 0.55;
            if (Application.Current != null)
                Application.Current.RequestedThemeVariant = IsLightTheme ? ThemeVariant.Light : ThemeVariant.Dark;
            SetBrush(VioletBg, IsLightTheme ? "#ECEEF3" : "#12131A");
            SetBrush(VioletLine, IsLightTheme ? "#D0D4E0" : "#2C2E3D");
            SetBrush(GreenBg, IsLightTheme ? "#E8F7EE" : "#08180F");
            SetBrush(GreenLine, IsLightTheme ? "#A7DFBE" : "#1B4A33");
            SetBrush(AmberBg, IsLightTheme ? "#FEF6E6" : "#1A1408");
            SetBrush(AmberLine, IsLightTheme ? "#F3D399" : "#4A3A17");
            SetBrush(RedBg, IsLightTheme ? "#FCEBEB" : "#1C0D0E");
            SetBrush(RedLine, IsLightTheme ? "#F2B6B6" : "#562528");
            SetBrush(DangerHover, IsLightTheme ? "#F7D4D4" : "#341A1C");
            SetBrush(DiffAddBg, IsLightTheme ? "#E6F6EC" : "#0A1F12");
            SetBrush(DiffDelBg, IsLightTheme ? "#FCE9E8" : "#240D10");
            SetBrush(DiffAdd, IsLightTheme ? "#166534" : "#86DFA0");
            SetBrush(DiffDel, IsLightTheme ? "#991B1B" : "#F59C95");
            Syntax.ApplyPalette(IsLightTheme);
        }
        if (Application.Current != null && TryParseColor(vars["accent"], out var accCol))
        {
            Application.Current.Resources["SystemAccentColor"] = accCol;
            Application.Current.Resources["SystemAccentColorDark1"] = MixColor(accCol, Colors.Black, 0.14);
            Application.Current.Resources["SystemAccentColorDark2"] = MixColor(accCol, Colors.Black, 0.28);
            Application.Current.Resources["SystemAccentColorDark3"] = MixColor(accCol, Colors.Black, 0.42);
            Application.Current.Resources["SystemAccentColorLight1"] = MixColor(accCol, Colors.White, 0.16);
            Application.Current.Resources["SystemAccentColorLight2"] = MixColor(accCol, Colors.White, 0.32);
            Application.Current.Resources["SystemAccentColorLight3"] = MixColor(accCol, Colors.White, 0.48);
        }
    }
}

/// <summary>Writes crashes and handled UI errors to ~/.keyless/crash.log so they can be diagnosed.</summary>
public static class CrashLog
{
    public static string PathOf => System.IO.Path.Combine(KeylessHarness.App.Home, ".keyless", "crash.log");
    static readonly object Gate = new();

    public static void Write(string where, Exception e)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathOf)!);
                var fi = new FileInfo(PathOf);
                if (fi.Exists && fi.Length > 2_000_000) fi.Delete();
                File.AppendAllText(PathOf, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}: {e}\n\n");
            }
        }
        catch { }
    }
}
