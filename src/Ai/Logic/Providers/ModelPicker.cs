namespace Ai;

/// <summary>Why a model stands under "Vorschläge". Each comes from a fact the app has (free, thinking levels), never from a judgement about quality.</summary>
public enum SuggestionKind { Free, Thinking }

/// <summary>One entry of the model choice: the model, and why it is suggested (null: not under the suggestions).</summary>
public sealed record PickedModel(ModelView Model, SuggestionKind? Suggestion = null);

/// <summary>
/// One section of the model choice. <see cref="Kind"/> says what it is: "favorites", "recent", "suggestions" or "provider"; a provider section carries the provider's id and, for OpenRouter, the vendor.
/// </summary>
public sealed record PickSection(string Kind, string? Provider, string? Vendor, IReadOnlyList<PickedModel> Models);

/// <summary>
/// Sorts the models into the sections of the choice: favourites, the models used last, suggestions, then one section per provider (OpenRouter: one per vendor). A model stands once, in the first
/// section that claims it. Pure: no database, no texts.
/// </summary>
public static class ModelPicker
{
    public const int MaxRecent = 3;
    /// <summary>With fewer models than this a person sees them all at once: no suggestions.</summary>
    public const int SuggestFrom = 7;

    /// <summary>
    /// The model an empty choice starts with, never one that answers with more than text: the chat's own, the default of the settings, the one used last, the first favourite, then a model of the Codex bridge
    /// (it costs nothing per message), then a free one, else the first. With nothing to offer: the chat's model or the default, unless it is known to be unfit.
    /// </summary>
    public static string Preselect(IReadOnlyList<ModelView> models, string? chatModel, string? defaultModel, IReadOnlyList<string> recent, IReadOnlyList<string> favorites)
    {
        var offered = models.Where(static m => m.TextOnly).ToList();
        if (offered.Count == 0)
            return new[] { chatModel, defaultModel }.FirstOrDefault(id => id is { Length: > 0 } && models.All(m => m.Id != id)) ?? "";
        var ids = offered.Select(static m => m.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in new[] { chatModel, defaultModel }.Concat(recent).Concat(favorites))
            if (id is not null && ids.Contains(id)) return id;
        return (offered.FirstOrDefault(static m => m.Provider == "codex") ?? offered.FirstOrDefault(static m => m.Free) ?? offered[0]).Id;
    }

    /// <summary>
    /// The model offered while the installation has no default: one of the Codex bridge (it costs nothing per message), then a free one, then any other; among equals a favourite of the person, then one used last, then the order of the list.
    /// Never one that answers with more than text. Null when no provider offers one. A suggestion only: it counts when the person saves it.
    /// </summary>
    public static string? SuggestDefault(IReadOnlyList<ModelView> models, IReadOnlyList<string> recent, IReadOnlyList<string> favorites) =>
        models.Where(static m => m.TextOnly)
            .OrderBy(static m => m.Provider == "codex" ? 0 : m.Free ? 1 : 2)
            .ThenBy(m => favorites.Contains(m.Id) ? 0 : recent.Contains(m.Id) ? 1 : 2)
            .FirstOrDefault()?.Id;

    public static IReadOnlyList<PickSection> Sections(IReadOnlyList<ModelView> models, IReadOnlyList<string> favorites, IReadOnlyList<string> recent)
    {
        var sections = new List<PickSection>();
        var byId = new Dictionary<string, ModelView>(StringComparer.Ordinal);
        foreach (var m in models) byId.TryAdd(m.Id, m);
        var used = new HashSet<string>(StringComparer.Ordinal);

        void Add(string kind, IReadOnlyList<PickedModel> picked)
        {
            if (picked.Count > 0) sections.Add(new PickSection(kind, null, null, picked));
        }

        Add("favorites", [.. favorites.Where(id => byId.ContainsKey(id) && used.Add(id)).Select(id => new PickedModel(byId[id]))]);
        Add("recent", [.. recent.Where(id => byId.ContainsKey(id) && !used.Contains(id)).Take(MaxRecent).Where(used.Add).Select(id => new PickedModel(byId[id]))]);
        if (models.Count >= SuggestFrom)
            Add("suggestions", [.. Suggest(models).Where(s => used.Add(s.Model.Id))]);

        var groups = models.Where(m => !used.Contains(m.Id))
            .GroupBy(m => (m.Provider, Vendor: VendorOf(m)))
            .OrderBy(g => ProviderOrder(g.Key.Provider)).ThenBy(g => g.Key.Vendor ?? "", StringComparer.OrdinalIgnoreCase);
        foreach (var g in groups) sections.Add(new PickSection("provider", g.Key.Provider, g.Key.Vendor, [.. g.Select(m => new PickedModel(m))]));
        return sections;
    }

    /// <summary>At most one per kind: the free model with the largest context, the model with the most thinking levels (then the largest context). No "lowest price": the cheapest model of a big list is often one for a special job.</summary>
    public static IEnumerable<PickedModel> Suggest(IReadOnlyList<ModelView> models)
    {
        var free = models.Where(m => m.Free).OrderByDescending(m => m.Context ?? 0).ThenBy(m => m.Id, StringComparer.Ordinal).FirstOrDefault();
        if (free is not null) yield return new PickedModel(free, SuggestionKind.Free);
        var thinking = models.Where(m => m.Efforts.Length > 0).OrderByDescending(m => m.Efforts.Length).ThenByDescending(m => m.Context ?? 0).ThenBy(m => m.Id, StringComparer.Ordinal).FirstOrDefault();
        if (thinking is not null) yield return new PickedModel(thinking, SuggestionKind.Thinking);
    }

    /// <summary>The vendor of an OpenRouter model ("openrouter/meta-llama/..." gives "Meta"): the name before the colon of the model's name ("Meta: Llama 3.3"), else the part of the id. Null for every other provider.</summary>
    public static string? VendorOf(ModelView m)
    {
        if (m.Provider != "openrouter") return null;
        var colon = m.Name.IndexOf(':');
        if (colon > 0 && colon <= 40 && m.Name[..colon].Trim() is { Length: > 0 } named && !named.Contains('/')) return named;
        var rest = m.Id.AsSpan(Math.Min(m.Id.Length, "openrouter/".Length));
        var slash = rest.IndexOf('/');
        return slash > 0 ? rest[..slash].ToString() : null;
    }

    /// <summary>The name in the list: without the vendor when the section already says it, and without the "(free)" the badge already says.</summary>
    public static string Label(ModelView m, bool inVendorSection)
    {
        var name = m.Name;
        if (inVendorSection && VendorOf(m) is { } vendor && name.StartsWith(vendor + ":", StringComparison.Ordinal)) name = name[(vendor.Length + 1)..].TrimStart();
        if (m.Free && name.EndsWith("(free)", StringComparison.OrdinalIgnoreCase)) name = name[..^"(free)".Length].TrimEnd();
        return name.Length == 0 ? m.Id : name;
    }

    private static int ProviderOrder(string id) => id switch { "openai" => 0, "anthropic" => 1, "codex" => 2, "openrouter" => 3, _ => 4 };
}
