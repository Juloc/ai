using Base.Ui;

namespace Ai.Apps;

/// <summary>The apps that use the gateway: name, state, what the key may do, and what they used today and this month against their budgets. The key itself is never here (only its last four characters on the app's page).</summary>
[Page("/apps", "ai.read")]
// Budget: the list is capped at 200 apps (ReadApps) and a row of the base's table is about 700 bytes, so a full list is 140 kB (PERF-04).
[Budget(Kb = 150)]
public sealed class AppsPage(ReadApps read) : Page
{
    private IReadOnlyList<AppRow> _apps = [];
    private bool _canWrite;

    private static readonly Column<AppRow>[] Columns =
    [
        new("apps.col.name", static (ref Html h, AppRow r) => h.Text(r.App.Name)) { Link = static (ref Html h, AppRow r) => h.SetUrl(Attr.Href, "/apps/", r.App.Id), Wrap = true },
        new("apps.col.state", static (ref Html h, AppRow r) => Badge.Write(ref h, r.App.Active ? "apps.active" : "apps.blocked", r.App.Active ? "ok" : "neutral")),
        new("apps.col.day", static (ref Html h, AppRow r) => { h.Num(r.DayUsed, 0); if (r.App.DailyTokens is { } d) { h.Text(" / "); h.Num(d, 0); } }) { From = ColumnFrom.M },
        new("apps.col.month", static (ref Html h, AppRow r) => { h.Num(r.MonthUsed, 0); if (r.App.MonthlyTokens is { } m) { h.Text(" / "); h.Num(m, 0); } }) { From = ColumnFrom.M },
    ];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _apps = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("apps.title").Sub("apps.sub");
        if (_canWrite) page.Add(new ActionBar(null, null, new LinkButton("/apps/new", "apps.new", ButtonKind.Primary) { IconName = Ic.Plus }));
        page.Add(new Card("apps.title", new Table<AppRow>(_apps, Columns, "apps.empty")));
    }
}
