using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>B26-a: live Avalonia.Headless checks for Desktop shell parity with Web/ui.html (MainWindow.cs).</summary>
public class DesktopLiveShellTests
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
    public void Live_MainWindow_shell_matches_Web_geometry_and_actions()
    {
        T.Run(() => Task.CompletedTask);
        var prevLang = Loc.Lang;
        try
        {
            using var env = new TestApp();
            Loc.Lang = "en";
            var w = new MainWindow(env) { Width = 1280, Height = 860 };
            w.Show();
            try
            {
                Pump(300);
                w.ClosePanel(); // dismiss any first-run modal
                Pump(80);

                // 1. MainCard 16px rounded card
                var mainCard = w.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "MainCard");
                Assert.NotNull(mainCard);
                Assert.Equal(new CornerRadius(16), mainCard!.CornerRadius);

                // 2. Sidebar 248px, no right border
                var sidebar = w.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "Sidebar");
                Assert.NotNull(sidebar);
                Assert.Equal(248.0, sidebar!.Width);
                Assert.Equal(new Thickness(0), sidebar.BorderThickness);

                // 3. Topbar 46px + 1px neutral bottom line, TitleTab no 2px accent underline
                var topInner = w.GetVisualDescendants().OfType<DockPanel>().FirstOrDefault(d => d.Name == "TopBarInner");
                var topBar = w.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "TopBar");
                var titleTab = w.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "TitleTab");
                Assert.NotNull(topInner);
                Assert.NotNull(topBar);
                Assert.NotNull(titleTab);
                Assert.Equal(46.0, topInner!.Height);
                Assert.Equal(new Thickness(0, 0, 0, 1), topBar!.BorderThickness);
                Assert.Equal(new Thickness(0), titleTab!.BorderThickness);

                // 4. New chat 32px accent-bg button
                var newChat = w.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "NewChatBtn");
                Assert.NotNull(newChat);
                Assert.Equal(32.0, newChat!.Height);
                Assert.Same(UiKit.AccentBg, newChat.Background);

                // 5. Segmented Project|All control
                var seg = w.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "ChatFilterSeg");
                Assert.NotNull(seg);
                Assert.Equal(new CornerRadius(6), seg!.CornerRadius);

                // 6. Welcome .fresh-card with 3 meta tags and 4 buttons
                var fresh = w.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "FreshCard");
                Assert.NotNull(fresh);
                Assert.Equal(new CornerRadius(12), fresh!.CornerRadius);
                var freshTexts = fresh.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
                Assert.Contains(freshTexts, s => s.Contains("Code Mode:"));
                Assert.Contains(freshTexts, s => s.Contains("Instructions:"));
                Assert.Contains(freshTexts, s => s.Contains("Workflows:"));
                Assert.Equal(4, fresh.GetVisualDescendants().OfType<Button>().Count());

                // 7. Chat row actions hidden by default (Opacity = 0, hover-only)
                var rowActs = w.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "ChatRowActs");
                if (rowActs != null) Assert.Equal(0.0, rowActs.Opacity);

                // Capture rendered shell screenshot
                var frame = w.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame!.Save(Path.Combine(Shots, "b26-a-shell.png"));

                // 8. Team button in sidebar opens Panels.Team
                var teamBtn = w.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "TeamNavBtn");
                Assert.NotNull(teamBtn);
                teamBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(160);
                var sheetTexts = w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
                Assert.Contains(sheetTexts, s => s.Contains("Team", StringComparison.OrdinalIgnoreCase));
                w.ClosePanel();
                Pump(80);

                // 9. TopCtxPill visible and opens Panels.Agent on Context tab
                var ctxPill = w.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "TopCtxPill");
                Assert.NotNull(ctxPill);
                Assert.True(ctxPill!.IsVisible);
                var pt = ctxPill.TranslatePoint(new Point(ctxPill.Bounds.Width / 2, ctxPill.Bounds.Height / 2), w);
                Assert.NotNull(pt);
                w.MouseDown(pt!.Value, MouseButton.Left);
                w.MouseUp(pt.Value, MouseButton.Left);
                Pump(180);
                var activeCtxTab = w.GetVisualDescendants().OfType<Button>()
                    .FirstOrDefault(b => b.Classes.Contains("nav") && b.Classes.Contains("active") && ((b.Content?.ToString() ?? "").Contains("Context", StringComparison.OrdinalIgnoreCase) || b.GetVisualDescendants().OfType<TextBlock>().Any(t => (t.Text ?? "").Contains("Context", StringComparison.OrdinalIgnoreCase))));
                Assert.NotNull(activeCtxTab);
                w.ClosePanel();
                Pump(60);

                // 9b. B26-m: ComposerFoot (folder left + mode right opens Settings) & SidebarUpdateBadge; no bottom status bar
                var cfoot = w.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Name == "ComposerFoot");
                Assert.NotNull(cfoot);
                var cfFolder = cfoot!.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "ComposerFolderBtn");
                var cfMode = cfoot.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "ComposerModeBtn");
                Assert.NotNull(cfFolder);
                Assert.NotNull(cfMode);
                cfMode!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(160);
                Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? ""), s => s.Contains("Settings", StringComparison.OrdinalIgnoreCase));
                w.ClosePanel();
                Pump(60);

                var updBadge = sidebar.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "SidebarUpdateBadge");
                Assert.NotNull(updBadge);

                // 10. Ctrl+L clears visible feed
                w.KeyPressQwerty(PhysicalKey.L, RawInputModifiers.Control);
                Pump(60);
                Assert.True(fresh.IsVisible);
            }
            finally
            {
                w.Close();
            }
        }
        finally
        {
            Loc.Lang = prevLang;
        }
    }

    [Fact]
    public void MainWindow_wires_ResolveShared_and_CtrlL_and_pulse_dot()
    {
        var mw = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/MainWindow.cs"));
        Assert.Contains("ResolveShared = fid => _app.SharedFilePath(fid),", mw);
        Assert.Contains("else if (!modal && ctrl && e.Key == Key.L) { ClearFeedView(); e.Handled = true; }", mw);
        Assert.Contains("var pulse = 0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(_pulseStep * 0.45));", mw);
        Assert.Contains("b.Name == \"UserBubble\"", mw);
    }

    [AvaloniaFact]
    public void Live_LivePane_hidden_by_default_opens_via_liveBtn_and_persists_across_restart()
    {
        T.Run(() => Task.CompletedTask);
        var prevLang = Loc.Lang;
        try
        {
            using var env = new TestApp();
            Loc.Lang = "en";

            // 1. Fresh config: LivePane is hidden by default
            var w1 = new MainWindow(env) { Width = 1280, Height = 860 };
            w1.Show();
            try
            {
                Pump(280);
                w1.ClosePanel();
                Pump(80);

                var liveRoot = w1.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "LivePaneRoot");
                var liveBtn = w1.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "LiveToggleBtn");
                Assert.NotNull(liveBtn);
                Assert.True(liveRoot == null || !liveRoot.IsVisible);

                // 2. Click liveBtn -> LivePane opens and persists desktopLivePane = true
                liveBtn!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(160);
                liveRoot = w1.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "LivePaneRoot");
                Assert.NotNull(liveRoot);
                Assert.True(liveRoot!.IsVisible);
                Assert.True(KeylessHarness.Core.Js.Truthy(env.ReadConfig()["desktopLivePane"]));
            }
            finally { w1.Close(); }

            // 3. Restart (new MainWindow on same config): LivePane stays open
            var w2 = new MainWindow(env) { Width = 1280, Height = 860 };
            w2.Show();
            try
            {
                Pump(280);
                var liveRoot2 = w2.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "LivePaneRoot");
                Assert.NotNull(liveRoot2);
                Assert.True(liveRoot2!.IsVisible);
            }
            finally { w2.Close(); }
        }
        finally
        {
            Loc.Lang = prevLang;
        }
    }
}
