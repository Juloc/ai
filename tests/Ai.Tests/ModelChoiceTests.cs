using System.Net;
using System.Text;
using Ai.Integrations;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>The model choice, "Nur Gratis-Modelle" and the button "Verbinden" (docs/DECISIONS.md, 22 Dec): what protects (server refusals, no key in any answer or log, favourites of one person) and the pure grouping.</summary>
public sealed class ModelChoiceTests
{
    private const string Good = "sk-or-test-good-key-not-real-0001";
    private const string Bad = "sk-or-test-wrong-key-not-real-0002";
    private const string Free = "openrouter/maker/free-one:free";
    private const string Paid = "openrouter/maker/paid-one";
    private const string PerRequest = "openrouter/maker/song:free";          // 0 per token, a price per request: paid, whatever its name says

    /// <summary>OpenRouter in memory: the key endpoint refuses a wrong key, the model list is public, a chat call is counted.</summary>
    private sealed class Router : HttpMessageHandler
    {
        public int Chats, Spoken;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var good = request.Headers.Authorization?.Parameter == Good;
            if (path.EndsWith("/audio/speech/models", StringComparison.Ordinal))          // named ":free", and yet a price per request
                return Answer(HttpStatusCode.OK, """{"data":[{"id":"maker/voice:free","name":"Voice","output_modalities":[{"type":"speech","supported_parameters":{"response_format":{"type":"enum","values":["mp3"]}}}],"pricing":{"prompt":"0","completion":"0","request":"0.04"}}]}""");
            if (path.EndsWith("/audio/speech", StringComparison.Ordinal)) Interlocked.Increment(ref Spoken);
            if (path.EndsWith("/key", StringComparison.Ordinal)) return Answer(good ? HttpStatusCode.OK : HttpStatusCode.Unauthorized, """{"data":{}}""");
            if (path.EndsWith("/models", StringComparison.Ordinal) && !path.Contains("speech", StringComparison.Ordinal))
                return Answer(HttpStatusCode.OK, """{"data":[{"id":"maker/free-one:free","name":"Maker: Free One (free)","context_length":128000,"pricing":{"prompt":"0","completion":"0"}},{"id":"maker/paid-one","name":"Maker: Paid One","context_length":200000,"pricing":{"prompt":"0.000002","completion":"0.000004"}},{"id":"maker/song:free","name":"Maker: Song","architecture":{"output_modalities":["text","audio"]},"pricing":{"prompt":"0","completion":"0","request":"0.04"}}]}""");
            if (path.EndsWith("/chat/completions", StringComparison.Ordinal)) Interlocked.Increment(ref Chats);
            return Answer(HttpStatusCode.OK, "data: {\"choices\":[{\"delta\":{\"content\":\"ok\"}}]}\n\ndata: [DONE]\n\n", "text/event-stream");
        }

