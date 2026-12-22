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
