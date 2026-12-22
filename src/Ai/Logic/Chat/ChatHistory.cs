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
    /// The sources of text of strangers a stored chat already holds, told from its rows: app steps of the tools of <see cref="ForeignTools"/>, and a note the chat goes on from (its first message is an answer). For chats that were
    /// read into before the marks existed; a chat read into since is marked as it reads.
    /// </summary>
    public static IReadOnlyList<string> ForeignIn(IReadOnlyList<ChatMessage> rows, bool fromTheStart)
    {
        var found = rows.Where(r => r.Role == "tool" && r.ToolState is "ok" or "error" && McpRules.SplitAppTool(r.ToolName) is { } split && ForeignTools.Is(split.Prefix, split.Tool, new ToolFacts(Known: true)))
            .Select(r => ChatRules.Source(r.ToolName));
        if (fromTheStart && rows.Count > 0 && rows[0].Role == "assistant") found = found.Append(ChatRules.DailyNoteSource);
        return [.. rows.Where(r => r.OutsideSource is not null).Select(r => r.OutsideSource!).Concat(found).Distinct()];
    }

    /// <summary>
    /// An earlier tool step as the model gets it again: what came from outside (the answer of an app's tool, the hits of <c>find_tools</c>) goes through the frame anew, also a row stored before the frame or with an older one;
    /// the lines of this app's own tools stay as they are.
    /// </summary>
    private static string Step(ChatMessage row)
    {
        if (row.ToolName == ChatToolbox.FindToolName) return row.Text.StartsWith("<" + ChatRules.OutsideTag, StringComparison.Ordinal) ? ChatRules.Framed("find_tools", row.Text) : row.Text;
        var app = row.ToolName != MemoryRules.ToolName && row.ToolState is "ok" or "error" && McpRules.SplitAppTool(row.ToolName) is not null;
        return app ? ChatRules.Framed(ChatRules.Source(row.ToolName), row.Text) : row.Text;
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
                    var said = row.OutsideSource is { } from ? ChatRules.Framed(from, row.Text) : row.Text;          // a note the chat goes on from is content, not the model's own words
                    var steps = new List<ChatMessage>();
                    while (i + 1 < rows.Count && rows[i + 1].Role == "tool") steps.Add(rows[++i]);
                    if (steps.Count == 0) { if (said.Length > 0) list.Add(new AiMessage("assistant", said)); break; }
                    list.Add(new AiMessage("assistant", said, ToolCalls: [.. steps.Select(s => new AiToolCall(s.ToolCallId ?? "call_" + s.Id.ToString("N")[..12], safe(s.ToolName ?? "tool"), ChatRules.CapToolInput(s.ToolInput)))]));
                    foreach (var s in steps) list.Add(new AiMessage("tool", Step(s), ToolCallId: s.ToolCallId ?? "call_" + s.Id.ToString("N")[..12]));
                    break;
                }
                // a tool step with no answer before it cannot be told to a provider
            }
        }
        return list;
    }
}
