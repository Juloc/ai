using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Ai.Integrations;
using Base.Accounts;
using Base.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static Ai.Tests.AiGatewayTests;
using static Ai.Tests.McpTests;

namespace Ai.Tests;

/// <summary>The handover of the key for apps.manage to JulOS after a one-click install (docs/MCP.md): the worker step is driven directly, with the fake JulOS in memory; nothing waits.</summary>
public sealed class HubHandoverTests
{
    private const string Hub = "https://julos.example";

    private sealed class StubHub(string key) : IHubKeySource
    {
        public string Key { get; set; } = key;
        public Task<(string? Url, string? CallUrl, string? Key)> GetAsync(CancellationToken ct) => Task.FromResult<(string?, string?, string?)>((Hub, Hub, Key));
    }

    /// <summary>The hub as an install link leaves it: a connection of kind hub with the rights the hub granted and the hash of its key, and the address of this app.</summary>
    private static async Task LinkHub(Env env, StubHub stub, params string[] scopes)
    {
        var admin = await env.Kit.Data.ScalarAsync<Guid>("select id from users limit 1", TestContext.Current.CancellationToken);
        await using var tx = await Base.Data.SqlTx.BeginAsync(env.Kit.Data, TestContext.Current.CancellationToken);
        await env.Svc<AppConnectionStore>().SaveAsync(tx, Hub, ConnectionKind.Hub, "JulOS", Hub, null, scopes, null, null, null, null, ConnectRules.Hash(stub.Key), null, admin, TestContext.Current.CancellationToken);
        await tx.CommitAsync(TestContext.Current.CancellationToken);
        // the install link also sets the hub's address and switches it on (base HubGrantKeys requires both, decision 752)
        await env.Kit.Data.ScalarAsync<int>("""
            insert into instance_settings (key, value) values ('hub.url', to_jsonb($1::text)), ('hub.enabled', 'true'::jsonb)
            on conflict (key) do update set value = excluded.value returning 1
            """, TestContext.Current.CancellationToken, Hub);
    }

    private static async Task<(Env Env, FakeJulos Julos, StubHub Stub, HubHandoverWorker Worker)> SetupAsync(params string[] scopes)
    {
        var env = await Start();
        var julos = new FakeJulos();
        env.Svc<ToolHttp>().Create = () => new HttpClient(julos, disposeHandler: false);
        env.Svc<PasskeySite>().Apply("\"https://ai.example\"");          // the address the install link sets (kept in memory)
        var stub = new StubHub(HubKey);
        await LinkHub(env, stub, scopes.Length == 0 ? ["ai", "signin", "tools", "notify", "aihost"] : scopes);
        var worker = new HubHandoverWorker(new AppConnections(env.Svc<AppConnectionStore>(), stub), env.Svc<HubGrantKeys>(), env.Svc<HubHandoverStore>(), env.Svc<ToolHttp>(), TimeProvider.System, env.Svc<ILogger<HubHandoverWorker>>());
        return (env, julos, stub, worker);
    }

