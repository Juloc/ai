using Base.Core;
using Base.Data;
using Npgsql;

namespace Ai;

/// <summary>
/// The suggestion cards of the people (table <c>suggestions</c>) for the engine, the note maker, the press and the worker (Execute side: its own connections, like <see cref="ChatStore"/>). EVERY statement names the person (DATA-03): a card of one person is never
/// read, pressed, declined or changed for another, and no service takes a person's id from a request. The one read that is not about a single person is <see cref="WaitingAsync"/> (the worker's job: it carries the id of the person with each card it returns).
/// Every change of state is ONE conditional update, so two presses, a press and a worker, or two workers can never run the same card twice.
/// </summary>
public sealed class SuggestionStore(DataSources data, TimeProvider time)
{
    public const string Columns = "id, user_id, source_kind, source_id, source_message, app, app_name, tool, title, arguments::text, preview, state, proposal, told_gone, result_code, created_at, updated_at, read_sources, foreign_sources";

    public static SuggestionRow Read(NpgsqlDataReader r, int o = 0) =>
        new(r.GetGuid(o), r.GetGuid(o + 1), r.GetString(o + 2), r.GetGuid(o + 3), r.IsDBNull(o + 4) ? null : r.GetGuid(o + 4), r.GetString(o + 5), r.GetString(o + 6), r.GetString(o + 7), r.GetString(o + 8), r.GetString(o + 9), r.GetString(o + 10),
            r.GetString(o + 11), r.IsDBNull(o + 12) ? null : r.GetGuid(o + 12), r.GetBoolean(o + 13), r.IsDBNull(o + 14) ? null : r.GetString(o + 14), r.GetFieldValue<DateTimeOffset>(o + 15), r.GetFieldValue<DateTimeOffset>(o + 16), r.GetFieldValue<string[]>(o + 17), r.GetFieldValue<string[]>(o + 18));

    /// <summary>Keeps a card in the state proposed; returns its id. <paramref name="sourceMessage"/> is the tool step of the chat that holds it (null for a note).</summary>
    public async Task<Guid> AddAsync(Guid userId, string sourceKind, Guid sourceId, Guid? sourceMessage, SuggestionDraft draft, ChatReading origin, CancellationToken ct)
    {
        var id = Ids.New();
        await data.Write.ExecAsync("insert into suggestions (id, user_id, source_kind, source_id, source_message, app, app_name, tool, title, arguments, preview, created_at, updated_at, read_sources, foreign_sources) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10::jsonb, $11, $12, $12, $13, $14)", ct,
            id, userId, sourceKind, sourceId, sourceMessage, draft.App.Origin, ChatRules.Fit(draft.App.Name, 100), draft.Tool, draft.Title, draft.ArgumentsJson, draft.Preview, time.GetUtcNow(), origin.Read.ToArray(), origin.Foreign.ToArray());
        return id;
    }

    /// <summary>The card of this person, or null (not there, or somebody else's: the same answer).</summary>
    public async Task<SuggestionRow?> FindAsync(Guid userId, Guid id, CancellationToken ct) =>
        (await data.Write.QueryAsync($"select {Columns} from suggestions where id = $1 and user_id = $2", r => Read(r), ct, id, userId)).FirstOrDefault();

    /// <summary>The press: proposed to running in ONE conditional update. The card, or null when it is not this person's, or was pressed, declined or answered before (then nothing is run).</summary>
    public async Task<SuggestionRow?> TakeAsync(Guid userId, Guid id, CancellationToken ct) =>
        (await data.Write.QueryAsync($"update suggestions set state = 'running', updated_at = $3 where id = $1 and user_id = $2 and state = 'proposed' returning {Columns}", r => Read(r), ct, id, userId, time.GetUtcNow())).FirstOrDefault();

