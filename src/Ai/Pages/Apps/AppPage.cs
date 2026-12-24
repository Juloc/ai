using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Apps;

/// <summary>
/// One app: its entry (change it), block or unblock, a new key (shown once, a step with a step-up), delete (its own question page). The key itself is never shown, only its last four characters. The button pressed is the field <c>do</c>.
/// </summary>
// Budget: with a task of each kind and every provider on, a visit reads the app and then asks each provider for its models (the lists are cached, the switches and keys are read per kind): 17 trips measured.
// A failed post adds its own read and write on top, and reads the app and the offer again (4 calls, PERF-02).
[Budget(Calls = 4, Trips = 22)]
[Page("/apps/{id:guid}", "ai.read", MaxBody = 8192)]
public sealed class AppPage(ReadApp read, UpdateApp update, WidenApp widen, SetAppMedia setMedia, WidenAppMedia widenMedia, ReadAppModels readModels, SetAppModels setModels, SetAppActive setActive, UnblockApp unblock, RotateAppKey rotate) : Page
{
    /// <summary>The purpose of the steps of <see cref="WidenApp"/>, <see cref="UnblockApp"/>, <see cref="RotateAppKey"/> and <see cref="DeleteApp"/>; the form buttons name it (decision 466).</summary>
    internal const string AppStepUp = "ai.app";

    private AppRow _row = null!;
    private bool _canWrite;
    private string? _newKey;
    private AppModelsOffer _offer = new([], [], []);

