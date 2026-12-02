using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Mcp;

/// <summary>
/// The door for the owner's AI agents (docs/MCP.md): the switch, the clients (key, end date, block, new key, delete), the source JulOS (connected with the base's "Connect to another app", the right tools) and the newest calls of
/// the history (client, tool, result; never an argument or an answer). Plain forms to this page; the button pressed is <c>do</c>. Turning the door on is a step with a step-up (AUTH-15).
/// </summary>
[Page("/mcp", "ai.read", MaxBody = 4096)]
public sealed class McpPage(ReadMcp read, EnableMcp enable, DisableMcp disable) : Page
{
    private McpOverview _view = null!;
    private bool _canWrite;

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
            default: return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        }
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
        items.Add(s is null ? new Notice("warn", new T("mcp.source_none")) : new Notice("ok", new Say("mcp.source_linked", ("base", s.BaseUrl))));
        if (_canWrite) items.Add(new El(Tag.P, new LinkButton("/settings/connect", "mcp.connect_link", s is null ? ButtonKind.Primary : ButtonKind.Outline)).Class("form-actions"));
        page.Add(new Card("mcp.source", [.. items]));
        page.Add(new Card("mcp.calls", new Muted("mcp.calls_hint"), new Table<McpCall>(_view.Calls, CallColumns, "mcp.calls_empty")));
    }
}
