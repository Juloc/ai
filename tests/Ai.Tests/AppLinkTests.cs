using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>
/// The granting half of the connect protocol (STOPGAP until base 1.1), ported from JulOS (AppLinkTests): the request is checked (one origin, https, no fragment, state, S256), the page needs the session, the permission and a fresh proof,
/// linking makes the entry with apps.manage only and uses the proof up, the code (hash, 60 seconds, once, verifier, return address), revoking only with proof, the lock before any comparison, a reconnect (new key, old codes gone, other
/// scopes kept, rolled back as a whole when a step fails), unlinking with the key also for a blocked app, a history without keys. The sign-in parts of JulOS do not exist here.
/// </summary>
public sealed class AppLinkTests
{
    private const string Origin = "https://centre.example";
    private const string Return = "https://centre.example/linked";
    private const string Base = "https://ai.example";

    private sealed record Ask(string Verifier, string State, AppLinkRequest Request);

    private static Ask NewAsk(string ret = Return, string name = "JulOS")
    {
        var verifier = AppLinkRules.Base64Url(RandomNumberGenerator.GetBytes(32));
        var state = "state-" + Guid.NewGuid().ToString("N");
        var (request, error) = AppLinkRules.Check(name, ret, "apps.manage", state, AppLinkRules.S256(verifier), "S256");
        Assert.True(request is not null, error);
        return new Ask(verifier, state, request!);
    }

    private static Task Fresh(Env env) => env.Exec("update sessions set confirmed_at = now()");

    private static async Task<(string Code, string Key, Guid AppId)> LinkAsync(Env env, Ask ask, bool replace = false)
    {
        await Fresh(env);                                                         // linking uses the proof up every time
        var r = await env.Run(env.Svc<LinkApp>(), new LinkAsk(ask.Request, replace, Base));
        Assert.True(r.Ok, r.Error?.Code + " " + r.Error?.Message);
        var ex = await Exchange(env, r.Value.Code, ask.Verifier, ask.Request.Return);
        Assert.Equal(HttpStatusCode.OK, ex.StatusCode);
        var j = await Json(ex);
        return (r.Value.Code, j.GetProperty("key").GetString()!, j.GetProperty("appId").GetGuid());
    }

    private static Task<HttpResponseMessage> Exchange(Env env, string? code, string? verifier, string? ret) =>
        env.Http.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/connect/token") { Content = JsonContent.Create(new Dictionary<string, string?> { ["code"] = code, ["code_verifier"] = verifier, ["return"] = ret }) }, TestContext.Current.CancellationToken);

    private static Task<HttpResponseMessage> Unlink(Env env, string? key) => env.Call(HttpMethod.Delete, "/api/connect/me", key);

    // ---------------------------------------------------------------- the rules (pure)

    [Fact]
    public void The_request_is_checked_one_origin_https_no_fragment_state_challenge()
    {
        var v = AppLinkRules.S256("verifier-" + new string('x', 40));
        (AppLinkRequest? R, string? E) Check(string? ret = Return, string? want = "apps.manage", string? state = "state-0123456789012345678", string? challenge = null, string? method = "S256") =>
            AppLinkRules.Check("JulOS", ret, want, state, challenge ?? v, method);
        Assert.NotNull(Check().R);
        Assert.Equal(Origin, Check().R!.Origin);
        Assert.Equal("https://centre.example", AppLinkRules.OriginOf("https://CENTRE.example:443/x"));       // lower case, default port left out
        Assert.NotNull(Check(ret: "http://127.0.0.1:5000/linked").R);                                          // http only for 127.0.0.1 and localhost
        Assert.NotNull(Check(ret: "http://localhost:5000/linked").R);
        Assert.Null(Check(ret: "http://centre.example/linked").R);                                              // http to a foreign host
        Assert.Null(Check(ret: "https://centre.example/linked#frag").R);
        Assert.Null(Check(ret: "javascript:alert(1)").R);
        Assert.Null(Check(ret: null).R);
        Assert.Null(Check(ret: "https://user:pw@centre.example/linked").R);
        Assert.Null(Check(ret: "https://centre.example/*").R);
        Assert.Null(Check(state: "short").R);
        Assert.Null(Check(challenge: "tooshort").R);
        Assert.Null(Check(method: "plain").R);
        Assert.Null(Check(want: "ai").R);                                       // a scope this app does not grant: nothing known
        Assert.Null(Check(want: "").R);
        Assert.Equal(["apps.manage"], Check(want: "ai, apps.manage, unknown").R!.Want);       // unknown ones are passed over
    }

