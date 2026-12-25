using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ai.Integrations;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>
/// The role "member": a person who has their own chat, memory, daily note and personal settings and is refused everywhere else. The pages, services and tools are read from the assembly, so a new one is caught by itself: what a member may
/// reach is written here as explicit lists, and adding to them is a decision.
/// </summary>
public sealed partial class MemberRoleTests
{
    private const string Member = "member";

    /// <summary>Every page and part of the app a member may open. A new page that needs only <c>ai.chat</c> (or a session) fails here until somebody adds it.</summary>
    private static readonly string[] MemberRoutes =
    [
        "/",
        "/chat", "/chat/new", "/chat/{id:guid}", "/chat/{id:guid}/delete", "/chat/{id:guid}/rename", "/chat/{id:guid}/star", "/chat/{id:guid}/turn/{after:guid}", "/chat/{id:guid}/undo",
        "/chat/{id:guid}/memory/{message:guid}/keep", "/chat/{id:guid}/memory/{message:guid}/no", "/chat/{id:guid}/memory/{message:guid}/undo",
        "/daily", "/daily/{id:guid}/chat",
        "/memory", "/memory/clear", "/memory/new", "/memory/restore", "/memory/{id:guid}/delete", "/memory/{id:guid}/revert", "/memory/{id:guid}/undo",
        "/settings",
        "/suggestions/{id:guid}/no", "/suggestions/{id:guid}/run",
    ];

    /// <summary>Every service of the app a member may run.</summary>
    private static readonly string[] MemberServices =
    [
        "AddMemory", "ClearMemory", "ContinueDailyNoteInChat", "CreateChat", "DeclineMemoryProposal", "DeclineSuggestion", "DeleteChat", "DeleteMemory", "EditMemory", "ExportMemory",
        "ReadChat", "ReadChatAfter", "ReadChatModels", "ReadChatTitle", "ReadChats", "ReadDailyNoteSettings", "ReadDailyNoteToday", "ReadMemory", "RenameChat", "RestoreAllMemory", "RestoreChat", "RestoreMemory",
        "RevertMemory", "RunChatTurn", "RunSuggestion", "SaveDailyNote", "SaveMemoryProposal", "SetMemoryUse", "SetModelFavorite", "StreamChatTurn", "UndoMemoryProposal",
    ];

    /// <summary>Every tool the tool door lists for a member; <c>read_person_settings</c> is the base's own, for every signed-in person.</summary>
    private static readonly string[] MemberTools =
    [
        "add_memory", "clear_memory", "create_chat", "delete_chat", "delete_memory", "edit_memory", "read_chat", "read_chat_models", "read_chats", "read_daily_note_settings", "read_daily_note_today", "read_memory",
        "read_person_settings", "rename_chat", "restore_all_memory", "restore_chat", "restore_memory", "revert_memory", "save_daily_note", "set_memory_use",
    ];

    [GeneratedRegex(@"name=""_token""\s+value=""([^""]+)""")]
    private static partial Regex TokenField();

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex RouteValue();

    /// <summary>A link or a form target that leads to a page a member may not open.</summary>
    [GeneratedRegex(@"(?:href|action|formaction)=""/(?:providers|models|usage|apps|mcp|people|settings/ai-models|settings/installation|settings/connections)[""/?#]")]
    private static partial Regex ForbiddenLink();

    private sealed record Route(Type Type, string Path, string Permission, bool PostOnly)
    {
        /// <summary>The route with a made-up value in every place of it.</summary>
        public string Address => RouteValue().Replace(Path.Replace("{id}", "openai"), _ => Guid.NewGuid().ToString());

        public bool Writes => Type.GetMethod("Post", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) is not null;
    }

