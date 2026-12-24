using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ai.Integrations;

/// <summary>The spending limit and use of an OpenRouter key, in US dollars; null: not told (no limit, or not named).</summary>
public sealed record OpenRouterKey(decimal? Limit, decimal? Remaining, decimal? Usage, decimal? UsageMonth, string? LimitReset);

/// <summary>
/// OpenRouter: the OpenAI chat API at a fixed address, so chat, streaming, usage and errors are the code of <see cref="OpenAiProvider"/>. Only the model list differs: every model of /models, with the free ones
/// marked (nothing in its prices costs money, see <see cref="IsFree"/>) and those that answer with more than text. A 429 (free models: 20 a minute, 50 a day, more after buying credit) is mapped by <see cref="AiHttp"/> to the code plan_limit; nothing here retries.
/// OpenRouter forwards to many third parties, so the provider counts as NOT trusted (<see cref="AiRules.IsTrusted"/>).
/// </summary>
public sealed class OpenRouterProvider(Func<CancellationToken, Task<string?>> keySource, HttpMessageHandler? handler = null)
    : OpenAiProvider(keySource, handler, BaseUrlOpenRouter, "openrouter", "OpenRouter"), ISpeechProvider
{
    public const string BaseUrlOpenRouter = "https://openrouter.ai/api/v1/";

    public override async Task<IReadOnlyList<AiModel>> ListModelsAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "models", null, ct);
        return await AiHttp.ParseAsync<IReadOnlyList<AiModel>>(response, root =>
        {
            var list = new List<AiModel>();
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var m in data.EnumerateArray())
                    if (m.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } name)
                        list.Add(new AiModel(name, m.TryGetProperty("name", out var d) && d.GetString() is { Length: > 0 } display ? display : name, [], null, IsFree(name, m), Price(m, "prompt"),
                            m.TryGetProperty("context_length", out var cl) && cl.ValueKind == JsonValueKind.Number && cl.TryGetInt32(out var tokens) && tokens > 0 ? tokens : null, Price(m, "completion"), TextOnly(m)));
            return [.. list.OrderBy(m => m.Id, StringComparer.Ordinal)];
        }, ct);
    }

    /// <summary>The model list of OpenRouter answers without a key, so a wrong key would look good there: GET key needs it and answers 401 for a wrong one.</summary>
    public override async Task<int> CheckKeyAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "key", null, ct);
        return (await ListModelsAsync(ct)).Count;
    }

    /// <summary>
    /// What the key has, as GET key tells it (https://openrouter.ai/docs/api/api-reference/api-keys/get-current-key): its spending limit and what is left of it (both null without a limit), what it used in all and this month, in US dollars.
    /// </summary>
    public async Task<OpenRouterKey> ReadKeyAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "key", null, ct);
        return await AiHttp.ParseAsync(response, root =>
        {
            var data = root.GetProperty("data");
            decimal? Money(string name) => data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d) ? d : null;
            return new OpenRouterKey(Money("limit"), Money("limit_remaining"), Money("usage"), Money("usage_monthly"),
                data.TryGetProperty("limit_reset", out var r) && r.ValueKind == JsonValueKind.String ? AiText.Safe(r.GetString()) : null);
        }, ct);
    }

    /// <summary>US dollars per million tokens, from "pricing.prompt" (input) or "pricing.completion" (output), told in dollars per token as text; null when not told.</summary>
    internal static decimal? Price(JsonElement model, string side) =>
        model.TryGetProperty("pricing", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty(side, out var v) && v.ValueKind == JsonValueKind.String
        && decimal.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) && x >= 0 && x < 1m ? x * 1_000_000m : null;

    /// <summary>The largest sound taken (checked while reading, so a larger answer is never held).</summary>
    public const int MaxSoundBytes = 16 * 1024 * 1024;

    /// <summary>GET audio/speech/models. Free means the id ends in ":free" AND no price the list tells speaks against it (today it tells none). A parameter that is not named is not supported.</summary>
    public async Task<IReadOnlyList<AiSpeechModel>> ListSpeechModelsAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "audio/speech/models", null, ct);
        return await AiHttp.ParseAsync<IReadOnlyList<AiSpeechModel>>(response, root =>
        {
            var list = new List<AiSpeechModel>();
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var m in data.EnumerateArray())
                    if (m.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } name)
                        list.Add(SpeechModel(name, m));
            return [.. list.OrderBy(m => m.Id, StringComparer.Ordinal)];
        }, ct);
    }

    private static AiSpeechModel SpeechModel(string id, JsonElement m)
    {
        var name = m.TryGetProperty("name", out var d) && d.GetString() is { Length: > 0 } display ? display : id;
        var clip = Modality(m, "input_modalities", "audio") is { } audio && audio.TryGetProperty("supported_inputs", out var inputs)
            && inputs.TryGetProperty("references", out var refs) && refs.TryGetProperty("max", out var max) && max.TryGetInt32(out var n) && n >= 1;
        var parameters = Modality(m, "output_modalities", "speech") is { } speech && speech.TryGetProperty("supported_parameters", out var p) && p.ValueKind == JsonValueKind.Object ? p : (JsonElement?)null;
        JsonElement? Parameter(string key) => parameters is { } all && all.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;
        static string[] Values(JsonElement e) => e.TryGetProperty("values", out var v) && v.ValueKind == JsonValueKind.Array
            ? [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : [];
        var voices = Parameter("voice") is { } voice ? Values(voice) : null;
        var formats = Parameter("response_format") is { } format ? Values(format) : [];
        double? min = null, maxSpeed = null;
        if (Parameter("speed") is { } speed && speed.TryGetProperty("min", out var lo) && lo.TryGetDouble(out var low) && speed.TryGetProperty("max", out var hi) && hi.TryGetDouble(out var high)) (min, maxSpeed) = (low, high);
        return new AiSpeechModel(id, name, id.EndsWith(":free", StringComparison.Ordinal) && IsFree(id, m), formats, voices, clip, Parameter("instructions") is not null, min, maxSpeed);
    }

    private static JsonElement? Modality(JsonElement model, string list, string type)
    {
        if (model.TryGetProperty(list, out var all) && all.ValueKind == JsonValueKind.Array)
            foreach (var x in all.EnumerateArray())
                if (x.ValueKind == JsonValueKind.Object && x.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == type) return x;
        return null;
    }

    public async Task<AiSound> SpeakAsync(AiSpeechRequest request, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, "audio/speech", SpeechBody(request), ct);
        static AiProviderException Unusable(string message, string code = "provider_error") => new(code, message) { Answered = true };
        var type = response.Content.Headers.ContentType;
        if (type?.MediaType is not { } media || !media.StartsWith("audio/", StringComparison.OrdinalIgnoreCase)) throw Unusable("Die Antwort des Anbieters ist kein Ton.");
        if (response.Content.Headers.ContentLength > MaxSoundBytes) throw Unusable("Der Ton ist größer als erlaubt.");
        var sound = new MemoryStream();
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, ct)) > 0)
            {
                if (sound.Length + read > MaxSoundBytes) throw Unusable("Der Ton ist größer als erlaubt.");
                sound.Write(buffer, 0, read);
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is IOException or HttpRequestException) { throw Unusable("Die Verbindung zum Anbieter brach ab.", "provider_unavailable"); }
        return sound.Length == 0 ? throw Unusable("Der Anbieter hat keinen Ton geschickt.") : new AiSound(sound.ToArray(), type.ToString());
    }

    internal static string SpeechBody(AiSpeechRequest request)
    {
        var body = new JsonObject { ["model"] = request.Model, ["input"] = request.Text, ["response_format"] = request.Format };
        if (request.Voice is not null) body["voice"] = request.Voice;
        if (request.Instructions is not null) body["instructions"] = request.Instructions;
        if (request.Speed is { } speed) body["speed"] = speed;
        if (request.Clip is { } clip)
        {
            var parts = new JsonArray(new JsonObject { ["type"] = "input_audio", ["input_audio"] = new JsonObject { ["data"] = $"data:{clip.MediaType};base64,{clip.Base64}" } });
            if (clip.Text is not null) parts.Add(new JsonObject { ["type"] = "text", ["text"] = clip.Text });
            body["input_references"] = parts;
        }
        return body.ToJsonString();
    }

    /// <summary>
    /// Free means nothing costs money: EVERY entry of "pricing" is a readable 0 (per token, per request, per search, any other), and "prompt" and "completion" are among them. The ending ":free" may stand in for those
    /// two when they are not told, never against a price above 0. What cannot be read (a text, a list of price steps) counts as paid.
    /// </summary>
    internal static bool IsFree(string id, JsonElement model)
    {
        var named = id.EndsWith(":free", StringComparison.Ordinal);
        if (!model.TryGetProperty("pricing", out var p) || p.ValueKind == JsonValueKind.Null) return named;
        if (p.ValueKind != JsonValueKind.Object) return false;
        bool prompt = false, completion = false;
        foreach (var price in p.EnumerateObject())
        {
            var zero = price.Value.ValueKind switch
            {
                JsonValueKind.String => double.TryParse(price.Value.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) && x == 0,
                JsonValueKind.Number => price.Value.TryGetDouble(out var n) && n == 0,
                _ => false,
            };
            if (!zero) return false;
            prompt |= price.NameEquals("prompt");
            completion |= price.NameEquals("completion");
        }
        return named || prompt && completion;
    }

    /// <summary>Whether the model answers with text alone ("architecture.output_modalities"; no picture, sound, music or video). A list that does not tell counts as text.</summary>
    internal static bool TextOnly(JsonElement model) =>
        !model.TryGetProperty("architecture", out var a) || a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("output_modalities", out var o) || o.ValueKind != JsonValueKind.Array
        || o.EnumerateArray().All(static x => x.ValueKind == JsonValueKind.String && x.GetString() == "text");
}
