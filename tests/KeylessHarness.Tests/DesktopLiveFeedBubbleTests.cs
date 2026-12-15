using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>B26: in a live window the user's message is a right-aligned bubble with the time under it, and the agent's reply has no side bar (as in Web).</summary>
public class DesktopLiveFeedBubbleTests
{
    [AvaloniaFact]
    public void User_bubble_sits_on_the_right_and_agent_reply_has_no_side_bar()
    {
        var cb = new FeedCallbacks { FontSize = () => 14.0, AgentColor = _ => UiKit.Accent };
        var (user, _) = Feed.Build(new JsonObject { ["type"] = "user", ["text"] = "Short question", ["at"] = 0 }, cb);
        var (agent, _) = Feed.Build(new JsonObject { ["type"] = "agent", ["agent"] = "neon", ["text"] = "A reply that is long enough to wrap across the column.", ["at"] = 0 }, cb);
        var col = new StackPanel { Width = 700, Spacing = 8 };
        col.Children.Add(user!);
        col.Children.Add(agent!);
        var w = new Window { Width = 760, Height = 400, Background = UiKit.Bg, Content = col };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var bubble = user!.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "UserBubble");
            var x = bubble.TranslatePoint(new Point(0, 0), col)!.Value.X;
            Assert.True(x > 300, $"a short message hugs the right edge, bubble starts at {x}");
            Assert.Equal(700, x + bubble.Bounds.Width, 1);
            Assert.Equal(new Thickness(1), bubble.BorderThickness);
            var meta = user.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "UserMeta");
            Assert.True(meta.TranslatePoint(new Point(0, 0), col)!.Value.Y > bubble.TranslatePoint(new Point(0, 0), col)!.Value.Y + bubble.Bounds.Height - 1, "the time is under the bubble");

            var msg = agent!.GetVisualDescendants().Prepend(agent).OfType<Border>().First(b => b.Name == "AgentMsg");
            Assert.Equal(new Thickness(0), msg.BorderThickness);
            Assert.True(msg.Bounds.Width > 650, "the reply takes the whole column");
            var d = T.RepoFile("bin/b27-check"); Directory.CreateDirectory(d);
            w.CaptureRenderedFrame()?.Save(Path.Combine(d, "desktop-b26-feed-bubbles.png"));
        }
        finally { w.Close(); }
    }
}
