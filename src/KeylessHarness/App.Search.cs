using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KeylessHarness.Core;

namespace KeylessHarness;

/// <summary>
/// P-39: Built-in web_search tool routed through App.Web (respects P-13 proxy settings).
/// Works zero-key by default via DuckDuckGo HTML / Lite, and automatically supports optional
/// API providers (Tavily, Brave, Serper, self-hosted SearXNG) when keys/URL are configured.
/// </summary>
public partial class App
{
    public sealed record SearchHit(string Title, string Url, string Snippet);

    static readonly Regex HtmlTagRe = new(@"<[^>]+>", RegexOptions.Compiled);
    static readonly Regex MultiWsRe = new(@"\s+", RegexOptions.Compiled);
    static readonly Regex DdgHtmlBlockRe = new(
        @"<a[^>]+class=""[^""]*result__a[^""]*""[^>]+href=""([^""]+)""[^>]*>([\s\S]*?)</a>(?:[\s\S]*?<a[^>]+class=""[^""]*result__snippet[^""]*""[^>]*>([\s\S]*?)</a>|[\s\S]*?<div[^>]+class=""[^""]*result__snippet[^""]*""[^>]*>([\s\S]*?)</div>)?",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex DdgLiteLinkRe = new(
        @"<a[^>]+class=['""]result-link['""][^>]+href=['""]([^'""]+)['""][^>]*>([\s\S]*?)</a>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex DdgLiteSnipRe = new(
        @"<td[^>]+class=['""]result-snippet['""][^>]*>([\s\S]*?)</td>",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Optional test hook to intercept outgoing web_search HTTP requests cleanly.</summary>
    internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> WebSearchTransport;

    const int MAX_SEARCH_RESPONSE_BYTES = 2 * 1024 * 1024;

    Task<HttpResponseMessage> SendSearchHttpAsync(HttpRequestMessage req, CancellationToken ct) =>
        WebSearchTransport != null ? WebSearchTransport(req, ct) : Web.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

    static async Task<string> ReadBoundedUtf8Async(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var s = await content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[16384];
        int n;
        while ((n = await s.ReadAsync(buf, ct)) > 0)
        {
            var take = (int)Math.Min(n, maxBytes - ms.Length);
            if (take > 0) ms.Write(buf, 0, take);
            if (ms.Length >= maxBytes) break;
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static string CleanSearchHtml(string s, int maxChars = 300)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var plain = WebUtility.HtmlDecode(HtmlTagRe.Replace(s, ""));
        plain = MultiWsRe.Replace(plain, " ").Trim();
        return plain.Length <= maxChars ? plain : plain[..maxChars].TrimEnd() + "…";
    }

    public static string UnwrapDuckDuckGoUrl(string href)
    {
        var raw = WebUtility.HtmlDecode((href ?? "").Trim());
        if (raw.StartsWith("//", StringComparison.Ordinal)) raw = "https:" + raw;
        if (Uri.TryCreate(raw, UriKind.Absolute, out var u))
        {
            var q = u.Query.TrimStart('?');
            foreach (var part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq > 0 && part[..eq].Equals("uddg", StringComparison.OrdinalIgnoreCase))
                {
                    var decoded = Uri.UnescapeDataString(part[(eq + 1)..]);
                    if (decoded.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || decoded.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                        return decoded;
                }
            }
            if (u.Scheme == "http" || u.Scheme == "https") return u.AbsoluteUri;
        }
        return raw;
    }

    public static List<SearchHit> ParseDuckDuckGoHtml(string html, int limit)
    {
        var list = new List<SearchHit>();
        if (string.IsNullOrEmpty(html)) return list;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in DdgHtmlBlockRe.Matches(html))
        {
            var url = UnwrapDuckDuckGoUrl(m.Groups[1].Value);
            var title = CleanSearchHtml(m.Groups[2].Value, 160);
            var snip = CleanSearchHtml(m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Value, 300);
            if (url.Length == 0 || title.Length == 0 || !seen.Add(url)) continue;
            list.Add(new SearchHit(title, url, snip));
            if (list.Count >= limit) return list;
        }

        if (list.Count == 0)
        {
            var links = DdgLiteLinkRe.Matches(html);
            var snips = DdgLiteSnipRe.Matches(html);
            for (int i = 0; i < links.Count && list.Count < limit; i++)
            {
                var url = UnwrapDuckDuckGoUrl(links[i].Groups[1].Value);
                var title = CleanSearchHtml(links[i].Groups[2].Value, 160);
                var snip = i < snips.Count ? CleanSearchHtml(snips[i].Groups[1].Value, 300) : "";
                if (url.Length == 0 || title.Length == 0 || !seen.Add(url)) continue;
                list.Add(new SearchHit(title, url, snip));
            }
        }
        return list;
    }

    public static List<SearchHit> ParseProviderJson(string provider, JsonNode root, int limit)
    {
        var list = new List<SearchHit>();
        if (root is not JsonObject obj) return list;
        JsonArray arr = provider switch
        {
            "tavily" => obj["results"] as JsonArray,
            "brave" => (obj["web"] as JsonObject)?["results"] as JsonArray,
            "serper" => obj["organic"] as JsonArray,
            "searxng" => obj["results"] as JsonArray,
            _ => null,
        };
        if (arr == null) return list;
        foreach (var item in arr.OfType<JsonObject>())
        {
            var title = CleanSearchHtml(Js.Str(item["title"]), 160);
            var url = Js.Str(item["url"], Js.Str(item["link"])).Trim();
            var snip = CleanSearchHtml(Js.Str(item["snippet"], Js.Str(item["description"], Js.Str(item["content"]))), 300);
            if (title.Length == 0 || url.Length == 0) continue;
            list.Add(new SearchHit(title, url, snip));
            if (list.Count >= limit) break;
        }
        return list;
    }

    public static string ResolveSearchProvider(string requested, Func<string, string> getEnv = null)
    {
        var env = getEnv ?? (k => Environment.GetEnvironmentVariable(k) ?? "");
        var req = (requested ?? "").Trim().ToLowerInvariant();
        if (req.Length > 0 && req != "auto") return req;
        if (!string.IsNullOrWhiteSpace(env("TAVILY_API_KEY"))) return "tavily";
        if (!string.IsNullOrWhiteSpace(env("BRAVE_API_KEY"))) return "brave";
        if (!string.IsNullOrWhiteSpace(env("SERPER_API_KEY"))) return "serper";
        if (!string.IsNullOrWhiteSpace(env("SEARXNG_URL"))) return "searxng";
        return "duckduckgo";
    }

    async Task<List<SearchHit>> SearchDuckDuckGoAsync(string query, int limit, CancellationToken ct)
    {
        var endpoints = new[]
        {
            "https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(query),
            "https://lite.duckduckgo.com/lite/?q=" + Uri.EscapeDataString(query),
        };
        Exception lastErr = null;
        foreach (var url in endpoints)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
                req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
                req.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9,ru;q=0.8");
                using var res = await SendSearchHttpAsync(req, ct);
                if (!res.IsSuccessStatusCode) continue;
                var html = await ReadBoundedUtf8Async(res.Content, MAX_SEARCH_RESPONSE_BYTES, ct);
                var hits = ParseDuckDuckGoHtml(html, limit);
                if (hits.Count > 0) return hits;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastErr = ex;
            }
        }
        if (lastErr != null) throw new Exception($"web_search (duckduckgo) failed: {ErrText(lastErr)}");
        return new List<SearchHit>();
    }

