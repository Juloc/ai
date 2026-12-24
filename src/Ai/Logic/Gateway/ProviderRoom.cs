using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Ai.Integrations;

namespace Ai;

/// <summary>Tokens of this month of one model, and about what they cost in US dollars (null: no price is known).</summary>
public sealed record ModelSpend(string Model, long TokensIn, long TokensOut, decimal? Dollars);

/// <summary>
/// What is left at one provider. <paramref name="Known"/> false: the provider did not answer (or, for a plan, nothing is read). <paramref name="LeftPercent"/> null: no share can be named.
/// Codex: the windows of the plan, the raw share left of the fuller one, and <paramref name="StopAtUsed"/>: the percent used at which apps stop (the reserve of the owner). OpenRouter: what its key says. OpenAI and Anthropic by key: the tokens of this app's own calls this month and an estimated price. <paramref name="Amount"/>: what the owner typed in, dollars a month.
/// </summary>
public sealed record RoomOfProvider(string Provider, bool Known, double? LeftPercent, CodexPlanWindow[]? Windows = null, OpenRouterKey? Credit = null,
    IReadOnlyList<ModelSpend>? Models = null, decimal? EstimatedDollars = null, bool EstimateComplete = false, int? Amount = null, int? StopAtUsed = null);

/// <summary>
/// What every connected provider has left (docs/GATEWAY.md, "What is left"). Kept, so that a page visit asks nobody twice: the plan 30 seconds (<see cref="CodexReserve"/>), the OpenRouter key one minute, the price list one day.
/// A provider that does not answer is "not known" (kept for a short time too), never an error. Nobody waits for the key or the prices longer than <see cref="PriceWait"/>: the read goes on and is kept for the next one.
/// </summary>
public sealed partial class ProviderRoom(ProviderRegistry registry, ProviderStore store, AiUsageStore usage, CodexReserve reserve, OpenRouterPrices prices, TimeProvider time)
{
    /// <summary>How long one question may take (changed only by tests).</summary>
    public TimeSpan AskTimeout { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>How long a page or the list of an app may wait for the price list or the OpenRouter key (changed only by tests).</summary>
    public TimeSpan PriceWait { get; init; } = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan KeepKey = TimeSpan.FromMinutes(1), KeepPrices = TimeSpan.FromDays(1), KeepNoPrices = TimeSpan.FromMinutes(10);
    private sealed record Kept<T>(DateTimeOffset Until, T? Value) where T : class;
    private Kept<OpenRouterKey>? _key;
    private Kept<IReadOnlyDictionary<string, TokenPrice>>? _prices;
    private readonly SemaphoreSlim _keyOne = new(1, 1), _pricesOne = new(1, 1);

    /// <summary>Percent left of a plan: of the window that is fuller; null without a reading.</summary>
    public static double? PlanLeft(CodexPlanUsage? plan) => plan is { Windows.Length: > 0 } ? Math.Clamp(100 - plan.Windows.Max(w => w.UsedPercent), 0, 100) : null;

    /// <summary>Percent of the plan that apps may still use: up to the reserve of the owner, 0 once it stops them; null without a reading.</summary>
    public static double? PlanLeftForApps(CodexPlanUsage? plan, int stopAtUsed) => PlanLeft(plan) is { } left ? Math.Clamp(left - (100 - stopAtUsed), 0, 100) : null;

    /// <summary>Percent left of an amount of money: 0 when nothing is allowed.</summary>
    public static double Share(decimal left, decimal of) => of <= 0 ? 0 : (double)Math.Clamp(left / of * 100, 0, 100);

    [GeneratedRegex(@"-(\d{8}|\d{4}-\d{2}-\d{2})\z", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex Dated();

    /// <summary>
    /// The price of a model of OpenAI or Anthropic in OpenRouter's list ("vendor/model"): the same name, where dots and dashes count alike, first with its date and then without it. Variants (":free", ":thinking") never stand in.
    /// Null when the list has none: then only tokens are told.
    /// </summary>
    public static TokenPrice? PriceOf(IReadOnlyDictionary<string, TokenPrice> list, string provider, string model)
    {
        static string Plain(string s) => s.ToLowerInvariant().Replace('.', '-');
        var named = list.Where(p => p.Key.StartsWith(provider + "/", StringComparison.Ordinal) && !p.Key.Contains(':')).Select(p => (Name: Plain(p.Key[(provider.Length + 1)..]), p.Value)).ToList();
        var wanted = Plain(model);
        if (named.FirstOrDefault(n => n.Name == wanted).Value is { } exact) return exact;
        var undated = Dated().Replace(wanted, "");
        return named.FirstOrDefault(n => n.Name == undated).Value ?? named.FirstOrDefault(n => Dated().Replace(n.Name, "") == undated).Value;
    }

    /// <summary>Every connected provider (on, and with a key where it needs one). The test provider is not among them.</summary>
    public async Task<IReadOnlyList<RoomOfProvider>> ReadAsync(CancellationToken ct)
    {
        var flags = await store.ListAsync(ct);
        var ids = (await registry.ActiveAsync(ct)).Select(p => p.Id).Where(id => id != AiRules.FakeId && (id == "codex" || flags.TryGetValue(id, out var f) && f.KeySet)).ToList();
        var amounts = await store.AmountsAsync(ct);
        // more than one provider is asked at the same time: a slow one does not stand in front of the next
        return await Task.WhenAll(ids.Select(id => OfAsync(id, amounts.TryGetValue(id, out var a) ? a : null, ct)));
    }

    /// <summary>
    /// What an app is told is left at one provider, in percent, or null. A plan: up to the reserve. A provider paid by use without a typed amount: nothing is asked for it (only the key of OpenRouter, which has its own limit).
    /// The prices and the key are waited for at most <see cref="PriceWait"/>; the read goes on and is kept.
    /// </summary>
    public async Task<double?> LeftForAppAsync(string provider, CancellationToken ct)
    {
        if (provider == AiRules.FakeId) return null;
        if (provider == "codex")
        {
            var state = await reserve.StateAsync(ct);
            return PlanLeftForApps(state.Plan, state.Percent);
        }
        var amounts = await store.AmountsAsync(ct);
        int? amount = amounts.TryGetValue(provider, out var a) ? a : null;
        if (provider != "openrouter" && amount is null) return null;
        return (await OfAsync(provider, amount, ct)).LeftPercent;
    }

    /// <summary>The answer of a read, waited for at most <see cref="PriceWait"/>: then "not known" for now, and the read goes on and is kept.</summary>
    private async Task<T?> SoonAsync<T>(Task<T?> read, CancellationToken ct) where T : class
    {
        try { return await read.WaitAsync(PriceWait, ct); }
        catch (TimeoutException) { return null; }
    }

    private async Task<RoomOfProvider> OfAsync(string id, int? amount, CancellationToken ct)
    {
        if (id == "codex")
        {
            var state = await reserve.StateAsync(ct);
            return new RoomOfProvider(id, state.Plan is { Windows.Length: > 0 }, PlanLeft(state.Plan), Windows: state.Plan?.Windows, StopAtUsed: state.Percent);
        }
        if (id == "openrouter")
        {
            var key = await SoonAsync(KeyAsync(CancellationToken.None), ct);
            double? left = null;
            if (key is { Limit: { } limit, Remaining: { } rest }) left = Share(rest, limit);
            else if (key?.UsageMonth is { } used && amount is { } typed) left = Share(typed - used, typed);
            return new RoomOfProvider(id, key is not null, left, Credit: key, Amount: amount);
        }
        var rows = await usage.MonthByModelAsync(id, ct);
        var list = rows.Count > 0 ? await SoonAsync(PricesAsync(CancellationToken.None), ct) : null;
        var models = rows.Select(r => new ModelSpend(r.Model, r.TokensIn, r.TokensOut,
            list is not null && PriceOf(list, id, r.Model) is { } p ? (r.TokensIn * p.Input + r.TokensOut * p.Output) / 1_000_000m : null)).ToList();
        var complete = models.All(m => m.Dollars is not null);
        var dollars = models.Any(m => m.Dollars is not null) || models.Count == 0 ? models.Sum(m => m.Dollars ?? 0) : (decimal?)null;
        // a share only when every model has a price: a part of the spending would show too much as left
        return new RoomOfProvider(id, true, amount is { } most && complete ? Share(most - dollars!.Value, most) : null, Models: models, EstimatedDollars: dollars, EstimateComplete: complete, Amount: amount);
    }

    private Task<OpenRouterKey?> KeyAsync(CancellationToken ct) => AskAsync(_keyOne, () => _key, k => _key = k,
        async token => registry.Get("openrouter") is OpenRouterProvider router ? await router.ReadKeyAsync(token) : null, KeepKey, KeepKey, ct);

    private Task<IReadOnlyDictionary<string, TokenPrice>?> PricesAsync(CancellationToken ct) => AskAsync(_pricesOne, () => _prices, p => _prices = p,
        async token => await prices.ReadAsync(token), KeepPrices, KeepNoPrices, ct);

    /// <summary>One question at a time and the answer (or "no answer") kept; its own deadline, so a provider that hangs cannot hold a page. A caller that leaves keeps nothing.</summary>
    private async Task<T?> AskAsync<T>(SemaphoreSlim one, Func<Kept<T>?> read, Action<Kept<T>> keep, Func<CancellationToken, Task<T?>> ask, TimeSpan keepGood, TimeSpan keepNone, CancellationToken ct) where T : class
    {
        await one.WaitAsync(ct);
        try
        {
            if (read() is { } kept && time.GetUtcNow() < kept.Until) return kept.Value;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(AskTimeout);
            T? value = null;
            try { value = await ask(limit.Token); }
            catch (Exception e) when (!ct.IsCancellationRequested && e is AiProviderException or HttpRequestException or IOException or TimeoutException or OperationCanceledException or KeyNotFoundException or InvalidOperationException or System.Security.Cryptography.CryptographicException) { }
            keep(new Kept<T>(time.GetUtcNow() + (value is null ? keepNone : keepGood), value));
            return value;
        }
        finally { one.Release(); }
    }
}
