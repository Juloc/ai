using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Providers;

/// <summary>
/// The models the providers that are on offer, as "provider/model": search, "nur Gratis", the efforts and prices they know, and a star per row that marks a favourite of the person (favourites stand first, here and in every model choice).
/// Free models (OpenRouter) are marked. A provider that does not answer is named. The call to the providers is an Execute service (kept for a minute).
/// </summary>
// Budget: the service asks the providers (Execute); its own work is not counted (PERF-02). 50 rows a page, so the page stays small with hundreds of models.
[Budget(Calls = 3, Trips = 4, Kb = 150)]      // the one more trip reads the person's stars and last used models
[Page("/models", "ai.read", MaxBody = 4096)]
public sealed class ModelsPage(ReadModels read, SetModelFavorite setFavorite) : Page
{
    public const int PerPage = 50;
    private ModelList _list = new([], [], null);
    private string _query = "";
    private bool _onlyFree, _canMark;
    private string? _after;

    public override async ValueTask Load(PageContext c)
    {
        _query = (c.Query("q") ?? "").Trim();
        _onlyFree = c.Query("free") == "1";
        _after = c.Query("after");
        _canMark = c.Allows("ai.chat");
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(setFavorite, new ModelFavorite(form.Get("model"), form.Get("on") == "1"));
        return done.Ok ? PageResult.Redirect(Address(form.Get("q"), form.Get("free") == "1", null)) : PageResult.From(done.Error!);
    }

    private static string Address(string query, bool onlyFree, string? after)
    {
        var parts = new List<string>(3);
        if (query.Length > 0) parts.Add("q=" + Uri.EscapeDataString(query));
        if (onlyFree) parts.Add("free=1");
        if (after is not null) parts.Add("after=" + Uri.EscapeDataString(after));
        return parts.Count == 0 ? "/models" : "/models?" + string.Join('&', parts);
    }

    public override void Define(PageBody page)
    {
        page.Title("models.title").Back("/providers");
        if (_list.Unavailable.Count > 0) page.Add(new Notice("warn", new Say("models.unavailable", ("list", string.Join(", ", _list.Unavailable)))));
        var favorites = _list.Favorites.ToHashSet(StringComparer.Ordinal);
        var shown = _list.Models
            .Where(m => !_onlyFree || m.Free)
            .Where(m => _query.Length == 0 || m.Id.Contains(_query, StringComparison.OrdinalIgnoreCase) || m.Name.Contains(_query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => favorites.Contains(m.Id)).ThenBy(m => m.Id, StringComparer.Ordinal).ToList();
        var from = _after is null ? 0 : shown.FindIndex(m => m.Id == _after) + 1;
        var rows = shown.Skip(from).Take(PerPage).ToList();
        var more = from + rows.Count < shown.Count ? Address(_query, _onlyFree, rows[^1].Id) : null;

        page.Add(new Card(null,
            new Form("/models", new HiddenField("free", _onlyFree ? "1" : "0"),
                new FormControl("q", "models.search", Form, ControlKind.Text, maxLength: 80, start: _query),
                new El(Tag.Div, new Button("models.search_go", ButtonKind.Outline) { IconName = Ic.Search }).Class("cluster").Class("end")) { Get = true },
            new Chips("models.filter", new Chip(Address(_query, false, null), "models.all", On: !_onlyFree), new Chip(Address(_query, true, null), "models.only_free", On: _onlyFree)) { Wrap = true }));

        var table = new Table<ModelView>(rows, Columns(), _list.Models.Count == 0 ? "models.empty" : "models.none_found")
        {
            Actions = _canMark ? (ref Html h, ModelView r) => Star(ref h, r, favorites.Contains(r.Id)) : null,
            ShowActionsOnPhone = true,
        };
        page.Add(new Card("models.title", table, new Pager(more)) { Flush = true });
    }

    private void Star(ref Html h, ModelView m, bool marked) =>
        new PostButton("/models", marked ? "models.unstar" : "models.star")
        {
            IconName = Ic.Star, IconOnly = true, Kind = marked ? ButtonKind.Primary : ButtonKind.Quiet,
            Fields = [("model", m.Id), ("on", marked ? "0" : "1"), ("q", _query), ("free", _onlyFree ? "1" : "0")],
        }.Write(ref h);

    private static Column<ModelView>[] Columns() =>
    [
        new("models.col.name", static (ref Html h, ModelView r) => h.Text(ModelPicker.Label(r, false))),
        new("models.col.id", static (ref Html h, ModelView r) => h.Text(r.Id)) { From = ColumnFrom.M },
        new("models.col.tags", static (ref Html h, ModelView r) => { if (r.Default) Badge.Write(ref h, "models.default", "ok"); if (r.Free) Badge.Write(ref h, "models.free", "neutral"); }),
    ];
}
