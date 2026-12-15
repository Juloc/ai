using Base.Ui;

namespace Ai;

/// <summary>
/// The card at the top of the overview page (docs/OVERVIEW-PLAN.md): the newest note of today, "Heute" in the morning, "Dein Tag" in the evening, written through <see cref="Markdown"/> (never raw HTML, SEC-05), and the button "Im Chat weiterreden",
/// a POST of its own form (SEC-04) that opens a new chat whose first message is the note. Only kit parts: <see cref="Card"/>, <see cref="Form"/>, <see cref="Button"/>. Under it the suggestion cards of the note (<see cref="SuggestionCard"/>). Written only for a person who has a note for today.
/// </summary>
public sealed class DailyNoteCard(DailyNoteRow note, IReadOnlyList<SuggestionRow>? suggestions = null) : IComponent
{
    public void Write(ref Html h)
    {
        var chatTitle = System.Text.Encoding.UTF8.GetString(h.Texts.Get("daily.chat_title." + note.Kind));          // the title of the chat that goes on from the note, in the person's language
        // the cards the AI proposed with the note (docs/SUGGEST-PLAN.md), at most three, inside the card under the text: the press creates the step, no second approval
        IComponent[] cards = [.. (suggestions ?? []).Where(c => c.State != SuggestionRules.Declined).Select(c => new El(Tag.Div, new SuggestionCard(c)).Class("sg-under"))];
        new Card(DailyNoteRules.CardKey(note.Kind),
            [new El(Tag.Div, new Markdown(note.Text)).Class("md").Class("daily-note"),
             .. cards,
             new Form($"/daily/{note.Id}/chat", new HiddenField("title", chatTitle),
                new El(Tag.Div, new Button("daily.continue") { IconName = "bot" }).Class("form-actions")) { Layout = "" }]).Write(ref h);
    }
}
