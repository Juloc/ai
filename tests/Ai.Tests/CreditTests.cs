using System.Net;
using System.Text;
using Ai.Integrations;

namespace Ai.Tests;

/// <summary>Which answers of a provider mean that credit is used up (by status, type or code, never by text). Made-up servers, no network.</summary>
public sealed class CreditTests
{
    private sealed class Answer(HttpStatusCode status, string body, string type = "application/json") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) });
    }

    private static async Task<string> Code(IAiProvider provider)
    {
        var e = await Assert.ThrowsAsync<AiProviderException>(async () =>
        {
            await foreach (var _ in provider.ChatAsync(new AiChatRequest("m", [new AiMessage("user", "hi")], null, 10), TestContext.Current.CancellationToken)) { }
        });
        return e.Code;
    }

    [Theory]
    [InlineData(402, """{"error":{"code":402,"message":"x"}}""", "no_credit")]
    [InlineData(402, "not json", "no_credit")]
    [InlineData(429, """{"error":{"type":"insufficient_quota","code":"credit_balance_exhausted","message":"x"}}""", "no_credit")]
    [InlineData(429, """{"error":{"code":"project_spend_limit_exceeded","message":"x"}}""", "no_credit")]
    [InlineData(429, """{"type":"error","error":{"type":"rate_limit_error","message":"x","details":{"error_code":"enforced_spend_limit_reached"}}}""", "no_credit")]
    [InlineData(429, """{"type":"error","error":{"type":"rate_limit_error","message":"Your credit balance is too low"}}""", "plan_limit")]
    [InlineData(401, """{"error":{"type":"insufficient_quota","message":"x"}}""", "not_signed_in")]
    [InlineData(400, """{"type":"error","error":{"type":"invalid_request_error","message":"Your credit balance is too low"}}""", "provider_error")]
    public async Task Only_a_documented_sign_means_used_up_credit(int status, string body, string code)
    {
        Assert.Equal(code, await Code(new OpenAiProvider(_ => Task.FromResult<string?>("test-only"), new Answer((HttpStatusCode)status, body))));
        Assert.Equal(code, await Code(new AnthropicProvider(_ => Task.FromResult<string?>("test-only"), new Answer((HttpStatusCode)status, body))));
    }

    [Fact]
    public async Task An_error_in_the_stream_is_read_the_same_way()
    {
        var anthropic = "event: error\ndata: {\"type\":\"error\",\"error\":{\"type\":\"billing_error\",\"message\":\"x\"}}\n\n";
        Assert.Equal("no_credit", await Code(new AnthropicProvider(_ => Task.FromResult<string?>("test-only"), new Answer(HttpStatusCode.OK, anthropic, "text/event-stream"))));
        var openai = "data: {\"error\":{\"code\":402,\"message\":\"x\"}}\n\n";
        Assert.Equal("no_credit", await Code(new OpenAiProvider(_ => Task.FromResult<string?>("test-only"), new Answer(HttpStatusCode.OK, openai, "text/event-stream"))));
    }
}
