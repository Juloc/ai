using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Apps;

/// <summary>
/// The sheet of one task (a dialog over the app's page; without script a page of its own): automatic, or one of the models the task may have. A press saves and leads back.
/// </summary>
[Budget(Calls = 4, Trips = 22)]
[Page("/apps/{id:guid}/task/{key}", "ai.write", MaxBody = 4096)]
public sealed class AppTaskPage(ReadApp read, ReadAppModels readModels, SetAppModels setModels, TimeProvider time, TextCatalog texts) : Page
{
    private AppView _view = null!;
    private AppPurpose _task = null!;
    private string _title = "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        var row = result.Value;
        var key = c.Route("key");
        if (row.Purposes?.FirstOrDefault(p => p.Key == key) is not { } task) { c.Fail(Error.NotFound()); return; }
        _task = task;
        // a phone shows the sheet as a page with its title in the bar, so the bar names the task, in the language the page is written in
        _title = texts.For(c.Caller?.Language, c.Request.Headers.AcceptLanguage).Language == "de" ? task.NameDe : task.NameEn;
        var offer = await c.Run(readModels, new AppModelsAsk(row.App.Allowed, row.App.Sensitive, task.Kind == PurposeRules.Speech, task.Kind == PurposeRules.Image, row.App.ModelOrder));
        if (!offer.Ok) { c.Fail(offer.Error!); return; }
        _view = new AppView(row, offer.Value, time.GetUtcNow());
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var saved = await c.Run(setModels, new AppModels(id, [new PurposeChoice(c.Route("key") ?? "", form.Get("model"))]));
        return saved.Ok ? PageResult.Redirect("/apps/" + id, "apps.saved") : PageResult.Again(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        var app = _view.App;
        var back = "/apps/" + app.Id;
        page.TitleOf(_title).AddDialog(new DialogCard("apps.task_title", back, [new ProblemNotice(Form.Problem), new Choices(_view, _task, $"{back}/task/{_task.Key}")], [],
            [new LinkButton(back, "apps.done", ButtonKind.Primary) { IconName = Ic.Check }]) { TitleValues = [("de", _task.NameDe), ("en", _task.NameEn)] });
    }

    private sealed class Choices(AppView view, AppPurpose task, string here) : IComponent
    {
        public void Write(ref Html h)
        {
            var text = task.Kind == PurposeRules.Text;
            var order = text ? view.App.ModelOrder : null;
            var choice = view.Choice(task);

            string auto;
            if (order is null) auto = h.Plain("apps.now_own");
            else auto = view.Text(null).Model is { } now ? h.Plain("apps.auto_now").Replace("{model}", view.Name(now), StringComparison.Ordinal) : h.Plain("apps.auto_none");
            var rows = new List<IComponent> { new ListRow(new Lead(Ic.Spark), new T("apps.auto"), new Base.Ui.Text(auto), End(choice is null, "")) };

            var models = order?.ToList() ?? (task.Kind switch
            {
                PurposeRules.Speech => view.Offer.Speech.Select(m => m.Id),
                PurposeRules.Image => view.Offer.Image.Select(m => m.Id),
                _ => view.Offer.Text.Select(m => m.Id),
            }).ToList();
            // a choice that is no longer on offer (its provider is away) stays in the list
            if (choice is not null && !models.Contains(choice)) models.Insert(0, choice);
            foreach (var model in models)
            {
                var rest = text ? view.RestOf(model) : Rest.Unknown;
                var says = new List<string> { AppView.Provider(ref h, OrderEdit.Provider(model)) };
                if (AppView.Words(ref h, rest) is { Length: > 0 } left) says.Add(left);
                if (view.Costs(model)) says.Add(h.Plain("apps.costs"));
                rows.Add(new ListRow(AppView.Ring(ref h, rest) ?? new Lead(Ic.Spark), new Base.Ui.Text(view.Name(model)), new Base.Ui.Text(string.Join(" · ", says)), End(choice == model, model)));
            }
            new RowList(rows).Write(ref h);
            if (order is not null) new Muted("apps.only_released").Write(ref h);
        }

        private IComponent End(bool chosen, string model) => chosen ? Badge.Ok("apps.chosen")
            : new Form(here, new HiddenField("model", model), new Button("apps.pick", ButtonKind.Outline)) { Layout = "" };
    }
}

