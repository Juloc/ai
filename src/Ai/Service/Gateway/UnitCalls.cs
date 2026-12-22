using System.Diagnostics;
using Ai.Integrations;
using Base.Core;
using Npgsql;

namespace Ai;

// What speech and pictures share around their provider call. Both are counted in units of their own (characters, pieces) that are known before the call, so a call that would pass a limit is refused.

/// <summary>One call to count. Kind: the word in the log. Budget reads where the limit of the app stands; Book writes the usage (result ok, failed or aborted, the units counted, the milliseconds).</summary>
internal sealed record UnitCall(AiApp App, string? Person, string Kind, string FullModel, long Units, UnitReservations Held, Func<CancellationToken, Task<AiBudget>> Budget,
    string DayUsedUp, string MonthUsedUp, Func<string, long, long, Task> Book);

/// <summary>What was made, or null when the caller went away. Warning: "day" or "month" at 80 % of a limit or above.</summary>
internal sealed record UnitOutcome<T>(string Id, string? Warning, T? Made) where T : class;

/// <summary>
/// Check and reservation in one step (calls at the same time cannot pass a limit together), a place of the app's concurrency, the time limit, the booking and the release after it. Booked: the units after success, an abort,
/// a timeout or an accepted call with an unusable answer (the work may have been done); 0 after a clear refusal of the provider. The log names only app, model and a code, never a content.
/// </summary>
internal static class UnitCalls
{
    public static async ValueTask<Result<UnitOutcome<T>>> RunAsync<T>(UnitCall call, Func<CancellationToken, Task<T>> work, AiConcurrency concurrency, AiAppStore apps, TimeProvider time, ILogger log, CancellationToken ct) where T : class
    {
        var app = call.App;
        await call.Held.Gate.WaitAsync(ct);
        try
        {
            var booked = BudgetReservations.With(await call.Budget(ct), call.Held.ReservedForApp(app.Id));
            if (Over(booked, call.Units) is { } scope)
                return Gw.Fail(new AiFail(429, "budget_exceeded", scope == "day" ? call.DayUsedUp : call.MonthUsedUp, scope, Resets(time, scope)));
            if (!concurrency.TryEnter(app.Id)) return Gw.Fail(new AiFail(429, "too_many_requests", $"Höchstens {AiRules.MaxConcurrentPerApp} Anfragen gleichzeitig.", RetryAfter: 5));
            call.Held.Reserve(app.Id, call.Person, call.Units);
        }
        finally { call.Held.Gate.Release(); }

        var id = "req_" + Guid.NewGuid().ToString("N")[..16];
        var watch = Stopwatch.StartNew();
        var recorded = false;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(AiRules.MaxDuration);

        async Task Record(string result, long counted)
        {
            recorded = true;
            try { await call.Book(result, counted, watch.ElapsedMilliseconds); await apps.TouchAsync(app.Id); }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogError(e, "AI: usage could not be booked"); }
        }

        try
        {
            var made = await work(cts.Token);
            await Record("ok", call.Units);
            var after = await call.Budget(CancellationToken.None);
            return new UnitOutcome<T>(id, after.Warning ?? after.Exceeded, made);
        }
        catch (Exception e) when (ct.IsCancellationRequested && (e is OperationCanceledException or IOException or ObjectDisposedException))
        {
            if (!recorded) await Record("aborted", call.Units);
            return new UnitOutcome<T>(id, null, null);
        }
        catch (Exception e)
        {
            var failure = e switch
            {
                AiProviderException pe => GatewayChat.FromProvider(pe),
                OperationCanceledException => new AiFail(504, "timeout", "Die Anfrage hat zu lange gedauert."),
                _ => new AiFail(503, "provider_unavailable", "Der Anbieter ist gerade nicht erreichbar."),
            };
            log.LogWarning("AI: {Kind} of {App} with {Model} failed: {Code} ({Type})", call.Kind, app.Name, call.FullModel, failure.Code, e.GetType().Name);
            if (!recorded) await Record("failed", failure.Code == "timeout" || e is AiProviderException { Answered: true } ? call.Units : 0);
            return Gw.Fail(failure);
        }
        finally
        {
            // booked first, then released (like the chat)
            try { if (!recorded) await Record("aborted", call.Units); }
            finally { concurrency.Leave(app.Id); call.Held.Release(app.Id, call.Person, call.Units); }
        }
    }

    private static DateTimeOffset Resets(TimeProvider time, string which)
    {
        var now = time.GetUtcNow();
        return which == "day" ? new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero) : new DateTimeOffset(new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1), TimeSpan.Zero);
    }

    private static string? Over(AiBudget b, long units) => b.DayLimit is { } d && b.DayUsed + units > d ? "day" : b.MonthLimit is { } m && b.MonthUsed + units > m ? "month" : null;
}
