using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Mcp;

/// <summary>
/// The door for the owner's AI agents (docs/MCP.md): the switch, the clients (key, end date, block, new key, delete), the source JulOS (connected with the base's "Connect to another app", the right tools) and the newest calls of
/// the history (client, tool, result; never an argument or an answer). Plain forms to this page; the button pressed is <c>do</c>. Turning the door on is a step with a step-up (AUTH-15).
/// </summary>
[Page("/mcp", "ai.read", MaxBody = 4096)]
public sealed class McpPage(ReadMcp read, EnableMcp enable, DisableMcp disable, TimeProvider time) : Page
{
    private McpOverview _view = null!;
    private bool _canWrite;
    private DateTimeOffset _now;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        _now = time.GetUtcNow();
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
        page.Title("mcp.title").Layout("columns");
        var door = new IComponent[] { new T("mcp.switch"), new T(_view.Enabled ? "mcp.switch_on" : "mcp.switch_off") };
        page.Add(new Card(null, _canWrite
            ? new SwitchRow("/mcp", door[0], door[1], _view.Enabled, "do", _view.Enabled ? "off" : "on", "mcp.switch")
            : new RowList(new ListRow(null, door[0], new Sub(door[1]), null, new Badge(_view.Enabled ? "overview.on" : "overview.off", _view.Enabled ? "ok" : "no")))));

        var clients = _view.Clients.Select(Row).ToList();
        if (_canWrite) clients.Add(new AddRow("/mcp/new", "mcp.new"));
        page.Add(clients.Count == 0 ? new Card("mcp.clients", new Muted("mcp.empty")) : new ListCard("mcp.clients", new RowList([.. clients])));

        var s = _view.Source;
        page.Add(new Card(null,
            new RowList(new ListRow(new Lead("home"), new T("mcp.source"), new Sub(new T("mcp.source_sub")), _canWrite ? "/settings/connect" : null, s is null ? new Badge("mcp.source_none_tag", "warn") : new Badge("mcp.source_tag", "ok"))),
            s is null ? new QuietLine("globe", new T("mcp.source_none")) : new QuietLine("globe", new Say("mcp.source_linked", ("base", s.BaseUrl)))));

        page.Add(_view.Calls.Count == 0 ? new Card("mcp.calls", new Muted("mcp.calls_empty")) : new ListCard("mcp.calls", new RowList([.. _view.Calls.Select(CallRow)])));
    }

    private IComponent Row(McpClient k)
    {
        var expired = k.ExpiresAt is { } e && e <= _now;
        IComponent sub = expired ? new T("mcp.expired") : k.ExpiresAt is { } end ? new SayAt("mcp.ends_on", "when", end) : new T("mcp.no_end");
        var on = k.Active && !expired;
        return new ListRow(new Lead("key"), new Text(k.Name), new Sub(sub), "/mcp/" + k.Id, new Badge(on ? "apps.active" : "apps.blocked", on ? "ok" : "no"));
    }

    internal static IComponent CallRow(McpCall r) =>
        new ListRow(null, new Text(r.Tool), new Sub(new SayAt("mcp.call_line", "when", r.At, ("client", r.Client))), null, new DataTag(r.Result, r.Result == "ok" ? "ok" : "fail"));
}
