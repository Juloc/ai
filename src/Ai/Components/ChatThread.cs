using Base.Ui;

namespace Ai;

/// <summary>
/// The messages of a chat as bubbles: the person's on the right (plain text, line breaks kept), the answers of the model on the left (a small Markdown subset, <see cref="Markdown"/>, with a button that copies the answer), and the tool steps as small grey lines
/// between them (name and state). Written by the page and, after a turn, by the part that replaces what the script built while the answer streamed. Never raw HTML: every text is encoded (SEC-05).
/// // stopgap until base has a chat part (C-14): the base has no chat thread.
/// </summary>
public sealed class ChatThread(IReadOnlyList<ChatMessage> messages) : IComponent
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
                case "tool": Step(ref h, m.ToolName ?? "", m.ToolState ?? "ok"); break;
            }
        }
    }

    /// <summary>A tool step as one small grey line: an icon of its state, the name of the tool and the state in words.</summary>
    public static void Step(ref Html h, string name, string state)
    {
        h.Open(Tag.Div); h.Class("step"u8); h.Class(StateClass(state)); h.Set(Attr.Role, "status");
        Icon.Write(ref h, state switch { "ok" => Ic.Check, "running" or "waiting" => Ic.Clock, _ => Ic.Alert });
        h.Open(Tag.Span); h.Class("step-name"u8); h.Text(name); h.Close(Tag.Span);
        h.Open(Tag.Span); h.Class("step-state"u8);
        if (!h.TryT("chat.state." + state)) h.Text(state);
        h.Close(Tag.Span);
        h.Close(Tag.Div);
    }

    private static string StateClass(string state) => state switch
    {
        "ok" => "st-ok", "running" => "st-run", "waiting" => "st-wait", "denied" or "ended" or "unclear" or "not_permitted" or "blocked" => "st-no", _ => "st-bad",
    };
}
