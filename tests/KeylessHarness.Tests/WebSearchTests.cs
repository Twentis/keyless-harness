using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;
using Xunit;

namespace KeylessHarness.Tests;

/// <summary>P-39: Built-in web_search via P-13 proxy (zero-key DuckDuckGo HTML/Lite + optional API providers).</summary>
public class WebSearchTests
{
    [Fact]
    public void ParseDuckDuckGoHtml_unwraps_uddg_redirects_and_strips_html()
    {
        const string html = @"
<div class=""result"">
  <a class=""result__a"" href=""//duckduckgo.com/l/?uddg=https%3A%2F%2Fdocs.example.com%2Fguide%3Fa%3D1&amp;rut=abc"">Example <b>Guide</b> &amp; Docs</a>
  <a class=""result__snippet"">Fast &amp; <b>clean</b> guide to <i>Keyless</i>.</a>
</div>
<div class=""result"">
  <a class=""result__a"" href=""https://second.example.org/page"">Second Page</a>
  <div class=""result__snippet"">Second snippet text.</div>
</div>";

        var hits = App.ParseDuckDuckGoHtml(html, 5);
        Assert.Equal(2, hits.Count);
        Assert.Equal("https://docs.example.com/guide?a=1", hits[0].Url);
        Assert.Equal("Example Guide & Docs", hits[0].Title);
        Assert.Equal("Fast & clean guide to Keyless.", hits[0].Snippet);
        Assert.Equal("https://second.example.org/page", hits[1].Url);
    }

    [Fact]
    public void ParseDuckDuckGoHtml_falls_back_to_lite_table_format()
    {
        const string lite = @"
<table>
  <tr><td><a class='result-link' href='//duckduckgo.com/l/?uddg=https%3A%2F%2Flite.example.net%2F'>Lite Result</a></td></tr>
  <tr><td class='result-snippet'>Compact <b>lite</b> description.</td></tr>
</table>";

        var hits = App.ParseDuckDuckGoHtml(lite, 5);
        Assert.Single(hits);
        Assert.Equal("https://lite.example.net/", hits[0].Url);
        Assert.Equal("Lite Result", hits[0].Title);
        Assert.Equal("Compact lite description.", hits[0].Snippet);
    }

    [Fact]
    public void ParseProviderJson_supports_tavily_brave_serper_and_searxng()
    {
        var tav = App.ParseProviderJson("tavily", JsonNode.Parse(@"{""results"":[{""title"":""T1"",""url"":""https://t.io"",""content"":""Tavily body""}]}"), 5);
        Assert.Single(tav);
        Assert.Equal("Tavily body", tav[0].Snippet);

        var brave = App.ParseProviderJson("brave", JsonNode.Parse(@"{""web"":{""results"":[{""title"":""B1"",""url"":""https://b.io"",""description"":""Brave desc""}]}}"), 5);
        Assert.Single(brave);
        Assert.Equal("Brave desc", brave[0].Snippet);

        var serper = App.ParseProviderJson("serper", JsonNode.Parse(@"{""organic"":[{""title"":""S1"",""link"":""https://s.io"",""snippet"":""Serper snip""}]}"), 5);
        Assert.Single(serper);
        Assert.Equal("https://s.io", serper[0].Url);

        var sx = App.ParseProviderJson("searxng", JsonNode.Parse(@"{""results"":[{""title"":""X1"",""url"":""https://x.io"",""content"":""SearXNG body""}]}"), 5);
        Assert.Single(sx);
        Assert.Equal("SearXNG body", sx[0].Snippet);
    }

    [Fact]
    public void ResolveSearchProvider_picks_configured_key_or_defaults_to_duckduckgo()
    {
        Assert.Equal("duckduckgo", App.ResolveSearchProvider("auto", _ => ""));
        Assert.Equal("tavily", App.ResolveSearchProvider("auto", k => k == "TAVILY_API_KEY" ? "tvly-1" : ""));
        Assert.Equal("brave", App.ResolveSearchProvider("auto", k => k == "BRAVE_API_KEY" ? "brv-1" : ""));
        Assert.Equal("serper", App.ResolveSearchProvider("auto", k => k == "SERPER_API_KEY" ? "srp-1" : ""));
        Assert.Equal("searxng", App.ResolveSearchProvider("auto", k => k == "SEARXNG_URL" ? "http://localhost:8080" : ""));
        Assert.Equal("duckduckgo", App.ResolveSearchProvider("duckduckgo", k => "some-key"));
    }

    [Fact]
    public async Task ToolWebSearch_executes_zero_key_duckduckgo_emits_search_event_and_validates_query()
    {
        T.Run(() => Task.CompletedTask);
        using var env = new TestApp();
        env.WebSearchTransport = (req, _) =>
        {
            const string html = @"<a class=""result__a"" href=""https://keyless.dev/"">Keyless Harness</a><a class=""result__snippet"">Local MCP workspace.</a>";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html"),
            });
        };

        var res = await env.CallTool("web_search", new JsonObject { ["query"] = "keyless harness", ["provider"] = "duckduckgo", ["limit"] = 3 }, new ToolCtx());
        Assert.False(Js.Truthy(res["isError"]));
        var txt = Js.Str(Js.Path(res, "content", 0, "text"));
        var jsonStart = txt.IndexOf('{');
        Assert.True(jsonStart >= 0, txt);
        var parsed = JsonNode.Parse(txt[jsonStart..]) as JsonObject;
        Assert.NotNull(parsed);
        Assert.Equal("duckduckgo", Js.Str(parsed["provider"]));
        Assert.Equal(1, (int)Js.Num(parsed["count"]));
        Assert.Contains(env.Emitted, e => e.type == "search" && Js.Str(e.data["query"]) == "keyless harness");

        var err = await env.CallTool("web_search", new JsonObject { ["query"] = "   " }, new ToolCtx());
        Assert.True(Js.Truthy(err["isError"]));
    }
}
