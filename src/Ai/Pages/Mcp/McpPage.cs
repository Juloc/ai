using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Mcp;

/// <summary>
/// The door for the owner's AI agents (docs/MCP.md): the switch, the clients (key, end date, block, new key, delete), the source JulOS ("Connect with JulOS": this app ASKS JulOS for a key, a stopgap until base 1.1) and the newest calls of
/// the history (client, tool, result; never an argument or an answer). Plain forms to this page; the button pressed is <c>do</c>. Turning the door on and connecting JulOS are steps with a step-up (AUTH-15).
/// </summary>
// Budget: connecting JulOS and disconnecting call another server (Execute services, their own work is not counted, PERF-02).
[Budget(Calls = 3, Trips = 3)]
[Page("/mcp", "ai.read", MaxBody = 4096)]
public sealed class McpPage(ReadMcp read, EnableMcp enable, DisableMcp disable, StartJulosLink start, ForgetJulos forget) : Page
{
    private McpOverview _view = null!;
    private bool _canWrite;
    private string? _goTo;
    private (bool Reached, bool Done)? _forgot;

    private static readonly Column<McpClient>[] Columns =
    [
        new("mcp.col.name", static (ref Html h, McpClient r) => h.Text(r.Name)) { Link = static (ref Html h, McpClient r) => h.SetUrl(Attr.Href, "/mcp/", r.Id) },
        new("mcp.col.state", static (ref Html h, McpClient r) => Badge.Write(ref h, r.Active ? "apps.active" : "apps.blocked", r.Active ? "ok" : "neutral")),
        new("mcp.col.expires", static (ref Html h, McpClient r) => { if (r.ExpiresAt is { } e) h.On(e); else h.T("mcp.no_end"); }) { From = ColumnFrom.M },
    ];

    private static readonly Column<McpCall>[] CallColumns =
    [
        new("mcp.col.at", static (ref Html h, McpCall r) => h.At(r.At)),
        new("mcp.col.client", static (ref Html h, McpCall r) => h.Text(r.Client)),
        new("mcp.col.tool", static (ref Html h, McpCall r) => h.Text(r.Tool)) { From = ColumnFrom.M },
        new("mcp.col.result", static (ref Html h, McpCall r) => h.Text(r.Result)),
    ];

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("ai.write")) return PageResult.Fail(Error.Forbidden());
        _canWrite = true;
        switch (form.Get("do"))
        {
            case "on": { var done = await c.Run(enable, default); return done.Ok ? PageResult.Redirect("/mcp", "mcp.saved") : PageResult.From(done.Error!); }
            case "off": { var done = await c.Run(disable, default); return done.Ok ? PageResult.Redirect("/mcp", "mcp.saved") : PageResult.From(done.Error!); }
            case "source-connect":
            {
                var done = await c.Run(start, new JulosLinkStart(form.Get("url").Trim(), form.Get("inner").Trim(), form.Get("private") == "1", c.Origin));
                if (!done.Ok) return PageResult.From(done.Error!);
                _goTo = done.Value;
                return await ShowAgain(c);
            }
            case "source-forget":
            {
                var done = await c.Run(forget, default);
                if (!done.Ok) return PageResult.From(done.Error!);
                _forgot = (done.Value, true);
                return await ShowAgain(c);
            }
            default: return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        }
    }

    private async ValueTask<PageResult> ShowAgain(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) return PageResult.Fail(result.Error!);
        _view = result.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("mcp.title").Sub("mcp.sub");
        page.Add(new Card("mcp.switch",
            new Muted("mcp.switch_hint"),
            new Notice(_view.Enabled ? "ok" : "warn", new T(_view.Enabled ? "mcp.on" : "mcp.off")),
            _canWrite ? new Form("/mcp", new HiddenField("do", _view.Enabled ? "off" : "on"), new El(Tag.Div, new Button(_view.Enabled ? "mcp.turn_off" : "mcp.turn_on", _view.Enabled ? ButtonKind.Outline : ButtonKind.Primary)).Class("form-actions")) : new Text("")));
        if (_canWrite) page.Add(new ActionBar(null, null, new LinkButton("/mcp/new", "mcp.new", ButtonKind.Primary)));
        page.Add(new Card("mcp.clients", new Table<McpClient>(_view.Clients, Columns, "mcp.empty")));

        var s = _view.Source;
        var items = new List<IComponent> { new Muted("mcp.source_intro") };
        if (_goTo is not null)
            items.Add(new Notice("", new T("mcp.go_on"), new Text(" "), new El(Tag.A, new T("mcp.go_on_link")).Set(Attr.Href, _goTo)));
        if (_forgot is { } f) items.Add(new Notice(f.Reached ? "ok" : "warn", new T(f.Reached ? "mcp.forgot_ok" : "mcp.forgot_not_reached")));
        items.Add(s is null ? new Notice("warn", new T("mcp.source_none")) : new Notice("ok", new Say("mcp.source_linked", ("base", s.Base), ("when", ""))));
        items.Add(new ProblemNotice(Form.Problem));
        if (_canWrite)
        {
            items.Add(new Form("/mcp", new HiddenField("do", "source-connect"),
                new FormControl("url", "mcp.url", Form, maxLength: 200, start: s?.Base ?? "").Hints("off").Raw(),
                new FormControl("inner", "mcp.inner", Form, maxLength: 200, start: s?.Inner ?? "").Hint("mcp.inner_hint").Hints("off").Raw(),
                new FormSwitch("private", "mcp.private", Form, s?.Private ?? false, "mcp.private_hint"),
                new El(Tag.Div, new Button(s is null ? "mcp.connect" : "mcp.connect_again")).Class("form-actions")));
            if (s is not null) items.Add(new Form("/mcp", new HiddenField("do", "source-forget"), new El(Tag.Div, new Button("mcp.disconnect", ButtonKind.QuietDanger)).Class("form-actions")));
        }
        page.Add(new Card("mcp.source", [.. items]));
        page.Add(new Card("mcp.calls", new Muted("mcp.calls_hint"), new Table<McpCall>(_view.Calls, CallColumns, "mcp.calls_empty")));
    }
}
