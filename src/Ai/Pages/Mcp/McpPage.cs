using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Mcp;

/// <summary>
/// The door for the owner's AI agents (docs/MCP.md): a notice while the door is off (its switch is in the settings, card "KI-Agenten"), the agents in a dense table (owner, the apps of their last tool list, waiting requests, last use, state, one button per step), a notice while JulOS is not connected (connected with the base's "Connect to another app")
/// and the newest calls of the history, folded (agent, tool with its app, result; never an argument or an answer). The filter chips (links, <c>?show=</c>, so the list works without script) show from 6 agents on.
/// </summary>
[Page("/mcp", "ai.read")]
public sealed class McpPage(ReadMcp read) : Page
{
    /// <summary>The purpose of the steps that loosen the door of the agents (switch on, unblock, a new key, an owner, a new agent); their buttons name it (AUTH-15, decision 466). The switch itself is on the settings page.</summary>
    internal const string McpStepUp = "ai.mcp";

    private McpOverview _view = null!;
    private IReadOnlyList<McpClientRow> _rows = [];
    private bool _canWrite;
    /// <summary>The filter chips show from this many agents on; fewer need no filter (user test 12 Dec, finding 35).</summary>
    private const int FilterFrom = 6;
    private string _show = "";

    private static readonly string[] Filters = ["", "active", "blocked", "expired", "noowner"];

    private static readonly Column<McpClientRow>[] Columns =
    [
        new("mcp.col.name", static (ref Html h, McpClientRow r) => h.Text(r.Client.Name)) { Link = static (ref Html h, McpClientRow r) => h.SetUrl(Attr.Href, "/mcp/", r.Client.Id), Wrap = true },
        new("mcp.col.owner", static (ref Html h, McpClientRow r) => Owner(ref h, r.Owner)) { From = ColumnFrom.M },
        new("mcp.col.apps", static (ref Html h, McpClientRow r) => Apps(ref h, r.Apps)) { From = ColumnFrom.M, OwnLine = true },
        new("mcp.col.waiting", static (ref Html h, McpClientRow r) => { if (r.Waiting > 0) { h.Open(Tag.Strong); h.Text(r.Waiting.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Strong); } }) { From = ColumnFrom.M, End = true },
        new("mcp.col.last", static (ref Html h, McpClientRow r) => { if (r.Client.LastUsedAt is { } at) h.At(at); else h.T("mcp.never"); }) { From = ColumnFrom.M },
        new("mcp.col.state", static (ref Html h, McpClientRow r) => McpTags.Client(ref h, r.Client.Active, r.Expired)),
    ];

    private static void Owner(ref Html h, string? owner)
    {
        if (owner is null) { McpTags.NoOwner(ref h); return; }
        h.Open(Tag.Span); h.Class("ag-who"u8); Icon.Write(ref h, Ic.User); h.Text(owner); h.Close(Tag.Span);
    }

    private static void Apps(ref Html h, IReadOnlyList<McpClientApp> apps)
    {
        if (apps.Count == 0) return;
        h.Open(Tag.Span); h.Class("ag-apps"u8);
        for (var i = 0; i < apps.Count; i++) McpTags.App(ref h, apps[i]);
        h.Close(Tag.Span);
    }

    private static readonly Column<McpCall>[] CallColumns =
    [
        new("mcp.col.at", static (ref Html h, McpCall r) => h.At(r.At)),
        new("mcp.col.client", static (ref Html h, McpCall r) => h.Text(r.Client)) { From = ColumnFrom.M },
        new("mcp.col.tool", static (ref Html h, McpCall r) => Tool(ref h, r.Tool)),
        new("mcp.col.result", static (ref Html h, McpCall r) => McpTags.Result(ref h, r.Result)),
    ];

    /// <summary>The tool and, muted after it, the app it belongs to (the prefix of its name).</summary>
    public static void Tool(ref Html h, string tool)
    {
        string? app = null; var name = tool;
        if (tool.StartsWith(McpRules.JulosPrefix, StringComparison.Ordinal)) { app = "JulOS"; name = tool[McpRules.JulosPrefix.Length..]; }
        else if (McpRules.SplitAppTool(tool) is { } split) { app = split.Prefix.TrimEnd('_'); name = split.Tool; }
        h.Text(name);
        if (app is null) return;
        h.Text(" "); h.Open(Tag.Span); h.Class("muted"u8); h.Text("· " + app); h.Close(Tag.Span);
    }

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        _show = c.Query("show") is { } q && Filters.Contains(q) ? q : "";
        var result = await c.Run(read, new McpListRequest(c.Query("after") ?? "", _show));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        _rows = _view.Clients;
    }

    public override void Define(PageBody page)
    {
        page.Title("mcp.title").Sub("mcp.sub");
        if (_canWrite) page.Action(new LinkButton("/mcp/new", "mcp.new", ButtonKind.Primary) { IconName = Ic.Plus });
        if (!_view.Enabled) page.Add(new Notice("warn", new T("mcp.door_off"), new Text(" "), new LinkButton("/settings", "mcp.door_link", ButtonKind.Quiet)));
        if (_show.Length > 0 || _rows.Count >= FilterFrom)
            page.Add(new Chips("mcp.filter", [.. Filters.Select(f => new Chip(Chips.Pick("/mcp", "show", f.Length == 0 ? null : f), "mcp.show." + (f.Length == 0 ? "all" : f), _show == f))]));
        page.Add(new Table<McpClientRow>(_rows, Columns, "mcp.empty") { Variant = ListVariant.Dense, LabelKey = "mcp.clients", Actions = _canWrite ? RowActions : null });
        page.Add(new Pager(_view.Next is { } next ? "/mcp?" + (_show.Length > 0 ? "show=" + _show + "&" : "") + "after=" + Uri.EscapeDataString(next) : null));
        // JulOS: only while it is not connected, and then only the notice that says how (finding 35)
        if (_view.Source is null)
            page.Add(new Card("mcp.source", new Notice("warn", new T("mcp.source_none")),
                _canWrite ? new El(Tag.P, new LinkButton("/settings/connect", "mcp.connect_link", ButtonKind.Primary) { IconName = Ic.Key }).Class("form-actions") : new Text("")));
        page.Add(new FoldCard("mcp.history", new Muted("mcp.calls_hint"), new Table<McpCall>(_view.Calls, CallColumns, "mcp.calls_empty") { Variant = ListVariant.Dense, LabelKey = "mcp.calls" }));
    }

    /// <summary>The buttons of a row: a new key, block or unblock, delete. Each posts to the agent's page (which asks for the proof where a step needs it) or opens the question.</summary>
    private static void RowActions(ref Html h, McpClientRow r)
    {
        var id = r.Client.Id;
        RowAction.Post(ref h, "/mcp/", id, "", "apps.new_key", Ic.Key, RowKind.Quiet, "do", "key", "/mcp", McpStepUp);
        if (r.Client.Active) RowAction.Post(ref h, "/mcp/", id, "", "apps.block", "pause", RowKind.Quiet, "do", "block", "/mcp");
        else RowAction.Post(ref h, "/mcp/", id, "", "apps.unblock", "play", RowKind.Quiet, "do", "unblock", "/mcp", McpStepUp);
        RowAction.Link(ref h, "/mcp/", id, "/delete", "common.delete", Ic.Trash, RowKind.Danger);
    }
}
