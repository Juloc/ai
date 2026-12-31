using Base.Ui;

namespace Ai;

/// <summary>
/// The body of the chat page: the thread, the place where the script writes the answer that is coming, and the composer (a textarea that grows, model and effort, Send, Stop). The composer is a real form: without script it posts to the page, which
/// runs the whole turn and comes back (PAGE-01). The script (ChatPage.js) reads the words it needs from the data attributes here, so every text comes from the texts (I18N-02).
/// // stopgap until base has a chat part (C-14): the base has no chat thread or composer.
/// </summary>
public sealed class ChatFrame(ChatView view, ModelList models, bool seesProviders) : IComponent
{
    private static readonly Attr DataTurn = Attr.Data("turn"), DataPart = Attr.Data("part"), DataEfforts = Attr.Data("efforts"), DataOff = Attr.Data("off"),
        DataFav = Attr.Data("fav"), DataSub = Attr.Data("sub"), DataBadge = Attr.Data("badge"), DataIcons = Attr.Data("icons"), DataPack = Attr.Data("pack"), DataSearch = Attr.Data("search"),
        DataSearchLabel = Attr.Data("search-label"), DataNothing = Attr.Data("nothing");

    private static readonly string[] States = ["running", "waiting", "ok", "error", "denied", "ended", "unclear", "not_permitted", "unavailable", "unknown_tool", "blocked"];
    private static readonly string[] Notices = ["tools_text_only", "tools_off", "tools_blocked"];
    private static readonly string[] Words = ["stopped", "waiting", "retry"];

    // the attributes and the text keys, made once (the words the script writes: states of a tool step, notices, errors)
    private static readonly (Attr Attr, string Key)[] Texts =
    [
        .. States.Select(x => (Attr.Data("s-" + x.Replace('_', '-')), "chat.state." + x)),
        .. Notices.Select(x => (Attr.Data("n-" + x.Replace('_', '-')), "chat.notice." + x)),
        .. Words.Select(x => (Attr.Data("t-" + x), "chat.js." + x)),
        .. ChatRules.ErrorCodes.Select(x => (Attr.Data("e-" + x.Replace('.', '-').Replace('_', '-')), "err." + x)),
        (Attr.Data("p-find-tools"), "chat.step.find_tools"),
        (Attr.Data("e-too-many"), "chat.js.too_many"),
        (Attr.Data("e-failed"), "err.failed"),
        (Attr.Data("e-invalid"), "err.invalid"),
    ];

    public void Write(ref Html h)
    {
        var chat = view.Chat;
        h.Use("c/Copy.js");          // the copy button of an answer that streams in is made by the script of the page: the element must be defined
        h.Open(Tag.Div); h.Class("chat"u8);
        h.Set(DataTurn, $"/api/chat/{chat.Id}/turn"); h.Set(DataPart, $"/chat/{chat.Id}/turn/");
        foreach (var (attr, key) in Texts) h.AttrT(attr, key);

        // the AI is off, or no provider is on: said before the person writes, with the way to turn it on (the send button is disabled too). Both ways need ai.read: a person without it gets the sentence and no link
        var off = !models.AiOn || models.Models.Count == 0;
        if (off) { h.Set(DataOff, "1"); }
        if (off)
        {
            IComponent said = new T(!models.AiOn ? "chat.ai_off" : "chat.no_provider");
            new Notice("warn", seesProviders
                ? [said, new Text(" "), new El(Tag.A, new T(!models.AiOn ? "chat.ai_off_link" : "chat.no_provider_link")).Set(Attr.Href, !models.AiOn ? Settings.AiModelsPage.Address : "/providers")]
                : [said]).Write(ref h);
        }
        if (view.Truncated) new Notice("info", new Say("chat.truncated", ("n", ReadChat.Shown.ToString(System.Globalization.CultureInfo.InvariantCulture)))).Write(ref h);
        h.Open(Tag.Div); h.Class("thread"u8); h.Set(Attr.Id, "thread");
        if (view.Messages.Count == 0)
        {
            h.Open(Tag.P); h.Class("thread-empty"u8); h.T("chat.start"); h.Close(Tag.P);
        }
        new ChatThread(view.Messages, view.Suggestions).Write(ref h);
        h.Close(Tag.Div);
        h.Open(Tag.Div); h.Class("live"u8); h.Set(Attr.Id, "live"); h.Set(Attr.Role, "log"); h.Flag(Attr.Hidden); h.Close(Tag.Div);

        new Form($"/chat/{chat.Id}", new Composer(chat, models, off)) { Layout = "composer", Id = "composer" }.Write(ref h);
        h.Close(Tag.Div);
    }

