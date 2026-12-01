using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Ai;

// STOPGAP until base 1.1's granting half (CODE-07, C-14): the granting half of the connect protocol (GET/POST /connect, POST /api/connect/token, DELETE /api/connect/me), ported from JulOS (AppLinkRules,
// AppLinkStore, AppLinkService, AppLinkEndpoints) in the base layout. Here only the scope apps.manage is granted; the signin_* extras of JulOS do not apply (this app has no sign-in centre).

/// <summary>What an asking app proposes (GET /connect). Origin: scheme, host and port of the return address; Name: the app's claim, else the host.</summary>
public sealed record AppLinkRequest(string? GivenName, string Return, string Origin, string State, string Challenge, string[] Want)
{
    public string Name => GivenName ?? (Uri.TryCreate(Origin, UriKind.Absolute, out var u) ? u.Authority : Origin);
}

/// <summary>The pure rules of the connect protocol: check the input (one origin, https, no fragment, state, challenge), the code and the verifier. No database, no network.</summary>
public static partial class AppLinkRules
{
    /// <summary>The scopes a request may name (the granter's own names; this app grants one).</summary>
    public static readonly string[] KnownScopes = [AiRules.ManageScope];

    public static readonly TimeSpan CodeLifetime = TimeSpan.FromSeconds(60);
    /// <summary>How long the row of a code stays, so that a second presentation is still recognised as a replay.</summary>
    public static readonly TimeSpan CodeRetention = TimeSpan.FromMinutes(10);

    [GeneratedRegex("^[A-Za-z0-9_-]{43}$", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex ChallengeShape();

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static string NewCode() => Base64Url(RandomNumberGenerator.GetBytes(32));
    /// <summary>SHA-256 as hex for codes: 256 bits of randomness, a fast hash is enough.</summary>
    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public static string S256(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    public static bool ChallengeOk(string? challenge) => challenge is not null && ChallengeShape().IsMatch(challenge);

    /// <summary>
    /// "https://host:port" of a checked address, lower case, default port left out, host in punycode (<see cref="Uri.IdnHost"/>): a Cyrillic "a" stands as xn--... and never equals the Latin one. Null when not a valid absolute address.
    /// </summary>
    public static string? OriginOf(string? uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || u.Host.Length == 0) return null;
        var host = u.HostNameType == UriHostNameType.IPv6 ? "[" + u.IdnHost.Trim('[', ']') + "]" : u.IdnHost;
        return $"{u.Scheme}://{host}{(u.IsDefaultPort ? "" : ":" + u.Port)}".ToLowerInvariant();
    }

    /// <summary>Path and query of the return address (shown under the origin).</summary>
    public static string ReturnPath(string uri) => Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.PathAndQuery : "";

    public static bool TokenShape(string? s) => s is { Length: >= 22 and <= 128 } && s.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '~' or '-');
    public static bool StateShape(string? s) => s is { Length: >= 22 and <= 128 } && s.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '~' or '+' or '/' or '=' or '-');

    /// <summary>Does the verifier belong to the challenge (S256 only)? Shape checked, comparison in constant time.</summary>
    public static bool VerifierMatches(string? verifier, string challenge)
    {
        if (!TokenShape(verifier)) return false;
        var a = Encoding.ASCII.GetBytes(S256(verifier!));
        var b = Encoding.ASCII.GetBytes(challenge);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static bool IsLoopbackName(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
        || System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var ip) && System.Net.IPAddress.IsLoopback(ip);

    /// <summary>An address something is sent to: absolute, https (http only to localhost, 127.0.0.1, ::1, *.localhost for development), no user and password, no fragment, no wildcard, at most 300 characters.</summary>
    public static string? UriProblem(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 300 || value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) return "The address is missing or too long.";
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Host.Length == 0) return "not a valid address.";
        if (uri.Scheme is not ("https" or "http")) return "only https (or http to localhost).";
        if (uri.Scheme == "http" && !IsLoopbackName(uri.Host)) return "http only to localhost, else https.";
        if (uri.UserInfo.Length > 0) return "without user and password.";
        if (uri.Fragment.Length > 0 || value.Contains('#')) return "without a fragment (#).";
        if (value.Contains('*')) return "no wildcards.";
        return null;
    }

    public static string? NameProblem(string? name) => string.IsNullOrWhiteSpace(name) || name.Trim().Length > 60 || name.Any(char.IsControl) ? "app: 1 to 60 characters." : null;

    /// <summary>Appends fields to the address (an existing query stays). Values are encoded.</summary>
    public static string WithQuery(string uri, params (string Key, string? Value)[] fields)
    {
        var sb = new StringBuilder(uri);
        sb.Append(uri.Contains('?') ? '&' : '?');
        var first = true;
        foreach (var (k, v) in fields)
        {
            if (v is null) continue;
            if (!first) sb.Append('&');
            first = false;
            sb.Append(Uri.EscapeDataString(k)).Append('=').Append(Uri.EscapeDataString(v));
        }
        return sb.ToString();
    }

    /// <summary>
    /// Checks what the app proposes; returns the request or a short text (English, for the page). Nothing is fetched. want: at least one known scope, unknown ones are passed over.
    /// </summary>
    public static (AppLinkRequest? Request, string? Error) Check(string? app, string? ret, string? want, string? state, string? challenge, string? challengeMethod)
    {
        var name = string.IsNullOrWhiteSpace(app) ? null : app.Trim();
        if (name is not null && NameProblem(name) is { } np) return (null, np);
        if (ret is null) return (null, "return is missing.");
        if (UriProblem(ret) is { } rp) return (null, "return: " + rp);
        if (!StateShape(state)) return (null, "state: 22 to 128 characters (A-Z a-z 0-9 . _ ~ + / = -).");
        if (!ChallengeOk(challenge)) return (null, "code_challenge: missing or not an S256 challenge (43 characters, base64url).");
        if (challengeMethod != "S256") return (null, "code_challenge_method: S256 only.");
        var wanted = (want ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(KnownScopes.Contains).Distinct().ToArray();
        if (wanted.Length == 0) return (null, "want: " + string.Join(", ", KnownScopes) + " is required.");
        return (new AppLinkRequest(name, ret, OriginOf(ret)!, state!, challenge!, wanted), null);
    }
}
