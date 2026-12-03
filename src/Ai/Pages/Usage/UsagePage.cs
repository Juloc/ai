using Base.Ui;

namespace Ai.Usage;

/// <summary>What was used: the tokens of the last 7 days as bars, per app, and per person across all apps (only the first 8 characters of a label are ever shown), with the limits per person. Counters only, never a text.</summary>
[Page("/usage", "ai.read", MaxBody = 4096)]
public sealed class UsagePage(ReadUsage read, SavePersonLimits save, TimeProvider time) : Page
{
    private UsageView _view = new([], [], null, null);
    private bool _canWrite;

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
        var saved = await c.Run(save, new PersonLimits(N("day"), N("month")));
        return saved.Ok ? PageResult.Redirect("/usage", "usage.saved") : PageResult.From(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("usage.title").Layout("columns");
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var days = Enumerable.Range(0, 7).Select(i => today.AddDays(i - 6)).Select(d => (Day: d, Value: _view.Rows.Where(r => r.Day == d).Sum(r => r.TokensIn + r.TokensOut))).ToList();
        page.Add(new Card("usage.days", new Bars(days)));
        var perApp = _view.Rows.GroupBy(r => r.App).Select(g => (App: g.Key, Calls: g.Sum(r => r.Requests), Tokens: g.Sum(r => r.TokensIn + r.TokensOut))).OrderByDescending(a => a.Tokens).ToList();
        page.Add(perApp.Count == 0 ? new Card("usage.apps", new Muted("usage.empty"))
            : new ListCard("usage.apps", new RowList([.. perApp.Select(a => new ListRow(new Lead("grid"), new Text(a.App), new Sub(new Say("usage.calls", ("n", a.Calls.ToString()))), null, new El(Tag.B, new Num(a.Tokens))))])));
        page.Add(_view.Persons.Count == 0 ? new Card("usage.persons", new Muted("usage.persons_empty"))
            : new ListCard("usage.persons", new RowList([.. _view.Persons.Select(p => new ListRow(new Lead("user"), new Text(p.Label + "…"), new Sub(new Say("usage.person_line", ("calls", p.Requests.ToString()), ("today", p.TokensToday.ToString()))), null, new El(Tag.B, new Num(p.TokensMonth))))])));
        if (_canWrite)
            page.Add(new Card("usage.limits", new Muted("usage.limits_hint"),
                new Form("/usage",
                    new FormControl("day", "usage.limit_day", Form, ControlKind.Number, start: _view.PersonDayTokens?.ToString() ?? ""),
                    new FormControl("month", "usage.limit_month", Form, ControlKind.Number, start: _view.PersonMonthTokens?.ToString() ?? ""),
                    new El(Tag.Div, new Button("common.save")).Class("form-actions"))));
    }
}

/// <summary>A number in the person's language (a count of tokens): the Kit writer, for a place that takes a part.</summary>
internal sealed class Num(long value) : IComponent
{
    public void Write(ref Html h) => h.Num(value, 0);
}