    private static List<Route> Routes() =>
    [
        .. typeof(AiHost).Assembly.GetTypes().SelectMany(t => t.GetCustomAttributes<PageAttribute>().Select(p => new Route(t, p.Route, p.Permission, p.PostOnly))),
        .. typeof(AiHost).Assembly.GetTypes().SelectMany(t => t.GetCustomAttributes<PartAttribute>().Select(p => new Route(t, p.Route, p.Permission, false))),
    ];

    private static bool OpenToMember(string permission) => permission is "ai.chat" or Permissions.Session;

    private static async Task<HttpResponseMessage> Get(AppKit kit, string url, string session) => await kit.Client.SendAsync(kit.Get(url, session), TestContext.Current.CancellationToken);

    private static async Task<string> Html(HttpResponseMessage r) => await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

    /// <summary>The form token of a session, from a page every person has a form on.</summary>
    private static async Task<string> FormToken(AppKit kit, string session)
    {
        var m = TokenField().Match(await Html(await Get(kit, "/chat/new", session)));
        Assert.True(m.Success, "no form token");
        return m.Groups[1].Value;
    }

    private static async Task<HttpResponseMessage> Post(AppKit kit, string url, string session, string token, params (string Name, string Value)[] fields)
    {
        var request = kit.Get(url, session);
        request.Method = HttpMethod.Post;
        request.Content = new FormUrlEncodedContent(fields.Append((Name: "_token", Value: token)).Select(f => new KeyValuePair<string, string>(f.Name, f.Value)));
        request.Headers.Add("Origin", "http://localhost");
        return await kit.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>The whole database as text, without the sessions (a request renews its own).</summary>
    private static async Task<string> Stored(Env env) => string.Join('\n', (await env.DumpAsync()).Split('\n').Where(l => !l.StartsWith("sessions:", StringComparison.Ordinal)).Order(StringComparer.Ordinal));

    [Fact]
    public async Task Every_page_and_part_refuses_a_member_except_the_listed_ones()
    {
        await using var env = await Start();
        var (_, session) = await env.Kit.AddPersonAsync("member-pages", Member);
        var token = await FormToken(env.Kit, session);
        var routes = Routes();
        Assert.True(routes.Count > 30, "the pages were not found");

        var open = new List<string>();
        foreach (var route in routes)
        {
            var response = route.PostOnly ? await Post(env.Kit, route.Address, session, token) : await Get(env.Kit, route.Address, session);
            if (response.StatusCode != HttpStatusCode.Forbidden) open.Add(route.Path);
            Assert.True(OpenToMember(route.Permission) == (response.StatusCode != HttpStatusCode.Forbidden), $"{route.Path} ({route.Permission}) answered a member {(int)response.StatusCode}");
        }
        Assert.Equal(MemberRoutes.Order(StringComparer.Ordinal), open.Order(StringComparer.Ordinal));
        Assert.Equal(HttpStatusCode.OK, (await Get(env.Kit, "/memory/download", session)).StatusCode);          // the one address of the app that is no page and takes a session
    }

    [Fact]
    public async Task A_member_cannot_post_to_any_page_that_changes_the_app_and_nothing_changes()
    {
        await using var env = await Start();
        var (_, session) = await env.Kit.AddPersonAsync("member-posts", Member);
        var (app, _) = await env.NewApp("Notes");
        await env.Ok(env.Svc<EnableMcp>(), default);
        var agent = (await env.Run(env.Svc<CreateMcpClient>(), new NewMcpClient("Claude Code", null))).Value.Id;
        var token = await FormToken(env.Kit, session);
        var control = await Post(env.Kit, "/chat", session, token);          // the token is right: what follows is refused for the permission alone
        Assert.Equal(HttpStatusCode.SeeOther, control.StatusCode);

        // the forms of every page that changes something a member may not: a new such page fails here until its form is written down
        var forms = new Dictionary<string, (string Address, (string, string)[][] Forms)>
        {
            ["/settings/ai-models"] = ("/settings/ai-models", [[("do", "ai"), ("enabled", "0")], [("do", "settings"), ("model", ""), ("reserve", "0")], [("do", "mcp"), ("enabled", "0")]]),
            ["/providers/{id}"] = ("/providers/openai", [[("do", "switch"), ("enabled", "0")], [("do", "test")], [("do", "key-clear")]]),
            ["/models"] = ("/models", [[("model", "fake/echo"), ("on", "1")]]),
            ["/usage"] = ("/usage", [[("day", "1"), ("month", "1")]]),
            ["/apps/new"] = ("/apps/new", [[("name", "Mine"), ("allowed", "fake")]]),
            ["/apps/{id:guid}"] = ($"/apps/{app}", [[("do", "block")], [("do", "key")], [("do", "preset"), ("preset", "save")], [("do", "provider"), ("provider", "fake"), ("on", "1")], [("do", "mode"), ("mode", "room")]]),
            ["/apps/{id:guid}/models/{provider}"] = ($"/apps/{app}/models/fake", [[("do", "add"), ("model", "fake/echo")], [("do", "remove"), ("model", "fake/echo")]]),
            ["/apps/{id:guid}/task/{key}"] = ($"/apps/{app}/task/notes.summary", [[("model", "fake/echo")]]),
            ["/apps/{id:guid}/delete"] = ($"/apps/{app}/delete", [[]]),
            ["/mcp"] = ("/mcp", [[("do", "connect"), ("granter", "https://julos.example")]]),
            ["/mcp/new"] = ("/mcp/new", [[("name", "Mine")]]),
            ["/mcp/{id:guid}"] = ($"/mcp/{agent}", [[("do", "block")], [("do", "key")]]),
            ["/mcp/{id:guid}/delete"] = ($"/mcp/{agent}/delete", [[]]),
            ["/mcp/{id:guid}/owner"] = ($"/mcp/{agent}/owner", [[("user", Guid.NewGuid().ToString())]]),
        };
        var writing = Routes().Where(r => r.Writes && r.Permission != "ai.chat").Select(r => r.Path).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(forms.Keys.Order(StringComparer.Ordinal), writing);

        var before = await Stored(env);
        foreach (var (route, (address, each)) in forms)
            foreach (var fields in each)
                Assert.True((await Post(env.Kit, address, session, token, fields)).StatusCode == HttpStatusCode.Forbidden, $"{route} took a post of a member");
        Assert.Equal(before, await Stored(env));
    }

    [Fact]
    public async Task A_member_may_run_exactly_the_listed_services()
    {
        await using var env = await Start();
        var (_, session) = await env.Kit.AddPersonAsync("member-services", Member);
        var services = env.Kit.App.Services.GetServices<IService>().Where(s => s.GetType().Assembly == typeof(AiHost).Assembly).ToList();
        Assert.Equal(typeof(AiHost).Assembly.GetTypes().Where(t => !t.IsAbstract && typeof(IService).IsAssignableFrom(t)).Select(t => t.Name).Order(StringComparer.Ordinal), services.Select(s => s.GetType().Name).Order(StringComparer.Ordinal));

        await using var scope = env.Kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        request.Enter();
        request.SetClient(new ClientInfo("192.0.2.7", "test", "192.0.2.7"));
        await request.ResolveCallerAsync(session, TestContext.Current.CancellationToken);
        // a door service has no permission and no session reaches it: it is guarded by the key of its door
        var allowed = services.Where(s => s.Info.Area is Area.Public || s.Info.Area is Area.User or Area.Admin && request.Allows(s.Info.Permission)).Select(s => s.GetType().Name);
        Assert.Equal(MemberServices.Order(StringComparer.Ordinal), allowed.Order(StringComparer.Ordinal));
        Assert.Equal(ErrorKind.Forbidden, (await request.Run(env.Svc<ReadAiOverview>(), default, TestContext.Current.CancellationToken)).Error!.Kind);
    }

    [Fact]
    public async Task Through_the_tool_door_a_member_has_exactly_the_listed_tools_and_every_other_one_is_refused_even_when_freed()
    {
        await using var env = await Start();
        var (_, adminToken) = await OwnToolsTests.Person(env, "tools-admin", role: Roles.Admin);
        var (member, token) = await OwnToolsTests.Person(env, "tools-member", role: Member);

        var listed = (await OwnToolsTests.ListAll(env, token)).Keys.ToList();
        Assert.Equal(MemberTools.Order(StringComparer.Ordinal), listed.Order(StringComparer.Ordinal));

        var own = typeof(AiHost).Assembly.GetTypes().Where(t => !t.IsAbstract && typeof(IService).IsAssignableFrom(t) && ToolMarks.IsTool(t)).Select(ToolMarks.Name).ToList();
        var others = own.Except(MemberTools).ToList();
        Assert.True(others.Count > 20, "the tools were not found");
        Assert.Subset((await OwnToolsTests.ListAll(env, adminToken)).Keys.ToHashSet(), others.ToHashSet());          // they are real tools: an administrator has them
        foreach (var tool in others) await env.Exec("insert into freed_tools (user_id, tool, mode, freed_at) values ($1, $2, 'free', now())", member, tool);
        foreach (var tool in others)
        {
            var (failed, text) = await OwnToolsTests.Call(env, token, tool);
            Assert.True(failed && text.Contains("forbidden", StringComparison.Ordinal), $"{tool}: {text}");
        }
    }

    [Fact]
    public async Task A_member_cannot_read_rename_or_delete_a_chat_a_memory_line_or_a_daily_note_of_another_member()
    {
        await using var env = await Start();
        var (a, sessionA) = await env.Kit.AddPersonAsync("member-a", Member);
        var (_, sessionB) = await env.Kit.AddPersonAsync("member-b", Member);
        var (_, tokenOfB) = await OwnToolsTests.Person(env, "member-c", role: Member);
        var chat = Guid.NewGuid();
        var line = Guid.NewGuid();
        await env.Exec("insert into chat_conversations (id, user_id, title) values ($1, $2, 'Secret plans')", chat, a);
        await env.Exec("insert into memories (id, user_id, kind, text) values ($1, $2, 'fact', 'Keeps bees')", line, a);
        await env.Exec("insert into daily_note_prefs (user_id, zone) values ($1, 'UTC')", a);
        var note = (await env.Svc<DailyNoteStore>().AddAsync(a, "morning", DateOnly.FromDateTime(DateTime.UtcNow), "Dentist at noon", 0, TestContext.Current.CancellationToken))!.Value;

        // the owner of the rows reads them
        Assert.Contains("Secret plans", await Html(await Get(env.Kit, "/chat/" + chat, sessionA)));
        Assert.Contains("Keeps bees", await Html(await Get(env.Kit, "/memory", sessionA)));
        Assert.Contains("Dentist at noon", await Html(await Get(env.Kit, "/", sessionA)));

        var token = await FormToken(env.Kit, sessionB);
        Assert.Equal(HttpStatusCode.NotFound, (await Get(env.Kit, "/chat/" + chat, sessionB)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Get(env.Kit, $"/chat/{chat}/turn/{Guid.NewGuid()}", sessionB)).StatusCode);
        Assert.DoesNotContain("Secret plans", await Html(await Get(env.Kit, "/chat", sessionB)));
        Assert.DoesNotContain("Keeps bees", await Html(await Get(env.Kit, "/memory", sessionB)));
        Assert.DoesNotContain("Keeps bees", await Html(await Get(env.Kit, "/memory/download", sessionB)));
        var home = await Get(env.Kit, "/", sessionB);
        Assert.Equal("/chat", home.Headers.Location?.OriginalString);
        await Post(env.Kit, $"/chat/{chat}/rename", sessionB, token, ("title", "Taken over"));
        await Post(env.Kit, $"/chat/{chat}/delete", sessionB, token);
        await Post(env.Kit, "/memory", sessionB, token, ("do", "save"), ("id", line.ToString()), ("text", "Taken over"));
        await Post(env.Kit, $"/memory/{line}/delete", sessionB, token);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(env.Kit, $"/daily/{note}/chat", sessionB, token, ("title", "Mine"))).StatusCode);

