using System.Text.Json;
using Ai.Integrations;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>
/// Every tool of every app (docs/MCP.md, docs/CHAT.md): the door of the agents lists all tools (<c>"all":true</c> on every page of every app), the chat lists the main tools and finds the others with <c>find_tools</c>, the danger of a tool is read
/// from the full list. The fake app answers like the base's door: only its main tools unless the params say <c>all</c>, and a cursor that does not carry <c>all</c>.
/// </summary>
public sealed class AllToolsTests
{
    private const string Origin = "https://notes.example";

    private static string Tool(string name, string description, string annotations = "") =>
        "{\"name\":\"" + name + "\",\"description\":\"" + description + "\",\"inputSchema\":{\"type\":\"object\",\"properties\":{}}" + (annotations.Length > 0 ? ",\"annotations\":" + annotations : "") + "}";

    /// <summary>The app: 3 main tools; 4 others that only <c>all</c> shows, on two pages (the first page holds the 3 main tools and one other).</summary>
    internal static string FakeApp(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var p = doc.RootElement.GetProperty("params");
        var all = p.TryGetProperty("all", out var a) && a.ValueKind == JsonValueKind.True;
        var cursor = p.TryGetProperty("cursor", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
        var ro = "{\"readOnlyHint\":true}";
        var main = new[] { Tool("main_one", "First main tool.", ro), Tool("main_two", "Second main tool.", ro), Tool("main_three", "Look at the shelf.", ro) };
        var page1 = main.Append(Tool("extra_archive_search", "Search the archive of old notes.", ro));
        var page2 = new[] { Tool("extra_note_add", "Add a note to the shelf."), Tool("extra_note_wipe", "Wipe every note for good.", "{\"destructiveHint\":true}"), Tool("extra_report", "Make a yearly report.", ro) };
        if (!all) return "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[" + string.Join(",", main) + "]}}";
        return cursor is null
            ? "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[" + string.Join(",", page1) + "],\"nextCursor\":\"p2\"}}"
            : "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[" + string.Join(",", page2) + "]}}";
    }

    private sealed class NoProgress : IMcpProgress
    {
        public ValueTask ReportAsync(string message, CancellationToken ct) => ValueTask.CompletedTask;
        public ValueTask WaitingAsync(Guid request, CancellationToken ct) => ValueTask.CompletedTask;
    }

    private static async Task<(Env Env, McpTests.FakeJulos Julos, Guid Admin)> ChatSetup(string? callResult = null)
    {
        var env = await Start();
        var julos = new McpTests.FakeJulos { ListFor = FakeApp }.WithNotes();
        if (callResult is not null) julos.CallResult = callResult;
        env.Svc<ToolHttp>().Create = () => new HttpClient(julos, disposeHandler: false);
        await env.Ok(env.Svc<EnableMcp>(), default);
        var admin = await env.Kit.Data.ScalarAsync<Guid>("select id from users limit 1", TestContext.Current.CancellationToken);
        await env.Exec("update users set hub_sub = $1 where id = $2", "6f1c1c8e-7a53-4e4f-9d46-2f3a4b5c6d7e", admin);
        await McpTests.SaveConnection(env, "https://julos.example", "JulOS", McpTests.JulosKey, [McpRules.JulosScope], admin);
        await McpTests.SetHub(env, "https://julos.example");
        return (env, julos, admin);
    }

    /// <summary>The bodies of the tools/list requests the fake app got (the params are in them).</summary>
    private static List<JsonElement> ListBodies(McpTests.FakeJulos julos) =>
        [.. julos.Calls.Where(c => c.Path == "/api/mcp/v1" && c.Body.Contains("\"tools/list\"")).Select(c => JsonDocument.Parse(c.Body).RootElement.Clone())];

    /// <summary>The tool messages of a request (the list of messages is the turn's own and grows, so what the first rounds saw is the start of it).</summary>
    private static string ToolTexts(AiChatRequest request) => string.Join("\n", request.Messages.Where(m => m.Role == "tool").Select(m => m.Text));

    private static string[] Names(IEnumerable<AiToolDef> tools) => [.. tools.Select(t => t.Name)];

    private static async Task<List<ChatEvent>> Turn(Env env, Guid admin, Guid chat, string text)
    {
        var engine = env.Svc<ChatEngine>();
        var prepared = await engine.PrepareAsync(new ChatTurnInput(admin, "admin1", chat, text, "fake/echo", null), TestContext.Current.CancellationToken);
        Assert.True(prepared.Ok, prepared.Error?.Code);
        var events = new List<ChatEvent>();
        await foreach (var e in engine.Run(prepared.Value, TestContext.Current.CancellationToken)) events.Add(e);
        return events;
    }

    [Fact]
    public async Task The_door_lists_all_seven_tools_of_the_app_and_the_chat_lists_the_three_main_ones()
    {
        var (env, julos, _, key) = await McpTests.SetupAsync(); await using var _e = env;
        julos.WithNotes(); julos.ListFor = FakeApp;
        var list = await McpTests.J(await McpTests.Rpc(env, key, McpTests.List));
        var names = list.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).Where(n => n != McpRules.ApprovalWaitTool).ToArray();
        Assert.Equal(7, names.Length);
        Assert.Contains("notes_extra_note_wipe", names);

        var admin = await env.Kit.Data.ScalarAsync<Guid>("select id from users limit 1", TestContext.Current.CancellationToken);
        var set = await env.Svc<ChatToolbox>().OpenAsync(admin, "admin1", TestContext.Current.CancellationToken);
        Assert.Equal(["notes_main_one", "notes_main_three", "notes_main_two"], set.Tools.Select(t => t.Name).Order().ToArray());
    }

