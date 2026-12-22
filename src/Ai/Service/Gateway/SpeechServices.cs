using System.Diagnostics;
using Ai.Integrations;
using Base.Core;
using Base.Service;
using Npgsql;

namespace Ai;

// Speech of the contract for apps (docs/GATEWAY.md): POST /speech and GET /models?kind=speech. Services of the area Door like the chat (GatewayServices.cs): the same access, the same way to refuse.

/// <summary>GET /models?kind=speech: the speech models this app may use, also the paid ones (marked free = false; they are refused while paid speech is off).</summary>
public sealed class GatewaySpeechModels(ModelCatalog catalog, AiSettingsStore settings) : Service<GatewayCall, SpeechModelsResponseDto>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override async ValueTask<Result<SpeechModelsResponseDto>> Run(Call<GatewayCall> c)
    {
        if (!(await settings.ReadAsync(c.Ct)).Enabled) return Gw.Fail(new AiFail(503, "ai_disabled", "Der KI-Zugang ist ausgeschaltet."));
        var (models, down) = await catalog.ListSpeechAsync(c.In.App.Allowed, c.In.App.Sensitive, c.Ct);
        return new SpeechModelsResponseDto([.. models.Select(x => new ApiSpeechModelDto(x.Provider + "/" + x.Model.Id, x.Provider, x.Model.Name, x.Model.Free, x.Model.Formats, x.Model.Voices, x.Model.Clip, x.Model.Instructions,
            x.Model is { SpeedMin: { } min, SpeedMax: { } max } ? new SpeedRangeDto(min, max) : null))], [.. down]);
    }
}

/// <summary>The app, the person label (never logged, never sent to a provider) and the parsed body.</summary>
public sealed record SpeechCall(AiApp App, string? Person, SpeechRequestDto Body);

/// <summary>The sound, or null when the caller went away. Warning: "day" or "month" at 80 % of a limit or above.</summary>
public sealed record SpeechOutcome(string Id, string Model, string? Warning, AiSound? Sound);

