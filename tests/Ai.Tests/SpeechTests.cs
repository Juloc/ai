using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ai.Integrations;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>POST /api/ai/v1/speech through the real pipeline and the database with the fake provider: who may speak, the limits in characters, what is booked, and that neither text nor voice clip is kept.</summary>
public sealed class SpeechTests
{
    private const string Url = "/api/ai/v1/speech";

    private static Task<HttpResponseMessage> Say(Env env, string? key, string text, string model = "fake/voice:free") => env.Call(HttpMethod.Post, Url, key, new { model, text });

    /// <summary>An app that may speak.</summary>
    private static async Task<(Guid Id, string Key)> Speaker(Env env, string name = "Novel", long? day = null, long month = 10_000, string[]? allowed = null, bool files = false, long? dailyTokens = null)
    {
        var app = await env.NewApp(name, allowed: allowed, daily: dailyTokens, files: files);
        await env.Ok(env.Svc<WidenAppSpeech>(), new AppSpeech(app.Id, day, month));
        return app;
    }

    private static Task<long> Chars(Env env, Guid app) => env.Scalar("select coalesce(sum(speech_chars), 0)::bigint from ai_usage where app_id = $1", app);

    private static async Task Until(Func<Task<bool>> done)
    {
        for (var i = 0; i < 200 && !await done(); i++) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.True(await done());
    }

