using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;

namespace Ai.Mcp;

/// <summary>
/// The door for the owner's AI agents (docs/MCP.md): a notice while the door is off (its switch is in the settings, card "KI-Agenten"), the agents in a dense table (owner, the apps of their last tool list, waiting requests, last use, state; a row opens the agent's own page, which holds the actions: UI-22), while JulOS is not connected
/// one card with ONE button that connects it (<see cref="BeginConnectAsk"/>, kind hub: sign-in, messages, tools, aihost; JulOS asks once), else one line "JulOS connected since" with what the newest tool list said about it, the primary button "Agent verbinden" (one tap makes an agent, its key card is the one of
/// /mcp/new) and the newest calls of the history, folded (agent, tool with its app, result; never an argument or an answer). The filter chips (links, <c>?show=</c>, so the list works without script) show from 6 agents on.
/// </summary>
[Page("/mcp", "ai.read", MaxBody = 4096)]
public sealed class McpPage(ReadMcp read, BeginConnectAsk begin, BaseAppOptions options) : Page
{
    /// <summary>The purpose of the steps that loosen the door of the agents (switch on, unblock, a new key, an owner, a new agent); their buttons name it (AUTH-15, decision 466). The switch itself is on the settings page.</summary>
    internal const string McpStepUp = "ai.mcp";

    private McpOverview _view = null!;
    private IReadOnlyList<McpClientRow> _rows = [];
    private bool _canWrite;
    /// <summary>The filter chips show from this many agents on; fewer need no filter (user test 12 Dec, finding 35).</summary>
    private const int FilterFrom = 6;
    private string _show = "";

    /// <summary>The purpose of the base's step that starts a connect: the button of the form is its confirmation (decision 762).</summary>
    private const string ConnectStepUp = "connect.ask";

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
        h.Open(Tag.Span); h.Class("cluster"u8); Icon.Write(ref h, Ic.User); h.Text(owner); h.Close(Tag.Span);
    }

    private static void Apps(ref Html h, IReadOnlyList<McpClientApp> apps)
    {
        if (apps.Count == 0) return;
        h.Open(Tag.Span); h.Class("cluster"u8);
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

    /// <summary>The hub connect of the button: kind hub with sign-in, messages (only when this app sends them), tools and aihost, so JulOS asks once. The hub's address is the one of the hub settings (carried by the form), or the one the person typed.</summary>
    internal static string[] HubScopesAsked(BaseAppOptions options) =>
        ["signin", .. options.SendsHubMessages ? new[] { ConnectScope.NotifyKey } : [], McpRules.JulosScope, HubHandoverWorker.HubScope];

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") != "connect") return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        if (!c.Allows("ai.write")) return PageResult.Fail(Error.Forbidden());
        var started = await c.Run(begin, new ConnectStartInput(form.Get("granter").Trim(), ConnectionKind.Hub, HubScopesAsked(options), c.Origin));
        if (!started.Ok)
        {
            await Load(c);          // a post loads nothing: the page is shown again with its list
            return PageResult.Again(started.Error!);
        }
        return PageResult.GoOn(started.Value.Url);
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

    private IComponent ConnectForm()
    {
        var parts = new List<IComponent>();
        // the hub's address is known from the settings: it travels in the form; only when none is known the person types one
        if (_view.HubOrigin is { } hub) parts.Add(new HiddenField("granter", hub));
        else parts.Add(new FormControl("granter", "linkto.granter", Form, maxLength: 200).Hint("linkto.granter_hint").Hints("off").Raw());
        parts.Add(new HiddenField("do", "connect"));
        parts.Add(new El(Tag.Div, new Button("mcp.connect_julos") { IconName = Ic.Key }).Class("form-actions"));
        return new Form("/mcp", [.. parts]) { Confirms = ConnectStepUp };
    }

    public override void Define(PageBody page)
    {
        page.Title("mcp.title").Sub("mcp.sub");
        // the name first, then the key card with the steps for Claude Code
        if (_canWrite) page.Action(new LinkButton("/mcp/new", "mcp.agent", ButtonKind.Primary) { IconName = Ic.Plus });
        // the provider keys are not here (a person looked for them on this page): one tap to where they are
        page.Add(new Notice("info", new T("mcp.providers_hint"), new Text(" "), new El(Tag.A, new T("mcp.providers_link")).Set(Attr.Href, "/providers")));
        if (!_view.Enabled) page.Add(new Notice("warn", new T("mcp.door_off"), new Text(" "), new LinkButton(Settings.AiModelsPage.Address, "mcp.door_link", ButtonKind.Quiet)));
        if (_show.Length > 0 || _rows.Count >= FilterFrom)
            page.Add(new Chips("mcp.filter", [.. Filters.Select(f => new Chip(Chips.Pick("/mcp", "show", f.Length == 0 ? null : f), "mcp.show." + (f.Length == 0 ? "all" : f), _show == f))]));
        page.Add(new Table<McpClientRow>(_rows, Columns, "mcp.empty") { Variant = ListVariant.Dense, LabelKey = "mcp.clients" });
        page.Add(new Pager(_view.Next is { } next ? "/mcp?" + (_show.Length > 0 ? "show=" + _show + "&" : "") + "after=" + Uri.EscapeDataString(next) : null));
        // JulOS: not connected: one card with one button; connected: one line with its state as of the newest tool list
        if (_view.Source is null)
        {
            var card = new List<IComponent> { new Notice("warn", new T("mcp.source_none")), new ProblemNotice(Form.Problem) };
            if (_canWrite) card.Add(ConnectForm());
            page.Add(new Card("mcp.source", [.. card]));
        }
        else
            page.Add(new Card("mcp.source", new El(Tag.P, new T("mcp.julos.linked"), new Text(" · "), new T("mcp.julos.since"), new Text(" "), new Moment(_view.Source.LinkedAt)), McpTags.JulosLine(_view.Julos)));
        page.Add(new FoldCard("mcp.history", new Muted("mcp.calls_hint"), new Table<McpCall>(_view.Calls, CallColumns, "mcp.calls_empty") { Variant = ListVariant.Dense, LabelKey = "mcp.calls" }));
    }
}