    [Fact]
    public void The_origin_is_punycode_and_the_state_may_be_base64()
    {
        var latin = AppLinkRules.OriginOf("https://app.example/x");
        var cyrillic = AppLinkRules.OriginOf("https://аpp.example/x");           // a Cyrillic "a"
        Assert.NotEqual(latin, cyrillic);
        Assert.StartsWith("https://xn--", cyrillic);
        Assert.True(AppLinkRules.StateShape("abc+def/ghi=jkl_mno-pqr.stu~vwx"));
        Assert.False(AppLinkRules.StateShape("abc def ghi jkl mno pqr stu vwx"));
        // the verifier belongs to the challenge, only S256, constant time
        var verifier = new string('a', 43);
        Assert.True(AppLinkRules.VerifierMatches(verifier, AppLinkRules.S256(verifier)));
        Assert.False(AppLinkRules.VerifierMatches(verifier + "b", AppLinkRules.S256(verifier)));
        Assert.False(AppLinkRules.VerifierMatches("short", AppLinkRules.S256("short")));
    }

    // ---------------------------------------------------------------- the page

    [Fact]
    public async Task The_page_needs_a_session_and_the_permission_and_shows_the_whole_return_address_and_the_punycode_origin()
    {
        await using var env = await Start();
        var ask = NewAsk(ret: "https://аpp.example/linked/path?x=1");
        string Url() => "/connect?app=JulOS&return=" + Uri.EscapeDataString(ask.Request.Return) + "&want=apps.manage&state=" + Uri.EscapeDataString(ask.State) + "&code_challenge=" + Uri.EscapeDataString(ask.Request.Challenge) + "&code_challenge_method=S256";

        var anonymous = await env.Http.GetAsync(Url(), TestContext.Current.CancellationToken);
        Assert.NotEqual(HttpStatusCode.OK, anonymous.StatusCode);                                  // to the sign-in
        Assert.DoesNotContain("name=\"do\"", await anonymous.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var (_, reader) = await env.Kit.AddPersonAsync("reader", "reader-role-without-write");
        Assert.Equal(HttpStatusCode.Forbidden, (await env.Http.SendAsync(env.Kit.Get(Url(), reader), TestContext.Current.CancellationToken)).StatusCode);

        await Fresh(env);
        var page = await env.Http.SendAsync(env.Kit.Get(Url(), env.Admin), TestContext.Current.CancellationToken);
        var html = await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("xn--", html);                                                             // the origin in punycode
        Assert.Contains("/linked/path?x=1", System.Net.WebUtility.HtmlDecode(html));               // the whole return address
        Assert.Contains("value=\"link\"", html);

        // without a fresh proof only the way to confirm
        await env.Exec("update sessions set confirmed_at = null");
        var stale = await (await env.Http.SendAsync(env.Kit.Get(Url(), env.Admin), TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("value=\"link\"", stale); Assert.Contains("/confirm", stale);

        // bad input: no consent, no redirect, and a value given twice counts as not given
        await Fresh(env);
        foreach (var bad in new[] { "/connect?return=http%3A%2F%2Fevil.example%2Fx&want=apps.manage", Url() + "&return=https%3A%2F%2Fother.example%2Fz" })
        {
            var r = await env.Http.SendAsync(env.Kit.Get(bad, env.Admin), TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.Redirect, r.StatusCode);
            Assert.DoesNotContain("value=\"link\"", await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
    }

    // ---------------------------------------------------------------- linking and the code

    [Fact]
    public async Task Linking_makes_an_entry_with_apps_manage_only_hands_the_key_over_once_and_keeps_no_key_in_clear_text()
    {
        await using var env = await Start();
        var ask = NewAsk();
        await Fresh(env);
        var granted = await env.Run(env.Svc<LinkApp>(), new LinkAsk(ask.Request, false, Base));
        Assert.True(granted.Ok);
        // until redeemed the key lies only encrypted; the code only as a hash
        var dump = await env.DumpAsync();
        Assert.DoesNotContain(granted.Value.Code, dump);
        Assert.Equal(1L, await env.Scalar("select count(*) from app_link_codes where payload is not null"));
        Assert.Equal(["apps.manage"], (await env.Svc<AppLinkStore>().FindByOriginAsync(Origin))!.AiAppId is { } id ? (await env.Run(env.Svc<ReadApp>(), id)).Value.App.Scopes : []);

        var ex = await Exchange(env, granted.Value.Code, ask.Verifier, Return);
        Assert.Equal(HttpStatusCode.OK, ex.StatusCode);
        var j = await Json(ex);
        var key = j.GetProperty("key").GetString()!;
        Assert.StartsWith(AiRules.KeyPrefix, key);
        Assert.Equal(Base, j.GetProperty("base").GetString());
        Assert.Equal(["apps.manage"], j.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal(JsonValueKind.Null, j.GetProperty("signin").ValueKind);
        Assert.Equal(0L, await env.Scalar("select count(*) from app_link_codes where payload is not null"));      // emptied when redeemed

        // the key does what apps.manage allows and nothing else
        var made = await env.Call(HttpMethod.Post, "/api/system/apps", key, new { name = "Calendar", allowed = new[] { "fake" } });
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        Assert.Equal("scope_missing", await Code(await env.Chat(key, "hi")));

        dump = await env.DumpAsync();
        Assert.DoesNotContain(key, dump); Assert.DoesNotContain(granted.Value.Code, dump); Assert.DoesNotContain(ask.Verifier, dump);
        Assert.DoesNotContain(key, string.Join('\n', env.Log)); Assert.DoesNotContain(granted.Value.Code, string.Join('\n', env.Log));
        Assert.Contains("app.connect", dump); Assert.Contains("app.connect.done", dump);
    }

    [Fact]
    public async Task Linking_uses_the_proof_up_every_time_and_a_refused_request_does_not_cost_it()
    {
        await using var env = await Start();
        var ask = NewAsk();
        await Fresh(env);
        Assert.True((await env.Run(env.Svc<LinkApp>(), new LinkAsk(ask.Request, false, Base))).Ok);
        Assert.Equal(0L, await env.Scalar("select count(*) from sessions where confirmed_at is not null"));           // used up, also though the window would hold
        var again = await env.Run(env.Svc<LinkApp>(), new LinkAsk(NewAsk().Request, false, Base));
        Assert.Equal("stepup.needed", again.Error!.Code);

        // a changed return address without the tick is refused BEFORE the proof is spent
        await Fresh(env);
        var other = NewAsk(ret: "https://centre.example/elsewhere");
        var refused = await env.Run(env.Svc<LinkApp>(), new LinkAsk(other.Request, false, Base));
        Assert.Equal("return_changed", refused.Error!.Code);
        Assert.Equal(1L, await env.Scalar("select count(*) from sessions where confirmed_at is not null"));
        Assert.True((await env.Run(env.Svc<LinkApp>(), new LinkAsk(other.Request, true, Base))).Ok);               // with the tick it goes
    }

    [Fact]
    public async Task A_wrong_verifier_or_return_address_or_a_made_up_code_fails_and_burns_the_code()
    {
        await using var env = await Start();
        async Task<string> CodeFor(Ask a) { await Fresh(env); return (await env.Run(env.Svc<LinkApp>(), new LinkAsk(a.Request, true, Base))).Value.Code; }

        var a1 = NewAsk(); var c1 = await CodeFor(a1);
        var wrongVerifier = await Exchange(env, c1, AppLinkRules.Base64Url(RandomNumberGenerator.GetBytes(32)), Return);
        Assert.Equal(HttpStatusCode.BadRequest, wrongVerifier.StatusCode); Assert.Equal("invalid_grant", await Code(wrongVerifier));
        Assert.Equal("invalid_grant", await Code(await Exchange(env, c1, a1.Verifier, Return)));             // burned: the right verifier does not help now

        var a2 = NewAsk(); var c2 = await CodeFor(a2);
        Assert.Equal("invalid_grant", await Code(await Exchange(env, c2, a2.Verifier, "https://centre.example/other")));
        Assert.Equal("invalid_grant", await Code(await Exchange(env, c2, a2.Verifier, Return)));

        Assert.Equal("invalid_grant", await Code(await Exchange(env, "made-up-code-0123456789", a2.Verifier, Return)));
        Assert.Equal("invalid_request", await Code(await Exchange(env, null, null, null)));                 // a broken body is not a wrong presentation
        Assert.Equal(0L, await env.Scalar("select count(*) from app_link_codes where payload is not null"));
        Assert.Contains("app.connect.failed", await env.DumpAsync());
    }

    [Fact]
    public async Task A_code_expires_after_60_seconds_and_loses_its_encrypted_payload_on_the_next_exchange()
    {
        await using var env = await Start();
        var ask = NewAsk();
        await Fresh(env);
        var code = (await env.Run(env.Svc<LinkApp>(), new LinkAsk(ask.Request, false, Base))).Value.Code;
        await env.Exec("update app_link_codes set expires_at = now() - interval '1 second', created_at = now() - interval '61 seconds'");
        Assert.Equal(1L, await env.Scalar("select count(*) from app_link_codes where payload is not null"));
        Assert.Equal("invalid_grant", await Code(await Exchange(env, code, ask.Verifier, Return)));          // the exchange sweeps first
        Assert.Equal(0L, await env.Scalar("select count(*) from app_link_codes where payload is not null"));
    }

    [Fact]
    public async Task A_replayed_code_revokes_only_with_proof_and_a_reconnect_removes_every_old_code()
    {
        await using var env = await Start();
        var ask = NewAsk();
        var (code, key, id) = await LinkAsync(env, ask);
        Assert.Equal(HttpStatusCode.Created, (await env.Call(HttpMethod.Post, "/api/system/apps", key, new { name = "A", allowed = new[] { "fake" } })).StatusCode);

        // somebody who only knows the code revokes nothing
        Assert.Equal("invalid_grant", await Code(await Exchange(env, code, "x" + new string('y', 42), Return)));
        Assert.Equal(HttpStatusCode.Created, (await env.Call(HttpMethod.Post, "/api/system/apps", key, new { name = "B", allowed = new[] { "fake" } })).StatusCode);

        // the holder presents it again (verifier and return address match): what it made is revoked
        Assert.Equal("invalid_grant", await Code(await Exchange(env, code, ask.Verifier, Return)));
        Assert.Equal("invalid_key", await Code(await env.Call(HttpMethod.Post, "/api/system/apps", key, new { name = "C", allowed = new[] { "fake" } })));
        Assert.False((await env.Run(env.Svc<ReadApp>(), id)).Value.App.Active);                              // blocked, still visible
        Assert.Contains("Code wiederverwendet", await env.DumpAsync());

        // connecting again revives the same entry with a new key; older codes of the link are gone
        var (_, fresh, id2) = await LinkAsync(env, NewAsk());
        Assert.Equal(id, id2);
        Assert.True((await env.Run(env.Svc<ReadApp>(), id)).Value.App.Active);
        Assert.Equal(HttpStatusCode.Created, (await env.Call(HttpMethod.Post, "/api/system/apps", fresh, new { name = "D", allowed = new[] { "fake" } })).StatusCode);
        Assert.Equal("invalid_grant", await Code(await Exchange(env, code, ask.Verifier, Return)));
    }

    [Fact]
    public async Task Wrong_tries_are_limited_per_address_before_anything_is_compared_so_even_the_right_code_is_refused()
    {
        await using var env = await Start();
        var ask = NewAsk();
        await Fresh(env);
        var code = (await env.Run(env.Svc<LinkApp>(), new LinkAsk(ask.Request, false, Base))).Value.Code;
        for (var i = 0; i < 20; i++) Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(env, "wrong-" + i, ask.Verifier, Return)).StatusCode);
        var blocked = await Exchange(env, code, ask.Verifier, Return);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode); Assert.Equal("rate_limited", await Code(blocked));
        Assert.True(blocked.Headers.Contains("Retry-After"));
        Assert.Equal(1L, await env.Scalar("select count(*) from app_link_codes where used_at is null and payload is not null"));       // the right code was not even looked at
    }

    [Fact]
    public async Task A_reconnect_keeps_the_other_scopes_and_the_entry_and_a_reconnect_that_fails_halfway_is_rolled_back_as_a_whole()
    {
        await using var env = await Start();
        var (_, key1, id) = await LinkAsync(env, NewAsk());
        // the owner gave the entry another scope; connecting again keeps it
        await env.Exec("update ai_apps set scopes = array['apps.manage','notify'] where id = $1", id);
        var (_, key2, id2) = await LinkAsync(env, NewAsk());
        Assert.Equal(id, id2);
        Assert.Equal(["apps.manage", "notify"], (await env.Run(env.Svc<ReadApp>(), id)).Value.App.Scopes.Order().ToArray());
        Assert.Equal("invalid_key", await Code(await env.Call(HttpMethod.Post, "/api/system/apps", key1, new { name = "x", allowed = new[] { "fake" } })));

        // a step fails (the insert of the code): nothing changes, the proof is not spent
        await env.Exec("create function pg_temp.fail_code() returns trigger language plpgsql as $$ begin raise exception 'test failure'; end $$");
        await env.Exec("create function fail_code() returns trigger language plpgsql as $$ begin raise exception 'test failure'; end $$");
        await env.Exec("create trigger fail_code before insert on app_link_codes for each row execute function fail_code()");
        await Fresh(env);
        await Assert.ThrowsAnyAsync<Exception>(async () => await env.Run(env.Svc<LinkApp>(), new LinkAsk(NewAsk().Request, false, Base)));
        await env.Exec("drop trigger fail_code on app_link_codes");
        Assert.Equal(HttpStatusCode.Created, (await env.Call(HttpMethod.Post, "/api/system/apps", key2, new { name = "still-works", allowed = new[] { "fake" } })).StatusCode);   // the key of before still works
        Assert.Equal(1L, await env.Scalar("select count(*) from sessions where confirmed_at is not null"));
    }

    [Fact]
    public async Task The_app_unlinks_itself_with_its_key_also_when_blocked_and_a_wrong_key_does_nothing()
    {
        await using var env = await Start();
        var (_, key, id) = await LinkAsync(env, NewAsk());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Unlink(env, null)).StatusCode);
        Assert.Equal("invalid_key", await Code(await Unlink(env, "jos_ai_wrong")));
        Assert.True((await env.Run(env.Svc<ReadApp>(), id)).Value.App.Active);

        await env.Ok(env.Svc<SetAppActive>(), new AppActive(id, false));                          // blocked: it can still take its power away
        var gone = await Unlink(env, key);
        Assert.Equal(HttpStatusCode.NoContent, gone.StatusCode);
        Assert.Equal("invalid_key", await Code(await Unlink(env, key)));                          // the key is dead
        Assert.False((await env.Run(env.Svc<ReadApp>(), id)).Value.App.Active);                   // visible, blocked
        Assert.NotNull((await env.Svc<AppLinkStore>().FindByOriginAsync(Origin))!.RevokedAt);
        Assert.Contains("app.unconnect", await env.DumpAsync());
        // the connect paths are on the list of addresses the app maps outside the pages
        var mapped = env.Kit.App.Services.GetRequiredService<IEnumerable<Microsoft.AspNetCore.Routing.EndpointDataSource>>().SelectMany(s => s.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>().Where(e => e.RoutePattern.RawText!.StartsWith("/api/connect", StringComparison.OrdinalIgnoreCase))
            .SelectMany(e => e.Metadata.OfType<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().SelectMany(m => m.HttpMethods).Select(m => (m, e.RoutePattern.RawText!))).Order().ToArray();
        Assert.Equal(Ai.Gateway.ConnectRoutes.Declared.Order().ToArray(), mapped);
    }

    [Fact]
    public async Task The_consent_page_posts_link_or_cancel_and_answers_with_the_way_back_to_the_app()
    {
        await using var env = await Start();
        async Task<(HttpStatusCode Status, string Html)> Go(Ask ask, string action)
        {
            await Fresh(env);
            var url = "/connect?app=JulOS&return=" + Uri.EscapeDataString(ask.Request.Return) + "&want=apps.manage&state=" + Uri.EscapeDataString(ask.State) + "&code_challenge=" + Uri.EscapeDataString(ask.Request.Challenge) + "&code_challenge_method=S256";
            var page = await (await env.Http.SendAsync(env.Kit.Get(url, env.Admin), TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            var token = System.Text.RegularExpressions.Regex.Match(page, "name=\"_token\" value=\"([^\"]+)\"").Groups[1].Value;
            Assert.NotEmpty(token);
            var post = env.Kit.Get("/connect", env.Admin);
            post.Method = HttpMethod.Post; post.Headers.Add("Origin", "http://localhost"); post.Headers.Add("X-Base", "1");
            post.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["_token"] = token, ["app"] = "JulOS", ["return"] = ask.Request.Return, ["want"] = "apps.manage", ["state"] = ask.State, ["code_challenge"] = ask.Request.Challenge, ["code_challenge_method"] = "S256", ["do"] = action });
            var r = await env.Http.SendAsync(post, TestContext.Current.CancellationToken);
            return (r.StatusCode, System.Net.WebUtility.HtmlDecode(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)));
        }

        var deny = await Go(NewAsk(), "deny");
        Assert.Equal(HttpStatusCode.OK, deny.Status);
        Assert.Contains("error=access_denied", deny.Html); Assert.Contains("iss=", deny.Html);
        Assert.Equal(0L, await env.Scalar("select count(*) from app_links"));                           // cancelling creates nothing

        var ask = NewAsk();
        var link = await Go(ask, "link");
        Assert.Equal(HttpStatusCode.OK, link.Status);
        var code = System.Text.RegularExpressions.Regex.Match(link.Html, "code=([A-Za-z0-9_-]+)&state=").Groups[1].Value;
        Assert.NotEmpty(code);
        Assert.Equal(HttpStatusCode.OK, (await Exchange(env, code, ask.Verifier, Return)).StatusCode);   // the keys come only with the code, from the server of the app
        Assert.DoesNotContain(AiRules.KeyPrefix, link.Html);                                             // never through the browser
        Assert.Equal(0L, await env.Scalar("select count(*) from sessions where confirmed_at is not null"));
    }
}
