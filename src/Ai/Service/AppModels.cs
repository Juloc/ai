using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Ai;

// One model per task on the app's page: what the administrator may choose, and the choice (docs/GATEWAY.md, "Purpose in a call").

/// <summary>The app's allowed list and category, the kinds its tasks have, and its order (null: none; with one, only its models are on offer for text).</summary>
public sealed record AppModelsAsk(string[] Allowed, bool Sensitive, bool Text, bool Speech, bool Image, string[]? Order = null);

/// <summary>The models (provider/model) on offer per kind; a kind that was not asked for is empty.</summary>
public sealed record AppModelsOffer(string[] Text, string[] Speech, string[] Image);

/// <summary>The models an app may use, per kind, from the providers that are on. A provider that does not answer adds nothing. Paid voices only while they are switched on. Permission <c>ai.read</c>.</summary>
[NoTool("a helper of the app's page; read_models and read_app say the same")]
public sealed class ReadAppModels(ModelCatalog catalog, AiSettingsStore settings) : Service<AppModelsAsk, AppModelsOffer>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.read");

    protected override async ValueTask<Result<AppModelsOffer>> Run(Call<AppModelsAsk> c)
    {
        var i = c.In;
        string[] text = [], speech = [], image = [];
        if (i.Text) text = [.. (await catalog.ListAsync(i.Allowed, c.Ct, i.Sensitive)).Models.Select(m => m.Id).Where(m => Candidates.Released(i.Order, m))];
        if (i.Speech)
        {
            var paid = (await settings.ReadAsync(c.Ct)).PaidSpeech;
            speech = [.. (await catalog.ListSpeechAsync(i.Allowed, i.Sensitive, c.Ct)).Models.Where(x => paid || x.Model.Free).Select(x => x.Provider + "/" + x.Model.Id)];
        }
        if (i.Image) image = [.. (await catalog.ListPicturesAsync(i.Allowed, i.Sensitive, c.Ct)).Models.Select(x => x.Provider + "/" + x.Model.Id)];
        return new AppModelsOffer(text, speech, image);
    }
}

/// <summary>A task by its key and the model chosen for it; null or empty: the app's own.</summary>
public sealed record PurposeChoice(string Key, string? Model);
public sealed record AppModels(Guid Id, PurposeChoice[] Choices);

/// <summary>
/// Chooses models for tasks the app reports. Only listed tasks, only models the app's allowed list permits (a sensitive app: only a trusted provider; a text task of an app with an order: only a model of the order);
/// a task that is not in the list stays as it is. A choice widens nothing: every call checks it again.
/// Permission <c>ai.write</c>.
/// </summary>
[Tool]
public sealed class SetAppModels(AuditStore audit) : Service<AppModels, None>
{
    public const int MaxModelLength = 200;

    // it chooses which outside provider gets the app's data from then on
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = true };

    protected override Error? Validate(AppModels input) =>
        input.Choices is null || input.Choices.Length > PurposeRules.Max || input.Choices.Any(x => x is null || !PurposeRules.ValidKey(x.Key)) || input.Choices.Select(x => x.Key).Distinct().Count() != input.Choices.Length
            ? Error.Invalid("invalid", "The list of choices is not valid.") : null;

    protected override async ValueTask<Result<None>> Run(Call<AppModels> c)
    {
        var apps = await c.Tx.QueryAsync($"select {AiAppStore.Columns} from ai_apps where id = $1 and not builtin for update", r => AiAppStore.Read(r), c.Ct, c.In.Id);
        if (apps.Count != 1) return Error.NotFound();
        var app = apps[0];
        var now = (await c.Tx.QueryAsync("select key, model, kind from ai_app_purposes where app_id = $1 and listed", r => (Key: r.GetString(0), Model: r.IsDBNull(1) ? null : r.GetString(1), Kind: r.GetString(2)), c.Ct, app.Id))
            .ToDictionary(x => x.Key, x => (x.Model, x.Kind), StringComparer.Ordinal);

        var v = new Validator();
        var changes = new List<(string Key, string? Model)>();
        foreach (var choice in c.In.Choices)
        {
            var model = string.IsNullOrWhiteSpace(choice.Model) ? null : choice.Model.Trim();
            if (!now.TryGetValue(choice.Key, out var was)) v.Fail("p_" + choice.Key, Validator.NotValid);
            // the page sends every task back: one that keeps its choice passes, also when the app may no longer use it (each call checks it again)
            else if (model == was.Model) continue;
            else if (model is not null && (model.Length > MaxModelLength || model.Any(char.IsControl) || !AiRules.TrySplitModel(model, out var provider, out _)
                || !AiRules.Allows(app.Allowed, model) || app.Sensitive && !AiRules.IsTrusted(provider)
                || was.Kind == PurposeRules.Text && !Candidates.Released(app.ModelOrder, model))) v.Fail("p_" + choice.Key, Validator.NotValid);
            else changes.Add((choice.Key, model));
        }
        if (v.Error is { } bad) return bad;
        foreach (var (key, model) in changes) await c.Tx.ExecAsync("update ai_app_purposes set model = $3 where app_id = $1 and key = $2", c.Ct, app.Id, key, model);
        if (changes.Count > 0)
            await audit.AddAsync(c.Caller.Name, "ai.app.models", c.Client.Address, app.Name + " " + string.Join(' ', changes.Select(x => x.Key + "=" + (x.Model ?? "-"))), c.Ct);
        return new None();
    }
}
