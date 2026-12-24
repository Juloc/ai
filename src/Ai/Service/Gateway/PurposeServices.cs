using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;

namespace Ai;

/// <summary>The app and the whole list of tasks it reports now.</summary>
public sealed record PurposeList(AiApp App, PurposeDto?[] Purposes);

/// <summary>
/// PUT /purposes: the list replaces what the app reported before. A task that is no longer reported is deleted when it has no choice, else kept unlisted (the choice survives an old version of the app); a changed kind clears the choice.
/// A wrong entry refuses the whole list, and a list that says what is already there writes nothing.
/// </summary>
[NoTool("a door for other apps, never a tool")]
public sealed class GatewayPurposes : Service<PurposeList, None>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    private sealed record Stored(string Key, string Kind, string NameDe, string NameEn, string? Model, bool Listed);

    protected override async ValueTask<Result<None>> Run(Call<PurposeList> c)
    {
        if (Check(c.In.Purposes) is { } bad) return Gw.Fail(bad);
        var app = c.In.App.Id;
        // two lists of one app at once wait for each other
        await c.Tx.QueryAsync("select 1 from ai_apps where id = $1 for update", r => 0, c.Ct, app);
        var stored = (await c.Tx.QueryAsync("select key, kind, name_de, name_en, model, listed from ai_app_purposes where app_id = $1",
            r => new Stored(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetBoolean(5)), c.Ct, app)).ToDictionary(x => x.Key, StringComparer.Ordinal);

        foreach (var p in c.In.Purposes)
        {
            var (key, kind, de, en) = (p!.Key!, p.Kind!, p.Name!.De!, p.Name.En!);
            if (!stored.Remove(key, out var old))
                await c.Tx.ExecAsync("insert into ai_app_purposes (app_id, key, kind, name_de, name_en) values ($1, $2, $3, $4, $5)", c.Ct, app, key, kind, de, en);
            else if ((old.Kind, old.NameDe, old.NameEn, old.Listed) != (kind, de, en, true))
                await c.Tx.ExecAsync("update ai_app_purposes set kind = $3, name_de = $4, name_en = $5, listed = true, model = case when kind = $3 then model end where app_id = $1 and key = $2", c.Ct, app, key, kind, de, en);
        }
        foreach (var gone in stored.Values)
        {
            if (gone.Model is null) await c.Tx.ExecAsync("delete from ai_app_purposes where app_id = $1 and key = $2", c.Ct, app, gone.Key);
            else if (gone.Listed) await c.Tx.ExecAsync("update ai_app_purposes set listed = false where app_id = $1 and key = $2", c.Ct, app, gone.Key);
        }
        return new None();
    }

    private static AiFail? Check(PurposeDto?[] list)
    {
        static AiFail Bad(string message) => new(400, "bad_request", message);
        if (list.Length > PurposeRules.Max) return Bad($"Höchstens {PurposeRules.Max} Aufgaben.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in list)
        {
            if (p is null || !PurposeRules.ValidKey(p.Key)) return Bad("Eine Aufgabe braucht einen key aus a-z, 0-9, Punkt, _ und -, höchstens 40 Zeichen.");
            if (!keys.Add(p.Key!)) return Bad("Ein key steht zweimal in der Liste.");
            if (!PurposeRules.ValidKind(p.Kind)) return Bad("kind ist text, speech oder image.");
            if (p.Name is null || !PurposeRules.ValidName(p.Name.De) || !PurposeRules.ValidName(p.Name.En)) return Bad($"name hat de und en mit je 1 bis {PurposeRules.MaxNameLength} Zeichen ohne Steuerzeichen.");
        }
        return null;
    }
}

/// <summary>The models one app may use for each kind of task, the same rules as the lists of GET /models.</summary>
public sealed class PurposeOffer(ModelCatalog catalog, AiSettingsStore settings)
{
    public sealed record Offer(List<(string Id, string Name, string Provider, bool Free)> Models, IReadOnlyList<string> Unavailable);

    public async Task<Offer> OfAsync(AiApp app, string kind, CancellationToken ct)
    {
        if (kind == PurposeRules.Speech)
        {
            var paid = (await settings.ReadAsync(ct)).PaidSpeech;
            var (voices, down) = await catalog.ListSpeechAsync(app.Allowed, app.Sensitive, ct);
            return new Offer([.. voices.Where(x => paid || x.Model.Free).Select(x => (x.Provider + "/" + x.Model.Id, x.Model.Name, x.Provider, x.Model.Free))], down);
        }
        if (kind == PurposeRules.Image)
        {
            var (painters, down) = await catalog.ListPicturesAsync(app.Allowed, app.Sensitive, ct);
            return new Offer([.. painters.Select(x => (x.Provider + "/" + x.Model.Id, x.Model.Name, x.Provider, x.Model.Free))], down);
        }
        var list = await catalog.ListAsync(app.Allowed, ct, app.Sensitive);
        return new Offer([.. list.Models.Where(m => Candidates.Released(app.ModelOrder, m.Id)).Select(m => (m.Id, m.Name, m.Provider, m.Free))], list.Unavailable);
    }
}

