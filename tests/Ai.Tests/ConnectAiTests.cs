using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>
/// The connect scope "ai" (docs/GATEWAY.md): an app that is granted it gets a gateway key in the answer of the exchange. Security logic only: no key without the scope, "kept" only with proof of the live key of the same app,
/// the key ends with the connection, and it reaches nothing but the AI calls of its own entry. The grant page is the base's; the code is issued here by its row, the exchange is the real door.
/// </summary>
public sealed class ConnectAiTests
{
    private const string Public = "https://ai.example";

    private static readonly ConnectedApp Held = new(Guid.NewGuid(), "https://notes.example", "Notes", "https://notes.example/back", ["ai"], DateTimeOffset.UtcNow, null, null, Public);

    [Fact]
    public void The_decision_gives_a_key_only_for_a_live_connection_that_holds_the_right_and_keeps_only_what_exists()
    {
        Assert.Equal(ConnectAiAnswer.Fresh, ConnectAiKeys.Decide(Held, keyMade: true, entryExists: false));
        Assert.Equal(ConnectAiAnswer.Fresh, ConnectAiKeys.Decide(Held, keyMade: true, entryExists: true));         // a fresh connect key: a fresh gateway key, never the old one
        Assert.Equal(ConnectAiAnswer.Kept, ConnectAiKeys.Decide(Held, keyMade: false, entryExists: true));
        Assert.Equal(ConnectAiAnswer.Fresh, ConnectAiKeys.Decide(Held, keyMade: false, entryExists: false));       // nothing to keep: the asker gets one
        Assert.Equal(ConnectAiAnswer.None, ConnectAiKeys.Decide(Held with { Scopes = ["apps.manage", "tools"] }, true, false));
        Assert.Equal(ConnectAiAnswer.None, ConnectAiKeys.Decide(Held with { Scopes = ["AI"] }, true, false));
        Assert.Equal(ConnectAiAnswer.None, ConnectAiKeys.Decide(Held with { RevokedAt = DateTimeOffset.UtcNow }, true, false));
        Assert.Equal(ConnectAiAnswer.None, ConnectAiKeys.Decide(Held with { BaseUrl = null }, true, false));       // no address of this app known: nothing to say
        Assert.Equal(ConnectAiAnswer.None, ConnectAiKeys.Decide(Held with { Scopes = [] }, false, true));
    }

    private sealed record Linked(HttpStatusCode Status, JsonElement Answer)
    {
        public string? Key => Answer.TryGetProperty("key", out var k) ? k.GetString() : null;
        public bool HasAi => Answer.TryGetProperty("ai", out var a) && a.ValueKind == JsonValueKind.Object;
        public JsonElement Ai => Answer.GetProperty("ai");
        public string? AiKey => HasAi && Ai.TryGetProperty("key", out var k) ? k.GetString() : null;
        public bool AiKept => HasAi && Ai.TryGetProperty("keyKept", out var k) && k.GetBoolean();
    }

