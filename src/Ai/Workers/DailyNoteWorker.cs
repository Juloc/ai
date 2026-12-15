namespace Ai;

/// <summary>
/// The morning overview and the evening look back (docs/OVERVIEW-PLAN.md): every minute it asks <see cref="DailyNoteMaker"/> who is due (the rule is <see cref="DailyNoteRules.Due"/>: once per day and kind in the person's own zone, also after a restart because
/// the notes made are read from the table), and once an hour it removes notes and suggestion cards older than 30 days. A failure is logged with its type only and the next minute goes on.
/// </summary>
public sealed class DailyNoteWorker(DailyNoteMaker maker, DailyNoteStore store, SuggestionStore suggestions, TimeProvider time, ILogger<DailyNoteWorker> log) : BackgroundService
{
    private DateTimeOffset _purged = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), time);
        try
        {
            do
            {
                try
                {
                    await maker.RunAsync(stop);
                    if (time.GetUtcNow() - _purged >= TimeSpan.FromHours(1)) { await store.PurgeAsync(stop); await suggestions.PurgeAsync(stop); _purged = time.GetUtcNow(); }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                catch (Exception e) { log.LogWarning("Daily note: a pass failed ({Type})", e.GetType().Name); }
            }
            while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
}
