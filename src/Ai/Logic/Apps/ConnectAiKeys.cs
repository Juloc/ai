using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Ai;

/// <summary>What the connect answer carries for the scope "ai": nothing, a new gateway key, or the note that the key held is still the one.</summary>
public enum ConnectAiAnswer { None, Fresh, Kept }

/// <summary>The entry of a connected app: not there; usable (active, its key is the one connect handed out); stale (ended by the connection, or its key was rotated since); blocked by the owner (stays blocked: unblocking needs the step-up).</summary>
public enum ConnectAiEntry { Missing, Usable, Stale, Blocked }

/// <summary>
/// The connect scope "ai" (decision of 2026-12-04, docs/GATEWAY.md "Connect: the scope ai"): an app that is granted it gets, in the answer of the exchange, <c>ai: {base, key}</c> with a gateway key for /api/ai/v1, the same contract
/// JulOS uses as a hub. The key is an entry of <c>ai_apps</c> tied to the connected app (<c>connected_app_id</c>), with the defaults of a new entry (a monthly limit, <see cref="DefaultMonthlyTokens"/>). The base's hook (<c>ConnectOptions.ExtraForAsync</c>) calls it once when a code is redeemed.
/// Ending it is the base's <c>OnChanged</c> hook (<see cref="EndAsync"/>), inside the transaction of the revoke, unlink or narrowing.
/// </summary>
public sealed class ConnectAiKeys(DataSources data, ILogger<ConnectAiKeys> log)
{
    public const string Scope = "ai";

    /// <summary>The defaults of an entry made by connect: the form's own (30 calls a minute, no files, not sensitive) and a monthly token limit (<see cref="DefaultMonthlyTokens"/>) and only the providers a family may trust (never one that forwards to third parties).</summary>
    public static readonly string[] DefaultAllowed = [.. AiRules.ProviderIds.Where(AiRules.IsTrusted)];
    public const int DefaultRatePerMinute = 30;

    /// <summary>
    /// The monthly token limit of an entry made by connect, and what the new-app form shows first (D-1, the owner's choice of 15 Dec). A connected app is not the owner's own build: one in a loop must not burn paid tokens for days. 5 million tokens a month
    /// is far above what a family app uses and far below a bill that hurts. The owner raises or removes it on the app page (raising needs the proof there); at 80 % and at 100 % the admins get one notice each (<see cref="LimitNotices"/>).
    /// </summary>
    public const long DefaultMonthlyTokens = 5_000_000;

    /// <summary>The decision, pure. A key only for an app that holds the right now, was not taken back and knows this app's address. An entry the owner blocked gets nothing (it stays blocked). "Kept" only when the base kept the key (it checked the proof) AND the entry is usable.</summary>
    public static ConnectAiAnswer Decide(ConnectedApp app, bool keyMade, ConnectAiEntry entry)
    {
        if (app.RevokedAt is not null || app.BaseUrl is null || !app.Scopes.Contains(Scope, StringComparer.Ordinal) || entry == ConnectAiEntry.Blocked) return ConnectAiAnswer.None;
        return !keyMade && entry == ConnectAiEntry.Usable ? ConnectAiAnswer.Kept : ConnectAiAnswer.Fresh;
    }

    /// <summary>The entry's name: the app's own name; with another try a short piece of its id, then a random piece, when another entry has the name.</summary>
    public static string EntryName(ConnectedApp app, int attempt)
    {
        var name = AiRules.ValidateName(app.Name) is null ? app.Name.Trim() : "App " + app.Id.ToString("N")[..8];
        if (attempt == 0) return name;
        var piece = attempt == 1 ? app.Id.ToString("N")[..8] : Guid.NewGuid().ToString("N")[..8];
        return (name.Length > 50 ? name[..50] : name) + " " + piece;
    }

    private const int NameTries = 5;

