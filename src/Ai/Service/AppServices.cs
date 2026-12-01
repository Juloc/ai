using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;

namespace Ai;

/// <summary>An app with what it used today and this month (tokens, UTC), for the list.</summary>
public sealed record AppRow(AiApp App, long DayUsed, long MonthUsed);

/// <summary>What the form of an app says. The key is never part of it.</summary>
public sealed record AppInput(string Name, string[] Allowed, long? DailyTokens, long? MonthlyTokens, int RatePerMinute, bool AllowFiles, string[] Scopes, bool Sensitive, string? FallbackModel);
public sealed record AppChange(Guid Id, AppInput Input);
public sealed record AppActive(Guid Id, bool Active);
public sealed record CreatedApp(Guid Id, string Key);
public sealed record NewKey(string Key);

/// <summary>The checks of an app, in one place (the fields are named as the form names them, so every wrong one shows at once, FORM-02).</summary>
public static class AppRules
{
    public static Error? Check(AppInput i, bool fakeEnabled)
    {
        var v = new Validator();
        if (AiRules.ValidateName(i.Name) is not null) v.Fail("name", Validator.NotValid);
        if (AiRules.ValidateAllowed(i.Allowed, fakeEnabled).Error is not null) v.Fail("allowed", Validator.NotValid);
        if (AiRules.ValidateLimits(i.DailyTokens, i.MonthlyTokens, i.RatePerMinute) is not null) v.Fail("limits", Validator.NotValid);
        if (AiRules.ValidateScopes(i.Scopes).Error is not null) v.Fail("scopes", Validator.NotValid);
        else if (AiRules.ValidateFallback(i.FallbackModel, i.Allowed.Select(a => a.Trim()).ToArray(), i.Sensitive) is not null) v.Fail("fallback", Validator.NotValid);
        return v.Error;
    }

    public static string[] CleanAllowed(AppInput i) => AiRules.ValidateAllowed(i.Allowed, true).Allowed ?? [];
}

/// <summary>The apps with their usage today and this month: ONE statement. Permission <c>ai.read</c>.</summary>
public sealed class ReadApps(TimeProvider time) : Service<None, IReadOnlyList<AppRow>>
{
    public override ServiceInfo Info => new(Op.Read, "ai.read");

    protected override async ValueTask<Result<IReadOnlyList<AppRow>>> Run(Call<None> c)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var rows = await c.Sql.QueryAsync($"""
            select {AiAppStore.Columns}, coalesce(u.day_used, 0), coalesce(u.month_used, 0) from ai_apps
            left join (select app_id, sum(tokens_in + tokens_out) filter (where day = $1) as day_used, sum(tokens_in + tokens_out) as month_used from ai_usage where day >= $2 and day <= $1 group by app_id) u on u.app_id = ai_apps.id
            order by lower(name) limit 200
            """, r => new AppRow(AiAppStore.Read(r), r.GetInt64(14), r.GetInt64(15)), c.Ct, today, new DateOnly(today.Year, today.Month, 1));
        return rows;
    }
}

/// <summary>One app. Permission <c>ai.read</c>; null result is a 404.</summary>
public sealed class ReadApp(TimeProvider time) : Service<Guid, AppRow>
{
    public override ServiceInfo Info => new(Op.Read, "ai.read");

    protected override async ValueTask<Result<AppRow>> Run(Call<Guid> c)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var rows = await c.Sql.QueryAsync($"""
            select {AiAppStore.Columns}, coalesce((select sum(tokens_in + tokens_out) from ai_usage where app_id = ai_apps.id and day = $2), 0),
              coalesce((select sum(tokens_in + tokens_out) from ai_usage where app_id = ai_apps.id and day >= $3 and day <= $2), 0) from ai_apps where id = $1
            """, r => new AppRow(AiAppStore.Read(r), r.GetInt64(14), r.GetInt64(15)), c.Ct, c.In, today, new DateOnly(today.Year, today.Month, 1));
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}