    /// <summary>A grant as the base's consent page would have written it (the row of the one-time code), then the exchange through the real door. <paramref name="hold"/>: the connect key the asking app proves it holds.</summary>
    private static async Task<Linked> Connect(Env env, string name, string[] scopes, string? hold = null, bool newKey = false)
    {
        var ct = TestContext.Current.CancellationToken;
        var origin = "https://" + name.ToLowerInvariant() + ".example"; var ret = origin + "/back";
        var verifier = ConnectRules.Base64Url(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var code = ConnectRules.NewCode();
        var user = (await env.Kit.Data.QueryAsync("select id from users limit 1", r => r.GetGuid(0), ct))[0];
        await env.Exec("insert into connect_codes (hash, origin, name, return_uri, challenge, scopes, user_id, base_url, created_at, expires_at, new_key) values ($1, $2, $3, $4, $5, $6, $7, $8, now(), now() + interval '1 minute', $9)",
            ConnectRules.Hash(code), origin, name, ret, ConnectRules.S256(verifier), scopes, user, Public, newKey);
        var fields = new Dictionary<string, object?> { ["code"] = code, ["code_verifier"] = verifier, ["return"] = ret };
        if (hold is not null) fields["keyKeep"] = "1";
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/connect/token") { Content = new StringContent(JsonSerializer.Serialize(fields), Encoding.UTF8, "application/json") };
        if (hold is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", hold);
        var response = await env.Http.SendAsync(req, ct);
        return new Linked(response.StatusCode, await Json(response));
    }

    /// <summary>The default entry may call no model of the test (it allows the real, trusted providers only): open it to the fake one, as the owner would on the apps page.</summary>
    private static Task OpenToFake(Env env, string name) => env.Exec("update ai_apps set allowed = array['fake'] where name = $1", name);

    [Fact]
    public async Task No_gateway_key_without_the_granted_scope()
    {
        await using var env = await Start();
        var without = await Connect(env, "Notes", ["apps.manage"]);
        Assert.Equal(HttpStatusCode.OK, without.Status);
        Assert.NotNull(without.Key);                                           // the connect key itself
        Assert.False(without.HasAi);
        Assert.Equal(0L, await env.Scalar("select count(*) from ai_apps"));

        var tools = await Connect(env, "Other", ["apps.manage"], newKey: true);
        Assert.False(tools.HasAi);

        var granted = await Connect(env, "Recipes", ["ai"]);
        Assert.True(granted.HasAi);
        Assert.Equal(Public, granted.Ai.GetProperty("base").GetString());     // the AI app's own public address, as the grant named it
        Assert.StartsWith(AiRules.KeyPrefix, granted.AiKey);
        Assert.NotEqual(granted.Key, granted.AiKey);                           // two keys of two doors
        Assert.False(granted.AiKept);
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_apps where connected_app_id is not null"));

        // the default entry: the form's defaults, the trusted providers only, only the right ai; the key is stored as a hash only
        var entry = (await env.Run(env.Svc<ReadApps>(), default(Base.Service.None))).Value.Single().App;
        Assert.Equal("Recipes", entry.Name); Assert.Equal(["ai"], entry.Scopes); Assert.Equal(30, entry.RatePerMinute);
        Assert.DoesNotContain("openrouter", entry.Allowed); Assert.DoesNotContain("fake", entry.Allowed);
        Assert.Null(entry.DailyTokens); Assert.False(entry.AllowFiles); Assert.False(entry.Sensitive);
        Assert.DoesNotContain(granted.AiKey!, await env.DumpAsync());
        await OpenToFake(env, "Recipes");
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(granted.AiKey, "hi")).StatusCode);
    }

