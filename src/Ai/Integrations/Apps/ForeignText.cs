using System.Text.Json;

namespace Ai.Integrations;

/// <summary>
/// What a tool list says about one tool, as far as this app's own rules need it: <see cref="ReadOnly"/> is <c>readOnlyHint</c> (null: not said, or the list could not be read), <see cref="Destructive"/> <c>destructiveHint</c>,
/// <see cref="Outside"/> <c>_meta.outside</c> (the tool gives something out), <see cref="ForeignText"/> <c>_meta.foreignText</c> (its answer holds text of strangers). <see cref="Known"/> is false when nothing could be read.
/// </summary>
public sealed record ToolFacts(bool? ReadOnly = null, bool Destructive = false, bool Outside = false, bool ForeignText = false, bool Known = false)
{
    public static readonly ToolFacts Unknown = new();

    /// <summary>What JulOS is told as <c>goesOut</c>: the tool gives something out, or nothing is known about it (in doubt the stricter reading; a read is not held up by it).</summary>
    public bool GoesOut => Outside || !Known;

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
/// Which tool answers hold text of strangers (docs/CHAT.md, "Text of strangers"). An app says it with <c>_meta.foreignText</c> in its tool list, and a true mark always counts. Without the mark the default is YES: an app or a tool nobody has
/// judged counts as text of strangers, its errors and the answers of its writes too. The ONE table below, and only it, names what is the family's OWN state.
/// </summary>
public static class ForeignTools
{
    /// <summary>Apps whose answers are the family's own state, all but these tools: program output, logs, what was asked from outside, and texts that others wrote (release notes, catalogs of other people's repositories, their files).</summary>
    private static readonly Dictionary<string, string[]> OwnAllBut = new()
    {
        ["docker"] = ["container_logs", "read_merged_logs", "terminal_read", "deploy_status", "install_status", "read_install",          // program output
                      "read_updates",          // release notes of images
                      "read_catalog_apps", "read_install_plan", "read_take_in_plan", "list_app_sources", "add_app_source", "fetch_app_source",          // names, texts and errors from other people's catalogs
                      "review_foreign", "preview_start_foreign",          // the file of another program
                      "read_container_facts"],          // what a container says about itself
        ["caddy"] = ["read_stats", "read_stats_hosts", "read_today_numbers", "read_reader_status",          // statistics
                     "read_events_page", "read_protection", "read_sign_ins",          // hosts and paths as strangers asked for them
                     "read_shield", "refresh_shield"],          // what the outside protection saw and fetched
        ["nas"] = ["read_history"],
    };

    /// <summary>Apps of which only these tools answer with the family's own state.</summary>
    private static readonly Dictionary<string, string[]> OwnOnly = new()
    {
        ["pages"] = ["read_sites"],
        ["todo"] = ["list_areas"],          // the items come from linked Google lists and can hold a mail's subject or somebody else's words
    };

    /// <summary>Whether an answer of the tool <paramref name="tool"/> of the app with the prefix <paramref name="prefix"/> (<c>mail_</c>) holds text of strangers. What could not be read about a tool counts as yes.</summary>
    public static bool Is(string prefix, string tool, ToolFacts facts)
    {
        if (!facts.Known || facts.ForeignText) return true;
        foreach (var (app, but) in OwnAllBut)
            if (IsApp(prefix, app)) return but.Contains(tool);
        return !OwnOnly.Any(o => IsApp(prefix, o.Key) && o.Value.Contains(tool));
    }

    /// <summary>The prefix of this app, and only its exact id: a longer name (<c>nasfacade</c>) or the name with the hash two apps of one name get is not this app (in doubt: text of strangers).</summary>
    private static bool IsApp(string prefix, string app) => prefix.Length == app.Length + 1 && prefix[^1] == '_' && prefix.StartsWith(app, StringComparison.Ordinal);
}
