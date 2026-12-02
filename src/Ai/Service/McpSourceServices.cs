using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ai.Integrations;
using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Ai;

// STOPGAP until base 1.1's asking half (CODE-07, C-14): this app ASKS JulOS for a key with the scope `tools` by the connect protocol (JulOS grants; the same protocol as the one JulOS asks `ai` with, roles reversed).
// Ported in spirit from JulOS (AiLinkService, the asking side of A4).

/// <summary>What stays on the server between pressing "Connect with JulOS" and the return: the verifier and the addresses, bound to the SESSION, used once, 10 minutes. Only in memory (a restart means: connect again).</summary>
public sealed class McpLinkFlows(TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public sealed record Flow(Guid SessionId, string Verifier, string Base, string? Inner, bool Private, bool Dev, string Return, DateTimeOffset Expires);
    private readonly ConcurrentDictionary<string, Flow> _flows = new();

    public string Start(Guid sessionId, string baseUrl, string? inner, bool priv, bool dev, string ret, out string verifier)
    {
        var now = clock.GetUtcNow();
        foreach (var (k, v) in _flows) if (v.Expires <= now) _flows.TryRemove(k, out _);
        if (_flows.Count > 200) throw new InvalidOperationException("too many open steps");
        var state = AppLinkRules.Base64Url(RandomNumberGenerator.GetBytes(32));
        verifier = AppLinkRules.Base64Url(RandomNumberGenerator.GetBytes(32));
        _flows[state] = new Flow(sessionId, verifier, baseUrl, inner, priv, dev, ret, now + Lifetime);
        return state;
    }

    /// <summary>Takes the step (once): only with the same session and while it lasts.</summary>
    public Flow? Take(string? state, Guid sessionId)
    {
        if (state is null || !_flows.TryGetValue(state, out var flow) || flow.SessionId != sessionId) return null;
        if (!_flows.TryRemove(state, out _) || flow.Expires <= clock.GetUtcNow()) return null;
        return flow;
    }
}

/// <summary>The addresses of JulOS, checked when entered: only the origin; https (plain http only to loopback in development); the local network only with the tick; an INNER address may be plain http, but only with the tick and only into the local network or this machine.</summary>
public static class McpAddress
{
    public static string Origin(string v) => v.Trim().TrimEnd('/').ToLowerInvariant();

    public static string? Problem(string? value, bool allowPrivate, bool dev, bool inner)
    {
        if (string.IsNullOrWhiteSpace(value)) return "The address is missing.";
        var v = value.Trim().TrimEnd('/');
        if (AppLinkRules.OriginOf(v) != v.ToLowerInvariant() || !Uri.TryCreate(v, UriKind.Absolute, out var u) || u.UserInfo.Length > 0) return "Only the address, for example https://julos.example.com (no path).";
        var host = u.Host.Trim('[', ']');
        var literal = IPAddress.TryParse(host, out var ip);
        if (u.Scheme == "http")
        {
            if (!inner) return dev && OutboundGuard.IsLoopbackName(u.Host) ? null : "The address is https (plain http only to localhost in development).";
            if (!allowPrivate && !dev) return "http only with the tick \"JulOS on the local network\".";
            if (literal && !OutboundGuard.InnerAllowed(ip!) && !(dev && IPAddress.IsLoopback(ip!))) return "http only to loopback or the local network, never public or link-local.";
            if (!literal && OutboundGuard.IsPublicLookingName(u.Host)) return "http only to a name on the local network (for example julos or julos.local).";
            return null;
        }
        if (u.Scheme != "https") return "Only https.";
        if (literal && !OutboundGuard.Allowed(ip!, new OutboundPolicy(allowPrivate, dev))) return IPAddress.IsLoopback(ip!) ? "Loopback is not allowed." : OutboundGuard.IsLocalNetwork(ip!) ? "An address on the local network needs the tick." : "This address is not allowed.";
        if (!literal && OutboundGuard.IsLoopbackName(u.Host) && !dev) return "localhost is not allowed.";
        return null;
    }
}

public sealed record JulosLinkStart(string Url, string? Inner, bool Private, string OwnBase);

/// <summary>
/// "Connect with JulOS": checks the addresses, keeps the verifier (bound to the session, once, 10 minutes) and returns the address at JulOS the browser goes to:
/// <c>{julos}/connect?app=AI&amp;return={this app}/mcp/source/return&amp;want=tools&amp;state&amp;code_challenge&amp;code_challenge_method=S256</c>. A dangerous step (AUTH-15: it adds a source of tools): it needs the fresh proof. Permission <c>ai.write</c>.
/// </summary>
public sealed class StartJulosLink(McpLinkFlows flows) : Service<JulosLinkStart, string>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.write") { StepUp = "ai.mcp" };

    public const string ReturnPath = "/mcp/source/return";

    protected override Error? Validate(JulosLinkStart input) => Check(input) is { } p ? Error.Invalid("invalid", p) : null;

    private static string? Check(JulosLinkStart i)
    {
        var dev = Uri.TryCreate(i.OwnBase, UriKind.Absolute, out var own) && own.Scheme == "http" && OutboundGuard.IsLoopbackName(own.Host);       // this app itself runs in development
        if (McpAddress.Problem(i.Url, i.Private, dev, inner: false) is { } p) return "Address: " + p;
        if (!string.IsNullOrWhiteSpace(i.Inner) && McpAddress.Problem(i.Inner, i.Private, dev, inner: true) is { } ip) return "Inner address: " + ip;
        return null;
    }

    protected override ValueTask<Result<string>> Run(Call<JulosLinkStart> c)
    {
        var i = c.In;
        var dev = Uri.TryCreate(i.OwnBase, UriKind.Absolute, out var own) && own.Scheme == "http" && OutboundGuard.IsLoopbackName(own.Host);
        var ret = i.OwnBase.TrimEnd('/') + ReturnPath;
        var state = flows.Start(c.Caller.SessionId, McpAddress.Origin(i.Url), string.IsNullOrWhiteSpace(i.Inner) ? null : McpAddress.Origin(i.Inner), i.Private, dev, ret, out var verifier);
        return ValueTask.FromResult<Result<string>>(AppLinkRules.WithQuery(McpAddress.Origin(i.Url) + "/connect", ("app", "AI"), ("return", ret), ("want", "tools"), ("state", state), ("code_challenge", AppLinkRules.S256(verifier)), ("code_challenge_method", "S256")));
    }
}

