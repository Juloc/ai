using System.Text.Json;

namespace Ai;

/// <summary>
/// What a source answered to a tools call: the JSON-RPC <c>result</c> or <c>error</c> object as it came, passed through UNCHANGED (the app decides what it allows), or a failure to reach it.
/// <see cref="Refused"/> is the code JulOS refused the statement of an app's tool call with (<c>not_permitted</c>, ...); nothing was sent to the app then. <see cref="Unclear"/>: the call WAS sent (or may have been) and no answer
/// came that could be read, so it is not known whether the app did it; such a call is reported as unclear and never repeated.
/// </summary>
public sealed record SourceReply(JsonElement? Result, JsonElement? Error, string Code, bool Reached, string? Refused = null, bool Unclear = false)
{
    /// <summary>The answer of a source from its body: the <c>result</c> or the <c>error</c> object, else "not reachable" (a body that is no JSON-RPC answer is none).</summary>
    public static SourceReply FromBody(string text)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        var result = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var r) ? r.Clone() : (JsonElement?)null;
        var error = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var e) ? e.Clone() : (JsonElement?)null;
        if (result is null && error is null) return new SourceReply(null, null, "source_unavailable", false);
        return new SourceReply(result, error, error is not null ? "source_error" : "ok", true);
    }

    /// <summary>
    /// The result code of the history line of a call (the door and the chat write the same words): <c>ok</c>, <c>is_error</c> (the tool result is marked as an error), <c>source_error</c> (a JSON-RPC error), <c>source_unavailable</c> (not reached), or what the source or the approval
    /// flow said (<c>not_permitted</c>, <c>approval_done</c>, <c>approval_denied</c>, <c>approval_ended</c>, <c>approval_unclear</c>).
    /// </summary>
    public string ResultCode => Code.StartsWith("approval_", StringComparison.Ordinal) || Code == "rate_limited" || Refused is not null ? Code
        : !Reached ? "source_unavailable" : Error is not null ? "source_error" : Result is { } rr && rr.ValueKind == JsonValueKind.Object && rr.TryGetProperty("isError", out var ie) && ie.ValueKind == JsonValueKind.True ? "is_error" : "ok";

    public static SourceReply Unavailable => new(null, null, "source_unavailable", false);
    public static SourceReply NoAnswer => new(null, null, "source_unavailable", false, null, true);
    public static SourceReply Refusal(string code) => new(null, null, code == "not_permitted" ? "not_permitted" : "source_error", false, code);
}
