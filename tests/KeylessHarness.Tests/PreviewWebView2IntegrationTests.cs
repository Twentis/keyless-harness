#if KEYLESS_WEBVIEW2
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KeylessHarness.Desktop;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// P-pv: real Windows WebView2 integration test.
/// Spins up a local loopback HTTP server with the same CSP sandbox header as App.Http.ServePreview,
/// embeds <see cref="WebView2Host"/> inside a real Win32 HWND, waits for NavigationCompleted,
/// and saves <c>bin/pv-check/webview2-preview.png</c> via <c>CapturePreviewPngAsync</c>.
/// </summary>
public class PreviewWebView2IntegrationTests
{
    [Fact]
    [Trait("Category", "Windows")]
    public void Windows_WebView2Host_renders_sandboxed_preview_and_captures_png()
    {
        if (!OperatingSystem.IsWindows()) return;

        var port = FreePort();
        const string tok = "a1b2c3d4e5f6";
        var prefix = $"http://127.0.0.1:{port}/";
        using var listener = new HttpListener();
        listener.Prefixes.Add(prefix);
        listener.Start();

        using var cts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try { ctx = await listener.GetContextAsync(); }
                catch { break; }
                var path = ctx.Request.Url?.AbsolutePath ?? "";
                ctx.Response.Headers["Cache-Control"] = "no-store";
                ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
                ctx.Response.Headers["Content-Security-Policy"] = "sandbox allow-scripts allow-forms allow-popups allow-modals allow-downloads";
                byte[] body;
                if (path == $"/p/{tok}/style.css")
                {
                    ctx.Response.ContentType = "text/css; charset=utf-8";
                    body = Encoding.UTF8.GetBytes("body{margin:0;padding:28px;background:#0e0f12;color:#e8eaef;font:15px/1.5 Segoe UI,sans-serif}.card{background:#17191f;border:1px solid #2b2f3a;border-radius:12px;padding:20px}h1{margin:0 0 8px;font-size:20px;color:#7cc4ff}");
                }
                else
                {
                    ctx.Response.ContentType = "text/html; charset=utf-8";
                    body = Encoding.UTF8.GetBytes(
                        $"<!doctype html><html><head><link rel=\"stylesheet\" href=\"/p/{tok}/style.css\"></head>" +
                        "<body><div class=\"card\"><h1>Keyless WebView2 Preview</h1><p id=\"status\">JS pending</p></div>" +
                        "<script>document.getElementById('status').textContent='Sandboxed HTML + CSS + JS OK';</script></body></html>");
                }
                ctx.Response.ContentLength64 = body.Length;
                await ctx.Response.OutputStream.WriteAsync(body, cts.Token);
                ctx.Response.Close();
            }
        });

        byte[] png = Array.Empty<byte>();
        string initErr = null;
        bool navOk = false;
        var done = new ManualResetEventSlim(false);
        var udf = Path.Combine(Path.GetTempPath(), "keyless-wv2-test-" + Guid.NewGuid().ToString("N")[..8]);

        var sta = new Thread(() =>
        {
            const uint WS_POPUP = 0x80000000;
            var hwnd = CreateWindowExW(0, "STATIC", "KeylessWV2Test", WS_POPUP, 0, 0, 720, 480, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) { initErr = "CreateWindowExW returned 0"; done.Set(); return; }
            var host = new WebView2Host(port, tok, udf);
            host.InitializationFailed += err => initErr = err;
            host.Navigate($"http://127.0.0.1:{port}/p/{tok}/index.html");

            var initTask = host.InitOnHwndForTestAsync(hwnd, 720, 480);
            var deadline = DateTime.UtcNow.AddSeconds(20);
            bool captureStarted = false;
            Task<byte[]> capTask = null;

            while (DateTime.UtcNow < deadline && initErr == null)
            {
                while (PeekMessageW(out var msg, IntPtr.Zero, 0, 0, 1))
                {
                    TranslateMessage(ref msg);
                    DispatchMessageW(ref msg);
                }
                if (initTask.IsCompleted && !captureStarted && host.WaitForNavigationCompletedAsync(0).GetAwaiter().GetResult())
                {
                    navOk = true;
                    captureStarted = true;
                    capTask = host.CapturePreviewPngAsync();
                }
                if (capTask != null && capTask.IsCompleted)
                {
                    png = capTask.GetAwaiter().GetResult();
                    break;
                }
                Thread.Sleep(15);
            }

            host.Dispose();
            DestroyWindow(hwnd);
            done.Set();
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        Assert.True(done.Wait(25000), "WebView2 integration test timed out");

        cts.Cancel();
        try { listener.Stop(); } catch { }
        try { Directory.Delete(udf, true); } catch { }

        Assert.Null(initErr);
        Assert.True(navOk, "WebView2 NavigationCompleted did not succeed");
        Assert.True(png.Length > 1000, $"Expected rendered PNG > 1000 bytes, got {png.Length}");

        var outDir = Path.Combine(FindRepoRoot(), "bin", "pv-check");
        Directory.CreateDirectory(outDir);
        var outFile = Path.Combine(outDir, "webview2-preview.png");
        File.WriteAllBytes(outFile, png);
        Assert.True(File.Exists(outFile));
    }

    static string FindRepoRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "KeylessHarness.sln"))) d = d.Parent;
        return d?.FullName ?? AppContext.BaseDirectory;
    }

    static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam; public IntPtr lParam; public uint time; public int ptX; public int ptY; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);

    [DllImport("user32.dll")]
    static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool PeekMessageW(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    static extern bool TranslateMessage(ref MSG msg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr DispatchMessageW(ref MSG msg);
}
#endif
