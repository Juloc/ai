using System.IO.Pipes;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Ai.Integrations;

namespace Ai.Tests;

/// <summary>The Codex bridge against a fake program (pipes, no container), the HTTP providers against a fake handler, the model list deadline. No network, no database (TEST-01).</summary>
public class CodexBridgeTests
{
    private sealed class FakeRunner(Func<CodexCommand, ICodexProcess> start) : ICodexRunner
    {
        public bool Available => true;
        public string? Version => "0";
        public string WorkDirectory => "/work";
        public Task RefreshAsync(CancellationToken ct) => Task.CompletedTask;
        public ICodexProcess Start(CodexCommand command, CodexSelfTestArgs? selfTest = null) => start(command);
    }

    /// <summary>A one-shot command: fixed output, fixed exit code.</summary>
    private sealed class OneShot(string output, int code) : ICodexProcess
    {
        public Stream StandardInput { get; } = Stream.Null;
        public Stream StandardOutput { get; } = new MemoryStream(Encoding.UTF8.GetBytes(output));
        public Task<int> WaitForExitAsync(CancellationToken ct) => Task.FromResult(code);
        public void Kill() { }
        public void Dispose() { }
    }

    /// <summary>A fake app-server: answers initialize and thread/start, and never answers turn/start (the turn "hangs").</summary>
    private sealed class HangingServer : ICodexProcess
    {
        private readonly AnonymousPipeServerStream _toServer = new(PipeDirection.Out), _fromServer = new(PipeDirection.Out);
        private readonly AnonymousPipeClientStream _serverIn;
        private readonly StreamWriter _out;
        public volatile bool Killed;
        public int TurnStarts;

        public HangingServer()
        {
            _serverIn = new(PipeDirection.In, _toServer.ClientSafePipeHandle);
            StandardInput = _toServer; StandardOutput = new AnonymousPipeClientStream(PipeDirection.In, _fromServer.ClientSafePipeHandle);
            _out = new StreamWriter(_fromServer, new UTF8Encoding(false)) { AutoFlush = true };
            _ = Task.Run(Serve);
        }

        public Stream StandardInput { get; }
        public Stream StandardOutput { get; }
        public Task<int> WaitForExitAsync(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => 0, TaskScheduler.Default);
        public void Kill() { Killed = true; try { _out.Dispose(); } catch (IOException) { } }
        public void Dispose() { }

