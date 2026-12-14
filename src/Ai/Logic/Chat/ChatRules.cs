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
    /// <summary>The table whose rows have a bin (decision 484): a deleted chat stays 30 days and can be restored; <c>AddBinPurge</c> removes it after that.</summary>
    public const string BinTable = "chat_conversations";
    /// <summary>The most rows the part after a turn reads: one turn stores at most 9 answers and 8 x 32 tool rows (less than 300).</summary>
    public const int MaxTurnRows = 300;
    /// <summary>The id of the entry "Chat" in ai_apps (made by migration 014); the chat books its usage under it.</summary>
    public static readonly Guid AppId = new("00000000-0000-7000-8000-00000000c4a7");

    public static readonly string[] ErrorCodes = ["provider_error", "provider_unavailable", "provider_not_ready", "plan_limit", "budget_exceeded", "timeout", "no_model", "unknown_model", "stream.failed", "too_many_rounds", "ai_disabled", "turn_running", "bad_request"];

    /// <summary>The title of a chat from its first message: blanks collapsed, at most 60 characters, cut at a word with "…" when it is longer (never half a surrogate pair). Empty for an empty text.</summary>
    public static string TitleFrom(string? text)
    {
        text = Clean(text);
        if (string.IsNullOrWhiteSpace(text)) return "";
        var one = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (one.Length <= TitleChars) return one;
        var cut = one[..(TitleChars - 1)];          // room for the "…"
        if (char.IsHighSurrogate(cut[^1])) cut = cut[..^1];
        // back to the end of the last whole word, when there is one that is not tiny (when the cut fell on a blank the words before it are whole)
        if (one[cut.Length] != ' ' && cut.LastIndexOf(' ') is var space and >= 15) cut = cut[..space];
        return cut.TrimEnd(' ', ',', ';', ':', '-') + "…";
    }

    /// <summary>
    /// Text as it is stored: a character PostgreSQL cannot keep (NUL), the other control characters of C0 and DEL (all but tab and line feed; a carriage return goes too) and a half of a surrogate pair are dropped. A tool or a model may send anything; a
    /// failed insert after a tool ran must never be the result.
    /// </summary>
    public static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var clean = true;
        for (var i = 0; i < text.Length && clean; i++)
            if (text[i] < ' ' && text[i] is not ('\t' or '\n') || text[i] == '\u007f' || char.IsSurrogate(text[i]) && !(char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) && !(char.IsLowSurrogate(text[i]) && i > 0 && char.IsHighSurrogate(text[i - 1])))
                clean = false;
        if (clean) return text;
        var b = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c < ' ' && c is not ('\t' or '\n') || c == '\u007f') continue;
            if (char.IsHighSurrogate(c)) { if (i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) { b.Append(c).Append(text[i + 1]); i++; } continue; }
            if (char.IsLowSurrogate(c)) continue;
            b.Append(c);
        }
        return b.ToString();
    }

    /// <summary>At most <paramref name="max"/> characters (never half of a surrogate pair), for a column with a length check.</summary>
    public static string Fit(string? text, int max)
    {
        var s = Clean(text);
        if (s.Length <= max) return s;
        var cut = s[..max];
        return char.IsHighSurrogate(cut[^1]) ? cut[..^1] : cut;
    }

    /// <summary>A tool result as it is stored and passed on: at most <see cref="MaxToolResultBytes"/> bytes of UTF-8, cut at a character, with a mark where it was cut.</summary>
    public static string CapToolResult(string? text)
    {
        text = Clean(text);
        if (text.Length == 0) return "";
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

    /// <summary>What the chat keeps of a transient tool result (TOOL-01): a short line with the size, never the content.</summary>
    public static string TransientLine(string? text) => $"Result shown once, not kept ({Encoding.UTF8.GetByteCount(text ?? "")} bytes).";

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
