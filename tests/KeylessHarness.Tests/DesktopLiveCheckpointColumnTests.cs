using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Core;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-52: the user-message checkpoints are a column left of the chat, one mark per message at its place; a click on a mark jumps there.</summary>
public class DesktopLiveCheckpointColumnTests
{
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

    [AvaloniaFact]
    public void The_column_has_one_mark_per_user_message_in_chat_order_and_a_click_jumps_there()
    {
        T.Run(() => Task.CompletedTask);
        var prev = Loc.Lang;
        try
        {
            using var env = new TestApp();
            Loc.Lang = "en";
            for (int i = 0; i < 24; i++)
                env.history.Add(new JsonObject { ["type"] = i % 2 == 0 ? "user" : "agent", ["agent"] = "assistant", ["text"] = $"Message {i}: lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor.\nSecond line {i}.\nThird line {i}.", ["at"] = 1700000000000L + i * 1000 });
            var w = new MainWindow(env) { Width = 1240, Height = 820 };
            w.Show();
            try
            {
                Pump(400);
                w.ClosePanel();
                Pump(300);
                var col = w.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "CheckpointColumn");
                var feed = w.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Content is StackPanel sp && sp.Children.Count >= 24);
                Assert.True(col.IsVisible);
                Assert.True(col.TranslatePoint(new Point(0, 0), w)!.Value.X < feed.TranslatePoint(new Point(0, 0), w)!.Value.X, "the column is left of the chat");
                Assert.DoesNotContain(w.GetVisualDescendants().OfType<Border>(), b => b.Name == "TopBarInner" && b.GetVisualDescendants().Contains(col));

                var marks = w.GetVisualDescendants().OfType<Border>().Where(b => b.Name == "CheckpointMark").ToList();
                Assert.Equal(12, marks.Count); // the 12 user messages
                var tops = marks.OrderBy(m => (int)m.Tag!).Select(m => Canvas.GetTop(m)).ToList();
                Assert.Equal(tops.OrderBy(t => t), tops); // in chat order from top to bottom
                Assert.True(tops.Last() - tops.First() > 100, "the marks are spread along the column");
                var current = marks.Single(m => m.Width > 10);
                Assert.True((int)current.Tag! >= 10, $"the chat opens at its end, current {current.Tag}"); // the message at the top of the last screen
                w.CaptureRenderedFrame()?.Save(Path.Combine(Directory.CreateDirectory(T.RepoFile("bin/b27-check")).FullName, "desktop-p52-checkpoints.png"));

                // a click on the 3rd mark jumps up to that message and makes it current
                var third = marks.Single(m => (int)m.Tag! == 2);
                var p = third.TranslatePoint(new Point(4, 2), w)!.Value;
                var before = feed.Offset.Y;
                w.MouseDown(p, MouseButton.Left);
                w.MouseUp(p, MouseButton.Left);
                Pump(300);
                Assert.True(feed.Offset.Y < before - 100, $"jumped up: {before} -> {feed.Offset.Y}");
                var nowCurrent = w.GetVisualDescendants().OfType<Border>().Where(b => b.Name == "CheckpointMark").Single(m => m.Width > 10);
                Assert.Equal(2, (int)nowCurrent.Tag!);
            }
            finally { w.Close(); }
        }
        finally { Loc.Lang = prev; }
    }
}
