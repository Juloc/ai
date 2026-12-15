using Base.Core;
using Base.Service;

namespace Ai;

// The press and the "Nein" of a suggestion card (docs/SUGGEST-PLAN.md). Permission ai.chat, and EVERY statement names the person (user_id = the caller, DATA-03): the card of another person is the same answer as a card that is not there (404). An administrator has no way in
// either: no service takes a person's id. The press names only the card; what runs is what the card stored.

/// <summary>"Anlegen": the person's press. The card is taken once; JulOS takes the press as the yes (docs/MCP.md, "The card caller"). A stranger's card, or one that is not there: 404; a card pressed before: its state, nothing runs.</summary>
[NoTool("it runs a suggestion card of a person after the person pressed it")]
public sealed class RunSuggestion(SuggestionRunner runner) : Service<Guid, SuggestionAnswer>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.chat");

    protected override async ValueTask<Result<SuggestionAnswer>> Run(Call<Guid> c) =>
        await runner.PressAsync(c.UserId, c.Caller.Name, c.In, c.Ct) is { } answer ? answer : Error.NotFound();
}

/// <summary>"Nein": the card is answered and nothing runs. Only the person's own card; a stranger's is 404.</summary>
[NoTool("it declines a suggestion card of a person")]
public sealed class DeclineSuggestion(SuggestionRunner runner) : Service<Guid, SuggestionAnswer>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.chat");

    protected override async ValueTask<Result<SuggestionAnswer>> Run(Call<Guid> c) =>
        await runner.DeclineAsync(c.UserId, c.In, c.Ct) is { } answer ? answer : Error.NotFound();
}
