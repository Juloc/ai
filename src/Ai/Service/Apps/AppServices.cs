using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;

namespace Ai;

/// <summary>An app with what it used today and this month (tokens, UTC), for the list. The pictures and spoken characters of this month and the tasks the app reports are read for one app only.</summary>
public sealed record AppRow(AiApp App, long DayUsed, long MonthUsed, long MonthImages = 0, long MonthSpeechChars = 0, IReadOnlyList<AppPurpose>? Purposes = null);

/// <summary>A task an app reports (its names come from that app) with the model the administrator chose for it, or null: the app's own.</summary>
public sealed record AppPurpose(string Key, string Kind, string NameDe, string NameEn, string? Model);

/// <summary>What the form of an app says. The key is never part of it.</summary>
public sealed record AppInput(string Name, string[] Allowed, long? DailyTokens, long? MonthlyTokens, int RatePerMinute, bool AllowFiles, string[] Scopes, bool Sensitive, string? FallbackModel);
public sealed record AppChange(Guid Id, AppInput Input);
/// <summary>OrderEmptied: the narrowing took the last entry of the app's order; it gets no model from an order until one is set (the page says so).</summary>
public sealed record AppSaved(bool OrderEmptied);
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
        // a sensitive app (money, documents, health) may not use a provider that is not trusted at all, not only as a fallback
        else if (i.Sensitive && i.Allowed.Any(a => !AiRules.IsTrusted((a ?? "").Trim().Split('/')[0]))) v.Fail("allowed", Validator.NotValid);
        // each limit is its own field, so the form says which one is wrong (a bare "limits" had no field and the page came back with no message)
        if (i.DailyTokens is <= 0) v.Fail("daily", Validator.NotValid);
        if (i.MonthlyTokens is <= 0) v.Fail("monthly", Validator.NotValid);
        else if (i.DailyTokens is { } d && i.MonthlyTokens is { } m && d > m) v.Fail("daily", "limit_order");
        if (i.RatePerMinute is < 1 or > AiRules.MaxRatePerMinute) v.Fail("rate", Validator.OutOfRange);
        if (AiRules.ValidateScopes(i.Scopes).Error is not null) v.Fail("scopes", Validator.NotValid);
        else if (AiRules.ValidateFallback(i.FallbackModel, i.Allowed.Select(a => (a ?? "").Trim()).ToArray(), i.Sensitive) is not null) v.Fail("fallback", Validator.NotValid);
        return v.Error;
    }

        /// <summary>
    /// Whether the change LOOSENS anything (the owner's rule of 2026-12-01): sensitive off, files on, an allowed entry the app did not have, a higher or removed budget, a higher rate, a scope added, a fallback set or changed.
    /// Loosening needs a fresh proof (<see cref="WidenApp"/>); narrowing and neutral changes do not.
    /// </summary>
    public static bool Widens(AiApp old, AppInput n)
    {
        static bool Covered(string[] have, string entry) => have.Contains(entry) || entry.Contains('/') && have.Contains(entry.Split('/')[0]);
        static bool Higher(long? was, long? now) => was is not null && (now is null || now > was);
        return old.Sensitive && !n.Sensitive
            || !old.AllowFiles && n.AllowFiles
            || n.Allowed.Select(a => a.Trim()).Any(a => !Covered(old.Allowed, a))
            || Higher(old.DailyTokens, n.DailyTokens) || Higher(old.MonthlyTokens, n.MonthlyTokens)
            || n.RatePerMinute > old.RatePerMinute
            || n.Scopes.Any(x => !old.Scopes.Contains(x))
            || !string.IsNullOrWhiteSpace(n.FallbackModel) && n.FallbackModel.Trim() != old.FallbackModel;
    }

    public static readonly Error NeedsProof = Error.Forbidden("widening_needs_proof", "This change loosens something and needs the confirmed service.");

    /// <summary>The entries of an order that the app may use: in its allowed list, and for a sensitive app at a trusted provider.</summary>
    public static string[] Order(string[] allowed, bool sensitive, IEnumerable<string> order) =>
        [.. order.Where(m => AiRules.TrySplitModel(m, out var provider, out _) && AiRules.Allows(allowed, m) && (!sensitive || AiRules.IsTrusted(provider)))];

    public static string[] CleanAllowed(AppInput i) => AiRules.ValidateAllowed(i.Allowed, true).Allowed ?? [];
}

