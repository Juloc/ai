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
}
