using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Ai;

public sealed record AiSettingsInput(bool Enabled, string? DefaultModel, int CodexReservePercent = 70);

/// <summary>
/// The switch of the whole AI and the default model ("provider/model", or none). One statement on the single row of ai_settings, then the entry in the security history (the event code only, never a text). Permission <c>ai.write</c>.
/// What the new state does (stop the Codex bridge when the AI is off, ask for a self-test when it is on) happens after the commit (<see cref="AiApply"/>).
/// </summary>
public sealed class SaveAiSettings(AuditStore audit, ProviderRegistry registry) : Service<AiSettingsInput, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write");

    protected override Error? Validate(AiSettingsInput input)
    {
        var v = new Validator();
        if (input.DefaultModel is { Length: > 0 } m && (!AiRules.TrySplitModel(m, out var provider, out _) || !(AiRules.ProviderIds.Contains(provider) || provider == AiRules.FakeId && registry.Get(AiRules.FakeId) is not null)))
            v.Fail("model", Validator.NotValid);
        if (input.CodexReservePercent is < 0 or > 100) v.Fail("reserve", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<AiSettingsInput> c)
    {
        var model = string.IsNullOrWhiteSpace(c.In.DefaultModel) ? null : c.In.DefaultModel.Trim();
        await c.Tx.ExecAsync("update ai_settings set enabled = $1, default_model = $2, codex_reserve_percent = $3 where id", c.Ct, c.In.Enabled, model, c.In.CodexReservePercent);
        await audit.AddAsync(c.Caller.Name, c.In.Enabled ? "ai.enable" : "ai.disable", c.Client.Address, "default=" + (model ?? "-") + " reserve=" + c.In.CodexReservePercent, c.Ct);
        return new None();
    }
}
