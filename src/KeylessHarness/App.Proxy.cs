using System.Net;

namespace KeylessHarness;

/// <summary>
/// P-13: one proxy for everything the program does on the internet — the web tools (fetch_url, http_request,
/// download_file), the update check, the tool downloads and the tunnel programs. The address lives in
/// Settings → Connection and is stored in config.json as settings.proxy; empty means the system proxy of
/// Windows, or a direct connection when the system has none.
/// </summary>
public partial class App
{
    /// <summary>The normalized proxy address, "" when the system decides (usually a direct connection).</summary>
    public string proxy = "";

    static readonly string[] ProxySchemes = { "http", "https", "socks5" };

    /// <summary>
    /// Checks what the user typed and returns the address to store, or null when it is not a usable proxy
    /// (error then says why). "host:port" is read as http; "user:pass@host:port" is accepted too.
    /// </summary>
    public static string NormalizeProxy(string raw, out string error)
    {
        error = null;
        var s = (raw ?? "").Trim();
        if (s.Length == 0) return "";
        if (s.Length > 300) { error = "Proxy: the address is too long"; return null; }
        if (!s.Contains("://", StringComparison.Ordinal)) s = "http://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || string.IsNullOrEmpty(u.Host) || u.HostNameType == UriHostNameType.Unknown)
        { error = "Proxy: use http://host:port, https://host:port or socks5://host:port"; return null; }
        var scheme = u.Scheme.ToLowerInvariant();
        if (scheme == "socks5h") scheme = "socks5"; // .NET resolves names through a socks5 proxy anyway
        if (!ProxySchemes.Contains(scheme)) { error = "Proxy: only http, https and socks5 addresses are supported"; return null; }
        if (u.AbsolutePath.Trim('/').Length > 0 || u.Query.Length > 0 || u.Fragment.Length > 0)
        { error = "Proxy: an address is host and port, without a path"; return null; }
        // Uri fills in the default port, so asking it alone would accept "proxy.local" as port 80; the user has to write it
        if (!HasExplicitPort(s) || u.Port <= 0) { error = "Proxy: give the port, for example 127.0.0.1:7890"; return null; }
        // the user info (user:secret) is part of the address when the proxy needs a login
        var address = u.GetComponents(UriComponents.UserInfo | UriComponents.HostAndPort, UriFormat.UriEscaped);
        return $"{scheme}://{address}";
    }

    /// <summary>True when the address itself names a port ("host:8080", "[::1]:1080") — a default port does not count.</summary>
    static bool HasExplicitPort(string s)
    {
        var schemeEnd = s.IndexOf("://", StringComparison.Ordinal);
        var authority = s[(schemeEnd + 3)..];
        var stop = authority.IndexOfAny(new[] { '/', '?', '#' });
        if (stop >= 0) authority = authority[..stop];
        var at = authority.LastIndexOf('@');           // a password may contain '@', the last one separates the host
        if (at >= 0) authority = authority[(at + 1)..];
        if (authority.StartsWith('[')) return authority.IndexOf("]:", StringComparison.Ordinal) > 0; // IPv6: [::1]:1080
        return authority.LastIndexOf(':') > 0;
    }

    /// <summary>The address as it may be shown to an agent or written to a log: the login becomes ***.</summary>
    public static string RedactProxy(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value ?? "";
        if (!Uri.TryCreate(value, UriKind.Absolute, out var u) || u.UserInfo.Length == 0) return value;
        return $"{u.Scheme}://***@{u.GetComponents(UriComponents.HostAndPort, UriFormat.UriEscaped)}";
    }

    /// <summary>
    /// A WebProxy for the address. .NET does not take the login from the URI: without Credentials the proxy
    /// answers 407 and user:pass@host:port silently fails, so the user info goes to Credentials (unescaped).
    /// </summary>
    static WebProxy ProxyFor(Uri pu)
    {
        var bare = new Uri($"{pu.Scheme}://{pu.GetComponents(UriComponents.HostAndPort, UriFormat.UriEscaped)}");
        var wp = new WebProxy(bare) { BypassProxyOnLocal = true };
        if (pu.UserInfo.Length == 0) return wp;
        var at = pu.UserInfo.IndexOf(':');
        var user = at >= 0 ? pu.UserInfo[..at] : pu.UserInfo;
        var pass = at >= 0 ? pu.UserInfo[(at + 1)..] : "";
        wp.Credentials = new NetworkCredential(Uri.UnescapeDataString(user), Uri.UnescapeDataString(pass));
        return wp;
    }

    static bool TryProxyUri(string value, out Uri uri)
    {
        uri = null;
        return !string.IsNullOrWhiteSpace(value) && Uri.TryCreate(value, UriKind.Absolute, out uri);
    }

    /// <summary>The handler of the web tools: no automatic redirects (every hop is checked again), no cookies.</summary>
    public static SocketsHttpHandler WebToolHandler(string proxyUrl)
    {
        var h = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
        };
        if (TryProxyUri(proxyUrl, out var pu)) h.Proxy = ProxyFor(pu);
        return h;
    }

    /// <summary>The handler of the simple clients: the update check and the tunnel tool downloads.</summary>
    public static HttpClientHandler SimpleHandler(string proxyUrl)
    {
        var h = new HttpClientHandler();
        if (TryProxyUri(proxyUrl, out var pu)) h.Proxy = ProxyFor(pu);
        return h;
    }

    static HttpClient MakeWebHttp(string proxyUrl) => new(WebToolHandler(proxyUrl)) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// The environment of a child process: the proxy goes to ngrok, cloudflared and tailscale through
    /// HTTP(S)_PROXY/ALL_PROXY (and their lowercase forms, for macOS and Linux), so they use it too.
    /// </summary>
    public Dictionary<string, string> ProxyEnv(IDictionary<string, string> extra = null)
    {
        var env = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (extra != null) foreach (var kv in extra) env[kv.Key] = kv.Value;
        if (string.IsNullOrEmpty(proxy)) return env;
        foreach (var k in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "http_proxy", "https_proxy", "all_proxy" }) env[k] = proxy;
        if (!env.ContainsKey("NO_PROXY")) env["NO_PROXY"] = NoProxyList;
        if (!env.ContainsKey("no_proxy")) env["no_proxy"] = NoProxyList;
        return env;
    }

    /// <summary>This PC is never sent through the proxy: the tunnels and the web UI talk to it directly.</summary>
    public const string NoProxyList = "localhost,127.0.0.1,::1";

    /// <summary>Recreates the shared web client so the new address is used by the next request.</summary>
    public void ApplyProxy(string value)
    {
        var np = NormalizeProxy(value, out _);
        if (np == null || np == proxy) return; // a bad address never replaces a working one
        proxy = np;
        Web = MakeWebHttp(proxy);
    }
}
