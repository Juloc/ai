using Base.Accounts;
using Ai.Integrations;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>The morning overview and the evening look back (docs/OVERVIEW-PLAN.md): the rule of when a note is due (pure), that a person's notes are theirs alone, that nothing is made or sent when the switch is off or the budget is used up, that memory lines go only to a trusted provider, that the notification holds no value, and that only read tools are ever taken.</summary>
public sealed class DailyNoteTests
{
    private static readonly Guid U = Guid.NewGuid();
    private static DailyNotePrefs Prefs(bool on = true, string zone = "UTC") => new(U, on, new TimeOnly(7, 0), new TimeOnly(20, 0), zone, null);
    private static DateTimeOffset At(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture);
    private static readonly (string, DateOnly)[] None = [];

    [Fact]
    public void A_note_is_due_from_its_time_on_once_per_day_and_kind()
    {
        Assert.Empty(DailyNoteRules.Due(Prefs(), None, At("2026-12-14T06:59:00Z")));
        var morning = Assert.Single(DailyNoteRules.Due(Prefs(), None, At("2026-12-14T07:00:00Z")));
        Assert.Equal(("morning", new DateOnly(2026, 12, 14)), (morning.Kind, morning.Day));
        // already made today: not due again, also after a restart (the notes come from the table)
        Assert.Empty(DailyNoteRules.Due(Prefs(), [("morning", new DateOnly(2026, 12, 14))], At("2026-12-14T09:00:00Z")));
        // yesterday's note does not count for today
        Assert.Single(DailyNoteRules.Due(Prefs(), [("morning", new DateOnly(2026, 12, 13))], At("2026-12-14T09:00:00Z")));
        // evening is its own kind
        Assert.Equal("evening", Assert.Single(DailyNoteRules.Due(Prefs(), [("morning", new DateOnly(2026, 12, 14))], At("2026-12-14T20:30:00Z"))).Kind);
    }

    [Fact]
    public void A_restart_late_in_the_day_does_not_make_a_morning_note_and_off_is_never_due()
    {
        Assert.Empty(DailyNoteRules.Due(Prefs(), None, At("2026-12-14T15:00:00Z")));          // morning window (6 h) is over, the evening is not yet
        Assert.Empty(DailyNoteRules.Due(Prefs(on: false), None, At("2026-12-14T07:30:00Z")));
        Assert.Empty(DailyNoteRules.Due(Prefs(on: false), None, At("2026-12-14T20:30:00Z")));
    }

    [Fact]
    public void The_persons_own_zone_decides_the_time_and_the_day()
    {
        // 07:00 in Berlin (UTC+1 in December) is 06:00 UTC
        Assert.Empty(DailyNoteRules.Due(Prefs(zone: "Europe/Berlin"), None, At("2026-12-14T05:59:00Z")));
        Assert.Single(DailyNoteRules.Due(Prefs(zone: "Europe/Berlin"), None, At("2026-12-14T06:00:00Z")));
        // 23:30 UTC on the 14th is already the 15th in Tokyo: its morning note is for the 15th
        Assert.Equal(new DateOnly(2026, 12, 15), Assert.Single(DailyNoteRules.Due(Prefs(zone: "Asia/Tokyo"), None, At("2026-12-14T22:30:00Z"))).Day);
        // a zone nobody knows falls back to UTC
        Assert.Single(DailyNoteRules.Due(Prefs(zone: "Nowhere/Land"), None, At("2026-12-14T07:00:00Z")));
    }

