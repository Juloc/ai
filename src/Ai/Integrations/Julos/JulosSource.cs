using System.Text;
using System.Text.Json;
using Ai.Integrations;

namespace Ai;

/// <summary>
/// What a source answered to a tools call: the JSON-RPC <c>result</c> or <c>error</c> object as it came, passed through UNCHANGED (JulOS decides levels, shares and limits and writes its own history), or a failure to reach it.
/// <see cref="Refused"/> is only for the tools of the apps: the code JulOS refused the statement with (<c>not_permitted</c>, ...); nothing was sent to the app then. <see cref="Unclear"/>: the call WAS sent (or may have been) and no answer
/// came that could be read, so it is not known whether the app did it; such a call is reported as unclear and never repeated.
/// </summary>
public sealed record SourceReply(JsonElement? Result, JsonElement? Error, string Code, bool Reached, string? Refused = null, bool Unclear = false)
{
    /// <summary>The answer of a source from its body: the <c>result</c> or the <c>error</c> object, else "not reachable" (a body that is no JSON-RPC answer is none).</summary>
    public static SourceReply FromBody(string text)
    {
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        var result = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var r) ? r.Clone() : (JsonElement?)null;
        var error = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var e) ? e.Clone() : (JsonElement?)null;
        if (result is null && error is null) return new SourceReply(null, null, "source_unavailable", false);
        return new SourceReply(result, error, error is not null ? "source_error" : "ok", true);
    }

    /// <summary>
    /// The result code of the history line of a call (the door and the chat write the same words): <c>ok</c>, <c>is_error</c> (the tool result is marked as an error), <c>source_error</c> (a JSON-RPC error), <c>source_unavailable</c> (not reached), or what the source or the approval
    /// flow said (<c>not_permitted</c>, <c>approval_done</c>, <c>approval_denied</c>, <c>approval_ended</c>, <c>approval_unclear</c>).
    /// </summary>
    public string ResultCode => Code.StartsWith("approval_", StringComparison.Ordinal) || Refused is not null ? Code
        : !Reached ? "source_unavailable" : Error is not null ? "source_error" : Result is { } rr && rr.ValueKind == JsonValueKind.Object && rr.TryGetProperty("isError", out var ie) && ie.ValueKind == JsonValueKind.True ? "is_error" : "ok";

    public static SourceReply Unavailable => new(null, null, "source_unavailable", false);
    public static SourceReply NoAnswer => new(null, null, "source_unavailable", false, null, true);
    public static SourceReply Refusal(string code) => new(null, null, code == "not_permitted" ? "not_permitted" : "source_error", false, code);
}

/// <summary>
/// The source JulOS: <c>POST {julos}/api/tools/v1</c> with the key the connect made (kept sealed by the base) (<c>Authorization: Bearer</c>), the header <c>X-Tool-Client: &lt;id of the client here&gt;</c> and <c>X-Tool-Client-Name</c>, and a JSON-RPC body
/// (<c>tools/list</c>, <c>tools/call</c>). JulOS keeps every rule it has: this app never caches a permission and never decides one, it only routes and prefixes names (julos.host_status). The key never leaves this class
/// except in the Authorization header to the address JulOS named itself when it was connected; it is never logged.
/// </summary>
public sealed class JulosSource(McpSourceStore store, ToolHttp http)
{
    private static readonly byte[] Empty = [];

    private async Task<SourceReply> SendAsync(McpClient client, string body, CancellationToken ct)
    {
        var source = await store.GetAsync(ct);
        if (source is null) return new SourceReply(null, null, "source_unavailable", false);
        var key = source.Key;
        var url = source.Base.TrimEnd('/') + "/api/tools/v1";
        using var client_ = http.Create();
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        request.Headers.TryAddWithoutValidation("X-Tool-Client", client.Id.ToString());
        request.Headers.TryAddWithoutValidation("X-Tool-Client-Name", Uri.EscapeDataString(client.Name));       // a name may hold any character; the header holds it encoded
        try
        {
            using var response = await client_.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var buffer = new char[McpRules.MaxBody * 4];
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
            var text = new string(buffer, 0, await reader.ReadBlockAsync(buffer, ct));
            return SourceReply.FromBody(text);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or IOException) { return new SourceReply(null, null, "source_unavailable", false); }
    }

    /// <summary>The tools of JulOS, each name prefixed with <c>julos.</c>; nothing when JulOS is not linked or not reachable (the list of the other sources still comes).</summary>
    public async Task<(IReadOnlyList<JsonElement> Tools, string Code)> ListAsync(McpClient client, CancellationToken ct)
    {
        var reply = await SendAsync(client, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", ct);
        if (!reply.Reached || reply.Result is not { } result || !result.TryGetProperty("tools", out var tools) || tools.ValueKind != JsonValueKind.Array) return ([], reply.Reached ? "source_error" : reply.Code);
        var list = new List<JsonElement>();
        foreach (var t in tools.EnumerateArray())
        {
            if (t.ValueKind != JsonValueKind.Object || !t.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String) continue;
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                foreach (var p in t.EnumerateObject())
                {
                    if (p.NameEquals("name")) w.WriteString("name", McpRules.JulosPrefix + n.GetString());
                    else p.WriteTo(w);
                }
                w.WriteEndObject();
            }
            list.Add(JsonDocument.Parse(ms.ToArray()).RootElement.Clone());
        }
        return (list, "ok");
    }

    /// <summary>Calls one tool of JulOS (the name without the prefix). The answer is passed through as it came.</summary>
    public Task<SourceReply> CallAsync(McpClient client, string name, JsonElement arguments, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject(); w.WriteString("jsonrpc", "2.0"); w.WriteNumber("id", 1); w.WriteString("method", "tools/call");
            w.WriteStartObject("params"); w.WriteString("name", name);
            w.WritePropertyName("arguments"); if (arguments.ValueKind == JsonValueKind.Undefined) w.WriteStartObject(); else arguments.WriteTo(w); if (arguments.ValueKind == JsonValueKind.Undefined) w.WriteEndObject();
            w.WriteEndObject(); w.WriteEndObject();
        }
        return SendAsync(client, Encoding.UTF8.GetString(ms.ToArray()), ct);
    }
}
