using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Memory;

/// <summary>
/// "Was ich über dich weiß" (docs/MEMORY-PLAN.md, the owner's mockup of 13 Dec): what the AI keeps about the signed-in person, in four cards (goals, facts, preferences, patterns), the switch "Gedächtnis benutzen" and "Alles löschen". A line is
/// changed in place (the pencil leads to <c>/memory?edit={id}</c>, which shows that one line as a form: it works without script), deleted at once with an Undo toast. Only the person's own lines: every service names the person (DATA-03), an
/// administrator has no way in. Permission <c>ai.chat</c>.
/// </summary>
// Budget: one service for the switch and the lines (one batch, one trip).
[Page("/memory", "ai.chat", MaxBody = 4096)]
public sealed class MemoryPage(ReadMemory read, SetMemoryUse setUse, EditMemory edit) : Page
{
    private MemoryView _view = new(true, []);
    private Guid? _editing;

    public override async ValueTask Load(PageContext c)
    {
        _editing = Guid.TryParse(c.Query("edit"), out var id) ? id : null;
        var result = await c.Run(read, new None());
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        switch (form.Get("do"))
        {
            case "use":
            {
                var done = await c.Run(setUse, form.Get("use") == "1");
                return done.Ok ? PageResult.Redirect("/memory", "memory.use_saved") : PageResult.From(done.Error!);
            }
            case "save":
            {
                var id = Guid.TryParse(form.Get("id"), out var parsed) ? parsed : Guid.Empty;
                var done = await c.Run(edit, new MemoryEdit(id, form.Get("text")));
                if (done.Ok) return PageResult.Redirect("/memory", "memory.edited", action: new HintAction($"/memory/{id}/revert", "common.undo", Post: true));
                if (done.Error!.Fields is { Count: > 0 })
                {
                    // a wrong text: the same page again with the line still open and the problem at its field
                    _editing = id;
                    var again = await c.Run(read, new None());
                    if (again.Ok) _view = again.Value;
                    return PageResult.ShowAgain(done.Error!);
                }
                return PageResult.From(done.Error!);
            }
            default: return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        }
    }

    private static string Icon(string kind) => kind switch { "goal" => Ic.Star, "fact" => Ic.Info, "preference" => "heart", _ => Ic.Activity };

    private static string? Tone(string kind) => kind switch { "fact" => "f", "preference" => "d", "pattern" => "c", _ => null };

    public override void Define(PageBody page)
    {
        page.Title("memory.title").Back("/settings");
        page.Add(new ActionBar(null, null,
            new LinkButton("/memory/new", "memory.new", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true },
            new LinkButton("/memory/download", "memory.download", ButtonKind.Quiet) { IconName = "download" }) { Pill = true, InHeadWide = true });
        // the switch: a one-switch form; the script (MemoryPage.js) sends it when the switch moves, without script the button is there (PAGE-01)
        page.Add(new Card(null, new Form("/memory", new HiddenField("do", "use"), new FormSwitch("use", "memory.use", Form, _view.Use, "memory.use_hint"),
            new El(Tag.Div, new Button("common.save", ButtonKind.Outline) { IconName = Ic.Check }).Class("form-actions").Class("memory-use-save")) { Layout = "" }));
        if (_view.Lines.Count == 0)
        {
            page.Add(new Card(null, new EmptyState(Ic.Memory, "memory.empty.title", "memory.empty.text", "/memory/new", "memory.new")));
            return;
        }
        foreach (var kind in MemoryRules.Kinds)
        {
            var mine = _view.Lines.Where(l => l.Kind == kind).ToList();
            if (mine.Count == 0) continue;
            page.Add(new Card("memory.kind." + kind, new Muted("memory.kind." + kind + "_hint"), new RowList(mine.Select(l => (IComponent)(l.Id == _editing ? EditRow(l) : LineRow(l))))));
        }
        page.Add(new DeleteRow("/memory/clear", "memory.clear", "memory.clear_hint"));
    }

    private IComponent LineRow(MemoryLine l) =>
        new ListRow(new Lead(Icon(l.Kind), Tone(l.Kind)), new Text(l.Text), Source(l),
            new El(Tag.Span,
                new LinkButton("/memory?edit=" + l.Id, "memory.edit_line", ButtonKind.Quiet) { IconName = Ic.Edit, IconOnly = true },
                new El(Tag.Span, new Form($"/memory/{l.Id}/delete", new Button("memory.delete_line", ButtonKind.Quiet) { IconName = Ic.Trash, IconOnly = true }) { Layout = "" }).Class("mem-del")).Class("row-end"));

    /// <summary>"Aus dem Chat „…“", "Aus einem Chat" (its chat is gone) or "Von dir geschrieben".</summary>
    private static IComponent Source(MemoryLine l) =>
        l.Source is { Length: > 0 } title ? new Say("memory.source_chat", ("title", title)) : new T(l.FromChat ? "memory.source_gone" : "memory.source_you");

