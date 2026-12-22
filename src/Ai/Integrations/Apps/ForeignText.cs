using System.Text.Json;

namespace Ai.Integrations;

/// <summary>
/// What a tool list says about one tool, as far as this app's own rules need it: <see cref="ReadOnly"/> is <c>readOnlyHint</c> (null: not said, or the list could not be read), <see cref="Destructive"/> <c>destructiveHint</c>,
/// <see cref="Outside"/> <c>_meta.outside</c> (the tool gives something out), <see cref="ForeignText"/> <c>_meta.foreignText</c> (its answer holds text of strangers). <see cref="Known"/> is false when nothing could be read.
/// </summary>
public sealed record ToolFacts(bool? ReadOnly = null, bool Destructive = false, bool Outside = false, bool ForeignText = false, bool Known = false)
{
    public static readonly ToolFacts Unknown = new();

    /// <summary>The facts of one entry of a tool list. A mark that is there and is not <c>false</c> counts (in doubt the stricter reading).</summary>
    public static ToolFacts Of(JsonElement tool)
    {
        static JsonElement Object(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;
        static bool Marked(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.False;
        var hints = Object(tool, "annotations");
        var meta = Object(tool, "_meta");
        bool? readOnly = hints.ValueKind == JsonValueKind.Object && hints.TryGetProperty("readOnlyHint", out var r) && r.ValueKind is JsonValueKind.True or JsonValueKind.False ? r.GetBoolean() : null;
        var destructive = hints.ValueKind == JsonValueKind.Object && hints.TryGetProperty("destructiveHint", out var d) && d.ValueKind == JsonValueKind.True;
        return new ToolFacts(readOnly, destructive, Marked(meta, "outside"), Marked(meta, "foreignText"), true);
    }
}

/// <summary>
/// Which tool answers hold text of strangers (docs/CHAT.md, "Text of strangers"). The app says it with <c>_meta.foreignText</c> in its tool list. Until the apps carry that mark, the ONE table below says it for them, and only here:
/// every read of the apps mail, files, calendar, receipts, paper, schoolnotes and remote (also as <c>remote-desk</c>), and the logs and the terminal of docker. An error answer of such a tool counts like any answer.
/// </summary>
public static class ForeignTools
{
    private static readonly string[] EveryRead = ["mail", "files", "calendar", "receipts", "paper", "schoolnotes", "remote", "remotedesk"];
    private static readonly string[] DockerLogs = ["container_logs", "read_merged_logs", "terminal_read"];
    private const string Docker = "docker";

    /// <summary>Whether an answer of the tool <paramref name="tool"/> of the app with the prefix <paramref name="prefix"/> (<c>mail_</c>) holds text of strangers. What could not be read about a tool counts as yes.</summary>
    public static bool Is(string prefix, string tool, ToolFacts facts)
    {
        if (!facts.Known || facts.ForeignText) return true;
        if (IsApp(prefix, Docker) && DockerLogs.Contains(tool)) return true;
        return facts.ReadOnly != false && EveryRead.Any(app => IsApp(prefix, app));
    }

    /// <summary>The prefix of this app: its id, or its id and the hash two apps of one name get (<see cref="McpRules.Prefixes(IEnumerable{string})"/>).</summary>
    private static bool IsApp(string prefix, string app)
    {
        var slug = prefix.TrimEnd('_');
        return slug.StartsWith(app, StringComparison.Ordinal) && (slug.Length == app.Length || slug.Length >= app.Length + 6 && slug[app.Length..].All(char.IsAsciiHexDigitLower));
    }
}