/// <summary>The apps with their usage today and this month: ONE statement. Permission <c>ai.read</c>.</summary>
[Tool]
public sealed class ReadApps(TimeProvider time) : Service<None, IReadOnlyList<AppRow>>
{
    // names that apps and other people gave
    public override ServiceInfo Info => new(Op.Read, "ai.read") { ForeignText = true };

    protected override async ValueTask<Result<IReadOnlyList<AppRow>>> Run(Call<None> c)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var rows = await c.Sql.QueryAsync($"""
            select {AiAppStore.Columns}, coalesce(u.day_used, 0), coalesce(u.month_used, 0) from ai_apps
            left join (select app_id, sum(tokens_in + tokens_out) filter (where day = $1) as day_used, sum(tokens_in + tokens_out) as month_used from ai_usage where day >= $2 and day <= $1 group by app_id) u on u.app_id = ai_apps.id
            where not builtin order by lower(name) limit 200
            """, r => new AppRow(AiAppStore.Read(r), r.GetInt64(AiAppStore.ColumnCount), r.GetInt64(AiAppStore.ColumnCount + 1)), c.Ct, today, new DateOnly(today.Year, today.Month, 1));
        return rows;
    }
}

/// <summary>One app. Permission <c>ai.read</c>; null result is a 404.</summary>
[Tool]
public sealed class ReadApp(TimeProvider time) : Service<Guid, AppRow>
{
    // names that apps and other people gave
    public override ServiceInfo Info => new(Op.Read, "ai.read") { ForeignText = true };

    protected override async ValueTask<Result<AppRow>> Run(Call<Guid> c)
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var rows = await c.Sql.QueryAsync($"""
            select {AiAppStore.Columns}, coalesce((select sum(tokens_in + tokens_out) from ai_usage where app_id = ai_apps.id and day = $2), 0),
              coalesce(u.tokens, 0), coalesce(u.images, 0), coalesce(u.chars, 0), p.key, p.kind, p.name_de, p.name_en, p.model from ai_apps
            left join lateral (select sum(tokens_in + tokens_out)::bigint as tokens, sum(images)::bigint as images, sum(speech_chars)::bigint as chars from ai_usage where app_id = ai_apps.id and day >= $3 and day <= $2) u on true
            left join ai_app_purposes p on p.app_id = ai_apps.id and p.listed
            where id = $1 and not builtin order by case p.kind when 'text' then 0 when 'speech' then 1 else 2 end, p.key
            """, r => (Row: new AppRow(AiAppStore.Read(r), r.GetInt64(AiAppStore.ColumnCount), r.GetInt64(AiAppStore.ColumnCount + 1), r.GetInt64(AiAppStore.ColumnCount + 2), r.GetInt64(AiAppStore.ColumnCount + 3)),
                Task: r.IsDBNull(AiAppStore.ColumnCount + 4) ? null : new AppPurpose(r.GetString(AiAppStore.ColumnCount + 4), r.GetString(AiAppStore.ColumnCount + 5), r.GetString(AiAppStore.ColumnCount + 6), r.GetString(AiAppStore.ColumnCount + 7),
                    r.IsDBNull(AiAppStore.ColumnCount + 8) ? null : r.GetString(AiAppStore.ColumnCount + 8))), c.Ct, c.In, today, new DateOnly(today.Year, today.Month, 1));
        return rows.Count > 0 ? rows[0].Row with { Purposes = [.. rows.Where(x => x.Task is not null).Select(x => x.Task!)] } : Error.NotFound();
    }
}

/// <summary>
/// Makes an app with a key. The key is returned ONCE (only its SHA-256 and its last four characters are stored). A dangerous step (AUTH-15): it hands out something that reaches beyond the app. Permission <c>ai.write</c>;
/// the event goes to the security history without the key.
/// </summary>
[NoTool("it gives rights and a key; only the person does that (owner, 22 Dec)")]
public sealed class CreateApp(AuditStore audit, ProviderRegistry registry) : Service<AppInput, CreatedApp>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };

    protected override Error? Validate(AppInput input) => AppRules.Check(input, registry.Get(AiRules.FakeId) is not null);

    protected override async ValueTask<Result<CreatedApp>> Run(Call<AppInput> c)
    {
        var i = c.In;
        var made = await AppWrites.InsertAsync(c.Tx, i, registry.Get(AiRules.FakeId) is not null, c.Ct);
        if (!made.Ok) return made.Error!;
        await audit.AddAsync(c.Caller.Name, "ai.app.create", c.Client.Address, i.Name.Trim() + " scopes=" + string.Join(",", i.Scopes), c.Ct);
        return made.Value;
    }
}

