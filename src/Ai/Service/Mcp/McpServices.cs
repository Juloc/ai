using System.Text.Json.Serialization;
using Ai.Integrations;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;

namespace Ai;

/// <summary>One agent of the list: the agent, its owner's name (null: none), the apps it saw at its last tool list and how many requests wait for a person.</summary>
public sealed record McpClientRow(McpClient Client, string? Owner, IReadOnlyList<McpClientApp> Apps, int Waiting, bool Expired);
/// <summary>What the newest tool list of any agent said about JulOS (<see cref="State"/> is <c>allowed</c>, <c>hidden</c> (JulOS refused) or <c>unreachable</c>), when, and how many apps that agent reached then. As of that list, never a live answer.</summary>
public sealed record McpJulosList(string State, DateTimeOffset At, int Apps);
/// <summary><see cref="HubOrigin"/>: the hub's address as the settings know it (null: none); <see cref="Julos"/>: null while no agent has listed its tools.</summary>
/// <remarks>The addresses (<see cref="Source"/>, <see cref="HubOrigin"/>) are for the page only: serialised (the tool's answer) there is just whether JulOS is connected and since when.</remarks>
public sealed record McpOverview(bool Enabled, IReadOnlyList<McpClientRow> Clients, string? Next, [property: JsonIgnore] ConnectionRow? Source, IReadOnlyList<McpCall> Calls, [property: JsonIgnore] string? HubOrigin = null, McpJulosList? Julos = null)
{
    public bool JulosConnected => Source is not null;
    public DateTimeOffset? JulosConnectedSince => Source?.LinkedAt;
}

/// <summary>Which agents the list shows: the ones after <see cref="After"/> (the lower-cased name of the last one of the page before; empty: from the start), filtered by <see cref="Show"/> (<c>active</c>, <c>blocked</c>, <c>expired</c>, <c>noowner</c>; empty: all).</summary>
public sealed record McpListRequest(string After = "", string Show = "");
public sealed record NewMcpClient(string Name, DateTimeOffset? ExpiresAt);
/// <summary><see cref="JulosOrigin"/>: the address of JulOS when it is connected (the key card links to its page where the agent is allowed); null otherwise.</summary>
public sealed record CreatedMcpClient(Guid Id, string Key, string? JulosOrigin = null);

/// <summary>
/// The switch, the agents (with owner, the apps of their last tool list and the number of waiting requests), the source JulOS (the base's connection with the right tools), the hub's address, what the newest tool list said about JulOS and the newest calls of the history: ONE batch (one trip).
/// Permission <c>ai.read</c>. No key is read.
/// </summary>
[Tool]
public sealed class ReadMcp(McpSourceStore sources, TimeProvider clock) : Service<McpListRequest, McpOverview>
{
    // names of agents (of other people too), of apps and of their tools
    public override ServiceInfo Info => new(Op.Read, "ai.read") { ForeignText = true };

    public const int PageSize = 15;          // a row of a dense table with its app tags and buttons is about 3.5 kB: a page of agents keeps the page under its 100 kB (PERF-01)

    /// <summary>The agents of the request ($1 the cursor, $2 the filter), by name: keyset on the lower-cased name, which is unique.</summary>
    private const string Where = "lower(name) > $1::text and ($2::text = '' or ($2 = 'active' and active and (expires_at is null or expires_at > now())) or ($2 = 'blocked' and not active) or ($2 = 'expired' and expires_at <= now()) or ($2 = 'noowner' and user_id is null))";
    private const string PageIds = "(select id from mcp_clients where " + Where + " order by lower(name) limit 15)";

