using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Ai.Integrations;

/// <summary>
/// Der HttpClient der beiden Schluessel-Anbieter: feste Basisadresse (kein frei waehlbares Ziel), keine Weiterleitungen, kein Proxy aus der Umgebung. Die Frist je Anfrage setzt der Aufrufer
/// ueber das Abbruch-Token. Ein anderer Handler ist nur fuer Tests da.
/// </summary>
internal static class AiHttp
{
    public static HttpClient Create(Uri baseAddress, HttpMessageHandler? handler = null) =>
        new(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(10) }, disposeHandler: true)
        {
            BaseAddress = baseAddress,
            Timeout = Timeout.InfiniteTimeSpan,
            DefaultRequestHeaders = { UserAgent = { new ProductInfoHeaderValue("AI", null) } },
        };

    /// <summary>Laenger darf eine Zeile eines Stroms nicht sein: die Grenze gilt beim Lesen, nicht erst danach (ein Anbieter ohne Zeilenende fuellt sonst den Speicher).</summary>
    public const int MaxLine = 1 << 20;

    /// <summary>Die Zeilen eines Server-Sent-Events-Stroms als (Ereignis, Daten). Eine Zeile ist hoechstens <see cref="MaxLine"/> Zeichen lang.</summary>
    public static async IAsyncEnumerable<(string Event, string Data)> ReadEventsAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = new LineReader(reader, MaxLine);
        string evt = "message";
        var data = new StringBuilder();
        while (await lines.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0)
            {
                if (data.Length > 0) yield return (evt, data.ToString());
                evt = "message"; data.Clear();
            }
            else if (line.StartsWith("event:", StringComparison.Ordinal)) evt = line[6..].Trim();
            else if (line.StartsWith("data:", StringComparison.Ordinal)) { if (data.Length > 0) data.Append('\n'); data.Append(line[5..].TrimStart()); }
        }
        if (data.Length > 0) yield return (evt, data.ToString());
    }

    /// <summary>A number of a JSON object, 0 when missing or not a whole number.</summary>
    public static long Number(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    /// <summary>Sends a request (headers set by the caller): a bad status becomes the matching <see cref="AiProviderException"/>, an unreachable provider "provider_unavailable".</summary>
    public static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpRequestMessage message, string label, CancellationToken ct)
    {
        try
        {
            var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode) return response;
            using (response) throw await ErrorAsync(response, ct);
        }
        catch (HttpRequestException) { throw new AiProviderException("provider_unavailable", $"{label} ist nicht erreichbar."); }
    }

    /// <summary>Reads a JSON answer and builds a result from it; a body that is not JSON or not of the expected shape is "provider_error" (never a raw exception).</summary>
    public static async Task<T> ParseAsync<T>(HttpResponseMessage response, Func<JsonElement, T> build, CancellationToken ct)
    {
        try
        {
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return build(doc.RootElement);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is (JsonException or InvalidOperationException) and not ObjectDisposedException) { throw Unreadable(); }
    }

    /// <summary>One data line of a stream as JSON; text that is not JSON is "provider_error".</summary>
    public static JsonDocument ParseLine(string data)
    {
        try { return JsonDocument.Parse(data); }
        catch (JsonException) { throw Unreadable(); }
    }

    /// <summary>Passes the chunks on and turns a JsonException or InvalidOperationException of reading one stream line into "provider_error" (a try with catch cannot hold a yield).</summary>
    public static async IAsyncEnumerable<AiChunk> Guard(IAsyncEnumerable<AiChunk> source, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var e = source.GetAsyncEnumerator(ct);
        while (true)
        {
            try { if (!await e.MoveNextAsync()) yield break; }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is (JsonException or InvalidOperationException) and not ObjectDisposedException) { throw Unreadable(); }
            yield return e.Current;
        }
    }

    /// <summary>
    /// Whether the "error" object of a provider says that credit or a spending limit is used up: only by its documented type or code, never by its text.
    /// Anthropic (platform.claude.com, API errors): type billing_error (402), details.error_code enforced_spend_limit_reached (429). OpenAI (developers.openai.com, error codes): these codes and the type insufficient_quota (429).
    /// OpenRouter: code 402.
    /// </summary>
    public static bool SpentUp(JsonElement error)
    {
        if (error.ValueKind != JsonValueKind.Object) return false;
        static bool Spent(JsonElement o, string name) => o.TryGetProperty(name, out var v) && (v.ValueKind == JsonValueKind.String && SpentCodes.Contains(v.GetString()) || v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n == 402);
        return Spent(error, "type") || Spent(error, "code") || error.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object && Spent(details, "error_code");
    }

    private static readonly HashSet<string?> SpentCodes = ["billing_error", "enforced_spend_limit_reached", "insufficient_quota", "credit_balance_exhausted", "organization_spend_limit_exceeded",
        "project_spend_limit_exceeded", "api_key_spend_limit_exceeded", "organization_usage_limit_exceeded"];

    public static AiProviderException NoCredit() => new("no_credit", "Beim Anbieter ist das Guthaben oder das Ausgabenlimit aufgebraucht.");

    private static AiProviderException Unreadable() => new("provider_error", "Die Antwort des Anbieters ist nicht lesbar.");

    /// <summary>Die Fehlerantwort eines Anbieters als Ausnahme mit festem Code und gekuerztem Text.</summary>
    public static async Task<AiProviderException> ErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string? detail = null;
        var spent = false;
        try
        {
            var buffer = new char[4096];
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
            var n = await reader.ReadBlockAsync(buffer, ct);
            using var doc = JsonDocument.Parse(new string(buffer, 0, n));
            if (doc.RootElement.TryGetProperty("error", out var error) && (spent = SpentUp(error)) | true)
                detail = error.ValueKind == JsonValueKind.String ? error.GetString() : error.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or IOException or HttpRequestException) { }
        var safe = AiText.Safe(detail);
        // used-up credit: the status 402, or one of the documented types and codes on a 429. A wrong key and every other 400 stay what they were.
        if (response.StatusCode == HttpStatusCode.PaymentRequired || response.StatusCode == HttpStatusCode.TooManyRequests && spent) return NoCredit();
        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AiProviderException("not_signed_in", "Der Anbieter hat den Schlüssel abgelehnt."),
            HttpStatusCode.TooManyRequests => new AiProviderException("plan_limit", safe.Length > 0 ? safe : "Das Limit beim Anbieter ist erreicht."),
            >= HttpStatusCode.InternalServerError => new AiProviderException("provider_unavailable", "Der Anbieter ist gerade nicht erreichbar."),
            _ => new AiProviderException("provider_error", safe.Length > 0 ? safe : $"Der Anbieter antwortete mit {(int)response.StatusCode}."),
        };
    }
}

