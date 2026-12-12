using Ai.Integrations;
using Base.Core;

namespace Ai.Tests;

/// <summary>Pure rules of the AI gateway: keys, allowed models, budgets, the lock after wrong keys, shortened errors, reading the Codex output, booking. Ported from JulOS (AiRulesTests), with the rules of 2026-12-01 added.</summary>
public sealed class AiRulesTests
{
    private static System.Text.Json.JsonElement J(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Keys_are_random_hashed_and_only_found_by_their_own_hash()
    {
        var a = AiRules.NewKey(); var b = AiRules.NewKey();
        Assert.StartsWith(AiRules.KeyPrefix, a);
        Assert.NotEqual(a, b);
        Assert.True(a.Length >= 50);                                  // 256 bits of randomness, encoded
        Assert.Equal(AiRules.HashKey(a), AiRules.HashKey(a));
        Assert.Equal(4, AiRules.KeyHint(a).Length);

        var found = AiRules.Match(AiRules.HashKey(b), [(AiRules.HashKey(a), "a"), (AiRules.HashKey(b), "b")]);
        Assert.Equal("b", found);
        Assert.Null(AiRules.Match(AiRules.HashKey("jos_ai_other"), [(AiRules.HashKey(a), "a")]));

        Assert.Equal("abc", AiRules.BearerKey("Bearer abc"));
        Assert.Equal("abc", AiRules.BearerKey("bearer   abc "));
        Assert.Null(AiRules.BearerKey("Basic abc")); Assert.Null(AiRules.BearerKey("")); Assert.Null(AiRules.BearerKey(null)); Assert.Null(AiRules.BearerKey("Bearer " + new string('x', 201)));
    }

    [Fact]
    public void Model_permissions_name_a_provider_or_one_model()
    {
        Assert.True(AiRules.Allows(["openai"], "openai/gpt-4.1"));
        Assert.True(AiRules.Allows(["openai/gpt-4.1"], "openai/gpt-4.1"));
        Assert.False(AiRules.Allows(["openai/gpt-4.1"], "openai/gpt-4.1-mini"));
        Assert.False(AiRules.Allows(["openai"], "anthropic/claude"));
        Assert.False(AiRules.Allows(["openai"], "openaix/gpt"));        // not a part of a word
        Assert.False(AiRules.Allows(["openai"], "gpt-4.1")); Assert.False(AiRules.Allows(["openai"], "openai/")); Assert.False(AiRules.Allows([], "openai/x"));

        Assert.Equal(["openai", "codex/gpt-5"], AiRules.ValidateAllowed([" openai", "codex/gpt-5", "openai"], false).Allowed!);
        Assert.NotNull(AiRules.ValidateAllowed([], false).Error); Assert.NotNull(AiRules.ValidateAllowed(["evil"], false).Error); Assert.NotNull(AiRules.ValidateAllowed(["fake"], false).Error);
        Assert.Null(AiRules.ValidateAllowed(["fake"], true).Error);
    }

    [Fact]
    public void Budgets_warn_at_80_percent_and_stop_at_100()
    {
        Assert.Null(new AiBudget(0, 100, 0, 1000).Warning); Assert.Null(new AiBudget(79, 100, 0, null).Warning);
        Assert.Equal("day", new AiBudget(80, 100, 0, null).Warning);
        Assert.Equal("month", new AiBudget(0, null, 800, 1000).Warning);
        Assert.Null(new AiBudget(80, 100, 0, null).Exceeded);
        Assert.Equal("day", new AiBudget(100, 100, 0, 1000).Exceeded);
        Assert.Equal("month", new AiBudget(5, 100, 1000, 1000).Exceeded);
        Assert.Null(new AiBudget(100, 100, 0, null).Warning);                    // at 100 % it is no warning any more but a stop
        Assert.Null(new AiBudget(1_000_000, null, 1_000_000, null).Exceeded);    // without a limit never

        Assert.Null(AiRules.ValidateLimits(100, 1000, 30)); Assert.Null(AiRules.ValidateLimits(null, null, 1));
        Assert.NotNull(AiRules.ValidateLimits(0, null, 30)); Assert.NotNull(AiRules.ValidateLimits(2000, 1000, 30)); Assert.NotNull(AiRules.ValidateLimits(null, null, 0)); Assert.NotNull(AiRules.ValidateLimits(null, null, 601));
        Assert.NotNull(AiRules.ValidateName(" ")); Assert.NotNull(AiRules.ValidateName(new string('x', 61))); Assert.Null(AiRules.ValidateName("Notes"));
    }

    [Fact]
    public void Failed_keys_block_an_address_before_a_key_is_checked_and_the_block_ends_with_the_window()
    {
        var time = new ManualTime(DateTimeOffset.Parse("2026-11-23T10:00:00Z"));
        var limiter = new AiAuthLimiter(time, max: 3);
        for (var i = 0; i < 3; i++) { Assert.False(limiter.Blocked("192.0.2.4")); limiter.Fail("192.0.2.4"); }
        Assert.True(limiter.Blocked("192.0.2.4"));                 // blocked before the fourth key is looked at
        Assert.False(limiter.Blocked("192.0.2.8"));                // another address is free
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.False(limiter.Blocked("192.0.2.4"));
    }

    [Fact]
    public void Concurrency_is_limited_per_app()
    {
        var gate = new AiConcurrency(2); var a = Guid.NewGuid(); var b = Guid.NewGuid();
        Assert.True(gate.TryEnter(a)); Assert.True(gate.TryEnter(a)); Assert.False(gate.TryEnter(a));
        Assert.True(gate.TryEnter(b));
        gate.Leave(a); Assert.True(gate.TryEnter(a));
    }

    [Fact]
    public void Reservations_count_per_app_and_per_person_and_are_released_exactly()
    {
        var r = new BudgetReservations(); var a = Guid.NewGuid(); var b = Guid.NewGuid();
        r.Reserve(a, "p1", 100); r.Reserve(b, "p1", 50); r.Reserve(a, null, 10);
        Assert.Equal(110, r.ReservedForApp(a)); Assert.Equal(50, r.ReservedForApp(b)); Assert.Equal(150, r.ReservedForPerson("p1"));
        r.Release(a, "p1", 100);
        Assert.Equal(10, r.ReservedForApp(a)); Assert.Equal(50, r.ReservedForPerson("p1"));
        r.Release(a, null, 10); r.Release(b, "p1", 50);
        Assert.Equal(0, r.ReservedForApp(a)); Assert.Equal(0, r.ReservedForPerson("p1"));
        var shown = BudgetReservations.With(new AiBudget(10, 100, 20, 200), 80);
        Assert.Null(shown.Exceeded); Assert.Equal(90, shown.DayUsed); Assert.Equal(100, shown.MonthUsed);
        Assert.Equal("day", BudgetReservations.With(new AiBudget(10, 100, 20, null), 90).Exceeded);
    }

    [Fact]
    public void Provider_errors_are_cut_and_keys_are_removed_before_an_app_sees_them()
    {
        var shown = AiText.Safe("Incorrect API key provided: sk-proj-abcdef1234567890. Bearer eyJhbGciOiJIUzI1NiJ9.payload.signature123456 jos_ai_secretsecret " + new string('x', 400));
        Assert.DoesNotContain("sk-proj", shown); Assert.DoesNotContain("eyJ", shown); Assert.DoesNotContain("jos_ai_secret", shown);
        Assert.True(shown.Length <= AiText.MaxErrorLength + 1);
        Assert.Equal("", AiText.Safe(null)); Assert.Equal("short and good", AiText.Safe("  short \n and   good "));
        Assert.Equal(3, AiText.EstimateTokens("abcdefghi")); Assert.Equal(0, AiText.EstimateTokens(""));
    }

    [Fact]
    public void Device_login_output_gives_only_an_https_address_of_openai_and_a_code()
    {
        Assert.Equal("https://auth.openai.com/codex/device", CodexProtocol.LoginAddress("\u001b[1mOpen\u001b[0m \u001b[36mhttps://auth.openai.com/codex/device\u001b[0m")!.AbsoluteUri);
        Assert.Null(CodexProtocol.LoginAddress("http://auth.openai.com/x"));                       // https only
        Assert.Null(CodexProtocol.LoginAddress("https://evil.example/openai.com"));                // OpenAI's own host only
        Assert.Null(CodexProtocol.LoginAddress("https://notopenai.com/x"));
        Assert.Null(CodexProtocol.LoginAddress("https://user:pw@auth.openai.com/x"));
        Assert.Equal("ABCD-12345", CodexProtocol.LoginCode("  \u001b[1mABCD-12345\u001b[0m "));
        Assert.Null(CodexProtocol.LoginCode("Enter this one-time code")); Assert.Null(CodexProtocol.LoginCode("abcd-12345"));
    }

    [Fact]
    public void Codex_models_usage_and_conversations_are_read_and_flattened()
    {
        var models = CodexProtocol.ParseModels(J("""{"data":[{"model":"gpt-x","displayName":"X","supportedReasoningEfforts":[{"reasoningEffort":"low"},{"reasoningEffort":"high"}],"defaultReasoningEffort":"low"},{"id":"hidden","hidden":true},{"model":"y"}]}"""));
        Assert.Contains("gpt-x", models.Select(m => m.Id)); Assert.Contains("y", models.Select(m => m.Id));
        var x = models.First(m => m.Id == "gpt-x");
        Assert.Equal(["low", "high"], x.Efforts); Assert.Equal("low", x.DefaultEffort);

        var usage = CodexProtocol.ParseUsage(J("""{"rateLimits":{"planType":"plus","primary":{"usedPercent":140,"windowDurationMins":300,"resetsAt":1900000000},"secondary":{"usedPercent":3}}}"""))!;
        Assert.Equal("plus", usage.Plan); Assert.Equal(100, usage.Windows[0].UsedPercent); Assert.Equal(300, usage.Windows[0].Minutes); Assert.Equal(3, usage.Windows[1].UsedPercent);
        Assert.Null(CodexProtocol.ParseUsage(J("{}")));
        Assert.NotNull(CodexProtocol.PlanLimitIn("You've hit your usage limit. Try again at ...")); Assert.Null(CodexProtocol.PlanLimitIn("other"));

        var (instructions, prompt) = CodexBridge.Flatten([new AiMessage("user", "Hello")]);
        Assert.Equal("Hello", prompt); Assert.False(string.IsNullOrWhiteSpace(instructions));
        var (i2, p2) = CodexBridge.Flatten([new AiMessage("system", "Be short."), new AiMessage("user", "A"), new AiMessage("assistant", "B"), new AiMessage("user", "C")]);
        Assert.Equal("Be short.", i2); Assert.Equal("User: A\n\nAssistant: B\n\nUser: C", p2);
    }

    [Fact]
    public void Booking_takes_the_larger_of_the_report_and_the_estimate_and_an_abort_costs_at_least_the_maximum()
    {
        Assert.Equal((10, 12), AiRules.Book(0, 0, 10, 12, false, 1024));                // 0 and 0: not reported, the estimate counts
        Assert.Equal((50, 70), AiRules.Book(50, 70, 10, 12, false, 1024));              // the provider's report when it is higher
        Assert.Equal((10, 900), AiRules.Book(0, 900, 10, 12, false, 1024));             // thinking model: reported more than visible
        Assert.Equal((10, 1024), AiRules.Book(0, 0, 10, 12, true, 1024));               // abort without a report: at least maxTokens
        Assert.Equal((10, 12), AiRules.Book(10, 12, 10, 12, true, 1024));               // abort with a report: the report
        Assert.Equal((0, 0), AiRules.Book(-5, -5, 0, 0, false, 1024));
    }

    [Fact]
    public void The_table_of_wrong_addresses_stays_bounded_and_a_full_table_is_swept_once_per_window()
    {
        var time = new ManualTime(DateTimeOffset.Parse("2026-11-23T10:00:00Z"));
        var limiter = new AiAuthLimiter(time, max: 3);
        for (var i = 0; i < AiAuthLimiter.MaxTracked + 500; i++) limiter.Fail("10.0." + (i / 250) + "." + (i % 250));
        Assert.Equal(AiAuthLimiter.MaxTracked, limiter.Tracked);                         // does not grow further
        Assert.False(limiter.Blocked("10.99.99.99"));
        time.Advance(TimeSpan.FromSeconds(61));
        limiter.Fail("11.0.0.1");                                                        // the window is over: swept, the new address is kept
        Assert.True(limiter.Tracked < 10);
    }

    [Fact]
    public void The_person_label_has_a_fixed_shape_and_scopes_are_a_known_non_empty_set()
    {
        Assert.True(AiRules.ValidPerson(new string('a', 22)));
        Assert.True(AiRules.ValidPerson(new string('Z', 64)));
        Assert.True(AiRules.ValidPerson("a_b-c" + new string('0', 17)));
        foreach (var bad in new[] { null, "", new string('a', 21), new string('a', 65), new string('a', 21) + "!", new string('a', 21) + " ", new string('a', 21) + "ä", new string('a', 21) + "\n", new string('a', 21) + "." })
            Assert.False(AiRules.ValidPerson(bad), bad);

        Assert.Equal(["ai", "notify"], AiRules.ValidateScopes(["notify", "ai", "ai"]).Scopes!);
        Assert.NotNull(AiRules.ValidateScopes([]).Error);
        Assert.NotNull(AiRules.ValidateScopes(null).Error);
        Assert.NotNull(AiRules.ValidateScopes(["ai", "root"]).Error);
        Assert.Equal("person_day", AiRules.PersonScope("day"));
        Assert.Null(AiRules.PersonScope(null));
        Assert.Equal((null, null), AiRules.ValidatePersonLimit(0));
        Assert.Equal((5L, null), AiRules.ValidatePersonLimit(5));
        Assert.NotNull(AiRules.ValidatePersonLimit(-1).Error);
    }

    [Fact]
    public void A_fallback_is_one_allowed_model_and_a_sensitive_app_never_falls_back_to_a_provider_that_is_not_trusted()
    {
        string[] allowed = ["openai", "openrouter/a/b:free"];
        Assert.Null(AiRules.ValidateFallback(null, allowed, false));
        Assert.Null(AiRules.ValidateFallback("openai/gpt-4.1-mini", allowed, true));
        Assert.Null(AiRules.ValidateFallback("openrouter/a/b:free", allowed, false));
        Assert.NotNull(AiRules.ValidateFallback("openrouter/a/b:free", allowed, true));        // money, documents, health: no
        Assert.NotNull(AiRules.ValidateFallback("anthropic/claude", allowed, false));          // not in the allowed list
        Assert.NotNull(AiRules.ValidateFallback("nomodel", allowed, false));
    }

    [Fact]
    public void A_pdf_is_counted_by_its_page_objects_with_a_minimum_of_one()
    {
        var pdf = "%PDF-1.4\n1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n2 0 obj << /Type /Pages /Count 2 >> endobj\n3 0 obj << /Type /Page >> endobj\n4 0 obj << /Type/Page >> endobj\n";
        Assert.Equal(2, AiRules.PdfPages(Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(pdf))));
        Assert.Equal(1, AiRules.PdfPages(Convert.ToBase64String("nothing"u8.ToArray())));
        Assert.Equal(1, AiRules.PdfPages("not base64 !!"));
    }

