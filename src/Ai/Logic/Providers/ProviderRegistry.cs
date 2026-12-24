using System.Collections.Concurrent;
using Ai.Integrations;

namespace Ai;

/// <summary>
/// The providers of this server and whether they count right now. They count when the AI is on (off is the start) AND the provider is on. With "off" nothing runs. The model lists are kept for a minute,
/// so not every request asks the provider. For apps the Codex bridge counts only while the last self-test of its container is green, fresh and for the pinned version (docs/CODEX-SIDECAR.md).
/// Ported from JulOS (AiRegistry); the variant of the bridge in the same container, with the owner's manual confirmation, is not part of this app.
/// </summary>
public sealed class ProviderRegistry(IReadOnlyList<IAiProvider> providers, CodexBridge codex, ProviderStore store, AiSettingsStore settings, CodexCheckStore checks, TimeProvider time)
{
    private static readonly TimeSpan ModelTtl = TimeSpan.FromSeconds(60);
    /// <summary>The deadline of one model listing (changed only by tests).</summary>
    public TimeSpan ListTimeout { get; init; } = TimeSpan.FromSeconds(15);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<AiModel> Models)> _models = new();

    public IReadOnlyList<IAiProvider> All => providers;
    public CodexBridge Codex => codex;

    public IAiProvider? Get(string id) => providers.FirstOrDefault(p => p.Id == id);

    /// <summary>Whether the Codex bridge is released for apps: the last self-test of the container is green, fresh and for the pinned version.</summary>
    public async Task<bool> CodexConfirmedAsync(CancellationToken ct) => (await checks.ReadAsync(ct))?.Counts(time.GetUtcNow()) == true;

    /// <summary>
    /// The providers that may be used now (switch on). forApps: for apps with a key; the Codex bridge counts for them only with a green self-test. Without forApps (the settings: try it, sign in) it counts as soon as it is on.
    /// </summary>
    public async Task<IReadOnlyList<IAiProvider>> ActiveAsync(CancellationToken ct, bool forApps = false)
    {
        if (!(await settings.ReadAsync(ct)).Enabled) return [];
        var flags = await store.ListAsync(ct);
        var confirmed = !forApps || await CodexConfirmedAsync(ct);
        return [.. providers.Where(p => p.Id == AiRules.FakeId || flags.TryGetValue(p.Id, out var f) && f.Enabled && (p.Id != "codex" || confirmed))];
    }

    /// <summary>Whether only free models of this provider may be used ("Nur Gratis-Modelle").</summary>
    public async Task<bool> FreeOnlyAsync(string providerId, CancellationToken ct) => providerId == "openrouter" && await store.FreeOnlyAsync(providerId, ct);

    /// <summary>The models of a provider that may be used: with "Nur Gratis-Modelle" the paid ones are not among them.</summary>
    public async Task<IReadOnlyList<AiModel>> ModelsAsync(IAiProvider provider, CancellationToken ct)
    {
        var all = await AllModelsAsync(provider, ct);
        return await FreeOnlyAsync(provider.Id, ct) ? [.. all.Where(static m => m.Free)] : all;
    }

    /// <summary>Whether the call of this model is refused because it costs money and "Nur Gratis-Modelle" is on. A model the provider does not list counts as paid then (nothing made up slips through).</summary>
    public async Task<bool> PaidRefusedAsync(IAiProvider provider, string model, CancellationToken ct) =>
        await FreeOnlyAsync(provider.Id, ct) && !(await AllModelsAsync(provider, ct)).Any(m => m.Id == model && m.Free);

    /// <summary>Every model the provider lists, paid ones too, kept for a minute.</summary>
    public async Task<IReadOnlyList<AiModel>> AllModelsAsync(IAiProvider provider, CancellationToken ct)
    {
        if (_models.TryGetValue(provider.Id, out var c) && time.GetUtcNow() - c.At < ModelTtl) return c.Models;
        // its own deadline, so a provider that hangs cannot hold the page; the caller's cancel still wins.
        // Codex is left out: its bridge bounds each step itself, and a cold start (initialize + model/list) may take longer than this deadline
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (provider.Id != "codex") limit.CancelAfter(ListTimeout);
        IReadOnlyList<AiModel> models;
        try { models = await provider.ListModelsAsync(limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AiProviderException("timeout", "The provider did not answer the model list in time."); }
        _models[provider.Id] = (time.GetUtcNow(), models);
        return models;
    }

    private static readonly TimeSpan RetryList = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _listFailed = new();
    private readonly ConcurrentDictionary<string, Task> _listing = new();

    /// <summary>
    /// The model list as it is kept now (also an old one), without waiting; null when none was read yet. A missing or old one is read behind the caller's back, one read at a time; a failed one is not tried again for five minutes.
    /// </summary>
    public IReadOnlyList<AiModel>? CachedModels(IAiProvider provider)
    {
        var known = _models.TryGetValue(provider.Id, out var c);
        if ((!known || time.GetUtcNow() - c.At >= ModelTtl) && !(_listFailed.TryGetValue(provider.Id, out var until) && time.GetUtcNow() < until))
        {
            var mine = new TaskCompletionSource();
            if (_listing.TryAdd(provider.Id, mine.Task))
                _ = Task.Run(async () =>
                {
                    try { await AllModelsAsync(provider, CancellationToken.None); _listFailed.TryRemove(provider.Id, out _); }
                    catch (Exception) { _listFailed[provider.Id] = time.GetUtcNow() + RetryList; }          // nobody waits for this: whatever it was, the list is not known
                    finally { _listing.TryRemove(provider.Id, out _); mine.SetResult(); }
                });
        }
        return known ? c.Models : null;
    }

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlyList<AiSpeechModel> Models)> _speech = new();

    /// <summary>The speech models of a provider that may be used (only the free ones with "Nur Gratis-Modelle"); empty for a provider that cannot speak.</summary>
    public async Task<IReadOnlyList<AiSpeechModel>> SpeechModelsAsync(IAiProvider provider, CancellationToken ct)
    {
        var all = await AllSpeechModelsAsync(provider, ct);
        return await FreeOnlyAsync(provider.Id, ct) ? [.. all.Where(static m => m.Free)] : all;
    }

    /// <summary>Every speech model the provider lists, kept for a minute like the chat models.</summary>
    public async Task<IReadOnlyList<AiSpeechModel>> AllSpeechModelsAsync(IAiProvider provider, CancellationToken ct)
    {
        if (provider is not ISpeechProvider speech) return [];
        if (_speech.TryGetValue(provider.Id, out var c) && time.GetUtcNow() - c.At < ModelTtl) return c.Models;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ListTimeout);
        IReadOnlyList<AiSpeechModel> models;
        try { models = await speech.ListSpeechModelsAsync(limit.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new AiProviderException("timeout", "The provider did not answer the model list in time."); }
        _speech[provider.Id] = (time.GetUtcNow(), models);
        return models;
    }

    public void ForgetModels(string? id = null)
    {
        if (id is null) { _models.Clear(); _speech.Clear(); _listFailed.Clear(); }
        else { _models.TryRemove(id, out _); _speech.TryRemove(id, out _); _listFailed.TryRemove(id, out _); }
    }
}
