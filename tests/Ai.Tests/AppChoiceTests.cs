using System.Net;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>GET /purposes and PUT /purposes/{key}/model: an app reads and chooses the model of its own tasks, only from what it may use.</summary>
public sealed class AppChoiceTests
{
    private const string Url = "/api/ai/v1/purposes";

    private static object Task_(string key, string kind = "text") => new { key, kind, name = new { de = "Name " + key, en = "Name " + key } };
    private static Task<HttpResponseMessage> Choose(Env env, string? key, string task, object? body) => env.Call(HttpMethod.Put, Url + "/" + task + "/model", key, body);

    [Fact]
    public async Task An_app_sees_its_tasks_with_the_models_it_may_use_and_chooses_one()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp("Novel", allowed: ["fake"]);
        await env.AllowSpeech(id, null, 1000);
        await env.Call(HttpMethod.Put, Url, key, new[] { Task_("write"), Task_("say", "speech"), Task_("draw", "image") });

        var tasks = (await Json(await env.Call(HttpMethod.Get, Url, key))).GetProperty("tasks").EnumerateArray().ToList();
        Assert.Equal(["write", "say", "draw"], tasks.Select(t => t.GetProperty("key").GetString()!));
        var write = tasks[0];
        Assert.Equal(System.Text.Json.JsonValueKind.Null, write.GetProperty("model").ValueKind);
        Assert.Equal("Name write", write.GetProperty("name").GetProperty("de").GetString());
        var echo = write.GetProperty("models").EnumerateArray().First();
        Assert.Equal(("fake/echo", "fake", false, System.Text.Json.JsonValueKind.Null), (echo.GetProperty("id").GetString(), echo.GetProperty("provider").GetString(), echo.GetProperty("free").GetBoolean(), echo.GetProperty("left").ValueKind));
        // paid voices are off: only the free ones
        Assert.Equal(["fake/plain:free", "fake/voice:free"], tasks[1].GetProperty("models").EnumerateArray().Select(m => m.GetProperty("id").GetString()!).Order());

        Assert.Equal(HttpStatusCode.NoContent, (await Choose(env, key, "write", new { model = "fake/echo-big" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Choose(env, key, "write", new { model = "fake/echo-big" })).StatusCode);
        Assert.Equal(1L, await env.Scalar("select count(*) from account_audit where event = 'ai.app.models' and user_name = 'app:Novel' and detail = 'Novel write=fake/echo-big'"));
        var chat = await Json(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { purpose = "write", messages = new[] { new { role = "user", content = "hi" } } }));
        Assert.Equal("fake/echo-big", chat.GetProperty("model").GetString());
        var again = (await Json(await env.Call(HttpMethod.Get, Url, key))).GetProperty("tasks")[0];
        Assert.Equal("fake/echo-big", again.GetProperty("model").GetString());
        // null: automatic again
        Assert.Equal(HttpStatusCode.NoContent, (await Choose(env, key, "write", new Dictionary<string, object?> { ["model"] = null })).StatusCode);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_app_purposes where model is not null"));
    }

    [Fact]
    public async Task An_app_reaches_only_its_own_listed_tasks_and_only_models_it_may_use_for_their_kind()
    {
        await using var env = await Start();
        var (a, keyA) = await env.NewApp("A", allowed: ["fake/echo", "fake/voice:free"]);
        var (_, keyB) = await env.NewApp("B", allowed: ["fake"]);
        await env.Call(HttpMethod.Put, Url, keyA, new[] { Task_("mine"), Task_("say", "speech"), Task_("gone") });
        await env.Call(HttpMethod.Put, Url, keyB, new[] { Task_("theirs") });
        await env.Exec("update ai_app_purposes set model = 'fake/echo' where app_id = $1 and key = 'gone'", a);
        await env.Call(HttpMethod.Put, Url, keyA, new[] { Task_("mine"), Task_("say", "speech") });

        foreach (var task in new[] { "theirs", "gone", "nothing", "No%20Key" })
        {
            var r = await Choose(env, keyA, task, new { model = "fake/echo" });
            Assert.Equal((HttpStatusCode.NotFound, "unknown_purpose"), (r.StatusCode, await Code(r)));
        }
        foreach (var (task, model) in new[] { ("mine", "fake/echo-big"), ("mine", "openai/gpt"), ("mine", "fake/voice:free"), ("say", "fake/echo"), ("mine", "x") })
        {
            var r = await Choose(env, keyA, task, new { model });
            Assert.Equal((HttpStatusCode.Forbidden, "model_not_allowed"), (r.StatusCode, await Code(r)));
        }
        foreach (var body in new object[] { new { }, new { model = 5 }, new[] { "fake/echo" } })
            Assert.Equal("bad_request", await Code(await Choose(env, keyA, "mine", body)));
        Assert.Equal("missing_key", await Code(await Choose(env, null, "mine", new { model = "fake/echo" })));
        Assert.Equal("missing_key", await Code(await env.Call(HttpMethod.Get, Url, null)));
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_app_purposes where model is not null"));          // only the row written above
        Assert.Equal(0L, await env.Scalar("select count(*) from account_audit where event = 'ai.app.models'"));

        var seen = await (await env.Call(HttpMethod.Get, Url, keyA)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("theirs", seen);
        Assert.DoesNotContain("gone", seen);
        Assert.DoesNotContain("echo-big", seen);
    }

    [Fact]
    public async Task A_sensitive_app_is_offered_no_provider_that_is_not_trusted_and_the_rate_of_the_app_counts()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp("Bank", allowed: ["fake"], sensitive: true, rate: 3);
        await env.Exec("update ai_apps set allowed = array['fake','openrouter'] where id = $1", id);
        await env.Call(HttpMethod.Put, Url, key, new[] { Task_("write") });
        Assert.Equal("model_not_allowed", await Code(await Choose(env, key, "write", new { model = "openrouter/a/b:free" })));
        Assert.DoesNotContain("openrouter", await (await env.Call(HttpMethod.Get, Url, key)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("rate_limited", await Code(await env.Call(HttpMethod.Get, Url, key)));
    }
}