    [Fact]
    public void A_compressed_pdf_is_estimated_by_its_size_at_least()
    {
        var big = Convert.ToBase64String(new byte[300_000]);       // no page objects visible: 1 page = 1500, but 300 000 / 3000 = 100
        Assert.Equal(1500, AiRules.PdfTokens(Convert.ToBase64String("tiny"u8.ToArray())));
        Assert.Equal(100 < 1500 ? 1500 : 100, AiRules.PdfTokens(big));
        Assert.Equal(1000 * 3 > 0 ? 3000 : 0, AiRules.PdfTokens(Convert.ToBase64String(new byte[9_000_000])));
    }

    [Fact]
    public void Widening_is_every_change_that_loosens_something()
    {
        var old = new AiApp(Guid.NewGuid(), "A", "abcd", true, ["fake/echo"], 100, 1000, 30, false, DateTimeOffset.UtcNow, null, ["ai"], true, null);
        AppInput Same() => new("A", ["fake/echo"], 100, 1000, 30, false, ["ai"], true, null);
        Assert.False(AppRules.Widens(old, Same()));
        Assert.False(AppRules.Widens(old, Same() with { DailyTokens = 50, RatePerMinute = 5 }));
        Assert.True(AppRules.Widens(old, Same() with { Sensitive = false }));
        Assert.True(AppRules.Widens(old, Same() with { AllowFiles = true }));
        Assert.True(AppRules.Widens(old, Same() with { Allowed = ["fake"] }));
        Assert.True(AppRules.Widens(old, Same() with { MonthlyTokens = null }));
        Assert.True(AppRules.Widens(old, Same() with { Scopes = ["ai", "notify"] }));
        Assert.True(AppRules.Widens(old, Same() with { FallbackModel = "fake/echo-big" }));
    }