    [Fact]
    public void Only_a_read_tool_of_the_two_known_names_that_the_app_marks_read_only_is_taken()
    {
        var tools = new[]
        {
            new ChatTool("calendar_add_entry", "", "{}", ReadOnly: false),
            new ChatTool("calendar_read_entries", "", "{}", ReadOnly: false),          // not marked read-only: never taken
            new ChatTool("todo_complete", "", "{}", ReadOnly: true),                   // read-only mark but not a known name
            new ChatTool("julos.hosts_list", "", "{}", ReadOnly: true),
            new ChatTool("todo_read_today", "", "{}", ReadOnly: true),
        };
        Assert.Null(DailyNoteMaker.Pick(tools, DailyNoteRules.CalendarTool));
        Assert.Equal("todo_read_today", DailyNoteMaker.Pick(tools, DailyNoteRules.TasksTool)!.Name);
        Assert.Null(DailyNoteMaker.Pick(tools, "add_entry"));          // a write is not even asked for by name in the code; and a name that is not marked never matches
    }

    [Fact]
    public void Pick_takes_the_mail_digest_only_when_it_is_read_only()
    {
        Assert.Null(DailyNoteMaker.Pick([new ChatTool("mail_digest", "", "{}", ReadOnly: false)], DailyNoteRules.MailTool));
        Assert.Equal("mail_digest", DailyNoteMaker.Pick([new ChatTool("mail_propose_send", "", "{}", ReadOnly: false), new ChatTool("mail_digest", "", "{}", ReadOnly: true)], DailyNoteRules.MailTool)!.Name);
        // the note takes only Mail's digest: a read-only digest of another app never feeds the Mail block
        Assert.Null(DailyNoteMaker.PickMail([new ChatTool("finance_digest", "", "{}", ReadOnly: true)]));
        Assert.Null(DailyNoteMaker.PickMail([new ChatTool("mail_digest", "", "{}", ReadOnly: false)]));
        Assert.Equal("mail_digest", DailyNoteMaker.PickMail([new ChatTool("finance_digest", "", "{}", ReadOnly: true), new ChatTool("mail_digest", "", "{}", ReadOnly: true)])!.Name);
    }

    [Fact]
    public void The_morning_prompt_has_the_Mail_block_and_rules_only_with_Mail_and_the_evening_never()
    {
        var day = new DateOnly(2026, 12, 14);
        var with = new DailyNoteInput("morning", day, "en", "a", "t", null, false, "{\"x\":1}");
        var without = with with { Mail = null };
        Assert.Contains("\n\nMail:\n{\"x\":1}", DailyNoteRules.UserPrompt(with));
        Assert.Contains("sorting proposals", DailyNoteRules.SystemPrompt(with));
        Assert.Contains("never a code", DailyNoteRules.SystemPrompt(with));
        Assert.Contains("At most 120 words", DailyNoteRules.SystemPrompt(with));
        Assert.DoesNotContain("Mail", DailyNoteRules.UserPrompt(without));
        Assert.DoesNotContain("sorting proposals", DailyNoteRules.SystemPrompt(without));
        Assert.Contains("At most 80 words", DailyNoteRules.SystemPrompt(without));
        Assert.DoesNotContain("sorting proposals", DailyNoteRules.SystemPrompt(with with { Kind = "evening" }));
    }

    private static async Task<Result<TOut>> RunAs<TIn, TOut>(Env env, string token, Service<TIn, TOut> service, TIn input)
    {
        await using var scope = env.Kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        rs.SetClient(new ClientInfo("192.0.2.7", "test", "192.0.2.7"));
        await rs.ResolveCallerAsync(token, TestContext.Current.CancellationToken);
        Press.For(rs, service);
        return await rs.Run(service, input, TestContext.Current.CancellationToken);
    }

    private static async Task<Guid> Person(Env env, string name) =>
        await env.Kit.Data.ScalarAsync<Guid>("select id from users where name = $1", TestContext.Current.CancellationToken, name);

    private static async Task<Guid> NoteOf(Env env, Guid person, string text)
    {
        var id = Guid.NewGuid();
        await env.Exec("insert into daily_notes (id, user_id, kind, day, text) values ($1, $2, 'morning', (now() at time zone 'UTC')::date, $3)", id, person, text);
        return id;
    }

