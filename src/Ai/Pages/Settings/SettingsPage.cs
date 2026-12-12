using Ai.Mcp;
using Ai.Providers;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Pages;

namespace Ai.Settings;

/// <summary>
/// The settings of the app (UI-12: one page in the app's own shell; the providers and the people stand under it, and every page under it goes back here): the card "The AI" on top (the one switch of the whole AI as a single button, the default model as a choice of the models the providers offer, the reserve for the owner), then the base's appearance card (light or dark, colour,
/// language). The account, the people, the installation and the central sign-in are pages of the base. Any signed-in person may change their own look; the card of the AI is for whoever may read the AI (and change it with <c>ai.write</c>).
/// Turning the AI on or raising the reserve loosens, so those go to the service that asks for the proof (AUTH-15), as before on the providers page.
/// </summary>
// Budget: the card reads the switch (one service) and asks the providers for their models (an Execute service that the list cache answers); the appearance card reads nothing (PERF-02).
[Budget(Calls = 3, Trips = 5)]      // the AI card (state, models), the door of the agents (one read of the agents' page: its switch moved here) and the person's appearance (user test 12 Dec)
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage(ReadAiOverview read, ReadModels readModels, SaveAiSettings save, WidenAiSettings widen, ReadMcp readMcp, EnableMcp enableMcp, DisableMcp disableMcp) : Page
{
    private Caller _caller = null!;
    private AiOverview? _view;
    private ModelList _models = new([], [], null);
    private bool _canWrite;
    private bool? _mcpOn;

    public override async ValueTask Load(PageContext c)
    {
        _caller = c.Caller!;
        _canWrite = c.Allows("ai.write");
        if (!c.Allows("ai.read")) return;
        var result = await c.Run(read, default);
        if (result.Ok) _view = result.Value;
        var models = await c.Run(readModels, default);
        if (models.Ok) _models = models.Value;          // the models are for the choice only: without them the choice holds the current model and "none"
        var door = await c.Run(readMcp, new McpListRequest());
        if (door.Ok) _mcpOn = door.Value.Enabled;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("ai.write")) return PageResult.Fail(Error.Forbidden());
        _canWrite = true;
        if (form.Get("do") == "mcp")
        {
            // the door of the agents: one button, turning on is the step that asks for the proof (AUTH-15)
            var door = form.Get("enabled") == "1" ? await c.Run(enableMcp, default) : await c.Run(disableMcp, default);
            return door.Ok ? PageResult.Redirect("/settings", "mcp.saved") : PageResult.From(door.Error!);
        }
        var now = await c.Run(read, default);
        if (!now.Ok) return PageResult.From(now.Error!);
        _view = now.Value;
        var s = now.Value.Settings;
        // two steps: the one button of the switch (only "enabled" changes), and the card of model and reserve (only those change)
        var input = form.Get("do") switch
        {
            "ai" => new AiSettingsInput(form.Get("enabled") == "1", s.DefaultModel, s.CodexReservePercent),
            "settings" => new AiSettingsInput(s.Enabled, form.Get("model").Trim(), int.TryParse(form.Get("reserve"), out var rp) ? rp : -1),
            _ => null,
        };
        if (input is null) return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        // switching the AI on or raising the reserve loosens: that goes to the service that asks for the proof
        var loosens = !s.Enabled && input.Enabled || input.CodexReservePercent > s.CodexReservePercent;
        var saved = loosens ? await c.Run(widen, input) : await c.Run(save, input);
        return saved.Ok ? PageResult.Redirect("/settings", "providers.saved") : PageResult.From(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("columns");
        if (_view is { } view) page.Add(AiCard(view.Settings));
        if (_mcpOn is { } door) page.Add(DoorCard(door));
        page.Add(new SettingsAreas { Parent = "/settings" });          // the pages under the settings: the providers and the people (decision 488)
        page.Add(new SettingsAreas());          // the areas as sections: personal first, then Administration (UI-12)
        page.Add(AppearanceCard.For(_caller, Form, "/settings"));
    }

    private IComponent AiCard(AiSettingsRow s)
    {
        var items = new List<IComponent> { new Muted("settings.ai_hint"), new Notice(s.Enabled ? "ok" : "warn", new T(s.Enabled ? "overview.ai_on" : "overview.ai_off")) };
        if (!_canWrite) return new Card("providers.general", [.. items]);
        // the one button of the switch, as the door of the agents has it: it says what it does, and turning on is the step that needs the proof (its button is the confirmation)
        items.Add(new ProblemNotice(Form.Value("do") == "ai" ? Form.Problem : null));
        items.Add(new Form("/settings", new HiddenField("do", "ai"), new HiddenField("enabled", s.Enabled ? "0" : "1"),
            new El(Tag.Div, new Button(s.Enabled ? "settings.ai_turn_off" : "settings.ai_turn_on", s.Enabled ? ButtonKind.Outline : ButtonKind.Primary) { IconName = "power" }).Class("form-actions")) { Confirms = s.Enabled ? null : "ai.switch" });
        items.Add(new ProblemNotice(Form.Value("do") == "settings" ? Form.Problem : null));
        items.Add(new Form("/settings", new HiddenField("do", "settings"),
            new FormSelect("model", "providers.model", Form, ModelChoices(s.DefaultModel), s.DefaultModel ?? "").Hint("providers.model_hint"),
            new FormControl("reserve", "providers.reserve", Form, ControlKind.Number, start: s.CodexReservePercent.ToString()).Hint("providers.reserve_hint").Range("0", "100"),
            new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions")) { Confirms = "ai.switch" });
        return new Card("providers.general", [.. items]);
    }

    /// <summary>The door of the agents (user test 12 Dec, finding 35: the switch moved here from /mcp): its state and the same one button, with the same step-up for turning on.</summary>
    private IComponent DoorCard(bool on)
    {
        var items = new List<IComponent> { new Muted("mcp.switch_hint"), new Notice(on ? "ok" : "warn", new T(on ? "mcp.on" : "mcp.off")) };
        if (!_canWrite) return new Card("mcp.title", [.. items]);
        items.Add(new ProblemNotice(Form.Value("do") == "mcp" ? Form.Problem : null));
        items.Add(new Form("/settings", new HiddenField("do", "mcp"), new HiddenField("enabled", on ? "0" : "1"),
            new El(Tag.Div, new Button(on ? "mcp.turn_off" : "mcp.turn_on", on ? ButtonKind.Outline : ButtonKind.Primary) { IconName = "power" }).Class("form-actions")) { Confirms = on ? null : McpPage.McpStepUp });
        return new Card("mcp.title", [.. items]);
    }

    /// <summary>"None" and every model the providers offer (the current default too when its provider is off, so saving the card never drops it silently).</summary>
    private Choice[] ModelChoices(string? current)
    {
        var ids = _models.Models.Select(m => m.Id).ToList();
        if (!string.IsNullOrEmpty(current) && !ids.Contains(current)) ids.Insert(0, current);
        return [new("", "providers.model_none"), .. ids.Select(id => new Choice(id, "providers.model", Text: id))];
    }
}
