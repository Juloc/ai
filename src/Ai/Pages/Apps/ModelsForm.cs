using Base.Ui;

namespace Ai.Apps;

/// <summary>The card "model per task" of an app: one choice for each task it reports.</summary>
internal static class ModelsForm
{
    public static string Field(AppPurpose p) => "p_" + p.Key;

    public static IComponent Card(FormState state, AppRow row, AppModelsOffer offer, bool canWrite)
    {
        var intro = new El(Tag.P, new T("apps.models_sub")).Class("muted");
        if (!canWrite)
            return new Card("apps.models", new El(Tag.Div, intro, new El(Tag.Div, [.. row.Purposes!.Select(p => (IComponent)new ReadLine(p))]).Class("stack")).Class("stack").Class("l"));

        var parts = new List<IComponent> { new HiddenField("do", "models") };
        foreach (var p in row.Purposes!)
        {
            var models = (p.Kind switch { PurposeRules.Speech => offer.Speech, PurposeRules.Image => offer.Image, _ => offer.Text }).ToList();
            // a choice that is no longer on offer (its provider is off or not reachable) stays in the list, so saving never drops it silently
            if (p.Model is not null && !models.Contains(p.Model)) models.Insert(0, p.Model);
            parts.Add(new NamedSelect(Field(p), p.NameDe, p.NameEn, state, [new("", "apps.model_default"), .. models.Select(m => new Choice(m, "", Text: m))], p.Model ?? "", "apps.kind_" + p.Kind));
        }
        parts.Add(new ProblemNotice(state.Value("do") == "models" ? state.Problem : null));
        parts.Add(new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions"));
        return new Card("apps.models", new El(Tag.Div, intro, new Form("/apps/" + row.App.Id, [.. parts]) { Id = "models" }).Class("stack").Class("l"));
    }

    /// <summary>For who may only read: the task's name (data of another app, written escaped) and its model.</summary>
    private sealed class ReadLine(AppPurpose p) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.P); h.Class("muted"u8);
            h.Text(h.Texts.Language == "de" ? p.NameDe : p.NameEn); h.Text(": ");
            if (p.Model is null) h.T("apps.model_default"); else h.Text(p.Model);
            h.Close(Tag.P);
        }
    }
}
