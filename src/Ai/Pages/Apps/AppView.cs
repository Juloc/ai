using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Apps;

/// <summary>
/// What the app's page and its two sheets know: the app, its tasks, the models on offer and what is left at their providers, and the few words they share. The rules themselves are pure
/// (<see cref="Candidates"/>, <see cref="Rest"/>); here they meet.
/// </summary>
internal sealed class AppView(AppRow row, AppModelsOffer offer, DateTimeOffset now)
{
    public AiApp App => row.App;
    public IReadOnlyList<AppPurpose> Tasks => row.Purposes ?? [];
    public AppModelsOffer Offer => offer;
    public DateTimeOffset Now => now;

    public ModelView? Find(string model) => offer.All.FirstOrDefault(m => m.Id == model);

    private OfferedModel? Other(string model) => offer.Speech.Concat(offer.Image).FirstOrDefault(m => m.Id == model);

    /// <summary>The name of a model, or its id without the provider when no provider on lists it now.</summary>
    public string Name(string model) => Find(model)?.Name ?? Other(model)?.Name ?? model[(model.IndexOf('/') + 1)..];

    private bool Free(string model) => Find(model)?.Free ?? Other(model)?.Free ?? false;

    /// <summary>A call of this model costs money: not a plan, not the test provider, not free.</summary>
    public bool Costs(string model) => OrderEdit.Provider(model) is var provider && !Candidates.IsPlan(provider) && provider != AiRules.FakeId && !Free(model);

    public RoomOfProvider? RoomOf(string provider) => offer.Providers.FirstOrDefault(p => p.Id == provider)?.Room;

    public Rest RestOf(string model) => Rest.Of(RoomOf(OrderEdit.Provider(model)), Free(model), now);

    /// <summary>Why a call would pass this model over now: at its limit, or not listed by a provider that is on.</summary>
    private Passed? PassedBy(string model) => Find(model) is null ? new Passed(false) : RestOf(model) is { Full: true } rest ? new Passed(true, rest.New) : null;

    /// <summary>The choice of a task as it counts: a text choice outside the order does not (the call skips it).</summary>
    public string? Choice(AppPurpose? task) =>
        task?.Model is { } model && (task.Kind != PurposeRules.Text || Candidates.Released(App.ModelOrder, model)) ? model : null;

