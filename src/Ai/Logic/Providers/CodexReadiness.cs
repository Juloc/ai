using Ai.Integrations;

namespace Ai;

/// <summary>Where Codex stands for apps: ready, not ready (with the sort of reason, a word for the text) or not known right now (the container is being asked, a sign-in is running, it is off).</summary>
public readonly record struct CodexStanding(bool? Ready, string Reason = "")
{
    public static readonly CodexStanding Fine = new(true), Unknown = new(null);
    public static CodexStanding Not(string reason) => new(false, reason);
}

/// <summary>
/// The notice to the admins when the Codex bridge turns NOT READY for apps (D-6, 15 Dec): its self-test is red, or green but older than its limit (<see cref="CodexSelfTestResult.MaxAge"/>), or the ChatGPT sign-in was lost. Until now only the apps' own
/// errors showed it. ONE notice when it turns not ready, and none again until it was ready once more: the state is the claim <see cref="StateKey"/> in <c>admin_notices</c> (so a restart does not repeat it), and it is given back when Codex is ready
/// again (or switched off). Run by <see cref="CodexVerification"/> at every turn of its loop. Never throws.
/// </summary>
public sealed class CodexReadiness(CodexCheckStore checks, ProviderStore providers, AiSettingsStore settings, CodexBridge bridge, AdminNotices notices, TimeProvider time, ILogger<CodexReadiness> log)
{
    /// <summary>The key of the open phase in <c>admin_notices</c> ("state:" keys are never pruned by age).</summary>
    public const string StateKey = "state:codex_not_ready";

    /// <summary>What the bridge says about the sign-in; tests set it (the real one asks the container).</summary>
    public Func<CancellationToken, Task<AiProviderState>>? SignInOverride { get; set; }

    /// <summary>The standing, pure. A missing self-test is not known (the verification is about to make one); a running sign-in or an unreachable container is not known either (that is a moment, not a loss); only a refused sign-in counts as lost.</summary>
    public static CodexStanding Standing(CodexSelfTestResult? last, AiProviderState? signIn, DateTimeOffset now)
    {
        if (last is null) return CodexStanding.Unknown;
        if (!last.Ok) return CodexStanding.Not("selftest_red");
        if (!last.Counts(now)) return CodexStanding.Not("selftest_old");
        if (signIn is { Status: "not_signed_in" }) return CodexStanding.Not("not_signed_in");
        if (signIn is { Ready: true }) return CodexStanding.Fine;
        return CodexStanding.Unknown;
    }

    /// <summary>The key of the texts for a reason.</summary>
    public static string TextKey(string reason) => "notice.codex_" + reason;

    /// <summary>One look: updates the state and sends the notice when a not-ready phase begins. Returns what it decided.</summary>
    public async Task<CodexStanding> CheckAsync(CancellationToken ct)
    {
        try
        {
            var on = (await settings.ReadAsync(ct)).Enabled && (await providers.ListAsync(ct)).TryGetValue("codex", out var f) && f.Enabled;
            if (!on) { await notices.ReleaseAsync(StateKey, ct); return CodexStanding.Unknown; }          // switched off: no phase; a later switch-on that is not ready tells again
            var last = await checks.ReadAsync(ct);
            AiProviderState? signIn = null;
            if (last is { Ok: true } && last.Counts(time.GetUtcNow()))
            {
                try { signIn = SignInOverride is { } o ? await o(ct) : await bridge.GetStateAsync(ct); }
                catch (Exception e) when (e is AiProviderException or HttpRequestException or IOException) { signIn = null; }
            }
            var standing = Standing(last, signIn, time.GetUtcNow());
            if (standing.Ready == true) await notices.ReleaseAsync(StateKey, ct);
            else if (standing.Ready == false)
                await notices.SendOnceAsync(StateKey, "ai.codex_not_ready", TextKey(standing.Reason), "/providers", "danger", null, ct);
            return standing;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("Codex readiness could not be looked at ({Type}).", e.GetType().Name);
            return CodexStanding.Unknown;
        }
    }
}
