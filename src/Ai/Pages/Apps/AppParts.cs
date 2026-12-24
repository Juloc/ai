using Base.Ui;

namespace Ai.Apps;

/// <summary>"Was ist dir wichtig?": the three presets and "choose yourself". A press saves at once; who may only read sees which one is chosen.</summary>
internal static class PresetsPart
{
    private static (string Icon, string Tone) Look(string preset) => preset switch
    {
        OrderPresets.Save => ("piggy", "cat-3 cat-soft"),
        OrderPresets.Even => (Ic.Sliders, "cat-6 cat-soft"),
        _ => (Ic.Star, "cat-1 cat-soft"),
    };

    public static IComponent[] Of(AppView view, bool canWrite)
    {
        var app = view.App;
        var here = "/apps/" + app.Id;
        var rows = new List<IComponent>();
        foreach (var key in OrderPresets.Keys)
        {
            var (icon, tone) = Look(key);
            var empty = OrderPresets.Of(key, view.Offer.All, app.Sensitive, view.Offer.Default).Count == 0;
            var end = new List<IComponent>();
            if (app.OrderPreset == key) end.Add(Badge.Ok("apps.chosen"));
            else if (canWrite && !empty) end.Add(OrderPost.Press(here, new Button("apps.pick", ButtonKind.Outline), ("do", "preset"), ("preset", key)));
            rows.Add(new ListRow(new Lead(icon, tone), new T("apps.preset_" + key), new T(empty ? "apps.preset_empty" : "apps.preset_" + key + "_sub"), [.. end]));
        }
        var own = app.ModelOrder is not null && app.OrderPreset is null;
        var ownEnd = new List<IComponent>();
        if (own) ownEnd.Add(Badge.Ok("apps.chosen"));
        if (canWrite) ownEnd.Add(new LinkButton(here + "?open=1#released", "apps.open", ButtonKind.Quiet));
        // chosen, the badge and the way to the fold stand above each other at the right: side by side they leave a phone no room
        rows.Add(new ListRow(new Lead(Ic.Edit), new T("apps.preset_own"), new T(own ? "apps.preset_own_on" : "apps.preset_own_sub"),
            ownEnd.Count > 1 ? [new El(Tag.Div, [.. ownEnd]).Class("stack").Class("s").Class("center")] : [.. ownEnd]));

        return [app.ModelOrder is null ? new Card("apps.preset_title", new RowList(rows), new Muted("apps.no_order")) : new Card("apps.preset_title", new RowList(rows))];
    }
}

/// <summary>"Wer macht was": one card for each task the app reports, or one for all its texts.</summary>
internal static class TasksPart
{
    // the heading is the title of the first card, so it looks like every card title of the page
    public static IComponent[] Of(AppView view, bool canWrite) =>
        view.Tasks.Count == 0 ? [new TaskCard(view, null, canWrite, "apps.who")]
        : [.. view.Tasks.OrderBy(t => t.Kind switch { PurposeRules.Text => 0, PurposeRules.Speech => 1, _ => 2 }).Select((t, i) => (IComponent)new TaskCard(view, t, canWrite, i == 0 ? "apps.who" : null))];

