using Base.Core;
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
