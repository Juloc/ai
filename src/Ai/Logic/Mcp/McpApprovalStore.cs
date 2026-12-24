using Base.Data;

namespace Ai;

/// <summary>How a request of a client ended (table <c>mcp_outcomes</c>, kept 24 hours): never a value or an answer.</summary>
public sealed record McpOutcome(Guid Id, string Tool, string Outcome, DateTimeOffset At);

/// <summary>One request an agent waits for, as this app remembers it (table <c>mcp_approvals</c>): never a value. <see cref="Id"/> is the id JulOS gave the request.</summary>
public sealed record McpApproval(Guid Id, Guid ClientId, string ClientName, Guid UserId, string AppOrigin, string Tool, string State, bool ToldGone, DateTimeOffset HeartbeatAt, DateTimeOffset CreatedAt);

/// <summary>
/// The requests this app carries (docs/MCP.md): <c>waiting</c> while the agent's call is open (it writes a heartbeat at every turn of its wait), <c>gone</c> once the call ended without an answer (told to JulOS with <c>gone</c>), <c>taking</c> while the worker
/// runs an approved "gone" request. Every change of state is ONE conditional update, so two workers (or a worker and a call) can never take the same request. A row ends by being deleted; this table holds no value and no answer.
/// </summary>
public sealed class McpApprovalStore(DataSources data, TimeProvider time)
{
    public const string Columns = "id, client_id, client_name, user_id, app_origin, tool, state, told_gone, heartbeat_at, created_at";

