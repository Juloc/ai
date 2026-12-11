using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Apps;

/// <summary>Makes an app. The key is shown ONCE, on the answer of the post (the page is rendered as the post left it; nothing is kept for a later visit). A step with a step-up (AUTH-15).</summary>
[Page("/apps/new", "ai.write", MaxBody = 8192, KeepOnStepUp = ["name", "allowed", "daily", "monthly", "rate", "fallback"])]
public sealed class AppNewPage(CreateApp create) : Page
{
    private CreatedApp? _created;
    private string _name = "";

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var input = AppForm.Read(form);
        var result = await c.Run(create, input);
        if (!result.Ok) return PageResult.From(result.Error!);
        _created = result.Value; _name = input.Name;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("apps.new").Back("/apps").Layout("narrow stack");
        if (_created is { } made)
        {
            page.Add(new Card("apps.key_title",
                new Muted("apps.key_once"),
                new CopyText(made.Key, "apps.key_copy"),
                new El(Tag.Div, new LinkButton("/apps/" + made.Id, "apps.key_done", ButtonKind.Primary) { IconName = Ic.Check }).Class("form-actions")));
            return;
        }
        page.Add(new Card("apps.new",
            new ProblemNotice(Form.Problem),
            new Form("/apps/new", [.. AppForm.Fields(Form, null), new El(Tag.Div, new Button("apps.create") { IconName = Ic.Plus }).Class("form-actions")]) { Confirms = AppPage.AppStepUp }));
    }
}
