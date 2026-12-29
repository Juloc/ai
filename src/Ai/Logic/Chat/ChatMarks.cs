using System.Text;
using Base.Data;
using Base.Ui;

namespace Ai;

/// <summary>Where the marks of one chat are kept: a conversation of the built-in chat, the MCP session of an agent, or (no session) the agent itself.</summary>
public sealed record MarkScope(Guid ClientId, Guid? Conversation, string? Session)
{
    public static MarkScope Of(McpClient client) => new(client.Id, client.Conversation, client.Chat);
}

/// <summary>What a chat has read so far, as "app/tool" (<see cref="ChatMarks.Entry"/>): <see cref="Foreign"/> the answers with text of strangers, <see cref="Read"/> every app answer. Never a content.</summary>
public sealed record ChatReading(IReadOnlyList<string> Foreign, IReadOnlyList<string> Read)
{
    public static readonly ChatReading None = new([], []);

    /// <summary>The chat read text of strangers: every write in it asks the person.</summary>
    public bool Marked => Foreign.Count > 0;

    public ChatReading With(IEnumerable<string> foreign) => new([.. Foreign.Union(foreign)], [.. Read.Union(foreign)]);
}

/// <summary>
/// The marks of the chats (docs/CHAT.md, "Text of strangers"; migration 027). A mark is written before the answer it stands for is handed out, and nothing in this app ever removes one: no service, no tool, no page. Only the
/// mark of calls without a session runs out, 24 hours after the latest of them (that of a chat closed with DELETE after 5 minutes).
/// </summary>
public sealed class ChatMarks(DataSources data, TextCatalog texts, TimeProvider time)
{
    /// <summary>The origin line is at most this long (characters), an app's name in it at most <see cref="MaxName"/>.</summary>
    public const int MaxReason = 200, MaxName = 30;

    /// <summary>The mark of what happened before the marks existed (migration 027).</summary>
    public const string Earlier = "ai/earlier";