/// <summary>The sheet of one provider's models in the app's order: each can leave, and another one can join. Every press saves at once.</summary>
[Budget(Calls = 5, Trips = 30)]
[Page("/apps/{id:guid}/models/{provider}", "ai.write", MaxBody = 4096)]
public sealed class AppModelsPage(ReadApp read, ReadAppModels readModels, SetAppOrder setOrder, WidenAppOrder widenOrder, TimeProvider time) : Page
{
    private AppView _view = null!;
    private string _provider = "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        var row = result.Value;
        var offer = await c.Run(readModels, new AppModelsAsk(row.App.Allowed, row.App.Sensitive, false, false, row.App.ModelOrder));
        if (!offer.Ok) { c.Fail(offer.Error!); return; }
        _view = new AppView(row, offer.Value, time.GetUtcNow());
        _provider = c.Route("provider") ?? "";
        if (offer.Value.Providers.All(p => p.Id != _provider) && !(row.App.ModelOrder ?? []).Any(m => OrderEdit.Provider(m) == _provider)) c.Fail(Error.NotFound());
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var current = await c.Run(read, id);
        if (!current.Ok) return PageResult.From(current.Error!);
        var order = current.Value.App.ModelOrder ?? [];
        var model = form.Get("model");
        var provider = c.Route("provider") ?? "";
        string[] next;
        if (form.Get("do") == "remove") next = [.. order.Where(m => m != model)];
        else if (model.Length == 0 || OrderEdit.Provider(model) != provider || order.Contains(model)) next = order;
        else if (order.Length >= Candidates.MaxOrder) return PageResult.Again(Error.Invalid("order_full", "Five models are the most."));
        else next = [.. order, model];
        var saved = await OrderPost.Save(c, setOrder, widenOrder, OrderPost.AsSeen(new AppOrder(id, next, current.Value.App.OrderMode, Nothing: next.Length == 0), form.Get("seen")));
        return saved.Ok ? PageResult.Redirect($"/apps/{id}/models/{provider}", "apps.saved") : PageResult.Again(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        var app = _view.App;
        var back = $"/apps/{app.Id}?open=1#released";
        page.Title("provider." + _provider).AddDialog(new DialogCard("provider." + _provider, back, [new ProblemNotice(Form.Problem), new Models(_view, _provider, $"/apps/{app.Id}/models/{_provider}", Form)], [],
            [new LinkButton(back, "apps.done", ButtonKind.Primary) { IconName = Ic.Check }]));
    }

    private sealed class Models(AppView view, string provider, string here, FormState state) : IComponent
    {
        public void Write(ref Html h)
        {
            var order = view.App.ModelOrder ?? [];
            var rows = new List<IComponent>();
            foreach (var model in order.Where(m => OrderEdit.Provider(m) == provider))
            {
                var says = new List<string>();
                if (AppView.Words(ref h, view.RestOf(model)) is { Length: > 0 } left) says.Add(left);
                if (view.Costs(model)) says.Add(h.Plain("apps.costs"));
                rows.Add(new ListRow(null, new Base.Ui.Text(view.Name(model)), says.Count == 0 ? null : new Base.Ui.Text(string.Join(" · ", says)),
                    new Form(here, new HiddenField("do", "remove"), new HiddenField("model", model), new HiddenField("seen", OrderPost.Seen(view.App)), new Button("apps.remove", ButtonKind.Outline) { IconName = Ic.Trash }) { Layout = "", Confirms = AppPage.AppStepUp }));
            }
            if (rows.Count > 0) new RowList(rows).Write(ref h);
            else new Muted("apps.none_released").Write(ref h);

            var more = view.Offer.All.Where(m => m.Provider == provider && !order.Contains(m.Id)).ToList();
            if (more.Count == 0) return;
            if (order.Length >= Candidates.MaxOrder) { new Muted("apps.five").Write(ref h); return; }
            var choices = ModelChoices.Build(ref h, new ModelList(more, [], view.Offer.Default), "", null);
            new Form(here, new HiddenField("do", "add"), new HiddenField("seen", OrderPost.Seen(view.App)),
                new FormSelect("model", "apps.add_model", state, choices) { Search = true },
                new El(Tag.Div, new Button("apps.add", ButtonKind.Primary) { IconName = Ic.Plus }).Class("cluster").Class("end")) { Confirms = AppPage.AppStepUp }.Write(ref h);
        }
    }
}
