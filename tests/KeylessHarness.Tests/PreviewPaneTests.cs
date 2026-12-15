using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KeylessHarness.Core;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

public class PreviewPaneTests
{
    static void Pump(int ms = 120)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end)
        {
            Dispatcher.UIThread.RunJobs();
            System.Threading.Thread.Sleep(5);
        }
        Dispatcher.UIThread.RunJobs();
    }

    sealed class FakePreviewHost : IPreviewHost
    {
        public Border Surface { get; } = new() { Name = "FakeWebViewSurface" };
        public Control Control => Surface;
        public bool IsEmbedded { get; init; } = true;
        public List<string> Navigated { get; } = new();
        public int ReloadCount { get; private set; }
        public bool Disposed { get; private set; }
        public event Action<string> ExternalNavigationRequested;
        public event Action<string> InitializationFailed;

        public void Navigate(string url) => Navigated.Add(url);
        public void Reload() => ReloadCount++;
        public void Dispose() => Disposed = true;

        public void TriggerExternal(string url) => ExternalNavigationRequested?.Invoke(url);
        public void TriggerInitFailure(string reason) => InitializationFailed?.Invoke(reason);
    }

    [Theory]
    [InlineData("http://127.0.0.1:8787/p/abcdef012345/index.html", 8787, "abcdef012345", PreviewNavDecision.Allow)]
    [InlineData("http://127.0.0.1:8787/p/abcdef012345/assets/app.js", 8787, "abcdef012345", PreviewNavDecision.Allow)]
    [InlineData("http://127.0.0.1:8787/p/abcdef012345", 8787, "abcdef012345", PreviewNavDecision.Allow)]
    [InlineData("about:blank", 8787, "abcdef012345", PreviewNavDecision.Allow)]
    [InlineData("http://127.0.0.1:8787/p/other0000000/index.html", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://127.0.0.1:8787/p/abcdef012345extra/index.html", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://127.0.0.1:8787/api/send", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://127.0.0.1:8787/ui/secret", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://localhost:8787/p/abcdef012345/index.html", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("https://127.0.0.1:8787/p/abcdef012345/index.html", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://127.0.0.1:8787/p/abcdef012345/../secret.html", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://127.0.0.1:8787/p/abcdef012345/%2e%2e/secret.html", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("https://example.com/docs", 8787, "abcdef012345", PreviewNavDecision.OpenExternal)]
    [InlineData("http://127.0.0.1:9999/other-app", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://127.0.0.2:80/local", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://localhost:3000/app", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://sub.localhost:8080/app", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://[::1]:9999/app", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://[::ffff:127.0.0.1]:9999/app", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://10.0.0.1/admin", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://172.16.0.5/internal", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://172.31.255.1/internal", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://192.168.1.1/router", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://169.254.169.254/latest/meta-data/", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://[fe80::1]/", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://[fc00::1]/", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://[fd12:3456::1]/", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://0.0.0.0:8080/", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("http://printer.local/", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("file:///C:/Windows/win.ini", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("javascript:alert(1)", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("data:text/html,<h1>hi</h1>", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("edge://settings", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("", 8787, "abcdef012345", PreviewNavDecision.Block)]
    [InlineData("/p/abcdef012345/index.html", 8787, "abcdef012345", PreviewNavDecision.Block)]
    public void PreviewNavPolicy_evaluates_whitelist_and_external_links(string url, int port, string tok, PreviewNavDecision expected)
    {
        Assert.Equal(expected, PreviewNavPolicy.Evaluate(url, port, tok, isUserInitiated: true));
        Assert.Equal(expected == PreviewNavDecision.Allow, PreviewNavPolicy.IsAllowed(url, port, tok));
    }

    [Fact]
    public void PreviewNavPolicy_blocks_script_initiated_external_navigation_and_subframe_hooks_exist()
    {
        // Script-initiated navigation to a public URL must be blocked (prevents tab-spamming via window.location / window.open)
        Assert.Equal(PreviewNavDecision.Block, PreviewNavPolicy.Evaluate("https://example.com/docs", 8787, "abcdef012345")); // safe default: false
        Assert.Equal(PreviewNavDecision.Block, PreviewNavPolicy.Evaluate("https://example.com/docs", 8787, "abcdef012345", isUserInitiated: false));
        Assert.Equal(PreviewNavDecision.OpenExternal, PreviewNavPolicy.Evaluate("https://example.com/docs", 8787, "abcdef012345", isUserInitiated: true));
        // Same-token preview navigation is allowed regardless of user initiation (e.g. initial Navigate / JS redirect inside preview)
        Assert.Equal(PreviewNavDecision.Allow, PreviewNavPolicy.Evaluate("http://127.0.0.1:8787/p/abcdef012345/next.html", 8787, "abcdef012345", isUserInitiated: false));

        // Verify WebView2Host wires FrameNavigationStarting and passes e.IsUserInitiated
        var wv = File.ReadAllText(T.RepoFile("src", "KeylessHarness", "Desktop", "WebView2Host.cs"));
        Assert.Contains("FrameNavigationStarting", wv);
        Assert.Contains("e.IsUserInitiated", wv);
    }

    [Fact]
    public void PreviewNavPolicy_ExtractToken_parses_preview_paths()
    {
        Assert.Equal("a1b2c3d4e5f6", PreviewNavPolicy.ExtractToken("/p/a1b2c3d4e5f6/index.html"));
        Assert.Equal("a1b2c3d4e5f6", PreviewNavPolicy.ExtractToken("/p/a1b2c3d4e5f6"));
        Assert.Equal("", PreviewNavPolicy.ExtractToken("/api/state"));
        Assert.Equal("", PreviewNavPolicy.ExtractToken(""));
    }

    [AvaloniaFact]
    public void Live_PreviewPane_opens_reloads_forwards_external_and_closes()
    {
        var fake = new FakePreviewHost();
        var externals = new List<string>();
        var pane = new PreviewPane(
            hostFactory: (p, t) => fake,
            fallbackFactory: () => new FakePreviewHost { IsEmbedded = false },
            openExternal: u => externals.Add(u));

        var w = new Window { Width = 600, Height = 500, Content = pane.Root };
        w.Show();
        try
        {
            var url = "http://127.0.0.1:8787/p/deadbeef1234/demo.html";
            pane.Open(url, "demo.html", 8787, "deadbeef1234");
            Pump(60);

            Assert.True(pane.IsOpen);
            Assert.True(pane.Root.IsVisible);
            Assert.False(pane.UsingFallback);
            Assert.Equal(url, pane.CurrentUrl);
            Assert.Equal(new[] { url }, fake.Navigated);
            var title = pane.Root.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == "PreviewTitle");
            Assert.Equal("demo.html", title.Text);

            // Reload button delegates to IPreviewHost.Reload()
            var reloadBtn = pane.Root.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PreviewReloadBtn");
            reloadBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(40);
            Assert.Equal(1, fake.ReloadCount);

            // External http(s) links are forwarded; file:// and own /api are blocked by defense-in-depth
            fake.TriggerExternal("https://example.com/page");
            fake.TriggerExternal("file:///C:/secret.txt");
            fake.TriggerExternal("http://127.0.0.1:8787/api/send");
            Assert.Equal(new[] { "https://example.com/page" }, externals);

            // Disallowed Open URL is ignored
            pane.Open("file:///C:/evil.html", "evil.html", 8787, "deadbeef1234");
            Assert.Equal(url, pane.CurrentUrl);

            // Close button hides panel and disposes host
            var closed = false;
            pane.Closed += () => closed = true;
            var closeBtn = pane.Root.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PreviewCloseBtn");
            closeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(40);
            Assert.True(closed);
            Assert.False(pane.IsOpen);
            Assert.False(pane.Root.IsVisible);
            Assert.True(fake.Disposed);
        }
        finally
        {
            pane.Dispose();
            w.Close();
        }
    }

    [AvaloniaFact]
    public void Live_PreviewPane_switches_to_fallback_on_init_failure_or_factory_exception()
    {
        // Case 1: host fires InitializationFailed
        var failing = new FakePreviewHost();
        var fallback = new FakePreviewHost { IsEmbedded = false };
        var pane = new PreviewPane(
            hostFactory: (_, _) => failing,
            fallbackFactory: () => fallback,
            openExternal: _ => { });
        var w = new Window { Width = 500, Height = 400, Content = pane.Root };
        w.Show();
        try
        {
            var url = "http://127.0.0.1:8787/p/112233445566/page.html";
            pane.Open(url, "page.html", 8787, "112233445566");
            Pump(40);
            Assert.False(pane.UsingFallback);

            failing.TriggerInitFailure("WebView2 runtime missing");
            Pump(60);
            Assert.True(pane.UsingFallback);
            Assert.True(failing.Disposed);
            Assert.Equal(new[] { url }, fallback.Navigated);
            Assert.NotNull(pane.Root.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == "PreviewFallbackCard"));
        }
        finally
        {
            pane.Dispose();
            w.Close();
        }

        // Case 2: hostFactory throws
        var fallback2 = new FakePreviewHost { IsEmbedded = false };
        var pane2 = new PreviewPane(
            hostFactory: (_, _) => throw new InvalidOperationException("no runtime"),
            fallbackFactory: () => fallback2,
            openExternal: _ => { });
        pane2.Open("http://127.0.0.1:8787/p/aabbccddeeff/a.html", "a.html", 8787, "aabbccddeeff");
        Assert.True(pane2.UsingFallback);
        Assert.Equal(new[] { "http://127.0.0.1:8787/p/aabbccddeeff/a.html" }, fallback2.Navigated);
        pane2.Dispose();
    }

    [AvaloniaFact]
    public void Live_MainWindow_opens_preview_on_event_and_persists_width()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();
        if (env.args.Port <= 0) env.args.Port = 8787;
        var htmlPath = Path.Combine(env.args.Root, "demo.html");
        File.WriteAllText(htmlPath, "<!doctype html><h1>Hello Preview</h1>");

        FakePreviewHost created = null;
        var w1 = new MainWindow(env, (p, t) => created = new FakePreviewHost()) { Width = 1280, Height = 860 };
        w1.Show();
        try
        {
            Pump(240);
            w1.ClosePanel();
            Pump(60);

            w1.Append(new JsonObject { ["type"] = "preview", ["path"] = htmlPath, ["name"] = "demo.html" }, true);
            Pump(180);

            Assert.True(w1.PreviewPane.IsOpen);
            Assert.NotNull(created);
            Assert.StartsWith($"http://127.0.0.1:{env.args.Port}/p/", w1.PreviewPane.CurrentUrl);
            Assert.EndsWith("/demo.html", w1.PreviewPane.CurrentUrl);
            Assert.DoesNotContain("file://", w1.PreviewPane.CurrentUrl);

            w1.PersistPreviewWidth(540);
            Assert.Equal(540, (int)Js.NumOr(env.ReadConfig()["desktopPreviewWidth"], 0));
        }
        finally { w1.Close(); }

        // Restart preserves desktopPreviewWidth
        var w2 = new MainWindow(env, (p, t) => new FakePreviewHost()) { Width = 1280, Height = 860 };
        w2.Show();
        try
        {
            Pump(240);
            w2.OpenPreviewPath(htmlPath);
            Pump(80);
            Assert.True(w2.PreviewPane.IsOpen);
            Assert.Equal(540, (int)Js.NumOr(env.ReadConfig()["desktopPreviewWidth"], 0));
        }
        finally { w2.Close(); }
    }

    [Fact]
    public void ThirdPartyNotices_includes_WebView2_and_is_packaged()
    {
        var notices = File.ReadAllText(T.RepoFile("THIRD-PARTY-NOTICES.txt"));
        Assert.Contains("Microsoft.Web.WebView2", notices);
        Assert.Contains("Copyright (C) Microsoft Corporation", notices);

        var nsi = File.ReadAllText(T.RepoFile("installer", "keyless.nsi"));
        Assert.Contains("THIRD-PARTY-NOTICES.txt", nsi);

        var build = File.ReadAllText(T.RepoFile("tools", "KeylessHarness.Build", "Program.cs"));
        Assert.Contains("THIRD-PARTY-NOTICES.txt", build);
    }
}
