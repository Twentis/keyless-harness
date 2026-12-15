using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// B26-i in a live headless window: the floating "Quote" button over a selection (Web `#quoteBtn`).
/// Real styles, real pointer input, real overlay layer — nothing is faked, and a frame is saved for a look.
/// </summary>
public class DesktopLiveFeedQuoteTests
{
    static string Shots { get { var d = T.RepoFile("bin/b26i-check"); Directory.CreateDirectory(d); return d; } }

    /// <summary>Lets layout, timers and transitions run for <paramref name="ms"/> of real time (same as DesktopLiveTests).</summary>
    static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var render = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(8) };
        render.Tick += (_, _) => AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        render.Start();
        DispatcherTimer.RunOnce(() => frame.Continue = false, TimeSpan.FromMilliseconds(Math.Max(1, ms)));
        Dispatcher.UIThread.PushFrame(frame);
        render.Stop();
        Dispatcher.UIThread.RunJobs();
    }

    static (Window w, List<string> quoted) AgentWindow(string text)
    {
        Feed.HideQuote();
        var quoted = new List<string>();
        var cb = new FeedCallbacks { Quote = q => quoted.Add(q), Copy = _ => { } };
        var ev = new JsonObject { ["type"] = "agent", ["agent"] = "opus", ["text"] = text, ["at"] = 1 };
        var (ctrl, _) = Feed.Build(ev, cb);
        var host = new StackPanel { Width = 640 };
        host.Children.Add(ctrl);
        var w = new Window { Width = 720, Height = 460, Content = new ScrollViewer { Content = host } };
        w.Show();
        Pump(80);
        return (w, quoted);
    }

    static Button QuoteButton(Window w)
    {
        var layer = OverlayLayer.GetOverlayLayer(w);
        return layer?.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "QuoteBtn");
    }

    static Point Center(Button btn, Window w)
    {
        var c = btn.TranslatePoint(new Point(btn.Bounds.Width / 2, btn.Bounds.Height / 2), w);
        Assert.NotNull(c);
        return c!.Value;
    }

    [AvaloniaFact]
    public void B26i_a_selection_shows_the_quote_button_above_it_and_a_click_quotes_the_fragment()
    {
        var (w, quoted) = AgentWindow("Intro line\n\nHello world from the agent");
        var tb = w.GetVisualDescendants().OfType<SelectableTextBlock>().Last();
        Assert.Equal(0, tb.SelectionStart);

        tb.SelectionStart = 0;
        tb.SelectionEnd = 5; // "Hello"
        Pump(80);

        var btn = QuoteButton(w);
        Assert.NotNull(btn);
        Assert.True(btn!.IsVisible, "the button shows as soon as the selection is not empty");
        Assert.Equal(Loc.T("Quote"), btn.Content as string);

        // the second paragraph has room above it, so the button floats over its first line (Web: rect.top - 36)
        var top = btn.TranslatePoint(new Point(0, 0), w);
        var line = tb.TranslatePoint(new Point(0, 0), w);
        Assert.NotNull(top);
        Assert.NotNull(line);
        Assert.True(top!.Value.Y + btn.Bounds.Height <= line!.Value.Y + 1, $"button y {top.Value.Y} (h {btn.Bounds.Height}) should be above the text y {line.Value.Y}");

        // and it is centred over the selected words, like `#quoteBtn` (left = rect centre - half the width)
        var rects = tb.TextLayout!.HitTestTextRange(0, 5).ToList();
        var selRect = rects.Aggregate(rects[0], (acc, q) => acc.Union(q));
        var wantCenter = tb.TranslatePoint(new Point(selRect.Left + selRect.Width / 2, 0), w)!.Value.X;
        var gotCenter = top.Value.X + btn.Bounds.Width / 2;
        Assert.True(Math.Abs(gotCenter - wantCenter) < 8, $"the button is centred over the selection: {gotCenter} vs {wantCenter}");

        w.CaptureRenderedFrame()?.Save(Path.Combine(Shots, "desktop-b26i-quote.png"));
        w.MouseDown(Center(btn, w), MouseButton.Left);
        w.MouseUp(Center(btn, w), MouseButton.Left);
        Pump(60);

        Assert.Equal(new[] { "Hello" }, quoted);
        Assert.False(btn.IsVisible, "the click hides the button");
        Assert.True(string.IsNullOrEmpty(tb.SelectedText), "the highlight is cleared like in the web UI");
        w.Close();
    }

    [AvaloniaFact]
    public void B26i_over_the_first_line_the_button_drops_below_and_it_follows_the_selection()
    {
        var (w, quoted) = AgentWindow("First line of the answer\n\nSecond answer here");
        var blocks = w.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
        var first = blocks.First();
        var second = blocks.Last();

        first.SelectionStart = 0;
        first.SelectionEnd = 5; // the first line of the message: no room above, Web puts the button under it
        Pump(60);
        var btn = QuoteButton(w);
        Assert.True(btn is { IsVisible: true });
        var atFirst = btn!.TranslatePoint(new Point(0, 0), w)!.Value;
        var lineFirst = first.TranslatePoint(new Point(0, 0), w)!.Value;
        Assert.True(atFirst.Y > lineFirst.Y + 10, $"the button sits under the first line: button {atFirst.Y}, text {lineFirst.Y}");

        first.SelectionStart = first.SelectionEnd;
        second.SelectionStart = 7; // "answer"
        second.SelectionEnd = 13;
        Pump(60);
        var atSecond = btn.TranslatePoint(new Point(0, 0), w)!.Value;
        var lineSecond = second.TranslatePoint(new Point(0, 0), w)!.Value;
        Assert.True(Math.Abs(atSecond.Y - atFirst.Y) > 4, $"the button moved with the selection: y {atFirst.Y} -> {atSecond.Y}");
        Assert.True(atSecond.Y + btn.Bounds.Height <= lineSecond.Y + 1, $"it floats above its own paragraph: button {atSecond.Y}, text {lineSecond.Y}");

        second.SelectionStart = second.SelectionEnd; // dropped
        Pump(60);
        Assert.False(btn.IsVisible, "an empty selection hides the button");
        Assert.Empty(quoted);
        w.Close();
    }

    [AvaloniaFact]
    public void B26i_a_click_away_from_the_button_hides_it()
    {
        var (w, quoted) = AgentWindow("Some text to select here");
        var tb = w.GetVisualDescendants().OfType<SelectableTextBlock>().First();
        tb.SelectionStart = 0;
        tb.SelectionEnd = 4; // "Some"
        Pump(60);
        var btn = QuoteButton(w);
        Assert.True(btn is { IsVisible: true });

        w.MouseDown(new Point(12, w.Bounds.Height - 12), MouseButton.Left);
        w.MouseUp(new Point(12, w.Bounds.Height - 12), MouseButton.Left);
        Pump(60);

        Assert.False(btn!.IsVisible, "a press outside the button hides it");
        Assert.Empty(quoted);
        w.Close();
    }
}
