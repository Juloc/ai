using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using System.Text.RegularExpressions;

namespace Ai.Integrations;

/// <summary>
/// OpenAI mit einem API-Schluessel. Die Adresse ist fest (<see cref="BaseUrl"/>); der Schluessel kommt erst beim Aufruf aus dem Speicher (verschluesselt in der Datenbank, nie im Log).
/// Chat ueber /chat/completions als Strom; den Verbrauch nennt der letzte Block (stream_options.include_usage).
/// </summary>
public partial class OpenAiProvider(Func<CancellationToken, Task<string?>> keySource, HttpMessageHandler? handler = null, string baseUrl = OpenAiProvider.BaseUrl, string id = "openai", string label = "OpenAI") : IAiProvider
{
    public const string BaseUrl = "https://api.openai.com/v1/";
    private static readonly string[] Efforts = ["low", "medium", "high"];
    private readonly HttpClient _http = AiHttp.Create(new Uri(baseUrl), handler);

    public string Id => id;
    public bool SupportsPdf => true;
    public bool SupportsTools => true;

    public async Task<AiProviderState> GetStateAsync(CancellationToken ct) => await keySource(ct) is null ? new AiProviderState("no_key") : new AiProviderState("ready");

    public virtual async Task<int> CheckKeyAsync(CancellationToken ct) => (await ListModelsAsync(ct)).Count;

