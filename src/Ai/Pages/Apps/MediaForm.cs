using System.Globalization;
using Base.Core;
using Base.Ui;

namespace Ai.Apps;

/// <summary>The card "pictures and voices" of an app: its limits in pieces and characters, and what it used this month.</summary>
internal static class MediaForm
{
    private const string FormId = "media";

    /// <summary>The input from a post. A number that is not a number becomes -1, which the rules refuse at its field (FORM-02), never a silent default.</summary>
    public static AppMedia Read(Guid id, FormData form)
    {
        long? Limit(string name) => form.Get(name).Trim() is { Length: > 0 } t ? long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1 : null;
        return new AppMedia(id, Limit("imageDay"), Limit("imageMonth"), Limit("speechDay"), Limit("speechMonth"));
    }

    public static IComponent Card(FormState state, AppRow row, bool canWrite)
    {
        var a = row.App;
        var used = new El(Tag.P, new Say(row.MonthImages == 1 ? "apps.media_used.one" : "apps.media_used.other", ("n", row.MonthImages.ToString(CultureInfo.InvariantCulture)))).Class("muted");
        // the intro stands a step further from the first label than the fields from each other (base's "stack l")
        if (!canWrite)
            return new Card("apps.media", new El(Tag.Div, used,
                new El(Tag.Div, Limits("apps.media_read_images", a.ImageDay, a.ImageMonth), Limits("apps.media_read_speech", a.SpeechDayChars, a.SpeechMonthChars)).Class("stack")).Class("stack").Class("l"));

        FormControl Number(string name, string label, string hint, long? value) =>
            new FormControl(name, label, state, ControlKind.Number, start: value?.ToString(CultureInfo.InvariantCulture) ?? "").Hint(hint);
        var speech = new SpeechFold(row, state.Error("speechDay") is not null || state.Error("speechMonth") is not null,
            Number("speechMonth", "apps.speech_month", "apps.speech_month_hint", a.SpeechMonthChars),
            Number("speechDay", "apps.speech_day", "apps.day_hint", a.SpeechDayChars));
        return new Card("apps.media", new El(Tag.Div, used,
            new Form("/apps/" + a.Id, new HiddenField("do", "media"),
                Number("imageMonth", "apps.image_month", "apps.image_month_hint", a.ImageMonth),
                Number("imageDay", "apps.image_day", "apps.day_hint", a.ImageDay),
                speech,
                new ProblemNotice(state.Value("do") == "media" ? state.Problem : null),
                new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions")) { Id = FormId, Confirms = AppPage.AppStepUp }).Class("stack").Class("l"));
    }

    private static IComponent Limits(string key, long? day, long? month) =>
        new El(Tag.P, month is null
            ? new T(key + "_off")
            : new Say(key, ("month", month.Value.ToString(CultureInfo.InvariantCulture)), ("day", day?.ToString(CultureInfo.InvariantCulture) ?? "-"))).Class("muted");

    /// <summary>The fold "voices": its sub line says off, or on with the month limit and what was spoken this month.</summary>
    private sealed class SpeechFold(AppRow row, bool open, params IComponent[] fields) : IComponent
    {
        public void Write(ref Html h)
        {
            var sub = row.App.SpeechMonthChars is { } month
                ? h.Plain("apps.speech_on").Replace("{month}", month.ToString(CultureInfo.InvariantCulture)).Replace("{used}", row.MonthSpeechChars.ToString(CultureInfo.InvariantCulture))
                : h.Plain("apps.speech_off");
            new FoldCard("apps.speech", fields) { SubText = sub, Open = open }.Write(ref h);
        }
    }
}
