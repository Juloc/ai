using Base.Ui;

namespace Ai.Overview;

/// <summary>The home of the app: whether the AI is on, and each provider with its switch. Reads one service (one statement batch); nothing asks a provider here.</summary>
[Page("/", "ai.read")]
public sealed class OverviewPage(ReadAiOverview read, ReadAiTotals readTotals) : Page
{
    private AiOverview _view = null!;
    private AiTotals _totals = new(0, 0, 0, 0);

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
    }

    public override void Define(PageBody page)
    {
        page.Title("overview.title").Sub("overview.sub");
        page.Add(new Notice(_view.Settings.Enabled ? "ok" : "warn", new T(_view.Settings.Enabled ? "overview.ai_on" : "overview.ai_off"), new Text(" "), new El(Tag.A, new T("overview.manage")).Set(Attr.Href, "/providers")));
        page.Add(new NumberTrio(
            new TrioItem(new Count(_totals.TokensToday), new T("overview.tokens_today"), "/usage"),
            new TrioItem(new Count(_totals.TokensMonth), new T("overview.tokens_month"), "/usage"),
            new TrioItem(new Count(_totals.ActiveApps), new T("overview.apps_active"), "/apps"),
            new TrioItem(new Count(_totals.WaitingRequests), new T("overview.requests_waiting"), "/mcp")));
        page.Add(new Card("overview.providers", new Table<ProviderView>(_view.Providers, Columns, "overview.empty")));
    }
}

/// <summary>A whole number, written the way the person's language writes it (a thousands separator).</summary>
file sealed class Count(long value) : IComponent
{
    public void Write(ref Html h) => h.Num(value, 0);
}
