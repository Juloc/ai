using System.Collections.Concurrent;
using System.Globalization;

namespace Ai;

/// <summary>Where an app stands against its monthly limit, pure (D-1): 100 at or over the limit, 80 from 80 %, else null. No monthly limit: null.</summary>
public static class LimitRules
{
    public static int? Level(AiBudget b) =>
        b.MonthLimit is not { } limit || limit <= 0 ? null : b.MonthUsed >= limit ? 100 : b.MonthUsed * 5 >= limit * 4 ? 80 : null;

    /// <summary>The key of a notice: one per app, level and UTC month, so a new month tells again.</summary>
    public static string Key(Guid app, int level, DateTimeOffset now) => "limit" + level.ToString(CultureInfo.InvariantCulture) + ":" + app.ToString("N") + ":" + now.UtcDateTime.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}

/// <summary>
/// The notice to the admins when an app crosses 80 % of its monthly limit, and again at 100 % (D-1, 15 Dec): ONE each per app and month (<see cref="AdminNotices"/> keeps what was sent in the database, so a restart does not repeat it). Called after a
/// call was booked; it never throws (a failed notice must not fail the app's call) and asks the database only the first time it sees a level of an app in this process.
/// </summary>
public sealed class LimitNotices(AdminNotices notices, TimeProvider time, ILogger<LimitNotices> log)
{
    private readonly ConcurrentDictionary<string, bool> _seen = new();

    public async Task CheckAsync(AiApp app, AiBudget budget)
    {
        try
        {
            if (LimitRules.Level(budget) is not { } level) return;
            var key = LimitRules.Key(app.Id, level, time.GetUtcNow());
            if (_seen.ContainsKey(key)) return;
            var result = await notices.SendOnceAsync(key, "ai.limit" + level.ToString(CultureInfo.InvariantCulture), "notice.limit" + level.ToString(CultureInfo.InvariantCulture), "/apps", level == 100 ? "danger" : "warn",
                new Dictionary<string, string> { ["app"] = app.Name }, CancellationToken.None);
            if (result is NoticeResult.Sent or NoticeResult.Already) _seen[key] = true;
            if (_seen.Count > 2000) _seen.Clear();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("Limit notice failed ({Type}).", e.GetType().Name);
        }
    }
}
