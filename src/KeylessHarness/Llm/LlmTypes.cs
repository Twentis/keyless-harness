using System.Text.Json.Nodes;

namespace KeylessHarness.Llm;

// P-14: the provider-neutral conversation of a hosted agent (docs/hosted-agents.md). The providers turn it into
// their own JSON and back; the agent loop in App.Hosted.cs only sees these types.

/// <summary>A tool the model may call: the same name, description and JSON schema the MCP agents see.</summary>
public sealed record LlmTool(string Name, string Description, JsonObject Schema);

public sealed class LlmToolCall
{
    public string Id = "";
    public string Name = "";
    public JsonObject Args = new();
    /// <summary>Review #17: set when the model sent arguments that are not a JSON object; the tool is not run.</summary>
    public string ArgsError;

    /// <summary>Parses streamed tool arguments: empty -> {}, an object -> it, anything else -> ArgsError.</summary>
    public static LlmToolCall FromRawArgs(string id, string name, string rawArgs)
    {
        var tc = new LlmToolCall { Id = id ?? "", Name = name ?? "" };
        var raw = (rawArgs ?? "").Trim();
        if (raw.Length == 0) return tc;
        if (KeylessHarness.Core.Js.Parse(raw) is JsonObject o) { tc.Args = o; return tc; }
        var shown = raw.Length > 300 ? raw[..300] + "..." : raw;
        tc.ArgsError = $"Tool \"{tc.Name}\" was not run: its arguments are not a valid JSON object (the reply may have been cut off). Call it again with complete JSON arguments. Received: {shown}";
        return tc;
    }
}

public sealed class LlmImage
{
    public string Data = "";          // base64, no data: prefix
    public string MimeType = "image/png";
}

/// <summary>One message of the conversation.</summary>
public sealed class LlmMsg
{
    public string Role = "user";                 // user | assistant | tool
    public string Text = "";
    public List<LlmToolCall> ToolCalls = new();  // assistant: the calls it made
    public string ToolCallId;                    // tool: the call this answers
    public bool IsError;                         // tool: the call failed
    public List<LlmImage> Images = new();        // user or tool
    /// <summary>Assistant: the provider's own message as received. The same provider replays it as is (this keeps
    /// Anthropic thinking blocks and their signatures); another provider, or a null Raw, rebuilds it from the fields.</summary>
    public JsonNode Raw;
    public string RawProvider;                   // "openai" | "anthropic": who produced Raw
}

public sealed class LlmUsage
{
    public long InputTokens, OutputTokens, CachedInputTokens;
    /// <summary>P-25: time from request start to first streamed token/delta (ms), 0 when unavailable.</summary>
    public long TtftMs;
    /// <summary>P-25: total completion wall-clock duration (ms).</summary>
    public long DurationMs;
    /// <summary>P-25: output generation speed (tokens/sec), from provider timings or measured stream rate.</summary>
    public double TokensPerSec;
}

/// <summary>P-25: incremental event pushed during SSE streaming ("thinking" | "text" | "tool_start").</summary>
public sealed record LlmStreamDelta(string Kind, string Text = "", string ToolName = "");

public sealed class LlmRequest
{
    public string Model = "";
    public string System = "";
    public List<LlmMsg> Messages = new();
    public List<LlmTool> Tools = new();
    public string Effort;                        // null | low | medium | high
    public int MaxOutputTokens = 4096;
}

public sealed class LlmReply
{
    public string Text = "";
    public string Thinking = "";
    public List<LlmToolCall> ToolCalls = new();
    public JsonNode Raw;
    public LlmUsage Usage = new();
    public string StopReason = "";               // as the provider says it: stop, tool_calls, length, end_turn, tool_use, max_tokens

    /// <summary>The assistant message to add to the conversation.</summary>
    public LlmMsg ToMessage(string provider) => new() { Role = "assistant", Text = Text, ToolCalls = ToolCalls, Raw = Raw, RawProvider = provider };
}

/// <summary>An error of the model's server. Status 0: no answer at all (network, timeout).</summary>
public sealed class LlmException : Exception
{
    public readonly int Status;
    public LlmException(int status, string message) : base(message) { Status = status; }
    public bool Auth => Status is 401 or 403;
}

/// <summary>Where a provider connects, built from the agent's settings with the key already decrypted.</summary>
public sealed class LlmEndpoint
{
    public string BaseUrl = "";
    public string Key;                           // null: no key (local servers)
    public HttpMessageHandler Handler;           // null: a plain handler; the app passes the proxy-aware one
    public TimeSpan Timeout = TimeSpan.FromSeconds(300);
    public int MaxRetries = 3;                   // on 429 and 5xx, honouring Retry-After
}

public interface ILlmProvider
{
    /// <summary>"openai" or "anthropic".</summary>
    string Id { get; }
    Task<LlmReply> Complete(LlmRequest req, CancellationToken ct);
    /// <summary>P-25: streaming completion pushing incremental deltas as tokens arrive. Defaults to non-streaming Complete.</summary>
    Task<LlmReply> CompleteStream(LlmRequest req, Action<LlmStreamDelta> onDelta, CancellationToken ct) => Complete(req, ct);
    /// <summary>Model ids the server offers (for the settings test button).</summary>
    Task<List<string>> ListModels(CancellationToken ct);
}
