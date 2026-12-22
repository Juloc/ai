using System.Text.Json.Serialization;
using Base.Data;

namespace Ai;

/// <summary>What the switch and the default model of the gateway say (table ai_settings, one row).</summary>
public sealed record AiSettingsRow(bool Enabled, string? DefaultModel, int CodexReservePercent,
    [property: JsonPropertyName("personDayTokenLimit")] long? PersonDayTokens = null, [property: JsonPropertyName("personMonthTokenLimit")] long? PersonMonthTokens = null, bool PaidSpeech = false);

/// <summary>
/// Reads the settings of the gateway outside a request's own connection (the gateway asks on every call; one statement, one row). A service that shows them reads <see cref="Sql"/> on its own connection.
/// The row is changed only by the services <c>SaveAiSettings</c> (and, from A3, the limits per person).
/// </summary>
public sealed class AiSettingsStore(DataSources data)
{
    public const string Sql = "select enabled, default_model, codex_reserve_percent, person_day_tokens, person_month_tokens, paid_speech from ai_settings where id";

    public static AiSettingsRow Read(Npgsql.NpgsqlDataReader r) => new(r.GetBoolean(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetInt32(2), r.IsDBNull(3) ? null : r.GetInt64(3), r.IsDBNull(4) ? null : r.GetInt64(4), r.GetBoolean(5));

    public async Task<AiSettingsRow> ReadAsync(CancellationToken ct = default) => (await data.Read.QueryAsync(Sql, Read, ct))[0];
}
