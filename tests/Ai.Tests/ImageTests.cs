using System.IO.Pipes;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Ai.Integrations;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>POST /api/ai/v1/images through the real pipeline and the database with the fake provider: who may order, the limits in pieces, what is booked, and that neither prompt nor reference is kept.</summary>
public sealed class ImageTests
{
    private const string Url = "/api/ai/v1/images";

    private static Task<HttpResponseMessage> Draw(Env env, string? key, string prompt, string model = "fake/echo", CancellationToken ct = default) =>
        env.Call(HttpMethod.Post, Url, key, new { model, prompt }, ct: ct);

    /// <summary>An app that may order pictures.</summary>
    private static async Task<(Guid Id, string Key)> Painter(Env env, string name = "Novel", long? day = null, long month = 100, string[]? allowed = null, bool files = false, long? dailyTokens = null)
    {
        var app = await env.NewApp(name, allowed: allowed, daily: dailyTokens, files: files);
        await env.Ok(env.Svc<WidenAppImages>(), new AppImages(app.Id, day, month));
        return app;
    }

    private static Task<long> Pieces(Env env, Guid app) => env.Scalar("select coalesce(sum(images), 0)::bigint from ai_usage where app_id = $1", app);

    private static async Task Until(Func<Task<bool>> done)
    {
        for (var i = 0; i < 200 && !await done(); i++) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.True(await done());
    }

