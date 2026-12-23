using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Ai.Integrations;

/// <summary>
/// The caller of a JulOS door and how JulOS knows it. An agent (<see cref="Kind"/> <c>agent</c>) is a client JulOS knows: the id and the name go in the headers <c>X-Tool-Client</c> and <c>X-Tool-Client-Name</c>, <see cref="Chat"/> is the derived id of the chat of the
/// call (none for the worker, which runs after the agent left). A card (<see cref="Kind"/> <c>card</c>, <see cref="Card"/>) is a press of the person on a suggestion card of this app: there is no client, so NO client headers are sent and the statement says kind card and
/// never <c>outside</c>, <c>chat</c> or a step-up. One code path of <see cref="JulosStatements"/> serves both. It is kept with a waiting request so the worker can speak for it after the client was blocked or deleted here.
/// </summary>
public sealed record ToolClient(Guid Id, string Name, string? Chat = null, string Kind = ToolClient.AgentKind)
{
    public const string AgentKind = "agent", CardKind = "card";

    public static ToolClient Of(McpClient c) => new(c.Id, c.Name, c.Chat);

    /// <summary>The caller of a suggestion card: no id, no name, no headers.</summary>
    public static ToolClient ForCard { get; } = new(Guid.Empty, "card", null, CardKind);

    public bool IsCard => Kind == CardKind;
}

/// <summary>The confirmation JulOS takes for a card: the id of the card (used once at JulOS) and the moment of the press (UTC; JulOS refuses one older than 60 seconds or more than 5 seconds ahead).</summary>
public sealed record CardConfirmation(Guid Id, DateTimeOffset ConfirmedAt);

/// <summary>The answer of a key door of JulOS: the value, or the stable code JulOS refused with (<c>not_permitted</c>, <c>approval_not_usable</c>, ...), or <see cref="JulosCodes.Unavailable"/> when it could not be asked at all.</summary>
public readonly record struct JulosAnswer<T>(T? Value, string? Code, int Status)
{
    public bool Ok => Code is null;
}

public static class JulosCodes
{
    /// <summary>JulOS is not connected, not reachable, or answered something that is no JSON of its doors. Nothing was decided.</summary>
    public const string Unavailable = "julos_unavailable";
    public const string NotPermitted = "not_permitted";
    /// <summary>The refusals of a card press at JulOS: the card id was used before (409), the press is too old or ahead (400), the danger is critical (400). Nothing runs for any of them.</summary>
    public const string CardUsed = "card_used", CardStale = "card_stale", CriticalRefused = "critical_refused";
}

/// <summary>A statement JulOS signed for ONE call, and the mode JulOS chose (<c>read</c>, <c>approved</c>, <c>freed</c>, <c>chat</c>). The mode is only ever read here, never set and never used to decide anything.</summary>
public sealed record StatementGrant(string Jwt, string Mode);

/// <summary>One line of JulOS's list of apps (<c>GET /api/tools/v1/apps</c>): the origin, the name and the app's id at JulOS (<c>app</c>, the id it connected with, e.g. <c>finance</c>) as JulOS said them, unchecked.</summary>
public sealed record ListedApp(string? Origin, string? Name, string? App = null);

public sealed record ProposalGrant(Guid Id, string State);
public sealed record ProposalState(string State, bool Gone, string? ResultCode);
public sealed record ProposalValues(string Tool, string ArgumentsJson);

/// <summary>
/// JulOS's key doors for statements and approvals (JulOS docs/TOOL-STATEMENTS.md, part 3): <c>POST statement</c>, <c>POST proposals</c>, <c>GET proposals/{id}?wait</c> (the long poll), <c>POST proposals/{id}/gone</c>, <c>/values</c> and <c>/end</c>. They are called
/// with the key the connect to JulOS made (kept sealed by the base; it leaves this class only in the Authorization header to the address JulOS named itself) and the headers of the client.
/// <list type="bullet">
/// <item><b>Never cached:</b> a statement lives 30 seconds and is for exactly one call; every call asks again. Nothing here keeps a statement, an argument or a value.</item>
/// <item><b>Never a choice:</b> this class never says which mode to use. For an agent it always says <c>outside: true</c> (an outside agent is never freed unless the person trusted the client at JulOS) and <c>kind: agent</c>.</item>
/// <item>Errors are the codes JulOS gives; a failure to reach it is <see cref="JulosCodes.Unavailable"/>. A call the caller cancels is cancelled (never swallowed).</item>
/// </list>
/// </summary>
public sealed class JulosStatements(McpSourceStore source, ToolHttp http)
{
    public const string Base = "/api/tools/v1";
    private static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(40);          // the long poll waits up to 25 seconds at JulOS

