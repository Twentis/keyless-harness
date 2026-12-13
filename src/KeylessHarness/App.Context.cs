using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    /// <summary>
    /// P-27: Honest token heuristic distinguishing ASCII (~4 chars/token) from Cyrillic &amp; non-ASCII (~2 chars/token).
    /// Matches totalChars/4 exactly on pure ASCII while avoiding 2x undercounting on Russian / CJK text.
    /// </summary>
    public static int EstimateTokens(string text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int ascii = 0, nonAscii = 0;
        foreach (var ch in text)
        {
            if (ch <= 0x7F) ascii++;
            else nonAscii++;
        }
        return (int)Math.Round(ascii / 4.0 + nonAscii / 2.0);
    }

    int EstimateToolsSchemaTokens(out int toolCount)
    {
        var list = VisibleMcpTools().ToList();
        toolCount = list.Count;
        int total = 0;
        foreach (var t in list)
        {
            total += EstimateTokens(t.Name) + EstimateTokens(t.Description);
            if (t.InputSchema != null) total += EstimateTokens(Js.Stringify(t.InputSchema));
            total += 8; // JSON wrapper overhead per tool definition
        }
        return total;
    }

    /// <summary>
    /// P-5 &amp; P-27: what the agent currently receives as context, for the "context" meter in the window and the web UI.
    /// Keeps exact P-5 chat/memory char limits (40 msgs / 32000 chars, 60 memory / 16000 chars) and adds honest
    /// ASCII/Cyrillic token estimation plus the real overhead of AGENT_PROMPT, instructions and tools/list schemas.
    /// </summary>
    public JsonObject ContextSnapshot()
    {
        var messages = RecentChatMessages();
        var messageChars = messages.Sum(m => Js.Str(m["content"]).Length);
        var messagesTokens = messages.Sum(m => EstimateTokens(Js.Str(m["content"])));
        var memory = S.Memory
            ? Js.Slice(RedactContext(string.Join("\n", VisibleMem().TakeLast(60).Select(MemLine))), -16000)
                .Split('\n').Where(l => l.Trim().Length > 0).ToList()
            : new List<string>();
        var memoryChars = memory.Sum(l => l.Length);
        var memoryTokens = memory.Sum(EstimateTokens);
        var totalChars = messageChars + memoryChars;
        const int maxMessageChars = 32000;
        const int maxMemoryChars = 16000;
        const int maxChars = maxMessageChars + maxMemoryChars;

        var approxTokens = messagesTokens + memoryTokens;
        var promptTokens = EstimateTokens(Instructions());
        var toolsTokens = EstimateToolsSchemaTokens(out var toolsCount);
        var overheadTokens = promptTokens + toolsTokens;

        return new JsonObject
        {
            ["messages"] = messages.Count,
            ["maxMessages"] = 40,
            ["messageChars"] = messageChars,
            ["maxMessageChars"] = maxMessageChars,
            ["memoryEntries"] = memory.Count,
            ["maxMemoryEntries"] = 60,
            ["memoryChars"] = memoryChars,
            ["maxMemoryChars"] = maxMemoryChars,
            ["memoryEnabled"] = S.Memory,
            ["totalChars"] = totalChars,
            ["maxChars"] = maxChars,
            ["approxTokens"] = approxTokens,
            ["overheadTokens"] = overheadTokens,
            ["totalTokens"] = approxTokens + overheadTokens,
            ["breakdown"] = new JsonObject
            {
                ["messagesTokens"] = messagesTokens,
                ["memoryTokens"] = memoryTokens,
                ["promptTokens"] = promptTokens,
                ["toolsTokens"] = toolsTokens,
                ["toolsCount"] = toolsCount,
            },
            ["pct"] = Math.Min(100, (int)Math.Round(100.0 * totalChars / maxChars)),
            ["historyCount"] = history.Count,
        };
    }
}