        private static Task<HttpResponseMessage> Answer(HttpStatusCode code, string body, string type = "application/json") =>
            Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, type) });
    }

    private sealed class Probe(Router router) : ProviderProbe
    {
        public override IAiProvider? With(string id, string key) => id == "openrouter" ? new OpenRouterProvider(_ => Task.FromResult<string?>(key), router) : null;
    }

    private static Task<Env> StartWithRouter(Router router) => Start(replace: services =>
    {
        services.AddSingleton<ProviderProbe>(new Probe(router));
        services.AddSingleton(sp =>
        {
            var store = sp.GetRequiredService<ProviderStore>();
            var list = new List<IAiProvider> { sp.GetRequiredService<CodexBridge>(), new OpenRouterProvider(ct => store.GetKeyAsync("openrouter", ct), router), new FakeAiProvider() };
            return new ProviderRegistry(list, sp.GetRequiredService<CodexBridge>(), store, sp.GetRequiredService<AiSettingsStore>(), sp.GetRequiredService<CodexCheckStore>(), sp.GetRequiredService<TimeProvider>());
        });
    });

    private static async Task<Result<TOut>> RunAs<TIn, TOut>(Env env, string token, Service<TIn, TOut> service, TIn input, bool press = true)
    {
        await using var scope = env.Kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        rs.SetClient(new ClientInfo("192.0.2.7", "test", "192.0.2.7"));
        await rs.ResolveCallerAsync(token, TestContext.Current.CancellationToken);
        if (press) Press.For(rs, service);
        return await rs.Run(service, input, TestContext.Current.CancellationToken);
    }

    // ---- "Verbinden" ----

    [Fact]
    public async Task A_wrong_key_writes_nothing_and_never_turns_the_provider_on_and_never_replaces_a_good_key()
    {
        var router = new Router();
        await using var env = await StartWithRouter(router);
        var connect = env.Svc<ConnectProvider>();

        var refused = await env.Run(connect, new ProviderKey("openrouter", Bad));
        Assert.True(refused.Ok, refused.Error?.Code);
        Assert.False(refused.Value.Ok);
        Assert.Equal("not_signed_in", refused.Value.Code);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_providers where id = 'openrouter' and (enabled or sealed_key is not null)"));

        var good = await env.Run(connect, new ProviderKey("openrouter", Good));
        Assert.True(good.Ok && good.Value.Ok, good.Error?.Code ?? good.Value.Code);
        Assert.Equal(3, good.Value.Models);
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_providers where id = 'openrouter' and enabled and sealed_key is not null"));
        Assert.Equal(Good, await env.Svc<ProviderStore>().GetKeyAsync("openrouter", TestContext.Current.CancellationToken));

        Assert.False((await env.Run(connect, new ProviderKey("openrouter", Bad))).Value.Ok);
        Assert.Equal(Good, await env.Svc<ProviderStore>().GetKeyAsync("openrouter", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Connecting_needs_the_button_and_the_right_to_write()
    {
        await using var env = await StartWithRouter(new Router());
        var connect = env.Svc<ConnectProvider>();
        Assert.Equal("ai.key", connect.Info.StepUp);
        Assert.Equal("ai.write", connect.Info.Permission);
        var unpressed = await RunAs(env, env.Admin, connect, new ProviderKey("openrouter", Good), press: false);
        Assert.False(unpressed.Ok);
        var (_, reader) = await env.Kit.AddPersonAsync("reader", "reader-role-without-write");
        Assert.Equal(ErrorKind.Forbidden, (await RunAs(env, reader, connect, new ProviderKey("openrouter", Good))).Error!.Kind);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_providers where id = 'openrouter' and enabled"));
    }

    [Fact]
    public async Task A_key_never_appears_in_an_answer_a_page_a_log_line_or_the_history()
    {
        await using var env = await StartWithRouter(new Router());
        var pages = new StringBuilder();
        foreach (var key in new[] { Bad, Good })
        {
            var answered = await env.Run(env.Svc<ConnectProvider>(), new ProviderKey("openrouter", key));
            Assert.DoesNotContain(key, answered.Value.ToString());
        }
        foreach (var url in new[] { "/providers", "/providers/openrouter", "/models", "/" })
            pages.Append(await (await env.Http.SendAsync(env.Kit.Get(url, env.Admin), TestContext.Current.CancellationToken)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var all = pages + await env.DumpAsync() + string.Join('\n', env.Log);
        Assert.DoesNotContain(Good, all);
        Assert.DoesNotContain(Bad, all);
        Assert.Contains("ai.provider.on", all);
    }

    // ---- "Nur Gratis-Modelle" ----

    [Fact]
    public async Task With_free_only_the_server_refuses_a_paid_model_for_the_chat_and_for_apps()
    {
        var router = new Router();
        await using var env = await StartWithRouter(router);
        Assert.True((await env.Run(env.Svc<ConnectProvider>(), new ProviderKey("openrouter", Good))).Value.Ok);
        var (_, key) = await env.NewApp(allowed: ["openrouter"]);
        var chat = (await env.Run(env.Svc<CreateChat>(), new None())).Value;
        await env.Ok(env.Svc<SetFreeOnly>(), new ProviderSwitch("openrouter", true));

        var listed = (await env.Run(env.Svc<ReadModels>(), default(None))).Value.Models.Select(m => m.Id).Where(id => id.StartsWith("openrouter/", StringComparison.Ordinal));
        Assert.Equal([Free], listed);

        var turn = await env.Run(env.Svc<RunChatTurn>(), new ChatTurnBody(chat, "hello", Paid));
        Assert.False(turn.Ok);
        Assert.Equal("paid_not_allowed", turn.Error!.Code);

        var answer = await env.Chat(key, "hi", Paid);
        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Equal("paid_not_allowed", await Code(answer));
        // a price per request is money too
        Assert.Equal("paid_not_allowed", (await env.Run(env.Svc<RunChatTurn>(), new ChatTurnBody(chat, "hello", PerRequest))).Error!.Code);
        Assert.Equal("paid_not_allowed", await Code(await env.Chat(key, "hi", PerRequest)));
        Assert.Equal(0, router.Chats);
        var models = await env.Call(HttpMethod.Get, "/api/ai/v1/models", key);
        Assert.DoesNotContain("paid-one", await models.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "hi", Free)).StatusCode);
        Assert.Equal(1, router.Chats);

        // speech: the name ends in ":free", the list names a price: paid, refused while paid voices are off and with "only free"
        var speaker = await env.NewApp("Reader", allowed: ["openrouter"]);
        await env.Ok(env.Svc<WidenAppMedia>(), new AppMedia(speaker.Id, null, null, null, 10_000));
        var said = await env.Call(HttpMethod.Post, "/api/ai/v1/speech", speaker.Key, new { model = "openrouter/maker/voice:free", text = "hi" });
        Assert.Equal("paid_not_allowed", await Code(said));
        await env.Ok(env.Svc<WidenPaidSpeech>(), true);
        said = await env.Call(HttpMethod.Post, "/api/ai/v1/speech", speaker.Key, new { model = "openrouter/maker/voice:free", text = "hi" });
        Assert.Equal("paid_not_allowed", await Code(said));
        Assert.Equal(0, router.Spoken);

        // paying again needs the button (a loosening); then the paid model works
        Assert.False((await RunAs(env, env.Admin, env.Svc<AllowPaidModels>(), new ProviderSwitch("openrouter", false), press: false)).Ok);
        await env.Ok(env.Svc<AllowPaidModels>(), new ProviderSwitch("openrouter", false));
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "hi", Paid)).StatusCode);
    }

    // ---- favourites ----

    [Fact]
    public async Task A_favourite_belongs_to_one_person()
    {
        await using var env = await Start();
        var (_, other) = await env.Kit.AddPersonAsync("other2", "owner");
        await env.Ok(env.Svc<SetModelFavorite>(), new ModelFavorite("fake/echo", true));

        Assert.Equal(["fake/echo"], (await env.Run(env.Svc<ReadModels>(), default(None))).Value.Favorites);
        Assert.Empty((await RunAs(env, other, env.Svc<ReadModels>(), default(None))).Value.Favorites);

        Assert.True((await RunAs(env, other, env.Svc<SetModelFavorite>(), new ModelFavorite("fake/echo", false))).Ok);
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_model_favorites"));
        Assert.Equal(ErrorKind.Invalid, (await env.Run(env.Svc<SetModelFavorite>(), new ModelFavorite("not-a-model", true))).Error!.Kind);
    }

    // ---- the sections of the choice (pure) ----

    private static ModelView M(string id, string name, bool free = false, decimal? price = null, int? context = null, string[]? efforts = null, bool text = true) =>
        new(id, id.Split('/')[0], name, efforts ?? [], false, free, price, context, TextOnly: text);

    [Fact]
    public void Favourites_and_used_last_stand_first_then_suggestions_then_the_providers_and_vendors_each_model_once()
    {
        var models = new List<ModelView>
        {
            M("openai/gpt-a", "gpt-a", efforts: ["low", "medium", "high"]),
            M("openai/gpt-b", "gpt-b"),
            M("anthropic/claude-x", "Claude X"),
            M("openrouter/zeta/one:free", "Zeta: One (free)", free: true, context: 100),
            M("openrouter/zeta/two:free", "Zeta: Two (free)", free: true, context: 200),
            M("openrouter/alpha/cheap", "Alpha: Cheap", price: 0.1m),
            M("openrouter/alpha/dear", "Alpha: Dear", price: 9m),
        };
        var sections = ModelPicker.Sections(models, ["openrouter/alpha/dear", "openai/gone"], ["openai/gpt-b", "openrouter/alpha/dear"]);

        Assert.Equal(["favorites", "recent", "suggestions", "provider", "provider", "provider"], sections.Select(s => s.Kind));
        Assert.Equal(["openrouter/alpha/dear"], sections[0].Models.Select(p => p.Model.Id));
        Assert.Equal(["openai/gpt-b"], sections[1].Models.Select(p => p.Model.Id));
        Assert.Equal(["openrouter/zeta/two:free", "openai/gpt-a"], sections[2].Models.Select(p => p.Model.Id));          // no "lowest price"
        Assert.Equal([SuggestionKind.Free, SuggestionKind.Thinking], sections[2].Models.Select(p => p.Suggestion!.Value));
        Assert.Equal([("anthropic", (string?)null), ("openrouter", "Alpha"), ("openrouter", "Zeta")], sections.Skip(3).Select(s => (s.Provider!, s.Vendor)));

        var every = sections.SelectMany(s => s.Models).Select(p => p.Model.Id).ToList();
        Assert.Equal(models.Count, every.Count);
        Assert.Equal(every.Count, every.Distinct().Count());
    }

    [Fact]
    public void An_empty_chat_starts_with_the_own_the_default_the_last_used_the_starred_then_a_model_that_costs_nothing_never_an_unfit_one()
    {
        var music = M("openrouter/a/music", "Music", free: true, text: false);
        var paid = M("openai/paid", "Paid");
        var free = M("openrouter/a/free:free", "Free", free: true);
        var codex = M("codex/model", "Codex");
        var starred = M("openai/starred", "Starred");
        var used = M("openai/used", "Used");
        var usual = M("openai/usual", "Usual");
        var own = M("openai/own", "Own");
        List<ModelView> all = [music, paid, free, codex, starred, used, usual, own];
        string Pick(string? chat, string? usualModel, string[] recent, string[] stars, List<ModelView>? models = null) => ModelPicker.Preselect(models ?? all, chat, usualModel, recent, stars);

        Assert.Equal(own.Id, Pick(own.Id, usual.Id, [used.Id], [starred.Id]));
        Assert.Equal(usual.Id, Pick("", usual.Id, [used.Id], [starred.Id]));
        Assert.Equal(used.Id, Pick("", null, [used.Id], [starred.Id]));
        Assert.Equal(starred.Id, Pick("", null, [], [starred.Id]));
        Assert.Equal(codex.Id, Pick("", null, [], []));
        Assert.Equal(free.Id, Pick("", null, [], [], [music, paid, free]));
        Assert.Equal(paid.Id, Pick("", null, [], [], [music, paid]));
        // a model that answers with music is skipped wherever it comes from
        Assert.Equal(codex.Id, Pick(music.Id, music.Id, [music.Id], [music.Id]));
        Assert.Equal("", Pick(music.Id, music.Id, [], [], [music]));
        Assert.Equal("openai/away", Pick("openai/away", null, [], [], []));          // nothing answers now: the chat's own stays
    }

    [Fact]
    public void A_short_list_has_no_suggestions_and_the_label_drops_what_the_section_and_the_badge_say()
    {
        var one = M("openrouter/zeta/one:free", "Zeta: One (free)", free: true);
        Assert.Equal(["provider"], ModelPicker.Sections([one], [], []).Select(s => s.Kind));
        Assert.Equal("One", ModelPicker.Label(one, inVendorSection: true));
        Assert.Equal("Zeta: One", ModelPicker.Label(one, inVendorSection: false));
        Assert.Equal("meta-llama", ModelPicker.VendorOf(M("openrouter/meta-llama/llama", "Llama")));
    }
}
