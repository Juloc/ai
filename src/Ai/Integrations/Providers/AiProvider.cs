using System.Text.RegularExpressions;

namespace Ai.Integrations;

/// <summary>Ein Modell eines Anbieters. Efforts: die Denkstufen, die es kennt (leer: keine).
/// Price and OutputPrice: US dollars per million input and output tokens (only where the provider tells it, OpenRouter). Context: the context window in tokens (the same).
/// TextOnly: false for a model that answers with more than text; the chat does not offer it.</summary>
public sealed record AiModel(string Id, string Name, string[] Efforts, string? DefaultEffort, bool Free = false, decimal? Price = null, int? Context = null, decimal? OutputPrice = null, bool TextOnly = true);

public sealed record AiImage(string MediaType, string Base64);

/// <summary>A document (a PDF) as Base64. Only for providers that say <see cref="IAiProvider.SupportsPdf"/>; the others refuse with the code unsupported_input.</summary>
public sealed record AiDocument(string MediaType, string Base64, int EstimatedTokens = 0);

/// <summary>A tool the model may call (only for providers that say <see cref="IAiProvider.SupportsTools"/>). <see cref="Name"/> is already a name the provider accepts (see <see cref="AiToolNames"/>); <see cref="SchemaJson"/> is the JSON schema of the arguments (an object).</summary>
public sealed record AiToolDef(string Name, string Description, string SchemaJson);

/// <summary>A call of a tool by the model: the id the provider gave it, the (provider-safe) name and the arguments as JSON text.</summary>
public sealed record AiToolCall(string Id, string Name, string ArgumentsJson);

/// <summary>
/// Eine Nachricht (Rolle system, user, assistant oder tool). Bilder nur dort, wo der Anbieter sie kann. Eine Antwort des Modells kann <see cref="ToolCalls"/> tragen; eine Nachricht der Rolle tool ist das Ergebnis eines Aufrufs
/// (<see cref="ToolCallId"/>, der Text ist das Ergebnis). Nur der Chat der App benutzt beides; das Tor fuer Apps bildet nur system, user und assistant.
/// </summary>
public sealed record AiMessage(string Role, string Text, IReadOnlyList<AiImage>? Images = null, IReadOnlyList<AiDocument>? Documents = null, IReadOnlyList<AiToolCall>? ToolCalls = null, string? ToolCallId = null);

public sealed record AiChatRequest(string Model, IReadOnlyList<AiMessage> Messages, string? Effort, int MaxTokens, IReadOnlyList<AiToolDef>? Tools = null);

public readonly record struct AiUsage(long InputTokens, long OutputTokens);

/// <summary>Ein Stueck der Antwort: Text, ein Aufruf eines Werkzeugs (vollstaendig, nie in Teilen), oder am Ende der Verbrauch.</summary>
public sealed record AiChunk(string? Text, AiUsage? Usage = null, AiToolCall? ToolCall = null);

/// <summary>
/// Zustand eines Anbieters als Code (die Oberflaeche uebersetzt ihn): no_key, not_signed_in, login_waiting, ready, error.
/// Detail ist hoechstens ein kurzer Text ohne Geheimnis.
/// </summary>
public sealed record AiProviderState(string Status, string? Detail = null)
{
    public bool Ready => Status == "ready";
}

/// <summary>
/// Fehler eines Anbieters mit festem Code (not_signed_in, provider_unavailable, plan_limit, no_credit, timeout, provider_error, bad_request, unsupported_input). Der Text ist kurz und frei von Geheimnissen
/// (<see cref="AiText.Safe"/>); er darf an die aufrufende App weitergegeben werden.
/// </summary>
public sealed class AiProviderException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
    /// <summary>The provider had already accepted the call (a good status) and the answer was then not usable: not a refusal, the work may have been done.</summary>
    public bool Answered { get; init; }
}

/// <summary>Die eine Schnittstelle aller Anbieter (docs/AI-GATEWAY.md): Modelle, eine Anfrage als Strom von Textstuecken mit dem Verbrauch am Ende, Zustand. Abbruch ueber das Token.</summary>
public interface IAiProvider
{
    string Id { get; }
    /// <summary>Whether the provider takes PDFs in a message (OpenAI, Anthropic and OpenRouter by their APIs; the Codex bridge does not: its app-server takes text and pictures only).</summary>
    bool SupportsPdf => false;
    /// <summary>Whether the provider takes pictures (all but the Codex bridge): checked before the call, also for a fallback.</summary>
    bool SupportsImages => true;
    /// <summary>Whether the provider takes tool definitions and tool results and may answer with tool calls (OpenAI, OpenRouter and Anthropic; the Codex bridge does not: the chat then runs as text only).</summary>
    bool SupportsTools => false;
    Task<AiProviderState> GetStateAsync(CancellationToken ct);
    Task<IReadOnlyList<AiModel>> ListModelsAsync(CancellationToken ct);
    /// <summary>Whether the key works: a call that needs the key. A wrong key throws. The model list needs it at OpenAI and Anthropic; OpenRouter's list is public, so it asks the key itself (OpenRouterProvider).</summary>
    async Task<int> CheckKeyAsync(CancellationToken ct) => (await ListModelsAsync(ct)).Count;
    IAsyncEnumerable<AiChunk> ChatAsync(AiChatRequest request, CancellationToken ct);
}

/// <summary>Texte von Anbietern, bevor sie eine App sieht: gekuerzt und ohne alles, was nach Schluessel aussieht.</summary>
public static partial class AiText
{
    public const int MaxErrorLength = 200;

    [GeneratedRegex(@"(?i)bearer\s+\S+|\bsk-[A-Za-z0-9_\-]{6,}|\bjos_ai_\S+|[A-Za-z0-9_\-\.]{32,}", RegexOptions.None, matchTimeoutMilliseconds: 500)]
    private static partial Regex Secretish();

    public static string Safe(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string cleaned;
        try { cleaned = Secretish().Replace(text, "[entfernt]"); }
        catch (RegexMatchTimeoutException) { return ""; }
        cleaned = string.Join(' ', cleaned.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return cleaned.Length <= MaxErrorLength ? cleaned : cleaned[..MaxErrorLength] + "…";
    }

    /// <summary>Grobe Schaetzung (4 Zeichen je Token), nur wenn der Anbieter keinen Verbrauch nennt, zum Beispiel nach einem Abbruch.</summary>
    public static long EstimateTokens(string? text) => string.IsNullOrEmpty(text) ? 0 : (text.Length + 3) / 4;
}
