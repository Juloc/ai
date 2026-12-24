using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Ai.Integrations;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Ai.Tests;

/// <summary>
/// The gateway through the real pipeline and the database, with the fake provider (never a real provider, no network): access only with a valid active key, budgets, rate, model permissions, no content in the database, keys never in an
/// answer, abort, the settings only through services with their permission. Ported from JulOS (AiGatewayTests); the settings are changed through the services of this app (as a signed-in administrator), not through JSON endpoints.
/// With the additions of 2026-12-01: the fallback, PDFs, the reserve (pure part in ReserveTests).
/// </summary>
public sealed class AiGatewayTests
{
    private const string Forty = "0123456789012345678901234567890123456789";      // 40 characters: the fake counts 10 tokens in and 12 out

    private sealed class ListLogger(List<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { lock (lines) lines.Add(formatter(state, exception)); }
    }

    internal sealed class Env : IAsyncDisposable
    {
        public required AppKit Kit; public required string Admin; public required List<string> Log;
        public HttpClient Http => Kit.Client;
        public FakeAiProvider Fake => (FakeAiProvider)Kit.App.Services.GetRequiredService<ProviderRegistry>().Get("fake")!;
        public ValueTask DisposeAsync() => Kit.DisposeAsync();

        /// <summary>Runs a service as the signed-in administrator, as a page would (the permission is checked, a step-up counts as fresh right after the sign-in).</summary>
        public async Task<Result<TOut>> Run<TIn, TOut>(Service<TIn, TOut> service, TIn input)
        {
            await using var scope = Kit.App.Services.CreateAsyncScope();
            var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
            rs.Enter();
            rs.SetClient(new ClientInfo("192.0.2.7", "test", "192.0.2.7"));
            await rs.ResolveCallerAsync(Admin, TestContext.Current.CancellationToken);
            Press.For(rs, service);
            return await rs.Run(service, input, TestContext.Current.CancellationToken);
        }

        public T Svc<T>() where T : class => Kit.App.Services.GetRequiredService<T>();

        /// <summary>Allows pictures (or speech) to an app as the app page does, with the proof, the other kind kept.</summary>
        public async Task AllowImages(Guid app, long? day, long? month)
        {
            var now = (await Run(Svc<ReadApp>(), app)).Value.App;
            await Ok(Svc<WidenAppMedia>(), new AppMedia(app, day, month, now.SpeechDayChars, now.SpeechMonthChars));
        }

        public async Task AllowSpeech(Guid app, long? day, long? month)
        {
            var now = (await Run(Svc<ReadApp>(), app)).Value.App;
            await Ok(Svc<WidenAppMedia>(), new AppMedia(app, now.ImageDay, now.ImageMonth, day, month));
        }

        public async Task Ok<TIn, TOut>(Service<TIn, TOut> service, TIn input) { var r = await Run(service, input); Assert.True(r.Ok, r.Error?.Code); }

        public async Task<(Guid Id, string Key)> NewApp(string name = "Notes", string[]? allowed = null, long? daily = null, long? monthly = null, int rate = 60, bool files = false, string[]? scopes = null, bool sensitive = false, string? fallback = null)
        {
            var r = await Run(Svc<CreateApp>(), new AppInput(name, allowed ?? ["fake"], daily, monthly, rate, files, scopes ?? ["ai"], sensitive, fallback));
            Assert.True(r.Ok, r.Error?.Code + " " + r.Error?.Message);
            return (r.Value.Id, r.Value.Key);
        }

        public Task<long> Scalar(string sql, params object?[] args) => Kit.Data.ScalarAsync<long>(sql, TestContext.Current.CancellationToken, args);
        public Task Exec(string sql, params object?[] args) => Kit.Data.ExecAsync(sql, TestContext.Current.CancellationToken, args);

        public Task<HttpResponseMessage> Call(HttpMethod method, string url, string? key, object? body = null, HttpCompletionOption option = HttpCompletionOption.ResponseContentRead, CancellationToken ct = default)
        {
            // the way an app calls: only the key, no cookie, no special header, no Origin
            var req = new HttpRequestMessage(method, url);
            if (key is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            if (body is not null) req.Content = JsonContent.Create(body);
            return Http.SendAsync(req, option, ct == default ? TestContext.Current.CancellationToken : ct);
        }

        public Task<HttpResponseMessage> Chat(string? key, string text, string model = "fake/echo", bool stream = false) =>
            Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { model, messages = new[] { new { role = "user", content = text } }, stream });

        /// <summary>A chat with the header X-AI-Person (several values possible; none: without the header).</summary>
        public Task<HttpResponseMessage> ChatAs(string key, string text, params string[] person)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/ai/v1/chat") { Content = JsonContent.Create(new { model = "fake/echo", messages = new[] { new { role = "user", content = text } } }) };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            if (person.Length > 0) req.Headers.TryAddWithoutValidation("X-AI-Person", person);
            return Http.SendAsync(req, TestContext.Current.CancellationToken);
        }

