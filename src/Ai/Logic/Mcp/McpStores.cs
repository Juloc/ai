using System.Text.Json.Serialization;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Npgsql;

namespace Ai;

/// <summary><see cref="UserId"/> is the person the client belongs to (the one who made it): JulOS signs its statements for that person (docs/MCP.md). None: the apps' tools stay hidden for the client.</summary>
public sealed record McpClient(Guid Id, string Name, string KeyHint, bool Active, DateTimeOffset? ExpiresAt, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, Guid? UserId = null)
{
    /// <summary>The chat the current request belongs to (derived id, see <see cref="McpRules.ChatId"/>); set per request, never stored.</summary>
    public string? Chat { get; init; }

    /// <summary>The conversation of the built-in chat this call belongs to; set per turn, never stored.</summary>
    public Guid? Conversation { get; init; }

    /// <summary>The built-in agent of a person's chat (<c>kind = 'chat'</c>): its key hash is random and nobody holds a key for it, and no step may give it one.</summary>
    public bool IsChat { get; init; }

    public bool IsExpired(DateTimeOffset now) => ExpiresAt is { } e && e <= now;
}

public sealed record McpCall(DateTimeOffset At, string Client, string Tool, string Result);

/// <summary>The MCP clients at run time: find one by its key (every hash compared, the same time for a hit and a miss) and note its use. The services of the pages write their own rows in their own transactions.</summary>
public sealed class McpClientStore(DataSources data, UserStore users, Permissions permissions, TimeProvider time)
{
    public const string Columns = "id, name, key_hint, active, expires_at, created_at, last_used_at, user_id, kind";

    public static McpClient Read(NpgsqlDataReader r, int o = 0) => new(r.GetGuid(o), r.GetString(o + 1), r.GetString(o + 2), r.GetBoolean(o + 3), r.IsDBNull(o + 4) ? null : r.GetFieldValue<DateTimeOffset>(o + 4),
        r.GetFieldValue<DateTimeOffset>(o + 5), r.IsDBNull(o + 6) ? null : r.GetFieldValue<DateTimeOffset>(o + 6), r.IsDBNull(o + 7) ? null : r.GetGuid(o + 7)) { IsChat = r.GetString(o + 8) == "chat" };

    /// <summary>A client by its id (the worker of the requests that outlived their call finds it again), or null.</summary>
    public async Task<McpClient?> FindAsync(Guid id, CancellationToken ct = default) =>
        (await data.Read.QueryAsync($"select {Columns} from mcp_clients where id = $1", r => Read(r), ct, id)).FirstOrDefault();

    /// <summary>
    /// The hub <c>sub</c> of the person a client belongs to (JulOS signs a statement for that person): only while the person is active and linked to the hub, and only when it is a GUID (JulOS's <c>users.oidc_sub</c>); else null.
    /// A person who signs in with a password and a code only has none, so the apps' tools stay hidden for their clients.
    /// </summary>
    public async Task<Guid?> PersonSubAsync(Guid userId, CancellationToken ct = default) =>
        Guid.TryParse(await data.Read.ScalarAsync<string>("select hub_sub from users where id = $1 and state = 'active' and hub_ended_at is null", ct, userId), out var sub) ? sub : null;

    /// <summary>
    /// An agent's key works only while its person still holds <c>ai.write</c>: active, and a role that has it, read now (docs/MCP.md). Nothing is asked of a client without a person, nor of the built-in chat (it is the person's own chat, for which <c>ai.chat</c> is enough).
    /// </summary>
    public async Task<bool> PersonAllowsAsync(McpClient client, CancellationToken ct = default) =>
        client.IsChat || client.UserId is not { } id || await users.FindByIdAsync(id, ct) is { State: PersonState.Active, HubEnded: false, Role: { } role } && permissions.Has(role, "ai.write");

    public async Task<McpClient?> FindByKeyAsync(string key, CancellationToken ct = default)
    {
        var hash = AiRules.HashKey(key);
        var candidates = await data.Read.QueryAsync($"select key_hash, {Columns} from mcp_clients where kind = 'agent'", r => (r.GetFieldValue<byte[]>(0), Read(r, 1)), ct);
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
        await TrimAsync(ct);
    }

