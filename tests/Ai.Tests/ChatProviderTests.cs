using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ai.Integrations;

namespace Ai.Tests;

/// <summary>Tool calling of the providers (step 2 of the chat): the mapping of tool names and the shape of what goes to OpenAI and Anthropic and comes back. Pure logic, no network, no database (TEST-01).</summary>
public partial class ChatProviderTests
{
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex Accepted();

    private sealed class Capture(string sse) : HttpMessageHandler
    {
        public string? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") };
        }
    }

    private static readonly string[] Names =
        ["julos.hosts_list", "julos.host_status", "todo_add_item", "a.b", "a__b", "x y", "caddy_read.routes", "ünï.code", "", new string('x', 100), new string('x', 100) + ".y", "with-dash.and_under"];

    [Fact]
    public void Tool_names_become_names_the_providers_accept_and_map_back_one_to_one()
    {
        var map = AiToolNames.Map(Names);
        var safe = Names.Select(map.Safe).ToList();
        Assert.All(safe, s => Assert.Matches(Accepted(), s));
        Assert.Equal(safe.Count, safe.Distinct().Count());          // a.b and a__b did not run together
        foreach (var name in Names) Assert.Equal(name, map.Original(map.Safe(name)));
        Assert.Null(map.Original("not_in_the_set"));
        Assert.Equal("julos__hosts_list", map.Safe("julos.hosts_list"));
        Assert.Equal("todo_add_item", map.Safe("todo_add_item"));          // a name that is already safe stays as it is
    }

    [Fact]
    public void The_mapping_is_the_same_on_every_run_and_in_any_order()
    {
        var a = AiToolNames.Map(Names); var b = AiToolNames.Map(Names.Reverse());
        foreach (var name in Names) Assert.Equal(a.Safe(name), b.Safe(name));
    }

    private static readonly AiToolDef Tool = new("julos__hosts_list", "List the hosts.", """{"type":"object","properties":{"limit":{"type":"integer"}}}""");

    [Fact]
    public async Task OpenAI_sends_tools_and_results_and_assembles_a_call_told_in_pieces()
    {
        var sse = """
            data: {"choices":[{"delta":{"content":"Let me look."}}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":"julos__hosts_list","arguments":""}}]}}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"limit\""}}]}}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":": 3}"}}]}}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":1,"id":"call_2","type":"function","function":{"name":"julos__hosts_list"}}]}}]}

            data: {"usage":{"prompt_tokens":11,"completion_tokens":7}}

            data: [DONE]


            """;
        var handler = new Capture(sse);
        var provider = new OpenAiProvider(_ => Task.FromResult<string?>("sk-test-key-not-real-0001"), handler);
        var request = new AiChatRequest("gpt-4.1", [
            new AiMessage("system", "s"), new AiMessage("user", "hosts?"),
            new AiMessage("assistant", "", ToolCalls: [new AiToolCall("call_0", "julos__hosts_list", """{"limit":1}""")]),
            new AiMessage("tool", "[]", ToolCallId: "call_0")], null, 100, [Tool]);
        var chunks = new List<AiChunk>();
        await foreach (var c in provider.ChatAsync(request, default)) chunks.Add(c);

        Assert.Equal("Let me look.", string.Concat(chunks.Select(c => c.Text)));
        var calls = chunks.Where(c => c.ToolCall is not null).Select(c => c.ToolCall!).ToList();
        Assert.Equal(2, calls.Count);
        Assert.Equal(("call_1", "julos__hosts_list", """{"limit": 3}"""), (calls[0].Id, calls[0].Name, calls[0].ArgumentsJson));
        Assert.Equal("{}", calls[1].ArgumentsJson);          // a call without arguments is an empty object
        Assert.Equal(new AiUsage(11, 7), chunks[^1].Usage);

        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        Assert.Equal("julos__hosts_list", root.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString());
        var messages = root.GetProperty("messages");
        Assert.Equal("call_0", messages[2].GetProperty("tool_calls")[0].GetProperty("id").GetString());
        Assert.Equal("""{"limit":1}""", messages[2].GetProperty("tool_calls")[0].GetProperty("function").GetProperty("arguments").GetString());
        Assert.Equal(("tool", "call_0", "[]"), (messages[3].GetProperty("role").GetString(), messages[3].GetProperty("tool_call_id").GetString(), messages[3].GetProperty("content").GetString()));
    }

    [Fact]
    public async Task A_request_without_tools_has_no_tools_in_it()
    {
        var handler = new Capture("data: [DONE]\n\n");
        var provider = new OpenAiProvider(_ => Task.FromResult<string?>("sk-test-key-not-real-0001"), handler);
        await foreach (var _ in provider.ChatAsync(new AiChatRequest("gpt-4.1", [new AiMessage("user", "hi")], null, 10), default)) { }
        Assert.DoesNotContain("tools", handler.Body!);
    }

    [Fact]
    public async Task Anthropic_groups_the_results_of_one_round_and_assembles_a_call_told_in_pieces()
    {
        var sse = """
            event: message_start
            data: {"type":"message_start","message":{"usage":{"input_tokens":9,"output_tokens":1}}}

            event: content_block_start
            data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"One moment."}}

            event: content_block_stop
            data: {"type":"content_block_stop","index":0}

            event: content_block_start
            data: {"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"toolu_1","name":"julos__hosts_list","input":{}}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{\"limit\":"}}

            event: content_block_delta
            data: {"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":" 2}"}}

            event: content_block_stop
            data: {"type":"content_block_stop","index":1}

            event: message_delta
            data: {"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":14}}


            """;
        var handler = new Capture(sse);
        var provider = new AnthropicProvider(_ => Task.FromResult<string?>("sk-ant-test-key-not-real-0001"), handler);
        var request = new AiChatRequest("claude-x", [
            new AiMessage("system", "s"), new AiMessage("user", "hosts?"),
            new AiMessage("assistant", "Looking.", ToolCalls: [new AiToolCall("toolu_a", "julos__hosts_list", """{"limit":1}"""), new AiToolCall("toolu_b", "julos__hosts_list", "not json")]),
            new AiMessage("tool", "first", ToolCallId: "toolu_a"), new AiMessage("tool", "second", ToolCallId: "toolu_b")], null, 100, [Tool]);
        var chunks = new List<AiChunk>();
        await foreach (var c in provider.ChatAsync(request, default)) chunks.Add(c);

        Assert.Equal("One moment.", string.Concat(chunks.Select(c => c.Text)));
        var call = Assert.Single(chunks, c => c.ToolCall is not null).ToolCall!;
        Assert.Equal(("toolu_1", "julos__hosts_list", """{"limit": 2}"""), (call.Id, call.Name, call.ArgumentsJson));
        Assert.Equal(new AiUsage(9, 14), chunks[^1].Usage);

        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        Assert.Equal("julos__hosts_list", root.GetProperty("tools")[0].GetProperty("name").GetString());
        Assert.Equal("object", root.GetProperty("tools")[0].GetProperty("input_schema").GetProperty("type").GetString());
        var messages = root.GetProperty("messages");
        Assert.Equal(3, messages.GetArrayLength());          // user, assistant with its calls, ONE user message with both results
        var uses = messages[1].GetProperty("content");
        Assert.Equal(("text", "tool_use", "tool_use"), (uses[0].GetProperty("type").GetString(), uses[1].GetProperty("type").GetString(), uses[2].GetProperty("type").GetString()));
        Assert.Equal(1, uses[1].GetProperty("input").GetProperty("limit").GetInt32());
        Assert.Equal(JsonValueKind.Object, uses[2].GetProperty("input").ValueKind);          // arguments that are no JSON go as an empty object
        var results = messages[2].GetProperty("content");
        Assert.Equal(("user", 2, "toolu_a", "toolu_b"), (messages[2].GetProperty("role").GetString(), results.GetArrayLength(), results[0].GetProperty("tool_use_id").GetString(), results[1].GetProperty("tool_use_id").GetString()));
    }

    [Fact]
    public void The_Codex_bridge_cannot_use_tools_and_the_others_can()
    {
        Assert.False(new CodexBridge(new CodexSocketRunner("/nonexistent/codex.sock"), TimeProvider.System).SupportsTools);
        Assert.True(new OpenAiProvider(_ => Task.FromResult<string?>(null)).SupportsTools);
        Assert.True(new OpenRouterProvider(_ => Task.FromResult<string?>(null)).SupportsTools);
        Assert.True(new AnthropicProvider(_ => Task.FromResult<string?>(null)).SupportsTools);
    }
}