    /// <summary>One task: who does it now and what is left there, how it was chosen, and the way to change it.</summary>
    private sealed class TaskCard(AppView view, AppPurpose? task, bool canWrite, string? title) : IComponent
    {
        public void Write(ref Html h)
        {
            var text = task is null || task.Kind == PurposeRules.Text;
            var choice = view.Choice(task);
            var order = text ? view.App.ModelOrder : null;
            var doing = order is null ? new Doing(choice) : view.Text(task);
            var model = doing.Model;

            var say = new List<IComponent>();
            if (task is null) say.Add(new El(Tag.H3, new T("apps.all_texts")));
            else say.Add(new El(Tag.H3, new Base.Ui.Text(AppView.TaskName(ref h, task))));
            var rest = model is not null && text ? view.RestOf(model) : Rest.Unknown;
            if (model is not null) say.Add(new NowLine(view.Name(model), AppView.Words(ref h, rest)));
            else say.Add(new El(Tag.P, new T(order is null ? "apps.now_own" : "apps.nobody")));
            if (doing is { Skipped: { } skipped, Why: { } why }) say.Add(new Muted(new Base.Ui.Text(view.Why(ref h, skipped, why))));
            // a fixed choice outside the order's reach (a voice or a painter whose provider is away)
            else if (order is null && model is not null && view.Offer.All.All(m => m.Id != model) && view.Offer.Speech.Concat(view.Offer.Image).All(m => m.Id != model))
                say.Add(new Muted(new Base.Ui.Text(view.Why(ref h, model, new Passed(false)))));

            var top = new List<IComponent> { new El(Tag.Div, [.. say]).Class("stack").Class("s").Class("grow") };
            if (AppView.Ring(ref h, rest) is { } ring) top.Add(ring);
            var how = new List<IComponent> { new How(choice is not null) };
            if (model is not null && view.Costs(model)) how.Add(Badge.Gone("apps.costs"));
            var foot = new List<IComponent> { new El(Tag.Div, [.. how]).Class("cluster") };
            var here = "/apps/" + view.App.Id;
            if (canWrite)
                foot.Add(task is null
                    ? new LinkButton(here + "?open=1#released", "apps.change", ButtonKind.Outline)
                    : new LinkButton(here + "/task/" + task.Key, "apps.change", ButtonKind.Outline) { Dialog = true });
            // a card has no gap of its own: the stack keeps the button a normal step under the text and the ring
            new Card(title, new El(Tag.Div, new El(Tag.Div, [.. top]).Class("line").Class("between"), new El(Tag.Div, [.. foot]).Class("cluster").Class("between")).Class("stack")).Write(ref h);
        }
    }

    /// <summary>"Das macht jetzt <b>Model</b>, noch 48 % diese Woche."</summary>
    private sealed class NowLine(string model, string rest) : IComponent
    {
        public void Write(ref Html h)
        {
            var text = h.Plain("apps.now").Replace("{rest}", rest.Length == 0 ? "" : ", " + rest, StringComparison.Ordinal);
            var at = text.IndexOf("{model}", StringComparison.Ordinal);
            h.Open(Tag.P);
            h.Text(text[..at]);
            h.Open(Tag.B); h.Text(model); h.Close(Tag.B);
            h.Text(text[(at + "{model}".Length)..]);
            h.Close(Tag.P);
        }
    }

    /// <summary>How the model was chosen: the sign and the word in one line.</summary>
    private sealed class How(bool isFixed) : IComponent
    {
        public void Write(ref Html h) => new El(Tag.Span, new Sign(isFixed ? Ic.Lock : Ic.Spark), new T(isFixed ? "apps.fixed" : "apps.auto")).Class("line").Write(ref h);
    }

    private sealed class Sign(string icon) : IComponent
    {
        public void Write(ref Html h) => Icon.WriteSmall(ref h, icon);
    }
}

/// <summary>The fold "Freigegeben": one switch per connected provider, the order of the providers and how the order is read. Every press saves at once.</summary>
internal sealed class ReleasedPart(AppView view, IComponent problem, bool canWrite, bool open) : IComponent
{
    public void Write(ref Html h)
    {
        var app = view.App;
        var order = app.ModelOrder ?? [];
        var inOrder = OrderEdit.Providers(order);
        var ids = inOrder.Concat(view.Offer.Providers.Select(p => p.Id)).Distinct(StringComparer.Ordinal).ToList();

        var body = new List<IComponent> { problem };
        if (ids.Count == 0)
        {
            body.Add(new Muted("apps.no_provider"));
            body.Add(new El(Tag.Div, new LinkButton("/providers", "apps.connect", ButtonKind.Outline)).Class("cluster"));
        }
        else
        {
            var rows = new List<IComponent>();
            foreach (var id in ids) rows.Add(Row(ref h, id, order, inOrder));
            body.Add(new RowList(rows));
        }
        if (order.Length > 0)
        {
            var here = "/apps/" + app.Id;
            if (canWrite)
                body.Add(new Form(here, new HiddenField("do", "mode"), new HiddenField("seen", OrderPost.Seen(app)),
                    new FormSegmented("mode", "apps.mode", FormState.Empty, [new(Candidates.ByOrder, "apps.mode_order"), new(Candidates.ByRoom, "apps.mode_room")], app.OrderMode))
                    { Id = "mode", Confirms = AppPage.AppStepUp, Autosave = true, SwapParts = OrderPost.Parts });
            body.Add(new Muted(app.OrderMode == Candidates.ByRoom ? "apps.mode_room_hint" : "apps.mode_order_hint"));
        }
        body.Add(new Muted("apps.texts_only"));

        var names = new List<string>();
        foreach (var id in inOrder) names.Add(AppView.Provider(ref h, id));
        var title = app.ModelOrder is null ? h.Plain("apps.released_open")
            : names.Count == 0 ? h.Plain("apps.released_nothing")
            : h.Plain("apps.released").Replace("{names}", string.Join(", ", names), StringComparison.Ordinal);
        new FoldCard("apps.released", new El(Tag.Div, [.. body]).Class("stack")) { TitleText = title, Open = open, Id = "released" }.Write(ref h);
    }

