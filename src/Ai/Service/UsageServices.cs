using System.Text.Json.Serialization;
using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Ai;

public sealed record UsageRow(DateOnly Day, string App, string Provider, string Model, int Requests, int Ok, int Failed, int Aborted, long TokensIn, long TokensOut, int FallbackRequests = 0);
/// <summary>The label is cut to its first 8 characters HERE: the rest of the person label never leaves the database.</summary>
public sealed record PersonUsage(string Label, int Requests, long TokensToday, long TokensMonth, bool IsName = false);
public sealed record UsageView(IReadOnlyList<UsageRow> Rows, IReadOnlyList<PersonUsage> Persons,
    [property: JsonPropertyName("personDayTokenLimit")] long? PersonDayTokens, [property: JsonPropertyName("personMonthTokenLimit")] long? PersonMonthTokens);
public sealed record PersonLimits(long? DayTokens, long? MonthTokens);

/// <summary>The usage of the last <c>days</c> (1 to 400) per day, app, provider and model, and the usage per person across all apps (the first 8 characters of the label only), with the limits per person. ONE batch. Permission <c>ai.read</c>.</summary>
[Tool(Main = true)]
public sealed class ReadUsage(TimeProvider time) : Service<int, UsageView>
{
    // names of apps and of other people
    public override ServiceInfo Info => new(Op.Read, "ai.read") { ForeignText = true };

    protected override async ValueTask<Result<UsageView>> Run(Call<int> c)
    {
        var days = Math.Clamp(c.In, 1, 400);
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var batch = c.Sql.Batch();
        var rows = batch.Add("""
            select u.day, a.name, u.provider, u.model, u.requests, u.ok, u.failed, u.aborted, u.tokens_in, u.tokens_out, u.fallback_requests from ai_usage u join ai_apps a on a.id = u.app_id
            where u.day > $1 order by u.day desc, a.name, u.provider, u.model limit 100
            """, r => new UsageRow(r.GetFieldValue<DateOnly>(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetInt32(7), r.GetInt64(8), r.GetInt64(9), r.GetInt32(10)), today.AddDays(-days));
        // the row filter takes the last N days and the whole month, so the month column does not shrink with N
        var persons = batch.Add("""
            select person, coalesce(sum(requests) filter (where day > $1), 0), coalesce(sum(tokens_in + tokens_out) filter (where day = $2), 0), coalesce(sum(tokens_in + tokens_out) filter (where day >= $3), 0)
            from ai_usage_person where day > $1 or day >= $3 group by person
            order by 4 desc, sum(tokens_in + tokens_out) desc limit 50
            """, r => new PersonUsage(r.GetString(0), (int)r.GetInt64(1), r.GetInt64(2), r.GetInt64(3)), today.AddDays(-days), today, new DateOnly(today.Year, today.Month, 1));
        // the chat books a person under a label made from the person's id: the names of the people of this app tell which label is whose
        var users = batch.Add("select id, name from users", r => (Id: r.GetGuid(0), Name: r.GetString(1)));
        var limits = batch.Add("select person_day_tokens, person_month_tokens from ai_settings where id", r => (r.IsDBNull(0) ? (long?)null : r.GetInt64(0), r.IsDBNull(1) ? (long?)null : r.GetInt64(1)));
        await batch.RunAsync(c.Ct);
        var names = users.Items.ToDictionary(u => ChatRules.PersonLabel(u.Id), u => u.Name);
        // the full label is never shown: the name of a person of this app, else its first 8 characters (the person is gone, or the label is an app's own)
        var shown = persons.Items.Select(p => names.TryGetValue(p.Label, out var name) ? p with { Label = name, IsName = true } : p with { Label = p.Label[..Math.Min(8, p.Label.Length)] });
        return new UsageView(rows.Items, [.. shown], limits.Items[0].Item1, limits.Items[0].Item2);
    }
}

/// <summary>The checks and the write of the limits per person, shared by <see cref="SavePersonLimits"/> and <see cref="WidenPersonLimits"/>.</summary>
internal static class PersonLimitsWrite
{
    public static Error? Check(PersonLimits input)
    {
        var v = new Validator();
        var (day, dp) = AiRules.ValidatePersonLimit(input.DayTokens);
        var (month, mp) = AiRules.ValidatePersonLimit(input.MonthTokens);
        if (dp is not null) v.Fail("day", Validator.NotValid);
        if (mp is not null) v.Fail("month", Validator.NotValid);
        if (day is { } d && month is { } m && d > m) v.Fail("day", Validator.OutOfRange);
        return v.Error;
    }

    /// <summary>Whether the new limit loosens: a limit was set and the new one is higher or gone (the same rule as for the budgets of an app).</summary>
    public static bool Loosens(long? was, long? now) => was is not null && (now is null || now > was);

    public static async ValueTask<Result<None>> Run(Call<PersonLimits> c, AuditStore audit, bool refuseWidening)
    {
        var day = AiRules.ValidatePersonLimit(c.In.DayTokens).Limit;
        var month = AiRules.ValidatePersonLimit(c.In.MonthTokens).Limit;
        if (refuseWidening)
        {
            var now = await c.Tx.QueryAsync("select person_day_tokens, person_month_tokens from ai_settings where id for update", r => (Day: r.IsDBNull(0) ? (long?)null : r.GetInt64(0), Month: r.IsDBNull(1) ? (long?)null : r.GetInt64(1)), c.Ct);
            if (now.Count == 1 && (Loosens(now[0].Day, day) || Loosens(now[0].Month, month))) return AppRules.NeedsProof;
        }
        await c.Tx.ExecAsync("update ai_settings set person_day_tokens = $1, person_month_tokens = $2 where id", c.Ct, day, month);
        await audit.AddAsync(c.Caller.Name, "ai.person.limits", c.Client.Address, $"day={day?.ToString() ?? "-"} month={month?.ToString() ?? "-"}", c.Ct);
        return new None();
    }
}

/// <summary>The limits of tokens per person and day and month across all apps; 0 or empty is no limit; the limit per day may not be larger than the one per month. Only what does not LOOSEN (a higher or removed limit is <see cref="WidenPersonLimits"/>). Permission <c>ai.write</c>.</summary>
[Tool]
public sealed class SavePersonLimits(AuditStore audit) : Service<PersonLimits, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = false };
    protected override Error? Validate(PersonLimits input) => PersonLimitsWrite.Check(input);
    protected override ValueTask<Result<None>> Run(Call<PersonLimits> c) => PersonLimitsWrite.Run(c, audit, refuseWidening: true);
}

/// <summary>The same when it loosens (a higher or removed limit per person): a dangerous step (AUTH-15), it runs only with a proof of the last five minutes. Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class WidenPersonLimits(AuditStore audit) : Service<PersonLimits, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.person" };
    protected override Error? Validate(PersonLimits input) => PersonLimitsWrite.Check(input);
    protected override ValueTask<Result<None>> Run(Call<PersonLimits> c) => PersonLimitsWrite.Run(c, audit, refuseWidening: false);
}
