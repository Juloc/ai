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
}