    async Task<List<SearchHit>> SearchWithProviderAsync(string provider, string query, int limit, CancellationToken ct)
    {
        if (provider == "duckduckgo") return await SearchDuckDuckGoAsync(query, limit, ct);

        HttpRequestMessage req;
        switch (provider)
        {
            case "tavily":
                {
                    var key = Environment.GetEnvironmentVariable("TAVILY_API_KEY") ?? "";
                    if (string.IsNullOrWhiteSpace(key)) throw new Exception("TAVILY_API_KEY is not set");
                    req = new HttpRequestMessage(HttpMethod.Post, "https://api.tavily.com/search")
                    {
                        Content = new StringContent(Js.Stringify(new JsonObject { ["api_key"] = key, ["query"] = query, ["max_results"] = limit }), Encoding.UTF8, "application/json"),
                    };
                    break;
                }
            case "brave":
                {
                    var key = Environment.GetEnvironmentVariable("BRAVE_API_KEY") ?? "";
                    if (string.IsNullOrWhiteSpace(key)) throw new Exception("BRAVE_API_KEY is not set");
                    req = new HttpRequestMessage(HttpMethod.Get, $"https://api.search.brave.com/res/v1/web/search?q={Uri.EscapeDataString(query)}&count={limit}");
                    req.Headers.TryAddWithoutValidation("X-Subscription-Token", key);
                    req.Headers.TryAddWithoutValidation("Accept", "application/json");
                    break;
                }
            case "serper":
                {
                    var key = Environment.GetEnvironmentVariable("SERPER_API_KEY") ?? "";
                    if (string.IsNullOrWhiteSpace(key)) throw new Exception("SERPER_API_KEY is not set");
                    req = new HttpRequestMessage(HttpMethod.Post, "https://google.serper.dev/search")
                    {
                        Content = new StringContent(Js.Stringify(new JsonObject { ["q"] = query, ["num"] = limit }), Encoding.UTF8, "application/json"),
                    };
                    req.Headers.TryAddWithoutValidation("X-API-KEY", key);
                    break;
                }
            case "searxng":
                {
                    var baseUrl = (Environment.GetEnvironmentVariable("SEARXNG_URL") ?? "").Trim().TrimEnd('/');
                    if (string.IsNullOrWhiteSpace(baseUrl)) throw new Exception("SEARXNG_URL is not set");
                    if (!Uri.TryCreate($"{baseUrl}/search?q={Uri.EscapeDataString(query)}&format=json", UriKind.Absolute, out var su) || (su.Scheme != "http" && su.Scheme != "https"))
                        throw new Exception("Invalid SEARXNG_URL");
                    req = new HttpRequestMessage(HttpMethod.Get, su);
                    req.Headers.TryAddWithoutValidation("Accept", "application/json");
                    break;
                }
            default:
                throw new Exception($"Unsupported web_search provider '{provider}'. Allowed: auto, duckduckgo, tavily, brave, serper, searxng.");
        }

        using (req)
        {
            using var res = await SendSearchHttpAsync(req, ct);
            var text = await ReadBoundedUtf8Async(res.Content, MAX_SEARCH_RESPONSE_BYTES, ct);
            if (!res.IsSuccessStatusCode)
                throw new Exception($"web_search ({provider}) HTTP {(int)res.StatusCode}: {Truncate(text, 300)}");
            JsonNode root;
            try { root = JsonNode.Parse(text); }
            catch (Exception ex) { throw new Exception($"web_search ({provider}) returned invalid JSON: {ex.Message}"); }
            return ParseProviderJson(provider, root, limit);
        }
    }

