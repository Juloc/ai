using Ai.Integrations;
using Base.Core;
using Base.Service;

namespace Ai;

/// <summary>
/// The switch, the default model, the providers and the Codex bridge: ONE batch of three statements (one trip). The state of a device sign-in and the version of the container come from memory (what the bridge last saw);
/// nothing asks the provider or the container here, that is what "Test" is for. Permission <c>ai.read</c>; no key is read, only whether one is stored.
/// </summary>
[Tool(Main = true)]
public sealed class ReadAiOverview(ProviderRegistry registry, TimeProvider time) : Service<None, AiOverview>
{
    public override ServiceInfo Info => new(Op.Read, "ai.read");

    protected override async ValueTask<Result<AiOverview>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var settings = batch.Add(AiSettingsStore.Sql, AiSettingsStore.Read);
        var flags = batch.Add("select id, enabled, sealed_key is not null, trusted, free_only from ai_providers", r => (Id: r.GetString(0), Enabled: r.GetBoolean(1), KeySet: r.GetBoolean(2), MemoryTrusted: r.GetBoolean(3), FreeOnly: r.GetBoolean(4)));
        var check = batch.Add(CodexCheckStore.Sql, CodexCheckStore.Read);
        await batch.RunAsync(c.Ct);

        var byId = flags.Items.ToDictionary(f => f.Id);
        var providers = registry.All.Select(p => new ProviderView(p.Id, p.Id == AiRules.FakeId || byId.TryGetValue(p.Id, out var f) && f.Enabled, byId.TryGetValue(p.Id, out var k) && k.KeySet, AiRules.IsTrusted(p.Id), byId.TryGetValue(p.Id, out var t) && t.MemoryTrusted, byId.TryGetValue(p.Id, out var o) && o.FreeOnly)).ToArray();
        var last = check.Items.FirstOrDefault();
        var codex = new CodexView(registry.Codex.LoginState(), last, last?.Counts(time.GetUtcNow()) == true, registry.Codex.Runner.Version, registry.Codex.Runner.Available);
        return new AiOverview(settings.Items[0], providers, codex, registry.Get(AiRules.FakeId) is not null);
    }
}
