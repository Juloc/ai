using System.Net;
using System.Text;
using Ai.Integrations;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>What is left at each provider, with a made-up server in the place of OpenRouter (no network, no real key).</summary>
public sealed class RoomTests
{
    private const string Prices = """{"data":[{"id":"anthropic/claude-sonnet-4.5","pricing":{"prompt":"0.000003","completion":"0.000015"}},{"id":"anthropic/claude-sonnet-4.5:thinking","pricing":{"prompt":"0.001","completion":"0.001"}},{"id":"openai/gpt-4o","pricing":{"prompt":"0.0000025","completion":"0.00001"}},{"id":"openrouter/auto","pricing":{"prompt":"-1","completion":"-1"}}]}""";
    private const string Key = """{"data":{"limit":20,"limit_remaining":5,"usage":15,"usage_monthly":4,"limit_reset":"monthly"}}""";

    private sealed class Server : HttpMessageHandler
    {
        public int Keys, Lists;
        public bool Hangs, Refuses;
        /// <summary>An answer waits for this (a slow provider).</summary>
        public Task? Gate;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/key", StringComparison.Ordinal)) Interlocked.Increment(ref Keys); else Interlocked.Increment(ref Lists);
            if (Hangs) await Task.Delay(Timeout.Infinite, ct);
            if (Gate is { } wait) await wait.WaitAsync(ct);
            if (Refuses) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            var body = path.EndsWith("/key", StringComparison.Ordinal) ? Key : Prices;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static async Task<Env> Begin(Server server, TimeSpan? timeout = null, TimeSpan? priceWait = null)
    {
        var stubs = new AppOrderTests.Stubs();
        var env = await Start(replace: s =>
        {
            s.AddSingleton(sp => new ProviderRegistry(
                [stubs.OpenAi, stubs.Anthropic, new OpenRouterProvider(_ => Task.FromResult<string?>("test-only"), server), new FakeAiProvider()], sp.GetRequiredService<CodexBridge>(), sp.GetRequiredService<ProviderStore>(),
                sp.GetRequiredService<AiSettingsStore>(), sp.GetRequiredService<CodexCheckStore>(), sp.GetRequiredService<TimeProvider>()));
            s.AddSingleton(new OpenRouterPrices(server));
            if (timeout is not null || priceWait is not null) s.AddSingleton(sp => new ProviderRoom(sp.GetRequiredService<ProviderRegistry>(), sp.GetRequiredService<ProviderStore>(), sp.GetRequiredService<AiUsageStore>(), sp.GetRequiredService<CodexReserve>(),
                sp.GetRequiredService<OpenRouterPrices>(), sp.GetRequiredService<TimeProvider>()) { AskTimeout = timeout ?? TimeSpan.FromSeconds(10), PriceWait = priceWait ?? TimeSpan.FromSeconds(2) });
        });
        var box = env.Svc<SecretBox>();
        foreach (var id in new[] { "openai", "anthropic", "openrouter" })
            await env.Exec("insert into ai_providers (id, enabled, sealed_key) values ($1, true, $2)", id, ProviderStore.Seal(box, id, "test-only"));
        return env;
    }

    private static Task Used(Env env, Guid app, string provider, string model, long tin, long tout) => env.Exec(
        "insert into ai_usage (day, app_id, provider, model, requests, ok, failed, aborted, tokens_in, tokens_out, millis) values ((now() at time zone 'utc')::date, $1, $2, $3, 1, 1, 0, 0, $4, $5, 1)", app, provider, model, tin, tout);

    private static async Task<Dictionary<string, RoomOfProvider>> Read(Env env)
    {
        var r = await env.Run(env.Svc<ReadRoom>(), new None());
        Assert.True(r.Ok, r.Error?.Code);
        return r.Value.ToDictionary(x => x.Provider);
    }

    [Theory]
    [InlineData("anthropic", "claude-sonnet-4-5-20250929", 3)]
    [InlineData("anthropic", "claude-sonnet-4-5", 3)]
    [InlineData("openai", "gpt-4o", 2.5)]
    [InlineData("openai", "gpt-4o-2024-08-06", 2.5)]
    public void A_price_is_found_although_dots_dashes_and_dates_differ(string provider, string model, double input)
    {
        var list = new Dictionary<string, TokenPrice> { ["anthropic/claude-sonnet-4.5"] = new(3, 15), ["openai/gpt-4o"] = new(2.5m, 10), ["openai/gpt-4o-mini:free"] = new(0, 0) };
        Assert.Equal((decimal)input, ProviderRoom.PriceOf(list, provider, model)!.Input);
        Assert.Null(ProviderRoom.PriceOf(list, provider, "gpt-4o-mini"));
        Assert.Null(ProviderRoom.PriceOf(list, "anthropic", "gpt-4o"));
    }