    private static McpApproval Read(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetGuid(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetBoolean(7), r.GetFieldValue<DateTimeOffset>(8), r.GetFieldValue<DateTimeOffset>(9));

    /// <summary>
    /// A new row, or, for a request JulOS already knows (the same values asked again: JulOS gives the same id and clears its <c>gone</c>), the row of this app mirrors JulOS: a "gone" row is set back to waiting (told_gone false) because a call waits for it
    /// again, a waiting row only beats its heart. A row that is "taking", "cancel", "expiring" or "expired" is NEVER touched (one runner has it, or it is being ended).
    /// </summary>
    public async Task AddAsync(Guid id, McpClient client, Guid userId, string appOrigin, string tool, CancellationToken ct) =>
        await data.Write.ExecAsync("insert into mcp_approvals (id, client_id, client_name, user_id, app_origin, tool, heartbeat_at, created_at, updated_at) values ($1, $2, $3, $4, $5, $6, $7, $7, $7) " +
            "on conflict (id) do update set state = 'waiting', told_gone = false, heartbeat_at = $7, updated_at = $7 where mcp_approvals.state in ('waiting', 'gone')",
            ct, id, client.Id, client.Name, userId, appOrigin, tool, time.GetUtcNow());

    public async Task<McpApproval?> GetAsync(Guid id, CancellationToken ct) =>
        (await data.Write.QueryAsync($"select {Columns} from mcp_approvals where id = $1", Read, ct, id)).FirstOrDefault();

    /// <summary>The newest open request of a client (the agent that never saw an id asks for it); the marks of expired or cancelled ones are not open.</summary>
    public async Task<McpApproval?> NewestOfClientAsync(Guid clientId, CancellationToken ct) =>
        (await data.Write.QueryAsync($"select {Columns} from mcp_approvals where client_id = $1 and state in ('waiting', 'gone', 'taking') order by created_at desc limit 1", Read, ct, clientId)).FirstOrDefault();

    /// <summary>The call is alive: its heartbeat moves (only while the request waits).</summary>
    public async Task BeatAsync(Guid id, CancellationToken ct) =>
        await data.Write.ExecAsync("update mcp_approvals set heartbeat_at = $2 where id = $1 and state = 'waiting'", ct, id, time.GetUtcNow());

    /// <summary>The call ended before the person answered: the request is "gone" (JulOS is told by whoever gets there first). True when this call changed it.</summary>
    public async Task<bool> MarkGoneAsync(Guid id, CancellationToken ct) =>
        await data.Write.ExecAsync("update mcp_approvals set state = 'gone', updated_at = $2 where id = $1 and state = 'waiting'", ct, id, time.GetUtcNow()) == 1;

    public async Task ToldGoneAsync(Guid id, CancellationToken ct) =>
        await data.Write.ExecAsync("update mcp_approvals set told_gone = true where id = $1", ct, id);

    /// <summary>Requests whose call is no longer there (the app restarted, the process died): no heartbeat since <paramref name="before"/>. They become "gone". Returns how many.</summary>
    public async Task<int> GoneWhenSilentAsync(DateTimeOffset before, CancellationToken ct) =>
        await data.Write.ExecAsync("update mcp_approvals set state = 'gone', updated_at = $2 where state = 'waiting' and heartbeat_at < $1", ct, before, time.GetUtcNow());

    public async Task<IReadOnlyList<McpApproval>> GoneAsync(int limit, CancellationToken ct) =>
        await data.Write.QueryAsync($"select {Columns} from mcp_approvals where state = 'gone' order by created_at limit $1", Read, ct, limit);

    /// <summary>The call takes its own approved request: ONE conditional update waiting to taking. False when the worker, a cancel or another call has it: then nothing is run.</summary>
    public async Task<bool> ClaimAsync(Guid id, CancellationToken ct) =>
        await data.Write.ExecAsync("update mcp_approvals set state = 'taking', updated_at = $2 where id = $1 and state = 'waiting'", ct, id, time.GetUtcNow()) == 1;

    /// <summary>The open requests of a client (every client when null) are marked to be cancelled at JulOS: its door was shut (blocked, deleted, re-keyed, switched off). A request being run ("taking") is not touched.</summary>
    public static async Task CancelOfClientAsync(Base.Data.SqlTx tx, Guid? clientId, CancellationToken ct) =>
        await tx.ExecAsync("update mcp_approvals set state = 'cancel', updated_at = now() where state in ('waiting', 'gone') and ($1::uuid is null or client_id = $1)", ct, clientId);

    public async Task<IReadOnlyList<McpApproval>> CancelledAsync(int limit, CancellationToken ct) =>
        await data.Write.QueryAsync($"select {Columns} from mcp_approvals where state = 'cancel' order by created_at limit $1", Read, ct, limit);

    /// <summary>The worker takes a "gone" request: ONE conditional update, so only one taker ever gets true (the values at JulOS can be taken once, too).</summary>
    public async Task<bool> TakeAsync(Guid id, CancellationToken ct) =>
        await data.Write.ExecAsync("update mcp_approvals set state = 'taking', updated_at = $2 where id = $1 and state = 'gone'", ct, id, time.GetUtcNow()) == 1;

    /// <summary>Requests taken (by a call or the worker) before <paramref name="before"/> and never finished (the process stopped in the middle): no retry, they go. ONE delete, so each is handled once. Returns them, so their end can be told.</summary>
    public async Task<IReadOnlyList<McpApproval>> TakeStaleAsync(DateTimeOffset before, CancellationToken ct) =>
        await data.Write.QueryAsync($"delete from mcp_approvals where state = 'taking' and updated_at < $1 returning {Columns}", Read, ct, before);

    /// <summary>Forgets a request that ended elsewhere, never one somebody is running right now ("taking").</summary>
    public async Task RemoveUnlessTakingAsync(Guid id, CancellationToken ct) =>
        await data.Write.ExecAsync("delete from mcp_approvals where id = $1 and state <> 'taking'", ct, id);

    // ---- the mark of an expired request (D-2): an id that expired here never runs here again ----

    /// <summary>JulOS did not take the end of an expired request: the row stays as the mark "expiring" (the worker tells the end again; AddAsync never sets it back to waiting, so a re-asked request with the same id runs nothing). Not for a row being run.</summary>
    public async Task MarkExpiringAsync(Guid id, CancellationToken ct) =>
        await data.Write.ExecAsync("update mcp_approvals set state = 'expiring', updated_at = $2 where id = $1 and state in ('waiting', 'gone', 'cancel')", ct, id, time.GetUtcNow());

    /// <summary>JulOS refused the end for good: the mark stays for ever (JulOS may still hold the request, and a re-ask with the same values would get the same id; the table is tiny) and the end is never tried again.</summary>
    public async Task<bool> SettleExpiredAsync(Guid id, CancellationToken ct) =>
        await data.Write.ExecAsync("update mcp_approvals set state = 'expired', updated_at = $2 where id = $1 and state in ('waiting', 'gone', 'cancel', 'expiring')", ct, id, time.GetUtcNow()) == 1;

    /// <summary>The marks whose end is still to be told.</summary>
    public async Task<IReadOnlyList<McpApproval>> ExpiringAsync(int limit, CancellationToken ct) =>
        await data.Write.QueryAsync($"select {Columns} from mcp_approvals where state = 'expiring' order by created_at limit $1", Read, ct, limit);

    /// <summary>Whether this id carries the mark (expiring or expired).</summary>
    public async Task<bool> IsExpiredAsync(Guid id, CancellationToken ct) =>
        await data.Write.ScalarAsync<long>("select count(*) from mcp_approvals where id = $1 and state in ('expiring', 'expired')", ct, id) > 0;

    // ---- how a request ended (ai.approval_wait), kept for 24 hours ----

    /// <summary>Keeps how a request of a client ended: never a value or an answer. Nothing for a client that was deleted meanwhile.</summary>
    public async Task RecordOutcomeAsync(Guid id, Guid clientId, string tool, string outcome, CancellationToken ct) =>
        await data.Write.ExecAsync("insert into mcp_outcomes (id, client_id, tool, outcome, at) select $1, $2, $3, $4, $5 where exists (select 1 from mcp_clients where id = $2) " +
            "on conflict (id) do update set outcome = $4, at = $5 where mcp_outcomes.client_id = $2", ct, id, clientId, tool, outcome, time.GetUtcNow());

    public static readonly TimeSpan OutcomeLife = TimeSpan.FromHours(24);

    private static McpOutcome ReadOutcome(Npgsql.NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<DateTimeOffset>(3));

    /// <summary>The end of one request of this client, or null (not ended, older than 24 hours, or somebody else's).</summary>
    public async Task<McpOutcome?> OutcomeAsync(Guid clientId, Guid id, CancellationToken ct) =>
        (await data.Write.QueryAsync("select id, tool, outcome, at from mcp_outcomes where client_id = $1 and id = $2 and at > $3", ReadOutcome, ct, clientId, id, time.GetUtcNow() - OutcomeLife)).FirstOrDefault();

    public async Task<McpOutcome?> NewestOutcomeAsync(Guid clientId, CancellationToken ct) =>
        (await data.Write.QueryAsync("select id, tool, outcome, at from mcp_outcomes where client_id = $1 and at > $2 order by at desc limit 1", ReadOutcome, ct, clientId, time.GetUtcNow() - OutcomeLife)).FirstOrDefault();

    /// <summary>Removes the ends older than 24 hours (the worker, every turn).</summary>
    public async Task PurgeOutcomesAsync(CancellationToken ct) => await data.Write.ExecAsync("delete from mcp_outcomes where at <= $1", ct, time.GetUtcNow() - OutcomeLife);

    public async Task RemoveAsync(Guid id, CancellationToken ct) => await data.Write.ExecAsync("delete from mcp_approvals where id = $1", ct, id);
}
