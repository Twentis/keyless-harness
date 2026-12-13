using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness.Llm;

/// <summary>
/// OpenAI-compatible Chat Completions provider (OpenAI, OpenRouter, Ollama, LM Studio, etc.).
/// </summary>
public sealed class OpenAiProvider : ILlmProvider, IDisposable
{
    public string Id => "openai";

    readonly LlmEndpoint _ep;
    readonly HttpClient _http;
    readonly string _baseUrl;
    readonly bool _useMaxCompletionTokens;
    volatile bool _reasoningEffortUnsupported;
    volatile bool _streamOptionsUnsupported;

    /// <summary>Test hook to observe/skip retry sleeps without real wall-clock waits.</summary>
    internal Func<TimeSpan, CancellationToken, Task> DelayOverride;

    public OpenAiProvider(LlmEndpoint ep)
    {
        _ep = ep ?? throw new ArgumentNullException(nameof(ep));
        _http = LlmProviders.MakeClient(ep);
        var raw = (ep.BaseUrl ?? "").Trim().TrimEnd('/');
        _baseUrl = raw.Length > 0 ? raw : LlmProviders.DefaultOpenAiBaseUrl;
        _useMaxCompletionTokens = Uri.TryCreate(_baseUrl, UriKind.Absolute, out var u)
            && string.Equals(u.Host, "api.openai.com", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose() => _http.Dispose();

    public async Task<LlmReply> Complete(LlmRequest req, CancellationToken ct)
    {
        if (req == null) throw new ArgumentNullException(nameof(req));
        var wantEffort = !string.IsNullOrWhiteSpace(req.Effort) && !_reasoningEffortUnsupported;
        var payload = BuildRequestBody(req, includeEffort: wantEffort);

        string body;
        int status;
        try
        {
            (status, body) = await SendPost($"{_baseUrl}/chat/completions", payload, ct).ConfigureAwait(false);
        }
        catch (LlmException ex) when (ex.Status == 400 && wantEffort)
        {
            // Some OpenAI-compatible servers reject reasoning_effort with HTTP 400: retry once without it and remember if that succeeds.
            var fallbackPayload = BuildRequestBody(req, includeEffort: false);
            (status, body) = await SendPost($"{_baseUrl}/chat/completions", fallbackPayload, ct).ConfigureAwait(false);
            _reasoningEffortUnsupported = true;
        }

        return ParseReply(body, status);
    }

    public async Task<LlmReply> CompleteStream(LlmRequest req, Action<LlmStreamDelta> onDelta, CancellationToken ct)
    {
        if (req == null) throw new ArgumentNullException(nameof(req));
        var sw = Stopwatch.StartNew();
        var wantEffort = !string.IsNullOrWhiteSpace(req.Effort) && !_reasoningEffortUnsupported;
        var wantStreamOpts = !_streamOptionsUnsupported;

        Task<LlmReply> RunAttempt(bool incEffort, bool incStreamOpts)
        {
            var payload = BuildRequestBody(req, includeEffort: incEffort);
            payload["stream"] = true;
            if (incStreamOpts) payload["stream_options"] = new JsonObject { ["include_usage"] = true };
            return LlmProviders.SendStreamWithRetries(
                _http,
                () =>
                {
                    var msg = new HttpRequestMessage(HttpMethod.Post, $"{_baseUrl}/chat/completions")
                    {
                        Content = LlmProviders.JsonBody(payload),
                    };
                    msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                    ApplyAuth(msg);
                    return msg;
                },
                _ep.MaxRetries,
                DelayOverride,
                async (resp, token) =>
                {
                    var ctHeader = resp.Content.Headers.ContentType?.MediaType ?? "";
                    if (ctHeader.Contains("json", StringComparison.OrdinalIgnoreCase) && !ctHeader.Contains("event-stream", StringComparison.OrdinalIgnoreCase))
                    {
                        var jsonBody = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                        var parsed = ParseReply(jsonBody, (int)resp.StatusCode);
                        parsed.Usage.DurationMs = Math.Max(1, sw.ElapsedMilliseconds);
                        if (parsed.Usage.TtftMs <= 0) parsed.Usage.TtftMs = parsed.Usage.DurationMs;
                        if (parsed.Usage.TokensPerSec <= 0)
                            parsed.Usage.TokensPerSec = LlmProviders.ComputeTokensPerSec(parsed.Usage.OutputTokens, parsed.Usage.TtftMs, parsed.Usage.DurationMs, 0);
                        if (!string.IsNullOrEmpty(parsed.Thinking)) onDelta?.Invoke(new LlmStreamDelta("thinking", parsed.Thinking));
                        if (!string.IsNullOrEmpty(parsed.Text)) onDelta?.Invoke(new LlmStreamDelta("text", parsed.Text));
                        return parsed;
                    }
                    await using var stream = await resp.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                    return await ParseSseStreamAsync(stream, sw, onDelta, token).ConfigureAwait(false);
                },
                ct);
        }

        try
        {
            return await RunAttempt(wantEffort, wantStreamOpts).ConfigureAwait(false);
        }
        catch (LlmException ex) when (ex.Status == 400 && (wantStreamOpts || wantEffort))
        {
            if (wantStreamOpts)
            {
                try
                {
                    var r = await RunAttempt(wantEffort, false).ConfigureAwait(false);
                    _streamOptionsUnsupported = true;
                    return r;
                }
                catch (LlmException ex2) when (ex2.Status == 400 && wantEffort)
                {
                    var r = await RunAttempt(false, false).ConfigureAwait(false);
                    _streamOptionsUnsupported = true;
                    _reasoningEffortUnsupported = true;
                    return r;
                }
            }
            var r2 = await RunAttempt(false, false).ConfigureAwait(false);
            _reasoningEffortUnsupported = true;
            return r2;
        }
    }

    internal static async Task<LlmReply> ParseSseStreamAsync(Stream stream, Stopwatch sw, Action<LlmStreamDelta> onDelta, CancellationToken ct)
    {
        var textSb = new StringBuilder();
        var thinkSb = new StringBuilder();
        var toolAcc = new SortedDictionary<int, (string id, string name, StringBuilder args, bool announced)>();
        var usage = new LlmUsage();
        string stopReason = "";
        long ttftMs = 0;
        double providerTokPerSec = 0;

        void MarkFirst()
        {
            if (ttftMs == 0) ttftMs = Math.Max(1, sw.ElapsedMilliseconds);
        }

        var sawDone = false;
        await foreach (var (_, data) in LlmProviders.ReadSseEventsAsync(stream, ct).ConfigureAwait(false))
        {
            var trimmed = data.Trim();
            if (trimmed.Length == 0) continue;
            if (trimmed == "[DONE]") { sawDone = true; break; }
            if (Js.Parse(trimmed) is not JsonObject chunk) continue;
            if (chunk["error"] is JsonObject errObj)
                throw new LlmException(500, Js.Str(errObj["message"], "OpenAI stream error"));

            var pTps = LlmProviders.ExtractProviderTokensPerSec(chunk);
            if (pTps > 0) providerTokPerSec = pTps;

            if (chunk["usage"] is JsonObject u)
            {
                var inp = (long)Js.NumOr(u["prompt_tokens"], 0);
                var outp = (long)Js.NumOr(u["completion_tokens"], 0);
                var cached = (long)Js.NumOr((u["prompt_tokens_details"] as JsonObject)?["cached_tokens"], 0);
                if (inp > 0) usage.InputTokens = inp;
                if (outp > 0) usage.OutputTokens = outp;
                if (cached > 0) usage.CachedInputTokens = cached;
            }
            var evalCount = (long)Js.NumOr(chunk["eval_count"], 0);
            if (evalCount > 0 && usage.OutputTokens == 0) usage.OutputTokens = evalCount;
            var promptEval = (long)Js.NumOr(chunk["prompt_eval_count"], 0);
            if (promptEval > 0 && usage.InputTokens == 0) usage.InputTokens = promptEval;

            if (chunk["choices"] is not JsonArray choices || choices.Count == 0) continue;
            if (choices[0] is not JsonObject first) continue;

            var fr = Js.StrOrNull(first["finish_reason"]);
            if (!string.IsNullOrEmpty(fr)) stopReason = fr;

            if (first["delta"] is not JsonObject delta) continue;

            var rDelta = Js.StrOrNull(delta["reasoning_content"]) ?? Js.StrOrNull(delta["reasoning"]);
            if (!string.IsNullOrEmpty(rDelta))
            {
                MarkFirst();
                thinkSb.Append(rDelta);
                onDelta?.Invoke(new LlmStreamDelta("thinking", rDelta));
            }

            var cDelta = Js.StrOrNull(delta["content"]);
            if (!string.IsNullOrEmpty(cDelta))
            {
                MarkFirst();
                textSb.Append(cDelta);
                onDelta?.Invoke(new LlmStreamDelta("text", cDelta));
            }

            if (delta["tool_calls"] is JsonArray dtcs)
            {
                foreach (var dtc in dtcs.OfType<JsonObject>())
                {
                    var idx = dtc["index"] is not null ? (int)Js.Num(dtc["index"]) : toolAcc.Count;
                    if (!toolAcc.TryGetValue(idx, out var cur))
                        cur = ("", "", new StringBuilder(), false);
                    var idPart = Js.StrOrNull(dtc["id"]);
                    if (!string.IsNullOrEmpty(idPart)) cur.id = idPart;
                    if (dtc["function"] is JsonObject fn)
                    {
                        var nPart = Js.StrOrNull(fn["name"]);
                        // Review #16: some OpenAI-compatible servers resend the full name in every delta
                        if (!string.IsNullOrEmpty(nPart) && nPart != cur.name) cur.name += nPart;
                        var aPart = Js.StrOrNull(fn["arguments"]);
                        if (!string.IsNullOrEmpty(aPart)) cur.args.Append(aPart);
                    }
                    if (!cur.announced && cur.name.Length > 0)
                    {
                        MarkFirst();
                        cur.announced = true;
                        onDelta?.Invoke(new LlmStreamDelta("tool_start", ToolName: cur.name));
                    }
                    toolAcc[idx] = cur;
                }
            }
        }

        // Review #14: a connection that drops before [DONE] or a finish_reason is not a complete reply
        if (!sawDone && string.IsNullOrEmpty(stopReason))
            throw new LlmException(0, "Stream ended early: the connection closed before the reply was complete (no [DONE] or finish_reason)");

        var durationMs = Math.Max(1, sw.ElapsedMilliseconds);
        usage.TtftMs = ttftMs;
        usage.DurationMs = durationMs;
        usage.TokensPerSec = LlmProviders.ComputeTokensPerSec(usage.OutputTokens, ttftMs, durationMs, providerTokPerSec);

        var reply = new LlmReply
        {
            Text = textSb.ToString(),
            Thinking = thinkSb.ToString(),
            StopReason = stopReason,
            Usage = usage,
        };

        var rawMsg = new JsonObject { ["role"] = "assistant" };
        if (reply.Text.Length > 0) rawMsg["content"] = reply.Text;
        else if (toolAcc.Count == 0) rawMsg["content"] = "";
        else rawMsg["content"] = null;

        if (toolAcc.Count > 0)
        {
            var rawTcs = new JsonArray();
            foreach (var kv in toolAcc)
            {
                var (rawId, name, argsSb, _) = kv.Value;
                var id = string.IsNullOrEmpty(rawId) ? $"call_{kv.Key}" : rawId;
                var rawArgs = argsSb.ToString();
                reply.ToolCalls.Add(LlmToolCall.FromRawArgs(id, name, rawArgs)); // review #17
                rawTcs.Add(new JsonObject
                {
                    ["id"] = id,
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = name, ["arguments"] = rawArgs.Length > 0 ? rawArgs : "{}" },
                });
            }
            rawMsg["tool_calls"] = rawTcs;
        }

        reply.Raw = rawMsg;
        return reply;
    }

    public async Task<List<string>> ListModels(CancellationToken ct)
    {
        var (status, body) = await LlmProviders.SendWithRetries(
            _http,
            () =>
            {
                var msg = new HttpRequestMessage(HttpMethod.Get, $"{_baseUrl}/models");
                ApplyAuth(msg);
                return msg;
            },
            _ep.MaxRetries,
            DelayOverride,
            ct).ConfigureAwait(false);
        return LlmProviders.ParseModelIds(body, status);
    }

    Task<(int status, string body)> SendPost(string url, JsonObject payload, CancellationToken ct) =>
        LlmProviders.SendWithRetries(
            _http,
            () =>
            {
                var msg = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = LlmProviders.JsonBody(payload),
                };
                ApplyAuth(msg);
                return msg;
            },
            _ep.MaxRetries,
            DelayOverride,
            ct);

