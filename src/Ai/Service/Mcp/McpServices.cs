using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;

namespace Ai;

public sealed record McpOverview(bool Enabled, IReadOnlyList<McpClient> Clients, ConnectionRow? Source, IReadOnlyList<McpCall> Calls);
public sealed record NewMcpClient(string Name, DateTimeOffset? ExpiresAt);
public sealed record CreatedMcpClient(Guid Id, string Key);

/// <summary>The switch, the clients, the source JulOS (the base's connection with the right tools) and the newest calls of the history: ONE batch (one trip). Permission <c>ai.read</c>. No key is read.</summary>
[NoTool("it shows the state and the clients of the MCP door, which is the door the AI itself comes in by")]
public sealed class ReadMcp(McpSourceStore sources) : Service<None, McpOverview>
{
    public override ServiceInfo Info => new(Op.Read, "ai.read");

    protected override async ValueTask<Result<McpOverview>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var enabled = batch.Add("select enabled from mcp_settings where id", r => r.GetBoolean(0));
        var clients = batch.Add($"select {McpClientStore.Columns} from mcp_clients order by lower(name) limit 200", r => McpClientStore.Read(r));
        var source = batch.Add(AppConnectionStore.ListSql, AppConnectionStore.Read);
        var calls = batch.Add("select at, client_name, tool, result from mcp_calls order by id desc limit 50", r => new McpCall(r.GetFieldValue<DateTimeOffset>(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        await batch.RunAsync(c.Ct);
        return new McpOverview(enabled.Items[0], clients.Items, sources.JulosOf(source.Items), calls.Items);
    }
}

public sealed record McpClientView(McpClient Client, IReadOnlyList<McpCall> Calls);

/// <summary>One client with its newest calls. Permission <c>ai.read</c>.</summary>
[NoTool("it shows a client of the MCP door with its key hint")]
public sealed class ReadMcpClient : Service<Guid, McpClientView>
{
    public override ServiceInfo Info => new(Op.Read, "ai.read");

    protected override async ValueTask<Result<McpClientView>> Run(Call<Guid> c)
    {
        var rows = await c.Sql.QueryAsync($"select {McpClientStore.Columns} from mcp_clients where id = $1", r => McpClientStore.Read(r), c.Ct, c.In);
        if (rows.Count != 1) return Error.NotFound();
        var calls = await c.Sql.QueryAsync("select at, client_name, tool, result from mcp_calls where client_name = $1 order by id desc limit 30", r => new McpCall(r.GetFieldValue<DateTimeOffset>(0), r.GetString(1), r.GetString(2), r.GetString(3)), c.Ct, rows[0].Name);
        return new McpClientView(rows[0], calls);
    }
}

/// <summary>
/// Makes a client for the person who asks (the statements JulOS signs for its calls are for that person, docs/MCP.md): a name, an optional end date. The key (256 bits, prefix <c>ai_mcp_</c>) is returned ONCE; only its SHA-256 and its last four characters are stored. A dangerous step (AUTH-15): it hands out something that reaches
/// beyond the app, so it needs the fresh proof. The history names the person, never the key. Permission <c>ai.write</c>.
/// </summary>
[NoTool("it hands out a key to the MCP door (step-up)")]
public sealed class CreateMcpClient(AuditStore audit, TimeProvider clock) : Service<NewMcpClient, CreatedMcpClient>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.mcp" };

    protected override Error? Validate(NewMcpClient input)
    {
        var v = new Validator();
        if (McpRules.ValidateName(input.Name) is not null) v.Fail("name", Validator.NotValid);
        if (McpRules.ValidateExpiry(input.ExpiresAt, clock.GetUtcNow()) is not null) v.Fail("expires", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<CreatedMcpClient>> Run(Call<NewMcpClient> c)
    {
        var key = McpRules.NewKey();
        var id = Ids.New();
        try
        {
            await c.Tx.ExecAsync("insert into mcp_clients (id, name, key_hash, key_hint, expires_at, user_id) values ($1, $2, $3, $4, $5, $6)", c.Ct, id, c.In.Name.Trim(), AiRules.HashKey(key), AiRules.KeyHint(key), c.In.ExpiresAt, c.UserId);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("name_taken", "A client with this name exists."); }
        await audit.AddAsync(c.Caller.Name, "mcp.client.create", c.Client.Address, c.In.Name.Trim(), c.Ct);
        return new CreatedMcpClient(id, key);
    }
}

public sealed record McpActive(Guid Id, bool Active);

/// <summary>Blocks a client at once (narrowing: no proof). Unblocking is <see cref="UnblockMcpClient"/>. Permission <c>ai.write</c>.</summary>
[NoTool("it cuts a client off the MCP door; a person decides that")]
public sealed class BlockMcpClient(AuditStore audit) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var names = await c.Tx.QueryAsync("update mcp_clients set active = false where id = $1 returning name", r => r.GetString(0), c.Ct, c.In);
        if (names.Count != 1) return Error.NotFound();
        await McpApprovalStore.CancelOfClientAsync(c.Tx, c.In, c.Ct);          // what the client waits for at JulOS is ended after the commit (ApprovalWorker.CancelAsync)
        await McpChatStore.EndOfClientAsync(c.Tx, c.In, c.Ct);
        await audit.AddAsync(c.Caller.Name, "mcp.client.block", c.Client.Address, names[0], c.Ct);
        return new None();
    }
}

/// <summary>Unblocks a client: a loosening, so a dangerous step (AUTH-15), and only for the client's own person (an administrator for a client with none). Permission <c>ai.write</c>.</summary>
[NoTool("it loosens the MCP door (step-up)")]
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

public sealed record NewMcpKey(string Key);

/// <summary>A new key for a client (only for its own person); the old one stops at once and what the client waits for is cancelled. Shown once. A dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it hands out a new key of the MCP door (step-up)")]
public sealed class RekeyMcpClient(AuditStore audit) : Service<Guid, NewMcpKey>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.mcp" };

