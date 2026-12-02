using System.Text.Json;
using Base.Service;
using Base.Web;

namespace Ai;

/// <summary>
/// The access to <c>/api/ai/v1</c>: the key of the app from <c>Authorization: Bearer</c> (a cookie is never read), the lock after wrong keys (BEFORE a key is checked, so a right key does not get through a block; a request
/// without a key counts too), the scope <c>ai</c>, the switch of the AI and the rate per minute. The refusals have the shape of the contract of JulOS (docs/GATEWAY.md). Ported from JulOS (AiGateway.AuthenticateAsync and friends).
/// </summary>
public sealed class GatewayAccess(AiAppStore apps, AiSettingsStore settings, AiAuthLimiter limiter, RateLimit rate, IClientReader? clients = null)
{
    public async Task<(AiApp? App, AiFail? Fail)> AuthenticateAsync(HttpContext ctx, string? scope = "ai", bool forUnlink = false)
    {
        var client = clients?.Read(ctx).Address ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
        if (limiter.Blocked(client)) return (null, new AiFail(429, "rate_limited", "Zu viele ungültige Anfragen, bitte später wieder versuchen.", RetryAfter: 60));
        var key = AiRules.BearerKey(ctx.Request.Headers.Authorization.ToString());
        if (key is null) { limiter.Fail(client); return (null, new AiFail(401, "missing_key", "Authorization: Bearer <Schlüssel> fehlt.")); }
        var app = await apps.FindByKeyAsync(key, ctx.RequestAborted);
        if (app is null) { limiter.Fail(client); return (null, new AiFail(401, "invalid_key", "Der Schlüssel ist ungültig.")); }
        // an app can always unlink itself, also when blocked or without a scope: unlinking only takes power away
        if (forUnlink) return (app, null);
        if (!app.Active) return (null, new AiFail(403, "app_disabled", "Diese App ist gesperrt."));
        // the scope ai holds for every way under /api/ai/v1: checked after the key and before anything that reaches a provider
        if (scope is not null && !app.Scopes.Contains(scope)) return (null, new AiFail(403, "scope_missing", $"Der Schlüssel dieser App hat das Recht {scope} nicht.", Scope: scope));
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
