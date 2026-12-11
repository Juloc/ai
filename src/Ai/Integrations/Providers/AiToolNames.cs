using System.Security.Cryptography;
using System.Text;

namespace Ai.Integrations;

/// <summary>
/// Tool names the providers accept: letters, digits, underscore and dash, at most 64 characters (OpenAI, Anthropic). The tools of the family have dots (<c>julos.host_status</c>), which they refuse. A pure mapping:
/// a dot becomes two underscores, any other character one underscore, a name too long is cut; two names that come to the same text (<c>a.b</c> and <c>a__b</c>) are told apart by a short hash of the original, so the mapping
/// of a SET of names is always one to one and <see cref="ToolNameMap.Original"/> brings back exactly the name that was mapped.
/// </summary>
public static class AiToolNames
{
    public const int MaxLength = 64;

    /// <summary>The plain mapping of one name (without looking at the others): what a name without a clash becomes.</summary>
    public static string Safe(string name)
    {
        var sb = new StringBuilder(name.Length + 4);
        foreach (var c in name)
        {
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-') sb.Append(c);
            else if (c == '.') sb.Append("__");
            else sb.Append('_');
            if (sb.Length >= MaxLength) break;
        }
        if (sb.Length == 0) sb.Append("tool");
        return sb.Length > MaxLength ? sb.ToString(0, MaxLength) : sb.ToString();
    }

    /// <summary>The mapping of a set of names: one to one, the same on every run.</summary>
    public static ToolNameMap Map(IEnumerable<string> originals)
    {
        var distinct = originals.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var taken = new Dictionary<string, string>(StringComparer.Ordinal);          // safe name to original
        // a name that is already safe keeps its own text; the others give way
        foreach (var o in distinct.Where(o => Safe(o) == o)) taken[o] = o;
        foreach (var o in distinct.Where(o => Safe(o) != o))
        {
            var safe = Safe(o);
            for (var hash = 6; taken.ContainsKey(safe); hash += 4)
            {
                var suffix = "_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(o)))[..Math.Min(hash, 64)];
                safe = Safe(o)[..Math.Min(Safe(o).Length, MaxLength - suffix.Length)] + suffix;
            }
            taken[safe] = o;
        }
        return new ToolNameMap(taken);
    }
}

/// <summary>The names of one set of tools: to the provider's form and back.</summary>
public sealed class ToolNameMap
{
    private readonly Dictionary<string, string> _toOriginal;
    private readonly Dictionary<string, string> _toSafe;

    internal ToolNameMap(Dictionary<string, string> safeToOriginal)
    {
        _toOriginal = safeToOriginal;
        _toSafe = safeToOriginal.ToDictionary(p => p.Value, p => p.Key, StringComparer.Ordinal);
    }

    /// <summary>The provider's form of a name; a name that is not in the set (an old step of a chat whose tool is gone) gets the plain mapping.</summary>
    public string Safe(string original) => _toSafe.TryGetValue(original, out var safe) ? safe : AiToolNames.Safe(original);

    /// <summary>The original name for what the model called, or null when it called something that is not in the set.</summary>
    public string? Original(string safe) => _toOriginal.GetValueOrDefault(safe);

    public int Count => _toOriginal.Count;
}

/// <summary>What the providers share about tool definitions.</summary>
public static class AiTools
{
    private static readonly System.Text.Json.Nodes.JsonObject Empty = new() { ["type"] = "object", ["properties"] = new System.Text.Json.Nodes.JsonObject() };

    /// <summary>The schema of the arguments as a JSON node: the one the tool gave when it is an object, else an empty object schema (every provider insists on an object).</summary>
    public static System.Text.Json.Nodes.JsonNode Schema(string? json)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(json) && System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonObject o) { if (o["type"] is null) o["type"] = "object"; return o; }
        }
        catch (System.Text.Json.JsonException) { }
        return Empty.DeepClone();
    }

    /// <summary>The arguments of a call as an object node (a model may send nothing or text that is not JSON: then an empty object).</summary>
    public static System.Text.Json.Nodes.JsonNode Arguments(string? json)
    {
        try { if (!string.IsNullOrWhiteSpace(json) && System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonObject o) return o; }
        catch (System.Text.Json.JsonException) { }
        return new System.Text.Json.Nodes.JsonObject();
    }
}
