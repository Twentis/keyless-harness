using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>B26-b live headless-rendered checks for UiKit tokens (IconBtn 28x28, 12/8/6 radii, 14px base) and Feed copy/typography.</summary>
public class DesktopLiveFeedTokensTests
{
    static string Shots { get { var d = T.RepoFile("bin/b27-check"); Directory.CreateDirectory(d); return d; } }

    [AvaloniaFact]
    public void Live_UiKit_and_Feed_render_Web_tokens_and_copy_buttons_work()
    {
        var copied = new List<string>();
        var cb = new FeedCallbacks
        {
            FontSize = () => 14.0,
            Copy = s => copied.Add(s),
            AgentColor = _ => UiKit.Accent,
        };

        var iconBtn = UiKit.IconBtn(UiKit.Ic.Copy, "Copy", () => { });
        var card = UiKit.Card(UiKit.T("Card text"));
        var coll = Assert.IsType<Border>(UiKit.Collapsible(UiKit.T("Collapsible"), () => UiKit.T("Body")));
        var pill = UiKit.Pill("v0.6");
        var (userCtrl, _) = Feed.Build(new JsonObject { ["type"] = "user", ["text"] = "User message", ["at"] = 0 }, cb);
        var (agentCtrl, _) = Feed.Build(new JsonObject
        {
            ["type"] = "agent",
            ["agent"] = "neon",
            ["text"] = "Agent **reply** line.\n\n```csharp\nConsole.WriteLine(42);\n```",
            ["at"] = 0,
        }, cb);

        var root = new StackPanel { Spacing = 10, Margin = new Thickness(16), Background = UiKit.Bg };
        root.Children.Add(UiKit.Row(iconBtn, pill));
        root.Children.Add(card);
        root.Children.Add(coll);
        root.Children.Add(userCtrl!);
        root.Children.Add(agentCtrl!);

        var w = new Window { Width = 720, Height = 640, Background = UiKit.Bg, Content = new ScrollViewer { Content = root } };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();

        try
        {
            // IconBtn rendered at 28x28 with 8px radius
            Assert.Equal(28.0, iconBtn.Bounds.Width, 1);
            Assert.Equal(28.0, iconBtn.Bounds.Height, 1);
            Assert.Equal(new CornerRadius(8), iconBtn.CornerRadius);

            // Card & Collapsible 12px, Pill 6px
            Assert.Equal(new CornerRadius(12), card.CornerRadius);
            Assert.Equal(new CornerRadius(12), coll.CornerRadius);
            Assert.Equal(new CornerRadius(6), pill.CornerRadius);

            // Agent prose 14.5px with 1.65 line height
            var prose = agentCtrl!.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault(t => t.Inlines is { Count: > 0 });
            Assert.NotNull(prose);
            Assert.Equal(14.5, prose!.FontSize);
            Assert.Equal(Math.Round(14.5 * 1.65, 2), prose.LineHeight);

            // CodeBlock 12px outer border + Copy button with icon
            var codeBorder = agentCtrl.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => ReferenceEquals(b.Background, UiKit.Code));
            Assert.NotNull(codeBorder);
            Assert.Equal(new CornerRadius(12), codeBorder!.CornerRadius);

            var codeCopy = codeBorder.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "CodeCopyBtn");
            Assert.NotNull(codeCopy);
            Assert.IsType<StackPanel>(codeCopy!.Content);
            codeCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            // Agent footer Copy button with icon (placed in AgentFoot, not top header)
            var foot = agentCtrl.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(p => p.Name == "AgentFoot");
            Assert.NotNull(foot);
            var agentCopy = foot!.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "AgentCopyBtn");
            Assert.NotNull(agentCopy);
            Assert.IsType<StackPanel>(agentCopy!.Content);
            agentCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.Equal(2, copied.Count);
            Assert.Equal("Console.WriteLine(42);", copied[0]);
            Assert.Contains("Agent **reply** line.", copied[1]);

            // Capture headless rendered frame for visual verification
            var frame = w.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame!.Save(Path.Combine(Shots, "b26-b-feed-tokens.png"));
        }
        finally
        {
            w.Close();
        }
    }
}
