using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Ai;

public sealed record AiSettingsInput(bool Enabled, string? DefaultModel, int CodexReservePercent = 70);

/// <summary>The checks and the write of the settings, shared by <see cref="SaveAiSettings"/> and <see cref="WidenAiSettings"/>.</summary>
internal static class AiSettingsWrite
{
    public static Error? Check(AiSettingsInput input, ProviderRegistry registry)
    {
        var v = new Validator();
        if (input.DefaultModel is { Length: > 0 } m && (!AiRules.TrySplitModel(m, out var provider, out _) || !(AiRules.ProviderIds.Contains(provider) || provider == AiRules.FakeId && registry.Get(AiRules.FakeId) is not null)))
            v.Fail("model", Validator.NotValid);
        if (input.CodexReservePercent is < 0 or > 100) v.Fail("reserve", Validator.OutOfRange);
        return v.Error;
    }

    public static async ValueTask<Result<None>> Run(Call<AiSettingsInput> c, AuditStore audit, bool refuseWidening)
    {
        if (refuseWidening)
        {
            var now = (await c.Tx.QueryAsync(AiSettingsStore.Sql + " for update", AiSettingsStore.Read, c.Ct))[0];          // locked until the write below
            // switching the AI ON, or a higher reserve mark (apps may use more of the plan), loosens
            if (!now.Enabled && c.In.Enabled || c.In.CodexReservePercent > now.CodexReservePercent) return AppRules.NeedsProof;
        }
        var model = string.IsNullOrWhiteSpace(c.In.DefaultModel) ? null : c.In.DefaultModel.Trim();
        await c.Tx.ExecAsync("update ai_settings set enabled = $1, default_model = $2, codex_reserve_percent = $3 where id", c.Ct, c.In.Enabled, model, c.In.CodexReservePercent);
        await audit.AddAsync(c.Caller.Name, c.In.Enabled ? "ai.enable" : "ai.disable", c.Client.Address, "default=" + (model ?? "-") + " reserve=" + c.In.CodexReservePercent, c.Ct);
        return new None();
    }
}

/// <summary>
/// The switch of the whole AI, the default model and the reserve. Only what does not LOOSEN: switching the AI on or raising the reserve mark is <see cref="WidenAiSettings"/>. Permission <c>ai.write</c>.
/// What the new state does (stop the Codex bridge when the AI is off, ask for a self-test when it is on) happens after the commit (<see cref="AiApply"/>).
/// </summary>
[Tool]
public sealed class SaveAiSettings(AuditStore audit, ProviderRegistry registry) : Service<AiSettingsInput, None>
{
    // it picks the default provider, which from then on gets what is asked without a model (the same reason as save_daily_note): it goes out, and it asks every time
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = true };
    protected override Error? Validate(AiSettingsInput input) => AiSettingsWrite.Check(input, registry);
    protected override ValueTask<Result<None>> Run(Call<AiSettingsInput> c) => AiSettingsWrite.Run(c, audit, refuseWidening: true);
}

/// <summary>The same when it loosens (the AI on, a higher reserve): a dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class WidenAiSettings(AuditStore audit, ProviderRegistry registry) : Service<AiSettingsInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.switch" };
    protected override Error? Validate(AiSettingsInput input) => AiSettingsWrite.Check(input, registry);
    protected override ValueTask<Result<None>> Run(Call<AiSettingsInput> c) => AiSettingsWrite.Run(c, audit, refuseWidening: false);
}
