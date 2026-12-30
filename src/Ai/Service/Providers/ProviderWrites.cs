using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Ai;

public sealed record ProviderSwitch(string Id, bool Enabled);
public sealed record ProviderKey(string Id, string Key);

/// <summary>Rules of the provider writes, in one place so a service and a test say the same.</summary>
public static class ProviderRules
{
    /// <summary>A key is 16 to 300 printable ASCII characters (no space, control or non-ASCII character; the same rule as JulOS).</summary>
    public static bool KeyOk(string key) => key.Length is >= 16 and <= 300 && key.All(c => c > ' ' && c < (char)127);
}

/// <summary>Turns a provider OFF (narrowing: no proof); turning one ON loosens and is <see cref="EnableProvider"/>. Permission <c>ai.write</c>. The Codex bridge stops after the commit (<see cref="AiApply"/>).</summary>
[Tool]
public sealed class SetProviderEnabled(AuditStore audit) : Service<ProviderSwitch, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = true };
    protected override Error? Validate(ProviderSwitch input) => AiRules.ProviderIds.Contains(input.Id) ? null : Error.NotFound();
    protected override ValueTask<Result<None>> Run(Call<ProviderSwitch> c) => c.In.Enabled ? ValueTask.FromResult<Result<None>>(AppRules.NeedsProof) : ProviderSwitchWrite.Run(c, audit);
}

/// <summary>Turns a provider ON: a loosening, so a dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class EnableProvider(AuditStore audit) : Service<ProviderSwitch, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.provider" };
    protected override Error? Validate(ProviderSwitch input) => AiRules.ProviderIds.Contains(input.Id) ? null : Error.NotFound();
    protected override ValueTask<Result<None>> Run(Call<ProviderSwitch> c) => c.In.Enabled ? ProviderSwitchWrite.Run(c, audit) : ValueTask.FromResult<Result<None>>(AppRules.NeedsProof);
}

internal static class ProviderSwitchWrite
{
    public static async ValueTask<Result<None>> Run(Call<ProviderSwitch> c, AuditStore audit)
    {
        await c.Tx.ExecAsync("insert into ai_providers (id, enabled) values ($1, $2) on conflict (id) do update set enabled = excluded.enabled, updated_at = now()", c.Ct, c.In.Id, c.In.Enabled);
        await audit.AddAsync(c.Caller.Name, c.In.Enabled ? "ai.provider.on" : "ai.provider.off", c.Client.Address, c.In.Id, c.Ct);
        return new None();
    }
}

/// <summary>The owner's mark "trusted" on a provider (docs/MEMORY-PLAN.md): only a provider marked so gets the memory of the people in the system line of a chat. Taking the mark away narrows (no proof); giving it loosens, so that is <see cref="EnableProviderTrust"/>. Permission <c>ai.write</c>.</summary>
[NoTool("it changes which providers may get the memory of the people; trust is a right, only the person decides it (spec of 22 Dec)")]
public sealed class SetProviderTrusted(AuditStore audit) : Service<ProviderSwitch, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write");
    protected override Error? Validate(ProviderSwitch input) => AiRules.ProviderIds.Contains(input.Id) ? null : Error.NotFound();
    protected override ValueTask<Result<None>> Run(Call<ProviderSwitch> c) => c.In.Enabled ? ValueTask.FromResult<Result<None>>(AppRules.NeedsProof) : ProviderTrustWrite.Run(c, audit);
}

/// <summary>Marks a provider as trusted with the memory of the people: a loosening, so a dangerous step (AUTH-15). Permission <c>ai.write</c>. (<see cref="ProviderSwitch.Enabled"/> carries the new mark.)</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class EnableProviderTrust(AuditStore audit) : Service<ProviderSwitch, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.provider" };
    protected override Error? Validate(ProviderSwitch input) => AiRules.ProviderIds.Contains(input.Id) ? null : Error.NotFound();
    protected override ValueTask<Result<None>> Run(Call<ProviderSwitch> c) => c.In.Enabled ? ProviderTrustWrite.Run(c, audit) : ValueTask.FromResult<Result<None>>(AppRules.NeedsProof);
}

internal static class ProviderTrustWrite
{
    public static async ValueTask<Result<None>> Run(Call<ProviderSwitch> c, AuditStore audit)
    {
        await c.Tx.ExecAsync("insert into ai_providers (id, enabled, trusted) values ($1, false, $2) on conflict (id) do update set trusted = excluded.trusted, updated_at = now()", c.Ct, c.In.Id, c.In.Enabled);
        await audit.AddAsync(c.Caller.Name, c.In.Enabled ? "ai.provider.trust" : "ai.provider.untrust", c.Client.Address, c.In.Id, c.Ct);
        return new None();
    }
}

/// <summary>
/// Stores the API key of OpenAI, Anthropic or OpenRouter, encrypted with the key store of the base and bound to its provider (<see cref="ProviderStore.Seal"/>). The key is never shown again and never written to the history, only the event.
/// A dangerous step (AUTH-15): it runs only while the person confirmed it is them in the last five minutes. The Codex bridge has no key: it signs in with a ChatGPT account.
/// </summary>
[NoTool("it stores a provider key (secret, step-up)")]
public sealed class SetProviderKey(SecretBox box, AuditStore audit) : Service<ProviderKey, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.key" };

    protected override Error? Validate(ProviderKey input)
    {
        if (input.Id is not ("openai" or "anthropic" or "openrouter")) return Error.NotFound();
        var v = new Validator();
        if (!ProviderRules.KeyOk(input.Key.Trim())) v.Fail("key", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<ProviderKey> c)
    {
        var sealedKey = ProviderStore.Seal(box, c.In.Id, c.In.Key.Trim());
        await c.Tx.ExecAsync("insert into ai_providers (id, enabled, sealed_key) values ($1, false, $2) on conflict (id) do update set sealed_key = excluded.sealed_key, updated_at = now()", c.Ct, c.In.Id, sealedKey);
        await audit.AddAsync(c.Caller.Name, "ai.key.set", c.Client.Address, c.In.Id, c.Ct);
        return new None();
    }
}

/// <summary>Removes the stored key of OpenAI, Anthropic or OpenRouter. A dangerous step like setting one (AUTH-15).</summary>
[NoTool("it removes a provider key (step-up)")]
public sealed class ClearProviderKey(AuditStore audit) : Service<string, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.key" };

    protected override Error? Validate(string input) => input is "openai" or "anthropic" or "openrouter" ? null : Error.NotFound();

    protected override async ValueTask<Result<None>> Run(Call<string> c)
    {
        await c.Tx.ExecAsync("update ai_providers set sealed_key = null, updated_at = now() where id = $1", c.Ct, c.In);
        await audit.AddAsync(c.Caller.Name, "ai.key.clear", c.Client.Address, c.In, c.Ct);
        return new None();
    }
}
