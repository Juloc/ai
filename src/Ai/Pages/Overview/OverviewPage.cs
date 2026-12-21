using Base.Service;
using Base.Ui;

namespace Ai.Overview;

/// <summary>The home of the app: whether the AI is on, and each provider with its switch. Reads one service (one statement batch); nothing asks a provider here.</summary>
[Page("/", "ai.read")]
[Budget(Calls = 4, Trips = 6)]      // the state, the totals and the last 7 days of usage (the usage page folded in, user test 12 Dec) and the person's note of today (the card on top; it reads the zone kept with the note, review fix)
public sealed class OverviewPage(ReadAiOverview read, ReadAiTotals readTotals, ReadUsage readUsage, ReadDailyNoteToday readNote) : Page
{
    private AiOverview _view = null!;
    private DailyNoteRow? _note;
    private IReadOnlyList<SuggestionRow> _cards = [];
    private AiTotals _totals = new(0, 0, 0, 0);
    private List<DayUsage> _days = [];

    /// <summary>One line of the short usage part: a day with its requests and tokens, all apps together.</summary>
    private sealed record DayUsage(DateOnly Day, int Requests, long Tokens);

    private static readonly Column<DayUsage>[] DayColumns =
    [
        new("usage.col.day", static (ref Html h, DayUsage r) => h.ShortDate(r.Day)),
        new("usage.col.requests", static (ref Html h, DayUsage r) => h.Num(r.Requests, 0)),
        new("usage.col.tokens", static (ref Html h, DayUsage r) => h.Num(r.Tokens, 0)),
    ];

    private static readonly Column<ProviderView>[] Columns =
    [
        new("overview.col.provider", static (ref Html h, ProviderView r) => h.T("provider." + r.Id)),
        new("overview.col.state", static (ref Html h, ProviderView r) => Badge.Write(ref h, r.Enabled ? "overview.on" : "overview.off", r.Enabled ? "ok" : "neutral")),
    ];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var totals = await c.Run(readTotals, default);
        if (!totals.Ok) { c.Fail(totals.Error!); return; }
        _totals = totals.Value;
        // the card of the morning overview or the evening look back: only for a person who may chat (the notes are theirs), none when they have no note for today
        if (c.Allows("ai.chat") && (await c.Run(readNote, new None())) is { Ok: true } note) { _note = note.Value.Note; _cards = note.Value.Suggestions; }
        // the last 7 days, one line per day (the page /usage has them per app and model)
        var usage = await c.Run(readUsage, 7);
        if (!usage.Ok) { c.Fail(usage.Error!); return; }
        _days = [.. usage.Value.Rows.GroupBy(r => r.Day).OrderByDescending(g => g.Key).Select(g => new DayUsage(g.Key, g.Sum(r => r.Requests), g.Sum(r => r.TokensIn + r.TokensOut)))];
    }

    public override void Define(PageBody page)
    {
        page.Title("overview.title").Sub("overview.sub");
        if (_note is { } today) page.Add(new DailyNoteCard(today, _cards));          // on top: it is what the person came for in the morning
        page.Add(new Notice(_view.Settings.Enabled ? "ok" : "warn", new T(_view.Settings.Enabled ? "overview.ai_on" : "overview.ai_off"), new Text(" "), new El(Tag.A, new T("overview.manage")).Set(Attr.Href, "/providers")));
        page.Add(new NumberTrio(
            new TrioItem(new Count(_totals.TokensToday), new T("overview.tokens_today"), "/usage"),
            new TrioItem(new Count(_totals.TokensMonth), new T("overview.tokens_month"), "/usage"),
            new TrioItem(new Count(_totals.ActiveApps), new T("overview.apps_active"), "/apps"),
            new TrioItem(new Count(_totals.WaitingRequests), new T("overview.requests_waiting"), "/mcp")));
        page.Add(new Card("overview.providers", new Table<ProviderView>([.. _view.Providers.Where(static p => p.Id != AiRules.FakeId)], Columns, "overview.empty")) { Flush = true });          // a card that holds only a table has no padding of its own: the table is not a box in a box
        page.Add(new Card("overview.usage", new Table<DayUsage>(_days, DayColumns, "usage.empty")) { Flush = true, Action = new El(Tag.A, new T("overview.usage_all")).Set(Attr.Href, "/usage") });
    }
}

/// <summary>A whole number, written the way the person's language writes it (a thousands separator).</summary>
file sealed class Count(long value) : IComponent
{
    public void Write(ref Html h) => h.Num(value, 0);
}