    [Fact]
    public async Task The_card_finds_the_note_of_the_day_in_the_zone_kept_with_the_choice_not_the_callers()
    {
        await using var env = await Start();
        var (_, a) = await env.Kit.AddPersonAsync("daily-z", "owner");
        var person = await Person(env, "daily-z");
        // a zone whose date now differs from the caller's (UTC in the test): Kiritimati is ahead of UTC from 10:00 UTC, Pago Pago behind it until 11:00 UTC
        var zone = DateTimeOffset.UtcNow.Hour >= 10 ? "Pacific/Kiritimati" : "Pacific/Pago_Pago";
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);
        Assert.NotEqual(DateOnly.FromDateTime(DateTime.UtcNow), day);
        await env.Exec("insert into daily_note_prefs (user_id, enabled, morning, evening, zone) values ($1, false, '07:00', '20:00', $2)", person, zone);   // off: the worker must not write a note of its own during the test; the zone counts anyway
        await env.Exec("insert into daily_notes (id, user_id, kind, day, text) values ($1, $2, 'morning', $3, 'Note of the other zone')", Guid.NewGuid(), person, day);
        var read = await RunAs(env, a, env.Svc<ReadDailyNoteToday>(), new None());
        Assert.Equal("Note of the other zone", read.Value.Note?.Text);
    }

    [Fact]
    public async Task Another_person_and_an_administrator_never_read_or_continue_a_note()
    {
        await using var env = await Start();
        var (_, a) = await env.Kit.AddPersonAsync("daily-a", "owner");
        var (_, b) = await env.Kit.AddPersonAsync("daily-b", "owner");
        var note = await NoteOf(env, await Person(env, "daily-a"), "Secret note of A");

        var mine = await RunAs(env, a, env.Svc<ReadDailyNoteToday>(), new None());
        Assert.True(mine.Ok); Assert.Contains("Secret", mine.Value.Note?.Text ?? "");          // (a zone far from UTC could show none; the test zone is the installation's)
        foreach (var token in new[] { b, env.Admin })
        {
            var read = await RunAs(env, token, env.Svc<ReadDailyNoteToday>(), new None());
            Assert.True(read.Ok);
            Assert.Null(read.Value.Note);
            Assert.Equal(ErrorKind.NotFound, (await RunAs(env, token, env.Svc<ContinueDailyNoteInChat>(), new DailyNoteContinue(note, "x"))).Error!.Kind);
            // their switch is theirs: saving does not touch A's row
            Assert.True((await RunAs(env, token, env.Svc<SaveDailyNote>(), new DailyNoteSave(true, "08:00", "21:00", ""))).Ok);
        }
        Assert.Equal(0L, await env.Scalar("select count(*) from chat_conversations"));
        Assert.Equal(0L, await env.Scalar("select count(*) from daily_note_prefs where user_id = (select id from users where name = 'daily-a')"));
        // A can go on in the chat: the note is the first message, as an assistant message
        var chat = await RunAs(env, a, env.Svc<ContinueDailyNoteInChat>(), new DailyNoteContinue(note, "Mein Morgenüberblick"));
        Assert.True(chat.Ok);
        Assert.Equal("assistant|Secret note of A", string.Join(",", await env.Kit.Data.QueryAsync("select role || '|' || text from chat_messages where conversation_id = $1", r => r.GetString(0), TestContext.Current.CancellationToken, chat.Value)));
    }

    private static async Task<(Env Env, Guid Person, DailyNotePrefs Prefs)> OnPerson(string name = "daily-p")
    {
        var env = await Start();
        await env.Kit.AddPersonAsync(name, "owner");
        var id = await Person(env, name);
        await env.Exec("update ai_settings set default_model = 'fake/echo'");
        return (env, id, new DailyNotePrefs(id, true, new TimeOnly(7, 0), new TimeOnly(20, 0), "UTC", "fake/echo"));
    }

    private static Task<long> Pushes(Env env) => env.Scalar("select count(*) from notifications");

    [Fact]
    public async Task A_due_note_is_stored_once_with_one_notification_that_holds_no_value()
    {
        var (env, id, prefs) = await OnPerson();
        await using var _ = env;
        env.Fake.Script = _ => [new AiChunk("Heute: Zahnarzt um 9 Uhr."), new AiChunk(null, new AiUsage(30, 10))];
        var maker = env.Svc<DailyNoteMaker>();
        var due = new DueNote("morning", new DateOnly(2026, 12, 14));
        Assert.Equal(NoteOutcome.Made, await maker.MakeAsync(prefs, due, TestContext.Current.CancellationToken));
        Assert.Equal(NoteOutcome.Exists, await maker.MakeAsync(prefs, due, TestContext.Current.CancellationToken));
        Assert.Equal(1L, await env.Scalar("select count(*) from daily_notes"));
        Assert.Equal(1L, await Pushes(env));
        var title = await env.Kit.Data.ScalarAsync<string>("select title || ' ' || body from notifications", TestContext.Current.CancellationToken);
        Assert.Contains("Morgenüberblick", title);
        Assert.DoesNotContain("Zahnarzt", title);
        Assert.True(await env.Scalar("select count(*) from ai_usage_person") >= 1);          // booked against the person like a chat turn
    }

    [Fact]
    public async Task Nothing_is_made_or_sent_when_the_switch_is_off_or_the_budget_is_used_up()
    {
        var (env, id, prefs) = await OnPerson();
        await using var _ = env;
        var maker = env.Svc<DailyNoteMaker>();
        var due = new DueNote("morning", new DateOnly(2026, 12, 14));
        Assert.Equal(NoteOutcome.NoPerson, await maker.MakeAsync(prefs with { On = false }, due, TestContext.Current.CancellationToken));
        // the pass of the worker takes only people whose switch is on: this one has none
        await maker.RunAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0L, env.Fake.Calls);

        // a used-up budget: no provider call, no note, no push
        await env.Exec("update ai_settings set person_day_tokens = 1");
        await env.Svc<AiUsageStore>().RecordAsync(ChatRules.AppId, "fake", "echo", "ok", 10, 10, 1, ChatRules.PersonLabel(id));
        Assert.Equal(NoteOutcome.BudgetUsedUp, await maker.MakeAsync(prefs, due, TestContext.Current.CancellationToken));
        Assert.Equal(0, env.Fake.Calls);
        Assert.Equal(0L, await env.Scalar("select count(*) from daily_notes"));
        Assert.Equal(0L, await Pushes(env));
    }

    [Fact]
    public async Task Memory_lines_go_only_to_a_trusted_provider()
    {
        var (env, id, prefs) = await OnPerson();
        await using var _ = env;
        await env.Exec("insert into memories (id, user_id, kind, text) values (gen_random_uuid(), $1, 'goal', 'Run a marathon')", id);
        var maker = env.Svc<DailyNoteMaker>();
        env.Fake.Script = _ => [new AiChunk("ok"), new AiChunk(null, new AiUsage(5, 2))];

        Assert.Equal(NoteOutcome.Made, await maker.MakeAsync(prefs, new DueNote("morning", new DateOnly(2026, 12, 14)), TestContext.Current.CancellationToken));
        Assert.DoesNotContain(env.Fake.Requests[^1].Messages, m => m.Text.Contains("marathon"));

        env.Svc<ProviderStore>().FakeMemoryTrusted = true;
        Assert.Equal(NoteOutcome.Made, await maker.MakeAsync(prefs, new DueNote("evening", new DateOnly(2026, 12, 14)), TestContext.Current.CancellationToken));
        Assert.Contains(env.Fake.Requests[^1].Messages, m => m.Text.Contains("marathon"));
        // the person's own switch off: not even a trusted provider gets them
        await env.Exec("insert into memory_prefs (user_id, use_in_chats) values ($1, false)", id);
        Assert.Equal(NoteOutcome.Made, await maker.MakeAsync(prefs, new DueNote("evening", new DateOnly(2026, 12, 15)), TestContext.Current.CancellationToken));
        Assert.DoesNotContain(env.Fake.Requests[^1].Messages, m => m.Text.Contains("marathon"));
    }
}
