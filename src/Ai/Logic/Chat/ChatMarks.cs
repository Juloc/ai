using Base.Data;

namespace Ai;

/// <summary>Where the marks of one chat are kept: a conversation of the built-in chat, the MCP session of an agent, or (no session) the agent itself.</summary>
public sealed record MarkScope(Guid ClientId, Guid? Conversation, string? Session)
{
    public static MarkScope Of(McpClient client) => new(client.Id, client.Conversation, client.Chat);
}

/// <summary>What a chat has read so far, as "app/tool": <see cref="Foreign"/> the answers with text of strangers, <see cref="Read"/> every app answer. Never a content.</summary>
public sealed record ChatReading(IReadOnlyList<string> Foreign, IReadOnlyList<string> Read)
{
    public static readonly ChatReading None = new([], []);

    /// <summary>The chat read text of strangers: every write in it asks the person.</summary>
    public bool Marked => Foreign.Count > 0;

    public ChatReading With(IEnumerable<string> foreign) => new([.. Foreign.Union(foreign)], [.. Read.Union(foreign)]);
}

/// <summary>
/// The marks of the chats (docs/CHAT.md, "Text of strangers"; migration 026). A mark is written before the answer it stands for is handed out, and nothing in this app ever removes one: no service, no tool, no page. Only the
/// mark of calls without a session runs out, 24 hours after the latest of them.
/// </summary>
public sealed class ChatMarks(DataSources data, TimeProvider time)
{
    /// <summary>How long the marks of calls without a session count (they cannot be told apart by chat).</summary>
    public static readonly TimeSpan ClientLife = TimeSpan.FromHours(24);

    /// <summary>A source list keeps the first three and the latest three.</summary>
    private static string Append(string list, string value) =>
        $"case when {value} = any({list}) then {list} when cardinality({list}) < 6 then {list} || {value} else ({list})[1:3] || ({list})[5:6] || {value} end";

    private static string Set() => $"read_sources = {Append("read_sources", "$2::text")}, foreign_sources = case when $3 then {Append("foreign_sources", "$2::text")} else foreign_sources end";

    /// <summary>An answer of <paramref name="source"/> is about to reach the model of this chat.</summary>
    public async Task AddAsync(MarkScope scope, string source, bool foreign, CancellationToken ct)
    {
        if (scope.Conversation is { } conversation)
        {
            await data.Write.ExecAsync($"update chat_conversations set {Set()} where id = $1", ct, conversation, source, foreign);
            return;
        }
        if (scope.Session is { } session && await data.Write.ExecAsync($"update mcp_chats set {Set()} where client_id = $1 and chat = $4", ct, scope.ClientId, source, foreign, session) > 0) return;
        var now = time.GetUtcNow();
        var read = "(case when read_at > $5 then read_sources else '{}' end)";          // a list that ran out begins again
        var strange = "(case when foreign_at > $5 then foreign_sources else '{}' end)";
        await data.Write.ExecAsync(
            $"update mcp_clients set read_sources = {Append(read, "$2::text")}, read_at = $4, foreign_sources = case when $3 then {Append(strange, "$2::text")} else foreign_sources end, foreign_at = case when $3 then $4 else foreign_at end where id = $1",
            ct, scope.ClientId, source, foreign, now, now - ClientLife);
    }

    /// <summary>
    /// What this chat has read. An agent's chat also counts what its client read without a session; a call without a session counts everything its client read in the last 24 hours (it could belong to any of its chats: in doubt
    /// the person is asked).
    /// </summary>
    public async Task<ChatReading> ReadingAsync(MarkScope scope, CancellationToken ct)
    {
        static (string[] Foreign, string[] Read) Row(Npgsql.NpgsqlDataReader r) => (r.GetFieldValue<string[]>(0), r.GetFieldValue<string[]>(1));
        IReadOnlyList<(string[] Foreign, string[] Read)> rows;
        if (scope.Conversation is { } conversation)
            rows = await data.Write.QueryAsync("select foreign_sources, read_sources from chat_conversations where id = $1", r => Row(r), ct, conversation);
        else
        {
            var since = time.GetUtcNow() - ClientLife;
            const string client = "select case when foreign_at > $2 then foreign_sources else '{}' end, case when read_at > $2 then read_sources else '{}' end from mcp_clients where id = $1";
            rows = scope.Session is { } session
                ? await data.Write.QueryAsync($"select foreign_sources, read_sources from mcp_chats where client_id = $1 and chat = $3 union all {client}", r => Row(r), ct, scope.ClientId, since, session)
                : await data.Write.QueryAsync($"select foreign_sources, read_sources from mcp_chats where client_id = $1 and created_at > $2 union all {client}", r => Row(r), ct, scope.ClientId, since);
        }
        return new ChatReading([.. rows.SelectMany(r => r.Foreign).Distinct()], [.. rows.SelectMany(r => r.Read).Distinct()]);
    }
}
