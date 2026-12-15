using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    // ─────────────────────────── HTTP helpers ───────────────────────────
    public static async Task<string> ReadBody(HttpContext ctx, int limit)
    {
        var ms = new MemoryStream();
        var buf = new byte[16384];
        int n;
        while ((n = await ctx.Request.Body.ReadAsync(buf)) > 0)
        {
            if (ms.Length + n > limit) throw new Exception("Request is too large");
            ms.Write(buf, 0, n);
        }
        return Js.Utf8.GetString(ms.ToArray());
    }

    public static async Task SendJson(HttpContext ctx, int status, JsonNode body, IDictionary<string, string> headers = null)
    {
        if (ctx.Response.HasStarted || ctx.RequestAborted.IsCancellationRequested) return;
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        if (headers != null) foreach (var kv in headers) ctx.Response.Headers[kv.Key] = kv.Value;
        try { await ctx.Response.WriteAsync(Js.Stringify(body)); } catch { }
    }

    static async Task Text(HttpContext ctx, int status, string text, string type = "text/plain; charset=utf-8", IDictionary<string, string> headers = null)
    {
        if (ctx.Response.HasStarted) return;
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = type;
        if (headers != null) foreach (var kv in headers) ctx.Response.Headers[kv.Key] = kv.Value;
        try { await ctx.Response.WriteAsync(text); } catch { }
    }

    static Task NotFound(HttpContext ctx) => Text(ctx, 404, "Not found", "text/plain");

    static string H(HttpContext ctx, string name) => ctx.Request.Headers.TryGetValue(name, out var v) ? v.ToString() : null;
    static string RemoteIp(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "";
    static bool IsLoopbackIp(string ip) => ip == "127.0.0.1" || ip == "::1" || ip == "::ffff:127.0.0.1";
    // ngrok, cloudflared and Tailscale Funnel connect from 127.0.0.1 too: any of their headers means "from the internet"
    static readonly string[] PROXY_HEADERS = { "x-forwarded-for", "x-forwarded-host", "x-forwarded-proto", "forwarded", "cf-connecting-ip", "cf-ray", "tailscale-funnel-request", "tailscale-user-login" };
    static bool ViaProxy(HttpContext ctx) => PROXY_HEADERS.Any(h => !string.IsNullOrEmpty(H(ctx, h)));

    /// <summary>The raw (still percent-encoded) path, like Node's url.pathname.</summary>
    static string RawPath(HttpContext ctx)
    {
        var raw = ctx.Features.Get<IHttpRequestFeature>()?.RawTarget ?? ctx.Request.Path.Value ?? "/";
        try { return new Uri("http://localhost" + (raw.StartsWith("/") ? raw : "/" + raw)).AbsolutePath; } catch { return ctx.Request.Path.Value ?? "/"; }
    }

    static Dictionary<string, string> Hd(params (string k, string v)[] kv) => kv.ToDictionary(x => x.k, x => x.v);
    const string UI_CSP = "default-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'self' 'unsafe-inline'; img-src 'self' data:";

    // ─────────────────────────── Web UI (localhost only) ───────────────────────────
    static string _uiHtml, _uiHtmlLang;
    internal static string UiHtml
    {
        get
        {
            var lang = Loc.Lang;
            if (_uiHtml != null && _uiHtmlLang == lang) return _uiHtml;
            _uiHtmlLang = lang;
            return _uiHtml = (Embedded.Text("ui.html") ?? "<h1>ui.html not found</h1>").Replace("/*__I18N__*/", Loc.Json, StringComparison.Ordinal);
        }
    }
    static readonly byte[] FAVICON_ICO = Embedded.Bytes("favicon.ico");
    static readonly byte[] APP_ICON_PNG = Embedded.Bytes("app-icon.png");
    string UiUrl() => $"http://127.0.0.1:{args.Port}/ui/{UI_TOKEN}";

    bool IsLocalRequest(HttpContext ctx) => IsLoopbackIp(RemoteIp(ctx)) && !ViaProxy(ctx);

    /// <summary>
    /// The request names this PC in its Host header (127.0.0.1, localhost or [::1] on our port). A page on another site that
    /// re-points its own domain to 127.0.0.1 (DNS rebinding) still sends its own host name, so it fails here.
    /// </summary>
    bool HostIsLocal(HttpContext ctx)
    {
        var h = (H(ctx, "host") ?? "").Trim().ToLowerInvariant();
        return h == $"127.0.0.1:{args.Port}" || h == $"localhost:{args.Port}" || h == $"[::1]:{args.Port}";
    }   // requests through the tunnel also come from 127.0.0.1, but carry these headers

    bool OriginOk(HttpContext ctx)
    {
        var o = H(ctx, "origin");
        if (string.IsNullOrEmpty(o)) return true;
        if (UiClient(ctx) == "remote") { try { return o == new Uri(PUBLIC_URL).GetLeftPart(UriPartial.Authority); } catch { return false; } }
        if (o == $"http://127.0.0.1:{args.Port}" || o == $"http://localhost:{args.Port}") return true;
        return args.Lan && LanIps().all.Any(ip => o == $"http://{ip}:{args.Port}") && o == $"http://{H(ctx, "host")}";
    }

    // ─────────────────────────── Access from other devices on the same network (--lan) ───────────────────────────
    static bool IsPrivateIp(string ip) => Regex.IsMatch(Regex.Replace(ip ?? "", "^::ffff:", ""), @"^(10\.|192\.168\.|169\.254\.|172\.(1[6-9]|2\d|3[01])\.|100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.)");
    // Adapters a phone can never reach: virtual switches of WSL, Hyper-V, Docker and virtual machines, and VPN tunnels
    static readonly Regex VIRTUAL_IF_RE = new(@"vethernet|wsl|hyper-v|docker|virtualbox|vmware|vmnet|vboxnet|virbr|loopback|bluetooth|tailscale|zerotier|wireguard|openvpn|vpn|^(br-|veth|tun|tap|utun|wg|ppp)", RegexOptions.IgnoreCase);

    /// <summary>Which of this PC's addresses to show for a phone. <paramref name="primary"/> is the address the PC uses to reach the network.</summary>
    public static (List<string> all, List<string> shown) PickLanIps(IEnumerable<(string name, string ip, bool ipv4, bool loopback)> ifaces, string primary)
    {
        var all = ifaces.Where(a => !a.loopback && a.ipv4 && IsPrivateIp(a.ip)).Select(a => (a.ip, isVirtual: VIRTUAL_IF_RE.IsMatch(a.name))).ToList();
        var real = all.Where(a => !a.isVirtual).Select(a => a.ip).ToList();
        var shown = real.Count > 0 ? real : all.Select(a => a.ip).ToList(); // nothing but "virtual" ones: better to show those than nothing
        return (all.Select(a => a.ip).ToList(), primary != null && shown.Contains(primary) ? new[] { primary }.Concat(shown.Where(x => x != primary)).ToList() : shown);
    }

    static IEnumerable<(string, string, bool, bool)> Interfaces()
    {
        NetworkInterface[] nics;
        try { nics = NetworkInterface.GetAllNetworkInterfaces(); } catch { yield break; }
        foreach (var n in nics)
        {
            if (n.OperationalStatus != OperationalStatus.Up) continue;
            IPInterfaceProperties props;
            try { props = n.GetIPProperties(); } catch { continue; }
            foreach (var u in props.UnicastAddresses)
                yield return (n.Name + " " + n.Description, u.Address.ToString(), u.Address.AddressFamily == AddressFamily.InterNetwork, IPAddress.IsLoopback(u.Address) || n.NetworkInterfaceType == NetworkInterfaceType.Loopback);
        }
    }

    // The address of the adapter with the default route. Connecting a UDP socket sends nothing: it only asks the OS which adapter it would use.
    string primaryIp;
    public Task RefreshPrimaryIp() => Task.Run(() =>
    {
        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            s.Connect(IPAddress.Parse("192.0.2.1"), 53);
            primaryIp = (s.LocalEndPoint as IPEndPoint)?.Address.ToString();
        }
        catch { primaryIp = null; }
    });
    (List<string> all, List<string> shown) LanIps() => PickLanIps(Interfaces(), primaryIp);
    List<string> LanUrls() => args.Lan ? LanIps().shown.Select(ip => $"http://{ip}:{args.Port}").ToList() : new List<string>();

    /// <summary>'local' — this PC; 'lan' — a device on the local network (only with LAN on); 'remote' — a paired device through ngrok; null — anyone else.</summary>
    string UiClient(HttpContext ctx)
    {
        if (IsLocalRequest(ctx)) return "local";
        if (ViaProxy(ctx)) return args.Remote && IsTunnelRequest(ctx) ? "remote" : null;
        return args.Lan && IsPrivateIp(RemoteIp(ctx)) ? "lan" : null;
    }

    /// <summary>A request that came through our own ngrok tunnel: ngrok connects from this PC and keeps the public host name.</summary>
    bool IsTunnelRequest(HttpContext ctx)
    {
        if (!IsLoopbackIp(RemoteIp(ctx)) || PUBLIC_URL == null) return false;
        try { return (H(ctx, "x-forwarded-host") ?? H(ctx, "host") ?? "").ToLowerInvariant() == new Uri(PUBLIC_URL).Authority.ToLowerInvariant(); } catch { return false; }
    }

    /// <summary>What a device on the network does not get: the keys for connecting an agent to this PC.</summary>
    internal static JsonNode ForClientSnapshot(JsonNode data, bool lan, bool trustedRemote = false) => ForClient("state", data, lan, trustedRemote);
    static JsonNode ForClient(string ev, JsonNode data, bool lan, bool trustedRemote = false)
    {
        if (!lan) return data;
        if (ev == "state" && data is JsonObject o)
        {
            var c = (JsonObject)o.DeepClone();
            c["bearer"] = ""; c["mcpUrl"] = ""; c["agentLinks"] = new JsonArray(); c["remote"] = true;
            // the proxy is a setting of this PC: a phone or a LAN view never gets its login (or its address)
            if (c["settings"] is JsonObject cs) cs["proxy"] = "";
            // P-21: never expose per-model MCP key URLs to LAN/remote devices
            if (c["modelGroups"] is JsonArray mg)
                foreach (var g in mg.OfType<JsonObject>())
                    if (g["models"] is JsonArray gms)
                        foreach (var m in gms.OfType<JsonObject>()) m["url"] = null;
            if (!trustedRemote)
            {
                c["oauthApprovals"] = new JsonArray(); // never expose approval buttons to unpaired LAN clients
                c["oauthClients"] = new JsonArray();
            }
            return c;
        }
        return data;
    }

    // ─────────────────────────── Paired devices ───────────────────────────
    // After a correct one-time code a device gets its own long key. Only its hash is kept in config.json. With the key the
    // phone reconnects (POST /resume) without a new code. Over the internet (ngrok) the web UI opens only with a valid device key.
    const int DEVICE_DAYS = 30;
    List<JsonObject> RemoteDevices()
    {
        if (ReadConfig()["devices"] is not JsonArray d) return new List<JsonObject>();
        return d.OfType<JsonObject>().Where(x => Js.Truthy(x["id"]) && Js.Truthy(x["hash"]) && (!Js.Truthy(x["until"]) || Js.Num(x["until"]) > Js.Now())).Select(x => (JsonObject)x.DeepClone()).ToList();
    }

    string IssueDevice(string kind, string from, string ua)
    {
        var id = Js.RandomB64Url(6); var secret = Js.RandomB64Url(32);
        var list = RemoteDevices().TakeLast(19).ToList();
        list.Add(new JsonObject { ["id"] = id, ["hash"] = Js.Sha256Hex(secret), ["kind"] = kind, ["from"] = from, ["ua"] = Js.Slice(ua ?? "", 0, 120), ["created"] = Js.Now(), ["until"] = Js.Now() + DEVICE_DAYS * 86_400_000L });
        WriteConfig(new JsonObject { ["devices"] = Js.Arr(list) });
        ScheduleState();
        return id + "." + secret;
    }

    JsonObject DeviceOf(string key)
    {
        var parts = (key ?? "").Split('.');
        if (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0) return null;
        var d = RemoteDevices().FirstOrDefault(x => Js.Str(x["id"]) == parts[0]);
        return d != null && Js.SafeEqual(Js.Sha256Hex(parts[1]), Js.Str(d["hash"])) ? d : null;
    }

    static string DeviceKeyOf(HttpContext ctx)
    {
        var auth = H(ctx, "authorization") ?? "";
        if (Regex.IsMatch(auth, @"^Device\s+", RegexOptions.IgnoreCase)) return Regex.Replace(auth, @"^Device\s+", "", RegexOptions.IgnoreCase).Trim();
        var m = Regex.Match(H(ctx, "cookie") ?? "", @"(?:^|;\s*)nc_dev=([^;]+)");
        try { return m.Success ? Uri.UnescapeDataString(m.Groups[1].Value) : ""; } catch { return ""; }
    }

    static string DeviceCookie(string key, bool secure) => "nc_dev=" + Uri.EscapeDataString(key) + "; Path=/; Max-Age=" + DEVICE_DAYS * 86400 + "; HttpOnly; SameSite=Lax" + (secure ? "; Secure" : "");
    void DropClients(Func<SseClient, bool> pred) { foreach (var r in sseClients.ToList()) if (pred(r)) { sseClients.Remove(r); r.End(); } }
    public void RevokeDevices() { WriteConfig(new JsonObject { ["devices"] = new JsonArray() }); DropClients(r => r.RemoteClient); ScheduleState(); }

    // ─────────────────────────── LAN and remote access switched in Settings, without a restart ───────────────────────────
    // The main server listens on 127.0.0.1 only. With LAN on, one more listener is opened on each local network address of
    // this PC (same port), so a phone on the Wi-Fi reaches it; with LAN off they are closed and nothing listens outside.
    readonly Dictionary<string, WebApplication> lanServers = new();

    async Task SyncLanServers()
    {
        var want = new HashSet<string>(args.Lan && !shuttingDown ? LanIps().all : new List<string>());
        foreach (var (ip, srv) in lanServers.ToList())
            if (!want.Contains(ip)) { lanServers.Remove(ip); _ = srv.StopAsync(new CancellationTokenSource(1000).Token); }
        foreach (var ip in want)
        {
            if (lanServers.ContainsKey(ip)) continue;
            var srv = MakeServer(IPAddress.Parse(ip), args.Port);
            lanServers[ip] = srv;
            try { await srv.StartAsync(); }
            catch (Exception e)
            {
                if (lanServers.GetValueOrDefault(ip) == srv) lanServers.Remove(ip);
                Sys("warn", $"LAN: cannot listen on {ip}:{args.Port} ({(e.InnerException as SocketException)?.SocketErrorCode.ToString() ?? e.Message})");
            }
        }
    }

    public async Task SetLan(bool on, bool persist = true)
    {
        if (persist) WriteConfig(new JsonObject { ["lan"] = on });
        if (args.Lan == on) return;
        args.Lan = on;
        if (!on) DropClients(r => r.LanClient && !r.RemoteClient);
        await RefreshPrimaryIp();
        await SyncLanServers();
        var urls = LanUrls();
        Sys(on ? "success" : "info", on ? $"Access over the local network is on: {(urls.Count > 0 ? string.Join(" or ", urls) : "no Wi-Fi address yet")}" : "Access over the local network is off.");
        ScheduleState();
    }

    public void SetRemote(bool on)
    {
        WriteConfig(new JsonObject { ["remoteAccess"] = on });
        if (args.Remote == on) return;
        args.Remote = on;
        if (!on) DropClients(r => r.RemoteClient);
        Sys(on ? "warn" : "info", on
            ? (PUBLIC_URL != null ? $"Remote access through ngrok is on: {PUBLIC_URL}. A device needs a one-time code from this PC once, then it uses its own key." : "Remote access is on; it starts working as soon as the ngrok tunnel is up.")
            : "Remote access through ngrok is off.");
        ScheduleState();
    }

    const int PAIR_MINUTES = 10, PAIR_TRIES = 5;
    (string code, long until, int tries)? pairing;
    long lastPairTry, lastResumeTry;

    public JsonObject OpenPairing()
    {
        pairing = (RandomNumberGenerator.GetInt32(0, 1_000_000).ToString().PadLeft(6, '0'), Js.Now() + PAIR_MINUTES * 60_000, 0);
        return new JsonObject { ["code"] = pairing.Value.code, ["urls"] = Js.StrArr(LanUrls()), ["remoteUrl"] = args.Remote && PUBLIC_URL != null ? PUBLIC_URL.TrimEnd('/') : "", ["minutes"] = PAIR_MINUTES };
    }

    async Task ShowPairing()
    {
        if (!args.Lan && !args.Remote) { Sys("info", "Access from other devices is off. Turn on \"Local network\" or \"Remote access\" in Settings → Other devices (or start with --lan)."); return; }
        await RefreshPrimaryIp();
        var p = OpenPairing();
        var urls = ((JsonArray)p["urls"]!).Select(x => Js.Str(x)).ToList();
        var remoteUrl = Js.Str(p["remoteUrl"]);
        if (urls.Count == 0 && remoteUrl.Length == 0) { Sys("warn", "This PC has no local network address right now (is Wi-Fi connected?), so other devices cannot reach it."); return; }
        var code = Js.Str(p["code"]);
        // Console only: the code must not end up in the chat history
        var lines = urls.Select((u, i) => $"{(i > 0 ? "or:      " : "Address: ")} {u}").ToList();
        if (remoteUrl.Length > 0) lines.Add($"Internet:  {remoteUrl}");
        lines.Add($"Code:     {code[..3]} {code[3..]}   (one use, valid {PAIR_MINUTES} minutes; /lan gives a new one)");
        lines.Add("The phone must be on the same Wi-Fi, with VPN switched off on the phone.");
        Out("\n" + Box(lines, Terminal.violet, Terminal.bold("Open the web UI on a phone (same Wi-Fi)")));
    }

    const string PAIR_HTML = @"<!doctype html><html lang=""en""><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""><title>keyless</title><link rel=""icon"" href=""/favicon.ico"">
