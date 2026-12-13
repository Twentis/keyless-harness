using System.Net.Http.Headers;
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

        return reply;
    }
}
