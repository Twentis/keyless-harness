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
        return layer?.Children.OfType<Button>().FirstOrDefault(b => b.Name == "QuoteBtn");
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

        // the second paragraph has room above it: the button floats over its first line and, sitting at the
        // right edge of the message, it does not cover the words of the paragraph above
        var top = btn.TranslatePoint(new Point(0, 0), w);
        var line = tb.TranslatePoint(new Point(0, 0), w);
        Assert.NotNull(top);
        Assert.NotNull(line);
        Assert.True(top!.Value.Y + btn.Bounds.Height <= line!.Value.Y + 1, $"button y {top.Value.Y} (h {btn.Bounds.Height}) should be above the text y {line.Value.Y}");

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
    public void B26i_the_button_sits_at_the_right_edge_and_follows_the_selection_into_another_paragraph()
    {
        var (w, quoted) = AgentWindow("First line of the answer\n\nSecond answer here");
        var blocks = w.GetVisualDescendants().OfType<SelectableTextBlock>().ToList();
        var first = blocks.First();
        var second = blocks.Last();

        second.SelectionStart = 7; // "answer"
        second.SelectionEnd = 13;
        Pump(60);
        var btn = QuoteButton(w);
        Assert.True(btn is { IsVisible: true });
        var atSecond = btn!.TranslatePoint(new Point(0, 0), w)!.Value;
        var edge = second.TranslatePoint(new Point(second.Bounds.Width, 0), w)!.Value;
        Assert.True(atSecond.X + btn.Bounds.Width <= edge.X + 1, $"the button ends at the right edge: {atSecond.X + btn.Bounds.Width} vs {edge.X}");

        first.SelectionStart = 0;
        first.SelectionEnd = 5;
        Pump(60);
        var atFirst = btn.TranslatePoint(new Point(0, 0), w)!.Value;
        var lineFirst = first.TranslatePoint(new Point(0, 0), w)!.Value;
        Assert.True(Math.Abs(atFirst.Y - atSecond.Y) > 4, $"the button moved with the selection: y {atSecond.Y} -> {atFirst.Y}");
        Assert.True(Math.Abs(atFirst.Y - lineFirst.Y) < 60, $"it stays next to its own paragraph: button {atFirst.Y}, text {lineFirst.Y}");

        second.SelectionStart = second.SelectionEnd; // that paragraph loses its selection, the other keeps the button
        Pump(60);
        Assert.True(btn.IsVisible);

        first.SelectionStart = first.SelectionEnd;
        Pump(60);
        Assert.False(btn.IsVisible, "an empty selection hides the button");
        Assert.Empty(quoted);
        w.Close();
    }

    [AvaloniaFact]
    public void B26i_a_click_away_from_the_button_and_the_message_hides_it()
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

    [AvaloniaFact]
    public void B26i_200_message_feed_hooks_only_the_active_block_in_O1()
    {
        Feed.HideQuote();
        var cb = new FeedCallbacks { FontSize = () => 14.0, Quote = _ => { }, AgentColor = _ => UiKit.Accent };
        var stack = new StackPanel { Spacing = 4 };
        for (int i = 0; i < 200; i++)
        {
            var (ctrl, _) = Feed.Build(new JsonObject { ["type"] = "agent", ["agent"] = "a", ["text"] = $"Message number {i} with selectable text", ["at"] = i }, cb);
            stack.Children.Add(ctrl!);
        }
        var sv = new ScrollViewer { Content = stack };
        var w = new Window { Width = 640, Height = 420, Content = sv };
        w.Show();
        try
        {
            Pump(100);

            // 1. With no quote button shown, layout/scroll across 200 messages invokes 0 quote hooks
            Feed.QuoteHookCalls = 0;
            w.Width = 660;
            sv.Offset = new Vector(0, 120);
            Pump(80);
            Assert.Equal(0, Feed.QuoteHookCalls);

            // 2. Select text in 1 block -> hooks fire O(1) times (only that 1 block), NOT O(200)
            var target = stack.Children[0].GetVisualDescendants().OfType<SelectableTextBlock>().First();
            sv.Offset = new Vector(0, 0);
            Pump(60);
            target.SelectionStart = 0;
            target.SelectionEnd = 7;
            Pump(60);
            Assert.True(QuoteButton(w) is { IsVisible: true });

            Feed.QuoteHookCalls = 0;
            w.Width = 680;
            Pump(80);
            Assert.InRange(Feed.QuoteHookCalls, 1, 6);

            // 3. HideQuote unsubscribes -> subsequent layout/scroll invokes 0 hooks
            Feed.HideQuote();
            Feed.QuoteHookCalls = 0;
            w.Width = 640;
            sv.Offset = new Vector(0, 200);
            Pump(80);
            Assert.Equal(0, Feed.QuoteHookCalls);
        }
        finally
        {
            Feed.HideQuote();
            w.Close();
        }
    }
}