    /// <summary>Who does a task for text now, with an order: the candidates of a call, passed over as the call would.</summary>
    public Doing Text(AppPurpose? task)
    {
        var order = App.ModelOrder ?? [];
        var left = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var p in offer.Providers)
            if (Candidates.IsPlan(p.Id) && p.Room is { Windows.Length: > 0 }) left[p.Id] = Rest.Of(p.Room, false, now).Value;
        return Candidates.Who(Candidates.List(Choice(task), null, null, order, App.OrderMode, left, Free, isOrdered: true), PassedBy);
    }

    /// <summary>The short name of a provider, as the page says it.</summary>
    public static string Provider(ref Html h, string id) => h.Texts.TryGet("apps.provider." + id, out _) ? h.Plain("apps.provider." + id) : ModelChoices.Provider(ref h, id);

    private static string Fill(ref Html h, string key, params ReadOnlySpan<(string Name, string Value)> values)
    {
        var text = h.Plain(key);
        foreach (var (name, value) in values) text = text.Replace("{" + name + "}", value, StringComparison.Ordinal);
        return text;
    }

    private static string Number(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A moment within the next days as weekday and clock ("Sa., 23:00"), a later one with its date.</summary>
    public string When(ref Html h, DateTimeOffset at)
    {
        if (at - now > TimeSpan.FromDays(6)) return h.StampText(at);
        Span<char> clock = stackalloc char[Format.BufferSize];
        var local = TimeZoneInfo.ConvertTime(at, h.Context.Zone);
        var day = h.Plain("fmt.weekday." + Number(((int)local.DayOfWeek + 6) % 7 + 1));
        return day + ", " + new string(clock[..Format.Clock(clock, at, h.Context.Zone)]);
    }

    /// <summary>What is left, in words ("noch 48 % diese Woche", "gratis"); empty when it is not known.</summary>
    public static string Words(ref Html h, Rest rest) => rest.Kind switch
    {
        RestKind.Week => Fill(ref h, "apps.rest_week", ("n", Number(rest.Value))),
        RestKind.Hours => Fill(ref h, "apps.rest_hours", ("n", Number(rest.Value)), ("h", Number(rest.Hours))),
        RestKind.Dollars => Fill(ref h, "apps.rest_dollars", ("n", Number(rest.Value))),
        RestKind.Free => h.Plain("apps.rest_free"),
        _ => "",
    };

    /// <summary>What is left with the time a plan is new.</summary>
    public string WordsAndNew(ref Html h, Rest rest)
    {
        var words = Words(ref h, rest);
        return rest.New is { } at && words.Length > 0 ? words + ", " + Fill(ref h, "apps.new_at", ("when", When(ref h, at))) : words;
    }

    /// <summary>Why the first candidate is passed over: full (and when it is new) or not reachable.</summary>
    public string Why(ref Html h, string model, Passed why)
    {
        var provider = Provider(ref h, OrderEdit.Provider(model));
        return !why.Full ? Fill(ref h, "apps.away", ("provider", provider))
            : why.Until is { } until ? Fill(ref h, "apps.full_until", ("provider", provider), ("when", When(ref h, until)))
            : Fill(ref h, "apps.full", ("provider", provider));
    }

    /// <summary>The ring of what is left, or nothing when no share is known.</summary>
    public static IComponent? Ring(ref Html h, Rest rest)
    {
        if (rest.Percent is not { } percent) return null;
        var inside = Fill(ref h, rest.Kind == RestKind.Dollars ? "apps.ring_dollars" : "apps.ring_percent", ("n", Number(rest.Value)));
        return new Ring(percent, 100) { Text = inside, Label = Words(ref h, rest), State = percent <= 0 ? "danger" : percent < 20 ? "warn" : "" };
    }

    /// <summary>The name of a task in the reader's language (data of another app, written escaped).</summary>
    public static string TaskName(ref Html h, AppPurpose task) => h.Texts.Language == "de" ? task.NameDe : task.NameEn;
}

/// <summary>Saving an order from a page: the plain service first; only what it says needs the proof goes to the confirmed one, and the press on the page is that confirmation.</summary>
internal static class OrderPost
{
    public static async ValueTask<Result<None>> Save(PageContext c, SetAppOrder set, WidenAppOrder widen, AppOrder order)
    {
        var done = await c.Run(set, order);
        return !done.Ok && done.Error!.Code == "order_needs_proof" ? await c.Run(widen, order) : done;
    }

    /// <summary>What a form of the page says it saw, in one field: "mode|model|model", "mode|-" without an order.</summary>
    public static string Seen(AiApp app) => app.OrderMode + "|" + (app.ModelOrder is null ? "-" : string.Join('|', app.ModelOrder));

    /// <summary>The change with what its sender saw, so that it is refused when this is no longer so. A post without the field compares nothing.</summary>
    public static AppOrder AsSeen(AppOrder order, string seen)
    {
        var parts = seen.Split('|');
        return parts.Length < 2 ? order : order with { WasMode = parts[0], Was = parts[1] == "-" ? null : [.. parts.Skip(1).Where(p => p.Length > 0)] };
    }

    /// <summary>A form of one button that saves at once: it stays in place with script and is a plain post without.</summary>
    public static Form Press(string action, Button button, params (string Name, string Value)[] fields) =>
        new(action, [.. fields.Select(f => (IComponent)new HiddenField(f.Name, f.Value)), button]) { Layout = "", Confirms = AppPage.AppStepUp, SwapParts = Parts };

    /// <summary>The part of the app's page a press there puts in place.</summary>
    public static readonly string[] Parts = ["app"];
}