    [Fact]
    public async Task The_answer_is_the_picture_with_its_headers_and_only_counts_are_stored_never_the_prompt_or_a_reference()
    {
        await using var env = await Start();
        var (id, key) = await Painter(env, files: true);
        var marker = "SECRET-PROMPT-" + Guid.NewGuid().ToString("N");
        var reference = Convert.ToBase64String(Encoding.ASCII.GetBytes("SECRET-REFERENCE-" + Guid.NewGuid().ToString("N")));
        var person = new string('p', 22);

        var request = new HttpRequestMessage(HttpMethod.Post, Url) { Content = JsonContent.Create(new { model = "fake/echo", prompt = marker, references = new[] { new { mediaType = "image/webp", data = reference } } }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Add("X-AI-Person", person);
        var r = await env.Http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("image/png", r.Content.Headers.ContentType!.MediaType);
        Assert.Equal(FakeAiProvider.Picture, await r.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal("nosniff", r.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.StartsWith("req_", r.Headers.GetValues("X-AI-Request").Single());
        Assert.Equal("fake/echo", r.Headers.GetValues("X-AI-Model").Single());
        Assert.False(r.Headers.Contains("X-AI-Budget-Warning"));
        var drawn = Assert.Single(env.Fake.Drawn);
        Assert.Equal(("echo", marker), (drawn.Model, drawn.Prompt));
        Assert.Equal(new AiImage("image/webp", reference), Assert.Single(drawn.References));

        Assert.Equal(1, await Pieces(env, id));
        Assert.Equal(1L, await env.Scalar("select sum(ok) from ai_usage where app_id = $1", id));
        // the provider named 100 and 200 tokens: a picture books pieces only
        Assert.Equal(0L, await env.Scalar("select sum(tokens_in + tokens_out + speech_chars)::bigint from ai_usage where app_id = $1", id));
        Assert.Equal(1L, await env.Scalar("select sum(images)::bigint from ai_usage_person where person = $1", person));
        var dump = await env.DumpAsync();
        var log = string.Join('\n', env.Log);
        foreach (var secret in new[] { marker, reference, key }) { Assert.DoesNotContain(secret, dump); Assert.DoesNotContain(secret, log); }
    }

    [Fact]
    public async Task Every_refusal_happens_before_the_provider_and_books_nothing()
    {
        await using var env = await Start();
        var (_, key) = await Painter(env, allowed: ["fake/echo", "fake/gone", "openai"]);
        var (_, none) = await env.NewApp("None");
        var (_, noScope) = await env.NewApp("Messages", scopes: ["notify"]);
        var (bankId, bank) = await Painter(env, "Bank");
        await env.Exec("update ai_apps set sensitive = true, allowed = array['fake','openrouter'] where id = $1", bankId);
        var (_, files) = await Painter(env, "Files", files: true);

        async Task Refused(HttpStatusCode status, string code, string? with, object body)
        {
            var r = await env.Call(HttpMethod.Post, Url, with, body);
            Assert.Equal((status, code), (r.StatusCode, await Code(r)));
        }
        object Body(string model = "fake/echo", string prompt = "a fox") => new { model, prompt };
        object With(params object?[] references) => new { model = "fake/echo", prompt = "a fox", references };
        object Reference(string type = "image/png", string data = "AAAA") => new { mediaType = type, data };

        await Refused(HttpStatusCode.Unauthorized, "missing_key", null, Body());
        await Refused(HttpStatusCode.Forbidden, "scope_missing", noScope, Body());
        await Refused(HttpStatusCode.Forbidden, "image_not_allowed", none, Body());
        await Refused(HttpStatusCode.Forbidden, "model_not_allowed", key, Body("fake/echo-big"));
        await Refused(HttpStatusCode.Forbidden, "model_not_allowed", bank, Body("openrouter/a/b"));
        await Refused(HttpStatusCode.ServiceUnavailable, "provider_off", key, Body("openai/gpt-x"));
        await env.Ok(env.Svc<EnableProvider>(), new ProviderSwitch("openai", true));
        await Refused(HttpStatusCode.BadRequest, "unknown_model", key, Body("openai/gpt-x"));          // on, but it cannot draw
        await Refused(HttpStatusCode.BadRequest, "unknown_model", key, Body("fake/gone"));
        await Refused(HttpStatusCode.Forbidden, "files_not_allowed", key, With(Reference()));
        await Refused(HttpStatusCode.BadRequest, "bad_request", key, new { prompt = "a fox" });
        await Refused(HttpStatusCode.BadRequest, "bad_request", key, Body("no-provider"));
        await Refused(HttpStatusCode.BadRequest, "bad_request", key, Body(prompt: ""));
        await Refused(HttpStatusCode.BadRequest, "bad_request", key, Body(prompt: "   "));
        await Refused(HttpStatusCode.BadRequest, "bad_request", key, Body(prompt: new string('x', GatewayImages.MaxPromptChars + 1)));
        await Refused(HttpStatusCode.BadRequest, "bad_request", files, With(Reference(), Reference(), Reference(), Reference(), Reference()));
        await Refused(HttpStatusCode.BadRequest, "bad_request", files, With(Reference("image/gif")));
        await Refused(HttpStatusCode.BadRequest, "bad_request", files, With(Reference(data: "not base64!")));
        await Refused(HttpStatusCode.BadRequest, "bad_request", files, With(new object?[] { null }));
        var half = Convert.ToBase64String(new byte[GatewayImages.MaxReferenceBytes / 2 + 1]);
        await Refused(HttpStatusCode.RequestEntityTooLarge, "request_too_large", files, With(Reference(data: half), Reference(data: half)));
        await Refused(HttpStatusCode.RequestEntityTooLarge, "request_too_large", key, Body(prompt: new string('x', 400 * 1024)));
        Assert.Empty(env.Fake.Drawn);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_usage"));

        // the bounds themselves pass: the longest prompt, four references of together 8 MiB
        var quarter = Convert.ToBase64String(new byte[GatewayImages.MaxReferenceBytes / 4]);
        var most = new { model = "fake/echo", prompt = new string('x', GatewayImages.MaxPromptChars), references = Enumerable.Repeat(Reference(data: quarter), GatewayImages.MaxReferences).ToArray() };
        Assert.Equal(HttpStatusCode.OK, (await env.Call(HttpMethod.Post, Url, files, most)).StatusCode);
    }

    [Fact]
    public async Task The_reserve_of_the_owner_stops_a_picture_before_the_bridge_draws()
    {
        var codex = new PlanRunner(usedPercent: 80);          // the reserve starts at 70
        await using var env = await Start(replace: s => s.AddSingleton<ICodexRunner>(codex));
        var (_, key) = await Painter(env, allowed: ["codex"]);
        await env.Ok(env.Svc<EnableProvider>(), new ProviderSwitch("codex", true));
        Assert.Equal("provider_unverified", await Code(await Draw(env, key, "a fox", "codex/m")));
        await env.Svc<CodexCheckStore>().SaveAsync(new CodexSelfTestResult(DateTimeOffset.UtcNow, true, [], CodexRelease.PinnedVersion), default);

        var r = await Draw(env, key, "a fox", "codex/m");
        Assert.Equal(HttpStatusCode.TooManyRequests, r.StatusCode);
        var error = (await Json(r)).GetProperty("error");
        Assert.Equal("plan_limit", error.GetProperty("code").GetString());
        Assert.Equal(PlanRunner.ResetsAt, error.GetProperty("resetsAt").GetDateTimeOffset());
        Assert.Contains("account/rateLimits/read", codex.Asked);
        Assert.DoesNotContain("thread/start", codex.Asked);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_usage"));
    }

    [Fact]
    public async Task The_day_and_month_limits_count_pieces_warn_at_80_percent_and_are_never_passed()
    {
        await using var env = await Start();
        var (id, key) = await Painter(env, day: 5, month: 100);
        for (var i = 1; i <= 3; i++) Assert.False((await Draw(env, key, "a fox")).Headers.Contains("X-AI-Budget-Warning"), $"picture {i}");
        Assert.Equal("day", (await Draw(env, key, "a fox")).Headers.GetValues("X-AI-Budget-Warning").Single());          // 4 of 5
        Assert.Equal("day", (await Draw(env, key, "a fox")).Headers.GetValues("X-AI-Budget-Warning").Single());          // exactly the limit
        var over = await Draw(env, key, "a fox");
        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        var error = (await Json(over)).GetProperty("error");
        Assert.Equal(("budget_exceeded", "day"), (error.GetProperty("code").GetString(), error.GetProperty("scope").GetString()));
        Assert.True(error.TryGetProperty("resetsAt", out _));
        Assert.Equal(5, env.Fake.Drawn.Count);
        Assert.Equal(5, await Pieces(env, id));

        var (_, monthly) = await Painter(env, "Monthly", month: 1);
        Assert.Equal("month", (await Draw(env, monthly, "a fox")).Headers.GetValues("X-AI-Budget-Warning").Single());
        Assert.Equal("month", (await Json(await Draw(env, monthly, "a fox"))).GetProperty("error").GetProperty("scope").GetString());
        Assert.Equal(6, env.Fake.Drawn.Count);
    }

    [Fact]
    public async Task Calls_at_the_same_time_do_not_pass_a_limit_together_and_an_aborted_call_is_booked()
    {
        await using var env = await Start();
        var (id, key) = await Painter(env, month: 1);
        using var cts = new CancellationTokenSource();
        var first = Draw(env, key, "SLOW", ct: cts.Token);
        await Until(() => Task.FromResult(env.Fake.Drawn.Count == 1));

        Assert.Equal("budget_exceeded", await Code(await Draw(env, key, "a fox")));          // the one piece is held by the first call
        Assert.Single(env.Fake.Drawn);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        var held = env.Svc<PictureReservations>();
        await Until(() => Task.FromResult(held.ReservedForApp(id) == 0));
        Assert.Equal(1L, await env.Scalar("select sum(aborted) from ai_usage where app_id = $1", id));
        Assert.Equal(1, await Pieces(env, id));
    }

    [Fact]
    public async Task A_clear_refusal_books_no_piece_and_a_timeout_or_an_accepted_call_books_one()
    {
        await using var env = await Start();
        var (id, key) = await Painter(env);

        var refused = await Draw(env, key, "FAIL");
        Assert.Equal((HttpStatusCode.BadGateway, "provider_error"), (refused.StatusCode, await Code(refused)));
        Assert.Equal(0, await Pieces(env, id));
        Assert.Equal(HttpStatusCode.GatewayTimeout, (await Draw(env, key, "TIMEOUT")).StatusCode);
        Assert.Equal(1, await Pieces(env, id));
        Assert.Equal(HttpStatusCode.BadGateway, (await Draw(env, key, "BROKEN")).StatusCode);
        Assert.Equal(2, await Pieces(env, id));
        Assert.Equal(3L, await env.Scalar("select sum(failed) from ai_usage where app_id = $1", id));
        Assert.Equal(0, env.Svc<PictureReservations>().ReservedForApp(id));
    }

    [Fact]
    public async Task Speech_chat_and_pictures_share_the_two_places_and_never_mix_their_units()
    {
        await using var env = await Start();
        var (id, key) = await Painter(env, month: 2, dailyTokens: 30);
        await env.Ok(env.Svc<WidenAppSpeech>(), new AppSpeech(id, null, 50));
        using var cts = new CancellationTokenSource();
        var slowPicture = Draw(env, key, "SLOW", ct: cts.Token);
        var slowSpeech = env.Call(HttpMethod.Post, "/api/ai/v1/speech", key, new { model = "fake/voice:free", text = "SLOW" }, ct: cts.Token);
        await Until(() => Task.FromResult(env.Fake.Drawn.Count == 1 && env.Fake.Spoken.Count == 1));
        Assert.Equal("too_many_requests", await Code(await Draw(env, key, "a fox")));
        Assert.Equal("too_many_requests", await Code(await env.Chat(key, "hi")));
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slowPicture);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => slowSpeech);
        await Until(async () => await env.Scalar("select coalesce(sum(aborted), 0)::bigint from ai_usage where app_id = $1", id) == 2);
        await Until(() => Task.FromResult(env.Svc<PictureReservations>().ReservedForApp(id) == 0 && env.Svc<SpeechReservations>().ReservedForApp(id) == 0));

        // the second picture uses up the pictures; speech (4 of 50 characters) and chat (22 of 30 tokens) are not stopped by it
        var last = await Draw(env, key, "a fox");
        Assert.True(last.StatusCode == HttpStatusCode.OK, await last.Content.ReadAsStringAsync());
        Assert.Equal("budget_exceeded", await Code(await Draw(env, key, "a fox")));
        Assert.Equal(HttpStatusCode.OK, (await env.Call(HttpMethod.Post, "/api/ai/v1/speech", key, new { model = "fake/voice:free", text = new string('a', 46) })).StatusCode);
        var chat = await Json(await env.Chat(key, "0123456789012345678901234567890123456789"));
        Assert.Equal(22, chat.GetProperty("budget").GetProperty("day").GetProperty("used").GetInt64());
        Assert.Equal(2, await Pieces(env, id));
        Assert.Equal(50L, await env.Scalar("select sum(speech_chars)::bigint from ai_usage where app_id = $1", id));
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_usage where app_id = $1 and images > 0", id));
    }

    [Fact]
    public async Task The_model_lists_follow_the_kind_and_the_permissions_of_the_app()
    {
        await using var env = await Start();
        var (_, key) = await env.NewApp();
        async Task<string> Get(string query, string with) => await (await env.Call(HttpMethod.Get, "/api/ai/v1/models" + query, with)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal("""{"models":[{"id":"fake/echo","provider":"fake","name":"Echo","efforts":["low","high"],"default":false},{"id":"fake/echo-big","provider":"fake","name":"Echo big","efforts":[],"default":false}],"unavailable":[]}""", await Get("", key));
        Assert.Equal("""{"models":[{"id":"fake/echo","provider":"fake","name":"Echo"},{"id":"fake/echo-big","provider":"fake","name":"Echo big"}],"unavailable":[]}""", await Get("?kind=image", key));
        var (_, one) = await env.NewApp("One", allowed: ["fake/echo-big"]);
        Assert.Equal("""{"models":[{"id":"fake/echo-big","provider":"fake","name":"Echo big"}],"unavailable":[]}""", await Get("?kind=image", one));
        // a provider that is on but cannot draw is not listed (and not asked)
        await env.Ok(env.Svc<EnableProvider>(), new ProviderSwitch("openai", true));
        var (_, open) = await env.NewApp("Open", allowed: ["openai"]);
        Assert.Equal("""{"models":[],"unavailable":[]}""", await Get("?kind=image", open));
        var bad = await env.Call(HttpMethod.Get, "/api/ai/v1/models?kind=image&kind=image", key);
        Assert.Equal((HttpStatusCode.BadRequest, "bad_request"), (bad.StatusCode, await Code(bad)));
    }

    [Fact]
    public async Task Allowing_or_raising_pictures_needs_the_proof_and_lowering_or_taking_them_away_does_not()
    {
        await using var env = await Start();
        var (id, _) = await env.NewApp();
        async Task<string?> Plain(long? day, long? month) => (await env.Run(env.Svc<SetAppImages>(), new AppImages(id, day, month))).Error?.Code;
        async Task<(long?, long?)> Now()
        {
            var app = (await env.Run(env.Svc<ReadApp>(), id)).Value.App;
            return (app.ImageDay, app.ImageMonth);
        }

        Assert.Equal("widening_needs_proof", await Plain(null, 100));          // the first allowing
        Assert.Equal((null, null), await Now());
        await env.Ok(env.Svc<WidenAppImages>(), new AppImages(id, 50, 100));
        Assert.Equal("ai.app", env.Svc<WidenAppImages>().Info.StepUp);

        foreach (var (day, month) in new (long?, long?)[] { (50, 200), (60, 100), (null, 100) }) Assert.Equal("widening_needs_proof", await Plain(day, month));
        Assert.Equal((50, 100), await Now());
        Assert.Null(await Plain(40, 90));          // lower
        Assert.Equal((40, 90), await Now());
        Assert.Null(await Plain(null, null));          // taken away
        Assert.Equal((null, null), await Now());

        foreach (var (day, month) in new (long?, long?)[] { (10, null), (20, 10), (0, 10), (null, 0), (null, -1) })
            Assert.False((await env.Run(env.Svc<WidenAppImages>(), new AppImages(id, day, month))).Ok, $"{day}/{month}");
        Assert.False((await env.Run(env.Svc<WidenAppImages>(), new AppImages(Guid.NewGuid(), null, 10))).Ok);
        var dump = await env.DumpAsync();
        Assert.Contains("ai.app.images.widen", dump);
    }

    [Fact]
    public async Task Saving_the_app_form_or_a_change_through_the_system_door_keeps_the_picture_limits()
    {
        await using var env = await Start();
        var (id, _) = await Painter(env, day: 4, month: 9);
        var input = new AppInput("Renamed", ["fake"], 500, null, 30, true, ["ai"], false, null);
        await env.Ok(env.Svc<WidenApp>(), new AppChange(id, input));
        await env.Ok(env.Svc<UpdateApp>(), new AppChange(id, input with { AllowFiles = false }));

        await using (var scope = env.Kit.App.Services.CreateAsyncScope())
        {
            var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
            rs.Enter();
            rs.MarkDoorPassed();
            Assert.True((await rs.Run(env.Svc<SystemChangeApp>(), new SystemAppCall("centre", id, input with { Name = "Again" }), TestContext.Current.CancellationToken)).Ok);
        }
        var app = (await env.Run(env.Svc<ReadApp>(), id)).Value.App;
        Assert.Equal(("Again", (long?)4, (long?)9), (app.Name, app.ImageDay, app.ImageMonth));
    }

    /// <summary>A Codex program that answers only what listing models and reading the plan need, and remembers what it was asked.</summary>
    private sealed class PlanRunner(int usedPercent) : ICodexRunner
    {
        public static readonly DateTimeOffset ResetsAt = DateTimeOffset.FromUnixTimeSeconds(4_000_000_000);
        public List<string> Asked { get; } = [];
        public bool Available => true;
        public string? Version => "0";
        public string WorkDirectory => "/work";
        public Task RefreshAsync(CancellationToken ct) => Task.CompletedTask;
        public ICodexProcess Start(CodexCommand command, CodexSelfTestArgs? selfTest = null) => new Program(this, command == CodexCommand.AppServer, usedPercent);

        private sealed class Program : ICodexProcess
        {
            private readonly AnonymousPipeServerStream _toServer = new(PipeDirection.Out), _fromServer = new(PipeDirection.Out);

            public Program(PlanRunner runner, bool serves, int usedPercent)
            {
                if (!serves) { StandardInput = Stream.Null; StandardOutput = new MemoryStream(Encoding.UTF8.GetBytes("Logged in")); return; }
                var input = new AnonymousPipeClientStream(PipeDirection.In, _toServer.ClientSafePipeHandle);
                StandardInput = _toServer;
                StandardOutput = new AnonymousPipeClientStream(PipeDirection.In, _fromServer.ClientSafePipeHandle);
                // its own thread: a blocking read of a pipe must not take a thread of the pool
                new Thread(() => Serve(runner, input, usedPercent)) { IsBackground = true }.Start();
            }

            public Stream StandardInput { get; }
            public Stream StandardOutput { get; }
            public Task<int> WaitForExitAsync(CancellationToken ct) => StandardInput == Stream.Null ? Task.FromResult(0) : Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => 0, TaskScheduler.Default);
            public void Kill() { try { _fromServer.Dispose(); _toServer.Dispose(); } catch (IOException) { } }
            public void Dispose() { }

            private void Serve(PlanRunner runner, Stream input, int usedPercent)
            {
                try
                {
                    using var reader = new StreamReader(input, Encoding.UTF8);
                    var writer = new StreamWriter(_fromServer, new UTF8Encoding(false)) { AutoFlush = true };
                    while (reader.ReadLine() is { } line)
                    {
                        var msg = JsonNode.Parse(line)!;
                        if (msg["id"]?.DeepClone() is not { } id) continue;
                        var method = (string)msg["method"]!;
                        lock (runner.Asked) runner.Asked.Add(method);
                        var result = method switch
                        {
                            "model/list" => new JsonObject { ["data"] = new JsonArray(new JsonObject { ["model"] = "m" }) },
                            "account/rateLimits/read" => new JsonObject { ["rateLimits"] = new JsonObject { ["primary"] = new JsonObject { ["usedPercent"] = usedPercent, ["resetsAt"] = ResetsAt.ToUnixTimeSeconds() } } },
                            _ => new JsonObject(),
                        };
                        writer.WriteLine(new JsonObject { ["id"] = id, ["result"] = result }.ToJsonString());
                    }
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            }
        }
    }
}
