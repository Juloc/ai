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

    /// <summary>Whether only the free models of this provider may be used (switch "Nur Gratis-Modelle", OpenRouter). Off at the start.</summary>
    public async Task<bool> FreeOnlyAsync(string id, CancellationToken ct = default) =>
        await data.Read.ScalarAsync<bool?>("select free_only from ai_providers where id = $1", ct, id) == true;

    /// <summary>The amounts a month the owner typed in, per provider (whole US dollars).</summary>
    public async Task<IReadOnlyDictionary<string, int>> AmountsAsync(CancellationToken ct = default) =>
        (await data.Read.QueryAsync("select id, monthly_dollars from ai_providers where monthly_dollars is not null", r => (r.GetString(0), r.GetInt32(1)), ct)).ToDictionary(r => r.Item1, r => r.Item2);

    /// <summary>The plain key for the call at the provider, or null (none stored, cannot be decrypted).</summary>
    public async Task<string?> GetKeyAsync(string id, CancellationToken ct = default) =>
        await data.Read.ScalarAsync<byte[]>("select sealed_key from ai_providers where id = $1", ct, id) is { } sealedKey ? box.Decrypt(sealedKey, Bind(id)) : null;

    /// <summary>
    /// The fake provider of the tests has no row in <c>ai_providers</c> (its id is not allowed there), so a test marks it here. A real app never has the fake provider.
    /// </summary>
    public bool FakeMemoryTrusted { get; set; }

    /// <summary>
    /// Whether the owner marked this provider as trusted with the memory of the people (<c>ai_providers.trusted</c>, switch on the provider's setup dialog): only then do a person's lines go into the system line of a chat turn.
    /// Not the same as <see cref="AiRules.IsTrusted"/> (the code rule for apps with money, documents or health). A provider with no row, or an unknown one, is not trusted.
    /// </summary>
    public async Task<bool> MemoryTrustedAsync(string id, CancellationToken ct = default) =>
        id == AiRules.FakeId ? FakeMemoryTrusted : await data.Read.ScalarAsync<bool?>("select trusted from ai_providers where id = $1", ct, id) == true;
}