    protected override async ValueTask<Result<McpOverview>> Run(Call<McpListRequest> c)
    {
        var after = c.In.After.ToLowerInvariant(); var show = c.In.Show;
        var batch = c.Sql.Batch();
        var enabled = batch.Add("select enabled from mcp_settings where id", r => r.GetBoolean(0));
        var clients = batch.Add($"select {McpClientStore.Columns} from mcp_clients where {Where} order by lower(name) limit {PageSize + 1}", r => McpClientStore.Read(r), after, show);
        var owners = batch.Add($"select c.id, u.name from mcp_clients c join users u on u.id = c.user_id where c.id in {PageIds}", r => (Id: r.GetGuid(0), Name: r.GetString(1)), after, show);
        var apps = batch.Add($"select client_id, app_key, app_name, state, tools, seen_at from mcp_client_apps where client_id in {PageIds} order by (app_key = 'julos') desc, lower(app_name)", McpClientAppReader.Read, after, show);
        var waiting = batch.Add($"select client_id, count(*) from mcp_approvals where state in ('waiting', 'gone', 'taking') and client_id in {PageIds} group by client_id", r => (Id: r.GetGuid(0), N: (int)r.GetInt64(1)), after, show);
        var source = batch.Add(AppConnectionStore.ListSql, AppConnectionStore.Read);
        var calls = batch.Add("select at, client_name, tool, result from mcp_calls order by id desc limit 30", r => new McpCall(r.GetFieldValue<DateTimeOffset>(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        // the newest JulOS record of any agent's last tool list, and how many apps that agent reached in the same list (no live call); only agents that count: with an owner (JulOS refuses one without a person), active and not expired
        var julos = batch.Add("select j.state, j.seen_at, (select count(*) from mcp_client_apps a where a.client_id = j.client_id and a.app_key <> 'julos' and a.state = 'allowed') from mcp_client_apps j join mcp_clients k on k.id = j.client_id " +
            "where j.app_key = 'julos' and k.user_id is not null and k.active and (k.expires_at is null or k.expires_at > now()) order by j.seen_at desc limit 1",
            r => new McpJulosList(r.GetString(0), r.GetFieldValue<DateTimeOffset>(1), (int)r.GetInt64(2)));
        await batch.RunAsync(c.Ct);
        var now = clock.GetUtcNow();
        var more = clients.Items.Count > PageSize;
        var shown = clients.Items.Take(PageSize).ToList();
        var ownerOf = owners.Items.ToDictionary(o => o.Id, o => o.Name);
        var appsOf = apps.Items.ToLookup(a => a.ClientId, a => a.App);
        var waitingOf = waiting.Items.ToDictionary(w => w.Id, w => w.N);
        var rows = shown.Select(k => new McpClientRow(k, ownerOf.GetValueOrDefault(k.Id), [.. appsOf[k.Id]], waitingOf.GetValueOrDefault(k.Id), k.IsExpired(now))).ToList();
        return new McpOverview(enabled.Items[0], rows, more ? shown[^1].Name.ToLowerInvariant() : null, sources.JulosOf(source.Items), calls.Items, sources.HubOriginOf(source.Items), julos.Items.FirstOrDefault());
    }
}

/// <summary>Reads a row of <c>mcp_client_apps</c> (client id first).</summary>
public static class McpClientAppReader
{
    public static (Guid ClientId, McpClientApp App) Read(Npgsql.NpgsqlDataReader r) =>
        (r.GetGuid(0), new McpClientApp(r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetFieldValue<DateTimeOffset>(5)));
}

/// <summary>One request an agent waits for, as the page of the agent shows it: never a value. <see cref="State"/> is <c>waiting</c>, <c>gone</c> (the agent left, it runs after a yes) or <c>taking</c> (it is being run, no cancel).</summary>
public sealed record McpWaiting(Guid Id, [property: JsonIgnore] string App, string Tool, string State, DateTimeOffset Since)
{
    /// <summary>The app's name for the tool's answer; null when only its address is known (the page shows <see cref="App"/>).</summary>
    public string? AppName => App.Contains("://", StringComparison.Ordinal) ? null : App;
}

public sealed record McpClientView(McpClient Client, bool Expired, string? Owner, IReadOnlyList<McpClientApp> Apps, IReadOnlyList<McpWaiting> Waiting, IReadOnlyList<McpCall> Calls, [property: JsonIgnore] string? JulosOrigin = null)
{
    public bool JulosConnected => JulosOrigin is not null;
}

/// <summary>One agent: owner, the apps of its last tool list, its waiting requests and its newest calls: ONE batch. Permission <c>ai.read</c>.</summary>
[Tool]
public sealed class ReadMcpClient(TimeProvider clock, McpSourceStore sources) : Service<Guid, McpClientView>
{
    // names of agents (of other people too), of apps and of their tools
    public override ServiceInfo Info => new(Op.Read, "ai.read") { ForeignText = true };

    protected override async ValueTask<Result<McpClientView>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var rows = batch.Add($"select {McpClientStore.Columns} from mcp_clients where id = $1", r => McpClientStore.Read(r), c.In);
        var owner = batch.Add("select u.name from mcp_clients c join users u on u.id = c.user_id where c.id = $1", r => r.GetString(0), c.In);
        var apps = batch.Add("select client_id, app_key, app_name, state, tools, seen_at from mcp_client_apps where client_id = $1 order by (app_key = 'julos') desc, lower(app_name)", McpClientAppReader.Read, c.In);
        var waiting = batch.Add("select a.id, coalesce(k.app_name, a.app_origin), a.tool, a.state, a.created_at from mcp_approvals a left join mcp_client_apps k on k.client_id = a.client_id and k.app_key = a.app_origin " +
            "where a.client_id = $1 and a.state in ('waiting', 'gone', 'taking') order by a.created_at limit 50", r => new McpWaiting(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<DateTimeOffset>(4)), c.In);
        var calls = batch.Add("select at, client_name, tool, result from mcp_calls where client_name = (select name from mcp_clients where id = $1) order by id desc limit 30", r => new McpCall(r.GetFieldValue<DateTimeOffset>(0), r.GetString(1), r.GetString(2), r.GetString(3)), c.In);
        var source = batch.Add(AppConnectionStore.ListSql, AppConnectionStore.Read);
        await batch.RunAsync(c.Ct);
        if (rows.Items.Count != 1) return Error.NotFound();
        return new McpClientView(rows.Items[0], rows.Items[0].IsExpired(clock.GetUtcNow()), owner.Items.FirstOrDefault(), [.. apps.Items.Select(a => a.App)], waiting.Items, calls.Items, sources.JulosOf(source.Items)?.Origin);
    }
}

/// <summary>
/// Makes a client for the person who asks (the statements JulOS signs for its calls are for that person, docs/MCP.md): a name, an optional end date. The key (256 bits, prefix <c>ai_mcp_</c>) is returned ONCE; only its SHA-256 and its last four characters are stored. No step-up (owner decision of 15 Dec: it destroys nothing and agents' writes still need a person's yes at JulOS). The history names the person, never the key. Permission <c>ai.write</c>.
/// </summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class CreateMcpClient(AuditStore audit, TimeProvider clock, McpSourceStore sources) : Service<NewMcpClient, CreatedMcpClient>
{
    // no step-up (owner decision of 15 Dec): making a key destroys nothing, and what an agent writes still needs a person's yes at JulOS
    public override ServiceInfo Info => new(Op.Write, "ai.write");

    protected override Error? Validate(NewMcpClient input)
    {
        var v = new Validator();
        if (McpRules.ValidateName(input.Name) is not null) v.Fail("name", Validator.NotValid);
        if (McpRules.ValidateExpiry(input.ExpiresAt, clock.GetUtcNow()) is not null) v.Fail("expires", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<CreatedMcpClient>> Run(Call<NewMcpClient> c)
    {
        var julosOrigin = (await sources.RowAsync(c.Ct))?.Origin;          // read BEFORE the insert: a failed read can never leave a client whose key was never shown
        var key = McpRules.NewKey();
        var id = Ids.New();
        try
        {
            await c.Tx.ExecAsync("insert into mcp_clients (id, name, key_hash, key_hint, expires_at, user_id) values ($1, $2, $3, $4, $5, $6)", c.Ct, id, c.In.Name.Trim(), AiRules.HashKey(key), AiRules.KeyHint(key), c.In.ExpiresAt, c.UserId);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("name_taken", "A client with this name exists."); }
        await audit.AddAsync(c.Caller.Name, "mcp.client.create", c.Client.Address, c.In.Name.Trim(), c.Ct);
        return new CreatedMcpClient(id, key, julosOrigin);
    }
}

/// <summary>The chats a step ended, for the caller to tell JulOS once the step is committed (<see cref="McpChatEnds.TellAsync"/>): nothing is kept between requests.</summary>
public sealed record McpEnded(ToolClient Client, IReadOnlyList<string> Chats);

/// <summary>Blocks a client at once (narrowing: no proof), only the caller's own client; an administrator may block any client (as <see cref="CancelMcpApproval"/>). Unblocking is <see cref="UnblockMcpClient"/>. Returns the chats it ended. Permission <c>ai.write</c>.</summary>
[Tool]
public sealed class BlockMcpClient(AuditStore audit, McpToolChatEnds toolEnds) : Service<Guid, McpEnded>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<McpEnded>> Run(Call<Guid> c)
    {
        var names = await c.Tx.QueryAsync("update mcp_clients set active = false where id = $1 and (user_id = $2 or $3) returning name", r => r.GetString(0), c.Ct, c.In, c.UserId, c.Caller.Role == Permissions.AdminRole);          // the own client, or any one for an administrator
        if (names.Count != 1) return Error.NotFound();
        await McpApprovalStore.CancelOfClientAsync(c.Tx, c.In, c.Ct);          // what the client waits for at JulOS is ended after the commit (ApprovalWorker.CancelAsync)
        var ended = new McpEnded(new ToolClient(c.In, names[0]), await McpChatStore.EndOfClientAsync(c.Tx, c.In, c.Ct));          // the caller tells JulOS after the commit
        await audit.AddAsync(c.Caller.Name, "mcp.client.block", c.Client.Address, names[0], c.Ct);
        toolEnds.Note(c.Caller, ended);          // told after the commit when the tool door asked
        return ended;
    }
}

/// <summary>Unblocks a client: a loosening, so a dangerous step (AUTH-15), and only for the client's own person (an administrator for a client with none). Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class UnblockMcpClient(AuditStore audit) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.mcp" };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var names = await c.Tx.QueryAsync("update mcp_clients set active = true where id = $1 and (user_id = $2 or (user_id is null and $3)) returning name", r => r.GetString(0), c.Ct, c.In, c.UserId, c.Caller.Role == Permissions.AdminRole);          // the client's own person, or an administrator for a client that has none (an administrator may otherwise only block and delete)
        if (names.Count != 1) return Error.NotFound();
        await audit.AddAsync(c.Caller.Name, "mcp.client.unblock", c.Client.Address, names[0], c.Ct);
        return new None();
    }
}

public sealed record NewMcpKey(string Key, McpEnded Ended);

/// <summary>A new key for a client (only for its own person); the old one stops at once and what the client waits for is cancelled. Shown once. A dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class RekeyMcpClient(AuditStore audit) : Service<Guid, NewMcpKey>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.mcp" };

