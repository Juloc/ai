using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Base.Accounts;

namespace Ai.Integrations;

/// <summary>
/// An app that offers its tools through this door: its address, its name and the prefix its tools carry (<c>notes_</c>). <see cref="Row"/> is the AI app's own connection to it (the key the base keeps); it is null for an app that only JulOS's list named: such an app is
/// called with the statement alone (<see cref="StatementOnly"/>), no Authorization header at all.
/// </summary>
public sealed record AppRef(ConnectionRow? Row, string Origin, string Name, string Prefix)
{
    public bool StatementOnly => Row is null;
}

/// <summary>
/// What the tools of all apps came to: the tools (names already prefixed) and the apps that could not be listed, with the code (an app JulOS refused with <c>not_permitted</c> is HIDDEN: its tools are simply not there).
/// <see cref="JulosCode"/> is the outcome of JulOS's own list of apps for this tool list: null (the list came), <c>not_permitted</c> (JulOS refused: it does not accept this app as its AI, or the agent has no person) or <c>source_unavailable</c> (no answer).
/// </summary>
public sealed record AppListing(IReadOnlyList<JsonElement> Tools, IReadOnlyList<(string App, string Code)> Skipped, IReadOnlyList<AppListed>? Apps = null, string? JulosCode = null)
{
    /// <summary>Every app that was asked (with the count of its tools, or the code it was skipped with): what the page of an agent shows as "as of the last tool list".</summary>
    public IReadOnlyList<AppListed> Listed => Apps ?? [];
}

/// <summary>One app of one tool list: its origin and name, the number of its tools in the list, and <see cref="Code"/> (null: it answered; <c>not_permitted</c>: hidden for this agent; anything else: not reachable).</summary>
public sealed record AppListed(string Origin, string Name, int Tools, string? Code);

/// <summary>The part of the call that runs one call to an app, for the approval flow and the worker.</summary>
public interface IAppCaller
{
    /// <summary>One call of the tool <paramref name="tool"/> with a fresh statement for exactly these arguments (<paramref name="proposal"/>: the approved request to use up), and the call of the app with it. Nothing is repeated.</summary>
    Task<SourceReply> CallOnceAsync(ToolClient client, Guid sub, string appOrigin, string tool, JsonElement arguments, Guid? proposal, CancellationToken ct, bool goesOut = false);

}

/// <summary>
/// The tools of the other apps of the family, through this door (docs/MCP.md): an app that offers connect with the right <c>tools</c> has its base tool door at <c>POST {app}/api/mcp/v1</c>. This app never lets the agent in as a person by itself: for every
/// <c>initialize</c>, <c>tools/list</c> and <c>tools/call</c> it asks JulOS for a FRESH statement for exactly the params or arguments it is about to send (<see cref="JulosStatements"/>) and sends the app <c>Authorization: Bearer &lt;key of the connect&gt;</c> and
/// <c>X-Hub-Statement</c>; an app that only JulOS's list names (<c>GET /api/tools/v1/apps</c>, no own connection) gets the statement alone. JulOS decides the mode (read, approved, freed) and whether the person's client may use the app at all; the app decides what the mode allows. This class only carries, prefixes the names and hides.
/// <list type="bullet">
/// <item><b>Names:</b> <c>&lt;app&gt;_&lt;tool&gt;</c>, at most 64 characters (<see cref="McpRules.Prefixes"/>); a tool name that does not fit is left out.</item>
/// <item><b>Hidden:</b> an app JulOS answers <c>not_permitted</c> for (the person's client has level none there) does not appear in <c>tools/list</c>, and a call to it is refused <c>not_permitted</c>.</item>
/// <item><b>Never cached, never repeated:</b> no statement and no answer is kept; of a whole tool list only the facts of each tool (read only, destructive, gives out, foreign text) stay in memory for <see cref="FactsLife"/>; a call is sent once, also after an unclear failure.</item>
/// </list>
/// The refusals of the base's tool door (<c>approval_needed</c>, <c>step_up_needed</c>) start the approval flow (<see cref="ApprovalFlow"/>).
/// </summary>
public sealed class AppSource(McpSourceStore store, JulosStatements julos, McpClientStore clients, ToolHttp http, ApprovalFlow flow, ChatMarks marks, TimeProvider time, ILogger<AppSource> log) : IAppCaller
{
    public const string DoorPath = "/api/mcp/v1";