    [Fact]
    public void A_wrong_budget_or_rate_names_its_own_field_and_never_a_field_without_a_control()
    {
        static AppInput With(long? daily = null, long? monthly = null, int rate = 30) => new("Notes", ["fake"], daily, monthly, rate, false, ["ai"], false, "");
        Assert.Null(AppRules.Check(With(), true));
        Assert.Null(AppRules.Check(With(100, 1000), true));
        Assert.Equal("invalid", AppRules.Check(With(daily: -1), true)!.Fields!["daily"]);          // a negative or non-number budget is read as -1
        Assert.Equal("invalid", AppRules.Check(With(monthly: -1), true)!.Fields!["monthly"]);
        Assert.Equal("out_of_range", AppRules.Check(With(rate: -1), true)!.Fields!["rate"]);
        Assert.Equal("limit_order", AppRules.Check(With(daily: 2000, monthly: 1000), true)!.Fields!["daily"]);
        Assert.DoesNotContain("limits", AppRules.Check(With(daily: -1, monthly: -1, rate: 0), true)!.Fields!.Keys);
    }

    [Fact]
    public void A_wrong_line_of_the_allowed_models_is_named_by_line_and_entry()
    {
        Assert.Null(AiRules.FirstBadAllowedLine("openai\ncodex/gpt-5"));
        Assert.Null(AiRules.FirstBadAllowedLine(""));
        Assert.Equal((2, "evil/model"), AiRules.FirstBadAllowedLine("openai\nevil/model\nanthropic"));
        Assert.Equal((1, "openai/"), AiRules.FirstBadAllowedLine("openai/"));
        Assert.Equal((3, "openrouter"), AiRules.FirstBadAllowedLine("openai\r\n\r\nopenrouter", sensitive: true));          // a sensitive app may not use a provider that is not trusted
        Assert.Equal(["ai"], AiRules.OfferedScopes);          // "notify" and "bindings" do nothing yet and are not offered
    }
}
