using System.Net;
using System.Text.RegularExpressions;
using Ai.Integrations;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>The presses of the app's page that decide what an app may use: paid models need the confirming button, nothing released stays nothing, and a choice outside the order is not on the sheet.</summary>
public sealed partial class AppPageTests
{
    [GeneratedRegex(@"name=""_token""\s+value=""([^""]+)""")]
    private static partial Regex TokenField();

    private sealed record Admin(Env Env, string Session, string Token)
    {
        public async Task<string> Html(string url)
        {
            var response = await Env.Kit.Client.SendAsync(Env.Kit.Get(url, Session), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        }

        public async Task<HttpResponseMessage> Post(string url, params (string Name, string Value)[] fields)
        {
            var request = Env.Kit.Get(url, Session);
            request.Method = HttpMethod.Post;
            request.Content = new FormUrlEncodedContent(fields.Append((Name: "_token", Value: Token)).Select(f => new KeyValuePair<string, string>(f.Name, f.Value)));
            request.Headers.Add("Origin", "http://localhost");
            return await Env.Kit.Client.SendAsync(request, TestContext.Current.CancellationToken);
        }
    }

    private static readonly (string, string) Confirm = (StepUpRule.ButtonField, "ai.app");

    private static async Task<(Admin Admin, Guid App, string Key)> Begin(string[] allowed, string? fallback = null)
    {
        var stubs = new AppOrderTests.Stubs();
        var env = await Start(replace: s => stubs.Replace(s));
        // a provider counts as connected on the page with a key; the stubs never read it
        foreach (var provider in new[] { "openai", "anthropic" })
            await env.Exec("insert into ai_providers (id, enabled, sealed_key) values ($1, true, $2)", provider, ProviderStore.Seal(env.Svc<SecretBox>(), provider, "test-only"));
        var (id, key) = await env.NewApp(allowed: allowed, fallback: fallback);
        var (_, session) = await env.Kit.AddPersonAsync("Page Admin", "admin");
        var html = await (await env.Kit.Client.SendAsync(env.Kit.Get("/apps/" + id, session), TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (new Admin(env, session, TokenField().Match(html).Groups[1].Value), id, key);
    }

    private static async Task<string> App(Env env, Guid id) => (await env.Kit.Data.QueryAsync(
        "select coalesce(array_to_string(model_order, ' '), '-') || ';' || array_to_string(allowed, ' ') || ';' || coalesce(fallback_model, '-') from ai_apps where id = $1", r => r.GetString(0), TestContext.Current.CancellationToken, id)).Single();

    [Fact]
    public async Task A_switch_gives_a_paid_model_only_with_the_confirming_button_and_the_last_one_off_releases_nothing()
    {
        var (admin, id, key) = await Begin(["fake"]);
        await using var env = admin.Env;
        var url = "/apps/" + id;

        // without the field of the button the app keeps what it had
        await admin.Post(url, ("do", "provider"), ("provider", "openai"), ("on", "1"));
        Assert.Equal("-;fake;-", await App(env, id));

        Assert.Equal(HttpStatusCode.SeeOther, (await admin.Post(url, Confirm, ("do", "provider"), ("provider", "openai"), ("on", "1"))).StatusCode);
        Assert.Equal("openai/a;fake openai/a;-", await App(env, id));

        // the last one off is not "no order": nothing is released, and the app gets no answer
        Assert.Equal(HttpStatusCode.SeeOther, (await admin.Post(url, Confirm, ("do", "provider"), ("provider", "openai"))).StatusCode);
        Assert.Equal(";fake openai/a;-", await App(env, id));
        var call = await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { model = "fake/echo", messages = new[] { new { role = "user", content = "hi" } } });
        Assert.False(call.IsSuccessStatusCode);
    }

    [Fact]
    public async Task A_press_on_an_older_page_brings_nothing_back_and_says_so()
    {
        var (admin, id, _) = await Begin(["openai", "anthropic"]);
        await using var env = admin.Env;
        var url = "/apps/" + id;
        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, ["openai/a"], Candidates.ByOrder));
        // the page as it was with openai alone; a press made there, after anthropic came and openai left elsewhere
        var page = await admin.Html(url + "?open=1");
        Assert.Contains("name=\"seen\" value=\"order|openai/a\"", page);
        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, ["anthropic/a"], Candidates.ByOrder));

        var stale = await admin.Post(url, Confirm, ("do", "provider"), ("provider", "openai"), ("on", "1"), ("seen", "order|openai/a"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stale.StatusCode);
        var shown = await stale.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Bitte noch einmal.", shown);
        Assert.Contains("name=\"seen\" value=\"order|anthropic/a\"", shown);          // the page is the fresh one
        Assert.Equal("anthropic/a;openai anthropic;-", await App(env, id));
        // the sheet of a provider's models is refused the same way
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.Post(url + "/models/openai", Confirm, ("do", "add"), ("model", "openai/b"), ("seen", "order|openai/a"))).StatusCode);
        Assert.Equal("anthropic/a;openai anthropic;-", await App(env, id));
        // the same press on the state as it is works
        Assert.Equal(HttpStatusCode.SeeOther, (await admin.Post(url + "/models/openai", Confirm, ("do", "add"), ("model", "openai/b"), ("seen", "order|anthropic/a"))).StatusCode);
        Assert.Equal("anthropic/a openai/b;openai anthropic;-", await App(env, id));
    }

    [Fact]
    public async Task The_task_sheet_offers_and_takes_only_what_is_released_and_saving_the_entry_keeps_the_fallback()
    {
        var (admin, id, key) = await Begin(["fake"], fallback: "fake/echo-big");
        await using var env = admin.Env;
        await env.Call(HttpMethod.Put, "/api/ai/v1/purposes", key, new[] { new { key = "write", kind = "text", name = new { de = "<script>x</script>", en = "<script>x</script>" } } });
        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, ["fake/echo"], Candidates.ByOrder));

        var page = await admin.Html("/apps/" + id);
        Assert.DoesNotContain("<script>x</script>", page);
        Assert.Contains("&lt;script&gt;x&lt;/script&gt;", page);
        var sheet = await admin.Html($"/apps/{id}/task/write");
        Assert.DoesNotContain("<script>x</script>", sheet);
        Assert.Contains("value=\"fake/echo\"", sheet);
        Assert.DoesNotContain("value=\"fake/echo-big\"", sheet);
        async Task<string> Choice() => (await env.Kit.Data.QueryAsync("select coalesce(model, '-') from ai_app_purposes where app_id = $1", r => r.GetString(0), TestContext.Current.CancellationToken, id)).Single();
        await admin.Post($"/apps/{id}/task/write", ("model", "fake/echo-big"));
        Assert.Equal("-", await Choice());
        Assert.Equal(HttpStatusCode.SeeOther, (await admin.Post($"/apps/{id}/task/write", ("model", "fake/echo"))).StatusCode);
        Assert.Equal("fake/echo", await Choice());

        // the entry of an app with an order shows no fallback field; its value travels along
        Assert.Contains("type=\"hidden\" name=\"fallback\" value=\"fake/echo-big\"", page);
        Assert.Equal(HttpStatusCode.SeeOther, (await admin.Post("/apps/" + id, Confirm, ("_form", "entry"), ("do", "save"), ("name", "Notes"), ("allowed", "fake"), ("rate", "60"), ("scopes", "ai"), ("fallback", "fake/echo-big"))).StatusCode);
        Assert.Equal("fake/echo;fake;fake/echo-big", await App(env, id));
    }
}
