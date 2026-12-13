using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Chat;

// The three steps of the card "Soll ich mir merken: ...?" in a chat (docs/MEMORY-PLAN.md): "Merken", "Nein" and the Undo of the toast. Each is a POST of the card's own form (SEC-04); none takes a get. The press names only the chat and the step of the
// tool: what is saved is what that step holds, never anything the browser sends. Another person's chat, a card that was answered already, a step that is not a proposal: nothing happens, and the person lands in the chat.

/// <summary>"Merken": saves the proposal as a line of the person's memory; the toast says so, with Undo.</summary>
[Page("/chat/{id:guid}/memory/{message:guid}/keep", "ai.chat", PostOnly = true, MaxBody = 4096)]
public sealed class ChatMemoryKeepPage(SaveMemoryProposal save) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty; var message = c.RouteGuid("message") ?? Guid.Empty;
        var done = await c.Run(save, new MemoryProposalRef(id, message));
        return done.Ok ? PageResult.Redirect("/chat/" + id, "memory.card.saved", action: new HintAction($"/chat/{id}/memory/{message}/undo", "common.undo", Post: true)) : PageResult.Redirect("/chat/" + id);
    }
}

/// <summary>"Nein": the card is answered and nothing is kept.</summary>
[Page("/chat/{id:guid}/memory/{message:guid}/no", "ai.chat", PostOnly = true, MaxBody = 4096)]
public sealed class ChatMemoryNoPage(DeclineMemoryProposal decline) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        await c.Run(decline, new MemoryProposalRef(id, c.RouteGuid("message") ?? Guid.Empty));
        return PageResult.Redirect("/chat/" + id);
    }
}

/// <summary>The Undo of "Merken": the line goes into the bin and the card asks again.</summary>
[Page("/chat/{id:guid}/memory/{message:guid}/undo", "ai.chat", PostOnly = true, MaxBody = 4096)]
public sealed class ChatMemoryUndoPage(UndoMemoryProposal undo) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var done = await c.Run(undo, new MemoryProposalRef(id, c.RouteGuid("message") ?? Guid.Empty));
        return done.Ok ? PageResult.Redirect("/chat/" + id, "memory.card.undone") : PageResult.Redirect("/chat/" + id);
    }
}
