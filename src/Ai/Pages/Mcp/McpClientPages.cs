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

/// <summary>
/// One agent: its apps as of its last tool list, the requests that wait for a person (with a cancel for the owner or an administrator; the values of a request are never stored or shown), its newest calls and, at the side, owner, state, key hint and dates.
/// Block or unblock and a new key are steps with their own proof (a new key is shown once); delete has its own question page. An agent without an owner shows a notice and, for an administrator, the button that sets it.
/// </summary>
[Page("/mcp/{id:guid}", "ai.read", MaxBody = 4096)]
public sealed class McpClientPage(ReadMcpClient read, BlockMcpClient block, UnblockMcpClient unblock, RekeyMcpClient rekey, CancelMcpApproval cancel) : Page
{
    private McpClientView _view = null!;
    private bool _canWrite, _admin;
    private string? _newKey;

    private static readonly Column<McpClientApp>[] AppColumns =
    [
        new("mcp.col.app", static (ref Html h, McpClientApp r) => h.Text(r.Name)),
        new("mcp.col.state", static (ref Html h, McpClientApp r) => AppState(ref h, r.State)),
        new("mcp.col.tools", static (ref Html h, McpClientApp r) => { if (r.State == McpClientAppStore.Allowed) h.Text(r.Tools.ToString(System.Globalization.CultureInfo.InvariantCulture)); else h.Text("–"); }) { End = true },
        new("mcp.col.reason", static (ref Html h, McpClientApp r) => h.T(r.Key == McpClientAppStore.JulosKey ? "mcp.reason.julos" : "mcp.reason." + r.State)) { From = ColumnFrom.M },
    ];

    private static void AppState(ref Html h, string state)
    {
        switch (state)
        {
            case McpClientAppStore.Allowed: StateTag.Write(ref h, "ok", Ic.Check, "mcp.app.allowed"); break;
            case McpClientAppStore.Hidden: StateTag.Write(ref h, "no", "eye-off", "mcp.app.hidden"); break;
            default: StateTag.Write(ref h, "gone", Ic.Alert, "mcp.app.unreachable"); break;
        }
    }