    [Fact]
    public async Task Every_page_request_of_an_app_with_two_pages_carries_all_true_and_the_statement_names_the_same_params()
    {
        var (env, julos, admin) = await ChatSetup(); await using var _e = env;
        var toolbox = env.Svc<ChatToolbox>();
        await toolbox.OpenAsync(admin, "admin1", TestContext.Current.CancellationToken);
        var main = ListBodies(julos);
        Assert.Single(main);
        Assert.False(main[0].GetProperty("params").TryGetProperty("all", out _));          // the chat's own list is the main tools: nothing says all

        julos.Calls.Clear();
        var set = await toolbox.OpenAsync(admin, "admin1", TestContext.Current.CancellationToken);
        julos.Calls.Clear();
        await toolbox.FindAsync(set, """{"query":"wipe"}""", TestContext.Current.CancellationToken);
        var pages = ListBodies(julos);
        Assert.Equal(2, pages.Count);
        foreach (var page in pages) Assert.True(page.GetProperty("params").GetProperty("all").GetBoolean());          // the cursor does not carry all, so every page says it again
        Assert.Equal("p2", pages[1].GetProperty("params").GetProperty("cursor").GetString());
        // the statement JulOS signs names the params unchanged: for the second page the same all and the same cursor
        var statements = julos.Calls.Where(c => c.Path == "/api/tools/v1/statement" && c.Body.Contains("tools/list")).Select(c => c.Body).ToList();
        Assert.Equal(2, statements.Count);
        Assert.All(statements, s => Assert.Contains("\"all\":true", s));
        Assert.Contains("\"cursor\":\"p2\"", statements[1]);
    }

    [Fact]
    public async Task The_danger_of_a_tool_that_is_not_a_main_tool_is_read_from_the_full_list()
    {
        var (env, julos, admin) = await ChatSetup(); await using var _e = env;
        var agent = await env.Svc<ChatToolbox>().ActiveAgentAsync(admin, "admin1", TestContext.Current.CancellationToken);
        Assert.NotNull(agent);
        var source = env.Svc<AppSource>();
        var sub = Guid.Parse("6f1c1c8e-7a53-4e4f-9d46-2f3a4b5c6d7e");
        var who = ToolClient.Of(agent);
        Assert.Equal("dangerous", await source.DangerOfAsync(who, sub, Origin, "extra_note_wipe", TestContext.Current.CancellationToken));          // on page 2, not a main tool, destructiveHint
        Assert.Equal("routine", await source.DangerOfAsync(who, sub, Origin, "extra_note_add", TestContext.Current.CancellationToken));
        Assert.Equal("routine", await source.DangerOfAsync(who, sub, Origin, "main_one", TestContext.Current.CancellationToken));
        Assert.All(ListBodies(julos), b => Assert.True(b.GetProperty("params").GetProperty("all").GetBoolean()));
    }

