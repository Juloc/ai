using System.Text.Json;

namespace Ai.Integrations;

/// <summary>
/// OpenRouter: the OpenAI chat API at a fixed address, so chat, streaming, usage and errors are the code of <see cref="OpenAiProvider"/>. Only the model list differs: every model of /models, with the free ones
/// marked (id ends in ":free", or both prices are 0). A 429 (free models: 20 a minute, 50 a day, more after buying credit) is mapped by <see cref="AiHttp"/> to the code plan_limit; nothing here retries.
/// OpenRouter forwards to many third parties, so the provider counts as NOT trusted (<see cref="AiRules.IsTrusted"/>).
/// </summary>
public sealed class OpenRouterProvider(Func<CancellationToken, Task<string?>> keySource, HttpMessageHandler? handler = null)
    : OpenAiProvider(keySource, handler, BaseUrlOpenRouter, "openrouter", "OpenRouter")
{
    public const string BaseUrlOpenRouter = "https://openrouter.ai/api/v1/";

    public override async Task<IReadOnlyList<AiModel>> ListModelsAsync(CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, "models", null, ct);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var list = new List<AiModel>();
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            foreach (var m in data.EnumerateArray())
                if (m.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } name)
                    list.Add(new AiModel(name, m.TryGetProperty("name", out var d) && d.GetString() is { Length: > 0 } display ? display : name, [], null, IsFree(name, m)));
        return [.. list.OrderBy(m => m.Id, StringComparer.Ordinal)];
    }

    internal static bool IsFree(string id, JsonElement model)
    {
        if (id.EndsWith(":free", StringComparison.Ordinal)) return true;
        if (!model.TryGetProperty("pricing", out var p) || p.ValueKind != JsonValueKind.Object) return false;
        static bool Zero(JsonElement p, string n) => p.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var x) && x == 0;
        return Zero(p, "prompt") && Zero(p, "completion");
    }
}
