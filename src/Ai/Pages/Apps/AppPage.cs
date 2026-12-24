using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Apps;

/// <summary>
/// One app: what matters to the owner (a preset), who does which task now, what is released, its pictures and voices, its key and its entry; a blocked app says so at the top. Block or unblock, a new key (shown once, at the top; a step with a step-up), delete (its own question page).
/// The key itself is never shown, only its last four characters. The button pressed is the field <c>do</c>.
/// </summary>
// Budget: a visit reads the app, then what each provider that is on offers and has left (the lists, the key and the prices are cached; the switches, keys and amounts are read per provider and kind).
// A post reads the app and the offer, tries the order and then the confirmed one (4 calls, PERF-02); when it fails the app and the offer are read again.
[Budget(Calls = 6, Trips = 40)]
[Page("/apps/{id:guid}", "ai.read", MaxBody = 8192)]
public sealed class AppPage(ReadApp read, UpdateApp update, WidenApp widen, SetAppMedia setMedia, WidenAppMedia widenMedia, ReadAppModels readModels, SetAppOrder setOrder, WidenAppOrder widenOrder, SetAppActive setActive, UnblockApp unblock, RotateAppKey rotate, TimeProvider time) : Page
{
    /// <summary>The purpose of the steps of <see cref="WidenApp"/>, <see cref="UnblockApp"/>, <see cref="RotateAppKey"/> and <see cref="DeleteApp"/>; the form buttons name it (decision 466).</summary>
    internal const string AppStepUp = "ai.app";

    private AppRow _row = null!;
    private bool _canWrite;
    private bool _open;
    private string? _newKey;
    private AppView _view = null!;

    private static AppModelsAsk Ask(AppRow row) => new(row.App.Allowed, row.App.Sensitive,
        row.Purposes?.Any(p => p.Kind == PurposeRules.Speech) == true, row.Purposes?.Any(p => p.Kind == PurposeRules.Image) == true, row.App.ModelOrder);

