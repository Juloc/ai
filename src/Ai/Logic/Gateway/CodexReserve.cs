using Ai.Integrations;

namespace Ai;

/// <summary>What the reserve says about the ChatGPT plan: the windows, and when apps must stop.</summary>
public sealed record ReserveState(CodexPlanUsage? Plan, int Percent, DateTimeOffset? StopUntil);

/// <summary>
/// The reserve for the owner (decision 2026-12-01): apps stop using Codex when a plan window is used up to N percent (setting, default 70; 0 to 100). The owner's own use outside this app is untouched.
/// The windows come from <c>account/rateLimits/read</c> of the bridge (as JulOS reads them), kept for 30 seconds so not every call asks the container. Without a reading (the bridge is not running or the version does not name them)
/// nothing is blocked: the reserve never invents a limit. Above the mark an app's call gets 429 plan_limit with resetsAt from the window, BEFORE the bridge is called.
/// </summary>
public sealed class CodexReserve(ProviderRegistry registry, AiSettingsStore settings, TimeProvider time)
{
    private static readonly TimeSpan Keep = TimeSpan.FromSeconds(30);
    private sealed record Reading(DateTimeOffset At, CodexPlanUsage? Plan);
    private volatile Reading? _cache;            // ONE immutable record: time and windows are never seen apart
    private readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>
    /// The plan windows, or null. Asks the bridge only when it is running (looking must start nothing), one reading at a time: while one runs the others use the last value (no stampede on the container).
    /// A failure of the container or the socket is "no reading", never an error of the call.
    /// </summary>
    public async Task<CodexPlanUsage?> PlanAsync(CancellationToken ct)
    {
        if (_cache is { } c && time.GetUtcNow() - c.At < Keep) return c.Plan;
        if (!await _one.WaitAsync(0, ct)) return _cache?.Plan;
        try
        {
            if (_cache is { } again && time.GetUtcNow() - again.At < Keep) return again.Plan;
            CodexPlanUsage? plan = null;
            try { if (registry.Codex.Running) plan = await registry.Codex.GetPlanUsageAsync(ct); }
            catch (Exception e) when (e is AiProviderException or IOException or HttpRequestException or System.Net.WebSockets.WebSocketException or TimeoutException) { }
            _cache = new Reading(time.GetUtcNow(), plan);
            return plan;
        }
        finally { _one.Release(); }
    }

    /// <summary>Pure rule: the time apps must wait until (the reset of the first window at or above the mark), or null. Percent 100 reserves nothing; 0 blocks always (until the earliest reset, else one hour).</summary>
    public static DateTimeOffset? StopUntil(CodexPlanUsage? plan, int percent, DateTimeOffset now)
    {
        if (plan is null || percent >= 100) return null;
        var over = plan.Windows.Where(w => w.UsedPercent >= percent).ToArray();
        if (over.Length == 0) return null;
        return over.Select(w => w.ResetsAt).Where(r => r is not null).DefaultIfEmpty(now.AddHours(1)).Max();
    }

    public async Task<ReserveState> StateAsync(CancellationToken ct)
    {
        var percent = (await settings.ReadAsync(ct)).CodexReservePercent;
        var plan = await PlanAsync(ct);
        return new ReserveState(plan, percent, StopUntil(plan, percent, time.GetUtcNow()));
    }
}
