using Base.Ui;

namespace Ai;

// Stopgap parts (CLAUDE.md 3, CODE-07): the base writes these markups only inside its own pages (Lead, ListRow, RowList are internal to Base.Web) or in its catalogue as a tree of El.
// They use only classes of the Kit (base/src/Base.Ui/Kit/kit.css) and no style of their own. Each is listed in docs/MISSING-PARTS.md; when the base makes it public, switch to it and remove it here.

/// <summary>The round mark at the start of a row (<c>dot</c>); the variant is the Kit's tint (<c>f</c>, <c>c</c>).</summary>
internal sealed class Lead(string icon, string? variant = null) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Span); h.Class("dot"u8); if (variant is not null) h.Class(variant); Icon.Write(ref h, icon); h.Close(Tag.Span);
    }
}

/// <summary>A list in a card without padding of its own: its rows are the Kit's rows (<c>ul.list</c>).</summary>
internal sealed class RowList(params IComponent[] rows) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Ul); h.Class("list"u8);
        foreach (var r in rows) r.Write(ref h);
        h.Close(Tag.Ul);
    }
}

/// <summary>
/// One row: a lead, a name, a second line (any parts) and what stands at the end (a tag, a number). With <paramref name="href"/> the whole row is a link, so it works without script.
/// </summary>
internal sealed class ListRow(IComponent? lead, IComponent title, IComponent? sub, string? href, params IComponent[] end) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Li);
        h.Open(href is null ? Tag.Div : Tag.A); h.Class("row"u8); h.Class("wrap"u8);
        if (href is not null) h.Set(Attr.Href, href);
        lead?.Write(ref h);
        h.Open(Tag.Div); h.Class("g"u8);
        h.Open(Tag.Span); h.Class("rn"u8); title.Write(ref h); h.Close(Tag.Span);
        if (sub is not null) sub.Write(ref h);
        h.Close(Tag.Div);
        foreach (var e in end) e.Write(ref h);
        h.Close(href is null ? Tag.Div : Tag.A);
        h.Close(Tag.Li);
    }
}

/// <summary>The second line of a row (<c>rm</c>), with text of the data.</summary>
internal sealed class Sub(IComponent text) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Span); h.Class("rm"u8); text.Write(ref h); h.Close(Tag.Span);
    }
}

/// <summary>The entry that makes a new row: a normal row of a list with an arrow, not a coloured link (<c>addrow</c>).</summary>
internal sealed class AddRow(string href, string textKey) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Li);
        h.Open(Tag.A); h.Class("addrow"u8); h.Set(Attr.Href, href);
        h.Open(Tag.Span); h.Class("dot"u8); Icon.Write(ref h, Ic.Plus); h.Close(Tag.Span);
        h.T(textKey);
        h.Close(Tag.A);
        h.Close(Tag.Li);
    }
}

/// <summary>The entry that deletes: a card of its own in soft red with a second line and an arrow (<c>delrow</c>). It leads to the question page.</summary>
internal sealed class DelRow(string href, string titleKey, string subKey) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.A); h.Class("card"u8); h.Class("delrow"u8); h.Set(Attr.Href, href);
        h.Open(Tag.Span); h.Class("dot"u8); Icon.Write(ref h, Ic.Trash); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("g"u8);
        h.Open(Tag.Span); h.Class("rn"u8); h.T(titleKey); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("rm"u8); h.T(subKey); h.Close(Tag.Span);
        h.Close(Tag.Span);
        Icon.Write(ref h, Ic.Right, "chev");
        h.Close(Tag.A);
    }
}

/// <summary>A card of the Kit with a title (<c>ct</c>) and no padding of its own, a list inside (the rows carry it). The Kit's <c>Card</c> has the padding; this is the same card with a list.</summary>
internal sealed class ListCard(string? titleKey, params IComponent[] body) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("flush"u8);
        if (titleKey is not null) { h.Open(Tag.H2); h.Class("ct"u8); h.T(titleKey); h.Close(Tag.H2); }
        foreach (var b in body) b.Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>The card with a state tag and a line, the number trio and a meter (<c>card hero2</c>, <c>hs</c>, <c>trio</c>).</summary>
internal sealed class HeroCard(IComponent tag, IComponent line, NumberStrip numbers, IComponent? meter = null) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Section); h.Class("card"u8); h.Class("hero2"u8);
        h.Open(Tag.Div); h.Class("hs"u8);
        tag.Write(ref h);
        h.Open(Tag.Span); h.Class("rm"u8); line.Write(ref h); h.Close(Tag.Span);
        h.Close(Tag.Div);
        numbers.Write(ref h);
        meter?.Write(ref h);
        h.Close(Tag.Section);
    }
}