    [Fact]
    public async Task find_tools_finds_a_tool_by_a_word_of_its_description_and_the_next_round_can_call_it()
    {
        var (env, julos, admin) = await ChatSetup(); await using var _e = env;
        var round = 0;
        env.Fake.Script = request => round++ switch
        {
            0 => [new AiChunk(null, null, new AiToolCall("c1", "find_tools", """{"query":"archive of old notes"}""")), new AiChunk(null, new AiUsage(5, 2))],
            1 => [new AiChunk(null, null, new AiToolCall("c2", "notes_extra_archive_search", "{}")), new AiChunk(null, new AiUsage(5, 2))],
            _ => [new AiChunk("done", null, null), new AiChunk(null, new AiUsage(5, 2))],
        };
        var chat = (await env.Run(env.Svc<CreateChat>(), new None())).Value;
        var events = await Turn(env, admin, chat, "what is in the archive?");
        Assert.DoesNotContain(events, e => e is ChatFailed);

        var first = Names(env.Fake.Requests[0].Tools!);
        Assert.Contains("find_tools", first);
        Assert.Equal(3, first.Count(n => n.StartsWith("notes_")));
        Assert.DoesNotContain("notes_extra_archive_search", first);                 // the first round holds the main tools only
        Assert.Contains("notes_extra_archive_search", Names(env.Fake.Requests[1].Tools!));          // the next round of the same turn has the found tool
        var told = ToolTexts(env.Fake.Requests[1]);
        Assert.Contains("notes_extra_archive_search (reads)", told);
        Assert.DoesNotContain("notes_extra_note_wipe", told);                       // only what matches
        Assert.Contains("can be called now", told);
        // the call reached the app, with the name behind the prefix
        Assert.Contains(julos.Calls, c => c.Path == "/api/mcp/v1" && c.Body.Contains("\"tools/call\"") && c.Body.Contains("\"extra_archive_search\""));
        // find_tools asked for all tools once and wrote one history line like a tool list
        Assert.Equal(2, ListBodies(julos).Count(b => b.GetProperty("params").TryGetProperty("all", out _)));
        // the next turn starts again with the main tools (nothing is carried over)
        round = 2;
        await Turn(env, admin, chat, "and again?");
        Assert.DoesNotContain("notes_extra_archive_search", Names(env.Fake.Requests[^1].Tools!));
    }

    [Fact]
    public async Task A_found_write_tool_still_goes_through_the_approval_flow()
    {
        const string asks = """{"jsonrpc":"2.0","id":1,"result":{"content":[{"type":"text","text":"{\"error\":\"approval_needed\",\"message\":\"A person must allow this.\",\"preview\":{\"would\":\"add a note\"}}"}],"isError":true}}""";
        var (env, julos, admin) = await ChatSetup(asks); await using var _e = env;
        var round = 0;
        env.Fake.Script = request => round++ switch
        {
            0 => [new AiChunk(null, null, new AiToolCall("c1", "find_tools", """{"query":"add a note","app":"notes"}""")), new AiChunk(null, new AiUsage(5, 2))],
            1 => [new AiChunk(null, null, new AiToolCall("c2", "notes_extra_note_add", "{}")), new AiChunk(null, new AiUsage(5, 2))],
            _ => [new AiChunk("done", null, null), new AiChunk(null, new AiUsage(5, 2))],
        };
        var chat = (await env.Run(env.Svc<CreateChat>(), new None())).Value;
        await Turn(env, admin, chat, "put a note on the shelf");

        Assert.Contains("notes_extra_note_add (changes)", ToolTexts(env.Fake.Requests[1]));
        Assert.Single(julos.Calls, c => c.Path == "/api/mcp/v1" && c.Body.Contains("\"tools/call\"") && c.Body.Contains("\"extra_note_add\""));          // sent once
        Assert.Contains(julos.Calls, c => c.Path == "/api/tools/v1/proposals");          // the app asked for the person: the request was made at JulOS, not run
        Assert.DoesNotContain("\"approval_done\"", await env.DumpAsync());
        Assert.DoesNotContain("ok", await env.Kit.Data.QueryAsync("select tool_state from chat_messages where tool_name = 'notes_extra_note_add'", r => r.GetString(0), TestContext.Current.CancellationToken));
    }

    /// <summary>An app with 130 main tools that all change something, and one more that only <c>all</c> shows.</summary>
    private static string FakeManyApp(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var all = doc.RootElement.GetProperty("params").TryGetProperty("all", out var a) && a.ValueKind == JsonValueKind.True;
        var tools = Enumerable.Range(0, 130).Select(i => Tool("main_" + i.ToString("D3"), "Main tool number " + i + ".")).ToList();
        if (all) tools.Add(Tool("extra_archive_search", "Search the archive of old notes.", "{\"readOnlyHint\":true}"));
        return "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[" + string.Join(",", tools) + "]}}";
    }

