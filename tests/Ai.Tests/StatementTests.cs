using Base.Core;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ai.Integrations;
using Base.Accounts;
using Base.Service;
using Microsoft.AspNetCore.Http;
using Base.Data;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>
/// The tools of the apps through the door of the agents, with a fake JulOS (the key doors for statements and approvals) and a fake app (the base's tool door) in memory (docs/MCP.md). What is checked is the security logic:
/// the statement is fresh for every call and every page, this app never chooses a mode, no value reaches the history, a request that outlived its call runs exactly once, the names of the tools cannot collide, an app JulOS refuses is hidden.
/// </summary>
public sealed class StatementTests
{
    private const string JulosKey = "jos_tool_fake-julos-key-0123456789abcdef";
    private const string NotesKey = "cak_fake-notes-key-0123456789abcdef01234567";
    private const string Notes = "https://notes.example", Julos = "https://julos.example", Docs = "https://docs.example";
    private const string Person = "6f1c1c8e-7a53-4e4f-9d46-2f3a4b5c6d7e";
    private const string Secret = "SECRET-VALUE-4711";

    private sealed record Req(string Host, string Method, string Path, string Query, string? Auth, string? Statement, string? Client, string Body);

    private sealed class Proposal
    {
        private static int _seq;
        public Guid Id = Guid.NewGuid();
        public int Seq = Interlocked.Increment(ref _seq);
        public string Tool = "", Args = "", Danger = "", State = "waiting", Preview = "";
        public string? Owner;          // the X-Tool-Client that proposed it: JulOS answers another one "not found"
        public bool Gone, Used, ValuesTaken;
        public string? EndCode;
        public int Ends, ValueTakes;
        public TaskCompletionSource Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>JulOS's key doors and a base tool door in memory. A statement here is a small JSON the fake app reads again: it is single use (the app refuses a statement it saw before), names its tool and its arguments, and has the mode JulOS chose.</summary>
    private sealed class World : HttpMessageHandler
    {
        public readonly ConcurrentQueue<Req> Calls = new();
        public readonly ConcurrentDictionary<Guid, Proposal> Proposals = new();
        public readonly ConcurrentBag<string> Written = [];
        public readonly HashSet<string> Refused = [];                  // origins JulOS refuses a statement for (not_permitted)
        private readonly ConcurrentDictionary<string, bool> _seen = new();
        public Action? OnValues;                                       // runs when JulOS hands out the values of a gone request
        public Action<Proposal>? OnApprovedStatement;                  // runs when JulOS is asked for the statement of a request, before it looks at it
        public Task? HoldWrite;                                        // the app's write waits for it (before the answer)
        public bool AppBreaksAfterWriting;                             // the app writes, then the answer never arrives
        private int _n;

        public bool StateFails;                                        // JulOS does not answer a look at a request
        public bool ChatEndFails;
        public (int Status, string Code)? ProposalRefusal;            // JulOS refuses the next proposals with this
        public bool ListLimited;                                       // the app's door takes no more calls for now: 429 for its tool list
        public int Lists => App.Count(c => c.Body.Contains("\"tools/list\""));
        public int EndStatus;                                          // not 0: JulOS answers the end of a request with this status and does not take it
        public string? AppsList;                                       // the body JulOS answers GET apps with; null: JulOS has no such door (it fails)
        public List<Req> Julos => [.. Calls.Where(c => c.Host == "julos.example")];
        public List<Req> App => [.. Calls.Where(c => c.Host == "notes.example")];
        public List<Req> DocsApp => [.. Calls.Where(c => c.Host == "docs.example")];          // an app only JulOS's list names: no key here, the statement alone

        public void Decide(Guid id, string state) { var p = Proposals[id]; p.State = state; var done = p.Changed; p.Changed = new(TaskCreationOptions.RunContinuationsAsynchronously); done.TrySetResult(); }

        /// <summary>The next proposal JulOS got. With <paramref name="env"/> it also waits until this app has written the row of that request (it does so right after JulOS answered), so a test never races the call.</summary>
        public async Task<Proposal> NextProposalAsync(int skip = 0, Env? env = null)
        {
            for (var i = 0; i < 400; i++)
            {
                var all = Proposals.Values.OrderBy(p => p.Seq).ToList();
                if (all.Count > skip)
                {
                    for (var j = 0; env is not null && j < 500 && await env.Scalar("select count(*) from mcp_approvals where id = $1", all[skip].Id) == 0; j++) await Task.Delay(10, TestContext.Current.CancellationToken);
                    return all[skip];
                }
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }
            throw new TimeoutException("no proposal");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string s) => new(status) { Content = new StringContent(s, Encoding.UTF8, "application/json") };
        private static HttpResponseMessage Fail(int status, string code) => Json((HttpStatusCode)status, "{\"error\":{\"code\":\"" + code + "\",\"message\":\"x\"}}");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content is null ? "" : await req.Content.ReadAsStringAsync(ct);
            var host = req.RequestUri!.Host;
            Calls.Enqueue(new Req(host, req.Method.Method, req.RequestUri.AbsolutePath, req.RequestUri.Query, req.Headers.Authorization?.ToString(), req.Headers.TryGetValues("X-Hub-Statement", out var s) ? s.Single() : null,
                req.Headers.TryGetValues("X-Tool-Client", out var c) ? c.Single() : null, body));
            if (host == "julos.example") return await JulosAsync(req, body, ct);
            var before = Written.Count;
            var answer = host is "notes.example" or "docs.example" ? AppAsync(req, body) : new HttpResponseMessage(HttpStatusCode.NotFound);
            if (HoldWrite is { } hold && Written.Count > before) await hold;          // the write is made, its answer is not out yet
            return answer;
        }

        // ---------------------------------------------------------------- JulOS

