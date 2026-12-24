using Ai.Integrations;

namespace Ai;

/// <summary>One provider as the settings show it: its switch and whether a key is stored. The key itself never leaves the server. <see cref="Trusted"/> is the code rule for apps with sensitive data; <see cref="MemoryTrusted"/> is the owner's mark that the provider may get the memory of the people (docs/MEMORY-PLAN.md).</summary>
public sealed record ProviderView(string Id, bool Enabled, bool KeySet, bool Trusted = true, bool MemoryTrusted = false, bool FreeOnly = false);

/// <summary>The Codex bridge as the settings show it: the state of a device sign-in (in memory), the last self-test (stored) and the version the container reports (in memory, from the last look).</summary>
public sealed record CodexView(CodexLoginState Login, CodexSelfTestResult? SelfTest, bool Counts, string? SidecarVersion, bool SidecarReachable);

/// <summary>What the providers page and the overview read in one go.</summary>
public sealed record AiOverview(AiSettingsRow Settings, IReadOnlyList<ProviderView> Providers, CodexView Codex, bool FakeProvider);

/// <summary>The outcome of "Test" for a provider: whether it answered, how many models it lists, and the code of the failure if it did not (a fixed code, no secret).</summary>
public sealed record ProviderTest(bool Ok, int Models, string? Code);

/// <summary>A model of the list as the app shows it: "provider/model", its name and the efforts it knows.</summary>
public sealed record ModelView(string Id, string Provider, string Name, string[] Efforts, bool Default, bool Free = false, decimal? Price = null, int? Context = null, decimal? OutputPrice = null, bool TextOnly = true);

/// <summary>The models page: the models of every provider that is on, and the providers that did not answer.</summary>
public sealed record ModelList(IReadOnlyList<ModelView> Models, IReadOnlyList<string> Unavailable, string? DefaultModel, bool AiOn = true)
{
    /// <summary>The favourites of the person who asks and the models of their last chats (ids "provider/model"); empty for a list made for an app.</summary>
    public IReadOnlyList<string> Favorites { get; init; } = [];
    public IReadOnlyList<string> Recent { get; init; } = [];
}