    private IComponent Row(ref Html h, string id, string[] order, IReadOnlyList<string> inOrder)
    {
        var models = order.Where(m => OrderEdit.Provider(m) == id).ToList();
        var on = models.Count > 0;
        var name = AppView.Provider(ref h, id);
        var costs = on ? models.Any(view.Costs) : id is "openai" or "anthropic";

        var says = new List<string>();
        if (on) says.Add(string.Join(", ", models.Select(m => view.Name(m).Replace("Claude ", "", StringComparison.Ordinal))));
        if (view.Offer.Providers.All(p => p.Id != id)) says.Add(h.Plain("apps.not_connected"));
        else if (view.WordsAndNew(ref h, Rest.Of(view.RoomOf(id), on && !models.Any(view.Costs), view.Now)) is { Length: > 0 } rest) says.Add(rest);

        var here = "/apps/" + view.App.Id;
        List<IComponent> extra = [];
        if (on && canWrite)
        {
            var keys = new List<IComponent>();
            var at = inOrder.ToList().IndexOf(id);
            var seen = OrderPost.Seen(view.App);
            if (at > 0) keys.Add(OrderPost.Press(here, Move("apps.up", Ic.ArrowUp), ("do", "move"), ("provider", id), ("dir", "up"), ("seen", seen)));
            if (at < inOrder.Count - 1) keys.Add(OrderPost.Press(here, Move("apps.down", Ic.ArrowDown), ("do", "move"), ("provider", id), ("dir", "down"), ("seen", seen)));
            keys.Add(new LinkButton(here + "/models/" + id, "apps.models_change", ButtonKind.Quiet) { Dialog = true });
            // the empty line keeps the keys a small step under the row's words: a row has no gap of its own there
            extra.Add(new El(Tag.Div, new El(Tag.Span), new El(Tag.Div, [.. keys]).Class("cluster")).Class("stack").Class("s"));
        }
        IComponent end = canWrite
            // the switch shows what is stored, also after a refused press: every press saves at once, so there is nothing typed to keep
            ? new Form(here, new HiddenField("do", "provider"), new HiddenField("provider", id), new HiddenField("seen", OrderPost.Seen(view.App)),
                new FormSwitch("on", "apps.release", FormState.Empty, on) { HideLabel = true, Words = [("name", name)] })
                { Id = "sw-" + id, Layout = "", Confirms = AppPage.AppStepUp, Autosave = true, SwapParts = OrderPost.Parts }
            : on ? Badge.Ok("apps.on") : Badge.Neutral("apps.off");
        return new ListRow(null, new Title(name, costs), says.Count == 0 ? null : new Base.Ui.Text(string.Join(" · ", says)), end) { Extra = extra.Count == 0 ? null : extra };
    }

    // the row names the provider; base does not fill words into the name of a button that shows only its icon
    private static Button Move(string key, string icon) => new(key, ButtonKind.Outline) { IconName = icon, IconOnly = true };

    private sealed class Title(string name, bool costs) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Text(name);
            if (!costs) return;
            h.Text(" ");
            Badge.Gone("apps.costs").Write(ref h);
        }
    }
}