    [Fact]
    public async Task The_answer_is_the_sound_with_its_headers_and_only_counts_are_stored_never_the_text_or_the_clip()
    {
        await using var env = await Start();
        var (id, key) = await Speaker(env, files: true);
        var marker = "SECRET-TEXT-" + Guid.NewGuid().ToString("N");
        var clip = Convert.ToBase64String(Encoding.ASCII.GetBytes("SECRET-CLIP-" + Guid.NewGuid().ToString("N")));
        const string said = "SECRET-SAID-IN-CLIP";
        var person = new string('p', 22);

        var request = new HttpRequestMessage(HttpMethod.Post, Url)
        {
            Content = JsonContent.Create(new { model = "fake/voice:free", text = marker, voice = "any", instructions = "calm", speed = 1.5, reference = new { mediaType = "audio/wav", data = clip, text = said } }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Headers.Add("X-AI-Person", person);
        var r = await env.Http.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("audio/mpeg", r.Content.Headers.ContentType!.MediaType);          // no format given: mp3 when the model has it
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, await r.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.StartsWith("req_", r.Headers.GetValues("X-AI-Request").Single());
        Assert.Equal("fake/voice:free", r.Headers.GetValues("X-AI-Model").Single());
        Assert.False(r.Headers.Contains("X-AI-Budget-Warning"));
        Assert.Equal(new AiSpeechRequest("voice:free", marker, "mp3", "any", "calm", 1.5, new AiSpeechClip("audio/wav", clip, said)), Assert.Single(env.Fake.Spoken));

        var pcm = await Say(env, key, "abc", "fake/plain:free");                        // the model has no mp3
        Assert.Equal("audio/pcm", pcm.Content.Headers.ContentType!.MediaType);

        Assert.Equal(marker.Length + 3, await Chars(env, id));
        Assert.Equal(2L, await env.Scalar("select sum(ok) from ai_usage where app_id = $1", id));
        Assert.Equal(0L, await env.Scalar("select sum(tokens_in + tokens_out)::bigint from ai_usage where app_id = $1", id));
        Assert.Equal(marker.Length, await env.Scalar("select sum(speech_chars)::bigint from ai_usage_person where person = $1", person));
        var dump = await env.DumpAsync();
        var log = string.Join('\n', env.Log);
        foreach (var secret in new[] { marker, clip, said, key }) { Assert.DoesNotContain(secret, dump); Assert.DoesNotContain(secret, log); }
    }

    [Fact]
    public async Task A_refused_call_never_reaches_the_provider_and_books_nothing()
    {
        await using var env = await Start();
        var (_, key) = await Speaker(env, allowed: ["fake/voice:free", "fake/plain:free", "fake/paid", "fake/gone:free"]);
        var (_, silent) = await env.NewApp("Silent");
        var (_, noScope) = await env.NewApp("Messages", scopes: ["notify"]);
        var (bankId, bank) = await Speaker(env, "Bank");
        await env.Exec("update ai_apps set sensitive = true, allowed = array['fake','openrouter'] where id = $1", bankId);

        async Task Refused(HttpStatusCode status, string code, string? with, object body)
        {
            var r = await env.Call(HttpMethod.Post, Url, with, body);
            Assert.Equal((status, code), (r.StatusCode, await Code(r)));
        }
        object Body(string model = "fake/voice:free", string text = "hi") => new { model, text };

        await Refused(HttpStatusCode.Unauthorized, "missing_key", null, Body());
        await Refused(HttpStatusCode.Forbidden, "scope_missing", noScope, Body());
        await Refused(HttpStatusCode.Forbidden, "speech_not_allowed", silent, Body());
        await Refused(HttpStatusCode.Forbidden, "model_not_allowed", key, Body("fake/other:free"));
        await Refused(HttpStatusCode.Forbidden, "model_not_allowed", bank, Body("openrouter/a/b:free"));
        await Refused(HttpStatusCode.Forbidden, "paid_not_allowed", key, Body("fake/paid"));
        await Refused(HttpStatusCode.BadRequest, "unknown_model", key, Body("fake/gone:free"));
        await Refused(HttpStatusCode.Forbidden, "files_not_allowed", key, new { model = "fake/voice:free", text = "hi", reference = new { mediaType = "audio/wav", data = "AAAA" } });
        await Refused(HttpStatusCode.BadRequest, "bad_request", key, Body(text: ""));
        await Refused(HttpStatusCode.BadRequest, "bad_request", key, Body(text: new string('x', GatewaySpeech.MaxTextChars + 1)));
        await Refused(HttpStatusCode.BadRequest, "bad_request", key, new { model = "fake/voice:free", text = "hi", instructions = new string('x', GatewaySpeech.MaxHintChars + 1) });
        await Refused(HttpStatusCode.BadRequest, "bad_request", key, new { model = "fake/voice:free", text = "hi", format = "ogg" });
        await Refused(HttpStatusCode.RequestEntityTooLarge, "request_too_large", key, Body(text: new string('x', 400 * 1024)));
        foreach (var option in new object[]
        {
            new { model = "fake/plain:free", text = "hi", voice = "anna" }, new { model = "fake/plain:free", text = "hi", instructions = "calm" }, new { model = "fake/plain:free", text = "hi", speed = 1.0 },
            new { model = "fake/plain:free", text = "hi", format = "mp3" }, new { model = "fake/voice:free", text = "hi", speed = 2.1 }, new { model = "fake/voice:free", text = "hi", speed = 0.4 },
        })
            await Refused(HttpStatusCode.BadRequest, "unsupported_input", key, option);
        Assert.Empty(env.Fake.Spoken);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_usage"));
    }

    [Fact]
    public async Task A_clip_is_checked_for_its_type_its_size_the_text_in_it_and_the_model()
    {
        await using var env = await Start();
        var (_, key) = await Speaker(env, files: true);
        async Task<string> Bad(object reference, string model = "fake/voice:free") => await Code(await env.Call(HttpMethod.Post, Url, key, new { model, text = "hi", reference }));

        Assert.Equal("bad_request", await Bad(new { mediaType = "audio/ogg", data = "AAAA" }));
        Assert.Equal("bad_request", await Bad(new { mediaType = "audio/wav", data = "not base64!" }));
        Assert.Equal("bad_request", await Bad(new { mediaType = "audio/wav", data = "AAAA", text = new string('x', GatewaySpeech.MaxHintChars + 1) }));
        Assert.Equal("request_too_large", await Bad(new { mediaType = "audio/wav", data = Convert.ToBase64String(new byte[GatewaySpeech.MaxClipBytes + 1]) }));
        Assert.Equal("unsupported_input", await Bad(new { mediaType = "audio/mpeg", data = "AAAA" }, "fake/plain:free"));
        Assert.Empty(env.Fake.Spoken);
        Assert.Equal(HttpStatusCode.OK, (await env.Call(HttpMethod.Post, Url, key, new { model = "fake/voice:free", text = "hi", reference = new { mediaType = "audio/wav", data = Convert.ToBase64String(new byte[GatewaySpeech.MaxClipBytes]) } })).StatusCode);
    }

    [Fact]
    public async Task A_paid_model_speaks_only_after_paid_voices_are_switched_on_with_a_proof()
    {
        await using var env = await Start();
        var (_, key) = await Speaker(env);
        Assert.Equal("paid_not_allowed", await Code(await Say(env, key, "hi", "fake/paid")));
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SetPaidSpeech>(), true)).Error!.Code);
        Assert.Equal("paid_not_allowed", await Code(await Say(env, key, "hi", "fake/paid")));
        Assert.Empty(env.Fake.Spoken);