    /// <summary>
    /// A line that repeats: at most one line a minute for the same client, tool and result (one conditional insert). For what an agent can repeat without limit (a refused call of a blocked or expired client, <c>initialize</c>), so the newest
    /// <see cref="McpRules.MaxCalls"/> lines are not all one repeated line. A concurrent twin may add a second line at the same moment: "at most one" holds for a sequence of calls.
    /// </summary>
    public async Task AddOncePerMinuteAsync(string client, string tool, string result, CancellationToken ct = default)
    {
        var added = await data.Write.ExecAsync("insert into mcp_calls (client_name, tool, result) select $1::text, $2::text, $3::text where not exists (select 1 from mcp_calls where client_name = $1::text and tool = $2::text and result = $3::text and at > now() - interval '1 minute')", ct, client, tool, result);
        if (added > 0) await TrimAsync(ct);
    }

    private async Task TrimAsync(CancellationToken ct)
    {
        await data.Write.ExecAsync("delete from mcp_calls where id < coalesce((select min(id) from (select id from mcp_calls order by id desc limit $1) k), 0)", ct, McpRules.MaxCalls);
    }
}


/// <summary>
/// The chats of the door (table mcp_chats, docs/MCP.md): an MCP session id belongs to one client, lives at most <see cref="Lifetime"/> and ends by DELETE or when the client's door is shut. Only the SHA-256 of the id is stored.
/// </summary>
public sealed class McpChatStore(DataSources data, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24), Keep = TimeSpan.FromDays(7);

    /// <summary>A new chat for the client; the id is returned once. Rows older than seven days are pruned here (cheap: an index-free delete on a small table); a marked chat stays, so its marks are still there when its id comes back (<see cref="ChatMarks.CarryAsync"/>). It goes with the client.</summary>
    public async Task<string> CreateAsync(Guid clientId, CancellationToken ct)
    {
        var id = McpRules.NewSessionId();
        var now = time.GetUtcNow();
        await data.Write.ExecAsync("delete from mcp_chats where created_at < $1 and cardinality(foreign_sources) = 0", ct, now - Keep);
        await data.Write.ExecAsync("insert into mcp_chats (client_id, hash, chat, created_at) values ($1, $2, $3, $4)", ct, clientId, McpRules.SessionHash(id), McpRules.ChatId(id), now);
        return id;
    }

    /// <summary>Is this id a chat of THIS client that is not ended and younger than 24 hours?</summary>
    public async Task<bool> ValidAsync(Guid clientId, string sessionId, CancellationToken ct) =>
        await data.Read.ScalarAsync<long>("select count(*) from mcp_chats where client_id = $1 and hash = $2 and ended_at is null and created_at > $3", ct, clientId, McpRules.SessionHash(sessionId), time.GetUtcNow() - Lifetime) == 1;

    /// <summary>Is this id a chat of THIS client that is not ended, however old? What <c>initialize</c> may still name, to take its marks along.</summary>
    public async Task<bool> OpenAsync(Guid clientId, string sessionId, CancellationToken ct) =>
        await data.Read.ScalarAsync<long>("select count(*) from mcp_chats where client_id = $1 and hash = $2 and ended_at is null", ct, clientId, McpRules.SessionHash(sessionId)) == 1;

    /// <summary>Ends the chat of this client; false when there is none (unknown, another client's, or already ended).</summary>
    public async Task<bool> EndAsync(Guid clientId, string sessionId, CancellationToken ct) =>
        await data.Write.ExecAsync("update mcp_chats set ended_at = $3 where client_id = $1 and hash = $2 and ended_at is null", ct, clientId, McpRules.SessionHash(sessionId), time.GetUtcNow()) == 1;

    /// <summary>Ends every open chat of a client (blocked, re-keyed, deleted: in the transaction that shuts the door; deleting the client removes the rows by the foreign key, so the ids are read here, before). Returns the derived chat ids (none for rows made before migration 013) so JulOS can be told after the commit.</summary>
    public static async Task<IReadOnlyList<string>> EndOfClientAsync(Base.Data.SqlTx tx, Guid clientId, CancellationToken ct) =>
        // a marked chat stays past seven days for its marks; JulOS hears nothing about it again (its "yes for this chat" ended long ago)
        [.. (await tx.QueryAsync("update mcp_chats set ended_at = now() where client_id = $1 and ended_at is null returning case when created_at > now() - interval '7 days' then chat end", r => r.IsDBNull(0) ? null : r.GetString(0), ct, clientId)).OfType<string>()];

}

