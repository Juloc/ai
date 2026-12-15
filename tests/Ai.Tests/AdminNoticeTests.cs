using System.Net;
using Base.Data;
using Base.Accounts;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>
/// The notices to the admins (decisions D-1, D-5, D-6 of 15 Dec): each goes to every active admin and to nobody else, in the admin's language, and only ONCE per key; what was sent is kept in the database, so a new process does not repeat it.
/// </summary>
public sealed class AdminNoticeTests
{
    private static Task<long> Count(Env env, string where = "true") => env.Scalar("select count(*) from notifications where " + where);

    [Fact]
    public void The_limit_level_is_80_from_four_fifths_and_100_at_the_limit_and_none_without_a_limit()
    {
        Assert.Null(LimitRules.Level(new AiBudget(0, null, 10_000, null)));
        Assert.Null(LimitRules.Level(new AiBudget(0, null, 79, 100)));
        Assert.Equal(80, LimitRules.Level(new AiBudget(0, null, 80, 100)));
        Assert.Equal(80, LimitRules.Level(new AiBudget(0, null, 99, 100)));
        Assert.Equal(100, LimitRules.Level(new AiBudget(0, null, 100, 100)));
        Assert.Equal(100, LimitRules.Level(new AiBudget(0, null, 400, 100)));
        var app = Guid.NewGuid();
        Assert.NotEqual(LimitRules.Key(app, 80, new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero)), LimitRules.Key(app, 80, new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)));      // a new month tells again
    }

    [Fact]
    public async Task An_app_that_crosses_80_and_100_percent_of_its_month_tells_the_admins_once_each_also_after_a_restart()
    {
        await using var env = await Start();
        await env.Kit.AddPersonAsync("admin2", Roles.Admin);
        await env.Kit.AddPersonAsync("someone", "owner");                         // no admin: gets nothing
        var (id, key) = await env.NewApp("Notes", monthly: 1000);
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "hi")).StatusCode);
        Assert.Equal(0L, await Count(env));                                          // far below 80 %

        await env.Svc<AiUsageStore>().RecordAsync(id, "fake", "echo", "ok", 400, 400, 1);        // 800 and a bit: 80 %
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "hi")).StatusCode);
        Assert.Equal(2L, await Count(env, "kind = 'ai.limit80'"));                   // one per admin
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "hi again")).StatusCode);
        Assert.Equal(2L, await Count(env, "kind = 'ai.limit80'"));                   // not again for the same app and month
        Assert.Contains("Notes", await env.Kit.Data.ScalarAsync<string>("select title from notifications where kind = 'ai.limit80' limit 1", ct));

        // 100 %: a call that overshoots; a fresh object (like a restart) knows nothing, the database does
        await env.Svc<AiUsageStore>().RecordAsync(id, "fake", "echo", "ok", 200, 200, 1);
        var app = (await env.Run(env.Svc<ReadApps>(), default(Base.Service.None))).Value.Single(a => a.App.Id == id).App;
        var restarted = new LimitNotices(env.Svc<AdminNotices>(), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<LimitNotices>.Instance);
        var budget = await env.Svc<AiUsageStore>().BudgetAsync(app, ct);
        Assert.Equal(100, LimitRules.Level(budget));
        await restarted.CheckAsync(app, budget);
        await restarted.CheckAsync(app, budget);
        await new LimitNotices(env.Svc<AdminNotices>(), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<LimitNotices>.Instance).CheckAsync(app, budget);
        Assert.Equal(2L, await Count(env, "kind = 'ai.limit100'"));
        Assert.Equal(2L, await Count(env, "kind = 'ai.limit80'"));                   // the 80 % ones are not sent again at 100 %

        // no limit, no notice
        var (open, openKey) = await env.NewApp("Free", monthly: null);
        await env.Svc<AiUsageStore>().RecordAsync(open, "fake", "echo", "ok", 900_000, 900_000, 1);
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(openKey, "hi")).StatusCode);
        Assert.Equal(4L, await Count(env, "kind like 'ai.limit%'"));
    }

    [Fact]
    public async Task A_notice_is_in_the_language_of_each_admin_and_a_failed_send_gives_the_key_back()
    {
        await using var env = await Start();
        var ct = TestContext.Current.CancellationToken;
        await env.Kit.AddPersonAsync("admin-en", Roles.Admin);
        var english = (await env.Kit.Data.QueryAsync("select id from users where name = 'admin-en'", r => r.GetGuid(0), ct))[0];
        await env.Exec("insert into user_settings (user_id, key, value) values ($1, 'lang', to_jsonb('en'::text))", english);
        var notices = env.Svc<AdminNotices>();
        Assert.Equal(NoticeResult.Sent, await notices.SendOnceAsync("limit80:test", "ai.limit80", "notice.limit80", "/apps", "warn", new Dictionary<string, string> { ["app"] = "Notes" }, ct));
        Assert.Equal(NoticeResult.Already, await notices.SendOnceAsync("limit80:test", "ai.limit80", "notice.limit80", "/apps", "warn", new Dictionary<string, string> { ["app"] = "Notes" }, ct));
        var titles = await env.Kit.Data.QueryAsync("select title from notifications order by title", r => r.GetString(0), ct);
        Assert.Equal(2, titles.Count);
        Assert.Contains(titles, t => t.Contains("80 % of the monthly budget"));
        Assert.Contains(titles, t => t.Contains("80 % des Monatsbudgets"));

        // a text that does not exist: nothing stays claimed, the next try may send
        Assert.Equal(NoticeResult.Failed, await notices.SendOnceAsync("x:1", "ai.limit80", "notice.nothing", "/apps", "warn", null, ct));
        Assert.False(await notices.HeldAsync("x:1", ct));
    }

    [Fact]
    public async Task A_call_answered_by_the_fallback_model_marks_its_usage_row_and_tells_the_admins_once_per_app_and_day()
    {
        await using var env = await Start();
        await env.Kit.AddPersonAsync("admin2", Roles.Admin);
        var (id, key) = await env.NewApp("Notes", allowed: ["fake"], fallback: "fake/echo-big");
        var other = await env.NewApp("Mail", allowed: ["fake"], fallback: "fake/echo-big");
        var ct = TestContext.Current.CancellationToken;

        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "plain hello")).StatusCode);          // the first model answers: no mark, no notice
        Assert.Equal(0L, await Count(env, "kind = 'ai.fallback'"));
        Assert.Equal(0L, await env.Scalar("select coalesce(sum(fallback_requests), 0) from ai_usage"));

        for (var i = 0; i < 3; i++) Assert.True((await Json(await env.Chat(key, "PLANLIMIT hello"))).GetProperty("fallback").GetBoolean());
        Assert.Equal(2L, await Count(env, "kind = 'ai.fallback'"));                                  // one per admin, once for the app and the day
        Assert.Equal(3L, await env.Scalar("select fallback_requests::bigint from ai_usage where app_id = $1 and model = 'echo-big'", id));
        Assert.Equal(0L, await env.Scalar("select coalesce(sum(fallback_requests), 0)::bigint from ai_usage where app_id = $1 and model = 'echo'", id));
        var title = await env.Kit.Data.ScalarAsync<string>("select title from notifications where kind = 'ai.fallback' limit 1", ct);
        Assert.Contains("Notes", title);

        // another app, the same day: its own notice; the same app a new day: told again (the key holds the day)
        Assert.True((await Json(await env.Chat(other.Key, "PLANLIMIT hello"))).GetProperty("fallback").GetBoolean());
        Assert.Equal(4L, await Count(env, "kind = 'ai.fallback'"));
        Assert.NotEqual(FallbackNotices.Key(id, new DateTimeOffset(2026, 12, 15, 9, 0, 0, TimeSpan.Zero)), FallbackNotices.Key(id, new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero)));

        // the usage page marks the row of the fallback model and no other
        var rows = (await env.Run(env.Svc<ReadUsage>(), 7)).Value.Rows;
        Assert.Contains(rows, r => r.App == "Notes" && r.Model == "echo-big" && r.FallbackRequests == 3);
        Assert.DoesNotContain(rows, r => r.Model == "echo" && r.FallbackRequests > 0);
    }

    [Fact]
    public async Task A_notice_with_no_admin_claims_nothing_and_one_admin_that_cannot_be_told_does_not_stop_or_repeat_it_for_the_others()
    {
        await using var env = await Start();
        var ct = TestContext.Current.CancellationToken;
        var notices = env.Svc<AdminNotices>();
        var values = new Dictionary<string, string> { ["app"] = "Notes" };
        await env.Exec("update users set state = 'blocked'");                                       // nobody can be told
        Assert.Equal(NoticeResult.NoAdmins, await notices.SendOnceAsync("limit80:none", "ai.limit80", "notice.limit80", "/apps", "warn", values, ct));
        Assert.False(await notices.HeldAsync("limit80:none", ct));                                  // nothing claimed: a later admin still gets it
        await env.Exec("update users set state = 'active'");
        await env.Kit.AddPersonAsync("admin2", Roles.Admin);

        // a shutdown in the middle (cancelled token) gives the claim back
        using var cancelled = new CancellationTokenSource(); await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => notices.SendOnceAsync("state:x", "ai.limit80", "notice.limit80", "/apps", "warn", values, cancelled.Token));
        Assert.False(await notices.HeldAsync("state:x", ct));

        // one admin whose notice cannot be stored (a draft the base refuses is made by a too long app name for the title): the others still get it, once
        var long120 = new Dictionary<string, string> { ["app"] = new string('x', 200) };
        Assert.Equal(NoticeResult.Failed, await notices.SendOnceAsync("limit80:long", "ai.limit80", "notice.limit80", "/apps", "warn", long120, ct));          // nobody could be told: given back
        Assert.False(await notices.HeldAsync("limit80:long", ct));
        Assert.Equal(NoticeResult.Sent, await notices.SendOnceAsync("limit80:ok", "ai.limit80", "notice.limit80", "/apps", "warn", values, ct));
        Assert.Equal(NoticeResult.Already, await notices.SendOnceAsync("limit80:ok", "ai.limit80", "notice.limit80", "/apps", "warn", values, ct));
        Assert.Equal(2L, await Count(env, "kind = 'ai.limit80'"));
    }

    // ---- D-6: Codex not ready ----

    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static Ai.Integrations.CodexSelfTestResult Green(TimeSpan age) => new(Now - age, true, [], "0.1.0");

    [Fact]
    public void Codex_is_not_ready_for_a_red_or_old_self_test_or_a_lost_sign_in_and_unknown_is_not_a_loss()
    {
        var ready = new Ai.Integrations.AiProviderState("ready");
        var green = Green(TimeSpan.FromHours(3)) with { Pinned = Ai.Integrations.CodexRelease.PinnedVersion };
        Assert.Equal(true, CodexReadiness.Standing(green, ready, Now).Ready);
        Assert.Equal("selftest_red", CodexReadiness.Standing(green with { Ok = false, Failed = ["no_docker_socket"] }, ready, Now).Reason);
        Assert.Equal("selftest_old", CodexReadiness.Standing(green with { At = Now - TimeSpan.FromHours(37) }, ready, Now).Reason);
        Assert.Equal("selftest_old", CodexReadiness.Standing(green with { Pinned = "9.9.9" }, ready, Now).Reason);
        Assert.Equal("not_signed_in", CodexReadiness.Standing(green, new Ai.Integrations.AiProviderState("not_signed_in"), Now).Reason);
        Assert.Null(CodexReadiness.Standing(null, ready, Now).Ready);                                                          // no self-test yet: the verification is about to make one
        Assert.Null(CodexReadiness.Standing(green, new Ai.Integrations.AiProviderState("error", "sidecar_unreachable"), Now).Ready);      // a moment, not a loss
        Assert.Null(CodexReadiness.Standing(green, new Ai.Integrations.AiProviderState("login_waiting"), Now).Ready);
    }

    [Fact]
    public async Task Codex_turning_not_ready_tells_the_admins_once_per_phase_and_again_only_after_it_was_ready_once_more()
    {
        await using var env = await Start();
        await env.Kit.AddPersonAsync("admin2", Roles.Admin);
        var ct = TestContext.Current.CancellationToken;
        var readiness = env.Svc<CodexReadiness>();
        var checks = env.Svc<CodexCheckStore>();
        var now = DateTimeOffset.UtcNow;
        var signIn = "ready";
        readiness.SignInOverride = _ => Task.FromResult(new Ai.Integrations.AiProviderState(signIn));
        Task Save(bool ok, TimeSpan age) => checks.SaveAsync(new Ai.Integrations.CodexSelfTestResult(now - age, ok, ok ? [] : ["no_docker_socket"], "0.1.0"), ct);

        // Codex is off: nothing to tell, whatever the test says
        await Save(false, TimeSpan.Zero);
        Assert.Null((await readiness.CheckAsync(ct)).Ready);
        Assert.Equal(0L, await Count(env, "kind = 'ai.codex_not_ready'"));

        await env.Exec("insert into ai_providers (id, enabled) values ('codex', true) on conflict (id) do update set enabled = true");
        Assert.Equal(false, (await readiness.CheckAsync(ct)).Ready);                          // red: the phase begins, one notice per admin
        Assert.Equal(2L, await Count(env, "kind = 'ai.codex_not_ready'"));
        await readiness.CheckAsync(ct); await readiness.CheckAsync(ct);                        // every minute of the loop: nothing more
        await Save(false, TimeSpan.Zero);
        await readiness.CheckAsync(ct);
        Assert.Equal(2L, await Count(env, "kind = 'ai.codex_not_ready'"));
        Assert.True(await env.Svc<AdminNotices>().HeldAsync(CodexReadiness.StateKey, ct));     // kept in the database: a restart does not repeat it

        // ready once more: the phase ends; then the sign-in is lost: a second phase, a second notice
        await checks.SaveAsync(new Ai.Integrations.CodexSelfTestResult(now, true, [], "0.1.0", Ai.Integrations.CodexRelease.PinnedVersion), ct);
        Assert.Equal(true, (await readiness.CheckAsync(ct)).Ready);
        Assert.False(await env.Svc<AdminNotices>().HeldAsync(CodexReadiness.StateKey, ct));
        signIn = "not_signed_in";
        Assert.Equal("not_signed_in", (await readiness.CheckAsync(ct)).Reason);
        // the bell holds one notice per admin for this state: the new phase replaces the old one (same kind and key), so it is told again as a fresh, unread one with its own reason
        Assert.Equal(2L, await Count(env, "kind = 'ai.codex_not_ready' and read_at is null and body like '%ChatGPT%'"));
        await readiness.CheckAsync(ct);
        Assert.Equal(2L, await Count(env, "kind = 'ai.codex_not_ready'"));
        Assert.True(await env.Svc<AdminNotices>().HeldAsync(CodexReadiness.StateKey, ct));

        // a green test that grew too old is a phase too (after ready once more)
        signIn = "ready";
        Assert.Equal(true, (await readiness.CheckAsync(ct)).Ready);
        await checks.SaveAsync(new Ai.Integrations.CodexSelfTestResult(now - TimeSpan.FromHours(40), true, [], "0.1.0", Ai.Integrations.CodexRelease.PinnedVersion), ct);
        Assert.Equal("selftest_old", (await readiness.CheckAsync(ct)).Reason);
        Assert.Equal(2L, await Count(env, "kind = 'ai.codex_not_ready' and read_at is null and body like '%36%'"));
    }
}
