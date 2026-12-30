using Base.Accounts;
using Base.Data;
using System.Security.Cryptography;

namespace Ai;

/// <summary>
/// C-32: what only this app holds of a person ends with their access (blocked, deleted, ended in the hub): the keys of their agents stop for good (also after an unblock: a new key is made by the person), what those agents wait for is cancelled,
/// their chats end, and an answer that is being made for the person is stopped. The keys of connected apps end through the base (<see cref="ConnectAiKeys"/>).
/// </summary>
public sealed class AiAccessEnding(ChatEngine chats) : IAccessEnding
{
    public async Task EndAsync(SqlTx tx, Guid person, CancellationToken ct)
    {
        foreach (var id in await tx.QueryAsync("select id from mcp_clients where user_id = $1", static r => r.GetGuid(0), ct, person))
        {
            // a random hash nobody holds a key for: the old key is gone, not only switched off
            await tx.ExecAsync("update mcp_clients set active = false, key_hash = $2, key_hint = '' where id = $1 and kind = 'agent'", ct, id, RandomNumberGenerator.GetBytes(32));
            await McpApprovalStore.CancelOfClientAsync(tx, id, ct);
            await McpChatStore.EndOfClientAsync(tx, id, ct);
        }
        chats.StopOf(person);
    }
}
