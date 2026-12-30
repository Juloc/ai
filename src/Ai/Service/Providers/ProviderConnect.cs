using Ai.Integrations;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;

namespace Ai;

/// <summary>
/// The one button "Verbinden" of a provider: checks the key at the provider (a typed one, or with none typed the stored one), and only when the check is good stores it (encrypted, <see cref="ProviderStore.Seal"/>) and switches the provider
/// on. A check that fails writes NOTHING: a wrong key never turns a provider on and never overwrites a good one. The key is in no answer and no history line. It gives rights and stores a secret, so its button is the confirmation
/// (the step "ai.key", AUTH-15), like <see cref="SetProviderKey"/> and <see cref="EnableProvider"/> together. Permission <c>ai.write</c>. It is an Execute service: the call to the provider sits in no transaction.
/// </summary>
[NoTool("it stores a provider key (secret) and switches the provider on; only the person does that")]
public sealed class ConnectProvider(ProviderProbe probe, ProviderStore providers, ProviderRegistry registry, SecretBox box, DataSources data, AuditStore audit, RateLimit limit) : Service<ProviderKey, ProviderTest>
{
    public static readonly TimeSpan CheckTime = TimeSpan.FromSeconds(20);

    public override ServiceInfo Info => new(Op.Execute, "ai.write") { StepUp = "ai.key" };

    protected override Error? Validate(ProviderKey input)
    {
        if (input.Id is not ("openai" or "anthropic" or "openrouter")) return Error.NotFound();
        var v = new Validator();
        if (input.Key.Trim() is { Length: > 0 } key && !ProviderRules.KeyOk(key)) v.Fail("key", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<ProviderTest>> Run(Call<ProviderKey> c)
    {
        if (!limit.Allow("ai-test", c.UserId.ToString(), 10, out var wait)) return Error.TooMany(wait);
        var typed = c.In.Key.Trim();
        var key = typed.Length > 0 ? typed : await providers.GetKeyAsync(c.In.Id, c.Ct);
        if (key is null)
        {
            var v = new Validator();
            v.Fail("key", Validator.NotValid);
            return v.Error!;
        }
        int models;
        using (var limited = CancellationTokenSource.CreateLinkedTokenSource(c.Ct))
        {
            limited.CancelAfter(CheckTime);
            try { models = await probe.With(c.In.Id, key)!.CheckKeyAsync(limited.Token); }
            catch (AiProviderException e) { return new ProviderTest(false, 0, e.Code); }
            catch (Exception e) when (e is HttpRequestException or IOException || e is OperationCanceledException && !c.Ct.IsCancellationRequested) { return new ProviderTest(false, 0, "provider_unavailable"); }
        }
        var sealedKey = typed.Length > 0 ? ProviderStore.Seal(box, c.In.Id, typed) : null;
        await data.Write.ExecAsync("insert into ai_providers (id, enabled, sealed_key) values ($1, true, $2) on conflict (id) do update set enabled = true, sealed_key = coalesce(excluded.sealed_key, ai_providers.sealed_key), updated_at = now()",
            c.Ct, c.In.Id, sealedKey);
        if (sealedKey is not null) await audit.AddAsync(c.Caller.Name, "ai.key.set", c.Client.Address, c.In.Id, c.Ct);
        await audit.AddAsync(c.Caller.Name, "ai.provider.on", c.Client.Address, c.In.Id, c.Ct);
        registry.ForgetModels(c.In.Id);
        return new ProviderTest(true, models, null);
    }
}

/// <summary>
/// "Nur Gratis-Modelle" switched ON: paid models are no longer offered and the server refuses them for the chat, the note and the apps (<see cref="ProviderRegistry.PaidRefusedAsync"/>). Narrowing, so no proof; switching it off
/// spends money again and is <see cref="AllowPaidModels"/>. Only OpenRouter. Permission <c>ai.write</c>.
/// </summary>
[Tool]
public sealed class SetFreeOnly(AuditStore audit) : Service<ProviderSwitch, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = true };
    protected override Error? Validate(ProviderSwitch input) => input.Id == "openrouter" ? null : Error.NotFound();
    protected override ValueTask<Result<None>> Run(Call<ProviderSwitch> c) => c.In.Enabled ? FreeOnlyWrite.Run(c, audit) : ValueTask.FromResult<Result<None>>(AppRules.NeedsProof);
}

/// <summary>"Nur Gratis-Modelle" switched OFF: a loosening (paid models cost money again), so a dangerous step (AUTH-15). Permission <c>ai.write</c>. (<see cref="ProviderSwitch.Enabled"/> is the new state: false.)</summary>
[NoTool("it lets the AI spend money again; only the person decides that")]
public sealed class AllowPaidModels(AuditStore audit) : Service<ProviderSwitch, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.provider" };
    protected override Error? Validate(ProviderSwitch input) => input.Id == "openrouter" ? null : Error.NotFound();
    protected override ValueTask<Result<None>> Run(Call<ProviderSwitch> c) => c.In.Enabled ? ValueTask.FromResult<Result<None>>(AppRules.NeedsProof) : FreeOnlyWrite.Run(c, audit);
}

internal static class FreeOnlyWrite
{
    public static async ValueTask<Result<None>> Run(Call<ProviderSwitch> c, AuditStore audit)
    {
        await c.Tx.ExecAsync("insert into ai_providers (id, enabled, free_only) values ($1, false, $2) on conflict (id) do update set free_only = excluded.free_only, updated_at = now()", c.Ct, c.In.Id, c.In.Enabled);
        await audit.AddAsync(c.Caller.Name, c.In.Enabled ? "ai.free_only.on" : "ai.free_only.off", c.Client.Address, c.In.Id, c.Ct);
        return new None();
    }
}