        private async Task<HttpResponseMessage> JulosAsync(HttpRequestMessage req, string body, CancellationToken ct)
        {
            if (req.Headers.Authorization?.ToString() != "Bearer " + JulosKey) return Fail(401, "invalid_key");
            if (req.RequestUri!.AbsolutePath == "/api/tools/v1") return Json(HttpStatusCode.OK, "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[]}}");          // the old door for the tools of JulOS itself
            var path = req.RequestUri!.AbsolutePath["/api/tools/v1".Length..];
            using var doc = body.Length == 0 ? null : JsonDocument.Parse(body);
            var root = doc?.RootElement ?? default;
            string? Text(string n) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            string Raw(string n) => root.TryGetProperty(n, out var v) ? v.GetRawText() : "{}";

            if (path == "/apps") return AppsList is null ? Fail(500, "boom") : Json(HttpStatusCode.OK, AppsList);
            if (path == "/statement")
            {
                var app = Text("app")!;
                if (Refused.Contains(app)) return Fail(403, "not_permitted");
                var mode = "read"; var stp = false;
                if (Guid.TryParse(Text("proposal"), out var pid))
                {
                    if (Proposals.TryGetValue(pid, out var asked)) OnApprovedStatement?.Invoke(asked);
                    if (!Proposals.TryGetValue(pid, out var p) || p.State != "approved" || p.Used || p.Tool != Text("tool") || p.Args != Raw("arguments")) return Fail(409, "approval_not_usable");
                    p.Used = true; p.State = "used"; mode = "approved"; stp = p.Danger == "dangerous";
                }
                var n = Interlocked.Increment(ref _n);
                var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"n":{{n}},"aud":"{{app}}","tool":"{{Text("tool")}}","args":{{Raw("arguments")}},"mode":"{{mode}}","stp":{{(stp ? "true" : "false")}}}"""));
                return Json(HttpStatusCode.OK, $$"""{"statement":"{{token}}","mode":"{{mode}}","expiresAt":"2030-01-01T00:00:00Z"}""");
            }
            if (path == "/proposals")
            {
                if (ProposalRefusal is { } no) return Fail(no.Status, no.Code);
                // like JulOS (ExistingAsync): the same values of the same client asked again while the request is waiting or approved give the SAME request and clear its "gone"
                var tool = Text("tool")!; var arguments = Raw("arguments");
                var have = Proposals.Values.FirstOrDefault(x => x.Tool == tool && x.Args == arguments && (x.State == "waiting" || x.State == "approved"));
                if (have is not null) { have.Gone = false; return Json(HttpStatusCode.OK, $$"""{"proposal":"{{have.Id}}","state":"{{have.State}}","notified":"none"}"""); }
                var p = new Proposal { Tool = tool, Args = arguments, Danger = Text("danger")!, Preview = Text("preview") ?? "", Owner = req.Headers.TryGetValues("X-Tool-Client", out var by) ? by.Single() : null };
                Proposals[p.Id] = p;
                return Json(HttpStatusCode.Created, $$"""{"proposal":"{{p.Id}}","state":"waiting","notified":"none"}""");
            }
            if (path == "/chats/end") return ChatEndFails ? Fail(500, "boom") : new HttpResponseMessage(HttpStatusCode.NoContent);
            var parts = path["/proposals/".Length..].Split('/');
            if (!Proposals.TryGetValue(Guid.Parse(parts[0]), out var one) || one.Owner is { } owner && (!req.Headers.TryGetValues("X-Tool-Client", out var asks) || asks.Single() != owner)) return Fail(404, "not_found");
            if (parts.Length == 1)
            {
                if (StateFails) return Fail(500, "boom");
                if (int.TryParse(System.Web.HttpUtility.ParseQueryString(req.RequestUri.Query)["wait"], out var wait) && wait > 0 && one.State == "waiting")
                    await Task.WhenAny(one.Changed.Task, Task.Delay(40, ct));          // the long poll, short in a test
                return Json(HttpStatusCode.OK, $$"""{"state":"{{one.State}}","gone":{{(one.Gone ? "true" : "false")}}}""");
            }
            switch (parts[1])
            {
                case "gone": one.Gone = true; return new HttpResponseMessage(HttpStatusCode.NoContent);
                case "end":
                    if (EndStatus != 0) return Fail(EndStatus, "refused");
                    one.Ends++; one.EndCode = Text("code");
                    if (one.State is "waiting" or "approved") Decide(one.Id, "cancelled");          // like JulOS: an end of a request nobody used cancels it
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                case "values":
                    if (one.State != "approved" || !one.Gone || one.ValuesTaken) return Fail(409, "values_not_available");
                    one.ValuesTaken = true; one.ValueTakes++;
                    OnValues?.Invoke();
                    return Json(HttpStatusCode.OK, $$"""{"tool":"{{one.Tool}}","arguments":{{one.Args}}}""");
                default: return Fail(404, "not_found");
            }
        }

        // ---------------------------------------------------------------- the app (the base's tool door)

        private HttpResponseMessage AppAsync(HttpRequestMessage req, string body)
        {
            static HttpResponseMessage Rpc(string json) => Json(HttpStatusCode.OK, json);
            static string Err(string code) => "{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":-32001,\"message\":\"x\",\"data\":{\"code\":\"" + code + "\"}}}";
            var statementOnly = req.RequestUri!.Host == "docs.example";
            if (statementOnly ? req.Headers.Authorization is not null : req.Headers.Authorization?.ToString() != "Bearer " + NotesKey) return Json(HttpStatusCode.Unauthorized, Err("invalid_token"));
            if (!req.Headers.TryGetValues("X-Hub-Statement", out var h)) return Json(HttpStatusCode.Unauthorized, Err("statement_required"));
            using var st = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(h.Single())));
            if (!_seen.TryAdd(st.RootElement.GetProperty("n").GetRawText(), true)) return Json(HttpStatusCode.Unauthorized, Err("invalid_statement"));          // a statement is used once
            using var call = JsonDocument.Parse(body);
            var method = call.RootElement.GetProperty("method").GetString()!;
            var ps = call.RootElement.TryGetProperty("params", out var pp) ? pp : default;
            var stTool = st.RootElement.GetProperty("tool").GetString();
            var stArgs = st.RootElement.GetProperty("args").GetRawText();
            var mode = st.RootElement.GetProperty("mode").GetString();
            if (st.RootElement.GetProperty("aud").GetString() != (statementOnly ? Docs : Notes)) return Json(HttpStatusCode.Unauthorized, Err("invalid_statement"));

            if (method == "tools/list" && ListLimited) return Json(HttpStatusCode.TooManyRequests, "{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32000,\"message\":\"More than 60 requests a minute.\",\"data\":{\"code\":\"rate_limited\"}}}");
            if (method is "initialize" or "tools/list")
            {
                if (stTool != method || stArgs != (ps.ValueKind == JsonValueKind.Object ? ps.GetRawText() : "{}")) return Json(HttpStatusCode.Unauthorized, Err("invalid_statement"));
                if (method == "initialize") return Rpc("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"serverInfo\":{\"name\":\"notes\",\"version\":\"1\"}}}");
                static string Tool(string name, bool destructive) => "{\"name\":\"" + name + "\",\"description\":\"d\",\"inputSchema\":{\"type\":\"object\"},\"annotations\":{\"readOnlyHint\":" + (name == "read_items" ? "true" : "false") + ",\"destructiveHint\":" + (destructive ? "true" : "false") + "}}";
                // a name too long to carry behind a prefix and one that is no name are in the list too: they must be left out
                var tools = new[] { Tool("read_items", false), Tool("add_item", false), Tool("purge_items", false), Tool("delete_item", true), Tool(new string('x', 70), false), Tool("bad name!", false) };
                return Rpc("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"tools\":[" + string.Join(",", tools) + "]}}");
            }
            var name = ps.GetProperty("name").GetString()!;
            var args = ps.GetProperty("arguments").GetRawText();
            if (stTool != name || stArgs != args) return Json(HttpStatusCode.Unauthorized, Err("invalid_statement"));          // the statement is for exactly this call
            string Said(string text, bool isError) => "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"content\":[{\"type\":\"text\",\"text\":" + JsonSerializer.Serialize(text) + "}],\"isError\":" + (isError ? "true" : "false") + "}}";
            if (name == "read_items") return Rpc(Said("""{"items":[]}""", false));
            if (mode is "read" or "freed") return Rpc(Said("""{"error":"approval_needed","message":"A person must allow this.","preview":{"would":"change the list"}}""", true));
            var needsStp = name is "delete_item" or "purge_items";
            if (needsStp && !st.RootElement.GetProperty("stp").GetBoolean()) return Rpc(Said("""{"error":"step_up_needed","message":"x","preview":{"would":"change the list"}}""", true));
            Written.Add(name + " " + args);
            if (AppBreaksAfterWriting) throw new HttpRequestException("the connection broke after the write");
            return Rpc(Said("""{"ok":true}""", false));
        }
    }

    private sealed record Setup(Env Env, World World, McpClient Client, string Key);

    /// <summary>JulOS connected with the right statements, the app Notes connected with the right tools, one client of the person who is linked to the hub.</summary>
    private static async Task<Setup> StartAsync(bool person = true, Action<ApprovalTiming>? timing = null)
    {
        var env = await Start();
        var world = new World();
        env.Svc<ToolHttp>().Create = () => new HttpClient(world, disposeHandler: false);
        var t = env.Svc<ApprovalTiming>();
        t.PollSeconds = 1; t.Gap = TimeSpan.FromMilliseconds(5); t.ProgressEvery = TimeSpan.FromMilliseconds(30); t.Silent = TimeSpan.FromSeconds(2); t.WorkerEvery = TimeSpan.FromMilliseconds(50);
        timing?.Invoke(t);
        await env.Ok(env.Svc<EnableMcp>(), default);
        var admin = await env.Kit.Data.ScalarAsync<Guid>("select id from users limit 1", TestContext.Current.CancellationToken);
        if (person) await env.Exec("update users set hub_sub = $1 where id = $2", Person, admin);
        var links = env.Svc<AppConnectionStore>();
        await McpTests.SaveConnection(env, Julos, "JulOS", JulosKey, [McpRules.JulosScope], admin);
        await McpTests.SetHub(env, Julos);
        await McpTests.SaveConnection(env, Notes, "Notes", NotesKey, [McpRules.JulosScope], admin);
        var made = await env.Run(env.Svc<CreateMcpClient>(), new NewMcpClient("Claude Code", null));
        Assert.True(made.Ok, made.Error?.Code);
        var client = await env.Svc<McpClientStore>().FindAsync(made.Value.Id, TestContext.Current.CancellationToken);
        return new Setup(env, world, client!, made.Value.Key);
    }

    private static Task<HttpResponseMessage> Rpc(Setup s, string json, bool stream = false)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/agents/v1") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", s.Key);
        req.Headers.Accept.ParseAdd(stream ? "application/json, text/event-stream" : "application/json");
        return s.Env.Http.SendAsync(req, TestContext.Current.CancellationToken);
    }

    private static string CallJson(string tool, string args, bool progress = false) =>
        "{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{" + (progress ? "\"_meta\":{\"progressToken\":\"tok1\"}," : "") + "\"name\":\"" + tool + "\",\"arguments\":" + args + "}}";

    private static async Task<JsonElement> J(HttpResponseMessage r) => JsonDocument.Parse(await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).RootElement.Clone();

    /// <summary>The text inside the first content item of a tool result.</summary>
    private static string ResultText(JsonElement answer) => answer.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;

    private static string[] ToolNames(JsonElement list) => [.. list.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!)];

    /// <summary>The events of a stream: the JSON of every <c>data:</c> line.</summary>
    private static List<JsonElement> Events(string body) => [.. body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries).Select(e => JsonDocument.Parse(e.Split('\n').Single(l => l.StartsWith("data: "))["data: ".Length..]).RootElement.Clone())];

    private static readonly string[] AskedOnly = ["sub", "app", "kind", "tool", "arguments", "outside", "chat", "proposal", "title", "danger", "preview", "reason", "goesOut", "code"];          // "code" is the short end code of an approval, never a mode

    /// <summary>What this app sent to JulOS is never a mode, a trust, a level or a step-up: only who, what, for which app, and "outside".</summary>
    private static void AssertNoModeChosen(World w)
    {
        foreach (var c in w.Julos.Where(c => c.Body.Length > 0 && c.Path != "/api/tools/v1"))
        {
            using var doc = JsonDocument.Parse(c.Body);
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                Assert.Contains(p.Name, AskedOnly);                                     // no "mode", "stp", "trusted", "level" ...
                if (p.Name == "kind") Assert.Equal("agent", p.Value.GetString());
            }
            if (c.Path.EndsWith("/statement")) Assert.True(doc.RootElement.GetProperty("outside").GetBoolean());          // an agent is always an outside caller
        }
    }

    // ---------------------------------------------------------------- the statement

    [Fact]
    public async Task The_statement_is_always_fresh_for_every_call_and_every_page_and_names_exactly_its_arguments()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var list = await J(await Rpc(s.S, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""));
        Assert.Equal(["notes_read_items", "notes_add_item", "notes_purge_items", "notes_delete_item", McpRules.ApprovalWaitTool], ToolNames(list).Where(n => !n.StartsWith("julos.")).ToArray());   // a name too long or not a name is left out
        for (var i = 0; i < 3; i++) Assert.False((await J(await Rpc(s.S, CallJson("notes_read_items", """{"search":"a"}""")))).GetProperty("result").GetProperty("isError").GetBoolean());

        // one statement per request, never the same twice (the fake app refuses a statement it has seen: all four requests got through): one for the list, whose facts serve the calls of the next minute, and one for every call
        var statements = world.App.Select(c => c.Statement).ToList();
        Assert.Equal(4, statements.Count);
        Assert.Equal(4, statements.Distinct().Count());
        var asked = world.Julos.Where(c => c.Path.EndsWith("/statement")).ToList();
        Assert.Equal(["tools/list", "read_items", "read_items", "read_items"], asked.Select(c => JsonDocument.Parse(c.Body).RootElement.GetProperty("tool").GetString()));
        Assert.Equal("tools/list", JsonDocument.Parse(asked[0].Body).RootElement.GetProperty("tool").GetString());          // the method is the tool, the params are the arguments
        Assert.Equal("""{"all":true}""", JsonDocument.Parse(asked[0].Body).RootElement.GetProperty("arguments").GetRawText());          // the door lists every tool: the params say so, and the app gets the same text
        Assert.All(asked.Where(c => JsonDocument.Parse(c.Body).RootElement.GetProperty("tool").GetString() == "read_items"), c => Assert.Equal("""{"search":"a"}""", JsonDocument.Parse(c.Body).RootElement.GetProperty("arguments").GetRawText()));
        // a key goes only where it belongs, and the person and the client are named
        Assert.All(world.App, c => Assert.Equal("Bearer " + NotesKey, c.Auth));
        Assert.All(world.Julos, c => { Assert.Equal("Bearer " + JulosKey, c.Auth); Assert.Equal(s.S.Client.Id.ToString(), c.Client); });
        Assert.All(asked, c => { var r = JsonDocument.Parse(c.Body).RootElement; Assert.Equal(Person, r.GetProperty("sub").GetString()); Assert.Equal(Notes, r.GetProperty("app").GetString()); });
        AssertNoModeChosen(world);
        _ = env;
    }

    [Fact]
    public async Task This_app_chooses_no_mode_in_any_flow_and_says_outside_for_every_agent_statement()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var call = Rpc(s.S, CallJson("notes_add_item", """{"title":"x"}""", progress: true), stream: true);
        var p = await world.NextProposalAsync(); world.Decide(p.Id, "approved");
        Assert.Contains("ok", await (await call).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var deny = Rpc(s.S, CallJson("notes_add_item", """{"title":"y"}"""));
        var p2 = await world.NextProposalAsync(1); world.Decide(p2.Id, "denied"); await deny;
        AssertNoModeChosen(world);
        Assert.Contains(world.Julos, c => c.Path.EndsWith("/proposals"));
        Assert.Contains(world.Julos, c => c.Path.EndsWith("/end"));
        _ = env;
    }

    // ---------------------------------------------------------------- the approval

    [Fact]
    public async Task An_allowed_write_runs_once_with_the_approved_statement_for_the_same_arguments_and_the_call_hears_progress_while_it_waits()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var args = $$"""{"title":"{{Secret}}"}""";
        var call = Rpc(s.S, CallJson("notes_add_item", args, progress: true), stream: true);
        var p = await world.NextProposalAsync();
        await Task.Delay(150, TestContext.Current.CancellationToken);          // the person takes a moment: the call keeps waiting, the agent hears from it
        Assert.Empty(world.Written);
        world.Decide(p.Id, "approved");
        var response = await call;
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var events = Events(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var progress = events.Where(e => e.TryGetProperty("method", out var m) && m.GetString() == "notifications/progress").ToList();
        Assert.NotEmpty(progress);
        Assert.All(progress, e => { Assert.Equal("tok1", e.GetProperty("params").GetProperty("progressToken").GetString()); Assert.Contains(p.Id.ToString(), e.GetProperty("params").GetProperty("message").GetString()); Assert.DoesNotContain(Secret, e.ToString()); });
        Assert.Equal(progress.Select(e => e.GetProperty("params").GetProperty("progress").GetInt32()).Order().ToArray(), progress.Select(e => e.GetProperty("params").GetProperty("progress").GetInt32()).ToArray());
        var last = events[^1];
        Assert.Equal(3, last.GetProperty("id").GetInt32());
        Assert.Contains("ok", ResultText(last));

        Assert.Equal([$"add_item {args}"], world.Written.ToArray());                     // written once, exactly the values that were approved
        Assert.Equal("ok", p.EndCode); Assert.Equal(1, p.Ends); Assert.Equal("routine", p.Danger);
        Assert.Equal("""{"would":"change the list"}""", p.Preview);                     // what the app said it would do goes to the person
        var proposalStatement = world.Julos.Where(c => c.Path.EndsWith("/statement")).Select(c => JsonDocument.Parse(c.Body).RootElement).Single(r => r.TryGetProperty("proposal", out _));
        Assert.Equal(p.Id.ToString(), proposalStatement.GetProperty("proposal").GetString());
        Assert.Equal(args, proposalStatement.GetProperty("arguments").GetRawText());     // the same arguments as the first call
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));       // nothing is left behind

        var history = await env.Kit.Data.QueryAsync("select tool || ':' || result from mcp_calls order by id", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Contains("notes_add_item:approval_waiting", history);
        Assert.Contains("notes_add_item:approval_done", history);
        Assert.Single(history, h => h == "notes_add_item:approval_done");                // one line per outcome (it was written twice: by the flow and by the door)
        Assert.Single(history, h => h == "notes_add_item:approval_waiting");
        AssertNoModeChosen(world);
    }

    [Fact]
    public async Task A_denied_write_is_not_run_and_no_value_reaches_the_history_or_any_table()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var call = Rpc(s.S, CallJson("notes_add_item", $$"""{"title":"{{Secret}}"}"""));
        var p = await world.NextProposalAsync(); world.Decide(p.Id, "denied");
        var answer = await J(await call);
        Assert.True(answer.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Contains("approval_denied", ResultText(answer));
        Assert.Empty(world.Written);
        Assert.Equal(1, world.App.Count(c => c.Body.Contains("tools/call")));          // only the first, refused call reached the app
        var history = await env.Kit.Data.QueryAsync("select tool || ':' || result from mcp_calls order by id", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Contains("notes_add_item:approval_waiting", history); Assert.Single(history, h => h == "notes_add_item:approval_denied");
        // a value is in no table, in no line of the log: this app only carries it, JulOS keeps it
        Assert.DoesNotContain(Secret, await env.DumpAsync());
        Assert.DoesNotContain(Secret, string.Join('\n', env.Log));
    }

    [Fact]
    public async Task A_tool_that_needs_the_second_factor_is_proposed_again_as_dangerous_after_the_app_refuses_the_approval()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var call = Rpc(s.S, CallJson("notes_purge_items", "{}"));
        var first = await world.NextProposalAsync(); Assert.Equal("routine", first.Danger);          // the app's list says nothing dangerous about it
        world.Decide(first.Id, "approved");
        var second = await world.NextProposalAsync(1);
        Assert.Equal("dangerous", second.Danger); Assert.Equal("step_up_needed", first.EndCode);
        Assert.Empty(world.Written);                                                                  // the first approval ran nothing
        world.Decide(second.Id, "approved");
        Assert.Contains("ok", ResultText(await J(await call)));
        Assert.Equal(["purge_items {}"], world.Written.ToArray());
        _ = env;
    }

    [Fact]
    public async Task A_tool_the_app_marks_destructive_is_proposed_as_dangerous_at_once()
    {
        await using var s = new Disposing(await StartAsync()); var world = s.S.World;
        var call = Rpc(s.S, CallJson("notes_delete_item", """{"id":"1"}"""));
        var p = await world.NextProposalAsync();
        Assert.Equal("dangerous", p.Danger); world.Decide(p.Id, "denied"); await call;
    }

    [Fact]
    public async Task A_request_that_outlived_its_call_runs_exactly_once_through_the_worker_and_the_values_are_taken_once()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var apps = env.Svc<AppSource>();
        var app = (await apps.AppsAsync(TestContext.Current.CancellationToken)).Single();
        using var cts = new CancellationTokenSource();
        var args = $$"""{"title":"{{Secret}}"}""";
        using var doc = JsonDocument.Parse(args);
        var task = apps.CallAsync(s.S.Client, app, "add_item", "notes_add_item", doc.RootElement, null, cts.Token);
        var p = await world.NextProposalAsync(0, env);
        await cts.CancelAsync();                                                                     // the agent's call ends before the person answered
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.True(p.Gone);
        Assert.Equal("gone", await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals", TestContext.Current.CancellationToken));
        var worker = env.Svc<ApprovalWorker>();
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Empty(world.Written);                                                                  // not yet allowed: nothing runs

        world.Decide(p.Id, "approved");
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => worker.RunOnceAsync(TestContext.Current.CancellationToken)));      // several turns at the same moment
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal([$"add_item {args}"], world.Written.ToArray());                                   // exactly once
        Assert.Equal(1, p.ValueTakes); Assert.Equal(1, p.Ends); Assert.Equal("ok", p.EndCode);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
        var history = await env.Kit.Data.QueryAsync("select tool || ':' || result from mcp_calls order by id", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Contains("notes_add_item:approval_gone", history); Assert.Contains("notes_add_item:approval_done", history);
        Assert.DoesNotContain(Secret, await env.DumpAsync());
        AssertNoModeChosen(world);
    }

    // ---------------------------------------------------------------- D-2: a request expires

    [Fact]
    public void A_request_is_expired_from_its_life_on_and_the_life_is_24_hours()
    {
        Assert.Equal(TimeSpan.FromHours(24), ApprovalFlow.RequestLife);
        var made = new DateTimeOffset(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);
        Assert.False(ApprovalFlow.IsExpired(made, made.AddHours(23).AddMinutes(59), ApprovalFlow.RequestLife));
        Assert.True(ApprovalFlow.IsExpired(made, made.AddHours(24), ApprovalFlow.RequestLife));
    }

    [Fact]
    public async Task A_waiting_call_ends_as_expired_when_nobody_answers_in_time_and_the_request_is_ended_at_JulOS_and_nothing_runs()
    {
        await using var s = new Disposing(await StartAsync(timing: t => t.RequestLife = TimeSpan.FromMilliseconds(400))); var (env, world) = (s.S.Env, s.S.World);
        var call = Rpc(s.S, CallJson("notes_add_item", $$"""{"title":"{{Secret}}"}"""));
        var p = await world.NextProposalAsync(0, env);
        var answer = await J(await call);                                                           // nobody answers: the call ends by itself
        Assert.True(answer.GetProperty("result").GetProperty("isError").GetBoolean());
        Assert.Contains("approval_expired", ResultText(answer));
        Assert.Equal(("expired", 1), (p.EndCode, p.Ends));                                          // ended at JulOS like a cancelled one
        world.Decide(p.Id, "approved");                                                             // a late Allow changes nothing
        Assert.Empty(world.Written);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
        var history = await env.Kit.Data.QueryAsync("select tool || ':' || result from mcp_calls order by id", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Contains("notes_add_item:approval_expired", history);
        Assert.DoesNotContain(Secret, await env.DumpAsync());
    }

    [Fact]
    public async Task The_worker_ends_a_request_older_than_24_hours_as_expired_even_when_it_was_allowed_late_and_runs_a_younger_one()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var store = env.Svc<McpApprovalStore>();
        async Task<Proposal> Gone(string age)
        {
            var p = new Proposal { Tool = "add_item", Args = "{}", Danger = "routine", State = "approved", Gone = true };
            world.Proposals[p.Id] = p;
            await store.AddAsync(p.Id, s.S.Client, s.S.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
            await env.Exec("update mcp_approvals set state = 'gone', told_gone = true, created_at = now() - $2::interval where id = $1", p.Id, age);
            return p;
        }
        var old = await Gone("25 hours"); var young = await Gone("23 hours");
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(("expired", 1, 0), (old.EndCode, old.Ends, old.ValueTakes));                  // ended, its values never asked for
        Assert.Equal(("ok", 1), (young.EndCode, young.ValueTakes));                                // the younger one still runs, once
        Assert.Equal(["add_item {}"], world.Written.ToArray());
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
        var history = await env.Kit.Data.QueryAsync("select result from mcp_calls order by id", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Contains("approval_expired", history);
    }

    [Fact]
    public async Task An_id_that_expired_here_never_runs_here_again_when_JulOS_did_not_take_the_end_even_after_a_re_ask_and_a_late_yes()
    {
        await using var s = new Disposing(await StartAsync(timing: t => t.RequestLife = TimeSpan.FromMilliseconds(400))); var (env, world) = (s.S.Env, s.S.World);
        world.EndStatus = 500;                                                                      // JulOS does not take the end
        var args = $$"""{"title":"{{Secret}}"}""";
        var first = await J(await Rpc(s.S, CallJson("notes_add_item", args)));
        Assert.Contains("approval_expired", ResultText(first));
        var p = world.Proposals.Values.Single();
        Assert.Equal(0, p.Ends);
        Assert.Equal("expiring", await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals where id = $1", TestContext.Current.CancellationToken, p.Id));          // the mark stays

        world.Decide(p.Id, "approved");                                                             // a late yes at JulOS
        var again = await J(await Rpc(s.S, CallJson("notes_add_item", args)));                      // the same values: JulOS gives the same id
        Assert.Contains("approval_expired", ResultText(again));
        Assert.Single(world.Proposals);
        Assert.Empty(world.Written);
        Assert.Equal("expiring", await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals where id = $1", TestContext.Current.CancellationToken, p.Id));

        var worker = env.Svc<ApprovalWorker>();
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);                           // still refused: nothing runs, the mark stays
        Assert.Empty(world.Written);
        world.EndStatus = 0;
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);                           // taken now: the mark goes
        Assert.Equal(("expired", 1, 0), (p.EndCode, p.Ends, p.ValueTakes));
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
        Assert.Empty(world.Written);
    }

    [Fact]
    public async Task A_request_that_expires_inside_the_call_and_whose_end_is_refused_gets_exactly_one_audit_line_also_after_the_worker_turns()
    {
        await using var s = new Disposing(await StartAsync(timing: t => t.RequestLife = TimeSpan.FromMilliseconds(400))); var (env, world) = (s.S.Env, s.S.World);
        world.EndStatus = 403;
        var first = await J(await Rpc(s.S, CallJson("notes_add_item", """{"title":"x"}""")));
        Assert.Contains("approval_expired", ResultText(first));
        var worker = env.Svc<ApprovalWorker>();
        for (var i = 0; i < 3; i++) await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal("expired", await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals", TestContext.Current.CancellationToken));
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_calls where result = 'approval_expired'"));
        // and the same when JulOS takes the end in the worker's turn (the 500 case of the call)
        world.EndStatus = 500;
        await Rpc(s.S, CallJson("notes_add_item", """{"title":"y"}"""));
        world.EndStatus = 0;
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2L, await env.Scalar("select count(*) from mcp_calls where result = 'approval_expired'"));
    }

    [Fact]
    public async Task When_JulOS_refuses_the_end_of_an_expired_request_for_good_the_worker_marks_it_once_writes_one_line_and_stops()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        world.EndStatus = 403;
        var p = new Proposal { Tool = "add_item", Args = "{}", Danger = "routine", State = "approved", Gone = true };
        world.Proposals[p.Id] = p;
        await env.Svc<McpApprovalStore>().AddAsync(p.Id, s.S.Client, s.S.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
        await env.Exec("update mcp_approvals set state = 'gone', told_gone = true, created_at = now() - interval '25 hours' where id = $1", p.Id);
        var worker = env.Svc<ApprovalWorker>();
        for (var i = 0; i < 3; i++) await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal("expired", await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals where id = $1", TestContext.Current.CancellationToken, p.Id));
        Assert.Equal(1, world.Julos.Count(c => c.Path.EndsWith("/end")));                         // asked once, never again
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_calls where result = 'approval_expired'"));
        Assert.Equal(0, p.ValueTakes); Assert.Empty(world.Written);
        // the mark is never purged: after 40 days a re-ask with the same id is still refused
        await env.Exec("update mcp_approvals set updated_at = now() - interval '40 days' where id = $1", p.Id);
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_approvals where id = $1 and state = 'expired'", p.Id));
        // the mark keeps the id from running again here, also through a re-ask
        await env.Svc<McpApprovalStore>().AddAsync(p.Id, s.S.Client, s.S.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
        Assert.Equal("expired", await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals where id = $1", TestContext.Current.CancellationToken, p.Id));
    }

    [Fact]
    public async Task A_request_whose_call_died_with_the_app_becomes_gone_and_a_denied_one_is_forgotten()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        // the process died while the agent waited: JulOS has the request waiting, this app has its row, nobody beats its heart any more and nobody said "gone"
        var p = new Proposal { Tool = "add_item", Args = "{}", Danger = "routine" };
        world.Proposals[p.Id] = p;
        await env.Svc<McpApprovalStore>().AddAsync(p.Id, s.S.Client, s.S.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
        var worker = env.Svc<ApprovalWorker>();
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.False(p.Gone);                                                                         // its heart beat a moment ago: still alive
        await env.Exec("update mcp_approvals set heartbeat_at = now() - interval '1 hour'");
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.True(p.Gone);                                                                          // silent: gone, and JulOS was told
        world.Decide(p.Id, "denied");
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
        Assert.Empty(world.Written);
        Assert.Equal(0, p.ValueTakes);
    }

    [Fact]
    public async Task The_worker_runs_nothing_for_a_client_that_was_blocked_meanwhile()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var apps = env.Svc<AppSource>();
        var app = (await apps.AppsAsync(TestContext.Current.CancellationToken)).Single();
        using var cts = new CancellationTokenSource();
        using var doc = JsonDocument.Parse("""{"title":"a"}""");
        var task = apps.CallAsync(s.S.Client, app, "add_item", "notes_add_item", doc.RootElement, null, cts.Token);
        var p = await world.NextProposalAsync(0, env);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        await env.Ok(env.Svc<BlockMcpClient>(), s.S.Client.Id);
        world.Decide(p.Id, "approved");
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Empty(world.Written); Assert.Equal(0, p.ValueTakes);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
        Assert.Equal("client_blocked", p.EndCode);                                                    // blocking the client ended its open request at JulOS
    }

    [Fact]
    public async Task The_tool_ai_approval_wait_says_the_state_of_a_request_of_this_client_and_nothing_else()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var first = Rpc(s.S, CallJson("notes_add_item", """{"title":"a"}"""));
        var p = await world.NextProposalAsync();
        var wait = Rpc(s.S, CallJson(McpRules.ApprovalWaitTool, $$"""{"id":"{{p.Id}}","minutes":1}"""));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        world.Decide(p.Id, "denied");
        var state = JsonDocument.Parse(ResultText(await J(await wait))).RootElement;
        Assert.Equal("denied", state.GetProperty("state").GetString()); Assert.Equal(p.Id.ToString(), state.GetProperty("id").GetString());
        Assert.Equal(new[] { "id", "message", "state", "tool" }, state.EnumerateObject().Select(x => x.Name).Order().ToArray());          // the outcome and nothing else
        await first;
        Assert.Equal("unknown_request", JsonDocument.Parse(ResultText(await J(await Rpc(s.S, CallJson(McpRules.ApprovalWaitTool, $$"""{"id":"{{Guid.NewGuid()}}"}"""))))).RootElement.GetProperty("error").GetString());
        Assert.Equal("invalid_arguments", JsonDocument.Parse(ResultText(await J(await Rpc(s.S, CallJson(McpRules.ApprovalWaitTool, """{"id":"not-an-id"}"""))))).RootElement.GetProperty("error").GetString());
        _ = env;
    }

    // ---------------------------------------------------------------- the app stops

    private static JsonElement Refused(JsonElement answer) => JsonDocument.Parse(ResultText(answer)).RootElement;

    [Fact]
    public async Task A_stopping_app_answers_the_waiting_calls_with_approval_open_and_the_id_and_the_request_still_runs_once()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var call = Rpc(s.S, CallJson("notes_add_item", """{"title":"a"}"""));
        var p = await world.NextProposalAsync(0, env);
        var wait = Rpc(s.S, CallJson(McpRules.ApprovalWaitTool, $$"""{"id":"{{p.Id}}","minutes":10}"""));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        var since = System.Diagnostics.Stopwatch.StartNew();
        env.Kit.App.Lifetime.StopApplication();
        foreach (var answer in new[] { await J(await call), await J(await wait) })
        {
            Assert.Equal("approval_open", Refused(answer).GetProperty("error").GetString());
            Assert.Contains(p.Id.ToString(), Refused(answer).GetProperty("message").GetString());
        }
        Assert.True(since.Elapsed < TimeSpan.FromSeconds(3), since.Elapsed.ToString());
        Assert.True(p.Gone);
        Assert.Equal("gone", await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals", TestContext.Current.CancellationToken));
        world.Decide(p.Id, "approved");
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Single(world.Written);
    }

    [Fact]
    public async Task A_caller_without_a_progress_channel_is_answered_approval_open_after_the_limit_and_one_with_it_keeps_waiting()
    {
        await using var s = new Disposing(await StartAsync(timing: t => t.ShortCall = TimeSpan.FromMilliseconds(300))); var (env, world) = (s.S.Env, s.S.World);
        var answer = await J(await Rpc(s.S, CallJson("notes_add_item", """{"title":"a"}""")));
        var p = world.Proposals.Values.Single();
        Assert.Equal("approval_open", Refused(answer).GetProperty("error").GetString());
        Assert.Contains(p.Id.ToString(), Refused(answer).GetProperty("message").GetString());
        Assert.True(p.Gone);
        var waited = await J(await Rpc(s.S, CallJson(McpRules.ApprovalWaitTool, $$"""{"id":"{{p.Id}}","minutes":10}""")));          // no channel: the state, not ten minutes
        Assert.Equal("waiting", JsonDocument.Parse(ResultText(waited)).RootElement.GetProperty("state").GetString());

        var streamed = Rpc(s.S, CallJson("notes_add_item", """{"title":"b"}""", progress: true), stream: true);
        var second = await world.NextProposalAsync(1, env);
        await Task.Delay(800, TestContext.Current.CancellationToken);          // well past the limit
        Assert.False(second.Gone);
        world.Decide(second.Id, "denied");
        Assert.Contains("approval_denied", await (await streamed).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        world.Decide(p.Id, "approved");
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Single(world.Written);
    }

    /// <summary>The app starts again on the same database, and the fakes of JulOS and the app are put back (nothing in memory is left).</summary>
    private static async Task RestartAsync(Setup s)
    {
        await s.Env.Kit.RestartAsync();
        s.Env.Svc<ToolHttp>().Create = () => new HttpClient(s.World, disposeHandler: false);
        var t = s.Env.Svc<ApprovalTiming>();
        t.PollSeconds = 1; t.Gap = TimeSpan.FromMilliseconds(5);          // Silent and TakingStale stay as long as in real life: a restart must not wait for them
    }

    /// <summary>A request as a process that died left it: the row of this app and the request at JulOS.</summary>
    private static async Task<Proposal> LeftBehindAsync(Setup s, string state)
    {
        var p = new Proposal { Tool = "add_item", Args = """{"title":"left"}""", Danger = "routine", Owner = s.Client.Id.ToString() };
        s.World.Proposals[p.Id] = p;
        await s.Env.Svc<McpApprovalStore>().AddAsync(p.Id, s.Client, s.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
        await s.Env.Exec("update mcp_approvals set state = $2 where id = $1", p.Id, state);
        return p;
    }

    [Fact]
    public async Task After_a_restart_a_waiting_request_is_gone_at_once_and_a_later_allow_runs_it_exactly_once()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var p = await LeftBehindAsync(s.S, "waiting");
        await RestartAsync(s.S);
        var worker = env.Svc<ApprovalWorker>();
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.True(p.Gone);
        Assert.Equal("gone", await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals", TestContext.Current.CancellationToken));
        world.Decide(p.Id, "approved");
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => worker.RunOnceAsync(TestContext.Current.CancellationToken)));
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Single(world.Written);
        Assert.Equal((1, "ok"), (p.ValueTakes, p.EndCode));
    }

    [Theory]
    [InlineData("approved")]          // taken, the call not yet sent: still not run
    [InlineData("used")]              // the statement was taken: the app may have done it
    public async Task After_a_restart_a_request_that_was_running_is_never_run_again_and_is_written_as_unclear_once(string atJulos)
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var p = await LeftBehindAsync(s.S, "taking");
        p.State = atJulos; p.Gone = true;
        await RestartAsync(s.S);
        var worker = env.Svc<ApprovalWorker>();
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => worker.RunOnceAsync(TestContext.Current.CancellationToken)));
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Empty(world.Written);
        Assert.Equal((1, "unclear", 0), (p.Ends, p.EndCode, p.ValueTakes));
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_calls where result = 'approval_unclear'"));
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_outcomes where id = $1 and outcome = 'unclear'", p.Id));
    }

    private static async Task<JsonElement> Waited(Setup s, string args, string? key = null) =>
        JsonDocument.Parse(ResultText(await J(await Rpc(key is null ? s : s with { Key = key }, CallJson(McpRules.ApprovalWaitTool, args))))).RootElement.Clone();

    [Fact]
    public async Task After_a_restart_ai_approval_wait_says_that_it_is_not_known_whether_it_was_done_and_only_to_its_own_client()
    {
        await using var s = new Disposing(await StartAsync()); var env = s.S.Env;
        var p = await LeftBehindAsync(s.S, "taking");
        p.State = "used";
        await RestartAsync(s.S);
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);
        foreach (var args in new[] { $$"""{"id":"{{p.Id}}"}""", "{}" })
        {
            var said = await Waited(s.S, args);
            Assert.Equal(("unclear", p.Id.ToString(), "notes_add_item"), (said.GetProperty("state").GetString(), said.GetProperty("id").GetString(), said.GetProperty("tool").GetString()));
            Assert.Contains("look at the app before trying again", said.GetProperty("message").GetString());
        }
        var other = await env.Run(env.Svc<CreateMcpClient>(), new NewMcpClient("Other", null));
        Assert.True(other.Ok);
        Assert.Equal("unknown_request", (await Waited(s.S, $$"""{"id":"{{p.Id}}"}""", other.Value.Key)).GetProperty("error").GetString());
        Assert.Equal("unknown_request", (await Waited(s.S, "{}", other.Value.Key)).GetProperty("error").GetString());
        // 24 hours later the outcome is gone (the worker removes it)
        await env.Exec("update mcp_outcomes set at = now() - interval '25 hours'");
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_outcomes"));
        Assert.Equal("unknown_request", (await Waited(s.S, "{}")).GetProperty("error").GetString());
    }

    [Fact]
    public async Task The_outcome_of_a_request_that_ran_after_its_call_left_is_said_and_another_clients_open_one_is_unknown()
    {
        await using var s = new Disposing(await StartAsync(timing: t => t.ShortCall = TimeSpan.FromMilliseconds(300))); var (env, world) = (s.S.Env, s.S.World);
        await Rpc(s.S, CallJson("notes_add_item", """{"title":"a"}"""));
        var p = world.Proposals.Values.Single();
        var open = await Waited(s.S, "{}");
        Assert.Equal("waiting", open.GetProperty("state").GetString());
        var other = await env.Run(env.Svc<CreateMcpClient>(), new NewMcpClient("Other", null));
        Assert.Equal("unknown_request", (await Waited(s.S, $$"""{"id":"{{p.Id}}"}""", other.Value.Key)).GetProperty("error").GetString());
        world.Decide(p.Id, "approved");
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);
        var done = await Waited(s.S, "{}");
        Assert.Equal(("done", "It was done."), (done.GetProperty("state").GetString(), done.GetProperty("message").GetString()));
    }

    [Theory]
    [InlineData(429, "too_many_waiting", 10, "ask the person")]
    [InlineData(400, "bad_args", 9000, "too large to be approved")]
    [InlineData(413, "request_too_large", 10, "too large to be approved")]
    public async Task A_proposal_JulOS_refuses_is_said_in_a_plain_sentence(int status, string code, int size, string says)
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        world.ProposalRefusal = (status, code);
        var answer = await J(await Rpc(s.S, CallJson("notes_add_item", $$"""{"title":"{{new string('x', size)}}"}""")));
        Assert.Equal(code, Refused(answer).GetProperty("error").GetString());
        Assert.Contains(says, Refused(answer).GetProperty("message").GetString());
        Assert.Empty(world.Written);
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_calls where result = 'approval_ended'"));
    }

    // ---------------------------------------------------------------- the facts of a list

    [Fact]
    public async Task The_tool_list_of_an_app_is_read_once_for_many_calls_and_a_list_that_failed_is_not_kept()
    {
        await using var s = new Disposing(await StartAsync()); var world = s.S.World;
        world.ListLimited = true;
        var busy = await J(await Rpc(s.S, CallJson("notes_read_items", "{}")));
        Assert.Equal("rate_limited", Refused(busy).GetProperty("error").GetString());
        Assert.Contains("try again in a minute", Refused(busy).GetProperty("message").GetString());
        Assert.Empty(world.Proposals);          // a harmless read never becomes a question to the person
        Assert.Equal(1, world.Lists);
        world.ListLimited = false;
        for (var i = 0; i < 3; i++) Assert.Contains("items", ResultText(await J(await Rpc(s.S, CallJson("notes_read_items", "{}")))));
        Assert.Equal(2, world.Lists);
        Assert.Equal(1L, await s.S.Env.Scalar("select count(*) from mcp_calls where result = 'rate_limited'"));
    }

    [Fact]
    public async Task The_tool_list_the_agent_asked_for_serves_its_calls()
    {
        await using var s = new Disposing(await StartAsync()); var world = s.S.World;
        await Rpc(s.S, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        var lists = world.Lists;
        await Rpc(s.S, CallJson("notes_read_items", "{}"));
        Assert.Equal(lists, world.Lists);
    }

    // ---------------------------------------------------------------- hidden, no person, names

    [Fact]
    public async Task An_app_JulOS_refuses_is_hidden_and_never_called_and_a_call_to_it_says_not_permitted()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        world.Refused.Add(Notes);
        var names = ToolNames(await J(await Rpc(s.S, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")));
        Assert.DoesNotContain(names, n => n.StartsWith("notes_"));
        var call = await J(await Rpc(s.S, CallJson("notes_read_items", "{}")));
        Assert.Equal("not_permitted", call.GetProperty("error").GetProperty("data").GetProperty("code").GetString());
        Assert.Empty(world.App);                                                                      // nothing was sent to the app
        var history = await env.Kit.Data.QueryAsync("select tool || ':' || result from mcp_calls order by id", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Contains("notes_read_items:not_permitted", history);
        world.Refused.Clear();                                                                         // and it is there again as soon as JulOS says yes
        Assert.Contains("notes_read_items", ToolNames(await J(await Rpc(s.S, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""))));
    }

    [Fact]
    public async Task A_client_with_no_person_linked_to_the_hub_gets_no_statement_and_no_tools_of_apps()
    {
        await using var s = new Disposing(await StartAsync(person: false)); var (_, world) = (s.S.Env, s.S.World);
        Assert.DoesNotContain(ToolNames(await J(await Rpc(s.S, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""))), n => n.StartsWith("notes_"));
        var call = await J(await Rpc(s.S, CallJson("notes_read_items", "{}")));
        Assert.Equal("not_permitted", call.GetProperty("error").GetProperty("data").GetProperty("code").GetString());
        Assert.Empty(world.App);
        Assert.DoesNotContain(world.Julos, c => c.Path.EndsWith("/statement"));
    }

    [Fact]
    public async Task The_names_of_the_tools_cannot_collide_and_every_name_goes_back_to_its_app_and_its_tool()
    {
        // an app "a" with the tool "b_x" and an app "a_b" with the tool "x" would both be a_b_x: a prefix never holds an underscore, so the first one ends it
        string[] origins = ["https://a.example", "https://a-b.example", "https://a_b.example", "https://ab.example", "https://julos.example", "https://ai.example", "https://notes.one.example", "https://notes.two.example",
            "https://" + new string('q', 60) + ".example", "http://127.0.0.1:8080", "http://[::1]:9000", "https://xn--bcher-kva.example", "https://Notes.Example"];
        var prefixes = McpRules.Prefixes(origins);
        Assert.Equal(prefixes.Count, prefixes.Values.Distinct().Count());                              // no two apps share a prefix
        Assert.All(prefixes.Values, p => { Assert.EndsWith("_", p); Assert.Equal(1, p.Count(c => c == '_')); Assert.All(p[..^1], c => Assert.True(char.IsAsciiLetterOrDigit(c) && !char.IsAsciiLetterUpper(c))); Assert.InRange(p.Length, 2, 33); });
        Assert.NotEqual("julos_", prefixes["https://julos.example"]);                                  // the names of the sources of this door are not given to an app
        Assert.NotEqual("ai_", prefixes["https://ai.example"]);
        string[] tools = ["x", "b_x", "b", "read_items", "a_b_x", "x_", "_x", "a.b", "a-b", new string('t', 40), new string('t', 64)];
        foreach (var (origin, prefix) in prefixes)
            foreach (var tool in tools)
            {
                var shown = McpRules.PrefixedName(prefix, tool);
                if (shown is null) { Assert.True(!McpRules.IsRawToolName(tool) || prefix.Length + tool.Length > McpRules.MaxToolName); continue; }
                Assert.True(shown.Length <= McpRules.MaxToolName);
                var split = McpRules.SplitAppTool(shown);
                Assert.Equal((prefix, tool), split);                                                  // one name, one app, one tool
            }
        // the same name never belongs to two (app, tool) pairs
        var seen = new Dictionary<string, (string, string)>();
        foreach (var (origin, prefix) in prefixes) foreach (var tool in tools) if (McpRules.PrefixedName(prefix, tool) is { } n) Assert.True(seen.TryAdd(n, (origin, tool)), n);
        // names that are no names
        Assert.Null(McpRules.SplitAppTool("julos.hosts_list")); Assert.Null(McpRules.SplitAppTool("ai.approval_wait")); Assert.Null(McpRules.SplitAppTool("notes_")); Assert.Null(McpRules.SplitAppTool("_x")); Assert.Null(McpRules.SplitAppTool("no_prefix with space"));
        Assert.Null(McpRules.SplitAppTool(new string('a', 70) + "_x"));
        // the prefix is the same every time (the list and the call must agree) and does not depend on the order
        Assert.Equal(McpRules.Prefixes(origins.Reverse()).OrderBy(p => p.Key).ToArray(), prefixes.OrderBy(p => p.Key).ToArray());
    }

    [Fact]
    public void An_app_is_named_by_its_id_at_JulOS_when_the_list_gives_one_and_by_its_host_otherwise()
    {
        var p = McpRules.Prefixes([("https://web.other.example", (string?)"finance"), ("https://school-notes.example", "school-notes"), ("https://mail.example", null), ("https://one.example", "dup"), ("https://two.example", "dup"), ("https://x.example", "ai"), ("https://y.example", "--")]);
        Assert.Equal("finance_", p["https://web.other.example"]);                // an app at another host still reads as itself
        Assert.Equal("schoolnotes_", p["https://school-notes.example"]);
        Assert.Equal("mail_", p["https://mail.example"]);                         // no id: the host
        Assert.NotEqual(p["https://one.example"], p["https://two.example"]);       // the same id twice: both get a hash
        Assert.StartsWith("dup", p["https://one.example"]);
        Assert.NotEqual("ai_", p["https://x.example"]);                           // the name of this door's own source is never given to an app
        Assert.Equal("y_", p["https://y.example"]);                               // an id with nothing usable: the host
        // the first id given for an address counts, and a later null does not take it away (the own connection and JulOS's list name the same address)
        Assert.Equal("finance_", McpRules.Prefixes([("https://web.other.example", (string?)"finance"), ("https://web.other.example", null)])["https://web.other.example"]);
        Assert.Equal("finance_", McpRules.Prefixes([("https://web.other.example", (string?)null), ("https://web.other.example", "finance")])["https://web.other.example"]);
    }

    [Fact]
    public async Task JulOS_is_only_the_connection_at_the_hub_of_kind_app_or_hub_with_tools_and_an_app_that_grants_statements_is_never_taken_for_it()
    {
        ConnectionRow Row(string origin, params string[] scopes) => new(Guid.NewGuid(), origin, ConnectionKind.App, origin, origin, scopes, null, null, DateTimeOffset.UtcNow);
        var notes = Row(Notes, "tools", "statements"); var julos = Row(Julos, "tools");          // the app says it holds "statements": that proves nothing
        Assert.Null(McpSourceStore.PickJulos([notes], null));
        Assert.Null(McpSourceStore.PickJulos([notes], Julos));
        Assert.Null(McpSourceStore.PickJulos([notes, julos], null));                                  // no hub: no JulOS
        Assert.Equal(julos.Id, McpSourceStore.PickJulos([notes, julos], Julos)?.Id);                  // the hub's own address
        Assert.Equal([notes.Id], McpSourceStore.PickApps([notes, julos], julos).Select(r => r.Id).ToArray());
        Assert.Equal([notes.Id, julos.Id], McpSourceStore.PickApps([notes, julos], null).Select(r => r.Id).ToArray());
        Assert.Empty(McpSourceStore.PickApps([julos], julos));
        Assert.Empty(McpSourceStore.PickApps([Row("https://no-tools.example", "things.read")], null));
        // the install link from the store makes ONE connection of kind hub (signin, tools, notify, aihost): that is JulOS, and never one of the apps
        var hub = julos with { Id = Guid.NewGuid(), Kind = ConnectionKind.Hub, Scopes = ["signin", "tools", "notify", "aihost"] };
        Assert.Equal(hub.Id, McpSourceStore.PickJulos([notes, hub], Julos)?.Id);
        Assert.Empty(McpSourceStore.PickApps([hub], null));
        Assert.Null(McpSourceStore.PickJulos([hub with { Scopes = ["signin"] }], Julos));                          // a hub connection without tools gives no tools
        Assert.Null(McpSourceStore.PickJulos([hub with { Origin = Notes }], Julos));                                // only at the hub's address
        // both kinds: the newer connect made the key that works at JulOS
        var older = julos with { LinkedAt = DateTimeOffset.UtcNow.AddDays(-1) };
        Assert.Equal(hub.Id, McpSourceStore.PickJulos([older, hub], Julos)?.Id);
        Assert.Equal(julos.Id, McpSourceStore.PickJulos([julos, hub with { LinkedAt = DateTimeOffset.UtcNow.AddDays(-1) }], Julos)?.Id);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task This_app_names_itself_ai_when_it_asks_a_granter_for_a_key()
    {
        // the base's asking half sends the app's own id as client_id (the statement's azp is compared with it at the apps)
        Assert.Equal("ai", AiHost.AppIdValue);
        Assert.True(ConnectRules.ClientIdOk(AiHost.AppIdValue));
        await Task.CompletedTask;
    }

    // ---------------------------------------------------------------- review fixes

    [Fact]
    public async Task JulOS_away_too_long_inside_a_wait_is_answered_as_still_open()
    {
        await using var s = new Disposing(await StartAsync(timing: t => t.GiveUpAfter = TimeSpan.FromMilliseconds(200))); var (env, world) = (s.S.Env, s.S.World);
        var (call, p) = await WaitingWriteAsync(s.S);
        world.StateFails = true;
        var told = ResultText(await J(await call));
        Assert.Contains("approval_open", told);
        Assert.Contains(p.Id.ToString(), told);
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_approvals where id = $1", p.Id));          // the worker looks after it
    }

    // ---------------------------------------------------------------- two equal calls

    [Fact]
    public async Task Two_equal_calls_run_the_change_once_and_the_second_hears_that_it_is_being_carried_out()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        world.HoldWrite = release.Task;
        var (first, p) = await WaitingWriteAsync(s.S);
        var second = Rpc(s.S, CallJson("notes_add_item", """{"title":"a"}"""));
        for (var i = 0; i < 500 && world.Julos.Count(c => c.Path.EndsWith("/proposals")) < 2; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.Single(world.Proposals);          // the same values: the same request
        world.Decide(p.Id, "approved");
        var done = await Task.WhenAny(first, second);          // the one that does not run it answers while the other one is still at the app
        var told = ResultText(await J(await done));
        Assert.Contains("approval_running", told);
        Assert.Contains(p.Id.ToString(), told);
        Assert.DoesNotContain("Nothing was done", told);
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_approvals where id = $1 and state = 'taking'", p.Id));          // the runner's row stays
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_outcomes where id = $1", p.Id));
        release.SetResult();
        var other = ResultText(await J(await (done == first ? second : first)));
        Assert.Contains("ok", other);
        Assert.Single(world.Written);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
    }

    [Theory]
    [InlineData("used", "waiting", "approval_running", true)]
    [InlineData("used", "taking", "approval_running", true)]
    [InlineData("done", "waiting", "approval_done", false)]
    [InlineData("done", "taking", "approval_done", true)]          // a row somebody is running is never removed
    [InlineData("failed", "waiting", "approval_unclear", false)]
    [InlineData("failed", "taking", "approval_unclear", true)]
    public async Task A_request_somebody_else_has_run_is_answered_with_its_real_end(string atJulos, string row, string code, bool rowStays)
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var (call, p) = await WaitingWriteAsync(s.S);
        await env.Exec("update mcp_approvals set state = $1", row);
        world.Decide(p.Id, atJulos);
        var told = ResultText(await J(await call));
        Assert.Contains(code, told);
        Assert.DoesNotContain("Nothing was done", told);
        Assert.Empty(world.Written);          // this call ran nothing
        Assert.Equal(rowStays ? 1L : 0L, await env.Scalar("select count(*) from mcp_approvals"));
        Assert.Equal(atJulos == "used" ? 0L : 1L, await env.Scalar("select count(*) from mcp_outcomes where id = $1", p.Id));
    }

    [Theory]
    [InlineData("used", "approval_running", 1L)]
    [InlineData("done", "approval_done", 0L)]
    [InlineData("failed", "approval_unclear", 0L)]
    [InlineData("approved", "approval_unclear", 0L)]
    public async Task A_statement_refused_as_not_usable_is_answered_with_what_is_known(string atJulos, string code, long rows)
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var (call, p) = await WaitingWriteAsync(s.S);
        world.OnApprovedStatement = x => { x.Used = true; x.State = atJulos; };          // somebody else used it up just before
        world.Decide(p.Id, "approved");
        var told = ResultText(await J(await call));
        Assert.Contains(code, told);
        Assert.DoesNotContain("Nothing was done", told);
        Assert.Empty(world.Written);
        Assert.Equal(rows, await env.Scalar("select count(*) from mcp_approvals"));
    }

    [Fact]
    public void The_chat_shows_a_change_another_call_is_carrying_out_as_running()
    {
        var reply = ApprovalFlow.Said(ApprovalFlow.RunningCode, "x", ApprovalFlow.RunningCode);
        Assert.Equal("running", ChatToolbox.Describe(reply, "notes_add_item").State);
        Assert.False(AppSource.FromApp(reply));
    }

    private static async Task<(Task<HttpResponseMessage> Call, Proposal Proposal)> WaitingWriteAsync(Setup s, string args = """{"title":"a"}""")
    {
        var call = Rpc(s, CallJson("notes_add_item", args));
        return (call, await s.World.NextProposalAsync(0, s.Env));
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("switch")]
    [InlineData("person")]
    public async Task An_approved_write_is_not_run_when_the_client_the_person_or_the_door_changed_while_it_waited(string what)
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var (call, p) = await WaitingWriteAsync(s.S);
        switch (what)
        {
            case "expired": await env.Exec("update mcp_clients set expires_at = now() - interval '1 minute'"); break;
            case "switch": await env.Exec("update mcp_settings set enabled = false"); break;
            default: await env.Exec("update users set hub_sub = null"); break;
        }
        world.Decide(p.Id, "approved");
        // the door is off for NEW requests, so the answer of the call that was open is read from its response: nothing was run, and JulOS was told
        var answer = await J(await call);
        Assert.Contains("approval_ended", ResultText(answer));
        Assert.Empty(world.Written);
        Assert.Equal("client_blocked", p.EndCode); Assert.Equal(1, p.Ends);
        Assert.DoesNotContain(world.App, c => c.Body.Contains("add_item") && JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(c.Statement!))).RootElement.GetProperty("mode").GetString() == "approved");
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
    }

    [Theory]
    [InlineData("block")]
    [InlineData("rekey")]
    [InlineData("delete")]
    [InlineData("disable")]
    public async Task Shutting_a_door_ends_what_its_client_waits_for_at_JulOS_so_the_person_is_not_asked(string what)
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var apps = env.Svc<AppSource>();
        var app = (await apps.AppsAsync(TestContext.Current.CancellationToken)).Single();
        using var cts = new CancellationTokenSource();
        using var doc = JsonDocument.Parse("""{"title":"a"}""");
        var task = apps.CallAsync(s.S.Client, app, "add_item", "notes_add_item", doc.RootElement, null, cts.Token);
        var p = await world.NextProposalAsync(0, env);
        var id = s.S.Client.Id;
        switch (what)
        {
            case "block": await env.Ok(env.Svc<BlockMcpClient>(), id); break;
            case "rekey": Assert.True((await env.Run(env.Svc<RekeyMcpClient>(), id)).Ok); break;
            case "delete": await env.Ok(env.Svc<DeleteMcpClient>(), id); break;
            default: await env.Ok(env.Svc<DisableMcp>(), default); break;
        }
        for (var i = 0; i < 300 && p.Ends == 0; i++) await Task.Delay(10, TestContext.Current.CancellationToken);          // the commit starts the cancel by itself
        Assert.Equal("client_blocked", p.EndCode); Assert.Equal(1, p.Ends);
        Assert.Equal("cancelled", p.State);
        var reply = await task;                                                                       // the waiting call hears that the request ended
        Assert.Contains("approval_ended", reply.Result!.Value.ToString());
        Assert.Empty(world.Written);
        for (var i = 0; i < 300 && await env.Scalar("select count(*) from mcp_approvals") != 0; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
    }

    [Fact]
    public async Task A_row_someone_else_has_is_never_run_by_the_call_and_a_taking_or_cancel_row_is_never_reset_to_waiting()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var store = env.Svc<McpApprovalStore>();
        var (call, p) = await WaitingWriteAsync(s.S);
        async Task<string> State() => (await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals", TestContext.Current.CancellationToken))!;
        // asking again for a request somebody has: a "taking" row and a "cancel" row stay as they are
        foreach (var kept in new[] { "taking", "cancel" })
        {
            await env.Exec("update mcp_approvals set state = $1", kept);
            await store.AddAsync(p.Id, s.S.Client, s.S.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
            Assert.Equal(kept, await State());
        }
        Assert.False(await store.ClaimAsync(p.Id, TestContext.Current.CancellationToken));          // a cancelled row is never claimed to be run
        Assert.Equal("cancel", await State());
        // the worker has the row (it took it over after a silence): the call that is still waiting does not run it
        await env.Exec("update mcp_approvals set state = 'gone', told_gone = true"); p.Gone = true;
        world.Decide(p.Id, "approved");
        var told = ResultText(await J(await call));
        Assert.Contains("approval_running", told);                                                   // the call did not run it, and does not say nothing was done
        Assert.DoesNotContain("Nothing was done", told);
        Assert.Empty(world.Written); Assert.Equal(0, p.Ends);                                         // and told JulOS nothing
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);         // the one who has the row runs it, once
        Assert.Single(world.Written);
        Assert.Equal(1, p.ValueTakes); Assert.Equal(1, p.Ends);
    }

    [Fact]
    public async Task A_taking_row_survives_the_cancel_of_a_client_and_the_others_are_marked()
    {
        await using var s = new Disposing(await StartAsync()); var env = s.S.Env;
        var store = env.Svc<McpApprovalStore>();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        foreach (var id in ids) await store.AddAsync(id, s.S.Client, s.S.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
        await env.Exec("update mcp_approvals set state = 'gone' where id = $1", ids[1]);
        await env.Exec("update mcp_approvals set state = 'taking' where id = $1", ids[2]);
        await using (var tx = await Base.Data.SqlTx.BeginAsync(env.Svc<DataSources>().Write, TestContext.Current.CancellationToken))
        {
            await McpApprovalStore.CancelOfClientAsync(tx, s.S.Client.Id, TestContext.Current.CancellationToken);
            await tx.CommitAsync(TestContext.Current.CancellationToken);
        }
        var states = await env.Kit.Data.QueryAsync("select id, state from mcp_approvals", r => (r.GetGuid(0), r.GetString(1)), TestContext.Current.CancellationToken);
        Assert.Equal("cancel", states.Single(x => x.Item1 == ids[0]).Item2);
        Assert.Equal("cancel", states.Single(x => x.Item1 == ids[1]).Item2);
        Assert.Equal("taking", states.Single(x => x.Item1 == ids[2]).Item2);                           // being run: not touched
    }

    [Fact]
    public async Task A_gone_request_asked_again_runs_in_the_new_call_once_and_not_through_the_worker()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var apps = env.Svc<AppSource>();
        var app = (await apps.AppsAsync(TestContext.Current.CancellationToken)).Single();
        using var cts = new CancellationTokenSource();
        const string args = """{"title":"again"}""";
        using var doc = JsonDocument.Parse(args);
        var first = apps.CallAsync(s.S.Client, app, "add_item", "notes_add_item", doc.RootElement, null, cts.Token);
        var p = await world.NextProposalAsync(0, env);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        Assert.True(p.Gone);
        Assert.Equal("gone", await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals", TestContext.Current.CancellationToken));
        // the agent asks again with the same values: JulOS gives the same request and clears "gone"; this app mirrors it
        var second = Rpc(s.S, CallJson("notes_add_item", args));
        for (var i = 0; i < 500 && p.Gone; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.False(p.Gone);
        Assert.Single(world.Proposals);
        for (var i = 0; i < 500 && await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals", TestContext.Current.CancellationToken) != "waiting"; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.Equal("waiting", await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals", TestContext.Current.CancellationToken));
        Assert.False(await env.Kit.Data.ScalarAsync<bool>("select told_gone from mcp_approvals", TestContext.Current.CancellationToken));
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);          // not gone any more: the worker leaves it to the call
        world.Decide(p.Id, "approved");
        Assert.Contains("ok", ResultText(await J(await second)));
        Assert.Equal([$"add_item {args}"], world.Written.ToArray());                                   // run once, by the new call
        Assert.Equal(0, p.ValueTakes); Assert.Equal(1, p.Ends); Assert.Equal("ok", p.EndCode);
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Single(world.Written);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
    }

    [Fact]
    public async Task A_gone_request_that_was_approved_and_is_then_asked_again_runs_in_the_new_call_and_the_worker_leaves_it()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var apps = env.Svc<AppSource>();
        var app = (await apps.AppsAsync(TestContext.Current.CancellationToken)).Single();
        using var cts = new CancellationTokenSource();
        const string args = """{"title":"later"}""";
        using var doc = JsonDocument.Parse(args);
        var first = apps.CallAsync(s.S.Client, app, "add_item", "notes_add_item", doc.RootElement, null, cts.Token);
        var p = await world.NextProposalAsync(0, env);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        world.Decide(p.Id, "approved");                                                                // allowed while the agent was away, before the worker's turn
        var second = Rpc(s.S, CallJson("notes_add_item", args));                                       // JulOS: same request, approved, gone cleared
        Assert.Contains("ok", ResultText(await J(await second)));
        Assert.Equal([$"add_item {args}"], world.Written.ToArray());
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Single(world.Written); Assert.Equal(0, p.ValueTakes); Assert.Equal(1, p.Ends);
    }

    [Fact]
    public async Task A_worker_that_cannot_get_the_values_ends_the_request_with_a_code_and_never_forgets_it_silently()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var p = new Proposal { Tool = "add_item", Args = "{}", Danger = "routine", State = "approved", Gone = true, ValuesTaken = true };
        world.Proposals[p.Id] = p;
        await env.Svc<McpApprovalStore>().AddAsync(p.Id, s.S.Client, s.S.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
        await env.Exec("update mcp_approvals set state = 'gone', told_gone = true");
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal("values_not_available", p.EndCode); Assert.Equal(1, p.Ends);
        Assert.Empty(world.Written);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("switch")]
    [InlineData("hublink")]
    [InlineData("blocked")]
    public async Task The_worker_runs_nothing_for_an_approved_gone_request_when_the_client_the_door_or_the_hub_link_changed(string what)
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var p = new Proposal { Tool = "add_item", Args = "{}", Danger = "routine", State = "approved", Gone = true };
        world.Proposals[p.Id] = p;
        await env.Svc<McpApprovalStore>().AddAsync(p.Id, s.S.Client, s.S.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
        await env.Exec("update mcp_approvals set state = 'gone', told_gone = true");
        switch (what)
        {
            case "expired": await env.Exec("update mcp_clients set expires_at = now() - interval '1 minute'"); break;
            case "switch": await env.Exec("update mcp_settings set enabled = false"); break;
            case "hublink": await env.Exec("update users set hub_sub = null"); break;
            default: await env.Exec("update mcp_clients set active = false"); break;
        }
        await env.Svc<ApprovalWorker>().RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Empty(world.Written); Assert.Equal(0, p.ValueTakes);
        Assert.Equal("client_blocked", p.EndCode); Assert.Equal(1, p.Ends);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
    }

    [Fact]
    public async Task Nothing_is_proposed_for_a_client_that_was_switched_off_meanwhile()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var apps = env.Svc<AppSource>();
        var app = (await apps.AppsAsync(TestContext.Current.CancellationToken)).Single();
        await env.Exec("update mcp_clients set active = false");                                       // between the refusal of the app and the proposal
        using var doc = JsonDocument.Parse("""{"title":"a"}""");
        var reply = await env.Svc<ApprovalFlow>().RunAsync(apps, s.S.Client, s.S.Client.UserId!.Value, Guid.NewGuid(), app, "add_item", "notes_add_item", doc.RootElement, new ApprovalRefusal("approval_needed", null), AppSource.Routine, false, [], null, TestContext.Current.CancellationToken);
        Assert.Contains("approval_ended", reply.Result!.Value.ToString());
        Assert.Empty(world.Proposals);
        Assert.DoesNotContain(world.Julos, c => c.Path.EndsWith("/proposals"));
    }

    [Fact]
    public async Task An_administrator_sets_the_person_of_a_client_that_has_none_only_once_only_for_a_linked_person_and_may_then_unblock_and_rekey_it()
    {
        await using var s = new Disposing(await StartAsync()); var env = s.S.Env;
        var id = s.S.Client.Id; var mine = s.S.Client.UserId!.Value;
        await env.Exec("update mcp_clients set user_id = null, active = false");                       // a client of before, blocked
        async Task<Guid?> Person() => await env.Kit.Data.ScalarAsync<Guid?>("select user_id from mcp_clients", TestContext.Current.CancellationToken);
        var (owner, ownerToken) = await env.Kit.AddPersonAsync("owner1", "owner");
        var (unlinked, _) = await env.Kit.AddPersonAsync("admin3", Roles.Admin);
        await env.Exec("update sessions set confirmed_at = now()");
        var admin = env.Admin;
        try
        {
            env.Admin = ownerToken;                                                                    // not an administrator: nothing of this
            Assert.False((await env.Run(env.Svc<SetMcpClientPerson>(), new McpClientPerson(id, mine))).Ok);
            Assert.False((await env.Run(env.Svc<UnblockMcpClient>(), id)).Ok);                         // an owner may not loosen a client with no person either
            Assert.False((await env.Run(env.Svc<RekeyMcpClient>(), id)).Ok);
            env.Admin = admin;
            Assert.False((await env.Run(env.Svc<SetMcpClientPerson>(), new McpClientPerson(id, unlinked))).Ok);      // a person who is not linked to the hub
            Assert.False((await env.Run(env.Svc<SetMcpClientPerson>(), new McpClientPerson(Guid.NewGuid(), mine))).Ok);
            Assert.Null(await Person());
            Assert.True((await env.Run(env.Svc<UnblockMcpClient>(), id)).Ok);                          // an administrator may unblock and re-key a client with no person
            Assert.True((await env.Run(env.Svc<RekeyMcpClient>(), id)).Ok);
            Assert.True((await env.Run(env.Svc<SetMcpClientPerson>(), new McpClientPerson(id, mine))).Ok);
            Assert.Equal(mine, await Person());
            Assert.False((await env.Run(env.Svc<SetMcpClientPerson>(), new McpClientPerson(id, mine))).Ok);          // never moved once it has a person
            _ = owner;
        }
        finally { env.Admin = admin; }
    }

    [Fact]
    public async Task An_approval_somebody_else_used_is_not_ended_and_not_reported_as_done()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var (call, p) = await WaitingWriteAsync(s.S);
        p.Used = true;                                                                                // JulOS already gave this approval to another taker
        world.Decide(p.Id, "approved");
        var told = ResultText(await J(await call));
        Assert.Contains("approval_unclear", told);          // the other taker may have run it: never "nothing was done"
        Assert.DoesNotContain("Nothing was done", told);
        Assert.Empty(world.Written); Assert.Equal(0, p.Ends);
        var history = await env.Kit.Data.QueryAsync("select result from mcp_calls", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.DoesNotContain("approval_done", history);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
    }

    [Fact]
    public async Task The_worker_finishes_a_run_it_began_even_when_the_app_is_shutting_down()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var p = new Proposal { Tool = "add_item", Args = "{\"title\":\"a\"}", Danger = "routine", State = "approved", Gone = true };
        world.Proposals[p.Id] = p;
        await env.Svc<McpApprovalStore>().AddAsync(p.Id, s.S.Client, s.S.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
        await env.Exec("update mcp_approvals set state = 'gone', told_gone = true");
        using var shutdown = new CancellationTokenSource();
        world.OnValues = () => shutdown.Cancel();                                                     // the app is told to stop right after the worker took the request
        await env.Svc<ApprovalWorker>().RunOnceAsync(shutdown.Token);
        Assert.Single(world.Written);                                                                 // the write that was begun is finished
        Assert.Equal("ok", p.EndCode); Assert.Equal(1, p.Ends);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));
    }

    [Fact]
    public async Task A_write_whose_answer_never_came_is_reported_unclear_ended_as_unclear_and_never_repeated()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        world.AppBreaksAfterWriting = true;
        var (call, p) = await WaitingWriteAsync(s.S);
        world.Decide(p.Id, "approved");
        var answer = await J(await call);
        Assert.Contains("approval_unclear", ResultText(answer));                                      // not "source_unavailable": the change may have been made
        Assert.Single(world.Written);
        Assert.Equal("unclear", p.EndCode); Assert.Equal(1, p.Ends);
        Assert.Equal(1, world.App.Count(c => c.Statement is not null && JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(c.Statement))).RootElement.GetProperty("mode").GetString() == "approved"));          // sent once
        var history = await env.Kit.Data.QueryAsync("select result from mcp_calls", r => r.GetString(0), TestContext.Current.CancellationToken);
        Assert.Contains("approval_unclear", history); Assert.DoesNotContain("source_unavailable", history); Assert.DoesNotContain("approval_done", history);
    }

    [Fact]
    public async Task The_worker_too_reports_an_unclear_write_as_unclear_and_does_not_repeat_it()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        world.AppBreaksAfterWriting = true;
        var p = new Proposal { Tool = "add_item", Args = "{}", Danger = "routine", State = "approved", Gone = true };
        world.Proposals[p.Id] = p;
        await env.Svc<McpApprovalStore>().AddAsync(p.Id, s.S.Client, s.S.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
        await env.Exec("update mcp_approvals set state = 'gone', told_gone = true");
        var worker = env.Svc<ApprovalWorker>();
        await worker.RunOnceAsync(TestContext.Current.CancellationToken); await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Single(world.Written); Assert.Equal("unclear", p.EndCode); Assert.Equal(1, p.Ends);
        Assert.Contains("approval_unclear", await env.Kit.Data.QueryAsync("select result from mcp_calls", r => r.GetString(0), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Rekeying_and_unblocking_work_only_for_the_clients_own_person_and_an_administrator_may_still_block_and_delete()
    {
        await using var s = new Disposing(await StartAsync()); var env = s.S.Env;
        var id = s.S.Client.Id;
        await env.Ok(env.Svc<BlockMcpClient>(), id);
        var (_, token) = await env.Kit.AddPersonAsync("admin2", Roles.Admin);
        await env.Exec("update sessions set confirmed_at = now()");
        var mine = env.Admin; env.Admin = token;                                                       // now another administrator acts
        try
        {
            Assert.False((await env.Run(env.Svc<UnblockMcpClient>(), id)).Ok);                         // not their client
            Assert.False((await env.Run(env.Svc<RekeyMcpClient>(), id)).Ok);
            Assert.False(await env.Kit.Data.ScalarAsync<bool>("select active from mcp_clients", TestContext.Current.CancellationToken));
            Assert.True((await env.Run(env.Svc<BlockMcpClient>(), id)).Ok);                            // narrowing is for any administrator
            env.Admin = mine;
            Assert.True((await env.Run(env.Svc<UnblockMcpClient>(), id)).Ok);                          // the own person loosens and re-keys
            Assert.True((await env.Run(env.Svc<RekeyMcpClient>(), id)).Ok);
            env.Admin = token;
            Assert.True((await env.Run(env.Svc<DeleteMcpClient>(), id)).Ok);                           // and any administrator may delete
        }
        finally { env.Admin = mine; }
    }

    [Fact]
    public async Task A_client_with_no_person_set_gets_no_tools_of_apps_even_when_one_person_is_linked()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        await env.Exec("update mcp_clients set user_id = null");                                       // a client of before: nothing guesses its person
        Assert.DoesNotContain(ToolNames(await J(await Rpc(s.S, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""))), n => n.StartsWith("notes_"));
        Assert.Equal("not_permitted", (await J(await Rpc(s.S, CallJson("notes_read_items", "{}")))).GetProperty("error").GetProperty("data").GetProperty("code").GetString());
        Assert.Empty(world.App);
    }

    // ---------------------------------------------------------------- chats (the MCP session)

    private static Task<HttpResponseMessage> RpcIn(Setup s, string? session, string json, string? key = null, HttpMethod? method = null)
    {
        var req = new HttpRequestMessage(method ?? HttpMethod.Post, "/api/agents/v1");
        if (method != HttpMethod.Delete) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key ?? s.Key);
        if (session is not null) req.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
        return s.Env.Http.SendAsync(req, TestContext.Current.CancellationToken);
    }

    private const string Init = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""";

    private static async Task<string> NewChat(Setup s, string? key = null)
    {
        var init = await RpcIn(s, null, Init, key);
        Assert.Equal(HttpStatusCode.OK, init.StatusCode);
        return init.Headers.GetValues("Mcp-Session-Id").Single();
    }

    private static async Task<string> ErrorCode(HttpResponseMessage r) => (await J(r)).GetProperty("error").GetProperty("data").GetProperty("code").GetString()!;

    [Fact]
    public async Task Initialize_gives_a_session_id_and_only_its_hash_is_stored_and_a_derived_chat_id_goes_to_JulOS_for_statement_and_proposal()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var session = await NewChat(s.S);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", session);                                           // 32 bytes, base64url, no padding
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_chats where encode(hash, 'escape') = $1", session));
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_chats where hash = sha256($1::bytea)", Encoding.UTF8.GetBytes(session)));

        Assert.False((await J(await RpcIn(s.S, session, CallJson("notes_read_items", "{}")))).GetProperty("result").GetProperty("isError").GetBoolean());
        var call = RpcIn(s.S, session, CallJson("notes_add_item", """{"title":"x"}"""));
        var p = await world.NextProposalAsync(); world.Decide(p.Id, "approved"); await call;

        var chat = McpRules.ChatId(session);
        Assert.Equal(32, chat.Length); Assert.Matches("^[A-Za-z0-9_-]{32}$", chat); Assert.DoesNotContain(chat, session);
        var bodies = world.Julos.Where(c => c.Path.EndsWith("/statement") || c.Path.EndsWith("/proposals")).Select(c => JsonDocument.Parse(c.Body).RootElement).ToList();
        Assert.Contains(bodies, b => b.TryGetProperty("danger", out _));                          // a proposal
        Assert.All(bodies, b => Assert.Equal(chat, b.GetProperty("chat").GetString()));
        Assert.DoesNotContain(world.Julos, c => c.Body.Contains(session));                        // the secret id never leaves
        Assert.Empty(await env.Kit.Data.QueryAsync("select tool from mcp_calls where tool like '%' || $1 || '%'", r => r.GetString(0), TestContext.Current.CancellationToken, chat));
        AssertNoModeChosen(world);
    }

