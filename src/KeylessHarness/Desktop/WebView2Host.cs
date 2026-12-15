using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
#if KEYLESS_WEBVIEW2
using Microsoft.Web.WebView2.Core;
#endif

namespace KeylessHarness.Desktop;

/// <summary>
/// P-pv: embedded Windows HTML preview built on <see cref="NativeControlHost"/> + <c>Microsoft.Web.WebView2</c>.
/// Enforces <see cref="PreviewNavPolicy"/> on <c>NavigationStarting</c> and <c>NewWindowRequested</c>, disables
/// host objects / autofill / password saving (and DevTools in Release), and uses an isolated profile folder
/// (<c>~/.keyless/webview2</c>).
/// </summary>
public sealed class WebView2Host : NativeControlHost, IPreviewHost
{
    readonly int _port;
    readonly string _token;
    readonly string _userDataFolder;
    string _pendingUrl;
    bool _disposed;
    IntPtr _hwnd;
    TaskCompletionSource<bool> _navTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

#if KEYLESS_WEBVIEW2
    CoreWebView2Controller _controller;
    CoreWebView2 _core;
#endif

    public WebView2Host(int port, string token, string userDataFolder = null)
    {
        _port = port;
        _token = token ?? "";
        _userDataFolder = string.IsNullOrWhiteSpace(userDataFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".keyless", "webview2")
            : userDataFolder;
        SizeChanged += (_, _) => SyncBounds();
    }

    public Control Control => this;
    public bool IsEmbedded => true;
    public event Action<string> ExternalNavigationRequested;
    public event Action<string> InitializationFailed;

    public void Navigate(string url)
    {
        if (!PreviewNavPolicy.IsAllowed(url, _port, _token)) return;
        _pendingUrl = url;
        _navTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
#if KEYLESS_WEBVIEW2
        if (_core != null && !_disposed)
            _core.Navigate(url);
#endif
    }

    public void Reload()
    {
#if KEYLESS_WEBVIEW2
        if (_core != null && !_disposed)
            _core.Reload();
#endif
    }

    /// <summary>Waits for the next <c>NavigationCompleted</c> event (used by the Windows integration test).</summary>
    public async Task<bool> WaitForNavigationCompletedAsync(int timeoutMs = 15000)
    {
        var done = await Task.WhenAny(_navTcs.Task, Task.Delay(timeoutMs));
        return done == _navTcs.Task && _navTcs.Task.Result;
    }

    /// <summary>Captures the rendered WebView2 surface as PNG bytes (used by the Windows integration test).</summary>
    public async Task<byte[]> CapturePreviewPngAsync()
    {
#if KEYLESS_WEBVIEW2
        if (_core == null || _disposed) return Array.Empty<byte>();
        using var ms = new MemoryStream();
        await _core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
        return ms.ToArray();
#else
        return await Task.FromResult(Array.Empty<byte>());
#endif
    }

#if KEYLESS_WEBVIEW2
    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        if (!OperatingSystem.IsWindows())
            return base.CreateNativeControlCore(parent);

        const uint WS_CHILD = 0x40000000;
        const uint WS_VISIBLE = 0x10000000;
        const uint WS_CLIPCHILDREN = 0x02000000;
        _hwnd = CreateWindowExW(0, "STATIC", "", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN,
            0, 0, Math.Max(1, (int)Bounds.Width), Math.Max(1, (int)Bounds.Height),
            parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            Dispatcher.UIThread.Post(() => InitializationFailed?.Invoke("CreateWindowExW failed for WebView2 host"));
            return base.CreateNativeControlCore(parent);
        }

        _ = InitWebViewAsync(_hwnd);
        return new PlatformHandle(_hwnd, "HWND");
    }

    internal Task InitOnHwndForTestAsync(IntPtr hwnd, int width, int height)
    {
        _hwnd = hwnd;
        return InitWebViewAsync(hwnd, width, height);
    }

    async Task InitWebViewAsync(IntPtr hwnd, int? forcedW = null, int? forcedH = null)
    {
        try
        {
            Directory.CreateDirectory(_userDataFolder);
            var env = await CoreWebView2Environment.CreateAsync(browserExecutableFolder: null, userDataFolder: _userDataFolder);
            if (_disposed || hwnd != _hwnd) return;

            var controller = await env.CreateCoreWebView2ControllerAsync(hwnd);
            if (_disposed || hwnd != _hwnd) { controller.Close(); return; }

            _controller = controller;
            _core = controller.CoreWebView2;

            // Security hardening (docs/P-pv-design.md)
            var s = _core.Settings;
            s.AreHostObjectsAllowed = false;
            s.IsPasswordAutosaveEnabled = false;
            s.IsGeneralAutofillEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsBuiltInErrorPageEnabled = true;
#if !DEBUG
            s.AreDevToolsEnabled = false;
#endif

            _core.NavigationStarting += (_, e) =>
            {
                var decision = PreviewNavPolicy.Evaluate(e.Uri, _port, _token, e.IsUserInitiated);
                if (decision == PreviewNavDecision.Allow) return;
                e.Cancel = true;
                if (decision == PreviewNavDecision.OpenExternal)
                    Dispatcher.UIThread.Post(() => ExternalNavigationRequested?.Invoke(e.Uri));
            };

            // Subframes (<iframe>) may ONLY load the active local preview route or about:blank; never open external tabs.
            _core.FrameNavigationStarting += (_, e) =>
            {
                if (!PreviewNavPolicy.IsAllowed(e.Uri, _port, _token))
                    e.Cancel = true;
            };

            _core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                var decision = PreviewNavPolicy.Evaluate(e.Uri, _port, _token, e.IsUserInitiated);
                if (decision == PreviewNavDecision.OpenExternal)
                    Dispatcher.UIThread.Post(() => ExternalNavigationRequested?.Invoke(e.Uri));
            };

            _core.NavigationCompleted += (_, e) =>
            {
                _navTcs.TrySetResult(e.IsSuccess);
            };

            if (forcedW.HasValue && forcedH.HasValue) _controller.Bounds = new System.Drawing.Rectangle(0, 0, forcedW.Value, forcedH.Value);
            else SyncBounds();
            _controller.IsVisible = true;
            if (!string.IsNullOrEmpty(_pendingUrl))
                _core.Navigate(_pendingUrl);
        }
        catch (Exception ex)
        {
            if (!_disposed)
                Dispatcher.UIThread.Post(() => InitializationFailed?.Invoke(ex.Message));
        }
    }

    void SyncBounds()
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var w = Math.Max(1, (int)Math.Round(Bounds.Width * scale));
        var h = Math.Max(1, (int)Math.Round(Bounds.Height * scale));
        MoveWindow(_hwnd, 0, 0, w, h, true);
        if (_controller != null)
            _controller.Bounds = new System.Drawing.Rectangle(0, 0, w, h);
    }

    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        CloseController();
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        base.DestroyNativeControlCore(control);
    }

    void CloseController()
    {
        try { _controller?.Close(); } catch { }
        _controller = null;
        _core = null;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);
#else
    void SyncBounds() { }
    void CloseController() { }
#endif

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CloseController();
    }
}
