using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Mcp;

/// <summary>
/// Makes a client. The key is shown ONCE, on the answer of the post (nothing is kept for a later visit). No step-up (owner decision of 15 Dec). With the field <c>one</c> (the button "Agent verbinden" on /mcp) no form is asked: the name is the first free of
/// "Claude Code", "Claude Code 2", "Claude Code 3" ..., no end date. The key card ends in the link that allows the agent at JulOS while JulOS is connected.
/// </summary>
[Page("/mcp/new", "ai.write", MaxBody = 4096)]
public sealed class McpNewPage(CreateMcpClient create) : Page
{
    private CreatedMcpClient? _created;
    private string _origin = "";

    /// <summary>The names tried by the one-tap agent: names are unique without regard to case, so a taken name answers <c>name_taken</c> and the next one is tried.</summary>
    internal const string QuickName = "Claude Code";
    private const int QuickTries = 50;

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _origin = c.Origin;
        if (form.Get("one") == "1")
        {
            for (var n = 1; n <= QuickTries; n++)
            {
                var made = await c.Run(create, new NewMcpClient(n == 1 ? QuickName : $"{QuickName} {n}", null));
                if (made.Ok) { _created = made.Value; return PageResult.Render(); }
                if (made.Error!.Code != "name_taken") return PageResult.From(made.Error!);
            }
            return PageResult.Fail(Error.Conflict("name_taken", "A client with this name exists."));
        }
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
            page.Add(McpTags.KeyCard(_origin, made.Key, made.Id, McpClientAppStore.AllowAddress(made.JulosOrigin)));
            return;
        }
        page.Add(new Card("mcp.new",
            new ProblemNotice(Form.Problem),
            new Form("/mcp/new",
                new FormControl("name", "mcp.name", Form, maxLength: McpRules.MaxNameLength).Required().Hint("mcp.name_hint").Hints("off").Raw().Autofocus(),
                new FormControl("expires", "mcp.expires", Form, ControlKind.Date).Hint("mcp.expires_hint"),
                new El(Tag.Div, new Button("mcp.create") { IconName = Ic.Plus }).Class("form-actions"))));
    }
}

/// <summary>
/// One agent: its apps as of its last tool list, the requests that wait for a person (with a cancel for the owner or an administrator; the values of a request are never stored or shown), its newest calls and, at the side, owner, state, key hint and dates.
/// Block or unblock and a new key are steps with their own proof (a new key is shown once); delete has its own question page. An agent without an owner shows a notice and, for an administrator, the button that sets it.
/// </summary>
[Page("/mcp/{id:guid}", "ai.read", MaxBody = 4096)]
public sealed class McpClientPage(ReadMcpClient read, BlockMcpClient block, UnblockMcpClient unblock, RekeyMcpClient rekey, CancelMcpApproval cancel, McpChatEnds chatEnds) : Page
{
    private McpClientView _view = null!;
    private bool _canWrite, _admin, _own, _adminRole;
    private string? _newKey;
    private string _origin = "";

    private static readonly Column<McpClientApp>[] AppColumns =
    [
        new("mcp.col.app", static (ref Html h, McpClientApp r) => h.Text(r.Name)),
        new("mcp.col.state", static (ref Html h, McpClientApp r) => McpTags.AppState(ref h, r.State)),
        new("mcp.col.tools", static (ref Html h, McpClientApp r) => { if (r.State == McpClientAppStore.Allowed) h.Text(r.Tools.ToString(System.Globalization.CultureInfo.InvariantCulture)); else h.Text("–"); }) { End = true },
        new("mcp.col.reason", static (ref Html h, McpClientApp r) => h.T(r.Key == McpClientAppStore.JulosKey ? (r.State == McpClientAppStore.Allowed ? "mcp.reason.julos" : r.State == McpClientAppStore.Hidden ? "mcp.julos.refused" : "mcp.reason.unreachable") : "mcp.reason." + r.State)) { From = ColumnFrom.M, OwnLine = true },
    ];


