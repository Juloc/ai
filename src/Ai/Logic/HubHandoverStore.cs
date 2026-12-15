using Base.Data;

namespace Ai;

/// <summary>What the handover to JulOS has reached for one hub (table <c>hub_handover</c>): the hash of the hub key of the link it was done for and the state, <c>done</c> or <c>refused</c>. No key is kept.</summary>
public sealed class HubHandoverStore(DataSources data, TimeProvider time)
{
    public const string Done = "done", Refused = "refused";

    public async Task<(string KeyHash, string State)?> GetAsync(string origin, CancellationToken ct) =>
        (await data.Read.QueryAsync("select key_hash, state from hub_handover where hub_origin = $1", r => (r.GetString(0), r.GetString(1)), ct, origin)).Cast<(string, string)?>().FirstOrDefault();

    public async Task SetAsync(string origin, string keyHash, string state, CancellationToken ct) =>
        await data.Write.ExecAsync("insert into hub_handover (hub_origin, key_hash, state, at) values ($1, $2, $3, $4) on conflict (hub_origin) do update set key_hash = excluded.key_hash, state = excluded.state, at = excluded.at", ct,
            origin, keyHash, state, time.GetUtcNow());
}
