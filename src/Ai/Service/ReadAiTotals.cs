using Base.Core;
using Base.Service;

namespace Ai;

/// <summary>The numbers over all apps that the overview shows: tokens of today and of this month (UTC), the apps that are on, and the agent requests that wait for a person.</summary>
public sealed record AiTotals(long TokensToday, long TokensMonth, int ActiveApps, int WaitingRequests);

/// <summary>
/// The totals of the overview: ONE batch of three cheap statements (one trip), counters only, never a text. A request counts as waiting while an agent's call is open or its approved run is still to come
/// (<c>waiting</c>, <c>gone</c>), the same two states that "Cancel" may end. Permission <c>ai.read</c>.
/// </summary>
[NoTool("only the overview page reads these totals")]
public sealed class ReadAiTotals(TimeProvider time) : Service<None, AiTotals>
{
    public override ServiceInfo Info => new(Op.Read, "ai.read");

    protected override async ValueTask<Result<AiTotals>> Run(Call<None> c)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var batch = c.Sql.Batch();
        var tokens = batch.Add("""
            select coalesce(sum(tokens_in + tokens_out) filter (where day = $1), 0), coalesce(sum(tokens_in + tokens_out), 0) from ai_usage where day >= $2
            """, r => (Today: r.GetInt64(0), Month: r.GetInt64(1)), today, new DateOnly(today.Year, today.Month, 1));
        var apps = batch.Add("select count(*) from ai_apps where active", r => (int)r.GetInt64(0));
        var waiting = batch.Add("select count(*) from mcp_approvals where state in ('waiting', 'gone')", r => (int)r.GetInt64(0));
        await batch.RunAsync(c.Ct);
        return new AiTotals(tokens.Items[0].Today, tokens.Items[0].Month, apps.Items[0], waiting.Items[0]);
    }
}
