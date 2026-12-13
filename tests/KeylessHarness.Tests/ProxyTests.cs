using System.Net;
using System.Text.Json.Nodes;
using KeylessHarness;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>
/// P-13: one proxy for everything the program does on the internet — the web tools, the update check,
/// the tool downloads and the tunnel processes.
/// </summary>
public class ProxyTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("127.0.0.1:7890", "http://127.0.0.1:7890")]
    [InlineData("http://127.0.0.1:7890", "http://127.0.0.1:7890")]
    [InlineData(" HTTP://proxy.local:3128 ", "http://proxy.local:3128")]
    [InlineData("https://proxy.local:8443", "https://proxy.local:8443")]
    [InlineData("socks5://127.0.0.1:1080", "socks5://127.0.0.1:1080")]
    [InlineData("socks5h://127.0.0.1:1080", "socks5://127.0.0.1:1080")]
    [InlineData("user:secret@proxy.local:8080", "http://user:secret@proxy.local:8080")]
    public void Proxy_addresses_are_normalized(string raw, string want)
    {
        Assert.Equal(want, App.NormalizeProxy(raw, out var error));
        Assert.Null(error);
    }

    [Theory]
    [InlineData("ftp://proxy.local:21", "Proxy: only http, https and socks5 addresses are supported")]
    [InlineData("http://proxy.local:8080/path", "Proxy: an address is host and port, without a path")]
    [InlineData("http://proxy.local:8080?x=1", "Proxy: an address is host and port, without a path")]
    [InlineData("http://", "Proxy: use http://host:port, https://host:port or socks5://host:port")]
    [InlineData("not a proxy", "Proxy: use http://host:port, https://host:port or socks5://host:port")]
    [InlineData("proxy.local", "Proxy: give the port, for example 127.0.0.1:7890")]
    [InlineData("http://proxy.local", "Proxy: give the port, for example 127.0.0.1:7890")]
    [InlineData("socks5://proxy.local", "Proxy: give the port, for example 127.0.0.1:7890")]
    [InlineData("http://[::1]", "Proxy: give the port, for example 127.0.0.1:7890")]
    public void A_bad_address_is_rejected_with_a_reason_and_keeps_the_old_one(string raw, string want)
    {
        Assert.Null(App.NormalizeProxy(raw, out var error));
        Assert.Equal(want, error);

        using var app = new TestApp();
        app.ApplyProxy("http://127.0.0.1:7890");
        app.ApplySettings(new JsonObject { ["proxy"] = raw }, true);
        Assert.Equal("http://127.0.0.1:7890", app.proxy);
    }

    [Fact]
    public void A_too_long_address_is_rejected()
    {
        var raw = "http://proxy.local:" + new string('7', 300);
        Assert.Null(App.NormalizeProxy(raw, out var error));
        Assert.Equal("Proxy: the address is too long", error);
    }

    [Fact]
    public void The_tunnel_processes_get_the_proxy_in_their_environment()
    {
        using var app = new TestApp();
        app.ApplyProxy("127.0.0.1:7890");

        var env = app.ProxyEnv(new Dictionary<string, string> { ["NGROK_AUTHTOKEN"] = "t" });
        Assert.Equal("http://127.0.0.1:7890", env["HTTP_PROXY"]);
        Assert.Equal("http://127.0.0.1:7890", env["HTTPS_PROXY"]);
        Assert.Equal("http://127.0.0.1:7890", env["ALL_PROXY"]);
        Assert.Equal(App.NoProxyList, env["NO_PROXY"]);
        Assert.Contains("localhost", App.NoProxyList);
        Assert.Equal("t", env["NGROK_AUTHTOKEN"]); // the token of the tunnel is kept

        app.ApplyProxy("");
        var plain = app.ProxyEnv();
        Assert.False(plain.ContainsKey("HTTP_PROXY"));
        Assert.False(plain.ContainsKey("ALL_PROXY"));
    }

    [Fact]
    public void The_proxy_is_saved_in_the_settings_and_shown_to_the_ui()
    {
        using var app = new TestApp();
        app.ApplySettings(new JsonObject { ["proxy"] = "socks5://127.0.0.1:1080" }, true);

        Assert.Equal("socks5://127.0.0.1:1080", app.proxy);
        Assert.Equal("socks5://127.0.0.1:1080", Js.Str(app.CurrentSettings()["proxy"]));
        var cfg = JsonNode.Parse(File.ReadAllText(app.CONFIG_FILE)) as JsonObject;
        Assert.Equal("socks5://127.0.0.1:1080", Js.Str(cfg?["settings"]?["proxy"]));

        app.ApplySettings(new JsonObject { ["proxy"] = "" }, true); // empty clears it
        Assert.Equal("", app.proxy);
    }

    [Theory]
    [InlineData("http://[::1]:8080", "http://[::1]:8080")]
    [InlineData("socks5://user:secret@[::1]:1080", "socks5://user:secret@[::1]:1080")]
    public void An_ipv6_proxy_keeps_its_brackets(string raw, string want)
    {
        Assert.Equal(want, App.NormalizeProxy(raw, out var error));
        Assert.Null(error);
    }

    [Fact]
    public void The_web_tools_and_simple_clients_use_the_proxy()
    {
        using var web = App.WebToolHandler("http://127.0.0.1:7890");
        Assert.Equal(new Uri("http://127.0.0.1:7890"), ((WebProxy)web.Proxy).Address);
        Assert.Null(App.WebToolHandler("").Proxy);

        using var simple = App.SimpleHandler("socks5://127.0.0.1:1080");
        Assert.Equal(new Uri("socks5://127.0.0.1:1080"), ((WebProxy)simple.Proxy).Address);
        Assert.Null(App.SimpleHandler("").Proxy);
    }

    [Fact]
    public void The_proxy_login_goes_to_credentials_instead_of_the_address()
    {
        using var web = App.WebToolHandler("http://user:secret@proxy.local:8080");
        var wp = (WebProxy)web.Proxy!;
        Assert.Equal(new Uri("http://proxy.local:8080"), wp.Address); // the login is not part of the address
        var wc = Assert.IsType<NetworkCredential>(wp.Credentials);
        Assert.Equal("user", wc.UserName);
        Assert.Equal("secret", wc.Password);

        // the user info is escaped in the URI; the proxy wants the real characters
        using var simple = App.SimpleHandler("socks5://us%40er:p%3Ass@proxy.local:1080");
        var sp = (WebProxy)simple.Proxy!;
        Assert.Equal(new Uri("socks5://proxy.local:1080"), sp.Address);
        var sc = Assert.IsType<NetworkCredential>(sp.Credentials);
        Assert.Equal("us@er", sc.UserName);
        Assert.Equal("p:ss", sc.Password);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("http://127.0.0.1:7890", "http://127.0.0.1:7890")]
    [InlineData("http://user:secret@proxy.local:8080", "http://***@proxy.local:8080")]
    [InlineData("socks5://user:secret@[::1]:1080", "socks5://***@[::1]:1080")]
    public void A_redacted_proxy_hides_the_login(string raw, string want)
        => Assert.Equal(want, App.RedactProxy(raw));

    [Fact]
    public void A_phone_or_lan_view_never_sees_the_proxy_login()
    {
        var m = typeof(App).GetMethod("ForClient", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(m);
        var state = new JsonObject
        {
            ["bearer"] = "b",
            ["settings"] = new JsonObject { ["proxy"] = "http://user:secret@proxy.local:8080", ["mode"] = "ask" },
        };

        var lan = (JsonObject)m!.Invoke(null, new object[] { "state", state, true, false })!;
        Assert.Equal("", Js.Str(((JsonObject)lan["settings"]!)["proxy"]));
        Assert.Equal("ask", Js.Str(((JsonObject)lan["settings"]!)["mode"])); // the rest of the settings stays

        var local = (JsonObject)m.Invoke(null, new object[] { "state", state, false, false })!; // this PC keeps it
        Assert.Equal("http://user:secret@proxy.local:8080", Js.Str(((JsonObject)local["settings"]!)["proxy"]));
    }

    [Fact]
    public void Tunnel_helper_programs_get_the_proxy_too()
    {
        var tunnel = File.ReadAllText(T.RepoFile("src/KeylessHarness/App.Tunnel.cs"));
        Assert.Contains("ChildProc.BaseEnv(ProxyEnv())", tunnel);
        Assert.DoesNotContain("ChildProc.BaseEnv()", tunnel);
        Assert.Contains("async Task<(int code, string output)> RunTool(", tunnel); // instance method: ProxyEnv belongs to the App
    }

    [Fact]
    public void The_settings_endpoint_checks_the_proxy_and_keeps_it_on_this_pc()
    {
        var http = File.ReadAllText(T.RepoFile("src/KeylessHarness/App.Http.cs"));
        Assert.Contains("var np = NormalizeProxy(Js.Str(body[\"proxy\"]), out var perr);", http);
        Assert.Contains("if (np == null) return (false, perr);", http);
        Assert.Contains("else body.Remove(\"proxy\");", http); // a phone cannot change the proxy of this PC
        // one restart for a tunnel change and a proxy change, and only after the proxy is applied
        Assert.Contains("if ((tunnelChanged || proxyChanged) && args.Tunnel) RestartTunnel();", http);
        Assert.DoesNotContain("if (proxyChanged && args.Tunnel) RestartTunnel();", http);
        Assert.True(http.IndexOf("ApplySettings(body, true);", StringComparison.Ordinal)
                    < http.IndexOf("if ((tunnelChanged || proxyChanged) && args.Tunnel) RestartTunnel();", StringComparison.Ordinal));
    }

    [Fact]
    public void The_web_ui_and_the_desktop_settings_have_the_proxy_field()
    {
        var ui = File.ReadAllText(T.RepoFile("src/KeylessHarness/Web/ui.html"));
        Assert.Contains("id=\"s_proxy\"", ui);
        Assert.Contains("proxy: state.remote ? undefined : S$('s_proxy').value.trim()", ui);
        Assert.Contains("S$('s_proxy').value = state.remote ? '' : (c.proxy || '')", ui);

        var panels = File.ReadAllText(T.RepoFile("src/KeylessHarness/Desktop/Panels.cs"));
        Assert.Contains("Field(\"Proxy for the internet\", proxyBox,", panels);
        Assert.Contains("[\"proxy\"] = (proxyBox.Text ?? \"\").Trim(),", panels);
    }

    [Fact]
    public void The_new_proxy_strings_have_russian_translations()
    {
        var ru = (JsonObject)JsonNode.Parse(File.ReadAllText(T.RepoFile("src/KeylessHarness/Resources/ru.json")))!;
        var keys = new[]
        {
            "Proxy for the internet",
            "Proxy for the internet (empty: system default)",
            "http://host:port, https://host:port or socks5://host:port. Used by the web tools, the update check and the tunnels (ngrok, cloudflared, tailscale).",
            "http://host:port, https://host:port or socks5://host:port. Used by the web tools (fetch_url, http_request, download_file), the update check, the tool downloads and the tunnels (ngrok, cloudflared, tailscale). Empty: the system proxy of Windows, or a direct connection when it has none.",
        };
        foreach (var k in keys)
        {
            var v = Js.StrOrNull(ru[k]);
            Assert.False(string.IsNullOrWhiteSpace(v), $"no Russian translation for: {k}");
            Assert.Contains(v!, ch => ch >= '\u0400' && ch <= '\u04FF');
        }
    }
}
