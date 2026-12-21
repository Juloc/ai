using Base.Ui;

namespace Ai.Providers;

/// <summary>The models the providers that are on offer, as "provider/model" with the efforts they know; free models (OpenRouter) are marked. A provider that does not answer is named. The call to the providers is an Execute service (kept for a minute).</summary>
// Budget: the service asks the providers (Execute); its own work is not counted (PERF-02).
[Budget(Calls = 3, Trips = 3)]
[Page("/models", "ai.read")]
public sealed class ModelsPage(ReadModels read) : Page
{
    private ModelList _list = new([], [], null);

    private static readonly Column<ModelView>[] Columns =
    [
        new("models.col.id", static (ref Html h, ModelView r) => h.Text(r.Id)),
        new("models.col.name", static (ref Html h, ModelView r) => h.Text(r.Name)) { From = ColumnFrom.M },
        new("models.col.tags", static (ref Html h, ModelView r) => { if (r.Default) Badge.Write(ref h, "models.default", "ok"); if (r.Free) Badge.Write(ref h, "models.free", "neutral"); }),
    ];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("models.title").Back("/providers");
        if (_list.Unavailable.Count > 0) page.Add(new Notice("warn", new Say("models.unavailable", ("list", string.Join(", ", _list.Unavailable)))));
        page.Add(new Card("models.title", new Table<ModelView>(_list.Models, Columns, "models.empty")) { Flush = true });
    }
}
