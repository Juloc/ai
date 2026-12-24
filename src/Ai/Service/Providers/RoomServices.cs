using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Ai;

/// <summary>What every connected provider has left (<see cref="ProviderRoom"/>). Permission <c>ai.read</c>.</summary>
[NoTool("a helper of the pages that show what is left")]
public sealed class ReadRoom(ProviderRoom room) : Service<None, RoomOfProvider[]>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.read") { GoesOut = false };

    protected override async ValueTask<Result<RoomOfProvider[]>> Run(Call<None> c) => (await room.ReadAsync(c.Ct)).ToArray();
}

/// <summary>A provider and the amount the owner allows it a month, in whole US dollars; null: none.</summary>
public sealed record ProviderAmount(string Id, int? Dollars);

/// <summary>The amount a month of a provider that names no rest itself. It is only shown against (estimated); it stops no call. Permission <c>ai.write</c>.</summary>
[Tool]
public sealed class SetProviderAmount(AuditStore audit) : Service<ProviderAmount, None>
{
    public const int Max = 10_000;
    public static readonly string[] Providers = ["openai", "anthropic", "openrouter"];

    public override ServiceInfo Info => new(Op.Write, "ai.write") { GoesOut = false };

    protected override Error? Validate(ProviderAmount input)
    {
        if (!Providers.Contains(input.Id)) return Error.NotFound();
        var v = new Validator();
        if (input.Dollars is < 0 or > Max) v.Fail("amount", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<ProviderAmount> c)
    {
        var changed = await c.Tx.ExecAsync("insert into ai_providers (id, enabled, monthly_dollars) values ($1, false, $2) on conflict (id) do update set monthly_dollars = excluded.monthly_dollars, updated_at = now() where ai_providers.monthly_dollars is distinct from excluded.monthly_dollars",
            c.Ct, c.In.Id, c.In.Dollars);
        if (changed > 0) await audit.AddAsync(c.Caller.Name, "ai.provider.amount", c.Client.Address, c.In.Id + " " + (c.In.Dollars?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"), c.Ct);
        return new None();
    }
}
