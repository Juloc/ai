using System.Text.Json.Serialization;

namespace Ai;

// STOPGAP until base 1.1's granting half (CODE-07, C-14). The exchange of the connect protocol: names of the request follow OAuth (snake_case); the answer is camelCase like the rest of the API.
public sealed record LinkTokenRequest(string? Code, [property: JsonPropertyName("code_verifier")] string? CodeVerifier, string? Return);
/// <summary>The answer of the exchange. Signin is always null here (this app has no sign-in centre); it stays in the shape so the client of the family reads one answer.</summary>
public sealed record LinkSignin(string Issuer, string ClientId, string ClientSecret);
public sealed record LinkTokenResponse(Guid AppId, string[] Scopes, string Key, string Base, LinkSignin? Signin);
/// <summary>What lies encrypted between connecting and the exchange (only until the code is redeemed).</summary>
public sealed record LinkPayload(Guid AppId, string[] Scopes, string Key);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(LinkTokenRequest))]
[JsonSerializable(typeof(LinkTokenResponse))]
[JsonSerializable(typeof(LinkPayload))]
public sealed partial class LinkJson : JsonSerializerContext;