/// <summary>
/// Makes an app with a key. The key is returned ONCE (only its SHA-256 and its last four characters are stored). A dangerous step (AUTH-15): it hands out something that reaches beyond the app. Permission <c>ai.write</c>;
/// the event goes to the security history without the key.
/// </summary>
public sealed class CreateApp(AuditStore audit, ProviderRegistry registry) : Service<AppInput, CreatedApp>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };

    protected override Error? Validate(AppInput input) => AppRules.Check(input, registry.Get(AiRules.FakeId) is not null);

    protected override async ValueTask<Result<CreatedApp>> Run(Call<AppInput> c)
    {
        var i = c.In;
        var key = AiRules.NewKey();
        var id = Ids.New();
        var allowed = AiRules.ValidateAllowed(i.Allowed, registry.Get(AiRules.FakeId) is not null).Allowed!;
        try
        {
            await c.Tx.ExecAsync("insert into ai_apps (id, name, key_hash, key_hint, allowed, daily_tokens, monthly_tokens, rate_per_minute, allow_files, scopes, sensitive, fallback_model) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)",
                c.Ct, id, i.Name.Trim(), AiRules.HashKey(key), AiRules.KeyHint(key), allowed, i.DailyTokens, i.MonthlyTokens, i.RatePerMinute, i.AllowFiles, AiRules.ValidateScopes(i.Scopes).Scopes!, i.Sensitive, string.IsNullOrWhiteSpace(i.FallbackModel) ? null : i.FallbackModel.Trim());
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("name_taken", "An app with this name exists."); }
        await audit.AddAsync(c.Caller.Name, "ai.app.create", c.Client.Address, i.Name.Trim() + " scopes=" + string.Join(",", i.Scopes), c.Ct);
        return new CreatedApp(id, key);
    }
}

/// <summary>Changes name, allowed models, limits, scopes, files, the category and the fallback of an app; not its key. Permission <c>ai.write</c>.</summary>
public sealed class UpdateApp(AuditStore audit, ProviderRegistry registry) : Service<AppChange, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write");

    protected override Error? Validate(AppChange input) => AppRules.Check(input.Input, registry.Get(AiRules.FakeId) is not null);

    protected override async ValueTask<Result<None>> Run(Call<AppChange> c)
    {
        var i = c.In.Input;
        var allowed = AiRules.ValidateAllowed(i.Allowed, registry.Get(AiRules.FakeId) is not null).Allowed!;
        try
        {
            var n = await c.Tx.ExecAsync("update ai_apps set name = $2, allowed = $3, daily_tokens = $4, monthly_tokens = $5, rate_per_minute = $6, allow_files = $7, scopes = $8, sensitive = $9, fallback_model = $10 where id = $1",
                c.Ct, c.In.Id, i.Name.Trim(), allowed, i.DailyTokens, i.MonthlyTokens, i.RatePerMinute, i.AllowFiles, AiRules.ValidateScopes(i.Scopes).Scopes!, i.Sensitive, string.IsNullOrWhiteSpace(i.FallbackModel) ? null : i.FallbackModel.Trim());
            if (n != 1) return Error.NotFound();
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("name_taken", "An app with this name exists."); }
        await audit.AddAsync(c.Caller.Name, "ai.app.edit", c.Client.Address, i.Name.Trim(), c.Ct);
        return new None();
    }
}

/// <summary>Blocks or unblocks an app at once. Permission <c>ai.write</c>.</summary>
public sealed class SetAppActive(AuditStore audit) : Service<AppActive, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write");

    protected override async ValueTask<Result<None>> Run(Call<AppActive> c)
    {
        var names = await c.Tx.QueryAsync("update ai_apps set active = $2 where id = $1 returning name", r => r.GetString(0), c.Ct, c.In.Id, c.In.Active);
        if (names.Count != 1) return Error.NotFound();
        await audit.AddAsync(c.Caller.Name, c.In.Active ? "ai.app.unblock" : "ai.app.block", c.Client.Address, names[0], c.Ct);
        return new None();
    }
}

/// <summary>A new key for an app; the old one stops working at once. Shown once. A dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
public sealed class RotateAppKey(AuditStore audit) : Service<Guid, NewKey>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };

    protected override async ValueTask<Result<NewKey>> Run(Call<Guid> c)
    {
        var key = AiRules.NewKey();
        var names = await c.Tx.QueryAsync("update ai_apps set key_hash = $2, key_hint = $3 where id = $1 returning name", r => r.GetString(0), c.Ct, c.In, AiRules.HashKey(key), AiRules.KeyHint(key));
        if (names.Count != 1) return Error.NotFound();
        await audit.AddAsync(c.Caller.Name, "ai.app.key", c.Client.Address, names[0], c.Ct);
        return new NewKey(key);
    }
}

/// <summary>Deletes an app with its usage (the rows go with it). A dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
public sealed class DeleteApp(AuditStore audit) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var names = await c.Tx.QueryAsync("delete from ai_apps where id = $1 returning name", r => r.GetString(0), c.Ct, c.In);
        if (names.Count != 1) return Error.NotFound();
        await audit.AddAsync(c.Caller.Name, "ai.app.delete", c.Client.Address, names[0], c.Ct);
        return new None();
    }
}
