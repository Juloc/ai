using System.Globalization;
using Base.Core;
using Base.Ui;

namespace Ai.Apps;

/// <summary>The form of an app, shared by "new" and "change": its fields, how a post is read, and the card that shows a key once.</summary>
internal static class AppForm
{
    public static readonly CheckRow[] ScopeRows = [.. AiRules.OfferedScopes.Select(s => new CheckRow(s, "scope." + s))];

    private static long? Num(string s) => long.TryParse(s.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>The input from a post. A number that is not a number becomes -1, which the rules refuse by name (FORM-02), not a silent default.</summary>
    public static AppInput Read(FormData form)
    {
        long? Limit(string name) => form.Get(name).Trim() is { Length: > 0 } t ? Num(t) ?? -1 : null;
        var allowed = form.Get("allowed").Split(['\n', '\r', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var rate = Num(form.Get("rate")) is { } r ? (int)Math.Min(r, int.MaxValue) : -1;
        return new AppInput(form.Get("name").Trim(), allowed, Limit("daily"), Limit("monthly"), rate, form.Get("files") == "1", [.. CheckList.Read(form, "scopes", ScopeRows)], form.Get("sensitive") == "1", form.Get("fallback").Trim());
    }

    /// <summary>When the list of allowed models is wrong, a note that names the line and the entry (the field's own message cannot carry them).</summary>
    private static IComponent AllowedProblem(FormState form) =>
        form.Error("allowed") is not null && AiRules.FirstBadAllowedLine(form.Value("allowed"), form.Value("sensitive") == "1") is { } bad
            ? new Notice("warn", new Say("apps.allowed_line", ("line", bad.Line.ToString(CultureInfo.InvariantCulture)), ("entry", bad.Entry)))
            : new Text("");

    private static readonly string[] MoreFields = ["daily", "monthly", "rate", "files", "scopes", "sensitive", "fallback"];

    /// <summary>The name and the allowed models (both needed), then everything else (budgets, rate, pictures, scopes, money/health, fallback) in one closed fold "More settings" (user test 12 Dec, finding 33); it starts open when one of its fields has an error after a post, so the error is seen.</summary>
    public static IComponent[] Fields(FormState form, AiApp? a) =>
    [
        new FormControl("name", "apps.name", form, maxLength: AiRules.MaxNameLength, start: a?.Name ?? "").Required().Hints("off").Raw(),
        // the allowed models are needed (an app without one gets nothing), so they stand open beside the name, not in the fold
        AllowedProblem(form),
        new FormControl("allowed", "apps.allowed", form, ControlKind.Multiline, maxLength: 2000, start: a is null ? "" : string.Join('\n', a.Allowed)).Required().Hint("apps.allowed_hint").Hints("off").Raw(),
        new FoldCard("apps.more",
            new FormControl("daily", "apps.daily", form, ControlKind.Number, start: a?.DailyTokens?.ToString() ?? "").Hint("apps.limit_hint"),
            new FormControl("monthly", "apps.monthly", form, ControlKind.Number, start: a is null ? ConnectAiKeys.DefaultMonthlyTokens.ToString(CultureInfo.InvariantCulture) : a.MonthlyTokens?.ToString() ?? "").Hint("apps.limit_hint"),
            new FormControl("rate", "apps.rate", form, ControlKind.Number, start: (a?.RatePerMinute ?? 30).ToString()).Range("1", AiRules.MaxRatePerMinute.ToString()),
            new FormSwitch("files", "apps.files", form, a?.AllowFiles ?? false, "apps.files_hint"),
            new CheckList("scopes", "apps.scopes", form, [.. ScopeRows.Select(r => r with { On = a?.Scopes.Contains(r.Value) ?? r.Value == "ai" })]),
            new FormSwitch("sensitive", "apps.sensitive", form, a?.Sensitive ?? false, "apps.sensitive_hint"),
            new FormControl("fallback", "apps.fallback", form, maxLength: 200, start: a?.FallbackModel ?? "").Hint("apps.fallback_hint").Hints("off").Raw()) { Open = MoreFields.Any(f => form.Error(f) is not null) },
    ];
}
