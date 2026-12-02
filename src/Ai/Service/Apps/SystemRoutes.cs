using System.Text.Json;
using Base.Core;
using Base.Service;
using Microsoft.AspNetCore.Http.Features;

namespace Ai.Gateway;

/// <summary>
/// /api/system/apps: the owner's centre makes, changes and removes app entries. Access is the same as the gateway's (a bearer key, the lock after wrong keys, the rate), but the key must have the scope apps.manage and
/// it reaches nothing else: a key with <c>ai</c> only gets 403 scope_missing here, and an apps.manage key gets 403 scope_missing at /api/ai/v1. Same error shape as the gateway. Bodies up to 16 KiB.
/// </summary>
public static class SystemRoutes
{
    public const string Prefix = "/api/system/apps";
    public const int MaxBody = 16 * 1024;

    public static readonly (string Method, string Path)[] Declared = [("POST", Prefix), ("PUT", Prefix + "/{id:guid}"), ("DELETE", Prefix + "/{id:guid}")];

    public static void MapSystemApps(this WebApplication app)
    {
        app.MapPost(Prefix, (HttpContext ctx) => Handle(ctx, async (by, scope, input) =>
        {
            var made = await scope.Run(ctx.RequestServices.GetRequiredService<SystemCreateApp>(), new SystemAppCall(by, null, input), ctx.RequestAborted);
            if (!made.Ok) { await Fail(ctx, made.Error!); return; }
            var rows = await ctx.RequestServices.GetRequiredService<AiAppStore>().FindByKeyAsync(made.Value.Key, ctx.RequestAborted);
            ctx.Response.StatusCode = 201;
            await WriteView(ctx, rows!, made.Value.Key);
        }, body: true));

        app.MapPut(Prefix + "/{id:guid}", (HttpContext ctx, Guid id) => Handle(ctx, async (by, scope, input) =>
        {
            var done = await scope.Run(ctx.RequestServices.GetRequiredService<SystemChangeApp>(), new SystemAppCall(by, id, input), ctx.RequestAborted);
            if (!done.Ok) { await Fail(ctx, done.Error!); return; }
            ctx.Response.StatusCode = 204;
        }, body: true));

        app.MapDelete(Prefix + "/{id:guid}", (HttpContext ctx, Guid id) => Handle(ctx, async (by, scope, _) =>
        {
            var done = await scope.Run(ctx.RequestServices.GetRequiredService<SystemRemoveApp>(), new SystemAppCall(by, id, null), ctx.RequestAborted);
            if (!done.Ok) { await Fail(ctx, done.Error!); return; }
            ctx.Response.StatusCode = 204;
        }, body: false));
    }

    private static async Task Handle(HttpContext ctx, Func<AiApp, RequestScope, AppInput?, Task> way, bool body)
    {
        Base.Service.SecurityHeaders.Apply(ctx);
        ctx.Response.Headers.CacheControl = "no-store";
        var access = ctx.RequestServices.GetRequiredService<GatewayAccess>();
        var (by, fail) = await access.AuthenticateAsync(ctx, AiRules.ManageScope);
        if (fail is not null || by is null) { await GatewayAccess.WriteFail(ctx, fail!); return; }
        if (access.RateLimited(by) is { } limited) { await GatewayAccess.WriteFail(ctx, limited); return; }
        AppInput? input = null;
        if (body)
        {
            if (ctx.Request.ContentLength is { } len && len > MaxBody) { await GatewayAccess.WriteFail(ctx, new AiFail(413, "request_too_large", "Die Anfrage ist zu groß.")); return; }
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = MaxBody;
            ctx.Request.Body = new LimitedBody(ctx.Request.Body, MaxBody);
            SystemAppRequest? dto;
            try { dto = await JsonSerializer.DeserializeAsync(ctx.Request.Body, AiJson.Default.SystemAppRequest, ctx.RequestAborted); }
            catch (JsonException) { await GatewayAccess.WriteFail(ctx, new AiFail(400, "bad_request", "Der Körper ist kein gültiges JSON.")); return; }
            catch (BadHttpRequestException) { await GatewayAccess.WriteFail(ctx, new AiFail(413, "request_too_large", "Die Anfrage ist zu groß.")); return; }
            if (dto?.Name is null || dto.Allowed is null) { await GatewayAccess.WriteFail(ctx, new AiFail(400, "bad_request", "name und allowed fehlen.")); return; }
            // not given: the defaults of the form (30 a minute, only ai, no files, not sensitive)
            input = new AppInput(dto.Name, dto.Allowed, dto.DailyTokens, dto.MonthlyTokens, dto.RatePerMinute ?? 30, dto.AllowFiles == true, dto.Scopes ?? ["ai"], dto.Sensitive == true, dto.FallbackModel);
        }
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.MarkDoorPassed();
        await way(by, scope, input);
    }

    private static Task WriteView(HttpContext ctx, AiApp a, string? key)
    {
        ctx.Response.ContentType = "application/json; charset=utf-8";
        return ctx.Response.WriteAsync(JsonSerializer.Serialize(new SystemAppView(a.Id, a.Name, a.KeyHint, a.Active, a.Allowed, a.DailyTokens, a.MonthlyTokens, a.RatePerMinute, a.AllowFiles, a.Scopes, a.Sensitive, a.FallbackModel, key), AiJson.Default.SystemAppView));
    }

    /// <summary>A refusal of a service in the shape of the gateway; a wrong input names its fields in the message.</summary>
    private static Task Fail(HttpContext ctx, Error e)
    {
        var f = Gw.Back(e);
        if (e.Kind == ErrorKind.Invalid && e.Fields is { Count: > 0 } fields) f = new AiFail(400, "bad_request", "Ungültig: " + string.Join(", ", fields.Keys));
        return GatewayAccess.WriteFail(ctx, f);
    }
}
