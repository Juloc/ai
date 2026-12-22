using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using Ai.Integrations;

namespace Ai.Tests;

/// <summary>The picture call of the Codex bridge against a fake program (pipes, no container). No network, no database (TEST-01).</summary>
public class CodexPictureTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];

    private sealed class FakeRunner(Script server, Func<CodexCommand, ICodexProcess>? clear = null) : ICodexRunner
    {
        public bool Available => true;
        public string? Version => "0";
        public string WorkDirectory => "/work";
        public Task RefreshAsync(CancellationToken ct) => Task.CompletedTask;
        public ICodexProcess Start(CodexCommand command, CodexSelfTestArgs? selfTest = null) => command switch
        {
            CodexCommand.AppServer => server,
            CodexCommand.ClearPictures when clear is not null => clear(command),
            _ => new OneShot("Logged in"),
        };
    }

    private sealed class OneShot(string output) : ICodexProcess
    {
        public Stream StandardInput { get; } = Stream.Null;
        public Stream StandardOutput { get; } = new MemoryStream(Encoding.UTF8.GetBytes(output));
        public Task<int> WaitForExitAsync(CancellationToken ct) => Task.FromResult(0);
        public void Kill() { }
        public void Dispose() { }
    }

    /// <summary>A fake app-server: records what it is asked and, after turn/start, sends the given events.</summary>
    private sealed class Script : ICodexProcess
    {
        private readonly AnonymousPipeServerStream _toServer = new(PipeDirection.Out), _fromServer = new(PipeDirection.Out);
        private readonly AnonymousPipeClientStream _serverIn;
        private readonly StreamWriter _out;
        public string Approval = "never";
        public JsonNode[] Events = [];
        public JsonNode? ThreadStart, TurnStart;
        public readonly TaskCompletionSource TurnStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Interrupted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Script(params JsonNode[] events)
        {
            Events = events;
            _serverIn = new(PipeDirection.In, _toServer.ClientSafePipeHandle);
            StandardInput = _toServer; StandardOutput = new AnonymousPipeClientStream(PipeDirection.In, _fromServer.ClientSafePipeHandle);
            _out = new StreamWriter(_fromServer, new UTF8Encoding(false)) { AutoFlush = true };
            // Its own thread: a blocking read of a pipe must not take a thread of the pool
            new Thread(Serve) { IsBackground = true }.Start();
        }

        public Stream StandardInput { get; }
        public Stream StandardOutput { get; }
        public Task<int> WaitForExitAsync(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => 0, TaskScheduler.Default);
        public void Kill() { try { _out.Dispose(); _toServer.Dispose(); } catch (IOException) { } }
        public void Dispose() { }

        private void Serve()
        {
            try
            {
                using var reader = new StreamReader(_serverIn, Encoding.UTF8);
                while (reader.ReadLine() is { } line)
                {
                    var msg = JsonNode.Parse(line)!;
                    var method = (string?)msg["method"]; var id = msg["id"]?.DeepClone();
                    if (id is null) continue;
                    switch (method)
                    {
                        case "initialize" or "turn/interrupt":
                            Send(new JsonObject { ["id"] = id, ["result"] = new JsonObject() });
                            if (method == "turn/interrupt") Interrupted.TrySetResult();
                            break;
                        case "model/list":
                            var model = new JsonObject { ["model"] = "m", ["supportedReasoningEfforts"] = new JsonArray("low", "high") };
                            Send(new JsonObject { ["id"] = id, ["result"] = new JsonObject { ["data"] = new JsonArray(model) } });
                            break;
                        case "thread/start":
                            ThreadStart = msg["params"]!.DeepClone();
                            Send(new JsonObject { ["id"] = id, ["result"] = new JsonObject { ["thread"] = new JsonObject { ["id"] = "t1" }, ["approvalPolicy"] = Approval, ["sandbox"] = "read-only" } });
                            break;
                        case "turn/start":
                            TurnStart = msg["params"]!.DeepClone();
                            Send(new JsonObject { ["id"] = id, ["result"] = new JsonObject { ["turn"] = new JsonObject { ["id"] = "u1" } } });
                            foreach (var e in Events) Send(e.DeepClone());
                            TurnStarted.TrySetResult();
                            break;
                    }
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }

        private void Send(JsonNode message)
        {
            try { _out.WriteLine(message.ToJsonString()); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }
    }

    private static JsonObject Event(string method, JsonObject parameters)
    {
        parameters["threadId"] = "t1";
        return new JsonObject { ["method"] = method, ["params"] = parameters };
    }

    private static JsonObject Item(string method, JsonObject item) => Event(method, new JsonObject { ["item"] = item });

    private static JsonObject Picture(string? result = null, string status = "completed", JsonNode? failure = null, JsonNode? inputImages = null) =>
        Item("item/completed", new JsonObject
        {
            ["type"] = "imageGeneration", ["id"] = "p1", ["status"] = status, ["result"] = result ?? Convert.ToBase64String(Png),
            ["failure"] = failure, ["inputImages"] = inputImages, ["savedPath"] = "/home/codex/generated_images/t1/p1.png",
        });

    private static JsonObject Done() => Event("turn/completed", new JsonObject { ["turn"] = new JsonObject { ["status"] = "completed" } });

    private static CodexBridge Bridge(Script server) => new(new FakeRunner(server), TimeProvider.System);

    private static AiPictureRequest Request(params AiImage[] references) => new("m", "a red fox", references);

    private static async Task<AiProviderException> Refused(Script server, AiPictureRequest? request = null)
    {
        using var bridge = Bridge(server);
        return await Assert.ThrowsAsync<AiProviderException>(() => bridge.DrawAsync(request ?? Request(), default).WaitAsync(TimeSpan.FromSeconds(60)));
    }

    private static string Off(JsonNode start) => string.Join(",", start["config"]!["features"]!.AsObject().Where(f => f.Value is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.False).Select(f => f.Key));

    [Fact]
    public async Task A_picture_call_switches_on_only_the_picture_tool_and_stays_read_only_without_approvals()
    {
        var usage = Event("thread/tokenUsage/updated", new JsonObject { ["tokenUsage"] = new JsonObject { ["last"] = new JsonObject { ["inputTokens"] = 7, ["outputTokens"] = 3 } } });
        var server = new Script(Item("item/started", new JsonObject { ["type"] = "imageGeneration", ["id"] = "p1", ["status"] = "inProgress" }), Picture(), usage, Done());
        using var bridge = Bridge(server);
        var picture = await bridge.DrawAsync(Request(), default);

        Assert.Equal("image/png", picture.MediaType);
        Assert.Equal(Png, picture.Data);
        Assert.Equal(new AiUsage(7, 3), picture.Usage);

        var start = server.ThreadStart!;
        var features = start["config"]!["features"]!.AsObject();
        Assert.True((bool)features["image_generation"]!);
        Assert.Equal("""{"direct_only_tool_namespaces":["image_gen"]}""", features["code_mode"]!.ToJsonString());
        Assert.All(features.Where(f => f.Key is not ("image_generation" or "code_mode")), f => Assert.False((bool)f.Value!));
        Assert.False((bool)features["code_mode_host"]!);
        Assert.False((bool)features["shell_tool"]!);
        Assert.Equal("read-only", (string?)start["sandbox"]);
        Assert.Equal("never", (string?)start["approvalPolicy"]);
        Assert.Equal("disabled", (string?)start["config"]!["web_search"]);
        Assert.Contains("exactly one picture", (string?)start["baseInstructions"]);
        Assert.Equal("low", (string?)server.TurnStart!["effort"]);
    }

    [Fact]
    public async Task A_text_call_starts_with_every_feature_off()
    {
        var server = new Script(Event("item/agentMessage/delta", new JsonObject { ["delta"] = "hi" }), Done());
        using var bridge = Bridge(server);
        await foreach (var _ in bridge.ChatAsync(new AiChatRequest("m", [new AiMessage("user", "hi")], null, 10), default)) { }

        var features = server.ThreadStart!["config"]!["features"]!.AsObject();
        Assert.All(features, f => Assert.False((bool)f.Value!));
        Assert.Contains("image_generation", Off(server.ThreadStart));
        Assert.False(features.ContainsKey("code_mode"));
        Assert.Null(server.TurnStart!["effort"]);
        Assert.Single(server.TurnStart["input"]!.AsArray());
    }

    [Fact]
    public async Task A_picture_item_in_a_text_call_ends_the_turn()
    {
        var server = new Script(Picture(), Done());
        using var bridge = Bridge(server);
        var e = await Assert.ThrowsAsync<AiProviderException>(async () => { await foreach (var _ in bridge.ChatAsync(new AiChatRequest("m", [new AiMessage("user", "hi")], null, 10), default)) { } });
        Assert.Equal("provider_error", e.Code);
        await server.Interrupted.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task References_are_sent_as_data_addresses_in_order()
    {
        var server = new Script(Picture(), Done());
        using var bridge = Bridge(server);
        await bridge.DrawAsync(Request(new AiImage("image/png", "AAAA"), new AiImage("image/jpeg", "BBBB"), new AiImage("image/webp", "CCCC")), default);

        var input = server.TurnStart!["input"]!.AsArray();
        Assert.Equal("a red fox", (string?)input[0]!["text"]);
        Assert.Equal(["data:image/png;base64,AAAA", "data:image/jpeg;base64,BBBB", "data:image/webp;base64,CCCC"], input.Skip(1).Select(i => (string)i!["url"]!));
        Assert.All(input.Skip(1), i => Assert.Equal("image", (string?)i!["type"]));
    }

    [Theory]
    [InlineData("empty", "bad_request")]
    [InlineData("five", "bad_request")]
    [InlineData("gif", "unsupported_input")]
    [InlineData("large", "bad_request")]
    [InlineData("broken", "bad_request")]
    public async Task A_request_that_cannot_be_drawn_is_refused_before_the_program_is_asked(string what, string code)
    {
        var small = new AiImage("image/png", "AAAA");
        var half = new AiImage("image/png", Convert.ToBase64String(new byte[(4 << 20) + 1]));
        var request = what switch
        {
            "empty" => new AiPictureRequest("m", "  ", []),
            "five" => Request(small, small, small, small, small),
            "gif" => Request(new AiImage("image/gif", "AAAA")),
            "large" => Request(half, half),
            _ => Request(new AiImage("image/png", "not base64!")),
        };
        var server = new Script(Picture(), Done());
        Assert.Equal(code, (await Refused(server, request)).Code);
        Assert.Null(server.ThreadStart);
    }

    [Theory]
    [InlineData("second", "provider_error")]
    [InlineData("status", "provider_error")]
    [InlineData("empty", "provider_error")]
    [InlineData("broken", "provider_error")]
    [InlineData("file", "provider_error")]
    [InlineData("large", "provider_error")]
    [InlineData("notAPicture", "provider_error")]
    [InlineData("none", "provider_error")]
    [InlineData("tool", "provider_error")]
    [InlineData("limitFailure", "plan_limit")]
    [InlineData("limitError", "plan_limit")]
    public async Task A_result_that_is_not_exactly_one_clean_picture_is_refused(string what, string code)
    {
        JsonNode[] events = what switch
        {
            "second" => [Picture(), Item("item/started", new JsonObject { ["type"] = "imageGeneration", ["id"] = "p2" }), Done()],
            "status" => [Picture(status: "failed"), Done()],
            "empty" => [Picture(result: ""), Done()],
            "broken" => [Picture(result: "%%%%"), Done()],
            "file" => [Picture(inputImages: new JsonArray("/home/codex/auth.json")), Done()],
            "large" => [Picture(result: Convert.ToBase64String([.. Png, .. new byte[20 << 20]])), Done()],
            "notAPicture" => [Picture(result: Convert.ToBase64String("GIF89a..........."u8)), Done()],
            "none" => [Done()],
            "tool" => [Item("item/started", new JsonObject { ["type"] = "commandExecution", ["id"] = "c1" }), Done()],
            "limitFailure" => [Picture(status: "failed", failure: new JsonObject { ["type"] = "usageLimitExceeded" }), Done()],
            _ => [Event("error", new JsonObject { ["error"] = new JsonObject { ["message"] = "You've hit your usage limit." } })],
        };
        var e = await Refused(new Script(events));
        Assert.Equal(code, e.Code);
        Assert.DoesNotContain("/home/", e.Message);
    }

    [Fact]
    public async Task An_empty_list_of_used_files_is_fine()
    {
        using var bridge = Bridge(new Script(Picture(inputImages: new JsonArray()), Done()));
        Assert.Equal(Png, (await bridge.DrawAsync(Request(), default)).Data);
    }

    [Theory]
    [InlineData("image/png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })]
    [InlineData("image/jpeg", new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 })]
    [InlineData("image/webp", new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P' })]
    public async Task The_media_type_comes_from_the_first_bytes(string type, byte[] bytes)
    {
        using var bridge = Bridge(new Script(Picture(result: Convert.ToBase64String(bytes)), Done()));
        Assert.Equal(type, (await bridge.DrawAsync(Request(), default)).MediaType);
    }

    [Fact]
    public async Task A_picture_of_more_than_4_MB_of_Base64_arrives()
    {
        byte[] big = [.. Png, .. new byte[6 << 20]];
        using var bridge = Bridge(new Script(Picture(result: Convert.ToBase64String(big)), Done()));
        Assert.Equal(big, (await bridge.DrawAsync(Request(), default).WaitAsync(TimeSpan.FromSeconds(60))).Data);
    }

    [Fact]
    public async Task A_cancel_interrupts_the_turn()
    {
        var server = new Script();          // the turn never ends
        using var bridge = Bridge(server);
        using var cancel = new CancellationTokenSource();
        var drawing = bridge.DrawAsync(Request(), cancel.Token);
        await server.TurnStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => drawing);
        await server.Interrupted.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_copies_are_cleared_after_a_picture_call_and_a_failure_of_that_is_ignored(bool succeeds)
    {
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new Script(succeeds ? [Picture(), Done()] : [Done()]);
        using var bridge = new CodexBridge(new FakeRunner(server, _ => { asked.TrySetResult(); throw new AiProviderException("provider_unavailable", "old gate"); }), TimeProvider.System);
        if (succeeds) Assert.Equal(Png, (await bridge.DrawAsync(Request(), default)).Data);
        else await Assert.ThrowsAsync<AiProviderException>(() => bridge.DrawAsync(Request(), default));
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await bridge.ClearPicturesAsync();          // does not throw either
    }

    [Fact]
    public void The_gate_is_asked_to_clear_by_its_fixed_name() => Assert.Equal("clear-pictures", CodexSocketRunner.CommandName(CodexCommand.ClearPictures));

    [Fact]
    public async Task No_turn_without_the_confirmed_lock_down()
    {
        var server = new Script(Picture(), Done()) { Approval = "on-request" };
        Assert.Equal("provider_error", (await Refused(server)).Code);
        Assert.Null(server.TurnStart);
    }
}
