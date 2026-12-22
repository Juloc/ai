using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ai.Integrations;

/// <summary>
/// OpenRouter: the OpenAI chat API at a fixed address, so chat, streaming, usage and errors are the code of <see cref="OpenAiProvider"/>. Only the model list differs: every model of /models, with the free ones
/// marked (id ends in ":free", or both prices are 0). A 429 (free models: 20 a minute, 50 a day, more after buying credit) is mapped by <see cref="AiHttp"/> to the code plan_limit; nothing here retries.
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
                            m.TryGetProperty("context_length", out var cl) && cl.ValueKind == JsonValueKind.Number && cl.TryGetInt32(out var tokens) && tokens > 0 ? tokens : null, Price(m, "completion")));
            return [.. list.OrderBy(m => m.Id, StringComparer.Ordinal)];
        }, ct);
    }

    /// <summary>The model list of OpenRouter answers without a key, so a wrong key would look good there: GET key needs it and answers 401 for a wrong one.</summary>
    public override async Task<int> CheckKeyAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "key", null, ct);
        return (await ListModelsAsync(ct)).Count;
    }

    /// <summary>US dollars per million tokens, from "pricing.prompt" (input) or "pricing.completion" (output), told in dollars per token as text; null when not told.</summary>
    internal static decimal? Price(JsonElement model, string side) =>
        model.TryGetProperty("pricing", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty(side, out var v) && v.ValueKind == JsonValueKind.String
        && decimal.TryParse(v.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x) && x >= 0 && x < 1m ? x * 1_000_000m : null;

    /// <summary>The largest sound taken (checked while reading, so a larger answer is never held).</summary>
    public const int MaxSoundBytes = 16 * 1024 * 1024;

    /// <summary>GET audio/speech/models. Free means the id ends in ":free", nothing else (prices do not count here). A parameter that is not named is not supported.</summary>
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
        return new AiSpeechModel(id, name, id.EndsWith(":free", StringComparison.Ordinal), formats, voices, clip, Parameter("instructions") is not null, min, maxSpeed);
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

    internal static bool IsFree(string id, JsonElement model)
    {
        if (id.EndsWith(":free", StringComparison.Ordinal)) return true;
        if (!model.TryGetProperty("pricing", out var p) || p.ValueKind != JsonValueKind.Object) return false;
        static bool Zero(JsonElement p, string n) => p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var x) && x == 0;
        return Zero(p, "prompt") && Zero(p, "completion");
    }
}
