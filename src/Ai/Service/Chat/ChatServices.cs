using System.Text.Json.Nodes;
using Ai.Integrations;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;

namespace Ai;

// The services of the chat (docs/CHAT.md). Permission ai.chat, and EVERY statement names the owner (DATA-03): the chat of another person is the same answer as a chat that is not there (404).

/// <summary>The place in the list after which a page goes on: the time of the last answer and the id of the last chat shown (two chats can share a time).</summary>
public sealed record ChatCursor(DateTimeOffset At, Guid Id);
public sealed record ChatListRequest(ChatCursor? After = null);
public sealed record ChatListView(IReadOnlyList<ChatConversation> Chats, ChatCursor? Next);
public sealed record ChatView(ChatConversation Chat, IReadOnlyList<ChatMessage> Messages, bool Truncated, IReadOnlyList<SuggestionRow> Suggestions);
/// <summary>The messages after one message of a chat and the suggestion cards of the chat (the thread writes the card where its step stands).</summary>
public sealed record ChatAfterView(IReadOnlyList<ChatMessage> Messages, IReadOnlyList<SuggestionRow> Suggestions);
public sealed record ChatAfter(Guid Id, Guid After);
public sealed record ChatRename(Guid Id, string Title);

/// <summary>The chats of the person, newest first, a page of <see cref="ChatRules.ListSize"/> by the time of the last answer.</summary>
[Tool(Main = true)]
public sealed class ReadChats : Service<ChatListRequest, ChatListView>
{
    // the titles are first messages, which may quote anything
    public override ServiceInfo Info => new(Op.Read, "ai.chat") { ForeignText = true };

    protected override async ValueTask<Result<ChatListView>> Run(Call<ChatListRequest> c)
    {
        var rows = await c.Sql.QueryAsync($"select {ChatStore.ConversationColumns} from chat_conversations where user_id = $1 and deleted_at is null and ($2::timestamptz is null or (updated_at, id) < ($2::timestamptz, $3::uuid)) order by updated_at desc, id desc limit {ChatRules.ListSize + 1}",
            r => ChatStore.ReadConversation(r), c.Ct, c.UserId, c.In.After?.At, c.In.After?.Id);
        var shown = rows.Take(ChatRules.ListSize).ToList();
        return new ChatListView(shown, rows.Count > ChatRules.ListSize ? new ChatCursor(shown[^1].UpdatedAt, shown[^1].Id) : null);
    }
}

/// <summary>One chat of the person with its newest messages (in order). Not theirs or not there: 404.</summary>
[Tool]
public sealed class ReadChat : Service<Guid, ChatView>
{
    // the messages hold what apps answered and what a model made of it
    public override ServiceInfo Info => new(Op.Read, "ai.chat") { ForeignText = true };
    public const int Shown = 200;

    protected override async ValueTask<Result<ChatView>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var chat = batch.Add($"select {ChatStore.ConversationColumns} from chat_conversations where id = $1 and user_id = $2 and deleted_at is null", r => ChatStore.ReadConversation(r), c.In, c.UserId);
        var messages = batch.Add($"select {ChatStore.MessageColumns} from (select {ChatStore.MessageColumns}, seq from chat_messages where conversation_id = $1 and exists (select 1 from chat_conversations where id = $1 and user_id = $2 and deleted_at is null) order by seq desc limit {Shown + 1}) t order by seq",
            r => ChatStore.ReadMessage(r), c.In, c.UserId);
        var cards = batch.Add(SuggestionSql.ForChat, r => SuggestionStore.Read(r), c.In, c.UserId);
        await batch.RunAsync(c.Ct);
        if (chat.Items.Count != 1) return Error.NotFound();
        var all = messages.Items;
        return new ChatView(chat.Items[0], all.Count > Shown ? [.. all.Skip(1)] : all, all.Count > Shown, cards.Items);
    }
}

/// <summary>The title of one of the person's chats (empty while it has none): for the head of the page after the first turn named the chat.</summary>
[NoTool("it shows the private chats of a person")]
public sealed class ReadChatTitle : Service<Guid, string>
{
    public override ServiceInfo Info => new(Op.Read, "ai.chat");

    protected override async ValueTask<Result<string>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var rows = batch.Add("select title from chat_conversations where id = $1 and user_id = $2 and deleted_at is null", r => r.GetString(0), c.In, c.UserId);
        await batch.RunAsync(c.Ct);
        return rows.Items.Count == 1 ? rows.Items[0] : Error.NotFound();
    }
}

/// <summary>The messages that came after one message of a chat (the turn that message started): what the page swaps in when the answer is done.</summary>
[NoTool("it shows the private chats of a person")]
public sealed class ReadChatAfter : Service<ChatAfter, ChatAfterView>
{
    public override ServiceInfo Info => new(Op.Read, "ai.chat");

