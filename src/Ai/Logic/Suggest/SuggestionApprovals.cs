using Ai.Integrations;

namespace Ai;

/// <summary>
/// The suggestion cards that JulOS holds for the person's own approval (the press came back <c>waiting</c>: over 30 an hour, the person's switch off, a dangerous tool). Every turn of the <see cref="ApprovalWorker"/> they go the same steps as an agent's request that outlived
/// its call, through the shared <see cref="ApprovedRun"/>: tell JulOS the request is gone, ask its state, and for an approved one take the card (ONE conditional update, so it runs once), get the values (ONCE), the statement, the call, the end. Denied at JulOS: the card is
/// declined; ended any other way: failed. A card taken and never finished is given up (never retried), at once when the process that took it is gone. The caller to JulOS is the card: no client headers, no step-up (a really dangerous tool is refused by its app and the card fails).
/// </summary>
public sealed class SuggestionApprovals(SuggestionStore store, ApprovedRun run, McpClientStore clients, ApprovalTiming timing, TimeProvider time, ILogger<SuggestionApprovals> log)
{
    private const int PerTurn = 20;

    /// <summary>One turn. <paramref name="abandoned"/>: a card still running since before this moment was left by a run that is gone (<see cref="ApprovalWorker"/>).</summary>
    public async Task RunOnceAsync(DateTimeOffset abandoned, CancellationToken ct)
    {
        foreach (var lost in await store.GiveUpRunningAsync(abandoned, ct)) await run.EndWithoutRunAsync(ToolClient.ForCard, lost, "unclear", CancellationToken.None);
        foreach (var card in await store.WaitingAsync(PerTurn, ct))
        {
            ct.ThrowIfCancellationRequested();
            try { await LookAsync(card, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Suggestions: a waiting card could not be looked at ({Type})", e.GetType().Name); }
        }
    }

    private async Task LookAsync(SuggestionRow card, CancellationToken ct)
    {
        var who = ToolClient.ForCard; var request = card.Proposal!.Value;
        if (ApprovalFlow.IsExpired(card.UpdatedAt, time.GetUtcNow(), timing.RequestLife))
        {
            // D-2: the request was made when the card went to waiting (updated_at); after 24 hours it is ended at JulOS and the card fails as expired, nothing runs, also for a yes that came late
            // updated_at is the time of the press that sent the card to JulOS: nothing may change it while the card waits (the worker's flags use other columns)
            var ended = await run.EndWithoutRunAsync(who, request, ApprovalFlow.ExpiredCode, ct);
            // the card is a mark of its own: failed, it never runs again. Not reached (or a server error at JulOS): it stays waiting and the next turn tells the end again; taken, unknown or refused for good: failed now
            if (ended.Ok || ended.Status is >= 400 and < 500) await store.MoveAsync(card.UserId, card.Id, SuggestionRules.Waiting, SuggestionRules.Failed, ApprovalFlow.ExpiredCode, null, ct);
            return;
        }
        var look = await run.LookAsync(who, request, card.ToldGone, () => store.ToldGoneAsync(card.UserId, card.Id, ct), ct);
        switch (look.Look)
        {
            case GoneLook.Run: await RunAsync(card, who, request, ct); return;
            case GoneLook.Forget:
                await store.MoveAsync(card.UserId, card.Id, SuggestionRules.Waiting, look.State == "denied" ? SuggestionRules.Declined : SuggestionRules.Failed, SuggestionRules.Code(look.State ?? "ended"), null, ct);
                return;
        }
    }

    private async Task RunAsync(SuggestionRow card, ToolClient who, Guid request, CancellationToken stop)
    {
        var none = CancellationToken.None;
        if (!await store.TakeWaitingAsync(card.UserId, card.Id, stop)) return;          // another turn has it (exactly once)
        if (await clients.PersonSubAsync(card.UserId, none) is not { } sub)
        {
            await run.EndWithoutRunAsync(who, request, "person_gone", none);          // the person cannot be named at JulOS any more: nothing is run
            await store.MoveAsync(card.UserId, card.Id, SuggestionRules.Running, SuggestionRules.Failed, "not_permitted", null, none);
            return;
        }
        var end = await run.RunGoneAsync(who, request, sub, card.App, card.Tool, none, card.ArgumentsJson);
        if (end.NotUsable) { await store.MoveAsync(card.UserId, card.Id, SuggestionRules.Running, SuggestionRules.Failed, "approval_not_usable", null, none); return; }
        await store.MoveAsync(card.UserId, card.Id, SuggestionRules.Running, end.Ok ? SuggestionRules.Done : SuggestionRules.Failed, SuggestionRules.Code(end.Code), null, none);
    }
}
