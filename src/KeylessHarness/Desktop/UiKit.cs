using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace KeylessHarness.Desktop;

/// <summary>Colours, fonts, vector icons and small control factories for the native desktop UI.</summary>
public static class UiKit
{
    // ── Palette (editor-style, pure black; grey for the agent, violet for you) ──
    public static readonly IBrush Bg = B("#000000");
    public static readonly IBrush Side = B("#050505");
    public static readonly IBrush Surface = B("#0C0C0C");
    public static readonly IBrush Surface2 = B("#151515");
    public static readonly IBrush Hover = B("#1E1E1E");
    public static readonly IBrush Code = B("#070707");
    public static readonly IBrush Edge = B("#1C1C1C");
    public static readonly IBrush Edge2 = B("#2A2A2A");
    public static readonly IBrush Text = B("#EDEDED");
    public static readonly IBrush Text2 = B("#A3A3A3");
    public static readonly IBrush Text3 = B("#626262");
    public static readonly IBrush Green = B("#3FD68A");
    public static readonly IBrush Blue = B("#9E9E9E");
    public static readonly IBrush Amber = B("#F5B83D");
    public static readonly IBrush Red = B("#F47272");
    public static readonly IBrush Accent = B("#BDBDBD");      // the agent (grey)
    public static readonly IBrush AccentHi = B("#DADADA");
    public static readonly IBrush AccentBg = B("#121212");
    public static readonly IBrush AccentLine = B("#333333");
    public static readonly IBrush Violet = B("#A78BFA");      // you
    public static readonly IBrush VioletBg = B("#0E0B18");
    public static readonly IBrush VioletLine = B("#2A2347");
    public static readonly IBrush AmberBg = B("#1A1408");
    public static readonly IBrush AmberLine = B("#4A3A17");
    public static readonly IBrush RedBg = B("#1C0D0E");
    public static readonly IBrush RedLine = B("#562528");
    public static readonly IBrush GreenBg = B("#08180F");
    public static readonly IBrush GreenLine = B("#1B4A33");
    public static readonly IBrush DiffAddBg = B("#0A1F12");
    public static readonly IBrush DiffDelBg = B("#240D10");
    public static readonly IBrush DiffAdd = B("#86DFA0");
    public static readonly IBrush DiffDel = B("#F59C95");
    public static readonly IBrush Backdrop = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0));

    public static readonly FontFamily Sans = new("fonts:Inter#Inter, Segoe UI, Arial");
    public static readonly FontFamily Mono = new("JetBrains Mono, Cascadia Code, Cascadia Mono, Consolas, SF Mono, Menlo, DejaVu Sans Mono, Courier New, monospace");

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
        public const string Layers = "M12 3l9 5-9 5-9-5z M3 13l9 5 9-5";
        public const string Code = "M8 7l-5 5 5 5 M16 7l5 5-5 5 M14 4l-4 16";
        public const string PanelRight = "M4 5h16a1 1 0 0 1 1 1v12a1 1 0 0 1-1 1H4a1 1 0 0 1-1-1V6a1 1 0 0 1 1-1z M15 5v14";
        public const string External = "M14 4h6v6 M20 4l-9 9 M18 14v5a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1V7a1 1 0 0 1 1-1h5";
        public const string Skip = "M5 5l9 7-9 7z M18 5v14";
        public const string Eye = "M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12z M12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z";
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
    public static TextBlock T(string text, double size = 13, IBrush fg = null, FontWeight weight = FontWeight.Normal, bool wrap = false) => new()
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

    public static SelectableTextBlock Sel(string text, double size = 13, IBrush fg = null, bool mono = false) => new()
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
            sp.Children.Add(Icon(icon, 14, cls == "primary" ? B("#04141A") : Text2));
            if (!string.IsNullOrEmpty(text)) sp.Children.Add(new TextBlock { Text = Loc.T(text), VerticalAlignment = VerticalAlignment.Center });
            content = sp;
        }
        var b = new Button { Content = content };
        if (cls != null) foreach (var c in cls.Split(' ')) b.Classes.Add(c);
        if (onClick != null) b.Click += (_, _) => Safe(onClick);
        return b;
    }

    public static Button IconBtn(string icon, string tip, Action onClick, double size = 16)
    {
        var b = new Button { Content = Icon(icon, size, Text2), Width = 32, Height = 32, Padding = new Thickness(0) };
        b.Classes.Add("icon");
        ToolTip.SetTip(b, Loc.T(tip));
        if (onClick != null) b.Click += (_, _) => Safe(onClick);
        return b;
    }

    public static Border Card(Control child, IBrush bg = null, IBrush line = null, double pad = 12, double radius = 10) => new()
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
        CornerRadius = new CornerRadius(6),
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
            CornerRadius = new CornerRadius(10),
            Child = stack,
        };
    }

    public static TextBox Input(string text = "", string watermark = "", bool password = false, bool mono = false) => new()
    {
        Text = text ?? "",
        Watermark = watermark,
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

    // ── Global styles ──
    public static void ApplyStyles(Application app)
    {
        app.RequestedThemeVariant = ThemeVariant.Dark;
        app.Styles.Add(new FluentTheme());
        // grey instead of the system's blue accent (check boxes, focus, selection)
        foreach (var (k, c) in new[] { ("SystemAccentColor", "#9E9E9E"), ("SystemAccentColorDark1", "#8A8A8A"), ("SystemAccentColorDark2", "#757575"), ("SystemAccentColorDark3", "#5E5E5E"),
                                       ("SystemAccentColorLight1", "#B0B0B0"), ("SystemAccentColorLight2", "#C4C4C4"), ("SystemAccentColorLight3", "#D6D6D6") })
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
            (TemplatedControl.FontSizeProperty, 13.0), (TemplatedControl.PaddingProperty, new Thickness(10, 7)));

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

        // primary
        Add(x => x.OfType<Button>().Class("primary"),
            (TemplatedControl.BackgroundProperty, Accent), (TemplatedControl.ForegroundProperty, B("#04141A")),
            (TemplatedControl.BorderThicknessProperty, new Thickness(0)), (TemplatedControl.FontWeightProperty, FontWeight.SemiBold));
        Add(x => x.OfType<Button>().Class("primary").Class(":pointerover").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, AccentHi), (ContentPresenter.ForegroundProperty, B("#04141A")));

        // danger
        Add(x => x.OfType<Button>().Class("danger"),
            (TemplatedControl.BackgroundProperty, RedBg), (TemplatedControl.ForegroundProperty, Red), (TemplatedControl.BorderBrushProperty, RedLine));
        Add(x => x.OfType<Button>().Class("danger").Class(":pointerover").Template().OfType<ContentPresenter>(),
            (ContentPresenter.BackgroundProperty, B("#341A1C")), (ContentPresenter.ForegroundProperty, Red), (ContentPresenter.BorderBrushProperty, RedLine));

        // flat / nav / icon
        foreach (var cls in new[] { "flat", "nav", "icon", "link" })
        {
            Add(x => x.OfType<Button>().Class(cls),
                (TemplatedControl.BackgroundProperty, Brushes.Transparent), (TemplatedControl.BorderThicknessProperty, new Thickness(0)),
                (TemplatedControl.ForegroundProperty, Text2));
            Add(x => x.OfType<Button>().Class(cls).Class(":pointerover").Template().OfType<ContentPresenter>(),
                (ContentPresenter.BackgroundProperty, cls == "link" ? (IBrush)Brushes.Transparent : Hover), (ContentPresenter.ForegroundProperty, Text));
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
        Add(x => x.OfType<Button>().Class("tab").Class("active"), (TemplatedControl.BorderBrushProperty, Accent), (TemplatedControl.ForegroundProperty, Text));
        Add(x => x.OfType<Button>().Class("tab").Class("active").Class(":pointerover").Template().OfType<ContentPresenter>(), (ContentPresenter.BorderBrushProperty, Accent));
        Add(x => x.OfType<Button>().Class("link"), (TemplatedControl.PaddingProperty, new Thickness(4, 2)), (TemplatedControl.FontSizeProperty, 12.0));
        Add(x => x.OfType<Button>().Class("flat"), (TemplatedControl.CornerRadiusProperty, new CornerRadius(10)));

        Add(x => x.OfType<CheckBox>(), (TemplatedControl.ForegroundProperty, Text), (TemplatedControl.FontSizeProperty, 13.0));
        Add(x => x.OfType<ComboBox>(), (TemplatedControl.BackgroundProperty, Code), (TemplatedControl.BorderBrushProperty, Edge2), (TemplatedControl.CornerRadiusProperty, new CornerRadius(8)));
        Add(x => x.OfType<ScrollViewer>(), (ScrollViewer.AllowAutoHideProperty, true));
        Add(x => x.OfType<ToolTip>(), (TemplatedControl.BackgroundProperty, Surface2), (TemplatedControl.ForegroundProperty, Text), (TemplatedControl.BorderBrushProperty, Edge2));
        Add(x => x.OfType<FlyoutPresenter>(), (TemplatedControl.BackgroundProperty, Surface), (TemplatedControl.BorderBrushProperty, Edge2),
            (TemplatedControl.CornerRadiusProperty, new CornerRadius(10)), (TemplatedControl.PaddingProperty, new Thickness(6)));

        app.Styles.Add(s);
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