/// <summary>The write of an app's entry, shared by <see cref="UpdateApp"/> and <see cref="WidenApp"/>.</summary>
internal static class AppWrites
{
    /// <summary>Inserts an app with a fresh key; the key is returned once. Conflict when the name exists.</summary>
    public static async ValueTask<Result<CreatedApp>> InsertAsync(SqlTx tx, AppInput i, bool fake, CancellationToken ct)
    {
        var key = AiRules.NewKey();
        var id = Ids.New();
        try
        {
            await tx.ExecAsync("insert into ai_apps (id, name, key_hash, key_hint, allowed, daily_tokens, monthly_tokens, rate_per_minute, allow_files, scopes, sensitive, fallback_model) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)",
                ct, id, i.Name.Trim(), AiRules.HashKey(key), AiRules.KeyHint(key), AiRules.ValidateAllowed(i.Allowed, fake).Allowed!, i.DailyTokens, i.MonthlyTokens, i.RatePerMinute, i.AllowFiles, AiRules.ValidateScopes(i.Scopes).Scopes!, i.Sensitive, string.IsNullOrWhiteSpace(i.FallbackModel) ? null : i.FallbackModel.Trim());
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("name_taken", "An app with this name exists."); }
        return new CreatedApp(id, key);
    }

    /// <summary>Writes the fields of an entry (not the key, not a built-in one). NotFound when there is no such entry, Conflict <c>name_taken</c> when the name exists. keepUnoffered: scopes the entry has that the form does not offer stay.</summary>
    public static async ValueTask<Result<AppSaved>> WriteAsync(SqlTx tx, Guid id, AppInput i, bool fake, bool keepUnoffered, CancellationToken ct)
    {
        try
        {
            var orders = await tx.QueryAsync("update ai_apps set name = $2, allowed = $3, daily_tokens = $4, monthly_tokens = $5, rate_per_minute = $6, allow_files = $7, "
                + "scopes = array(select s from (select unnest($8::text[]) union select s from unnest(scopes) s where $11 and s <> all($12::text[])) u(s) order by array_position($13::text[], s)), sensitive = $9, fallback_model = $10 where id = $1 and not builtin returning model_order", r => r.IsDBNull(0) ? null : r.GetFieldValue<string[]>(0),
                ct, id, i.Name.Trim(), AiRules.ValidateAllowed(i.Allowed, fake).Allowed!, i.DailyTokens, i.MonthlyTokens, i.RatePerMinute, i.AllowFiles, AiRules.ValidateScopes(i.Scopes).Scopes!, i.Sensitive, string.IsNullOrWhiteSpace(i.FallbackModel) ? null : i.FallbackModel.Trim(), keepUnoffered, AiRules.OfferedScopes, AiRules.Scopes);
            if (orders.Count != 1) return Error.NotFound();
            // a narrower list takes what is no longer allowed out of the order with it
            if (orders[0] is not { Length: > 0 } was) return new AppSaved(false);
            var order = AppRules.Order(AiRules.ValidateAllowed(i.Allowed, fake).Allowed!, i.Sensitive, was);
            if (order.Length != was.Length)
            {
                await tx.ExecAsync("update ai_apps set model_order = $2, order_preset = null where id = $1", ct, id, order);
                await AppOrderWrite.ClearChoicesAsync(tx, id, order, ct);
            }
            return new AppSaved(order.Length == 0);
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { return Error.Conflict("name_taken", "An app with this name exists."); }
    }

    public static async ValueTask<Result<AppSaved>> UpdateAsync(Call<AppChange> c, AuditStore audit, bool fake, bool refuseWidening)
    {
        var i = c.In.Input;
        if (refuseWidening)
        {
            var rows = await c.Tx.QueryAsync($"select {AiAppStore.Columns} from ai_apps where id = $1 for update", r => AiAppStore.Read(r), c.Ct, c.In.Id);          // locked: nobody changes the entry between this check and the write
            if (rows.Count != 1) return Error.NotFound();
            if (AppRules.Widens(rows[0], i)) return AppRules.NeedsProof;
        }
        // the page offers only some scopes: a scope it does not offer (notify, bindings) that the entry has is kept; the system door sets all of them (WriteAsync)
        var written = await WriteAsync(c.Tx, c.In.Id, i, fake, keepUnoffered: true, c.Ct);
        if (!written.Ok) return written.Error!;
        await audit.AddAsync(c.Caller.Name, refuseWidening ? "ai.app.edit" : "ai.app.widen", c.Client.Address, i.Name.Trim(), c.Ct);
        return written.Value;
    }
}

/// <summary>Changes name, allowed models, limits, scopes, files, the category and the fallback of an app, but only what does not LOOSEN anything (see <see cref="AppRules.Widens"/>); a loosening is refused with <c>widening_needs_proof</c>. Permission <c>ai.write</c>.</summary>
[Tool]
public sealed class UpdateApp(AuditStore audit, ProviderRegistry registry) : Service<AppChange, AppSaved>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = true };
    protected override Error? Validate(AppChange input) => AppRules.Check(input.Input, registry.Get(AiRules.FakeId) is not null);
    protected override ValueTask<Result<AppSaved>> Run(Call<AppChange> c) => AppWrites.UpdateAsync(c, audit, registry.Get(AiRules.FakeId) is not null, refuseWidening: true);
}

