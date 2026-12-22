using Ai.Integrations;
using Base.Service;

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

/// <summary>
/// The chats a write that came through the tool door ended, told to JulOS after its commit as a page tells its own. The service notes them on the request, the subscription on <see cref="WriteNotifier"/> (AiHost) takes them once the write is committed: a write that
/// was refused or rolled back is never told, and nothing outlives the request. A page's call (a browser) notes nothing: the page tells itself.
/// </summary>
public sealed class McpToolChatEnds(IHttpContextAccessor http, McpChatEnds ends)
{
    private static readonly object Key = new();

    public void Note(Caller caller, McpEnded ended)
    {
        if (caller.Via != Via.Browser && http.HttpContext is { } context) context.Items[Key] = ended;
    }

    /// <summary>Called after a commit; never awaited, never throws (<see cref="McpChatEnds.TellAsync"/> logs what fails).</summary>
    public void TellCommitted()
    {
        if (http.HttpContext is { } context && context.Items.Remove(Key, out var noted) && noted is McpEnded ended) _ = ends.TellAsync(ended);
    }
}
