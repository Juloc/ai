using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;

namespace Ai;

// The limits of an app that are counted in units of their own (speech in characters, pictures in pieces) follow one rule. As with every limit: what only tightens is a plain write, what loosens is a second service with a proof (AUTH-15).

/// <summary>
/// One kind of such limit. The field names are those of the validation, Update writes day and month (parameters: id, day, month), Audit is the event (with ".widen" when it may loosen), Old reads the limits an app has.
/// Month null: not allowed (then there is no day limit either).
/// </summary>
internal sealed record UnitLimit(string DayField, string MonthField, string Update, string Audit, Func<AiApp, (long? Day, long? Month)> Old)
{
    private const long Most = 1_000_000_000_000;

    public Error? Check(long? day, long? month)
    {
        var v = new Validator();
        Check(v, day, month);
        return v.Error;
    }

    /// <summary>The same into a validator shared with other fields, so every wrong one shows at once.</summary>
    public void Check(Validator v, long? day, long? month)
    {
        if (month is <= 0 or > Most) v.Fail(MonthField, Validator.NotValid);
        if (day is <= 0 or > Most) v.Fail(DayField, Validator.NotValid);
        else if (day is { } d && (month is not { } m || d > m)) v.Fail(DayField, "limit_order");
    }

    /// <summary>First allowing, a higher month limit, or a higher or removed day limit. Taking it away altogether only tightens.</summary>
    public static bool Widens((long? Day, long? Month) old, long? day, long? month) =>
        month is { } now && (old.Month is not { } was || now > was || old.Day is { } oldDay && (day is null || day > oldDay));

    public async ValueTask<Result<None>> WriteAsync<T>(Call<T> c, Guid id, long? day, long? month, AuditStore audit, bool refuseWidening)
    {
        var old = await c.Tx.QueryAsync($"select {AiAppStore.Columns} from ai_apps where id = $1 and not builtin for update", r => AiAppStore.Read(r), c.Ct, id);
        if (old.Count != 1) return Error.NotFound();
        var widens = Widens(Old(old[0]), day, month);
        if (refuseWidening && widens) return AppRules.NeedsProof;
        if (Old(old[0]) == (day, month)) return new None();          // nothing changes, nothing is written
        await c.Tx.ExecAsync(Update, c.Ct, id, day, month);
        await audit.AddAsync(c.Caller.Name, widens ? Audit + ".widen" : Audit, c.Client.Address,
            old[0].Name + " day=" + (day?.ToString() ?? "-") + " month=" + (month?.ToString() ?? "-"), c.Ct);
        return new None();
    }
}