    private static async Task<string[]> ChatEnds(World world, int count)
    {
        for (var i = 0; i < 300 && world.Julos.Count(c => c.Path.EndsWith("/chats/end")) < count; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        return [.. world.Julos.Where(c => c.Path.EndsWith("/chats/end")).Select(c => JsonDocument.Parse(c.Body).RootElement.GetProperty("chat").GetString()!)];
    }

    [Fact]
    public async Task DELETE_of_a_session_tells_JulOS_the_chat_ended_and_a_failure_changes_nothing()
    {
        await using var s = new Disposing(await StartAsync()); var world = s.S.World;
        var session = await NewChat(s.S);
        world.ChatEndFails = true;
        Assert.Equal(HttpStatusCode.NoContent, (await RpcIn(s.S, session, "", null, HttpMethod.Delete)).StatusCode);          // JulOS fails: still 204
        Assert.Equal([McpRules.ChatId(session)], await ChatEnds(world, 1));
        var call = world.Julos.Single(c => c.Path.EndsWith("/chats/end"));
        Assert.Equal("Bearer " + JulosKey, call.Auth); Assert.Equal(s.S.Client.Id.ToString(), call.Client);
        Assert.DoesNotContain(session, call.Body);
    }

    [Theory]
    [InlineData("block")]
    [InlineData("rekey")]
    [InlineData("delete")]
    public async Task Blocking_re_keying_or_deleting_a_client_tells_JulOS_every_open_chat_ended_even_when_JulOS_fails(string what)
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var one = await NewChat(s.S); var two = await NewChat(s.S); var gone = await NewChat(s.S);
        Assert.Equal(HttpStatusCode.NoContent, (await RpcIn(s.S, gone, "", null, HttpMethod.Delete)).StatusCode);
        await ChatEnds(world, 1);
        world.ChatEndFails = true;
        var id = s.S.Client.Id;
        switch (what)
        {
            case "block": { var r = await env.Run(env.Svc<BlockMcpClient>(), id); Assert.True(r.Ok); await env.Svc<McpChatEnds>().TellAsync(r.Value); break; }          // the caller tells JulOS after the commit
            case "rekey": { var r = await env.Run(env.Svc<RekeyMcpClient>(), id); Assert.True(r.Ok); await env.Svc<McpChatEnds>().TellAsync(r.Value.Ended); break; }
            default: { var r = await env.Run(env.Svc<DeleteMcpClient>(), id); Assert.True(r.Ok); await env.Svc<McpChatEnds>().TellAsync(r.Value); break; }
        }
        var ended = await ChatEnds(world, 3);
        Assert.Equal(new[] { McpRules.ChatId(gone), McpRules.ChatId(one), McpRules.ChatId(two) }.Order(), ended.Order());
    }

