using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// B22: Desktop UI thread load fixes — CommandCard output throttle, MainWindow ScrollToEnd coalescing/throttle,
/// TypedView._blink stopping on hidden tabs / idle views, and Term.Poll + pane timers stopping on window close.
/// </summary>
public class DesktopUiLoadTests
{
    [Theory]
    [InlineData(false, true, true, true, false, true)]   // typing on visible attached tab -> blink
    [InlineData(false, true, true, false, true, true)]   // idle caret on visible attached Stream tab -> blink
    [InlineData(false, true, false, false, true, false)] // Stream tab hidden (another tab or hidden pane) -> DO NOT blink
    [InlineData(false, true, false, true, true, false)]  // typing on hidden tab -> DO NOT blink
    [InlineData(false, true, true, false, false, false)] // idle Code/Term tab (no idle caret) -> DO NOT blink
    [InlineData(false, false, true, true, true, false)]  // detached from visual tree -> DO NOT blink
    [InlineData(true, true, true, true, true, false)]    // stopped (window closed) -> DO NOT blink
    public void TypedView_ShouldBlink_only_when_attached_visible_not_stopped_and_active(
        bool stopped, bool attached, bool visible, bool isTyping, bool idleCaret, bool want)
    {
        Assert.Equal(want, TypedView.ShouldBlink(stopped, attached, visible, isTyping, idleCaret));
    }

    [Fact]
    public void CommandCard_throttles_output_relayout_and_flushes_on_finish()
    {
        var feed = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Feed.cs"));
        Assert.Contains("FlushIntervalMs", feed);
        Assert.Contains("readonly DispatcherTimer _flushTimer;", feed);
        Assert.Contains("if (!_scroll.IsVisible || now - _lastFlushMs >= FlushIntervalMs) FlushOutput();", feed);
        Assert.Contains("else if (!_flushTimer.IsEnabled) _flushTimer.Start();", feed);
        Assert.Contains("Root.DetachedFromVisualTree += (_, _) => _flushTimer.Stop();", feed);
        Assert.Contains("public void Finish(int code, string secs, bool killed)\n    {\n        FlushOutput();", feed.Replace("\r\n", "\n"));
    }

    [Fact]
    public void MainWindow_throttles_and_coalesces_ScrollToEnd_and_stops_timers_on_close()
    {
        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));
        Assert.Contains("readonly DispatcherTimer _tick, _scrollTimer;", mw);
        Assert.Contains("void PostFeedScrollToEnd()", mw);
        Assert.Contains("if (_scrollPosted) return;", mw);
        Assert.Contains("if (!_scrollTimer.IsEnabled) _scrollTimer.Start();", mw);
        Assert.Contains("_scrollTimer.Stop();", mw);
        Assert.Contains("_skillTimer.Stop();", mw);
        Assert.Contains("_acTimer.Stop();", mw);
        Assert.Contains("foreach (var c in _commands.Values) c.Stop();", mw);
        Assert.Contains("foreach (var p in _panes.ToList()) p.Stop();", mw);
        Assert.Contains("_livePane.SetVisible(docked);", mw);
        Assert.Contains("pane.Stop(); _panes.Remove(pane);", mw);
    }

    [Fact]
    public void Live_and_LivePane_pause_hidden_blink_and_stop_Term_Poll_on_close()
    {
        var live = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Live.cs"));
        Assert.DoesNotContain("_blink.Start();\n        _scroll.DetachedFromVisualTree", live.Replace("\r\n", "\n"));
        Assert.Contains("if (!ShouldBlink(_stopped, _attached, _visible, IsTyping, _idleCaret) || !_scroll.IsEffectivelyVisible)", live);
        Assert.Contains("public void SetVisible(bool visible)", live);
        Assert.Contains("public void Stop()", live);
        Assert.Contains("Closed += (_, _) => pane.Stop();", live);

        var pane = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/LivePane.cs"));
        Assert.Contains("_stream.SetVisible(_paneVisible && _tab == STREAM);", pane);
        Assert.Contains("_code.SetVisible(_paneVisible && _tab == CODE);", pane);
        Assert.Contains("foreach (var t in _terms) t.View.SetVisible(_paneVisible && _tab == TERM && t == _activeTerm);", pane);
        Assert.Contains("foreach (var t in _terms) { t.Poll?.Stop(); t.Poll = null; }", pane);
        Assert.Contains("if (_stopped || Host.JobOutput == null)", pane);
        Assert.Contains("if (_stopped) return;", pane);
    }
}