    private static readonly Column<McpCall>[] CallColumns =
    [
        new("mcp.col.at", static (ref Html h, McpCall r) => h.At(r.At)),
        new("mcp.col.tool", static (ref Html h, McpCall r) => McpPage.Tool(ref h, r.Tool)),
        new("mcp.col.result", static (ref Html h, McpCall r) => StateTag.Result(ref h, r.Result)),
    ];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        _admin = c.Allows("ai.admin");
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
                _view = again.Value; _canWrite = true; _admin = c.Allows("ai.admin");
                return PageResult.Render();
            }
            case var step when step.StartsWith("cancel:", StringComparison.Ordinal):          // the cancel button of a waiting request carries its id (a row button posts one value)
            {
                var done = await c.Run(cancel, Guid.TryParse(step["cancel:".Length..], out var approval) ? approval : Guid.Empty);
                return done.Ok ? PageResult.Redirect(here, "mcp.saved") : PageResult.From(done.Error!);
            }
            default: return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        }
    }

    private IComponent Step(string value, string labelKey, string icon) =>
        new Form("/mcp/" + _view.Client.Id, new HiddenField("do", value), new Button(labelKey, ButtonKind.Outline) { IconName = icon });

    public override void Define(PageBody page)
    {
        var k = _view.Client;
        page.TitleOf(k.Name).Back("/mcp");
        if (_canWrite)
        {
            page.Action(Step("key", "apps.new_key", Ic.Key));
            page.Action(Step(k.Active ? "block" : "unblock", k.Active ? "apps.block" : "apps.unblock", k.Active ? "pause" : "play"));
            page.Action(new LinkButton("/mcp/" + k.Id + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash });
        }
        var main = new List<IComponent>();
        if (_newKey is not null) main.Add(new Card("mcp.key_title", new Muted("mcp.key_once"), new CopyText(_newKey, "apps.key_copy")));
        if (_view.Owner is null)
        {
            main.Add(new Notice("warn", new T("mcp.owner_missing"), _admin && _canWrite ? new El(Tag.P, new LinkButton("/mcp/" + k.Id + "/owner", "mcp.owner_set", ButtonKind.Primary) { IconName = Ic.User }).Class("form-actions") : new Text("")));
        }
        main.Add(new Card("mcp.apps", new Muted(_view.Owner is null ? "mcp.apps_hint_none" : "mcp.apps_hint"), new Table<McpClientApp>(_view.Apps, AppColumns, "mcp.apps_empty") { Variant = ListVariant.Dense, LabelKey = "mcp.apps" }));
        main.Add(new Card("mcp.waiting", new Muted("mcp.waiting_hint"),
            new Table<McpWaiting>(_view.Waiting, WaitingColumns, "mcp.waiting_empty") { Variant = ListVariant.Dense, LabelKey = "mcp.waiting", Actions = _canWrite ? WaitingActions(k.Id) : null },
            new El(Tag.P, new Icon(Ic.Lock), new Text(" "), new T("mcp.waiting_values")).Class("muted")));
        main.Add(new Card("mcp.calls", new Muted("mcp.calls_hint"), new Table<McpCall>(_view.Calls, CallColumns, "mcp.calls_empty") { Variant = ListVariant.Dense, LabelKey = "mcp.calls" }));

        var facts = new IComponent[]
        {
            Fact("mcp.fact.owner", _view.Owner is null ? new StateTag("gone", Ic.Alert, "mcp.no_owner") : new El(Tag.Span, new Icon(Ic.User), new Text(_view.Owner)).Class("ag-who")),
            Fact("mcp.fact.state", new ClientTag(k.Active, k.IsExpired(DateTimeOffset.UtcNow))),
            Fact("mcp.fact.key", new Say("apps.key_hint", ("hint", k.KeyHint))),
            Fact("mcp.fact.until", k.ExpiresAt is { } e ? new Text(e.ToString("yyyy-MM-dd")) : new T("mcp.no_end")),
            Fact("mcp.fact.last", k.LastUsedAt is { } l ? new Moment(l) : new T("mcp.never")),
            Fact("mcp.fact.created", new Moment(k.CreatedAt)),
        };
        page.Add(new El(Tag.Div, new El(Tag.Div, [.. main]).Class("ag-main"), new Card("mcp.side", facts)).Class("ag-cols"));
    }

    private static readonly Column<McpWaiting>[] WaitingColumns =
    [
        new("mcp.col.tool", static (ref Html h, McpWaiting r) => h.Text(r.Tool)),
        new("mcp.col.app", static (ref Html h, McpWaiting r) => h.Text(r.App)) { From = ColumnFrom.M },
        new("mcp.col.since", static (ref Html h, McpWaiting r) => h.At(r.Since)),
        new("mcp.col.state", static (ref Html h, McpWaiting r) =>
        {
            switch (r.State)
            {
                case "gone": StateTag.Write(ref h, "gone", Ic.Alert, "mcp.wait.gone"); break;
                case "taking": StateTag.Write(ref h, "ok", Ic.Refresh, "mcp.wait.taking"); break;
                default: StateTag.Write(ref h, "wait", Ic.Clock, "mcp.wait.waiting"); break;
            }
        }),
    ];

    /// <summary>The cancel button of a request that waits (or whose agent is gone); a request being run has none.</summary>
    private static Cell<McpWaiting> WaitingActions(Guid client) => (ref Html h, McpWaiting r) =>
    {
        if (r.State == "taking") return;
        RowAction.Post(ref h, "/mcp/", client, "", "mcp.cancel", Ic.X, RowKind.Main, "do", "cancel:" + r.Id, "/mcp/" + client);
    };

    private static IComponent Fact(string labelKey, IComponent value) => new El(Tag.Div, new El(Tag.Span, new T(labelKey)).Class("muted"), value).Class("ag-fact");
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
/// Sets the owner of an agent that has none (an agent made before owners, docs/MCP.md): administrators only, once, and only to a person who is active and linked to the hub. A step with a step-up (AUTH-15): the base asks for the proof and brings the person back here
/// with the choice kept.
/// </summary>
[Page("/mcp/{id:guid}/owner", "ai.admin", MaxBody = 4096, KeepOnStepUp = ["user"])]
public sealed class McpOwnerPage(ReadMcpOwnerChoice read, SetMcpClientPerson set) : Page
{
    private McpOwnerChoice _view = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        if (!Guid.TryParse(form.Get("user"), out var user)) return PageResult.ShowAgain(new Error(ErrorKind.Invalid, "invalid", "Please check the marked fields.", new Dictionary<string, string> { ["user"] = "invalid" }));
        var done = await c.Run(set, new McpClientPerson(id, user));
        return done.Ok ? PageResult.Redirect("/mcp/" + id, "mcp.saved") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("mcp.owner_title").Back("/mcp/" + _view.Client.Id).Layout("narrow stack");
        page.Add(new Card("mcp.owner_title",
            new ProblemNotice(Form.Problem),
            new Form("/mcp/" + _view.Client.Id + "/owner",
                new Muted(new Text(_view.Client.Name)),
                new FormSelect("user", "mcp.owner_label", Form, [.. _view.People.Select(p => new Choice(p.Id.ToString(), "", Text: p.Name))]).Hint("mcp.owner_hint"),
                new Notice("warn", new T("mcp.owner_once")),
                new Muted("mcp.owner_proof"),
                new El(Tag.Div, new LinkButton("/mcp/" + _view.Client.Id, "common.cancel", ButtonKind.Quiet), new Button("mcp.owner_submit")).Class("form-actions"))));
    }
}