/// <summary>
/// A row of a card with a name, a second line and a switch that is a button of its own form (<c>lv</c>, or <c>row</c> when it has a lead; <c>button.sw</c>): pressing it posts <paramref name="name"/> with <paramref name="value"/>
/// (what turns the state over), so it works without script. The form carries the token (SEC-04).
/// </summary>
internal sealed class SwitchRow(string action, IComponent title, IComponent? sub, bool on, string name, string value, string labelKey, IComponent? lead = null, params HiddenField[] fields) : IComponent
{
    public void Write(ref Html h)
    {
        var text = new El(Tag.Div, new El(Tag.Div, title).Class("rn"), sub is null ? new Text("") : new El(Tag.Div, sub).Class("rm")).Class("g");
        var row = lead is null ? new El(Tag.Div, text, new Switch(on, name, value, labelKey)).Class("lv") : new El(Tag.Div, lead, text, new Switch(on, name, value, labelKey)).Class("row");
        new Form(action, [.. fields, row]) { Layout = "" }.Write(ref h);
    }
}

/// <summary>The Kit's switch as a submit button (<c>button.sw</c>, <c>aria-checked</c>); it posts <paramref name="name"/> with <paramref name="value"/>.</summary>
internal sealed class Switch(bool on, string name, string value, string labelKey) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Button); h.Class("sw"u8); h.Set(Attr.Type, "submit"); h.Set(Attr.Role, "switch"); h.Set(Attr.AriaChecked, on ? "true" : "false");
        h.Set(Attr.NameOf, name); h.Set(Attr.Value, value); h.AttrT(Attr.AriaLabel, labelKey);
        h.Close(Tag.Button);
    }
}

/// <summary>A chip that is a button of a form (<c>chip</c>): the step of a card (test, sign out). It posts <paramref name="name"/> with <paramref name="value"/>.</summary>
internal sealed class ChipButton(string labelKey, string name, string value, string? icon = null) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Button); h.Class("chip"u8); h.Set(Attr.Type, "submit"); h.Set(Attr.NameOf, name); h.Set(Attr.Value, value);
        if (icon is not null) Icon.Write(ref h, icon);
        h.T(labelKey);
        h.Close(Tag.Button);
    }
}

/// <summary>A row of chips that hold buttons or labels (<c>chips</c>); the Kit's <c>Chips</c> is for links.</summary>
internal sealed class ChipRow(params IComponent[] chips) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("chips"u8);
        foreach (var c in chips) c.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>A chip with text of the data (a model), a link to where it is chosen; <paramref name="add"/> is the dashed "+" chip (<c>chip on</c>, <c>chip add</c>).</summary>
internal sealed class ChipLink(string href, string? text, string? textKey = null, bool on = true, bool add = false) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.A); h.Class("chip"u8); if (on && !add) h.Class("on"u8); if (add) h.Class("add"u8); h.Set(Attr.Href, href);
        if (textKey is not null) h.T(textKey); else h.Text(text ?? "");
        h.Close(Tag.A);
    }
}

/// <summary>The quiet line with an icon under a card or a values box (<c>quiet</c>).</summary>
internal sealed class QuietLine(string icon, IComponent text) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.P); h.Class("quiet"u8); Icon.Write(ref h, icon); text.Write(ref h); h.Close(Tag.P);
    }
}

/// <summary>The bars of the last days (<c>bars</c>, a height is the class <c>h-10</c> to <c>h-100</c>, the last one the colour itself). Each is a value of 0 or more; the tallest fills the height.</summary>
internal sealed class Bars(IReadOnlyList<(DateOnly Day, long Value)> days) : IComponent
{
    private static readonly string[] Steps = ["h-10", "h-10", "h-20", "h-30", "h-40", "h-50", "h-60", "h-70", "h-80", "h-90", "h-100"];
    private static readonly string[] Weekday = ["fmt.weekday.1", "fmt.weekday.2", "fmt.weekday.3", "fmt.weekday.4", "fmt.weekday.5", "fmt.weekday.6", "fmt.weekday.7"];

    public void Write(ref Html h)
    {
        var top = days.Count == 0 ? 0 : days.Max(d => d.Value);
        h.Open(Tag.Div); h.Class("bars"u8);
        for (var i = 0; i < days.Count; i++)
        {
            var step = top <= 0 ? 0 : (int)Math.Clamp((days[i].Value * 10 + top / 2) / top, 1, 10);
            h.Open(Tag.Div); if (i == days.Count - 1) h.Class("now"u8);
            h.Open(Tag.I); h.Class(Steps[step]); h.Close(Tag.I);
            h.Open(Tag.Span); h.T(Weekday[((int)days[i].Day.DayOfWeek + 6) % 7]); h.Close(Tag.Span);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
    }
}

/// <summary>Several parts one after the other, where a place takes one (the second line of a row).</summary>
internal sealed class Seq(params IComponent[] parts) : IComponent
{
    public void Write(ref Html h) { foreach (var p in parts) p.Write(ref h); }
}

/// <summary>A tag (<c>badge</c>) with a word of the data (a result code of a call); the kind is the Kit's (<c>ok</c>, <c>fail</c>, <c>no</c>).</summary>
internal sealed class DataTag(string text, string kind) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Span); h.Class("badge"u8); h.Class(Badge.ClassOf(kind)); h.Text(text); h.Close(Tag.Span);
    }
}
