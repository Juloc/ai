using Base.Accounts;
using Base.Data;
using Npgsql;

namespace Ai;

public sealed record McpClient(Guid Id, string Name, string KeyHint, bool Active, DateTimeOffset? ExpiresAt, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt)
{
    public bool IsExpired(DateTimeOffset now) => ExpiresAt is { } e && e <= now;
}

public sealed record McpCall(DateTimeOffset At, string Client, string Tool, string Result);

/// <summary>The MCP clients at run time: find one by its key (every hash compared, the same time for a hit and a miss) and note its use. The services of the pages write their own rows in their own transactions.</summary>
public sealed class McpClientStore(DataSources data, TimeProvider time)
{
    public const string Columns = "id, name, key_hint, active, expires_at, created_at, last_used_at";

    public static McpClient Read(NpgsqlDataReader r, int o = 0) => new(r.GetGuid(o), r.GetString(o + 1), r.GetString(o + 2), r.GetBoolean(o + 3), r.IsDBNull(o + 4) ? null : r.GetFieldValue<DateTimeOffset>(o + 4),
        r.GetFieldValue<DateTimeOffset>(o + 5), r.IsDBNull(o + 6) ? null : r.GetFieldValue<DateTimeOffset>(o + 6));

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

/// <summary>
/// The source JulOS: what the base's asking half of connect made (table <c>app_connections</c>, read with the base's own statement): the connection of kind app that holds the right <c>tools</c>. Its key is sealed by the base and
/// opened only by <see cref="AppConnections"/>; it leaves this class only to the call at JulOS. None while nothing is connected.
/// </summary>
public sealed class McpSourceStore(DataSources data, AppConnections connections)
{
    public async Task<ConnectionRow?> RowAsync(CancellationToken ct = default) =>
        (await data.Read.QueryAsync(AppConnectionStore.ListSql, AppConnectionStore.Read, ct)).FirstOrDefault(r => r.Kind == ConnectionKind.App && r.Scopes.Contains(McpRules.JulosScope));

    /// <summary>Where to call (the address JulOS names itself) and the key; null when JulOS is not connected.</summary>
    public async Task<AppConnection?> GetAsync(CancellationToken ct = default) =>
        await RowAsync(ct) is { } row ? await connections.GetAsync(row.Origin, ct) : null;
}
