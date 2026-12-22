using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Ai.Integrations;
using Base.Core;
using Base.Service;
using Npgsql;

namespace Ai;

// The three calls of the contract for apps (docs/GATEWAY.md). They are services of the area Door: they run only after the access of the gateway passed (GatewayRoutes marks the request), they get no caller
// and no permission. They are Op.Execute: they call a provider (another server) and must hold no connection of the request; their statements run in the stores of Logic/ on connections of their own,
// which is why they are exempt from the trip budget (PERF-01, PERF-02). They return refusals as Error (see Gw), the routes write them in the shape of the contract.

/// <summary>The app that asks (found by its key) and, for a chat, the person label.</summary>
public sealed record GatewayCall(AiApp App);

/// <summary>GET /models: the models this app may use. 503 ai_disabled while the AI is off.</summary>
[NoTool("a door for other apps, never a tool")]
public sealed class GatewayModels(ModelCatalog catalog, AiSettingsStore settings) : Service<GatewayCall, ModelsResponseDto>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override async ValueTask<Result<ModelsResponseDto>> Run(Call<GatewayCall> c)
    {
        var s = await settings.ReadAsync(c.Ct);
        if (!s.Enabled) return Gw.Fail(new AiFail(503, "ai_disabled", "Der KI-Zugang ist ausgeschaltet."));
        var list = await catalog.ListAsync(c.In.App.Allowed, c.Ct, c.In.App.Sensitive);
        var def = s.DefaultModel is { } d && AiRules.Allows(c.In.App.Allowed, d) ? d : null;
        return new ModelsResponseDto([.. list.Models.Select(m => new ApiModelDto(m.Id, m.Provider, m.Name, m.Efforts, m.Default))], def, [.. list.Unavailable]);
    }
}

/// <summary>GET /usage: the own usage and budget of the app and its last 7 days.</summary>
[NoTool("a door for other apps, never a tool")]
public sealed class GatewayUsage(AiUsageStore usage) : Service<GatewayCall, UsageResponseDto>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override async ValueTask<Result<UsageResponseDto>> Run(Call<GatewayCall> c)
    {
        var app = c.In.App;
        var budget = await usage.BudgetAsync(app, c.Ct);
        var rows = await usage.ListAsync(app.Id, 7, c.Ct);
        return new UsageResponseDto(app.Name, GatewayChat.ToDto(budget), budget.Warning ?? budget.Exceeded, app.RatePerMinute,
            [.. rows.Select(r => new UsageDayDto(r.Day.ToString("yyyy-MM-dd"), r.Provider + "/" + r.Model, r.Requests, r.TokensIn, r.TokensOut))]);
    }
}

/// <summary>Where a chat writes while it runs: a stream of events, or nothing (the answer is then returned whole). Implemented by the route.</summary>
public interface IChatSink
{
    bool Streaming { get; }
    /// <summary>The warning before the call (X-AI-Budget-Warning); set before the body starts.</summary>
    void Header(string warning);
    ValueTask StartAsync(string id, string model, CancellationToken ct);
    ValueTask TextAsync(string piece, CancellationToken ct);
    ValueTask DoneAsync(DoneEventDto done, CancellationToken ct);
    ValueTask ErrorAsync(AiErrorBody error, CancellationToken ct);
}

/// <summary>The app, the person label (never logged, never sent to a provider), the parsed body and where to write.</summary>
public sealed record ChatCall(AiApp App, string? Person, ChatRequestDto Body, IChatSink Sink);

/// <summary>The whole answer, or null when the answer was streamed (or failed after it started and the failure was streamed too).</summary>
public sealed record ChatOutcome(ChatResponseDto? Whole);

