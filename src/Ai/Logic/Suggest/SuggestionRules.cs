using System.Text;
using System.Text.Json;
using Ai.Integrations;

namespace Ai;

/// <summary>A suggestion that passed the rules: the tool as the person's tool list names it (<see cref="Shown"/>), the app it belongs to, the tool behind the prefix, the cleaned title, the arguments as compact JSON (what the press runs) and the preview.</summary>
public sealed record SuggestionDraft(string Shown, AppRef App, string Tool, string Title, string ArgumentsJson, string Preview);

/// <summary>A suggestion that is refused: a stable code the model is told (<see cref="SuggestionRules.Message"/>), never a text of the person's.</summary>
public sealed record SuggestionRefusal(string Code);

/// <summary>One card as the pages read it (table <c>suggestions</c>). <see cref="State"/> is proposed, running, waiting, done, declined or failed.</summary>
public sealed record SuggestionRow(Guid Id, Guid UserId, string SourceKind, Guid SourceId, Guid? SourceMessage, string App, string AppName, string Tool, string Title, string ArgumentsJson, string Preview, string State, Guid? Proposal, bool ToldGone, string? ResultCode, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string[]? Read = null, string[]? Foreign = null)
{
    /// <summary>What the chat or the note had read when the card was made: where the push came from.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ChatReading Origin => new(Foreign ?? [], Read ?? []);
}

/// <summary>
/// Pure rules of the suggestion cards (docs/SUGGEST-PLAN.md): the names and limits, the check of a proposal of the model against the tools the person may use, the title and the preview a card shows, and the texts the model is told. No database, no clock, no call.
/// The model only PROPOSES; nothing here runs a write.
/// </summary>
public static class SuggestionRules
{
    /// <summary>The name of the built-in tool of the chat and of the note.</summary>
    public const string ToolName = "suggest";
    public const string Chat = "chat", Note = "note";
    public const string Proposed = "proposed", Running = "running", Waiting = "waiting", Done = "done", Declined = "declined", Failed = "failed";
    /// <summary>At most this many cards per answer of the chat and per note.</summary>
    public const int MaxPerSource = 3;
    public const int MaxTitle = 120, MaxPreview = 500, MaxArgumentBytes = 8 * 1024;
    /// <summary>Cards are kept this many days (the housekeeping of the worker).</summary>
    public const int KeepDays = 30;
    /// <summary>A card that is "running" and was never finished (the process stopped in the middle) is given up after this long; it is never run again.</summary>
    public static readonly TimeSpan RunningStale = TimeSpan.FromMinutes(20);

    public static bool SourceOk(string? kind) => kind is Chat or Note;

    public static readonly string[] Codes = ["unknown_tool", "read_only", "not_an_app_tool", "bad_arguments", "too_long", "bad_title"];

    /// <summary>What the model is told for a refusal (it reads it and may try again or tell the person in words).</summary>
    public static string Message(string code) => code switch
    {
        "unknown_tool" => "There is no such tool. Name one of the tools you were given exactly.",
        "read_only" => "This tool only reads. A suggestion is for a tool that adds or changes something.",
        "not_an_app_tool" => "Only the tools of the apps can be suggested.",
        "bad_arguments" => "The arguments are not a JSON object of at most 8 KB.",
        "too_long" => "The arguments are too long to show on a card in full. The person must see everything the press does: make them shorter, or ask in words.",
        "bad_title" => "The title is empty. Say in a few words what the card does.",
        "dangerous" => "This tool is dangerous (it deletes or gives something out): it is not offered as a card. Call the tool itself or ask the person in words, the normal approval protects it.",
        "danger_unknown" => "It could not be checked whether this tool is dangerous, so it is not offered as a card. Call the tool itself: the person is then asked to approve it.",
        "too_many" => "Too many suggestions in one answer. Ask the person in words instead.",
        "unavailable" => "The suggestion could not be kept.",
        _ => "The suggestion is not valid.",
    };

    /// <summary>The title as a card shows it: control characters dropped, blanks and line breaks collapsed to one blank, trimmed, cut to <see cref="MaxTitle"/> characters (never in the middle of a pair). Empty when nothing is left.</summary>
    public static string CleanTitle(string? title) => ChatRules.Fit(string.Join(' ', ChatRules.Clean(title).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), MaxTitle).Trim();

    /// <summary>
    /// A proposal of the model checked against the tools the person may use now (<paramref name="open"/>: the whole set the person's agent has, never the note's read-only set). The tool must be in the list under exactly this name, must not be read-only (a read is never
    /// a card) and must belong to an app (<paramref name="resolve"/> finds the app of a prefixed name). The arguments must be a JSON object of at most <see cref="MaxArgumentBytes"/> bytes; they are kept as compact JSON.
    /// The title is cleaned and must not be empty; the preview is made from the arguments. Dangerous tools are not decided here (the app says it, <see cref="AppSource.DangerOfAsync"/>).
    /// </summary>
    public static (SuggestionDraft? Draft, SuggestionRefusal? Refusal) Check(string? tool, string? title, string? argumentsJson, IEnumerable<ChatTool> open, Func<string, (AppRef App, string Tool)?> resolve)
    {
        if (string.IsNullOrWhiteSpace(tool) || open.FirstOrDefault(t => t.Name == tool.Trim()) is not { } known) return (null, new("unknown_tool"));
        if (known.ReadOnly) return (null, new("read_only"));
        if (resolve(known.Name) is not { } target) return (null, new("not_an_app_tool"));
        if (Arguments(argumentsJson) is not { } compact) return (null, new("bad_arguments"));
        var preview = FullPreview(compact);
        if (preview.Length > MaxPreview) return (null, new("too_long"));          // the card shows ALL the press does: never a cut preview that hides the end of the arguments
        var clean = CleanTitle(title);
        if (clean.Length == 0) return (null, new("bad_title"));
        return (new SuggestionDraft(known.Name, target.App, target.Tool, clean, compact, preview), null);
    }

