using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Ai;

/// <summary>Pure rules of the MCP door (docs/MCP.md): the key of a client, limits, the names of tools. Ported in spirit from JulOS (McpRules); the keys are hashed and checked like the keys of apps (<see cref="AiRules"/>).</summary>
public static partial class McpRules
{
    public const string KeyPrefix = "ai_mcp_";
    public const int RatePerMinute = 120, MaxBody = 64 * 1024, MaxCalls = 5000, MaxNameLength = 60;
    /// <summary>The prefix a tool of JulOS gets, so names of different sources never collide (julos.host_status).</summary>
    /// <summary>The right of the connect that lets this app call the tools of JulOS.</summary>
    public const string JulosScope = "tools";
    public const string JulosPrefix = "julos.";

    /// <summary>A new key: prefix and 256 random bits (URL safe). Shown once; only its SHA-256 is stored.</summary>
    public static string NewKey() => KeyPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [GeneratedRegex(@"^julos\.[A-Za-z0-9_]{1,60}$", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex JulosTool();

    /// <summary>Is this a tool of the source JulOS (the prefix and a plain name)? Anything else is "unknown" and its name is never written to the history.</summary>
    public static bool IsJulosTool(string? name) => name is not null && JulosTool().IsMatch(name);

    public static string? ValidateName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "A name is missing." : name.Trim().Length > MaxNameLength ? $"The name has at most {MaxNameLength} characters." : name.Any(char.IsControl) ? "The name has control characters." : null;

    /// <summary>The end date: empty means none; a date in the past makes no sense (the client would be expired from the start).</summary>
    public static string? ValidateExpiry(DateTimeOffset? expiresAt, DateTimeOffset now) => expiresAt is { } e && e <= now ? "The end date is in the past." : null;
}
