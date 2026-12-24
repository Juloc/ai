using Ai.Integrations;

namespace Ai;

/// <summary>In which words what is left is said: a plan's week or its hours, dollars, free, or nothing at all (never a guess).</summary>
public enum RestKind { Unknown, Week, Hours, Dollars, Free }

/// <summary>
/// What is left at one provider, as the app's page says it (docs/GATEWAY.md, "What is left"). <paramref name="Value"/>: percent of a plan, or dollars. <paramref name="Percent"/>: the share for a ring, null when no share is known.
/// <paramref name="New"/>: when a plan is new. <paramref name="Full"/>: the provider would refuse now. Pure.
/// </summary>
public sealed record Rest(RestKind Kind, int Value = 0, int? Percent = null, int Hours = 0, DateTimeOffset? New = null, bool Full = false)
{
    public static readonly Rest Unknown = new(RestKind.Unknown);
    public static readonly Rest Free = new(RestKind.Free);

    /// <summary>A window shorter than this is said in hours, a longer one as the week.</summary>
    private const int DayMinutes = 24 * 60;

    /// <param name="room">What the provider says is left; null: nothing is asked for it.</param>
    /// <param name="free">The model in question costs nothing.</param>
    public static Rest Of(RoomOfProvider? room, bool free, DateTimeOffset now)
    {
        if (room?.Windows is { Length: > 0 } windows) return Plan(windows, room.StopAtUsed ?? 100, now);
        if (free) return Free;
        if (room is null || !room.Known) return Unknown;
        // money: what OpenRouter's key says, else the amount the owner typed less what was spent; for the others only when every model has a price
        var dollars = room.Provider == "openrouter"
            ? room.Credit?.Remaining ?? room.Amount - room.Credit?.UsageMonth
            : room.EstimateComplete ? room.Amount - room.EstimatedDollars : null;
        return dollars is not { } left ? Unknown
            : new Rest(RestKind.Dollars, (int)Math.Floor(Math.Clamp(left, 0, 1_000_000)), room.LeftPercent is { } share ? (int)Math.Floor(share) : null, Full: room.Credit?.Remaining is <= 0);
    }

    /// <summary>A plan, counted up to the owner's reserve; the fuller window names it.</summary>
    private static Rest Plan(CodexPlanWindow[] windows, int stopAtUsed, DateTimeOffset now)
    {
        var plan = new CodexPlanUsage(null, windows);
        var left = ProviderRoom.PlanLeftForApps(plan, stopAtUsed)!.Value;
        var fuller = windows.MaxBy(w => w.UsedPercent)!;
        var percent = (int)Math.Floor(left);
        var hours = fuller.Minutes is > 0 and < DayMinutes ? Math.Max(1, fuller.Minutes.Value / 60) : 0;
        var full = left <= 0;
        return new Rest(hours > 0 ? RestKind.Hours : RestKind.Week, percent, percent, hours, full ? CodexReserve.StopUntil(plan, stopAtUsed, now) ?? fuller.ResetsAt : fuller.ResetsAt, full);
    }
}
