using System;
using System.Diagnostics;
using System.IO;
using Avalonia.Controls;

namespace KeylessHarness.Desktop;

/// <summary>
/// P-pv: fallback preview host when WebView2 is unavailable (missing runtime, non-Windows OS, or init error).
/// Opens the sandboxed local preview URL in an Edge app window (<c>msedge --app=&lt;url&gt;</c>) on Windows,
/// or in the system browser otherwise.
/// </summary>
public sealed class EdgeAppHost : IPreviewHost
{
    readonly Action<string> _openBrowser;
    string _lastUrl = "";

    public EdgeAppHost(Action<string> openBrowser = null)
    {
        _openBrowser = openBrowser ?? (u => App.OpenInSystemShell(u));
    }

    public Control Control => null;
    public bool IsEmbedded => false;
    public event Action<string> ExternalNavigationRequested { add { } remove { } }
    public event Action<string> InitializationFailed { add { } remove { } }

    public void Navigate(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        // Never fall back to file:// — only open http(s) URLs served by Keyless.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return;

        _lastUrl = url;
        var edge = FindEdgeExe();
        if (edge != null)
        {
            try
            {
                var psi = new ProcessStartInfo(edge) { UseShellExecute = false };
                psi.ArgumentList.Add("--app=" + url);
                Process.Start(psi);
                return;
            }
            catch { }
        }
        _openBrowser(url);
    }

    public void Reload()
    {
        if (!string.IsNullOrEmpty(_lastUrl)) Navigate(_lastUrl);
    }

    public void Dispose() { }

    public static string FindEdgeExe()
    {
        if (!OperatingSystem.IsWindows()) return null;
        string[] candidates =
        {
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        };
        foreach (var c in candidates)
            if (File.Exists(c)) return c;
        return null;
    }
}
