using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Core;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>B26-k: first-run Welcome modal on Desktop (3 steps, quick copy rows, Don't show again flag).</summary>
public class DesktopLiveWelcomeModalTests
{
    static string Shots { get { var d = T.RepoFile("bin/b27-check"); Directory.CreateDirectory(d); return d; } }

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
    public void Live_WelcomeModal_shows_once_on_first_run_and_honors_dont_show_again()
    {
        T.Run(() => Task.CompletedTask);
        var prevLang = Loc.Lang;
        try
        {
            using var env = new TestApp();
            Loc.Lang = "en";

            // 1. First launch without an agent: WelcomeModal opens automatically with 3 steps and Don't show again checked
            var w1 = new MainWindow(env) { Width = 1280, Height = 860 };
            w1.Show();
            try
            {
                StackPanel modal = null;
                for (int i = 0; i < 30; i++)
                {
                    Pump(35);
                    modal = w1.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(p => p.Name == "WelcomeModal");
                    if (modal != null) break;
                }
                Assert.NotNull(modal);

                var steps = modal!.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(p => p.Name == "WelcomeSteps");
                Assert.NotNull(steps);
                Assert.Equal(3, steps!.Children.Count);

                var dontShow = modal.GetVisualDescendants().OfType<CheckBox>().FirstOrDefault(c => c.Name == "WelcomeDontShowAgain");
                Assert.NotNull(dontShow);
                Assert.True(dontShow!.IsChecked == true);

                // Save rendered shot of the Welcome modal
                var frame = w1.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame!.Save(Path.Combine(Shots, "b26-k-welcome-modal.png"));

                // Uncheck "Don't show again" and close -> flag must remain false
                dontShow.IsChecked = false;
                w1.ClosePanel();
                Pump(120);
                Assert.False(Js.Truthy(env.ReadConfig()["desktopWelcomeShown"]));
            }
            finally { w1.Close(); }

            // 2. Second launch (still false): opens again; leave checked and click Done -> persists desktopWelcomeShown = true
            var w2 = new MainWindow(env) { Width = 1280, Height = 860 };
            w2.Show();
            try
            {
                StackPanel modal2 = null;
                for (int i = 0; i < 30; i++)
                {
                    Pump(35);
                    modal2 = w2.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(p => p.Name == "WelcomeModal");
                    if (modal2 != null) break;
                }
                Assert.NotNull(modal2);

                var doneBtn = w2.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Classes.Contains("primary") && (b.Content?.ToString() ?? "") == "Done");
                Assert.NotNull(doneBtn);
                doneBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(160);
                Assert.True(Js.Truthy(env.ReadConfig()["desktopWelcomeShown"]));
            }
            finally { w2.Close(); }

            // 3. Third launch (desktopWelcomeShown == true): must NOT auto-open WelcomeModal
            var w3 = new MainWindow(env) { Width = 1280, Height = 860 };
            w3.Show();
            try
            {
                Pump(300);
                var modal3 = w3.GetVisualDescendants().OfType<StackPanel>().FirstOrDefault(p => p.Name == "WelcomeModal");
                Assert.Null(modal3);
            }
            finally { w3.Close(); }
        }
        finally
        {
            Loc.Lang = prevLang;
        }
    }
}