    protected override async ValueTask<Result<NewMcpKey>> Run(Call<Guid> c)
    {
        var key = McpRules.NewKey();
        var names = await c.Tx.QueryAsync("update mcp_clients set key_hash = $2, key_hint = $3 where id = $1 and kind = 'agent' and (user_id = $4 or (user_id is null and $5)) returning name", r => r.GetString(0), c.Ct, c.In, AiRules.HashKey(key), AiRules.KeyHint(key), c.UserId, c.Caller.Role == Permissions.AdminRole);          // the own person, or an administrator for a client that has none
        if (names.Count != 1) return Error.NotFound();
        await McpApprovalStore.CancelOfClientAsync(c.Tx, c.In, c.Ct);          // the call that waits was made with the old key
        var ended = new McpEnded(new ToolClient(c.In, names[0]), await McpChatStore.EndOfClientAsync(c.Tx, c.In, c.Ct));          // the caller tells JulOS after the commit
        await audit.AddAsync(c.Caller.Name, "mcp.client.rekey", c.Client.Address, names[0], c.Ct);
        return new NewMcpKey(key, ended);
    }
}

/// <summary>Deletes a client (narrowing: no proof), only the caller's own; an administrator may delete any. Its lines stay in the history by name. Returns the chats it ended. Permission <c>ai.write</c>.</summary>
[Tool]
public sealed class DeleteMcpClient(AuditStore audit, McpToolChatEnds toolEnds) : Service<Guid, McpEnded>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<McpEnded>> Run(Call<Guid> c)
    {
        var own = await c.Tx.QueryAsync("select name from mcp_clients where id = $1 and (user_id = $2 or $3)", r => r.GetString(0), c.Ct, c.In, c.UserId, c.Caller.Role == Permissions.AdminRole);          // the own client, or any one for an administrator
        if (own.Count != 1) return Error.NotFound();
        var chats = await McpChatStore.EndOfClientAsync(c.Tx, c.In, c.Ct);          // read before the rows go with the client
        var names = await c.Tx.QueryAsync("delete from mcp_clients where id = $1 returning name", r => r.GetString(0), c.Ct, c.In);
        if (names.Count != 1) return Error.NotFound();
        await McpApprovalStore.CancelOfClientAsync(c.Tx, c.In, c.Ct);
        await audit.AddAsync(c.Caller.Name, "mcp.client.delete", c.Client.Address, names[0], c.Ct);
        var ended = new McpEnded(new ToolClient(c.In, names[0]), chats);          // the page tells JulOS after the commit
        toolEnds.Note(c.Caller, ended);          // and so does the tool door
        return ended;
    }
}

