using System.Text.Json.Serialization;
using Base.Core;
using Base.Data;
using Npgsql;

namespace Ai;

public sealed record ChatConversation(Guid Id, Guid UserId, string Title, string Model, string? Effort, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>One message of a chat. <see cref="Role"/> is user, assistant or tool; a tool row has the tool's name, its state, the id of the call and the arguments, and its text is the result (capped).</summary>
public sealed record ChatMessage(Guid Id, Guid ConversationId, string Role, string Text, string? ToolName, string? ToolState, string? ToolCallId, string? ToolInput, [property: JsonPropertyName("inputTokenCount")] int? InputTokens, [property: JsonPropertyName("outputTokenCount")] int? OutputTokens, DateTimeOffset At, string? OutsideSource = null, string[]? Read = null, string[]? Foreign = null)
{
    /// <summary>What the chat had read when a card of this step was made (a memory proposal): where the push came from.</summary>
    [JsonIgnore]
    public ChatReading Origin => new(Foreign ?? [], Read ?? []);
}

/// <summary>
/// The chats of the people (tables chat_conversations and chat_messages) for the engine, which is an Execute service and so runs its statements on connections of its own (like <see cref="AiUsageStore"/>). EVERY statement
/// names the owner (DATA-03): a person never reads, writes or deletes the chat of another; the answer for a chat that is not theirs is the answer for one that does not exist.
/// </summary>
public sealed class ChatStore(DataSources data, TimeProvider time)
{
    public const string ConversationColumns = "id, user_id, title, model, effort, created_at, updated_at";
    public const string MessageColumns = "id, conversation_id, role, text, tool_name, tool_state, tool_call_id, tool_input, input_tokens, output_tokens, at, outside_source, read_sources, foreign_sources";

    public static ChatConversation ReadConversation(NpgsqlDataReader r, int o = 0) =>
        new(r.GetGuid(o), r.GetGuid(o + 1), r.GetString(o + 2), r.GetString(o + 3), r.IsDBNull(o + 4) ? null : r.GetString(o + 4), r.GetFieldValue<DateTimeOffset>(o + 5), r.GetFieldValue<DateTimeOffset>(o + 6));

    public static ChatMessage ReadMessage(NpgsqlDataReader r, int o = 0) =>
        new(r.GetGuid(o), r.GetGuid(o + 1), r.GetString(o + 2), r.GetString(o + 3), r.IsDBNull(o + 4) ? null : r.GetString(o + 4), r.IsDBNull(o + 5) ? null : r.GetString(o + 5), r.IsDBNull(o + 6) ? null : r.GetString(o + 6),
            r.IsDBNull(o + 7) ? null : r.GetString(o + 7), r.IsDBNull(o + 8) ? null : r.GetInt32(o + 8), r.IsDBNull(o + 9) ? null : r.GetInt32(o + 9), r.GetFieldValue<DateTimeOffset>(o + 10), r.IsDBNull(o + 11) ? null : r.GetString(o + 11), r.GetFieldValue<string[]>(o + 12), r.GetFieldValue<string[]>(o + 13));

    /// <summary>The chat of this person, or null (not there, or somebody else's).</summary>
    public async Task<ChatConversation?> FindAsync(Guid userId, Guid id, CancellationToken ct) =>
        (await data.Read.QueryAsync($"select {ConversationColumns} from chat_conversations where id = $1 and user_id = $2 and deleted_at is null", r => ReadConversation(r), ct, id, userId)).FirstOrDefault();

    /// <summary>The messages of a chat of this person in order, the newest <paramref name="limit"/> of them (oldest first).</summary>
    public async Task<IReadOnlyList<ChatMessage>> MessagesAsync(Guid userId, Guid conversation, int limit, CancellationToken ct) =>
        await data.Read.QueryAsync($"select {MessageColumns} from (select m.*, m.seq as s from chat_messages m join chat_conversations c on c.id = m.conversation_id where c.id = $1 and c.user_id = $2 and c.deleted_at is null order by m.seq desc limit $3) t order by s",
            r => ReadMessage(r), ct, conversation, userId, limit);

    /// <summary>Adds a message to a chat of this person and moves the chat to the top of the list; the id, or null when the chat is not theirs.</summary>
    public async Task<Guid?> AddAsync(Guid userId, Guid conversation, string role, string text, CancellationToken ct, string? toolName = null, string? toolState = null, string? toolCallId = null, string? toolInput = null, int? inputTokens = null, int? outputTokens = null, ChatReading? origin = null)
    {
        var id = Ids.New();
        // what a tool or a model sent is made to fit the columns before the insert: a step that ran is never lost to a failed write
        text = ChatRules.Clean(text);
        toolName = toolName is null ? null : ChatRules.Fit(toolName, 100);
        toolState = toolState is null ? null : ChatRules.Fit(toolState, 30);
        toolCallId = toolCallId is null ? null : ChatRules.Fit(toolCallId, 100);
        toolInput = toolInput is null ? null : ChatRules.Clean(toolInput);
        var rows = await data.Write.ExecAsync(
            "insert into chat_messages (id, conversation_id, role, text, tool_name, tool_state, tool_call_id, tool_input, input_tokens, output_tokens, at, read_sources, foreign_sources) " +
            "select $3, c.id, $4::text, $5::text, $6::text, $7::text, $8::text, $9::text, $10::int, $11::int, $12, $13::text[], $14::text[] from chat_conversations c where c.id = $2 and c.user_id = $1 and c.deleted_at is null",
            ct, userId, conversation, id, role, text, toolName, toolState, toolCallId, toolInput, inputTokens, outputTokens, time.GetUtcNow(), origin?.Read.ToArray() ?? [], origin?.Foreign.ToArray() ?? []);
        if (rows != 1) return null;
        await data.Write.ExecAsync("update chat_conversations set updated_at = $3 where id = $2 and user_id = $1 and deleted_at is null", ct, userId, conversation, time.GetUtcNow());
        return id;
    }

    /// <summary>The model and effort the person chose for this chat, and, while the chat has no title, the title from the first message.</summary>
    public async Task<bool> SetChoiceAsync(Guid userId, Guid conversation, string model, string? effort, string titleFromFirstMessage, CancellationToken ct) =>
        await data.Write.ExecAsync("update chat_conversations set model = $3::text, effort = $4::text, title = case when title = '' then $5::text else title end where id = $2 and user_id = $1 and deleted_at is null", ct, userId, conversation, model, effort, titleFromFirstMessage) == 1;
}
