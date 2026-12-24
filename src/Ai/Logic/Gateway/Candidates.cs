namespace Ai;

/// <summary>
/// The models a call of an app tries, one after the other (docs/GATEWAY.md, "How a call finds its model"). Pure: what is allowed, on or at its limit is checked per candidate by the call itself.
/// Without an order the app behaves as before: the model the call names (the choice for the task before it, else the default), then the fallback model.
/// </summary>
public static class Candidates
{
    public const string ByOrder = "order", ByRoom = "room";
    public const int MaxOrder = 5;

    public static bool ValidMode(string? mode) => mode is ByOrder or ByRoom;

    /// <summary>A provider used within a plan (its limit, not a bill): the only ones "most room" sorts by what is left.</summary>
    public static bool IsPlan(string provider) => provider == "codex";

    /// <summary>With an order set, the order is what is released for text: a model outside it is not on offer, not settable and not used. Without an order (null) this says nothing.</summary>
    public static bool Released(IReadOnlyList<string>? order, string model) => order is null || order.Contains(model, StringComparer.Ordinal);

    private static string Provider(string model) => model.IndexOf('/') is > 0 and var slash ? model[..slash] : model;

    /// <param name="chosen">The model chosen for the task, or null (automatic).</param>
    /// <param name="named">Without an order: the model the call names (or the choice, or the default). With an order it does not count.</param>
    /// <param name="fallback">The app's fallback model: only without an order.</param>
    /// <param name="left">Percent left of a plan provider (its fuller window); no entry: nothing is known.</param>
    /// <param name="free">Whether a model costs nothing (asked only for models of a provider that is no plan).</param>
    public static IReadOnlyList<string> List(string? chosen, string? named, string? fallback, IReadOnlyList<string> order, string mode,
        IReadOnlyDictionary<string, double>? left = null, Func<string, bool>? free = null, bool? isOrdered = null)
    {
        var ordered = isOrdered ?? order.Count > 0;
        IEnumerable<string?> list;
        if (!ordered) list = [chosen ?? named, fallback];
        else
        {
            IEnumerable<string> sorted = order;
            if (mode == ByRoom)
                // a stable sort: within a group the owner's order stays
                sorted = order.OrderBy(m => IsPlan(Provider(m)) ? (left?.ContainsKey(Provider(m)) == true ? 0 : 1) : free?.Invoke(m) == true ? 2 : 3)
                    .ThenByDescending(m => IsPlan(Provider(m)) && left is not null && left.TryGetValue(Provider(m), out var share) ? share : 0);
            list = new[] { chosen }.Concat(sorted);
        }
        return [.. list.Where(static m => !string.IsNullOrWhiteSpace(m)).Select(static m => m!).Distinct(StringComparer.Ordinal)];
    }
}
