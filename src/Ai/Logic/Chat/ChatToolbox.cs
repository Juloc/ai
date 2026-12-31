using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ai.Integrations;
using Base.Data;
using Npgsql;

namespace Ai;

/// <summary>
/// The built-in agent of a person (table <c>mcp_clients</c>, <c>kind = 'chat'</c>, one per person): the chat runs its tools as this client, so it is listed on the agents page, can be blocked there and JulOS decides which apps it may use exactly as for any
/// other agent. It has a key hash nobody knows (random bytes that were never given to anybody), so it can never come in through the door: the door finds a client by the hash of a key.
/// </summary>
public sealed class ChatAgentStore(DataSources data)
{
    /// <summary>The agent of this person; made at the first use. <paramref name="person"/> is the person's name for the agent's name ("Chat (ines)").</summary>
    public async Task<McpClient> EnsureAsync(Guid userId, string person, CancellationToken ct)
    {
        var sql = $"select {McpClientStore.Columns} from mcp_clients where user_id = $1 and kind = 'chat'";
        if ((await data.Write.QueryAsync(sql, r => McpClientStore.Read(r), ct, userId)).FirstOrDefault() is { } found) return found;
        var name = ChatRules.AgentName(person);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                await data.Write.ExecAsync("insert into mcp_clients (id, name, key_hash, key_hint, user_id, kind) values ($1, $2, $3, '----', $4, 'chat') on conflict do nothing", ct,
                    Base.Core.Ids.New(), name, SHA256.HashData(RandomNumberGenerator.GetBytes(32)), userId);
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { }
            if ((await data.Write.QueryAsync(sql, r => McpClientStore.Read(r), ct, userId)).FirstOrDefault() is { } made) return made;
            // the name was taken by an agent somebody made: add a short mark of the person and try again
            name = ChatRules.AgentName(person + " " + userId.ToString("N")[..(4 + attempt * 2)]);
        }
        throw new InvalidOperationException("The chat agent could not be made.");
    }
}

/// <summary>One tool the model may use: the name as the door shows it (<c>todo_add_item</c>), its text and the schema of its arguments. <see cref="ReadOnly"/> is the app's own <c>readOnlyHint</c> (the daily note uses only such tools).
/// <see cref="Transient"/> is the tool's own <c>_meta.transient</c> (its answer is only for the moment, TOOL-01). <see cref="Destructive"/> is its <c>destructiveHint</c> (it deletes).</summary>
public sealed record ChatTool(string Name, string Description, string SchemaJson, bool ReadOnly = false, bool Transient = false, bool Destructive = false, ToolFacts? Facts = null);

/// <summary>What <c>find_tools</c> keeps for the turn of one chat (never across turns): the list of ALL tools (asked once) and the names of the tools found so far, oldest first.</summary>
public sealed class FindState
{
    public AppListing? Listing { get; set; }
    public List<string> Found { get; } = [];
}

/// <summary>The tools of one turn: the agent (null when the tools are off), the tools with their provider-safe names, and why there are none (<see cref="Off"/>: a code with a text).</summary>
public sealed record ChatToolSet(McpClient? Client, IReadOnlyList<ChatTool> Tools, ToolNameMap Names, string? Off, FindState? Find = null)
{
    public static ChatToolSet None(string? why, McpClient? client = null) => new(client, [], AiToolNames.Map([]), why);

    /// <summary>The set with one more tool of the chat itself (<c>memory_propose</c>); a tool of the sources with the same name is dropped, so the name means one thing. Having a tool ends the "no tools" state of the sources.</summary>
    public ChatToolSet With(ChatTool own)
    {
        var tools = new List<ChatTool>(Tools.Where(t => t.Name != own.Name)) { own };
        return new ChatToolSet(Client, tools, AiToolNames.Map(tools.Select(t => t.Name)), Off == "tools_none" ? null : Off, Find);
    }

    /// <summary>
    /// The set with the tools <c>find_tools</c> found added. At most <paramref name="max"/> tools go to the provider: the oldest found tools are dropped first, a tool that was in the set before (the main tools, the chat's own) never. A tool the set already holds is not added twice.
    /// </summary>
    public ChatToolSet WithFound(IEnumerable<ChatTool> add, int max)
    {
        var state = Find ?? new FindState();
        var tools = new List<ChatTool>(Tools);
        var older = state.Found.Count;          // the found tools of earlier calls come first in the list
        foreach (var t in add)
            if (tools.All(x => x.Name != t.Name)) { tools.Add(t); state.Found.Add(t.Name); }
        while (tools.Count > max && state.Found.Count > 0)
        {
            // the oldest found tool goes first; when only the new hits are left, the last (the lowest ranked) one goes
            var index = older > 0 ? 0 : state.Found.Count - 1;
            var drop = state.Found[index];
            state.Found.RemoveAt(index);
            if (older > 0) older--;
            tools.RemoveAll(x => x.Name == drop);
        }
        return new ChatToolSet(Client, tools, AiToolNames.Map(tools.Select(t => t.Name)), Off == "tools_none" ? null : Off, state);
    }
}

