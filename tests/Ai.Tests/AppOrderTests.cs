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
        public int Calls, ListCalls;
        /// <summary>The model list waits for this (a provider that hangs).</summary>
        public Task? Hold;

        public Task<AiProviderState> GetStateAsync(CancellationToken ct) => Task.FromResult(new AiProviderState("ready"));
        public async Task<IReadOnlyList<AiModel>> ListModelsAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref ListCalls);
            if (Hold is { } wait) await wait.WaitAsync(ct);
            if (ListFails is { } code) throw new AiProviderException(code, "list");
            return [new AiModel("a", "A", [], null), new AiModel("b", "B", [], null), new AiModel("f", "F", [], null, Free: true)];
        }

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

    private static async Task Order(Env env, Guid app, params string[] models) => await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(app, models, Candidates.ByOrder));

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

        // a choice for the task goes before the order (only a model of the order is released)
        await env.Exec("insert into ai_app_purposes (app_id, key, kind, name_de, name_en, model) values ($1, 'write', 'text', 'n', 'n', 'anthropic/b')", id);
        Assert.Equal(("anthropic/b", false), await Answer(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { purpose = "write", messages = new[] { new { role = "user", content = "hi" } } })));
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
        foreach (var wrong in new string[][] { ["nobody/x"], ["openai"], [""], ["openai/a", "openai/a"], ["anthropic/1", "anthropic/2", "anthropic/3", "anthropic/4", "anthropic/5", "anthropic/6"] })
            Assert.Equal("invalid", await Set("order", wrong));
        // not allowed yet: only the confirmed service takes it (see the next test)
        Assert.Equal("order_needs_proof", await Set("order", "openai/b"));
        Assert.Equal("invalid", await Set("cheapest", "openai/a"));
        Assert.Equal(0L, await env.Scalar("select cardinality(model_order)::bigint from ai_apps where id = $1", id));
        Assert.Equal(ErrorKind.NotFound, (await env.Run(env.Svc<SetAppOrder>(), new AppOrder(Guid.NewGuid(), [], "order"))).Error!.Kind);

        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, ["openai/a", "openrouter/x/y:free", "anthropic/b"], "room"));
        Assert.Null(await Set("room", "openai/a", "openrouter/x/y:free", "anthropic/b"));          // unchanged: no second line
        Assert.Equal(1L, await env.Scalar("select count(*) from account_audit where event = 'ai.app.order.widen' and detail = 'Notes room openai/a openrouter/x/y:free anthropic/b'"));
        var info = env.Svc<SetAppOrder>().Info;
        Assert.True(info.Danger == Danger.Dangerous && info.GoesOut == true);

        // narrowing through the app's form and through the sensitive switch takes entries out, the rest keeps its order
        var now = new AppInput("Notes", ["openai/a", "openrouter"], null, null, 60, false, ["ai"], false, null);
        await env.Ok(env.Svc<UpdateApp>(), new AppChange(id, now));
        Assert.Equal("openai/a openrouter/x/y:free", await env.Kit.Data.ScalarAsync<string>("select array_to_string(model_order, ' ') from ai_apps where id = $1", TestContext.Current.CancellationToken, id));
        await env.Ok(env.Svc<WidenApp>(), new AppChange(id, now with { Allowed = ["openai/a"], Sensitive = true }));
        Assert.Equal("openai/a", await env.Kit.Data.ScalarAsync<string>("select array_to_string(model_order, ' ') from ai_apps where id = $1", TestContext.Current.CancellationToken, id));
        Assert.Equal("invalid", await Set("order", "openrouter/x/y:free"));
        // taking the order away releases everything allowed again: the confirmed service only
        Assert.Equal("order_needs_proof", await Set("order"));
        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, [], "order"));
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_apps where id = $1 and model_order is null", id));
    }

    [Fact]
    public async Task Taking_an_order_away_releases_more_and_needs_the_proof_also_when_it_is_empty()
    {
        var (env, _) = await Begin();
        await using var __ = env;
        var (id, _) = await env.NewApp(allowed: ["openai", "anthropic"]);
        async Task<string> Row() => (await env.Kit.Data.ScalarAsync<string>("select coalesce('[' || array_to_string(model_order, ' ') || ']', '-') from ai_apps where id = $1", TestContext.Current.CancellationToken, id))!;
        async Task<string?> Set(AppOrder order) => (await env.Run(env.Svc<SetAppOrder>(), order)).Error?.Code;
        var away = new AppOrder(id, [], "order");
        // no order to take away: nothing happens
        Assert.Null(await Set(away));

        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, ["openai/a"], "order"));
        Assert.Equal("order_needs_proof", await Set(away));
        Assert.Equal("[openai/a]", await Row());
        // releasing nothing gives nothing away
        Assert.Null(await Set(away with { Nothing = true }));
        Assert.Equal("[]", await Row());
        Assert.Equal("order_needs_proof", await Set(away));
        Assert.Equal("[]", await Row());
        await env.Ok(env.Svc<WidenAppOrder>(), away);
        Assert.Equal("-", await Row());
    }

    [Fact]
    public async Task A_change_made_on_an_older_order_writes_nothing()
    {
        var (env, _) = await Begin();
        await using var __ = env;
        var (id, _) = await env.NewApp(allowed: ["openai", "anthropic"]);
        async Task<string> Row() => (await env.Kit.Data.ScalarAsync<string>("select order_mode || ' ' || coalesce(array_to_string(model_order, ' '), '-') from ai_apps where id = $1", TestContext.Current.CancellationToken, id))!;
        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, ["openai/a", "anthropic/b"], "order", Was: null, WasMode: "order"));
        // one press switches anthropic off; another one, made on the state before it, would bring it back
        await env.Ok(env.Svc<SetAppOrder>(), new AppOrder(id, ["openai/a"], "order", Was: ["openai/a", "anthropic/b"], WasMode: "order"));
        var stale = new AppOrder(id, ["anthropic/b", "openai/a"], "order", Was: ["openai/a", "anthropic/b"], WasMode: "order");
        foreach (var order in new[] { stale, stale with { Was = null }, stale with { Was = ["openai/a"], WasMode = "room" } })
        {
            Assert.Equal("order_changed", (await env.Run(env.Svc<SetAppOrder>(), order)).Error?.Code);
            var widened = await env.Run(env.Svc<WidenAppOrder>(), order);
            Assert.Equal((ErrorKind.Conflict, "order_changed"), (widened.Error!.Kind, widened.Error.Code));
        }
        Assert.Equal("order openai/a", await Row());
        // without what the sender saw, nothing is compared (a tool may leave it out)
        await env.Ok(env.Svc<SetAppOrder>(), new AppOrder(id, ["openai/a"], "room"));
        Assert.Equal("room openai/a", await Row());
    }

    [Fact]
    public async Task A_paid_or_not_yet_allowed_entry_needs_the_proof_and_the_confirmed_one_adds_it_to_the_allowed_list()
    {
        var (env, _) = await Begin();
        await using var __ = env;
        var (id, _) = await env.NewApp(allowed: ["openai", "anthropic", "codex"], fallback: "anthropic/a");
        async Task<string?> Set(params string[] models) => (await env.Run(env.Svc<SetAppOrder>(), new AppOrder(id, models, "order"))).Error?.Code;

        Assert.Equal("order_needs_proof", await Set("openai/a"));
        Assert.Equal("order_needs_proof", await Set("openai/f", "openai/a"));
        // a plan, a free model and the fallback of now cost nothing new
        Assert.Null(await Set("codex/x", "openai/f", "anthropic/a"));
        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, ["openai/a", "openai/b"], "order"));
        // reordering and removing stay as they are
        Assert.Null(await Set("openai/b", "openai/a"));
        Assert.Null(await Set("openai/b"));
        Assert.Equal("order_needs_proof", await Set("openai/b", "openai/a"));
        // a list that cannot be read: nothing of it counts as free
        env.Svc<ProviderRegistry>().ForgetModels();
        await env.Exec("update ai_providers set enabled = false where id = 'openai'");
        Assert.Equal("order_needs_proof", await Set("openai/b", "openai/f"));
        Assert.NotNull(env.Svc<WidenAppOrder>().Info.StepUp);
        Assert.False(ToolMarks.IsTool(typeof(WidenAppOrder)));
    }

    [Fact]
    public async Task The_confirmed_order_widens_the_allowed_list_and_never_narrows_it_nor_lets_a_sensitive_app_out()
    {
        var (env, _) = await Begin();
        await using var __ = env;
        var (id, _) = await env.NewApp(allowed: ["openai/a", "anthropic"]);
        async Task<string> Allowed(Guid app) => (await env.Kit.Data.ScalarAsync<string>("select array_to_string(allowed, ' ') from ai_apps where id = $1", TestContext.Current.CancellationToken, app))!;

        // a free model that is not allowed yet is as much a widening as a paid one
        Assert.Equal("order_needs_proof", (await env.Run(env.Svc<SetAppOrder>(), new AppOrder(id, ["openai/f"], "order"))).Error?.Code);
        Assert.Equal("openai/a anthropic", await Allowed(id));
        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, ["openai/b", "anthropic/a", "codex/x"], "order"));
        Assert.Equal("openai/a anthropic openai/b codex/x", await Allowed(id));
        Assert.Equal(1L, await env.Scalar("select count(*) from account_audit where event = 'ai.app.order.widen' and detail = 'Notes order openai/b anthropic/a codex/x allowed+ openai/b codex/x'"));
        // a shorter order takes nothing from the list
        await env.Ok(env.Svc<SetAppOrder>(), new AppOrder(id, ["anthropic/a"], "order"));
        Assert.Equal("openai/a anthropic openai/b codex/x", await Allowed(id));
        // the list holds at most 40 entries
        await env.Exec("update ai_apps set allowed = $2 where id = $1", id, Enumerable.Range(0, 39).Select(i => "openai/m" + i).ToArray());
        Assert.Equal("invalid", (await env.Run(env.Svc<WidenAppOrder>(), new AppOrder(id, ["openai/a", "openai/b"], "order"))).Error?.Code);

        var (bank, _) = await env.NewApp("Bank", allowed: ["openai"], sensitive: true);
        Assert.Equal("invalid", (await env.Run(env.Svc<WidenAppOrder>(), new AppOrder(bank, ["openrouter/x/y:free"], "order"))).Error?.Code);
        Assert.Equal("openai", await Allowed(bank));
    }

    [Fact]
    public async Task A_preset_is_worked_out_by_the_server_and_forgotten_when_the_order_changes_by_hand_or_is_narrowed()
    {
        var (env, _) = await Begin();
        await using var __ = env;
        var (id, _) = await env.NewApp(allowed: ["openai"]);
        async Task<string> Row() => (await env.Kit.Data.ScalarAsync<string>("select coalesce(order_preset, '-') || ' ' || order_mode || ' ' || coalesce(array_to_string(model_order, ' '), '-') from ai_apps where id = $1", TestContext.Current.CancellationToken, id))!;
        async Task<string?> Set(AppOrder order) => (await env.Run(env.Svc<SetAppOrder>(), order)).Error?.Code;

        Assert.Equal("invalid", await Set(new AppOrder(id, [], "order", "cheapest")));
        // no family and no plan among these providers: nothing for the best one, and that is not "no order"
        Assert.Equal("preset_empty", await Set(new AppOrder(id, [], "order", "best")));
        // the free pick is at a provider the app may not use yet: the proof
        Assert.Equal("order_needs_proof", await Set(new AppOrder(id, [], "order", "save")));
        Assert.Equal("- order -", await Row());
        // the models and the mode sent with a key do not count
        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, ["openai/a"], "room", "save"));
        Assert.Equal("save order anthropic/f", await Row());

        await env.Ok(env.Svc<SetAppOrder>(), new AppOrder(id, ["anthropic/f"], "order"));          // the same by hand is no change
        Assert.Equal("save order anthropic/f", await Row());
        await env.Ok(env.Svc<SetAppOrder>(), new AppOrder(id, ["anthropic/f"], "room"));
        Assert.Equal("- room anthropic/f", await Row());
        await env.Ok(env.Svc<SetAppOrder>(), new AppOrder(id, [], "order", "save"));
        Assert.Equal("save order anthropic/f", await Row());
        await env.Ok(env.Svc<UpdateApp>(), new AppChange(id, new AppInput("Notes", ["openai"], null, null, 60, false, ["ai"], false, null)));
        Assert.Equal("- order ", await Row());
    }

    [Fact]
    public async Task An_order_that_narrowing_empties_never_becomes_no_order()
    {
        var (env, stubs) = await Begin();
        await using var _ = env;
        var (id, key) = await env.NewApp(allowed: ["openai", "anthropic"], fallback: null);
        await Order(env, id, "openai/a");

        var saved = await env.Run(env.Svc<UpdateApp>(), new AppChange(id, new AppInput("Notes", ["anthropic"], null, null, 60, false, ["ai"], false, null)));
        Assert.True(saved.Value.OrderEmptied);
        var refused = await env.Chat(key, "hi", model: "anthropic/a");
        Assert.Equal((HttpStatusCode.Forbidden, "order_empty"), (refused.StatusCode, await Code(refused)));
        Assert.Equal(0, stubs.Anthropic.Calls);
        // nothing is released any more: a choice stored for a task does not answer either
        await env.Exec("insert into ai_app_purposes (app_id, key, kind, name_de, name_en, model) values ($1, 'write', 'text', 'n', 'n', 'anthropic/b')", id);
        Assert.Equal("order_empty", await Code(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { purpose = "write", messages = new[] { new { role = "user", content = "hi" } } })));
        Assert.Equal(0, stubs.Anthropic.Calls);
        // a later change keeps it emptied; only an empty list takes the order away
        var again = await env.Run(env.Svc<UpdateApp>(), new AppChange(id, new AppInput("Notes", ["anthropic"], null, null, 50, false, ["ai"], false, null)));
        Assert.False(again.Value.OrderEmptied);
        Assert.Equal("order_empty", await Code(await env.Chat(key, "hi", model: "anthropic/a")));
        Assert.Equal("order_needs_proof", (await env.Run(env.Svc<SetAppOrder>(), new AppOrder(id, [], "order"))).Error?.Code);
        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, [], "order"));
        Assert.Equal(("anthropic/a", false), await Answer(await env.Chat(key, "hi", model: "anthropic/a")));
    }

    [Fact]
    public async Task Used_up_credit_passes_over_and_is_the_answer_when_nothing_is_left()
    {
        var (env, stubs) = await Begin();
        await using var _ = env;
        var (id, key) = await env.NewApp(allowed: ["openai", "anthropic"], fallback: "anthropic/a");
        stubs.OpenAi.FailsBefore = "no_credit";
        // without an order the fallback steps in, with one the next of the order
        Assert.Equal(("anthropic/a", true), await Answer(await env.Chat(key, "hi", model: "openai/a")));
        await Order(env, id, "openai/a", "anthropic/b");
        Assert.Equal(("anthropic/b", true), await Answer(await env.Chat(key, "hi")));
        stubs.Anthropic.FailsBefore = "no_credit";
        var none = await env.Chat(key, "hi");
        Assert.Equal((HttpStatusCode.TooManyRequests, "no_credit"), (none.StatusCode, await Code(none)));
    }

    [Fact]
    public async Task Most_room_uses_only_the_lists_that_are_kept_and_reads_the_others_behind_the_back()
    {
        var (env, stubs) = await Begin();
        await using var _ = env;
        var (id, key) = await env.NewApp(allowed: ["openai", "anthropic"]);
        await env.Ok(env.Svc<WidenAppOrder>(), new AppOrder(id, ["anthropic/a", "openai/f"], Candidates.ByRoom));

        // nothing kept yet, and one list hangs: the call does not wait and takes the free one as paid
        var hang = new TaskCompletionSource();
        stubs.OpenAi.Hold = hang.Task;
        Assert.Equal(("anthropic/a", false), await Answer(await env.Chat(key, "hi")));
        Assert.Equal(("anthropic/a", false), await Answer(await env.Chat(key, "hi")));
        Assert.Equal(1, stubs.OpenAi.ListCalls);
        hang.SetResult();
        var registry = env.Svc<ProviderRegistry>();
        for (var i = 0; i < 100 && registry.CachedModels(stubs.OpenAi) is null; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        Assert.Equal(("openai/f", false), await Answer(await env.Chat(key, "hi")));

        // a list that cannot be read is not asked again for a while
        registry.ForgetModels();
        stubs.OpenAi.ListFails = "provider_unavailable";
        var before = stubs.OpenAi.ListCalls;
        Assert.Null(registry.CachedModels(stubs.OpenAi));
        for (var i = 0; i < 100 && stubs.OpenAi.ListCalls == before; i++) await Task.Delay(20, TestContext.Current.CancellationToken);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Null(registry.CachedModels(stubs.OpenAi));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(before + 1, stubs.OpenAi.ListCalls);
    }
}
