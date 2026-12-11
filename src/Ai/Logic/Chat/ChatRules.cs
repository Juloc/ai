using System.Text;

namespace Ai;

/// <summary>Pure rules of the chat (docs/CHAT.md): titles, caps, limits. No database.</summary>
public static class ChatRules
{
    public const int MaxTitle = 80, TitleChars = 60;
    /// <summary>What a person may type in one message (characters).</summary>
    public const int MaxMessageChars = 16_000;
    /// <summary>A tool result is stored and handed to the model at most this big (bytes of UTF-8).</summary>
    public const int MaxToolResultBytes = 8 * 1024;
    /// <summary>The arguments of a tool call are kept at most this big; a longer one is replaced by an empty object (it would not be valid JSON cut in the middle).</summary>
    public const int MaxToolInputBytes = 4 * 1024;
    /// <summary>The rounds of "model answers, tools run" inside one turn.</summary>
    public const int MaxToolRounds = 8;
    public const int MaxAnswerTokens = 4096;
    /// <summary>How much of the history is sent: the newest part that fits (characters of text), never more than <see cref="MaxHistoryMessages"/> messages.</summary>
    public const int MaxHistoryChars = 120_000, MaxHistoryMessages = 80;
    public const int ListSize = 40;
    public const string AppName = "Chat";
    /// <summary>The id of the entry "Chat" in ai_apps (made by migration 014); the chat books its usage under it.</summary>
    public static readonly Guid AppId = new("00000000-0000-7000-8000-00000000c4a7");

    public static readonly string[] ErrorCodes = ["provider_error", "provider_unavailable", "provider_not_ready", "plan_limit", "budget_exceeded", "timeout", "no_model", "unknown_model", "stream.failed", "too_many_rounds", "ai_disabled", "turn_running", "bad_request"];

    /// <summary>The title of a chat from its first message: blanks collapsed, the first 60 characters (never half a surrogate pair). Empty for an empty text.</summary>
    public static string TitleFrom(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var one = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (one.Length <= TitleChars) return one;
        var cut = one[..TitleChars];
        if (char.IsHighSurrogate(cut[^1])) cut = cut[..^1];
        return cut;
    }

    /// <summary>A tool result as it is stored and passed on: at most <see cref="MaxToolResultBytes"/> bytes of UTF-8, cut at a character, with a mark where it was cut.</summary>
    public static string CapToolResult(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (Encoding.UTF8.GetByteCount(text) <= MaxToolResultBytes) return text;
        const string mark = "\n[cut: the result was longer than 8 KB]";
        var room = MaxToolResultBytes - Encoding.UTF8.GetByteCount(mark);
        var end = 0; var bytes = 0;
        while (end < text.Length)
        {
            var step = char.IsHighSurrogate(text[end]) && end + 1 < text.Length ? 2 : 1;
            var n = Encoding.UTF8.GetByteCount(text.AsSpan(end, step));
            if (bytes + n > room) break;
            bytes += n; end += step;
        }
        return text[..end] + mark;
    }

    /// <summary>The arguments of a tool call as kept: valid JSON as sent, or an empty object when they are too long.</summary>
    public static string CapToolInput(string? json) =>
        string.IsNullOrWhiteSpace(json) ? "{}" : Encoding.UTF8.GetByteCount(json) > MaxToolInputBytes ? "{}" : json;

    /// <summary>The label of a person in the usage counters: stable, 43 characters, not the id (the counters hold only this label, as they do for the apps' persons).</summary>
    public static string PersonLabel(Guid userId) =>
        Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("ai-chat:person:v1:" + userId.ToString("N")))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The name of the built-in agent of a person on the agents page.</summary>
    public static string AgentName(string person)
    {
        var name = "Chat (" + person.Trim() + ")";
        return name.Length <= McpRules.MaxNameLength ? name : name[..(McpRules.MaxNameLength - 1)] + ")";
    }
}
