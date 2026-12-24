using System.Net;
using Base.Data;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>PUT /api/ai/v1/purposes: what an app reports about its tasks, and what survives.</summary>
public sealed class PurposeTests
{
    private const string Url = "/api/ai/v1/purposes";

    private static object Task_(string key, string kind = "text", string name = "Name") => new { key, kind, name = new { de = name, en = name } };

    private static Task<HttpResponseMessage> Put(Env env, string? key, params object[] list) => env.Call(HttpMethod.Put, Url, key, list);

    private static async Task<string> Rows(Env env, Guid app) => string.Join(';', await env.Kit.Data.QueryAsync(
        "select key || ':' || kind || ':' || coalesce(model, '-') || ':' || listed::int from ai_app_purposes where app_id = $1 order by key", r => r.GetString(0), TestContext.Current.CancellationToken, app));

    [Fact]
    public async Task A_wrong_list_changes_nothing_and_an_app_only_reaches_its_own()
    {
        await using var env = await Start();
        var (a, keyA) = await env.NewApp("A");
        var (b, keyB) = await env.NewApp("B");
        Assert.Equal(HttpStatusCode.NoContent, (await Put(env, keyA, Task_("one"), Task_("two", "image"))).StatusCode);
        var before = await Rows(env, a);

        object[] wrong =
        [
            Task_("One"), Task_("1a"), Task_("a b"), Task_(new string('a', 41)), Task_("ok\n"),
            Task_("ok", "video"), Task_("ok", name: ""), Task_("ok", name: "   "), Task_("ok", name: new string('n', 61)), Task_("ok", name: "a\u0007b"),
            new { key = "ok", kind = "text", name = new { de = "only" } }, new { key = "ok", kind = "text" },
        ];
        foreach (var entry in wrong)
        {
            var r = await Put(env, keyA, Task_("fine"), entry);
            Assert.Equal((HttpStatusCode.BadRequest, "bad_request"), (r.StatusCode, await Code(r)));
        }
        Assert.Equal("bad_request", await Code(await Put(env, keyA, Task_("x"), Task_("x", "speech"))));
        Assert.Equal("bad_request", await Code(await Put(env, keyA, [.. Enumerable.Range(0, 21).Select(i => Task_("k" + i))])));
        Assert.Equal("request_too_large", await Code(await Put(env, keyA, Task_("big", name: new string('n', 20_000)))));
        Assert.Equal("missing_key", await Code(await Put(env, null, Task_("x"))));
        Assert.Equal(before, await Rows(env, a));

        Assert.Equal(HttpStatusCode.NoContent, (await Put(env, keyB, Task_("one", "speech"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Put(env, keyB)).StatusCode);
        Assert.Equal(before, await Rows(env, a));
        Assert.Equal("", await Rows(env, b));
        Assert.Equal(HttpStatusCode.NoContent, (await Put(env, keyA, [.. Enumerable.Range(0, 20).Select(i => Task_("k" + i))])).StatusCode);
    }

    [Fact]
    public async Task A_choice_survives_an_app_that_stops_reporting_the_task_and_a_new_kind_clears_it()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp();
        await Put(env, key, Task_("chosen"), Task_("plain"));
        await env.Exec("update ai_app_purposes set model = 'fake/echo' where app_id = $1 and key = 'chosen'", id);

        // the same list again writes nothing (the row versions stay)
        var versions = await env.Scalar("select sum(xmin::text::bigint)::bigint from ai_app_purposes");
        Assert.Equal(HttpStatusCode.NoContent, (await Put(env, key, Task_("chosen"), Task_("plain"))).StatusCode);
        Assert.Equal(versions, await env.Scalar("select sum(xmin::text::bigint)::bigint from ai_app_purposes"));

        await Put(env, key);
        Assert.Equal("chosen:text:fake/echo:0", await Rows(env, id));
        await Put(env, key, Task_("chosen", name: "New name"));
        Assert.Equal("chosen:text:fake/echo:1", await Rows(env, id));
        await Put(env, key, Task_("chosen", "speech"));
        Assert.Equal("chosen:speech:-:1", await Rows(env, id));
    }

    [Fact]
    public async Task The_choice_goes_before_the_named_model_and_widens_nothing()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp(allowed: ["fake", "openrouter"]);
        await env.AllowImages(id, null, 10);
        await env.AllowSpeech(id, null, 1000);
        await Put(env, key, Task_("write"), Task_("draw", "image"), Task_("say", "speech"));
        async Task Choose(string task, string model) => await env.Exec("update ai_app_purposes set model = $3 where app_id = $1 and key = $2", id, task, model);
        async Task<string> Chat(string purpose) => (await Json(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { model = "fake/echo", purpose, messages = new[] { new { role = "user", content = "hi" } } }))).GetProperty("model").GetString()!;

