using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness.Llm;

/// <summary>
/// Anthropic Messages API provider (/v1/messages, /v1/models).
/// Handles strict user/assistant alternation, tool_result blocks (with images), thinking budgets,
/// and verbatim Raw replay of assistant turns so thinking signatures are preserved.
/// </summary>
public sealed class AnthropicProvider : ILlmProvider, IDisposable
{
    public string Id => "anthropic";
    public const string AnthropicVersion = "2023-06-01";

    readonly LlmEndpoint _ep;
    readonly HttpClient _http;
    readonly string _v1Base;

    /// <summary>Test hook to observe/skip retry sleeps without real wall-clock waits.</summary>
    internal Func<TimeSpan, CancellationToken, Task> DelayOverride;

    public AnthropicProvider(LlmEndpoint ep)
    {
        _ep = ep ?? throw new ArgumentNullException(nameof(ep));
        _http = LlmProviders.MakeClient(ep);
        var raw = (ep.BaseUrl ?? "").Trim().TrimEnd('/');
        if (raw.Length == 0) raw = LlmProviders.DefaultAnthropicBaseUrl;
        _v1Base = raw.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? raw : raw + "/v1";
    }

    public void Dispose() => _http.Dispose();

    public async Task<LlmReply> Complete(LlmRequest req, CancellationToken ct)
    {
        if (req == null) throw new ArgumentNullException(nameof(req));
        var payload = BuildRequestBody(req);
        var (status, body) = await LlmProviders.SendWithRetries(
            _http,
            () =>
            {
                var msg = new HttpRequestMessage(HttpMethod.Post, $"{_v1Base}/messages")
                {
                    Content = LlmProviders.JsonBody(payload),
                };
                ApplyHeaders(msg);
                return msg;
            },
            _ep.MaxRetries,
            DelayOverride,
            ct).ConfigureAwait(false);
        return ParseReply(body, status);
    }