/// <summary>One app as an agent's tool list showed it (table <c>mcp_client_apps</c>): <see cref="State"/> is <c>allowed</c>, <c>hidden</c> or <c>unreachable</c>.</summary>
public sealed record McpClientApp([property: JsonIgnore] string Key, [property: JsonIgnore] string Name, string State, int Tools, DateTimeOffset SeenAt)
{
    /// <summary>The app's name for a tool's answer; null when only its address is known. <see cref="Key"/> is the address and never serialised.</summary>
    public string? AppName => Name == Key || Name.Contains("://", StringComparison.Ordinal) ? null : Name;
}

/// <summary>
/// The picture of what each agent saw of each app, written when the agent lists its tools (docs/MCP.md): ONE statement per list (upsert of the apps named, delete of the apps no longer named). It is "as of the last list", never a live answer, and it
/// never breaks the list: a failure to write is logged by the caller and nothing more.
/// </summary>
public sealed class McpClientAppStore(DataSources data, TimeProvider time)
{
    public const string JulosKey = "julos", Allowed = "allowed", Hidden = "hidden", Unreachable = "unreachable";

    public async Task RecordAsync(Guid clientId, IReadOnlyList<McpClientApp> apps, CancellationToken ct) =>
        await data.Write.ExecAsync(
            "with gone as (delete from mcp_client_apps where client_id = $1 and app_key <> all($2::text[])) " +
            "insert into mcp_client_apps (client_id, app_key, app_name, state, tools, seen_at) select $1, k, n, s, t, $6 from unnest($2::text[], $3::text[], $4::text[], $5::int[]) as u (k, n, s, t) " +
            "on conflict (client_id, app_key) do update set app_name = excluded.app_name, state = excluded.state, tools = excluded.tools, seen_at = excluded.seen_at",
            ct, clientId, apps.Select(a => a.Key).ToArray(), apps.Select(a => a.Name).ToArray(), apps.Select(a => a.State).ToArray(), apps.Select(a => a.Tools).ToArray(), time.GetUtcNow());

    /// <summary>
    /// The apps of one tool list, as rows to record: JulOS first, then the apps asked. JulOS has no tools of its own: its row is the outcome of JulOS's list of apps for this tool list (<paramref name="listCode"/> null: the list came, allowed with 0 tools;
    /// <c>not_permitted</c>: JulOS refused, hidden; anything else: no answer, unreachable). For an agent without a person only JulOS is named (the apps were not asked).
    /// </summary>
    public static IReadOnlyList<McpClientApp> Of(string? listCode, IReadOnlyList<Ai.Integrations.AppListed> listed, DateTimeOffset now) =>
        [new(JulosKey, "JulOS", StateOf(listCode), 0, now),
         .. listed.Select(a => new McpClientApp(a.Origin, a.Name.Length is > 0 and <= 80 ? a.Name : a.Origin, StateOf(a.Code), a.Code is null ? a.Tools : 0, now))];

    /// <summary>
    /// Whether the agent still needs the person to allow it at JulOS (pure): its last tool list showed a hidden row (JulOS's own, which it refused, or an app it said <c>not_permitted</c> for) and no app of it is allowed. A list that came with no apps at all, or
    /// whose apps are only unreachable, is not this case (allowing at JulOS would change nothing); an agent that has not listed yet has no rows and shows no notice. An agent without an owner (a person) is not this case either: JulOS refuses it whatever is allowed, and the page asks for its owner first.
    /// </summary>
    public static bool NeedsAllowAtJulos(IReadOnlyList<McpClientApp> apps, bool hasOwner) =>
        hasOwner && apps.Any(a => a.State == Hidden) && !apps.Any(a => a.Key != JulosKey && a.State == Allowed);

    /// <summary>The address of JulOS's page where the person allows the agents in all apps (null when JulOS is not connected or its address is no https or local address).</summary>
    public static string? AllowAddress(string? julosOrigin) =>
        julosOrigin is not null && Uri.TryCreate(julosOrigin, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp && u.IsLoopback) && u.PathAndQuery == "/"
            ? julosOrigin.TrimEnd('/') + "/approvals/clients" : null;

    private static string StateOf(string? code) => code is null ? Allowed : code == "not_permitted" ? Hidden : Unreachable;
}
