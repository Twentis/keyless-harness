using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness.Llm;

/// <summary>Factory and shared HTTP/retry logic for hosted-agent LLM providers (P-14).</summary>
public static class LlmProviders
{
    public const string DefaultOpenAiBaseUrl = "https://api.openai.com/v1";
    public const string DefaultAnthropicBaseUrl = "https://api.anthropic.com";

    public static ILlmProvider Create(string provider, LlmEndpoint ep)
    {
        if (ep == null) throw new ArgumentNullException(nameof(ep));
        return (provider ?? "").Trim().ToLowerInvariant() switch
        {
            "openai" => new OpenAiProvider(ep),
            "anthropic" => new AnthropicProvider(ep),
            var other => throw new ArgumentException($"Unknown LLM provider: \"{other}\"", nameof(provider)),
        };
    }

    internal static HttpClient MakeClient(LlmEndpoint ep)
    {
        var handler = ep.Handler ?? new HttpClientHandler();
        // Do not dispose a caller-supplied handler (e.g. a shared or test handler).
        return new HttpClient(handler, disposeHandler: ep.Handler == null)
        {
            Timeout = ep.Timeout > TimeSpan.Zero ? ep.Timeout : TimeSpan.FromSeconds(300),
        };
    }

    /// <summary>
    /// Sends an HTTP request with retries on 429 and 5xx, honouring Retry-After.
    /// Auth errors (401/403) and other 4xx errors fail immediately with LlmException(status, ...).
    /// Network and timeout errors fail with LlmException(0, ...); caller cancellation propagates as OperationCanceledException.
    /// </summary>
    internal static async Task<(int status, string body)> SendWithRetries(
        HttpClient http,
        Func<HttpRequestMessage> buildRequest,
        int maxRetries,
        Func<TimeSpan, CancellationToken, Task> delayFn,
        CancellationToken ct)
    {
        var retries = Math.Max(0, maxRetries);
        delayFn ??= static (d, c) => Task.Delay(d, c);

        for (int attempt = 0; ; attempt++)
        {
            using var req = buildRequest();
            HttpResponseMessage resp;
            try
            {
                resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw new LlmException(0, "Request timed out");
            }
            catch (HttpRequestException ex)
            {
                var msg = ex.InnerException?.Message is { Length: > 0 } inner && inner != ex.Message
                    ? $"{ex.Message}: {inner}"
                    : ex.Message;
                throw new LlmException(0, $"Network error: {msg}");
            }

            using (resp)
            {
                var status = (int)resp.StatusCode;
                string body;
                try
                {
                    body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new LlmException(0, $"Failed reading response body: {ex.Message}");
                }

                if (status is >= 200 and < 300)
                    return (status, body);

                var retryable = status == 429 || (status >= 500 && status <= 599);
                if (retryable && attempt < retries)
                {
                    var wait = ComputeRetryDelay(resp, attempt);
                    if (wait > TimeSpan.Zero)
                        await delayFn(wait, ct).ConfigureAwait(false);
                    continue;
                }

                throw new LlmException(status, ExtractErrorMessage(status, body));
            }
        }
    }

