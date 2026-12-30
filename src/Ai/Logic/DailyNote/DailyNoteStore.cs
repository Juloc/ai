using Base.Core;
using Base.Data;
using Npgsql;

namespace Ai;

/// <summary>
/// The prefs and the notes of the people for the worker (Execute side: its own connections, like <see cref="ChatStore"/>). Every statement that reads or writes a note names the person (DATA-03): a note of one person never reaches another, and no service
/// takes a person's id from a request. The one statement that is not about a single person is <see cref="OnAsync"/>, which asks who has the switch on (the worker's job; it returns the ids and the choices, never a note).
/// </summary>
public sealed class DailyNoteStore(DataSources data, TimeProvider time)
{
    public const string PrefColumns = "user_id, enabled, morning, evening, zone, model";

    public static DailyNotePrefs ReadPrefs(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetBoolean(1), TimeOnly.FromTimeSpan(r.GetFieldValue<TimeSpan>(2)), TimeOnly.FromTimeSpan(r.GetFieldValue<TimeSpan>(3)), r.GetString(4), r.IsDBNull(5) ? null : r.GetString(5));

    public static DailyNoteRow ReadNote(NpgsqlDataReader r, int o = 0) =>
        new(r.GetGuid(o), r.GetString(o + 1), DateOnly.FromDateTime(r.GetFieldValue<DateTime>(o + 2)), r.GetString(o + 3), r.GetFieldValue<DateTimeOffset>(o + 4));

    public const string NoteColumns = "id, kind, day, text, created_at";

    /// <summary>The people who switched the notes on (their choices). Only this job asks for more than one person.</summary>
    public async Task<IReadOnlyList<DailyNotePrefs>> OnAsync(CancellationToken ct) =>
        await data.Read.QueryAsync($"select {PrefColumns} from daily_note_prefs where enabled", r => ReadPrefs(r), ct);

    /// <summary>The notes of this person from the last days: only kind and day, what the rule <see cref="DailyNoteRules.Due"/> needs.</summary>
    public async Task<IReadOnlyList<(string Kind, DateOnly Day)>> MadeAsync(Guid userId, CancellationToken ct) =>
        await data.Read.QueryAsync("select kind, day from daily_notes where user_id = $1 and day >= $2", r => (r.GetString(0), DateOnly.FromDateTime(r.GetFieldValue<DateTime>(1))), ct, userId, DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(-3));

    /// <summary>The name and the language of the person (for the agent's name and the text of the notification): the base keeps the language as the setting "lang".</summary>
    public async Task<(string Name, string Language)?> PersonAsync(Guid userId, CancellationToken ct) =>
        (await data.Read.QueryAsync("select u.name, coalesce((select value #>> '{}' from person_settings where user_id = u.id and key = 'lang'), 'de') from users u where u.id = $1 and u.state = 'active' and u.hub_ended_at is null", r => (r.GetString(0), r.GetString(1)), ct, userId)).Cast<(string, string)?>().FirstOrDefault();

    /// <summary>Keeps a note and returns its id; null when this person already has one of this kind for that day (the unique key: also two workers cannot make two).</summary>
    public async Task<Guid?> AddAsync(Guid userId, string kind, DateOnly day, string text, int tokens, CancellationToken ct)
    {
        var id = Ids.New();
        return await data.Write.ExecAsync("insert into daily_notes (id, user_id, kind, day, text, tokens, created_at) values ($1, $2, $3, $4, $5, $6, $7) on conflict (user_id, kind, day) do nothing", ct,
            id, userId, kind, day, DailyNoteRules.CleanNote(text), tokens, time.GetUtcNow()) == 1 ? id : null;
    }

    /// <summary>Removes the notes older than <see cref="DailyNoteRules.KeepDays"/> days (the housekeeping of the worker).</summary>
    public async Task<int> PurgeAsync(CancellationToken ct) =>
        await data.Write.ExecAsync("delete from daily_notes where created_at < $1", ct, time.GetUtcNow().AddDays(-DailyNoteRules.KeepDays));
}
