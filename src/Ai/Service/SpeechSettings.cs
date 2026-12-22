using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Ai;

// Who may speak and whether paid voices are used (docs/GATEWAY.md, "Speech"). No page yet. The rule of the limits is the one of UnitLimit.

/// <summary>The speech limits of an app in characters. Month null: the app may not speak (then there is no day limit either).</summary>
public sealed record AppSpeech(Guid Id, long? DayChars, long? MonthChars);

internal static class AppSpeechWrite
{
    public static readonly UnitLimit Limit = new("speechDay", "speechMonth", "update ai_apps set speech_day_chars = $2, speech_month_chars = $3 where id = $1", "ai.app.speech", a => (a.SpeechDayChars, a.SpeechMonthChars));
}

/// <summary>Sets the speech limits of an app, only what does not loosen (else <c>widening_needs_proof</c>). Permission <c>ai.write</c>.</summary>
[Tool]
public sealed class SetAppSpeech(AuditStore audit) : Service<AppSpeech, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous };
    protected override Error? Validate(AppSpeech input) => AppSpeechWrite.Limit.Check(input.DayChars, input.MonthChars);
    protected override ValueTask<Result<None>> Run(Call<AppSpeech> c) => AppSpeechWrite.Limit.WriteAsync(c, c.In.Id, c.In.DayChars, c.In.MonthChars, audit, refuseWidening: true);
}

/// <summary>The same when it loosens: a dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class WidenAppSpeech(AuditStore audit) : Service<AppSpeech, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };
    protected override Error? Validate(AppSpeech input) => AppSpeechWrite.Limit.Check(input.DayChars, input.MonthChars);
    protected override ValueTask<Result<None>> Run(Call<AppSpeech> c) => AppSpeechWrite.Limit.WriteAsync(c, c.In.Id, c.In.DayChars, c.In.MonthChars, audit, refuseWidening: false);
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
[Tool]
public sealed class SetPaidSpeech(AuditStore audit) : Service<bool, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous };
    protected override async ValueTask<Result<None>> Run(Call<bool> c) => c.In ? AppRules.NeedsProof : await PaidSpeechWrite.Run(c, audit);
}

/// <summary>Switches paid voices on (they cost money): a dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class WidenPaidSpeech(AuditStore audit) : Service<bool, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.switch" };
    protected override ValueTask<Result<None>> Run(Call<bool> c) => PaidSpeechWrite.Run(c, audit);
}