    internal static TimeSpan ComputeRetryDelay(HttpResponseMessage resp, int attempt)
    {
        var ra = resp.Headers.RetryAfter;
        if (ra != null)
        {
            if (ra.Delta is { } delta)
                return ClampDelay(delta);
            if (ra.Date is { } date)
                return ClampDelay(date - DateTimeOffset.UtcNow);
        }
        // Fallback header parse for non-standard Retry-After values (e.g. fractional seconds)
        if (resp.Headers.TryGetValues("Retry-After", out var vals))
        {
            var raw = vals.FirstOrDefault()?.Trim();
            if (!string.IsNullOrEmpty(raw) && double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var secs))
                return ClampDelay(TimeSpan.FromSeconds(secs));
        }
        var backoffMs = 500.0 * Math.Pow(2, Math.Min(attempt, 6));
        return ClampDelay(TimeSpan.FromMilliseconds(backoffMs));
    }

    static TimeSpan ClampDelay(TimeSpan d)
    {
        if (d <= TimeSpan.Zero) return TimeSpan.Zero;
        var cap = TimeSpan.FromSeconds(60);
        return d > cap ? cap : d;
    }

    internal static string ExtractErrorMessage(int status, string body)
    {
        var parsed = Js.Parse(body);
        if (parsed is JsonObject obj)
        {
            var err = obj["error"];
            if (err is JsonObject eo)
            {
                var msg = Js.StrOrNull(eo["message"]);
                var type = Js.StrOrNull(eo["type"]) ?? Js.StrOrNull(eo["code"]);
                if (!string.IsNullOrWhiteSpace(msg))
                    return !string.IsNullOrWhiteSpace(type) ? $"HTTP {status} ({type}): {msg}" : $"HTTP {status}: {msg}";
            }
            else if (Js.IsString(err))
            {
                return $"HTTP {status}: {Js.Str(err)}";
            }
            var topMsg = Js.StrOrNull(obj["message"]) ?? Js.StrOrNull(obj["detail"]);
            if (!string.IsNullOrWhiteSpace(topMsg))
                return $"HTTP {status}: {topMsg}";
        }
        var snippet = (body ?? "").Trim();
        if (snippet.Length > 400) snippet = snippet[..400] + "...";
        return snippet.Length > 0 ? $"HTTP {status}: {snippet}" : $"HTTP {status}";
    }

    internal static StringContent JsonBody(JsonNode node) =>
        new(Js.Stringify(node), Encoding.UTF8, "application/json");

    internal static List<string> ParseModelIds(string body, int status)
    {
        var json = Js.Parse(body) as JsonObject
            ?? throw new LlmException(status, "Invalid models response: expected JSON object");
        var data = json["data"] as JsonArray
            ?? throw new LlmException(status, "Invalid models response: missing data array");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        foreach (var item in data)
        {
            var id = Js.StrOrNull((item as JsonObject)?["id"])?.Trim();
            if (!string.IsNullOrEmpty(id) && seen.Add(id))
                list.Add(id);
        }
        return list;
    }

    /// <summary>
    /// P-25: Sends an HTTP request with ResponseHeadersRead and retries on 429/5xx before streaming starts.
    /// </summary>
    internal static async Task<T> SendStreamWithRetries<T>(
        HttpClient http,
        Func<HttpRequestMessage> buildRequest,
        int maxRetries,
        Func<TimeSpan, CancellationToken, Task> delayFn,
        Func<HttpResponseMessage, CancellationToken, Task<T>> readResponse,
        CancellationToken ct)
    {
        var retries = Math.Max(0, maxRetries);
        delayFn ??= static (d, c) => Task.Delay(d, c);

        for (int attempt = 0; ; attempt++)
        {
            using var req = buildRequest();
            HttpResponseMessage resp;
            try
            {
                resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw new LlmException(0, "Request timed out");
            }
            catch (HttpRequestException ex)
            {
                var msg = ex.InnerException?.Message is { Length: > 0 } inner && inner != ex.Message
                    ? $"{ex.Message}: {inner}"
                    : ex.Message;
                throw new LlmException(0, $"Network error: {msg}");
            }

            using (resp)
            {
                var status = (int)resp.StatusCode;
                if (status is >= 200 and < 300)
                {
                    try
                    {
                        return await readResponse(resp, ct).ConfigureAwait(false);
                    }
                    catch (LlmException)
                    {
                        throw;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (OperationCanceledException)
                    {
                        throw new LlmException(0, "Stream timed out");
                    }
                    catch (Exception ex)
                    {
                        throw new LlmException(0, $"Stream read failed: {ex.Message}");
                    }
                }

                string errBody;
                try { errBody = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false); }
                catch { errBody = ""; }

                var retryable = status == 429 || (status >= 500 && status <= 599);
                if (retryable && attempt < retries)
                {
                    var wait = ComputeRetryDelay(resp, attempt);
                    if (wait > TimeSpan.Zero)
                        await delayFn(wait, ct).ConfigureAwait(false);
                    continue;
                }

                throw new LlmException(status, ExtractErrorMessage(status, errBody));
            }
        }
    }

    /// <summary>P-25: Incrementally parses Server-Sent Events into (eventName, data) tuples.</summary>
    /// <summary>Review #11/#12: per-line idle stall timeout and single-event size cap for SSE streams.</summary>
    internal static TimeSpan DefaultSseIdleTimeout = TimeSpan.FromSeconds(120);
    internal const int MaxSseEventChars = 4 * 1024 * 1024;

    internal static async IAsyncEnumerable<(string eventName, string data)> ReadSseEventsAsync(
        Stream stream,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,
        TimeSpan? idleTimeout = null,
        int maxEventChars = MaxSseEventChars)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        var idle = idleTimeout ?? DefaultSseIdleTimeout;
        string evName = "";
        var dataLines = new List<string>();
        int eventChars = 0;

        while (!ct.IsCancellationRequested)
        {
            string line;
            using (var lineCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                if (idle > TimeSpan.Zero && idle != Timeout.InfiniteTimeSpan) lineCts.CancelAfter(idle);
                try
                {
                    line = await reader.ReadLineAsync(lineCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new LlmException(0, $"Stream stalled: no data for {Math.Max(1, (int)Math.Round(idle.TotalSeconds))} s");
                }
            }
            if (line == null)
            {
                if (dataLines.Count > 0)
                    yield return (evName, string.Join("\n", dataLines));
                yield break;
            }
            if (line.Length == 0)
            {
                if (dataLines.Count > 0)
                {
                    var payload = string.Join("\n", dataLines);
                    var curEv = evName;
                    evName = "";
                    dataLines.Clear();
                    eventChars = 0;
                    yield return (curEv, payload);
                }
                else
                {
                    evName = "";
                }
                continue;
            }
            if (line[0] == ':') continue;
            var colon = line.IndexOf(':');
            var field = colon >= 0 ? line[..colon] : line;
            var val = colon >= 0 ? line[(colon + 1)..] : "";
            if (val.Length > 0 && val[0] == ' ') val = val[1..];
            if (field == "event") evName = val;
            else if (field == "data")
            {
                eventChars += val.Length + 1;
                if (eventChars > maxEventChars) throw new LlmException(0, $"SSE event exceeded {maxEventChars} character limit");
                dataLines.Add(val);
            }
        }
    }

    /// <summary>Extracts native tok/s from Ollama (eval_count/eval_duration ns) or LM Studio (timings.predicted_per_second).</summary>
    internal static double ExtractProviderTokensPerSec(JsonObject obj)
    {
        if (obj == null) return 0;
        if (obj["timings"] is JsonObject tm)
        {
            var pps = Js.NumOr(tm["predicted_per_second"], 0);
            if (pps > 0) return Math.Round(pps, 2);
            var pn = Js.NumOr(tm["predicted_n"], 0);
            var pm = Js.NumOr(tm["predicted_ms"], 0);
            if (pn > 0 && pm > 0) return Math.Round(pn / (pm / 1000.0), 2);
        }
        var evalCount = Js.NumOr(obj["eval_count"], 0);
        var evalDurNs = Js.NumOr(obj["eval_duration"], 0);
        if (evalCount > 0 && evalDurNs > 0)
            return Math.Round(evalCount / (evalDurNs / 1_000_000_000.0), 2);
        return 0;
    }

    internal static double ComputeTokensPerSec(long outputTokens, long ttftMs, long durationMs, double providerTokPerSec)
    {
        if (providerTokPerSec > 0) return Math.Round(providerTokPerSec, 2);
        if (outputTokens <= 0) return 0;
        var genMs = ttftMs > 0 && durationMs > ttftMs ? (durationMs - ttftMs) : durationMs;
        if (genMs < 20) genMs = Math.Max(1, durationMs);
        return Math.Round(outputTokens / (genMs / 1000.0), 2);
    }
}
