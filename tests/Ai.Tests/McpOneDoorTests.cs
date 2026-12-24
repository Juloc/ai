using System.Net;
using System.Text.RegularExpressions;
using Ai.Integrations;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>
/// One door to the apps, no hand steps (docs/MCP.md): the button that connects JulOS, the one-tap agent and its names, the key card that leads to JulOS, the state line of a connected JulOS and the notice of an agent that is not allowed yet.
/// The pages are asked through the real pipeline (token, origin, the button as the confirmation of a critical step).
/// </summary>
public sealed partial class McpOneDoorTests
{
    private const string Julos = "https://julos.example";

    [GeneratedRegex(@"name=""_token""\s+value=""([^""]+)""")]
    private static partial Regex TokenField();

    private static async Task<string> Html(Env env, string url, string? token = null)
    {
        var r = await env.Http.SendAsync(env.Kit.Get(url, token ?? env.Admin), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>A post of a form of /mcp as a browser makes it: the token of the session from a page, the own origin, the fields.</summary>
    private static async Task<HttpResponseMessage> Post(Env env, string url, string token, params (string, string)[] fields)
    {
        var m = TokenField().Match(await Html(env, "/mcp", env.Admin));
        Assert.True(m.Success);
        var request = env.Kit.Get(url, token);
        request.Method = HttpMethod.Post;
        request.Content = new FormUrlEncodedContent(fields.Append(("_token", m.Groups[1].Value)).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)));
        request.Headers.Add("Origin", "http://localhost");
        return await env.Http.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task Connect(Env env)
    {
        var admin = await env.Kit.Data.ScalarAsync<Guid>("select id from users limit 1", TestContext.Current.CancellationToken);
        await McpTests.SaveConnection(env, Julos, "JulOS", McpTests.JulosKey, [McpRules.JulosScope], admin);
        await McpTests.SetHub(env, Julos);
    }

    private static async Task<List<string>> Names(Env env) => [.. await env.Kit.Data.QueryAsync("select name from mcp_clients order by created_at, name", r => r.GetString(0), TestContext.Current.CancellationToken)];

    [Fact]
    public async Task The_one_tap_agent_takes_the_first_free_name_without_regard_to_case_and_shows_the_key_card()
    {
        await using var env = await Start();
        await env.Exec("update sessions set confirmed_at = now() - interval '1 day'");          // no fresh proof: making a key needs none
        var first = await Post(env, "/mcp/new", env.Admin, ("one", "1"));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var html = (await first.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Replace("<wbr>", "", StringComparison.Ordinal);          // where a long address may break (base's CopyText); it is not in the copied text
        Assert.Contains("ai_mcp_", html); Assert.Contains("claude mcp add --transport http ai http://localhost/api/agents/v1", html);
        var id = await env.Kit.Data.ScalarAsync<Guid>("select id from mcp_clients", TestContext.Current.CancellationToken);
        Assert.Contains($"href=\"/mcp/{id}\"", html);          // Done
        Assert.Equal(["Claude Code"], await Names(env));
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_clients where expires_at is null and user_id is not null"));
        Assert.DoesNotContain("approvals/clients", html);          // JulOS is not connected: nothing to allow there

        await Post(env, "/mcp/new", env.Admin, ("one", "1"));
        await env.Exec("update mcp_clients set name = 'CLAUDE CODE' where name = 'Claude Code'");          // taken in another case
        await Post(env, "/mcp/new", env.Admin, ("one", "1"));
        await env.Ok(env.Svc<CreateMcpClient>(), new NewMcpClient("claude code 4", null));
        await Post(env, "/mcp/new", env.Admin, ("one", "1"));
        Assert.Equal(["CLAUDE CODE", "Claude Code 2", "Claude Code 3", "claude code 4", "Claude Code 5"], (await Names(env)).OrderBy(x => x.ToLowerInvariant(), StringComparer.Ordinal).ToList());
        // the page itself offers the tap as a post button without fields and the named way as a quiet link
        var page = await Html(env, "/mcp");
        Assert.Contains("Agent verbinden", page); Assert.Contains("href=\"/mcp/new\"", page); Assert.DoesNotContain("name=\"one\"", page);          // the name is asked first (22 Dec)
    }

    [Fact]
    public async Task The_key_card_leads_to_JulOS_while_it_is_connected_for_the_one_tap_and_the_named_agent()
    {
        await using var env = await Start();
        await Connect(env);
        var tapped = await (await Post(env, "/mcp/new", env.Admin, ("one", "1"))).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains($"href=\"{Julos}/approvals/clients\"", tapped); Assert.Contains("Bei JulOS erlauben", tapped);
        Assert.DoesNotContain("target=\"_blank\"", tapped[tapped.IndexOf("Bei JulOS erlauben", StringComparison.Ordinal)..]);          // the same tab
        var named = await (await Post(env, "/mcp/new", env.Admin, ("name", "Mine"), ("expires", ""))).Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains($"href=\"{Julos}/approvals/clients\"", named);
        Assert.Equal(["Claude Code", "Mine"], (await Names(env)).Order().ToList());
    }

    [Fact]
    public async Task Making_a_key_needs_no_step_up_but_the_right_to_write_and_every_other_step_keeps_its_proof()
    {
        await using var env = await Start();
        Assert.Null(env.Svc<CreateMcpClient>().Info.StepUp);
        Assert.Equal("ai.write", env.Svc<CreateMcpClient>().Info.Permission);
        foreach (var s in new[] { env.Svc<UnblockMcpClient>().Info, env.Svc<RekeyMcpClient>().Info, env.Svc<EnableMcp>().Info, env.Svc<SetMcpClientPerson>().Info }) Assert.NotNull(s.StepUp);
        var (_, reader) = await env.Kit.AddPersonAsync("reader", "reader-role-without-write");
        Assert.False((await McpTests.RunAs(env, reader, env.Svc<CreateMcpClient>(), new NewMcpClient("Nope", null))).Ok);
        Assert.Empty(await Names(env));
        // and for the one tap: no right to the page, no agent
        var post = env.Kit.Get("/mcp/new", reader); post.Method = HttpMethod.Post; post.Content = new FormUrlEncodedContent([new("one", "1")]); post.Headers.Add("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.Forbidden, (await env.Http.SendAsync(post, TestContext.Current.CancellationToken)).StatusCode);
        Assert.Empty(await Names(env));
    }

    /// <summary>The rights the connect asked for, from the line the base wrote to its history when it started.</summary>
    private static async Task<string[]> AskedRights(Env env)
    {
        var detail = (await env.Kit.Data.QueryAsync("select detail from account_audit where event = 'connect.link.start' order by id desc", r => r.GetString(0), TestContext.Current.CancellationToken)).First();
        return [.. detail[(detail.IndexOf("want=", StringComparison.Ordinal) + 5)..].Split(',').Where(s => s != "report").Order(StringComparer.Ordinal)];
    }

    [Fact]
    public async Task The_button_connects_JulOS_with_exactly_signin_tools_and_aihost_and_the_hub_address_of_the_settings()
    {
        await using var env = await Start();
        await McpTests.SetHub(env, Julos);          // a hub in the settings, no connection yet
        var page = await Html(env, "/mcp");
        Assert.Contains("Mit JulOS verbinden", page); Assert.Contains("JulOS ist nicht verbunden", page);
        Assert.Contains("name=\"granter\" value=\"" + Julos + "\"", page);          // the address is the settings': no field to type
        Assert.DoesNotContain("type=\"text\" name=\"granter\"", page);
        Assert.Contains("name=\"_confirms\" value=\"connect.ask\"", page);          // the button is the confirmation of the base's critical step
        Assert.DoesNotContain("href=\"/settings/connect\"", page);

        var post = await Post(env, "/mcp", env.Admin, ("do", "connect"), ("granter", Julos), ("_confirms", "connect.ask"));
        var body = await post.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        Assert.Contains(Julos + "/connect?", body);          // goes on to JulOS's consent page
        Assert.Equal(["aihost", "signin", "tools"], await AskedRights(env));          // notify only for an app that sends hub messages (this one does not)
        Assert.Equal(1L, await env.Scalar("select count(*) from account_audit where event = 'connect.link.start'"));
    }

    [Fact]
    public async Task Without_a_hub_address_the_form_has_one_address_field_and_the_post_needs_the_right_to_write_and_the_confirmation()
    {
        await using var env = await Start();
        var page = await Html(env, "/mcp");
        Assert.Contains("name=\"granter\"", page); Assert.Contains("Mit JulOS verbinden", page);
        Assert.Single(Regex.Matches(page, "name=\"granter\""));
        // a post without the confirmation of the step does not start a connect
        var unconfirmed = await Post(env, "/mcp", env.Admin, ("do", "connect"), ("granter", Julos));
        Assert.DoesNotContain(Julos + "/connect?", await unconfirmed.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0L, await env.Scalar("select count(*) from account_audit where event = 'connect.link.start'"));
        // with it, the typed address is used
        var ok = await Post(env, "/mcp", env.Admin, ("do", "connect"), ("granter", Julos), ("_confirms", "connect.ask"));
        Assert.Contains(Julos + "/connect?", await ok.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["aihost", "signin", "tools"], await AskedRights(env));
        // a person without ai.write is refused, by the page and by the base's service
        var (_, reader) = await env.Kit.AddPersonAsync("reader", "reader-role-without-write");
        var refused = env.Kit.Get("/mcp", reader); refused.Method = HttpMethod.Post; refused.Content = new FormUrlEncodedContent([new("do", "connect"), new("granter", Julos)]); refused.Headers.Add("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.Forbidden, (await env.Http.SendAsync(refused, TestContext.Current.CancellationToken)).StatusCode);
        Assert.False((await McpTests.RunAs(env, reader, env.Svc<Base.Web.BeginConnectAsk>(), new Base.Web.ConnectStartInput(Julos, ConnectionKind.Hub, ["signin", "tools", "aihost"], "http://localhost"))).Ok);
        Assert.Equal(1L, await env.Scalar("select count(*) from account_audit where event = 'connect.link.start'"));
    }

    [Fact]
    public async Task The_hub_connect_of_the_base_page_offers_the_right_tools_with_its_text()
    {
        await using var env = await Start();
        var page = await Html(env, "/settings/connect");
        Assert.Contains("want_hub_tools", page); Assert.Contains("want_hub_aihost", page);
        Assert.Contains("Werkzeuge der Apps für die KI-Agenten", page);
    }

    private static async Task<Guid> Agent(Env env, string name) => (await env.Run(env.Svc<CreateMcpClient>(), new NewMcpClient(name, null))).Value.Id;

    private static Task Record(Env env, Guid client, string key, string name, string state, int tools, string ago) =>
        env.Exec("insert into mcp_client_apps (client_id, app_key, app_name, state, tools, seen_at) values ($1, $2, $3, $4, $5, now() - $6::interval)", client, key, name, state, tools, ago);

    [Fact]
    public async Task A_connected_JulOS_is_one_line_with_the_state_of_the_newest_tool_list_and_no_live_call()
    {
        await using var env = await Start();
        var julos = new McpTests.FakeJulos();
        env.Svc<ToolHttp>().Create = () => new HttpClient(julos, disposeHandler: false);
        await Connect(env);
        var a = await Agent(env, "A"); var b = await Agent(env, "B");
        var none = await Html(env, "/mcp");
        Assert.Contains("JulOS verbunden", none); Assert.Contains("seit", none); Assert.DoesNotContain("Mit JulOS verbinden", none);
        Assert.Contains("Noch hat kein Agent seine Werkzeuge aufgelistet", none);

        await Record(env, a, "julos", "JulOS", "allowed", 0, "2 hours"); await Record(env, a, "https://notes.example", "Notes", "allowed", 3, "2 hours"); await Record(env, a, "https://docs.example", "Docs", "hidden", 0, "2 hours");
        var ok = await Html(env, "/mcp");
        Assert.Contains("1 Apps erreicht", ok);          // the allowed apps of that agent's list
        // the newer lists of an agent without an owner and of a blocked agent are not what JulOS says: they do not count
        var ownerless = await Agent(env, "Ownerless"); var blocked = await Agent(env, "Blocked");
        await env.Exec("update mcp_clients set user_id = null where id = $1", ownerless); await env.Exec("update mcp_clients set active = false where id = $1", blocked);
        await Record(env, ownerless, "julos", "JulOS", "hidden", 0, "5 minutes"); await Record(env, blocked, "julos", "JulOS", "hidden", 0, "4 minutes");
        Assert.Contains("1 Apps erreicht", await Html(env, "/mcp"));
        await env.Exec("update mcp_client_apps set state = 'hidden' where client_id = $1 and app_key = 'julos'", a);
        await env.Exec("update mcp_clients set active = false where id = $1", a);
        Assert.Contains("Noch hat kein Agent seine Werkzeuge aufgelistet", await Html(env, "/mcp"));          // no agent that counts: the "no list yet" line
        await env.Exec("update mcp_clients set active = true where id = $1", a);
        await env.Exec("update mcp_client_apps set state = 'allowed' where client_id = $1 and app_key = 'julos'", a);
        // a newer list of another agent says JulOS refused: that is the state shown
        await Record(env, b, "julos", "JulOS", "hidden", 0, "1 hour");
        var refused = await Html(env, "/mcp");
        Assert.Contains("Zentrale › Werkzeuge", refused); Assert.DoesNotContain("Apps erreicht", refused);
        await Record(env, a, "x", "x", "allowed", 0, "0 seconds"); await env.Exec("update mcp_client_apps set state = 'unreachable', seen_at = now() where client_id = $1 and app_key = 'julos'", a);
        Assert.Contains("nicht erreichbar", await Html(env, "/mcp"));
        Assert.Empty(julos.Calls);          // the page asks nobody
    }

    [Fact]
    public void An_agent_needs_the_allowing_at_JulOS_when_it_has_a_hidden_row_and_no_allowed_app()
    {
        static McpClientApp App(string key, string state, int tools = 0) => new(key, key, state, tools, DateTimeOffset.UnixEpoch);
        Assert.False(McpClientAppStore.NeedsAllowAtJulos([], true));                                                                  // has not listed yet
        Assert.True(McpClientAppStore.NeedsAllowAtJulos([App("julos", "hidden")], true));                                              // JulOS refused the list
        Assert.True(McpClientAppStore.NeedsAllowAtJulos([App("julos", "allowed"), App("https://notes.example", "hidden")], true));    // only hidden apps
        Assert.True(McpClientAppStore.NeedsAllowAtJulos([App("julos", "allowed"), App("https://notes.example", "hidden"), App("https://docs.example", "unreachable")], true));
        Assert.False(McpClientAppStore.NeedsAllowAtJulos([App("julos", "allowed"), App("https://notes.example", "allowed", 3), App("https://docs.example", "hidden")], true));   // one is allowed
        Assert.False(McpClientAppStore.NeedsAllowAtJulos([App("julos", "allowed")], true));                                            // the list came with no apps: nothing to allow
        Assert.False(McpClientAppStore.NeedsAllowAtJulos([App("julos", "unreachable"), App("https://notes.example", "unreachable")], true));   // no answer is not a refusal
        Assert.False(McpClientAppStore.NeedsAllowAtJulos([App("julos", "hidden")], false));                                      // no owner: JulOS refuses it whatever the person allows
        Assert.False(McpClientAppStore.NeedsAllowAtJulos([App("julos", "allowed"), App("https://notes.example", "hidden")], false));
Assert.Equal("https://julos.example/approvals/clients", McpClientAppStore.AllowAddress("https://julos.example"));
        Assert.Equal("http://localhost:5000/approvals/clients", McpClientAppStore.AllowAddress("http://localhost:5000"));
        Assert.Null(McpClientAppStore.AllowAddress(null));
        Assert.Null(McpClientAppStore.AllowAddress("http://julos.example"));
        Assert.Null(McpClientAppStore.AllowAddress("https://julos.example/x"));
    }

    [Fact]
    public async Task The_page_of_an_agent_says_to_allow_it_at_JulOS_only_while_that_is_what_is_missing()
    {
        await using var env = await Start();
        var id = await Agent(env, "Claude Code");
        await Record(env, id, "julos", "JulOS", "hidden", 0, "1 hour");
        var notConnected = await Html(env, "/mcp/" + id);
        Assert.DoesNotContain("noch keine App frei", notConnected);          // no JulOS to allow at
        await Connect(env);
        var page = await Html(env, "/mcp/" + id);
        Assert.Contains("JulOS gibt diesem Agenten noch keine App frei. Erlaube es einmal bei JulOS.", page);
        Assert.Contains($"href=\"{Julos}/approvals/clients\"", page); Assert.Contains("Bei JulOS erlauben", page);
        await env.Exec("update mcp_clients set user_id = null where id = $1", id);
        Assert.DoesNotContain("noch keine App frei", await Html(env, "/mcp/" + id));          // no owner: the page asks for the owner first
        await env.Exec("update mcp_clients set user_id = (select id from users limit 1) where id = $1", id);
        await env.Exec("update mcp_client_apps set state = 'allowed' where client_id = $1", id);
        await Record(env, id, "https://notes.example", "Notes", "allowed", 2, "1 hour");
        Assert.DoesNotContain("noch keine App frei", await Html(env, "/mcp/" + id));
    }
}
