using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Chat;

/// <summary>
/// The chats of the signed-in person, newest first, and the button for a new one. Every chat is the person's own (the services name the owner in every statement); the chat of another person is not here and not reachable. Permission <c>ai.chat</c>.
/// </summary>
[Page("/chat", "ai.chat", MaxBody = 4096)]
public sealed class ChatsPage(ReadChats read, CreateChat create) : Page
{
    private ChatListView _view = new([], null);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ChatListRequest(Cursor(c.Query("before"))));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    /// <summary>The cursor of "Older chats": microseconds since 1970 (what PostgreSQL keeps), a dash and the id of the last chat shown. Anything else is no cursor.</summary>
    private static ChatCursor? Cursor(string? text)
    {
        var dash = text?.IndexOf('-') ?? -1;
        if (text is null || dash <= 0) return null;
        if (!long.TryParse(text.AsSpan(0, dash), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var micro) || micro > 253402300799000000 || !Guid.TryParse(text.AsSpan(dash + 1), out var id)) return null;
        return new ChatCursor(DateTimeOffset.UnixEpoch.AddTicks(micro * 10), id);
    }

    private static string Text(ChatCursor c) => ((c.At - DateTimeOffset.UnixEpoch).Ticks / 10).ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + c.Id;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var made = await c.Run(create, new None());
        return made.Ok ? PageResult.Redirect("/chat/" + made.Value) : PageResult.From(made.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("chat.title").Sub("chat.sub");
        // "New chat" is the page's primary link, so the phone shows it as the round "+" and the wide screen as a button (the base's bar takes only links). Creating a chat changes something, so it is a POST (SEC-04):
        // with script ChatsPage.js sends the form below when the link is pressed (it sits in a hidden element); without script the link leads to /chat/new, a page with the button (PAGE-01)
        page.Action(new LinkButton("/chat/new", "chat.new", ButtonKind.Primary) { IconName = Ic.Plus });
        page.Add(new El(Tag.Div, new Form("/chat", new Button("chat.new")) { Layout = "" }).Flag(Attr.Hidden));
        if (_view.Chats.Count == 0) { page.Add(new Card(null, new EmptyState(Ic.Bot, "chat.empty.title", "chat.empty.text", "/chat/new", "chat.new"))); return; }
        var rows = _view.Chats.Select(static x => (IComponent)new ListRow(new Lead(Ic.Bot), new ChatTitle(x.Title), new ChatWhen(x.UpdatedAt)) { Href = "/chat/" + x.Id });
        page.Add(new Card(null, new RowList(rows)) { Flush = true });
        if (_view.Next is { } next) page.Add(new LinkButton("/chat?before=" + Text(next), "chat.older", ButtonKind.Outline));
    }
}

/// <summary>The page behind the "+" of the list for a person without script: one button that makes the chat (the same POST as the list's own form).</summary>
[Page("/chat/new", "ai.chat", MaxBody = 4096)]
public sealed class ChatNewPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("chat.new").Back("/chat");
        page.Add(new Card(null, new Form("/chat", new El(Tag.Div, new Button("chat.new") { IconName = Ic.Plus }).Class("form-actions"))));
    }
}

/// <summary>When a chat last changed, in words in the person's zone ("5 min ago", "yesterday", else the date; the full time is the title). The base's own way for lists.</summary>
public sealed class ChatWhen(DateTimeOffset at) : IComponent
{
    public void Write(ref Html h) => h.Ago(at);
}

/// <summary>The title of a chat in a list, or the words for a chat that has no title yet.</summary>
public sealed class ChatTitle(string title) : IComponent
{
    public void Write(ref Html h)
    {
        if (title.Length == 0) h.T("chat.untitled"); else h.Text(title);
    }
}

/// <summary>
/// One chat: the thread, and under it the composer. With script the composer sends the turn to <c>/api/chat/{id}/turn</c> and writes the answer as it streams (ChatPage.js); without script the form of this page runs the whole turn and
/// comes back (PAGE-01), the same engine, the same checks. Not the person's chat, or not there: 404.
/// </summary>
[Page("/chat/{id:guid}", "ai.chat", MaxBody = 96 * 1024)]
// Budget: the page reads the chat (ONE batch) and asks the models for the select (an Execute service that the providers' list cache answers; it reads the switch and the provider flags on its own connections: two more trips, which is why 5);
// the messages shown are capped at 200 (ReadChat).
[Budget(Kb = 250, Trips = 5)]
public sealed class ChatPage(ReadChat read, ReadChatModels models, RunChatTurn run) : Page
{
    private ChatView _view = null!;
    private ModelList _models = new([], [], null);
    private bool _seesProviders;