    /// <summary>The line that is being changed: one field with its own Save and Cancel (one value, in place).</summary>
    private IComponent EditRow(MemoryLine l)
    {
        const string id = "memory-edit";
        return new ListRow(new Lead(Ic.Edit), new El(Tag.Span,
            new ProblemNotice(Form.Value("do") == "save" ? Form.Problem : null),
            new Form("/memory", new HiddenField("do", "save"), new HiddenField("id", l.Id.ToString()),
                new FormControl("text", "memory.field.edit", Form, ControlKind.Text, MemoryRules.MaxText, l.Text).Required().Autofocus().Hint("memory.field.hint", ("n", MemoryRules.MaxText)),
                new El(Tag.Div,
                    new Button("common.save") { IconName = Ic.Check },
                    new LinkButton("/memory", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("form-actions")) { Id = id, Layout = "" }).Class("memory-edit"), null);
    }
}

/// <summary>"+ Neu": the kind and one line, as a dialog over the page (it is its own page without script).</summary>
[Page("/memory/new", "ai.chat", MaxBody = 4096)]
public sealed class MemoryNewPage(AddMemory add) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(add, new MemoryInput(form.Get("kind"), form.Get("text")));
        return done.Ok ? PageResult.Redirect("/memory", "memory.added") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "memory-new";
        page.Title("memory.new_title").AddDialog(new DialogCard("memory.new_title", "/memory",
            [
                new ProblemNotice(Form.Problem),
                new Form("/memory/new",
                    new FormSelect("kind", "memory.field.kind", Form, [.. MemoryRules.Kinds.Select(k => new Choice(k, "memory.kind_one." + k))], "goal"),
                    new FormControl("text", "memory.field.text", Form, ControlKind.Text, MemoryRules.MaxText).Required().Autofocus().Hint("memory.field.hint", ("n", MemoryRules.MaxText))) { Id = id },
            ],
            [], [new LinkButton("/memory", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }], 's'));
    }
}

/// <summary>A line goes into the bin at once, no question (it can be undone): the toast says so, with Undo. Only the person's own line; anything else is a 404. It takes no get.</summary>
[Page("/memory/{id:guid}/delete", "ai.chat", PostOnly = true, MaxBody = 4096)]
public sealed class MemoryDeletePage(DeleteMemory delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(delete, id);
        return done.Ok ? PageResult.Redirect("/memory", "memory.deleted", action: new HintAction($"/memory/{id}/undo", "common.undo", Post: true)) : PageResult.From(done.Error!);
    }
}

/// <summary>The Undo of a delete: only the person's own line, only within 30 days; anything else is a 404. It takes no get.</summary>
[Page("/memory/{id:guid}/undo", "ai.chat", PostOnly = true, MaxBody = 4096)]
public sealed class MemoryUndoPage(RestoreMemory restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(restore, c.RouteGuid("id") ?? Guid.Empty);
        return done.Ok ? PageResult.Redirect("/memory", "memory.restored") : PageResult.From(done.Error!);
    }
}

/// <summary>The Undo of an edit: the text before the last change comes back.</summary>
[Page("/memory/{id:guid}/revert", "ai.chat", PostOnly = true, MaxBody = 4096)]
public sealed class MemoryRevertPage(RevertMemory revert) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(revert, c.RouteGuid("id") ?? Guid.Empty);
        return done.Ok ? PageResult.Redirect("/memory", "memory.reverted") : PageResult.From(done.Error!);
    }
}

/// <summary>
/// "Alles löschen": the question (a confirm dialog, because after 30 days there is no way back), then every line goes into the bin at once; the toast has Undo for that moment. Only the person's own lines.
/// </summary>
[Page("/memory/clear", "ai.chat", MaxBody = 4096)]
public sealed class MemoryClearPage(ClearMemory clear) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(clear, new None());
        return done.Ok ? PageResult.Redirect("/memory", "memory.cleared", action: new HintAction("/memory/restore?at=" + done.Value, "common.undo", Post: true)) : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("memory.clear_title").AddDialog(new Confirm("memory.clear_title", "memory.clear_question", null, null, "memory.clear_confirm", "/memory/clear", "/memory") { IconName = Ic.Trash });
}

/// <summary>The Undo of "Alles löschen": the lines that went in at that moment (the number in the address) come back. It takes no get.</summary>
[Page("/memory/restore", "ai.chat", PostOnly = true, MaxBody = 4096)]
public sealed class MemoryRestoreAllPage(RestoreAllMemory restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!long.TryParse(c.Query("at"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var at) || at > 253402300799000000) return PageResult.Fail(Error.NotFound());
        var done = await c.Run(restore, at);
        return done.Ok ? PageResult.Redirect("/memory", "memory.restored_all") : PageResult.From(done.Error!);
    }
}
