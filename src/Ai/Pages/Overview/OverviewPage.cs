using Ai.Providers;
using Base.Service;
using Base.Ui;

namespace Ai.Overview;

/// <summary>
/// The home of the app: the note of today, whether the AI is on, the numbers of tokens, and the three kinds of connection in three groups, each said in one sentence: the providers (where the answers come from, one button to connect each),
/// who uses the AI (apps and agents) and JulOS (the sign-in and the tools: the state only, with the way to the details). Nothing asks a provider here.
/// It is also where a person lands who opens the app, so the page asks only for <c>ai.chat</c>: without <c>ai.read</c> (a member) nothing of the overview is loaded or shown, only the card of today's note, or the chat when there is none.
/// </summary>
[Page("/", "ai.chat")]
[Budget(Calls = 4, Trips = 6)]      // the state, the totals and the last 7 days of usage (the usage page folded in, user test 12 Dec) and the person's note of today (the card on top; it reads the zone kept with the note, review fix)
public sealed class OverviewPage(ReadAiOverview read, ReadAiTotals readTotals, ReadUsage readUsage, ReadDailyNoteToday readNote) : Page
{
    private bool _noteOnly;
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

    public override async ValueTask Load(PageContext c)
    {
        _noteOnly = !c.Allows("ai.read");
        if (_noteOnly)
        {
            await LoadNote(c);
            if (_note is null) c.Redirect("/chat");
            return;
        }
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var totals = await c.Run(readTotals, default);
        if (!totals.Ok) { c.Fail(totals.Error!); return; }
        _totals = totals.Value;
        await LoadNote(c);
        // the last 7 days, one line per day (the page /usage has them per app and model)
        var usage = await c.Run(readUsage, 7);
        if (!usage.Ok) { c.Fail(usage.Error!); return; }
        _days = [.. usage.Value.Rows.GroupBy(r => r.Day).OrderByDescending(g => g.Key).Select(g => new DayUsage(g.Key, g.Sum(r => r.Requests), g.Sum(r => r.TokensIn + r.TokensOut)))];
    }

    /// <summary>The card of the morning overview or the evening look back: the person's own, none when they have no note for today.</summary>
    private async ValueTask LoadNote(PageContext c)
    {
        if ((await c.Run(readNote, new None())) is { Ok: true } note) { _note = note.Value.Note; _cards = note.Value.Suggestions; }
    }

    public override void Define(PageBody page)
    {
        if (_noteOnly)
        {
            page.Title("daily.title");
            page.Add(new DailyNoteCard(_note!, _cards));
            return;
        }
        page.Title("overview.title").Sub("overview.sub");
        if (_note is { } today) page.Add(new DailyNoteCard(today, _cards));          // on top: it is what the person came for in the morning
        page.Add(new Notice(_view.Settings.Enabled ? "ok" : "warn", new T(_view.Settings.Enabled ? "overview.ai_on" : "overview.ai_off"), new Text(" "), new El(Tag.A, new T("overview.manage")).Set(Attr.Href, Settings.AiModelsPage.Address)));
        // without a default model an app that names none gets no answer: said here, with the way to choose one
        if (_view.Settings is { Enabled: true, DefaultModel: null }) page.Add(new Notice("warn", new T("overview.no_model"), new Text(" "), new LinkButton(Settings.AiModelsPage.Address, "overview.choose_model", ButtonKind.Outline) { Mini = true }));
        page.Add(Providers());
        page.Add(Users());
        page.Add(Julos());
        page.Add(new NumberTrio(
            new TrioItem(new Count(_totals.TokensToday), new T("overview.tokens_today"), "/usage"),
            new TrioItem(new Count(_totals.TokensMonth), new T("overview.tokens_month"), "/usage"),
            new TrioItem(new Count(_totals.ActiveApps), new T("overview.apps_active"), "/apps"),
            new TrioItem(new Count(_totals.WaitingRequests), new T("overview.requests_waiting"), "/mcp")));
        page.Add(new Card("overview.usage", new Table<DayUsage>(_days, DayColumns, "usage.empty")) { Flush = true, Action = new El(Tag.A, new T("overview.usage_all")).Set(Attr.Href, "/usage") });
    }

    /// <summary>Where the answers come from: one row per provider with its state and the one button that opens its dialog.</summary>
    private IComponent Providers()
    {
        var rows = _view.Providers.Where(static p => p.Id != AiRules.FakeId).Select(p => (IComponent)new ListRow(new Lead("spark"), new T("provider." + p.Id), ProviderState.Sub(p),
            new LinkButton("/providers/" + p.Id, ProviderState.Connected(p) ? "providers.setup" : "providers.connect", ProviderState.Connected(p) ? ButtonKind.Quiet : ButtonKind.Outline) { Dialog = true, Mini = true }));
        return new Card("overview.group.providers", new Muted("overview.group.providers_hint"), new RowList(rows));
    }

    /// <summary>Who asks this AI: the apps of the family and the agents.</summary>
    private IComponent Users() => new Card("overview.group.users", new Muted("overview.group.users_hint"), new RowList([
        new ListRow(new Lead(Ic.Grid), new T("nav.apps"), new Say("overview.users.apps", ("n", _totals.ActiveApps.ToString(System.Globalization.CultureInfo.InvariantCulture)))) { Href = "/apps" },
        new ListRow(new Lead(Ic.Key), new T("nav.mcp"), new Say("overview.users.agents", ("n", _totals.Agents.ToString(System.Globalization.CultureInfo.InvariantCulture)))) { Href = "/mcp" },
    ]));

    /// <summary>JulOS: the sign-in and the tools. State only; the details are on the agents page (tools) and the sign-in page.</summary>
    private IComponent Julos() => new Card("overview.group.julos", new Muted("overview.group.julos_hint"), new RowList([
        new ListRow(new Lead(Ic.Globe), new T("overview.julos.state"), _totals.JulosSince is { } since ? new SayAt("overview.julos.linked", "since", since) : new T("overview.julos.none")) { Href = "/mcp" },
    ]));
}

/// <summary>A whole number, written the way the person's language writes it (a thousands separator).</summary>
file sealed class Count(long value) : IComponent
{
    public void Write(ref Html h) => h.Num(value, 0);
}