    private static readonly Column<McpCall>[] CallColumns =
    [
        new("mcp.col.at", static (ref Html h, McpCall r) => h.At(r.At)),
        new("mcp.col.tool", static (ref Html h, McpCall r) => McpPage.Tool(ref h, r.Tool)),
        new("mcp.col.result", static (ref Html h, McpCall r) => McpTags.Result(ref h, r.Result)),
    ];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        _admin = c.Allows("ai.admin");
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        Whose(c);
    }

    /// <summary>Whose agent this is, as the services ask it (M-2): the caller's own, or the caller is an administrator.</summary>
    private void Whose(PageContext c)
    {
        _own = c.Caller is { } who && _view.Client.UserId == who.UserId;
        _adminRole = c.Caller?.Role == Permissions.AdminRole;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("ai.write")) return PageResult.Fail(Error.Forbidden());
        var id = c.RouteGuid("id") ?? Guid.Empty; var here = "/mcp/" + id;
        switch (form.Get("do"))
        {
            case "block": { var done = await c.Run(block, id); if (done.Ok) _ = chatEnds.TellAsync(done.Value); return done.Ok ? PageResult.Redirect(here, "mcp.saved") : PageResult.From(done.Error!); }
            case "unblock": { var done = await c.Run(unblock, id); return done.Ok ? PageResult.Redirect(here, "mcp.saved") : PageResult.From(done.Error!); }
            case "key":
            {
                var made = await c.Run(rekey, id);
                if (!made.Ok) return PageResult.From(made.Error!);
                _ = chatEnds.TellAsync(made.Value.Ended);          // JulOS is told after the commit, never awaited
                _newKey = made.Value.Key; _origin = c.Origin;
                var again = await c.Run(read, id);
                if (!again.Ok) return PageResult.Fail(again.Error!);
                _view = again.Value; _canWrite = true; _admin = c.Allows("ai.admin"); Whose(c);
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

    private IComponent Step(string value, string labelKey, string icon, bool loosens) =>
        new Form("/mcp/" + _view.Client.Id, new HiddenField("do", value), new Button(labelKey, ButtonKind.Outline) { IconName = icon }) { Layout = "", Confirms = loosens ? McpPage.McpStepUp : null };

    public override void Define(PageBody page)
    {
        var k = _view.Client;
        page.TitleOf(k.Name).Back("/mcp");
        // the buttons match the services: block and delete for the own agent or an administrator; a new key and unblock only for the agent's own person (an administrator for an agent with none)
        var canAct = _canWrite && (_own || _adminRole);
        var canKey = _canWrite && (_own || (_adminRole && k.UserId is null));
        if (canAct || canKey)
        {
            // the actions of the agent's own page stand in ONE row, Delete apart at the right (UI-22, decision 486); the list's rows carry none
            var actions = new List<IComponent>();
            if (canKey && !k.IsChat) actions.Add(Step("key", "apps.new_key", Ic.Key, true));          // the chat agent of a person has no key and gets none
            if (canAct && k.Active) actions.Add(Step("block", "apps.block", "pause", false));
            if (canKey && !k.Active) actions.Add(Step("unblock", "apps.unblock", "play", true));
            if (canAct) actions.Add(new LinkButton("/mcp/" + k.Id + "/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, IconOnly = true, Dialog = true });
            page.Add(new El(Tag.Div, [.. actions]).Class("form-actions").Class("actions-row"));
        }
        var main = new List<IComponent>();
        if (_newKey is not null) main.Add(new Card("mcp.key_title", [new Muted("mcp.key_once"), new CopyText(_newKey, "apps.key_copy"), .. McpTags.HowTo(_origin, _newKey)]));
        if (_view.Owner is null)
        {
            main.Add(new Notice("warn", new T("mcp.owner_missing"), _admin && _canWrite ? new El(Tag.P, new LinkButton("/mcp/" + k.Id + "/owner", "mcp.owner_set", ButtonKind.Primary) { IconName = Ic.User }).Class("form-actions") : new Text("")));
        }
        if (McpClientAppStore.AllowAddress(_view.JulosOrigin) is { } allow && McpClientAppStore.NeedsAllowAtJulos(_view.Apps, _view.Owner is not null))
            main.Add(new Notice("warn", new T("mcp.allow_needed"), new El(Tag.P, new LinkButton(allow, "mcp.allow_link", ButtonKind.Primary) { IconName = Ic.Check }).Class("form-actions")));
        main.Add(new Card("mcp.apps", new Muted(_view.Owner is null ? "mcp.apps_hint_none" : "mcp.apps_hint"), new Table<McpClientApp>(_view.Apps, AppColumns, "mcp.apps_empty") { Variant = ListVariant.Dense, LabelKey = "mcp.apps" }));
        main.Add(new Card("mcp.waiting", new Muted("mcp.waiting_hint"),
            new Table<McpWaiting>(_view.Waiting, WaitingColumns, "mcp.waiting_empty") { Variant = ListVariant.Dense, LabelKey = "mcp.waiting", Actions = _canWrite && (_own || _adminRole) ? WaitingActions(k.Id) : null },
            new El(Tag.P, new Icon(Ic.Lock), new T("mcp.waiting_values")).Class("muted").Class("cluster")));
        main.Add(new Card("mcp.calls", new Muted("mcp.calls_hint"), new Table<McpCall>(_view.Calls, CallColumns, "mcp.calls_empty") { Variant = ListVariant.Dense, LabelKey = "mcp.calls" }));

        var facts = new IComponent[]
        {
            Fact("mcp.fact.owner", _view.Owner is null ? new NoOwnerTag() : new El(Tag.Span, new Icon(Ic.User), new Text(_view.Owner)).Class("cluster")),
            Fact("mcp.fact.state", new ClientTag(k.Active, _view.Expired)),
            Fact("mcp.fact.key", new Say("apps.key_hint", ("hint", k.KeyHint))),
            Fact("mcp.fact.until", k.ExpiresAt is { } e ? new Text(e.ToString("yyyy-MM-dd")) : new T("mcp.no_end")),
            Fact("mcp.fact.last", k.LastUsedAt is { } l ? new Moment(l) : new T("mcp.never")),
            Fact("mcp.fact.created", new Moment(k.CreatedAt)),
        };
        page.Add(new El(Tag.Div, new El(Tag.Div, [.. main]).Class("stack"), new Card("mcp.side", facts)).Class("duo"));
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
                case "gone": McpTags.Wait(ref h, "gone"); break;
                case "taking": McpTags.Wait(ref h, "taking"); break;
                default: McpTags.Wait(ref h, "waiting"); break;
            }
        }),
    ];

    /// <summary>The cancel button of a request that waits (or whose agent is gone); a request being run has none.</summary>
    private static Cell<McpWaiting> WaitingActions(Guid client) => (ref Html h, McpWaiting r) =>
    {
        if (r.State == "taking") return;
        RowAction.Post(ref h, "/mcp/", client, "", "mcp.cancel", Ic.X, RowKind.Main, "do", "cancel:" + r.Id, "/mcp/" + client);
    };

    private static IComponent Fact(string labelKey, IComponent value) => new El(Tag.Div, new El(Tag.Span, new T(labelKey)).Class("k"), new El(Tag.Span, value).Class("v")).Class("kv");
}

