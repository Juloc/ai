using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Overview;

/// <summary>
/// "Morgen- und Abendnotiz" in the personal settings (docs/OVERVIEW-PLAN.md): the switch (off until the person turns it on), the two times of day and the model (only the models of the providers that are on). Saved for the signed-in person only; permission
/// <c>ai.chat</c>. The times are in the person's own time zone (the one they have now is kept with the choice).
/// </summary>
// Budget: the person's choice (one read) and the models (an Execute service that opens its own connection; the list is kept for a minute by the catalogue).
[Budget(Trips = 5)]
[Page("/daily", "ai.chat", MaxBody = 4096)]
public sealed class DailyNotePage(ReadDailyNoteSettings read, ReadChatModels readModels, SaveDailyNote save) : Page
{
    private DailyNotePrefs _prefs = DailyNotePrefs.Default(Guid.Empty);
    private ModelList _models = new([], [], null);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new None());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _prefs = result.Value.Prefs;
        var models = await c.Run(readModels, new None());
        if (models.Ok) _models = models.Value;          // without the models the choice holds the person's own model and "default"
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(save, new DailyNoteSave(form.Get("on") == "1", form.Get("morning"), form.Get("evening"), form.Get("model")));
        if (done.Ok) return PageResult.Redirect("/daily", "daily.saved");
        if (done.Error!.Fields is { Count: > 0 })
        {
            var again = await c.Run(read, new None());
            if (again.Ok) _prefs = again.Value.Prefs;
            var models = await c.Run(readModels, new None());
            if (models.Ok) _models = models.Value;
            return PageResult.ShowAgain(done.Error!);
        }
        return PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("daily.title").Back("/settings");
        page.Add(new Card(null, new Muted("daily.hint"),
            new ProblemNotice(Form.Problem),
            new Form("/daily",
                new FormSwitch("on", "daily.on", Form, _prefs.On, "daily.on_hint"),
                new FormControl("morning", "daily.morning", Form, ControlKind.Time, start: _prefs.Morning.ToString("HH:mm")).Required().Hint("daily.time_hint"),
                new FormControl("evening", "daily.evening", Form, ControlKind.Time, start: _prefs.Evening.ToString("HH:mm")).Required().Hint("daily.evening_hint"),
                new FormSelect("model", "daily.model", Form, ModelChoices(_prefs.Model), _prefs.Model ?? "").Hint("daily.model_hint"),
                new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions"))));
    }

    /// <summary>"Default model" and every model the enabled providers offer (the person's own choice too when its provider is off now, so saving never drops it silently).</summary>
    private Choice[] ModelChoices(string? current)
    {
        var ids = _models.Models.Select(m => m.Id).ToList();
        if (!string.IsNullOrEmpty(current) && !ids.Contains(current)) ids.Insert(0, current);
        return [new("", "daily.model_default"), .. ids.Select(id => new Choice(id, "providers.model", Text: id))];
    }
}

/// <summary>"Im Chat weiterreden": a new chat whose first message is the note of the card. A POST of the card's own form; only the person's own note, anything else is a 404. It takes no get.</summary>
[Page("/daily/{id:guid}/chat", "ai.chat", PostOnly = true, MaxBody = 4096)]
public sealed class DailyNoteChatPage(ContinueDailyNoteInChat go) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(go, new DailyNoteContinue(c.RouteGuid("id") ?? Guid.Empty, form.Get("title")));
        return made.Ok ? PageResult.Redirect("/chat/" + made.Value) : PageResult.From(made.Error!);
    }
}
