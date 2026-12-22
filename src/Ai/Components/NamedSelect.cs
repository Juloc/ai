using Base.Ui;

namespace Ai;

// Stopgap (base, CODE-07): base's FormSelect takes its label only as a text key; a task's name is data from another app. To be handed to base (a PlainLabel on FormSelect, as FormCheck has it), then this class goes.
/// <summary>A choice like <c>FormSelect</c> whose label is plain text in the reader's language (written escaped, never markup: SEC-05).</summary>
public sealed class NamedSelect(string name, string labelDe, string labelEn, FormState state, Choice[] choices, string start, string hintKey) : IComponent
{
    public void Write(ref Html h)
    {
        var id = "f-" + name;
        var error = state.Error(name);
        var chosen = state.Value(name, start);
        h.Open(Tag.Div); h.Class("field"u8); if (error is not null) h.Class("invalid"u8);
        h.Open(Tag.Label); h.Set(Attr.For, id); h.Text(h.Texts.Language == "de" ? labelDe : labelEn); h.Close(Tag.Label);
        h.Open(Tag.Select); h.Class("select"u8); h.Set(Attr.Id, id); h.Set(Attr.NameOf, name);
        if (error is not null) h.Set(Attr.AriaInvalid, "true");
        h.Set(Attr.AriaDescribedBy, error is null ? id + "-hint" : id + "-hint " + id + "-error");
        foreach (var c in choices)
        {
            h.Open(Tag.Option); h.Set(Attr.Value, c.Value); if (c.Value == chosen) h.Flag(Attr.Selected);
            if (c.Text is not null) h.Text(c.Text); else h.T(c.TextKey);
            h.Close(Tag.Option);
        }
        h.Close(Tag.Select);
        h.Open(Tag.P); h.Class("field-hint"u8); h.Set(Attr.Id, id + "-hint"); h.T(hintKey); h.Close(Tag.P);
        if (error is not null)
        {
            h.Open(Tag.P); h.Class("field-error"u8); h.Set(Attr.Id, id + "-error"); Icon.Write(ref h, Ic.Alert);
            h.Open(Tag.Span); h.T("form.error.invalid"); h.Close(Tag.Span);
            h.Close(Tag.P);
        }
        h.Close(Tag.Div);
    }
}
