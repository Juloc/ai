using Ai.Integrations;

namespace Ai;

/// <summary>
/// What a change of the settings or of a provider does to the running parts, after it was committed: the model lists are forgotten, the Codex bridge stops when the AI is off (or the provider), and a self-test is asked for when the bridge is on.
/// (JulOS did this inside its endpoint; here the services write in a transaction, and this runs after the commit, told by the framework's <c>WriteNotifier</c>.)
/// </summary>
public sealed class AiApply(ProviderRegistry registry, AiSettingsStore settings, ProviderStore providers, CodexVerification verification, ILogger<AiApply> log)
{
    public async Task RunAsync()
    {
        try
        {
            registry.ForgetModels();
            var codexOn = (await providers.ListAsync()).TryGetValue("codex", out var f) && f.Enabled;
            if (!(await settings.ReadAsync()).Enabled || !codexOn) { registry.Codex.Stop(); return; }
            verification.Request();
        }
        catch (Exception e) { log.LogWarning(e, "The settings of the AI could not be applied"); }
    }
}