/// <summary>What one tool call came to: <see cref="State"/> is ok, error, denied, ended, unclear, not_permitted, unavailable, unknown_tool or blocked; <see cref="Text"/> is the result as data (capped at 8 KB) or a short sentence.
/// <see cref="Transient"/>: the result (or its tool) carries <c>_meta.transient</c>; the model sees <see cref="Text"/> in this turn only, and the chat stores <see cref="Kept"/> (a short line, never the content).</summary>
public sealed record ChatToolResult(string State, string Text, bool Transient = false)
{
    /// <summary>What is stored and handed to later turns.</summary>
    public string Kept => Transient ? ChatRules.TransientLine(Text) : Text;

    /// <summary>The source of an answer as the marks keep it, with the app's shown name (<see cref="ChatMarks.Entry"/>); null for a line of the chat's own.</summary>
    public string? Entry { get; init; }
}

/// <summary>
/// The tools of the chat: the same paths as the door of the agents (<see cref="McpRoutes"/>): the apps of the family through <see cref="AppSource"/>, every call with a statement JulOS signs for this agent and its person,
/// every write through <see cref="ApprovalFlow"/> (the person's yes, unchanged), and the same history line (client, tool, result code; never an argument or an answer). The door's switch counts too: with the door off no agent has tools.
/// </summary>
public sealed class ChatToolbox(ChatAgentStore agents, McpSettingsStore settings, McpClientAppStore seen, McpAuditStore audit, AppSource apps, TimeProvider time, ILogger<ChatToolbox> log)
{
    public const int MaxTools = 128;
    /// <summary>Room kept for the chat's own tools (<c>memory_propose</c>, <c>suggest</c>, <c>find_tools</c>) that the engine adds after the tools of the apps: the main tools of the apps fill at most <see cref="MaxTools"/> minus this, so everything that goes to the provider stays within <see cref="MaxTools"/>.</summary>
    public const int OwnToolRoom = 3;
    /// <summary>Room kept for what <c>find_tools</c> finds (three searches of <see cref="MaxFound"/>): with many apps the main tools alone would fill the whole list, and nothing that was found could ever be loaded.</summary>
    public const int FoundRoom = 3 * MaxFound;
    /// <summary>How many main tools of the apps a turn starts with at most; the others are found by <c>find_tools</c>.</summary>
    public const int MainRoom = MaxTools - OwnToolRoom - FoundRoom;

