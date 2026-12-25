using Ai.Integrations;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;

namespace Ai.Providers;

/// <summary>
/// The providers of the AI (the switch of the whole AI and the default model are on the settings page): one row per provider with its state and its number of models, and one button "Einrichten" that opens the provider's dialog
/// (<see cref="ProviderPage"/>: key, test, on or off) over this page (user test 12 Dec, finding 34).
/// </summary>
// Budget: the page reads one service for the rows and the models of the providers that are on (an Execute service that the list cache answers; its own work is not counted, PERF-02).
[Budget(Calls = 3, Trips = 5)]      // one trip reads the person's stars and last used models with the list; the rows and the model count of each row (user test 12 Dec, finding 34: one row per provider with its state)
[Page("/providers", "ai.read")]
public sealed class ProvidersPage(ReadAiOverview read, ReadModels readModels) : Page
{
    private AiOverview _view = null!;
    private ModelList _models = new([], [], null);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var models = await c.Run(readModels, default);
        if (models.Ok) _models = models.Value;          // the count is for the row only: without it the row says nothing about models
    }

    public override void Define(PageBody page)
    {
        page.Title("providers.title").Layout("narrow stack");
        page.Add(new Muted(new El(Tag.A, new T("providers.settings_link")).Set(Attr.Href, Settings.AiModelsPage.Address)));
        page.Add(new Muted("overview.group.providers_hint"));
        var rows = _view.Providers.Where(static p => p.Id != AiRules.FakeId).Select(p => (IComponent)new ListRow(new Lead("spark"), new T("provider." + p.Id), ProviderState.Sub(p, _models),
            new LinkButton("/providers/" + p.Id, ProviderState.Connected(p) ? "providers.setup" : "providers.connect", ProviderState.Connected(p) ? ButtonKind.Quiet : ButtonKind.Outline) { Dialog = true, Mini = true }));
        page.Add(new Card(null, new RowList(rows)) { Flush = true });
        page.Add(new Muted(new El(Tag.A, new T("providers.models_link")).Set(Attr.Href, "/models")));
    }
}

/// <summary>What a provider's row says: "Verbunden · 12 Modelle", "Verbunden", "Aus" or "Nicht verbunden".</summary>
public static class ProviderState
{
    public static bool Connected(ProviderView p) => p.Enabled && (p.KeySet || p.Id == "codex");

