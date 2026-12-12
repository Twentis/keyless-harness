using System.Text.Json.Nodes;
using KeylessHarness.Core;

namespace KeylessHarness;

public partial class App
{
    /// <summary>
    /// P-5: what the agent currently receives as context, for the "context" meter in the window and the web UI.
    /// The numbers are the same the agent gets: the last 40 user/agent messages (at most 32000 characters) and
    /// the last 60 saved memory entries (at most 16000 characters).
    /// </summary>
    public JsonObject ContextSnapshot()
    {
        var messages = RecentChatMessages();
        var messageChars = messages.Sum(m => Js.Str(m["content"]).Length);
        var memory = S.Memory
            ? Js.Slice(RedactContext(string.Join("\n", VisibleMem().TakeLast(60).Select(MemLine))), -16000)
                .Split('\n').Where(l => l.Trim().Length > 0).ToList()
            : new List<string>();
        var memoryChars = memory.Sum(l => l.Length);
        var totalChars = messageChars + memoryChars;
        const int maxMessageChars = 32000;
        const int maxMemoryChars = 16000;
        const int maxChars = maxMessageChars + maxMemoryChars;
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
            ["approxTokens"] = (int)Math.Round(totalChars / 4.0),
            ["pct"] = Math.Min(100, (int)Math.Round(100.0 * totalChars / maxChars)),
            ["historyCount"] = history.Count,
        };
    }
}
