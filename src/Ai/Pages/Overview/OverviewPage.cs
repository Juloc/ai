using Base.Ui;

namespace Ai.Overview;

/// <summary>
/// The home of the app: a card with whether the AI is on and what was used today, and each provider as a row. Reads three services (one statement batch each); nothing asks a provider here.
/// </summary>
[Page("/", "ai.read")]
public sealed class OverviewPage(ReadAiOverview read, ReadApps readApps, ReadUsage readUsage) : Page
{
    private AiOverview _view = null!;
    private int _apps;
    private long _tokensToday, _tokensMonth;
    private int _callsToday;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var apps = await c.Run(readApps, default);
        if (!apps.Ok) { c.Fail(apps.Error!); return; }
        _apps = apps.Value.Count;
        _tokensToday = apps.Value.Sum(a => a.DayUsed);
        _tokensMonth = apps.Value.Sum(a => a.MonthUsed);
        var usage = await c.Run(readUsage, 1);
        if (!usage.Ok) { c.Fail(usage.Error!); return; }
        _callsToday = usage.Value.Rows.Sum(r => r.Requests);
    }

    public override void Define(PageBody page)
    {
        page.Title("overview.title").Layout("columns");
        var on = _view.Settings.Enabled;
        page.Add(new HeroCard(new Badge(on ? "overview.ai_on" : "overview.ai_off", on ? "ok" : "no"),
            new Say("overview.line", ("apps", _apps.ToString()), ("providers", _view.Providers.Count(p => p.Enabled).ToString())),
            new NumberStrip("overview.numbers",
                new NumberBox("activity", Clamp(_tokensToday), "overview.tokens_today"),
                new NumberBox("activity", _callsToday, "overview.calls_today"),
                new NumberBox("activity", Clamp(_tokensMonth), "overview.tokens_month"))));
        page.Add(new ListCard("overview.providers", new RowList([.. _view.Providers.Select(Row)])));
    }

    private static int Clamp(long n) => (int)Math.Min(n, int.MaxValue);

    private static IComponent Row(ProviderView p)
    {
        var sub = p.Id == "codex" ? "overview.sub.codex" : p.Id == AiRules.FakeId ? "overview.sub.fake" : p.KeySet ? "overview.sub.key" : "overview.sub.no_key";
        var tag = p.Enabled && !p.Trusted ? new Badge("overview.untrusted", "warn") : new Badge(p.Enabled ? "overview.on" : "overview.off", p.Enabled ? "ok" : "no");
        return new ListRow(new Lead("plug"), new T("provider.short." + p.Id), new Sub(new T(sub)), "/providers", tag);
    }
}