    /// <summary>The models are asked only when the app has tasks, and only the lists of the kinds they use. Without them the choices hold the current model and the app's own.</summary>
    private async ValueTask LoadOfferAsync(PageContext c)
    {
        if (!_canWrite || _row.Purposes is not { Count: > 0 } tasks) return;
        var offer = await c.Run(readModels, new AppModelsAsk(_row.App.Allowed, _row.App.Sensitive,
            tasks.Any(p => p.Kind == PurposeRules.Text), tasks.Any(p => p.Kind == PurposeRules.Speech), tasks.Any(p => p.Kind == PurposeRules.Image), _row.App.ModelOrder));
        if (offer.Ok) _offer = offer.Value;
    }

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _row = result.Value;
        await LoadOfferAsync(c);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("ai.write")) return PageResult.Fail(Error.Forbidden());
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var here = "/apps/" + id;
        switch (form.Get("do"))
        {
            case "save":
            {
                // a change that loosens anything goes to the service that asks for the proof; the plain one refuses it again by itself
                var input = AppForm.Read(form);
                var current = await c.Run(read, id);
                if (!current.Ok) return PageResult.From(current.Error!);
                var saved = AppRules.Widens(current.Value.App, input) ? await c.Run(widen, new AppChange(id, input)) : await c.Run(update, new AppChange(id, input));
                return saved.Ok ? PageResult.Redirect(here, "apps.saved") : PageResult.From(saved.Error!);
            }
            case "media":
            {
                // like "save": what loosens either kind goes to the service that asks for the proof
                var input = MediaForm.Read(id, form);
                var current = await c.Run(read, id);
                if (!current.Ok) return PageResult.From(current.Error!);
                var saved = AppMediaWrite.Widens(current.Value.App, input) ? await c.Run(widenMedia, input) : await c.Run(setMedia, input);
                return saved.Ok ? PageResult.Redirect(here, "apps.saved") : PageResult.From(saved.Error!);
            }
            case "models":
            {
                var current = await c.Run(read, id);
                if (!current.Ok) return PageResult.From(current.Error!);
                // only the tasks the form held: one the app reported meanwhile stays as it is
                var choices = current.Value.Purposes!.Where(p => form.GetAll(ModelsForm.Field(p)).Count > 0).Select(p => new PurposeChoice(p.Key, form.Get(ModelsForm.Field(p)))).ToArray();
                var saved = await c.Run(setModels, new AppModels(id, choices));
                return saved.Ok ? PageResult.Redirect(here, "apps.saved") : PageResult.From(saved.Error!);
            }
            case "block": case "unblock":
            {
                var on = form.Get("do") == "unblock";
                var saved = on ? await c.Run(unblock, new AppActive(id, true)) : await c.Run(setActive, new AppActive(id, false));
                return saved.Ok ? PageResult.Redirect(here, "apps.saved") : PageResult.Again(saved.Error!);
            }
            case "key":
            {
                var made = await c.Run(rotate, id);
                if (!made.Ok) return PageResult.From(made.Error!);
                _newKey = made.Value.Key;
                // shown as the post left it: the app is read again for the page, the key is in the field of the page and nowhere else
                var again = await c.Run(read, id);
                if (!again.Ok) return PageResult.Fail(again.Error!);
                _row = again.Value; _canWrite = true;
                await LoadOfferAsync(c);
                return PageResult.Render();
            }
            default: return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        }
    }

    public override void Define(PageBody page)
    {
        var a = _row.App;
        page.TitleOf(a.Name).Back("/apps").Layout("narrow stack");
        if (_newKey is not null)
            page.Add(new Card("apps.key_title", new Muted("apps.key_once"), new CopyText(_newKey, "apps.key_copy")));
        page.Add(new Card("apps.key_card",
            new Notice(a.Active ? "ok" : "warn", new T(a.Active ? "apps.active" : "apps.blocked")),
            new El(Tag.P, string.IsNullOrEmpty(a.KeyHint) ? new T("apps.key_none") : new Say("apps.key_hint", ("hint", a.KeyHint))).Class("muted"),
            new El(Tag.P, new Say("apps.used", ("day", _row.DayUsed.ToString()), ("month", _row.MonthUsed.ToString()))).Class("muted"),
            // the actions of the entry's page stand in ONE row, Delete apart at the right (UI-22, decision 486); on a phone the row wraps as a whole. The button of a loosening step is its confirmation (AUTH-15, decision 466): unblocking and a new key ask for the proof, blocking asks for nothing
            _canWrite ? new El(Tag.Div,
                new Form("/apps/" + a.Id, new HiddenField("do", a.Active ? "block" : "unblock"),
                    new Button(a.Active ? "apps.block" : "apps.unblock", a.Active ? ButtonKind.Outline : ButtonKind.Primary) { IconName = a.Active ? "pause" : "play" }) { Layout = "", Confirms = a.Active ? null : AppStepUp },
                new Form("/apps/" + a.Id, new HiddenField("do", "key"), new Button("apps.new_key", ButtonKind.Outline) { IconName = Ic.Key }) { Layout = "", Confirms = AppStepUp },
                new LinkButton("/apps/" + a.Id + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, IconOnly = true, Dialog = true }).Class("form-actions").Class("actions-row") : new Text("")));
        page.Add(MediaForm.Card(Form, _row, _canWrite));
        if (_row.Purposes is { Count: > 0 }) page.Add(ModelsForm.Card(Form, _row, _offer, _canWrite));
        page.Add(new Card("apps.entry",
            new ProblemNotice(Form.Value("do") == "save" ? Form.Problem : null),
            _canWrite
                ? new Form("/apps/" + a.Id, [new HiddenField("do", "save"), .. AppForm.Fields(Form, a), new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions")]) { Id = "entry", Confirms = AppStepUp }
                : new El(Tag.P, new T("apps.read_only")).Class("muted")));
    }
}

/// <summary>The question before an app is deleted for good with its usage: a small dialog over the app's page (decisions 483, 485; with script, else a page). Deleting cannot be undone (it revokes the key), so it is asked, not binned. A step with a step-up (AUTH-15).</summary>
[Page("/apps/{id:guid}/delete", "ai.write", MaxBody = 4096)]
public sealed class AppDeletePage(ReadApp read, DeleteApp delete) : Page
{
    private AiApp _app = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _app = result.Value.App;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, c.RouteGuid("id") ?? Guid.Empty);
        return done.Ok ? PageResult.Redirect("/apps", "apps.deleted") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.TitleOf(_app.Name).AddDialog(new Confirm("apps.delete_title", "apps.delete_text", "name", _app.Name, "common.delete_for_good", $"/apps/{_app.Id}/delete", $"/apps/{_app.Id}") { IconName = Ic.Trash, TitleValues = [("name", _app.Name)], Fields = [(Base.Service.StepUpRule.ButtonField, AppPage.AppStepUp)] });
}
