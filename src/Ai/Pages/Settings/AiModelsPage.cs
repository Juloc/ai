using Ai.Mcp;
using Ai.Providers;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Pages;

namespace Ai.Settings;

/// <summary>
/// The area "AI and models" of the administration: the card "The AI" (the one switch of the whole AI as a single button, the default model as a choice of the models the providers offer, the reserve for the owner) and the door of the agents.
/// It is a page of its own because a wide screen never shows <c>/settings</c> itself (the list goes on to its first area). Read with <c>ai.read</c>, changed with <c>ai.write</c>.
/// Turning the AI on or raising the reserve loosens, so those go to the service that asks for the proof (AUTH-15).
/// </summary>
// Budget: the card reads the switch (one service) and asks the providers for their models (an Execute service that the list cache answers) (PERF-02).
[Budget(Calls = 3, Trips = 6)]      // the AI card (state, models with the person's stars and last used ones) and the door of the agents (one read of the agents' page: its switch stands here)
[Page(Address, "ai.read", MaxBody = 4096)]
public sealed class AiModelsPage(ReadAiOverview read, ReadModels readModels, SaveAiSettings save, WidenAiSettings widen, ReadMcp readMcp, EnableMcp enableMcp, DisableMcp disableMcp) : Page
{
    public const string Address = "/settings/ai-models";

    private AiOverview? _view;
    private ModelList _models = new([], [], null);
    private bool _canWrite;
    private bool? _mcpOn;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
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
            return door.Ok ? PageResult.Redirect(Address, "mcp.saved") : PageResult.From(door.Error!);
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
        return saved.Ok ? PageResult.Redirect(Address, "providers.saved") : PageResult.From(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("settings.ai_area").Layout("columns");
        if (_view is { } view) page.Add(AiCard(view.Settings));
        if (_mcpOn is { } door) page.Add(DoorCard(door));
    }

    private IComponent AiCard(AiSettingsRow s)
    {
        var items = new List<IComponent> { new Muted("settings.ai_hint"), new Notice(s.Enabled ? "ok" : "warn", new T(s.Enabled ? "overview.ai_on" : "overview.ai_off")) };
        if (!_canWrite) return Boxed("providers.general", items);
        // the one button of the switch, as the door of the agents has it: it says what it does, and turning on is the step that needs the proof (its button is the confirmation)
        items.Add(new ProblemNotice(Form.Value("do") == "ai" ? Form.Problem : null));
        items.Add(new Form(Address, new HiddenField("do", "ai"), new HiddenField("enabled", s.Enabled ? "0" : "1"),
            new El(Tag.Div, new Button(s.Enabled ? "settings.ai_turn_off" : "settings.ai_turn_on", s.Enabled ? ButtonKind.Outline : ButtonKind.Primary) { IconName = "power" }).Class("form-actions")) { Confirms = s.Enabled ? null : "ai.switch" });
        items.Add(new ProblemNotice(Form.Value("do") == "settings" ? Form.Problem : null));
        // no default model yet: say what that means, and offer one; it counts only when the person saves. While the AI is off there are no models to offer, and turning it on comes first
        var suggested = s.DefaultModel is null ? ModelPicker.SuggestDefault(_models.Models, _models.Recent, _models.Favorites) : null;
        if (s is { Enabled: true, DefaultModel: null })
        {
            items.Add(suggested is null
                ? new Notice("warn", new T("overview.no_model"), new Text(" "), new El(Tag.A, new T("chat.no_provider_link")).Set(Attr.Href, "/providers"))
                : new Notice("warn", new T("overview.no_model")));
        }
        items.Add(new Form(Address, new HiddenField("do", "settings"),
            new ModelField(Form, "model", "providers.model", _models, s.DefaultModel ?? suggested ?? "", "providers.model_none", suggested is null ? "providers.model_hint" : "providers.model_suggested"),
            new FormControl("reserve", "providers.reserve", Form, ControlKind.Number, start: s.CodexReservePercent.ToString()).Hint("providers.reserve_hint").Range("0", "100"),
            new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions")) { Confirms = "ai.switch" });
        return Boxed("providers.general", items);
    }

    /// <summary>The door of the agents (user test 12 Dec, finding 35: the switch moved here from /mcp): its state and the same one button, with the same step-up for turning on.</summary>
    private IComponent DoorCard(bool on)
    {
        var items = new List<IComponent> { new Muted("mcp.switch_hint"), new Notice(on ? "ok" : "warn", new T(on ? "mcp.on" : "mcp.off")) };
        if (!_canWrite) return Boxed("mcp.title", items);
        items.Add(new ProblemNotice(Form.Value("do") == "mcp" ? Form.Problem : null));
        items.Add(new Form(Address, new HiddenField("do", "mcp"), new HiddenField("enabled", on ? "0" : "1"),
            new El(Tag.Div, new Button(on ? "mcp.turn_off" : "mcp.turn_on", on ? ButtonKind.Outline : ButtonKind.Primary) { IconName = "power" }).Class("form-actions")) { Confirms = on ? null : McpPage.McpStepUp });
        return Boxed("mcp.title", items);
    }

    /// <summary>A card whose lines, notices and forms keep a distance to each other.</summary>
    private static Card Boxed(string titleKey, List<IComponent> items) => new(titleKey, new El(Tag.Div, [.. items]).Class("stack"));
}
