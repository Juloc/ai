using Base.Core;
using Base.Service;

namespace Ai;

/// <summary>Model ("provider/model") and whether it shall be a favourite.</summary>
public sealed record ModelFavorite(string Model, bool On);

/// <summary>
/// Marks a model with a star, or takes the star away, for the person who asks and nobody else (every statement names them, DATA-03). At most <see cref="ModelMarkStore.MaxFavorites"/>. Permission <c>ai.chat</c>.
/// </summary>
[NoTool("it changes a person's own choices in the app's lists, nothing to ask a model for")]
public sealed class SetModelFavorite : Service<ModelFavorite, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.chat");

    protected override Error? Validate(ModelFavorite input)
    {
        var v = new Validator();
        if (input.Model.Length > 200 || !AiRules.TrySplitModel(input.Model, out _, out _)) v.Fail("model", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<ModelFavorite> c)
    {
        if (!c.In.On) await c.Tx.ExecAsync("delete from ai_model_favorites where user_id = $1 and model = $2", c.Ct, c.UserId, c.In.Model);
        else
        {
            var count = (await c.Tx.QueryAsync("select count(*) from ai_model_favorites where user_id = $1 and model <> $2", r => r.GetInt64(0), c.Ct, c.UserId, c.In.Model))[0];
            if (count >= ModelMarkStore.MaxFavorites) return Error.Conflict("too_many_favorites", "There are too many favourites.");
            await c.Tx.ExecAsync("insert into ai_model_favorites (user_id, model) values ($1, $2) on conflict (user_id, model) do nothing", c.Ct, c.UserId, c.In.Model);
        }
        return new None();
    }
}
