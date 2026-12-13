using System;

namespace KeylessHarness.Desktop;

/// <summary>
/// B18: pure layout math for MainWindow's scaled overlay sheet and docked live pane.
/// Kept platform-free so unit tests verify narrow windows and high UI scale directly.
/// </summary>
public static class DesktopLayout
{
    public const double MainMinWidth = 300;
    public const double SplitterWidth = 4;

    /// <summary>
    /// Logical (width, maxHeight) for the overlay modal sheet inside the LayoutTransformControl.
    /// MainWindow.Bounds is in unscaled window coordinates, while _sheet lives inside _zoom (_uiScale),
    /// so Bounds must be divided by _uiScale before sizing the sheet.
    /// </summary>
    public static (double width, double maxHeight) SheetSize(double windowWidth, double windowHeight, double uiScale, double panelWidth)
    {
        var scale = Math.Clamp(uiScale > 0 ? uiScale : 1.0, 0.5, 2.0);
        var availW = Math.Max(0, windowWidth / scale);
        var availH = Math.Max(0, windowHeight / scale);

        // _sheet has Margin(24) on all sides (48 logical px total); keep at least 60 px breathing room when space permits.
        var maxW = Math.Max(200, availW - 48);
        var targetW = Math.Min(maxW, Math.Max(260, availW - 60));
        var width = Math.Min(panelWidth, targetW);
        if (availW > 48) width = Math.Min(width, availW - 48);
        width = Math.Max(160, width);

        var maxH = Math.Max(160, availH - 48);
        var maxHeight = Math.Min(maxH, Math.Max(200, availH - 60));
        return (width, maxHeight);
    }

    /// <summary>
    /// Logical (width, maxWidth) for the docked live pane column so sidebar + main + splitter + livePane
    /// never exceed the logical window width (even at MinWidth=820 or uiScale > 1).
    /// </summary>
    public static (double width, double maxWidth) LivePaneWidth(
        double windowWidth,
        double uiScale,
        bool sidebarVisible,
        double sidebarWidth,
        double preferredLiveWidth,
        double minMainWidth = MainMinWidth,
        double splitterWidth = SplitterWidth)
    {
        var pref = Math.Max(0, preferredLiveWidth);
        if (windowWidth <= 0) return (pref, double.PositiveInfinity);

        var scale = Math.Clamp(uiScale > 0 ? uiScale : 1.0, 0.5, 2.0);
        var logicalW = windowWidth / scale;
        var sideW = sidebarVisible ? Math.Max(0, sidebarWidth) : 0;
        var maxLive = Math.Max(0, logicalW - sideW - Math.Max(0, minMainWidth) - Math.Max(0, splitterWidth));
        return (Math.Min(pref, maxLive), maxLive);
    }
}