/// <summary>
/// POST /chat, as a whole or as a stream. Ported from JulOS (AiGateway.ChatAsync, ParseAsync) with the additions of 2026-12-01: the reserve for the owner (Codex), the fallback model, PDFs. Nothing of the content of a request or an answer
/// is stored or logged; a refused request never reaches a provider; the booking is the larger of what the provider reports and the own estimate (an abort books at least maxTokens).
/// </summary>
[NoTool("a door for other apps, never a tool")]
public sealed class GatewayChat(ProviderRegistry registry, AiSettingsStore settings, AiUsageStore usage, AiAppStore apps, AiConcurrency concurrency, BudgetReservations reservations, CodexReserve reserve, LimitNotices limits, FallbackNotices fallbackNotices, TimeProvider time, ILogger<GatewayChat> log) : Service<ChatCall, ChatOutcome>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    private static readonly string[] ImageTypes = ["image/png", "image/jpeg", "image/gif", "image/webp"];
    public const int MaxImages = 10;
    public static BudgetDto ToDto(AiBudget b) => new(new BudgetPartDto(b.DayUsed, b.DayLimit), new BudgetPartDto(b.MonthUsed, b.MonthLimit));

    private sealed record Target(IAiProvider Provider, AiChatRequest Request);

    protected override async ValueTask<Result<ChatOutcome>> Run(Call<ChatCall> c)
    {
        var (app, person, dto, sink) = c.In;
        var ct = c.Ct;

        // ---- the input ----
        var (request, providerId, parseFail) = Parse(app, dto, (await settings.ReadAsync(ct)).DefaultModel);
        if (parseFail is not null || request is null) return Gw.Fail(parseFail!);

        // ---- the provider (and the fallback, when the first one is at its limit before the call) ----
        var (primary, fail) = await ResolveAsync(providerId, request, ct);
        var usedFallback = false;
        if (fail is not null && fail.Code == "plan_limit" && await FallbackAsync(app, request, ct) is { } first) { (primary, fail) = (first.Target, null); providerId = first.Provider; request = first.Request; usedFallback = true; }
        if (fail is not null || primary is null) return Gw.Fail(fail!);

        // ---- the budgets (the app, then the person across all apps) ----
        DateTimeOffset Resets(string which)
        {
            var now = time.GetUtcNow();
            return which == "day" ? new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero) : new DateTimeOffset(new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1), TimeSpan.Zero);
        }
        // What this call may cost: the input estimate plus maxTokens. Reserved (with the check, in one step) so that calls running at the same time see each other (audit finding 6).
        var estimatedIn = request.Messages.Sum(m => AiText.EstimateTokens(m.Text) + (m.Images?.Count ?? 0) * AiRules.TokensPerImage + (m.Documents?.Sum(d => d.EstimatedTokens) ?? 0));
        var reserved = estimatedIn + request.MaxTokens;
        var s = await settings.ReadAsync(ct);
        var (personDay, personMonth) = (s.PersonDayTokens, s.PersonMonthTokens);
        var checkPerson = person is not null && (personDay is not null || personMonth is not null);
        static string? Warn(AiBudget appBudget, AiBudget? personBudget) => appBudget.Warning ?? AiRules.PersonScope(personBudget?.Warning);
        AiBudget before; AiBudget? personBefore;
        await reservations.Gate.WaitAsync(ct);
        try
        {
            // booked plus the reservations of the OTHER running calls; a single call may still overshoot by its own size (it is not counted against itself)
            before = BudgetReservations.With(await usage.BudgetAsync(app, ct), reservations.ReservedForApp(app.Id));
            if (before.Exceeded is { } scope)
                return Gw.Fail(new AiFail(429, "budget_exceeded", scope == "day" ? "Das Tagesbudget dieser App ist aufgebraucht." : "Das Monatsbudget dieser App ist aufgebraucht.", scope, Resets(scope)));
            personBefore = checkPerson ? BudgetReservations.With(await usage.PersonBudgetAsync(person!, personDay, personMonth, ct), reservations.ReservedForPerson(person!)) : null;
            if (personBefore?.Exceeded is { } pscope)
                return Gw.Fail(new AiFail(429, "budget_exceeded", pscope == "day" ? "Das Tagesbudget für diese Person ist aufgebraucht." : "Das Monatsbudget für diese Person ist aufgebraucht.", AiRules.PersonScope(pscope), Resets(pscope)));
            if (!concurrency.TryEnter(app.Id)) return Gw.Fail(new AiFail(429, "too_many_requests", $"Höchstens {AiRules.MaxConcurrentPerApp} Anfragen gleichzeitig.", RetryAfter: 5));
            reservations.Reserve(app.Id, person, reserved);
        }
        finally { reservations.Gate.Release(); }

        var id = "req_" + Guid.NewGuid().ToString("N")[..16];
        var watch = Stopwatch.StartNew();
        var text = new StringBuilder();
        AiUsage? reported = null;
        var recorded = false; var started = false; long tin = 0, tout = 0;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(AiRules.MaxDuration);
        string Model() => providerId + "/" + request.Model;

        async Task<AiBudget> Record(string result, bool timedOut = false)
        {
            recorded = true;
            // booked: the larger of the provider's report and the estimate; an abort without a report costs at least maxTokens (AiRules.Book). Under the model that really answered.
            (tin, tout) = AiRules.Book(reported?.InputTokens ?? 0, reported?.OutputTokens ?? 0, estimatedIn, AiText.EstimateTokens(text.ToString()), result == "aborted" || timedOut, request.MaxTokens);
            try { await usage.RecordAsync(app.Id, providerId, request.Model, result, tin, tout, watch.ElapsedMilliseconds, person, fallback: usedFallback); await apps.TouchAsync(app.Id); }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogError(e, "AI: usage could not be booked"); }
            var booked = await usage.BudgetAsync(app, CancellationToken.None);
            if (usedFallback) await fallbackNotices.TellAsync(app, Model());          // D-5: the fallback model may cost money: one notice per app and day
            await limits.CheckAsync(app, booked);          // 80 % and 100 % of the monthly limit: one notice each to the admins (D-1)
            return booked;
        }
        async Task<AiBudget?> PersonNow() => checkPerson ? await usage.PersonBudgetAsync(person!, personDay, personMonth, CancellationToken.None) : null;

        try
        {
            if (Warn(before, personBefore) is { } w0) sink.Header(w0);
            var chunks = primary.Provider.ChatAsync(primary.Request, cts.Token).GetAsyncEnumerator(cts.Token);
            bool has;
            try { has = await chunks.MoveNextAsync(); }     // a provider failure before the first piece is still a real HTTP error
            catch (AiProviderException e) when (e.Code == "plan_limit" && !usedFallback)
            {
                // the provider is at its limit: ONE try with the fallback model, never a second, never for another error
                if (await FallbackAsync(app, request, ct) is not { } fb) throw;
                await chunks.DisposeAsync();
                (providerId, request, usedFallback) = (fb.Provider, fb.Request, true);
                chunks = fb.Target.Provider.ChatAsync(request, cts.Token).GetAsyncEnumerator(cts.Token);
                has = await chunks.MoveNextAsync();
            }
            await using (chunks)
            {
                if (sink.Streaming) { started = true; await sink.StartAsync(id, Model(), cts.Token); }
                while (has)
                {
                    var chunk = chunks.Current;
                    if (chunk.Text is { Length: > 0 } piece)
                    {
                        if (text.Length + piece.Length > AiRules.MaxResponseChars) throw new AiProviderException("provider_error", "Die Antwort ist länger als erlaubt.");
                        text.Append(piece);
                        if (sink.Streaming) await sink.TextAsync(piece, cts.Token);
                    }
                    if (chunk.Usage is { } u) reported = u;
                    has = await chunks.MoveNextAsync();
                }
            }
            var after = await Record("ok");
            var warning = Warn(after, await PersonNow());   // a fallback never hides a budget warning: it has a field of its own
            var used = new UsageDto(tin, tout);
            if (sink.Streaming) { await sink.DoneAsync(new DoneEventDto(id, Model(), used, ToDto(after), warning, usedFallback ? true : null), cts.Token); return new ChatOutcome(null); }
            return new ChatOutcome(new ChatResponseDto(id, Model(), text.ToString(), used, ToDto(after), warning, usedFallback ? true : null));
        }
        catch (Exception e) when (ct.IsCancellationRequested && (e is OperationCanceledException or IOException or ObjectDisposedException))
        {
            // the caller is gone: the provider call was cancelled with the token
            if (!recorded) await Record("aborted");
            return new ChatOutcome(null);
        }
        catch (Exception e)
        {
            var failure = e switch
            {
                AiProviderException pe => FromProvider(pe),
                OperationCanceledException => new AiFail(504, "timeout", "Die Anfrage hat zu lange gedauert."),
                _ => new AiFail(503, "provider_unavailable", "Der Anbieter ist gerade nicht erreichbar."),
            };
            // the log names only app, model and a code, never a content
            log.LogWarning("AI: request of {App} to {Model} failed: {Code} ({Type})", app.Name, Model(), failure.Code, e.GetType().Name);
            if (!recorded) await Record("failed", failure.Code == "timeout");
            if (!started) return Gw.Fail(failure);
            try { await sink.ErrorAsync(new AiErrorBody(new AiErrorDto(failure.Code, failure.Message)), CancellationToken.None); } catch (Exception w) when (w is OperationCanceledException or IOException) { }
            return new ChatOutcome(null);
        }
        finally
        {
            // booked first, then released: there is no moment where neither the booking nor the reservation counts
            try { if (!recorded) await Record("aborted"); }
            finally { concurrency.Leave(app.Id); reservations.Release(app.Id, person, reserved); }
        }
    }

    public static AiFail FromProvider(AiProviderException e) => e.Code switch
    {
        "plan_limit" => new AiFail(429, "plan_limit", e.Message),
        "timeout" => new AiFail(504, "timeout", e.Message),
        "bad_request" => new AiFail(400, "bad_request", e.Message),
        "unsupported_input" => new AiFail(400, "unsupported_input", e.Message),
        "provider_error" => new AiFail(502, "provider_error", e.Message),
        "not_signed_in" => new AiFail(503, "provider_not_ready", e.Message),
        _ => new AiFail(503, "provider_unavailable", e.Message),
    };

    /// <summary>
    /// The provider for a model: it must be on (for apps), list the model (the list of GET /models, kept for a minute: a made-up name reaches neither the provider nor a table), take what the message carries (a PDF) and, for Codex, the plan must be below
    /// the reserve of the owner. A failure is the refusal to write; "plan_limit" is the one the fallback may answer.
    /// </summary>
    private async Task<(Target? Target, AiFail? Fail)> ResolveAsync(string providerId, AiChatRequest request, CancellationToken ct)
    {
        var provider = (await registry.ActiveAsync(ct, forApps: true)).FirstOrDefault(p => p.Id == providerId);
        if (provider is null)
        {
            // the Codex bridge is on, but its self-test is not green: off for apps
            var unverified = providerId == "codex" && (await registry.ActiveAsync(ct)).Any(p => p.Id == "codex");
            return (null, unverified ? new AiFail(503, "provider_unverified", "Der Selbsttest des Codex-Containers ist nicht grün; die Brücke bleibt für Apps aus.") : new AiFail(503, "provider_off", "Dieser Anbieter ist nicht eingeschaltet."));
        }
        try
        {
            if (!(await registry.ModelsAsync(provider, ct)).Any(m => m.Id == request.Model)) return (null, new AiFail(400, "unknown_model", "Dieses Modell kennt der Anbieter nicht (siehe GET /models)."));
        }
        catch (AiProviderException e) { return (null, FromProvider(e)); }
        catch (Exception e) when (e is HttpRequestException or IOException) { return (null, new AiFail(503, "provider_unavailable", "Der Anbieter ist gerade nicht erreichbar.")); }
        if (request.Messages.Any(m => m.Documents is { Count: > 0 }) && !provider.SupportsPdf)
            return (null, new AiFail(400, "unsupported_input", "Dieser Anbieter nimmt keine PDFs."));
        if (request.Messages.Any(m => m.Images is { Count: > 0 }) && !provider.SupportsImages)
            return (null, new AiFail(400, "unsupported_input", "Dieser Anbieter nimmt keine Bilder."));
        if (providerId == "codex" && (await reserve.StateAsync(ct)) is { StopUntil: { } until })
            return (null, new AiFail(429, "plan_limit", "Die Reserve des Besitzers gilt: das Kontingent der Codex-Brücke ist für Apps aufgebraucht.", ResetsAt: until));
        return (new Target(provider, request), null);
    }

    /// <summary>
    /// The fallback of the app (a model of its allowed list, set by the owner), or null: none set, a sensitive app and a provider that is not trusted, the model is not served now, or the input does not fit it.
    /// One try only: the caller never asks again for the answer of a fallback.
    /// </summary>
    private async Task<(Target Target, string Provider, AiChatRequest Request)?> FallbackAsync(AiApp app, AiChatRequest request, CancellationToken ct)
    {
        if (app.FallbackModel is not { } model || !AiRules.TrySplitModel(model, out var provider, out var name)) return null;
        if (!AiRules.Allows(app.Allowed, model) || app.Sensitive && !AiRules.IsTrusted(provider)) return null;
        var fallbackRequest = request with { Model = name };
        var (target, fail) = await ResolveAsync(provider, fallbackRequest, ct);
        return fail is not null || target is null ? null : (target, provider, fallbackRequest);
    }

    /// <summary>Checks the body and returns the request for the provider (the model without its provider prefix), and the provider.</summary>
    private static (AiChatRequest? Request, string Provider, AiFail? Fail) Parse(AiApp app, ChatRequestDto dto, string? defaultModel)
    {
        static AiFail Bad(string message, string code = "bad_request") => new(400, code, message);
        if (dto.Messages is not { Length: > 0 } raw) return (null, "", Bad("messages fehlt."));
        if (raw.Length > AiRules.MaxMessages) return (null, "", Bad($"Höchstens {AiRules.MaxMessages} Nachrichten."));

        var messages = new List<AiMessage>(); var images = 0; var docs = 0; var bytes = 0;
        foreach (var m in raw)
        {
            if (m is null) return (null, "", Bad("Eine Nachricht darf nicht null sein."));
            if (m.Role is not ("system" or "user" or "assistant")) return (null, "", Bad("Die Rolle einer Nachricht ist system, user oder assistant."));
            var textBuilder = new StringBuilder(); var pics = new List<AiImage>(); var pdfs = new List<AiDocument>();
            if (m.Content.ValueKind == JsonValueKind.String) textBuilder.Append(m.Content.GetString());
            else if (m.Content.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in m.Content.EnumerateArray())
                {
                    var type = part.ValueKind == JsonValueKind.Object && part.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                    if (type == "text" && part.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String) textBuilder.Append(tx.GetString());
                    else if (type is "image" or "document")
                    {
                        if (!app.AllowFiles) return (null, "", new AiFail(403, "files_not_allowed", type == "image" ? "Diese App darf keine Bilder senden." : "Diese App darf keine Dateien senden."));
                        var mediaType = part.TryGetProperty("mediaType", out var mt) && mt.ValueKind == JsonValueKind.String ? mt.GetString() : null;
                        var data = part.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                        if (type == "image")
                        {
                            if (mediaType is null || !ImageTypes.Contains(mediaType) || string.IsNullOrEmpty(data) || !System.Buffers.Text.Base64.IsValid(data)) return (null, "", Bad("Ein Bild braucht mediaType (png, jpeg, gif, webp) und data (Base64)."));
                            if (++images > MaxImages) return (null, "", Bad($"Höchstens {MaxImages} Bilder."));
                            pics.Add(new AiImage(mediaType, data));
                        }
                        else
                        {
                            if (mediaType != "application/pdf" || string.IsNullOrEmpty(data) || !System.Buffers.Text.Base64.IsValid(data)) return (null, "", Bad("Ein Dokument braucht mediaType application/pdf und data (Base64)."));
                            if (++docs > AiRules.MaxDocuments) return (null, "", Bad($"Höchstens {AiRules.MaxDocuments} Dokumente."));
                            pdfs.Add(new AiDocument(mediaType, data, AiRules.PdfTokens(data)));
                        }
                    }
                    else return (null, "", Bad("Ein Teil einer Nachricht ist text, image oder document."));
                }
            }
            else return (null, "", Bad("content ist ein Text oder eine Liste von Teilen."));
            var text = textBuilder.ToString();
            bytes += Encoding.UTF8.GetByteCount(text);
            if (bytes > AiRules.MaxTextBytes) return (null, "", new AiFail(413, "request_too_large", "Der Text ist zu lang."));
            messages.Add(new AiMessage(m.Role, text, pics.Count > 0 ? pics : null, pdfs.Count > 0 ? pdfs : null));
        }
        if (messages[^1].Role == "system" || messages.All(m => m.Role == "system")) return (null, "", Bad("Die letzte Nachricht muss user oder assistant sein."));
        if (!AiRules.ValidEffort(dto.Effort)) return (null, "", Bad("effort ist minimal, low, medium, high oder xhigh."));
        var maxTokens = dto.MaxTokens ?? AiRules.DefaultMaxTokens;
        if (maxTokens is < 1 or > AiRules.MaxMaxTokens) return (null, "", Bad($"maxTokens liegt zwischen 1 und {AiRules.MaxMaxTokens}."));

        var wanted = string.IsNullOrWhiteSpace(dto.Model) || dto.Model == "default" ? defaultModel : dto.Model;
        if (wanted is null) return (null, "", Bad("Es ist kein Standardmodell eingestellt; ein Modell als anbieter/modell angeben.", "no_default_model"));
        if (!AiRules.TrySplitModel(wanted, out var provider, out var model)) return (null, "", Bad("Das Modell ist anbieter/modell, zum Beispiel openai/gpt-4.1."));
        if (!AiRules.Allows(app.Allowed, wanted) || app.Sensitive && !AiRules.IsTrusted(provider)) return (null, "", new AiFail(403, "model_not_allowed", "Diese App darf dieses Modell nicht benutzen."));
        return (new AiChatRequest(model, messages, dto.Effort, maxTokens), provider, null);
    }
}
