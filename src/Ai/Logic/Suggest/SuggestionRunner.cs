using System.Text.Json;
using Ai.Integrations;

namespace Ai;

/// <summary>What a press or a "Nein" came to: where the card came from (the page goes back there) and its state now.</summary>
public sealed record SuggestionAnswer(string SourceKind, Guid SourceId, string State)
{
    public static SuggestionAnswer Of(SuggestionRow row) => new(row.SourceKind, row.SourceId, row.State);
}

/// <summary>
/// The press on a suggestion card (docs/SUGGEST-PLAN.md): the person's button is the confirmation, JulOS takes it as the person's yes through its card contract (docs/MCP.md, "The card caller"), so there is no second approval.
/// <list type="number">
/// <item>The card is taken with ONE conditional update (proposed to running): a second press, a decline and a stranger's press find nothing to take and run nothing.</item>
/// <item>What is run is what the card stored (never anything the browser sent): the danger comes from the app (<see cref="AppSource.DangerOfAsync"/>), the card id is the id of the card, the moment of the press is now.</item>
/// <item><c>approved</c>: the statement for the approved request, the call of the app (ONCE) and the end, all through <see cref="ApprovedRun"/>; <c>waiting</c> (over 30 an hour, the person's switch off, a dangerous tool): the card waits and <see cref="SuggestionApprovals"/> of the worker runs it after the person allowed it at JulOS;
/// any refusal (<c>card_used</c>, <c>card_stale</c>, <c>not_permitted</c>, <c>bad_request</c>, <c>critical_refused</c>) runs nothing and the card is failed.</item>
/// </list>
/// From the take to the end the request's token is NOT passed on: a write that was begun is finished and told, and nothing is repeated.
/// </summary>
public sealed class SuggestionRunner(SuggestionStore store, ChatToolbox toolbox, McpClientStore clients, JulosStatements julos, AppSource apps, ApprovedRun run, ChatMarks marks, TimeProvider time, ILogger<SuggestionRunner> log)
{
    /// <summary>The answer of a press: null when the card is not this person's (it is then a card that is not there). A card that was pressed before gives its state and runs nothing.</summary>
    public async Task<SuggestionAnswer?> PressAsync(Guid userId, string person, Guid id, CancellationToken ct)
    {
        if (await store.TakeAsync(userId, id, ct) is not { } card)
            return await store.FindAsync(userId, id, ct) is { } seen ? SuggestionAnswer.Of(seen) : null;
        var none = CancellationToken.None;
        try { await CarryOutAsync(card, userId, person, none); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("Suggestions: a press failed ({Type})", e.GetType().Name);
            await store.MoveAsync(userId, id, SuggestionRules.Running, SuggestionRules.Failed, "error", null, none);
        }
        return SuggestionAnswer.Of(await store.FindAsync(userId, id, none) ?? card);
    }

    private async Task CarryOutAsync(SuggestionRow card, Guid userId, string person, CancellationToken none)
    {
        async Task Failed(string code) => await store.MoveAsync(userId, card.Id, SuggestionRules.Running, SuggestionRules.Failed, SuggestionRules.Code(code), null, none);
        if (await toolbox.ActiveAgentAsync(userId, person, none) is not { } agent) { await Failed("tools_off"); return; }
        if (await clients.PersonSubAsync(userId, none) is not { } sub) { await Failed(JulosCodes.NotPermitted); return; }
        using var args = JsonDocument.Parse(card.ArgumentsJson);
        var (facts, goesOut) = await apps.FactsOfAsync(ToolClient.Of(agent), sub, card.App, card.Tool, none, args.RootElement);
        var danger = AppSource.ForApproval(AppSource.Danger(facts));          // the app's own word; a wrong "routine" is caught by the app (step_up_needed) and the card fails
        var reason = await marks.ReasonAsync(userId, card.Origin, none);          // the same line the card showed
        var proposed = await julos.ProposeAsync(ToolClient.ForCard, sub, card.App, card.Tool, card.Title, danger, args.RootElement, card.Preview, none, new CardConfirmation(card.Id, time.GetUtcNow()), reason, goesOut);
        if (!proposed.Ok) { await Failed(proposed.Code!); return; }
        var request = proposed.Value!.Id;
        switch (proposed.Value.State)
        {
            case "approved":
                var end = await run.CallAndEndAsync(ToolClient.ForCard, request, sub, card.App, card.Tool, args.RootElement, none);
                if (end.NotUsable) await Failed("approval_not_usable");
                else await store.MoveAsync(userId, card.Id, SuggestionRules.Running, end.Ok ? SuggestionRules.Done : SuggestionRules.Failed, SuggestionRules.Code(end.Code), request, none);
                return;
            case "waiting":
                await store.MoveAsync(userId, card.Id, SuggestionRules.Running, SuggestionRules.Waiting, null, request, none);          // JulOS asks the person; the worker runs it after the Allow
                return;
            default:
                await Failed("unexpected_state");
                return;
        }
    }

    /// <summary>"Nein": the card is answered and nothing runs. Null when it is not this person's; a card that was answered before gives its state.</summary>
    public async Task<SuggestionAnswer?> DeclineAsync(Guid userId, Guid id, CancellationToken ct)
    {
        await store.DeclineAsync(userId, id, ct);
        return await store.FindAsync(userId, id, ct) is { } row ? SuggestionAnswer.Of(row) : null;
    }
}