    protected override async ValueTask<Result<NewMcpKey>> Run(Call<Guid> c)
    {
        var key = McpRules.NewKey();
        var names = await c.Tx.QueryAsync("update mcp_clients set key_hash = $2, key_hint = $3 where id = $1 and (user_id = $4 or (user_id is null and $5)) returning name", r => r.GetString(0), c.Ct, c.In, AiRules.HashKey(key), AiRules.KeyHint(key), c.UserId, c.Caller.Role == Permissions.AdminRole);          // the own person, or an administrator for a client that has none
        if (names.Count != 1) return Error.NotFound();
        await McpApprovalStore.CancelOfClientAsync(c.Tx, c.In, c.Ct);          // the call that waits was made with the old key
        await McpChatStore.EndOfClientAsync(c.Tx, c.In, c.Ct);
        await audit.AddAsync(c.Caller.Name, "mcp.client.rekey", c.Client.Address, names[0], c.Ct);
        return new NewMcpKey(key);
    }
}

/// <summary>Deletes a client (narrowing: no proof); its lines stay in the history by name. Permission <c>ai.write</c>.</summary>
[NoTool("it deletes a client of the MCP door for good")]
public sealed class DeleteMcpClient(AuditStore audit) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var names = await c.Tx.QueryAsync("delete from mcp_clients where id = $1 returning name", r => r.GetString(0), c.Ct, c.In);
        if (names.Count != 1) return Error.NotFound();
        await McpApprovalStore.CancelOfClientAsync(c.Tx, c.In, c.Ct);
        await audit.AddAsync(c.Caller.Name, "mcp.client.delete", c.Client.Address, names[0], c.Ct);
        return new None();
    }
}

/// <summary>Switches the door OFF (narrowing: no proof). On is <see cref="EnableMcp"/>. Permission <c>ai.write</c>.</summary>
[NoTool("it switches the MCP door itself off")]
public sealed class DisableMcp(AuditStore audit) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write");

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        await c.Tx.ExecAsync("update mcp_settings set enabled = false where id", c.Ct);
        await McpApprovalStore.CancelOfClientAsync(c.Tx, null, c.Ct);          // every open request of every client
        await audit.AddAsync(c.Caller.Name, "mcp.disable", c.Client.Address, null, c.Ct);
        return new None();
    }
}

/// <summary>Switches the door ON: a loosening, so a dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it opens the MCP door (step-up)")]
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
[NoTool("it hands a client of the MCP door to a person (step-up, administrators only)")]
public sealed class SetMcpClientPerson(AuditStore audit) : Service<McpClientPerson, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.admin") { StepUp = "ai.mcp" };

    protected override async ValueTask<Result<None>> Run(Call<McpClientPerson> c)
    {
        var people = await c.Tx.QueryAsync("select name from users where id = $1 and state = 'active' and hub_sub is not null", r => r.GetString(0), c.Ct, c.In.UserId);
        if (people.Count != 1) return Error.NotFound();          // the person must be active and linked to the hub
        var names = await c.Tx.QueryAsync("update mcp_clients set user_id = $2 where id = $1 and user_id is null returning name", r => r.GetString(0), c.Ct, c.In.ClientId, c.In.UserId);
        if (names.Count != 1) return Error.NotFound();          // not there, or it has a person already
        await audit.AddAsync(c.Caller.Name, "mcp.client.person", c.Client.Address, names[0] + " -> " + people[0], c.Ct);
        return new None();
    }
}

