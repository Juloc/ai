using Base.Ui;

namespace Ai.Overview;

/// <summary>
/// The home of the app: the providers and whether each is on. In A1 (the skeleton) all are off and the card says so; apps, usage and the settings of each provider come in the next steps.
/// </summary>
[Page("/", "ai.read")]
public sealed class OverviewPage(ReadProviders read) : Page
{
    private IReadOnlyList<ProviderRow> _providers = [];

    private static readonly Column<ProviderRow>[] Columns =
    [
        new("overview.col.provider", static (ref Html h, ProviderRow r) => h.T("provider." + r.Kind)),
        new("overview.col.state", static (ref Html h, ProviderRow r) => Badge.Write(ref h, r.Enabled ? "overview.on" : "overview.off", r.Enabled ? "ok" : "neutral")),
    ];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _providers = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("overview.title").Sub("overview.sub");
        page.Add(new Card("overview.providers", new Table<ProviderRow>(_providers, Columns, "overview.empty")));
    }
}
