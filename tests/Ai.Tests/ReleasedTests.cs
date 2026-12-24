using System.Net;
using Base.Data;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>With an order set, the order is what is released for text: a task choice outside it is not offered, not settable and not used.</summary>
public sealed class ReleasedTests
{
    private const string Url = "/api/ai/v1/purposes";

    private static object Task_(string key, string kind = "text") => new { key, kind, name = new { de = key, en = key } };

    private static async Task<string> Choices(Env env, Guid app) => string.Join(';', await env.Kit.Data.QueryAsync(
        "select key || '=' || coalesce(model, '-') from ai_app_purposes where app_id = $1 order by key", r => r.GetString(0), TestContext.Current.CancellationToken, app));

    private static async Task<string> Chat(Env env, string key) =>
        (await Json(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { purpose = "write", model = "fake/echo", messages = new[] { new { role = "user", content = "hi" } } }))).GetProperty("model").GetString()!;

    /// <summary>What GET /purposes tells about a task: the choice and the models on offer (one text, so it compares).</summary>
    private static async Task<(string? Model, string Models)> Told(Env env, string key, string task)
    {
        var t = (await Json(await env.Call(HttpMethod.Get, Url, key))).GetProperty("tasks").EnumerateArray().Single(x => x.GetProperty("key").GetString() == task);
        return (t.GetProperty("model").GetString(), string.Join(' ', t.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("id").GetString()!).Order()));
    }

    private static Task<HttpResponseMessage> Choose(Env env, string key, string task, string? model) =>
        env.Call(HttpMethod.Put, Url + "/" + task + "/model", key, new Dictionary<string, object?> { ["model"] = model });

    [Fact]
    public async Task A_choice_outside_the_order_is_neither_offered_settable_nor_used_also_a_stored_one()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp(allowed: ["fake"]);
        await env.AllowImages(id, null, 10);
        await env.Call(HttpMethod.Put, Url, key, new[] { Task_("write"), Task_("draw", "image") });

        // no order: as before, everything allowed is on offer and a choice is used
        Assert.Equal("fake/echo fake/echo-big", (await Told(env, key, "write")).Models);
        Assert.Equal(HttpStatusCode.NoContent, (await Choose(env, key, "write", "fake/echo-big")).StatusCode);
        Assert.Equal("fake/echo-big", await Chat(env, key));

        // the order releases only fake/echo; the stored choice is written around the services
        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, ["fake/echo"], Candidates.ByOrder));
        Assert.Equal("draw=-;write=-", await Choices(env, id));
        await env.Exec("update ai_app_purposes set model = 'fake/echo-big' where app_id = $1", id);

        Assert.Equal("fake/echo", await Chat(env, key));
        Assert.Equal((null, "fake/echo"), await Told(env, key, "write"));
        var refused = await Choose(env, key, "write", "fake/echo-big");
        Assert.Equal((HttpStatusCode.Forbidden, "model_not_allowed"), (refused.StatusCode, await Code(refused)));
        await env.Exec("update ai_app_purposes set model = null where app_id = $1 and key = 'write'", id);
        Assert.Equal("invalid", (await env.Run(env.Svc<SetAppModels>(), new AppModels(id, [new PurposeChoice("write", "fake/echo-big")]))).Error?.Code);
        Assert.Equal("draw=fake/echo-big;write=-", await Choices(env, id));
        Assert.Equal(["fake/echo"], (await env.Run(env.Svc<ReadAppModels>(), new AppModelsAsk(["fake"], false, false, false, ["fake/echo"]))).Value.Text.Select(m => m.Id));

        // pictures do not use the order: their choice stays offered and settable
        Assert.Equal("fake/echo-big", (await Told(env, key, "draw")).Model);
        Assert.Contains("fake/echo-big", (await Told(env, key, "draw")).Models);
        Assert.Equal(HttpStatusCode.NoContent, (await Choose(env, key, "draw", "fake/echo-big")).StatusCode);
    }

    [Fact]
    public async Task A_new_order_and_a_narrowing_clear_only_the_choices_that_fell_out()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp(allowed: ["fake"]);
        await env.Call(HttpMethod.Put, Url, key, new[] { Task_("write"), Task_("title") });
        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, ["fake/echo", "fake/echo-big"], Candidates.ByOrder));
        await env.Ok(env.Svc<SetAppModels>(), new AppModels(id, [new PurposeChoice("write", "fake/echo"), new PurposeChoice("title", "fake/echo-big")]));

        await env.Ok(env.Svc<SetAppOrder>(), new AppOrder(id, ["fake/echo-big"], Candidates.ByOrder));
        Assert.Equal("title=fake/echo-big;write=-", await Choices(env, id));

        // narrowing the allowed list cuts the order, and the choice with it
        await env.Ok(env.Svc<UpdateApp>(), new AppChange(id, new AppInput("Notes", ["fake/echo"], null, null, 60, false, ["ai"], false, null)));
        Assert.Equal("title=-;write=-", await Choices(env, id));
    }
}
