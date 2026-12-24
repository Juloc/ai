using Base.Data;

namespace Ai;

/// <summary>What a person marked in the model choice: the favourites (a star, table ai_model_favorites) and the models of their last chats. Every statement names the person (DATA-03).</summary>
public sealed class ModelMarkStore(DataSources data)
{
    public const int MaxFavorites = 50;

    private const string Sql = """
        (select 'f' as kind, model, created_at as at from ai_model_favorites where user_id = $1)
        union all
        (select 'r', model, max(updated_at) from chat_conversations where user_id = $1 and model <> '' and deleted_at is null group by model order by 3 desc limit 8)
        """;

    public async Task<(IReadOnlyList<string> Favorites, IReadOnlyList<string> Recent)> ReadAsync(Guid user, CancellationToken ct)
    {
        var rows = await data.Read.QueryAsync(Sql, r => (Kind: r.GetString(0), Model: r.GetString(1), At: r.GetFieldValue<DateTimeOffset>(2)), ct, user);
        return ([.. rows.Where(r => r.Kind == "f").OrderBy(r => r.At).Select(r => r.Model)], [.. rows.Where(r => r.Kind == "r").OrderByDescending(r => r.At).Select(r => r.Model)]);
    }
}