/// <summary>Switches the door OFF (narrowing: no proof). On is <see cref="EnableMcp"/>. Permission <c>ai.write</c>.</summary>
[Tool]
public sealed class DisableMcp(AuditStore audit) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        await c.Tx.ExecAsync("update mcp_settings set enabled = false where id", c.Ct);
        await McpApprovalStore.CancelOfClientAsync(c.Tx, null, c.Ct);          // every open request of every client
        await audit.AddAsync(c.Caller.Name, "mcp.disable", c.Client.Address, null, c.Ct);
        return new None();
    }
}

/// <summary>Switches the door ON: a loosening, so a dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class EnableMcp(AuditStore audit) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.mcp" };

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        await c.Tx.ExecAsync("update mcp_settings set enabled = true where id", c.Ct);
        await audit.AddAsync(c.Caller.Name, "mcp.enable", c.Client.Address, null, c.Ct);
        return new None();
    }
}

public sealed record McpClientPerson(Guid ClientId, Guid UserId);

/// <summary>
/// Sets the person of a client that has none (a client made before the statements, docs/MCP.md): administrators only (a permission no role names), a fresh proof (the step-up), only while the client has no person (it is never moved to another person), and
/// only to a person who is active and linked to the hub (otherwise JulOS could sign nothing for them). Nothing is guessed anywhere else. The history names the client and the person, never a key.
/// </summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class SetMcpClientPerson(AuditStore audit) : Service<McpClientPerson, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.admin") { StepUp = "ai.mcp" };

    protected override async ValueTask<Result<None>> Run(Call<McpClientPerson> c)
    {
        var people = await c.Tx.QueryAsync("select name from users where id = $1 and state = 'active' and hub_ended_at is null and hub_sub is not null", r => r.GetString(0), c.Ct, c.In.UserId);
        if (people.Count != 1) return Error.NotFound();          // the person must be active and linked to the hub
        var names = await c.Tx.QueryAsync("update mcp_clients set user_id = $2 where id = $1 and user_id is null returning name", r => r.GetString(0), c.Ct, c.In.ClientId, c.In.UserId);
        if (names.Count != 1) return Error.NotFound();          // not there, or it has a person already
        await audit.AddAsync(c.Caller.Name, "mcp.client.person", c.Client.Address, names[0] + " -> " + people[0], c.Ct);
        return new None();
    }
}