        Assert.Equal("fake/echo", await Chat("write"));          // nothing chosen
        await Choose("write", "fake/echo-big");
        await Choose("draw", "fake/echo-big");
        Assert.Equal("fake/echo-big", await Chat("write"));
        Assert.Equal("fake/echo", await Chat("unknown"));
        Assert.Equal("fake/echo", await Chat("draw"));          // a task of another kind
        foreach (var wrong in new object[] { "No Key", "", 5 })
            Assert.Equal("bad_request", await Code(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { purpose = wrong, messages = new[] { new { role = "user", content = "hi" } } })));

        // a picture without a model: the choice, else the first model that may draw
        async Task<string> Draw(object body) => (await env.Call(HttpMethod.Post, "/api/ai/v1/images", key, body)).Headers.GetValues("X-AI-Model").Single();
        Assert.Equal("fake/echo-big", await Draw(new { prompt = "a fox", purpose = "draw" }));
        Assert.Equal("fake/echo", await Draw(new { prompt = "a fox" }));
        Assert.Equal("fake/echo", await Draw(new { model = "default", prompt = "a fox" }));
        Assert.Equal("bad_request", await Code(await env.Call(HttpMethod.Post, "/api/ai/v1/speech", key, new { text = "hi", purpose = "write" })));
        await Choose("say", "fake/voice:free");
        Assert.Equal(HttpStatusCode.OK, (await env.Call(HttpMethod.Post, "/api/ai/v1/speech", key, new { text = "hi", purpose = "say" })).StatusCode);

        // outside the allowed list, and not trusted for a sensitive app: refused, although the call names a good model
        await env.Exec("update ai_apps set allowed = array['fake/echo','openrouter'] where id = $1", id);
        Assert.Equal("model_not_allowed", await Code(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { model = "fake/echo", purpose = "write", messages = new[] { new { role = "user", content = "hi" } } })));
        await env.Exec("update ai_apps set sensitive = true where id = $1", id);
        await Choose("write", "openrouter/a/b:free");
        Assert.Equal("model_not_allowed", await Code(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { model = "fake/echo", purpose = "write", messages = new[] { new { role = "user", content = "hi" } } })));
    }

    [Fact]
    public async Task A_picture_without_a_model_is_refused_when_no_model_may_draw()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp(allowed: ["openai"]);
        await env.AllowImages(id, null, 10);
        var r = await env.Call(HttpMethod.Post, "/api/ai/v1/images", key, new { prompt = "a fox" });
        Assert.Equal((HttpStatusCode.BadRequest, "no_default_model"), (r.StatusCode, await Code(r)));
    }

    [Fact]
    public async Task The_page_shows_the_tasks_with_escaped_names_and_saves_only_what_the_app_may_use()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp(allowed: ["fake/echo", "fake/echo-big"]);
        await Put(env, key, Task_("write", name: "<script>x</script>"), Task_("draw", "image", "Portrait"));
        var (_, token) = await env.Kit.AddPersonAsync("Page Admin", "admin");
        var html = await (await env.Kit.Client.SendAsync(env.Kit.Get("/apps/" + id, token), TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("<script>x</script>", html);
        Assert.Contains("&lt;script&gt;x&lt;/script&gt;", html);
        Assert.Contains("name=\"p_draw\"", html);
        Assert.Contains("fake/echo-big", html);
        await Put(env, key, Task_("write", name: "<script>x</script>"), Task_("draw", "image", "Portrait"), Task_("say", "speech"));
        await env.Ok(env.Svc<EnableProvider>(), new ProviderSwitch("codex", true));
        await env.Ok(env.Svc<EnableProvider>(), new ProviderSwitch("openrouter", true)); foreach (var more in new[] { "openai", "anthropic" }) await env.Ok(env.Svc<EnableProvider>(), new ProviderSwitch(more, true));
        await env.Exec("update ai_apps set allowed = array['fake/echo','fake/echo-big','codex','openrouter','openai','anthropic'] where id = $1", id);
        var measured = await env.Kit.Client.SendAsync(env.Kit.Get("/apps/" + id, token), TestContext.Current.CancellationToken);
        // every provider on and a task of each kind: the page stays within the trips it declares
        static int Trips(HttpResponseMessage r, string header) => int.Parse(System.Text.RegularExpressions.Regex.Match(r.Headers.GetValues(header).Single(), "(?<![a-z])trips=([0-9]+)").Groups[1].Value);
        Assert.True(Trips(measured, "X-Base-Counts") <= Trips(measured, "X-Base-Budget"), measured.Headers.GetValues("X-Base-Counts").Single());
        await env.Exec("update ai_apps set allowed = array['fake/echo','fake/echo-big'] where id = $1", id);
        await Put(env, key, Task_("write"), Task_("draw", "image"));

        async Task<string?> Choose(params PurposeChoice[] choices) => (await env.Run(env.Svc<SetAppModels>(), new AppModels(id, choices))).Error?.Code;
        Assert.Equal("invalid", await Choose(new PurposeChoice("write", "openai/gpt")));
        Assert.Equal("invalid", await Choose(new PurposeChoice("write", "fake/echo"), new PurposeChoice("nothing", "fake/echo")));
        Assert.Equal("write:text:-:1;draw:image:-:1".Split(';').Order(), (await Rows(env, id)).Split(';').Order());
        Assert.Null(await Choose(new PurposeChoice("write", "fake/echo"), new PurposeChoice("draw", "")));
        Assert.Equal("draw:image:-:1;write:text:fake/echo:1", await Rows(env, id));
        await env.Exec("update ai_apps set sensitive = true, allowed = array['fake','openrouter'] where id = $1", id);
        Assert.Equal("invalid", await Choose(new PurposeChoice("write", "openrouter/a/b:free")));

        // an old choice the app may no longer use goes back unchanged: it stays, the other task is saved
        await env.Exec("update ai_apps set sensitive = false, allowed = array['fake/echo-big'] where id = $1", id);
        Assert.Null(await Choose(new PurposeChoice("write", "fake/echo"), new PurposeChoice("draw", "fake/echo-big")));
        Assert.Equal("draw:image:fake/echo-big:1;write:text:fake/echo:1", await Rows(env, id));
    }
}

