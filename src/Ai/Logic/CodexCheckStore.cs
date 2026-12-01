using Ai.Integrations;
using Base.Data;

namespace Ai;

/// <summary>The last result of the self-test of the Codex container (table ai_codex_check, one row). Only the background worker and the button "Run the self-test now" write it.</summary>
public sealed class CodexCheckStore(DataSources data)
{
    public const string Sql = "select at, ok, failed, version, pinned from ai_codex_check where id";

    public static CodexSelfTestResult Read(Npgsql.NpgsqlDataReader r) => new(r.GetFieldValue<DateTimeOffset>(0), r.GetBoolean(1), r.GetFieldValue<string[]>(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetString(4));

    public async Task<CodexSelfTestResult?> ReadAsync(CancellationToken ct = default) => (await data.Read.QueryAsync(Sql, Read, ct)).FirstOrDefault();

    public async Task SaveAsync(CodexSelfTestResult result, CancellationToken ct = default) =>
        await data.Write.ExecAsync("""
            insert into ai_codex_check (id, at, ok, failed, version, pinned) values (true, $1, $2, $3, $4, $5)
            on conflict (id) do update set at = excluded.at, ok = excluded.ok, failed = excluded.failed, version = excluded.version, pinned = excluded.pinned
            """, ct, result.At, result.Ok, result.Failed, result.Version, result.Pinned);
}