/// <summary>
/// Cancels a request an agent waits for (the button "Cancel" on the agent's page): only for the agent's own person or an administrator, only while it waits or its agent is gone; a request that is being run ("taking") cannot be stopped. It is marked <c>cancel</c>
/// as a block does, and the worker ends it at JulOS (<c>client_blocked</c>) at once after the commit, so the person is never asked for it. A narrowing: no proof. Through the tool door an administrator reaches only the requests of their OWN agents, as anybody else (an AI is no administrator of others); the page keeps the administrator's reach. Permission <c>ai.write</c>.
/// </summary>
[Tool]
public sealed class CancelMcpApproval(AuditStore audit) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var anyones = c.Caller.Role == Permissions.AdminRole && c.Caller.Via == Via.Browser;          // only the person's own press on the page
        var done = await c.Tx.QueryAsync("update mcp_approvals a set state = 'cancel', updated_at = now() from mcp_clients k where a.id = $1 and k.id = a.client_id and a.state in ('waiting', 'gone') and (k.user_id = $2 or $3) returning k.name || ': ' || a.tool",
            r => r.GetString(0), c.Ct, c.In, c.UserId, anyones);
        if (done.Count == 1) { await audit.AddAsync(c.Caller.Name, "mcp.approval.cancel", c.Client.Address, done[0], c.Ct); return new None(); }
        // not changed: running (the person may know it, so it is said), or not there / not theirs (the same answer for both)
        var running = await c.Tx.QueryAsync("select 1 from mcp_approvals a join mcp_clients k on k.id = a.client_id where a.id = $1 and a.state = 'taking' and (k.user_id = $2 or $3)", r => r.GetInt32(0), c.Ct, c.In, c.UserId, anyones);
        return running.Count == 1 ? Error.Conflict("approval_running", "This request is being run and cannot be cancelled.") : Error.NotFound();
    }
}

public sealed record McpOwnerChoice(McpClient Client, IReadOnlyList<(Guid Id, string Name)> People);

/// <summary>The agent and the people who can be its owner: active and linked to the hub (otherwise JulOS could sign nothing for them). One batch. Administrators only: a permission no role names, as <see cref="SetMcpClientPerson"/>.</summary>
[NoTool("it lists the people who can own a client of the MCP door")]
public sealed class ReadMcpOwnerChoice : Service<Guid, McpOwnerChoice>
{
    public override ServiceInfo Info => new(Op.Read, "ai.admin");

    protected override async ValueTask<Result<McpOwnerChoice>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var rows = batch.Add($"select {McpClientStore.Columns} from mcp_clients where id = $1", r => McpClientStore.Read(r), c.In);
        var people = batch.Add("select id, name from users where state = 'active' and hub_ended_at is null and hub_sub is not null order by lower(name) limit 200", r => (r.GetGuid(0), r.GetString(1)));
        await batch.RunAsync(c.Ct);
        return rows.Items.Count == 1 && rows.Items[0].UserId is null ? new McpOwnerChoice(rows.Items[0], people.Items) : Error.NotFound();          // not there, or it has an owner already
    }
}