    [Fact]
    public async Task With_130_main_tools_a_found_tool_still_has_room_and_no_more_than_128_definitions_go_to_the_provider()
    {
        var (env, julos, admin) = await ChatSetup(); await using var _e = env;
        julos.ListFor = FakeManyApp;
        await env.Ok(env.Svc<SetMemoryUse>(), true);
        var round = 0;
        env.Fake.Script = request => round++ switch
        {
            0 => [new AiChunk(null, null, new AiToolCall("c1", "find_tools", """{"query":"archive"}""")), new AiChunk(null, new AiUsage(5, 2))],
            _ => [new AiChunk("done", null, null), new AiChunk(null, new AiUsage(5, 2))],
        };
        var chat = (await env.Run(env.Svc<CreateChat>(), new None())).Value;
        await Turn(env, admin, chat, "look around");
        Assert.Equal(2, env.Fake.Requests.Count);
        foreach (var request in env.Fake.Requests)
        {
            var names = Names(request.Tools!);
            Assert.InRange(names.Length, 1, ChatToolbox.MaxTools);
            Assert.Contains("find_tools", names); Assert.Contains("suggest", names); Assert.Contains("memory_propose", names);          // the chat's own tools are never the ones that give way
        }
        Assert.DoesNotContain("notes_extra_archive_search", Names(env.Fake.Requests[0].Tools!));
        Assert.Contains("notes_extra_archive_search", Names(env.Fake.Requests[1].Tools!));          // the main tools leave room for what is found
        Assert.DoesNotContain("no room", ToolTexts(env.Fake.Requests[1]));
    }

    [Fact]
    public void An_app_with_many_main_tools_does_not_push_the_others_out()
    {
        static IEnumerable<ChatTool> Of(string app, int reads, int writes) =>
            Enumerable.Range(0, writes).Select(i => new ChatTool($"{app}_change_{i}", "", "{}")).Concat(Enumerable.Range(0, reads).Select(i => new ChatTool($"{app}_read_{i}", "", "{}", ReadOnly: true)));
        List<ChatTool> all = [.. Of("docker", 40, 34), .. Of("finance", 15, 0), .. Of("mail", 6, 9), .. Of("nas", 1, 1)];
        var kept = ChatToolbox.Share(all, 40);
        Assert.Equal(40, kept.Count);
        int Count(string start) => kept.Count(t => t.Name.StartsWith(start, StringComparison.Ordinal));
        Assert.Equal(2, Count("nas_"));          // a small app keeps all it has
        Assert.InRange(Count("docker_"), 12, 13); Assert.InRange(Count("finance_"), 12, 13); Assert.InRange(Count("mail_"), 12, 13);          // the others share what is left
        Assert.Equal(6, Count("mail_read_"));          // the tools that only read come first
        Assert.Equal(all.Where(kept.Contains), kept);          // in the order of the list
        Assert.Equal(all, ChatToolbox.Share(all, all.Count));          // nothing is dropped when all fit
        Assert.Equal(ChatToolbox.MaxTools, ChatToolbox.MainRoom + ChatToolbox.OwnToolRoom + ChatToolbox.FoundRoom);
    }

    [Theory]
    [InlineData("missing")]          // the full list does not hold the tool
    [InlineData("fails")]          // a page of the full list fails
    [InlineData("endless")]          // the cursor never ends: more pages than are read
    [InlineData("ok")]          // the full list holds it, routine: a card is made
    public async Task A_card_is_made_only_for_a_tool_the_app_says_is_routine(string mode)
    {
        var (env, julos, admin) = await ChatSetup(); await using var _e = env;
        var write = Tool("main_write", "Write something.");
        julos.ListFor = body =>
        {
            using var doc = JsonDocument.Parse(body);
            var all = doc.RootElement.GetProperty("params").TryGetProperty("all", out var a) && a.ValueKind == JsonValueKind.True;
            if (!all || mode == "ok") return "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[" + write + "]}}";
            return mode switch
            {
                "fails" => "{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":-32603,\"message\":\"boom\"}}",
                "endless" => "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[" + Tool("other", "Other.") + "],\"nextCursor\":\"more\"}}",
                _ => "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[" + Tool("other", "Other.") + "]}}",
            };
        };
        var set = await env.Svc<ChatToolbox>().OpenAsync(admin, "admin1", TestContext.Current.CancellationToken);
        Assert.Contains(set.Tools, t => t.Name == "notes_main_write");
        var (draft, refusal) = await env.Svc<SuggestionIntake>().PrepareAsync(admin, set, """{"tool":"notes_main_write","title":"Write it","arguments":{}}""", TestContext.Current.CancellationToken);
        if (mode == "ok") { Assert.NotNull(draft); Assert.Null(refusal); return; }
        Assert.Null(draft);
        Assert.Equal("danger_unknown", refusal);
        Assert.Contains("Call the tool itself", SuggestionRules.Message(refusal!));
        // the danger itself says "unknown", and JulOS is told "dangerous" for it
        var agent = (await env.Svc<ChatToolbox>().ActiveAgentAsync(admin, "admin1", TestContext.Current.CancellationToken))!;
        var danger = await env.Svc<AppSource>().DangerOfAsync(ToolClient.Of(agent), Guid.Parse("6f1c1c8e-7a53-4e4f-9d46-2f3a4b5c6d7e"), Origin, "main_write", TestContext.Current.CancellationToken);
        Assert.Equal("unknown", danger);
        Assert.Equal("dangerous", AppSource.ForApproval(danger));
    }

