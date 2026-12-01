using Base.Core;
using Base.Service;
using Base.Ui;

namespace Ai.Connect;

/// <summary>
/// STOPGAP until base 1.1's granting half (CODE-07, C-14). The consent page of the connect protocol (ported from JulOS, GET and POST /connect): the owner's centre sends the browser here to ask for a key with the scope apps.manage.
/// The page shows the asking app's ORIGIN large (punycode: a look-alike letter shows as xn--...) and the WHOLE return address under it; the name is only the app's claim. It needs the session and the permission ai.write; without a
/// fresh proof of the last minutes it shows only the way to confirm. A post is one of two buttons (<c>do</c>): "deny" (back to the app with access_denied) or "link" (the service <see cref="LinkApp"/>, which uses the proof up and
/// checks everything again: the fields come from the browser, not from the first request). The answer is a page with the link back to the app (the content policy forbids a form to answer with a redirect to another origin; the base has
/// no page result for that). Nothing is fetched from the asking app. The keys never pass through the browser: the app's server fetches them with the code.
/// </summary>
// Budget: sweeping expired codes and the link itself are Execute services with connections of their own (PERF-02).
[Budget(Calls = 3, Trips = 3)]
[Page("/connect", "ai.write", MaxBody = 8192)]
public sealed class ConnectPage(ReadLinkOfOrigin readLink, SweepLinkCodes sweep, LinkApp link, TimeProvider clock) : Page
{
    private AppLinkRequest? _request;
    private string? _problem;
    private AppLink? _existing;
    private bool _fresh;
    private string _here = "/connect";
    private string? _goTo;
    private bool _denied;

    private static (AppLinkRequest? Request, string? Error) Read(Func<string, string?> get) =>
        AppLinkRules.Check(get("app"), get("return"), get("want"), get("state"), get("code_challenge"), get("code_challenge_method"));

    public override async ValueTask Load(PageContext c)
    {
        _here = c.Here;
        _fresh = StepUpRule.IsFresh(c.Caller!.ConfirmedAt, clock.GetUtcNow());
        // a value given twice counts as not given (nobody may hide a second return address behind the first)
        (_request, _problem) = Read(name => c.Request.Query.TryGetValue(name, out var v) && v.Count == 1 ? v[0] : null);
        await c.Run(sweep, default);
        if (_request is null) return;
        var existing = await c.Run(readLink, _request.Origin);
        if (existing.Ok) _existing = existing.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var (request, problem) = Read(form.Get);
        if (request is null) { _problem = problem; return PageResult.Render(400); }
        _request = request;
        var iss = c.Origin;                                // this app's public address as the browser used it (RFC 9207): the asking app compares it with the granter it sent the person to
        if (form.Get("do") == "deny")
        {
            _denied = true;
            _goTo = AppLinkRules.WithQuery(request.Return, ("error", "access_denied"), ("state", request.State), ("iss", iss));
            return PageResult.Render();
        }
        if (form.Get("do") != "link") return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        var done = await c.Run(link, new LinkAsk(request, form.Get("replace") == "1", iss));
        if (!done.Ok)
        {
            // the answer of an error shows the consent again with the words of the error (a step-up leads to the confirm page and back)
            _existing = (await c.Run(readLink, request.Origin)) is { Ok: true } e ? e.Value : null;
            _fresh = true;
            return done.Error!.Code == "return_changed" ? PageResult.Again(done.Error) : PageResult.From(done.Error);
        }
        _goTo = AppLinkRules.WithQuery(request.Return, ("code", done.Value.Code), ("state", request.State), ("iss", iss));
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("connect.title").Layout("narrow stack");
        if (_request is null) { page.Add(new Card("connect.bad", new Notice("warn", new T("connect.bad_text"), new Text(" "), new Text(_problem ?? "")))); return; }
        var origin = new El(Tag.P, new Text(_request.Origin)).Class("link-origin");
        if (_goTo is not null)
        {
            // the way back to the app: the whole address is in the link (the person sees where it goes)
            page.Add(new Card(_denied ? "connect.denied" : "connect.done",
                origin, new Muted(_denied ? "connect.denied_text" : "connect.done_text"),
                new El(Tag.P, new El(Tag.A, new T("connect.back")).Set(Attr.Href, _goTo)).Class("form-actions")));
            return;
        }
        var hidden = new List<IComponent>
        {
            new HiddenField("app", _request.GivenName ?? ""), new HiddenField("return", _request.Return), new HiddenField("want", string.Join(",", _request.Want)), new HiddenField("state", _request.State),
            new HiddenField("code_challenge", _request.Challenge), new HiddenField("code_challenge_method", "S256"),
        };
        var items = new List<IComponent>
        {
            origin,
            new El(Tag.P, new T("connect.return"), new Text(" "), new El(Tag.Code, new Text(AppLinkRules.ReturnPath(_request.Return)))).Class("muted"),
            new Muted(_request.GivenName is null ? "connect.no_name" : "connect.given_name"),
        };
        if (_request.GivenName is not null) items.Add(new El(Tag.P, new Text(_request.GivenName)).Class("muted"));
        if (_existing is not null) items.Add(new Notice("", new Say("connect.known", ("name", _existing.Name))));
        items.Add(new ProblemNotice(Form.Problem));
        if (!_fresh)
        {
            items.Add(new Notice("warn", new T("connect.confirm_first"), new Text(" "), new El(Tag.A, new T("stepup.confirm")).Set(Attr.Href, StepUpRule.ConfirmPath + "?purpose=ai.link&next=" + Uri.EscapeDataString(_here))));
            page.Add(new Card("connect.title", [.. items]));
            return;
        }
        var form = new List<IComponent>(hidden) { new El(Tag.P, new T("connect.scope")).Class("muted") };
        if (_existing is { ReturnUri.Length: > 0 } known && known.ReturnUri != _request.Return)
            form.Add(new FormSwitch("replace", "connect.replace", Form, false, "connect.replace_hint"));
        form.Add(new El(Tag.Div,
            new Button(_existing is null ? "connect.link" : "connect.link_again") { Name = "do", Value = "link" },
            new Button("common.cancel", ButtonKind.Quiet) { Name = "do", Value = "deny" }).Class("form-actions").Class("reverse"));
        items.Add(new Form("/connect", [.. form]));
        page.Add(new Card("connect.title", [.. items]));
    }
}