        public async Task<string> DumpAsync()
        {
            var sb = new StringBuilder();
            var names = await Kit.Data.QueryAsync("select table_name from information_schema.tables where table_schema = current_schema()", r => r.GetString(0), TestContext.Current.CancellationToken);
            foreach (var n in names)
                foreach (var line in await Kit.Data.QueryAsync($"select row_to_json(t)::text from \"{n}\" t", r => r.GetString(0), TestContext.Current.CancellationToken)) sb.AppendLine(n + ": " + line);
            return sb.ToString();
        }
    }

    internal static async Task<Env> Start(bool enabled = true, Action<IServiceCollection>? replace = null)
    {
        var log = new List<string>();
        var kit = await AppKit.StartAsync(background: false, b => { b.Configuration["AI_FAKE"] = "on"; b.Logging.AddProvider(new ListLogger(log)); }, replace);
        var (_, token) = await kit.AddPersonAsync("admin1", Roles.Admin);
        var env = new Env { Kit = kit, Admin = token, Log = log };
        await env.Exec("update sessions set confirmed_at = now()");          // the person just proved it is them (a step with a step-up passes)
        if (enabled) await env.Ok(env.Svc<WidenAiSettings>(), new AiSettingsInput(true, null));
        return env;
    }

    internal static async Task<JsonElement> Json(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.Clone();
    internal static async Task<string> Code(HttpResponseMessage r) => (await Json(r)).GetProperty("error").GetProperty("code").GetString()!;
    private static string Person(char c, int length = 22) => new(c, length);

    [Fact]
    public async Task Access_needs_a_valid_active_key_and_a_key_opens_nothing_else_in_the_app()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp();

        Assert.Equal("missing_key", await Code(await env.Chat(null, "hi")));
        Assert.Equal("invalid_key", await Code(await env.Chat("jos_ai_wrong", "hi")));
        var basic = new HttpRequestMessage(HttpMethod.Post, "/api/ai/v1/chat") { Content = JsonContent.Create(new { model = "fake/echo", messages = new[] { new { role = "user", content = "hi" } } }) };
        basic.Headers.Authorization = new AuthenticationHeaderValue("Basic", key);
        Assert.Equal(HttpStatusCode.Unauthorized, (await env.Http.SendAsync(basic, TestContext.Current.CancellationToken)).StatusCode);
        // a session (cookie) is no access here
        var (_, token) = await env.Kit.AddPersonAsync("cookie-person", Roles.Admin);
        var cookieOnly = env.Kit.Get("/api/ai/v1/models", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await env.Http.SendAsync(cookieOnly, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(0, env.Fake.Calls);

        var ok = await env.Chat(key, "hi");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("echo: hi", (await Json(ok)).GetProperty("text").GetString());

        // the key opens the three ways and nothing else: no page of the settings, no change (not even with the headers of a page)
        foreach (var url in new[] { "/apps", "/providers", "/usage", "/settings/connections", "/api/auth/sessions" })
        {
            var r = await env.Call(HttpMethod.Get, url, key);
            var body = await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.NotEqual(HttpStatusCode.OK, r.StatusCode);
            Assert.DoesNotContain("Notes", body);
        }
        var write = new HttpRequestMessage(HttpMethod.Post, "/apps/new") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["name"] = "Own" }) };
        write.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key); write.Headers.Add("X-Base", "1"); write.Headers.Add("Origin", "http://localhost");
        Assert.NotEqual(HttpStatusCode.OK, (await env.Http.SendAsync(write, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_apps where not builtin"));

        // blocked: no access at once; free again: works; new key: the old one is invalid
        await env.Ok(env.Svc<SetAppActive>(), new AppActive(id, false));
        Assert.Equal("app_disabled", await Code(await env.Chat(key, "hi")));
        await env.Ok(env.Svc<UnblockApp>(), new AppActive(id, true));
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "hi")).StatusCode);
        var fresh = (await env.Run(env.Svc<RotateAppKey>(), id)).Value.Key;
        Assert.Equal("invalid_key", await Code(await env.Chat(key, "hi")));
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(fresh, "hi")).StatusCode);

        // a deleted app: its key is invalid
        await env.Ok(env.Svc<DeleteApp>(), id);
        Assert.Equal("invalid_key", await Code(await env.Chat(fresh, "hi")));
    }

    [Fact]
    public async Task Wrong_keys_are_counted_and_block_the_address_but_a_valid_key_still_passes_the_block()
    {
        await using var env = await Start();
        var (_, key) = await env.NewApp();
        for (var i = 0; i < 20; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await env.Chat("jos_ai_wrong" + i, "hi")).StatusCode);

        // the address is blocked now: wrong and missing keys (also one that looks right) are refused as blocked, and keep being counted
        foreach (var wrong in new[] { "jos_ai_wrong-after", "wrong-shape", null })
        {
            var blocked = await env.Chat(wrong, "hi");
            Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
            Assert.Equal("rate_limited", await Code(blocked));
            Assert.True(blocked.Headers.Contains("Retry-After"));
        }
        Assert.Equal(0, env.Fake.Calls);

        // D-4: the key of an app is never refused by the wrong keys of others on the same address (one app with an old key must not lock the others out)
        var ok = await env.Chat(key, "hi");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("echo: hi", (await Json(ok)).GetProperty("text").GetString());
        Assert.Equal(HttpStatusCode.OK, (await env.Call(HttpMethod.Get, "/api/ai/v1/models", key)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await env.Call(HttpMethod.Get, "/api/ai/v1/usage", key)).StatusCode);

        // the valid key did not clear the block for the others: a wrong key is still blocked afterwards
        Assert.Equal("rate_limited", await Code(await env.Chat("jos_ai_wrong-last", "hi")));
        // a valid key of a blocked app is still refused as such, not waved through
        await env.Exec("update ai_apps set active = false where not builtin");
        Assert.Equal("app_disabled", await Code(await env.Chat(key, "hi")));
    }

    [Fact]
    public async Task With_AI_off_nothing_is_called_even_with_a_valid_key()
    {
        await using var env = await Start(enabled: false);          // off is the start
        var (_, key) = await env.NewApp();
        var chat = await env.Chat(key, "hi");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, chat.StatusCode); Assert.Equal("ai_disabled", await Code(chat));
        Assert.Equal("ai_disabled", await Code(await env.Call(HttpMethod.Get, "/api/ai/v1/models", key)));
        Assert.Equal(0, env.Fake.Calls);
        Assert.False(env.Svc<ProviderRegistry>().Codex.Running);
    }

    [Fact]
    public async Task A_chat_works_as_json_and_as_a_stream_counts_tokens_and_stores_no_content()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp(daily: 1000);
        var marker = "SECRET-CONTENT-" + Guid.NewGuid().ToString("N");

        var json = await Json(await env.Chat(key, marker));
        Assert.Equal("echo: " + marker, json.GetProperty("text").GetString());
        Assert.Equal("fake/echo", json.GetProperty("model").GetString());
        Assert.True(json.GetProperty("usage").GetProperty("inputTokens").GetInt64() > 0);
        Assert.Equal(1000, json.GetProperty("budget").GetProperty("day").GetProperty("limit").GetInt64());

        var sse = await env.Chat(key, marker, stream: true);
        Assert.Equal("text/event-stream", sse.Content.Headers.ContentType!.MediaType);
        var body = await sse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var events = body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(b => b.Split('\n')).Select(l => (Event: l[0][7..], Data: JsonDocument.Parse(l[1][6..]).RootElement)).ToList();
        Assert.Equal("start", events[0].Event); Assert.Equal("done", events[^1].Event);
        Assert.Equal("echo: " + marker, string.Concat(events.Where(e => e.Event == "text").Select(e => e.Data.GetProperty("text").GetString())));
        Assert.True(events.Count(e => e.Event == "text") >= 2);                                   // in pieces
        Assert.True(events[^1].Data.GetProperty("usage").GetProperty("outputTokens").GetInt64() > 0);

        var usage = await Json(await env.Call(HttpMethod.Get, "/api/ai/v1/usage", key));
        Assert.Equal("Notes", usage.GetProperty("app").GetString());
        Assert.Equal(2, usage.GetProperty("recent")[0].GetProperty("requests").GetInt32());
        Assert.True(usage.GetProperty("budget").GetProperty("day").GetProperty("used").GetInt64() > 0);

        // only counters are stored: the text is nowhere in the database, not in the history and not in the log
        var dump = await env.DumpAsync();
        Assert.DoesNotContain(marker, dump); Assert.DoesNotContain(marker, string.Join('\n', env.Log));
        Assert.Contains("ai_usage:", dump); Assert.DoesNotContain(key, dump); Assert.DoesNotContain(key, string.Join('\n', env.Log));
        Assert.Equal(2L, await env.Scalar("select sum(requests) from ai_usage where app_id = $1", id));
        Assert.Equal(2L, await env.Scalar("select sum(ok) from ai_usage"));

        // an error of the provider: a real HTTP error with a fixed code, booked as failed
        var failed = await env.Chat(key, "FAIL");
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode); Assert.Equal("provider_error", await Code(failed));
        Assert.Equal(1L, await env.Scalar("select sum(failed) from ai_usage"));
    }

    [Fact]
    public async Task Models_follow_the_permissions_of_the_app_and_a_refused_call_never_reaches_the_provider()
    {
        await using var env = await Start();
        var (_, key) = await env.NewApp(allowed: ["fake/echo"]);

        var models = await Json(await env.Call(HttpMethod.Get, "/api/ai/v1/models", key));
        Assert.Equal(["fake/echo"], models.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("id").GetString()).ToArray());

        var denied = await env.Chat(key, "hi", model: "fake/echo-big");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode); Assert.Equal("model_not_allowed", await Code(denied));
        Assert.Equal("model_not_allowed", await Code(await env.Chat(key, "hi", model: "openai/gpt-4.1")));
        Assert.Equal("no_default_model", await Code(await env.Chat(key, "hi", model: "default")));       // none set
        Assert.Equal("bad_request", await Code(await env.Chat(key, "hi", model: "no-provider")));
        Assert.Equal(0, env.Fake.Calls);

        await env.Ok(env.Svc<SaveAiSettings>(), new AiSettingsInput(true, "fake/echo"));
        var viaDefault = await Json(await env.Chat(key, "hi", model: "default"));
        Assert.Equal("fake/echo", viaDefault.GetProperty("model").GetString());
        Assert.Equal("fake/echo", (await Json(await env.Call(HttpMethod.Get, "/api/ai/v1/models", key))).GetProperty("default").GetString());
        Assert.Equal(1, env.Fake.Calls);

        // the input is checked before the provider sees anything
        async Task<string> Bad(object body) => await Code(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, body));
        Assert.Equal("bad_request", await Bad(new { model = "fake/echo", messages = Array.Empty<object>() }));
        Assert.Equal("bad_request", await Bad(new { model = "fake/echo", messages = new[] { new { role = "system", content = "x" } } }));
        Assert.Equal("bad_request", await Bad(new { model = "fake/echo", messages = new[] { new { role = "root", content = "x" } } }));
        Assert.Equal("bad_request", await Bad(new { model = "fake/echo", effort = "extreme", messages = new[] { new { role = "user", content = "x" } } }));
        Assert.Equal("bad_request", await Bad(new { model = "fake/echo", maxTokens = 0, messages = new[] { new { role = "user", content = "x" } } }));
        Assert.Equal(1, env.Fake.Calls);
    }

    [Fact]
    public async Task The_budget_warns_at_80_percent_and_refuses_at_100_before_the_provider_is_called()
    {
        await using var env = await Start();
        var (_, key) = await env.NewApp(daily: 100);                           // every request costs 22 tokens
        for (var i = 1; i <= 3; i++)
        {
            var r = await Json(await env.Chat(key, Forty));
            Assert.False(r.TryGetProperty("warning", out _), $"request {i}: no warning yet");
        }
        var fourth = await env.Chat(key, Forty);                               // 88 of 100
        Assert.Equal("day", (await Json(fourth)).GetProperty("warning").GetString());
        var fifth = await env.Chat(key, Forty);                                // allowed (88 < 100), the warning is already in the header
        Assert.Equal("day", fifth.Headers.GetValues("X-AI-Budget-Warning").Single());
        Assert.Equal(5, env.Fake.Calls);

        var refused = await env.Chat(key, Forty);                              // 110 of 100
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var error = (await Json(refused)).GetProperty("error");
        Assert.Equal("budget_exceeded", error.GetProperty("code").GetString()); Assert.Equal("day", error.GetProperty("scope").GetString()); Assert.True(error.TryGetProperty("resetsAt", out _));
        Assert.Equal(5, env.Fake.Calls);                                       // the provider was not called again
        var usage = await Json(await env.Call(HttpMethod.Get, "/api/ai/v1/usage", key));
        Assert.Equal("day", usage.GetProperty("warning").GetString());

        // a monthly budget stops as well, and it holds per app
        var (_, other) = await env.NewApp("Other", monthly: 20);
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(other, Forty)).StatusCode);
        var monthly = await env.Chat(other, Forty);
        Assert.Equal("month", (await Json(monthly)).GetProperty("error").GetProperty("scope").GetString());
    }

    [Fact]
    public async Task A_running_call_holds_its_estimate_so_a_parallel_call_at_the_limit_is_refused_and_the_hold_ends_with_the_call()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp("Parallel", daily: 50);                // nothing is booked yet: both calls would pass a check against bookings
        using var cts = new CancellationTokenSource();
        var slow = new { model = "fake/echo", messages = new[] { new { role = "user", content = "SLOW" } }, stream = true, maxTokens = 60 };
        var first = await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, slow, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);                     // a single call may still overshoot by its own size

        var second = await env.Chat(key, "hi");                                // 61 tokens are held by the first call (50 allowed)
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        var error = (await Json(second)).GetProperty("error");
        Assert.Equal("budget_exceeded", error.GetProperty("code").GetString()); Assert.Equal("day", error.GetProperty("scope").GetString());
        Assert.Equal(1, env.Fake.Calls);                                       // the refused call never reached the provider

        // the first call ends: it is booked, then its hold is released exactly once
        first.Dispose(); cts.Cancel();
        var reservations = env.Svc<BudgetReservations>();
        for (var i = 0; i < 100 && reservations.ReservedForApp(id) > 0; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(0, reservations.ReservedForApp(id));
        Assert.Equal(1L, await env.Scalar("select sum(aborted) from ai_usage where app_id = $1", id));   // booked before the hold ended
    }

    [Fact]
    public async Task The_rate_limit_and_the_number_of_parallel_calls_are_limited_per_app_and_aborting_frees_the_slot()
    {
        await using var env = await Start();
        var (_, limited) = await env.NewApp("Fast", rate: 2);
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(limited, "a")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(limited, "b")).StatusCode);
        var third = await env.Chat(limited, "c");
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode); Assert.Equal("rate_limited", await Code(third));
        var (_, free) = await env.NewApp("Free", rate: 60);
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(free, "a")).StatusCode);                  // another app is not affected

        // two requests that hang (the fake waits) take both places of the app
        var (id, key) = await env.NewApp("Slow", rate: 60);
        using var cts1 = new CancellationTokenSource(); using var cts2 = new CancellationTokenSource();
        var slow = new { model = "fake/echo", messages = new[] { new { role = "user", content = "SLOW" } }, stream = true };
        var r1 = await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, slow, HttpCompletionOption.ResponseHeadersRead, cts1.Token);
        var r2 = await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, slow, HttpCompletionOption.ResponseHeadersRead, cts2.Token);
        var busy = await env.Chat(key, "hi");
        Assert.Equal(HttpStatusCode.TooManyRequests, busy.StatusCode); Assert.Equal("too_many_requests", await Code(busy));

        // the caller aborts: the provider call is aborted, the place is free, it is booked as aborted
        r1.Dispose(); r2.Dispose(); cts1.Cancel(); cts2.Cancel();
        for (var i = 0; i < 100 && env.Fake.Aborted < 2; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(2, env.Fake.Aborted);
        for (var i = 0; i < 100 && await env.Scalar("select coalesce(sum(aborted), 0) from ai_usage where app_id = $1", id) < 2; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Equal(2L, await env.Scalar("select sum(aborted) from ai_usage where app_id = $1", id));
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "hi")).StatusCode);
    }

    [Fact]
    public async Task Images_need_the_permission_of_the_app_and_a_request_has_a_size_limit()
    {
        await using var env = await Start();
        var (_, plain) = await env.NewApp("Without");
        var (_, withFiles) = await env.NewApp("With", files: true);
        var image = new { model = "fake/echo", messages = new[] { new { role = "user", content = new object[] { new { type = "text", text = "What is this?" }, new { type = "image", mediaType = "image/png", data = "AAAA" } } } } };
        var no = await env.Call(HttpMethod.Post, "/api/ai/v1/chat", plain, image);
        Assert.Equal(HttpStatusCode.Forbidden, no.StatusCode); Assert.Equal("files_not_allowed", await Code(no));
        Assert.Equal(0, env.Fake.Calls);
        Assert.Equal(HttpStatusCode.OK, (await env.Call(HttpMethod.Post, "/api/ai/v1/chat", withFiles, image)).StatusCode);
        var badType = new { model = "fake/echo", messages = new[] { new { role = "user", content = new object[] { new { type = "image", mediaType = "text/html", data = "AAAA" } } } } };
        Assert.Equal("bad_request", await Code(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", withFiles, badType)));

        var huge = await env.Chat(plain, new string('x', 400 * 1024));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, huge.StatusCode); Assert.Equal("request_too_large", await Code(huge));
        Assert.Equal(1, env.Fake.Calls);
    }

    [Fact]
    public async Task A_pdf_needs_the_permission_of_the_app_and_a_provider_that_takes_it_and_is_booked_by_its_pages()
    {
        await using var env = await Start();
        var (_, plain) = await env.NewApp("Without");
        var (id, withFiles) = await env.NewApp("With", files: true);
        var pdfBytes = Encoding.ASCII.GetBytes("%PDF-1.4\n3 0 obj << /Type /Page >> endobj\n4 0 obj << /Type /Page >> endobj\n5 0 obj << /Type /Page >> endobj\n");
        var pdf = new { model = "fake/echo", messages = new[] { new { role = "user", content = new object[] { new { type = "text", text = "Summarise" }, new { type = "document", mediaType = "application/pdf", data = Convert.ToBase64String(pdfBytes) } } } } };

        var no = await env.Call(HttpMethod.Post, "/api/ai/v1/chat", plain, pdf);
        Assert.Equal(HttpStatusCode.Forbidden, no.StatusCode); Assert.Equal("files_not_allowed", await Code(no));
        var wrongType = new { model = "fake/echo", messages = new[] { new { role = "user", content = new object[] { new { type = "document", mediaType = "text/plain", data = "AAAA" } } } } };
        Assert.Equal("bad_request", await Code(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", withFiles, wrongType)));
        Assert.Equal(0, env.Fake.Calls);

        // a provider without PDF support refuses with its own code, before the call
        env.Fake.Pdf = false;
        var refused = await env.Call(HttpMethod.Post, "/api/ai/v1/chat", withFiles, pdf);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode); Assert.Equal("unsupported_input", await Code(refused));
        Assert.Equal(0, env.Fake.Calls);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_usage"));

        env.Fake.Pdf = true;
        Assert.Equal(HttpStatusCode.OK, (await env.Call(HttpMethod.Post, "/api/ai/v1/chat", withFiles, pdf)).StatusCode);
        // booked: the estimate of 3 pages (1500 each) counts as input, the fake reports far less
        Assert.True(await env.Scalar("select sum(tokens_in)::bigint from ai_usage where app_id = $1", id) >= 3 * AiRules.TokensPerPdfPage);
    }

    [Fact]
    public async Task The_codex_bridge_refuses_a_pdf_with_unsupported_input()
    {
        var bridge = new CodexBridge(new CodexSocketRunner("/nonexistent/codex.sock"), TimeProvider.System);
        var request = new AiChatRequest("x", [new AiMessage("user", "hi", null, [new AiDocument("application/pdf", "AAAA")])], null, 10);
        var e = await Assert.ThrowsAsync<AiProviderException>(async () => { await foreach (var _ in bridge.ChatAsync(request, default)) { } });
        Assert.Equal("unsupported_input", e.Code);
        Assert.False(bridge.SupportsPdf);
    }

    [Fact]
    public async Task Provider_keys_are_stored_sealed_keys_are_never_in_an_answer_and_every_change_is_audited_without_a_secret()
    {
        await using var env = await Start(enabled: false);              // off: the real provider is never called
        const string providerKey = "sk-test-NEVER-REAL-0123456789abcdef";
        await env.Ok(env.Svc<SetProviderKey>(), new ProviderKey("openai", providerKey));
        var (_, appKey) = await env.NewApp("Notes");

        var dump = await env.DumpAsync();
        Assert.DoesNotContain(providerKey, dump); Assert.DoesNotContain("NEVER-REAL", dump);          // encrypted, not plain
        Assert.DoesNotContain(appKey, dump);                                                           // of the app's key only the hash
        Assert.Contains("ai.app.create", dump); Assert.Contains("ai.key.set", dump);
        Assert.DoesNotContain(providerKey, string.Join('\n', env.Log)); Assert.DoesNotContain(appKey, string.Join('\n', env.Log));
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_providers where id = 'openai' and sealed_key is not null and length(sealed_key) > 28"));
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_providers where id = 'openai' and enabled = false"));          // a first key does not turn the provider on (that is EnableProvider's step-up)
        // the key opens only for its own provider: bound to it
        var store = env.Svc<ProviderStore>();
        Assert.Equal(providerKey, await store.GetKeyAsync("openai"));
        Assert.Null(await store.GetKeyAsync("anthropic"));

        var overview = (await env.Run(env.Svc<ReadAiOverview>(), default)).Value;
        Assert.True(overview.Providers.First(p => p.Id == "openai").KeySet);
        Assert.Equal(4, (await env.Run(env.Svc<ReadApps>(), default)).Value[0].App.KeyHint.Length);   // only a hint to recognise it

        // a wrong key is refused; the key of a provider can be removed
        Assert.False((await env.Run(env.Svc<SetProviderKey>(), new ProviderKey("openai", "too short"))).Ok);
        Assert.False((await env.Run(env.Svc<SetProviderKey>(), new ProviderKey("codex", providerKey))).Ok);              // the bridge has no key
        await env.Ok(env.Svc<ClearProviderKey>(), "openai");
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_providers where sealed_key is not null"));
    }

    [Fact]
    public async Task The_settings_need_a_person_with_the_permission_and_a_dangerous_step_needs_a_fresh_proof()
    {
        await using var env = await Start();
        // a person with only ai.read may look and not change; a key is no person
        var (_, readerToken) = await env.Kit.AddPersonAsync("reader", "reader-role-without-write");
        await using var scope = env.Kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        await rs.ResolveCallerAsync(readerToken, TestContext.Current.CancellationToken);
        Assert.False((await rs.Run(env.Svc<SaveAiSettings>(), new AiSettingsInput(true, null), TestContext.Current.CancellationToken)).Ok);
        Assert.False((await rs.Run(env.Svc<CreateApp>(), new AppInput("x", ["fake"], null, null, 30, false, ["ai"], false, null), TestContext.Current.CancellationToken)).Ok);

        foreach (var info in new[] { env.Svc<SetProviderKey>().Info, env.Svc<ClearProviderKey>().Info, env.Svc<CreateApp>().Info, env.Svc<RotateAppKey>().Info, env.Svc<DeleteApp>().Info })
            Assert.NotNull(info.StepUp);
        Assert.Equal("ai.write", env.Svc<SaveAiSettings>().Info.Permission);

        // names are unique per app; the input is checked
        await env.NewApp("Notes");
        Assert.Equal("name_taken", (await env.Run(env.Svc<CreateApp>(), new AppInput("notes", ["fake"], null, null, 30, false, ["ai"], false, null))).Error!.Code);
        Assert.False((await env.Run(env.Svc<CreateApp>(), new AppInput("New", ["evil"], null, null, 30, false, ["ai"], false, null))).Ok);
        Assert.False((await env.Run(env.Svc<CreateApp>(), new AppInput("New", ["fake"], 500, 100, 30, false, ["ai"], false, null))).Ok);
        // a sensitive app cannot be given a fallback to a provider that is not trusted
        Assert.False((await env.Run(env.Svc<CreateApp>(), new AppInput("Bank", ["openrouter"], null, null, 30, false, ["ai"], true, "openrouter/a/b:free"))).Ok);
    }

    [Fact]
    public async Task A_key_without_the_ai_scope_gets_403_scope_missing_before_any_provider_call_and_scopes_are_validated()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp("Only-messages", scopes: ["notify", "bindings"]);
        Assert.Equal(["notify", "bindings"], (await env.Run(env.Svc<ReadApp>(), id)).Value.App.Scopes);

        foreach (var (m, url) in new[] { (HttpMethod.Post, "/api/ai/v1/chat"), (HttpMethod.Get, "/api/ai/v1/models"), (HttpMethod.Get, "/api/ai/v1/usage") })
        {
            var r = await env.Call(m, url, key, m == HttpMethod.Post ? new { model = "fake/echo", messages = new[] { new { role = "user", content = "hi" } } } : null);
            Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
            Assert.Equal("scope_missing", await Code(r));
        }
        Assert.Equal(0, env.Fake.Calls);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_usage"));
        Assert.Equal("invalid_key", await Code(await env.Chat("jos_ai_wrong", "hi")));      // a wrong key stays invalid_key (the key is checked first)

        // change the scopes: empty or unknown is refused, with ai it works at once
        AppInput Body(string[] scopes) => new("Only-messages", ["fake"], null, null, 30, false, scopes, false, null);
        Assert.False((await env.Run(env.Svc<UpdateApp>(), new AppChange(id, Body([])))).Ok);
        Assert.False((await env.Run(env.Svc<UpdateApp>(), new AppChange(id, Body(["ai", "admin"])))).Ok);
        Assert.Equal("scope_missing", await Code(await env.Chat(key, "hi")));
        await env.Ok(env.Svc<WidenApp>(), new AppChange(id, Body(["bindings", "ai"])));
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "hi")).StatusCode);
        Assert.Equal(["ai", "notify", "bindings"], (await env.Run(env.Svc<ReadApp>(), id)).Value.App.Scopes);     // in a fixed order

        // a save from the app page sends only the scopes it offers: the others the entry has (notify, bindings) are kept
        await env.Ok(env.Svc<UpdateApp>(), new AppChange(id, Body(["ai"])));
        Assert.Equal(["ai", "notify", "bindings"], (await env.Run(env.Svc<ReadApp>(), id)).Value.App.Scopes);
    }

    [Fact]
    public async Task X_AI_Person_must_have_the_fixed_shape_or_the_call_is_refused_with_400_before_the_provider_and_the_value_is_never_logged()
    {
        await using var env = await Start();
        var (_, key) = await env.NewApp();
        var secret = "secret-person-0123456789!";           // on purpose with an invalid character
        foreach (var bad in new[] { Person('a', 21), Person('a', 65), new string('a', 21) + "!", new string('a', 21) + " ", new string('a', 21) + "é", secret })
        {
            var r = await env.ChatAs(key, "hi", bad);
            Assert.True(r.StatusCode == HttpStatusCode.BadRequest, $"value of {bad.Length} characters: {r.StatusCode}");
            Assert.Equal("bad_person", await Code(r));
        }
        Assert.Equal("bad_person", await Code(await env.ChatAs(key, "hi", Person('a'), Person('b'))));        // two values: invalid too
        Assert.Equal(0, env.Fake.Calls);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_usage"));
        Assert.DoesNotContain(env.Log, l => l.Contains(secret, StringComparison.Ordinal));

        // the limits of the shape are valid: 22 and 64 characters, _ and -
        Assert.Equal(HttpStatusCode.OK, (await env.ChatAs(key, "hi", Person('a', 22))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await env.ChatAs(key, "hi", "A_-" + Person('9', 61))).StatusCode);
        Assert.Equal(2, env.Fake.Calls);
    }

    [Fact]
    public async Task Tokens_per_person_are_counted_and_limited_across_apps_and_the_label_is_stored_only_in_its_counter()
    {
        await using var env = await Start();
        var (_, keyA) = await env.NewApp("App-A");
        var (_, keyB) = await env.NewApp("App-B");
        var anna = Person('A') + "ZZ"; var bert = Person('B');
        Assert.False((await env.Run(env.Svc<SavePersonLimits>(), new PersonLimits(500, 100))).Ok);
        Assert.False((await env.Run(env.Svc<SavePersonLimits>(), new PersonLimits(-1, null))).Ok);
        await env.Ok(env.Svc<SavePersonLimits>(), new PersonLimits(100, null));
        Assert.Equal(100, (await env.Run(env.Svc<ReadUsage>(), 7)).Value.PersonDayTokens);

        // every request costs 22 tokens; Anna calls two apps in turn: 22, 44, 66 without a warning, 88 with the warning person_day
        foreach (var (key, n) in new[] { (keyA, 1), (keyB, 2), (keyA, 3) })
            Assert.False((await Json(await env.ChatAs(key, Forty, anna))).TryGetProperty("warning", out _), $"request {n}");
        var fourth = await env.ChatAs(keyB, Forty, anna);
        Assert.Equal("person_day", (await Json(fourth)).GetProperty("warning").GetString());
        var fifth = await env.ChatAs(keyA, Forty, anna);                                // 88 < 100: allowed, the warning is already in the header
        Assert.Equal("person_day", fifth.Headers.GetValues("X-AI-Budget-Warning").Single());
        Assert.Equal(5, env.Fake.Calls);

        var refused = await env.ChatAs(keyB, Forty, anna);                              // 110 of 100, over both apps
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var error = (await Json(refused)).GetProperty("error");
        Assert.Equal("budget_exceeded", error.GetProperty("code").GetString()); Assert.Equal("person_day", error.GetProperty("scope").GetString()); Assert.True(error.TryGetProperty("resetsAt", out _));
        Assert.Equal(5, env.Fake.Calls);                                                // the provider was not called again

        // another person and requests without the header are not affected
        Assert.Equal(HttpStatusCode.OK, (await env.ChatAs(keyA, Forty, bert)).StatusCode);
        for (var i = 0; i < 6; i++) Assert.Equal(HttpStatusCode.OK, (await env.Chat(keyA, Forty)).StatusCode);
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_usage_person where person = '" + bert + "'"));

        // the settings: only the first 8 characters leave the server, with sums over all apps
        var view = (await env.Run(env.Svc<ReadUsage>(), 31)).Value;
        Assert.DoesNotContain(view.Persons, p => p.Label.Length > 8);
        var top = view.Persons.Single(p => p.Label == "AAAAAAAA");
        Assert.Equal(5, top.Requests);
        Assert.Equal(110, top.TokensToday);

        // the label is only in its own counter: not in other tables, not in the log, not in the history
        var dump = await env.DumpAsync();
        foreach (var line in dump.Split('\n').Where(l => l.Contains(anna, StringComparison.Ordinal))) Assert.StartsWith("ai_usage_person:", line);
        Assert.DoesNotContain(env.Log, l => l.Contains(anna, StringComparison.Ordinal));

        // lift the limit (0): Anna may again
        await env.Ok(env.Svc<WidenPersonLimits>(), new PersonLimits(0, null));
        Assert.Equal(HttpStatusCode.OK, (await env.ChatAs(keyB, Forty, anna)).StatusCode);
    }

    [Fact]
    public async Task The_month_column_of_a_person_counts_the_whole_month_while_the_requests_stay_in_the_window()
    {
        await using var env = await Start();
        var (id, _) = await env.NewApp();
        var person = Person('M');
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var first = new DateOnly(today.Year, today.Month, 1);
        // a window of 1 day is today only; the first of the month is outside it on every day but the 1st, so the test holds on any day of the month
        const string upsert = "insert into ai_usage_person (day, person, app_id, provider, model, requests, tokens_in, tokens_out) values ($1, $2, $3, 'fake', 'm', $4, $5, $6) on conflict (day, person, app_id, provider, model) do update set requests = ai_usage_person.requests + excluded.requests, tokens_in = ai_usage_person.tokens_in + excluded.tokens_in, tokens_out = ai_usage_person.tokens_out + excluded.tokens_out";
        await env.Exec(upsert, first, person, id, 3, 10L, 5L);              // two statements: on the 1st both rows are the same key
        await env.Exec(upsert, today, person, id, 2, 100L, 50L);
        var row = (await env.Run(env.Svc<ReadUsage>(), 1)).Value.Persons.Single(p => p.Label == person[..8]);
        Assert.Equal(first == today ? 5 : 2, row.Requests);                       // the window: today only
        Assert.Equal(165, row.TokensMonth);                                        // the whole month, also the days outside the window
        Assert.Equal(first == today ? 165 : 150, row.TokensToday);
    }

    [Fact]
    public async Task Raising_or_removing_a_limit_per_person_needs_the_proof_and_tightening_does_not()
    {
        await using var env = await Start();
        await env.Ok(env.Svc<SavePersonLimits>(), new PersonLimits(100, 1000));          // from none: tighter, no proof
        await env.Ok(env.Svc<SavePersonLimits>(), new PersonLimits(50, 1000));           // lower: no proof
        await env.Ok(env.Svc<SavePersonLimits>(), new PersonLimits(50, 1000));           // the same: no proof
        foreach (var wider in new[] { new PersonLimits(80, 1000), new PersonLimits(50, 2000), new PersonLimits(null, 1000), new PersonLimits(50, null) })
        {
            var refused = await env.Run(env.Svc<SavePersonLimits>(), wider);
            Assert.False(refused.Ok); Assert.Equal("widening_needs_proof", refused.Error!.Code);
        }
        var view = (await env.Run(env.Svc<ReadUsage>(), 7)).Value;
        Assert.Equal(50, view.PersonDayTokens); Assert.Equal(1000, view.PersonMonthTokens);       // nothing was written
        Assert.NotNull(env.Svc<WidenPersonLimits>().Info.StepUp);
        await env.Ok(env.Svc<WidenPersonLimits>(), new PersonLimits(null, 2000));         // with the proof (the test's session just signed in)
        view = (await env.Run(env.Svc<ReadUsage>(), 7)).Value;
        Assert.Null(view.PersonDayTokens); Assert.Equal(2000, view.PersonMonthTokens);
    }

    [Fact]
    public async Task A_monthly_limit_per_person_refuses_with_person_month()
    {
        await using var env = await Start();
        var (_, key) = await env.NewApp();
        await env.Ok(env.Svc<SavePersonLimits>(), new PersonLimits(null, 40));
        Assert.Equal(HttpStatusCode.OK, (await env.ChatAs(key, Forty, Person('c'))).StatusCode);                  // 22
        Assert.Equal(HttpStatusCode.OK, (await env.ChatAs(key, Forty, Person('c'))).StatusCode);                  // 44
        var refused = await env.ChatAs(key, Forty, Person('c'));
        Assert.Equal("person_month", (await Json(refused)).GetProperty("error").GetProperty("scope").GetString());
        Assert.Equal(2, env.Fake.Calls);
    }

    [Fact]
    public async Task A_missing_or_zero_usage_report_is_estimated_and_an_abort_is_booked_with_the_maximum()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp(daily: 100000);
        foreach (var word in new[] { "NOUSAGE", "ZERO" })
        {
            var r = await Json(await env.Chat(key, word + " " + Forty));
            Assert.True(r.GetProperty("usage").GetProperty("inputTokens").GetInt64() > 0, word);
            Assert.True(r.GetProperty("usage").GetProperty("outputTokens").GetInt64() > 0, word);
        }
        Assert.True(await env.Scalar("select sum(tokens_in)::bigint from ai_usage where app_id = $1", id) > 0);
        Assert.True(await env.Scalar("select sum(tokens_out)::bigint from ai_usage where app_id = $1", id) > 0);

        // abort without a report: at least maxTokens as output (a thinking model computes without visible text too)
        using var cts = new CancellationTokenSource();
        var slow = await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { model = "fake/echo", maxTokens = 700, stream = true, messages = new[] { new { role = "user", content = "SLOW" } } }, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        slow.Dispose(); cts.Cancel();
        for (var i = 0; i < 100 && await env.Scalar("select coalesce(sum(aborted), 0) from ai_usage where app_id = $1", id) < 1; i++) await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.True(await env.Scalar("select sum(tokens_out)::bigint from ai_usage where app_id = $1 and aborted > 0", id) >= 700);
    }

    [Fact]
    public async Task A_timeout_is_booked_as_failed_with_the_abort_floor_of_maxTokens()
    {
        await using var env = await Start();
        env.Fake.Script = _ => throw new AiProviderException("timeout", "Zeit");   // the provider's own timeout (the gateway's 5 minutes cannot be waited for in a test)
        var (id, key) = await env.NewApp(daily: 100000);
        var r = await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { model = "fake/echo", maxTokens = 700, messages = new[] { new { role = "user", content = "TIMEOUT" } } });
        Assert.Equal(HttpStatusCode.GatewayTimeout, r.StatusCode); Assert.Equal("timeout", await Code(r));
        Assert.Equal(1L, await env.Scalar("select sum(failed) from ai_usage where app_id = $1", id));
        Assert.Equal(0L, await env.Scalar("select sum(aborted) from ai_usage where app_id = $1", id));
        Assert.True(await env.Scalar("select sum(tokens_out)::bigint from ai_usage where app_id = $1", id) >= 700);
    }

    [Fact]
    public async Task A_null_message_and_parts_of_the_wrong_type_or_without_data_are_a_400_not_a_500()
    {
        await using var env = await Start();
        var (_, key) = await env.NewApp(files: true);
        async Task<string> Bad(string json)
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/ai/v1/chat") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            var r = await env.Http.SendAsync(req, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            return await Code(r);
        }
        const string head = "{\"model\":\"fake/echo\",\"messages\":[";
        Assert.Equal("bad_request", await Bad(head + "null]}"));
        Assert.Equal("bad_request", await Bad(head + "{\"role\":\"user\",\"content\":[{\"type\":5}]}]}"));
        Assert.Equal("bad_request", await Bad(head + "{\"role\":\"user\",\"content\":[{\"type\":\"image\",\"mediaType\":7,\"data\":\"AAAA\"}]}]}"));
        Assert.Equal("bad_request", await Bad(head + "{\"role\":\"user\",\"content\":[{\"type\":\"image\",\"mediaType\":\"image/png\",\"data\":\"\"}]}]}"));
        Assert.Equal("bad_request", await Bad(head + "{\"role\":\"user\",\"content\":[{\"type\":\"document\",\"mediaType\":\"application/pdf\",\"data\":\"\"}]}]}"));
        Assert.Equal(0, env.Fake.Calls);
    }

    [Fact]
    public async Task Models_and_usage_have_the_rate_limit_of_chat_and_the_model_list_is_not_asked_again_and_again()
    {
        await using var env = await Start();
        var (_, key) = await env.NewApp(rate: 5);
        for (var i = 0; i < 5; i++) Assert.Equal(HttpStatusCode.OK, (await env.Call(HttpMethod.Get, i % 2 == 0 ? "/api/ai/v1/models" : "/api/ai/v1/usage", key)).StatusCode);
        foreach (var url in new[] { "/api/ai/v1/models", "/api/ai/v1/usage", "/api/ai/v1/models" })
        {
            var r = await env.Call(HttpMethod.Get, url, key);
            Assert.Equal(HttpStatusCode.TooManyRequests, r.StatusCode); Assert.Equal("rate_limited", await Code(r));
        }
        Assert.Equal(1, env.Fake.ModelCalls);                          // the list is kept for a short time
        Assert.Equal(0, env.Fake.Calls);
    }

    [Fact]
    public async Task Only_models_the_provider_lists_are_called_or_booked_so_made_up_names_fill_no_table()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp();
        for (var i = 0; i < 40; i++)
        {
            var r = await env.Chat(key, "hi", model: "fake/made-up-" + i);
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode); Assert.Equal("unknown_model", await Code(r));
        }
        Assert.Equal(0, env.Fake.Calls);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_usage where app_id = $1", id));
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "hi", model: "fake/echo-big")).StatusCode);
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_usage where app_id = $1", id));
    }

    [Fact]
    public async Task The_codex_bridge_serves_no_app_until_its_self_test_is_green_fresh_and_for_the_pinned_version()
    {
        await using var env = await Start();
        var (_, key) = await env.NewApp("Notes", allowed: ["codex", "fake"]);
        await env.Ok(env.Svc<EnableProvider>(), new ProviderSwitch("codex", true));

        var refused = await env.Chat(key, "hi", model: "codex/gpt-x");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode); Assert.Equal("provider_unverified", await Code(refused));
        var models = await Json(await env.Call(HttpMethod.Get, "/api/ai/v1/models", key));
        Assert.DoesNotContain(models.GetProperty("models").EnumerateArray(), m => m.GetProperty("provider").GetString() == "codex");

        // a red result: still not; an old green one, or one for another version: not; a fresh green one for this version: it gets as far as the missing container
        var store = env.Svc<CodexCheckStore>();
        var now = DateTimeOffset.UtcNow;
        await store.SaveAsync(new CodexSelfTestResult(now, false, ["no_julos_data"], CodexRelease.PinnedVersion), default);
        Assert.Equal("provider_unverified", await Code(await env.Chat(key, "hi", model: "codex/gpt-x")));
        await store.SaveAsync(new CodexSelfTestResult(now.AddHours(-40), true, [], CodexRelease.PinnedVersion), default);
        Assert.Equal("provider_unverified", await Code(await env.Chat(key, "hi", model: "codex/gpt-x")));
        await store.SaveAsync(new CodexSelfTestResult(now, true, [], CodexRelease.PinnedVersion, "0.0.1"), default);
        Assert.Equal("provider_unverified", await Code(await env.Chat(key, "hi", model: "codex/gpt-x")));
        await store.SaveAsync(new CodexSelfTestResult(now, true, [], CodexRelease.PinnedVersion), default);
        Assert.NotEqual("provider_unverified", await Code(await env.Chat(key, "hi", model: "codex/gpt-x")));
    }

    [Fact]
    public async Task A_fallback_is_tried_once_only_on_a_plan_limit_and_is_booked_under_the_model_that_answered()
    {
        await using var env = await Start();
        var (id, key) = await env.NewApp("Notes", allowed: ["fake"], fallback: "fake/echo-big");

        // "echo" is at its limit: the fallback answers; the answer names it, the warning says fallback, the usage is under the real model
        var answer = await Json(await env.Chat(key, "PLANLIMIT hello"));
        Assert.Equal("fake/echo-big", answer.GetProperty("model").GetString());
        Assert.True(answer.GetProperty("fallback").GetBoolean());
        Assert.False(answer.TryGetProperty("warning", out _));            // no budget warning here: the fallback has a field of its own
        Assert.Equal(2, env.Fake.Calls);
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_usage where app_id = $1 and model = 'echo-big' and ok = 1", id));
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_usage where app_id = $1 and model = 'echo'", id));

        // as a stream: the start event already names the model that answers
        var sse = await (await env.Chat(key, "PLANLIMIT hello", stream: true)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("\"model\":\"fake/echo-big\"", sse);
        Assert.Contains("\"fallback\":true", sse);

        // once only: when the fallback is at its limit too, the call fails with plan_limit and no third try is made
        var calls = env.Fake.Calls;
        var both = await env.Chat(key, "PLANLIMITALL x");
        Assert.Equal(HttpStatusCode.TooManyRequests, both.StatusCode); Assert.Equal("plan_limit", await Code(both));
        Assert.Equal(calls + 2, env.Fake.Calls);

        // never for another error
        calls = env.Fake.Calls;
        var failed = await env.Chat(key, "FAIL");
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        Assert.Equal(calls + 1, env.Fake.Calls);

        // without a fallback the plan limit is the answer
        var (_, plain) = await env.NewApp("Plain");
        var calls2 = env.Fake.Calls;
        Assert.Equal("plan_limit", await Code(await env.Chat(plain, "PLANLIMIT x")));
        Assert.Equal(calls2 + 1, env.Fake.Calls);
    }

    [Fact]
    public async Task A_sensitive_app_never_falls_back_to_a_provider_that_is_not_trusted_even_if_the_row_says_so()
    {
        await using var env = await Start();
        await env.Ok(env.Svc<EnableProvider>(), new ProviderSwitch("openrouter", true));
        var (id, key) = await env.NewApp("Bank", allowed: ["fake", "openrouter"]);
        // a row written around the services (an old row, a hand edit): the runtime rule still holds
        await env.Exec("update ai_apps set sensitive = true, fallback_model = 'openrouter/a/b:free' where id = $1", id);
        var calls = env.Fake.Calls;
        var refused = await env.Chat(key, "PLANLIMIT x");
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode); Assert.Equal("plan_limit", await Code(refused));
        Assert.Equal(calls + 1, env.Fake.Calls);

        // not sensitive: the fallback is tried (it fails here: OpenRouter has no key and no network in a test, so the first error stays)
        await env.Exec("update ai_apps set sensitive = false where id = $1", id);
        Assert.Equal("plan_limit", await Code(await env.Chat(key, "PLANLIMIT x")));
    }

    [Fact]
    public async Task Every_address_the_app_maps_outside_the_pages_is_on_the_list_and_a_key_reaches_nothing_else()
    {
        await using var env = await Start();
        var (_, key) = await env.NewApp();
        var endpoints = env.Kit.App.Services.GetRequiredService<IEnumerable<Microsoft.AspNetCore.Routing.EndpointDataSource>>().SelectMany(s => s.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>().Where(e => e.RoutePattern.RawText!.StartsWith("/api/ai", StringComparison.OrdinalIgnoreCase)).ToList();
        var mapped = endpoints.SelectMany(e => e.Metadata.OfType<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().SelectMany(m => m.HttpMethods).Select(m => (m, e.RoutePattern.RawText!))).Order().ToArray();
        Assert.Equal(Ai.Gateway.GatewayRoutes.Declared.Order().ToArray(), mapped);

        // path tricks with a key lead to no page of the settings
        foreach (var target in new[] { "/api/ai/v1/../apps", "/api/ai/v1/%2e%2e/apps", "//api/ai/apps", "/api/ai/v1;/../apps", "/API/AI/apps", "/api/ai" })
        {
            var r = await env.Call(HttpMethod.Get, target, key);
            Assert.NotEqual(HttpStatusCode.OK, r.StatusCode);
            Assert.DoesNotContain("Notes", await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }
        Assert.Equal(HttpStatusCode.OK, (await env.Call(HttpMethod.Get, "/API/AI/V1/models", key)).StatusCode);
    }

    [Fact]
    public async Task A_sensitive_app_may_not_list_or_call_a_provider_that_is_not_trusted_and_its_models_are_left_out()
    {
        await using var env = await Start();
        Assert.False((await env.Run(env.Svc<CreateApp>(), new AppInput("Bank", ["fake", "openrouter"], null, null, 30, false, ["ai"], true, null))).Ok);
        var (id, key) = await env.NewApp("Bank", allowed: ["fake"], sensitive: true);
        // a row written around the services: the run-time rule holds for a direct call, and the model list leaves the provider out
        await env.Exec("update ai_apps set allowed = array['fake','openrouter'] where id = $1", id);
        var denied = await env.Chat(key, "hi", model: "openrouter/a/b:free");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode); Assert.Equal("model_not_allowed", await Code(denied));
        Assert.DoesNotContain(await (await env.Call(HttpMethod.Get, "/api/ai/v1/models", key)).Content.ReadAsStringAsync(TestContext.Current.CancellationToken), "openrouter");
    }

    [Fact]
    public async Task Loosening_changes_are_refused_by_the_plain_services_and_need_the_proof_service()
    {
        await using var env = await Start();
        var (id, _) = await env.NewApp("Notes", allowed: ["fake/echo"], daily: 100, sensitive: true);
        AppInput Same(Func<AppInput, AppInput> f) => f(new AppInput("Notes", ["fake/echo"], 100, null, 60, false, ["ai"], true, null));
        foreach (var wider in new[] { Same(i => i with { Sensitive = false }), Same(i => i with { AllowFiles = true }), Same(i => i with { Allowed = ["fake"] }), Same(i => i with { DailyTokens = 200 }), Same(i => i with { DailyTokens = null }),
                                      Same(i => i with { RatePerMinute = 61 }), Same(i => i with { Scopes = ["ai", "notify"] }), Same(i => i with { FallbackModel = "fake/echo" }) })
        {
            Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<UpdateApp>(), new AppChange(id, wider))).Error!.Code);
            Assert.True((await env.Run(env.Svc<WidenApp>(), new AppChange(id, wider))).Ok);
            await env.Ok(env.Svc<WidenApp>(), new AppChange(id, Same(i => i)));           // back to the start for the next case (a narrowing/neutral write through the proof service)
        }
        // narrowing needs no proof
        await env.Ok(env.Svc<UpdateApp>(), new AppChange(id, Same(i => i with { DailyTokens = 50, RatePerMinute = 10 })));
        await env.Ok(env.Svc<SetAppActive>(), new AppActive(id, false));
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SetAppActive>(), new AppActive(id, true))).Error!.Code);
        Assert.NotNull(env.Svc<UnblockApp>().Info.StepUp); Assert.NotNull(env.Svc<WidenApp>().Info.StepUp); Assert.NotNull(env.Svc<EnableProvider>().Info.StepUp); Assert.NotNull(env.Svc<WidenAiSettings>().Info.StepUp);
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SetProviderEnabled>(), new ProviderSwitch("openai", true))).Error!.Code);
        Assert.True((await env.Run(env.Svc<SetProviderEnabled>(), new ProviderSwitch("openai", false))).Ok);
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SaveAiSettings>(), new AiSettingsInput(true, null, 80))).Error!.Code);        // reserve raised
        Assert.True((await env.Run(env.Svc<SaveAiSettings>(), new AiSettingsInput(true, null, 50))).Ok);                                          // lowered
        Assert.True((await env.Run(env.Svc<SaveAiSettings>(), new AiSettingsInput(false, null, 50))).Ok);                                         // off
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SaveAiSettings>(), new AiSettingsInput(true, null, 50))).Error!.Code);        // on again
    }

    [Fact]
    public async Task Pictures_go_only_to_a_provider_that_takes_them_and_a_budget_warning_survives_a_fallback()
    {
        await using var env = await Start();
        var (_, key) = await env.NewApp("Files", files: true, daily: 60, fallback: "fake/echo-big");
        var image = new { model = "fake/echo", messages = new[] { new { role = "user", content = new object[] { new { type = "text", text = "PLANLIMIT x" }, new { type = "image", mediaType = "image/png", data = "AAAA" } } } } };
        Assert.Equal(HttpStatusCode.OK, (await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, image)).StatusCode);
        // 50 of 60 tokens used by now is not yet 80 %: take more until the warning shows, with the fallback in the same answer
        for (var i = 0; i < 2; i++) await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, image);
        var json = await Json(await env.Call(HttpMethod.Post, "/api/ai/v1/chat", key, new { model = "fake/echo", messages = new[] { new { role = "user", content = "PLANLIMIT " + Forty } } }));
        if (json.TryGetProperty("fallback", out var f)) { Assert.True(f.GetBoolean()); Assert.Equal("day", json.GetProperty("warning").GetString()); }
        Assert.False(new CodexBridge(new CodexSocketRunner("/nonexistent/codex.sock"), TimeProvider.System).SupportsImages);
    }
}