    [Fact]
    public async Task What_is_left_comes_from_the_key_or_from_the_amount_and_is_asked_once()
    {
        var server = new Server();
        await using var env = await Begin(server);
        var (id, _) = await env.NewApp();
        await Used(env, id, "anthropic", "claude-sonnet-4-5", 1_000_000, 100_000);          // 3 + 1.5 dollars
        await Used(env, id, "openai", "gpt-4o", 1_000_000, 0);
        await Used(env, id, "openai", "unheard-of", 10, 10);
        await env.Ok(env.Svc<SetProviderAmount>(), new ProviderAmount("anthropic", 9));
        await env.Ok(env.Svc<SetProviderAmount>(), new ProviderAmount("openai", 100));

        var rooms = await Read(env);
        Assert.Equal(["anthropic", "openai", "openrouter"], rooms.Keys.Order());
        Assert.Equal((4.5m, 50.0, 9), (rooms["anthropic"].EstimatedDollars!.Value, rooms["anthropic"].LeftPercent!.Value, rooms["anthropic"].Amount!.Value));
        Assert.True(rooms["anthropic"].EstimateComplete);
        // one model has no price: the tokens and the known part, but no share
        Assert.Equal((2.5m, false), (rooms["openai"].EstimatedDollars!.Value, rooms["openai"].EstimateComplete));
        Assert.Null(rooms["openai"].LeftPercent);
        Assert.Null(rooms["openai"].Models!.Single(m => m.Model == "unheard-of").Dollars);
        Assert.Equal((true, 25.0, 5m), (rooms["openrouter"].Known, rooms["openrouter"].LeftPercent!.Value, rooms["openrouter"].Credit!.Remaining!.Value));

        await Read(env);
        Assert.Equal((1, 1), (server.Keys, server.Lists));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_provider_that_hangs_or_refuses_is_not_known_and_is_not_asked_again_at_once(bool hangs, bool refuses)
    {
        var server = new Server { Hangs = hangs, Refuses = refuses };
        await using var env = await Begin(server, TimeSpan.FromMilliseconds(200));
        var (id, _) = await env.NewApp();
        await Used(env, id, "anthropic", "claude-sonnet-4-5", 100, 100);
        await env.Ok(env.Svc<SetProviderAmount>(), new ProviderAmount("anthropic", 9));
        for (var i = 0; i < 2; i++)
        {
            var rooms = await Read(env);
            Assert.False(rooms["openrouter"].Known);
            Assert.Null(rooms["openrouter"].LeftPercent);
            Assert.Null(rooms["anthropic"].EstimatedDollars);          // tokens only
            Assert.Null(rooms["anthropic"].LeftPercent);
            Assert.Equal(100, rooms["anthropic"].Models!.Single().TokensIn);
        }
        Assert.Equal((1, 1), (server.Keys, server.Lists));
    }

    [Fact]
    public async Task An_app_asks_prices_only_for_a_typed_amount_and_never_waits_long_for_them()
    {
        var server = new Server();
        await using var env = await Begin(server, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(200));
        var (id, _) = await env.NewApp();
        await Used(env, id, "anthropic", "claude-sonnet-4-5", 1_000_000, 0);
        var room = env.Svc<ProviderRoom>();
        Assert.Null(await room.LeftForAppAsync("anthropic", TestContext.Current.CancellationToken));
        Assert.Equal(0, server.Lists);

        server.Hangs = true;
        await env.Ok(env.Svc<SetProviderAmount>(), new ProviderAmount("anthropic", 6));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await room.LeftForAppAsync("anthropic", TestContext.Current.CancellationToken));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
        Assert.Equal(1, server.Lists);
    }

    [Fact]
    public async Task A_slow_key_is_waited_for_only_shortly_and_the_read_goes_on_and_is_kept()
    {
        var server = new Server();
        await using var env = await Begin(server, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(200));
        var room = env.Svc<ProviderRoom>();
        var gate = new TaskCompletionSource();
        server.Gate = gate.Task;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Null(await room.LeftForAppAsync("openrouter", TestContext.Current.CancellationToken));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
        Assert.Equal(1, server.Keys);
        gate.SetResult();
        double? left = null;
        for (var i = 0; i < 100 && left is null; i++) { await Task.Delay(50, TestContext.Current.CancellationToken); left = await room.LeftForAppAsync("openrouter", TestContext.Current.CancellationToken); }
        Assert.Equal(25, left);
        Assert.Equal(1, server.Keys);          // the first read, kept: nobody asked again
    }

    [Fact]
    public async Task The_amount_is_0_to_10000_dollars_of_a_provider_that_is_paid_by_use()
    {
        await using var env = await Begin(new Server());
        async Task<string?> Set(string id, int? dollars) => (await env.Run(env.Svc<SetProviderAmount>(), new ProviderAmount(id, dollars))).Error?.Code;
        foreach (var (id, dollars) in new[] { ("openai", -1), ("openai", 10_001), ("codex", 5), ("fake", 5) }) Assert.NotNull(await Set(id, dollars));
        Assert.Null(await Set("openai", 0));
        Assert.Null(await Set("openai", 10_000));
        Assert.Null(await Set("openai", 10_000));
        Assert.Null(await Set("openai", null));
        Assert.Equal(3L, await env.Scalar("select count(*) from account_audit where event = 'ai.provider.amount'"));
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_providers where monthly_dollars is not null"));
        Assert.True(env.Svc<ReadRoom>().Info.Permission == "ai.read" && env.Svc<SetProviderAmount>().Info.Permission == "ai.write");
    }
}