public sealed record JulosLinkReturn(string? State, string? Iss, string? Code, string? Error);

/// <summary>
/// The way back from JulOS: takes the step (state: only in memory, this session, once, 10 minutes), checks <c>iss</c> (the address the person was sent to), exchanges the code at <c>{inner or public}/api/connect/token</c> and keeps the key
/// of JulOS encrypted (key store of the base). The key never reaches the browser and never a log or the history. Returns the German-free short result: null = linked, else a text for the page. Permission <c>ai.write</c>.
/// </summary>
public sealed class CompleteJulosLink(McpLinkFlows flows, McpSourceStore store, ToolHttp http, AuditStore audit, ILogger<CompleteJulosLink> log) : Service<JulosLinkReturn, string?>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.write");

    protected override async ValueTask<Result<string?>> Run(Call<JulosLinkReturn> c)
    {
        var flow = flows.Take(c.In.State, c.Caller.SessionId);
        if (flow is null) return "The step has expired or does not belong to this session. Please connect again.";
        if (c.In.Error is not null) return c.In.Error == "access_denied" ? "JulOS was not connected (cancelled)." : "JulOS refused.";
        // iss: the address the person was sent to (RFC 9207); a code of another place is never exchanged
        if (c.In.Iss is not { } iss || McpAddress.Origin(iss) != flow.Base) return "The answer does not come from the JulOS this app sent you to.";
        if (c.In.Code is not { Length: > 0 and <= 200 } code) return "The answer of JulOS has no code.";
        var innerHttp = flow.Inner is not null && flow.Inner.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        using var client = http.Create(new OutboundPolicy(flow.Private, flow.Dev), innerHttp);
        using var request = new HttpRequestMessage(HttpMethod.Post, (flow.Inner ?? flow.Base) + "/api/connect/token")
        { Content = new StringContent(JsonSerializer.Serialize(new { code, code_verifier = flow.Verifier, @return = flow.Return }), Encoding.UTF8, "application/json") };
        try
        {
            using var response = await client.SendAsync(request, c.Ct);
            var buffer = new char[64 * 1024];
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(c.Ct), Encoding.UTF8);
            var text = new string(buffer, 0, await reader.ReadBlockAsync(buffer, c.Ct));
            if (!response.IsSuccessStatusCode) { await audit.AddAsync(c.Caller.Name, "mcp.source.failed", c.Client.Address, $"exchange refused ({(int)response.StatusCode})", c.Ct); return "JulOS did not accept the code. Please connect again."; }
            using var doc = JsonDocument.Parse(text);
            var key = doc.RootElement.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
            var scopes = doc.RootElement.TryGetProperty("scopes", out var s) && s.ValueKind == JsonValueKind.Array ? s.EnumerateArray().Select(x => x.GetString()).ToArray() : [];
            if (key is not { Length: > 0 and <= 400 } || !scopes.Contains("tools")) { await audit.AddAsync(c.Caller.Name, "mcp.source.failed", c.Client.Address, "answer without key or scope tools", c.Ct); return "The answer of JulOS is not what was expected (no key with the right tools)."; }
            await store.SaveAsync(flow.Base, flow.Inner, flow.Private, flow.Dev, key, c.Ct);
            await audit.AddAsync(c.Caller.Name, "mcp.source.link", c.Client.Address, flow.Base, c.Ct);      // never the key
            return (string?)null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            log.LogWarning("MCP: the exchange with JulOS failed ({Type})", e.GetType().Name);
            await audit.AddAsync(c.Caller.Name, "mcp.source.failed", c.Client.Address, "exchange not reachable", c.Ct);
            return "JulOS is not reachable for the exchange.";
        }
    }
}

/// <summary>Disconnects JulOS: asks JulOS to take the key away (<c>DELETE /api/connect/me</c>) and forgets the key here in any case. No proof (it narrows). Permission <c>ai.write</c>.</summary>
public sealed class ForgetJulos(McpSourceStore store, ToolHttp http, AuditStore audit) : Service<None, bool>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.write");

    protected override async ValueTask<Result<bool>> Run(Call<None> c)
    {
        var source = await store.GetAsync(c.Ct);
        if (source is null) return true;
        var reached = false;
        if (await store.KeyAsync(c.Ct) is { } key)
        {
            try
            {
                using var client = http.Create(new OutboundPolicy(source.Private, source.Dev), source.Inner is not null && source.Inner.StartsWith("http://", StringComparison.OrdinalIgnoreCase));
                using var request = new HttpRequestMessage(HttpMethod.Delete, (source.Inner ?? source.Base) + "/api/connect/me");
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
                using var response = await client.SendAsync(request, c.Ct);
                reached = (int)response.StatusCode is 204 or 401;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
        }
        await store.ForgetAsync(c.Ct);
        await audit.AddAsync(c.Caller.Name, "mcp.source.unlink", c.Client.Address, reached ? source.Base : source.Base + " (not reached)", c.Ct);
        return reached;
    }
}
