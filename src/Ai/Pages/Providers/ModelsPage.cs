using Base.Ui;

namespace Ai.Providers;

/// <summary>The models the providers that are on offer, as "provider/model" with the efforts they know; free models (OpenRouter) are marked. A provider that does not answer is named. The call to the providers is an Execute service (kept for a minute).</summary>
// Budget: the service asks the providers (Execute); its own work is not counted (PERF-02).
[Budget(Calls = 3, Trips = 3)]
[Page("/models", "ai.read")]
public sealed class ModelsPage(ReadModels read) : Page
{
    private ModelList _list = new([], [], null);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("models.title").Back("/providers").Layout("columns");
        if (_list.Unavailable.Count > 0) page.Add(new Notice("warn", new Say("models.unavailable", ("list", string.Join(", ", _list.Unavailable)))));
        if (_list.Models.Count == 0) { page.Add(new EmptyState("spark", "models.title", "models.empty")); return; }
        page.Add(new ListCard(null, new RowList([.. _list.Models.Select(m => new ListRow(new Lead("spark"), new Text(m.Id), m.Name.Length > 0 && m.Name != m.Id ? new Sub(new Text(m.Name)) : null, null,
            m.Default ? new Badge("models.default", "ok") : new Text(""), m.Free ? new Badge("models.free", "wait") : new Text("")))])));
    }
}