<style>body{margin:0;min-height:100vh;display:grid;place-items:center;background:#0a0a0a;color:#ececec;font:16px system-ui,sans-serif}
form{width:min(340px,86vw);display:grid;gap:14px;text-align:center}h1{font-size:20px;margin:0;font-weight:600}p{margin:0;color:#9b9b9b;font-size:14px;line-height:1.5}
input{font:600 30px ui-monospace,monospace;letter-spacing:.3em;text-align:center;padding:12px 0 12px .3em;border-radius:14px;border:1px solid #333;background:#151515;color:#fff;outline:0;width:100%;box-sizing:border-box}
input:focus{border-color:#888}button{font:600 16px system-ui;padding:13px;border-radius:14px;border:0;background:#ececec;color:#000}#e{color:#ff8a80;min-height:1.5em}</style></head>
<body><form id=""f""><h1>keyless</h1><p>Enter the 6-digit code shown on the PC.<br>To get one, type /lan in the program or press ""Connect a phone"" in the web UI there.</p>
<input id=""c"" inputmode=""numeric"" autocomplete=""one-time-code"" maxlength=""7"" placeholder=""000000"" autofocus><button>Open</button><p id=""e""></p></form>
<script>document.getElementById('f').onsubmit=async function(ev){ev.preventDefault();var e=document.getElementById('e');e.textContent='';
try{var r=await fetch('/pair',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({code:document.getElementById('c').value})});var j=await r.json();
if(j.url)location.replace(j.url);else e.textContent=j.error||'Error'}catch(x){e.textContent='The PC did not answer'}};</script></body></html>";

    /// <summary>Returns true when the request was a pairing request and has been answered.</summary>
    async Task<bool> HandlePairing(HttpContext ctx, string path)
    {
        var kind = UiClient(ctx);
        var method = ctx.Request.Method;
        if (!args.Ui || (kind != "lan" && kind != "remote")) return false;
        if (method == "POST" && path == "/resume") // a paired device comes back with its key: no new code needed
        {
            var t = Js.Now();
            if (t - lastResumeTry < 300) { await SendJson(ctx, 429, new JsonObject { ["error"] = "Too fast. Try again in a second." }); return true; }
            lastResumeTry = t;
            if (DeviceOf(DeviceKeyOf(ctx)) == null) { await SendJson(ctx, 401, new JsonObject { ["error"] = "This device is not paired any more. Get a new code on the PC." }); return true; }
            await SendJson(ctx, 200, new JsonObject { ["url"] = $"/ui/{UI_TOKEN}" }, Hd(("Cache-Control", "no-store")));
            return true;
        }
        if (method == "GET" && (path == "/" || path == "/pair"))
        {
            await Text(ctx, 200, PAIR_HTML, "text/html; charset=utf-8", Hd(("Cache-Control", "no-store"), ("X-Frame-Options", "DENY"), ("Content-Security-Policy", "default-src 'self'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src 'self' data:")));
            return true;
        }
        if (method != "POST" || path != "/pair") return false;
        if (!OriginOk(ctx)) { await NotFound(ctx); return true; }
        var now = Js.Now();
        if (now - lastPairTry < 1000) { await SendJson(ctx, 429, new JsonObject { ["error"] = "Too fast. Wait a second and try again." }); return true; }
        lastPairTry = now;
        var code = "";
        try { code = Regex.Replace(Js.Str(Js.Get(JsonNode.Parse(await ReadBody(ctx, 2000) is { Length: > 0 } bb ? bb : "{}"), "code")), @"\D", ""); } catch { }
        var who = Regex.Replace(RemoteIp(ctx), "^::ffff:", "");
        if (pairing == null || now > pairing.Value.until)
        {
            pairing = null;
            await SendJson(ctx, 403, new JsonObject { ["error"] = "There is no active code. On the PC type /lan or press \"Connect a phone\" to get one." });
        }
        else if (code.Length == 6 && Js.SafeEqual(code, pairing.Value.code))
        {
            pairing = null; // one use
            var remote = kind == "remote";
            var fwd = (H(ctx, "x-forwarded-for") ?? "").Split(',')[0].Trim();
            var key = IssueDevice(kind, remote ? (fwd.Length > 0 ? fwd : "internet") : who, H(ctx, "user-agent"));
            if (remote) Sys("warn", $"A device from the internet ({(fwd.Length > 0 ? fwd : "via ngrok")}) was paired with the code. Settings → Other devices → \"Sign out all devices\" cancels it.");
            else Sys("success", $"A device on your network ({who}) opened the web UI with the code.");
            await SendJson(ctx, 200, new JsonObject { ["url"] = $"/ui/{UI_TOKEN}", ["device"] = key }, Hd(("Set-Cookie", DeviceCookie(key, remote)), ("Cache-Control", "no-store")));
        }
        else
        {
            var p = pairing.Value;
            p.tries++;
            pairing = p;
            var left = PAIR_TRIES - p.tries;
            if (left <= 0)
            {
                pairing = null;
                Sys("warn", $"Wrong code entered {PAIR_TRIES} times from {who}: the code was cancelled. Type /lan for a new one.");
            }
            await SendJson(ctx, 403, new JsonObject { ["error"] = left > 0 ? $"Wrong code. Attempts left: {left}." : "Wrong code. The code was cancelled: get a new one on the PC." });
        }
        return true;
    }

    // ─────────────────────────── Shared files and the HTML side panel ───────────────────────────
    public string SharedFilePath(string fid)
    {
        if (!Regex.IsMatch(fid ?? "", "^[a-z0-9]{6,40}$")) return null;
        var dir = Path.Combine(SHARE_DIR, fid);
        try { return Directory.GetFiles(dir).FirstOrDefault(); } catch { return null; }
    }

    async Task ServeShared(HttpContext ctx, string fid)
    {
        if (!Regex.IsMatch(fid ?? "", "^[a-z0-9]{6,40}$")) { await NotFound(ctx); return; }
        var dir = Path.Combine(SHARE_DIR, fid);
        string name = null;
        try { name = Directory.GetFiles(dir).Select(Path.GetFileName).FirstOrDefault(); } catch { }
        if (name == null) { await NotFound(ctx); return; }
        var abs = Path.Combine(dir, name);
        var ascii = Regex.Replace(Regex.Replace(name, @"[^\x20-\x7e]", "_"), @"[""\\]", "_");
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = "application/octet-stream";
        ctx.Response.ContentLength = new FileInfo(abs).Length;
        ctx.Response.Headers["Content-Disposition"] = "attachment; filename=\"" + ascii + "\"; filename*=UTF-8''" + Uri.EscapeDataString(name);
        ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        try { await ctx.Response.SendFileAsync(abs); } catch { }
    }

    static readonly Dictionary<string, string> PREVIEW_MIME = new()
    {
        [".html"] = "text/html; charset=utf-8", [".htm"] = "text/html; charset=utf-8", [".css"] = "text/css; charset=utf-8", [".js"] = "text/javascript; charset=utf-8", [".mjs"] = "text/javascript; charset=utf-8",
        [".json"] = "application/json; charset=utf-8", [".svg"] = "image/svg+xml", [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp",
        [".ico"] = "image/x-icon", [".woff"] = "font/woff", [".woff2"] = "font/woff2", [".ttf"] = "font/ttf", [".txt"] = "text/plain; charset=utf-8", [".csv"] = "text/plain; charset=utf-8", [".md"] = "text/plain; charset=utf-8",
        [".mp4"] = "video/mp4", [".webm"] = "video/webm", [".mp3"] = "audio/mpeg", [".wav"] = "audio/wav", [".wasm"] = "application/wasm", [".pdf"] = "application/pdf",
    };

    async Task ServePreview(HttpContext ctx, string tok, string rest)
    {
        if (!previews.TryGetValue(tok ?? "", out var dir)) { await Text(ctx, 410, "This preview has expired. Open the page again from the chat.", "text/plain; charset=utf-8", Hd(("Cache-Control", "no-store"))); return; }
        string rel;
        try { rel = Uri.UnescapeDataString(rest ?? ""); } catch { await NotFound(ctx); return; }
        var abs = Resolve(dir, rel.Length > 0 ? rel : "index.html");
        if (abs != dir && !abs.StartsWith(dir + Path.DirectorySeparatorChar)) { await NotFound(ctx); return; }
        if (!File.Exists(abs)) { await NotFound(ctx); return; }
        ctx.Response.StatusCode = 200;
        ctx.Response.ContentType = PREVIEW_MIME.GetValueOrDefault(Path.GetExtension(abs).ToLowerInvariant(), "application/octet-stream");
        ctx.Response.ContentLength = new FileInfo(abs).Length;
        ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.Headers["Content-Security-Policy"] = "sandbox allow-scripts allow-forms allow-popups allow-modals allow-downloads";
        try { await ctx.Response.SendFileAsync(abs); } catch { }
    }

    public async Task<(bool ok, string error)> UpdateSettingsFromUi(JsonObject body, bool allowNetworkChanges = true)
    {
        var dw = Js.StrOrNull(body["defaultWorkspaceDir"]);
        if (dw != null)
        {
            var raw = dw.Trim();
            if (raw.Length > 0)
            {
                var fullDw = TrimSep(Path.GetFullPath(ExpandHome(raw)));
                try { Directory.CreateDirectory(fullDw); } catch (Exception e) { return (false, $"Cannot create default folder: {e.Message}"); }
            }
            WriteConfig(new JsonObject { ["defaultWorkspaceDir"] = raw.Length > 0 ? raw : null });
        }
        var root = Js.StrOrNull(body["root"]);
        if (root != null && root.Trim().Length > 0 && TrimSep(Path.GetFullPath(ExpandHome(root.Trim()))) != ROOT)
        {
            var dir = TrimSep(Path.GetFullPath(ExpandHome(root.Trim())));
            if (!Directory.Exists(dir)) return (false, $"Folder not found: {dir}");
            if (ActiveProject != null) UpdateProject(ActiveProject.Id, new JsonObject { ["root"] = dir });
            else { WriteConfig(new JsonObject { ["root"] = dir, ["defaultWorkspaceDir"] = dir }); ApplyWorkspaceDir(dir); }
        }
        var tunnelChanged = false;
        var proxyChanged = false;
        // the proxy is a setting of this PC: a phone or a LAN view cannot change it
        if (allowNetworkChanges && body.ContainsKey("proxy"))
        {
            var np = NormalizeProxy(Js.Str(body["proxy"]), out var perr);
            if (np == null) return (false, perr);
            proxyChanged = np != proxy;
            body["proxy"] = np;
        }
        else body.Remove("proxy");
        var ng = Js.StrOrNull(body["ngrokToken"]);
        if (ng != null && ng.Trim().Length > 0 && ng.Trim() != args.NgrokToken)
        {
            args.NgrokToken = ng.Trim();
            WriteConfig(new JsonObject { ["ngrokToken"] = args.NgrokToken });
            tunnelChanged |= args.TunnelProvider is "ngrok" or "auto";
        }
        // the tunnel itself is chosen only on this PC: a phone could cut itself off
        if (allowNetworkChanges)
        {
            var tp = Js.StrOrNull(body["tunnelProvider"]);
            if (tp != null && tp.Trim().Length > 0 && NormalizeTunnel(tp) != args.TunnelProvider)
            {
                args.TunnelProvider = NormalizeTunnel(tp);
                WriteConfig(new JsonObject { ["tunnelProvider"] = args.TunnelProvider });
                Sys("info", $"Tunnel for MCP: {TunnelLabel}");
                tunnelChanged = true;
            }
            var cf = Js.StrOrNull(body["cloudflareToken"])?.Trim();
            if (!string.IsNullOrEmpty(cf) && cf != args.CloudflareToken)
            {
                args.CloudflareToken = cf == "-" ? null : cf; // "-" removes the saved token
                WriteConfig(new JsonObject { ["cloudflareToken"] = args.CloudflareToken });
                tunnelChanged |= args.TunnelProvider is "cloudflare" or "auto";
            }
            var pu = Js.StrOrNull(body["publicUrl"])?.Trim().TrimEnd('/');
            if (pu != null && pu != (args.PublicUrl ?? ""))
            {
                if (pu.Length > 0 && !Regex.IsMatch(pu, @"^https://[A-Za-z0-9.-]+(:\d+)?$")) return (false, "Public address: https://host.name, without a path");
                args.PublicUrl = pu.Length > 0 ? pu : null;
                WriteConfig(new JsonObject { ["publicUrl"] = args.PublicUrl });
                tunnelChanged = true;
            }
        }
        if (allowNetworkChanges && Js.IsBool(body["lan"])) await SetLan(Js.Truthy(body["lan"]));
        if (allowNetworkChanges && Js.IsBool(body["remoteAccess"])) SetRemote(Js.Truthy(body["remoteAccess"]));
        ApplySettings(body, true);
        // one restart for both reasons, and only after the new proxy is in place: the tunnels talk through it too
        if ((tunnelChanged || proxyChanged) && args.Tunnel) RestartTunnel();
        Sys("success", "Settings saved");
        return (true, null);
    }

    // ─────────────────────────── Web UI routes ───────────────────────────
    async Task HandleUi(HttpContext ctx, string path)
    {
        var client = UiClient(ctx);
        if (!args.Ui || client == null) { await NotFound(ctx); return; }
        var remote = client == "remote";
        var method = ctx.Request.Method;
        var pp = path.Split('/');
        // HTML side panel: unguessable token in the path, so sandboxed frames load without cookies
        if (method == "GET" && pp.Length > 3 && pp[3] == "p")
        {
            if (!Js.SafeEqual(pp.Length > 2 ? pp[2] : "", UI_TOKEN)) { await NotFound(ctx); return; }
            await ServePreview(ctx, pp.Length > 4 ? pp[4] : "", string.Join("/", pp.Skip(5)));
            return;
        }
        if (remote && DeviceOf(DeviceKeyOf(ctx)) == null) { await NotFound(ctx); return; } // over the internet: only a paired device
        var lan = client == "lan" || remote; // both get the "other device" view, without the agent access key
        if (!Js.SafeEqual(pp.Length > 2 ? pp[2] : "", UI_TOKEN)) { await NotFound(ctx); return; }
        var sub = "/" + string.Join("/", pp.Skip(3));
        string Q(string k) => ctx.Request.Query.TryGetValue(k, out var v) ? v.ToString() : null;

        if (method == "GET" && (sub == "/" || sub == ""))
        {
            await Text(ctx, 200, UiHtml, "text/html; charset=utf-8", Hd(("Cache-Control", "no-store"), ("X-Frame-Options", "DENY"), ("Content-Security-Policy", UI_CSP)));
            return;
        }
        if (method == "GET" && sub == "/events")
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.Headers["Connection"] = "keep-alive";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            var res = new SseClient { LanClient = lan, RemoteClient = remote };
            res.Write($"event: state\ndata: {Js.Stringify(ForClient("state", Snapshot(), lan, remote))}\n\n");
            res.Write($"event: history\ndata: {(lan ? Js.ArrayJson(history.Where(e => Js.Str(e["type"]) != "connect")) : Js.ArrayJson(history))}\n\n");
            sseClients.Add(res);
            var ka = new CancellationTokenSource();
            _ = Task.Run(async () =>
            {
                try { while (true) { await Task.Delay(20_000, ka.Token); res.Write(": ka\n\n"); } } catch { }
            });
            await ctx.Response.Body.FlushAsync();
            await res.Pump(ctx.Response.Body, ctx.RequestAborted);
            ka.Cancel();
            sseClients.Remove(res);
            return;
        }
        if (method == "GET" && sub == "/api/memory") { await SendJson(ctx, 200, new JsonObject { ["memory"] = MemoryJson() }); return; }
        if (method == "GET" && sub == "/api/prompt") { await SendJson(ctx, 200, new JsonObject { ["prompt"] = AGENT_PROMPT }); return; }
        if (method == "GET" && sub == "/api/state") { await SendJson(ctx, 200, ForClient("state", Snapshot(), lan, remote)); return; }
        if (method == "GET" && sub == "/api/skills")
        {
            await SendJson(ctx, 200, new JsonObject
            {
                ["skills"] = Js.Arr(LoadSkills().Values.Select(s => (JsonNode)new JsonObject
                {
                    ["name"] = s.Name, ["title"] = s.Title ?? "", ["description"] = s.Description, ["body"] = s.Body,
                    ["triggers"] = Js.StrArr(s.Triggers), ["files"] = Js.StrArr(s.Globs), ["mode"] = s.Mode,
                    ["source"] = s.Source, ["overrides"] = s.Overrides, ["enabled"] = s.Enabled,
                })),
            });
            return;
        }
        if (method == "GET" && (sub == "/api/files" || sub == "/api/file"))
        {
            try { await SendJson(ctx, 200, sub == "/api/files" ? UiListDir(Q("path") ?? ".") : await UiReadFile(Q("path") ?? ".")); }
            catch (Exception e) { await SendJson(ctx, 400, new JsonObject { ["error"] = e is FileNotFoundException or DirectoryNotFoundException ? "Not found" : e.Message }); }
            return;
        }
        if (method == "GET" && sub == "/api/job")
        {
            if (!jobs.TryGetValue(Q("jid") ?? "", out var j)) { await SendJson(ctx, 404, new JsonObject { ["error"] = "No such job" }); return; }
            await SendJson(ctx, 200, new JsonObject { ["jid"] = j.Id, ["command"] = j.Command, ["cwd"] = j.Cwd, ["running"] = j.Running, ["exitCode"] = j.ExitCode, ["output"] = Js.Slice(j.Output, -60000) });
            return;
        }
        if (method == "GET" && sub == "/api/dl") { await ServeShared(ctx, Q("id")); return; }
        if (method == "GET" && sub == "/api/theme.css")
        {
            await Text(ctx, 200, ReadThemeCss(), "text/css; charset=utf-8", Hd(("Cache-Control", "no-store")));
            return;
        }
        if (method == "GET" && sub == "/api/projects")
        {
            await SendJson(ctx, 200, new JsonObject { ["activeProjectId"] = activeProjectId, ["defaultWorkspaceDir"] = DefaultWorkspaceDir(), ["projects"] = ProjectsSnapshot() });
            return;
        }
        if (method == "GET" && sub == "/api/instructions")
        {
            await SendJson(ctx, 200, InstructionsPayload());
            return;
        }
        if (method == "GET" && sub == "/api/changes")
        {
            await SendJson(ctx, 200, new JsonObject { ["changes"] = Js.Arr(fileChanges.AsEnumerable().Reverse().Take(50).Select(c => { var o = c.ToJson(); o["rel"] = Rel(c.Path); return (JsonNode)o; })) });
            return;
        }
        if (method == "GET" && sub == "/api/update/status")
        {
            await SendJson(ctx, 200, UpdateSnapshot());
            return;
        }
        if (method == "GET" && (sub == "/api/team" || sub.StartsWith("/api/team/", StringComparison.Ordinal)))
        {
            await HandleTeamApi(ctx, method, sub, null, lan);
            return;
        }
        if ((method == "GET" || method == "DELETE") && (sub == "/api/hosted" || sub.StartsWith("/api/hosted/", StringComparison.Ordinal)))
        {
            await HandleHostedApi(ctx, method, sub, null, lan);
            return;
        }
        if ((method == "GET" || method == "DELETE") && (sub == "/api/models" || sub.StartsWith("/api/models/", StringComparison.Ordinal)))
        {
            await HandleModelsApi(ctx, method, sub, null, lan);
            return;
        }
        if ((method == "GET" || method == "DELETE") && (sub == "/api/themes" || sub.StartsWith("/api/themes/", StringComparison.Ordinal)))
        {
            await HandleThemesApi(ctx, method, sub, null, lan);
            return;
        }
        if (method == "GET" && sub == "/api/chat/export")
        {
            var x = ExportChat(Q("id"));
            if (x == null) { await NotFound(ctx); return; }
            var name = Regex.Replace(x.Value.title, @"[^A-Za-z0-9_\- ]+", "_").Trim();
            await Text(ctx, 200, x.Value.md, "text/markdown; charset=utf-8", Hd(("Content-Disposition", $"attachment; filename=\"{(name.Length > 0 ? name : "chat")}.md\""), ("Cache-Control", "no-store")));
            return;
        }

        if (method != "POST" || !OriginOk(ctx)) { await NotFound(ctx); return; }
        JsonObject body;
        try { body = JsonNode.Parse(await ReadBody(ctx, sub == "/api/upload" ? 30 * 1024 * 1024 : 1024 * 1024) is { Length: > 0 } t ? t : "{}") as JsonObject ?? new JsonObject(); }
        catch { await SendJson(ctx, 400, new JsonObject { ["ok"] = false, ["error"] = "bad json" }); return; }
        JsonObject Ok(params (string k, JsonNode v)[] kv) { var o = new JsonObject { ["ok"] = true }; foreach (var (k, v) in kv) o[k] = v; return o; }
        JsonObject Bad(string e) => new() { ["ok"] = false, ["error"] = e };

        if (sub == "/api/team" || sub.StartsWith("/api/team/", StringComparison.Ordinal))
        {
            await HandleTeamApi(ctx, method, sub, body, lan);
            return;
        }
        if (sub == "/api/hosted" || sub.StartsWith("/api/hosted/", StringComparison.Ordinal))
        {
            await HandleHostedApi(ctx, method, sub, body, lan);
            return;
        }
        if (sub == "/api/models" || sub.StartsWith("/api/models/", StringComparison.Ordinal))
        {
            await HandleModelsApi(ctx, method, sub, body, lan);
            return;
        }
        if (sub == "/api/themes" || sub.StartsWith("/api/themes/", StringComparison.Ordinal))
        {
            await HandleThemesApi(ctx, method, sub, body, lan);
            return;
        }
        if (sub.StartsWith("/api/question/", StringComparison.Ordinal))
        {
            await HandleQuestionsApi(ctx, method, sub, body);
            return;
        }
        if (method == "GET" && sub == "/api/telemetry")
        {
            await SendJson(ctx, 200, TelemetrySnapshot());
            return;
        }

        switch (sub)
        {
            case "/api/send":
                {
                    var text = Js.Str(body["text"]).Trim();
                    var files = AttachedFiles(body["files"]);
                    if (text.Length == 0 && files.Count == 0) { await SendJson(ctx, 400, new JsonObject { ["ok"] = false }); return; }
                    var skill = SkillOfLine(text);
                    var wfText = skill == null ? ExpandWorkflowCommand(text) : null;
                    if (text.StartsWith("/") && skill == null && wfText == null) HandleCommand(text, "web");
                    else
                    {
                        var q = await SendUserMessage(wfText ?? text, "web", files.Count > 0 ? files : null, skill, quote: Js.StrOrNull(body["quote"]));
                        if (!q.ok) { await SendJson(ctx, 429, Bad(q.error)); return; }
                    }
                    await SendJson(ctx, 200, Ok());
                    return;
                }
            case "/api/preview":
                try { var r = PreviewUrl(Js.Str(body["path"])); var o = Ok(); foreach (var kv in r.ToList()) o[kv.Key] = kv.Value?.DeepClone(); await SendJson(ctx, 200, o); }
                catch (Exception e) { await SendJson(ctx, 400, Bad(e.Message)); }
                return;
            case "/api/approve":
                {
                    var item = pendingApprovals.FirstOrDefault(a => a.Aid == Js.Str(body["aid"]));
                    if (item == null) { await SendJson(ctx, 404, Bad("no such request")); return; }
                    var ans = Js.Str(body["answer"]);
                    ResolveApproval(item, new[] { "y", "n", "a" }.Contains(ans) ? ans : "n", Js.Str(body["reason"]).Trim(), "web");
                    await SendJson(ctx, 200, Ok());
                    return;
                }
            case "/api/oauth/resolve":
                {
                    // OAuth access is high privilege: public-LAN clients cannot approve themselves.
                    // The desktop, local web UI, or an already paired remote device can approve.
                    if (client == "lan") { await NotFound(ctx); return; }
                    var id = Js.Str(body["id"]);
                    var allow = Js.Truthy(body["allow"]);
                    var agentName = Js.StrOrNull(body["agent"]);
                    if (!ResolveOAuthRequest(id, allow, remote ? "paired web" : "local web", agentName)) { await SendJson(ctx, 404, Bad("no such request")); return; }
                    await SendJson(ctx, 200, Ok());
                    return;
                }
            case "/api/oauth/revoke-client":
                {
                    if (client == "lan") { await NotFound(ctx); return; }
                    if (!RevokeOAuthClient(Js.Str(body["clientId"]), remote ? "paired web" : "local web")) { await SendJson(ctx, 404, Bad("no such client")); return; }
                    await SendJson(ctx, 200, Ok());
                    return;
                }
            case "/api/settings":
                {
                    var res = await UpdateSettingsFromUi(body, !lan);
                    if (!res.ok) { await SendJson(ctx, 400, Bad(res.error)); return; }
                    await SendJson(ctx, 200, Ok());
                    return;
                }
            case "/api/update/check":
                {
                    var st = await CheckForUpdatesAsync(manual: true);
                    await SendJson(ctx, 200, new JsonObject { ["ok"] = Js.Str(st["state"]) != "error", ["update"] = st });
                    return;
                }
            case "/api/update/install":
                {
                    if (lan) { await SendJson(ctx, 403, Bad("Updates can only be installed from this PC")); return; }
                    _ = InstallUpdateAsync();
                    await SendJson(ctx, 200, new JsonObject { ["ok"] = true, ["update"] = UpdateSnapshot() });
                    return;
                }
            case "/api/theme":
                {
                    var patch = new JsonObject();
                    if (body.ContainsKey("themePreset")) patch["themePreset"] = body["themePreset"]?.DeepClone();
                    if (body.ContainsKey("useSystemAccent")) patch["useSystemAccent"] = body["useSystemAccent"]?.DeepClone();
                    if (body.ContainsKey("uiScale")) patch["uiScale"] = body["uiScale"]?.DeepClone();
                    if (body.ContainsKey("customCss")) patch["customCss"] = body["customCss"]?.DeepClone();
                    ApplySettings(patch, true);
                    await SendJson(ctx, 200, Ok());
                    return;
                }
            case "/api/focus":
                if (!lan) RequestFocusWindow();
                await SendJson(ctx, 200, Ok());
                return;
            case "/api/model":
                {
                    var m = SetModel(Js.Str(body["model"]));
                    await SendJson(ctx, m != null ? 200 : 400, new JsonObject { ["ok"] = m != null, ["model"] = m as string });
                    return;
                }
            case "/api/chat/new": NewChat(Js.StrOrNull(body["title"])); await SendJson(ctx, 200, Ok()); return;
            case "/api/chat/switch": SwitchChat(Js.Str(body["id"])); await SendJson(ctx, 200, Ok()); return;
            case "/api/chat/delete": DeleteChat(Js.Str(body["id"])); await SendJson(ctx, 200, Ok()); return;
            case "/api/context": ResetContext(Js.Str(body["mode"]) == "compact"); await SendJson(ctx, 200, Ok()); return;
            case "/api/memory/add":
                try { MemAdd(Js.Str(body["text"]), Js.StrOrNull(body["scope"])); await SendJson(ctx, 200, Ok()); } catch (Exception e) { await SendJson(ctx, 400, Bad(e.Message)); }
                return;
            case "/api/memory/delete":
                try { MemForget(Js.Str(body["id"])); await SendJson(ctx, 200, Ok()); } catch (Exception e) { await SendJson(ctx, 400, Bad(e.Message)); }
                return;
            case "/api/upload":
                try { await SendJson(ctx, 200, Ok(("file", await SaveUpload(body)))); } catch (Exception e) { await SendJson(ctx, 400, Bad(e.Message)); }
                return;
            case "/api/devices/revoke":
                if (lan) { await NotFound(ctx); return; }
                RevokeDevices(); Sys("success", "All paired devices were signed out."); await SendJson(ctx, 200, Ok()); return;
            case "/api/lan/pair": // only from the PC itself
                {
                    if (lan || (!args.Lan && !args.Remote)) { await NotFound(ctx); return; }
                    await RefreshPrimaryIp();
                    var o = Ok(); foreach (var kv in OpenPairing().ToList()) o[kv.Key] = kv.Value?.DeepClone();
                    await SendJson(ctx, 200, o);
                    return;
                }
            case "/api/interrupt": await SendJson(ctx, 200, Ok(("stopped", InterruptTask("web")))); return;
            case "/api/chat/rename": await SendJson(ctx, 200, new JsonObject { ["ok"] = RenameChat(Js.Str(body["id"]), Js.Str(body["title"])) }); return;
            case "/api/skill/save":
                try { SaveSkill(body); await SendJson(ctx, 200, Ok()); } catch (Exception e) { await SendJson(ctx, 400, Bad(e.Message)); }
                return;
            case "/api/projects/create":
                {
                    var r = CreateProject(Js.Str(body["name"]), Js.Str(body["root"]), Js.Str(body["instructions"]), Js.StrOrNull(body["mode"]), Js.StrOrNull(body["codeMode"]), body["switchTo"] is null || Js.Truthy(body["switchTo"]));
                    if (!r.ok) { await SendJson(ctx, 400, Bad(r.error)); return; }
                    await SendJson(ctx, 200, Ok(("project", r.project.ToJson())));
                    return;
                }
            case "/api/projects/update":
                {
                    var r = UpdateProject(Js.Str(body["id"]), body);
                    if (!r.ok) { await SendJson(ctx, 400, Bad(r.error)); return; }
                    await SendJson(ctx, 200, Ok());
                    return;
                }
            case "/api/projects/delete":
                await SendJson(ctx, 200, new JsonObject { ["ok"] = DeleteProject(Js.Str(body["id"])) });
                return;
            case "/api/projects/switch":
                {
                    var r = SwitchProject(Js.StrOrNull(body["id"]));
                    if (!r.ok) { await SendJson(ctx, 400, Bad(r.error)); return; }
                    await SendJson(ctx, 200, Ok());
                    return;
                }
            case "/api/instructions":
                {
                    if (body.ContainsKey("globalText")) WriteGlobalInstructionsRaw(Js.Str(body["globalText"]));
                    if (body.ContainsKey("projectText"))
                    {
                        var pt = Js.Str(body["projectText"]);
                        if (ActiveProject != null) UpdateProject(ActiveProject.Id, new JsonObject { ["instructions"] = pt });
                        else
                        {
                            var fp = ProjectInstructionsFilePath();
                            if (!string.IsNullOrEmpty(fp))
                            {
                                if (string.IsNullOrWhiteSpace(pt)) { if (File.Exists(fp)) File.Delete(fp); }
                                else Js.WriteAllTextPrivateSync(fp, pt);
                            }
                        }
                    }
                    if (body.ContainsKey("readClaudeMd")) ApplySettings(new JsonObject { ["readClaudeMd"] = Js.Truthy(body["readClaudeMd"]) }, true);
                    ScheduleState();
                    await SendJson(ctx, 200, Ok(("instructions", InstructionsPayload())));
                    return;
                }
            case "/api/undo":
                {
                    var (ok, msg) = await UndoFileChange(Js.StrOrNull(body["id"]), false);
                    if (ok) ScheduleState();
                    await SendJson(ctx, ok ? 200 : 400, new JsonObject { ["ok"] = ok, ["message"] = msg });
                    return;
                }
            case "/api/skill/delete":
                try { DeleteSkill(Js.Str(body["name"])); await SendJson(ctx, 200, Ok()); } catch (Exception e) { await SendJson(ctx, 400, Bad(e.Message)); }
                return;
            case "/api/skill/toggle":
                {
                    var off = new HashSet<string>(S.DisabledSkills);
                    if (Js.Truthy(body["enabled"])) off.Remove(Js.Str(body["name"])); else off.Add(Js.Str(body["name"]));
                    ApplySettings(new JsonObject { ["disabledSkills"] = Js.StrArr(off) }, true);
                    await SendJson(ctx, 200, Ok());
                    return;
                }
            case "/api/kill": await SendJson(ctx, 200, new JsonObject { ["ok"] = KillJob(Js.Str(body["jid"])) }); return;
            default: await NotFound(ctx); return;
        }
    }

    // ─────────────────────────── HTTP server ───────────────────────────
    async Task HandleHttp(HttpContext ctx)
    {
        var path = RawPath(ctx);
        var method = ctx.Request.Method;
        if (method == "GET" && path == "/favicon.ico" && FAVICON_ICO != null)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "image/x-icon";
            ctx.Response.Headers["Cache-Control"] = "public, max-age=86400";
            try { await ctx.Response.Body.WriteAsync(FAVICON_ICO); } catch { }
            return;
        }
        if (method == "GET" && path == "/icon.png" && APP_ICON_PNG != null)
        {
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "image/png";
            ctx.Response.Headers["Cache-Control"] = "public, max-age=86400";
            try { await ctx.Response.Body.WriteAsync(APP_ICON_PNG); } catch { }
            return;
        }
        if (await HandleOAuth(ctx, path)) return;
        if (await HandlePairing(ctx, path)) return;

        if (method == "GET" && (path == "/" || path == "/health")) { await Text(ctx, 200, "keyless: ok"); return; }

        if (method == "GET" && path == "/app")
        {
            // the redirect hands out the UI token: only to this PC, and only when it is addressed by a local name (no DNS rebinding)
            if (!args.Ui || !IsLocalRequest(ctx) || !HostIsLocal(ctx)) { await NotFound(ctx); return; }
            ctx.Response.StatusCode = 302;
            ctx.Response.Headers["Location"] = $"/ui/{UI_TOKEN}";
            ctx.Response.Headers["Cache-Control"] = "no-store";
            return;
        }
        if (method == "GET" && path == "/manifest.webmanifest")
        {
            var client = UiClient(ctx);
            if (!args.Ui || client == null) { await NotFound(ctx); return; }
            var manifest = new JsonObject
            {
                ["name"] = "Keyless Harness",
                ["short_name"] = "Keyless",
                ["start_url"] = client == "local" ? "/app" : "/",
                ["scope"] = "/",
                ["display"] = "standalone",
                ["background_color"] = "#060608",
                ["theme_color"] = "#060608",
                ["icons"] = new JsonArray
                {
                    new JsonObject { ["src"] = "/icon.png", ["sizes"] = "1024x1024", ["type"] = "image/png", ["purpose"] = "any" },
                },
            };
            await Text(ctx, 200, Js.Stringify(manifest), "application/manifest+json; charset=utf-8", Hd(("Cache-Control", "no-store")));
            return;
        }
        if (method == "GET" && path == "/sw.js")
        {
            if (!args.Ui || UiClient(ctx) == null) { await NotFound(ctx); return; }
            const string sw = "self.addEventListener('install',()=>self.skipWaiting());self.addEventListener('activate',e=>e.waitUntil(self.clients.claim()));";
            await Text(ctx, 200, sw, "application/javascript; charset=utf-8", Hd(("Cache-Control", "no-store"), ("Service-Worker-Allowed", "/")));
            return;
        }

        if (path.StartsWith("/ui/")) { await HandleUi(ctx, path); return; }

        if (path == API_PREFIX || path.StartsWith(API_PREFIX + "/")) { await HandleApi(ctx, path); return; }

        var isMcpPath = path == "/mcp" || path.StartsWith("/mcp/", StringComparison.Ordinal);
        if (isMcpPath)
        {
            ctx.Response.Headers["Access-Control-Allow-Origin"] = "*";
            ctx.Response.Headers["Access-Control-Expose-Headers"] = "Mcp-Session-Id, WWW-Authenticate";
            if (method == "OPTIONS")
            {
                ctx.Response.StatusCode = 204;
                ctx.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, DELETE, OPTIONS";
                ctx.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type, Authorization, Mcp-Session-Id, Last-Event-ID";
                ctx.Response.Headers["Access-Control-Max-Age"] = "600";
                return;
            }
        }

        // MCP accepts the existing per-agent/shared keys, or OAuth access tokens on the keyless /mcp endpoint.
        var authHeader = H(ctx, "authorization")?.Trim() ?? "";
        var bearerMatch = Regex.Match(authHeader, @"^Bearer\s+(\S+)$", RegexOptions.IgnoreCase);
        var bearer = bearerMatch.Success ? bearerMatch.Groups[1].Value : "";
        var seg = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string agentName = null, requestedModel = null; var authorized = false; AgentSlot keySlot = null;
        if (seg.Length >= 1 && seg[0] == "mcp")
        {
            if (seg.Length is 2 or 3 && AgentByKey(seg[1]) is { } byPath)
            {
                keySlot = byPath;
                if (seg.Length == 3) requestedModel = seg[2];
            }
            else if (seg.Length <= 3 && AgentByKey(bearer) is { } byBearer)
            {
                if (seg.Length == 1) keySlot = byBearer;
                else if (seg.Length == 2 && seg[1].ToLowerInvariant() == byBearer.Name) keySlot = byBearer;
                else if (seg.Length == 2 && (byBearer.MultiModel || FindModelSlot(byBearer.Name, seg[1].ToLowerInvariant()) != null)) { keySlot = byBearer; requestedModel = seg[1]; }
                else if (seg.Length == 3 && seg[1].ToLowerInvariant() == byBearer.Name) { keySlot = byBearer; requestedModel = seg[2]; }
            }
            else if (seg.Length == 1 && OAuthAgent(bearer, ctx) is { } byOAuth) keySlot = byOAuth;
            if (keySlot != null) authorized = true;
            else if (!string.IsNullOrEmpty(TOKEN) && seg.Length >= 2 && Js.SafeEqual(seg[1], TOKEN)) { authorized = seg.Length <= 3; if (seg.Length == 3) agentName = seg[2]; }
            else if (!string.IsNullOrEmpty(TOKEN) && Js.SafeEqual(bearer, TOKEN)) { authorized = seg.Length <= 2; if (seg.Length == 2) agentName = seg[1]; }
        }
        if (!authorized)
        {
            if (seg.Length == 1 && seg[0] == "mcp") await OAuthChallenge(ctx);
            else await NotFound(ctx);
            return;
        }
        if (string.IsNullOrEmpty(requestedModel) && ctx.Request.Query.TryGetValue("model", out var qm) && qm.ToString().Length > 0)
            requestedModel = qm.ToString();
        if (string.IsNullOrEmpty(requestedModel))
            requestedModel = H(ctx, "x-keyless-model") ?? H(ctx, "x-model");
        var incomingSid = H(ctx, "mcp-session-id");

        AgentSlot slot = keySlot;
        if (slot == null)
        {
            if (ctx.Request.Query.TryGetValue("agent", out var qa) && qa.ToString().Length > 0) agentName = qa.ToString();
            slot = AgentFor(agentName);
        }
        if (slot == null) { await SendJson(ctx, 200, RpcError(null, -32602, "This link does not lead to an agent: the name is invalid (1-24 letters, digits, - or _) or the agent was removed in Connect an agent -> Team")); return; }
        if (!string.IsNullOrEmpty(requestedModel) || (!string.IsNullOrEmpty(incomingSid) && slot.SessionModelMap.ContainsKey(incomingSid)))
        {
            var (resolved, modelErr) = ResolveModelSlot(slot, requestedModel, incomingSid);
            if (modelErr != null) { await SendJson(ctx, 200, RpcError(null, -32602, modelErr)); return; }
            slot = resolved;
        }
        SetCurrentAgent(slot); // everything below, including every await, is done as this agent

        slot.IdleMs = slot.LastSeen > 0 ? Js.Now() - slot.LastSeen : long.MaxValue;
        lastSeen = Js.Now();
        if (method == "DELETE") { ctx.Response.StatusCode = 200; return; }
        if (method != "POST") { ctx.Response.StatusCode = 405; ctx.Response.Headers["Allow"] = "POST, DELETE"; return; }

        string body;
        try { body = await ReadBody(ctx, 20 * 1024 * 1024); } catch (Exception e) { await SendJson(ctx, 413, RpcError(null, -32600, e.Message)); return; }
        JsonNode msg;
        try { msg = JsonNode.Parse(body); } catch { await SendJson(ctx, 400, RpcError(null, -32700, "Parse error")); return; }

        long droppedAt = 0;
        var abortReg = ctx.RequestAborted.Register(() => droppedAt = Js.Now());
        var batch = msg is JsonArray;
        var list = batch ? ((JsonArray)msg).ToList() : new List<JsonNode> { msg };
        var newSid = NoteMcpSession(slot, list.Any(m => Js.Str(Js.Get(m, "method")) == "initialize"), incomingSid);
        SetCurrentMcpSession(newSid ?? incomingSid);

        // P-26: when a single tools/call carries _meta.progressToken and Accept includes text/event-stream,
        // stream standard MCP notifications/progress frames over SSE and conclude with the JSON-RPC result frame.
        var acceptHdr = H(ctx, "accept") ?? "";
        var singleCall = !batch && list.Count == 1 && Js.Str(Js.Get(list[0], "method")) == "tools/call" ? list[0] : null;
        var progToken = singleCall != null ? Js.Path(singleCall, "params", "_meta", "progressToken")?.DeepClone() : null;
        var wantSseProgress = progToken != null && acceptHdr.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase);
        var sseStarted = false;
        var sseLock = new SemaphoreSlim(1, 1);

        async Task WriteSseFrame(JsonNode payload)
        {
            if (ctx.RequestAborted.IsCancellationRequested) return;
            var locked = false;
            try
            {
                await sseLock.WaitAsync(ctx.RequestAborted);
                locked = true;
                if (!sseStarted)
                {
                    sseStarted = true;
                    ctx.Response.StatusCode = 200;
                    ctx.Response.ContentType = "text/event-stream; charset=utf-8";
                    ctx.Response.Headers["Cache-Control"] = "no-cache";
                    ctx.Response.Headers["X-Accel-Buffering"] = "no";
                    if (newSid != null) ctx.Response.Headers["Mcp-Session-Id"] = newSid;
                }
                var line = "data: " + Js.Stringify(payload) + "\n\n";
                await ctx.Response.WriteAsync(line, Js.Utf8, ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
            catch { }
            finally { if (locked) sseLock.Release(); }
        }

        var tctx = new ToolCtx
        {
            Signal = ctx.RequestAborted,
            ProgressToken = progToken,
            ReportProgress = wantSseProgress ? (prog, tot, message) => WriteSseFrame(BuildProgressNotification(progToken, prog, tot, message)) : null,
        };
        var t0 = Js.Now();
        inFlight++;
        List<JsonObject> results;
        try { results = (await Task.WhenAll(list.Select(m => HandleRpc(m, tctx)))).Where(r => r != null).ToList(); }
        finally { inFlight--; lastSeen = Js.Now(); abortReg.Dispose(); }
        if (ctx.RequestAborted.IsCancellationRequested)
        {
            var call = list.FirstOrDefault(m => Js.Str(Js.Get(m, "method")) == "tools/call");
            if (call != null) lastAbort = (Js.Str(Js.Path(call, "params", "name")), (long)Math.Round(((droppedAt > 0 ? droppedAt : Js.Now()) - t0) / 1000.0), Js.Now());
            return;
        }
        if (sseStarted)
        {
            if (results.Count > 0) await WriteSseFrame(results[0]);
            return;
        }
        var headers = new Dictionary<string, string>();
        if (newSid != null) headers["Mcp-Session-Id"] = newSid;
        if (results.Count == 0) { ctx.Response.StatusCode = 202; foreach (var kv in headers) ctx.Response.Headers[kv.Key] = kv.Value; return; }
        await SendJson(ctx, 200, batch ? Js.Arr(results) : results[0], headers);
    }

    /// <summary>
    /// An exception inside the handler must never turn into a bare HTTP 500 / dropped connection (the agent platform would count it as a
    /// failed call and retry): answer with a normal JSON-RPC error instead. Every request runs on the event loop.
    /// </summary>
    Task OnHttpRequest(HttpContext ctx) => Loop.InvokeAsync(async () =>
    {
        try { await HandleHttp(ctx); }
        catch (Exception e)
        {
            Emit("error", new JsonObject { ["text"] = $"HTTP handler: {e.Message}" });
            if (!ctx.Response.HasStarted)
            {
                var path = RawPath(ctx);
                if (path.StartsWith("/oauth/", StringComparison.Ordinal) || path.StartsWith("/.well-known/oauth-", StringComparison.Ordinal))
                    await OAuthError(ctx, 500, "server_error", "The authorization server could not complete the request.");
                else await SendJson(ctx, 200, RpcError(null, -32603, "Internal error, repeat the call in a few seconds"));
            }
        }
    });

    public WebApplication MakeServer(IPAddress ip, int port)
    {
        var b = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = Array.Empty<string>(), ContentRootPath = AppContext.BaseDirectory });
        b.Logging.ClearProviders();
        b.Services.AddSingleton<Microsoft.Extensions.Hosting.IHostLifetime, NullLifetime>();
        b.WebHost.ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            o.Limits.MaxRequestBodySize = null;
            o.Limits.MinRequestBodyDataRate = null;
            o.Limits.MinResponseDataRate = null;
            o.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(65);
            o.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(60);
            o.Listen(ip, port, l => l.Protocols = HttpProtocols.Http1);
        });
        var app = b.Build();
        app.Run(OnHttpRequest);
        return app;
    }

    // ─────────────────────────── Connection info ───────────────────────────
    string McpUrl(string bas) => $"{bas.TrimEnd('/')}/mcp/{TOKEN}";
    static string McpBase(string bas) => $"{bas.TrimEnd('/')}/mcp";
    string CurrentBase() => PUBLIC_URL ?? $"http://127.0.0.1:{args.Port}";

    void PrintConnectInfo()
    {
        Emit("connect", new JsonObject { ["public"] = PUBLIC_URL != null, ["url"] = McpUrl(CurrentBase()), ["base"] = McpBase(CurrentBase()), ["bearer"] = TOKEN });
        ScheduleState();
    }
}
