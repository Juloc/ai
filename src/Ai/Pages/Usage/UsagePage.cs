using Base.Ui;

namespace Ai.Usage;

/// <summary>What was used: per day, app, provider and model, and per person across all apps (only the first 8 characters of a label are ever shown), with the limits per person. Counters only, never a text.</summary>
[Page("/usage", "ai.read", MaxBody = 4096, KeepOnStepUp = ["day", "month"])]
public sealed class UsagePage(ReadUsage read, SavePersonLimits save, WidenPersonLimits widen) : Page
{
    private UsageView _view = new([], [], null, null);
    private bool _canWrite;

    private static readonly Column<UsageRow>[] Columns =
    [
        new("usage.col.day", static (ref Html h, UsageRow r) => h.ShortDate(r.Day)),
        new("usage.col.app", static (ref Html h, UsageRow r) => h.Text(r.App)),
        new("usage.col.model", static (ref Html h, UsageRow r) => h.Text(r.Provider + "/" + r.Model)) { From = ColumnFrom.M },
        new("usage.col.requests", static (ref Html h, UsageRow r) => h.Num(r.Requests, 0)),
        new("usage.col.tokens", static (ref Html h, UsageRow r) => h.Num(r.TokensIn + r.TokensOut, 0)),
        // D-5: the mark stands in a column of its own, so it keeps its gap to the text (KIT-06), as the marks of the models page do
        new("usage.col.mark", static (ref Html h, UsageRow r) => { if (r.FallbackRequests > 0) Badge.Write(ref h, "usage.fallback", "warn"); }),
    ];

    private static readonly Column<PersonUsage>[] PersonColumns =
    [
        new("usage.col.person", static (ref Html h, PersonUsage r) => h.Text(r.IsName ? r.Label : r.Label + "…")),
        new("usage.col.requests", static (ref Html h, PersonUsage r) => { h.T("usage.calls"); h.Text(" "); h.Num(r.Requests, 0); }),
        new("usage.col.today", static (ref Html h, PersonUsage r) => { h.T("apps.today"); h.Text(" "); h.Num(r.TokensToday, 0); }),
        new("usage.col.month", static (ref Html h, PersonUsage r) => { h.T("apps.month_short"); h.Text(" "); h.Num(r.TokensMonth, 0); }),
    ];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        var result = await c.Run(read, 7);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("ai.write")) return PageResult.Fail(Base.Core.Error.Forbidden());
        long? N(string name) => long.TryParse(form.Get(name).Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : form.Get(name).Trim().Length == 0 ? null : -1;
        // the page posts without Load: read the stored limits now, so "loosens" compares with what is saved
        var now = await c.Run(read, 7);
        if (!now.Ok) return PageResult.From(now.Error!);
        _view = now.Value;
        var input = new PersonLimits(N("day"), N("month"));
        // a higher or removed limit loosens: that goes to the service that asks for the proof
        var loosens = PersonLimitsWrite.Loosens(_view.PersonDayTokens, input.DayTokens is 0 ? null : input.DayTokens) || PersonLimitsWrite.Loosens(_view.PersonMonthTokens, input.MonthTokens is 0 ? null : input.MonthTokens);
        var saved = loosens ? await c.Run(widen, input) : await c.Run(save, input);
        return saved.Ok ? PageResult.Redirect("/usage", "usage.saved") : PageResult.From(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("usage.title").Sub("usage.sub");
        page.Add(new Card("usage.days", new Table<UsageRow>(_view.Rows, Columns, "usage.empty")));
        page.Add(new Card("usage.persons", new Muted("usage.persons_hint"), new Table<PersonUsage>(_view.Persons, PersonColumns, "usage.persons_empty")));
        if (_canWrite)
            page.Add(new Card("usage.limits", new Muted("usage.limits_hint"),
                new Form("/usage",
                    new FormControl("day", "usage.limit_day", Form, ControlKind.Number, start: _view.PersonDayTokens?.ToString() ?? ""),
                    new FormControl("month", "usage.limit_month", Form, ControlKind.Number, start: _view.PersonMonthTokens?.ToString() ?? ""),
                    new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions")) { Confirms = "ai.person" }));
    }
}
