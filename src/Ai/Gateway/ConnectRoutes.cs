using System.Text.Json;
using Base.Accounts;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.Http.Features;

namespace Ai.Gateway;

// STOPGAP until base 1.1's granting half (CODE-07, C-14). Ported from JulOS (AppLinkEndpoints): the two ways of the connect protocol WITHOUT a session. GET and POST /connect are a page (Pages/Connect).

/// <summary>A lock of its own for wrong presentations at the exchange (like the one for wrong app keys, but separate: one lock does not hit the other).</summary>
public sealed class LinkAuthLimiter(TimeProvider time)
{
    public AiAuthLimiter Inner { get; } = new(time);
}

/// <summary>
/// <c>POST /api/connect/token</c>: the server of the asking app exchanges code and verifier for the key (no session: the code, the verifier and the return address are the proof), and <c>DELETE /api/connect/me</c>: the app unlinks itself
/// with its key. Both are new paths without a session next to /api/ai/v1, each guarded by its proof; the audit has an entry for each connect, reconnect, unlink and failed exchange (never a key or a code). Errors have the gateway's shape.
/// </summary>
public static class ConnectRoutes
{
    public const string TokenPath = "/api/connect/token", MePath = "/api/connect/me";

    public static readonly (string Method, string Path)[] Declared = [("POST", TokenPath), ("DELETE", MePath)];

    public static void MapConnect(this WebApplication app)
    {
        app.MapPost(TokenPath, async (HttpContext ctx, AppLinkStore links, LinkAuthLimiter limiter, RateLimit rate, AuditStore audit, IClientReader clients) =>
        {
            Base.Service.SecurityHeaders.Apply(ctx);
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers.Pragma = "no-cache";
            var ip = clients.Read(ctx).Address;
            // the lock holds BEFORE anything is compared: a blocked address does not get through even with the right code
            if (limiter.Inner.Blocked(ip) || !rate.Allow("app-link-token", ip, 60, out _))
            {
                ctx.Response.Headers.RetryAfter = "60";
                await GatewayAccess.WriteFail(ctx, new AiFail(429, "rate_limited", "Zu viele Versuche, bitte später wieder versuchen.", RetryAfter: 60));
                return;
            }
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = 4 * 1024;
            await links.SweepAsync(ctx.RequestAborted);
            LinkTokenRequest? body;
            try { body = await JsonSerializer.DeserializeAsync(ctx.Request.Body, LinkJson.Default.LinkTokenRequest, ctx.RequestAborted); }
            catch (Exception e) when (e is JsonException or BadHttpRequestException) { body = null; }

            async Task Fail(string why)
            {
                limiter.Inner.Fail(ip);
                await Audit("app.connect.failed", why);           // never the code, the verifier or a key
                await GatewayAccess.WriteFail(ctx, new AiFail(400, "invalid_grant", "Der Code gilt nicht (mehr)."));
            }
            Task Audit(string evt, string? detail) => audit.AddAsync("app-link", evt, null, detail, CancellationToken.None);

            // a broken or incomplete request is an error of the app, not an attack on the code: invalid_request, and it does not count against the lock
            if (body is not { Code: { Length: > 0 and <= 200 } code, CodeVerifier: { Length: > 0 and <= 200 }, Return: { Length: > 0 and <= 300 } })
            {
                await GatewayAccess.WriteFail(ctx, new AiFail(400, "invalid_request", "Erwartet {code, code_verifier, return}."));
                return;
            }
            var (result, redeemed, linkId) = await links.RedeemAsync(AppLinkRules.Hash(code), body.CodeVerifier, body.Return, ctx.RequestAborted);
            if (result == AppLinkRedeem.Reused)
            {
                // presented a second time WITH proof: what the code made is revoked (RFC 6749 4.1.2)
                if (linkId is { } id && await links.FindAsync(id, ctx.RequestAborted) is { } link)
                {
                    await links.RevokeAsync(link, ctx.RequestAborted);
                    await Fail($"Code wiederverwendet, widerrufen: {link.Name}");
                    return;
                }
                await Fail("Code wiederverwendet");
                return;
            }
            if (result != AppLinkRedeem.Ok || redeemed is null) { await Fail("Code, Verifier oder Adresse stimmen nicht"); return; }

            var payload = JsonSerializer.Deserialize(redeemed.PayloadJson, LinkJson.Default.LinkPayload)!;
            var linked = await links.FindAsync(redeemed.LinkId, ctx.RequestAborted);
            await Audit("app.connect.done", linked is null ? null : $"{linked.Name} ({linked.Origin})");
            ctx.Response.ContentType = "application/json; charset=utf-8";
            await ctx.Response.WriteAsync(JsonSerializer.Serialize(new LinkTokenResponse(payload.AppId, payload.Scopes, payload.Key, redeemed.BaseUrl, null), LinkJson.Default.LinkTokenResponse));
        });

        app.MapDelete(MePath, async (HttpContext ctx, GatewayAccess access, AppLinkStore links, AuditStore audit) =>
        {
            Base.Service.SecurityHeaders.Apply(ctx);
            ctx.Response.Headers.CacheControl = "no-store";
            // the key of the app, with the same lock for wrong keys as the AI calls, but without any scope and also for a blocked app: an app must always be able to unlink itself
            var (caller, fail) = await access.AuthenticateAsync(ctx, scope: null, forUnlink: true);
            if (fail is not null || caller is null) { await GatewayAccess.WriteFail(ctx, fail!); return; }
            if (await links.FindByAiAppAsync(caller.Id, ctx.RequestAborted) is { } link)
            {
                await links.RevokeAsync(link, ctx.RequestAborted);
                await audit.AddAsync("app-link", "app.unconnect", null, $"{link.Name} ({link.Origin})", CancellationToken.None);
            }
            else
            {
                await links.RevokeEntryAsync(caller.Id, ctx.RequestAborted);
                await audit.AddAsync("app-link", "app.unconnect", null, caller.Name, CancellationToken.None);
            }
            ctx.Response.StatusCode = 204;
        });
    }
}
