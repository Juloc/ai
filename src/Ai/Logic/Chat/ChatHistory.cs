using Ai.Integrations;

namespace Ai;

/// <summary>Pure: what the model is sent of a stored chat (no database, no provider).</summary>
public static class ChatHistory
{
    /// <summary>
    /// The newest rows that fit (<see cref="ChatRules.MaxHistoryMessages"/> rows and <see cref="ChatRules.MaxHistoryChars"/> characters), cut so that the first one is a question of the person (an answer or a tool step with
    /// nothing before it would be a message no provider takes). The last row, the new question, is always kept.
    /// </summary>
    public static IReadOnlyList<ChatMessage> Trim(IReadOnlyList<ChatMessage> rows, int maxChars = ChatRules.MaxHistoryChars, int maxMessages = ChatRules.MaxHistoryMessages)
    {
        var from = rows.Count; var chars = 0;
        while (from > 0)
        {
            var next = rows[from - 1];
            var size = next.Text.Length + (next.ToolInput?.Length ?? 0);
            if (rows.Count - from >= 1 && (chars + size > maxChars || rows.Count - from + 1 > maxMessages)) break;
            chars += size; from--;
        }
        while (from < rows.Count - 1 && rows[from].Role != "user") from++;
        return [.. rows.Skip(from)];
    }

    /// <summary>
    /// The messages for the provider: a question of the person is a user message; an answer followed by tool steps is ONE assistant message with its tool calls and then one tool message per step (the shape the APIs need);
    /// an answer without a step is plain; an answer with no text and no step is left out. Names are taken through <paramref name="safe"/> (the provider's form of a tool name).
    /// </summary>
    public static List<AiMessage> ToMessages(IReadOnlyList<ChatMessage> rows, Func<string, string> safe)
    {
        var list = new List<AiMessage>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            switch (row.Role)
            {
                case "user": list.Add(new AiMessage("user", row.Text)); break;
                case "assistant":
                {
                    var steps = new List<ChatMessage>();
                    while (i + 1 < rows.Count && rows[i + 1].Role == "tool") steps.Add(rows[++i]);
                    if (steps.Count == 0) { if (row.Text.Length > 0) list.Add(new AiMessage("assistant", row.Text)); break; }
                    list.Add(new AiMessage("assistant", row.Text, ToolCalls: [.. steps.Select(s => new AiToolCall(s.ToolCallId ?? "call_" + s.Id.ToString("N")[..12], safe(s.ToolName ?? "tool"), ChatRules.CapToolInput(s.ToolInput)))]));
                    foreach (var s in steps) list.Add(new AiMessage("tool", s.Text, ToolCallId: s.ToolCallId ?? "call_" + s.Id.ToString("N")[..12]));
                    break;
                }
                // a tool step with no answer before it cannot be told to a provider
            }
        }
        return list;
    }
}
