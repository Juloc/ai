using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;

namespace Ai;

// /api/system/apps: the owner's centre (JulOS) makes, changes and removes app entries with a key of connect that has the right apps.manage (the base's granting half, ConnectedApps). These services are of the area Door: they run only after that check passed
// (SystemRoutes marks the request), they get no caller; the audit names the managing app. Rules of this door (docs/GATEWAY.md, "The system door"):
//  - the key of an entry is returned ONCE, on create; a change never touches a key;
//  - an entry of the gateway never carries apps.manage (it is not a right of an entry): the key of the centre is a connection, not an entry, so it cannot be changed or removed here;
//  - a change that loosens needs no proof here: the proof was given at the centre by the owner (the centre asks for it); the audit says so by the event name.

/// <summary>The name of the connected app that manages and the entry the call is about.</summary>
public sealed record SystemAppCall(string By, Guid? Id, AppInput? Input);

public static class SystemAppRules
{
    /// <summary>The checks of the door: the rules of an app (AppRules) and no apps.manage scope for what this door makes.</summary>
    public static Error? Check(AppInput i, bool fake) =>
        i.Scopes.Contains(AiRules.ManageScope) ? Error.Invalid("bad_scopes", "apps.manage cannot be given through this door.") : AppRules.Check(i, fake);
}

/// <summary>POST /api/system/apps: makes an entry and returns its key once.</summary>
public sealed class SystemCreateApp(AuditStore audit, ProviderRegistry registry) : Service<SystemAppCall, CreatedApp>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);
    protected override Error? Validate(SystemAppCall input) => input.Input is null ? Error.Invalid("bad_request", "The body is missing.") : SystemAppRules.Check(input.Input, registry.Get(AiRules.FakeId) is not null);

    protected override async ValueTask<Result<CreatedApp>> Run(Call<SystemAppCall> c)
    {
        var made = await AppWrites.InsertAsync(c.Tx, c.In.Input!, registry.Get(AiRules.FakeId) is not null, c.Ct);
        if (!made.Ok) return made.Error!;
        await audit.AddAsync("system:" + c.In.By, "ai.app.create", null, c.In.Input!.Name.Trim() + " scopes=" + string.Join(",", c.In.Input.Scopes), c.Ct);
        return made.Value;
    }
}

/// <summary>PUT /api/system/apps/{id}: changes an entry (not its key).</summary>
public sealed class SystemChangeApp(AuditStore audit, ProviderRegistry registry) : Service<SystemAppCall, None>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);
    protected override Error? Validate(SystemAppCall input) => input.Input is null ? Error.Invalid("bad_request", "The body is missing.") : SystemAppRules.Check(input.Input, registry.Get(AiRules.FakeId) is not null);

    protected override async ValueTask<Result<None>> Run(Call<SystemAppCall> c)
    {
        var scopes = await c.Tx.QueryAsync("select scopes from ai_apps where id = $1 and not builtin", r => r.GetFieldValue<string[]>(0), c.Ct, c.In.Id!.Value);
        if (scopes.Count != 1) return Error.NotFound();
        var i = c.In.Input!;
        try
        {
            await c.Tx.ExecAsync("update ai_apps set name = $2, allowed = $3, daily_tokens = $4, monthly_tokens = $5, rate_per_minute = $6, allow_files = $7, scopes = $8, sensitive = $9, fallback_model = $10 where id = $1 and not builtin",
                c.Ct, c.In.Id.Value, i.Name.Trim(), AiRules.ValidateAllowed(i.Allowed, registry.Get(AiRules.FakeId) is not null).Allowed!, i.DailyTokens, i.MonthlyTokens, i.RatePerMinute, i.AllowFiles, AiRules.ValidateScopes(i.Scopes).Scopes!, i.Sensitive, string.IsNullOrWhiteSpace(i.FallbackModel) ? null : i.FallbackModel.Trim());
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("name_taken", "An app with this name exists."); }
        await audit.AddAsync("system:" + c.In.By, "ai.app.edit.system", null, i.Name.Trim(), c.Ct);
        return new None();
    }
}

/// <summary>DELETE /api/system/apps/{id}: removes an entry with its usage.</summary>
public sealed class SystemRemoveApp(AuditStore audit) : Service<SystemAppCall, None>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<None>> Run(Call<SystemAppCall> c)
    {
        var rows = await c.Tx.QueryAsync("select name, scopes from ai_apps where id = $1 and not builtin", r => (r.GetString(0), r.GetFieldValue<string[]>(1)), c.Ct, c.In.Id!.Value);
        if (rows.Count != 1) return Error.NotFound();
        await c.Tx.ExecAsync("delete from ai_apps where id = $1 and not builtin", c.Ct, c.In.Id.Value);
        await audit.AddAsync("system:" + c.In.By, "ai.app.delete.system", null, rows[0].Item1, c.Ct);
        return new None();
    }
}
