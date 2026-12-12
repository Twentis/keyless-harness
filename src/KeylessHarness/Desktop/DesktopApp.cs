using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using KeylessHarness.Core;

namespace KeylessHarness.Desktop;

public sealed class DesktopApp : Application
{
    public static KeylessHarness.App CoreApp;

    public override void Initialize()
    {
        UiKit.ApplyStyles(this);
        if (CoreApp != null) UiKit.ApplyTheme(CoreApp.themePreset, CoreApp.ReadThemeCss(), CoreApp.useSystemAccent, KeylessHarness.App.ReadWindowsAccent());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && CoreApp != null)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var win = new MainWindow(CoreApp);
            desktop.MainWindow = win;
            win.Closing += (_, _) => DesktopHost.MarkCleanExit();
            win.Closed += (_, _) => { if (!CoreApp.shuttingDown) KeylessHarness.App.Loop.Post(CoreApp.Shutdown); };
            CoreApp.OnShutdown += () => Dispatcher.UIThread.Post(() => { try { DesktopHost.MarkCleanExit(); desktop.Shutdown(0); } catch { } });

            // The window shows at once; the MCP server and the tunnel start behind it
            KeylessHarness.App.Loop.Post(async () =>
            {
                try { await CoreApp.Start(); }
                catch (Exception e) { CrashLog.Write("start", e); Program.ReportFatal($"keyless could not start:\n\n{e.Message}"); }
            });
        }
        base.OnFrameworkInitializationCompleted();
    }
}

public static class DesktopHost
{
    static string _marker;
    static Mutex _mutex;

    public static int Run(KeylessHarness.App app)
    {
        // One copy only: a second start brings the running window to the front and quits
        var inst = Environment.GetEnvironmentVariable("KEYLESS_INSTANCE");
        _mutex = new Mutex(true, string.IsNullOrWhiteSpace(inst) ? "Local\\keyless-desktop" : "Local\\keyless-desktop-" + inst.Trim(), out var first);
        if (!first)
        {
            FocusRunning(app);
            return 0;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) CrashLog.Write("fatal", ex);
            Program.ReportFatal($"keyless crashed:\n\n{(e.ExceptionObject as Exception)?.Message}\n\nDetails: {CrashLog.PathOf}");
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { CrashLog.Write("task", e.Exception); e.SetObserved(); };
        KeylessHarness.App.Loop.OnError = e => CrashLog.Write("loop", e);

        // If the last run died without closing (often a graphics driver problem), draw in software this time
        _marker = Path.Combine(app.CONFIG_DIR, "desktop.running");
        var software = File.Exists(_marker) || Environment.GetEnvironmentVariable("KEYLESS_SOFTWARE_RENDER") == "1" || Js.Truthy(app.ReadConfig()["softwareRender"]);
        try { Directory.CreateDirectory(app.CONFIG_DIR); File.WriteAllText(_marker, DateTime.Now.ToString("O")); } catch { }

        DesktopApp.CoreApp = app;
        int code;
        try
        {
            code = BuildApp(software).StartWithClassicDesktopLifetime(Array.Empty<string>(), ShutdownMode.OnMainWindowClose);
        }
        catch (Exception e) when (!software)
        {
            CrashLog.Write("gpu-start", e);
            code = BuildApp(true).StartWithClassicDesktopLifetime(Array.Empty<string>(), ShutdownMode.OnMainWindowClose);
        }
        finally { MarkCleanExit(); }
        // The window is gone: stop the server, the tunnel and child processes, then really quit
        try { KeylessHarness.App.Loop.InvokeAsync(() => { if (!app.shuttingDown) app.Shutdown(); return Task.CompletedTask; }).Wait(1500); } catch { }
        Thread.Sleep(400);
        Environment.Exit(code);
        return code;
    }

    static AppBuilder BuildApp(bool software)
    {
        var b = AppBuilder.Configure<DesktopApp>().UsePlatformDetect().WithInterFont().LogToTrace();
        b = b.With(new Win32PlatformOptions
        {
            RenderingMode = software ? new[] { Win32RenderingMode.Software } : new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Software },
        });
        b.AfterSetup(_ =>
        {
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                CrashLog.Write("ui", e.Exception);
                e.Handled = true; // keep the window alive
                try { UiKit.ToastSink?.Invoke("Something went wrong — details in crash.log"); } catch { }
            };
        });
        return b;
    }

    public static void MarkCleanExit()
    {
        try { if (_marker != null && File.Exists(_marker)) File.Delete(_marker); } catch { }
    }

    static void FocusRunning(KeylessHarness.App app)
    {
        try
        {
            var running = JsonNode.Parse(File.ReadAllText(app.RUN_FILE));
            var url = Js.Str(running?["url"]);
            if (url.Length == 0) return;
            using var hc = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            hc.PostAsync(url.TrimEnd('/') + "/api/focus", new StringContent("{}", Js.Utf8, "application/json")).GetAwaiter().GetResult();
        }
        catch { }
    }
}
