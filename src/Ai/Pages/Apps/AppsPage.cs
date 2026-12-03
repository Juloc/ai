using Base.Ui;

namespace Ai.Apps;

/// <summary>The apps that use the gateway: name, state and what they used today against their daily budget, as rows; the last row makes a new app. The key itself is never here (only its last four characters on the app's page).</summary>
[Page("/apps", "ai.read")]
public sealed class AppsPage(ReadApps read) : Page
{
    private IReadOnlyList<AppRow> _apps = [];
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _apps = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("apps.title").Layout("columns");
        if (_apps.Count == 0 && !_canWrite) { page.Add(new EmptyState("grid", "apps.title", "apps.empty")); return; }
        var rows = _apps.Select(Row).ToList();
        if (_canWrite) rows.Add(new AddRow("/apps/new", "apps.new"));
        page.Add(new ListCard(null, new RowList([.. rows])));
    }

    private static IComponent Row(AppRow r)
    {
        var a = r.App;
        IComponent sub;
        if (!a.Active) sub = new Seq(new Meter(0, 100) { Bare = true, LabelText = a.Name }, new Sub(new T("apps.blocked_line")));
        else if (a.DailyTokens is { } limit and > 0)
        {
            var share = (int)Math.Min(100, r.DayUsed * 100 / limit);
            sub = new Seq(new Meter(share, 100) { Bare = true, LabelText = a.Name, Tone = share >= 80 ? "warn" : "" }, new Sub(new Say("apps.share_today", ("percent", share.ToString()))));
        }
        else sub = new Sub(new Say("apps.tokens_today", ("n", r.DayUsed.ToString())));
        return new ListRow(new Lead("grid"), new Text(a.Name), sub, "/apps/" + a.Id, new Badge(a.Active ? "apps.active" : "apps.blocked", a.Active ? "ok" : "no"));
    }
}