    /// <summary>The code of the answer to a call whose tool could not be looked up because the app's door takes no more calls for now (it takes 60 a minute).</summary>
    public const string TooManyCalls = "rate_limited";

    /// <summary>How long the facts of an app's whole tool list are kept in memory, per client and app: every call of an agent needs them, and reading the list each time used up the app's calls a minute.</summary>
    public static readonly TimeSpan FactsLife = TimeSpan.FromSeconds(60);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid Client, string Origin), (DateTimeOffset At, IReadOnlyDictionary<string, ToolFacts> Tools)> _facts = new();
    private const int MaxPages = 10;
    /// <summary>The code of "no answer" in <see cref="AppListing.JulosCode"/> (the same word the door writes to the history).</summary>
    public const string SourceUnavailable = "source_unavailable";
    /// <summary>The answer of <see cref="DangerOfAsync"/> when the danger of a tool could not be read. No card is made for it, and JulOS is told <see cref="Dangerous"/>.</summary>
    public const string DangerUnknown = "unknown";
    public const string Routine = "routine", Dangerous = "dangerous";

    /// <summary>The danger as it is sent to JulOS with a proposal: <see cref="Routine"/> only for a tool known to be routine; unknown counts as <see cref="Dangerous"/>.</summary>
    public static string ForApproval(string danger) => danger == Routine ? Routine : Dangerous;

    /// <summary>The origin of this app as a request reached it (noted by the door); the list of JulOS never names it (JulOS leaves this app out), a line that does is dropped all the same.</summary>
    public string? OwnOrigin { get; set; }

    /// <summary>The apps this app has its own connection to (key and statement), no trip. Everything that calls or lists an app asks <see cref="AppsAsync(ToolClient, CancellationToken)"/>.</summary>
    public async Task<IReadOnlyList<AppRef>> AppsAsync(CancellationToken ct)
    {
        var rows = await store.AppsAsync(ct);
        var prefixes = McpRules.Prefixes(rows.Select(r => r.Origin));
        return [.. rows.Select(r => new AppRef(r, r.Origin, r.Name, prefixes[r.Origin]))];
    }

    /// <summary>
    /// The targets for this client: the own connections (their key and a statement) and the apps JulOS's list names that have no own connection (a statement alone). The prefixes are made for the union. JulOS not reachable or the list refused: only the own connections.
    /// The list is asked once per call of this method and never kept.
    /// </summary>
    public async Task<IReadOnlyList<AppRef>> AppsAsync(ToolClient client, CancellationToken ct) => (await TargetsAsync(client, ct)).Apps;

    /// <summary>The targets and the outcome of JulOS's list (null: it came; <c>not_permitted</c>: refused; <c>source_unavailable</c>: no answer), from the one call to JulOS.</summary>
    private async Task<(IReadOnlyList<AppRef> Apps, string? ListCode)> TargetsAsync(ToolClient client, CancellationToken ct)
    {
        var rows = await store.AppsAsync(ct);
        var (listed, ids, code) = await ListedAsync(client, rows, ct);
        // the prefix comes from the app's id at JulOS where JulOS's list names one (finance_, also when the app lives at another host), else from the host
        var prefixes = McpRules.Prefixes(rows.Select(r => (r.Origin, ids.GetValueOrDefault(ConnectRules.OriginOf(r.Origin) ?? r.Origin))).Concat(listed.Select(l => (l.Origin, (string?)l.Id))));
        return ([.. rows.Select(r => new AppRef(r, r.Origin, r.Name, prefixes[r.Origin])), .. listed.Select(l => new AppRef(null, l.Origin, l.Name, prefixes[l.Origin]))], code);
    }

    private async Task<(IReadOnlyList<(string Origin, string Name, string? Id)> Apps, IReadOnlyDictionary<string, string?> Ids, string? Code)> ListedAsync(ToolClient client, IReadOnlyList<ConnectionRow> own, CancellationToken ct)
    {
        var answer = await julos.AppsAsync(client, ct);
        if (!answer.Ok)
        {
            if (answer.Code != JulosCodes.Unavailable) log.LogWarning("Apps: the list of JulOS was refused ({Code})", answer.Code);
            // a refusal is JulOS saying no (401, 403 or its own not_permitted); anything else, also JulOS being down, is "no answer"
            return ([], new Dictionary<string, string?>(), answer.Status is 401 or 403 || answer.Code == JulosCodes.NotPermitted ? JulosCodes.NotPermitted : SourceUnavailable);
        }
        var hub = ConnectRules.OriginOf((await store.RowAsync(ct))?.Origin);
        var have = own.Select(r => ConnectRules.OriginOf(r.Origin)).ToHashSet(StringComparer.Ordinal);
        var kept = new List<(string Origin, string Name, string? Id)>();
        var ids = new Dictionary<string, string?>(StringComparer.Ordinal);          // the id JulOS gives an address, also for an address this app has its own connection to
        foreach (var l in answer.Value!)
        {
            var o = l.Origin;
            var code = o is null || ConnectRules.OriginOf(o) != o || !o.StartsWith("https://", StringComparison.Ordinal) ? "bad_origin" : o == hub ? "is_julos" : o == OwnOrigin ? "is_self" : null;
            if (code is not null) { log.LogWarning("Apps: an entry of the list of JulOS was dropped ({Code})", code); continue; }
            ids.TryAdd(o!, l.App);
            if (have.Contains(o) || kept.Any(k => k.Origin == o)) continue;          // an own connection wins; one entry per address
            kept.Add((o!, ConnectRules.NameProblem(l.Name) is null ? l.Name!.Trim() : o!, l.App));
        }
        return (kept, ids, null);
    }

    // ---- one request to an app ----

    private async Task<SourceReply> PostAsync(AppRef app, StatementGrant grant, string body, CancellationToken ct)
    {
        // an app of JulOS's list has no key here: the statement alone is the proof (no Authorization header at all)
        var conn = app.Row is null ? null : await store.GetAsync(app.Row, ct);
        if (app.Row is not null && conn is null) return SourceReply.Unavailable;
        using var h = http.Create();
        using var request = new HttpRequestMessage(HttpMethod.Post, (conn?.Base ?? app.Origin).TrimEnd('/') + DoorPath) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (conn is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", conn.Key);
        request.Headers.TryAddWithoutValidation("X-Hub-Statement", grant.Jwt);
        try
        {
            using var response = await h.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var buffer = new char[McpRules.MaxBody * 4];
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
            var reply = SourceReply.FromBody(new string(buffer, 0, await reader.ReadBlockAsync(buffer, ct)));
            return reply.Reached ? reply : SourceReply.NoAnswer;          // sent, and the answer is no JSON-RPC: not known what happened
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException || e is TaskCanceledException && !ct.IsCancellationRequested) { return SourceReply.NoAnswer; }          // sent, and no answer came
    }

    private static string Request(string method, Action<Utf8JsonWriter>? writeParams)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject(); w.WriteString("jsonrpc", "2.0"); w.WriteNumber("id", 1); w.WriteString("method", method);
            if (writeParams is not null) { w.WritePropertyName("params"); w.WriteStartObject(); writeParams(w); w.WriteEndObject(); }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>
    /// The method <paramref name="method"/> (<c>initialize</c>, <c>tools/list</c>) with its params: the statement names the method as the tool and the params as the arguments (<c>{}</c> when there are none, on both sides), the app gets the very same text.
    /// </summary>
    private async Task<SourceReply> MethodAsync(ToolClient client, Guid sub, AppRef app, string method, JsonElement parameters, CancellationToken ct)
    {
        var grant = await julos.StatementAsync(client, sub, app.Origin, method, parameters, null, ct);
        if (!grant.Ok) return grant.Code == JulosCodes.Unavailable ? SourceReply.Unavailable : SourceReply.Refusal(grant.Code!);
        return await PostAsync(app, grant.Value!, Request(method, w => ParamsBody(w, parameters)), ct);
    }

    private static void ParamsBody(Utf8JsonWriter w, JsonElement parameters)
    {
        if (parameters.ValueKind == JsonValueKind.Object) foreach (var p in parameters.EnumerateObject()) p.WriteTo(w);
    }

    /// <summary>The params of <c>tools/list</c>: none, or the cursor of the page before, and <c>"all":true</c> when every tool is asked for (the base's door does not carry <c>all</c> in its cursor, so every page says it again).</summary>
    internal static JsonDocument CursorParams(string? cursor, bool all)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); if (all) w.WriteBoolean("all", true); if (cursor is not null) w.WriteString("cursor", cursor); w.WriteEndObject(); }
        return JsonDocument.Parse(ms.ToArray());
    }

    /// <summary><c>initialize</c> of an app, with a statement of its own (the base's door needs none to answer, a connect key without a statement is refused).</summary>
    public async Task<SourceReply> InitializeAsync(McpClient client, AppRef app, CancellationToken ct)
    {
        if (client.UserId is not { } user || await clients.PersonSubAsync(user, ct) is not { } sub) return SourceReply.Refusal(JulosCodes.NotPermitted);
        using var p = JsonDocument.Parse("""{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"ai","version":"1"}}""");
        return await MethodAsync(ToolClient.Of(client), sub, app, "initialize", p.RootElement.Clone(), ct);
    }

    /// <summary>Keeps the facts of a list that was read to its end (never of one that failed); old entries go.</summary>
    private void Keep(ToolClient client, AppRef app, IReadOnlyDictionary<string, ToolFacts> tools)
    {
        var now = time.GetUtcNow();
        foreach (var old in _facts.Where(f => now - f.Value.At >= FactsLife)) _facts.TryRemove(old.Key, out _);
        _facts[(client.Id, app.Origin)] = (now, tools);
    }

    private static void Note(Dictionary<string, ToolFacts> facts, JsonElement tool)
    {
        if (tool.ValueKind == JsonValueKind.Object && tool.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) facts.TryAdd(n.GetString()!, ToolFacts.Of(tool));
    }

    // ---- tools/list ----

    /// <summary>
    /// The tools of every app, names prefixed. Every page of every app has its own statement. An app that cannot be asked is named in <see cref="AppListing.Skipped"/> and has no tools in the list.
    /// <paramref name="all"/>: every tool the caller may use (<c>"all":true</c> in the params of every page); else only the main tools of each app.
    /// </summary>
    public async Task<AppListing> ListAsync(McpClient client, bool all, CancellationToken ct)
    {
        if (client.UserId is not { } user || await clients.PersonSubAsync(user, ct) is not { } sub)
        {
            var own = await AppsAsync(ct);          // no person: no statements, and no list of JulOS either (JulOS gives such an agent nothing)
            return new([], [.. own.Select(a => (a.Origin, JulosCodes.NotPermitted))], null, JulosCodes.NotPermitted);
        }
        var (apps, listCode) = await TargetsAsync(ToolClient.Of(client), ct);
        if (apps.Count == 0) return new([], [], null, listCode);
        var one = await Task.WhenAll(apps.Select(a => ListOneAsync(ToolClient.Of(client), sub, a, all, ct)));
        return new([.. one.SelectMany(o => o.Tools)], [.. one.Where(o => o.Code is not null).Select(o => (o.App, o.Code!))],
            [.. apps.Select((a, i) => new AppListed(a.Origin, a.Name, one[i].Tools.Count, one[i].Code))], listCode);
    }

    private async Task<(string App, List<JsonElement> Tools, string? Code)> ListOneAsync(ToolClient client, Guid sub, AppRef app, bool all, CancellationToken ct)
    {
        var tools = new List<JsonElement>();
        var facts = new Dictionary<string, ToolFacts>(StringComparer.Ordinal);
        string? cursor = null;
        for (var page = 0; page < MaxPages; page++)
        {
            using var p = CursorParams(cursor, all);
            var reply = await MethodAsync(client, sub, app, "tools/list", p.RootElement.Clone(), ct);
            if (reply.Refused is not null) return (app.Origin, [], reply.Refused);
            if (!reply.Reached || reply.Result is not { } result || !result.TryGetProperty("tools", out var list) || list.ValueKind != JsonValueKind.Array) return (app.Origin, tools, reply.Reached ? "source_error" : reply.Code);
            foreach (var t in list.EnumerateArray())
            {
                Note(facts, t);
                if (Prefixed(t, app.Prefix) is { } shown) tools.Add(shown);
            }
            cursor = result.TryGetProperty("nextCursor", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            if (cursor is null) { if (all) Keep(client, app, facts); break; }
        }
        return (app.Origin, tools, null);
    }

    /// <summary>The tool as the agent sees it: the name behind the prefix, everything else as the app said it; null for a tool whose name does not fit.</summary>
    private static JsonElement? Prefixed(JsonElement tool, string prefix)
    {
        if (tool.ValueKind != JsonValueKind.Object || !tool.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String || McpRules.PrefixedName(prefix, n.GetString()) is not { } shown) return null;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var p in tool.EnumerateObject()) { if (p.NameEquals("name")) w.WriteString("name", shown); else p.WriteTo(w); }
            w.WriteEndObject();
        }
        return JsonDocument.Parse(ms.ToArray()).RootElement.Clone();
    }

    // ---- tools/call ----

    /// <summary>The app a prefixed name belongs to, with the tool's own name; null when no connected app has this prefix.</summary>
    public async Task<(AppRef App, string Tool)?> ResolveAsync(McpClient client, string? name, CancellationToken ct)
    {
        if (McpRules.SplitAppTool(name) is not { } split) return null;
        return (await AppsAsync(ToolClient.Of(client), ct)).FirstOrDefault(a => a.Prefix == split.Prefix) is { } app ? (app, split.Tool) : null;
    }

    public async Task<SourceReply> CallOnceAsync(ToolClient client, Guid sub, string appOrigin, string tool, JsonElement arguments, Guid? proposal, CancellationToken ct, bool goesOut = false)
    {
        var app = (await AppsAsync(client, ct)).FirstOrDefault(a => string.Equals(a.Origin, appOrigin, StringComparison.OrdinalIgnoreCase));
        return app is null ? SourceReply.Unavailable : await CallOnceAsync(client, sub, app, tool, arguments, proposal, goesOut, ct);
    }

    private async Task<SourceReply> CallOnceAsync(ToolClient client, Guid sub, AppRef app, string tool, JsonElement arguments, Guid? proposal, bool goesOut, CancellationToken ct)
    {
        var grant = await julos.StatementAsync(client, sub, app.Origin, tool, arguments, proposal, ct, goesOut);
        // JulOS gave no answer to the request for the approved statement: it may have used the approval up, so it is not known whether anything can have run. A clear refusal (a code) is clear.
        if (!grant.Ok) return grant.Code == JulosCodes.Unavailable ? (proposal is not null ? SourceReply.NoAnswer : SourceReply.Unavailable) : SourceReply.Refusal(grant.Code!);
        var body = Request("tools/call", w =>
        {
            w.WriteString("name", tool);
            w.WritePropertyName("arguments"); JulosStatements.WriteArguments(w, arguments);
        });
        return await PostAsync(app, grant.Value!, body, ct);
    }

    /// <summary>
    /// The call of an agent: one call with a fresh statement. When the app asks for the person's approval (<c>approval_needed</c>, <c>step_up_needed</c>) the call goes on in <see cref="ApprovalFlow"/>: the request waits for the person INSIDE this call.
    /// <paramref name="known"/> is what the chat's own tool list says about the tool; without it (the door of the agents) the app's full list is read first. An answer of the app marks the chat (<see cref="ChatMarks"/>) BEFORE it is given back.
    /// <para><b>The wall:</b> a write (a tool that does not say <c>readOnlyHint: true</c>, or that gives something out) of a chat that read text of strangers is NOT sent to the app first: it goes straight to the approval of the person,
    /// so no "yes for this chat", no automatic access and no freed tool at JulOS can run it. <paramref name="batch"/> names the text of strangers the other calls of the model's same answer are about to read.</para>
    /// </summary>
    public async Task<SourceReply> CallAsync(McpClient client, AppRef app, string tool, string shownName, JsonElement arguments, IMcpProgress? progress, CancellationToken ct, ToolFacts? known = null, IReadOnlyList<string>? batch = null)
    {
        var scope = MarkScope.Of(client);
        using var flight = marks.Enter(scope);
        if (client.UserId is not { } user || await clients.PersonSubAsync(user, ct) is not { } sub) return SourceReply.Refusal(JulosCodes.NotPermitted);
        var who = ToolClient.Of(client);
        var facts = known;
        if (facts is null)
        {
            (facts, var refused) = await FactsAsync(who, sub, app, tool, ct);
            // not known only because the app takes no more calls for now: nothing is proposed to the person for that
            if (refused == TooManyCalls) return ApprovalFlow.Said(TooManyCalls, "Too many calls to this app: try again in a minute. Nothing was done.", TooManyCalls);
            if (refused is not null) return SourceReply.Refusal(refused);          // JulOS releases nothing for this app: the call would be refused too
        }
        var source = ChatMarks.Entry(ChatRules.Source(shownName), app.Name);
        var foreign = ForeignTools.Is(app.Prefix, tool, facts);
        flight.Reads(foreign && facts.ReadOnly != false ? source : null);

        IReadOnlyList<string> pushed = [];          // the text of strangers this write could come from
        if (facts.ReadOnly != true || facts.Outside == true)
        {
            var beside = await flight.BesideAsync(ct);          // the calls beside first, the marks after: a read that ends in between has written its mark before it left
            pushed = [.. (await marks.ReadingAsync(scope, ct)).Foreign.Union(beside).Union(batch ?? [])];
        }

        var goesOut = facts.GoesOut(app.Prefix, tool);
        if (UpdateTools.Is(app.Prefix, tool) && UpdateTools.PicksVersion(arguments)) goesOut = true;
        var update = scope.Conversation is null && UpdateTools.Is(app.Prefix, tool);
        if (update && !goesOut) goesOut = !await marks.UpdateAllowedAsync(scope, ct);          // an agent's chat: the first update asks, also with automatic access
        SourceReply reply;
        if (pushed.Count > 0) reply = await flow.RunAsync(this, client, user, sub, app, tool, shownName, arguments, new ApprovalRefusal(ApprovalFlow.NeedsApproval, null), ForApproval(Danger(facts)), goesOut, pushed, progress, ct);
        else
        {
            reply = await CallOnceAsync(who, sub, app, tool, arguments, null, goesOut, ct);
            if (ApprovalFlow.RefusalOf(reply) is { } refusal) reply = await flow.RunAsync(this, client, user, sub, app, tool, shownName, arguments, refusal, ForApproval(Danger(facts)), goesOut, pushed, progress, ct);
        }
        // sent, and no answer came: it may have been made. "Not reachable" would invite a repeat
        if (reply.Unclear && facts.ReadOnly != true)
        {
            await flow.UnclearLineAsync(client.Name, shownName);
            return ApprovalFlow.Said("approval_unclear", "The change was sent to the app, and no answer came: it may have been made. It was not repeated. Look at the app before you try again.", "approval_unclear");
        }
        if (!FromApp(reply)) return reply;
        if (update && reply.Code == "approval_done") await marks.AllowUpdatesAsync(scope);
        try { await marks.AddAsync(scope, source, foreign, CancellationToken.None); }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException)
        {
            log.LogError(e, "Apps: the mark of a chat could not be written; the answer is held back");
            // the app has answered: a change may have been made, so "not reachable" (which invites a repeat) is only for a read
            if (facts.ReadOnly == true) return SourceReply.Unavailable;
            if (reply.Code != "approval_done") await flow.UnclearLineAsync(client.Name, shownName);          // the flow wrote its own line
            return ApprovalFlow.Said("approval_unclear", "The change was sent to the app and may have been made; its answer is held back. Look at the app before you try again.", "approval_unclear");
        }
        return reply;
    }

    /// <summary>Whether the reply holds words of the app (its result or its error): everything else is a line of this app.</summary>
    public static bool FromApp(SourceReply reply) =>
        reply.Reached && reply.Refused is null && reply.Code != TooManyCalls && (!reply.Code.StartsWith("approval_", StringComparison.Ordinal) || reply.Code == "approval_done");

    /// <summary>What the app's full list says about the tool; <see cref="ToolFacts.Unknown"/> when it could not be read (the app or the tool is not there, a page failed, too many pages). <c>Refused</c>: JulOS releases no statement for this app.</summary>
    private async Task<(ToolFacts Facts, string? Refused)> FactsAsync(ToolClient client, Guid sub, AppRef app, string tool, CancellationToken ct)
    {
        if (_facts.TryGetValue((client.Id, app.Origin), out var kept) && time.GetUtcNow() - kept.At < FactsLife)
            return (kept.Tools.GetValueOrDefault(tool) ?? ToolFacts.Unknown, null);
        try
        {
            var facts = new Dictionary<string, ToolFacts>(StringComparer.Ordinal);
            string? cursor = null;
            for (var page = 0; page < MaxPages; page++)
            {
                using var p = CursorParams(cursor, all: true);          // a dangerous tool that is not a main tool must not be read as "routine"
                var reply = await MethodAsync(client, sub, app, "tools/list", p.RootElement.Clone(), ct);
                if (reply.Refused is not null) return (ToolFacts.Unknown, reply.Refused);
                if (TooMany(reply)) return (facts.GetValueOrDefault(tool) ?? ToolFacts.Unknown, facts.ContainsKey(tool) ? null : TooManyCalls);
                if (!reply.Reached || reply.Result is not { } result || !result.TryGetProperty("tools", out var list) || list.ValueKind != JsonValueKind.Array) return (facts.GetValueOrDefault(tool) ?? ToolFacts.Unknown, null);
                foreach (var t in list.EnumerateArray()) Note(facts, t);
                cursor = result.TryGetProperty("nextCursor", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                if (cursor is null) { Keep(client, app, facts); break; }
            }
            return (facts.GetValueOrDefault(tool) ?? ToolFacts.Unknown, null);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Apps: the list of an app could not be read ({Type})", e.GetType().Name); }
        return (ToolFacts.Unknown, null);
    }

    /// <summary>Whether the app's door refused because it takes no more calls for now (the base's door: HTTP 429, <c>data.code</c> rate_limited or busy).</summary>
    private static bool TooMany(SourceReply reply) =>
        reply.Error is { ValueKind: JsonValueKind.Object } error && error.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object
        && data.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String && code.GetString() is "rate_limited" or "busy";

    public async Task<string> DangerOfAsync(ToolClient client, Guid sub, string appOrigin, string tool, CancellationToken ct) => Danger((await FactsOfAsync(client, sub, appOrigin, tool, ct)).Facts);

    /// <summary>What the list of the app at this origin says about the tool, and what JulOS is told as <c>goesOut</c> for it (<see cref="ToolFacts.GoesOut"/>); not known (and going out) when it could not be read.</summary>
    public async Task<(ToolFacts Facts, bool GoesOut)> FactsOfAsync(ToolClient client, Guid sub, string appOrigin, string tool, CancellationToken ct, JsonElement arguments = default)
    {
        var app = (await AppsAsync(client, ct)).FirstOrDefault(a => string.Equals(a.Origin, appOrigin, StringComparison.OrdinalIgnoreCase));
        if (app is null) return (ToolFacts.Unknown, true);
        var facts = (await FactsAsync(client, sub, app, tool, ct)).Facts;
        return (facts, facts.GoesOut(app.Prefix, tool) || UpdateTools.Is(app.Prefix, tool) && UpdateTools.PicksVersion(arguments));
    }

    /// <summary>The danger the list's facts mean: not known, dangerous (it deletes, or gives something out: <c>_meta.outside</c>), else routine; a wrong "routine" is caught by the app (step_up_needed).</summary>
    public static string Danger(ToolFacts facts) => !facts.Known ? DangerUnknown : facts.Destructive || facts.Outside == true ? Dangerous : Routine;
}
