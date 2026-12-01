using System.Net;
using System.Text;
using Ai.Integrations;

namespace Ai.Tests;

/// <summary>Pure logic of the providers: model ids, the OpenRouter 429, the free marker, the fake provider. No network, no database (TEST-01).</summary>
public class ProviderTests
{
    private sealed class Stub(HttpStatusCode status, string body, string type = "application/json") : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) });
        }
    }

    [Theory]
    [InlineData("openrouter/meta-llama/llama-3.3-70b-instruct:free", "openrouter", "meta-llama/llama-3.3-70b-instruct:free")]
    [InlineData("openai/gpt-4.1", "openai", "gpt-4.1")]
    public void A_model_id_splits_on_the_first_slash_only(string id, string provider, string model)
    {
        Assert.True(AiRules.TrySplitModel(id, out var p, out var m));
        Assert.Equal((provider, model), (p, m));
    }

    [Theory]
    [InlineData("nomodel")]
    [InlineData("/x")]
    [InlineData("openai/")]
    public void A_model_id_without_provider_or_model_is_refused(string id) => Assert.False(AiRules.TrySplitModel(id, out _, out _));

    [Fact]
    public void A_provider_allows_all_its_models_and_a_single_entry_only_that_model()
    {
        Assert.True(AiRules.Allows(["openrouter"], "openrouter/a/b:free"));
        Assert.True(AiRules.Allows(["openrouter/a/b:free"], "openrouter/a/b:free"));
        Assert.False(AiRules.Allows(["openrouter/a/b:free"], "openrouter/a/c:free"));
    }

    [Fact]
    public void OpenRouter_is_known_and_not_trusted()
    {
        Assert.Contains("openrouter", AiRules.ProviderIds);
        Assert.False(AiRules.IsTrusted("openrouter"));
        Assert.True(AiRules.IsTrusted("openai") && AiRules.IsTrusted("anthropic") && AiRules.IsTrusted("codex"));
    }

    [Fact]
    public async Task A_429_of_OpenRouter_becomes_plan_limit_and_is_never_retried()
    {
        var stub = new Stub(HttpStatusCode.TooManyRequests, """{"error":{"message":"Rate limit exceeded: free-models-per-day"}}""");
        var provider = new OpenRouterProvider(_ => Task.FromResult<string?>("sk-or-test-key-not-real-0001"), stub);
        var request = new AiChatRequest("x/y:free", [new AiMessage("user", "hi")], null, 10);
        var e = await Assert.ThrowsAsync<AiProviderException>(async () => { await foreach (var _ in provider.ChatAsync(request, default)) { } });
        Assert.Equal("plan_limit", e.Code);
        Assert.Equal(1, stub.Calls);
    }

    [Fact]
    public async Task The_model_list_of_OpenRouter_marks_free_models_by_id_or_by_price()
    {
        var body = """{"data":[{"id":"a/b:free","name":"B"},{"id":"c/d","name":"D","pricing":{"prompt":"0","completion":"0"}},{"id":"e/f","name":"F","pricing":{"prompt":"0.000001","completion":"0.000002"}}]}""";
        var provider = new OpenRouterProvider(_ => Task.FromResult<string?>("sk-or-test-key-not-real-0001"), new Stub(HttpStatusCode.OK, body));
        var models = await provider.ListModelsAsync(default);
        Assert.Equal([true, true, false], models.Select(m => m.Free));
    }

    [Fact]
    public async Task The_fake_provider_echoes_and_reports_usage()
    {
        var chunks = new List<AiChunk>();
        await foreach (var c in new FakeAiProvider().ChatAsync(new AiChatRequest("echo", [new AiMessage("user", "hello")], null, 10), default)) chunks.Add(c);
        Assert.Equal("echo: hello", string.Concat(chunks.Select(c => c.Text)));
        Assert.NotNull(chunks[^1].Usage);
    }
}

public class ReserveTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static CodexPlanUsage Plan(params (double Used, int Hours)[] w) => new("plus", [.. w.Select(x => new CodexPlanWindow(x.Used, 300, Now.AddHours(x.Hours)))]);

    [Fact] public void Below_the_mark_nothing_is_blocked() => Assert.Null(CodexReserve.StopUntil(Plan((69, 2)), 70, Now));
    [Fact] public void At_the_mark_apps_stop_until_the_reset_of_that_window() => Assert.Equal(Now.AddHours(2), CodexReserve.StopUntil(Plan((70, 2), (10, 100)), 70, Now));
    [Fact] public void The_latest_reset_of_the_windows_over_the_mark_counts() => Assert.Equal(Now.AddHours(100), CodexReserve.StopUntil(Plan((80, 2), (90, 100)), 70, Now));
    [Fact] public void Without_a_reading_nothing_is_invented() => Assert.Null(CodexReserve.StopUntil(null, 0, Now));
    [Fact] public void A_hundred_percent_reserves_nothing() => Assert.Null(CodexReserve.StopUntil(Plan((100, 2)), 100, Now));
    [Fact] public void Zero_blocks_always() => Assert.NotNull(CodexReserve.StopUntil(Plan((0, 2)), 0, Now));
}
