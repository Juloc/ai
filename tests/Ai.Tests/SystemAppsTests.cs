using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Base.Accounts;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>/api/system/apps: the owner's centre makes, changes and removes app entries with a key that has apps.manage and nothing else. Never a real provider; the fake one only.</summary>
public sealed class SystemAppsTests
{
    private static Task<HttpResponseMessage> Send(Env env, HttpMethod method, string url, string? key, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (key is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (body is not null) req.Content = JsonContent.Create(body);
        return env.Http.SendAsync(req, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Only_a_key_with_apps_manage_may_use_the_door_and_such_a_key_reaches_nothing_else()
    {
        await using var env = await Start();
        var (_, manage) = await env.NewApp("Centre", scopes: ["apps.manage"]);
        var (_, plain) = await env.NewApp("Notes");               // scope ai only

        Assert.Equal("missing_key", await Code(await Send(env, HttpMethod.Post, "/api/system/apps", null, new { name = "X", allowed = new[] { "fake" } })));
        Assert.Equal("invalid_key", await Code(await Send(env, HttpMethod.Post, "/api/system/apps", "jos_ai_wrong", new { name = "X", allowed = new[] { "fake" } })));
        var denied = await Send(env, HttpMethod.Post, "/api/system/apps", plain, new { name = "X", allowed = new[] { "fake" } });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode); Assert.Equal("scope_missing", await Code(denied));
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_apps where name = 'X'") + 1);

        // the managing key has no way to the AI calls
        var chat = await env.Chat(manage, "hi");
        Assert.Equal(HttpStatusCode.Forbidden, chat.StatusCode); Assert.Equal("scope_missing", await Code(chat));
        Assert.Equal(0, env.Fake.Calls);
    }

    [Fact]
    public async Task The_centre_makes_changes_and_removes_an_entry_and_the_key_is_returned_once()
    {
        await using var env = await Start();
        var (_, manage) = await env.NewApp("Centre", scopes: ["apps.manage"]);

        var created = await Send(env, HttpMethod.Post, "/api/system/apps", manage, new { name = "Recipes", allowed = new[] { "fake" }, dailyTokens = 1000 });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var j = await Json(created);
        var id = j.GetProperty("id").GetGuid(); var key = j.GetProperty("key").GetString()!;
        Assert.Equal(["ai"], j.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());      // default scope
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "hi")).StatusCode);                                    // the new key works for the AI

        var changed = await Send(env, HttpMethod.Put, $"/api/system/apps/{id}", manage, new { name = "Recipes", allowed = new[] { "fake/echo" }, dailyTokens = 2000, scopes = new[] { "ai", "notify" } });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(["fake/echo"], (await env.Run(env.Svc<ReadApp>(), id)).Value.App.Allowed);
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(key, "hi")).StatusCode);                                    // a change never touches the key

        Assert.Equal(HttpStatusCode.Conflict, (await Send(env, HttpMethod.Post, "/api/system/apps", manage, new { name = "recipes", allowed = new[] { "fake" } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(env, HttpMethod.Post, "/api/system/apps", manage, new { name = "Bad", allowed = new[] { "evil" } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(env, HttpMethod.Put, $"/api/system/apps/{Guid.NewGuid()}", manage, new { name = "Z", allowed = new[] { "fake" } })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Send(env, HttpMethod.Delete, $"/api/system/apps/{id}", manage)).StatusCode);
        Assert.Equal("invalid_key", await Code(await env.Chat(key, "hi")));

        var dump = await env.DumpAsync();
        Assert.Contains("ai.app.create", dump); Assert.Contains("ai.app.delete.system", dump); Assert.Contains("system:Centre", dump);
        Assert.DoesNotContain(key, dump); Assert.DoesNotContain(manage, string.Join('\n', env.Log));
    }

    [Fact]
    public async Task There_is_no_escalation_an_entry_made_here_never_has_apps_manage_and_one_that_has_it_cannot_be_changed_or_removed()
    {
        await using var env = await Start();
        var (centreId, manage) = await env.NewApp("Centre", scopes: ["apps.manage"]);
        var (otherId, _) = await env.NewApp("Other-centre", scopes: ["apps.manage", "notify"]);

        var grant = await Send(env, HttpMethod.Post, "/api/system/apps", manage, new { name = "Sneaky", allowed = new[] { "fake" }, scopes = new[] { "ai", "apps.manage" } });
        Assert.Equal(HttpStatusCode.BadRequest, grant.StatusCode);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_apps where name = 'Sneaky'"));

        foreach (var target in new[] { centreId, otherId })
        {
            var change = await Send(env, HttpMethod.Put, $"/api/system/apps/{target}", manage, new { name = "Renamed", allowed = new[] { "fake" } });
            Assert.Equal(HttpStatusCode.Forbidden, change.StatusCode); Assert.Equal("forbidden_target", await Code(change));
            var remove = await Send(env, HttpMethod.Delete, $"/api/system/apps/{target}", manage);
            Assert.Equal(HttpStatusCode.Forbidden, remove.StatusCode); Assert.Equal("forbidden_target", await Code(remove));
        }
        Assert.Equal(2L, await env.Scalar("select count(*) from ai_apps where 'apps.manage' = any(scopes)"));

        // a blocked managing key is refused like any other
        await env.Ok(env.Svc<SetAppActive>(), new AppActive(centreId, false));
        Assert.Equal("app_disabled", await Code(await Send(env, HttpMethod.Post, "/api/system/apps", manage, new { name = "X", allowed = new[] { "fake" } })));
    }

    [Fact]
    public async Task The_door_is_on_the_list_of_addresses_the_app_maps()
    {
        await using var env = await Start();
        var mapped = env.Kit.App.Services.GetRequiredService<IEnumerable<Microsoft.AspNetCore.Routing.EndpointDataSource>>().SelectMany(s => s.Endpoints)
            .OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>().Where(e => e.RoutePattern.RawText!.StartsWith("/api/system", StringComparison.OrdinalIgnoreCase))
            .SelectMany(e => e.Metadata.OfType<Microsoft.AspNetCore.Routing.HttpMethodMetadata>().SelectMany(m => m.HttpMethods).Select(m => (m, e.RoutePattern.RawText!))).Order().ToArray();
        Assert.Equal(Ai.Gateway.SystemRoutes.Declared.Order().ToArray(), mapped);
    }
}
