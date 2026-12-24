using System.Net;
using System.Runtime.CompilerServices;
using Ai.Integrations;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>The order of an app in the calls, through the real pipeline, with made-up providers in the place of the real ones (no network).</summary>
public sealed class AppOrderTests
{
    /// <summary>A provider whose every answer a test says.</summary>
    internal sealed class Stub(string id) : IAiProvider
    {
        public string Id => id;
        public bool Images = true;
        public bool SupportsImages => Images;
        public string? ListFails, FailsBefore, FailsAfter;
        public int Calls;

        public Task<AiProviderState> GetStateAsync(CancellationToken ct) => Task.FromResult(new AiProviderState("ready"));
        public Task<IReadOnlyList<AiModel>> ListModelsAsync(CancellationToken ct) => ListFails is { } code ? throw new AiProviderException(code, "list")
            : Task.FromResult<IReadOnlyList<AiModel>>([new AiModel("a", "A", [], null), new AiModel("b", "B", [], null)]);

        public async IAsyncEnumerable<AiChunk> ChatAsync(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            Interlocked.Increment(ref Calls);
            if (FailsBefore is { } before) throw new AiProviderException(before, "before " + id);
            yield return new AiChunk("from " + id);
            if (FailsAfter is { } after) throw new AiProviderException(after, "after " + id);
            yield return new AiChunk(null, new AiUsage(3, 4));
        }
    }

    internal sealed class Stubs
    {
        public readonly Stub OpenAi = new("openai"), Anthropic = new("anthropic");
        public void Replace(IServiceCollection services, params IAiProvider[] more) => services.AddSingleton(sp => new ProviderRegistry(
            [sp.GetRequiredService<CodexBridge>(), OpenAi, Anthropic, new FakeAiProvider(), .. more], sp.GetRequiredService<CodexBridge>(), sp.GetRequiredService<ProviderStore>(), sp.GetRequiredService<AiSettingsStore>(),
            sp.GetRequiredService<CodexCheckStore>(), sp.GetRequiredService<TimeProvider>()));
    }

    private static async Task<(Env Env, Stubs Stubs)> Begin()
    {
        var stubs = new Stubs();
        var env = await Start(replace: s => stubs.Replace(s));
        await env.Exec("insert into ai_providers (id, enabled) values ('openai', true), ('anthropic', true)");
        return (env, stubs);
    }

    private static async Task Order(Env env, Guid app, params string[] models) => await env.Ok(env.Svc<SetAppOrder>(), new AppOrder(app, models, Candidates.ByOrder));

    private static async Task<(string Model, bool Fallback)> Answer(HttpResponseMessage r)
    {
        var json = await Json(r);
        Assert.True(r.IsSuccessStatusCode, json.ToString());
        return (json.GetProperty("model").GetString()!, json.TryGetProperty("fallback", out var f) && f.GetBoolean());
    }