    [Fact]
    public async Task A_block_that_did_not_commit_tells_JulOS_nothing_and_a_committed_one_tells_exactly_its_own_chats()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var one = await NewChat(s.S); var two = await NewChat(s.S);
        var (_, bob) = await env.Kit.AddPersonAsync("bob", "owner");

        // somebody else's agent: refused, nothing changed, so nothing is returned to tell (no shared queue that could be flushed by another request)
        var refused = await McpTests.RunAs(env, bob, env.Svc<BlockMcpClient>(), s.S.Client.Id);
        Assert.Equal(ErrorKind.NotFound, refused.Error!.Kind);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(world.Julos, c => c.Path.EndsWith("/chats/end"));
        Assert.Equal(2L, await env.Scalar("select count(*) from mcp_chats where ended_at is null"));

        // a request of the owner that commits: its own chats, and only when its caller tells
        var done = await env.Run(env.Svc<BlockMcpClient>(), s.S.Client.Id);
        Assert.True(done.Ok);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(world.Julos, c => c.Path.EndsWith("/chats/end"));          // the service itself tells nobody
        await env.Svc<McpChatEnds>().TellAsync(done.Value);
        Assert.Equal(new[] { McpRules.ChatId(one), McpRules.ChatId(two) }.Order(), (await ChatEnds(world, 2)).Order());
    }