    /// <summary>
    /// A source as the marks keep it: "app/tool", and behind a blank the name the app is shown by, for the origin line. The name comes from the app or JulOS: letters, digits, blanks and <c>_ . -</c> only, at most <see cref="MaxName"/> characters;
    /// an address is no name.
    /// </summary>
    public static string Entry(string source, string? appName)
    {
        if (appName is null || appName.Contains("://", StringComparison.Ordinal)) return source;
        var name = string.Join(' ', new string([.. appName.Select(c => char.IsWhiteSpace(c) ? ' ' : c).Where(c => char.IsLetterOrDigit(c) || c is ' ' or '_' or '.' or '-')]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (name.Length > MaxName) name = ChatRules.Fit(name, MaxName).TrimEnd();
        return name.Any(char.IsLetterOrDigit) ? source + " " + name : source;
    }

    /// <summary>
    /// Where a push to write came from, in words for a person, for JulOS's card (<c>reason</c>) and the cards of this app: that the chat read text from outside, from which apps (by the names they are shown by, each once, never a tool and never a
    /// content), and which others it read besides. Null when the chat read nothing.
    /// </summary>
    public static string? Reason(TextSet set, ChatReading reading)
    {
        string Text(string key) => Encoding.UTF8.GetString(set.Get(key));
        static (string Source, string App, string? Name) Parts(string entry)
        {
            var blank = entry.IndexOf(' ', StringComparison.Ordinal);
            var source = blank < 0 ? entry : entry[..blank];
            return (source, source.Split('/')[0], blank < 0 ? null : entry[(blank + 1)..]);
        }
        var all = reading.Foreign.Concat(reading.Read).Select(Parts).ToList();
        // the name of an app: the one any of its entries carries; the daily note has its own word; else the id with a capital letter
        string Name((string Source, string App, string? Name) of) =>
            of.Source == ChatRules.DailyNoteSource ? Text("reason.app.note")
            : all.FirstOrDefault(e => e.App == of.App && e.Name is not null).Name ?? (of.App.Length == 0 ? of.App : char.ToUpperInvariant(of.App[0]) + of.App[1..]);
        List<string> Names(IEnumerable<string> entries) => [.. entries.Select(Parts).Where(e => e.Source != Earlier).Select(Name).Distinct(StringComparer.OrdinalIgnoreCase)];
        string Line(string key, IEnumerable<string> names) => Text(key).Replace("{sources}", string.Join(", ", names), StringComparison.Ordinal);

        var foreign = Names(reading.Foreign);
        var also = Names(reading.Read).Except(foreign, StringComparer.OrdinalIgnoreCase).ToList();
        var line = reading.Marked ? (foreign.Count > 0 ? Line("reason.outside", foreign) : Text("reason.earlier")) + (also.Count > 0 ? " " + Line("reason.also", also) : "")
            : also.Count > 0 ? Line("reason.read", also) : null;
        return line is null || line.Length <= MaxReason ? line : ChatRules.Fit(line, MaxReason - 1) + "…";
    }

    /// <summary><see cref="Reason"/> in the language of the person the request is for (their setting, else the default of the family).</summary>
    public async Task<string?> ReasonAsync(Guid userId, ChatReading reading, CancellationToken ct) =>
        Reason(texts.For(await data.Read.ScalarAsync<string>("select value #>> '{}' from person_settings where user_id = $1 and key = 'lang'", ct, userId)), reading);

    /// <summary>How long the marks of calls without a session count (they cannot be told apart by chat).</summary>
    public static readonly TimeSpan ClientLife = TimeSpan.FromHours(24);

    /// <summary>How long the marks of a chat that was closed with <c>DELETE</c> count at its agent: long enough for a program that reconnects (its new chat takes them along), short enough that a chat really closed does not mark every later chat of the agent.</summary>
    public static readonly TimeSpan AfterClose = TimeSpan.FromMinutes(5);

    private readonly Lock _gate = new();
    private readonly List<Flight> _flights = [];

    /// <summary>
    /// A call of this chat begins (registered at once, before anything is awaited). It says with <see cref="Flight.Reads"/> what text of strangers it is about to read, and a write that runs beside it waits for that word
    /// (<see cref="Flight.BesideAsync"/>): so a read and a write of one batch never race past each other. Kept in memory only; the mark itself is written before the answer is handed out, and only then is the call gone.
    /// </summary>
    public Flight Enter(MarkScope scope)
    {
        var flight = new Flight(this, scope.Conversation ?? scope.ClientId);
        lock (_gate) _flights.Add(flight);
        return flight;
    }

    public sealed class Flight(ChatMarks owner, Guid chat) : IDisposable
    {
        private readonly TaskCompletionSource<string?> _reads = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Guid Chat => chat;

        /// <summary>What this call reads of strangers ("app/tool"), or null. Said once, before the call waits for others.</summary>
        public void Reads(string? foreignSource) => _reads.TrySetResult(foreignSource);

        /// <summary>The text of strangers the calls beside this one are reading now.</summary>
        public async Task<IReadOnlyList<string>> BesideAsync(CancellationToken ct)
        {
            Flight[] others;
            lock (owner._gate) others = [.. owner._flights.Where(f => f != this && f.Chat == chat)];
            return [.. (await Task.WhenAll(others.Select(f => f._reads.Task)).WaitAsync(ct)).OfType<string>().Distinct()];
        }

        public void Dispose()
        {
            _reads.TrySetResult(null);
            lock (owner._gate) owner._flights.Remove(this);
        }
    }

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
        var now = time.GetUtcNow();
        if (scope.Session is { } session)
        {
            var dead = await data.Write.QueryAsync($"update mcp_chats set {Set()}, read_at = $5, foreign_at = case when $3 then $5 else foreign_at end where client_id = $1 and chat = $4 returning ended_at is not null, created_at <= $6",
                r => (Ended: r.GetBoolean(0), RanOut: r.GetBoolean(1)), ct, scope.ClientId, source, foreign, session, now, now - McpChatStore.Lifetime);
            // the chat was closed or ran out while this was read: its row is never asked again, so the agent is marked as well
            if (dead is [var row]) { if (row.Ended || row.RanOut) await AddToClientAsync(scope.ClientId, source, foreign, row.RanOut ? now : now - ClientLife + AfterClose, ct); return; }
        }
        await AddToClientAsync(scope.ClientId, source, foreign, now, ct);
    }

    /// <summary>A mark on the agent itself, counting <see cref="ClientLife"/> from <paramref name="at"/>. A mark that counts longer is never shortened.</summary>
    private async Task AddToClientAsync(Guid clientId, string source, bool foreign, DateTimeOffset at, CancellationToken ct)
    {
        var read = "(case when read_at > $5 then read_sources else '{}' end)";          // a list that ran out begins again
        var strange = "(case when foreign_at > $5 then foreign_sources else '{}' end)";
        await data.Write.ExecAsync(
            $"update mcp_clients set read_sources = {Append(read, "$2::text")}, read_at = greatest(read_at, $4), foreign_sources = case when $3 then {Append(strange, "$2::text")} else foreign_sources end, foreign_at = case when $3 then greatest(foreign_at, $4) else foreign_at end where id = $1",
            ct, clientId, source, foreign, at, time.GetUtcNow() - ClientLife);
    }

    /// <summary>Whether the person allowed an update in this chat of an agent before (<see cref="UpdateTools"/>). Without a session: never.</summary>
    public async Task<bool> UpdateAllowedAsync(MarkScope scope, CancellationToken ct) =>
        scope.Session is { } session && await data.Write.ScalarAsync<long>("select count(*) from mcp_chats where client_id = $1 and chat = $2 and updates_allowed_at is not null", ct, scope.ClientId, session) > 0;

    /// <summary>The person allowed an update in this chat and it was carried out: the next ones follow the access the person gave the agent.</summary>
    public async Task AllowUpdatesAsync(MarkScope scope)
    {
        if (scope.Session is not { } session) return;
        try { await data.Write.ExecAsync("update mcp_chats set updates_allowed_at = $3 where client_id = $1 and chat = $2 and updates_allowed_at is null", CancellationToken.None, scope.ClientId, session, time.GetUtcNow()); }
        catch (Npgsql.NpgsqlException) { }          // it asks once more
    }

    private sealed record Kept(string[] Foreign, string[] Read, DateTimeOffset? ForeignAt, DateTimeOffset? ReadAt);

    private static Kept Row(Npgsql.NpgsqlDataReader r, bool times) =>
        new(r.GetFieldValue<string[]>(0), r.GetFieldValue<string[]>(1), times && !r.IsDBNull(2) ? r.GetFieldValue<DateTimeOffset>(2) : null, times && !r.IsDBNull(3) ? r.GetFieldValue<DateTimeOffset>(3) : null);

    /// <summary>
    /// A new chat of an agent (<c>initialize</c>) begins with what still counts for its agent, so it stays for the whole life of the chat, and, when the request named the chat before (<paramref name="from"/>, valid or run out, of THIS client),
    /// with what that chat read. The times stay those of the reading: nothing is made to count longer for calls without a session.
    /// </summary>
    public async Task InheritAsync(Guid clientId, string chat, string? from, CancellationToken ct)
    {
        var since = time.GetUtcNow() - ClientLife;
        var rows = await data.Write.QueryAsync(
            "select case when foreign_at > $2 then foreign_sources else '{}' end, case when read_at > $2 then read_sources else '{}' end, foreign_at, read_at from mcp_clients where id = $1 " +
            "union all select foreign_sources, read_sources, foreign_at, read_at from mcp_chats where client_id = $1 and chat = $3", r => Row(r, true), ct, clientId, since, from ?? "");
        foreach (var row in rows)
            foreach (var (source, foreign) in row.Foreign.Select(s => (s, true)).Concat(row.Read.Except(row.Foreign).Select(s => (s, false))))
                await data.Write.ExecAsync($"update mcp_chats set {Set()}, read_at = greatest(read_at, $5), foreign_at = case when $3 then greatest(foreign_at, $6) else foreign_at end where client_id = $1 and chat = $4",
                    ct, clientId, source, foreign, chat, row.ReadAt ?? since, row.ForeignAt ?? row.ReadAt ?? since);
    }

    private async Task<IReadOnlyList<Kept>> MarkedAsync(Guid clientId, string chat, CancellationToken ct) =>
        await data.Write.QueryAsync("select foreign_sources, read_sources from mcp_chats where client_id = $1 and chat = $2 and cardinality(foreign_sources) > 0", r => Row(r, false), ct, clientId, chat);

    private async Task ToClientAsync(Guid clientId, IReadOnlyList<Kept> rows, DateTimeOffset at, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            foreach (var source in row.Foreign) await AddToClientAsync(clientId, source, true, at, ct);
            foreach (var source in row.Read.Except(row.Foreign)) await AddToClientAsync(clientId, source, false, at, ct);
        }
    }