    private static Task<HttpResponseMessage> Picture(Env env, string key) =>
        env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { messages = new[] { new { role = "user", content = new object[] { new { type = "image", mediaType = "image/png", data = "AAAA" } } } } });

    [Fact]
    public async Task An_order_says_which_model_answers_and_the_named_one_does_not_count()
    {
        var (env, stubs) = await Begin();
        await using var _ = env;
        var (id, key) = await env.NewApp(allowed: ["openai", "anthropic", "fake"], fallback: "fake/echo-big");

        // no order: as before, the named model (and no fallback without a limit)
        Assert.Equal(("fake/echo", false), await Answer(await env.Chat(key, "hi")));

        await Order(env, id, "openai/a", "anthropic/b");
        Assert.Equal(("openai/a", false), await Answer(await env.Chat(key, "hi", model: "fake/echo")));
        Assert.Equal(("openai/a", false), await Answer(await env.Chat(key, "hi", model: "nonsense")));          // even a wrong one: it does not count
        Assert.Equal(("openai/a", false), await Answer(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { messages = new[] { new { role = "user", content = "hi" } } })));
        Assert.Equal(0, stubs.Anthropic.Calls);
        Assert.Equal(0, env.Fake.Calls - 1);          // only the first call above

        // a choice for the task goes before the order
        await env.Exec("insert into ai_app_purposes (app_id, key, kind, name_de, name_en, model) values ($1, 'write', 'text', 'n', 'n', 'anthropic/a')", id);
        Assert.Equal(("anthropic/a", false), await Answer(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { purpose = "write", messages = new[] { new { role = "user", content = "hi" } } })));
    }

    [Fact]
    public async Task A_model_that_cannot_take_the_call_is_passed_over_and_each_is_tried_once()
    {
        var (env, stubs) = await Begin();
        await using var _ = env;
        var (id, key) = await env.NewApp(allowed: ["openai", "anthropic"], files: true);
        await Order(env, id, "openai/a", "anthropic/b");
        var registry = env.Svc<ProviderRegistry>();
        async Task Passed(string why)
        {
            registry.ForgetModels();
            Assert.Equal(("anthropic/b", true), await Answer(await env.Chat(key, "hi")));
        }

        // the provider is off
        await env.Exec("update ai_providers set enabled = false where id = 'openai'"); await Passed("off");
        await env.Exec("update ai_providers set enabled = true where id = 'openai'");
        // not signed in: at the list, or at the call
        stubs.OpenAi.ListFails = "not_signed_in"; await Passed("no key"); stubs.OpenAi.ListFails = null;
        foreach (var code in new[] { "not_signed_in", "plan_limit", "unsupported_input" })
        {
            var calls = stubs.OpenAi.Calls;
            stubs.OpenAi.FailsBefore = code; await Passed(code);
            Assert.Equal(calls + 1, stubs.OpenAi.Calls);
        }
        stubs.OpenAi.FailsBefore = null;
        // the model is gone at the provider
        await env.Exec("update ai_apps set model_order = array['openai/gone','anthropic/b'] where id = $1", id); await Passed("unknown");
        // the model is no longer allowed (a row written around the services)
        await env.Exec("update ai_apps set model_order = array['openai/a','anthropic/b'], allowed = array['anthropic'] where id = $1", id); await Passed("not allowed");
        await env.Exec("update ai_apps set allowed = array['openai','anthropic'] where id = $1", id);
        // it cannot take what the message carries
        stubs.OpenAi.Images = false;
        registry.ForgetModels();
        Assert.Equal(("anthropic/b", true), await Answer(await Picture(env, key)));
        stubs.OpenAi.Images = true;

        // nothing left: the refusal of the first that was tried, in both ways of failing
        stubs.OpenAi.FailsBefore = "plan_limit"; stubs.Anthropic.FailsBefore = "not_signed_in";
        var (a, b) = (stubs.OpenAi.Calls, stubs.Anthropic.Calls);
        var none = await env.Chat(key, "hi");
        Assert.Equal((HttpStatusCode.TooManyRequests, "plan_limit"), (none.StatusCode, await Code(none)));
        Assert.Equal((a + 1, b + 1), (stubs.OpenAi.Calls, stubs.Anthropic.Calls));
        await env.Exec("update ai_providers set enabled = false where id = 'openai'");
        Assert.Equal("provider_off", await Code(await env.Chat(key, "hi")));
        Assert.Equal((a + 1, b + 2), (stubs.OpenAi.Calls, stubs.Anthropic.Calls));
    }

    [Fact]
    public async Task Another_error_is_the_answer_and_after_the_first_piece_there_is_no_second_try()
    {
        var (env, stubs) = await Begin();
        await using var _ = env;
        var (id, key) = await env.NewApp(allowed: ["openai", "anthropic"]);
        await Order(env, id, "openai/a", "anthropic/b");

        stubs.OpenAi.FailsBefore = "provider_error";
        var refused = await env.Chat(key, "hi");
        Assert.Equal((HttpStatusCode.BadGateway, "provider_error"), (refused.StatusCode, await Code(refused)));
        stubs.OpenAi.FailsBefore = null;
        stubs.OpenAi.ListFails = "provider_unavailable";
        env.Svc<ProviderRegistry>().ForgetModels();
        Assert.Equal("provider_unavailable", await Code(await env.Chat(key, "hi")));
        stubs.OpenAi.ListFails = null;

        // a limit after the first piece: the answer is that failure, whole and as a stream
        stubs.OpenAi.FailsAfter = "plan_limit";
        Assert.Equal("plan_limit", await Code(await env.Chat(key, "hi")));
        var sse = await (await env.Chat(key, "hi", stream: true)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("plan_limit", sse);
        Assert.DoesNotContain("anthropic", sse);
        Assert.Equal(0, stubs.Anthropic.Calls);
    }

    [Fact]
    public async Task The_call_is_booked_once_under_the_model_that_answered_and_the_budget_holds()
    {
        var (env, stubs) = await Begin();
        await using var _ = env;
        var (id, key) = await env.NewApp(allowed: ["openai", "anthropic"], daily: 2000);
        await Order(env, id, "openai/a", "anthropic/b");
        stubs.OpenAi.FailsBefore = "plan_limit";
        Assert.Equal(("anthropic/b", true), await Answer(await env.Chat(key, "hi")));
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_usage where app_id = $1", id));
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_usage where app_id = $1 and provider = 'anthropic' and model = 'b' and requests = 1 and ok = 1 and fallback_requests = 1", id));
        // the budget is checked before any candidate is called
        await env.Exec("update ai_apps set daily_tokens = 1 where id = $1", id);
        var (a, b) = (stubs.OpenAi.Calls, stubs.Anthropic.Calls);
        Assert.Equal("budget_exceeded", await Code(await env.Chat(key, "hi")));
        Assert.Equal((a, b), (stubs.OpenAi.Calls, stubs.Anthropic.Calls));
        // nothing left after a call: one failed booking, under the model that was called last
        await env.Exec("update ai_apps set daily_tokens = null where id = $1", id);
        stubs.Anthropic.FailsBefore = "plan_limit";
        Assert.Equal("plan_limit", await Code(await env.Chat(key, "hi")));
        Assert.Equal(1L, await env.Scalar("select coalesce(sum(failed), 0)::bigint from ai_usage where app_id = $1", id));
    }

    [Fact]
    public async Task A_model_that_is_not_in_the_order_and_not_chosen_is_never_used_and_a_sensitive_app_stays_with_trusted_providers()
    {
        var (env, stubs) = await Begin();
        await using var _ = env;
        var (id, key) = await env.NewApp(allowed: ["openai", "anthropic", "openrouter"], fallback: "anthropic/a");
        await Order(env, id, "openai/a");
        stubs.OpenAi.FailsBefore = "plan_limit";
        var limited = await env.Chat(key, "hi", model: "anthropic/b");
        Assert.Equal((HttpStatusCode.TooManyRequests, "plan_limit"), (limited.StatusCode, await Code(limited)));
        Assert.Equal(0, stubs.Anthropic.Calls);          // neither the named model nor the fallback

        // a row written around the services: the sensitive app never reaches the provider that is not trusted
        await env.Exec("update ai_apps set sensitive = true, model_order = array['openrouter/a','anthropic/a'] where id = $1", id);
        Assert.Equal(("anthropic/a", true), await Answer(await env.Chat(key, "hi")));
        await env.Exec("update ai_apps set model_order = array['openrouter/a'] where id = $1", id);
        Assert.Equal("model_not_allowed", await Code(await env.Chat(key, "hi")));
    }

    [Fact]
    public async Task The_order_takes_only_what_the_app_may_use_is_written_to_the_history_and_loses_what_is_narrowed_away()
    {
        var (env, _) = await Begin();
        await using var __ = env;
        var (id, _) = await env.NewApp(allowed: ["openai/a", "anthropic", "openrouter"]);
        async Task<string?> Set(string mode, params string[] models) => (await env.Run(env.Svc<SetAppOrder>(), new AppOrder(id, models, mode))).Error?.Code;
        foreach (var wrong in new string[][] { ["openai/b"], ["fake/echo"], ["openai"], [""], ["openai/a", "openai/a"], ["anthropic/1", "anthropic/2", "anthropic/3", "anthropic/4", "anthropic/5", "anthropic/6"] })
            Assert.Equal("invalid", await Set("order", wrong));
        Assert.Equal("invalid", await Set("cheapest", "openai/a"));
        Assert.Equal(0L, await env.Scalar("select cardinality(model_order)::bigint from ai_apps where id = $1", id));
        Assert.Equal(ErrorKind.NotFound, (await env.Run(env.Svc<SetAppOrder>(), new AppOrder(Guid.NewGuid(), [], "order"))).Error!.Kind);

        Assert.Null(await Set("room", "openai/a", "openrouter/x/y:free", "anthropic/b"));
        Assert.Null(await Set("room", "openai/a", "openrouter/x/y:free", "anthropic/b"));          // unchanged: no second line
        Assert.Equal(1L, await env.Scalar("select count(*) from account_audit where event = 'ai.app.order' and detail = 'Notes room openai/a openrouter/x/y:free anthropic/b'"));
        var info = env.Svc<SetAppOrder>().Info;
        Assert.True(info.Danger == Danger.Dangerous && info.GoesOut == true);

        // narrowing through the app's form and through the sensitive switch takes entries out, the rest keeps its order
        var now = new AppInput("Notes", ["openai/a", "openrouter"], null, null, 60, false, ["ai"], false, null);
        await env.Ok(env.Svc<UpdateApp>(), new AppChange(id, now));
        Assert.Equal("openai/a openrouter/x/y:free", await env.Kit.Data.ScalarAsync<string>("select array_to_string(model_order, ' ') from ai_apps where id = $1", TestContext.Current.CancellationToken, id));
        await env.Ok(env.Svc<WidenApp>(), new AppChange(id, now with { Allowed = ["openai/a"], Sensitive = true }));
        Assert.Equal("openai/a", await env.Kit.Data.ScalarAsync<string>("select array_to_string(model_order, ' ') from ai_apps where id = $1", TestContext.Current.CancellationToken, id));
        Assert.Equal("invalid", await Set("order", "openrouter/x/y:free"));
        // an empty order takes it away
        Assert.Null(await Set("order"));
    }
}
