using Base.Ui;

namespace Ai;

/// <summary>
/// The messages of a chat as bubbles: the person's on the right (plain text, line breaks kept), the answers of the model on the left (a small Markdown subset, <see cref="Markdown"/>, with a button that copies the answer), and the tool steps as small grey lines
/// between them (name and state). Written by the page and, after a turn, by the part that replaces what the script built while the answer streamed. Never raw HTML: every text is encoded (SEC-05).
/// // stopgap until base has a chat part (C-14): the base has no chat thread.
/// </summary>
public sealed class ChatThread(IReadOnlyList<ChatMessage> messages, IReadOnlyList<SuggestionRow>? suggestions = null) : IComponent
{
    public void Write(ref Html h)
    {
        foreach (var m in messages)
        {
            switch (m.Role)
            {
                case "user":
                    h.Open(Tag.Div); h.Class("msg"u8); h.Class("me"u8);
                    h.Open(Tag.Div); h.Class("bubble"u8); h.Open(Tag.P); h.Class("plain"u8); h.Text(m.Text); h.Close(Tag.P); h.Close(Tag.Div);
                    h.Close(Tag.Div);
                    break;
                case "assistant" when m.Text.Length > 0:
                    h.Open(Tag.Div); h.Class("msg"u8); h.Class("ai"u8);
                    h.Open(Tag.Div); h.Class("bubble"u8); h.Class("md"u8); new Markdown(m.Text).Write(ref h); h.Close(Tag.Div);
                    if (m.ToolState == "stopped") { h.Open(Tag.P); h.Class("msg-stopped"u8); h.T("chat.js.stopped"); h.Close(Tag.P); }          // an answer the person stopped keeps its mark after a reload
                    h.Open(Tag.Div); h.Class("msg-copy"u8); new CopyText(m.Text, "chat.copy").Write(ref h); h.Close(Tag.Div);
                    h.Close(Tag.Div);
                    break;
                case "tool" when m.ToolName == MemoryRules.ToolName: MemoryCard(ref h, m); break;
                case "tool" when m.ToolName == SuggestionRules.ToolName: Suggestion(ref h, m); break;
                case "tool": Step(ref h, m.ToolName ?? "", m.ToolState ?? "ok"); break;
            }
        }
    }

    /// <summary>
    /// The card "Soll ich mir merken: ...?" (docs/MEMORY-PLAN.md): the step of the tool <c>memory_propose</c> in its state <c>proposed</c> is a card with two buttons, each a form that posts to the chat's own pages (the press names only the step; what is saved is what the
    /// step holds). Once kept it is one quiet line with the kept text; a card answered "Nein" and a step with a failed call leave nothing in the thread. The text is written as text (SEC-05).
    /// </summary>
    private static void MemoryCard(ref Html h, ChatMessage m)
    {
        if (MemoryProposals.Parse(m.ToolInput) is not { } p) return;
        if (m.ToolState == MemoryRules.Saved)
        {
            h.Open(Tag.Div); h.Class("tool-step"u8); h.Class("st-ok"u8); h.Set(Attr.Role, "status");
            Icon.WriteSmall(ref h, Ic.Memory);
            h.Open(Tag.Span); h.Class("tool-step-name"u8); h.T("memory.card.kept", "text", p.Text); h.Close(Tag.Span);
            h.Close(Tag.Div);
            return;
        }
        if (m.ToolState != MemoryRules.Proposed) return;
        var action = $"/chat/{m.ConversationId}/memory/{m.Id}";
        h.Open(Tag.Div); h.Class("msg"u8); h.Class("ai"u8); h.Class("card-msg"u8);
        h.Open(Tag.Div); h.Class("memory-card"u8); h.Set(Attr.Role, "group"); h.AttrT(Attr.AriaLabel, "memory.card.label");
        h.Open(Tag.Div); h.Class("mc-head"u8); Icon.Write(ref h, Ic.Memory);
        h.Open(Tag.Span); h.T("memory.card.head"); h.Text(" \u00b7 "); h.T("memory.kind_one." + p.Kind); h.Close(Tag.Span);
        h.Close(Tag.Div);
        h.Open(Tag.P); h.Class("mc-q"u8); h.T("memory.card.question", "text", p.Text); h.Close(Tag.P);
        if (ChatMarks.Reason(h.Texts, m.Origin) is { } reason) { h.Open(Tag.P); h.Class("sg-preview"u8); h.Text(reason); h.Close(Tag.P); }          // where the push came from, as on the suggestion card
        h.Open(Tag.Div); h.Class("mc-actions"u8);
        new Form(action + "/keep", new Button("memory.card.keep") { IconName = Ic.Check }) { Layout = "" }.Write(ref h);
        new Form(action + "/no", new Button("memory.card.no", ButtonKind.Quiet)) { Layout = "" }.Write(ref h);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
        h.Close(Tag.Div);
    }

    /// <summary>
    /// The card of a suggestion (docs/SUGGEST-PLAN.md) where its step stands: the step of the tool <c>suggest</c> holds the card by its id (<c>source_message</c>); a step with no card (a refused proposal, a card of the bin or one declined) leaves nothing in the thread.
    /// </summary>
    private void Suggestion(ref Html h, ChatMessage m)
    {
        if (suggestions?.FirstOrDefault(s => s.SourceMessage == m.Id && s.State != SuggestionRules.Declined) is not { } card) return;
        h.Open(Tag.Div); h.Class("msg"u8); h.Class("ai"u8); h.Class("card-msg"u8);
        new SuggestionCard(card).Write(ref h);
        h.Close(Tag.Div);
    }

    /// <summary>A tool step as one small grey line: an icon of its state, the name of the tool and the state in words.</summary>
    public static void Step(ref Html h, string name, string state)
    {
        h.Open(Tag.Div); h.Class("tool-step"u8); h.Class(StateClass(state)); h.Set(Attr.Role, "status");
        Icon.WriteSmall(ref h, state switch { "ok" => Ic.Check, "running" or "waiting" => Ic.Clock, _ => Ic.Alert });
        h.Open(Tag.Span);
        if (name == ChatToolbox.FindToolName) h.T("chat.step.find_tools"); else { h.Class("tool-step-name"u8); h.Text(name); }          // the chat's own search says what it does; a tool of an app keeps its name
        h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("tool-step-state"u8);
        if (!h.TryT("chat.state." + state)) h.Text(state);
        h.Close(Tag.Span);
        h.Close(Tag.Div);
    }

    private static string StateClass(string state) => state switch
    {
        "ok" => "st-ok", "running" => "st-run", "waiting" => "st-wait", "denied" or "ended" or "unclear" or "not_permitted" or "blocked" => "st-no", _ => "st-bad",
    };
}