    public async Task<LlmReply> CompleteStream(LlmRequest req, Action<LlmStreamDelta> onDelta, CancellationToken ct)
    {
        if (req == null) throw new ArgumentNullException(nameof(req));
        var sw = Stopwatch.StartNew();
        var payload = BuildRequestBody(req);
        payload["stream"] = true;

        return await LlmProviders.SendStreamWithRetries(
            _http,
            () =>
            {
                var msg = new HttpRequestMessage(HttpMethod.Post, $"{_v1Base}/messages")
                {
                    Content = LlmProviders.JsonBody(payload),
                };
                msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
                ApplyHeaders(msg);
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
            ct).ConfigureAwait(false);
    }

    sealed class AnthropicBlockAcc
    {
        public string Type = "";
        public string Id = "";
        public string Name = "";
        public readonly StringBuilder Text = new();
        public readonly StringBuilder Signature = new();
        public readonly StringBuilder InputJson = new();
    }

    internal static async Task<LlmReply> ParseSseStreamAsync(Stream stream, Stopwatch sw, Action<LlmStreamDelta> onDelta, CancellationToken ct)
    {
        var blocks = new SortedDictionary<int, AnthropicBlockAcc>();
        var usage = new LlmUsage();
        string stopReason = "";
        long ttftMs = 0;

        void MarkFirst()
        {
            if (ttftMs == 0) ttftMs = Math.Max(1, sw.ElapsedMilliseconds);
        }

        var sawStop = false;
        await foreach (var (evName, data) in LlmProviders.ReadSseEventsAsync(stream, ct).ConfigureAwait(false))
        {
            var trimmed = data.Trim();
            if (trimmed.Length == 0 || trimmed == "[DONE]") continue;
            if (Js.Parse(trimmed) is not JsonObject ev) continue;
            var type = Js.Str(ev["type"], evName);
            if (type == "message_stop") sawStop = true;

            switch (type)
            {
                case "message_start":
                    if (ev["message"] is JsonObject mStart && mStart["usage"] is JsonObject mu)
                    {
                        // Review #15: Anthropic input_tokens excludes cache reads/writes; keep InputTokens = the whole prompt
                        var cached = (long)Js.NumOr(mu["cache_read_input_tokens"], 0);
                        var inp = (long)Js.NumOr(mu["input_tokens"], 0) + cached + (long)Js.NumOr(mu["cache_creation_input_tokens"], 0);
                        var outp = (long)Js.NumOr(mu["output_tokens"], 0);
                        if (inp > 0) usage.InputTokens = inp;
                        if (cached > 0) usage.CachedInputTokens = cached;
                        if (outp > 0) usage.OutputTokens = outp;
                    }
                    break;

                case "content_block_start":
                    {
                        var idx = ev["index"] is not null ? (int)Js.Num(ev["index"]) : blocks.Count;
                        var cb = ev["content_block"] as JsonObject;
                        var b = new AnthropicBlockAcc
                        {
                            Type = Js.Str(cb?["type"]),
                            Id = Js.Str(cb?["id"]),
                            Name = Js.Str(cb?["name"]),
                        };
                        var initText = Js.StrOrNull(cb?["text"]);
                        if (!string.IsNullOrEmpty(initText)) b.Text.Append(initText);
                        var initThink = Js.StrOrNull(cb?["thinking"]);
                        if (!string.IsNullOrEmpty(initThink)) b.Text.Append(initThink);
                        var initSig = Js.StrOrNull(cb?["signature"]);
                        if (!string.IsNullOrEmpty(initSig)) b.Signature.Append(initSig);
                        blocks[idx] = b;
                        if (b.Type == "tool_use" && b.Name.Length > 0)
                        {
                            MarkFirst();
                            onDelta?.Invoke(new LlmStreamDelta("tool_start", ToolName: b.Name));
                        }
                        break;
                    }

                case "content_block_delta":
                    {
                        var idx = ev["index"] is not null ? (int)Js.Num(ev["index"]) : 0;
                        if (!blocks.TryGetValue(idx, out var b)) blocks[idx] = b = new AnthropicBlockAcc();
                        var delta = ev["delta"] as JsonObject;
                        var dType = Js.Str(delta?["type"]);
                        if (dType == "text_delta")
                        {
                            var t = Js.StrOrNull(delta?["text"]);
                            if (!string.IsNullOrEmpty(t))
                            {
                                MarkFirst();
                                b.Type = string.IsNullOrEmpty(b.Type) ? "text" : b.Type;
                                b.Text.Append(t);
                                onDelta?.Invoke(new LlmStreamDelta("text", t));
                            }
                        }
                        else if (dType == "thinking_delta")
                        {
                            var th = Js.StrOrNull(delta?["thinking"]);
                            if (!string.IsNullOrEmpty(th))
                            {
                                MarkFirst();
                                b.Type = string.IsNullOrEmpty(b.Type) ? "thinking" : b.Type;
                                b.Text.Append(th);
                                onDelta?.Invoke(new LlmStreamDelta("thinking", th));
                            }
                        }
                        else if (dType == "signature_delta")
                        {
                            var sig = Js.StrOrNull(delta?["signature"]);
                            if (!string.IsNullOrEmpty(sig)) b.Signature.Append(sig);
                        }
                        else if (dType == "input_json_delta")
                        {
                            var pj = Js.StrOrNull(delta?["partial_json"]);
                            if (!string.IsNullOrEmpty(pj)) b.InputJson.Append(pj);
                        }
                        break;
                    }

                case "message_delta":
                    {
                        if (ev["delta"] is JsonObject md)
                        {
                            var sr = Js.StrOrNull(md["stop_reason"]);
                            if (!string.IsNullOrEmpty(sr)) stopReason = sr;
                        }
                        if (ev["usage"] is JsonObject mdu)
                        {
                            var outp = (long)Js.NumOr(mdu["output_tokens"], 0);
                            if (outp > 0) usage.OutputTokens = outp;
                        }
                        break;
                    }

                case "error":
                    {
                        var errObj = ev["error"] as JsonObject;
                        var msg = Js.Str(errObj?["message"], "Anthropic stream error");
                        throw new LlmException(500, msg);
                    }
            }
        }

        // Review #14: a connection that drops before message_stop / a stop_reason is not a complete reply
        if (!sawStop && string.IsNullOrEmpty(stopReason))
            throw new LlmException(0, "Stream ended early: the connection closed before the reply was complete (no message_stop or stop_reason)");

        var durationMs = Math.Max(1, sw.ElapsedMilliseconds);
        usage.TtftMs = ttftMs;
        usage.DurationMs = durationMs;
        usage.TokensPerSec = LlmProviders.ComputeTokensPerSec(usage.OutputTokens, ttftMs, durationMs, 0);

        var reply = new LlmReply { StopReason = stopReason, Usage = usage };
        var rawContent = new JsonArray();
        var texts = new List<string>();
        var thinks = new List<string>();

        foreach (var kv in blocks)
        {
            var b = kv.Value;
            if (b.Type == "thinking")
            {
                var th = b.Text.ToString();
                if (th.Length > 0) thinks.Add(th);
                var obj = new JsonObject { ["type"] = "thinking", ["thinking"] = th };
                if (b.Signature.Length > 0) obj["signature"] = b.Signature.ToString();
                rawContent.Add(obj);
            }
            else if (b.Type == "text")
            {
                var t = b.Text.ToString();
                if (t.Length > 0) texts.Add(t);
                rawContent.Add(new JsonObject { ["type"] = "text", ["text"] = t });
            }
            else if (b.Type == "tool_use")
            {
                var call = LlmToolCall.FromRawArgs(b.Id, b.Name, b.InputJson.ToString()); // review #17
                var parsedInput = call.Args;
                reply.ToolCalls.Add(call);
                rawContent.Add(new JsonObject
                {
                    ["type"] = "tool_use",
                    ["id"] = b.Id,
                    ["name"] = b.Name,
                    ["input"] = parsedInput.DeepClone(),
                });
            }
        }

        reply.Text = string.Join("\n", texts);
        reply.Thinking = string.Join("\n", thinks);
        reply.Raw = rawContent;
        return reply;
    }

    public async Task<List<string>> ListModels(CancellationToken ct)
    {
        var (status, body) = await LlmProviders.SendWithRetries(
            _http,
            () =>
            {
                var msg = new HttpRequestMessage(HttpMethod.Get, $"{_v1Base}/models");
                ApplyHeaders(msg);
                return msg;
            },
            _ep.MaxRetries,
            DelayOverride,
            ct).ConfigureAwait(false);
        return LlmProviders.ParseModelIds(body, status);
    }

    void ApplyHeaders(HttpRequestMessage msg)
    {
        msg.Headers.TryAddWithoutValidation("anthropic-version", AnthropicVersion);
        if (!string.IsNullOrEmpty(_ep.Key))
            msg.Headers.TryAddWithoutValidation("x-api-key", _ep.Key);
    }

    internal static int EffortBudget(string effort) => (effort ?? "").Trim().ToLowerInvariant() switch
    {
        "low" => 2048,
        "medium" => 8192,
        "high" => 24576,
        _ => 0,
    };

    internal JsonObject BuildRequestBody(LlmRequest req)
    {
        var merged = new List<(string role, List<JsonNode> blocks)>();

        void Add(string role, List<JsonNode> blocks)
        {
            if (blocks.Count == 0) return;
            if (merged.Count > 0 && merged[^1].role == role)
                merged[^1].blocks.AddRange(blocks);
            else
                merged.Add((role, blocks));
        }

        foreach (var m in req.Messages ?? Enumerable.Empty<LlmMsg>())
        {
            var role = (m.Role ?? "user").Trim().ToLowerInvariant();
            switch (role)
            {
                case "assistant":
                    Add("assistant", BuildAssistantBlocks(m));
                    break;

                case "tool":
                    Add("user", new List<JsonNode> { BuildToolResultBlock(m) });
                    break;

                default:
                    Add("user", BuildUserBlocks(m));
                    break;
            }
        }

        var messages = new JsonArray();
        foreach (var (role, blocks) in merged)
        {
            var content = new JsonArray();
            foreach (var b in blocks) content.Add(b);
            messages.Add(new JsonObject { ["role"] = role, ["content"] = content });
        }

        var maxOut = req.MaxOutputTokens > 0 ? req.MaxOutputTokens : 4096;
        var budget = EffortBudget(req.Effort);

        var body = new JsonObject
        {
            ["model"] = req.Model ?? "",
            ["max_tokens"] = budget > 0 ? (maxOut > budget ? maxOut : budget + maxOut) : maxOut,
            ["messages"] = messages,
        };

        if (budget > 0)
        {
            body["thinking"] = new JsonObject
            {
                ["type"] = "enabled",
                ["budget_tokens"] = budget,
            };
        }

        if (!string.IsNullOrWhiteSpace(req.System))
            body["system"] = req.System;

        if (req.Tools is { Count: > 0 })
        {
            var tools = new JsonArray();
            foreach (var t in req.Tools)
            {
                tools.Add(new JsonObject
                {
                    ["name"] = t.Name ?? "",
                    ["description"] = t.Description ?? "",
                    ["input_schema"] = t.Schema?.DeepClone() ?? new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = new JsonObject(),
                    },
                });
            }
            body["tools"] = tools;
        }

        return body;
    }

