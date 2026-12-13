using System.IO;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// B18: Desktop layout fixes — CommandCard badge overlap, FlexRow TextTrimming in headers,
/// BuildWelcome overflow, LivePane overflow at MinWidth=820, FitSheet at _uiScale > 1,
/// and narrow fixed-width ComboBoxes / code gutters.
/// </summary>
public class DesktopLayoutTests
{
    [Theory]
    [InlineData(1240, 820, 1.0, 680)]
    [InlineData(1240, 820, 1.25, 680)]
    [InlineData(1240, 820, 1.4, 760)]
    [InlineData(820, 560, 1.0, 680)]
    [InlineData(820, 560, 1.25, 680)]
    [InlineData(820, 560, 1.4, 760)]
    public void SheetSize_fits_inside_scaled_window_bounds(double winW, double winH, double scale, double panelW)
    {
        var (w, h) = DesktopLayout.SheetSize(winW, winH, scale, panelW);
        Assert.True(w <= panelW, $"sheet width {w} exceeded panelWidth {panelW}");
        Assert.True((w + 48) * scale <= winW + 0.5, $"scaled sheet width {(w + 48) * scale:F1} exceeded window {winW}");
        Assert.True((h + 48) * scale <= winH + 0.5, $"scaled sheet height {(h + 48) * scale:F1} exceeded window {winH}");
    }

    [Fact]
    public void SheetSize_uses_panel_width_when_window_is_wide()
    {
        var (w, h) = DesktopLayout.SheetSize(1600, 1000, 1.0, 540);
        Assert.Equal(540, w);
        Assert.Equal(940, h);
    }

    [Theory]
    [InlineData(820, 1.0, true, 256, 460)]
    [InlineData(900, 1.0, true, 256, 460)]
    [InlineData(820, 1.25, true, 256, 460)]
    [InlineData(820, 1.4, false, 256, 460)]
    [InlineData(1240, 1.4, true, 256, 460)]
    public void LivePaneWidth_never_overflows_window_at_MinWidth_or_high_scale(double winW, double scale, bool sideOn, double sideW, double pref)
    {
        var (w, maxW) = DesktopLayout.LivePaneWidth(winW, scale, sideOn, sideW, pref);
        Assert.True(w <= maxW);
        Assert.True(w <= pref);
        var logicalW = winW / scale;
        var total = (sideOn ? sideW : 0) + DesktopLayout.MainMinWidth + DesktopLayout.SplitterWidth + w;
        Assert.True(total <= logicalW + 0.5 || w == 0, $"total {total:F1} exceeded logical window width {logicalW:F1}");
    }

    [Fact]
    public void LivePaneWidth_restores_preferred_width_when_space_allows_or_before_layout()
    {
        var (beforeLayout, _) = DesktopLayout.LivePaneWidth(0, 1.0, true, 256, 460);
        Assert.Equal(460, beforeLayout);

        var (wide, _) = DesktopLayout.LivePaneWidth(1240, 1.0, true, 256, 460);
        Assert.Equal(460, wide);

        var (noSide, _) = DesktopLayout.LivePaneWidth(820, 1.0, false, 256, 460);
        Assert.Equal(460, noSide);

        var (narrow, _) = DesktopLayout.LivePaneWidth(820, 1.0, true, 256, 460);
        Assert.Equal(820 - 256 - DesktopLayout.MainMinWidth - DesktopLayout.SplitterWidth, narrow);
    }

    [Fact]
    public void FlexRow_gives_star_column_with_zero_MinWidth_to_flex_child_and_auto_to_others()
    {
        var left = new Border();
        var flex = new Border();
        var right = new Border();
        var grid = UiKit.FlexRow(flex, left, null, flex, right);

        Assert.Equal(3, grid.Children.Count);
        Assert.Equal(5, grid.ColumnDefinitions.Count);
        Assert.True(grid.ColumnDefinitions[0].Width.IsAuto);
        Assert.Equal(8, grid.ColumnDefinitions[1].Width.Value);
        Assert.True(grid.ColumnDefinitions[2].Width.IsStar);
        Assert.Equal(0, grid.ColumnDefinitions[2].MinWidth);
        Assert.Equal(8, grid.ColumnDefinitions[3].Width.Value);
        Assert.True(grid.ColumnDefinitions[4].Width.IsAuto);
        Assert.Equal(0, Grid.GetColumn(left));
        Assert.Equal(2, Grid.GetColumn(flex));
        Assert.Equal(4, Grid.GetColumn(right));
    }

