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
/// POST /chat, as a whole or as a stream. Ported from JulOS (AiGateway.ChatAsync, ParseAsync) with the additions of 2026-12-01: the reserve for the owner (Codex), the fallback model, PDFs, and of 2026-12-24: the order of the app (<see cref="Candidates"/>). Nothing of the content of a request or an answer
/// is stored or logged; a refused request never reaches a provider; the booking is the larger of what the provider reports and the own estimate (an abort books at least maxTokens).
/// </summary>
[NoTool("a door for other apps, never a tool")]
public sealed class GatewayChat(ProviderRegistry registry, AiSettingsStore settings, AiUsageStore usage, AiAppStore apps, AiConcurrency concurrency, BudgetReservations reservations, CodexReserve reserve, LimitNotices limits, FallbackNotices fallbackNotices, PurposeStore purposes, TimeProvider time, ILogger<GatewayChat> log) : Service<ChatCall, ChatOutcome>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    private static readonly string[] ImageTypes = ["image/png", "image/jpeg", "image/gif", "image/webp"];
    public const int MaxImages = 10;
    public static BudgetDto ToDto(AiBudget b) => new(new BudgetPartDto(b.DayUsed, b.DayLimit), new BudgetPartDto(b.MonthUsed, b.MonthLimit));

    private sealed record Target(IAiProvider Provider, string ProviderId, AiChatRequest Request);
    private static AiFail NotAllowed => new(403, "model_not_allowed", "Diese App darf dieses Modell nicht benutzen.");

    protected override async ValueTask<Result<ChatOutcome>> Run(Call<ChatCall> c)
    {
        var (app, person, dto, sink) = c.In;
        var ct = c.Ct;

        // ---- the input; the choice for the purpose goes before the model the call names (an app with an order ignores the named one) ----
        var (choice, badPurpose) = await purposes.ChoiceAsync(app.Id, dto.Purpose, PurposeRules.Text, ct);
        if (badPurpose is not null) return Gw.Fail(badPurpose);
        if (choice is not null && !Candidates.Released(app.ModelOrder, choice)) choice = null;          // a choice outside the order (also a stored old one) is as if automatic
        var order = app.ModelOrder ?? [];
        var ordered = app.ModelOrder is not null;          // an emptied order is still an order: never back to the named model
        var (parsed, named, parseFail) = Parse(app, ordered ? dto : dto with { Model = choice ?? dto.Model }, ordered ? null : (await settings.ReadAsync(ct)).DefaultModel, ordered);
        if (parseFail is not null || parsed is null) return Gw.Fail(parseFail!);

        // ---- the candidates, each tried once: here until one can take the call, and again while the first piece has not arrived ----
        var list = ordered
            ? Candidates.List(choice, null, null, order, app.OrderMode, await PlanLeftAsync(app, ct), await FreeModelsAsync(app, ct), isOrdered: true)
            : Candidates.List(null, named, app.FallbackModel, [], Candidates.ByOrder);
        if (list.Count == 0) return Gw.Fail(new AiFail(403, "order_empty", "Von der Reihenfolge dieser App ist kein Modell mehr erlaubt. Die Reihenfolge muss neu gewählt werden."));
        var next = 0;
        AiFail? first = null;
        // the next candidate that can take the call, or the refusal to answer with: the first one, or (with an order) a failure that no other model helps with
        async Task<(Target? Target, AiFail? Fail)> NextAsync()
        {
            while (next < list.Count)
            {
                var (target, fail) = await CandidateAsync(app, list[next++], parsed, ct);
                if (target is not null) return (target, null);
                first ??= fail;
                // without an order only a limit of the FIRST model lets the fallback step in, and whatever stops the fallback, the answer is the first refusal
                if (!ordered && next == 1 && fail!.Code is not ("plan_limit" or "no_credit")) break;
                if (ordered && !PassesOver(fail!.Code)) return (null, fail);
            }
            return (null, first);
        }

        var (current, noModel) = await NextAsync();
        if (current is null) return Gw.Fail(noModel!);
        var (request, providerId) = (current.Request, current.ProviderId);
        var usedFallback = next > 1;          // not the first of the list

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
        AiFail? refusal = null;          // what to answer when no candidate is left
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
            IAsyncEnumerator<AiChunk> chunks;
            bool has;
            while (true)
            {
                chunks = current.Provider.ChatAsync(request, cts.Token).GetAsyncEnumerator(cts.Token);
                try { has = await chunks.MoveNextAsync(); break; }          // a provider failure before the first piece is still a real HTTP error
                // the provider is at its limit (with an order also: not signed in, or it cannot take the input): the next candidate, never after the first piece and never for another error
                catch (AiProviderException e) when (e.Code is "plan_limit" or "no_credit" || ordered && e.Code is "not_signed_in" or "unsupported_input")
                {
                    await chunks.DisposeAsync();
                    first ??= FromProvider(e);
                    var (other, stop) = await NextAsync();
                    if (other is null) { refusal = stop; throw; }          // booked under the model that was called last
                    (current, request, providerId, usedFallback) = (other, other.Request, other.ProviderId, true);
                }
                catch { await chunks.DisposeAsync(); throw; }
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
            var failure = refusal ?? e switch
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
        "no_credit" => new AiFail(429, "no_credit", e.Message),
        "timeout" => new AiFail(504, "timeout", e.Message),
        "bad_request" => new AiFail(400, "bad_request", e.Message),
        "unsupported_input" => new AiFail(400, "unsupported_input", e.Message),
        "provider_error" => new AiFail(502, "provider_error", e.Message),
        "not_signed_in" => new AiFail(503, "provider_not_ready", e.Message),
        _ => new AiFail(503, "provider_unavailable", e.Message),
    };

    /// <summary>
    /// The provider for a model: it must be on (for apps), list the model (the list of GET /models, kept for a minute: a made-up name reaches neither the provider nor a table), take what the message carries (a PDF) and, for Codex, the plan must be below
    /// the reserve of the owner. A failure is the refusal to write.
    /// </summary>
    private async Task<(Target? Target, AiFail? Fail)> ResolveAsync(string providerId, AiChatRequest request, CancellationToken ct)
    {
        var (provider, off) = await GatewayProviders.ForAppsAsync(registry, providerId, ct);
        if (provider is null) return (null, off);
        if (await GatewayProviders.ListedAsync(registry, provider, request.Model, new AiFail(400, "unknown_model", "Dieses Modell kennt der Anbieter nicht (siehe GET /models)."), ct) is { } unlisted) return (null, unlisted);
        if (request.Messages.Any(m => m.Documents is { Count: > 0 }) && !provider.SupportsPdf)
            return (null, new AiFail(400, "unsupported_input", "Dieser Anbieter nimmt keine PDFs."));
        if (request.Messages.Any(m => m.Images is { Count: > 0 }) && !provider.SupportsImages)
            return (null, new AiFail(400, "unsupported_input", "Dieser Anbieter nimmt keine Bilder."));
        if (await GatewayProviders.ReserveAsync(reserve, providerId, ct) is { } stop) return (null, stop);
        return (new Target(provider, providerId, request), null);
    }

    /// <summary>The reasons of a refusal before the call that another model of the order may answer; every other one is the answer.</summary>
    private static bool PassesOver(string code) =>
        code is "model_not_allowed" or "provider_off" or "provider_unverified" or "provider_not_ready" or "plan_limit" or "no_credit" or "unsupported_input" or "unknown_model" or "paid_not_allowed";

    /// <summary>One candidate: it must be a model the app may use (a sensitive app: a trusted provider), then the provider's own checks.</summary>
    private async Task<(Target? Target, AiFail? Fail)> CandidateAsync(AiApp app, string wanted, AiChatRequest request, CancellationToken ct)
    {
        if (!AiRules.TrySplitModel(wanted, out var provider, out var name) || !AiRules.Allows(app.Allowed, wanted) || app.Sensitive && !AiRules.IsTrusted(provider))
            return (null, NotAllowed);
        return await ResolveAsync(provider, request with { Model = name }, ct);
    }

    /// <summary>For "most room": what each plan provider of the order has left, in percent. No reading: not in it.</summary>
    private async Task<IReadOnlyDictionary<string, double>?> PlanLeftAsync(AiApp app, CancellationToken ct)
    {
        if (app.OrderMode != Candidates.ByRoom || !app.ModelOrder!.Any(m => m.StartsWith("codex/", StringComparison.Ordinal))) return null;
        var state = await reserve.StateAsync(ct);
        return ProviderRoom.PlanLeftForApps(state.Plan, state.Percent) is { } left ? new Dictionary<string, double> { ["codex"] = left } : null;
    }

    /// <summary>For "most room": which models of the order cost nothing, from the lists that are kept already; the call never waits for one. Not known counts as paid.</summary>
    private async Task<Func<string, bool>?> FreeModelsAsync(AiApp app, CancellationToken ct)
    {
        if (app.OrderMode != Candidates.ByRoom) return null;
        var free = new HashSet<string>(StringComparer.Ordinal);
        var providers = app.ModelOrder!.Where(m => AiRules.TrySplitModel(m, out var p, out _) && !Candidates.IsPlan(p)).Select(m => m[..m.IndexOf('/')]).Distinct();
        foreach (var id in providers)
        {
            var (provider, _) = await GatewayProviders.ForAppsAsync(registry, id, ct);
            if (provider is not null) foreach (var m in registry.CachedModels(provider) ?? []) if (m.Free) free.Add(id + "/" + m.Id);
        }
        return free.Contains;
    }

    /// <summary>Checks the body and returns the request for the provider (the model without its provider prefix), and the provider.</summary>
    private static (AiChatRequest? Request, string? Model, AiFail? Fail) Parse(AiApp app, ChatRequestDto dto, string? defaultModel, bool ordered)
    {
        static AiFail Bad(string message, string code = "bad_request") => new(400, code, message);
        if (dto.Messages is not { Length: > 0 } raw) return (null, null, Bad("messages fehlt."));
        if (raw.Length > AiRules.MaxMessages) return (null, null, Bad($"Höchstens {AiRules.MaxMessages} Nachrichten."));

        var messages = new List<AiMessage>(); var images = 0; var docs = 0; var bytes = 0;
        foreach (var m in raw)
        {
            if (m is null) return (null, null, Bad("Eine Nachricht darf nicht null sein."));
            if (m.Role is not ("system" or "user" or "assistant")) return (null, null, Bad("Die Rolle einer Nachricht ist system, user oder assistant."));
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
                        if (!app.AllowFiles) return (null, null, new AiFail(403, "files_not_allowed", type == "image" ? "Diese App darf keine Bilder senden." : "Diese App darf keine Dateien senden."));
                        var mediaType = part.TryGetProperty("mediaType", out var mt) && mt.ValueKind == JsonValueKind.String ? mt.GetString() : null;
                        var data = part.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
                        if (type == "image")
                        {
                            if (mediaType is null || !ImageTypes.Contains(mediaType) || string.IsNullOrEmpty(data) || !System.Buffers.Text.Base64.IsValid(data)) return (null, null, Bad("Ein Bild braucht mediaType (png, jpeg, gif, webp) und data (Base64)."));
                            if (++images > MaxImages) return (null, null, Bad($"Höchstens {MaxImages} Bilder."));
                            pics.Add(new AiImage(mediaType, data));
                        }
                        else
                        {
                            if (mediaType != "application/pdf" || string.IsNullOrEmpty(data) || !System.Buffers.Text.Base64.IsValid(data)) return (null, null, Bad("Ein Dokument braucht mediaType application/pdf und data (Base64)."));
                            if (++docs > AiRules.MaxDocuments) return (null, null, Bad($"Höchstens {AiRules.MaxDocuments} Dokumente."));
                            pdfs.Add(new AiDocument(mediaType, data, AiRules.PdfTokens(data)));
                        }
                    }
                    else return (null, null, Bad("Ein Teil einer Nachricht ist text, image oder document."));
                }
            }
            else return (null, null, Bad("content ist ein Text oder eine Liste von Teilen."));
            var text = textBuilder.ToString();
            bytes += Encoding.UTF8.GetByteCount(text);
            if (bytes > AiRules.MaxTextBytes) return (null, null, new AiFail(413, "request_too_large", "Der Text ist zu lang."));
            messages.Add(new AiMessage(m.Role, text, pics.Count > 0 ? pics : null, pdfs.Count > 0 ? pdfs : null));
        }
        if (messages[^1].Role == "system" || messages.All(m => m.Role == "system")) return (null, null, Bad("Die letzte Nachricht muss user oder assistant sein."));
        if (!AiRules.ValidEffort(dto.Effort)) return (null, null, Bad("effort ist minimal, low, medium, high oder xhigh."));
        var maxTokens = dto.MaxTokens ?? AiRules.DefaultMaxTokens;
        if (maxTokens is < 1 or > AiRules.MaxMaxTokens) return (null, null, Bad($"maxTokens liegt zwischen 1 und {AiRules.MaxMaxTokens}."));

        // with an order the app's order says which model; the one the call names does not count
        if (ordered) return (new AiChatRequest("", messages, dto.Effort, maxTokens), null, null);
        var wanted = string.IsNullOrWhiteSpace(dto.Model) || dto.Model == "default" ? defaultModel : dto.Model;
        if (wanted is null) return (null, null, Bad("Es ist kein Standardmodell eingestellt; ein Modell als anbieter/modell angeben.", "no_default_model"));
        if (!AiRules.TrySplitModel(wanted, out var provider, out var model)) return (null, null, Bad("Das Modell ist anbieter/modell, zum Beispiel openai/gpt-4.1."));
        if (!AiRules.Allows(app.Allowed, wanted) || app.Sensitive && !AiRules.IsTrusted(provider)) return (null, null, NotAllowed);
        return (new AiChatRequest(model, messages, dto.Effort, maxTokens), wanted, null);
    }
}
