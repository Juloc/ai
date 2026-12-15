using System.Text.Json;
using Ai.Integrations;

namespace Ai;

/// <summary>
/// The requests that outlived their call (docs/MCP.md, JulOS docs/TOOL-STATEMENTS.md part 6, step 7). An agent whose call ended before the person answered left a request "gone"; an Allow later still runs exactly those values:
/// <c>values</c> from JulOS (ONCE; JulOS wipes them in the same step), the statement for the approved request with the same arguments, the call of the app, <c>end</c>. Every turn (every 15 seconds):
/// <list type="number">
/// <item>a request older than <see cref="ApprovalFlow.RequestLife"/> (24 hours, D-2) is ended at JulOS as expired and forgotten, never run, also when it was allowed late;</item>
/// <item>a waiting request whose call is silent (no heartbeat: the app restarted) becomes gone; a request taken and never finished is dropped and ended (never retried);</item>
/// <item>every gone request not yet told to JulOS is told (<c>gone</c>);</item>
/// <item>every gone request is looked at: approved, and the worker takes it with ONE conditional update (so it runs exactly once, also with two workers), runs it and ends it; denied or ended, it is forgotten; still waiting, it stays.</item>
/// </list>
/// Nothing is run for a client that was blocked, expired or deleted here since, whose person changed, or while the door is switched off (<see cref="McpRunGate"/>); nothing is retried after an unclear failure. A request marked
/// "cancel" (its client was blocked, deleted or re-keyed, or the door switched off) is ended at JulOS (<c>client_blocked</c>) so the person is never asked to allow what can not run. From the moment the worker takes a request to its end nothing stops it halfway. This worker holds no value longer than the one call it makes, and writes <c>approval_done</c> to the history.
/// </summary>
public sealed class ApprovalWorker(McpApprovalStore store, JulosStatements julos, ApprovedRun run, SuggestionApprovals cards, AppSource apps, McpRunGate gate, McpAuditStore audit, ApprovalTiming timing, TimeProvider time, ILogger<ApprovalWorker> log) : BackgroundService
{
    private const int PerTurn = 20;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await RunOnceAsync(stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogWarning("Approvals: a turn of the worker failed ({Type})", e.GetType().Name); }
            try { await Task.Delay(timing.WorkerEvery, time, stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>One turn (the tests call it).</summary>
    public async Task RunOnceAsync(CancellationToken ct)
    {
        await CancelAsync(ct);
        await store.GoneWhenSilentAsync(timing.Silent, ct);
        foreach (var lost in await store.TakeStaleAsync(timing.TakingStale, ct))
            await julos.EndAsync(new ToolClient(lost.ClientId, lost.ClientName), lost.Id, "worker_lost", CancellationToken.None);       // the run was cut short in the middle: no retry
        foreach (var row in await store.ExpiringAsync(PerTurn, ct)) await EndExpiredAsync(row, new ToolClient(row.ClientId, row.ClientName), ct);          // the end JulOS did not take yet
        foreach (var row in await store.GoneAsync(PerTurn, ct))
        {
            ct.ThrowIfCancellationRequested();
            await LookAsync(row, ct);
        }
        if (!ct.IsCancellationRequested) await cards.RunOnceAsync(ct);          // the suggestion cards JulOS holds for a person's approval go the same steps (docs/SUGGEST-PLAN.md); not when the app is stopping: the begun run above was finished, a turn that has not begun is left for the next start
    }

    /// <summary>Ends the requests marked "cancel" at JulOS and forgets them (also called right after the services that shut a door: block, delete, re-key, switch off). JulOS not reached: the row stays for the next turn.</summary>
    public async Task CancelAsync(CancellationToken ct)
    {
        foreach (var row in await store.CancelledAsync(PerTurn, ct))
        {
            var ended = await julos.EndAsync(new ToolClient(row.ClientId, row.ClientName), row.Id, "client_blocked", ct);
            if (ended.Ok || ended.Status == 404) await store.RemoveAsync(row.Id, ct);
        }
    }

    /// <summary>
    /// Tells JulOS the end of an expired request. Taken (or JulOS does not know it): the row goes. Refused for good (4xx but not 404): the row stays as the settled mark "expired" so the id never runs here, ONE audit line, never tried again.
    /// Not reached or a server error: the row is (or stays) "expiring" and the next turn tries again. It writes no audit line: ONE line per expired request is written where it is first seen as expired (the call, or <see cref="LookAsync"/>).
    /// </summary>
    private async Task EndExpiredAsync(McpApproval row, ToolClient who, CancellationToken ct)
    {
        var ended = await julos.EndAsync(who, row.Id, ApprovalFlow.ExpiredCode, ct);
        if (ended.Ok || ended.Status == 404) await store.RemoveAsync(row.Id, ct);
        else if (ended.Status is >= 400 and < 500) await store.SettleExpiredAsync(row.Id, ct);
        else await store.MarkExpiringAsync(row.Id, ct);
    }

    private async Task LookAsync(McpApproval row, CancellationToken ct)
    {
        var who = new ToolClient(row.ClientId, row.ClientName);
        if (ApprovalFlow.IsExpired(row.CreatedAt, time.GetUtcNow(), timing.RequestLife))
        {
            // D-2: too old (the person never answered, or answered after the life): ended at JulOS like a cancelled one and forgotten; the values are never asked for, nothing runs. JulOS not reached: the row stays for the next turn.
            var shown = (await apps.AppsAsync(who, ct)).FirstOrDefault(a => string.Equals(a.Origin, row.AppOrigin, StringComparison.OrdinalIgnoreCase))?.Prefix + row.Tool;
            await audit.AddAsync(row.ClientName, shown, "approval_expired", ct);          // the one line of this request (a "gone" row is seen as expired here for the first time; the end below may be tried many times)
            await EndExpiredAsync(row, who, ct);
            return;
        }
        var look = await run.LookAsync(who, row.Id, row.ToldGone, () => store.ToldGoneAsync(row.Id, ct), ct);
        switch (look.Look)
        {
            case GoneLook.Run: await RunAsync(row, who, ct); return;
            case GoneLook.Forget: await store.RemoveAsync(row.Id, ct); return;          // JulOS does not know it, or it ended (denied, expired, cancelled, used, failed): nothing more to do
        }
    }

    /// <summary>The run of one approved "gone" request. The values live in the shared step only. From the take to the end the shutdown token is NOT passed on: a write that was begun is finished and told.</summary>
    private async Task RunAsync(McpApproval row, ToolClient who, CancellationToken stop)
    {
        var none = CancellationToken.None;
        if (!await store.TakeAsync(row.Id, stop)) return;          // another turn has it (exactly once)
        if (await gate.CheckAsync(row.ClientId, row.UserId, none) is not { } now)
        {
            await julos.EndAsync(who, row.Id, "client_blocked", none);          // the switch is off, or the client or the person is no longer allowed: nothing is run
            await store.RemoveAsync(row.Id, none);
            return;
        }
        var shown = (await apps.AppsAsync(who, none)).FirstOrDefault(a => string.Equals(a.Origin, row.AppOrigin, StringComparison.OrdinalIgnoreCase))?.Prefix + row.Tool;
        var end = await run.RunGoneAsync(who, row.Id, now.Sub, row.AppOrigin, row.Tool, none);
        if (end.NotUsable || !end.Ran) { await store.RemoveAsync(row.Id, none); return; }          // not usable: someone else used it, not ours to end or to report; not run: JulOS was told why
        try
        {
            await store.RemoveAsync(row.Id, none);
            await audit.AddAsync(row.ClientName, shown, end.Unclear ? "approval_unclear" : "approval_done", none);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogError("Approvals: the end of a request could not be written ({Type})", e.GetType().Name); }
    }
}
