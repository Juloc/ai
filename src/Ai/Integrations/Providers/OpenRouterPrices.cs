using System.Text.Json;

namespace Ai.Integrations;

/// <summary>US dollars per million input and output tokens of a model.</summary>
public sealed record TokenPrice(decimal Input, decimal Output);

/// <summary>
/// The public model list of OpenRouter, read without a key and with nothing of anybody in it, only for the prices: what this app's own calls to OpenAI and Anthropic cost about (docs/GATEWAY.md, "What is left").
/// The address is fixed; another handler is only for tests.
/// </summary>
public sealed class OpenRouterPrices(HttpMessageHandler? handler = null)
{
    private readonly HttpClient _http = AiHttp.Create(new Uri(OpenRouterProvider.BaseUrlOpenRouter), handler);

    /// <summary>The priced models by their id ("vendor/model"); a model whose two prices are not told is not in it.</summary>
    public async Task<IReadOnlyDictionary<string, TokenPrice>> ReadAsync(CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, "models");
        using var response = await AiHttp.SendAsync(_http, message, "OpenRouter", ct);
        return await AiHttp.ParseAsync<IReadOnlyDictionary<string, TokenPrice>>(response, root =>
        {
            var list = new Dictionary<string, TokenPrice>(StringComparer.Ordinal);
            foreach (var m in root.GetProperty("data").EnumerateArray())
                if (m.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } name && OpenRouterProvider.Price(m, "prompt") is { } input && OpenRouterProvider.Price(m, "completion") is { } output)
                    list[name] = new TokenPrice(input, output);
            return list;
        }, ct);
    }
}
