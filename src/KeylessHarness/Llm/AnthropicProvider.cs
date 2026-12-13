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
                InputTokens = (long)Js.NumOr(u["input_tokens"], 0),
                OutputTokens = (long)Js.NumOr(u["output_tokens"], 0),
                CachedInputTokens = (long)Js.NumOr(u["cache_read_input_tokens"], 0),
            };
        }

        return reply;
    }
}
