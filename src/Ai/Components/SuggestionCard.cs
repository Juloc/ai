using Base.Ui;

namespace Ai;

/// <summary>
/// The card of one suggestion (docs/SUGGEST-PLAN.md): the app, the title, the preview and two buttons, "Anlegen" (primary) and "Nein", each a form that posts to <c>/suggestions/{id}/run</c> and <c>/suggestions/{id}/no</c> (SEC-04). The press names only the card;
/// what runs is what the card stored, so the forms carry no field. After the press the card says where it stands: waiting for the approval in JulOS, one quiet line when it was done, one when it failed; a declined card writes nothing. One component for the chat
/// (placed by <see cref="ChatThread"/>, like the memory card) and for the overview (under <see cref="DailyNoteCard"/>). Only kit parts and text (SEC-05): the title and the preview are written as text.
/// </summary>
public sealed class SuggestionCard(SuggestionRow card) : IComponent
{
    public void Write(ref Html h)
    {
        switch (card.State)
        {
            case SuggestionRules.Proposed: Ask(ref h); break;
            case SuggestionRules.Running or SuggestionRules.Waiting: Head(ref h, Ic.Clock, "suggest.card." + card.State); break;
            case SuggestionRules.Done: Line(ref h, Ic.Check, "ok", "suggest.card.done"); break;
            case SuggestionRules.Failed: Line(ref h, Ic.Alert, "bad", "suggest.card.failed"); break;
        }          // declined: nothing
    }

    private void Ask(ref Html h)
    {
        var action = $"/suggestions/{card.Id}";
        h.Open(Tag.Div); h.Class("sg-card"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "suggest.card.label");
        Top(ref h);
        h.Open(Tag.Div); h.Class("sg-actions"u8);
        new Form(action + "/run", new Button("suggest.card.run") { IconName = Ic.Plus }) { Layout = "" }.Write(ref h);
        new Form(action + "/no", new Button("suggest.card.no", ButtonKind.Quiet)) { Layout = "" }.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    /// <summary>The card without buttons while it runs or waits at JulOS: the same head and title, and the state in words.</summary>
    private void Head(ref Html h, string icon, string stateKey)
    {
        h.Open(Tag.Div); h.Class("sg-card"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "suggest.card.label");
        Top(ref h);
        h.Open(Tag.P); h.Class("sg-state"u8); h.Set(Attr.Role, "status"); Icon.Write(ref h, icon); h.Open(Tag.Span); h.T(stateKey); h.Close(Tag.Span); h.Close(Tag.P);
        h.Close(Tag.Div);
    }

    private void Top(ref Html h)
    {
        h.Open(Tag.Div); h.Class("sg-head"u8); Icon.Write(ref h, Ic.Bolt);
        h.Open(Tag.Span); h.T("suggest.card.head", "app", card.AppName.Length > 0 ? card.AppName : card.App); h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Open(Tag.P); h.Class("sg-title"u8); h.Text(card.Title); h.Close(Tag.P);
        if (card.Preview.Length > 0) { h.Open(Tag.P); h.Class("sg-preview"u8); h.Text(card.Preview); h.Close(Tag.P); }
        if (ChatMarks.Reason(h.Texts, card.Origin) is { } reason) { h.Open(Tag.P); h.Class("sg-preview"u8); h.Text(reason); h.Close(Tag.P); }          // where the push came from
    }

    private void Line(ref Html h, string icon, string tone, string key)
    {
        h.Open(Tag.Div); h.Class("sg-line"u8); h.Class("sg-" + tone); h.Set(Attr.Role, "status");
        Icon.Write(ref h, icon);
        h.Open(Tag.Span); h.T(key, "title", card.Title); h.Close(Tag.Span);
        h.Close(Tag.Div);
    }
}
