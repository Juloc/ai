using Base.Accounts;
using Base.Data;
using Npgsql;

namespace Ai;

// STOPGAP until base 1.1's granting half (CODE-07, C-14). Ported from JulOS (AppLinkStore).

public sealed record AppLink(Guid Id, string Origin, string Name, Guid? AiAppId, DateTimeOffset LinkedAt, DateTimeOffset? RevokedAt, string ReturnUri);

/// <summary>What a redeemed code delivers: the link, the address of this app as the asking app saw it, and the key (JSON, plain only now).</summary>
public sealed record AppLinkRedeemed(Guid LinkId, string BaseUrl, string PayloadJson);

public enum AppLinkRedeem { Ok, Invalid, Reused }

/// <summary>
/// The links and their one-time codes (tables app_links, app_link_codes). A code enters the database only as a hash, lives 60 seconds and works once. The key it delivers lies encrypted in the row (SecretBox, bound to the link)
/// until the code is redeemed, then it is emptied. The statements that make a link run in the transaction of <see cref="LinkApp"/>; redeeming and revoking have transactions of their own.
/// </summary>
public sealed class AppLinkStore(DataSources data, SecretBox box, TimeProvider clock)
{
    public const string Columns = "id, origin, name, ai_app_id, linked_at, revoked_at, return_uri";

    public static AppLink Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.GetFieldValue<DateTimeOffset>(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5), r.GetString(6));

    public async Task<AppLink?> FindByOriginAsync(string origin, CancellationToken ct = default) =>
        (await data.Write.QueryAsync($"select {Columns} from app_links where lower(origin) = lower($1)", Read, ct, origin)).FirstOrDefault();

    public async Task<AppLink?> FindAsync(Guid id, CancellationToken ct = default) =>
        (await data.Write.QueryAsync($"select {Columns} from app_links where id = $1", Read, ct, id)).FirstOrDefault();

    public async Task<AppLink?> FindByAiAppAsync(Guid aiAppId, CancellationToken ct = default) =>
        (await data.Write.QueryAsync($"select {Columns} from app_links where ai_app_id = $1", Read, ct, aiAppId)).FirstOrDefault();

    public byte[] Seal(string json, Guid linkId) => box.Encrypt(json, linkId);

    /// <summary>
    /// Cleans up: of expired codes the encrypted payload is emptied at once (not later), the rows without payload stay briefly so that a second presentation is recognised.
    /// Called on every load of the page and on every exchange.
    /// </summary>
    public async Task SweepAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        await data.Write.ExecAsync("update app_link_codes set payload = null where payload is not null and expires_at <= $1", ct, now);
        await data.Write.ExecAsync("delete from app_link_codes where expires_at < $1", ct, now - AppLinkRules.CodeRetention);
    }

    /// <summary>
    /// Redeems a code, in one transaction: the row is used up by one update (two simultaneous presentations do not both get it). A wrong verifier or return address uses the code up all the same. Reused: the code was redeemed
    /// once already; revoking then needs proof (verifier AND return address of that code), and linkId names what to revoke.
    /// </summary>
    public async Task<(AppLinkRedeem Result, AppLinkRedeemed? Redeemed, Guid? LinkId)> RedeemAsync(string codeHash, string? verifier, string? returnUri, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        await using var conn = await data.Write.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        Guid linkId; string challenge, ret, baseUrl; byte[]? payload;
        await using (var cmd = conn.Cmd(tx, "update app_link_codes set used_at = $2 where hash = $1 and used_at is null and expires_at > $2 returning link_id, challenge, return_uri, base_url, payload", codeHash, now))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct))
            {
                await r.DisposeAsync();
                await using var find = conn.Cmd(tx, "select link_id, delivered, challenge, return_uri from app_link_codes where hash = $1 and used_at is not null", codeHash);
                await using var fr = await find.ExecuteReaderAsync(ct);
                // revoked only with proof: the holder of the code presents it again with verifier and return address. Whoever only knows the code can revoke nothing.
                if (await fr.ReadAsync(ct) && fr.GetBoolean(1) && string.Equals(returnUri, fr.GetString(3), StringComparison.Ordinal) && AppLinkRules.VerifierMatches(verifier, fr.GetString(2)))
                    return (AppLinkRedeem.Reused, null, fr.GetGuid(0));
                return (AppLinkRedeem.Invalid, null, null);
            }
            linkId = r.GetGuid(0); challenge = r.GetString(1); ret = r.GetString(2); baseUrl = r.GetString(3); payload = r.IsDBNull(4) ? null : r.GetFieldValue<byte[]>(4);
        }
        // from here the code is used up, also when it is refused
        if (returnUri is null || !string.Equals(returnUri, ret, StringComparison.Ordinal) || !AppLinkRules.VerifierMatches(verifier, challenge) || payload is null || box.Decrypt(payload, linkId) is not { } json)
        {
            await using var wipe = conn.Cmd(tx, "update app_link_codes set payload = null where hash = $1", codeHash);
            await wipe.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return (AppLinkRedeem.Invalid, null, linkId);
        }
        await using (var done = conn.Cmd(tx, "update app_link_codes set delivered = true, payload = null where hash = $1", codeHash)) await done.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return (AppLinkRedeem.Ok, new AppLinkRedeemed(linkId, baseUrl, json), linkId);
    }

    /// <summary>
    /// Revokes what a link made: the entry is blocked and gets a new key that nobody knows (it stays visible with its usage; connecting again revives it), the link is marked. Used for an unlink by the app and for a replayed code.
    /// </summary>
    public async Task RevokeAsync(AppLink link, CancellationToken ct = default)
    {
        await using var conn = await data.Write.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (link.AiAppId is { } id) await RevokeEntryAsync(conn, tx, id, ct);
        await using (var cmd = conn.Cmd(tx, "update app_links set revoked_at = $2 where id = $1", link.Id, clock.GetUtcNow())) await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>An entry without a link row (a key that unlinks itself): blocked and renewed to a key nobody knows.</summary>
    public async Task RevokeEntryAsync(Guid appId, CancellationToken ct = default)
    {
        await using var conn = await data.Write.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await RevokeEntryAsync(conn, tx, appId, ct);
        await tx.CommitAsync(ct);
    }

    private static async Task RevokeEntryAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid appId, CancellationToken ct)
    {
        var unknown = AiRules.NewKey();            // never shown, never kept
        await using var cmd = conn.Cmd(tx, "update ai_apps set active = false, key_hash = $2, key_hint = $3 where id = $1", appId, AiRules.HashKey(unknown), AiRules.KeyHint(unknown));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
