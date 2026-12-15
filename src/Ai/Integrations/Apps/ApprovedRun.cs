using System.Text.Json;

namespace Ai.Integrations;

/// <summary>What one look at a request that outlived its call decided: leave it for the next turn, forget it (JulOS ended it or does not know it), or run it (approved and gone).</summary>
public enum GoneLook { Stay, Forget, Run }

/// <summary>The look and the state JulOS named when it decided to forget (null otherwise).</summary>
public readonly record struct GoneLookResult(GoneLook Look, string? State = null);

/// <summary>
/// How an approved run ended. <see cref="Ran"/>: the call of the app was tried (what it came to is <see cref="Code"/>; false only when the values were not usable and nothing was tried). <see cref="NotUsable"/>: someone else used the approval up, so nothing is ours to end or to report. <see cref="Code"/> is the short code JulOS was told
/// (<c>ok</c>, <c>is_error</c>, <c>unclear</c>, <c>source_unavailable</c>, <c>source_error</c>, or the reason nothing ran: <c>tool_mismatch</c>, <c>values_unavailable</c>, <c>values_not_available</c>).
/// </summary>
public sealed record ApprovedEnd(bool Ran, bool NotUsable, string Code, SourceReply? Reply = null)
{
    public bool Ok => Ran && Code == "ok";          // the app answered and did not call its own answer an error
    public bool Unclear => Code == "unclear";
}

/// <summary>
/// The steps after JulOS approved a request, shared by every place that runs one (JulOS docs/TOOL-STATEMENTS.md, part 6; docs/MCP.md): the worker for an agent's request that outlived its call (<see cref="ApprovalWorker"/>), the same worker for a suggestion card that
/// JulOS holds for the person (<see cref="SuggestionApprovals"/>), and the press of a card that JulOS approved at once (<see cref="RunSuggestion"/>). The caller says who speaks to JulOS (<see cref="ToolClient"/>: an agent or a card); every step is the same:
/// <list type="number">
/// <item><see cref="LookAsync"/>: tell JulOS the request is gone (once), then ask its state (never the values);</item>
/// <item><see cref="RunGoneAsync"/>: the values of the approved request (ONCE; JulOS wipes them in the same step), a check that the tool is the one this app holds (and, for a card, that the arguments are the card's own);</item>
/// <item><see cref="CallAndEndAsync"/>: the statement for the approved request with exactly these arguments, the call of the app (ONCE, never repeated after an unclear failure) and <c>end</c> with a short code, never an answer.</item>
/// </list>
/// Nothing here keeps a value; nothing is retried. A write that was begun is finished and told: the steps after the take are never given the shutdown token by the callers.
/// </summary>
public sealed class ApprovedRun(JulosStatements julos, AppSource apps, ILogger<ApprovedRun> log)
{
    /// <summary>The code JulOS is told for what the app answered. Pure.</summary>
    public static string EndCode(SourceReply reply) =>
        reply.Unclear ? "unclear" : !reply.Reached ? "source_unavailable" : reply.Error is not null ? "source_error" : reply.Result is { } x && x.ValueKind == JsonValueKind.Object && x.TryGetProperty("isError", out var ie) && ie.ValueKind == JsonValueKind.True ? "is_error" : "ok";

    /// <summary>
    /// A request whose call is gone: JulOS is told (<paramref name="markTold"/> keeps that, so it happens once; a failure to reach JulOS is tried again next turn), then its state is asked. Approved AND gone: run it. Waiting, or approved while a call asked again and waits for it
    /// (that call runs it, not the worker): stay. JulOS does not know it, or it ended (denied, expired, cancelled, used, failed): forget it.
    /// </summary>
    public async Task<GoneLookResult> LookAsync(ToolClient who, Guid id, bool toldGone, Func<Task> markTold, CancellationToken ct)
    {
        if (!toldGone)
        {
            var told = await julos.GoneAsync(who, id, ct);
            if (!told.Ok) return told.Status == 404 ? new(GoneLook.Forget, "unknown") : new(GoneLook.Stay);
            await markTold();
        }
        var state = await julos.StateAsync(who, id, 0, ct);
        if (!state.Ok) return state.Status == 404 ? new(GoneLook.Forget, "unknown") : new(GoneLook.Stay);
        return state.Value!.State switch
        {
            "waiting" => new(GoneLook.Stay),
            "approved" => state.Value.Gone ? new(GoneLook.Run) : new(GoneLook.Stay),
            var other => new(GoneLook.Forget, other),
        };
    }

