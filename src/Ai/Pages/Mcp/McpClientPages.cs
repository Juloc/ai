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
        page.Add(new Card("mcp.new",
            new ProblemNotice(Form.Problem),
            new Form("/mcp/new",
                new FormControl("name", "mcp.name", Form, maxLength: McpRules.MaxNameLength).Required().Hints("off").Raw(),
                new FormControl("expires", "mcp.expires", Form, ControlKind.Date).Hint("mcp.expires_hint"),
                new El(Tag.Div, new Button("mcp.create")).Class("form-actions"))));
    }
}

/// <summary>One client: its state, block or unblock (a step-up), a new key (shown once, a step-up), delete (its own question page), and its newest calls.</summary>
[Page("/mcp/{id:guid}", "ai.read", MaxBody = 4096)]
public sealed class McpClientPage(ReadMcpClient read, BlockMcpClient block, UnblockMcpClient unblock, RekeyMcpClient rekey) : Page
{
    private McpClientView _view = null!;
    private bool _canWrite;
    private string? _newKey;

    private static readonly Column<McpCall>[] CallColumns =
    [
        new("mcp.col.at", static (ref Html h, McpCall r) => h.At(r.At)),
        new("mcp.col.tool", static (ref Html h, McpCall r) => h.Text(r.Tool)),
        new("mcp.col.result", static (ref Html h, McpCall r) => h.Text(r.Result)),
    ];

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
        page.Add(new Card("mcp.client_card",
            new Notice(k.Active ? "ok" : "warn", new T(k.Active ? "apps.active" : "apps.blocked")),
            new El(Tag.P, new Say("apps.key_hint", ("hint", k.KeyHint))).Class("muted"),
            new El(Tag.P, k.ExpiresAt is { } e ? new Say("mcp.ends", ("when", e.ToString("yyyy-MM-dd"))) : new T("mcp.no_end")).Class("muted"),
            _canWrite ? new Form("/mcp/" + k.Id, new HiddenField("do", k.Active ? "block" : "unblock"),
                new El(Tag.Div, new Button(k.Active ? "apps.block" : "apps.unblock", k.Active ? ButtonKind.Outline : ButtonKind.Primary), new LinkButton("/mcp/" + k.Id + "/delete", "common.delete", ButtonKind.QuietDanger)).Class("form-actions")) : new Text(""),
            _canWrite ? new Form("/mcp/" + k.Id, new HiddenField("do", "key"), new El(Tag.Div, new Button("apps.new_key", ButtonKind.Outline)).Class("form-actions")) : new Text("")));
        page.Add(new Card("mcp.calls", new Table<McpCall>(_view.Calls, CallColumns, "mcp.calls_empty")));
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

/// <summary>
/// The way back from JulOS ("Connect with JulOS"): takes the step (state, this session, once, 10 minutes), checks iss, exchanges the code and keeps the key sealed (<see cref="CompleteJulosLink"/>). STOPGAP until base 1.1's asking half (CODE-07, C-14).
/// The exchange happens in Load because the browser arrives with a GET; it is protected by the state (not guessable, once, bound to the session).
/// </summary>
// Budget: the exchange calls JulOS (an Execute service; its own work is not counted, PERF-02).
[Budget(Calls = 3, Trips = 3)]
[Page(StartJulosLink.ReturnPath, "ai.write")]
public sealed class McpSourceReturnPage(CompleteJulosLink complete) : Page
{
    private string? _problem;
    private bool _ok;

    public override async ValueTask Load(PageContext c)
    {
        // a value given twice counts as not given
        string? One(string name) => c.Request.Query.TryGetValue(name, out var v) && v.Count == 1 ? v[0] : null;
        var done = await c.Run(complete, new JulosLinkReturn(One("state"), One("iss"), One("code"), One("error")));
        if (!done.Ok) { c.Fail(done.Error!); return; }
        _problem = done.Value;
        _ok = done.Value is null;
    }

    public override void Define(PageBody page)
    {
        page.Title("mcp.source").Back("/mcp").Layout("narrow stack");
        page.Add(new Card("mcp.source", _ok ? new Notice("ok", new T("mcp.linked_ok")) : new Notice("warn", new Text(_problem ?? "")),
            new El(Tag.P, new LinkButton("/mcp", "mcp.back", ButtonKind.Primary)).Class("form-actions")));
    }
}
