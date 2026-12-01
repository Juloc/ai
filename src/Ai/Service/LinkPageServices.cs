using Base.Core;
using Base.Service;

namespace Ai;

// STOPGAP until base 1.1's granting half (CODE-07, C-14): the two small services the consent page needs.

/// <summary>The link of an origin, if there is one (for "already linked" and the changed return address). One statement. Permission <c>ai.write</c> (only the one who may link sees it).</summary>
public sealed class ReadLinkOfOrigin : Service<string, AppLink?>
{
    public override ServiceInfo Info => new(Op.Read, "ai.write");

    protected override async ValueTask<Result<AppLink?>> Run(Call<string> c) =>
        (await c.Sql.QueryAsync($"select {AppLinkStore.Columns} from app_links where lower(origin) = lower($1)", AppLinkStore.Read, c.Ct, c.In)).FirstOrDefault();
}

/// <summary>Sweeps the expired codes (the encrypted key of an expired code is emptied at once). Runs on every load of the consent page. Execute: it uses the store's own connection. Permission <c>ai.write</c>.</summary>
public sealed class SweepLinkCodes(AppLinkStore links) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.write");

    protected override async ValueTask<Result<None>> Run(Call<None> c) { await links.SweepAsync(c.Ct); return new None(); }
}