    /// <summary>A service run as the tool door runs it after the person's yes at JulOS (a caller of the hub, inside a request of the app): both tools are dangerous, so no token ever runs them.</summary>
    private static async Task<Result<McpEnded>> AsToolDoor(Env env, Service<Guid, McpEnded> service, Guid client, string sub = Person)
    {
        await using var scope = env.Kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        rs.SetClient(new ClientInfo("192.0.2.7", "test", "192.0.2.7"));
        // the caller the door makes of a statement JulOS signed with the person's yes
        var caller = await HubCallerReader.ReadAsync(rs.Sql, sub, HubCallerReader.HubAiApp, "test", approved: true, TestContext.Current.CancellationToken, hubIssuer: Julos);
        rs.UseCaller(caller!);
        var accessor = env.Svc<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext();
        try { return await rs.Run(service, client, TestContext.Current.CancellationToken); }
        finally { accessor.HttpContext = null; }
    }

    [Theory]
    [InlineData("block")]
    [InlineData("delete")]
    public async Task Blocking_or_deleting_a_client_through_the_tool_door_tells_JulOS_every_open_chat_ended_once_and_only_after_a_commit(string what)
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        var one = await NewChat(s.S); var two = await NewChat(s.S);
        var (bobId, _) = await env.Kit.AddPersonAsync("bob", "owner");
        await env.Exec("update users set hub_sub = 'hub-bob' where id = $1", bobId);          // a person who comes through JulOS
        Service<Guid, McpEnded> service = what == "block" ? env.Svc<BlockMcpClient>() : env.Svc<DeleteMcpClient>();

