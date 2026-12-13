using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Base.Accounts;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>/api/system/apps: the owner's centre makes, changes and removes app entries with a key of connect (the base's granting half) that has the right apps.manage. Never a real provider; the fake one only.</summary>
public sealed class SystemAppsTests
{
    private static Task<HttpResponseMessage> Send(Env env, HttpMethod method, string url, string? key, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (key is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (body is not null) req.Content = JsonContent.Create(body);
        return env.Http.SendAsync(req, TestContext.Current.CancellationToken);
    }

    /// <summary>A connected app as the base's connect would have made it (the row and the hash of its key), for the tests of the door.</summary>
    internal static async Task<(Guid Id, string Key)> Connected(Env env, string name, params string[] scopes)
    {
        var key = ConnectRules.NewKey(); var id = Guid.NewGuid();
        await env.Exec("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at) values ($1, $2, $3, 'https://x.example/back', $4, $5, now())", id, "https://" + name.ToLowerInvariant() + ".example", name, scopes, ConnectRules.Hash(key));
        return (id, key);
    }

    [Fact]
    public async Task The_door_cannot_change_or_remove_the_built_in_chat_entry()
    {
        await using var env = await Start();
        var (_, manage) = await Connected(env, "Centre", "apps.manage");
        var url = "/api/system/apps/" + ChatRules.AppId;
        var change = await Send(env, HttpMethod.Put, url, manage, new { name = "Renamed", allowed = new[] { "fake" } });
        Assert.Equal(HttpStatusCode.NotFound, change.StatusCode);
        var remove = await Send(env, HttpMethod.Delete, url, manage);
        Assert.Equal(HttpStatusCode.NotFound, remove.StatusCode);
        Assert.Equal(1L, await env.Scalar($"select count(*) from ai_apps where id = '{ChatRules.AppId}' and name = 'Chat' and builtin"));
    }

    [Fact]
    public async Task Only_a_key_with_apps_manage_may_use_the_door_and_such_a_key_reaches_nothing_else()
    {
        await using var env = await Start();
        var (_, manage) = await Connected(env, "Centre", "apps.manage");
        var (_, other) = await Connected(env, "Other", "tools");     // a key of connect without the right
        var (_, plain) = await env.NewApp("Notes");                  // the key of an app entry (right ai) is no key here

        Assert.Equal("missing_key", await Code(await Send(env, HttpMethod.Post, "/api/system/apps", null, new { name = "X", allowed = new[] { "fake" } })));
        Assert.Equal("invalid_key", await Code(await Send(env, HttpMethod.Post, "/api/system/apps", "jos_ai_wrong", new { name = "X", allowed = new[] { "fake" } })));
        var denied = await Send(env, HttpMethod.Post, "/api/system/apps", other, new { name = "X", allowed = new[] { "fake" } });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode); Assert.Equal("scope_missing", await Code(denied));
        Assert.Equal("invalid_key", await Code(await Send(env, HttpMethod.Post, "/api/system/apps", plain, new { name = "X", allowed = new[] { "fake" } })));
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_apps where name = 'X'") + 1);

        // the managing key has no way to the AI calls
        var chat = await env.Chat(manage, "hi");
        Assert.Equal(HttpStatusCode.Unauthorized, chat.StatusCode); Assert.Equal("invalid_key", await Code(chat));
        Assert.Equal(0, env.Fake.Calls);
    }

    [Fact]
    public async Task The_centre_makes_changes_and_removes_an_entry_and_the_key_is_returned_once()
    {
        await using var env = await Start();
        var (_, manage) = await Connected(env, "Centre", "apps.manage");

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
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(env, HttpMethod.Post, "/api/system/apps", manage, new { name = "NullEntry", allowed = new string?[] { "openai", null } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(env, HttpMethod.Put, $"/api/system/apps/{Guid.NewGuid()}", manage, new { name = "Z", allowed = new[] { "fake" } })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Send(env, HttpMethod.Delete, $"/api/system/apps/{id}", manage)).StatusCode);
        Assert.Equal("invalid_key", await Code(await env.Chat(key, "hi")));

        var dump = await env.DumpAsync();
        Assert.Contains("ai.app.create", dump); Assert.Contains("ai.app.delete.system", dump); Assert.Contains("system:Centre", dump);
        Assert.DoesNotContain(key, dump); Assert.DoesNotContain(manage, string.Join('\n', env.Log));
    }

    [Fact]
    public async Task There_is_no_escalation_and_a_revoked_key_or_a_locked_address_is_refused()
    {
        await using var env = await Start();
        var (centreId, manage) = await Connected(env, "Centre", "apps.manage");

        // apps.manage is the right of a connection, never of an entry
        var grant = await Send(env, HttpMethod.Post, "/api/system/apps", manage, new { name = "Sneaky", allowed = new[] { "fake" }, scopes = new[] { "ai", "apps.manage" } });
        Assert.Equal(HttpStatusCode.BadRequest, grant.StatusCode);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_apps where name = 'Sneaky'"));
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_apps where 'apps.manage' = any(scopes)"));

        // the key is the base's: taking it back at the base's list (revoked_at) stops it at once
        Assert.Equal(HttpStatusCode.Created, (await Send(env, HttpMethod.Post, "/api/system/apps", manage, new { name = "X", allowed = new[] { "fake" } })).StatusCode);
        await env.Exec("update connected_apps set revoked_at = now() where id = $1", centreId);
        Assert.Equal("invalid_key", await Code(await Send(env, HttpMethod.Post, "/api/system/apps", manage, new { name = "Y", allowed = new[] { "fake" } })));
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_apps where name = 'Y'"));

        // wrong keys are counted per address (by the base) and then refused with a lock; a right key is never locked out by the wrong keys of others
        for (var i = 0; i < 30; i++) await Send(env, HttpMethod.Post, "/api/system/apps", "cak_wrong" + i, new { name = "Z", allowed = new[] { "fake" } });
        var locked = await Send(env, HttpMethod.Post, "/api/system/apps", "cak_wrong-again", new { name = "Z", allowed = new[] { "fake" } });
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode); Assert.Equal("rate_limited", await Code(locked));
        var (_, fresh) = await Connected(env, "Fresh", "apps.manage");
        Assert.Equal(HttpStatusCode.Created, (await Send(env, HttpMethod.Post, "/api/system/apps", fresh, new { name = "Z", allowed = new[] { "fake" } })).StatusCode);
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