        foreach (var (tool, arguments) in new (string, object)[] { ("read_chat", new { id = chat }), ("rename_chat", new { id = chat, title = "Taken over" }), ("delete_chat", new { id = chat }),
                     ("read_chats", new { }), ("read_memory", new { }), ("edit_memory", new { id = line, text = "Taken over" }), ("delete_memory", new { id = line }), ("read_daily_note_today", new { }) })
        {
            var (_, text) = await OwnToolsTests.Call(env, tokenOfB, tool, arguments);
            Assert.DoesNotContain("Secret plans", text);
            Assert.DoesNotContain("Keeps bees", text);
            Assert.DoesNotContain("Dentist", text);
        }

        Assert.Equal(1L, await env.Scalar("select count(*) from chat_conversations where id = $1 and title = 'Secret plans' and deleted_at is null", chat));
        Assert.Equal(1L, await env.Scalar("select count(*) from memories where id = $1 and text = 'Keeps bees' and deleted_at is null", line));
        Assert.Equal(1L, await env.Scalar("select count(*) from daily_notes"));
        Assert.Equal(1L, await env.Scalar("select count(*) from chat_conversations"));
    }

    [Fact]
    public async Task Member_is_the_last_and_least_role_and_about_lists_it()
    {
        Assert.Equal([Roles.Admin, "owner", Member], AiHost.Options.Roles.Select(r => r.Key));
        Assert.Equal(Member, AiHost.Options.Roles.Last(r => r.Key != Roles.Admin).Key);          // what JulOS gives a new person
        Assert.Equal(Member, new AppRoles(AiHost.Options.Roles).Least.Key);
        await using var kit = await AppKit.StartAsync(background: false);
        var about = await Json(await kit.Client.GetAsync("/api/about", TestContext.Current.CancellationToken));
        Assert.Equal([Roles.Admin, "owner", Member], about.GetProperty("roles").EnumerateArray().Select(r => r.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task The_home_of_a_member_is_todays_note_and_nothing_of_the_overview_or_else_the_chat()
    {
        await using var env = await Start();
        var (member, session) = await env.Kit.AddPersonAsync("member-home", Member);
        var (_, owner) = await env.Kit.AddPersonAsync("owner-home", "owner");

        var empty = await Get(env.Kit, "/", session);
        Assert.Equal(HttpStatusCode.SeeOther, empty.StatusCode);
        Assert.Equal("/chat", empty.Headers.Location?.OriginalString);

        await env.Exec("insert into daily_note_prefs (user_id, zone) values ($1, 'UTC')", member);
        await env.Svc<DailyNoteStore>().AddAsync(member, "morning", DateOnly.FromDateTime(DateTime.UtcNow), "Dentist at noon", 0, TestContext.Current.CancellationToken);
        var response = await Get(env.Kit, "/", session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("calls=1,", response.Headers.GetValues("X-Base-Counts").Single());          // the note and nothing else is read
        var page = await Html(response);
        Assert.Contains("Dentist at noon", page);
        Assert.DoesNotMatch(ForbiddenLink(), page);

        // the words of the overview, as the owner's home has them (so the check below looks for the right ones)
        string[] keys = ["overview.sub", "overview.group.providers", "overview.group.users", "overview.group.julos", "overview.usage", "overview.tokens_today", "overview.apps_active", "overview.requests_waiting"];
        var texts = env.Svc<TextCatalog>();
        var words = keys.SelectMany(k => new[] { "de", "en" }.Select(l => WebUtility.HtmlEncode(Encoding.UTF8.GetString(texts.For(l).Get(k))))).ToList();
        var full = await Html(await Get(env.Kit, "/", owner));
        Assert.True(words.Count(full.Contains) >= keys.Length, "the owner's overview does not hold the words the test looks for");
        Assert.Matches(ForbiddenLink(), full);
        Assert.All(words, w => Assert.DoesNotContain(w, page));
    }

    [Fact]
    public async Task No_page_of_a_member_links_to_a_page_they_may_not_open()
    {
        // without the fake provider: the chat then says that no provider is on, which is where the link to the providers stands
        await using var kit = await AppKit.StartAsync(background: false);
        var (member, session) = await kit.AddPersonAsync("member-links", Member);
        var (owner, ownerSession) = await kit.AddPersonAsync("owner-links", "owner");
        var chat = Guid.NewGuid();
        var ownerChat = Guid.NewGuid();
        await Exec(kit, "insert into chat_conversations (id, user_id, title) values ($1, $2, 'Mine'), ($3, $4, 'Theirs')", chat, member, ownerChat, owner);
        foreach (var on in new[] { false, true })
        {
            await Exec(kit, "update ai_settings set enabled = $1", on);
            foreach (var url in new[] { "/chat", "/chat/new", "/chat/" + chat, $"/chat/{chat}/rename", "/memory", "/memory/new", "/memory/clear", "/daily", "/settings" })
            {
                var response = await Get(kit, url, session);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.DoesNotMatch(ForbiddenLink(), await Html(response));
            }
            // the chat says that the AI is off, without a way to a switch the member does not have
            if (!on) Assert.DoesNotContain(WebUtility.HtmlEncode(Encoding.UTF8.GetString(kit.App.Services.GetRequiredService<TextCatalog>().For("en").Get("chat.ai_off_link"))), await Html(await Get(kit, "/chat/" + chat, session)));
        }
        Assert.Contains("href=\"/providers\"", await Html(await Get(kit, "/chat/" + ownerChat, ownerSession)));          // the owner keeps the way to the providers
    }

    private static async Task Exec(AppKit kit, string sql, params object?[] args) => await Base.Data.Db.ExecAsync(kit.Data, sql, TestContext.Current.CancellationToken, args);

    /// <summary>JulOS as the worker asks it about a request that outlived its call: approved and gone. What is asked for is recorded; everything else goes to the fake of <see cref="McpTests"/>.</summary>
    private sealed class Approved(McpTests.FakeJulos other) : DelegatingHandler(other)
    {
        public readonly List<string> Steps = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var path = req.RequestUri!.AbsolutePath;
            if (!path.StartsWith("/api/tools/v1/proposals/", StringComparison.Ordinal)) return await base.SendAsync(req, ct);
            var last = path[(path.LastIndexOf('/') + 1)..];
            var step = Guid.TryParse(last, out _) ? "state" : last;
            Steps.Add(step == "end" ? "end " + JsonDocument.Parse(await req.Content!.ReadAsStringAsync(ct)).RootElement.GetProperty("code").GetString() : step);
            static HttpResponseMessage Say(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            return step switch
            {
                "state" => Say("""{"state":"approved","gone":true}"""),
                "values" => Say("""{"tool":"add_item","arguments":{}}"""),
                _ => new HttpResponseMessage(HttpStatusCode.NoContent),
            };
        }
    }

    [Fact]
    public async Task The_key_of_an_agent_works_only_while_its_person_may_write()
    {
        var (env, julos, client, key) = await McpTests.SetupAsync(); await using var _e = env;
        var (person, _) = await env.Kit.AddPersonAsync("agent-person", "owner");
        await env.Exec("update mcp_clients set user_id = $1 where id = $2", person, client);
        await env.Exec("update users set hub_sub = $1 where id = $2", "7a2d2d9f-8b64-4f5a-ae57-3a4b5c6d7e8f", person);

        const string init = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""";
        string[] calls =
        [
            init, McpTests.List, """{"jsonrpc":"2.0","id":2,"method":"ping"}""", """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"ai.approval_wait","arguments":{"minutes":1}}}""",
        ];
        async Task<(HttpStatusCode Status, string Body)> Ask(string json) { var r = await McpTests.Rpc(env, key, json); return (r.StatusCode, await Html(r)); }
        async Task<HttpResponseMessage> End(string chat)
        {
            var request = new HttpRequestMessage(HttpMethod.Delete, "/api/agents/v1");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            request.Headers.Add("Mcp-Session-Id", chat);
            return await env.Http.SendAsync(request, TestContext.Current.CancellationToken);
        }
        async Task Role(string role) => await env.Exec("update users set roles = array[$2] where id = $1", person, role);
        async Task<string> Works()
        {
            var first = await McpTests.Rpc(env, key, init);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await Ask(McpTests.List)).Status);
            return first.Headers.GetValues("Mcp-Session-Id").Single();
        }

        var chat = await Works();

        // how a blocked client is refused: the answer for a member's key is the same one
        await env.Exec("update mcp_clients set active = false where id = $1", client);
        var blocked = await Ask(McpTests.List);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.Status);
        Assert.Contains("client_blocked", blocked.Body);
        await env.Exec("update mcp_clients set active = true where id = $1", client);
        await env.Exec("delete from mcp_calls");

        await Role(Member);
        foreach (var call in calls) Assert.Equal(blocked, await Ask(call));
        Assert.Equal(HttpStatusCode.Forbidden, (await End(chat)).StatusCode);
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_calls"));          // the one history line of a refused client, at most once a minute
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_calls where client_name = 'Claude Code' and tool = '-' and result = 'client_blocked'"));

        await Role("owner");
        await Works();
        await env.Exec("update users set state = 'blocked' where id = $1", person);
        foreach (var call in calls) Assert.Equal(blocked, await Ask(call));
        await env.Exec("update users set state = 'active' where id = $1", person);
        await Works();

        // a request that waits while the person is a member is not run by the worker after the yes; the values are never asked for
        var waiting = new Approved(julos);
        env.Svc<ToolHttp>().Create = () => new HttpClient(waiting, disposeHandler: false);
        async Task<Guid> GoneRequest()
        {
            var id = Guid.NewGuid();
            await env.Exec("insert into mcp_approvals (id, client_id, client_name, user_id, app_origin, tool, state, told_gone) values ($1, $2, 'Claude Code', $3, $4, 'add_item', 'gone', true)", id, client, person, McpTests.FakeJulos.NotesOrigin);
            return id;
        }
        var worker = env.Svc<ApprovalWorker>();
        await Role(Member);
        var request = await GoneRequest();
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["state", "end client_blocked"], waiting.Steps);
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_outcomes where id = $1 and outcome = 'ended'", request));
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals"));

        // the same request of an owner is taken and run: the check above is the role's doing
        await Role("owner");
        waiting.Steps.Clear();
        await GoneRequest();
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Contains("values", waiting.Steps);

        // a client without a person is as before
        await Role(Member);
        await env.Exec("update mcp_clients set user_id = null where id = $1", client);
        await Works();
    }

    [Fact]
    public async Task The_chat_of_a_member_itself_is_not_stopped_by_the_rule_of_the_agent_keys()
    {
        var (env, _, _, _) = await McpTests.SetupAsync(); await using var _e = env;
        var (member, _) = await env.Kit.AddPersonAsync("member-chat", Member);
        await env.Exec("update users set hub_sub = $1 where id = $2", "8b3e3ea0-9c75-406b-bf68-4b5c6d7e8f90", member);
        var agent = await env.Svc<ChatToolbox>().ActiveAgentAsync(member, "member-chat", TestContext.Current.CancellationToken);
        Assert.NotNull(agent);
        Assert.NotNull(await env.Svc<McpRunGate>().CheckAsync(agent.Id, member, TestContext.Current.CancellationToken));          // a write the person allows in their own chat still runs
    }
}
