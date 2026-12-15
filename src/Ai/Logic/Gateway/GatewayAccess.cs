using System.Text.Json;
using Base.Service;
using Base.Web;

namespace Ai;

/// <summary>
/// The access to <c>/api/ai/v1</c>: the key of the app from <c>Authorization: Bearer</c> (a cookie is never read), the lock after wrong keys (D-4: a wrong or missing key is counted and, while the address is blocked, refused; a key that is right passes the
/// block, so one app with an old key cannot lock the others out of a shared address), the scope <c>ai</c>, the switch of the AI and the rate per minute. The refusals have the shape of the contract of JulOS (docs/GATEWAY.md). Ported from JulOS (AiGateway.AuthenticateAsync and friends).
/// </summary>
public sealed class GatewayAccess(AiAppStore apps, AiSettingsStore settings, AiAuthLimiter limiter, RateLimit rate, IClientReader? clients = null)
{
    private static readonly AiFail Blocked = new(429, "rate_limited", "Zu viele ungültige Anfragen, bitte später wieder versuchen.", RetryAfter: 60);

    public async Task<(AiApp? App, AiFail? Fail)> AuthenticateAsync(HttpContext ctx)
    {
        var client = clients?.Read(ctx).Address ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
        var blocked = limiter.Blocked(client);
        var key = AiRules.BearerKey(ctx.Request.Headers.Authorization.ToString());
        // D-4 (15 Dec): the block is for WRONG and MISSING keys, not for the right one. Behind a proxy all apps may share one address, so one app with an old key must not lock the others out. A missing key, a key of the wrong shape and
        // a key that matches no app are counted and, while the address is blocked, refused with rate_limited as before. Only a key that matches an entry passes a block. The lookup is the same constant-time comparison of the stored hashes (no
        // own cryptography); a blocked address cannot learn from the answer whether a wrong key was "wrong" or the address "blocked" (both are rate_limited), and guessing a key of 256 bits is no more possible than before.
        if (key is null || blocked && !key.StartsWith(AiRules.KeyPrefix, StringComparison.Ordinal)) { limiter.Fail(client); return (null, blocked ? Blocked : new AiFail(401, "missing_key", "Authorization: Bearer <Schlüssel> fehlt.")); }
        var app = await apps.FindByKeyAsync(key, ctx.RequestAborted);
        if (app is null) { limiter.Fail(client); return (null, blocked ? Blocked : new AiFail(401, "invalid_key", "Der Schlüssel ist ungültig.")); }
        if (!app.Active) return (null, new AiFail(403, "app_disabled", "Diese App ist gesperrt."));
        // the scope ai holds for every way under /api/ai/v1: checked after the key and before anything that reaches a provider
        if (!app.Scopes.Contains("ai")) return (null, new AiFail(403, "scope_missing", "Der Schlüssel dieser App hat das Recht ai nicht.", Scope: "ai"));
        return (app, null);
    }

    /// <summary>The rate per minute of the app (all three ways share it).</summary>
    public AiFail? RateLimited(AiApp app) =>
        rate.Allow("ai-rate", app.Id.ToString(), app.RatePerMinute, out _) ? null : new AiFail(429, "rate_limited", $"Mehr als {app.RatePerMinute} Anfragen pro Minute.", RetryAfter: 15);

    public async Task<AiFail?> DisabledAsync(CancellationToken ct) =>
        (await settings.ReadAsync(ct)).Enabled ? null : new AiFail(503, "ai_disabled", "Der KI-Zugang ist ausgeschaltet.");

    /// <summary>Key, rate (models and usage cost like chat: they ask the database and the providers).</summary>
    public async Task<(AiApp? App, AiFail? Fail)> AuthorizeAsync(HttpContext ctx)
    {
        var (app, fail) = await AuthenticateAsync(ctx);
        if (fail is null && app is not null) fail = RateLimited(app);
        return fail is null ? (app, null) : (null, fail);
    }

    public static async Task WriteFail(HttpContext ctx, AiFail fail)
    {
        if (ctx.Response.HasStarted) return;
        ctx.Response.StatusCode = fail.Status;
        if (fail.RetryAfter is { } s) ctx.Response.Headers.RetryAfter = s.ToString();
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(new AiErrorBody(new AiErrorDto(fail.Code, fail.Message, fail.Scope, fail.ResetsAt)), AiJson.Default.AiErrorBody), System.Text.Encoding.UTF8);
    }
}
