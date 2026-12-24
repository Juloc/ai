namespace Ai;

/// <summary>Changes of an app's order by hand, as the app's page makes them: the models of one provider move and leave as one block. Pure.</summary>
public static class OrderEdit
{
    public static string Provider(string model) => model.IndexOf('/') is > 0 and var slash ? model[..slash] : model;

    /// <summary>The providers of the order, each once, in the order their first model stands.</summary>
    public static IReadOnlyList<string> Providers(IReadOnlyList<string> order) => [.. order.Select(Provider).Distinct(StringComparer.Ordinal)];

    public static string[] Without(IReadOnlyList<string> order, string provider) => [.. order.Where(m => Provider(m) != provider)];

    /// <summary>The block of one provider one place up or down; at the end it stays as it is.</summary>
    public static string[] Move(IReadOnlyList<string> order, string provider, bool up)
    {
        var blocks = Providers(order).ToList();
        var from = blocks.IndexOf(provider);
        var to = up ? from - 1 : from + 1;
        if (from < 0 || to < 0 || to >= blocks.Count) return [.. order];
        (blocks[from], blocks[to]) = (blocks[to], blocks[from]);
        return [.. blocks.SelectMany(block => order.Where(m => Provider(m) == block))];
    }
}
