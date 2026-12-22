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
                    if (allowed is null || AiRules.Allows(allowed, id)) models.Add(new ModelView(id, p.Id, m.Name, m.Efforts, id == defaultModel, m.Free, m.Price, m.Context, m.OutputPrice, m.TextOnly));
                }
            }
            catch (Exception e) when (e is AiProviderException or HttpRequestException or IOException or TimeoutException) { down.Add(p.Id); }
        }
        return new ModelList(models, down, defaultModel, row.Enabled);
    }

    /// <summary>The speech models an app may use, of the providers that can speak; the same rules as for chat models.</summary>
    public Task<(IReadOnlyList<(string Provider, AiSpeechModel Model)> Models, IReadOnlyList<string> Unavailable)> ListSpeechAsync(IReadOnlyList<string> allowed, bool sensitive, CancellationToken ct) =>
        ListKindAsync<ISpeechProvider, AiSpeechModel>(allowed, sensitive, p => registry.SpeechModelsAsync(p, ct), m => m.Id, ct);

    /// <summary>The same for the providers that can draw: their chat models.</summary>
    public Task<(IReadOnlyList<(string Provider, AiModel Model)> Models, IReadOnlyList<string> Unavailable)> ListPicturesAsync(IReadOnlyList<string> allowed, bool sensitive, CancellationToken ct) =>
        ListKindAsync<IPictureProvider, AiModel>(allowed, sensitive, p => registry.ModelsAsync(p, ct), m => m.Id, ct);

    private async Task<(IReadOnlyList<(string Provider, TModel Model)> Models, IReadOnlyList<string> Unavailable)> ListKindAsync<TCan, TModel>(IReadOnlyList<string> allowed, bool sensitive,
        Func<IAiProvider, Task<IReadOnlyList<TModel>>> list, Func<TModel, string> idOf, CancellationToken ct)
    {
        var models = new List<(string, TModel)>(); var down = new List<string>();
        foreach (var p in await registry.ActiveAsync(ct, forApps: true))
        {
            if (p is not TCan || sensitive && !AiRules.IsTrusted(p.Id)) continue;
            if (!allowed.Any(a => a == p.Id || a.StartsWith(p.Id + "/", StringComparison.Ordinal))) continue;
            try
            {
                if (!(await p.GetStateAsync(ct)).Ready) { down.Add(p.Id); continue; }
                foreach (var m in await list(p))
                    if (AiRules.Allows(allowed, p.Id + "/" + idOf(m))) models.Add((p.Id, m));
            }
            catch (Exception e) when (e is AiProviderException or HttpRequestException or IOException or TimeoutException) { down.Add(p.Id); }
        }
        return (models, down);
    }
}
