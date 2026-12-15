using System.Collections.Concurrent;
using System.Globalization;

namespace Ai;

/// <summary>
/// The notice to the admins when a call of an app was answered by its fallback model (D-5, 15 Dec): the fallback is often a paid API, and the budget counts tokens, not money, so a quiet switch at the reserve of Codex could mean a bill nobody saw.
/// ONE notice per app and UTC day (<see cref="AdminNotices"/> keeps it in the database, so a restart does not repeat it); the usage page marks the rows. Never throws: a failed notice must not fail the app's call.
/// </summary>
public sealed class FallbackNotices(AdminNotices notices, TimeProvider time, ILogger<FallbackNotices> log)
{
    private readonly ConcurrentDictionary<string, bool> _seen = new();

    /// <summary>The key of the notice: one per app and UTC day. Pure.</summary>
    public static string Key(Guid app, DateTimeOffset now) => "fallback:" + app.ToString("N") + ":" + now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary><paramref name="model"/> is the model that answered (provider/model).</summary>
    public async Task TellAsync(AiApp app, string model)
    {
        try
        {
            var key = Key(app.Id, time.GetUtcNow());
            if (_seen.ContainsKey(key)) return;
            var result = await notices.SendOnceAsync(key, "ai.fallback", "notice.fallback", "/usage", "warn",
                new Dictionary<string, string> { ["app"] = app.Name, ["model"] = model }, CancellationToken.None);
            if (result is NoticeResult.Sent or NoticeResult.Already) _seen[key] = true;
            if (_seen.Count > 2000) _seen.Clear();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("Fallback notice failed ({Type}).", e.GetType().Name);
        }
    }
}
