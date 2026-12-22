using System.Text.RegularExpressions;
using Base.Data;

namespace Ai;

/// <summary>The shape of a task an app reports (a "purpose"): its key, its kind and its names, and what a call may name.</summary>
public static partial class PurposeRules
{
    public const int Max = 20;
    public const int MaxNameLength = 60;
    public const string Text = "text", Speech = "speech", Image = "image";

    [GeneratedRegex(@"\A[a-z][a-z0-9._-]{0,39}\z")]
    private static partial Regex Key();

    public static bool ValidKey(string? key) => key is not null && Key().IsMatch(key);
    public static bool ValidKind(string? kind) => kind is Text or Speech or Image;
    public static bool ValidName(string? name) => name is { Length: >= 1 and <= MaxNameLength } && !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl);
}

/// <summary>The model the administrator chose for a task of an app, read in the calls.</summary>
public sealed class PurposeStore(DataSources data)
{
    /// <summary>
    /// What a call that names <paramref name="purpose"/> gets: the chosen model, or null (no purpose, no choice, unknown or of another kind: as if none was sent). A purpose of the wrong shape is refused.
    /// No purpose sent: no statement. The caller still checks everything about the model.
    /// </summary>
    public async Task<(string? Model, AiFail? Fail)> ChoiceAsync(Guid appId, string? purpose, string kind, CancellationToken ct)
    {
        if (purpose is null) return (null, null);
        if (!PurposeRules.ValidKey(purpose)) return (null, new AiFail(400, "bad_request", "purpose hat die Form eines key der Aufgaben (a-z, 0-9, Punkt, _ und -, höchstens 40 Zeichen)."));
        var rows = await data.Read.QueryAsync("select model from ai_app_purposes where app_id = $1 and key = $2 and kind = $3 and listed and model is not null", r => r.GetString(0), ct, appId, purpose, kind);
        return (rows.Count == 1 ? rows[0] : null, null);
    }
}