    public override async ValueTask Load(PageContext c)
    {
        _seesProviders = c.Allows("ai.read");
        var chat = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!chat.Ok) { c.Fail(chat.Error!); return; }
        _view = chat.Value;
        var list = await c.Run(models, new None());
        if (list.Ok) _models = list.Value;          // the models are for the choice only: without them the composer still sends with the chat's own model
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var ended = await c.Run(run, new ChatTurnBody(id, form.Get("text"), Null(form.Get("model")), form.Get("effort")));
        if (!ended.Ok) return PageResult.From(ended.Error!);
        // the question and whatever the answer got to are stored either way; a failure is said once, in words
        return ended.Value.Failed is { } code ? PageResult.Redirect("/chat/" + id, "err." + code) : PageResult.Redirect("/chat/" + id);
    }

    private static string? Null(string s) => s.Length == 0 ? null : s;

    public override void Define(PageBody page)
    {
        var chat = _view.Chat;
        if (chat.Title.Length > 0) page.TitleOf(chat.Title); else page.Title("chat.untitled");
        page.Back("/chat");
        // the chat menu (docs/MEMORY-PLAN.md, the owner's mockup of 13 Dec): rename, "what I know about you" and delete, in ONE menu: in the page head on a computer, in the pill on a phone (decision 489). Delete is posted at once (the chat goes to the bin, the toast has Undo)
        page.Add(new ActionBar(null, null,
            new Menu("chat.menu",
                MenuItem.Link("chat.rename", $"/chat/{chat.Id}/rename", Ic.Edit, dialog: true),
                MenuItem.Link("memory.title", "/memory", Ic.Memory),
                MenuItem.Separator(),
                MenuItem.Post("chat.delete", $"/chat/{chat.Id}/delete", Ic.Trash, danger: true))) { Pill = true, InHeadWide = true });
        page.Add(new ChatFrame(_view, _models, _seesProviders));
    }
}

/// <summary>
/// The star beside the model choice of the composer: marks the chosen model as a favourite of the person, or takes the mark away. It takes no get; without script it comes back to the chat.
/// </summary>
[Page("/chat/{id:guid}/star", "ai.chat", PostOnly = true, MaxBody = 96 * 1024)]
public sealed class ChatStarPage(ReadChatModels models, SetModelFavorite set) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var model = form.Get("model");
        var list = await c.Run(models, new None());
        if (!list.Ok) return PageResult.From(list.Error!);
        var done = await c.Run(set, new ModelFavorite(model, !list.Value.Favorites.Contains(model)));
        return done.Ok ? PageResult.Redirect("/chat/" + id) : PageResult.From(done.Error!);
    }
}

/// <summary>
/// What the delete of a chat posts (decision 484): the chat goes to the bin at once, no question (it can be undone), and the toast says "Chat gelöscht" with Undo. Only the person's own chat: another's is a 404 (the service names the owner). It takes no get.
/// </summary>
[Page("/chat/{id:guid}/delete", "ai.chat", PostOnly = true, MaxBody = 4096)]
public sealed class ChatDeletePage(DeleteChat delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(delete, id);
        return done.Ok ? PageResult.Redirect("/chat", "chat.deleted", action: new HintAction($"/chat/{id}/undo", "common.undo", Post: true)) : PageResult.From(done.Error!);
    }
}

/// <summary>The Undo of the toast after a chat was deleted: it comes out of the bin and is in the list again. Only the person's own chat and only within 30 days; anything else is 404. It takes no get.</summary>
[Page("/chat/{id:guid}/undo", "ai.chat", PostOnly = true, MaxBody = 4096)]
public sealed class ChatUndoPage(RestoreChat restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(restore, id);
        return done.Ok ? PageResult.Redirect("/chat/" + id, "chat.restored") : PageResult.From(done.Error!);
    }
}

/// <summary>The new title of a chat, as a dialog over the chat (decision 483). A chat is named by its first words until the person names it.</summary>
[Page("/chat/{id:guid}/rename", "ai.chat", MaxBody = 4096)]
public sealed class ChatRenamePage(ReadChat read, RenameChat rename) : Page
{
    private ChatConversation _chat = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _chat = result.Value.Chat;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(rename, new ChatRename(id, form.Get("title")));
        return done.Ok ? PageResult.Redirect("/chat/" + id, "chat.renamed") : PageResult.From(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "rename-form";
        var back = $"/chat/{_chat.Id}";
        // a small dialog over the chat with one field (decision 483); without script the same card is a page, and Cancel leads back to the chat
        page.Title("chat.rename_title").AddDialog(new DialogCard("chat.rename_title", back,
            [
                new ProblemNotice(Form.Problem),
                new Form($"{back}/rename", new FormControl("title", "chat.field.title", Form, ControlKind.Text, ChatRules.MaxTitle, _chat.Title).Required().Autofocus()) { Id = id },
            ],
            [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }], 's'));
    }
}

/// <summary>
/// What a finished turn added to the chat: the messages after the question that started it, as the thread writes them. The script of the page swaps these in for what it built while the answer streamed, so the markup of a finished answer
/// is always the server's. Only the person's own chat: the read names the owner.
/// </summary>
[Part("/chat/{id:guid}/turn/{after:guid}", "ai.chat")]
public sealed class ChatTurnPart(ReadChatAfter read, ReadChatTitle readTitle) : Part
{
    private IReadOnlyList<ChatMessage> _messages = [];
    private IReadOnlyList<SuggestionRow> _cards = [];
    private string _title = "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ChatAfter(c.RouteGuid("id") ?? Guid.Empty, c.RouteGuid("after") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _messages = result.Value.Messages; _cards = result.Value.Suggestions;
        var title = await c.Run(readTitle, c.RouteGuid("id") ?? Guid.Empty);
        if (title.Ok) _title = title.Value;
    }

    /// <summary>The messages, and the chat's name as a hidden mark the script takes (the first turn names the chat: the head shows it at once).</summary>
    public override IComponent Define() => new TitledThread(_title, _messages, _cards);

    private sealed class TitledThread(string title, IReadOnlyList<ChatMessage> messages, IReadOnlyList<SuggestionRow> cards) : IComponent
    {
        public void Write(ref Html h)
        {
            if (title.Length > 0) { h.Open(Tag.Span); h.Flag(Attr.Hidden); h.Set(Attr.Data("chat-title"), title); h.Close(Tag.Span); }
            new ChatThread(messages, cards).Write(ref h);
        }
    }
}
