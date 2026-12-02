using System.Text;
using System.Text.Json;
using Base.Core;
using Base.Service;
using Microsoft.AspNetCore.Http.Features;

namespace Ai.Gateway;

/// <summary>
/// The three ways of the contract for apps, mapped by the app itself under <c>/api/ai/v1</c> (docs/DECISIONS.md 11): the key of the app, no cookie, no Origin, no X-Base. Each way does the access of <see cref="GatewayAccess"/>, marks the request
/// as passed (a service of the area Door runs only then) and runs its service; a refusal of a service is written with the shape and the status of the contract (<c>{"error":{"code","message","scope","resetsAt"}}</c>, Retry-After).
/// A key opens these three ways and nothing else: the paths of the settings are pages behind the session, and a request with a key never reaches them.
/// </summary>
public static class GatewayRoutes
{
    public const string Prefix = "/api/ai/v1";

    /// <summary>The ways of the gateway, for a test that lists every address the app maps outside the pages.</summary>
    public static readonly (string Method, string Path)[] Declared = [("GET", Prefix + "/models"), ("GET", Prefix + "/usage"), ("POST", Prefix + "/chat")];

    public static void MapGateway(this WebApplication app)
    {
        app.MapGet(Prefix + "/models", (HttpContext ctx) => Handle(ctx, async (access, scope, app) =>
        {
            var result = await scope.Run(ctx.RequestServices.GetRequiredService<GatewayModels>(), new GatewayCall(app), ctx.RequestAborted);
            if (!result.Ok) { await GatewayAccess.WriteFail(ctx, Gw.Back(result.Error!)); return; }
            await WriteJson(ctx, result.Value, AiJson.Default.ModelsResponseDto);
        }));

        app.MapGet(Prefix + "/usage", (HttpContext ctx) => Handle(ctx, async (access, scope, app) =>
        {
            var result = await scope.Run(ctx.RequestServices.GetRequiredService<GatewayUsage>(), new GatewayCall(app), ctx.RequestAborted);
            if (!result.Ok) { await GatewayAccess.WriteFail(ctx, Gw.Back(result.Error!)); return; }
            await WriteJson(ctx, result.Value, AiJson.Default.UsageResponseDto);
        }));

        app.MapPost(Prefix + "/chat", (HttpContext ctx) => Handle(ctx, async (access, scope, app) =>
        {
            var ct = ctx.RequestAborted;
            if (await access.DisabledAsync(ct) is { } off) { await GatewayAccess.WriteFail(ctx, off); return; }
            if (access.RateLimited(app) is { } limited) { await GatewayAccess.WriteFail(ctx, limited); return; }

            // X-AI-Person: optional; when present it must have the fixed shape. The value is neither logged nor repeated in an error text.
            string? person = null;
            if (ctx.Request.Headers.TryGetValue(AiRules.PersonHeader, out var header))
            {
                if (header.Count != 1 || !AiRules.ValidPerson(header[0])) { await GatewayAccess.WriteFail(ctx, new AiFail(400, "bad_person", "X-AI-Person hat 22 bis 64 Zeichen aus A-Z, a-z, 0-9, _ und -.")); return; }
                person = header[0];
            }

            var max = app.AllowFiles ? AiRules.MaxBodyWithFiles : AiRules.MaxBodyTextOnly;
            if (ctx.Request.ContentLength is { } len && len > max) { await GatewayAccess.WriteFail(ctx, new AiFail(413, "request_too_large", "Die Anfrage ist zu groß.")); return; }
            if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = max;
            ctx.Request.Body = new LimitedBody(ctx.Request.Body, max);
            ChatRequestDto? dto;
            try { dto = await JsonSerializer.DeserializeAsync(ctx.Request.Body, AiJson.Default.ChatRequestDto, ct); }
            catch (JsonException) { await GatewayAccess.WriteFail(ctx, new AiFail(400, "bad_request", "Der Körper ist kein gültiges JSON.")); return; }
            catch (BadHttpRequestException) { await GatewayAccess.WriteFail(ctx, new AiFail(413, "request_too_large", "Die Anfrage ist zu groß.")); return; }
            if (dto is null) { await GatewayAccess.WriteFail(ctx, new AiFail(400, "bad_request", "messages fehlt.")); return; }

            var sink = new HttpSink(ctx, dto.Stream == true);
            var result = await scope.Run(ctx.RequestServices.GetRequiredService<GatewayChat>(), new ChatCall(app, person, dto, sink), ct);
            if (!result.Ok) { await GatewayAccess.WriteFail(ctx, Gw.Back(result.Error!)); return; }
            if (result.Value.Whole is { } whole) await WriteJson(ctx, whole, AiJson.Default.ChatResponseDto);
        }));
    }

    /// <summary>Access, then the way. The request is marked as passed only after the key was accepted; the framework's scope is opened as for any service.</summary>
    private static async Task Handle(HttpContext ctx, Func<GatewayAccess, RequestScope, AiApp, Task> way)
    {
        Base.Service.SecurityHeaders.Apply(ctx);
        ctx.Response.Headers.CacheControl = "no-store";
        var access = ctx.RequestServices.GetRequiredService<GatewayAccess>();
        var (app, fail) = await (ctx.Request.Method == "POST" ? access.AuthenticateAsync(ctx) : access.AuthorizeAsync(ctx));
        if (fail is not null || app is null) { await GatewayAccess.WriteFail(ctx, fail!); return; }
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.MarkDoorPassed();
        await way(access, scope, app);
    }

    private static Task WriteJson<T>(HttpContext ctx, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
    {
        ctx.Response.ContentType = "application/json; charset=utf-8";
        return ctx.Response.WriteAsync(JsonSerializer.Serialize(value, info), Encoding.UTF8);
    }

    /// <summary>The events of a stream (text/event-stream): start, text pieces, done or error. Not a stream: nothing is written here, the answer is returned whole.</summary>
    private sealed class HttpSink(HttpContext ctx, bool streaming) : IChatSink
    {
        public bool Streaming => streaming;
        public void Header(string warning) => ctx.Response.Headers["X-AI-Budget-Warning"] = warning;

        public async ValueTask StartAsync(string id, string model, CancellationToken ct)
        {
            ctx.Response.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";
            ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            await Emit("start", JsonSerializer.Serialize(new StartEventDto(id, model), AiJson.Default.StartEventDto), ct);
        }

        public ValueTask TextAsync(string piece, CancellationToken ct) => Emit("text", JsonSerializer.Serialize(new TextEventDto(piece), AiJson.Default.TextEventDto), ct);
        public ValueTask DoneAsync(DoneEventDto done, CancellationToken ct) => Emit("done", JsonSerializer.Serialize(done, AiJson.Default.DoneEventDto), ct);
        public ValueTask ErrorAsync(AiErrorBody error, CancellationToken ct) => Emit("error", JsonSerializer.Serialize(error, AiJson.Default.AiErrorBody), ct);

        private async ValueTask Emit(string evt, string json, CancellationToken ct)
        {
            await ctx.Response.WriteAsync($"event: {evt}\ndata: {json}\n\n", ct);
            await ctx.Response.Body.FlushAsync(ct);
        }
    }
}