    private static async Task<HttpResponseMessage> Door(Env env, string key)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/system/apps") { Content = JsonContent.Create(new { name = "Handed", allowed = new[] { "fake" } }) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return await env.Http.SendAsync(req, TestContext.Current.CancellationToken);
    }

    private static string KeyOf(FakeJulos j) => JsonDocument.Parse(j.Calls.Last(c => c.Path == HubHandoverWorker.Path).Body).RootElement.GetProperty("key").GetString()!;

    [Fact]
    public async Task The_key_is_posted_once_with_the_hub_key_and_opens_this_apps_door_with_apps_manage()
    {
        var (env, julos, _, worker) = await SetupAsync(); await using var _e = env;
        Assert.Equal(HubHandoverWorker.Idle, await worker.StepAsync(TestContext.Current.CancellationToken));
        var call = Assert.Single(julos.Calls);
        Assert.Equal(("POST", HubHandoverWorker.Path, "Bearer " + HubKey), (call.Method, call.Path, call.Auth));
        var key = KeyOf(julos);
        var made = await Door(env, key);
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_apps where name = 'Handed'"));
        Assert.Equal(1L, await env.Scalar("select count(*) from hub_handover where state = 'done'"));
        Assert.Equal(0L, await env.Scalar($"select count(*) from hub_handover where position('{key}' in hub_origin || key_hash || state) > 0"));          // the key is kept nowhere here
        Assert.DoesNotContain(env.Log, l => l.Contains(key));

        await worker.StepAsync(TestContext.Current.CancellationToken);          // done for this link: nothing is posted again
        Assert.Single(julos.Calls);
    }

    [Fact]
    public async Task Nothing_is_posted_without_the_right_aihost()
    {
        var (env, julos, _, worker) = await SetupAsync("ai", "signin"); await using var _e = env;
        await worker.StepAsync(TestContext.Current.CancellationToken);
        Assert.Empty(julos.Calls);
    }

    [Fact]
    public async Task A_refusal_not_store_install_is_recorded_and_never_tried_again_for_this_link()
    {
        var (env, julos, stub, worker) = await SetupAsync(); await using var _e = env;
        julos.HandoverStatus = 403;
        await worker.StepAsync(TestContext.Current.CancellationToken);
        await worker.StepAsync(TestContext.Current.CancellationToken);
        Assert.Single(julos.Calls);
        Assert.Equal(1L, await env.Scalar("select count(*) from hub_handover where state = 'refused'"));
        Assert.Single(env.Log, l => l.Contains("not_store_install"));

        // a new link (a new hub key) is a new try
        julos.HandoverStatus = 204; stub.Key = HubKey + "-2";
        await LinkHub(env, stub, "ai", "aihost");
        await worker.StepAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, julos.Calls.Count(c => c.Path == HubHandoverWorker.Path && c.Auth == "Bearer " + HubKey + "-2") + 0);
    }

    [Fact]
    public async Task A_failure_tries_again_with_a_growing_wait_and_then_succeeds()
    {
        var (env, julos, _, worker) = await SetupAsync(); await using var _e = env;
        julos.HandoverStatus = 500;
        Assert.Equal(TimeSpan.FromMinutes(1), await worker.StepAsync(TestContext.Current.CancellationToken));
        Assert.Equal(TimeSpan.FromMinutes(2), await worker.StepAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0L, await env.Scalar("select count(*) from hub_handover"));
        julos.Down = true;
        Assert.Equal(TimeSpan.FromMinutes(4), await worker.StepAsync(TestContext.Current.CancellationToken));
        Assert.Equal(TimeSpan.FromHours(1), HubHandoverWorker.Backoff(20));
        julos.Down = false; julos.HandoverStatus = 204;
        Assert.Equal(HubHandoverWorker.Idle, await worker.StepAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1L, await env.Scalar("select count(*) from hub_handover where state = 'done'"));
        Assert.Equal(HttpStatusCode.Created, (await Door(env, KeyOf(julos))).StatusCode);          // only the last key works: each try replaced the one before
    }

    [Fact]
    public async Task A_new_link_posts_again_and_the_new_key_replaces_the_old()
    {
        var (env, julos, stub, worker) = await SetupAsync(); await using var _e = env;
        await worker.StepAsync(TestContext.Current.CancellationToken);
        var first = KeyOf(julos);
        stub.Key = HubKey + "-2";
        await LinkHub(env, stub, "ai", "signin", "aihost");
        julos.Calls.Clear();
        await worker.StepAsync(TestContext.Current.CancellationToken);          // the hub key of the new link is not the one the fake knows: 401, retried later
        Assert.Equal(("POST", "Bearer " + HubKey + "-2"), (julos.Calls.Single().Method, julos.Calls.Single().Auth));
        Assert.Equal(1L, await env.Scalar("select count(*) from hub_handover where state = 'done'"));          // still the record of the first link
        Assert.Equal(HttpStatusCode.Unauthorized, (await Door(env, first)).StatusCode);          // the first key was replaced by the second try
    }
}