/// <summary>GET /purposes: the calling app's own tasks, the choice now (null: automatic) and the models it may use for each, with what is left at their providers. Never another app's.</summary>
[NoTool("a door for other apps, never a tool")]
public sealed class GatewayTasks(PurposeOffer offer, ProviderRoom room, AiSettingsStore settings, DataSources data) : Service<GatewayCall, TasksResponseDto>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override async ValueTask<Result<TasksResponseDto>> Run(Call<GatewayCall> c)
    {
        if (!(await settings.ReadAsync(c.Ct)).Enabled) return Gw.Fail(new AiFail(503, "ai_disabled", "Der KI-Zugang ist ausgeschaltet."));
        var app = c.In.App;
        var tasks = await data.Read.QueryAsync("select key, kind, name_de, name_en, model from ai_app_purposes where app_id = $1 and listed order by case kind when 'text' then 0 when 'speech' then 1 else 2 end, key",
            r => (Key: r.GetString(0), Kind: r.GetString(1), De: r.GetString(2), En: r.GetString(3), Model: r.IsDBNull(4) ? null : r.GetString(4)), c.Ct, app.Id);
        var offers = new Dictionary<string, PurposeOffer.Offer>(StringComparer.Ordinal);
        foreach (var kind in tasks.Select(t => t.Kind).Distinct()) offers[kind] = await offer.OfAsync(app, kind, c.Ct);
        // what is left, per provider once and all at the same time: a slow one does not stand in front of the next
        var providers = offers.Values.SelectMany(o => o.Models.Select(m => m.Provider)).Distinct(StringComparer.Ordinal).ToArray();
        var shares = await Task.WhenAll(providers.Select(p => room.LeftForAppAsync(p, c.Ct)));
        var left = providers.Zip(shares).ToDictionary(x => x.First, x => x.Second is { } l ? (int?)Math.Floor(l) : null, StringComparer.Ordinal);
        var result = new List<TaskDto>();
        foreach (var t in tasks)
        {
            var models = offers[t.Kind].Models.Select(m => new TaskModelDto(m.Id, m.Name, m.Provider, m.Free, left[m.Provider])).ToList();
            // a stored text choice outside the order is not used, so it is not told as the choice
            var choice = t.Kind == PurposeRules.Text && t.Model is { } stored && !Candidates.Released(app.ModelOrder, stored) ? null : t.Model;
            result.Add(new TaskDto(t.Key, t.Kind, new PurposeNameDto(t.De, t.En), choice, [.. models]));
        }
        return new TasksResponseDto([.. result]);
    }
}

/// <summary>The app, the task and the model it chose ("provider/model"), or null: automatic.</summary>
public sealed record PurposeModelCall(AiApp App, string Key, string? Model);

/// <summary>PUT /purposes/{key}/model: the app sets the choice for one of its own listed tasks, only to a model it may use for that kind. It widens nothing: every call checks the model again. The history names the app.</summary>
[NoTool("a door for other apps, never a tool")]
public sealed class GatewayChooseModel(PurposeOffer offer, DataSources data, AuditStore audit) : Service<PurposeModelCall, None>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override async ValueTask<Result<None>> Run(Call<PurposeModelCall> c)
    {
        var (app, key, model) = c.In;
        var tasks = PurposeRules.ValidKey(key)
            ? await data.Read.QueryAsync("select kind, model from ai_app_purposes where app_id = $1 and key = $2 and listed", r => (Kind: r.GetString(0), Model: r.IsDBNull(1) ? null : r.GetString(1)), c.Ct, app.Id, key)
            : [];
        if (tasks.Count != 1) return Gw.Fail(new AiFail(404, "unknown_purpose", "Diese App hat keine Aufgabe mit diesem key."));
        var (kind, now) = tasks[0];
        if (model is not null)
        {
            var o = await offer.OfAsync(app, kind, c.Ct);
            if (!o.Models.Any(m => m.Id == model))
                return AiRules.TrySplitModel(model, out var provider, out _) && AiRules.Allows(app.Allowed, model) && o.Unavailable.Contains(provider)
                    && (kind != PurposeRules.Text || Candidates.Released(app.ModelOrder, model))
                    ? Gw.Fail(new AiFail(503, "provider_unavailable", "Der Anbieter ist gerade nicht erreichbar."))
                    : Gw.Fail(new AiFail(403, "model_not_allowed", "Diese App darf dieses Modell für diese Aufgabe nicht benutzen."));
        }
        if (model == now) return new None();
        // the kind again: a new list of tasks may have changed it meanwhile
        var changed = await data.Write.ExecAsync("update ai_app_purposes set model = $4 where app_id = $1 and key = $2 and kind = $3 and listed and model is distinct from $4", c.Ct, app.Id, key, kind, model);
        if (changed > 0) await audit.AddAsync("app:" + app.Name, "ai.app.models", null, app.Name + " " + key + "=" + (model ?? "-"), c.Ct);
        return new None();
    }
}
