using Ai.Integrations;

namespace Ai;

/// <summary>The questions about a provider that chat and pictures ask alike, each with the refusal to write (null: fine).</summary>
internal static class GatewayProviders
{
    /// <summary>The provider, if it is on for apps.</summary>
    public static async Task<(IAiProvider? Provider, AiFail? Fail)> ForAppsAsync(ProviderRegistry registry, string providerId, CancellationToken ct)
    {
        var provider = (await registry.ActiveAsync(ct, forApps: true)).FirstOrDefault(p => p.Id == providerId);
        if (provider is not null) return (provider, null);
        // the Codex bridge is on, but its self-test is not green: off for apps
        var unverified = providerId == "codex" && (await registry.ActiveAsync(ct)).Any(p => p.Id == "codex");
        return (null, unverified ? new AiFail(503, "provider_unverified", "Der Selbsttest des Codex-Containers ist nicht grün; die Brücke bleibt für Apps aus.") : new AiFail(503, "provider_off", "Dieser Anbieter ist nicht eingeschaltet."));
    }

    /// <summary>The refusal for a paid model while "Nur Gratis-Modelle" is on.</summary>
    public static AiFail Paid => new(403, "paid_not_allowed", "Dieser Anbieter erlaubt nur Gratis-Modelle.");

    /// <summary>Whether the provider lists the model (the list kept for a minute: a made-up name reaches neither the provider nor a table) and, with "Nur Gratis-Modelle", whether it is free.</summary>
    public static async Task<AiFail?> ListedAsync(ProviderRegistry registry, IAiProvider provider, string model, AiFail unknown, CancellationToken ct)
    {
        try
        {
            if (!(await registry.AllModelsAsync(provider, ct)).Any(m => m.Id == model)) return unknown;
            return await registry.PaidRefusedAsync(provider, model, ct) ? Paid : null;
        }
        catch (AiProviderException e) { return GatewayChat.FromProvider(e); }
        catch (Exception e) when (e is HttpRequestException or IOException) { return new AiFail(503, "provider_unavailable", "Der Anbieter ist gerade nicht erreichbar."); }
    }

    /// <summary>The owner's reserve: for Codex the plan must be below it.</summary>
    public static async Task<AiFail?> ReserveAsync(CodexReserve reserve, string providerId, CancellationToken ct) =>
        providerId == "codex" && (await reserve.StateAsync(ct)) is { StopUntil: { } until }
            ? new AiFail(429, "plan_limit", "Die Reserve des Besitzers gilt: das Kontingent der Codex-Brücke ist für Apps aufgebraucht.", ResetsAt: until)
            : null;
}
