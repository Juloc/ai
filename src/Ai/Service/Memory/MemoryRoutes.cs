using System.Text;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Ai;

/// <summary>
/// The one address of the memory that is no page: <c>GET /memory/download</c>, the person's own lines as a text file ("Herunterladen"). It is a read behind the session and the permission <c>ai.chat</c> (a key of an app or an agent reaches
/// nothing here), through the service <see cref="ExportMemory"/> that names the person (DATA-03); the file is served as an attachment, never shown in the page.
/// </summary>
public static class MemoryRoutes
{
    public const string Download = "/memory/download";

    public static void MapMemory(this WebApplication app) =>
        app.MapGet(Download, async (HttpContext ctx) =>
        {
            SecurityHeaders.Apply(ctx);
            var request = ctx.Request;
            var ct = ctx.RequestAborted;
            if (!RequestChecks.FetchSiteOk(request)) { await HttpErrors.WriteAsync(ctx, Error.Forbidden("request.refused", "Request refused.")); return; }
            var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
            scope.Enter();
            scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
            var appId = ctx.RequestServices.GetRequiredService<AppId>();
            var caller = await scope.ResolveCallerAsync(request.Cookies[Cookies.SessionName(appId, request.IsHttps)], ct);
            if (caller is null) { await HttpErrors.WriteAsync(ctx, Error.Unauthorized()); return; }
            if (!scope.Allows("ai.chat")) { await HttpErrors.WriteAsync(ctx, Error.Forbidden()); return; }
            var result = await scope.Run(ctx.RequestServices.GetRequiredService<ExportMemory>(), new None(), ct);
            if (!result.Ok) { await HttpErrors.WriteAsync(ctx, result.Error!); return; }
            var bytes = Encoding.UTF8.GetBytes(result.Value);
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            ctx.Response.Headers.ContentDisposition = "attachment; filename=\"memory.txt\"";
            ctx.Response.Headers.CacheControl = "private, no-store";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.ContentLength = bytes.Length;
            await ctx.Response.Body.WriteAsync(bytes, ct);
        }).ExcludeFromDescription();
}
