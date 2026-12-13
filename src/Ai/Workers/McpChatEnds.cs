using Ai.Integrations;

namespace Ai;

/// <summary>
/// Tells JulOS that chats ended (docs/MCP.md, "Chats"), so the person's "yes for this chat" closes at once. It keeps nothing between requests: a service that shuts a door returns the chats it ended (<see cref="McpEnded"/>) and its caller calls <see cref="TellAsync"/> only after the commit.
/// Best effort: a failure is logged with its code only and never retried, and never fails the user's action; the 24 hours at JulOS remain the safety net.
/// </summary>
public sealed class McpChatEnds(JulosStatements julos, ILogger<McpChatEnds> log)
{
    public async Task TellAsync(McpEnded ended)
    {
        foreach (var chat in ended.Chats) await EndAsync(ended.Client, chat);
    }

    public async Task EndAsync(ToolClient client, string chat)
    {
        try
        {
            var r = await julos.EndChatAsync(client, chat, CancellationToken.None);
            if (!r.Ok) log.LogWarning("Chats: JulOS was not told a chat ended ({Code})", r.Code);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { log.LogWarning("Chats: JulOS was not told a chat ended ({Type})", e.GetType().Name); }
    }
}
