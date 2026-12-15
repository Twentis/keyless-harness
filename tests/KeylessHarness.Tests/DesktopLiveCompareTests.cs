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

/// <summary>
/// B26-f: captures the 5 key Desktop screens at 1280x860 into bin/b26-compare/*-desktop.png
/// for side-by-side visual comparison with Web/ui.html (captured by bin/b26-compare/capture-web.mjs).
/// </summary>
public class DesktopLiveCompareTests
{
    static string OutDir { get { var d = T.RepoFile("bin/b26-compare"); Directory.CreateDirectory(d); return d; } }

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

    static void SaveShot(Window w, string name, int waitMs = 260)
    {
        Pump(waitMs);
        var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame!.Save(Path.Combine(OutDir, $"{name}-desktop.png"));
    }

    [AvaloniaFact]
    public void Capture_five_key_screens_at_1280x860()
    {
        T.Run(() => Task.CompletedTask);
        var prevLang = Loc.Lang;
        Loc.Lang = "en";
        try
        {
            // 1. Empty chat (Welcome / Fresh Hero — dismiss first-run WelcomeModal so .fresh-card is visible)
            using (var emptyEnv = new TestApp())
            {
                Loc.Lang = "en";
                var wEmpty = new MainWindow(emptyEnv) { Width = 1280, Height = 860 };
                wEmpty.Show();
                try
                {
                    Pump(320);
                    wEmpty.ClosePanel();
                    SaveShot(wEmpty, "empty-chat", 180);
                }
                finally { wEmpty.Close(); }
            }

            // 2..5. Chat with user message + agent markdown + C# code block, plus Settings, Connect, Agent/Context modals
            using var env = new TestApp();
            Loc.Lang = "en";
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            env.history.Add(new JsonObject
            {
                ["type"] = "user",
                ["text"] = "Show a quick C# helper to compute SHA-256 of a file.",
                ["at"] = now - 5000,
            });
            env.history.Add(new JsonObject
            {
                ["type"] = "agent",
                ["agent"] = "claude-opus",
                ["text"] = "Here is a concise **SHA-256** helper using `System.Security.Cryptography`:\n\n```csharp\nusing System.Security.Cryptography;\n\nstatic string Sha256Hex(string path)\n{\n    using var fs = File.OpenRead(path);\n    return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();\n}\n```\n\nIt streams directly from disk without loading the whole file into memory.",
                ["at"] = now,
            });

            var w = new MainWindow(env) { Width = 1280, Height = 860 };
            w.Show();
            try
            {
                // 2. Feed with reply + code block (dismiss first-run WelcomeModal if open)
                Pump(350);
                w.ClosePanel();
                SaveShot(w, "feed-code", 200);

                // 3. Settings modal
                w.OpenPanel(Panels.Settings(env, w, env.Snapshot(), 14.0, _ => { }));
                SaveShot(w, "settings", 320);
                w.ClosePanel();
                Pump(80);

                // 4. Connect modal
                w.OpenPanel(Panels.Connect(env, w, () => { }));
                SaveShot(w, "connect", 320);
                w.ClosePanel();
                Pump(80);

                // 5. Agent / Context modal (unified scrollable #info card scrolled to Context)
                w.OpenPanel(Panels.Agent(env, w, new List<JsonObject>(), new List<JsonObject>(), initialTab: "Context"));
                SaveShot(w, "agent-context", 320);
                w.ClosePanel();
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

        foreach (var s in new[] { "empty-chat", "feed-code", "settings", "connect", "agent-context" })
            Assert.True(File.Exists(Path.Combine(OutDir, $"{s}-desktop.png")), $"Missing {s}-desktop.png");

        var emptyBytes = File.ReadAllBytes(Path.Combine(OutDir, "empty-chat-desktop.png"));
        var feedBytes = File.ReadAllBytes(Path.Combine(OutDir, "feed-code-desktop.png"));
        Assert.False(emptyBytes.SequenceEqual(feedBytes), "feed-code-desktop.png must differ from empty-chat-desktop.png");
    }
}
