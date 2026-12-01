namespace Ai;

/// <summary>The three ways the gateway reaches a model (see docs/SCOPE.md): an OpenAI key, an Anthropic key, and the Codex bridge (a ChatGPT sign-in through the separate Codex container).</summary>
public static class ProviderKinds
{
    public const string OpenAi = "openai";
    public const string Anthropic = "anthropic";
    public const string Codex = "codex";

    public static readonly string[] All = [OpenAi, Anthropic, Codex];
}

/// <summary>One provider as the overview shows it: its kind and whether it is turned on. A1 has no table yet, so every provider is off.</summary>
public sealed record ProviderRow(string Kind, bool Enabled);