    private async Task<JulosAnswer<JsonDocument>> SendAsync(ToolClient client, HttpMethod method, string path, Action<Utf8JsonWriter>? body, bool longPoll, CancellationToken ct)
    {
        var julos = await source.GetAsync(ct);
        if (julos is null) return new(null, JulosCodes.Unavailable, 0);
        using var h = http.Create();
        if (longPoll) h.Timeout = PollTimeout;
        using var request = new HttpRequestMessage(method, julos.Base.TrimEnd('/') + Base + path);
        if (body is not null)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); body(w); w.WriteEndObject(); }
            request.Content = new StringContent(Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8, "application/json");
        }
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", julos.Key);
        if (!client.IsCard)          // a card has no client: JulOS knows the press by its card id, never by a header
        {
            request.Headers.TryAddWithoutValidation("X-Tool-Client", client.Id.ToString());
            request.Headers.TryAddWithoutValidation("X-Tool-Client-Name", Uri.EscapeDataString(client.Name));
        }
        try
        {
            using var response = await h.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)response.StatusCode;
            var text = "";
            if (response.StatusCode != HttpStatusCode.NoContent)
            {
                var buffer = new char[McpRules.MaxBody * 4];
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
                text = new string(buffer, 0, await reader.ReadBlockAsync(buffer, ct));
            }
            if (status == 204) return new(null, null, status);
            var doc = JsonDocument.Parse(text);
            if (status is >= 200 and < 300) return new(doc, null, status);
            using (doc)
            {
                var code = doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object && e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                return new(null, code is { Length: > 0 and <= 64 } ? code : JulosCodes.Unavailable, status);
            }
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException || e is TaskCanceledException && !ct.IsCancellationRequested) { return new(null, JulosCodes.Unavailable, 0); }
    }

    private static string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// A fresh statement for exactly this call: <paramref name="tool"/> is the tool of the app (or, for <c>initialize</c> and <c>tools/list</c>, the method) and <paramref name="arguments"/> the arguments (or the params), as JSON, the very text the app is
    /// sent next. <paramref name="proposal"/> names an approved request to use up (the statement is then <c>approved</c>). Never a mode in the request.
    /// <paramref name="goesOut"/>: the tool gives something to the outside (<see cref="ToolFacts.GoesOut"/>). JulOS does not see the list of the app, so it must be told: no earlier yes (chat, session, automatic, freed) then stands for the call.
    /// </summary>
    public async Task<JulosAnswer<StatementGrant>> StatementAsync(ToolClient client, Guid sub, string appOrigin, string tool, JsonElement arguments, Guid? proposal, CancellationToken ct, bool goesOut = false)
    {
        var answer = await SendAsync(client, HttpMethod.Post, "/statement", w =>
        {
            w.WriteString("sub", sub.ToString()); w.WriteString("app", appOrigin); w.WriteString("kind", client.Kind); w.WriteString("tool", tool);
            w.WritePropertyName("arguments"); WriteArguments(w, arguments);
            if (!client.IsCard)
            {
                w.WriteBoolean("outside", true);
                if (client.Chat is { } chat) w.WriteString("chat", chat);
            }
            if (goesOut) w.WriteBoolean("goesOut", true);
            if (proposal is { } p) w.WriteString("proposal", p.ToString());
        }, false, ct);
        if (!answer.Ok) return new(null, answer.Code, answer.Status);
        using var doc = answer.Value!;
        return Text(doc.RootElement, "statement") is { Length: > 0 } jwt && Text(doc.RootElement, "mode") is { } mode ? new(new StatementGrant(jwt, mode), null, answer.Status) : new(null, JulosCodes.Unavailable, answer.Status);
    }

    /// <summary>The apps JulOS says this client may be offered (a live link with tools, never this app): <c>GET apps</c> with the key and the headers of the client. Unchecked lines; the caller validates every origin.</summary>
    public async Task<JulosAnswer<IReadOnlyList<ListedApp>>> AppsAsync(ToolClient client, CancellationToken ct)
    {
        var answer = await SendAsync(client, HttpMethod.Get, "/apps", null, false, ct);
        if (!answer.Ok) return new(null, answer.Code, answer.Status);
        using var doc = answer.Value!;
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("apps", out var list) || list.ValueKind != JsonValueKind.Array) return new(null, JulosCodes.Unavailable, answer.Status);
        return new([.. list.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object).Select(a => new ListedApp(Text(a, "origin"), Text(a, "name"), Text(a, "app")))], null, answer.Status);
    }

    /// <summary>The arguments as the app will get them; an absent value is an empty object (the same on both sides, so the fingerprints agree).</summary>
    internal static void WriteArguments(Utf8JsonWriter w, JsonElement arguments)
    {
        if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) { w.WriteStartObject(); w.WriteEndObject(); }
        else arguments.WriteTo(w);
    }

    /// <summary>
    /// Asks the person to approve a write: JulOS hashes and seals the arguments itself. <paramref name="danger"/> is <c>routine</c> or <c>dangerous</c> (never critical: JulOS refuses it). The preview, the title and the <paramref name="reason"/> (where the push came from, <see cref="ChatMarks.Reason"/>; JulOS shows it as relayed, unchecked) are passed on as text.
    /// For a card caller (<see cref="ToolClient.ForCard"/>) <paramref name="card"/> is the press: JulOS takes it as the person's yes and answers <c>approved</c> at once (or <c>waiting</c>: over its limit of 30 an hour, the person's switch off, a dangerous tool, or one that <paramref name="goesOut"/>).
    /// </summary>
    public async Task<JulosAnswer<ProposalGrant>> ProposeAsync(ToolClient client, Guid sub, string appOrigin, string tool, string? title, string danger, JsonElement arguments, string? preview, CancellationToken ct, CardConfirmation? card = null, string? reason = null, bool goesOut = false)
    {
        if (client.IsCard != (card is not null)) throw new ArgumentException("A card caller proposes with a card confirmation, an agent without one.", nameof(card));
        var answer = await SendAsync(client, HttpMethod.Post, "/proposals", w =>
        {
            w.WriteString("sub", sub.ToString()); w.WriteString("app", appOrigin); w.WriteString("kind", client.Kind); w.WriteString("tool", tool);
            if (!client.IsCard && client.Chat is { } chat) w.WriteString("chat", chat);
            if (title is not null) w.WriteString("title", title);
            w.WriteString("danger", danger);
            w.WritePropertyName("arguments"); WriteArguments(w, arguments);
            if (preview is not null) w.WriteString("preview", preview);
            if (reason is not null) w.WriteString("reason", reason);
            if (goesOut) w.WriteBoolean("goesOut", true);
            if (card is not null)
            {
                w.WriteStartObject("card"); w.WriteString("id", card.Id.ToString());
                w.WriteString("confirmedAt", card.ConfirmedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
                w.WriteEndObject();
            }
        }, false, ct);
        if (!answer.Ok) return new(null, answer.Code, answer.Status);
        using var doc = answer.Value!;
        return Guid.TryParse(Text(doc.RootElement, "proposal"), out var id) && Text(doc.RootElement, "state") is { } state ? new(new ProposalGrant(id, state), null, answer.Status) : new(null, JulosCodes.Unavailable, answer.Status);
    }

    /// <summary>The state of one request (never values). <paramref name="waitSeconds"/> up to 25 is the long poll: the answer comes when the state changes or the time is up.</summary>
    public async Task<JulosAnswer<ProposalState>> StateAsync(ToolClient client, Guid id, int waitSeconds, CancellationToken ct)
    {
        var answer = await SendAsync(client, HttpMethod.Get, $"/proposals/{id}" + (waitSeconds > 0 ? $"?wait={Math.Min(waitSeconds, 25)}" : ""), null, waitSeconds > 0, ct);
        if (!answer.Ok) return new(null, answer.Code, answer.Status);
        using var doc = answer.Value!;
        var gone = doc.RootElement.TryGetProperty("gone", out var g) && g.ValueKind == JsonValueKind.True;
        return Text(doc.RootElement, "state") is { } state ? new(new ProposalState(state, gone, Text(doc.RootElement, "resultCode")), null, answer.Status) : new(null, JulosCodes.Unavailable, answer.Status);
    }

    /// <summary>The agent stopped waiting: an Allow still runs the request (the worker does it).</summary>
    public async Task<JulosAnswer<bool>> GoneAsync(ToolClient client, Guid id, CancellationToken ct)
    {
        var answer = await SendAsync(client, HttpMethod.Post, $"/proposals/{id}/gone", null, false, ct);
        return answer.Ok ? new(true, null, answer.Status) : new(false, answer.Code, answer.Status);
    }

    /// <summary>The approved values of a "gone" request, ONCE: JulOS wipes them in the same step. The caller must use them at once and keep them nowhere.</summary>
    public async Task<JulosAnswer<ProposalValues>> ValuesAsync(ToolClient client, Guid id, CancellationToken ct)
    {
        var answer = await SendAsync(client, HttpMethod.Post, $"/proposals/{id}/values", null, false, ct);
        if (!answer.Ok) return new(null, answer.Code, answer.Status);
        using var doc = answer.Value!;
        return Text(doc.RootElement, "tool") is { } tool && doc.RootElement.TryGetProperty("arguments", out var args) ? new(new ProposalValues(tool, args.GetRawText()), null, answer.Status) : new(null, JulosCodes.Unavailable, answer.Status);
    }

    /// <summary>This app is done with the request; <paramref name="code"/> is a short code of the result (<c>[a-z0-9_]{1,64}</c>), never an answer.</summary>
    public async Task<JulosAnswer<bool>> EndAsync(ToolClient client, Guid id, string code, CancellationToken ct)
    {
        var answer = await SendAsync(client, HttpMethod.Post, $"/proposals/{id}/end", w => w.WriteString("code", code), false, ct);
        return answer.Ok ? new(true, null, answer.Status) : new(false, answer.Code, answer.Status);
    }

    /// <summary>A chat ended here (DELETE, or its client blocked, re-keyed, deleted): JulOS closes the person's "yes for this chat" at once (<c>POST chats/end</c>, 204 also when nothing was open). Best effort: the caller never retries and never fails because of it; the 24 hours at JulOS remain the safety net.</summary>
    public async Task<JulosAnswer<bool>> EndChatAsync(ToolClient client, string chat, CancellationToken ct)
    {
        var answer = await SendAsync(client, HttpMethod.Post, "/chats/end", w => w.WriteString("chat", chat), false, ct);
        return answer.Ok ? new(true, null, answer.Status) : new(false, answer.Code, answer.Status);
    }
}