    protected override async ValueTask<Result<ChatAfterView>> Run(Call<ChatAfter> c)
    {
        var batch = c.Sql.Batch();
        var chat = batch.Add("select id from chat_conversations where id = $1 and user_id = $2 and deleted_at is null", r => r.GetGuid(0), c.In.Id, c.UserId);
        var rows = batch.Add($"select {ChatStore.MessageColumns} from chat_messages where conversation_id = $1 and exists (select 1 from chat_conversations where id = $1 and user_id = $2 and deleted_at is null) and seq > (select seq from chat_messages where id = $3 and conversation_id = $1) order by seq limit {ChatRules.MaxTurnRows}",
            r => ChatStore.ReadMessage(r), c.In.Id, c.UserId, c.In.After);
        var cards = batch.Add(SuggestionSql.ForChat, r => SuggestionStore.Read(r), c.In.Id, c.UserId);
        await batch.RunAsync(c.Ct);
        if (chat.Items.Count != 1) return Error.NotFound();
        return new ChatAfterView(rows.Items, cards.Items);
    }
}

/// <summary>
/// A new chat. The newest empty chat of the person is reused (it may be open in another tab or on the phone, so "New chat" pressed twice gives the same one); empty chats older than ten minutes that are not it are removed, so the list does not collect them.
/// </summary>
[Tool]
public sealed class CreateChat : Service<None, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat") { Undo = typeof(DeleteChat), GoesOut = false };

    protected override async ValueTask<Result<Guid>> Run(Call<None> c)
    {
        var empty = await c.Tx.QueryAsync("select c.id from chat_conversations c where c.user_id = $1 and c.deleted_at is null and not exists (select 1 from chat_messages m where m.conversation_id = c.id) order by c.created_at desc limit 1", r => r.GetGuid(0), c.Ct, c.UserId);
        var keep = empty.Count == 1 ? empty[0] : Ids.New();
        await c.Tx.ExecAsync("delete from chat_conversations c where c.user_id = $1 and c.id <> $2 and c.created_at < now() - interval '10 minutes' and not exists (select 1 from chat_messages m where m.conversation_id = c.id)", c.Ct, c.UserId, keep);
        if (empty.Count == 1) { await c.Tx.ExecAsync("update chat_conversations set updated_at = now() where id = $1 and user_id = $2 and deleted_at is null", c.Ct, keep, c.UserId); return keep; }
        await c.Tx.ExecAsync("insert into chat_conversations (id, user_id) values ($1, $2)", c.Ct, keep, c.UserId);
        return keep;
    }
}

[Tool]
public sealed class RenameChat : Service<ChatRename, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat") { GoesOut = false };

    protected override Error? Validate(ChatRename input)
    {
        var v = new Validator();
        var title = input.Title?.Trim() ?? "";
        if (title.Length is 0 or > ChatRules.MaxTitle || title.Any(char.IsControl)) v.Fail("title", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<ChatRename> c) =>
        await c.Tx.ExecAsync("update chat_conversations set title = $3 where id = $1 and user_id = $2 and deleted_at is null", c.Ct, c.In.Id, c.UserId, c.In.Title.Trim()) == 1 ? new None() : Error.NotFound();
}

/// <summary>Moves a chat of the person into the bin (decision 484): it is gone from the list and cannot be opened, and <see cref="RestoreChat"/> brings it back within 30 days; the housekeeping removes it for good after that (<c>AddBinPurge("chat_conversations")</c>).</summary>
[Tool]
public sealed class DeleteChat(TimeProvider clock) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat") { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await Bin.DeleteAsync(c.Tx, ChatRules.BinTable, c.In, c.UserId, clock.GetUtcNow(), c.Ct) ? new None() : Error.NotFound();
}

/// <summary>The Undo of the toast after a chat was deleted: only the person's own chat, and only within 30 days; anything else is 404.</summary>
[Tool]
public sealed class RestoreChat(TimeProvider clock) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat") { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await Bin.RestoreAsync(c.Tx, ChatRules.BinTable, c.In, c.UserId, clock.GetUtcNow(), c.Ct) ? new None() : Error.NotFound();
}

/// <summary>The models the person can pick (the providers that are on). The call to the providers is an Execute service (kept for a minute).</summary>
[Tool]
public sealed class ReadChatModels(ModelCatalog catalog, ModelMarkStore marks) : Service<None, ModelList>
{
    // asks the providers the owner set up for their lists; nothing of the caller goes with it, and the names in the answer are the providers' own
    public override ServiceInfo Info => new(Op.Execute, "ai.chat") { GoesOut = false, ForeignText = true };