    async Task<ToolResult> ToolWebSearch(JsonObject a, ToolCtx ctx)
    {
        var query = Arg(a, "query").Trim();
        if (query.Length == 0) throw new Exception("The query parameter is required");
        var limit = (int)Math.Clamp(Js.NumOr(a["limit"], 6), 1, 15);
        var secs = (int)Math.Clamp(Js.NumOr(a["timeout_seconds"], 20), 5, 60);
        var provider = ResolveSearchProvider(Arg(a, "provider"));

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx?.Signal ?? CancellationToken.None);
        cts.CancelAfter(secs * 1000);

        List<SearchHit> hits;
        try
        {
            hits = await SearchWithProviderAsync(provider, query, limit, cts.Token);
        }
        catch (OperationCanceledException) when (ctx?.Signal.IsCancellationRequested != true)
        {
            throw new Exception($"web_search timed out after {secs} s");
        }

        var resultsArr = Js.Arr(hits.Select(h => (JsonNode)new JsonObject
        {
            ["title"] = h.Title,
            ["url"] = h.Url,
            ["snippet"] = h.Snippet,
        }));

        Emit("search", new JsonObject
        {
            ["kind"] = "search",
            ["provider"] = provider,
            ["query"] = Js.Slice(query, 0, 300),
            ["results"] = resultsArr.DeepClone(),
        });

        var payload = new JsonObject
        {
            ["provider"] = provider,
            ["query"] = query,
            ["count"] = hits.Count,
            ["results"] = resultsArr,
        };
        return new ToolResult(Js.Stringify(payload));
    }
}
