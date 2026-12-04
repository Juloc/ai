using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Npgsql;

namespace Ai;

/// <summary>What the connect answer carries for the scope "ai": nothing, a new gateway key, or the note that the key held is still the one.</summary>
public enum ConnectAiAnswer { None, Fresh, Kept }

/// <summary>
/// The connect scope "ai" (decision of 2026-12-04, docs/GATEWAY.md "Connect: the scope ai"): an app that is granted it gets, in the answer of the exchange, <c>ai: {base, key}</c> with a gateway key for /api/ai/v1, the same contract
/// JulOS uses as a hub. The key is an entry of <c>ai_apps</c> tied to the connected app (<c>connected_app_id</c>), with the default budgets of a new entry. The base's hook (<c>ConnectOptions.ExtraFor</c>) calls it once when a code is redeemed.
/// Ending it needs no hook: migration 008 blocks the entry and destroys its key when the connected app is revoked (unlink or taken back) or loses the right.
/// </summary>
public sealed class ConnectAiKeys(DataSources data)
{
    public const string Scope = "ai";

    /// <summary>The defaults of an entry made by connect: the form's own (30 calls a minute, no token limit, no files, not sensitive) and only the providers a family may trust (never one that forwards to third parties).</summary>
    public static readonly string[] DefaultAllowed = [.. AiRules.ProviderIds.Where(AiRules.IsTrusted)];
    public const int DefaultRatePerMinute = 30;

    /// <summary>The decision, pure. A key only for an app that holds the right now, was not taken back and knows this app's address; "kept" only when the base kept the key (it checked the proof) AND an entry exists that the asker can hold.</summary>
    public static ConnectAiAnswer Decide(ConnectedApp app, bool keyMade, bool entryExists)
    {
        if (app.RevokedAt is not null || app.BaseUrl is null || !app.Scopes.Contains(Scope, StringComparer.Ordinal)) return ConnectAiAnswer.None;
        return !keyMade && entryExists ? ConnectAiAnswer.Kept : ConnectAiAnswer.Fresh;
    }

    /// <summary>The entry's name: the app's own name, or with a short piece of its id when another entry has that name already.</summary>
    public static string EntryName(ConnectedApp app, bool taken)
    {
        var name = AiRules.ValidateName(app.Name) is null ? app.Name.Trim() : "App " + app.Id.ToString("N")[..8];
        return taken ? (name.Length > 50 ? name[..50] : name) + " " + app.Id.ToString("N")[..8] : name;
    }

    /// <summary>The hook of the base. Called while the answer is written, so it waits for the database (one or two statements); it never throws: without the field the person connects again.</summary>
    public IReadOnlyDictionary<string, JsonNode?>? ExtraFor(ConnectedApp app, bool keyMade)
    {
        try
        {
            var field = AnswerAsync(app, keyMade, CancellationToken.None).GetAwaiter().GetResult();
            return field is null ? null : new Dictionary<string, JsonNode?> { ["ai"] = field };
        }
        catch (Exception e) when (e is not OperationCanceledException) { return null; }
    }

    public async Task<JsonObject?> AnswerAsync(ConnectedApp app, bool keyMade, CancellationToken ct)
    {
        var exists = await data.Write.QueryAsync("select 1 from ai_apps where connected_app_id = $1", r => r.GetInt32(0), ct, app.Id);
        switch (Decide(app, keyMade, exists.Count > 0))
        {
            case ConnectAiAnswer.Kept: return new JsonObject { ["base"] = app.BaseUrl, ["keyKept"] = true };
            case ConnectAiAnswer.Fresh: return new JsonObject { ["base"] = app.BaseUrl, ["key"] = await MakeKeyAsync(app, ct) };
            default: return null;
        }
    }

    /// <summary>Makes the entry of this connected app with a fresh key, or gives the existing one (also a blocked one) a fresh key and wakes it. Only the hash is stored.</summary>
    private async Task<string> MakeKeyAsync(ConnectedApp app, CancellationToken ct)
    {
        var key = AiRules.NewKey();
        for (var taken = false; ; taken = true)
        {
            try
            {
                await data.Write.ExecAsync(
                    "insert into ai_apps (id, name, key_hash, key_hint, allowed, rate_per_minute, scopes, connected_app_id) values ($1, $2, $3, $4, $5, $6, array['ai']::text[], $7) " +
                    "on conflict (connected_app_id) where connected_app_id is not null do update set key_hash = excluded.key_hash, key_hint = excluded.key_hint, active = true",
                    ct, Ids.New(), EntryName(app, taken), AiRules.HashKey(key), AiRules.KeyHint(key), DefaultAllowed, DefaultRatePerMinute, app.Id);
                return key;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation && !taken) { }       // the name is another entry's: once more with a piece of the id
        }
    }
}
