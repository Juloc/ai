using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Ai.Integrations;

namespace Ai;

/// <summary>
/// The handover of the key for <c>apps.manage</c> to JulOS after a one-click install from the store (docs/MCP.md, decision 749). When this app is linked to a hub whose connection holds the right <c>aihost</c>, and no handover is recorded for the hub key of this link,
/// it makes a key for the hub with <see cref="HubGrantKeys"/> (scope <c>apps.manage</c>, replacing an earlier one) and posts it: <c>POST {hub}/api/ai/v1/handover</c>, <c>Authorization: Bearer</c> the hub key, body <c>{"key":"..."}</c>.
/// <list type="bullet">
/// <item>204: recorded as done for this hub key. A new install link or a reconnect makes a new hub key, so it is done again.</item>
/// <item>403: the link did not come from the store; recorded as refused, one log line with the code, never retried for this hub key.</item>
/// <item>Anything else (401, 400, 5xx, not reached): tried again after 1 minute, then twice as long up to 1 hour.</item>
/// </list>
/// The key travels only in the request body: it is never logged and never stored (the base keeps only its hash).
/// </summary>
public sealed partial class HubHandoverWorker(AppConnections connections, HubGrantKeys keys, HubHandoverStore store, ToolHttp http, TimeProvider time, ILogger<HubHandoverWorker> log) : BackgroundService
{
    public const string Scope = AiRules.ManageScope, HubScope = "aihost", Path = "/api/ai/v1/handover";
    public static readonly TimeSpan Idle = TimeSpan.FromMinutes(1), MaxBackoff = TimeSpan.FromHours(1);

    private int _failures;
    private string? _failingFor;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var wait = Idle;
            try { wait = await StepAsync(stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) { log.LogWarning("Handover to the hub: a turn failed ({Type})", e.GetType().Name); wait = Backoff(++_failures); }
            try { await Task.Delay(wait, time, stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>The wait before attempt number <paramref name="failures"/> + 1: 1 minute, doubling, at most 1 hour.</summary>
    public static TimeSpan Backoff(int failures) => failures <= 0 ? Idle : TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, Idle.Ticks << Math.Min(failures - 1, 6)));

    /// <summary>One turn (the tests call it): does the handover when one is due. Returns how long to wait before the next turn.</summary>
    public async Task<TimeSpan> StepAsync(CancellationToken ct)
    {
        if (await connections.GetHubAsync(ct) is not { } hub || !hub.Scopes.Contains(HubScope, StringComparer.Ordinal)) { _failures = 0; return Idle; }
        var generation = ConnectRules.Hash(hub.Key);
        if (await store.GetAsync(hub.Origin, ct) is { } seen && seen.KeyHash == generation) return Idle;          // done or refused for this link
        if (_failingFor != generation) { _failingFor = generation; _failures = 0; }

        var made = await keys.MakeAsync([Scope], ct);
        if (!made.Ok) { log.LogWarning("Handover to the hub: no key made ({Code})", made.Error!.Code); return Backoff(++_failures); }

        var status = 0; var code = "";
        try
        {
            using var client = http.Create();
            using var request = new HttpRequestMessage(HttpMethod.Post, hub.Base.TrimEnd('/') + Path) { Content = new StringContent(JsonSerializer.Serialize(new { key = made.Value.Key }), Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", hub.Key);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
            status = (int)response.StatusCode;
            if (status == 403) code = CodeOf(await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException && !ct.IsCancellationRequested) { }

        if (status == (int)HttpStatusCode.NoContent)
        {
            await store.SetAsync(hub.Origin, generation, HubHandoverStore.Done, ct);
            _failures = 0;
            return Idle;
        }
        if (status == (int)HttpStatusCode.Forbidden)
        {
            await store.SetAsync(hub.Origin, generation, HubHandoverStore.Refused, ct);
            log.LogWarning("Handover to the hub refused ({Code}); not tried again for this link.", code);
            _failures = 0;
            return Idle;
        }
        log.LogWarning("Handover to the hub failed ({Status}); trying again later.", status == 0 ? "not reached" : status.ToString());
        return Backoff(++_failures);
    }

    /// <summary>The stable code of a refusal (<c>code</c> or <c>error</c> of a JSON body, also inside an <c>error</c> object) when it is a plain name; else <c>forbidden</c>. Never any other text of the answer.</summary>
    private static string CodeOf(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object) root = err;          // {"error":{"code":"..."}}
            foreach (var name in new[] { "code", "error" })
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s && CodeName().IsMatch(s)) return s;
        }
        catch (JsonException) { }
        return "forbidden";
    }

    [GeneratedRegex("^[a-z_]{1,40}$")]
    private static partial Regex CodeName();
}
