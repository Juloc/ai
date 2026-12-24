using Ai.Integrations;

namespace Ai;

/// <summary>
/// Makes a provider that calls with ONE typed key, so a key is checked BEFORE it is stored (the button "Verbinden"). Nothing is written and the key is kept nowhere but in the object, which lives for one call. A class so a test can put a
/// fake provider in its place.
/// </summary>
public class ProviderProbe
{
    public virtual IAiProvider? With(string id, string key)
    {
        Task<string?> Key(CancellationToken _) => Task.FromResult<string?>(key);
        return id switch
        {
            "openai" => new OpenAiProvider(Key),
            "anthropic" => new AnthropicProvider(Key),
            "openrouter" => new OpenRouterProvider(Key),
            _ => null,
        };
    }
}