    public static IComponent Sub(ProviderView p, ModelList? models = null)
    {
        if (Connected(p)) return models is null ? new T("providers.row_connected") : new Say("providers.row_on", ("n", models.Models.Count(m => m.Provider == p.Id).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return new T(!p.KeySet && p.Id != "codex" ? "providers.row_nokey" : "providers.row_off");
    }
}

/// <summary>
/// The setup of ONE provider as a dialog over the providers list (decision 483). A provider with a key: paste it and press "Verbinden", which checks it, stores it (encrypted, never shown again) and switches the provider on only when the check is
/// good (<see cref="ConnectProvider"/>); everything else (trusted, a new key, test, off, remove) stands under "Weitere Einstellungen". For the Codex bridge the ChatGPT device sign-in and the self-test of its container.
/// Plain forms to this page; which button was pressed is the field <c>do</c>. "Verbinden", "Test", the sign-in and the self-test call another program, so their results stand on the page as the post left it.
/// </summary>
// Budget: a test or a Codex step calls a provider or the container (Execute services: their own work is not counted); the page reads one service for its look, the models for the count and one for the step (PERF-02).
[Budget(Calls = 3, Trips = 5)]
[Page("/providers/{id}", "ai.read", MaxBody = 4096)]
public sealed class ProviderPage(ReadAiOverview read, ReadModels readModels, SetProviderEnabled setEnabled, EnableProvider enableProvider, ClearProviderKey clearKey, ConnectProvider connect, TestProvider test,
    CodexStartLogin login, CodexCancelLogin cancelLogin, CodexLogout logout, CodexSelfTestNow selfTest, ReadCodexReserve readReserve, SetProviderTrusted setTrusted, EnableProviderTrust enableTrust,
    SetFreeOnly freeOnly, AllowPaidModels allowPaid) : Page
{
    private AiOverview _view = null!;
    private ModelList _models = new([], [], null);
    private string _id = "";
    private (string Id, ProviderTest Result)? _tested;
    private (string Id, Error Error)? _testFailed;
    private ProviderTest? _connectFailed;
    private CodexSelfTestResult? _selfTested;
    private bool _canWrite;
    private ReserveState? _reserve;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        _id = c.Route("id") ?? "";
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        if (!Known()) { c.Fail(Error.NotFound()); return; }
        await Models(c);
        if (_id == "codex" && _view.Providers.Any(p => p.Id == "codex" && p.Enabled))
        {
            var reserve = await c.Run(readReserve, default);
            if (reserve.Ok) _reserve = reserve.Value;
        }
    }

    private async ValueTask Models(PageContext c)
    {
        if (_id == "codex") return;
        var models = await c.Run(readModels, default);
        if (models.Ok) _models = models.Value;          // the count only: without it the state says nothing about models
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("ai.write")) return PageResult.Fail(Error.Forbidden());
        _canWrite = true;
        _id = c.Route("id") ?? "";
        var step = form.Get("do");
        var id = _id;
        switch (step)
        {
            case "connect":
            {
                var done = await c.Run(connect, new ProviderKey(id, form.Get("key")));
                if (!done.Ok) return PageResult.From(done.Error!);
                if (done.Value.Ok) return PageResult.Redirect(Here, "providers.connected");
                _connectFailed = done.Value;          // the dialog stays open and says why; nothing was written
                return await Again(c);
            }
            case "switch":
            {
                var on = form.Get("enabled") == "1";
                var saved = on ? await c.Run(enableProvider, new ProviderSwitch(id, true)) : await c.Run(setEnabled, new ProviderSwitch(id, false));
                return saved.Ok ? PageResult.Redirect(Here, "providers.saved") : PageResult.Again(saved.Error!);
            }
            case "free":
            {
                var on = form.Get("freeOnly") == "1";
                var saved = on ? await c.Run(freeOnly, new ProviderSwitch(id, true)) : await c.Run(allowPaid, new ProviderSwitch(id, false));
                return saved.Ok ? PageResult.Redirect(Here, "providers.saved") : PageResult.Again(saved.Error!);
            }
            case "trust":
            {
                // the mark "trusted with the memory": turning it on loosens (the step that asks for the proof), taking it away narrows
                var on = form.Get("trusted") == "1";
                var saved = on ? await c.Run(enableTrust, new ProviderSwitch(id, true)) : await c.Run(setTrusted, new ProviderSwitch(id, false));
                return saved.Ok ? PageResult.Redirect(Here, "providers.saved") : PageResult.Again(saved.Error!);
            }
            case "key-clear":
            {
                var saved = await c.Run(clearKey, id);
                return saved.Ok ? PageResult.Redirect(Here, "providers.key_cleared") : PageResult.Again(saved.Error!);
            }
            case "test":
            {
                var done = await c.Run(test, id);
                if (done.Ok) _tested = (id, done.Value); else _testFailed = (id, done.Error!);
                return await Again(c);
            }
            case "codex-login": return Redirect(await c.Run(login, default), Here);          // back to this dialog: the address and the code stay in view
            case "codex-cancel": return Redirect(await c.Run(cancelLogin, default), Here);
            case "codex-logout": return Redirect(await c.Run(logout, default), "/providers");
            case "codex-selftest":
            {
                var done = await c.Run(selfTest, default);
                if (done.Ok) _selfTested = done.Value; else _testFailed = ("codex", done.Error!);
                return await Again(c);
            }
            default: return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        }
    }

    private static PageResult Redirect<T>(Result<T> done, string to) =>
        done.Ok ? PageResult.Redirect(to, "providers.saved") : PageResult.Again(done.Error!);