    [Fact]
    public async Task A_reconnect_keeps_the_gateway_key_only_with_proof_of_the_live_key_of_the_same_app()
    {
        await using var env = await Start();
        var first = await Connect(env, "Notes", ["ai"]);
        await OpenToFake(env, "Notes");
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(first.AiKey, "hi")).StatusCode);

        // the proof: keyKeep and the live connect key as Bearer -> kept, never both a key and keyKept, and the old gateway key still works
        var kept = await Connect(env, "Notes", ["ai"], hold: first.Key);
        Assert.True(kept.AiKept); Assert.Null(kept.AiKey); Assert.Null(kept.Key);
        Assert.False(kept.Ai.TryGetProperty("key", out _));
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(first.AiKey, "hi")).StatusCode);
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_apps"));

        // another app's key is no proof (even a live one with the right): a fresh key for both, the old gateway key stops
        var other = await Connect(env, "Recipes", ["ai"]);
        var foreign = await Connect(env, "Notes", ["ai"], hold: other.Key);
        Assert.False(foreign.AiKept); Assert.NotNull(foreign.Key); Assert.NotNull(foreign.AiKey);
        Assert.Equal("invalid_key", await Code(await env.Chat(first.AiKey, "hi")));
        await OpenToFake(env, "Notes");
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(foreign.AiKey, "hi")).StatusCode);

        // a key that is not live (wrong, or the old one after the rotation) is no proof either
        var stale = await Connect(env, "Notes", ["ai"], hold: first.Key);
        Assert.False(stale.AiKept); Assert.NotNull(stale.AiKey);
        var wrong = await Connect(env, "Notes", ["ai"], hold: "jos_wrong");
        Assert.False(wrong.AiKept); Assert.NotNull(wrong.AiKey);

        // the person's own choice of a new key (newKey=1) is a fresh gateway key too, even with proof
        var live = wrong;
        var rotated = await Connect(env, "Notes", ["ai"], hold: live.Key, newKey: true);
        Assert.False(rotated.AiKept); Assert.NotNull(rotated.AiKey);
        Assert.Equal("invalid_key", await Code(await env.Chat(live.AiKey, "hi")));
        Assert.Equal(2L, await env.Scalar("select count(*) from ai_apps"));        // one entry per connected app: Notes and Recipes
    }

    [Fact]
    public async Task A_kept_connect_key_without_an_entry_gets_a_fresh_gateway_key_and_never_a_kept_note_for_nothing()
    {
        await using var env = await Start();
        var first = await Connect(env, "Notes", ["apps.manage"]);                 // connected before ai was asked for
        var later = await Connect(env, "Notes", ["ai"], hold: first.Key);          // the base keeps the key and adds the right
        Assert.Null(later.Key);
        Assert.NotNull(later.AiKey); Assert.False(later.AiKept);
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_apps"));

        // asking for another right later says nothing about ai (the old key stays as it is)
        var again = await Connect(env, "Notes", ["apps.manage"], hold: first.Key);
        Assert.True(again.AiKept);                                                 // the right is still held, the entry is there
    }

    [Fact]
    public async Task Unlinking_and_taking_back_end_the_gateway_key_too_and_so_does_a_new_key_without_the_right()
    {
        await using var env = await Start();
        var notes = await Connect(env, "Notes", ["ai"]);
        var recipes = await Connect(env, "Recipes", ["ai"]);
        var plans = await Connect(env, "Plans", ["ai"]);
        var third = await Connect(env, "Maps", ["ai"]);
        foreach (var n in new[] { "Notes", "Recipes", "Plans", "Maps" }) await OpenToFake(env, n);
        foreach (var k in new[] { notes, recipes, plans, third }) Assert.Equal(HttpStatusCode.OK, (await env.Chat(k.AiKey, "hi")).StatusCode);

        // the app unlinks itself with its connect key
        var gone = new HttpRequestMessage(HttpMethod.Delete, "/api/connect/me"); gone.Headers.Authorization = new AuthenticationHeaderValue("Bearer", notes.Key);
        Assert.Equal(HttpStatusCode.NoContent, (await env.Http.SendAsync(gone, TestContext.Current.CancellationToken)).StatusCode);
        var dead = await env.Chat(notes.AiKey, "hi");
        Assert.Equal(HttpStatusCode.Unauthorized, dead.StatusCode); Assert.Equal("invalid_key", await Code(dead));      // not just blocked: the key is no key
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(recipes.AiKey, "hi")).StatusCode);                              // the others are untouched

        // taken back by the administrator (the revoke of the list of connected apps)
        await env.Exec("update connected_apps set revoked_at = now(), key_hash = null where name = 'Recipes'");
        Assert.Equal("invalid_key", await Code(await env.Chat(recipes.AiKey, "hi")));

        // a new connect key that holds only other rights (newKey=1) takes the right ai away, and the gateway key with it
        var narrowed = await Connect(env, "Plans", ["apps.manage"], hold: plans.Key, newKey: true);
        Assert.False(narrowed.HasAi);
        Assert.Equal("invalid_key", await Code(await env.Chat(plans.AiKey, "hi")));
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(third.AiKey, "hi")).StatusCode);

        // connecting again after the unlink makes a fresh gateway key for the same entry (never a kept one), the old key stays dead
        var back = await Connect(env, "Notes", ["ai"], hold: notes.Key);
        Assert.False(back.AiKept); Assert.NotNull(back.AiKey);
        await OpenToFake(env, "Notes");
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(back.AiKey, "hi")).StatusCode);
        Assert.Equal("invalid_key", await Code(await env.Chat(notes.AiKey, "hi")));
        Assert.Equal(4L, await env.Scalar("select count(*) from ai_apps"));
    }

    [Fact]
    public async Task A_gateway_key_of_connect_reaches_only_the_AI_calls_of_its_own_entry()
    {
        await using var env = await Start();
        var notes = await Connect(env, "Notes", ["ai"]);
        var recipes = await Connect(env, "Recipes", ["ai", "apps.manage"]);        // recipes holds the centre's right at the door of apps too
        await OpenToFake(env, "Notes"); await OpenToFake(env, "Recipes");
        Assert.Equal(HttpStatusCode.OK, (await env.Chat(recipes.AiKey, "spend something")).StatusCode);

        // what it sees is its own entry: the usage names this app only and the budget is its own
        var usage = await Json(await env.Call(HttpMethod.Get, "/api/ai/v1/usage", notes.AiKey));
        Assert.Equal("Notes", usage.GetProperty("app").GetString());
        Assert.Equal(0, usage.GetProperty("budget").GetProperty("day").GetProperty("used").GetInt64());

        // it opens nothing of the door of the centre, nothing of the connect door, no page and no agent door
        Assert.Equal("invalid_key", await Code(await env.Call(HttpMethod.Post, "/api/system/apps", notes.AiKey, new { name = "X", allowed = new[] { "fake" } })));
        var me = new HttpRequestMessage(HttpMethod.Delete, "/api/connect/me"); me.Headers.Authorization = new AuthenticationHeaderValue("Bearer", notes.AiKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await env.Http.SendAsync(me, TestContext.Current.CancellationToken)).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await env.Call(HttpMethod.Get, "/apps", notes.AiKey)).StatusCode);
        Assert.Equal(1L, await env.Scalar("select count(*) from connected_apps where revoked_at is null and name = 'Notes'"));     // the unlink with the gateway key did nothing

        // and the connect key of an app is no gateway key
        Assert.Equal("invalid_key", await Code(await env.Chat(notes.Key, "hi")));
    }
}