    /// <summary>"Nein": proposed to declined. False when it is not this person's or was answered before.</summary>
    public async Task<bool> DeclineAsync(Guid userId, Guid id, CancellationToken ct) =>
        await data.Write.ExecAsync("update suggestions set state = 'declined', updated_at = $3 where id = $1 and user_id = $2 and state = 'proposed'", ct, id, userId, time.GetUtcNow()) == 1;

    /// <summary>The end of a press or of a run: from <paramref name="from"/> to <paramref name="to"/> with a short code (and the id JulOS gave a request that waits). False when the card is not in <paramref name="from"/> any more.</summary>
    public async Task<bool> MoveAsync(Guid userId, Guid id, string from, string to, string? code, Guid? proposal, CancellationToken ct) =>
        await data.Write.ExecAsync("update suggestions set state = $4, result_code = $5::text, proposal = coalesce($6::uuid, proposal), updated_at = $7 where id = $1 and user_id = $2 and state = $3", ct, id, userId, from, to, code, proposal, time.GetUtcNow()) == 1;

    // ---- cards that JulOS holds for the person's own approval (the worker) ----

    /// <summary>The cards that wait for the person at JulOS, oldest first, across people (the worker's job). Each row names its person.</summary>
    public async Task<IReadOnlyList<SuggestionRow>> WaitingAsync(int limit, CancellationToken ct) =>
        await data.Write.QueryAsync($"select {Columns} from suggestions where state = 'waiting' and proposal is not null order by updated_at limit $1", r => Read(r), ct, limit);

    /// <summary>The worker takes an approved card: waiting to running in ONE conditional update, so only one taker ever gets true.</summary>
    public async Task<bool> TakeWaitingAsync(Guid userId, Guid id, CancellationToken ct) =>
        await data.Write.ExecAsync("update suggestions set state = 'running', updated_at = $3 where id = $1 and user_id = $2 and state = 'waiting'", ct, id, userId, time.GetUtcNow()) == 1;

    public async Task ToldGoneAsync(Guid userId, Guid id, CancellationToken ct) =>
        await data.Write.ExecAsync("update suggestions set told_gone = true where id = $1 and user_id = $2 and state = 'waiting'", ct, id, userId);

    /// <summary>Cards a press or the worker took before <paramref name="before"/> and never finished (the process stopped in the middle) are given up: failed with the code "unclear", never run again. ONE update; returns the requests at JulOS they had.</summary>
    public async Task<IReadOnlyList<Guid>> GiveUpRunningAsync(DateTimeOffset before, CancellationToken ct) =>
        [.. (await data.Write.QueryAsync("update suggestions set state = 'failed', result_code = 'unclear', updated_at = $2 where state = 'running' and updated_at < $1 returning proposal", r => r.IsDBNull(0) ? (Guid?)null : r.GetGuid(0), ct, before, time.GetUtcNow())).OfType<Guid>()];

    /// <summary>Removes the cards older than <see cref="SuggestionRules.KeepDays"/> days (the housekeeping of the worker).</summary>
    public async Task<int> PurgeAsync(CancellationToken ct) =>
        await data.Write.ExecAsync("delete from suggestions where created_at < $1", ct, time.GetUtcNow().AddDays(-SuggestionRules.KeepDays));
}

/// <summary>The reads of the cards for the pages (a page reads through a service, which runs these on its own connection). Both name the person.</summary>
public static class SuggestionSql
{
    /// <summary>The cards of one chat ($1 the chat, $2 the person), declined ones left out, in the order they were made.</summary>
    public static readonly string ForChat = $"select {SuggestionStore.Columns} from suggestions where source_kind = 'chat' and source_id = $1 and user_id = $2 and state <> 'declined' order by created_at, id limit 100";

    /// <summary>The cards under the newest note of the person for a day ($1 the person, $2 the day), declined ones left out.</summary>
    public static readonly string ForTodaysNote = $"select {SuggestionStore.Columns} from suggestions where source_kind = 'note' and user_id = $1 and state <> 'declined' and source_id = (select id from daily_notes where user_id = $1 and day = $2 order by created_at desc, id desc limit 1) order by created_at, id limit 10";
}
