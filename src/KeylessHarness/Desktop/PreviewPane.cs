using System;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using KeylessHarness.Core;
using static KeylessHarness.Desktop.UiKit;

namespace KeylessHarness.Desktop;

/// <summary>P-pv: navigation decision for a URL requested inside the embedded HTML preview.</summary>
public enum PreviewNavDecision
{
    Allow,
    OpenExternal,
    Block,
}

/// <summary>
/// P-pv: strict navigation whitelist for embedded HTML preview.
/// Only the local loopback server's sandboxed preview route <c>http://127.0.0.1:&lt;port&gt;/p/&lt;token&gt;/...</c>
/// (plus <c>about:blank</c>) may load inside the WebView. External http(s) links open in the system browser;
/// Keyless's own non-preview routes and every other scheme (<c>file://</c>, <c>javascript:</c>, <c>data:</c>, ...)
/// are blocked.
/// </summary>
public static class PreviewNavPolicy
{
    public static PreviewNavDecision Evaluate(string targetUrl, int expectedPort, string expectedToken, bool isUserInitiated = false)
    {
        if (string.IsNullOrWhiteSpace(targetUrl)) return PreviewNavDecision.Block;
        var trimmed = targetUrl.Trim();
        if (string.Equals(trimmed, "about:blank", StringComparison.OrdinalIgnoreCase))
            return PreviewNavDecision.Allow;

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return PreviewNavDecision.Block;

        var isHttp = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        if (!isHttp && !isHttps)
            return PreviewNavDecision.Block;

        // Requests targeting Keyless's own loopback port may ONLY access the active /p/<token>/... route.
        var host = uri.IdnHost.Trim('[', ']');
        var isOwnLoopback = string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase);
        if (isOwnLoopback && expectedPort > 0 && uri.Port == expectedPort)
        {
            if (!isHttp || string.IsNullOrWhiteSpace(expectedToken))
                return PreviewNavDecision.Block;

            // Reject raw traversal attempts in either original string or decoded path.
            var rawPath = uri.GetComponents(UriComponents.Path, UriFormat.UriEscaped);
            if (rawPath.Contains("..", StringComparison.Ordinal) ||
                rawPath.Contains("%2e", StringComparison.OrdinalIgnoreCase) ||
                rawPath.Contains("%5c", StringComparison.OrdinalIgnoreCase) ||
                rawPath.Contains('\\'))
                return PreviewNavDecision.Block;

            var prefix = "/p/" + expectedToken;
            var path = uri.AbsolutePath;
            if (string.Equals(path, prefix, StringComparison.Ordinal) ||
                path.StartsWith(prefix + "/", StringComparison.Ordinal))
                return PreviewNavDecision.Allow;

            return PreviewNavDecision.Block;
        }

        // Never allow script-driven external tab spawning, and never open loopback/private/link-local/ULA hosts externally.
        if (!isUserInitiated || IsNonPublicHost(host))
            return PreviewNavDecision.Block;

        return PreviewNavDecision.OpenExternal;
    }

    public static bool IsAllowed(string targetUrl, int expectedPort, string expectedToken)
        => Evaluate(targetUrl, expectedPort, expectedToken, isUserInitiated: false) == PreviewNavDecision.Allow;

    /// <summary>Returns true for loopback, private (RFC 1918), link-local, CGNAT, ULA, unspecified, or local-domain hosts.</summary>
    public static bool IsNonPublicHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return true;
        var h = host.Trim().TrimEnd('.').Trim('[', ']');
        if (string.Equals(h, "localhost", StringComparison.OrdinalIgnoreCase) ||
            h.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            h.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!System.Net.IPAddress.TryParse(h, out var ip))
            return false;

        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 0) return true;                                  // 0.0.0.0/8 unspecified
            if (b[0] == 127) return true;                                // 127.0.0.0/8 loopback
            if (b[0] == 10) return true;                                 // 10.0.0.0/8 RFC1918
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return true;    // 172.16.0.0/12 RFC1918
            if (b[0] == 192 && b[1] == 168) return true;                 // 192.168.0.0/16 RFC1918
            if (b[0] == 169 && b[1] == 254) return true;                 // 169.254.0.0/16 link-local
            if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return true;   // 100.64.0.0/10 CGNAT
            return false;
        }
        if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
        {
            if (System.Net.IPAddress.IsLoopback(ip) || ip.Equals(System.Net.IPAddress.IPv6None) || ip.Equals(System.Net.IPAddress.IPv6Any))
                return true;
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
            var b = ip.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return true;                      // fc00::/7 ULA
            return false;
        }
        return true;
    }

    /// <summary>Extracts the 12-hex preview token from a relative preview path like <c>/p/abcdef012345/index.html</c>.</summary>
    public static string ExtractToken(string previewPath)
    {
        if (string.IsNullOrWhiteSpace(previewPath)) return "";
        var p = previewPath.Trim();
        if (!p.StartsWith("/p/", StringComparison.Ordinal)) return "";
        var rest = p[3..];
        var slash = rest.IndexOf('/');
        var tok = slash >= 0 ? rest[..slash] : rest;
        return tok.Length > 0 && tok.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_') ? tok : "";
    }
}

