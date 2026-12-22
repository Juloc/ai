using Base.Ui;

namespace Ai;

/// <summary>
/// The entries of every model choice (chat, settings, daily note): the sections of <see cref="ModelPicker"/> (favourites, last used, suggestions, per provider and per OpenRouter vendor) as the base's <see cref="Choice"/>s, each with a
/// second line of facts and the badge "Gratis". They need the texts of the person, so they are made while the page is written.
/// </summary>
public static class ModelChoices
{
    /// <summary>The choices. <paramref name="emptyKey"/>: the entry with the value "" ("Default model", "None"); null: none. Models that answer with more than text are not offered. A <paramref name="chosen"/> model that is not offered stays in the list of a form, so saving never drops it silently.</summary>
    public static Choice[] Build(ref Html h, ModelList models, string chosen, string? emptyKey)
    {
        var list = new List<Choice>();
        var offered = models.Models.Where(static m => m.TextOnly).ToList();
        var none = offered.Count == 0;
        if (emptyKey is not null) list.Add(new Choice("", emptyKey));
        else if (none) list.Add(new Choice("", "chat.model_default"));
        if (chosen.Length > 0 && offered.All(m => m.Id != chosen) && (emptyKey is not null || none)) list.Add(new Choice(chosen, "", Text: chosen));
        foreach (var section in ModelPicker.Sections(offered, models.Favorites, models.Recent))
        {
            var group = Title(ref h, section);
            foreach (var picked in section.Models)
            {
                var m = picked.Model;
                list.Add(new Choice(m.Id, "", Text: ModelPicker.Label(m, section.Vendor is not null), Sub: Sub(ref h, picked, section), Badge: m.Free ? h.Plain("models.free") : null, Group: group));
            }
        }
        return [.. list];
    }

    /// <summary>The name of a provider; a provider without a text of its own shows its id.</summary>
    public static string Provider(ref Html h, string id) => h.Texts.TryGet("provider." + id, out _) ? h.Plain("provider." + id) : id;

    private static string Title(ref Html h, PickSection s) => s.Kind switch
    {
        "favorites" => h.Plain("models.favorites"),
        "recent" => h.Plain("models.recent"),
        "suggestions" => h.Plain("models.suggestions"),
        _ => s.Vendor is { } vendor ? Provider(ref h, s.Provider!) + " · " + vendor : Provider(ref h, s.Provider!),
    };

    /// <summary>The second line: why it is suggested, then the facts the app has (the price for input and output, the provider outside its own section, the context window), and the id, which the search reads too. The price stands first: a phone cuts the end of the line.</summary>
    private static string Sub(ref Html h, PickedModel picked, PickSection section)
    {
        var parts = new List<string>(4);
        var m = picked.Model;
        if (picked.Suggestion is { } why) parts.Add(h.Plain(why == SuggestionKind.Free ? "models.why.free" : "models.why.thinking"));
        if (m.Price is { } price && m.OutputPrice is { } output && (price > 0 || output > 0)) parts.Add(h.Plain("models.price").Replace("{in}", Fmt.Number(ref h, (double)price, 2)).Replace("{out}", Fmt.Number(ref h, (double)output, 2)));
        if (section.Kind != "provider") parts.Add(Provider(ref h, m.Provider));
        if (m.Context is { } context) parts.Add(h.Plain("models.context").Replace("{n}", (context >= 1000 ? (context / 1000) + "k" : context.ToString()).ToString()));
        var id = m.Id[(m.Id.IndexOf('/') + 1)..];
        if (section.Kind == "provider" && !string.Equals(id, ModelPicker.Label(m, section.Vendor is not null), StringComparison.OrdinalIgnoreCase)) parts.Add(id);
        return string.Join(" · ", parts);
    }
}

/// <summary>A model choice as a form field of a page (settings, daily note): the base's <see cref="FormSelect"/> with search and the entries of <see cref="ModelChoices"/>.</summary>
public sealed class ModelField(FormState form, string name, string labelKey, ModelList models, string chosen, string emptyKey, string hintKey) : IComponent
{
    public void Write(ref Html h) =>
        new FormSelect(name, labelKey, form, ModelChoices.Build(ref h, models, chosen, emptyKey), chosen) { Search = true }.Hint(hintKey).Write(ref h);
}
