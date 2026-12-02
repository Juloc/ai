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
/// Nothing is run for a client that was blocked, expired or deleted here since, or whose person changed; nothing is retried after an unclear failure. This worker holds no value longer than the one call it makes, and writes <c>approval_done</c> to the history.
/// </summary>
public sealed class ApprovalWorker(McpApprovalStore store, JulosStatements julos, AppSource apps, McpClientStore clients, McpAuditStore audit, ApprovalTiming timing, TimeProvider time, ILogger<ApprovalWorker> log) : BackgroundService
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
        await store.GoneWhenSilentAsync(timing.Silent, ct);
        foreach (var lost in await store.TakeStaleAsync(timing.TakingStale, ct))
            await julos.EndAsync(new ToolClient(lost.ClientId, lost.ClientName), lost.Id, "worker_lost", CancellationToken.None);       // the run was cut short in the middle: no retry
        foreach (var row in await store.GoneAsync(PerTurn, ct))
        {
            ct.ThrowIfCancellationRequested();
            await LookAsync(row, ct);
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
            case "approved": await RunAsync(row, who, ct); return;
            default: await store.RemoveAsync(row.Id, ct); return;          // denied, expired, cancelled, used, failed: nothing more to do
        }
    }

    /// <summary>The run of one approved "gone" request. The values live in this method only.</summary>
    private async Task RunAsync(McpApproval row, ToolClient who, CancellationToken ct)
    {
        if (!await store.TakeAsync(row.Id, ct)) return;          // another turn has it (exactly once)
        var client = await clients.FindAsync(row.ClientId, ct);
        if (client is null || !client.Active || client.IsExpired(time.GetUtcNow()) || client.UserId != row.UserId || await clients.PersonSubAsync(row.UserId, ct) is not { } sub)
        {
            await store.RemoveAsync(row.Id, CancellationToken.None);          // the client or the person is no longer allowed here: nothing is run, the approval at JulOS runs out by itself
            return;
        }
        var values = await julos.ValuesAsync(who, row.Id, ct);
        if (!values.Ok || values.Value!.Tool != row.Tool) { await store.RemoveAsync(row.Id, CancellationToken.None); return; }
        var shown = (await apps.AppsAsync(ct)).FirstOrDefault(a => string.Equals(a.Origin, row.AppOrigin, StringComparison.OrdinalIgnoreCase))?.Prefix + row.Tool;
        SourceReply reply;
        try
        {
            using var args = JsonDocument.Parse(values.Value.ArgumentsJson);
            reply = await apps.CallOnceAsync(who, sub, row.AppOrigin, row.Tool, args.RootElement, row.Id, CancellationToken.None);
        }
        catch (JsonException) { reply = SourceReply.Unavailable; }
        var code = !reply.Reached ? "source_unavailable" : reply.Error is not null ? "source_error" : reply.Result is { } x && x.ValueKind == JsonValueKind.Object && x.TryGetProperty("isError", out var ie) && ie.ValueKind == JsonValueKind.True ? "is_error" : "ok";
        await julos.EndAsync(who, row.Id, code, CancellationToken.None);          // never retried, whatever the answer was
        await store.RemoveAsync(row.Id, CancellationToken.None);
        try { await audit.AddAsync(row.ClientName, shown, "approval_done", CancellationToken.None); }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException) { log.LogError(e, "Approvals: the history could not be written"); }
    }
}