    [Fact]
    public void CommandCard_uses_FlexRow_so_command_wraps_before_status_badge()
    {
        var src = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Feed.cs"));
        Assert.Contains("var cmdRow = FlexRow(cmd, prompt, cmd);", src);
        Assert.DoesNotContain("cmd.MaxWidth = 700;", src);
        Assert.Contains("Margin = new Thickness(10, 0, 0, 0)", src);
    }

    [Fact]
    public void Headers_use_FlexRow_for_TextTrimming_across_Desktop_files()
    {
        var feed = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Feed.cs"));
        Assert.Contains("d.Children.Add(FlexRow(t, parts.ToArray()));", feed);
        Assert.Contains("header.Children.Add(FlexRow(prevT ?? titleT,", feed);
        Assert.Contains("header.Children.Add(FlexRow(pathT,", feed);
        Assert.Contains("d.Children.Add(FlexRow(detailT ?? titleT,", feed);

        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));
        Assert.Contains("Child = FlexRow(_title, Icon(Ic.Code, 14, Accent), _title),", mw);
        Assert.Contains("top.Children.Add(FlexRow(titleTab, _showSide, titleTab));", mw);
        Assert.Contains("var stLeft = FlexRow(2, folderBtn, _stChip, folderBtn, modeBtn);", mw);

        var lp = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/LivePane.cs"));
        Assert.Contains("head.Children.Add(FlexRow(_stateText,", lp);
        Assert.Contains("head.Children.Add(FlexRow(_termTitle,", lp);
        Assert.Contains("head.Children.Add(FlexRow(_fileTitle,", lp);
        Assert.Contains("top.Children.Add(FlexRow(nm,", lp);
        Assert.Contains("_teamClaims.Children.Add(FlexRow(p,", lp);

        var panels = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Panels.cs"));
        Assert.Contains("head.Children.Add(FlexRow(nameTb,", panels);
    }

    [Fact]
    public void BuildWelcome_wraps_action_buttons_and_scrolls_vertically()
    {
        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));
        Assert.Contains("var btns = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };", mw);
        Assert.Contains("_wProj.MaxWidth = 180;", mw);
        Assert.Contains("HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,", mw);
        Assert.Contains("VerticalScrollBarVisibility = ScrollBarVisibility.Auto,", mw);
    }

    [Fact]
    public void MainWindow_wires_FitSheet_and_FitLivePane_on_resize_scale_and_sidebar()
    {
        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));
        Assert.Contains("DesktopLayout.SheetSize(Bounds.Width, Bounds.Height, _uiScale, _panel.Width)", mw);
        Assert.Contains("DesktopLayout.LivePaneWidth(Bounds.Width, _uiScale, _sidebar.IsVisible, _sidebar.Width, _liveWidth)", mw);
        Assert.Contains("SizeChanged += (_, _) => Safe(() => { FitSheet(); FitLivePane(); });", mw);
        Assert.Contains("void SetSidebar(bool on) { _sidebar.IsVisible = on; _showSide.IsVisible = !on; FitLivePane(); }", mw);
        Assert.Contains("_splitter.DragCompleted +=", mw);
    }

    [Fact]
    public void Code_and_diff_gutters_auto_expand_instead_of_fixed_narrow_width()
    {
        var live = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Live.cs"));
        Assert.DoesNotContain("new ColumnDefinitions(\"48,*\")", live);
        Assert.Contains("new ColumnDefinitions(\"Auto,*\")", live);
        Assert.Contains("MinWidth = 52", live);

        var feed = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Feed.cs"));
        Assert.DoesNotContain("Width = 52", feed);
        Assert.Contains("MinWidth = 56", feed);
    }

    [Fact]
    public void Panel_ComboBoxes_avoid_rigid_narrow_Width_that_clips_localized_labels()
    {
        var panels = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Panels.cs"));
        var matches = Regex.Matches(panels, @"new ComboBox\s*\{[^}]*\bWidth\s*=");
        Assert.Empty(matches);
    }
}