        var refused = await AsToolDoor(env, service, s.S.Client.Id, "hub-bob");          // somebody else's agent: nothing committed, nothing told
        Assert.Equal(ErrorKind.NotFound, refused.Error!.Kind);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(world.Julos, c => c.Path.EndsWith("/chats/end"));

        var done = await AsToolDoor(env, service, s.S.Client.Id);
        Assert.True(done.Ok, done.Error?.Code);
        Assert.Equal(new[] { McpRules.ChatId(one), McpRules.ChatId(two) }.Order(), (await ChatEnds(world, 2)).Order());
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(2, world.Julos.Count(c => c.Path.EndsWith("/chats/end")));          // each chat once
    }

    [Fact]
    public async Task Without_the_session_header_nothing_changes_and_no_chat_is_sent()
    {
        await using var s = new Disposing(await StartAsync()); var world = s.S.World;
        Assert.False((await J(await Rpc(s.S, CallJson("notes_read_items", "{}")))).GetProperty("result").GetProperty("isError").GetBoolean());
        var call = Rpc(s.S, CallJson("notes_add_item", """{"title":"x"}"""));
        var p = await world.NextProposalAsync(); world.Decide(p.Id, "approved"); await call;
        Assert.All(world.Julos.Where(c => c.Body.Length > 0 && c.Path != "/api/tools/v1"), c => Assert.False(JsonDocument.Parse(c.Body).RootElement.TryGetProperty("chat", out _)));
    }

    [Fact]
    public async Task A_session_of_another_client_an_ended_one_an_old_one_and_a_made_up_one_answer_404_session_unknown_and_DELETE_ends_a_chat()
    {
        await using var s = new Disposing(await StartAsync()); var env = s.S.Env;
        var other = await env.Run(env.Svc<CreateMcpClient>(), new NewMcpClient("Other", null)); Assert.True(other.Ok);
        var session = await NewChat(s.S);
        Assert.Equal(HttpStatusCode.OK, (await RpcIn(s.S, session, """{"jsonrpc":"2.0","id":2,"method":"ping"}""")).StatusCode);

        var foreign = await RpcIn(s.S, session, """{"jsonrpc":"2.0","id":2,"method":"ping"}""", other.Value.Key);          // another client's key with this chat
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode); Assert.Equal("session_unknown", await ErrorCode(foreign));
        Assert.Equal(HttpStatusCode.NotFound, (await RpcIn(s.S, session, "", other.Value.Key, HttpMethod.Delete)).StatusCode);   // and it cannot end it
        Assert.Equal(HttpStatusCode.NotFound, (await RpcIn(s.S, "made-up", """{"jsonrpc":"2.0","id":2,"method":"ping"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await RpcIn(s.S, "made-up", "", null, HttpMethod.Delete)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RpcIn(s.S, session, "", "ai_mcp_wrong", HttpMethod.Delete)).StatusCode);   // the key check comes first

        Assert.Equal(HttpStatusCode.NoContent, (await RpcIn(s.S, session, "", null, HttpMethod.Delete)).StatusCode);
        var ended = await RpcIn(s.S, session, """{"jsonrpc":"2.0","id":2,"method":"ping"}""");
        Assert.Equal(HttpStatusCode.NotFound, ended.StatusCode); Assert.Equal("session_unknown", await ErrorCode(ended));
        Assert.Equal(HttpStatusCode.NotFound, (await RpcIn(s.S, session, "", null, HttpMethod.Delete)).StatusCode);          // already ended

        var old = await NewChat(s.S);
        await env.Exec("update mcp_chats set created_at = now() - interval '25 hours' where hash = sha256($1::bytea)", Encoding.UTF8.GetBytes(old));
        var stale = await RpcIn(s.S, old, """{"jsonrpc":"2.0","id":2,"method":"ping"}""");
        Assert.Equal(HttpStatusCode.NotFound, stale.StatusCode); Assert.Equal("session_unknown", await ErrorCode(stale));

        await env.Exec("update mcp_chats set created_at = now() - interval '8 days'");               // pruned when the next chat is made
        await NewChat(s.S);
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_chats"));
    }

    [Fact]
    public async Task Blocking_rekeying_or_deleting_a_client_ends_its_chats()
    {
        await using var s = new Disposing(await StartAsync()); var env = s.S.Env;
        var a = await NewChat(s.S);
        await env.Ok(env.Svc<BlockMcpClient>(), s.S.Client.Id);
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_chats where ended_at is not null"));
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_chats where ended_at is null"));

        await env.Exec("update mcp_clients set active = true");
        var b = await NewChat(s.S);
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_chats where ended_at is null"));
        var key = await env.Run(env.Svc<RekeyMcpClient>(), s.S.Client.Id); Assert.True(key.Ok, key.Error?.Code);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_chats where ended_at is null"));
        var gone = await RpcIn(s.S, b, """{"jsonrpc":"2.0","id":2,"method":"ping"}""", key.Value.Key);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);

        await env.Exec("update mcp_chats set ended_at = null");
        await env.Ok(env.Svc<DeleteMcpClient>(), s.S.Client.Id);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_chats"));
        _ = a;
    }

    /// <summary>Makes <c>await using</c> work for a setup.</summary>
    // ---------------------------------------------------------------- the page of an agent: the apps it saw, its waiting requests, its owner

    private static async Task<List<(string Key, string State, int Tools)>> SeenApps(Env env) =>
        [.. await env.Kit.Data.QueryAsync("select app_key, state, tools from mcp_client_apps order by (app_key = 'julos') desc, app_key", r => (r.GetString(0), r.GetString(1), r.GetInt32(2)), TestContext.Current.CancellationToken)];

    [Fact]
    public async Task A_tool_list_records_what_the_agent_saw_of_each_app_as_of_that_list_and_never_breaks_the_list()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        const string list = """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""";
        await Rpc(s.S, list);          // JulOS has no list of apps here (it fails): its row says so
        Assert.Equal(("julos", "unreachable"), ((await SeenApps(env))[0].Key, (await SeenApps(env))[0].State));
        world.AppsList = AppsOf();          // an empty list of apps came: allowed (JulOS has no tools of its own)
        await Rpc(s.S, list);
        var seen = await SeenApps(env);
        Assert.Equal(2, seen.Count);
        Assert.Equal(("julos", "allowed"), (seen[0].Key, seen[0].State));
        Assert.Equal((Notes, "allowed", 4), seen[1]);                                                   // the four tools that fit; the two that did not are not counted
        world.Refused.Add(Notes);                                                                      // JulOS gives this agent no access to the app any more: hidden, and no tools
        await Rpc(s.S, list);
        Assert.Equal((Notes, "hidden", 0), (await SeenApps(env))[1]);
        world.Refused.Clear();
        await env.Exec("update users set hub_sub = null");                                              // no person who is linked: the apps are not asked and not named
        await Rpc(s.S, list);
        Assert.Equal(["julos"], (await SeenApps(env)).Select(a => a.Key));
        Assert.Equal("hidden", (await SeenApps(env))[0].State);                                         // JulOS gives an agent without a linked person nothing
        await env.Exec("drop table mcp_client_apps");                                                  // recording must never break the list
        var answer = await Rpc(s.S, list);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Contains(McpRules.ApprovalWaitTool, ToolNames(await J(answer)));
    }

    // ---------------------------------------------------------------- the apps of JulOS's list (no own connection)

    private const string ListJson = """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""";
    // the id of each app is the first label of its host, as JulOS's ids are (an address that is none: a made-up id), so the names stay those of the host; that the id wins is tested on its own
    private static string AppsOf(params string[] origins) => "{\"apps\":[" + string.Join(",", origins.Select((o, i) => "{\"app\":\"" + (Uri.TryCreate(o, UriKind.Absolute, out var u) ? u.Host.Split('.')[0] : "a" + i) + "\",\"name\":\"App " + i + "\",\"origin\":\"" + o + "\"}")) + "]}";

    [Fact]
    public async Task An_app_only_JulOS_names_is_listed_and_called_with_the_statement_alone_and_one_with_an_own_connection_keeps_its_key()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        world.AppsList = AppsOf(Docs, Notes);                                                          // Notes has its own connection too: the own one wins
        var names = ToolNames(await J(await Rpc(s.S, ListJson)));
        Assert.Contains("docs_read_items", names);
        Assert.Single(names, n => n == "notes_read_items");
        Assert.NotEmpty(world.DocsApp);
        Assert.All(world.DocsApp, c => Assert.Null(c.Auth));                                           // no Authorization header at all
        Assert.All(world.DocsApp, c => Assert.NotNull(c.Statement));
        Assert.Equal(world.DocsApp.Count, world.DocsApp.Select(c => c.Statement).Distinct().Count());   // a fresh statement for every request
        Assert.All(world.App, c => Assert.Equal("Bearer " + NotesKey, c.Auth));
        var asked = Assert.Single(world.Julos, c => c.Path == "/api/tools/v1/apps");                    // the list is asked once per tools/list, with the key and the headers of the client
        Assert.Equal(("GET", "Bearer " + JulosKey), (asked.Method, asked.Auth));
        Assert.NotNull(asked.Client);
        Assert.Equal(ChatRules.OutsideData("docs_read_items", """{"items":[]}"""), ResultText(await J(await Rpc(s.S, CallJson("docs_read_items", "{}")))));
        Assert.Equal(ChatRules.OutsideData("notes_read_items", """{"items":[]}"""), ResultText(await J(await Rpc(s.S, CallJson("notes_read_items", "{}")))));
        Assert.All(world.DocsApp, c => Assert.Null(c.Auth));
        Assert.All(world.App, c => Assert.Equal("Bearer " + NotesKey, c.Auth));
        var seen = await SeenApps(env);
        Assert.Contains((Docs, "allowed", 4), seen);                                                    // recorded like an own connection
        AssertNoModeChosen(world);
    }

    [Fact]
    public async Task An_app_of_the_list_JulOS_refuses_is_hidden_and_a_call_says_not_permitted_and_nothing_is_sent()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        world.AppsList = AppsOf(Docs);
        world.Refused.Add(Docs);
        Assert.DoesNotContain(ToolNames(await J(await Rpc(s.S, ListJson))), n => n.StartsWith("docs_"));
        Assert.Contains((Docs, "hidden", 0), await SeenApps(env));
        var call = await J(await Rpc(s.S, CallJson("docs_read_items", "{}")));
        Assert.Equal("not_permitted", call.GetProperty("error").GetProperty("data").GetProperty("code").GetString());
        Assert.Empty(world.DocsApp);
    }

    [Fact]
    public async Task A_bad_origin_in_the_list_is_dropped_and_never_called()
    {
        await using var s = new Disposing(await StartAsync()); var (env, world) = (s.S.Env, s.S.World);
        world.AppsList = AppsOf("http://docs.example", "https://Docs.Example", "https://docs.example/path", "https://user@docs.example", Julos, "ftp://docs.example", "nonsense");
        var names = ToolNames(await J(await Rpc(s.S, ListJson)));
        Assert.DoesNotContain(names, n => n.StartsWith("docs_") || n.StartsWith("julos_"));
        Assert.Empty(world.DocsApp);
        Assert.DoesNotContain(world.Calls, c => c.Host == "julos.example" && c.Path == "/api/mcp/v1");   // JulOS itself is no app
        Assert.Equal(["julos", Notes], (await SeenApps(env)).Select(a => a.Key));
        world.AppsList = AppsOf("http://docs.example", Docs);                                           // the good entry beside a bad one still works
        Assert.Contains("docs_read_items", ToolNames(await J(await Rpc(s.S, ListJson))));
    }

    [Fact]
    public async Task When_JulOS_cannot_give_the_list_the_own_connections_still_work()
    {
        await using var s = new Disposing(await StartAsync()); var world = s.S.World;
        world.AppsList = null;                                                                         // the list door fails
        Assert.Contains("notes_read_items", ToolNames(await J(await Rpc(s.S, ListJson))));
        Assert.Equal(ChatRules.OutsideData("notes_read_items", """{"items":[]}"""), ResultText(await J(await Rpc(s.S, CallJson("notes_read_items", "{}")))));
        world.AppsList = """{"nope":1}""";                                                            // an answer that is no list
        Assert.Contains("notes_read_items", ToolNames(await J(await Rpc(s.S, ListJson))));
        Assert.Empty(world.DocsApp);
    }

    private static async Task<Guid[]> ThreeRequests(Setup s)
    {
        var store = s.Env.Svc<McpApprovalStore>();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        foreach (var id in ids) await store.AddAsync(id, s.Client, s.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
        await s.Env.Exec("update mcp_approvals set state = 'gone' where id = $1", ids[1]);
        await s.Env.Exec("update mcp_approvals set state = 'taking' where id = $1", ids[2]);
        return ids;
    }

    [Fact]
    public async Task A_waiting_request_is_cancelled_by_the_own_person_or_an_administrator_never_by_another_person_and_never_while_it_runs()
    {
        await using var s = new Disposing(await StartAsync(timing: t => t.WorkerEvery = TimeSpan.FromHours(1)));          // the worker would end a cancelled request before the test looks at it var env = s.S.Env;
        var env = s.S.Env;
        var ids = await ThreeRequests(s.S);
        async Task<string> State(Guid id) => await env.Kit.Data.ScalarAsync<string>("select state from mcp_approvals where id = $1", TestContext.Current.CancellationToken, id) ?? "";
        var (other, otherToken) = await env.Kit.AddPersonAsync("other1", "owner");
        var (_, adminToken) = await env.Kit.AddPersonAsync("admin2", Roles.Admin);
        var mine = env.Admin;
        try
        {
            env.Admin = otherToken;                                                                    // somebody else's agent
            Assert.Equal("not_found", (await env.Run(env.Svc<CancelMcpApproval>(), ids[0])).Error!.Code);
            Assert.Equal("waiting", await State(ids[0]));
            env.Admin = mine;                                                                          // the own person
            Assert.True((await env.Run(env.Svc<CancelMcpApproval>(), ids[0])).Ok);
            Assert.NotEqual("waiting", await State(ids[0]));                                           // marked "cancel"; the notifier sends the worker at once, which ends it at JulOS and takes the row away
            Assert.Equal("not_found", (await env.Run(env.Svc<CancelMcpApproval>(), ids[0])).Error!.Code);          // nothing to cancel twice
            Assert.Equal("approval_running", (await env.Run(env.Svc<CancelMcpApproval>(), ids[2])).Error!.Code);   // being run: it cannot be stopped
            Assert.Equal("taking", await State(ids[2]));
            env.Admin = adminToken;                                                                    // any administrator, for a request whose agent is gone
            Assert.True((await env.Run(env.Svc<CancelMcpApproval>(), ids[1])).Ok);
            Assert.NotEqual("gone", await State(ids[1]));
            Assert.Equal("not_found", (await env.Run(env.Svc<CancelMcpApproval>(), Guid.NewGuid())).Error!.Code);
            await env.Exec("update mcp_clients set user_id = $1", other);                           // and the owner of the agent, who is no administrator
            var again = Guid.NewGuid();
            await env.Svc<McpApprovalStore>().AddAsync(again, s.S.Client, s.S.Client.UserId!.Value, Notes, "add_item", TestContext.Current.CancellationToken);
            env.Admin = otherToken;
            Assert.True((await env.Run(env.Svc<CancelMcpApproval>(), again)).Ok);
        }
        finally { env.Admin = mine; }
        Assert.Equal(0, await env.Scalar("select count(*) from mcp_approvals where state in ('waiting', 'gone')"));          // none is left open; the one that runs stays
        Assert.Equal("taking", await State(ids[2]));
    }

    [Fact]
    public async Task The_page_reads_of_an_agent_show_owner_apps_and_open_requests_and_the_list_counts_them_in_one_read()
    {
        await using var s = new Disposing(await StartAsync(timing: t => t.WorkerEvery = TimeSpan.FromHours(1))); var env = s.S.Env;
        await Rpc(s.S, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        await ThreeRequests(s.S);
        var view = await env.Run(env.Svc<ReadMcpClient>(), s.S.Client.Id);
        Assert.True(view.Ok, view.Error?.Code);
        Assert.Equal(["julos", Notes], view.Value.Apps.Select(a => a.Key));
        Assert.Equal(3, view.Value.Waiting.Count);
        Assert.Equal(["Notes"], view.Value.Waiting.Select(w => w.App).Distinct());                       // the name of the app, not its origin
        Assert.NotNull(view.Value.Owner);
        var all = await env.Run(env.Svc<ReadMcp>(), new McpListRequest());
        var row = Assert.Single(all.Value.Clients);
        Assert.Equal(3, row.Waiting); Assert.Equal(2, row.Apps.Count); Assert.Equal(view.Value.Owner, row.Owner);
    }

    [Fact]
    public async Task The_list_of_agents_is_a_page_by_name_with_a_cursor_and_filters_in_the_query()
    {
        await using var s = new Disposing(await StartAsync()); var env = s.S.Env;
        await env.Exec("insert into mcp_clients (name, key_hash, key_hint, user_id, active) select 'Agent ' || lpad(g::text, 2, '0'), sha256(('k' || g)::bytea), 'abcd', null, g <> 3 from generate_series(1, 20) g");
        var first = (await env.Run(env.Svc<ReadMcp>(), new McpListRequest())).Value;
        Assert.Equal(ReadMcp.PageSize, first.Clients.Count); Assert.NotNull(first.Next);
        var second = (await env.Run(env.Svc<ReadMcp>(), new McpListRequest(first.Next!))).Value;
        Assert.Equal(6, second.Clients.Count); Assert.Null(second.Next);                                   // 21 agents in all
        Assert.Empty(first.Clients.Select(c => c.Client.Id).Intersect(second.Clients.Select(c => c.Client.Id)));
        Assert.Equal(["Agent 03"], (await env.Run(env.Svc<ReadMcp>(), new McpListRequest("", "blocked"))).Value.Clients.Select(c => c.Client.Name));
        Assert.Equal(ReadMcp.PageSize, (await env.Run(env.Svc<ReadMcp>(), new McpListRequest("", "noowner"))).Value.Clients.Count);          // the filter holds in the query: a full page of the 20 without an owner
    }

    [Fact]
    public async Task The_choice_of_an_owner_lists_only_active_people_linked_to_the_hub_for_administrators_and_only_for_an_agent_without_one()
    {
        await using var s = new Disposing(await StartAsync()); var env = s.S.Env;
        var id = s.S.Client.Id;
        Assert.Equal("not_found", (await env.Run(env.Svc<ReadMcpOwnerChoice>(), id)).Error!.Code);        // it has an owner already: it is never moved
        await env.Exec("update mcp_clients set user_id = null");
        var (unlinked, _) = await env.Kit.AddPersonAsync("nolink1", Roles.Admin);
        var (blocked, _) = await env.Kit.AddPersonAsync("blocked1", Roles.Admin);
        await env.Exec("update users set hub_sub = '6f1c1c8e-7a53-4e4f-9d46-000000000001' where id = $1", blocked);
        await env.Exec("update users set state = 'blocked' where id = $1", blocked);
        var (_, ownerToken) = await env.Kit.AddPersonAsync("owner2", "owner");
        var choice = await env.Run(env.Svc<ReadMcpOwnerChoice>(), id);
        Assert.True(choice.Ok, choice.Error?.Code);
        var names = choice.Value.People.Select(p => p.Name).ToArray();
        Assert.DoesNotContain("nolink1", names); Assert.DoesNotContain("blocked1", names);
        Assert.Single(names);                                                                          // the signed-in administrator is linked
        _ = unlinked;
        var mine = env.Admin; env.Admin = ownerToken;
        try { Assert.False((await env.Run(env.Svc<ReadMcpOwnerChoice>(), id)).Ok); }                     // not an administrator
        finally { env.Admin = mine; }
    }

    private sealed class Disposing(Setup s) : IAsyncDisposable
    {
        public Setup S { get; } = s;
        public ValueTask DisposeAsync() => S.Env.DisposeAsync();
    }
}