/// <summary>The same change when it loosens something: a dangerous step (AUTH-15), it runs only with a proof of the last five minutes. Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class WidenApp(AuditStore audit, ProviderRegistry registry) : Service<AppChange, AppSaved>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };
    protected override Error? Validate(AppChange input) => AppRules.Check(input.Input, registry.Get(AiRules.FakeId) is not null);
    protected override ValueTask<Result<AppSaved>> Run(Call<AppChange> c) => AppWrites.UpdateAsync(c, audit, registry.Get(AiRules.FakeId) is not null, refuseWidening: false);
}

/// <summary>Blocks an app at once (narrowing: no proof); unblocking it loosens and is <see cref="UnblockApp"/>. Permission <c>ai.write</c>.</summary>
[Tool]
public sealed class SetAppActive(AuditStore audit) : Service<AppActive, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = true };

    protected override async ValueTask<Result<None>> Run(Call<AppActive> c) => c.In.Active ? AppRules.NeedsProof : await AppActiveWrite.Run(c, audit);
}

/// <summary>Unblocks an app: a loosening, so a dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class UnblockApp(AuditStore audit) : Service<AppActive, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };

    protected override async ValueTask<Result<None>> Run(Call<AppActive> c) => c.In.Active ? await AppActiveWrite.Run(c, audit) : AppRules.NeedsProof;
}

internal static class AppActiveWrite
{
    public static async ValueTask<Result<None>> Run(Call<AppActive> c, AuditStore audit)
    {
        var names = await c.Tx.QueryAsync("update ai_apps set active = $2, ended_by_connect = false where id = $1 and not builtin returning name", r => r.GetString(0), c.Ct, c.In.Id, c.In.Active);
        if (names.Count != 1) return Error.NotFound();
        await audit.AddAsync(c.Caller.Name, c.In.Active ? "ai.app.unblock" : "ai.app.block", c.Client.Address, names[0], c.Ct);
        return new None();
    }
}

/// <summary>A new key for an app; the old one stops working at once. Shown once. A dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it hands out a key; only the person does that (owner, 22 Dec)")]
public sealed class RotateAppKey(AuditStore audit) : Service<Guid, NewKey>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };

    protected override async ValueTask<Result<NewKey>> Run(Call<Guid> c)
    {
        var key = AiRules.NewKey();
        var names = await c.Tx.QueryAsync("update ai_apps set key_hash = $2, key_hint = $3 where id = $1 and not builtin returning name", r => r.GetString(0), c.Ct, c.In, AiRules.HashKey(key), AiRules.KeyHint(key));
        if (names.Count != 1) return Error.NotFound();
        await audit.AddAsync(c.Caller.Name, "ai.app.key", c.Client.Address, names[0], c.Ct);
        return new NewKey(key);
    }
}

/// <summary>Deletes an app with its usage (the rows go with it). A dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it deletes an app (step-up)")]
public sealed class DeleteApp(AuditStore audit) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var names = await c.Tx.QueryAsync("delete from ai_apps where id = $1 and not builtin returning name", r => r.GetString(0), c.Ct, c.In);
        if (names.Count != 1) return Error.NotFound();
        await audit.AddAsync(c.Caller.Name, "ai.app.delete", c.Client.Address, names[0], c.Ct);
        return new None();
    }
}