/// <summary>The question before a client is deleted: a small dialog over the client's page (decisions 483, 485); it cannot be undone (the key is revoked), so it is asked, not binned. Its lines stay in the history by name.</summary>
[Page("/mcp/{id:guid}/delete", "ai.write", MaxBody = 4096)]
public sealed class McpClientDeletePage(ReadMcpClient read, DeleteMcpClient delete, McpChatEnds chatEnds) : Page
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
        if (done.Ok) _ = chatEnds.TellAsync(done.Value);          // JulOS is told after the commit, never awaited
        return done.Ok ? PageResult.Redirect("/mcp", "mcp.deleted") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page) =>
        page.TitleOf(_client.Name).AddDialog(new Confirm("mcp.delete_title", "mcp.delete_text", "name", _client.Name, "common.delete_for_good", $"/mcp/{_client.Id}/delete", $"/mcp/{_client.Id}") { IconName = Ic.Trash, TitleValues = [("name", _client.Name)] });
}

/// <summary>
/// Sets the owner of an agent that has none (an agent made before owners, docs/MCP.md): administrators only, once, and only to a person who is active and linked to the hub. A step with a step-up (AUTH-15): the base asks for the proof and brings the person back here
/// with the choice kept.
/// </summary>
[Page("/mcp/{id:guid}/owner", "ai.admin", MaxBody = 4096)]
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
                new El(Tag.Div, new LinkButton("/mcp/" + _view.Client.Id, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("mcp.owner_submit") { IconName = Ic.Check }).Class("form-actions")) { Confirms = McpPage.McpStepUp }));
    }
}