    /// <summary>The hook of the base (<c>ConnectOptions.ExtraForAsync</c>). Called while the answer is written; it never throws: without the field the person connects again (a warning is logged, never a key).</summary>
    public async ValueTask<IReadOnlyDictionary<string, JsonNode?>?> ExtraForAsync(ConnectedApp app, bool keyMade, CancellationToken ct)
    {
        try
        {
            var field = await AnswerAsync(app, keyMade, ct);
            return field is null ? null : new Dictionary<string, JsonNode?> { ["ai"] = field };
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("Connect: no gateway key was given to the app {App} because of an error ({Type}).", app.Id, e.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// The hook of the base (<c>ConnectOptions.OnChanged</c>, decision 380), run inside the transaction of a revoke, an unlink, a replayed code or an exchange that changes the scopes. When the app no longer holds "ai" its
    /// entry is ended in that same transaction: blocked, its key replaced by the hash of a random value (so the old key is no key at all, invalid_key, not just blocked), the hint emptied. <c>ended_by_connect</c> is set only
    /// when the entry was active: an entry the owner blocked stays the owner's block (only the owner's unblock, with the step-up, wakes it). The usage history stays. Nothing here is caught: a failure undoes the change.
    /// </summary>
    public static async ValueTask EndAsync(SqlTx tx, ConnectedApp app, IReadOnlyList<string> scopesAfter, CancellationToken ct)
    {
        if (scopesAfter.Contains(Scope, StringComparer.Ordinal)) return;
        await tx.ExecAsync(
            "update ai_apps set ended_by_connect = ended_by_connect or active, active = false, key_hash = sha256(convert_to(gen_random_uuid()::text || gen_random_uuid()::text, 'UTF8')), key_hint = '' where connected_app_id = $1",
            ct, app.Id);
    }

    public async Task<JsonObject?> AnswerAsync(ConnectedApp app, bool keyMade, CancellationToken ct)
    {
        var rows = await data.Write.QueryAsync("select active, ended_by_connect, key_hash = issued_key_hash from ai_apps where connected_app_id = $1", r => (r.GetBoolean(0), r.GetBoolean(1), !r.IsDBNull(2) && r.GetBoolean(2)), ct, app.Id);
        var state = rows.Count == 0 ? ConnectAiEntry.Missing
            : rows[0] is (false, false, _) ? ConnectAiEntry.Blocked
            : rows[0] is (true, false, true) ? ConnectAiEntry.Usable : ConnectAiEntry.Stale;
        switch (Decide(app, keyMade, state))
        {
            case ConnectAiAnswer.Kept: return new JsonObject { ["base"] = app.BaseUrl, ["keyKept"] = true };
            case ConnectAiAnswer.Fresh: return await MakeKeyAsync(app, ct) is { } key ? new JsonObject { ["base"] = app.BaseUrl, ["key"] = key } : null;
            default: return null;
        }
    }

    /// <summary>
    /// Makes the entry of this connected app with a fresh key, or gives the existing one a fresh key (and wakes it, but only if the connection ended it or it is active: never one the owner blocked). Both branches are
    /// conditional on the connection being live and holding "ai" right now (the redeem has committed before this runs, a revoke may have come in between; the row is locked while the entry is written, so a revoke
    /// waits and its OnChanged then ends the entry). Null when nothing was written. Only the hash is stored.
    /// </summary>
    private async Task<string?> MakeKeyAsync(ConnectedApp app, CancellationToken ct)
    {
        var key = AiRules.NewKey();
        for (var attempt = 0; attempt < NameTries; attempt++)
        {
            try
            {
                var hash = AiRules.HashKey(key);
                var written = await data.Write.ExecAsync(
                    "insert into ai_apps (id, name, key_hash, key_hint, issued_key_hash, allowed, rate_per_minute, scopes, connected_app_id, monthly_tokens) " +
                    "select $1, $2, $3, $4, $3, $5, $6, array['ai']::text[], c.id, $8 from connected_apps c where c.id = $7 and c.revoked_at is null and 'ai' = any (c.scopes) for share of c " +
                    "on conflict (connected_app_id) where connected_app_id is not null do update set key_hash = excluded.key_hash, key_hint = excluded.key_hint, issued_key_hash = excluded.key_hash, active = true, ended_by_connect = false " +
                    "where ai_apps.active or ai_apps.ended_by_connect",
                    ct, Ids.New(), EntryName(app, attempt), hash, AiRules.KeyHint(key), DefaultAllowed, DefaultRatePerMinute, app.Id, DefaultMonthlyTokens);
                return written == 1 ? key : null;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation && attempt < NameTries - 1) { }       // the name is another entry's: again with another piece
        }
        return null;
    }
}
