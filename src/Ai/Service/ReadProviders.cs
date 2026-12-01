using Base.Core;
using Base.Service;

namespace Ai;

/// <summary>The providers of the gateway with their state, for the overview. A1: the list of kinds, all off (the table of providers comes with step A2). Needs the permission <c>ai.read</c>.</summary>
public sealed class ReadProviders : Service<None, IReadOnlyList<ProviderRow>>
{
    public override ServiceInfo Info => new(Op.Read, "ai.read");

    protected override ValueTask<Result<IReadOnlyList<ProviderRow>>> Run(Call<None> c) =>
        ValueTask.FromResult<Result<IReadOnlyList<ProviderRow>>>(ProviderKinds.All.Select(k => new ProviderRow(k, false)).ToArray());
}
