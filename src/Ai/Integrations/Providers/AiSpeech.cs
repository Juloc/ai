namespace Ai.Integrations;

/// <summary>
/// A speech model of a provider. <see cref="Voices"/>: null when the model takes no voice, empty when it takes any name, else the only names it takes. <see cref="Clip"/>: it can copy a voice from a short recording.
/// <see cref="SpeedMin"/> and <see cref="SpeedMax"/> are null when the speed cannot be set.
/// </summary>
public sealed record AiSpeechModel(string Id, string Name, bool Free, string[] Formats, string[]? Voices, bool Clip, bool Instructions, double? SpeedMin, double? SpeedMax);

/// <summary>A recording of a voice and, if known, what is said in it. The voice of a person: never stored, never logged.</summary>
public sealed record AiSpeechClip(string MediaType, string Base64, string? Text);

/// <summary>What to speak, already checked against the model. The model is without its provider prefix.</summary>
public sealed record AiSpeechRequest(string Model, string Text, string Format, string? Voice = null, string? Instructions = null, double? Speed = null, AiSpeechClip? Clip = null);

/// <summary>The sound as the provider sent it, whole, with its content type (always audio/...).</summary>
public sealed record AiSound(byte[] Bytes, string ContentType);

/// <summary>A provider that can speak a text. Separate from <see cref="IAiProvider"/>: most providers cannot.</summary>
public interface ISpeechProvider
{
    Task<IReadOnlyList<AiSpeechModel>> ListSpeechModelsAsync(CancellationToken ct);
    /// <summary>One call, no retry. Failures are <see cref="AiProviderException"/>.</summary>
    Task<AiSound> SpeakAsync(AiSpeechRequest request, CancellationToken ct);
}
