using System.Security.Cryptography;
using System.Text;
using Base.Accounts;
using Base.Data;

namespace Ai;

/// <summary>
/// The providers of the gateway at run time (table ai_providers): whether each is on, and the API key of the two key providers, encrypted with the key store of the base (<see cref="SecretBox"/>) and bound to its provider.
/// The key leaves this class only through <see cref="GetKeyAsync"/>, to the provider code; never in an answer, never in a log. The services that change the table write through their own transaction and use <see cref="Seal"/>.
/// </summary>
public sealed class ProviderStore(DataSources data, SecretBox box)
{
    // The "associated data" of the encryption: a key is bound to its provider and fits no other
    private static Guid Bind(string id) => new(SHA256.HashData(Encoding.UTF8.GetBytes("ai-provider:" + id))[..16]);

    public static byte[] Seal(SecretBox box, string id, string key) => box.Encrypt(key, Bind(id));

    public async Task<IReadOnlyDictionary<string, (bool Enabled, bool KeySet)>> ListAsync(CancellationToken ct = default)
    {
        var rows = await data.Read.QueryAsync("select id, enabled, sealed_key is not null from ai_providers", r => (r.GetString(0), r.GetBoolean(1), r.GetBoolean(2)), ct);
        return rows.ToDictionary(r => r.Item1, r => (r.Item2, r.Item3));
    }

    /// <summary>The plain key for the call at the provider, or null (none stored, cannot be decrypted).</summary>
    public async Task<string?> GetKeyAsync(string id, CancellationToken ct = default) =>
        await data.Read.ScalarAsync<byte[]>("select sealed_key from ai_providers where id = $1", ct, id) is { } sealedKey ? box.Decrypt(sealedKey, Bind(id)) : null;
}