    private async Task<bool> AuditAsync(McpClient client, string tool, string result)
    {
        try { await audit.AddAsync(client.Name, tool, result, CancellationToken.None); return true; }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogError(e, "Chat: the history could not be written"); return false; }
    }

    /// <summary>The agent of the person when it may use tools now (the door is on, the agent is not blocked or expired); null otherwise. For the press of a suggestion card, which asks the app about the danger of its tool as this agent.</summary>
    public async Task<McpClient?> ActiveAgentAsync(Guid userId, string person, CancellationToken ct)
    {
        var client = await agents.EnsureAsync(userId, person, ct);
        return await settings.EnabledAsync(ct) && client.Active && !client.IsExpired(time.GetUtcNow()) ? client : null;
    }

    /// <summary>The agent of the person and what it may use now (JulOS and the apps are asked; a source that does not answer simply has no tools).</summary>
    public async Task<ChatToolSet> OpenAsync(Guid userId, string person, CancellationToken ct)
    {
        var client = await agents.EnsureAsync(userId, person, ct);
        if (!await settings.EnabledAsync(ct)) return ChatToolSet.None("tools_off", client);
        if (!client.Active) { await AuditAsync(client, "-", "client_blocked"); return ChatToolSet.None("tools_blocked", client); }
        if (client.IsExpired(time.GetUtcNow())) return ChatToolSet.None("tools_blocked", client);

        AppListing listing;
        try { listing = await apps.ListAsync(client, all: false, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { listing = new AppListing([], [], null, AppSource.SourceUnavailable); }
        await AuditAsync(client, "tools/list", listing.Tools.Count > 0 ? "ok" : listing.JulosCode ?? "ok");
        try { await seen.RecordAsync(client.Id, McpClientAppStore.Of(listing.JulosCode, listing.Listed, time.GetUtcNow()), CancellationToken.None); }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogWarning("Chat: the apps of a tool list could not be recorded ({Type})", e.GetType().Name); }

        var tools = Share([.. listing.Tools.Select(ToChatTool).OfType<ChatTool>()], MainRoom);
        return new ChatToolSet(client, tools, AiToolNames.Map(tools.Select(t => t.Name)), tools.Count == 0 ? "tools_none" : null, new FindState());
    }

    /// <summary>
    /// At most <paramref name="room"/> of the tools, shared fairly: the apps take turns, so an app with many tools never pushes another one out. Within an app the tools that only read come first (they answer a question), then the others, each in the
    /// order of the app. When all fit, all stay; what is kept stands in the order of the list.
    /// </summary>
    public static List<ChatTool> Share(IReadOnlyList<ChatTool> tools, int room)
    {
        if (tools.Count <= room) return [.. tools];
        var apps = tools.Select((tool, place) => (tool, place)).GroupBy(x => McpRules.SplitAppTool(x.tool.Name)?.Prefix ?? "").Select(g => g.OrderBy(x => x.tool.ReadOnly ? 0 : 1).ThenBy(x => x.place).ToList()).ToList();
        var kept = new List<(ChatTool Tool, int Place)>();
        for (var turn = 0; kept.Count < room; turn++)
            foreach (var app in apps)
                if (turn < app.Count && kept.Count < room) kept.Add(app[turn]);
        return [.. kept.OrderBy(x => x.Place).Select(x => x.Tool)];
    }

    /// <summary>One tool of a list as the model sees it; null for an entry without a name.</summary>
    internal static ChatTool? ToChatTool(JsonElement t)
    {
        if (t.ValueKind != JsonValueKind.Object || !t.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String || n.GetString() is not { Length: > 0 } name) return null;
        var description = t.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
        var hints = t.TryGetProperty("annotations", out var an) && an.ValueKind == JsonValueKind.Object ? an : default;
        bool Hint(string key) => hints.ValueKind == JsonValueKind.Object && hints.TryGetProperty(key, out var h) && h.ValueKind == JsonValueKind.True;
        return new ChatTool(name, description.Length > 1000 ? description[..1000] : description, t.TryGetProperty("inputSchema", out var schema) && schema.ValueKind == JsonValueKind.Object ? schema.GetRawText() : "{}",
            Hint("readOnlyHint"), IsTransient(t), Hint("destructiveHint"), ToolFacts.Of(t));
    }

    // ---- find_tools ----

    public const string FindToolName = "find_tools";
    public const int MaxFound = 8;

    /// <summary>The tool of the chat itself that loads further tools into the running turn (docs/CHAT.md). It reads the list of all tools, changes nothing and runs no tool.</summary>
    public static readonly ChatTool FindTool = new(FindToolName,
        "Search the tools of all apps by a few words of what you need and load the best matches (at most 8) so you can call them right after. Use it when no listed tool fits; found tools can be called right after. It only looks: it changes and runs nothing.",
        """{"type":"object","properties":{"query":{"type":"string","maxLength":200,"description":"a few words of what you need, for example: delete a calendar entry"},"app":{"type":"string","description":"optional: only tools whose name starts with this app prefix, for example calendar"}},"required":["query"]}""",
        ReadOnly: true);

    /// <summary>The words of a text: lower case, letters and digits, at least three characters (shorter ones match everything).</summary>
    internal static List<string> Words(string? text) =>
        [.. System.Text.RegularExpressions.Regex.Split((text ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length >= 3).Distinct()];

    /// <summary>The score of a tool for the words of a query: a word in the name counts three, in the description one. The app's prefix is not part of the name here (it is in every name of the app; <c>app</c> of the call narrows to an app).</summary>
    internal static int Score(IReadOnlyList<string> words, ChatTool tool)
    {
        var name = (McpRules.SplitAppTool(tool.Name)?.Tool ?? tool.Name).ToLowerInvariant().Replace('_', ' ');
        var description = tool.Description.ToLowerInvariant();
        return words.Sum(w => (name.Contains(w, StringComparison.Ordinal) ? 3 : 0) + (description.Contains(w, StringComparison.Ordinal) ? 1 : 0));
    }

    /// <summary>
    /// The call of <c>find_tools</c>: the list of ALL tools is asked once per turn (kept in the set, never across turns), the best matches that the set does not hold yet are added to the set (the next round of the model gets their definitions and
    /// <see cref="CallAsync"/> accepts them) and told to the model as data: name, text and whether the tool reads, changes or deletes. Nothing is run. One history line, as for a tool list.
    /// </summary>
    public async Task<(ChatToolResult Result, ChatToolSet Set)> FindAsync(ChatToolSet set, string argumentsJson, CancellationToken ct)
    {
        if (set.Client is not { } client) return (new ChatToolResult("blocked", "Tools are not available in this chat."), set);
        if (set.Find is null) set = set with { Find = new FindState() };          // one state for the whole turn: every set this call gives back carries the same one (the list is asked once)
        string? query = null, app = null;
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                query = doc.RootElement.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString() : null;
                app = doc.RootElement.TryGetProperty("app", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
            }
        }
        catch (JsonException) { }
        var words = Words(query is { Length: > 200 } ? query[..200] : query);
        if (words.Count == 0) return (new ChatToolResult("error", "query is needed: a few words of what you need."), set);

        var state = set.Find;
        if (state.Listing is null)
        {
            try { state.Listing = await apps.ListAsync(client, all: true, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { state.Listing = new AppListing([], [], null, AppSource.SourceUnavailable); }
        }
        var listing = state.Listing;
        if (!await AuditAsync(client, "tools/list", listing.Tools.Count > 0 ? "ok" : listing.JulosCode ?? "ok")) return (new ChatToolResult("error", "The history could not be written; the search was held back."), set);

        var prefix = string.IsNullOrWhiteSpace(app) ? null : app.Trim();
        var candidates = new List<(ChatTool Tool, int Score)>();
        foreach (var t in listing.Tools)
        {
            if (ToChatTool(t) is not { } tool || set.Tools.Any(x => x.Name == tool.Name) || McpRules.SplitAppTool(tool.Name) is null) continue;
            if (prefix is not null && !tool.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (Score(words, tool) is > 0 and var score) candidates.Add((tool, score));
        }
        var hits = candidates.OrderByDescending(c => c.Score).ThenBy(c => c.Tool.Name, StringComparer.Ordinal).Take(MaxFound).Select(c => c.Tool).ToList();
        var next = set.WithFound(hits, MaxTools);
        var kept = hits.Where(h => next.Tools.Any(x => x.Name == h.Name)).ToList();

        string Effect(ChatTool t) => t.Destructive ? "deletes" : t.ReadOnly ? "reads" : "changes";
        if (kept.Count == 0)
            return (new ChatToolResult("ok", hits.Count == 0 ? "No further tool matches. Say so to the person or answer without a tool." : "Tools were found but there is no room for them in this chat."), next);
        var sb = new StringBuilder();
        foreach (var t in kept)
            sb.Append("- ").Append(t.Name).Append(" (").Append(Effect(t)).Append("): ").Append(t.Description.Length > 300 ? t.Description[..300] : t.Description).Append('\n');
        var text = ChatRules.OutsideData("find_tools", ChatRules.CapToolResult(sb.ToString().TrimEnd(), ChatRules.OutsideOverhead("find_tools"))) + "\n" + ChatRules.FoundToolsLine;
        return (new ChatToolResult("ok", text), next);
    }

    /// <summary>
    /// Runs one tool the model asked for. <paramref name="name"/> is the original name (the engine mapped it back; a name that is not in the list of this turn is <c>unknown_tool</c> and its text never reaches the history). A write waits for the
    /// person inside this call (<paramref name="progress"/> hears the request id at once). Nothing is ever thrown for a source that fails: the model is told.
    /// </summary>
    public async Task<ChatToolResult> CallAsync(ChatToolSet set, string? name, string argumentsJson, IMcpProgress progress, CancellationToken ct, IReadOnlyList<string>? batch = null)
    {
        if (set.Client is not { } client) return new ChatToolResult("blocked", "Tools are not available in this chat.");
        if (name is null || set.Tools.All(t => t.Name != name))
        {
            await AuditAsync(client, "unknown", "unknown_tool");
            return new ChatToolResult("unknown_tool", "There is no such tool. Use only the tools you were given.");
        }
        JsonElement args;
        try { using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson); args = doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : default; }
        catch (JsonException) { args = default; }
        if (args.ValueKind != JsonValueKind.Object) return new ChatToolResult("error", "The arguments of the call are not a JSON object.");

        SourceReply reply;
        string? entry = null;
        try
        {
            if (await apps.ResolveAsync(client, name, ct) is { } target)
            {
                entry = ChatMarks.Entry(ChatRules.Source(name), target.App.Name);
                reply = await apps.CallAsync(client, target.App, target.Tool, name, args, progress, ct, set.Tools.First(t => t.Name == name).Facts, batch);
            }
            else { await AuditAsync(client, "unknown", "unknown_tool"); return new ChatToolResult("unknown_tool", "There is no such tool."); }
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Chat: {Tool} failed ({Type})", name, e.GetType().Name); reply = SourceReply.Unavailable; }

        // the approval flow wrote its own lines (where they happen, also for a worker that runs after the person left); every other result gets its line here, as at the door
        var flowWroteIt = reply.Refused is null && reply.Code.StartsWith("approval_", StringComparison.Ordinal);
        if (!flowWroteIt && !await AuditAsync(client, name, reply.ResultCode)) return new ChatToolResult("error", "The history could not be written; the tool result was held back.");
        var described = Describe(reply, name) with { Entry = entry };
        return described.State is "ok" or "error" && set.Tools.First(t => t.Name == name).Transient ? described with { Transient = true } : described;
    }

    /// <summary>The source of a call that reads text of strangers ("mail/read_mail"), or null: what a write of the same answer of the model has to know before either runs.</summary>
    public static string? ForeignRead(ChatToolSet set, string? name) =>
        set.Tools.FirstOrDefault(t => t.Name == name) is { Facts: { ReadOnly: not false } facts } && McpRules.SplitAppTool(name) is { } split && ForeignTools.Is(split.Prefix, split.Tool, facts) ? ChatRules.Source(name) : null;

    /// <summary>True when an object carries <c>"_meta": {"transient": true}</c> (a list entry or a result, TOOL-01).</summary>
    internal static bool IsTransient(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty("_meta", out var m) && m.ValueKind == JsonValueKind.Object && m.TryGetProperty("transient", out var t) && t.ValueKind == JsonValueKind.True;

    /// <summary>The state and the text of a source's answer, pure: text parts of the result joined, capped at 8 KB. The text of an ok answer is outside data (<see cref="ChatRules.OutsideData"/>, source from <paramref name="tool"/>): the model, the stored step and the later turns all hold the wrapped form. Lines of this app stay as they are.</summary>
    public static ChatToolResult Describe(SourceReply reply, string? tool = null)
    {
        switch (reply)
        {
            case { Refused: "not_permitted" }: return new ChatToolResult("not_permitted", "JulOS does not let this chat use this app.");
            case { Refused: not null }: return new ChatToolResult("error", "JulOS did not release the call.");
            case { Reached: false }: return new ChatToolResult("unavailable", "The source could not be reached.");
            // the app is stopping while the call waited for the person: the step stays "waiting" (the request is still open); the chat has no ai.approval_wait, so the text of the door is not passed on
            case { Code: ApprovalFlow.OpenCode }: return new ChatToolResult("waiting", "The request is still open: the person can still allow it and it then runs by itself. Do not call the tool again.");
            // another call is carrying it out: the chat has no ai.approval_wait either
            case { Code: ApprovalFlow.RunningCode }: return new ChatToolResult("running", "The person allowed it and it is being carried out right now. Do not call the tool again.");
        }
        var state = reply.Code switch { "approval_denied" => "denied", "approval_ended" or "approval_gone" or "approval_expired" => "ended", "approval_unclear" => "unclear", _ => null };
        if (reply.Error is { } err)
            return new ChatToolResult("error", err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                ? ChatRules.OutsideData(ChatRules.Source(tool), ChatRules.CapToolResult(ChatRules.Neutralise(m.GetString()), ChatRules.OutsideOverhead(ChatRules.Source(tool))))   // the source's own words: outside data
                : "The source answered with an error.");
        var sb = new StringBuilder();
        var isError = false;
        if (reply.Result is { ValueKind: JsonValueKind.Object } result)
        {
            isError = result.TryGetProperty("isError", out var ie) && ie.ValueKind == JsonValueKind.True;
            if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                foreach (var part in content.EnumerateArray())
                    if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                    {
                        if (sb.Length > 0) sb.Append('\n');
                        sb.Append(t.GetString());
                        if (sb.Length > ChatRules.MaxToolResultBytes) break;          // more than the cap is never needed
                    }
        }
        var final = state ?? (isError ? "error" : "ok");
        var source = ChatRules.Source(tool);
        // an app's own error text (isError) is outside data too: it may carry what the app read
        var text = final == "ok" || state is null && isError ? ChatRules.OutsideData(source, ChatRules.CapToolResult(ChatRules.Neutralise(sb.ToString()), ChatRules.OutsideOverhead(source))) : ChatRules.CapToolResult(sb.ToString());
        return new ChatToolResult(final, text, final is "ok" or "error" && reply.Result is { } r && IsTransient(r));
    }
}
