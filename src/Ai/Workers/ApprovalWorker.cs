using System.Text.Json;
using Ai.Integrations;

namespace Ai;

/// <summary>
/// The requests that outlived their call (docs/MCP.md, JulOS docs/TOOL-STATEMENTS.md part 6, step 7). An agent whose call ended before the person answered left a request "gone"; an Allow later still runs exactly those values:
/// <c>values</c> from JulOS (ONCE; JulOS wipes them in the same step), the statement for the approved request with the same arguments, the call of the app, <c>end</c>. Every turn (every 15 seconds):
/// <list type="number">
/// <item>a waiting request whose call is silent (no heartbeat: the app restarted) becomes gone; a request taken and never finished is dropped and ended (never retried);</item>
/// <item>every gone request not yet told to JulOS is told (<c>gone</c>);</item>
/// <item>every gone request is looked at: approved, and the worker takes it with ONE conditional update (so it runs exactly once, also with two workers), runs it and ends it; denied or ended, it is forgotten; still waiting, it stays.</item>
/// </list>
/// Nothing is run for a client that was blocked, expired or deleted here since, whose person changed, or while the door is switched off (<see cref="McpRunGate"/>); nothing is retried after an unclear failure. A request marked
/// "cancel" (its client was blocked, deleted or re-keyed, or the door switched off) is ended at JulOS (<c>client_blocked</c>) so the person is never asked to allow what can not run. From the moment the worker takes a request to its end nothing stops it halfway. This worker holds no value longer than the one call it makes, and writes <c>approval_done</c> to the history.
/// </summary>
public sealed class ApprovalWorker(McpApprovalStore store, JulosStatements julos, AppSource apps, McpRunGate gate, McpAuditStore audit, ApprovalTiming timing, TimeProvider time, ILogger<ApprovalWorker> log) : BackgroundService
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
        foreach (var row in await store.GoneAsync(PerTurn, ct))
        {
            ct.ThrowIfCancellationRequested();
            await LookAsync(row, ct);
        }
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

    private async Task LookAsync(McpApproval row, CancellationToken ct)
    {
        var who = new ToolClient(row.ClientId, row.ClientName);
        if (!row.ToldGone)
        {
            var told = await julos.GoneAsync(who, row.Id, ct);
            if (!told.Ok) { if (told.Status == 404) await store.RemoveAsync(row.Id, ct); return; }          // JulOS does not know it: forgotten; any other failure: next turn
            await store.ToldGoneAsync(row.Id, ct);
        }
        var state = await julos.StateAsync(who, row.Id, 0, ct);
        if (!state.Ok) { if (state.Status == 404) await store.RemoveAsync(row.Id, ct); return; }
        switch (state.Value!.State)
        {
            case "waiting": return;
            case "approved":
                if (!state.Value.Gone) return;          // JulOS says a call asked again and waits for it: that call runs it, not the worker
                await RunAsync(row, who, ct);
                return;
            default: await store.RemoveAsync(row.Id, ct); return;          // denied, expired, cancelled, used, failed: nothing more to do
        }
    }

    /// <summary>The run of one approved "gone" request. The values live in this method only. From the take to the end the shutdown token is NOT passed on: a write that was begun is finished and told.</summary>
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
        var values = await julos.ValuesAsync(who, row.Id, none);
        if (!values.Ok || values.Value!.Tool != row.Tool)
        {
            // never forgotten silently: JulOS is told why nothing ran (the request is then not left approved for nobody)
            await julos.EndAsync(who, row.Id, values.Ok ? "tool_mismatch" : values.Code == "values_not_available" ? "values_not_available" : "values_unavailable", none);
            await store.RemoveAsync(row.Id, none);
            return;
        }
        var shown = (await apps.AppsAsync(who, none)).FirstOrDefault(a => string.Equals(a.Origin, row.AppOrigin, StringComparison.OrdinalIgnoreCase))?.Prefix + row.Tool;
        SourceReply reply;
        try
        {
            using var args = JsonDocument.Parse(values.Value.ArgumentsJson);
            reply = await apps.CallOnceAsync(who, now.Sub, row.AppOrigin, row.Tool, args.RootElement, row.Id, none);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Approvals: a call of the worker failed ({Type})", e.GetType().Name); reply = SourceReply.NoAnswer; }
        if (reply.Refused == "approval_not_usable") { await store.RemoveAsync(row.Id, none); return; }          // someone else used it: not ours to end or to report
        var code = reply.Unclear ? "unclear" : !reply.Reached ? "source_unavailable" : reply.Error is not null ? "source_error" : reply.Result is { } x && x.ValueKind == JsonValueKind.Object && x.TryGetProperty("isError", out var ie) && ie.ValueKind == JsonValueKind.True ? "is_error" : "ok";
        try
        {
            await julos.EndAsync(who, row.Id, code, none);          // never retried, whatever the answer was
            await store.RemoveAsync(row.Id, none);
            await audit.AddAsync(row.ClientName, shown, reply.Unclear ? "approval_unclear" : "approval_done", none);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogError("Approvals: the end of a request could not be written ({Type})", e.GetType().Name); }
    }
}
