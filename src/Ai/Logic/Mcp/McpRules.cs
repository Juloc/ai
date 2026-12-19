using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Ai;

/// <summary>Pure rules of the MCP door (docs/MCP.md): the key of a client, limits, the names of tools. Ported in spirit from JulOS (McpRules); the keys are hashed and checked like the keys of apps (<see cref="AiRules"/>).</summary>
public static partial class McpRules
{
    public const string KeyPrefix = "ai_mcp_";
    public const int RatePerMinute = 120, MaxBody = 64 * 1024, MaxCalls = 5000, MaxNameLength = 60;
    /// <summary>The right of the connect that lets this app call the tools of JulOS.</summary>
    public const string JulosScope = "tools";
    /// <summary>The prefix the tools of JulOS had (julos.host_status): JulOS has no tools of its own any more; only the history shows it for lines written before (<see cref="Ai.Mcp.McpPage.Tool"/>).</summary>
    public const string JulosPrefix = "julos.";
    /// <summary>The tool of this door itself, for an agent that cannot hold a call open until the person answers (docs/MCP.md).</summary>
    public const string ApprovalWaitTool = "ai.approval_wait";
    public const int MaxToolName = 64, MaxSlug = 20, MaxWaitMinutes = 10;

    /// <summary>A new key: prefix and 256 random bits (URL safe). Shown once; only its SHA-256 is stored.</summary>
    public static string NewKey() => KeyPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>A new chat (MCP session) id: 32 random bytes, base64url without padding. Secret: only its hash is stored and only a derived id leaves this app.</summary>
    public static string NewSessionId() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] SessionHash(string sessionId) => SHA256.HashData(Encoding.UTF8.GetBytes(sessionId));

    /// <summary>The id of the chat that goes to JulOS: base64url(SHA-256("ai-chat:v1:" + session id)) cut to 32 characters. Never the session id itself.</summary>
    public static string ChatId(string sessionId) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("ai-chat:v1:" + sessionId))).TrimEnd('=').Replace('+', '-').Replace('/', '_')[..32];

    public static string? ValidateName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "A name is missing." : name.Trim().Length > MaxNameLength ? $"The name has at most {MaxNameLength} characters." : name.Any(char.IsControl) ? "The name has control characters." : null;

    /// <summary>The end date: empty means none; a date in the past makes no sense (the client would be expired from the start).</summary>
    public static string? ValidateExpiry(DateTimeOffset? expiresAt, DateTimeOffset now) => expiresAt is { } e && e <= now ? "The end date is in the past." : null;

    // ---- the tools of the apps: names <slug>_<tool> ----

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,64}$", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex RawToolShape();

    /// <summary>A tool name an app may give: letters, digits, underscore, dot, dash. Anything else is left out of the list (it could not be told apart or be put behind a prefix safely).</summary>
    public static bool IsRawToolName(string? name) => name is not null && RawToolShape().IsMatch(name);

    /// <summary>
    /// The prefixes of the apps, one per origin: lower case letters and digits only (so the FIRST underscore of a name always ends the prefix and <c>a_b_x</c> can never be tool <c>b_x</c> of app <c>a</c> and tool <c>x</c> of app <c>a_b</c>),
    /// from the app's id at JulOS when one is given (<c>finance</c>, so an app at another host still reads as itself), else from the first label of the host, at most <see cref="MaxSlug"/> characters with the hash, then an underscore. Two apps with the same slug, and the slugs <c>julos</c> and <c>ai</c> (the sources of this door), get a hash of their origin behind
    /// the slug; the hash is lengthened until no two prefixes are equal. A prefix is never empty.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Prefixes(IEnumerable<string> origins) => Prefixes(origins.Select(o => (o, (string?)null)));

    /// <summary>The prefixes as above, each origin with the app's id at JulOS (null: none known, the host names it). The first id given for an origin counts.</summary>
    public static IReadOnlyDictionary<string, string> Prefixes(IEnumerable<(string Origin, string? Id)> apps)
    {
        var idOf = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (o, id) in apps) if (!idOf.TryGetValue(o, out var had) || had is null) idOf[o] = id;
        var list = idOf.Keys.Order(StringComparer.Ordinal).ToList();
        var slugs = list.ToDictionary(o => o, o => IdSlug(idOf[o]) ?? Slug(o), StringComparer.OrdinalIgnoreCase);
        var hashLen = list.ToDictionary(o => o, _ => 0, StringComparer.OrdinalIgnoreCase);
        foreach (var o in list) if (slugs[o] is "julos" or "ai" || list.Count(x => slugs[x] == slugs[o]) > 1) hashLen[o] = 6;
        for (var round = 0; round < 12; round++)
        {
            var made = list.ToDictionary(o => o, o => Made(slugs[o], o, hashLen[o]), StringComparer.OrdinalIgnoreCase);
            var clash = list.Where(o => list.Count(x => made[x] == made[o]) > 1).ToList();
            if (clash.Count == 0) return made;
            foreach (var o in clash) hashLen[o] = Math.Min(hashLen[o] + 4, 32);
        }
        throw new InvalidOperationException("The prefixes of the apps could not be made unique.");     // 32 hex characters of two different origins never match
    }

    private static string Made(string slug, string origin, int hashLen) =>
        (hashLen == 0 ? slug : slug + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(origin.ToLowerInvariant())))[..hashLen]) + "_";

    /// <summary>The app's id at JulOS in lower case letters and digits (<c>school-notes</c>: <c>schoolnotes</c>), cut like <see cref="Slug"/>; null when none is given or nothing is left.</summary>
    public static string? IdSlug(string? id)
    {
        var slug = new string([.. (id ?? "").ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]);
        if (slug.Length > MaxSlug - 6) slug = slug[..(MaxSlug - 6)];
        return slug.Length == 0 ? null : slug;
    }

    /// <summary>The first label of the host in lower case letters and digits (an address of numbers: all its digits), cut so that a hash still fits in <see cref="MaxSlug"/>; <c>app</c> when nothing is left.</summary>
    public static string Slug(string origin)
    {
        var host = Uri.TryCreate(origin, UriKind.Absolute, out var u) ? u.Host : origin;
        var label = System.Net.IPAddress.TryParse(host.Trim('[', ']'), out _) ? host : host.Split('.')[0];
        var slug = new string([.. label.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit)]);
        if (slug.Length > MaxSlug - 6) slug = slug[..(MaxSlug - 6)];
        return slug.Length == 0 ? "app" : slug;
    }

    /// <summary>The name an agent sees: prefix and tool name, or null when it would be longer than <see cref="MaxToolName"/> or the tool name is not one this door can carry.</summary>
    public static string? PrefixedName(string prefix, string? tool) => IsRawToolName(tool) && prefix.Length + tool!.Length <= MaxToolName ? prefix + tool : null;

    /// <summary>Splits a name an agent sent at its first underscore: the prefix (with the underscore) and the tool name of the app; null for a name with no tool part.</summary>
    public static (string Prefix, string Tool)? SplitAppTool(string? name)
    {
        if (name is null || name.Length > MaxToolName) return null;
        var i = name.IndexOf('_');
        if (i <= 0 || i == name.Length - 1) return null;
        return IsRawToolName(name[(i + 1)..]) && name[..i].All(char.IsAsciiLetterOrDigit) ? (name[..(i + 1)], name[(i + 1)..]) : null;
    }
}