    /// <summary>
    /// The door answers a call with "this session does not exist (any more)": the program then begins a new chat while its model keeps the old conversation. So the marks of that chat of THIS client, when it was marked, are put on the client
    /// itself, where they count for all its chats for 24 hours. A chat that was not marked, or another client's, changes nothing.
    /// </summary>
    public async Task CarryAsync(Guid clientId, string chat, CancellationToken ct) => await ToClientAsync(clientId, await MarkedAsync(clientId, chat, ct), time.GetUtcNow(), ct);

    /// <summary>A chat was closed with <c>DELETE</c>: when it was marked, its marks go on to the client, for <see cref="AfterClose"/> only.</summary>
    public async Task EndedAsync(Guid clientId, string chat, CancellationToken ct) => await ToClientAsync(clientId, await MarkedAsync(clientId, chat, ct), time.GetUtcNow() - ClientLife + AfterClose, ct);

    /// <summary>
    /// What this chat has read. An agent's chat also counts what its client read without a session; a call without a session counts everything its client read in the last 24 hours (it could belong to any of its chats: in doubt
    /// the person is asked).
    /// </summary>
    public async Task<ChatReading> ReadingAsync(MarkScope scope, CancellationToken ct)
    {
        static (string[] Foreign, string[] Read) Pair(Npgsql.NpgsqlDataReader r) => (r.GetFieldValue<string[]>(0), r.GetFieldValue<string[]>(1));
        IReadOnlyList<(string[] Foreign, string[] Read)> rows;
        if (scope.Conversation is { } conversation)
            rows = await data.Write.QueryAsync("select foreign_sources, read_sources from chat_conversations where id = $1", r => Pair(r), ct, conversation);
        else
        {
            var since = time.GetUtcNow() - ClientLife;
            const string client = "select case when foreign_at > $2 then foreign_sources else '{}' end, case when read_at > $2 then read_sources else '{}' end from mcp_clients where id = $1";
            rows = scope.Session is { } session
                ? await data.Write.QueryAsync($"select foreign_sources, read_sources from mcp_chats where client_id = $1 and chat = $3 union all {client}", r => Pair(r), ct, scope.ClientId, since, session)
                : await data.Write.QueryAsync($"select case when foreign_at > $2 then foreign_sources else '{{}}' end, case when read_at > $2 then read_sources else '{{}}' end from mcp_chats where client_id = $1 and read_at > $2 union all {client}", r => Pair(r), ct, scope.ClientId, since);
        }
        return new ChatReading([.. rows.SelectMany(r => r.Foreign).Distinct()], [.. rows.SelectMany(r => r.Read).Distinct()]);
    }
}
