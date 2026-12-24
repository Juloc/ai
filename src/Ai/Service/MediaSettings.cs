using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Ai;

// The app page saves picture and speech limits with one button, so both kinds are written in ONE transaction. The rule of each kind is UnitLimit; the tools stay set_app_images and set_app_speech.

/// <summary>Both kinds of limits of an app. A month limit of null takes the right away.</summary>
public sealed record AppMedia(Guid Id, long? DayImages, long? MonthImages, long? DayChars, long? MonthChars);

internal static class AppMediaWrite
{
    public static Error? Check(AppMedia i)
    {
        var v = new Validator();
        AppImagesWrite.Limit.Check(v, i.DayImages, i.MonthImages);
        AppSpeechWrite.Limit.Check(v, i.DayChars, i.MonthChars);
        return v.Error;
    }

    /// <summary>Whether either kind loosens (the page picks the service with this; the plain service refuses again by itself).</summary>
    public static bool Widens(AiApp old, AppMedia i) =>
        UnitLimit.Widens(AppImagesWrite.Limit.Old(old), i.DayImages, i.MonthImages) || UnitLimit.Widens(AppSpeechWrite.Limit.Old(old), i.DayChars, i.MonthChars);

    public static async ValueTask<Result<None>> Run(Call<AppMedia> c, AuditStore audit, bool refuseWidening)
    {
        var i = c.In;
        var pictures = await AppImagesWrite.Limit.WriteAsync(c, i.Id, i.DayImages, i.MonthImages, audit, refuseWidening);
        if (!pictures.Ok) return pictures;
        return await AppSpeechWrite.Limit.WriteAsync(c, i.Id, i.DayChars, i.MonthChars, audit, refuseWidening);          // a refusal here takes the first write back with it
    }
}

/// <summary>Sets the picture and speech limits of an app, only what does not loosen (else <c>widening_needs_proof</c>). Permission <c>ai.write</c>.</summary>
[NoTool("the tools for this are set_app_images and set_app_speech")]
public sealed class SetAppMedia(AuditStore audit) : Service<AppMedia, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous };
    protected override Error? Validate(AppMedia input) => AppMediaWrite.Check(input);
    protected override ValueTask<Result<None>> Run(Call<AppMedia> c) => AppMediaWrite.Run(c, audit, refuseWidening: true);
}

/// <summary>The same when it loosens: a dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class WidenAppMedia(AuditStore audit) : Service<AppMedia, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };
    protected override Error? Validate(AppMedia input) => AppMediaWrite.Check(input);
    protected override ValueTask<Result<None>> Run(Call<AppMedia> c) => AppMediaWrite.Run(c, audit, refuseWidening: false);
}
