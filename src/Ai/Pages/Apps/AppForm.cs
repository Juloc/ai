using System.Globalization;
using Base.Core;
using Base.Ui;

namespace Ai.Apps;

/// <summary>The form of an app, shared by "new" and "change": its fields, how a post is read, and the card that shows a key once.</summary>
internal static class AppForm
{
    public static readonly CheckRow[] ScopeRows = [.. AiRules.Scopes.Select(s => new CheckRow(s, "scope." + s))];

    private static long? Num(string s) => long.TryParse(s.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    /// <summary>The input from a post. A number that is not a number becomes -1, which the rules refuse by name (FORM-02), not a silent default.</summary>
    public static AppInput Read(FormData form)
    {
        long? Limit(string name) => form.Get(name).Trim() is { Length: > 0 } t ? Num(t) ?? -1 : null;
        var allowed = form.Get("allowed").Split(['\n', '\r', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var rate = Num(form.Get("rate")) is { } r ? (int)Math.Min(r, int.MaxValue) : -1;
        return new AppInput(form.Get("name").Trim(), allowed, Limit("daily"), Limit("monthly"), rate, form.Get("files") == "1", [.. CheckList.Read(form, "scopes", ScopeRows)], form.Get("sensitive") == "1", form.Get("fallback").Trim());
    }

    /// <summary>The cards of the form, in the order of the design: the name, the budget, the models (the allowed ones as chips, then the list to change), then the switches and what the key may do.</summary>
    public static IComponent[] Cards(FormState form, AiApp? a)
    {
        var models = new List<IComponent>();
        if (a is { Allowed.Length: > 0 }) models.Add(new ChipRow([.. a.Allowed.Select(m => new ChipLink("/models", m)), new ChipLink("/models", null, "apps.add_model", add: true)]));
        models.Add(new FormControl("allowed", "apps.allowed", form, ControlKind.Multiline, maxLength: 2000, start: a is null ? "" : string.Join('\n', a.Allowed)).Hint("apps.allowed_hint").Hints("off").Raw());
        models.Add(new FormControl("fallback", "apps.fallback", form, maxLength: 200, start: a?.FallbackModel ?? "").Hint("apps.fallback_hint").Hints("off").Raw());
        return
        [
            new Card(null, new FormControl("name", "apps.name", form, maxLength: AiRules.MaxNameLength, start: a?.Name ?? "").Required().Hints("off").Raw()),
            new Card("apps.budget",
                new FormControl("daily", "apps.daily", form, ControlKind.Number, start: a?.DailyTokens?.ToString() ?? "").Hint("apps.limit_hint"),
                new FormControl("monthly", "apps.monthly", form, ControlKind.Number, start: a?.MonthlyTokens?.ToString() ?? "").Hint("apps.limit_hint"),
                new FormControl("rate", "apps.rate", form, ControlKind.Number, start: (a?.RatePerMinute ?? 30).ToString()).Range("1", AiRules.MaxRatePerMinute.ToString())),
            new Card("apps.models", [.. models]),
            new Card(null,
                new FormSwitch("files", "apps.files", form, a?.AllowFiles ?? false, "apps.files_hint"),
                new FormSwitch("sensitive", "apps.sensitive", form, a?.Sensitive ?? false, "apps.sensitive_hint"),
                new CheckList("scopes", "apps.scopes", form, [.. ScopeRows.Select(r => r with { On = a?.Scopes.Contains(r.Value) ?? r.Value == "ai" })])),
        ];
    }
}
