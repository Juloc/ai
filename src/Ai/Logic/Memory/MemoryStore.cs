using Base.Data;

namespace Ai;

/// <summary>
/// The memory of a person for the chat engine (Execute side: its own connections, like <see cref="ChatStore"/>). EVERY statement names the person (DATA-03): the lines of one person never reach the turn of another. Only live lines
/// (<c>deleted_at is null</c>) are read, so a deleted line is never used.
/// </summary>
public sealed class MemoryStore(DataSources data)
{
    /// <summary>The person's switch "use my memory in chats": no row means on.</summary>
    public async Task<bool> UseAsync(Guid userId, CancellationToken ct) =>
        (await data.Read.QueryAsync("select use_in_chats from memory_prefs where user_id = $1", r => r.GetBoolean(0), ct, userId)).FirstOrDefault(true);

    /// <summary>The live lines of the person, goals first (the cap of the system line is <see cref="MemoryRules.SystemBlock"/>'s; more than 200 are never read).</summary>
    public async Task<IReadOnlyList<(string Kind, string Text)>> LinesAsync(Guid userId, CancellationToken ct) =>
        await data.Read.QueryAsync("select kind, text from memories where user_id = $1 and deleted_at is null order by case kind when 'goal' then 0 when 'fact' then 1 when 'preference' then 2 else 3 end, created_at, id limit 200",
            r => (r.GetString(0), r.GetString(1)), ct, userId);

    /// <summary>
    /// What a chat turn uses of the memory: <see cref="MemoryUse.On"/> is the person's switch (the tool <c>memory_propose</c> is offered only then) and <see cref="MemoryUse.Block"/> is the text for the system line, which is made ONLY when the switch is on AND the
    /// provider of the turn is marked as trusted (<see cref="ProviderStore.MemoryTrustedAsync"/>); an untrusted provider never sees a line, and the lines are not even read then.
    /// </summary>
    public async Task<MemoryUse> OpenAsync(Guid userId, bool providerTrusted, CancellationToken ct)
    {
        if (!await UseAsync(userId, ct)) return new MemoryUse(false, null);
        return new MemoryUse(true, providerTrusted ? MemoryRules.SystemBlock(await LinesAsync(userId, ct)) : null);
    }
}

/// <summary>The memory as one turn uses it (see <see cref="MemoryStore.OpenAsync"/>).</summary>
public sealed record MemoryUse(bool On, string? Block);