    void ApplyAuth(HttpRequestMessage msg)
    {
        if (!string.IsNullOrEmpty(_ep.Key))
            msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _ep.Key);
    }

    internal JsonObject BuildRequestBody(LlmRequest req, bool includeEffort)
    {
        var messages = new JsonArray();
        if (!string.IsNullOrWhiteSpace(req.System))
            messages.Add(new JsonObject { ["role"] = "system", ["content"] = req.System });

        // Buffer images attached to tool results until the end of the tool-result run so we never
        // interleave a user message between consecutive role:"tool" replies to one assistant turn.
        var pendingToolImages = new List<LlmImage>();

        void FlushToolImages()
        {
            if (pendingToolImages.Count == 0) return;
            var parts = new JsonArray();
            foreach (var img in pendingToolImages)
                parts.Add(ImagePart(img));
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = parts });
            pendingToolImages.Clear();
        }

        foreach (var m in req.Messages ?? Enumerable.Empty<LlmMsg>())
        {
            var role = (m.Role ?? "user").Trim().ToLowerInvariant();
            if (role != "tool") FlushToolImages();

            switch (role)
            {
                case "assistant":
                    messages.Add(BuildAssistantMessage(m));
                    break;

                case "tool":
                    messages.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = m.ToolCallId ?? "",
                        ["content"] = m.Text ?? "",
                    });
                    if (m.Images is { Count: > 0 })
                        pendingToolImages.AddRange(m.Images);
                    break;

                default:
                    messages.Add(BuildUserMessage(m));
                    break;
            }
        }
        FlushToolImages();

        var body = new JsonObject
        {
            ["model"] = req.Model ?? "",
            ["messages"] = messages,
        };
        if (req.MaxOutputTokens > 0)
            body[_useMaxCompletionTokens ? "max_completion_tokens" : "max_tokens"] = req.MaxOutputTokens;
        if (includeEffort && !string.IsNullOrWhiteSpace(req.Effort))
            body["reasoning_effort"] = req.Effort.Trim().ToLowerInvariant();

        if (req.Tools is { Count: > 0 })
        {
            var tools = new JsonArray();
            foreach (var t in req.Tools)
            {
                tools.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = t.Name ?? "",
                        ["description"] = t.Description ?? "",
                        ["parameters"] = t.Schema?.DeepClone() ?? new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject(),
                        },
                    },
                });
            }
            body["tools"] = tools;
        }

        return body;
    }

    JsonObject BuildAssistantMessage(LlmMsg m)
    {
        if (m.Raw is JsonObject rawObj && string.Equals(m.RawProvider, Id, StringComparison.OrdinalIgnoreCase))
        {
            var cloned = (JsonObject)rawObj.DeepClone();
            // DeepSeek and some OpenAI-compatible servers return 400 if reasoning_content is echoed back.
            cloned.Remove("reasoning_content");
            return cloned;
        }

        var msg = new JsonObject { ["role"] = "assistant" };
        if (!string.IsNullOrEmpty(m.Text))
            msg["content"] = m.Text;
        else if (m.ToolCalls is not { Count: > 0 })
            msg["content"] = "";
        else
            msg["content"] = null;

        if (m.ToolCalls is { Count: > 0 })
        {
            var calls = new JsonArray();
            foreach (var tc in m.ToolCalls)
            {
                calls.Add(new JsonObject
                {
                    ["id"] = tc.Id ?? "",
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = tc.Name ?? "",
                        ["arguments"] = Js.Stringify(tc.Args ?? new JsonObject()),
                    },
                });
            }
            msg["tool_calls"] = calls;
        }
        return msg;
    }

    static JsonObject BuildUserMessage(LlmMsg m)
    {
        if (m.Images is not { Count: > 0 })
            return new JsonObject { ["role"] = "user", ["content"] = m.Text ?? "" };

        var parts = new JsonArray();
        if (!string.IsNullOrEmpty(m.Text))
            parts.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text });
        foreach (var img in m.Images)
            parts.Add(ImagePart(img));
        return new JsonObject { ["role"] = "user", ["content"] = parts };
    }

    static JsonObject ImagePart(LlmImage img)
    {
        var mime = string.IsNullOrWhiteSpace(img.MimeType) ? "image/png" : img.MimeType.Trim();
        return new JsonObject
        {
            ["type"] = "image_url",
            ["image_url"] = new JsonObject
            {
                ["url"] = $"data:{mime};base64,{img.Data ?? ""}",
            },
        };
    }

    internal static LlmReply ParseReply(string body, int status)
    {
        var json = Js.Parse(body) as JsonObject
            ?? throw new LlmException(status, "Invalid OpenAI response: expected JSON object");
        var choices = json["choices"] as JsonArray;
        var first = choices is { Count: > 0 } ? choices[0] as JsonObject : null;
        var message = first?["message"] as JsonObject
            ?? throw new LlmException(status, "Invalid OpenAI response: missing choices[0].message");

        var reply = new LlmReply
        {
            Raw = message.DeepClone(),
            StopReason = Js.Str(first!["finish_reason"]),
        };

        var content = message["content"];
        if (Js.IsString(content))
        {
            reply.Text = Js.Str(content);
        }
        else if (content is JsonArray parts)
        {
            var texts = new List<string>();
            foreach (var p in parts.OfType<JsonObject>())
            {
                var t = Js.StrOrNull(p["text"]);
                if (!string.IsNullOrEmpty(t)) texts.Add(t);
            }
            reply.Text = string.Join("\n", texts);
        }

        if (message["tool_calls"] is JsonArray tcs)
        {
            foreach (var tc in tcs.OfType<JsonObject>())
            {
                var fn = tc["function"] as JsonObject;
                var rawArgs = fn?["arguments"];
                JsonObject parsedArgs;
                if (rawArgs is JsonObject ao)
                    parsedArgs = (JsonObject)ao.DeepClone();
                else if (Js.IsString(rawArgs) && Js.Parse(Js.Str(rawArgs)) is JsonObject po)
                    parsedArgs = po;
                else
                    parsedArgs = new JsonObject();

                reply.ToolCalls.Add(new LlmToolCall
                {
                    Id = Js.Str(tc["id"]),
                    Name = Js.Str(fn?["name"]),
                    Args = parsedArgs,
                });
            }
        }

        if (json["usage"] is JsonObject u)
        {
            reply.Usage = new LlmUsage
            {
                InputTokens = (long)Js.NumOr(u["prompt_tokens"], 0),
                OutputTokens = (long)Js.NumOr(u["completion_tokens"], 0),
                CachedInputTokens = (long)Js.NumOr((u["prompt_tokens_details"] as JsonObject)?["cached_tokens"], 0),
            };
        }
        var pTps = LlmProviders.ExtractProviderTokensPerSec(json);
        if (pTps > 0) reply.Usage.TokensPerSec = pTps;
        var rMsg = Js.StrOrNull(message["reasoning_content"]) ?? Js.StrOrNull(message["reasoning"]);
        if (!string.IsNullOrEmpty(rMsg)) reply.Thinking = rMsg;

        return reply;
    }
}