    [Fact]
    public async Task find_tools_called_twice_in_one_turn_lists_the_apps_once()
    {
        var (env, julos, admin) = await ChatSetup(); await using var _e = env;
        var round = 0;
        env.Fake.Script = request => round++ switch
        {
            0 => [new AiChunk(null, null, new AiToolCall("c1", "find_tools", """{"query":"nothing matches this zzzz"}""")), new AiChunk(null, new AiUsage(5, 2))],          // no hit: the "nothing found" way out keeps the state too
            1 => [new AiChunk(null, null, new AiToolCall("c2", "find_tools", """{"query":"archive"}""")), new AiChunk(null, new AiUsage(5, 2))],
            2 => [new AiChunk(null, null, new AiToolCall("c3", "find_tools", """{"query":"report"}""")), new AiChunk(null, new AiUsage(5, 2))],
            _ => [new AiChunk("done", null, null), new AiChunk(null, new AiUsage(5, 2))],
        };
        var chat = (await env.Run(env.Svc<CreateChat>(), new None())).Value;
        await Turn(env, admin, chat, "look around");
        Assert.Equal(2, ListBodies(julos).Count(b => b.GetProperty("params").TryGetProperty("all", out _)));          // two pages, once; not six
        var last = Names(env.Fake.Requests[^1].Tools!);
        Assert.Contains("notes_extra_archive_search", last); Assert.Contains("notes_extra_report", last);
    }

    [Fact]
    public async Task A_name_that_was_never_found_and_is_not_listed_is_unknown_tool_also_when_the_app_has_it()
    {
        var (env, julos, admin) = await ChatSetup(); await using var _e = env;
        var toolbox = env.Svc<ChatToolbox>();
        var set = await toolbox.OpenAsync(admin, "admin1", TestContext.Current.CancellationToken);
        var (found, next) = await toolbox.FindAsync(set, """{"query":"archive"}""", TestContext.Current.CancellationToken);
        Assert.Equal("ok", found.State);
        julos.Calls.Clear();
        foreach (var name in new[] { "notes_extra_report", "notes_extra_note_wipe", "notes_nothing_here", "find_tools" })          // listed by the app, never found; unknown; and the chat's own tool is the engine's, not a source's
            Assert.Equal("unknown_tool", (await toolbox.CallAsync(next, name, "{}", new NoProgress(), TestContext.Current.CancellationToken)).State);
        Assert.DoesNotContain(julos.Calls, c => c.Body.Contains("\"tools/call\""));
        Assert.Equal("ok", (await toolbox.CallAsync(next, "notes_extra_archive_search", "{}", new NoProgress(), TestContext.Current.CancellationToken)).State);          // the one that was found
    }

    [Fact]
    public async Task find_tools_adds_at_most_eight_tools_and_drops_the_oldest_found_ones_first_when_the_set_is_full()
    {
        var set = new ChatToolSet(null, [new ChatTool("notes_main", "m", "{}"), new ChatTool("find_tools", "f", "{}")], Ai.Integrations.AiToolNames.Map(["notes_main", "find_tools"]), null);
        var a = set.WithFound([new ChatTool("notes_a", "a", "{}"), new ChatTool("notes_b", "b", "{}")], 3);
        Assert.Equal(["notes_main", "find_tools", "notes_a"], a.Tools.Select(t => t.Name));          // the limit is 3: of the two new hits the lower ranked (the later one) gives way
        var b = a.WithFound([new ChatTool("notes_c", "c", "{}")], 3);
        Assert.Equal(["notes_main", "find_tools", "notes_c"], b.Tools.Select(t => t.Name));          // the older found one went, the main ones stayed
        var full = b.WithFound([new ChatTool("notes_d", "d", "{}")], 2);
        Assert.Equal(["notes_main", "find_tools"], full.Tools.Select(t => t.Name));          // never the main ones, whatever the limit
        Assert.Equal(128, ChatToolbox.MaxTools);
    }
}
