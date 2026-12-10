using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    static readonly HttpClient Web = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
    }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>The URL checks shared by all web tools: http(s) only, never the local network.</summary>
    Uri PublicUrl(string url)
    {
        if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out var u)) throw new Exception("Invalid URL");
        if (u.Scheme != "http" && u.Scheme != "https") throw new Exception("Only http and https are allowed");
        var h = u.Host.ToLowerInvariant();
        if (Regex.IsMatch(h, @"^(localhost|127\.|10\.|192\.168\.|169\.254\.|172\.(1[6-9]|2\d|3[01])\.|0\.|\[?::1|\[?f[cd])") || h.EndsWith(".local"))
            throw GuardBlock($"fetching {u.AbsoluteUri}", "requests to the local network are forbidden");
        return u;
    }

    static readonly HashSet<string> ContentHeaders = new(StringComparer.OrdinalIgnoreCase) { "content-type", "content-length", "content-encoding", "content-language", "content-disposition", "content-md5", "content-range", "expires", "last-modified", "allow", "content-location" };

    /// <summary>fetch() that re-checks every redirect hop, so a public URL cannot bounce the request into the local network.</summary>
    async Task<(HttpResponseMessage r, Uri u)> WebFetch(Uri u, string method, Dictionary<string, string> headers, byte[] body, CancellationToken ct)
    {
        var h = new Dictionary<string, string>(headers ?? new(), StringComparer.OrdinalIgnoreCase);
        for (int hop = 0; ; hop++)
        {
            var req = new HttpRequestMessage(new HttpMethod(method), u);
            if (body != null) req.Content = new ByteArrayContent(body);
            foreach (var kv in h)
            {
                if (ContentHeaders.Contains(kv.Key)) { if (req.Content != null && kv.Key.ToLowerInvariant() != "content-length") req.Content.Headers.TryAddWithoutValidation(kv.Key, kv.Value); }
                else req.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            }
            var r = await Web.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            var loc = r.Headers.Location;
            var code = (int)r.StatusCode;
            if (!new[] { 301, 302, 303, 307, 308 }.Contains(code) || loc == null) return (r, u);
            if (hop >= 5) { r.Dispose(); throw new Exception("Too many redirects"); }
            r.Dispose();
            var next = PublicUrl(new Uri(u, loc).AbsoluteUri);
            if (next.GetLeftPart(UriPartial.Authority) != u.GetLeftPart(UriPartial.Authority)) foreach (var k in new[] { "authorization", "cookie", "proxy-authorization" }) h.Remove(k);
            if (code == 303 || (code != 307 && code != 308 && method == "POST")) { method = "GET"; body = null; h.Remove("content-type"); }
            u = next;
        }
    }

    static string HeaderText(HttpResponseMessage r) => string.Join("\n", r.Headers.Concat(r.Content.Headers)
        .Select(kv => (k: kv.Key.ToLowerInvariant(), v: string.Join(", ", kv.Value))).OrderBy(x => x.k, StringComparer.Ordinal).Select(x => $"{x.k}: {x.v}"));

    static readonly string[] HTTP_METHODS = { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" };

    static string ErrText(Exception e) => e.InnerException?.Message is { } inner && inner != e.Message ? $"{e.Message}: {inner}" : e.Message;

    async Task<ToolResult> ToolHttpRequest(JsonObject a, ToolCtx ctx)
    {
        var m = (Arg(a, "method") is { Length: > 0 } mm ? mm : "GET").ToUpperInvariant();
        if (!HTTP_METHODS.Contains(m)) throw new Exception($"Unsupported method {m}. Allowed: {string.Join(", ", HTTP_METHODS)}");
        var u = PublicUrl(Arg(a, "url"));
        var h = new Dictionary<string, string> { ["user-agent"] = "keyless/" + Version };
        if (a["headers"] is JsonObject hs) foreach (var kv in hs) h[kv.Key.ToLowerInvariant()] = Js.Str(kv.Value);
        string payload = null;
        if (a["json"] is not null) { payload = Js.Stringify(a["json"]); h.TryAdd("content-type", "application/json"); }
        else if (a["body"] is not null) payload = Js.Str(a["body"]);
        if (payload != null && (m == "GET" || m == "HEAD")) throw new Exception($"A {m} request cannot have a body");
        // Anything that can change data on the remote side goes through the same confirmation as a command.
        if (!new[] { "GET", "HEAD", "OPTIONS" }.Contains(m)) await Approve($"Send HTTP {m} request", $"{u.AbsoluteUri}{(payload != null ? "\n" + Truncate(payload, 600) : "")}");
        var secs = (int)Math.Max(1, Math.Min(Js.NumOr(a["timeout_seconds"], 30), 90));
        using var cts = new CancellationTokenSource(secs * 1000);
        var started = Js.Now();
        try
        {
            var (r, final) = await WebFetch(u, m, h, payload != null ? Js.Utf8.GetBytes(payload) : null, cts.Token);
            using (r)
            {
                const int CAP = 5 * 1024 * 1024;
                var ms = new MemoryStream();
                var cut = false;
                await using (var s = await r.Content.ReadAsStreamAsync(cts.Token))
                {
                    var buf = new byte[81920]; int n;
                    while ((n = await s.ReadAsync(buf, cts.Token)) > 0)
                    {
                        ms.Write(buf, 0, n);
                        if (ms.Length > CAP) { cut = true; break; }
                    }
                }
                var bytes = ms.ToArray();
                var head = HeaderText(r);
                var max = (int)Math.Max(1000, Math.Min(Js.NumOr(a["max_chars"], 20000), 60000));
                var text = bytes.Length == 0 ? "(empty body)"
                    : HasZero(bytes) ? $"Binary response ({FmtSize(bytes.Length)}{(cut ? "+" : "")}), contents not shown — save it with download_file."
                    : Truncate(Js.Utf8.GetString(bytes), max) + (cut ? "\n\n… [response cut at 5 MB]" : "");
                var status = (int)r.StatusCode;
                return new ToolResult($"HTTP {status}{(string.IsNullOrEmpty(r.ReasonPhrase) ? "" : " " + r.ReasonPhrase)} · {m} {final.AbsoluteUri} · {Js.Now() - started} ms\n{Truncate(head, 4000)}\n\n{text}", status < 200 || status > 299);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw new Exception($"The request timed out after {secs} s"); }
        catch (HttpRequestException e) { throw new Exception(ErrText(e)); }
    }

    async Task<ToolResult> ToolDownloadFile(JsonObject a, ToolCtx ctx)
    {
        var p = Arg(a, "path");
        if (string.IsNullOrEmpty(p)) throw new Exception("The path parameter is required");
        var u = PublicUrl(Arg(a, "url"));
        var abs = ResolveSafe(p);
        if (IsProtectedPath(abs)) throw GuardBlock($"writing to {abs}", "these are files of the keyless program itself or its settings");
        var exists = File.Exists(abs) || Directory.Exists(abs);
        if (Directory.Exists(abs)) throw new Exception("path is a directory — give the full path of the file to create");
        if (exists && !Js.Truthy(a["overwrite"])) throw new Exception($"Already exists: {abs}. Set overwrite: true to replace it.");
        await Approve($"{(exists ? "Overwrite file" : "Create file")} {abs}", $"download from {u.AbsoluteUri}", "write");
        var limit = (long)Math.Max(1, Math.Min(Js.NumOr(a["max_mb"], 200), 2000)) * 1024 * 1024;
        Exception TooBig() => new($"The file is larger than the {FmtSize(limit)} limit (raise max_mb, up to 2000)");
        using var cts = new CancellationTokenSource(90_000);
        // Written next to the target and renamed at the end, so a failed download never leaves a half-written file under the real name.
        var tmp = $"{abs}.{Pid}.part";
        try
        {
            var (r, final) = await WebFetch(u, "GET", new Dictionary<string, string> { ["user-agent"] = "keyless/" + Version }, null, cts.Token);
            using (r)
            {
                var status = (int)r.StatusCode;
                if (status < 200 || status > 299)
                    return new ToolResult($"HTTP {status}{(string.IsNullOrEmpty(r.ReasonPhrase) ? "" : " " + r.ReasonPhrase)} for {final.AbsoluteUri} — nothing was saved.", true);
                if (r.Content.Headers.ContentLength > limit) throw TooBig();
                Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long bytes = 0;
                await using (var s = await r.Content.ReadAsStreamAsync(cts.Token))
                await using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                {
                    var buf = new byte[81920]; int n;
                    while ((n = await s.ReadAsync(buf, cts.Token)) > 0)
                    {
                        bytes += n;
                        if (bytes > limit) throw TooBig();
                        hash.AppendData(buf, 0, n);
                        await f.WriteAsync(buf.AsMemory(0, n), cts.Token);
                    }
                }
                File.Move(tmp, abs, true);
                Emit("file", new JsonObject { ["action"] = "write", ["verb"] = "downloaded", ["path"] = Rel(abs), ["info"] = $"{FmtSize(bytes)} · {final.Host}" });
                var ctype = r.Content.Headers.ContentType?.ToString();
                return new ToolResult($"OK: {abs} ({bytes} bytes, {(string.IsNullOrEmpty(ctype) ? "unknown type" : ctype)})\nfrom: {final.AbsoluteUri}\nsha256: {Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant()}");
            }
        }
        catch (Exception e)
        {
            try { File.Delete(tmp); } catch { }
            if (cts.IsCancellationRequested) throw new Exception("The download did not finish in 90 s and was cancelled. For large files use run_command with background: true (curl -L -o …).");
            throw new Exception(ErrText(e));
        }
    }

    async Task<ToolResult> ToolFetchUrl(JsonObject a, ToolCtx ctx)
    {
        var u = PublicUrl(Arg(a, "url"));
        using var cts = new CancellationTokenSource(20_000);
        try
        {
            var (r, _) = await WebFetch(u, "GET", new Dictionary<string, string> { ["user-agent"] = "keyless/" + Version }, null, cts.Token);
            using (r)
            {
                var text = Js.Utf8.GetString(await r.Content.ReadAsByteArrayAsync(cts.Token));
                var tm = Regex.Match(text, "<title[^>]*>([^<]*)", RegexOptions.IgnoreCase);
                var title = tm.Success && tm.Groups[1].Value.Trim().Length > 0 ? tm.Groups[1].Value.Trim() : u.Host;
                if (Regex.IsMatch(r.Content.Headers.ContentType?.ToString() ?? "", "html", RegexOptions.IgnoreCase))
                {
                    text = Regex.Replace(text, @"<(script|style|noscript)[\s\S]*?</\1>", "", RegexOptions.IgnoreCase);
                    text = Regex.Replace(text, "<[^>]+>", " ").Replace("&nbsp;", " ").Replace("&amp;", "&");
                    text = Regex.Replace(text, @"\s+", " ").Trim();
                }
                Emit("search", new JsonObject { ["kind"] = "fetch", ["query"] = u.AbsoluteUri, ["results"] = new JsonArray(new JsonObject { ["title"] = title, ["url"] = u.AbsoluteUri, ["snippet"] = Js.Slice(text, 0, 200) }) });
                var status = (int)r.StatusCode;
                return new ToolResult($"HTTP {status} · {title}\n\n{Truncate(text, (int)Math.Max(1000, Math.Min(Js.NumOr(a["max_chars"], 20000), 60000)))}", status < 200 || status > 299);
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { throw new Exception("This operation was aborted"); }
        catch (HttpRequestException e) { throw new Exception("fetch failed: " + ErrText(e)); }
    }
}
