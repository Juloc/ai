using System.Text.Json;
using Ai.Integrations;

namespace Ai;

/// <summary>
/// How a proposal of the model becomes a card (docs/SUGGEST-PLAN.md), for the chat and for the notes: <see cref="PrepareAsync"/> checks the call of the tool <c>suggest</c> against the tools the person may use now (<see cref="SuggestionRules.Check"/>) and asks the app
/// whether the tool is dangerous (<see cref="AppSource.DangerOfAsync"/>): a dangerous tool never becomes a card; <see cref="KeepAsync"/> stores the card in the state proposed. Nothing is ever run here: the model only proposes, the person's press runs it.
/// </summary>
public sealed class SuggestionIntake(AppSource apps, McpClientStore clients, SuggestionStore store, ILogger<SuggestionIntake> log)
{
    /// <summary>
    /// A call of <c>suggest</c> checked against <paramref name="open"/> (the whole set of the person's agent, the chat's or the note's own full set, never a read-only subset). Returns the draft, or the code of the refusal that the model is told
    /// (<see cref="SuggestionRules.Message"/>).
    /// </summary>
    public async Task<(SuggestionDraft? Draft, string? Refusal)> PrepareAsync(Guid userId, ChatToolSet open, string callJson, CancellationToken ct)
    {
        if (open.Client is not { } agent) return (null, "unavailable");
        var (tool, title, arguments) = SuggestionRules.Parts(callJson);
        var listed = await apps.AppsAsync(ToolClient.Of(agent), ct);          // the same union the chat's tool set was made from: an app of JulOS's list (no own connection) can be suggested too
        // the model names a tool as it saw it (the provider-safe form in the chat); the set maps it back to the name behind the prefix
        var name = tool is null ? null : open.Names.Original(tool.Trim()) ?? tool.Trim();
        var (draft, refusal) = SuggestionRules.Check(name, title, arguments, open.Tools, n => McpRules.SplitAppTool(n) is { } s && listed.FirstOrDefault(a => a.Prefix == s.Prefix) is { } app ? (app, s.Tool) : null);
        if (draft is null) return (null, refusal!.Code);
        if (await clients.PersonSubAsync(userId, ct) is not { } sub) return (null, "unavailable");
        // only a tool the app says is routine becomes a card: dangerous, and "not known" (the list could not be read, the tool is not in it), are refused
        var danger = await apps.DangerOfAsync(ToolClient.Of(agent), sub, draft.App.Origin, draft.Tool, ct);
        if (danger != AppSource.Routine) return (null, danger == AppSource.DangerUnknown ? "danger_unknown" : "dangerous");
        return (draft, null);
    }

    /// <summary>Stores the card (state proposed) and returns its id; null when it could not be kept (the model is told, nothing is shown). <paramref name="origin"/>: what had been read, so the card says where the push came from.</summary>
    public async Task<Guid?> KeepAsync(Guid userId, string sourceKind, Guid sourceId, Guid? sourceMessage, SuggestionDraft draft, ChatReading origin, CancellationToken ct)
    {
        try { return await store.AddAsync(userId, sourceKind, sourceId, sourceMessage, draft, origin, ct); }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException) { log.LogError(e, "Suggestions: a card could not be kept"); return null; }
    }

    /// <summary>The call as the chat keeps it in the step (so a later turn can hand it back to the model): the tool, the cleaned title and the arguments.</summary>
    public static string Kept(SuggestionDraft draft)
    {
        using var args = JsonDocument.Parse(draft.ArgumentsJson);
        return JsonSerializer.Serialize(new Dictionary<string, object> { ["tool"] = draft.Shown, ["title"] = draft.Title, ["arguments"] = args.RootElement.Clone() });
    }
}
