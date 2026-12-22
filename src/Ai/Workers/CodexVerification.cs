using Ai.Integrations;

namespace Ai;

/// <summary>
/// The self-test of the Codex container in operation (docs/CODEX-SIDECAR.md): runs when the bridge is switched on, when the container answers again after a pause, once a day and on the button; the result is kept in the table ai_codex_check.
/// Only with the container (otherwise there is nothing to check: this app has no other variant). Ported from JulOS (CodexVerification), the settings of the instance replaced by the tables of this app.
/// </summary>
public sealed class CodexVerification(CodexBridge bridge, AiSettingsStore settings, ProviderStore providers, CodexCheckStore checks, CodexReadiness readiness, IConfiguration configuration, TimeProvider time, ILogger<CodexVerification> log) : BackgroundService
{
    private static readonly TimeSpan Every = TimeSpan.FromHours(24), RedAgain = TimeSpan.FromMinutes(10);
    private readonly SemaphoreSlim _running = new(1, 1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private DateTimeOffset _cleared;

    /// <summary>The folder the app and the container share by the canary file (see CodexSelfTest): the data folder of the app.</summary>
    private string? DataDir => configuration["BASE_DATA"] is { Length: > 0 } d ? d : "data";

    /// <summary>Runs the test now (one at a time) and stores the result.</summary>
    public async Task<CodexSelfTestResult> RunNowAsync(CancellationToken ct)
    {
        await _running.WaitAsync(ct);
        try
        {
            var result = await new CodexSelfTest(bridge.Runner, DataDir!, time).RunAsync(ct);
            await checks.SaveAsync(result, CancellationToken.None);
            log.LogInformation("Self-test of the Codex container: {Result}{Failed}", result.Ok ? "green" : "red", result.Ok ? "" : ": " + string.Join(", ", result.Failed));
            return result;
        }
        finally { _running.Release(); }
    }

    /// <summary>Asks for a run (bridge switched on, container back) without waiting.</summary>
    public void Request() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (bridge.Runner is CodexSocketRunner socket) socket.BecameAvailable += Request;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var woken = await _wake.WaitAsync(TimeSpan.FromMinutes(1), stop);
                if (!(await settings.ReadAsync(stop)).Enabled || !(await providers.ListAsync(stop)).TryGetValue("codex", out var f) || !f.Enabled) { await readiness.CheckAsync(stop); continue; }          // off: the open phase ends
                // Once an hour while the bridge runs: the copy of the last picture is too young to be removed right after it
                if (bridge.Running && time.GetUtcNow() - _cleared >= TimeSpan.FromHours(1)) { _cleared = time.GetUtcNow(); await bridge.ClearPicturesAsync(); }
                var last = await checks.ReadAsync(stop);
                var age = last is null ? TimeSpan.MaxValue : time.GetUtcNow() - last.At;
                // Without asking the container it would never be seen as "back": for a minute only a look at the version
                if (!woken) await bridge.Runner.RefreshAsync(stop);
                if (woken || last is null || last.Pinned != CodexRelease.PinnedVersion || age >= (last.Ok ? Every : RedAgain)) await RunNowAsync(stop);
                await readiness.CheckAsync(stop);          // D-6: one notice to the admins when Codex turns not ready for apps (self-test red or too old, sign-in lost)
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception e) { log.LogWarning(e, "Self-test of the Codex container: run failed"); }
        }
    }
}