/// <summary>
/// POST /speech: a text becomes sound, whole. Limits in characters per app (day and month, no month limit: not allowed), checked and reserved in one step so that calls at the same time cannot pass together. The characters are
/// known before the call, so a call that would go over a limit is refused. No fallback model. Neither the text nor a voice clip is stored or logged; a refused request never reaches a provider.
/// </summary>
public sealed class GatewaySpeech(ProviderRegistry registry, AiSettingsStore settings, AiUsageStore usage, AiAppStore apps, AiConcurrency concurrency, SpeechReservations held, TimeProvider time, ILogger<GatewaySpeech> log) : Service<SpeechCall, SpeechOutcome>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    public const int MaxTextChars = 4000;
    public const int MaxHintChars = 1000;          // instructions, and what is said in a clip
    public const int MaxVoiceChars = 200;
    public const int MaxClipBytes = 4 * 1024 * 1024;
    private static readonly string[] ClipTypes = ["audio/wav", "audio/mpeg"];

    protected override async ValueTask<Result<SpeechOutcome>> Run(Call<SpeechCall> c)
    {
        var (app, person, dto) = c.In;
        var ct = c.Ct;

        // ---- the input, then what this app may do ----
        if (Check(app, dto) is { } bad) return Gw.Fail(bad);
        if (!AiRules.TrySplitModel(dto.Model, out var providerId, out var model)) return Gw.Fail(Bad("Das Modell ist anbieter/modell."));
        if (app.SpeechMonthChars is null) return Gw.Fail(new AiFail(403, "speech_not_allowed", "Diese App darf nicht sprechen."));
        if (!AiRules.Allows(app.Allowed, dto.Model!) || app.Sensitive && !AiRules.IsTrusted(providerId)) return Gw.Fail(new AiFail(403, "model_not_allowed", "Diese App darf dieses Modell nicht benutzen."));
        if (!model.EndsWith(":free", StringComparison.Ordinal) && !(await settings.ReadAsync(ct)).PaidSpeech) return Gw.Fail(new AiFail(403, "paid_not_allowed", "Kostenpflichtige Stimmen sind ausgeschaltet."));

        // ---- the provider and the model ----
        var provider = (await registry.ActiveAsync(ct, forApps: true)).FirstOrDefault(p => p.Id == providerId);
        if (provider is null) return Gw.Fail(new AiFail(503, "provider_off", "Dieser Anbieter ist nicht eingeschaltet."));
        AiSpeechModel? known;
        try { known = (await registry.SpeechModelsAsync(provider, ct)).FirstOrDefault(m => m.Id == model); }
        catch (AiProviderException e) { return Gw.Fail(GatewayChat.FromProvider(e)); }
        catch (Exception e) when (e is HttpRequestException or IOException) { return Gw.Fail(new AiFail(503, "provider_unavailable", "Der Anbieter ist gerade nicht erreichbar.")); }
        if (known is null || provider is not ISpeechProvider speech) return Gw.Fail(new AiFail(400, "unknown_model", "Dieses Modell kennt der Anbieter nicht (siehe GET /models?kind=speech)."));
        var format = dto.Format ?? (known.Formats.Contains("mp3") ? "mp3" : "pcm");
        if (Unsupported(known, dto, format) is { } no) return Gw.Fail(new AiFail(400, "unsupported_input", no));
        var request = new AiSpeechRequest(model, dto.Text!, format, dto.Voice, dto.Instructions, dto.Speed,
            dto.Reference is { } r ? new AiSpeechClip(r.MediaType!, r.Data!, string.IsNullOrEmpty(r.Text) ? null : r.Text) : null);

        // ---- the limits: check and reservation in one step ----
        long chars = dto.Text!.Length;
        await held.Gate.WaitAsync(ct);
        try
        {
            var booked = BudgetReservations.With(await usage.SpeechBudgetAsync(app, ct), held.ReservedForApp(app.Id));
            if (Over(booked, chars) is { } scope)
                return Gw.Fail(new AiFail(429, "budget_exceeded", scope == "day" ? "Das Tageslimit dieser App für Sprache ist erreicht." : "Das Monatslimit dieser App für Sprache ist erreicht.", scope, Resets(scope)));
            if (!concurrency.TryEnter(app.Id)) return Gw.Fail(new AiFail(429, "too_many_requests", $"Höchstens {AiRules.MaxConcurrentPerApp} Anfragen gleichzeitig.", RetryAfter: 5));
            held.Reserve(app.Id, person, chars);
        }
        finally { held.Gate.Release(); }

        var id = "req_" + Guid.NewGuid().ToString("N")[..16];
        var full = providerId + "/" + model;
        var watch = Stopwatch.StartNew();
        var recorded = false;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(AiRules.MaxDuration);

        async Task Record(string result, long counted)
        {
            recorded = true;
            try { await usage.RecordAsync(app.Id, providerId, model, result, 0, 0, watch.ElapsedMilliseconds, person, speechChars: counted); await apps.TouchAsync(app.Id); }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogError(e, "AI: usage could not be booked"); }
        }

        try
        {
            var sound = await speech.SpeakAsync(request, cts.Token);
            await Record("ok", chars);
            var after = await usage.SpeechBudgetAsync(app, CancellationToken.None);
            return new SpeechOutcome(id, full, after.Warning ?? after.Exceeded, sound);
        }
        catch (Exception e) when (ct.IsCancellationRequested && (e is OperationCanceledException or IOException or ObjectDisposedException))
        {
            if (!recorded) await Record("aborted", chars);
            return new SpeechOutcome(id, full, null, null);
        }
        catch (Exception e)
        {
            var failure = e switch
            {
                AiProviderException pe => GatewayChat.FromProvider(pe),
                OperationCanceledException => new AiFail(504, "timeout", "Die Anfrage hat zu lange gedauert."),
                _ => new AiFail(503, "provider_unavailable", "Der Anbieter ist gerade nicht erreichbar."),
            };
            // the log names only app, model and a code, never a content
            log.LogWarning("AI: speech of {App} with {Model} failed: {Code} ({Type})", app.Name, full, failure.Code, e.GetType().Name);
            // a clear refusal costs nothing; a timeout or an accepted call with an unusable answer counts (the work may have been done)
            if (!recorded) await Record("failed", failure.Code == "timeout" || e is AiProviderException { Answered: true } ? chars : 0);
            return Gw.Fail(failure);
        }
        finally
        {
            // booked first, then released (like the chat)
            try { if (!recorded) await Record("aborted", chars); }
            finally { concurrency.Leave(app.Id); held.Release(app.Id, person, chars); }
        }
    }

    private DateTimeOffset Resets(string which)
    {
        var now = time.GetUtcNow();
        return which == "day" ? new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero) : new DateTimeOffset(new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc).AddMonths(1), TimeSpan.Zero);
    }

    private static string? Over(AiBudget b, long chars) => b.DayLimit is { } d && b.DayUsed + chars > d ? "day" : b.MonthLimit is { } m && b.MonthUsed + chars > m ? "month" : null;

    private static AiFail Bad(string message) => new(400, "bad_request", message);

    private static AiFail? Check(AiApp app, SpeechRequestDto dto)
    {
        if (dto.Model is null) return Bad("model fehlt.");
        if (dto.Text is not { Length: >= 1 and <= MaxTextChars }) return Bad($"text hat 1 bis {MaxTextChars} Zeichen.");
        if (dto.Instructions?.Length > MaxHintChars) return Bad($"instructions hat höchstens {MaxHintChars} Zeichen.");
        if (dto.Voice is { } v && (v.Length is 0 or > MaxVoiceChars || v.Any(char.IsControl))) return Bad("voice ist ein kurzer Name.");
        if (dto.Format is not (null or "mp3" or "pcm")) return Bad("format ist mp3 oder pcm.");
        if (dto.Reference is not { } r) return null;
        if (!app.AllowFiles) return new AiFail(403, "files_not_allowed", "Diese App darf keine Dateien senden.");
        if (r.MediaType is null || !ClipTypes.Contains(r.MediaType) || string.IsNullOrEmpty(r.Data) || !System.Buffers.Text.Base64.IsValid(r.Data, out var bytes)) return Bad("Eine Aufnahme braucht mediaType (audio/wav, audio/mpeg) und data (Base64).");
        if (bytes > MaxClipBytes) return new AiFail(413, "request_too_large", "Die Aufnahme ist zu groß.");
        return r.Text?.Length > MaxHintChars ? Bad($"Der Text zur Aufnahme hat höchstens {MaxHintChars} Zeichen.") : null;
    }

    /// <summary>What the model does not take, as a text, or null.</summary>
    private static string? Unsupported(AiSpeechModel m, SpeechRequestDto dto, string format)
    {
        if (!m.Formats.Contains(format)) return "Dieses Modell liefert dieses Format nicht.";
        if (dto.Voice is { } v && (m.Voices is null || m.Voices.Length > 0 && !m.Voices.Contains(v))) return "Dieses Modell kennt diese Stimme nicht.";
        if (dto.Instructions is not null && !m.Instructions) return "Dieses Modell nimmt keine instructions.";
        if (dto.Speed is { } s && (m.SpeedMin is not { } min || m.SpeedMax is not { } max || !(s >= min && s <= max))) return "Dieses Modell nimmt diese Geschwindigkeit nicht.";
        return dto.Reference is not null && !m.Clip ? "Dieses Modell nimmt keine Aufnahme als Stimme." : null;
    }
}
