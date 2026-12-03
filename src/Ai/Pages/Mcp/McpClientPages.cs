using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Mcp;

/// <summary>Makes a client. The key is shown ONCE, on the answer of the post (nothing is kept for a later visit). A step with a step-up (AUTH-15).</summary>
[Page("/mcp/new", "ai.write", MaxBody = 4096, KeepOnStepUp = ["name", "expires"])]
public sealed class McpNewPage(CreateMcpClient create) : Page
{
    private CreatedMcpClient? _created;

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        DateTimeOffset? expires = null;
        if (form.Get("expires").Trim() is { Length: > 0 } text)
        {
            if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return PageResult.ShowAgain(new Error(ErrorKind.Invalid, "invalid", "Please check the marked fields.", new Dictionary<string, string> { ["expires"] = "invalid" }));
            expires = new DateTimeOffset(day.ToDateTime(new TimeOnly(23, 59, 59)), TimeSpan.Zero);         // the end of that day, UTC
        }
        var result = await c.Run(create, new NewMcpClient(form.Get("name").Trim(), expires));
        if (!result.Ok) return PageResult.From(result.Error!);
        _created = result.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("mcp.new").Back("/mcp").Layout("narrow stack");
        if (_created is { } made)
        {
            page.Add(new Card("mcp.key_title", new Muted("mcp.key_once"), new CopyText(made.Key, "apps.key_copy"),
                new El(Tag.Div, new LinkButton("/mcp/" + made.Id, "apps.key_done", ButtonKind.Primary)).Class("form-actions")));
            return;
        }
        page.Add(new ProblemNotice(Form.Problem));
        page.Add(new Form("/mcp/new",
            new Card(null,
                new FormControl("name", "mcp.name", Form, maxLength: McpRules.MaxNameLength).Required().Hints("off").Raw(),
                new FormControl("expires", "mcp.expires", Form, ControlKind.Date).Hint("mcp.expires_hint")),
            new El(Tag.Div, new Button("mcp.create")).Class("form-actions")));
    }
}

/// <summary>One client: its state, block or unblock (a step-up), a new key (shown once, a step-up), delete (its own question page), and its newest calls.</summary>
[Page("/mcp/{id:guid}", "ai.read", MaxBody = 4096)]
public sealed class McpClientPage(ReadMcpClient read, BlockMcpClient block, UnblockMcpClient unblock, RekeyMcpClient rekey) : Page
{
    private McpClientView _view = null!;
    private bool _canWrite;
    private string? _newKey;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("ai.write")) return PageResult.Fail(Error.Forbidden());
        var id = c.RouteGuid("id") ?? Guid.Empty; var here = "/mcp/" + id;
        switch (form.Get("do"))
        {
            case "block": { var done = await c.Run(block, id); return done.Ok ? PageResult.Redirect(here, "mcp.saved") : PageResult.From(done.Error!); }
            case "unblock": { var done = await c.Run(unblock, id); return done.Ok ? PageResult.Redirect(here, "mcp.saved") : PageResult.From(done.Error!); }
            case "key":
            {
                var made = await c.Run(rekey, id);
                if (!made.Ok) return PageResult.From(made.Error!);
                _newKey = made.Value.Key;
                var again = await c.Run(read, id);
                if (!again.Ok) return PageResult.Fail(again.Error!);
                _view = again.Value; _canWrite = true;
                return PageResult.Render();
            }
            default: return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        }
    }

    public override void Define(PageBody page)
    {
        var k = _view.Client;
        page.TitleOf(k.Name).Back("/mcp").Layout("narrow stack");
        if (_newKey is not null) page.Add(new Card("mcp.key_title", new Muted("mcp.key_once"), new CopyText(_newKey, "apps.key_copy")));
        page.Add(new El(Tag.P, new Badge(k.Active ? "apps.active" : "apps.blocked", k.Active ? "ok" : "no"), new Text(" "), new Say("apps.key_hint", ("hint", k.KeyHint)), new Text(" "),
            k.ExpiresAt is { } e ? new Say("mcp.ends", ("when", e.ToString("yyyy-MM-dd"))) : new T("mcp.no_end")).Class("muted"));
        if (_canWrite)
            page.Add(new Form("/mcp/" + k.Id, new ChipRow(
                new ChipButton(k.Active ? "apps.block" : "apps.unblock", "do", k.Active ? "block" : "unblock"),
                new ChipButton("apps.new_key", "do", "key", Ic.Key))));
        page.Add(_view.Calls.Count == 0 ? new Card("mcp.calls", new Muted("mcp.calls_empty")) : new ListCard("mcp.calls", new RowList([.. _view.Calls.Select(McpPage.CallRow)])));
        if (_canWrite) page.Add(new DelRow("/mcp/" + k.Id + "/delete", "mcp.delete_row", "mcp.delete_row_sub"));
    }
}

/// <summary>The question before a client is deleted (DIALOG-01); its lines stay in the history by name.</summary>
[Page("/mcp/{id:guid}/delete", "ai.write", MaxBody = 4096)]
public sealed class McpClientDeletePage(ReadMcpClient read, DeleteMcpClient delete) : Page
{
    private McpClient _client = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _client = result.Value.Client;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, c.RouteGuid("id") ?? Guid.Empty);
        return done.Ok ? PageResult.Redirect("/mcp", "mcp.deleted") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("mcp.delete_title").AddDialog(new Confirm("mcp.delete_title", "mcp.delete_text", "name", _client.Name, "common.delete", $"/mcp/{_client.Id}/delete", $"/mcp/{_client.Id}") { IconName = Ic.Trash });
}
