using Base.Data;
using Npgsql;

namespace Ai;

/// <summary>
/// The apps at run time (table ai_apps): finding an app by its key and noting its use. The key is shown once and only its SHA-256 is stored; a key opens the AI calls and nothing else in this app.
/// The services of the settings pages (list, create, change, block, new key, delete) run their own statements in their own transactions and share <see cref="Columns"/> and <see cref="Read"/>.
/// </summary>
public sealed class AiAppStore(DataSources data, TimeProvider time)
{
    public const string Columns = "id, name, key_hint, active, allowed, daily_tokens, monthly_tokens, rate_per_minute, allow_files, created_at, last_used_at, scopes, sensitive, fallback_model, speech_day_chars, speech_month_chars, image_day, image_month, model_order, order_mode, order_preset";

    /// <summary>How many columns <see cref="Columns"/> has: a statement that adds its own reads them from this position.</summary>
    public const int ColumnCount = 21;

    /// <summary>Reads the columns of <see cref="Columns"/> from the position <paramref name="o"/>.</summary>
    public static AiApp Read(NpgsqlDataReader r, int o = 0) => new(r.GetGuid(o), r.GetString(o + 1), r.GetString(o + 2), r.GetBoolean(o + 3), r.GetFieldValue<string[]>(o + 4),
        r.IsDBNull(o + 5) ? null : r.GetInt64(o + 5), r.IsDBNull(o + 6) ? null : r.GetInt64(o + 6), r.GetInt32(o + 7), r.GetBoolean(o + 8), r.GetFieldValue<DateTimeOffset>(o + 9),
        r.IsDBNull(o + 10) ? null : r.GetFieldValue<DateTimeOffset>(o + 10), r.GetFieldValue<string[]>(o + 11), r.GetBoolean(o + 12), r.IsDBNull(o + 13) ? null : r.GetString(o + 13),
        r.IsDBNull(o + 14) ? null : r.GetInt64(o + 14), r.IsDBNull(o + 15) ? null : r.GetInt64(o + 15),
        r.IsDBNull(o + 16) ? null : r.GetInt64(o + 16), r.IsDBNull(o + 17) ? null : r.GetInt64(o + 17),
        r.IsDBNull(o + 18) ? null : r.GetFieldValue<string[]>(o + 18), r.GetString(o + 19), r.IsDBNull(o + 20) ? null : r.GetString(o + 20));

    /// <summary>The app of a key, or null. Every stored hash is compared (the same time for a hit and a miss); a blocked app is an app too.</summary>
    public async Task<AiApp?> FindByKeyAsync(string key, CancellationToken ct = default)
    {
        var hash = AiRules.HashKey(key);
        var candidates = await data.Read.QueryAsync($"select key_hash, {Columns} from ai_apps", r => (r.GetFieldValue<byte[]>(0), Read(r, 1)), ct);
        return AiRules.Match(hash, candidates);
    }

    public async Task TouchAsync(Guid id, CancellationToken ct = default) =>
        await data.Write.ExecAsync("update ai_apps set last_used_at = $2 where id = $1", ct, id, time.GetUtcNow());
}
