namespace Ai;

/// <summary>
/// The look before an APPROVED write is run, by the call or by the worker (docs/MCP.md): the person allowed it some time ago, so everything that makes this client may-be-no-longer-allowed is read again NOW: the switch of the door, the client (still there,
/// not blocked, not expired, still the same person's), and the person (still active and linked to the hub; for an agent's key also still holding <c>ai.write</c>). Returns the client and the person's hub sub, or null when anything changed; then nothing is run and the request is ended at JulOS.
/// A re-key and a block also cancel the open requests of the client (<see cref="McpApprovalStore.CancelOfClientAsync"/>), so a request is not shown to the person for something that can not run.
/// </summary>
public sealed class McpRunGate(McpSettingsStore settings, McpClientStore clients, TimeProvider time)
{
    public async Task<(McpClient Client, Guid Sub)?> CheckAsync(Guid clientId, Guid userId, CancellationToken ct)
    {
        if (!await settings.EnabledAsync(ct)) return null;
        if (await clients.FindAsync(clientId, ct) is not { Active: true } client || client.IsExpired(time.GetUtcNow()) || client.UserId != userId || !await clients.PersonAllowsAsync(client, ct)) return null;
        return await clients.PersonSubAsync(userId, ct) is { } sub ? (client, sub) : null;
    }
}