/// <summary>P-pv: abstraction over the embedded preview surface (WebView2 on Windows, fallback browser, or test fake).</summary>
public interface IPreviewHost : IDisposable
{
    Control Control { get; }
    bool IsEmbedded { get; }
    event Action<string> ExternalNavigationRequested;
    event Action<string> InitializationFailed;
    void Navigate(string url);
    void Reload();
}

/// <summary>
/// P-pv: right-hand HTML preview panel for <c>show_html</c> (parity with Web <c>#pv</c>).
/// Hosts an <see cref="IPreviewHost"/> (WebView2 on Windows) and falls back cleanly to <see cref="EdgeAppHost"/>
/// when the embedded runtime is unavailable or fails to initialize.
/// </summary>
public sealed class PreviewPane : IDisposable
{
    public Border Root { get; }
    public string CurrentUrl { get; private set; } = "";
    public string CurrentToken { get; private set; } = "";
    public int CurrentPort { get; private set; }
    public bool UsingFallback { get; private set; }
    public bool IsOpen { get; private set; }
    public event Action Closed;

    readonly Func<int, string, IPreviewHost> _hostFactory;
    readonly Func<IPreviewHost> _fallbackFactory;
    readonly Action<string> _openExternal;
    readonly TextBlock _title;
    readonly Grid _body;
    IPreviewHost _host;

