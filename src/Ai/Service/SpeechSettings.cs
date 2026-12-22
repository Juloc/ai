using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;

namespace Ai;

// Who may speak and whether paid voices are used (docs/GATEWAY.md, "Speech"). No page yet. As with every limit: what only tightens is a plain write, what loosens is a second service with a proof (AUTH-15).

/// <summary>The speech limits of an app in characters. Month null: the app may not speak (then there is no day limit either).</summary>
public sealed record AppSpeech(Guid Id, long? DayChars, long? MonthChars);

internal static class AppSpeechWrite
{
    private const long Most = 1_000_000_000_000;

    public static Error? Check(AppSpeech i)
    {
        var v = new Validator();
        if (i.MonthChars is <= 0 or > Most) v.Fail("speechMonth", Validator.NotValid);
        if (i.DayChars is <= 0 or > Most) v.Fail("speechDay", Validator.NotValid);
        else if (i.DayChars is { } d && (i.MonthChars is not { } m || d > m)) v.Fail("speechDay", "limit_order");
        return v.Error;
    }

    /// <summary>First allowing, a higher month limit, or a higher or removed day limit. Taking speech away altogether only tightens.</summary>
    private static bool Widens(long? oldDay, long? oldMonth, AppSpeech n) =>
        n.MonthChars is { } month && (oldMonth is not { } was || month > was || oldDay is { } day && (n.DayChars is null || n.DayChars > day));

    public static async ValueTask<Result<None>> Run(Call<AppSpeech> c, AuditStore audit, bool refuseWidening)
    {
        var old = await c.Tx.QueryAsync($"select {AiAppStore.Columns} from ai_apps where id = $1 and not builtin for update", r => AiAppStore.Read(r), c.Ct, c.In.Id);
        if (old.Count != 1) return Error.NotFound();
        if (refuseWidening && Widens(old[0].SpeechDayChars, old[0].SpeechMonthChars, c.In)) return AppRules.NeedsProof;
        await c.Tx.ExecAsync("update ai_apps set speech_day_chars = $2, speech_month_chars = $3 where id = $1", c.Ct, c.In.Id, c.In.DayChars, c.In.MonthChars);
        await audit.AddAsync(c.Caller.Name, refuseWidening ? "ai.app.speech" : "ai.app.speech.widen", c.Client.Address,
            old[0].Name + " day=" + (c.In.DayChars?.ToString() ?? "-") + " month=" + (c.In.MonthChars?.ToString() ?? "-"), c.Ct);
        return new None();
    }
}

/// <summary>Sets the speech limits of an app, only what does not loosen (else <c>widening_needs_proof</c>). Permission <c>ai.write</c>.</summary>
[NoTool("it changes the limits of an app")]
public sealed class SetAppSpeech(AuditStore audit) : Service<AppSpeech, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write");
    protected override Error? Validate(AppSpeech input) => AppSpeechWrite.Check(input);
    protected override ValueTask<Result<None>> Run(Call<AppSpeech> c) => AppSpeechWrite.Run(c, audit, refuseWidening: true);
}

/// <summary>The same when it loosens: a dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it lets an app speak, or speak more (step-up)")]
public sealed class WidenAppSpeech(AuditStore audit) : Service<AppSpeech, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };
    protected override Error? Validate(AppSpeech input) => AppSpeechWrite.Check(input);
    protected override ValueTask<Result<None>> Run(Call<AppSpeech> c) => AppSpeechWrite.Run(c, audit, refuseWidening: false);
}

internal static class PaidSpeechWrite
{
    public static async ValueTask<Result<None>> Run(Call<bool> c, AuditStore audit)
    {
        await c.Tx.ExecAsync("update ai_settings set paid_speech = $1 where id", c.Ct, c.In);
        await audit.AddAsync(c.Caller.Name, c.In ? "ai.speech.paid_on" : "ai.speech.paid_off", c.Client.Address, "", c.Ct);
        return new None();
    }
}

/// <summary>Switches paid voices off; switching on is <see cref="WidenPaidSpeech"/>. Permission <c>ai.write</c>.</summary>
[NoTool("it changes whether paid voices are used")]
public sealed class SetPaidSpeech(AuditStore audit) : Service<bool, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write");
    protected override async ValueTask<Result<None>> Run(Call<bool> c) => c.In ? AppRules.NeedsProof : await PaidSpeechWrite.Run(c, audit);
}

/// <summary>Switches paid voices on (they cost money): a dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it lets paid voices be used (step-up)")]
public sealed class WidenPaidSpeech(AuditStore audit) : Service<bool, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.switch" };
    protected override ValueTask<Result<None>> Run(Call<bool> c) => PaidSpeechWrite.Run(c, audit);
}