        private async Task Serve()
        {
            try
            {
                using var reader = new StreamReader(_serverIn, Encoding.UTF8);
                while (await reader.ReadLineAsync() is { } line)
                {
                    var msg = JsonNode.Parse(line)!;
                    var method = (string?)msg["method"]; var id = msg["id"]?.DeepClone();
                    if (id is null) continue;
                    if (method == "initialize") Reply(id, new JsonObject());
                    else if (method == "thread/start") Reply(id, new JsonObject { ["thread"] = new JsonObject { ["id"] = "t1" }, ["approvalPolicy"] = "never", ["sandbox"] = "read-only" });
                    else if (method == "turn/start") Interlocked.Increment(ref TurnStarts);          // no answer
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }

        private void Reply(JsonNode id, JsonObject result)
        {
            try { _out.WriteLine(new JsonObject { ["id"] = id, ["result"] = result }.ToJsonString()); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }
    }

    private static CodexBridge Bridge(Func<CodexCommand, ICodexProcess> start, CodexBridgeOptions? options = null) => new(new FakeRunner(start), TimeProvider.System, options);

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    public async Task Logout_reports_success_only_with_exit_code_0(int code, bool expected)
    {
        using var bridge = Bridge(_ => new OneShot("", code));
        Assert.Equal(expected, await bridge.LogoutAsync(default));
    }

    [Fact]
    public async Task Logout_reports_failure_when_the_program_cannot_start()
    {
        using var bridge = Bridge(_ => throw new AiProviderException("provider_unavailable", "x"));
        Assert.False(await bridge.LogoutAsync(default));
    }

    [Fact]
    public async Task A_status_command_that_cannot_run_is_an_error_and_is_not_cached_a_real_answer_is()
    {
        var runs = 0; var broken = true;
        using var bridge = Bridge(_ =>
        {
            runs++;
            if (broken) throw new AiProviderException("provider_unavailable", "x");
            return new OneShot("Logged in using ChatGPT", 0);
        });
        var first = await bridge.GetStateAsync(default);
        Assert.Equal("error", first.Status);
        broken = false;
        Assert.Equal("ready", (await bridge.GetStateAsync(default)).Status);          // the failure was not kept for 5 seconds
        Assert.Equal("ready", (await bridge.GetStateAsync(default)).Status);
        Assert.Equal(2, runs);                                                        // the real answer is kept
    }

    [Fact]
    public async Task The_bridge_refuses_pictures_like_pdfs_with_unsupported_input()
    {
        using var bridge = Bridge(_ => new OneShot("Logged in", 0));
        var request = new AiChatRequest("x", [new AiMessage("user", "hi", [new AiImage("image/png", "AAAA")])], null, 10);
        var e = await Assert.ThrowsAsync<AiProviderException>(async () => { await foreach (var _ in bridge.ChatAsync(request, default)) { } });
        Assert.Equal("unsupported_input", e.Code);
    }

    [Fact]
    public async Task A_turn_start_that_times_out_ends_the_connection_so_no_turn_runs_on()
    {
        var server = new HangingServer();
        using var bridge = Bridge(c => c == CodexCommand.AppServer ? server : new OneShot("Logged in", 0), new CodexBridgeOptions { ControlTimeout = TimeSpan.FromSeconds(3) });
        var request = new AiChatRequest("m", [new AiMessage("user", "hi")], null, 10);
        var e = await Assert.ThrowsAsync<AiProviderException>(async () => { await foreach (var _ in bridge.ChatAsync(request, default)) { } });
        Assert.Equal("timeout", e.Code);
        Assert.Equal(1, server.TurnStarts);
        Assert.True(server.Killed);
        Assert.False(bridge.Running);
    }

    // ---------------------------------------------------------------- model listing deadline

    private sealed class HangingProvider : IAiProvider
    {
        public string Id => "hang";
        public Task<AiProviderState> GetStateAsync(CancellationToken ct) => Task.FromResult(new AiProviderState("ready"));
        public async Task<IReadOnlyList<AiModel>> ListModelsAsync(CancellationToken ct) { await Task.Delay(Timeout.Infinite, ct); return []; }
        public IAsyncEnumerable<AiChunk> ChatAsync(AiChatRequest request, CancellationToken ct) => throw new NotSupportedException();
    }

    [Fact]
    public async Task A_hanging_model_list_ends_with_timeout_but_the_callers_cancel_stays_a_cancel()
    {
        var registry = new ProviderRegistry([], null!, null!, null!, null!, TimeProvider.System) { ListTimeout = TimeSpan.FromMilliseconds(150) };
        var e = await Assert.ThrowsAsync<AiProviderException>(() => registry.ModelsAsync(new HangingProvider(), default));
        Assert.Equal("timeout", e.Code);
        using var cts = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => registry.ModelsAsync(new HangingProvider(), cts.Token));
    }

    // ---------------------------------------------------------------- unreadable provider answers

    private sealed class Stub(HttpStatusCode status, string body, string type = "application/json") : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, type) });
    }

    private static Task<string?> Key(CancellationToken _) => Task.FromResult<string?>("sk-test-not-real-0123456789");
    private static readonly AiChatRequest Hi = new("m", [new AiMessage("user", "hi")], null, 10);

    private static async Task<AiProviderException> Fails(IAiProvider p)
    {
        try { await foreach (var _ in p.ChatAsync(Hi, default)) { } }
        catch (AiProviderException e) { return e; }
        throw new Xunit.Sdk.XunitException("no exception");
    }

    [Fact]
    public async Task A_stream_line_that_is_not_json_is_provider_error()
    {
        var sse = "data: this is not json\n\n";
        Assert.Equal("provider_error", (await Fails(new OpenAiProvider(Key, new Stub(HttpStatusCode.OK, sse, "text/event-stream")))).Code);
        Assert.Equal("provider_error", (await Fails(new OpenRouterProvider(Key, new Stub(HttpStatusCode.OK, sse, "text/event-stream")))).Code);
        Assert.Equal("provider_error", (await Fails(new AnthropicProvider(Key, new Stub(HttpStatusCode.OK, "event: message_start\ndata: {nope\n\n", "text/event-stream")))).Code);
    }

    [Fact]
    public async Task A_stream_line_of_the_wrong_shape_is_provider_error()
    {
        var sse = "data: {\"error\":{\"message\":5}}\n\n";          // GetString on a number
        Assert.Equal("provider_error", (await Fails(new OpenAiProvider(Key, new Stub(HttpStatusCode.OK, sse, "text/event-stream")))).Code);
    }

    [Fact]
    public async Task A_model_list_with_a_non_string_id_or_broken_json_is_provider_error()
    {
        var bad = """{"data":[{"id":5}]}""";
        foreach (var p in new IAiProvider[] { new OpenAiProvider(Key, new Stub(HttpStatusCode.OK, bad)), new OpenRouterProvider(Key, new Stub(HttpStatusCode.OK, bad)), new AnthropicProvider(Key, new Stub(HttpStatusCode.OK, bad)) })
            Assert.Equal("provider_error", (await Assert.ThrowsAsync<AiProviderException>(() => p.ListModelsAsync(default))).Code);
        var broken = new OpenAiProvider(Key, new Stub(HttpStatusCode.OK, "<html>"));
        Assert.Equal("provider_error", (await Assert.ThrowsAsync<AiProviderException>(() => broken.ListModelsAsync(default))).Code);
    }

    [Fact]
    public async Task An_error_body_of_the_wrong_shape_still_gives_a_provider_error_with_the_status()
    {
        var e = await Fails(new OpenAiProvider(Key, new Stub(HttpStatusCode.BadRequest, """{"error":5}""")));
        Assert.Equal("provider_error", e.Code);
        Assert.Contains("400", e.Message);
    }

    [Theory]
    [InlineData("sk-test-0123456789abcdef", true)]
    [InlineData("sk-test-0123456789abcdé", false)]
    [InlineData("sk-test-0123456789abc d", false)]
    [InlineData("sk-test-0123456789 abcd", false)]
    [InlineData("sk-test-0123456789\u007fabcd", false)]
    public void A_key_is_printable_ascii_only(string key, bool ok) => Assert.Equal(ok, ProviderRules.KeyOk(key));
}
