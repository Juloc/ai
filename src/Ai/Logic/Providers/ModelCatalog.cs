using Ai.Integrations;

namespace Ai;

/// <summary>
/// The models of the providers that are on, as "provider/model". For an app only the ones it may use (<paramref name="allowed"/>: its list of providers or single models; null for the settings, which show all).
/// A provider that does not answer (not signed in, not reachable) is named in <c>Unavailable</c> instead. Ported from JulOS (AiGateway.ModelsAsync).
/// </summary>
public sealed class ModelCatalog(ProviderRegistry registry, AiSettingsStore settings)
{
    public async Task<ModelList> ListAsync(IReadOnlyList<string>? allowed, CancellationToken ct, bool sensitive = false)
    {
        var row = await settings.ReadAsync(ct);
        var defaultModel = row.DefaultModel;
        var models = new List<ModelView>(); var down = new List<string>();
        foreach (var p in await registry.ActiveAsync(ct, forApps: allowed is not null))
        {
            if (sensitive && !AiRules.IsTrusted(p.Id)) continue;          // a sensitive app never sees models of a provider that is not trusted
            if (allowed is not null && !allowed.Any(a => a == p.Id || a.StartsWith(p.Id + "/", StringComparison.Ordinal))) continue;
            try
            {
                if (!(await p.GetStateAsync(ct)).Ready) { down.Add(p.Id); continue; }
                foreach (var m in await registry.ModelsAsync(p, ct))
                {
                    var id = p.Id + "/" + m.Id;
                    if (allowed is null || AiRules.Allows(allowed, id)) models.Add(new ModelView(id, p.Id, m.Name, m.Efforts, id == defaultModel, m.Free));
                }
            }
            catch (Exception e) when (e is AiProviderException or HttpRequestException or IOException or TimeoutException) { down.Add(p.Id); }
        }
        return new ModelList(models, down, defaultModel, row.Enabled);
    }
}
