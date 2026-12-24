using System.Text.RegularExpressions;

namespace Ai;

/// <summary>
/// The three ready-made orders of an app's page (docs/GATEWAY.md, "Presets"): Sparsam (<see cref="Save"/>), Ausgewogen (<see cref="Even"/>), Beste Qualität (<see cref="Best"/>). Pure: the caller hands in the text models on offer
/// from every provider that is on for apps (not only the ones the app may use already), and gets at most <see cref="Candidates.MaxOrder"/> of them back, no doubles, in the order they are tried. A sensitive app never gets a model of
/// a provider that is not trusted. <see cref="Save"/> never holds a model that costs money by use.
/// </summary>
public static partial class OrderPresets
{
    public const string Save = "save", Even = "even", Best = "best";
    public static readonly string[] Keys = [Save, Even, Best];

    public static bool Valid(string? preset) => preset is Save or Even or Best;

    /// <summary>The gateway's free router: the free pick when the default model is not free.</summary>
    public const string FreeRouter = "openrouter/openrouter/free";

    // The ONE table of family names (the providers that are paid by use with a key). A model of another family, a paid model of OpenRouter or a variant of a family is never picked.
    // Each pattern takes the version numbers ("major", "minor") and, when the name has one, the date of the snapshot.
    private static readonly IReadOnlyDictionary<string, (Regex Small, Regex Strong)> Families = new Dictionary<string, (Regex, Regex)>(StringComparer.Ordinal)
    {
        ["anthropic"] = (Haiku(), Opus()),
        ["openai"] = (Mini(), Plain()),
    };

    [GeneratedRegex(@"\Aclaude-(?:(?<major>\d{1,2})(?:-(?<minor>\d{1,2}))?-)?haiku(?:-(?<major>\d{1,2})(?:-(?<minor>\d{1,2}))?)?(?:-(?<date>\d{8})|-latest)?\z")]
    private static partial Regex Haiku();

    [GeneratedRegex(@"\Aclaude-(?:(?<major>\d{1,2})(?:-(?<minor>\d{1,2}))?-)?opus(?:-(?<major>\d{1,2})(?:-(?<minor>\d{1,2}))?)?(?:-(?<date>\d{8})|-latest)?\z")]
    private static partial Regex Opus();

    [GeneratedRegex(@"\Agpt-(?<major>\d{1,2})(?:\.(?<minor>\d{1,2}))?-mini\z")]
    private static partial Regex Mini();

    [GeneratedRegex(@"\Agpt-(?<major>\d{1,2})(?:\.(?<minor>\d{1,2}))?\z")]
    private static partial Regex Plain();

    /// <summary>The order of a preset; empty when the providers that are on offer nothing for it (or the key is unknown).</summary>
    public static IReadOnlyList<string> Of(string preset, IReadOnlyList<ModelView> models, bool sensitive, string? defaultModel)
    {
        var offered = Offered(models, sensitive);
        IEnumerable<string?> picks = preset switch
        {
            Save => [Plan(offered), Free(offered, defaultModel)],
            Even => [Plan(offered), Family(offered, "anthropic", strong: false), Family(offered, "openai", strong: false), Free(offered, defaultModel)],
            Best => [Family(offered, "anthropic", strong: true), Plan(offered), Family(offered, "openai", strong: true)],
            _ => [],
        };
        return [.. picks.Where(static m => m is not null).Select(static m => m!).Distinct(StringComparer.Ordinal).Take(Candidates.MaxOrder)];
    }

    /// <summary>
    /// The model a provider brings when it is switched on by itself: the plan's first, a free one of OpenRouter, the small one of a family, else the first the provider lists. Null: it offers none the app could get.
    /// </summary>
    public static string? ForProvider(string provider, IReadOnlyList<ModelView> models, bool sensitive, string? defaultModel)
    {
        var offered = Offered(models, sensitive).Where(m => m.Provider == provider).ToList();
        if (provider == "openrouter" && Free(offered, defaultModel) is { } free) return free;
        return Family(offered, provider, strong: false) ?? offered.FirstOrDefault()?.Id;
    }

    private static List<ModelView> Offered(IReadOnlyList<ModelView> models, bool sensitive) =>
        [.. models.Where(m => m.TextOnly && (!sensitive || AiRules.IsTrusted(m.Provider)))];

    private static string? Plan(List<ModelView> models) => models.FirstOrDefault(static m => Candidates.IsPlan(m.Provider))?.Id;

    private static string? Free(List<ModelView> models, string? defaultModel)
    {
        var free = models.Where(static m => m.Free && !Candidates.IsPlan(m.Provider)).ToList();
        return free.FirstOrDefault(m => m.Id == defaultModel)?.Id
            ?? free.FirstOrDefault(static m => m.Id == FreeRouter)?.Id
            ?? ModelPicker.Suggest(free).FirstOrDefault(static p => p.Suggestion == SuggestionKind.Free)?.Model.Id;
    }

    // the newest of a family by the version numbers in its name, never by the place in the list; of one version the name without a date (it follows the newest snapshot), else the latest date
    private static string? Family(List<ModelView> models, string provider, bool strong)
    {
        if (!Families.TryGetValue(provider, out var family)) return null;
        var pattern = strong ? family.Strong : family.Small;
        return models.Where(m => m.Provider == provider)
            .Select(m => (m.Id, Match: pattern.Match(m.Id[(provider.Length + 1)..])))
            .Where(static x => x.Match.Success)
            .OrderByDescending(static x => Number(x.Match, "major", 0))
            .ThenByDescending(static x => Number(x.Match, "minor", 0))
            .ThenByDescending(static x => Number(x.Match, "date", int.MaxValue))
            .ThenBy(static x => x.Id, StringComparer.Ordinal)
            .Select(static x => x.Id)
            .FirstOrDefault();
    }

    private static int Number(Match match, string group, int missing) =>
        match.Groups[group].Success ? int.Parse(match.Groups[group].Value, System.Globalization.CultureInfo.InvariantCulture) : missing;
}
