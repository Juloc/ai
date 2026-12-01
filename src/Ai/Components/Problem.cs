using Base.Core;
using Base.Ui;

namespace Ai;

/// <summary>A quiet line of help text under a title (stopgap: the base's own is internal, CODE-07; the base chief is told).</summary>
public sealed class Muted(string key) : IComponent
{
    public void Write(ref Html h) { h.Open(Tag.P); h.Class("muted"u8); h.T(key); h.Close(Tag.P); }
}

/// <summary>What went wrong, in words: the text <c>err.&lt;code&gt;</c>, else <c>err.failed</c>. Nothing when there is no error (stopgap, like <see cref="Muted"/>).</summary>
public sealed class ProblemNotice(Error? error) : IComponent
{
    public void Write(ref Html h)
    {
        if (error is null) return;
        var key = "err." + error.Code;
        h.Open(Tag.Div); h.Class("notice"u8); h.Class("warn"u8); h.Set(Attr.Role, "note");
        Icon.Write(ref h, Ic.Alert);
        h.Open(Tag.Div); h.Class("notice-text"u8);
        h.T(h.Texts.Has(key) ? key : "err.failed");
        h.Close(Tag.Div); h.Close(Tag.Div);
    }
}
