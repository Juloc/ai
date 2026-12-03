using System.Text;
using System.Text.Json;
using Ai.Integrations;

namespace Ai.Gateway;

/// <summary>
/// The progress notices of a call that waits for a person (MCP "progress", docs/MCP.md). A client that sent <c>params._meta.progressToken</c> and accepts <c>text/event-stream</c> gets the answer of <c>POST /api/agents/v1</c> as a stream: the first
/// notice opens it (status 200, <c>text/event-stream</c>) and every notice is one event <c>notifications/progress</c> with the token; the answer of the call is the last event. A client that sent no token or does not accept a stream gets one plain JSON answer
/// after the wait (and the tool <c>ai.approval_wait</c> for a client that gives up on a long call). The notices carry a short text and the id of the request, never a value.
/// </summary>
internal sealed class McpStream(HttpContext ctx, JsonElement token) : IMcpProgress
{
    private static readonly object Key = new();
    private int _count;
    private readonly SemaphoreSlim _one = new(1, 1);

    public static bool Started(HttpContext ctx) => ctx.Items.ContainsKey(Key);

    /// <summary>The progress channel of this request, or null (no token, a token of another type, or the client does not accept an event stream).</summary>
    public static McpStream? For(HttpContext ctx, JsonElement parameters)
    {
        if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty("_meta", out var meta) || meta.ValueKind != JsonValueKind.Object) return null;
        if (!meta.TryGetProperty("progressToken", out var token) || token.ValueKind is not (JsonValueKind.String or JsonValueKind.Number)) return null;
        if (!ctx.Request.Headers.Accept.ToString().Contains("text/event-stream", StringComparison.OrdinalIgnoreCase)) return null;
        return new McpStream(ctx, token.Clone());
    }

    /// <summary>One event of the stream: <c>event: message</c> and the JSON as one line of data; flushed at once (a proxy must not hold it).</summary>
    public static async Task EventAsync(HttpContext ctx, byte[] json, CancellationToken ct)
    {
        var frame = Encoding.UTF8.GetBytes("event: message\ndata: " + Encoding.UTF8.GetString(json) + "\n\n");
        await ctx.Response.Body.WriteAsync(frame, ct);
        await ctx.Response.Body.FlushAsync(ct);
    }

    public async ValueTask ReportAsync(string message, CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            if (!Started(ctx))
            {
                if (ctx.Response.HasStarted) return;
                ctx.Items[Key] = true;
                ctx.Response.StatusCode = 200;
                ctx.Response.ContentType = "text/event-stream; charset=utf-8";
                ctx.Response.Headers.CacheControl = "no-store";
                ctx.Response.Headers["X-Accel-Buffering"] = "no";          // a reverse proxy must not collect the events
            }
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject(); w.WriteString("jsonrpc", "2.0"); w.WriteString("method", "notifications/progress");
                w.WriteStartObject("params"); w.WritePropertyName("progressToken"); token.WriteTo(w); w.WriteNumber("progress", ++_count); w.WriteString("message", message); w.WriteEndObject();
                w.WriteEndObject();
            }
            await EventAsync(ctx, ms.ToArray(), ct);
        }
        finally { _one.Release(); }
    }
}