        Assert.Equal("ai.switch", env.Svc<WidenPaidSpeech>().Info.StepUp);
        await env.Ok(env.Svc<WidenPaidSpeech>(), true);
        Assert.Equal(HttpStatusCode.OK, (await Say(env, key, "hi", "fake/paid")).StatusCode);
        // saving the other settings keeps the switch
        await env.Ok(env.Svc<SaveAiSettings>(), new AiSettingsInput(true, null));
        Assert.Equal(HttpStatusCode.OK, (await Say(env, key, "hi", "fake/paid")).StatusCode);
        Assert.Equal("unsupported_input", await Code(await env.Call(HttpMethod.Post, Url, key, new { model = "fake/paid", text = "hi", voice = "carl" })));

        await env.Ok(env.Svc<SetPaidSpeech>(), false);
        Assert.Equal("paid_not_allowed", await Code(await Say(env, key, "hi", "fake/paid")));
        Assert.Equal(2, env.Fake.Spoken.Count);
        Assert.Contains("ai.speech.paid_on", await env.DumpAsync());
    }

    [Fact]
    public async Task The_day_and_month_limits_count_characters_warn_at_80_percent_and_are_never_passed()
    {
        await using var env = await Start();
        var (id, key) = await Speaker(env, day: 10, month: 100);
        Assert.False((await Say(env, key, "1234567")).Headers.Contains("X-AI-Budget-Warning"));          // 7 of 10
        Assert.Equal("day", (await Say(env, key, "8")).Headers.GetValues("X-AI-Budget-Warning").Single());          // 8 of 10
        var over = await Say(env, key, "xyz");                                                                                  // 11 of 10
        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        var error = (await Json(over)).GetProperty("error");
        Assert.Equal(("budget_exceeded", "day"), (error.GetProperty("code").GetString(), error.GetProperty("scope").GetString()));
        Assert.True(error.TryGetProperty("resetsAt", out _));
        Assert.Equal("day", (await Say(env, key, "90")).Headers.GetValues("X-AI-Budget-Warning").Single());          // exactly the limit
        Assert.Equal(3, env.Fake.Spoken.Count);
        Assert.Equal(10, await Chars(env, id));

        var (_, monthly) = await Speaker(env, "Monthly", month: 5);
        Assert.Equal("month", (await Json(await Say(env, monthly, "123456"))).GetProperty("error").GetProperty("scope").GetString());
        Assert.Equal("month", (await Say(env, monthly, "1234")).Headers.GetValues("X-AI-Budget-Warning").Single());
        Assert.Equal("month", (await Json(await Say(env, monthly, "56"))).GetProperty("error").GetProperty("scope").GetString());
        Assert.Equal(4, env.Fake.Spoken.Count);
    }

    [Fact]
    public async Task Calls_at_the_same_time_do_not_pass_a_limit_together_and_an_aborted_call_is_booked()
    {
        await using var env = await Start();
        var (id, key) = await Speaker(env, month: 6);
        using var cts = new CancellationTokenSource();
        var first = env.Call(HttpMethod.Post, Url, key, new { model = "fake/voice:free", text = "SLOW" }, ct: cts.Token);
        await Until(() => Task.FromResult(env.Fake.Spoken.Count == 1));

        var second = await Say(env, key, "next");                                // 4 are held by the first call, 6 allowed
        Assert.Equal("budget_exceeded", await Code(second));
        Assert.Single(env.Fake.Spoken);

        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        var held = env.Svc<SpeechReservations>();
        await Until(() => Task.FromResult(held.ReservedForApp(id) == 0));
        Assert.Equal(1L, await env.Scalar("select sum(aborted) from ai_usage where app_id = $1", id));
        Assert.Equal(4, await Chars(env, id));
        Assert.Equal(HttpStatusCode.OK, (await Say(env, key, "ok")).StatusCode);          // the hold is gone, the booking stays
    }

    [Fact]
    public async Task Speech_and_chat_share_the_two_places_of_an_app()
    {
        await using var env = await Start();
        var (id, key) = await Speaker(env);
        using var cts = new CancellationTokenSource();
        var slow = Enumerable.Range(0, 2).Select(_ => env.Call(HttpMethod.Post, Url, key, new { model = "fake/voice:free", text = "SLOW" }, ct: cts.Token)).ToList();
        await Until(() => Task.FromResult(env.Fake.Spoken.Count == 2));
        Assert.Equal("too_many_requests", await Code(await Say(env, key, "hi")));
        Assert.Equal("too_many_requests", await Code(await env.Chat(key, "hi")));
        cts.Cancel();
        foreach (var call in slow) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        await Until(async () => await env.Scalar("select coalesce(sum(aborted), 0)::bigint from ai_usage where app_id = $1", id) == 2);
        await Until(async () => (await env.Chat(key, "hi")).StatusCode == HttpStatusCode.OK);
    }

    [Fact]
    public async Task Tokens_and_characters_are_counted_apart()
    {
        await using var env = await Start();
        var (id, key) = await Speaker(env, month: 50, dailyTokens: 30);
        Assert.Equal(HttpStatusCode.OK, (await Say(env, key, new string('a', 50))).StatusCode);          // the whole speech limit, no token
        var chat = await Json(await env.Chat(key, "0123456789012345678901234567890123456789"));          // 22 tokens, no character
        Assert.Equal(22, chat.GetProperty("budget").GetProperty("day").GetProperty("used").GetInt64());
        Assert.Equal(50, await Chars(env, id));
        Assert.Equal("budget_exceeded", await Code(await Say(env, key, "a")));
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "hi")).StatusCode);                          // chat is not stopped by the characters
    }

    [Fact]
    public async Task A_clear_refusal_books_no_characters_and_a_timeout_or_an_accepted_call_books_them()
    {
        await using var env = await Start();
        var (id, key) = await Speaker(env);

        var refused = await Say(env, key, "FAIL");
        Assert.Equal((HttpStatusCode.BadGateway, "provider_error"), (refused.StatusCode, await Code(refused)));
        Assert.Equal(0, await Chars(env, id));
        Assert.Equal(1L, await env.Scalar("select sum(failed) from ai_usage where app_id = $1", id));

        Assert.Equal(HttpStatusCode.GatewayTimeout, (await Say(env, key, "TIMEOUT")).StatusCode);
        Assert.Equal(7, await Chars(env, id));
        Assert.Equal(HttpStatusCode.BadGateway, (await Say(env, key, "BROKEN")).StatusCode);
        Assert.Equal(13, await Chars(env, id));
        Assert.Equal(3L, await env.Scalar("select sum(failed) from ai_usage where app_id = $1", id));
        Assert.Equal(0, env.Svc<SpeechReservations>().ReservedForApp(id));
    }

    [Fact]
    public async Task The_model_list_without_kind_is_unchanged_kind_speech_lists_the_speech_models_and_another_kind_is_400()
    {
        await using var env = await Start();
        var (_, key) = await env.NewApp();
        async Task<string> Get(string query) => await (await env.Call(HttpMethod.Get, "/api/ai/v1/models" + query, key)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal("""{"models":[{"id":"fake/echo","provider":"fake","name":"Echo","efforts":["low","high"],"default":false},{"id":"fake/echo-big","provider":"fake","name":"Echo big","efforts":[],"default":false}],"unavailable":[]}""", await Get(""));
        Assert.Equal("""{"models":[{"id":"fake/voice:free","provider":"fake","name":"Voice","free":true,"formats":["mp3","pcm"],"voices":[],"clip":true,"instructions":true,"speed":{"min":0.5,"max":2}},"""
            + """{"id":"fake/plain:free","provider":"fake","name":"Plain","free":true,"formats":["pcm"],"clip":false,"instructions":false},"""
            + """{"id":"fake/paid","provider":"fake","name":"Paid","free":false,"formats":["mp3"],"voices":["anna","ben"],"clip":false,"instructions":false}],"unavailable":[]}""", await Get("?kind=speech"));
        foreach (var other in new[] { "?kind=text", "?kind=", "?kind=speech&kind=speech" })
        {
            var r = await env.Call(HttpMethod.Get, "/api/ai/v1/models" + other, key);
            Assert.Equal((HttpStatusCode.BadRequest, "bad_request"), (r.StatusCode, await Code(r)));
        }
        var (_, one) = await env.NewApp("One", allowed: ["fake/plain:free"]);
        var list = await Json(await env.Call(HttpMethod.Get, "/api/ai/v1/models?kind=speech", one));
        Assert.Equal("fake/plain:free", Assert.Single(list.GetProperty("models").EnumerateArray()).GetProperty("id").GetString());
    }

    [Fact]
    public async Task Allowing_or_raising_speech_needs_the_proof_and_lowering_or_taking_it_away_does_not()
    {
        await using var env = await Start();
        var (id, _) = await env.NewApp();
        async Task<string?> Plain(long? day, long? month) => (await env.Run(env.Svc<SetAppSpeech>(), new AppSpeech(id, day, month))).Error?.Code;
        async Task<(long?, long?)> Now()
        {
            var app = (await env.Run(env.Svc<ReadApp>(), id)).Value.App;
            return (app.SpeechDayChars, app.SpeechMonthChars);
        }

        Assert.Equal("widening_needs_proof", await Plain(null, 100));          // the first allowing
        Assert.Equal((null, null), await Now());
        await env.Ok(env.Svc<WidenAppSpeech>(), new AppSpeech(id, 50, 100));
        Assert.Equal("ai.app", env.Svc<WidenAppSpeech>().Info.StepUp);

        foreach (var (day, month) in new (long?, long?)[] { (50, 200), (60, 100), (null, 100) }) Assert.Equal("widening_needs_proof", await Plain(day, month));
        Assert.Equal((50, 100), await Now());
        Assert.Null(await Plain(40, 90));          // lower
        Assert.Equal((40, 90), await Now());
        Assert.Null(await Plain(null, null));          // taken away
        Assert.Equal((null, null), await Now());

        foreach (var (day, month) in new (long?, long?)[] { (10, null), (20, 10), (0, 10), (null, 0), (null, -1) })
            Assert.False((await env.Run(env.Svc<WidenAppSpeech>(), new AppSpeech(id, day, month))).Ok, $"{day}/{month}");
        Assert.False((await env.Run(env.Svc<WidenAppSpeech>(), new AppSpeech(Guid.NewGuid(), null, 10))).Ok);
    }

    [Fact]
    public async Task Saving_the_app_form_or_a_change_through_the_system_door_keeps_the_speech_limits()
    {
        await using var env = await Start();
        var (id, _) = await Speaker(env, day: 40, month: 90);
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
        Assert.Equal(("Again", (long?)40, (long?)90), (app.Name, app.SpeechDayChars, app.SpeechMonthChars));
    }
}
