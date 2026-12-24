using Base.Ui;

namespace Ai.Apps;

/// <summary>The card "model per task" of an app: one choice for each task it reports.</summary>
internal static class ModelsForm
{
    public static string Field(AppPurpose p) => "p_" + p.Key;

    public static IComponent Card(FormState state, AppRow row, AppModelsOffer offer, bool canWrite)
    {
        var intro = new Muted("apps.models_sub");
        if (!canWrite)
            return new Card("apps.models", new El(Tag.Div, intro, new El(Tag.Div, [.. row.Purposes!.Select(p => (IComponent)new Muted(new ReadLine(p)))]).Class("stack")).Class("stack"));

        var parts = new List<IComponent> { new HiddenField("do", "models") };
        foreach (var p in row.Purposes!)
        {
            var models = (p.Kind switch { PurposeRules.Speech => offer.Speech, PurposeRules.Image => offer.Image, _ => offer.Text }).ToList();
            // a choice that is no longer on offer (its provider is off or not reachable) stays in the list, so saving never drops it silently
            if (p.Model is not null && !models.Contains(p.Model)) models.Insert(0, p.Model);
            parts.Add(new TaskSelect(state, p, [new("", "apps.model_default"), .. models.Select(m => new Choice(m, "", Text: m))]));
        }
        parts.Add(new ProblemNotice(state.Value("do") == "models" ? state.Problem : null));
        parts.Add(new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("cluster").Class("end"));
        return new Card("apps.models", new El(Tag.Div, intro, new Form("/apps/" + row.App.Id, [.. parts]) { Id = "models" }).Class("stack"));
    }

    /// <summary>The choice of one task: the label is its name (data of another app) in the reader's language, known only when the page is written.</summary>
    private sealed class TaskSelect(FormState state, AppPurpose p, Choice[] choices) : IComponent
    {
        public void Write(ref Html h) =>
            new FormSelect(Field(p), "", state, choices, p.Model ?? "") { PlainLabel = h.Texts.Language == "de" ? p.NameDe : p.NameEn }.Hint("apps.kind_" + p.Kind).Write(ref h);
    }

    /// <summary>For who may only read: the task's name (data of another app, written escaped) and its model.</summary>
    private sealed class ReadLine(AppPurpose p) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Text(h.Texts.Language == "de" ? p.NameDe : p.NameEn); h.Text(": ");
            if (p.Model is null) h.T("apps.model_default"); else h.Text(p.Model);
        }
    }
}