    /// <summary>
    /// Runs an approved request that is gone: the values come from JulOS (ONCE), and must be for the tool this app holds. When they are not available or for another tool, JulOS is told why nothing ran and the result says so (<see cref="ApprovedEnd.Ran"/> false).
    /// </summary>
    public async Task<ApprovedEnd> RunGoneAsync(ToolClient who, Guid id, Guid sub, string appOrigin, string tool, CancellationToken none, string? expectedArguments = null)
    {
        var values = await julos.ValuesAsync(who, id, none);
        if (!values.Ok || values.Value!.Tool != tool)
        {
            // never forgotten silently: JulOS is told why nothing ran (the request is then not left approved for nobody)
            var why = values.Ok ? "tool_mismatch" : values.Code == "values_not_available" ? "values_not_available" : "values_unavailable";
            await julos.EndAsync(who, id, why, none);
            return new ApprovedEnd(false, false, why);
        }
        if (expectedArguments is not null && !SameJson(expectedArguments, values.Value.ArgumentsJson))
        {
            await julos.EndAsync(who, id, "arguments_mismatch", none);          // a card runs only what it stored: other values than the card's are never run
            return new ApprovedEnd(false, false, "arguments_mismatch");
        }
        using var args = JsonDocument.Parse(values.Value.ArgumentsJson);
        return await CallAndEndAsync(who, id, sub, appOrigin, tool, args.RootElement, none);
    }

    /// <summary>Two JSON texts that mean the same value (key order and spaces do not matter); false when either is not JSON.</summary>
    public static bool SameJson(string a, string b)
    {
        try { return System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(a), System.Text.Json.Nodes.JsonNode.Parse(b)); }
        catch (JsonException) { return false; }
    }

    /// <summary>Tells JulOS that nothing was run for an approved request and why (a short code), so the request is not left approved for nobody. Best effort: never throws for a failure to reach JulOS.</summary>
    public async Task<JulosAnswer<bool>> EndWithoutRunAsync(ToolClient who, Guid id, string code, CancellationToken none) => await julos.EndAsync(who, id, code, none);

    /// <summary>The call with the statement for the approved request and the end at JulOS. The bookkeeping after the call never turns a write that was done into a failure: it is logged and the result stays what the app answered.</summary>
    public async Task<ApprovedEnd> CallAndEndAsync(ToolClient who, Guid id, Guid sub, string appOrigin, string tool, JsonElement arguments, CancellationToken none)
    {
        SourceReply reply;
        try { reply = await apps.CallOnceAsync(who, sub, appOrigin, tool, arguments, id, none); }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Approvals: a call after the approval failed ({Type})", e.GetType().Name); reply = SourceReply.NoAnswer; }
        if (reply.Refused == "approval_not_usable") return new ApprovedEnd(false, true, "approval_not_usable", reply);          // someone else used it: not ours to end or to report
        var code = EndCode(reply);
        try { await julos.EndAsync(who, id, code, none); }          // never retried, whatever the answer was
        catch (Exception e) when (e is not OperationCanceledException) { log.LogError("Approvals: the end of a request could not be written ({Type})", e.GetType().Name); }
        return new ApprovedEnd(true, false, code, reply);          // the call was tried; whether it did anything is the code (ok, is_error, unclear, source_unavailable, ...)
    }
}
