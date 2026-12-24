using System.Globalization;
using Base.Core;
using Base.Data;
using Base.Service;

namespace Ai;

// The services of the morning overview and the evening look back (docs/OVERVIEW-PLAN.md). Permission ai.chat, and EVERY statement names the person (user_id = the caller, DATA-03): the note of another person is the same answer as a note that is not there (404).
// An administrator has no way in either: no service takes a person's id.

/// <summary>The person's choice (the switch off and the default times while they have made none) and, for the settings page, nothing else.</summary>
public sealed record DailyNoteSettings(DailyNotePrefs Prefs);
/// <summary>What the page sends: the switch, the two times as "HH:mm" and the model as "provider/model" ("" is the default model).</summary>
public sealed record DailyNoteSave(bool On, string Morning, string Evening, string Model);
/// <summary>The latest note of the person for today, or none (the card shows nothing then), and the suggestion cards under it.</summary>
public sealed record DailyNoteToday(DailyNoteRow? Note, IReadOnlyList<SuggestionRow> Suggestions);
/// <summary>The note and the title of the chat that goes on from it (a text of the page, so it is in the person's language).</summary>
public sealed record DailyNoteContinue(Guid Id, string Title);

/// <summary>The person's own choice for the notes.</summary>
[Tool]
public sealed class ReadDailyNoteSettings(Zones zones) : Service<None, DailyNoteSettings>
{
    public override ServiceInfo Info => new(Op.Read, "ai.chat");

    protected override async ValueTask<Result<DailyNoteSettings>> Run(Call<None> c)
    {
        var rows = await c.Sql.QueryAsync($"select {DailyNoteStore.PrefColumns} from daily_note_prefs where user_id = $1", r => DailyNoteStore.ReadPrefs(r), c.Ct, c.UserId);
        return new DailyNoteSettings(rows.Count == 1 ? rows[0] : DailyNotePrefs.Default(c.UserId, zones.For(c.Caller).Id));
    }
}

/// <summary>Saves the person's switch, times and choice of model. The zone is the one the person has now (their setting or their device), kept with the choice so the worker needs no session.</summary>
[Tool]
public sealed class SaveDailyNote(Zones zones, TimeProvider time) : Service<DailyNoteSave, None>
{
    // it chooses which outside provider gets the person's appointments, tasks and mail digest, every day from then on
    public override ServiceInfo Info => new(Op.Write, "ai.chat") { GoesOut = true };

    public static bool TryTime(string? text, out TimeOnly time) => TimeOnly.TryParseExact(text?.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out time);

    protected override Error? Validate(DailyNoteSave input)
    {
        var v = new Validator();
        if (!TryTime(input.Morning, out _)) v.Fail("morning", Validator.NotValid);
        if (!TryTime(input.Evening, out _)) v.Fail("evening", Validator.NotValid);
        if (!DailyNoteRules.ModelOk(string.IsNullOrWhiteSpace(input.Model) ? null : input.Model.Trim())) v.Fail("model", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<DailyNoteSave> c)
    {
        TryTime(c.In.Morning, out var morning); TryTime(c.In.Evening, out var evening);
        var model = string.IsNullOrWhiteSpace(c.In.Model) ? null : c.In.Model.Trim();
        await c.Tx.ExecAsync("insert into daily_note_prefs (user_id, enabled, morning, evening, zone, model, updated_at) values ($1, $2, $3, $4, $5, $6, $7) on conflict (user_id) do update set enabled = excluded.enabled, morning = excluded.morning, evening = excluded.evening, zone = excluded.zone, model = excluded.model, updated_at = excluded.updated_at",
            c.Ct, c.UserId, c.In.On, morning.ToTimeSpan(), evening.ToTimeSpan(), zones.For(c.Caller).Id, model, time.GetUtcNow());
        return new None();
    }
}

/// <summary>The newest note of the person that is for today (the day of their own clock), for the card at the top of the overview.</summary>
[Tool(Main = true)]
public sealed class ReadDailyNoteToday(Zones zones, TimeProvider time) : Service<None, DailyNoteToday>
{
    // the note is a model's text made from what apps answered
    public override ServiceInfo Info => new(Op.Read, "ai.chat") { ForeignText = true };

    protected override async ValueTask<Result<DailyNoteToday>> Run(Call<None> c)
    {
        // the day of the zone kept with the person's choice (the one the worker made the note in), else of the caller's own zone
        var stored = await c.Sql.QueryAsync("select zone from daily_note_prefs where user_id = $1", r => r.GetString(0), c.Ct, c.UserId);
        var zone = stored.Count == 1 && Zones.TryFind(stored[0], out var kept) ? kept : zones.For(c.Caller);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), zone).DateTime);
        var batch = c.Sql.Batch();
        var rows = batch.Add($"select {DailyNoteStore.NoteColumns} from daily_notes where user_id = $1 and day = $2 order by created_at desc, id desc limit 1", r => DailyNoteStore.ReadNote(r), c.UserId, today);
        var cards = batch.Add(SuggestionSql.ForTodaysNote, r => SuggestionStore.Read(r), c.UserId, today);          // the cards of THIS note and this person, in the same trip
        await batch.RunAsync(c.Ct);
        return new DailyNoteToday(rows.Items.Count == 1 ? rows.Items[0] : null, rows.Items.Count == 1 ? cards.Items : []);
    }
}

/// <summary>"Im Chat weiterreden": a new chat of the person whose first message is the note (as an answer of the assistant). Only the person's own note; anything else is 404. Returns the id of the chat.</summary>
[NoTool("it makes a private chat of a person from a daily note")]
public sealed class ContinueDailyNoteInChat : Service<DailyNoteContinue, Guid>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat");

    protected override Error? Validate(DailyNoteContinue input)
    {
        var v = new Validator();
        var title = input.Title?.Trim() ?? "";
        if (title.Length is 0 or > ChatRules.MaxTitle || title.Any(char.IsControl)) v.Fail("title", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<Guid>> Run(Call<DailyNoteContinue> c)
    {
        var chat = Ids.New();
        // the chat and its first message in one statement each, both only when the note is this person's
        // the note was made from what the apps answered: the chat starts marked (docs/CHAT.md, "Text of strangers")
        var made = await c.Tx.ExecAsync("insert into chat_conversations (id, user_id, title, read_sources, foreign_sources) select $3, n.user_id, $4, array[$5::text], array[$5::text] from daily_notes n where n.id = $1 and n.user_id = $2",
            c.Ct, c.In.Id, c.UserId, chat, c.In.Title.Trim(), ChatRules.DailyNoteSource);
        if (made != 1) return Error.NotFound();
        await c.Tx.ExecAsync("insert into chat_messages (id, conversation_id, role, text, outside_source) select $3, $4, 'assistant', n.text, $5 from daily_notes n where n.id = $1 and n.user_id = $2", c.Ct, c.In.Id, c.UserId, Ids.New(), chat, ChatRules.DailyNoteSource);
        return chat;
    }
}