    List<JsonNode> BuildAssistantBlocks(LlmMsg m)
    {
        if (m.Raw != null && string.Equals(m.RawProvider, Id, StringComparison.OrdinalIgnoreCase))
        {
            var rawBlocks = m.Raw as JsonArray ?? (m.Raw as JsonObject)?["content"] as JsonArray;
            if (rawBlocks is { Count: > 0 })
            {
                var list = new List<JsonNode>(rawBlocks.Count);
                foreach (var item in rawBlocks)
                    if (item != null) list.Add(item.DeepClone());
                if (list.Count > 0) return list;
            }
        }

        var blocks = new List<JsonNode>();
        if (!string.IsNullOrEmpty(m.Text))
            blocks.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text });
        foreach (var tc in m.ToolCalls ?? Enumerable.Empty<LlmToolCall>())
        {
            blocks.Add(new JsonObject
            {
                ["type"] = "tool_use",
                ["id"] = tc.Id ?? "",
                ["name"] = tc.Name ?? "",
                ["input"] = tc.Args?.DeepClone() ?? new JsonObject(),
            });
        }
        return blocks;
    }

    static JsonObject BuildToolResultBlock(LlmMsg m)
    {
        var block = new JsonObject
        {
            ["type"] = "tool_result",
            ["tool_use_id"] = m.ToolCallId ?? "",
        };
        if (m.IsError)
            block["is_error"] = true;

        if (m.Images is { Count: > 0 })
        {
            var parts = new JsonArray();
            if (!string.IsNullOrEmpty(m.Text))
                parts.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text });
            foreach (var img in m.Images)
                parts.Add(ImageBlock(img));
            block["content"] = parts;
        }
        else
        {
            block["content"] = m.Text ?? "";
        }
        return block;
    }

    static List<JsonNode> BuildUserBlocks(LlmMsg m)
    {
        var blocks = new List<JsonNode>();
        if (!string.IsNullOrEmpty(m.Text))
            blocks.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text });
        foreach (var img in m.Images ?? Enumerable.Empty<LlmImage>())
            blocks.Add(ImageBlock(img));
        if (blocks.Count == 0)
            blocks.Add(new JsonObject { ["type"] = "text", ["text"] = " " });
        return blocks;
    }

    static JsonObject ImageBlock(LlmImage img) => new()
    {
        ["type"] = "image",
        ["source"] = new JsonObject
        {
            ["type"] = "base64",
            ["media_type"] = string.IsNullOrWhiteSpace(img.MimeType) ? "image/png" : img.MimeType.Trim(),
            ["data"] = img.Data ?? "",
        },
    };

    internal static LlmReply ParseReply(string body, int status)
    {
        var json = Js.Parse(body) as JsonObject
            ?? throw new LlmException(status, "Invalid Anthropic response: expected JSON object");
        var content = json["content"] as JsonArray
            ?? throw new LlmException(status, "Invalid Anthropic response: missing content array");

        var reply = new LlmReply
        {
            Raw = content.DeepClone(),
            StopReason = Js.Str(json["stop_reason"]),
        };

        var texts = new List<string>();
        foreach (var block in content.OfType<JsonObject>())
        {
            var kind = Js.Str(block["type"]);
            if (kind == "text")
            {
                var t = Js.StrOrNull(block["text"]);
                if (!string.IsNullOrEmpty(t)) texts.Add(t);
            }
            else if (kind == "tool_use")
            {
                reply.ToolCalls.Add(new LlmToolCall
                {
                    Id = Js.Str(block["id"]),
                    Name = Js.Str(block["name"]),
                    Args = block["input"] is JsonObject inp ? (JsonObject)inp.DeepClone() : new JsonObject(),
                });
            }
        }
        reply.Text = string.Join("\n", texts);

        if (json["usage"] is JsonObject u)
        {
            reply.Usage = new LlmUsage
            {
                InputTokens = (long)Js.NumOr(u["input_tokens"], 0) + (long)Js.NumOr(u["cache_read_input_tokens"], 0) + (long)Js.NumOr(u["cache_creation_input_tokens"], 0), // review #15
                OutputTokens = (long)Js.NumOr(u["output_tokens"], 0),
                CachedInputTokens = (long)Js.NumOr(u["cache_read_input_tokens"], 0),
            };
        }

        return reply;
    }
}
