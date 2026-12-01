using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;

namespace Ai;

// STOPGAP until base 1.1's granting half (CODE-07, C-14). Ported from JulOS (AppLinkService.LinkAsync), reduced to one scope and one entry.

/// <summary>What the owner approved: the request, whether a changed return address is accepted, and this app's public address as the browser used it.</summary>
public sealed record LinkAsk(AppLinkRequest Request, bool ReplaceReturn, string BaseUrl);
public sealed record LinkGranted(string Code, bool Relinked);

/// <summary>
/// Connects an asking app (the owner's centre): makes or renews its entry with the scope apps.manage and issues the one-time code. ALL of it is ONE transaction: if a step fails, nothing stays (no key renewed that the app never gets,
/// no orphan entry). A dangerous step (AUTH-15): the person must have confirmed it is them in the last five minutes, and the proof is USED UP by this very call (the session's proof is cleared in the same transaction, also when a
/// window would still hold), so every connect asks again. The cheap checks come first, so a refused request does not cost the proof. The history names the person and the app, never a key or a code. Permission <c>ai.write</c>.
/// It is an Execute service (it owns its transaction and holds the key only in memory); it never calls out to the asking app.
/// </summary>
public sealed class LinkApp(DataSources data, AppLinkStore links, AuditStore audit, TimeProvider clock) : Service<LinkAsk, LinkGranted>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.write") { StepUp = "ai.link" };

    protected override Error? Validate(LinkAsk input) =>
        AppLinkRules.Check(input.Request.GivenName, input.Request.Return, string.Join(",", input.Request.Want), input.Request.State, input.Request.Challenge, "S256").Error is null ? null : Error.Invalid("invalid", "The request is not valid.");

    protected override async ValueTask<Result<LinkGranted>> Run(Call<LinkAsk> c)
    {
        var req = c.In.Request;
        var existing = await links.FindByOriginAsync(req.Origin, c.Ct);
        // an origin known with ANOTHER return address needs the owner's tick (else a page of the same origin could send the keys to another path)
        if (existing is { ReturnUri.Length: > 0 } known && known.ReturnUri != req.Return && !c.In.ReplaceReturn)
            return Error.Conflict("return_changed", "This app was linked with another return address.");

        var code = AppLinkRules.NewCode();
        Guid appId; string key; string[] scopes; string name; AppLink link;
        await using (var conn = await data.Write.OpenConnectionAsync(c.Ct))
        await using (var tx = await conn.BeginTransactionAsync(c.Ct))
        {
            // the proof is used up first inside the transaction: if anything below fails it is put back with the rest, and nobody keeps a proof that was spent
            await using (var spend = conn.Cmd(tx, "update sessions set confirmed_at = null where id = $1 and confirmed_at is not null", c.Caller.SessionId))
                if (await spend.ExecuteNonQueryAsync(c.Ct) != 1) { await tx.RollbackAsync(c.Ct); return StepUpRule.Needed("ai.link"); }

            key = AiRules.NewKey();
            if (existing?.AiAppId is { } old && (await Entry(conn, tx, old, c.Ct)).FirstOrDefault() is { } row)
            {
                // reconnect: the same entry, a NEW key (the old one stops), unblocked; the other scopes of the key stay, the granted one is added
                scopes = [.. AiRules.Scopes.Where(s => s == AiRules.ManageScope || row.Item2.Contains(s))];
                await using var upd = conn.Cmd(tx, "update ai_apps set key_hash = $2, key_hint = $3, active = true, scopes = $4 where id = $1", old, AiRules.HashKey(key), AiRules.KeyHint(key), scopes);
                await upd.ExecuteNonQueryAsync(c.Ct);
                appId = old; name = row.Item1;
            }
            else
            {
                scopes = [AiRules.ManageScope];
                appId = Ids.New();
                name = await FreeNameAsync(conn, tx, req, c.Ct) ?? throw new InvalidOperationException("name_taken");
                // allowed is empty: this entry calls no model at all (scope apps.manage only)
                await using var ins = conn.Cmd(tx, "insert into ai_apps (id, name, key_hash, key_hint, allowed, rate_per_minute, scopes) values ($1, $2, $3, $4, array[]::text[], 30, $5)", appId, name, AiRules.HashKey(key), AiRules.KeyHint(key), scopes);
                await ins.ExecuteNonQueryAsync(c.Ct);
            }

            var linked = await Links(conn, tx, $"insert into app_links (origin, name, ai_app_id, linked_at, return_uri) values ($1, $2, $3, $4, $5) on conflict (lower(origin)) do update set name = excluded.name, ai_app_id = excluded.ai_app_id, linked_at = excluded.linked_at, return_uri = excluded.return_uri, revoked_at = null returning {AppLinkStore.Columns}",
                c.Ct, req.Origin, name, appId, clock.GetUtcNow(), req.Return);
            link = linked[0];
            var now = clock.GetUtcNow();
            // every older code of this link, redeemed ones too, goes: an old code can never touch the new key
            await using (var del = conn.Cmd(tx, "delete from app_link_codes where link_id = $1 or expires_at < $2", link.Id, now - AppLinkRules.CodeRetention)) await del.ExecuteNonQueryAsync(c.Ct);
            var payload = links.Seal(JsonSerializer.Serialize(new LinkPayload(appId, scopes, key), LinkJson.Default.LinkPayload), link.Id);
            await using (var ins = conn.Cmd(tx, "insert into app_link_codes (hash, link_id, challenge, return_uri, base_url, payload, created_at, expires_at) values ($1, $2, $3, $4, $5, $6, $7, $8)",
                AppLinkRules.Hash(code), link.Id, req.Challenge, req.Return, c.In.BaseUrl, payload, now, now + AppLinkRules.CodeLifetime)) await ins.ExecuteNonQueryAsync(c.Ct);
            await tx.CommitAsync(c.Ct);
        }
        await audit.AddAsync(c.Caller.Name, existing is null ? "app.connect" : "app.reconnect", c.Client.Address, $"{name} ({req.Origin}) scopes={string.Join(",", scopes)}", c.Ct);
        return new LinkGranted(code, existing is not null);
    }

    private static async Task<List<(string, string[])>> Entry(Npgsql.NpgsqlConnection conn, Npgsql.NpgsqlTransaction tx, Guid id, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, "select name, scopes from ai_apps where id = $1", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<(string, string[])>();
        while (await r.ReadAsync(ct)) list.Add((r.GetString(0), r.GetFieldValue<string[]>(1)));
        return list;
    }

    private static async Task<List<AppLink>> Links(Npgsql.NpgsqlConnection conn, Npgsql.NpgsqlTransaction tx, string sql, CancellationToken ct, params object?[] args)
    {
        await using var cmd = conn.Cmd(tx, sql, args);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<AppLink>();
        while (await r.ReadAsync(ct)) list.Add(AppLinkStore.Read(r));
        return list;
    }

    /// <summary>The app's name, then with its address, then numbered: names are unique among the entries (a check here, inside the transaction).</summary>
    private static async Task<string?> FreeNameAsync(Npgsql.NpgsqlConnection conn, Npgsql.NpgsqlTransaction tx, AppLinkRequest req, CancellationToken ct)
    {
        var host = Uri.TryCreate(req.Origin, UriKind.Absolute, out var u) ? u.Authority : req.Origin;
        var baseName = req.Name.Length > AiRules.MaxNameLength ? req.Name[..AiRules.MaxNameLength] : req.Name;
        var withHost = $"{baseName} ({host})";
        var candidates = new List<string> { baseName, withHost.Length > AiRules.MaxNameLength ? withHost[^AiRules.MaxNameLength..] : withHost };
        for (var i = 2; i < 20; i++) candidates.Add($"{baseName} {i}");
        foreach (var candidate in candidates)
        {
            await using var cmd = conn.Cmd(tx, "select 1 from ai_apps where lower(name) = lower($1)", candidate);
            if (await cmd.ExecuteScalarAsync(ct) is null) return candidate;
        }
        return null;
    }
}