/// <summary>
/// Liest Zeilen (Ende: \n, \r\n oder \r) mit einer Obergrenze schon waehrend des Lesens: eine zu lange Zeile ist ein Fehler, bevor sie im Speicher liegt. Anders als
/// StreamReader.ReadLineAsync, das die ganze Zeile aufbaut, auch wenn das Gegenueber nie ein Zeilenende schickt.
/// </summary>
public sealed class LineReader(TextReader reader, int max)
{
    private readonly char[] _buffer = new char[4096];
    private int _pos, _len;
    private bool _skipLf;

    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        var line = new StringBuilder();
        while (true)
        {
            if (_pos >= _len)
            {
                _len = await reader.ReadAsync(_buffer.AsMemory(), ct);
                _pos = 0;
                if (_len == 0) return line.Length > 0 ? line.ToString() : null;
            }
            if (_skipLf) { _skipLf = false; if (_buffer[_pos] == '\n') { _pos++; continue; } }
            var start = _pos;
            while (_pos < _len && _buffer[_pos] is not ('\n' or '\r')) _pos++;
            if (line.Length + (_pos - start) > max) throw new AiProviderException("provider_error", "Die Antwort enthält eine zu lange Zeile.");
            line.Append(_buffer, start, _pos - start);
            if (_pos < _len)
            {
                if (_buffer[_pos] == '\r') _skipLf = true;
                _pos++;
                return line.ToString();
            }
        }
    }
}