    /// <summary>The arguments as compact JSON when they are a JSON object of at most <see cref="MaxArgumentBytes"/> bytes (in the text and when written out), else null.</summary>
    public static string? Arguments(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaxArgumentBytes) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var compact = JsonSerializer.Serialize(doc.RootElement);
            return Encoding.UTF8.GetByteCount(compact) <= MaxArgumentBytes ? compact : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>What the card shows under the title, and what JulOS shows the person: one line per argument ("key: value", values as text, nested values as JSON), cleaned and cut to <see cref="MaxPreview"/> characters. The model writes none of it. <see cref="Check"/> refuses arguments whose preview would be cut, so a card never hides part of what the press runs.</summary>
    public static string PreviewOf(string argumentsJson) => ChatRules.Fit(FullPreview(argumentsJson), MaxPreview).Trim();

    private static string FullPreview(string argumentsJson)
    {
        var sb = new StringBuilder();
        using var doc = JsonDocument.Parse(argumentsJson);
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            if (sb.Length > 0) sb.Append('\n');
            var value = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText();
            sb.Append(ChatRules.Clean(p.Name)).Append(": ").Append(string.Join(' ', ChatRules.Clean(value).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        }
        return sb.ToString().Trim();
    }

    /// <summary>The definition of the built-in tool as the chat offers it: the model sees all the person's tools anyway, so it names one of them.</summary>
    public static readonly ChatTool ChatTool = new(ToolName,
        "Propose ONE concrete step as a card the person can press, for example adding a task or an appointment. Name the exact tool (one of your tools that adds or changes something), a short title and its arguments exactly as the tool takes them. " +
        "This does nothing yet: the person decides with a button, so never say that it was done. Use it when the person asks for something to be added or you see a clear next step. Never for something dangerous or that deletes.",
        SchemaJson);

    private const string SchemaJson = """{"type":"object","properties":{"tool":{"type":"string","description":"the exact name of one of your tools"},"title":{"type":"string","maxLength":120,"description":"what the card does, in a few words, in the person's language"},"arguments":{"type":"object","description":"the arguments of that tool"}},"required":["tool","title","arguments"]}""";

    /// <summary>
    /// The definition of the tool for the note: the note's model sees NO other tool, so the list of tools it may name goes into the description (names, short descriptions and schemas of the person's tools that add or change something, capped at
    /// <paramref name="maxChars"/> in all). Null when there is no such tool (then the note offers none).
    /// </summary>
    public static ChatTool? ForNote(IEnumerable<ChatTool> writeTools, int maxChars = 6000)
    {
        var sb = new StringBuilder("Propose a concrete step as a card the person can press (at most three). This does nothing yet: the person decides. Name the exact tool, a short title in the person's language and the arguments exactly as the tool takes them. Only these tools:");
        var any = false;
        foreach (var t in writeTools)
        {
            var line = "\n- " + t.Name + ": " + ChatRules.Fit(t.Description, 160).Replace('\n', ' ') + " Schema: " + ChatRules.Fit(t.SchemaJson, 500);
            if (sb.Length + line.Length > maxChars) break;
            sb.Append(line); any = true;
        }
        return any ? new ChatTool(ToolName, sb.ToString(), SchemaJson) : null;
    }

    /// <summary>The tools of a set that a card may name: the write tools of the apps (never a read tool, never one of JulOS itself, never the tools of this app's own: <c>memory_propose</c> and <c>suggest</c> are written like an app's tool and are no app's).</summary>
    public static IEnumerable<ChatTool> WriteTools(IEnumerable<ChatTool> tools) => tools.Where(t => !t.ReadOnly && t.Name != MemoryRules.ToolName && t.Name != ToolName && McpRules.SplitAppTool(t.Name) is not null);

    /// <summary>The fields of a call of the tool: the tool, the title and the arguments as JSON text (an object, or text that is an object). Null for each that is missing or has the wrong kind.</summary>
    public static (string? Tool, string? Title, string? Arguments) Parts(string? callJson)
    {
        if (string.IsNullOrWhiteSpace(callJson)) return (null, null, null);
        try
        {
            using var doc = JsonDocument.Parse(callJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, null, null);
            string? Text(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            string? args = null;
            if (root.TryGetProperty("arguments", out var a)) args = a.ValueKind == JsonValueKind.Object ? a.GetRawText() : a.ValueKind == JsonValueKind.String ? a.GetString() : null;
            return (Text("tool"), Text("title"), args);
        }
        catch (JsonException) { return (null, null, null); }
    }

    /// <summary>A result code as it is kept: letters, digits and underscores, at most 64 (a code from outside never carries anything else into the table).</summary>
    public static string Code(string? code)
    {
        var safe = new string([.. (code ?? "").Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').Take(64)]);
        return safe.Length == 0 ? "error" : safe;
    }

    /// <summary>The key of the text a card shows for its state (the card itself writes nothing for a declined one).</summary>
    public static string StateKey(string state) => "suggest.card." + state;
}
