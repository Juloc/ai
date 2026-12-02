using Base.Accounts;
using Base.Data;
using Npgsql;

namespace Ai;

/// <summary><see cref="UserId"/> is the person the client belongs to (the one who made it): JulOS signs its statements for that person (docs/MCP.md). None: the apps' tools stay hidden for the client.</summary>
public sealed record McpClient(Guid Id, string Name, string KeyHint, bool Active, DateTimeOffset? ExpiresAt, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, Guid? UserId = null)
{
    public bool IsExpired(DateTimeOffset now) => ExpiresAt is { } e && e <= now;
}

public sealed record McpCall(DateTimeOffset At, string Client, string Tool, string Result);

/// <summary>The MCP clients at run time: find one by its key (every hash compared, the same time for a hit and a miss) and note its use. The services of the pages write their own rows in their own transactions.</summary>
public sealed class McpClientStore(DataSources data, TimeProvider time)
{
    public const string Columns = "id, name, key_hint, active, expires_at, created_at, last_used_at, user_id";

    public static McpClient Read(NpgsqlDataReader r, int o = 0) => new(r.GetGuid(o), r.GetString(o + 1), r.GetString(o + 2), r.GetBoolean(o + 3), r.IsDBNull(o + 4) ? null : r.GetFieldValue<DateTimeOffset>(o + 4),
        r.GetFieldValue<DateTimeOffset>(o + 5), r.IsDBNull(o + 6) ? null : r.GetFieldValue<DateTimeOffset>(o + 6), r.IsDBNull(o + 7) ? null : r.GetGuid(o + 7));

    /// <summary>A client by its id (the worker of the requests that outlived their call finds it again), or null.</summary>
    public async Task<McpClient?> FindAsync(Guid id, CancellationToken ct = default) =>
        (await data.Read.QueryAsync($"select {Columns} from mcp_clients where id = $1", r => Read(r), ct, id)).FirstOrDefault();

    /// <summary>
    /// The hub <c>sub</c> of the person a client belongs to (JulOS signs a statement for that person): only while the person is active and linked to the hub, and only when it is a GUID (JulOS's <c>users.oidc_sub</c>); else null.
    /// A person who signs in with a password and a code only has none, so the apps' tools stay hidden for their clients.
    /// </summary>
    public async Task<Guid?> PersonSubAsync(Guid userId, CancellationToken ct = default) =>
        Guid.TryParse(await data.Read.ScalarAsync<string>("select hub_sub from users where id = $1 and state = 'active'", ct, userId), out var sub) ? sub : null;

    public async Task<McpClient?> FindByKeyAsync(string key, CancellationToken ct = default)
    {
        var hash = AiRules.HashKey(key);
        var candidates = await data.Read.QueryAsync($"select key_hash, {Columns} from mcp_clients", r => (r.GetFieldValue<byte[]>(0), Read(r, 1)), ct);
        return AiRules.Match(hash, candidates);
    }

    public async Task TouchAsync(Guid id, CancellationToken ct = default) => await data.Write.ExecAsync("update mcp_clients set last_used_at = $2 where id = $1", ct, id, time.GetUtcNow());
}

/// <summary>The switch of the door (table mcp_settings, one row), read by the door on every call.</summary>
public sealed class McpSettingsStore(DataSources data)
{
    public async Task<bool> EnabledAsync(CancellationToken ct = default) => await data.Read.ScalarAsync<bool>("select enabled from mcp_settings where id", ct);
}

/// <summary>The history of the calls (table mcp_calls): client NAME, tool, result code. Never an argument or an answer. The newest <see cref="McpRules.MaxCalls"/> stay.</summary>
public sealed class McpAuditStore(DataSources data)
{
    public async Task AddAsync(string client, string tool, string result, CancellationToken ct = default)
    {
        await data.Write.ExecAsync("insert into mcp_calls (client_name, tool, result) values ($1, $2, $3)", ct, client, tool, result);
        await data.Write.ExecAsync("delete from mcp_calls where id < coalesce((select min(id) from (select id from mcp_calls order by id desc limit $1) k), 0)", ct, McpRules.MaxCalls);
    }
}