    public virtual async Task<IReadOnlyList<AiModel>> ListModelsAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "models", null, ct);
        return await AiHttp.ParseAsync<IReadOnlyList<AiModel>>(response, root =>
        {
            var list = new List<AiModel>();
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var m in data.EnumerateArray())
                    if (m.TryGetProperty("id", out var id) && id.GetString() is { } name && IsChatModel(name))
                        list.Add(new AiModel(name, name, SupportsEffort(name) ? Efforts : [], null));
            return [.. list.OrderBy(m => m.Id, StringComparer.Ordinal)];
        }, ct);
    }

    // Die Liste nennt auch Bild-, Ton- und Einbettungsmodelle; hier zaehlen nur die zum Chatten.
    internal static bool IsChatModel(string id) =>
        (id.StartsWith("gpt-", StringComparison.Ordinal) || OSeries().IsMatch(id) || id.StartsWith("chatgpt-", StringComparison.Ordinal))
        && !new[] { "audio", "realtime", "transcribe", "tts", "image", "embedding", "moderation", "search", "instruct", "whisper" }.Any(id.Contains);

    internal static bool SupportsEffort(string id) => OSeries().IsMatch(id) || id.StartsWith("gpt-5", StringComparison.Ordinal);

    [GeneratedRegex(@"^o\d", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex OSeries();

    public async IAsyncEnumerable<AiChunk> ChatAsync(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, "chat/completions", Body(request), ct);
        // only reading the answer is guarded: a fault of the key or the send keeps its own error
        await foreach (var chunk in AiHttp.Guard(ReadAsync(response, request, ct), ct)) yield return chunk;
    }

    private async IAsyncEnumerable<AiChunk> ReadAsync(HttpResponseMessage response, AiChatRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        AiUsage? usage = null;
        var calls = new SortedDictionary<int, (string Id, string Name, StringBuilder Args)>();          // the pieces of a tool call arrive over many events, by index
        await foreach (var (_, data) in AiHttp.ReadEventsAsync(stream, ct))
        {
            if (data == "[DONE]") break;
            using var doc = AiHttp.ParseLine(data);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var error)) throw AiHttp.SpentUp(error) ? AiHttp.NoCredit() : new AiProviderException("provider_error", AiText.Safe(error.TryGetProperty("message", out var m) ? m.GetString() : null));
            if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
                usage = new AiUsage(AiHttp.Number(u, "prompt_tokens"), AiHttp.Number(u, "completion_tokens"));
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0 && choices[0].TryGetProperty("delta", out var delta))
            {
                if (delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String && content.GetString() is { Length: > 0 } text) yield return new AiChunk(text);
                if (delta.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
                    foreach (var tc in tcs.EnumerateArray())
                    {
                        if (tc.ValueKind != JsonValueKind.Object) continue;
                        var index = tc.TryGetProperty("index", out var ix) && ix.TryGetInt32(out var n) ? n : calls.Count;
                        var (id, name, args) = calls.TryGetValue(index, out var known) ? known : ("", "", new StringBuilder());
                        if (tc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String && idEl.GetString() is { Length: > 0 } newId) id = newId;
                        if (tc.TryGetProperty("function", out var fn) && fn.ValueKind == JsonValueKind.Object)
                        {
                            if (fn.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String && nm.GetString() is { Length: > 0 } newName) name += newName;
                            if (fn.TryGetProperty("arguments", out var ar) && ar.ValueKind == JsonValueKind.String && ar.GetString() is { } part) { if (args.Length + part.Length > MaxToolArguments) throw new AiProviderException("provider_error", "Die Argumente eines Werkzeugaufrufs sind zu lang."); args.Append(part); }
                        }
                        calls[index] = (id, name, args);
                    }
            }
        }
        foreach (var (id, name, args) in calls.Values)
            if (name.Length > 0) yield return new AiChunk(null, null, new AiToolCall(id.Length > 0 ? id : "call_" + Guid.NewGuid().ToString("N")[..12], name, args.Length > 0 ? args.ToString() : "{}"));
        if (usage is not null) yield return new AiChunk(null, usage);
    }

    internal static string Body(AiChatRequest request)
    {
        var messages = new JsonArray();
        foreach (var m in request.Messages)
        {
            if (m.Role == "tool") { messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = m.ToolCallId, ["content"] = m.Text }); continue; }
            if (m.ToolCalls is { Count: > 0 })
            {
                messages.Add(new JsonObject
                {
                    ["role"] = "assistant", ["content"] = m.Text.Length > 0 ? m.Text : null,
                    ["tool_calls"] = new JsonArray([.. m.ToolCalls.Select(t => (JsonNode)new JsonObject { ["id"] = t.Id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = t.Name, ["arguments"] = t.ArgumentsJson } })]),
                });
                continue;
            }
            JsonNode content = m.Images is { Count: > 0 } || m.Documents is { Count: > 0 }
                ? new JsonArray([new JsonObject { ["type"] = "text", ["text"] = m.Text },
                    .. (m.Images ?? []).Select(i => (JsonNode)new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = $"data:{i.MediaType};base64,{i.Base64}" } }),
                    // a PDF is a "file" part with a data URL (chat completions of OpenAI; OpenRouter reads the same part)
                    .. (m.Documents ?? []).Select((d, n) => (JsonNode)new JsonObject { ["type"] = "file", ["file"] = new JsonObject { ["filename"] = $"document{n + 1}.pdf", ["file_data"] = $"data:{d.MediaType};base64,{d.Base64}" } })])
                : JsonValue.Create(m.Text)!;
            messages.Add(new JsonObject { ["role"] = m.Role, ["content"] = content });
        }
        var body = new JsonObject
        {
            ["model"] = request.Model, ["messages"] = messages, ["stream"] = true, ["stream_options"] = new JsonObject { ["include_usage"] = true }, ["max_completion_tokens"] = request.MaxTokens,
        };
        if (request.Effort is not null && SupportsEffort(request.Model)) body["reasoning_effort"] = request.Effort;
        if (request.Tools is { Count: > 0 })
            body["tools"] = new JsonArray([.. request.Tools.Select(t => (JsonNode)new JsonObject
            {
                ["type"] = "function", ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = AiTools.Schema(t.SchemaJson) },
            })]);
        return body.ToJsonString();
    }

    /// <summary>The arguments of one tool call may not be longer than this (characters); the call would be refused later anyway.</summary>
    internal const int MaxToolArguments = 256 * 1024;

    protected async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? json, CancellationToken ct)
    {
        var key = await keySource(ct) ?? throw new AiProviderException("not_signed_in", $"Für {label} ist kein Schlüssel eingetragen.");
        using var message = new HttpRequestMessage(method, path);
        message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        if (json is not null) message.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        return await AiHttp.SendAsync(_http, message, label, ct);
    }
}
