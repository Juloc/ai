using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Suggest;

// The two buttons of a suggestion card (docs/SUGGEST-PLAN.md): each a POST of the card's own form (SEC-04), none takes a get. The press names only the card; what runs is what the card stored, never anything the browser sends (the form carries no field).
// The person lands where the card was (the chat, or the overview for a card under the note); a card that is not theirs lands them on the overview with no hint of whether it exists.

/// <summary>Where the person goes back to: the chat the card came from, or the overview.</summary>
internal static class SuggestionBack
{
    public static string Url(SuggestionAnswer answer) => answer.SourceKind == SuggestionRules.Chat ? "/chat/" + answer.SourceId : "/";

    /// <summary>The toast after a press, in words (the card itself says the state afterwards).</summary>
    public static string? Toast(string state) => state switch
    {
        SuggestionRules.Done => "suggest.toast.done",
        SuggestionRules.Waiting => "suggest.toast.waiting",
        SuggestionRules.Failed => "suggest.toast.failed",
        _ => null,
    };
}

/// <summary>"Anlegen": the person's press.</summary>
[Page("/suggestions/{id:guid}/run", "ai.chat", PostOnly = true, MaxBody = 4096)]
public sealed class SuggestionRunPage(RunSuggestion run) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(run, c.RouteGuid("id") ?? Guid.Empty);
        return done.Ok ? PageResult.Redirect(SuggestionBack.Url(done.Value), SuggestionBack.Toast(done.Value.State)) : PageResult.Redirect("/");
    }
}

/// <summary>"Nein": the card is answered and nothing runs.</summary>
[Page("/suggestions/{id:guid}/no", "ai.chat", PostOnly = true, MaxBody = 4096)]
public sealed class SuggestionNoPage(DeclineSuggestion decline) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(decline, c.RouteGuid("id") ?? Guid.Empty);
        return done.Ok ? PageResult.Redirect(SuggestionBack.Url(done.Value)) : PageResult.Redirect("/");
    }
}