    protected override async ValueTask<Result<ModelList>> Run(Call<None> c)
    {
        var list = await catalog.ListAsync(null, c.Ct);
        var (favorites, recent) = await marks.ReadAsync(c.UserId, c.Ct);
        return list with { Favorites = favorites, Recent = recent };
    }
}

/// <summary>What the person sends for one turn. The id is the chat (the address); model and effort are the choice of the composer (null: the chat's own).</summary>
public sealed record ChatTurnBody(Guid Id, string Text, string? Model = null, string? Effort = null);

/// <summary>The end of a whole turn (the form post): the code of the failure, or null.</summary>
public sealed record ChatTurnEnd(string? Failed);

/// <summary>
/// <c>POST /api/chat/{id}/turn</c>: one turn of the chat as a stream of events: <c>start</c> (model, the id of the question), <c>notice</c> (the tools are not in use), <c>text</c> (a piece of the answer), <c>tool</c> (name, state; also while a
/// write waits), <c>approval</c> (the id of the request that waits for the person's yes), <c>done</c> (the tokens) or <c>error</c> (a fixed code). Everything that can be refused is refused with a status before the first byte (404 for a chat that is not
/// the person's, 400, 409 while another turn of the chat runs, 429 for a budget, 503). Session and permission <c>ai.chat</c>; the page without script posts the form instead (<see cref="RunChatTurn"/>).
/// </summary>
[NoTool("it talks to a model on behalf of a person")]
[ServiceEndpoint("POST", "/api/chat/{id}/turn", Stream = true, MaxOpen = 3, MaxSeconds = 1800, MaxBody = 256 * 1024)]
public sealed class StreamChatTurn(ChatEngine engine) : Service<ChatTurnBody, EventStream<SseEvent>>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.chat");

    protected override async ValueTask<Result<EventStream<SseEvent>>> Run(Call<ChatTurnBody> c)
    {
        var prepared = await engine.PrepareAsync(new ChatTurnInput(c.UserId, c.Caller.Name, c.In.Id, c.In.Text, c.In.Model, c.In.Effort), c.Ct);
        if (!prepared.Ok) return prepared.Error!;
        return new EventStream<SseEvent>(Events(engine.Run(prepared.Value, c.Ct), c.Ct)) { SendDone = false };
    }

    private static async IAsyncEnumerable<SseEvent> Events(IAsyncEnumerable<ChatEvent> events, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var e in events.WithCancellation(ct))
        {
            switch (e)
            {
                case ChatFailed f: throw new EventStreamException(new Error(ErrorKind.Failed, f.Code, f.Message));
                default: yield return Sse(e); break;
            }
        }
    }

    internal static SseEvent Sse(ChatEvent e) => e switch
    {
        ChatStarted s => new("start", new JsonObject { ["model"] = s.Model, ["messageId"] = s.UserMessageId.ToString() }.ToJsonString()),
        ChatNotice n => new("notice", new JsonObject { ["code"] = n.Code }.ToJsonString()),
        ChatText t => new("text", new JsonObject { ["text"] = t.Text }.ToJsonString()),
        ChatToolStep t => new("tool", new JsonObject { ["name"] = t.Name, ["state"] = t.State }.ToJsonString()),
        ChatApproval a => new("approval", new JsonObject { ["id"] = a.RequestId.ToString(), ["tool"] = a.Tool }.ToJsonString()),
        ChatDone d => new("done", new JsonObject { ["inputTokens"] = d.InputTokens, ["outputTokens"] = d.OutputTokens }.ToJsonString()),
        _ => throw new InvalidOperationException("An event that is not written as an event."),
    };
}

/// <summary>The whole turn in one request, for the page without script (PAGE-01): the form post of /chat/{id} runs it and redirects back. The same engine, the same checks; the failure of the answer itself comes back as a code.</summary>
[NoTool("it talks to a model on behalf of a person")]
public sealed class RunChatTurn(ChatEngine engine) : Service<ChatTurnBody, ChatTurnEnd>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.chat");

    protected override async ValueTask<Result<ChatTurnEnd>> Run(Call<ChatTurnBody> c)
    {
        var prepared = await engine.PrepareAsync(new ChatTurnInput(c.UserId, c.Caller.Name, c.In.Id, c.In.Text, c.In.Model, c.In.Effort), c.Ct);
        if (!prepared.Ok) return prepared.Error!;
        string? failed = null;
        await foreach (var e in engine.Run(prepared.Value, c.Ct).WithCancellation(c.Ct))
            if (e is ChatFailed f) failed = f.Code;
        return new ChatTurnEnd(failed);
    }
}
