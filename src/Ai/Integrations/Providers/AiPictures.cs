namespace Ai.Integrations;

/// <summary>One picture to make: the model, what to draw, and up to four pictures it should follow (png, jpeg or webp).</summary>
public sealed record AiPictureRequest(string Model, string Prompt, IReadOnlyList<AiImage> References);

/// <summary>A made picture. <see cref="MediaType"/> comes from the first bytes of <see cref="Data"/>, never from the provider's word.</summary>
public sealed record AiPicture(string MediaType, byte[] Data, AiUsage? Usage);

/// <summary>A provider that can draw. Failures are <see cref="AiProviderException"/> with the codes of <see cref="IAiProvider"/>.</summary>
public interface IPictureProvider
{
    Task<AiPicture> DrawAsync(AiPictureRequest request, CancellationToken ct);
}
