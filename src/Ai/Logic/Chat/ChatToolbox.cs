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

/// <summary>One tool the model may use: the name as the door shows it (<c>julos.hosts_list</c>, <c>todo_add_item</c>), its text and the schema of its arguments. <see cref="ReadOnly"/> is the app's own <c>readOnlyHint</c> (the daily note uses only such tools).
/// <see cref="Transient"/> is the tool's own <c>_meta.transient</c> (its answer is only for the moment, TOOL-01).</summary>
public sealed record ChatTool(string Name, string Description, string SchemaJson, bool ReadOnly = false, bool Transient = false);

/// <summary>The tools of one turn: the agent (null when the tools are off), the tools with their provider-safe names, and why there are none (<see cref="Off"/>: a code with a text).</summary>
public sealed record ChatToolSet(McpClient? Client, IReadOnlyList<ChatTool> Tools, ToolNameMap Names, string? Off)
{
    public static ChatToolSet None(string? why, McpClient? client = null) => new(client, [], AiToolNames.Map([]), why);

    /// <summary>The set with one more tool of the chat itself (<c>memory_propose</c>); a tool of the sources with the same name is dropped, so the name means one thing. Having a tool ends the "no tools" state of the sources.</summary>
    public ChatToolSet With(ChatTool own)
    {
        var tools = new List<ChatTool>(Tools.Where(t => t.Name != own.Name)) { own };
        return new ChatToolSet(Client, tools, AiToolNames.Map(tools.Select(t => t.Name)), Off == "tools_none" ? null : Off);
    }
}

/// <summary>What one tool call came to: <see cref="State"/> is ok, error, denied, ended, unclear, not_permitted, unavailable, unknown_tool or blocked; <see cref="Text"/> is the result as data (capped at 8 KB) or a short sentence.
/// <see cref="Transient"/>: the result (or its tool) carries <c>_meta.transient</c>; the model sees <see cref="Text"/> in this turn only, and the chat stores <see cref="Kept"/> (a short line, never the content).</summary>
public sealed record ChatToolResult(string State, string Text, bool Transient = false)
{
    /// <summary>What is stored and handed to later turns.</summary>
    public string Kept => Transient ? ChatRules.TransientLine(Text) : Text;
}

/// <summary>
/// The tools of the chat: the same paths as the door of the agents (<see cref="McpRoutes"/>): JulOS and the apps of the family through <see cref="JulosSource"/> and <see cref="AppSource"/>, every call with a statement JulOS signs for this agent and its person,
/// every write through <see cref="ApprovalFlow"/> (the person's yes, unchanged), and the same history line (client, tool, result code; never an argument or an answer). The door's switch counts too: with the door off no agent has tools.
/// </summary>
public sealed class ChatToolbox(ChatAgentStore agents, McpSettingsStore settings, McpClientAppStore seen, McpAuditStore audit, JulosSource julos, AppSource apps, TimeProvider time, ILogger<ChatToolbox> log)
{
    public const int MaxTools = 128;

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

        var (own, code) = await julos.ListAsync(client, ct);
        var julosCode = code;
        AppListing listing;
        try { listing = await apps.ListAsync(client, ct); }
        catch (Exception e) when (e is not OperationCanceledException) { listing = new AppListing([], []); }
        if (listing.Tools.Count > 0 && code != "ok") code = "ok";
        await AuditAsync(client, "tools/list", code);
        try { await seen.RecordAsync(client.Id, McpClientAppStore.Of(julosCode, own.Count, listing.Listed, time.GetUtcNow()), CancellationToken.None); }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogWarning("Chat: the apps of a tool list could not be recorded ({Type})", e.GetType().Name); }

        var tools = new List<ChatTool>();
        foreach (var t in own.Concat(listing.Tools))
        {
            if (tools.Count >= MaxTools) break;
            if (t.ValueKind != JsonValueKind.Object || !t.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String || n.GetString() is not { Length: > 0 } name) continue;
            var description = t.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
            tools.Add(new ChatTool(name, description.Length > 1000 ? description[..1000] : description, t.TryGetProperty("inputSchema", out var schema) && schema.ValueKind == JsonValueKind.Object ? schema.GetRawText() : "{}",
                t.TryGetProperty("annotations", out var an) && an.ValueKind == JsonValueKind.Object && an.TryGetProperty("readOnlyHint", out var ro) && ro.ValueKind == JsonValueKind.True,
                IsTransient(t)));
        }
        return new ChatToolSet(client, tools, AiToolNames.Map(tools.Select(t => t.Name)), tools.Count == 0 ? "tools_none" : null);
    }

    /// <summary>
    /// Runs one tool the model asked for. <paramref name="name"/> is the original name (the engine mapped it back; a name that is not in the list of this turn is <c>unknown_tool</c> and its text never reaches the history). A write waits for the
    /// person inside this call (<paramref name="progress"/> hears the request id at once). Nothing is ever thrown for a source that fails: the model is told.
    /// </summary>
    public async Task<ChatToolResult> CallAsync(ChatToolSet set, string? name, string argumentsJson, IMcpProgress progress, CancellationToken ct)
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
        try
        {
            if (McpRules.IsJulosTool(name)) reply = await julos.CallAsync(client, name[McpRules.JulosPrefix.Length..], args, ct);
            else if (await apps.ResolveAsync(client, name, ct) is { } target) reply = await apps.CallAsync(client, target.App, target.Tool, name, args, progress, ct);
            else { await AuditAsync(client, "unknown", "unknown_tool"); return new ChatToolResult("unknown_tool", "There is no such tool."); }
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Chat: {Tool} failed ({Type})", name, e.GetType().Name); reply = SourceReply.Unavailable; }

        // the approval flow wrote its own lines (where they happen, also for a worker that runs after the person left); every other result gets its line here, as at the door
        var flowWroteIt = reply.Refused is null && reply.Code.StartsWith("approval_", StringComparison.Ordinal);
        if (!flowWroteIt && !await AuditAsync(client, name, reply.ResultCode)) return new ChatToolResult("error", "The history could not be written; the tool result was held back.");
        var described = Describe(reply, name);
        return described.State is "ok" or "error" && set.Tools.First(t => t.Name == name).Transient ? described with { Transient = true } : described;
    }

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