    private sealed class Composer(ChatConversation chat, ModelList models, bool off) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("composer-box"u8);
            h.Open(Tag.Label); h.Set(Attr.For, "f-text"); h.Class("sr-only"u8); h.T("chat.input"); h.Close(Tag.Label);
            h.Open(Tag.Textarea); h.Class("textarea"u8); h.Class("composer-text"u8); h.Set(Attr.Id, "f-text"); h.Set(Attr.NameOf, "text"); h.Set(Attr.Rows, "1");
            h.Set(Attr.Maxlength, ChatRules.MaxMessageChars.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Flag(Attr.Required);
            h.AttrT(Attr.Placeholder, "chat.placeholder"); h.Set(Attr.Autocomplete, "off");
            h.Close(Tag.Textarea);
            h.Open(Tag.Div); h.Class("composer-bar"u8);
            Choices(ref h);
            h.Open(Tag.Div); h.Class("composer-go"u8);
            h.Open(Tag.Button); h.Class("btn"u8); h.Class("dgo"u8); h.Class("composer-stop"u8); h.Set(Attr.Type, "button"); h.Flag(Attr.Hidden);
            Icon.Write(ref h, Ic.X); h.Open(Tag.Span); h.T("chat.stop"); h.Close(Tag.Span); h.Close(Tag.Button);
            if (off)
            {
                // the same button, but shut: there is nothing to send to (the notice above says why)
                h.Open(Tag.Button); h.Class("btn"u8); h.Class("go"u8); h.Set(Attr.Type, "submit"); h.Flag(Attr.Disabled);
                Icon.Write(ref h, "up"); h.T("chat.send"); h.Close(Tag.Button);
            }
            else new Button("chat.send") { IconName = "up" }.Write(ref h);
            h.Close(Tag.Div);
            h.Close(Tag.Div);
            h.Close(Tag.Div);
        }

        /// <summary>The model: a select the base's dropdown with search covers (sections, a second line, "Gratis"). The efforts and the favourite mark travel on the options, for the script.</summary>
        private void ModelList(ref Html h, string chosen)
        {
            h.Use("c/Dropdown.js");
            h.Open(Tag.BDropdown); h.Flag(DataSearch); h.Set(DataIcons, h.Icons.File);
            h.AttrT(DataSearchLabel, "models.search"); h.AttrT(DataNothing, "dropdown.nothing");
            if (h.Icons.Filled) h.Set(DataPack, "filled");
            h.Open(Tag.Select); h.Class("select"u8); h.Class("sm"u8); h.Set(Attr.Id, "f-model"); h.Set(Attr.NameOf, "model");
            string? group = null;
            var efforts = models.Models.ToDictionary(m => m.Id, m => m.Efforts);
            foreach (var c in ModelChoices.Build(ref h, models, chosen, null))
            {
                if (c.Group != group)
                {
                    if (group is not null) h.Close(Tag.Optgroup);
                    group = c.Group;
                    if (group is not null) { h.Open(Tag.Optgroup); h.Set(Attr.Label, group); }
                }
                h.Open(Tag.Option); h.Set(Attr.Value, c.Value); if (c.Value == chosen) h.Flag(Attr.Selected);
                if (efforts.TryGetValue(c.Value, out var known)) h.Set(DataEfforts, string.Join(',', known));
                if (models.Favorites.Contains(c.Value)) h.Set(DataFav, "1");
                if (c.Sub is not null) h.Set(DataSub, c.Sub);
                if (c.Badge is not null) h.Set(DataBadge, c.Badge);
                if (c.Text is not null) h.Text(c.Text); else h.T(c.TextKey);
                h.Close(Tag.Option);
            }
            if (group is not null) h.Close(Tag.Optgroup);
            h.Close(Tag.Select);
            h.Close(Tag.BDropdown);
        }

        /// <summary>The model and the effort. Which model is chosen: <see cref="ModelPicker.Preselect"/>; the efforts a model knows are in its option, so the script can show the right ones; without script all that the models know are offered.</summary>
        private void Choices(ref Html h)
        {
            var chosen = ModelPicker.Preselect(models.Models, chat.Model, models.DefaultModel, models.Recent, models.Favorites);
            var efforts = models.Models.SelectMany(m => m.Efforts).Distinct().ToArray();
            h.Open(Tag.Div); h.Class("composer-choices"u8);
            h.Open(Tag.Label); h.Class("sr-only"u8); h.Set(Attr.For, "f-model"); h.T("chat.model"); h.Close(Tag.Label);
            ModelList(ref h, chosen);
            if (models.Models.Count > 0)
            {
                // the star of the chosen model: without script it posts to the chat's star page (and comes back), with script ChatPage.js sends it and stays
                new Button("models.star", models.Favorites.Contains(chosen) ? ButtonKind.Primary : ButtonKind.Quiet) { IconName = "star", IconOnly = true, Name = "do", Value = "star", FormAction = $"/chat/{chat.Id}/star", NoValidate = true }.Write(ref h);
            }
            if (efforts.Length > 0)
            {
                var known = models.Models.FirstOrDefault(m => m.Id == chosen)?.Efforts ?? efforts;
                h.Open(Tag.Label); h.Class("sr-only"u8); h.Set(Attr.For, "f-effort"); h.T("chat.effort"); h.Close(Tag.Label);
                h.Open(Tag.Select); h.Class("select"u8); h.Class("sm"u8); h.Set(Attr.Id, "f-effort"); h.Set(Attr.NameOf, "effort"); if (known.Length == 0) h.Flag(Attr.Hidden);
                h.Open(Tag.Option); h.Set(Attr.Value, ""); h.T("chat.effort_default"); h.Close(Tag.Option);
                foreach (var e in efforts)
                {
                    h.Open(Tag.Option); h.Set(Attr.Value, e); if (e == chat.Effort) h.Flag(Attr.Selected); if (!h.TryT("chat.effort." + e)) h.Text(e); h.Close(Tag.Option);
                }
                h.Close(Tag.Select);
            }
            h.Close(Tag.Div);
        }
    }
}