    private async ValueTask<PageResult> Again(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) return PageResult.Fail(result.Error!);
        _view = result.Value;
        if (!Known()) return PageResult.Fail(Error.NotFound());
        await Models(c);
        return PageResult.Render();
    }

    private string Here => "/providers/" + _id;

    private bool Known() => _id != AiRules.FakeId && _view.Providers.Any(p => p.Id == _id);

    public override void Define(PageBody page)
    {
        var p = _view.Providers.First(x => x.Id == _id);
        var body = _id == "codex" ? CodexCard() : KeyCard(p);
        page.Title("provider." + _id).AddDialog(new DialogCard("provider." + _id, "/providers", [body], [], [new LinkButton("/providers", "common.close", ButtonKind.Quiet) { IconName = Ic.X }]));
    }

    /// <summary>Where a person makes a key, on the provider's own page.</summary>
    private static string KeyPage(string id) => id switch
    {
        "openai" => "https://platform.openai.com/api-keys",
        "anthropic" => "https://platform.claude.com/keys/api-keys",
        _ => "https://openrouter.ai/settings/keys",
    };

    private IComponent KeyCard(ProviderView p)
    {
        var connected = p.Enabled && p.KeySet;
        var items = new List<IComponent>();
        if (_connectFailed is { } failed) items.Add(new Notice("warn", new FailedSentence(failed.Code)));
        if (_tested is { } t && t.Id == p.Id) items.Add(t.Result.Ok ? new Notice("ok", new Say("providers.test_ok", ("n", t.Result.Models.ToString()))) : new Notice("warn", new FailedSentence(t.Result.Code)));
        else if (_testFailed is { } f && f.Id == p.Id) items.Add(new ProblemNotice(f.Error));
        if (connected)
        {
            items.Add(new Notice("ok", new Say("providers.connected_state", ("n", _models.Models.Count(m => m.Provider == p.Id).ToString(System.Globalization.CultureInfo.InvariantCulture)))));
            items.Add(new El(Tag.P, new El(Tag.A, new T("providers.see_models")).Set(Attr.Href, "/models")));
        }
        else if (p.KeySet) items.Add(new Notice("", new T("providers.stored_off")));
        if (!_view.Settings.Enabled) items.Add(new Notice("warn", new T("providers.ai_off_notice"), new Text(" "), new El(Tag.A, new T("providers.ai_off_link")).Set(Attr.Href, Settings.AiModelsPage.Address)));
        if (!p.Trusted) items.Add(new Muted("providers.untrusted"));
        if (!connected)
        {
            if (p.Id == "anthropic") items.Add(new Muted("providers.anthropic_note"));
            if (p.Id == "openrouter") items.Add(new Muted("providers.openrouter_note"));
        }
        if (!_canWrite) return new El(Tag.Div, [.. items]).Class("stack");

        if (!connected)
        {
            items.Add(new El(Tag.Div, new LinkButton(KeyPage(p.Id), "providers.key_create", ButtonKind.Outline) { IconName = Ic.External, NewTab = true }).Class("cluster"));
            // the step is the pressed button's own "do" (a hidden "do" would come first in the form and win, found 13 Dec)
            items.Add(new Form(Here,
                new ProblemNotice(Form.Value("do") == "connect" ? Form.Problem : null),
                new FormControl("key", "providers.key", Form, ControlKind.Password, maxLength: 300).Hint(p.KeySet ? "providers.key_kept" : "providers.key_hint").Hints("off").NoEcho(),
                new El(Tag.Div, new Button("providers.connect") { IconName = Ic.Bolt, Name = "do", Value = "connect" }).Class("cluster").Class("end")) { Confirms = "ai.key" });
        }
        else if (p.Id == "openrouter")
        {
            items.Add(new Form(Here, new HiddenField("do", "free"),
                new FormSwitch("freeOnly", "providers.free_only", Form, p.FreeOnly, "providers.free_only_hint"),
                new El(Tag.Div, new Button("common.save", ButtonKind.Outline) { IconName = Ic.Check }).Class("cluster").Class("end")) { Confirms = "ai.provider" });
        }

        if (p.KeySet || connected) items.Add(new FoldCard("providers.more", new El(Tag.Div, [.. More(p)]).Class("stack")));
        return new El(Tag.Div, [.. items]).Class("stack");
    }

    /// <summary>"Weitere Einstellungen": trusted with the memory, a new key (checked like the first one), test, off, remove.</summary>
    private IEnumerable<IComponent> More(ProviderView p)
    {
        yield return TrustForm(p);
        if (p.Enabled)
        {
            yield return new Form(Here,
                new FormControl("key", "providers.new_key", Form, ControlKind.Password, maxLength: 300).Hint("providers.new_key_hint").Hints("off").NoEcho(),
                new El(Tag.Div, new Button("providers.new_key_save", ButtonKind.Outline) { IconName = Ic.Key, Name = "do", Value = "connect" }).Class("cluster").Class("end")) { Confirms = "ai.key" };
        }
        yield return new Form(Here,
            new El(Tag.Div,
                new Button("providers.test", ButtonKind.Outline) { IconName = Ic.Bolt, Name = "do", Value = "test" },
                p.Enabled ? new Button("providers.turn_off", ButtonKind.Outline) { IconName = "power", Name = "do", Value = "switch" } : new Text("")).Class("cluster").Class("end"));
        yield return new Form(Here,
            new El(Tag.Div, new Button("providers.key_clear", ButtonKind.QuietDanger) { IconName = Ic.Trash, Name = "do", Value = "key-clear" }).Class("cluster").Class("end")) { Confirms = "ai.key" };
    }

    /// <summary>
    /// The switch "Vertraut (bekommt dein Gedächtnis)" (docs/MEMORY-PLAN.md): only a provider marked here gets the lines a person asked the AI to remember. Its own form and button, like the other steps of this dialog; turning it on is a step with a
    /// step-up (the button is the confirmation), taking it away needs none.
    /// </summary>
    private IComponent TrustForm(ProviderView p) =>
        new Form(Here, new HiddenField("do", "trust"), new FormSwitch("trusted", "providers.trusted", Form, p.MemoryTrusted, "providers.trusted_hint"),
            new El(Tag.Div, new Button("common.save", ButtonKind.Outline) { IconName = Ic.Check }).Class("cluster").Class("end")) { Confirms = "ai.provider" };

    private IComponent CodexCard()
    {
        var p = _view.Providers.First(x => x.Id == "codex");
        var codex = _view.Codex;
        var items = new List<IComponent> { new Muted("providers.codex_intro") };
        if (_tested is { Id: "codex" } t) items.Add(t.Result.Ok ? new Notice("ok", new Say("providers.test_ok", ("n", t.Result.Models.ToString()))) : new Notice("warn", new FailedSentence(t.Result.Code)));
        else if (_testFailed is { Id: "codex" } f) items.Add(new ProblemNotice(f.Error));
        items.Add(new Notice(codex.SidecarReachable ? "ok" : "warn", codex.SidecarReachable ? new Say("providers.codex_container", ("version", codex.SidecarVersion ?? "?")) : new T("providers.codex_unreachable")));
        var last = _selfTested ?? codex.SelfTest;
        items.Add(last is null ? new Notice("", new T("providers.selftest_none")) : last.Ok ? new Notice("ok", new T("providers.selftest_green")) : new Notice("warn", new Say("providers.selftest_red", ("failed", string.Join(", ", last.Failed)))));
        if (_reserve is { Plan: { } plan } rs)
        {
            foreach (var w in plan.Windows) items.Add(new Notice(w.UsedPercent >= rs.Percent ? "warn" : "ok", new Say("providers.plan_window", ("used", Math.Round(w.UsedPercent).ToString("0")), ("mark", rs.Percent.ToString()), ("minutes", (w.Minutes ?? 0).ToString()))));
            if (rs.StopUntil is not null) items.Add(new Notice("warn", new T("providers.reserve_active")));
        }
        var login = codex.Login;
        if (login.State is "starting" or "waiting")
            items.Add(new Notice("", login.Url is null ? new T("providers.login_starting") : new Say("providers.login_waiting", ("url", login.Url), ("code", login.Code ?? "?"))));
        else if (login.State is "failed" or "expired" or "cancelled") items.Add(new Notice("warn", new Say("providers.login_ended", ("state", login.State))));
        if (!_canWrite) return new El(Tag.Div, [.. items]).Class("stack");
        items.Add(new Form(Here, new HiddenField("do", "switch"), new HiddenField("enabled", p.Enabled ? "0" : "1"), new El(Tag.Div, new Button(p.Enabled ? "providers.turn_off" : "providers.turn_on", p.Enabled ? ButtonKind.Outline : ButtonKind.Primary) { IconName = "power" }).Class("cluster").Class("end")) { Confirms = "ai.provider" });
        items.Add(new FoldCard("providers.more", TrustForm(p)));
        items.Add(new Form(Here,
            new El(Tag.Div,
                new Button("providers.login") { IconName = Ic.Key, Name = "do", Value = "codex-login" },
                new Button("providers.selftest", ButtonKind.Outline) { IconName = Ic.Activity, Name = "do", Value = "codex-selftest" },
                new Button("providers.test", ButtonKind.Outline) { IconName = Ic.Bolt, Name = "do", Value = "test" },
                login.State is "starting" or "waiting" ? new Button("providers.login_cancel", ButtonKind.Quiet) { IconName = Ic.X, Name = "do", Value = "codex-cancel" } : new Text(""),
                new Button("providers.logout", ButtonKind.QuietDanger) { IconName = Ic.Logout, Name = "do", Value = "codex-logout" }).Class("cluster").Class("end")));
        return new El(Tag.Div, [.. items]).Class("stack");
    }
}

/// <summary>One plain sentence why a check of a provider failed; a code with no sentence of its own says "it did not answer as it should" with the code.</summary>
public sealed class FailedSentence(string? code) : IComponent
{
    public void Write(ref Html h)
    {
        if (code is not null && h.Texts.TryGet("providers.fail." + code, out _)) h.T("providers.fail." + code);
        else h.T("providers.fail.other", "code", code ?? "?");
    }
}
