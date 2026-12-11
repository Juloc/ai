using Ai.Integrations;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;

namespace Ai.Providers;

/// <summary>
/// The settings of the AI: the switch and the default model, and one card per provider: switch, key (stored encrypted, never shown again), test; for the Codex bridge the ChatGPT device sign-in and the self-test of its container.
/// Plain forms to this page; which button was pressed is the field <c>do</c>. "Test", the sign-in and the self-test call another program, so their results stand on the page as the post left it. Saving a key is a step with a
/// step-up (AUTH-15): the pipeline leads to the confirm page and back.
/// </summary>
// Budget: a test or a Codex step calls a provider or the container (Execute services: their own work is not counted); the page reads one service for its look and one for the step (PERF-02).
[Budget(Calls = 3, Trips = 3)]
[Page("/providers", "ai.read", MaxBody = 4096)]
public sealed class ProvidersPage(ReadAiOverview read, SaveAiSettings saveSettings, WidenAiSettings widenSettings, SetProviderEnabled setEnabled, EnableProvider enableProvider, SetProviderKey setKey, ClearProviderKey clearKey, TestProvider test,
    CodexStartLogin login, CodexCancelLogin cancelLogin, CodexLogout logout, CodexSelfTestNow selfTest, ReadCodexReserve readReserve) : Page
{
    private AiOverview _view = null!;
    private (string Id, ProviderTest Result)? _tested;
    private (string Id, Error Error)? _testFailed;
    private CodexSelfTestResult? _selfTested;
    private bool _canWrite;
    private ReserveState? _reserve;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows("ai.write");
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        if (_view.Providers.Any(p => p.Id == "codex" && p.Enabled))
        {
            var reserve = await c.Run(readReserve, default);
            if (reserve.Ok) _reserve = reserve.Value;
        }
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!c.Allows("ai.write")) return PageResult.Fail(Error.Forbidden());
        _canWrite = true;
        var step = form.Get("do");
        var id = form.Get("provider");
        switch (step)
        {
            case "settings":
            {
                var input = new AiSettingsInput(form.Get("enabled") == "1", form.Get("model").Trim(), int.TryParse(form.Get("reserve"), out var rp) ? rp : -1);
                var now = await c.Run(read, default);
                if (!now.Ok) return PageResult.From(now.Error!);
                // switching the AI on or raising the reserve loosens: that goes to the service that asks for the proof
                var loosens = !now.Value.Settings.Enabled && input.Enabled || input.CodexReservePercent > now.Value.Settings.CodexReservePercent;
                var saved = loosens ? await c.Run(widenSettings, input) : await c.Run(saveSettings, input);
                return saved.Ok ? PageResult.Redirect("/providers", "providers.saved") : PageResult.From(saved.Error!);
            }
            case "switch":
            {
                var on = form.Get("enabled") == "1";
                var saved = on ? await c.Run(enableProvider, new ProviderSwitch(id, true)) : await c.Run(setEnabled, new ProviderSwitch(id, false));
                return saved.Ok ? PageResult.Redirect("/providers", "providers.saved") : PageResult.Again(saved.Error!);
            }
            case "key":
            {
                var saved = await c.Run(setKey, new ProviderKey(id, form.Get("key")));
                return saved.Ok ? PageResult.Redirect("/providers", "providers.key_saved") : PageResult.From(saved.Error!);
            }
            case "key-clear":
            {
                var saved = await c.Run(clearKey, id);
                return saved.Ok ? PageResult.Redirect("/providers", "providers.key_cleared") : PageResult.Again(saved.Error!);
            }
            case "test":
            {
                var done = await c.Run(test, id);
                if (done.Ok) _tested = (id, done.Value); else _testFailed = (id, done.Error!);
                return await Again(c);
            }
            case "codex-login": return await Redirect(c, await c.Run(login, default));
            case "codex-cancel": return await Redirect(c, await c.Run(cancelLogin, default));
            case "codex-logout": return await Redirect(c, await c.Run(logout, default));
            case "codex-selftest":
            {
                var done = await c.Run(selfTest, default);
                if (done.Ok) _selfTested = done.Value; else _testFailed = ("codex", done.Error!);
                return await Again(c);
            }
            default: return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        }
    }

    private static ValueTask<PageResult> Redirect<T>(PageContext c, Result<T> done) =>
        ValueTask.FromResult(done.Ok ? PageResult.Redirect("/providers", "providers.saved") : PageResult.Again(done.Error!));

    private async ValueTask<PageResult> Again(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) return PageResult.Fail(result.Error!);
        _view = result.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("providers.title").Layout("narrow stack");
        page.Add(new Card("providers.general",
            new Muted("providers.general_hint"),
            new ProblemNotice(Form.Value("do") == "settings" ? Form.Problem : null),
            new Form("/providers",
                new HiddenField("do", "settings"),
                new FormSwitch("enabled", "providers.enabled", Form, _view.Settings.Enabled, "providers.enabled_hint"),
                new FormControl("model", "providers.model", Form, maxLength: 200, start: _view.Settings.DefaultModel ?? "").Hint("providers.model_hint").Hints("off").Raw(),
                new FormControl("reserve", "providers.reserve", Form, ControlKind.Number, start: _view.Settings.CodexReservePercent.ToString()).Hint("providers.reserve_hint").Range("0", "100"),
                _canWrite ? new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions") : new Text("")) { Confirms = "ai.switch" }));
        foreach (var p in _view.Providers) if (p.Id != "codex" && p.Id != AiRules.FakeId) page.Add(KeyCard(p));
        page.Add(CodexCard());
        page.Add(new El(Tag.P, new El(Tag.A, new T("providers.models_link")).Set(Attr.Href, "/models")).Class("muted"));
    }

    private IComponent KeyCard(ProviderView p)
    {
        IComponent result = new Text("");
        if (_tested is { } t && t.Id == p.Id) result = t.Result.Ok ? new Notice("ok", new Say("providers.test_ok", ("n", t.Result.Models.ToString()))) : new Notice("warn", new Say("providers.test_failed", ("code", t.Result.Code ?? "?")));
        else if (_testFailed is { } f && f.Id == p.Id) result = new ProblemNotice(f.Error);
        var items = new List<IComponent>
        {
            new Muted("providers.key_intro"),
            p.Trusted ? new Text("") : new Notice("warn", new T("providers.untrusted")),
            new Notice(p.KeySet ? "ok" : "", new T(p.KeySet ? "providers.key_set" : "providers.key_none")),
            result,
        };
        if (!_canWrite) return new Card("provider." + p.Id, [.. items]);
        items.Add(new Form("/providers", new HiddenField("do", "switch"), new HiddenField("provider", p.Id), new FormSwitch("enabled", "providers.on", Form, p.Enabled), new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions")) { Confirms = "ai.provider" });
        items.Add(new Form("/providers", new HiddenField("do", "key"), new HiddenField("provider", p.Id),
            new FormControl("key", "providers.key", Form, ControlKind.Password, maxLength: 300).Hint(p.KeySet ? "providers.key_kept" : "providers.key_hint").Hints("off").NoEcho(),
            new El(Tag.Div,
                new Button("providers.key_save") { IconName = Ic.Check },
                new Button("providers.test", ButtonKind.Outline) { IconName = Ic.Bolt, Name = "do", Value = "test" },
                p.KeySet ? new Button("providers.key_clear", ButtonKind.QuietDanger) { IconName = Ic.Trash, Name = "do", Value = "key-clear" } : new Text("")).Class("form-actions").Class("reverse")) { Confirms = "ai.key" });
        return new Card("provider." + p.Id, [.. items]);
    }

    private IComponent CodexCard()
    {
        var p = _view.Providers.First(x => x.Id == "codex");
        var codex = _view.Codex;
        var items = new List<IComponent> { new Muted("providers.codex_intro") };
        if (_testFailed is { Id: "codex" } f) items.Add(new ProblemNotice(f.Error));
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
        if (!_canWrite) return new Card("provider.codex", [.. items]);
        items.Add(new Form("/providers", new HiddenField("do", "switch"), new HiddenField("provider", "codex"), new FormSwitch("enabled", "providers.on", Form, p.Enabled), new El(Tag.Div, new Button("common.save") { IconName = Ic.Check }).Class("form-actions")) { Confirms = "ai.provider" });
        items.Add(new Form("/providers", new HiddenField("provider", "codex"),
            new El(Tag.Div,
                new Button("providers.login") { IconName = Ic.Key, Name = "do", Value = "codex-login" },
                new Button("providers.selftest", ButtonKind.Outline) { IconName = Ic.Activity, Name = "do", Value = "codex-selftest" },
                new Button("providers.test", ButtonKind.Outline) { IconName = Ic.Bolt, Name = "do", Value = "test" },
                login.State is "starting" or "waiting" ? new Button("providers.login_cancel", ButtonKind.Quiet) { IconName = Ic.X, Name = "do", Value = "codex-cancel" } : new Text(""),
                new Button("providers.logout", ButtonKind.QuietDanger) { IconName = Ic.Logout, Name = "do", Value = "codex-logout" }).Class("form-actions").Class("ag-actions")));
        return new Card("provider.codex", [.. items]);
    }
}
