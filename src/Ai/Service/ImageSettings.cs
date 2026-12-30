using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Ai;

// Who may order pictures (docs/GATEWAY.md, "Pictures"). Loosening goes through WidenAppMedia (the app page); the rule is the one of UnitLimit.

/// <summary>The picture limits of an app in pieces. Month null: the app may not order pictures (then there is no day limit either).</summary>
public sealed record AppImages(Guid Id, long? DayImages, long? MonthImages);

internal static class AppImagesWrite
{
    public static readonly UnitLimit Limit = new("imageDay", "imageMonth", "update ai_apps set image_day = $2, image_month = $3 where id = $1", "ai.app.images", a => (a.ImageDay, a.ImageMonth));
}

/// <summary>Sets the picture limits of an app, only what does not loosen (else <c>widening_needs_proof</c>; loosening is <see cref="WidenAppMedia"/>). Permission <c>ai.write</c>.</summary>
[Tool]
public sealed class SetAppImages(AuditStore audit) : Service<AppImages, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = true };
    protected override Error? Validate(AppImages input) => AppImagesWrite.Limit.Check(input.DayImages, input.MonthImages);
    protected override ValueTask<Result<None>> Run(Call<AppImages> c) => AppImagesWrite.Limit.WriteAsync(c, c.In.Id, c.In.DayImages, c.In.MonthImages, audit, refuseWidening: true);
}