    public PreviewPane(
        Func<int, string, IPreviewHost> hostFactory = null,
        Func<IPreviewHost> fallbackFactory = null,
        Action<string> openExternal = null)
    {
        _openExternal = openExternal ?? (u => App.OpenInSystemShell(u));
        _fallbackFactory = fallbackFactory ?? (() => new EdgeAppHost(_openExternal));
        _hostFactory = hostFactory ?? CreateDefaultHost;

        _title = new TextBlock
        {
            Name = "PreviewTitle",
            Text = Loc.T("Preview"),
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = Text,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        const string reloadIcon = "M21 12a9 9 0 1 1-3-6.7L21 8 M21 3v5h-5";
        var reloadBtn = IconBtn(reloadIcon, Loc.T("Reload"), Reload, 14);
        reloadBtn.Name = "PreviewReloadBtn";
        var extBtn = IconBtn(Ic.External, Loc.T("Open in browser"), () => { if (!string.IsNullOrEmpty(CurrentUrl)) _openExternal(CurrentUrl); }, 14);
        extBtn.Name = "PreviewExternalBtn";
        var closeBtn = IconBtn(Ic.X, Loc.T("Close"), Close, 14);
        closeBtn.Name = "PreviewCloseBtn";

        var acts = Row(reloadBtn, extBtn, closeBtn);
        var hdrInner = new DockPanel { Height = 46, Margin = new Thickness(12, 0, 10, 0) };
        DockPanel.SetDock(acts, Dock.Right);
        hdrInner.Children.Add(acts);
        hdrInner.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Icon(Ic.Globe, 14, Text2), _title },
        });
        var hdr = new Border { BorderBrush = Edge, BorderThickness = new Thickness(0, 0, 0, 1), Child = hdrInner };

        _body = new Grid { Name = "PreviewBody", Background = Surface };

        var layout = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        Grid.SetRow(hdr, 0); layout.Children.Add(hdr);
        Grid.SetRow(_body, 1); layout.Children.Add(_body);

        Root = new Border
        {
            Name = "PreviewPaneRoot",
            Background = Surface,
            BorderBrush = Edge,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(RadiusSheet),
            ClipToBounds = true,
            IsVisible = false,
            Child = layout,
        };
    }

    static IPreviewHost CreateDefaultHost(int port, string token)
    {
#if KEYLESS_WEBVIEW2
        if (OperatingSystem.IsWindows())
            return new WebView2Host(port, token);
#endif
        return new EdgeAppHost(u => App.OpenInSystemShell(u));
    }

    public void Open(string url, string name, int port, string token)
    {
        if (!PreviewNavPolicy.IsAllowed(url, port, token)) return;

        var needNewHost = _host == null || CurrentPort != port || !string.Equals(CurrentToken, token, StringComparison.Ordinal);
        CurrentUrl = url;
        CurrentPort = port;
        CurrentToken = token;
        _title.Text = string.IsNullOrWhiteSpace(name) ? Loc.T("Preview") : name;
        IsOpen = true;
        Root.IsVisible = true;

        if (needNewHost)
        {
            DisposeHost();
            UsingFallback = false;
            try
            {
                var h = _hostFactory(port, token) ?? _fallbackFactory();
                AttachHost(h);
            }
            catch (Exception ex)
            {
                SwitchToFallback(ex.Message);
                return;
            }
        }

        try { _host?.Navigate(url); }
        catch (Exception ex) { SwitchToFallback(ex.Message); }
    }

    void AttachHost(IPreviewHost host)
    {
        _host = host;
        _host.ExternalNavigationRequested += OnExternalNavigation;
        _host.InitializationFailed += SwitchToFallback;

        _body.Children.Clear();
        if (host.IsEmbedded && host.Control != null)
        {
            UsingFallback = false;
            _body.Children.Add(host.Control);
        }
        else
        {
            UsingFallback = true;
            _body.Children.Add(BuildFallbackCard(null));
        }
    }

    void OnExternalNavigation(string url)
    {
        // Defense in depth: only forward URLs that the policy classifies as external http(s).
        if (PreviewNavPolicy.Evaluate(url, CurrentPort, CurrentToken, isUserInitiated: true) == PreviewNavDecision.OpenExternal)
            _openExternal(url);
    }

    void SwitchToFallback(string reason)
    {
        if (UsingFallback) return;
        DisposeHost();
        UsingFallback = true;
        try
        {
            var fb = _fallbackFactory();
            _host = fb;
            _body.Children.Clear();
            _body.Children.Add(BuildFallbackCard(reason));
            if (!string.IsNullOrEmpty(CurrentUrl)) fb.Navigate(CurrentUrl);
        }
        catch
        {
            _body.Children.Clear();
            _body.Children.Add(BuildFallbackCard(reason));
        }
    }

    Control BuildFallbackCard(string reason)
    {
        var openBtn = Btn(Loc.T("Open in browser"), () => { if (!string.IsNullOrEmpty(CurrentUrl)) _openExternal(CurrentUrl); }, "primary");
        openBtn.Name = "PreviewFallbackOpenBtn";
        openBtn.HorizontalAlignment = HorizontalAlignment.Center;

        var items = new StackPanel
        {
            Name = "PreviewFallbackCard",
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 300,
            Margin = new Thickness(20),
            Children =
            {
                new TextBlock { Text = Loc.T("Opened in browser"), FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = Text, HorizontalAlignment = HorizontalAlignment.Center },
                new TextBlock { Text = Loc.T("Embedded preview is not available on this machine. The page opened in an external browser window."), FontSize = 12.5, Foreground = Text2, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                openBtn,
            },
        };
        if (!string.IsNullOrWhiteSpace(reason))
            items.Children.Add(new TextBlock { Text = reason, FontSize = 11, Foreground = Text3, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center });
        return items;
    }

    public void Reload()
    {
        if (!string.IsNullOrEmpty(CurrentUrl))
            _host?.Reload();
    }

    public void Close()
    {
        if (!IsOpen && !Root.IsVisible) return;
        IsOpen = false;
        Root.IsVisible = false;
        DisposeHost();
        CurrentUrl = "";
        CurrentToken = "";
        Closed?.Invoke();
    }

    void DisposeHost()
    {
        if (_host == null) return;
        _host.ExternalNavigationRequested -= OnExternalNavigation;
        _host.InitializationFailed -= SwitchToFallback;
        try { _host.Dispose(); } catch { }
        _host = null;
        _body.Children.Clear();
    }

    public void Dispose()
    {
        DisposeHost();
        IsOpen = false;
    }
}