    private async ValueTask LoadOfferAsync(PageContext c)
    {
        var offer = await c.Run(readModels, Ask(_row));
        if (!offer.Ok) { c.Fail(offer.Error!); return; }
        _view = new AppView(_row, offer.Value, time.GetUtcNow());
    }

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        _open = c.Query("open") == "1";
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _row = result.Value;
        await LoadOfferAsync(c);
    }

    /// <summary>A press that changes the order: a preset, a provider's switch, its place, or how the order is read. The page stays; a fold press keeps the fold open.</summary>
    private async ValueTask<PageResult> ChangeOrder(PageContext c, FormData form, Guid id)
    {
        var fold = "/apps/" + id + "?open=1#released";
        var step = form.Get("do");
        if (step == "preset")
        {
            var picked = await OrderPost.Save(c, setOrder, widenOrder, new AppOrder(id, [], Candidates.ByOrder, form.Get("preset")));
            return picked.Ok ? PageResult.Redirect("/apps/" + id, "apps.saved") : PageResult.Again(picked.Error!);
        }
        var current = await c.Run(read, id);
        if (!current.Ok) return PageResult.From(current.Error!);
        var app = current.Value.App;
        var order = app.ModelOrder ?? [];
        var provider = form.Get("provider");
        var mode = app.OrderMode;
        string[] next = order;
        if (step == "mode") { mode = form.Get("mode"); if (order.Length == 0) return PageResult.Redirect(fold); }
        else if (step == "move") next = OrderEdit.Move(order, provider, form.Get("dir") == "up");
        else if (form.Get("on") != "1") next = OrderEdit.Without(order, provider);
        else if (!OrderEdit.Providers(order).Contains(provider))
        {
            var offer = await c.Run(readModels, Ask(current.Value));
            if (!offer.Ok) return PageResult.From(offer.Error!);
            if (OrderPresets.ForProvider(provider, offer.Value.All, app.Sensitive, offer.Value.Default) is not { } model) return PageResult.Again(Error.Invalid("preset_empty", "No provider that is on offers a model for this."));
            if (order.Length >= Candidates.MaxOrder) return PageResult.Again(Error.Invalid("order_full", "Five models are the most."));
            next = [.. order, model];
        }
        // nothing changes: an app without an order stays without one
        if (step != "mode" && next.SequenceEqual(order)) return PageResult.Redirect(fold);
        var saved = await OrderPost.Save(c, setOrder, widenOrder, OrderPost.AsSeen(new AppOrder(id, next, mode, Nothing: next.Length == 0), form.Get("seen")));
        return saved.Ok ? PageResult.Redirect(fold, "apps.saved") : PageResult.Again(saved.Error!);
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
            case "preset": case "provider": case "move": case "mode":
                return await ChangeOrder(c, form, id);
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
        if (!a.Active) page.Add(Notice.Warn(new T("apps.blocked_top")));
        if (_newKey is not null)
            page.Add(new Card("apps.key_title", new Muted("apps.key_once"), new CopyText(_newKey, "apps.key_copy")));
        // a refused press says why where it was made
        var step = Form.Value("do");
        var problem = Form.Problem;
        var released = step is "provider" or "move" or "mode";
        var key = new Card("apps.key_card",
            new ProblemNotice(step is "block" or "unblock" ? problem : null),
            new Notice(a.Active ? "ok" : "warn", new T(a.Active ? "apps.active" : "apps.blocked")),
            new El(Tag.P, string.IsNullOrEmpty(a.KeyHint) ? new T("apps.key_none") : new Say("apps.key_hint", ("hint", a.KeyHint))).Class("muted"),
            new El(Tag.P, new Say("apps.used", ("day", _row.DayUsed.ToString()), ("month", _row.MonthUsed.ToString()))).Class("muted"),
            // the actions of the entry's page stand in ONE row, Delete apart at the right (UI-22, decision 486); on a phone the row wraps as a whole. The button of a loosening step is its confirmation (AUTH-15, decision 466): unblocking and a new key ask for the proof, blocking asks for nothing
            _canWrite ? new El(Tag.Div,
                new Form("/apps/" + a.Id, new HiddenField("do", a.Active ? "block" : "unblock"),
                    new Button(a.Active ? "apps.block" : "apps.unblock", a.Active ? ButtonKind.Outline : ButtonKind.Primary) { IconName = a.Active ? "pause" : "play" }) { Layout = "", Confirms = a.Active ? null : AppStepUp },
                new Form("/apps/" + a.Id, new HiddenField("do", "key"), new Button("apps.new_key", ButtonKind.Outline) { IconName = Ic.Key }) { Layout = "", Confirms = AppStepUp },
                new LinkButton("/apps/" + a.Id + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, IconOnly = true, Dialog = true }).Class("form-actions").Class("actions-row") : new Text(""));
        // everything under a new key is one part: a press in it may widen what the entry says, so the entry is written again with it
        var parts = new List<IComponent>();
        if (step == "preset") parts.Add(new ProblemNotice(problem));
        if (a.ModelOrder is { Length: 0 }) parts.Add(Notice.Warn(new El(Tag.B, new T("apps.closed_title")), new Base.Ui.Text(" "), new Say("apps.closed_text", ("name", a.Name))));
        parts.AddRange(PresetsPart.Of(_view, _canWrite));
        parts.AddRange(TasksPart.Of(_view, _canWrite));
        parts.Add(new ReleasedPart(_view, new ProblemNotice(released ? problem : null), _canWrite, _open || released));
        parts.Add(MediaForm.Card(Form, _row, _canWrite));
        parts.Add(key);
        parts.Add(new Card("apps.entry",
            new ProblemNotice(step == "save" ? problem : null),
            _canWrite
                ? new Form("/apps/" + a.Id, [new HiddenField("do", "save"), .. AppForm.Fields(Form, a), new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions")]) { Id = "entry", Confirms = AppStepUp }
                : new El(Tag.P, new T("apps.read_only")).Class("muted")));
        page.Add(new SwapPart("app", [.. parts]));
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
