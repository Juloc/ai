using System.Collections.Concurrent;
using Ai.Integrations;

namespace Ai;

/// <summary>
/// Tells JulOS that chats ended (docs/MCP.md, "Chats"), so the person's "yes for this chat" closes at once. The services that shut a door <see cref="Queue"/> the derived chat ids inside their transaction; the host calls <see cref="FlushAsync"/> after the commit.
/// Best effort: a failure is logged with its code only and never retried, and never fails the user's action; the 24 hours at JulOS remain the safety net.
/// </summary>
public sealed class McpChatEnds(JulosStatements julos, ILogger<McpChatEnds> log)
{
    private readonly ConcurrentQueue<(ToolClient Client, string Chat)> _queue = new();

    public void Queue(ToolClient client, IEnumerable<string> chats)
    {
        foreach (var chat in chats) _queue.Enqueue((client, chat));
    }

    public async Task FlushAsync()
    {
        while (_queue.TryDequeue(out var one)) await EndAsync(one.Client, one.Chat);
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
