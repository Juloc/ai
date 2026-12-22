using Ai.Integrations;
using Base.Core;
using Base.Service;

namespace Ai;

// Pictures of the contract for apps (docs/GATEWAY.md): POST /images and GET /models?kind=image. Services of the area Door like the chat and speech.

/// <summary>GET /models?kind=image: the models of the providers that can draw and that this app may use.</summary>
[NoTool("a door for other apps, never a tool")]
public sealed class GatewayImageModels(ModelCatalog catalog, AiSettingsStore settings) : Service<GatewayCall, ImageModelsResponseDto>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override async ValueTask<Result<ImageModelsResponseDto>> Run(Call<GatewayCall> c)
    {
        if (!(await settings.ReadAsync(c.Ct)).Enabled) return Gw.Fail(new AiFail(503, "ai_disabled", "Der KI-Zugang ist ausgeschaltet."));
        var (models, down) = await catalog.ListPicturesAsync(c.In.App.Allowed, c.In.App.Sensitive, c.Ct);
        return new ImageModelsResponseDto([.. models.Select(x => new ApiImageModelDto(x.Provider + "/" + x.Model.Id, x.Provider, x.Model.Name))], [.. down]);
    }
}

/// <summary>The app, the person label (never logged, never sent to a provider) and the parsed body.</summary>
public sealed record ImageCall(AiApp App, string? Person, ImageRequestDto Body);

/// <summary>The picture, or null when the caller went away. Warning: "day" or "month" at 80 % of a limit or above.</summary>
public sealed record ImageOutcome(string Id, string Model, string? Warning, AiPicture? Picture);

/// <summary>
/// POST /images: one picture per call, counted as one piece (day and month, no month limit: not allowed). The tokens a provider names are not booked: a picture is counted in pieces only. No fallback model.
/// Neither the prompt nor a reference is stored or logged; a refused request never reaches a provider.
/// </summary>
[NoTool("a door for other apps, never a tool")]
public sealed class GatewayImages(ProviderRegistry registry, AiUsageStore usage, AiAppStore apps, AiConcurrency concurrency, PictureReservations held, CodexReserve reserve, TimeProvider time, ILogger<GatewayImages> log) : Service<ImageCall, ImageOutcome>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    public const int MaxPromptChars = 8000;
    public const int MaxReferences = 4;
    public const int MaxReferenceBytes = 8 * 1024 * 1024;          // all references together, decoded
    private static readonly string[] ReferenceTypes = ["image/png", "image/jpeg", "image/webp"];

    protected override async ValueTask<Result<ImageOutcome>> Run(Call<ImageCall> c)
    {
        var (app, person, dto) = c.In;
        var ct = c.Ct;

        // ---- the input, then what this app may do ----
        if (Check(app, dto) is { } bad) return Gw.Fail(bad);
        if (!AiRules.TrySplitModel(dto.Model, out var providerId, out var model)) return Gw.Fail(Bad("Das Modell ist anbieter/modell."));
        if (app.ImageMonth is null) return Gw.Fail(new AiFail(403, "image_not_allowed", "Diese App darf keine Bilder bestellen."));
        if (!AiRules.Allows(app.Allowed, dto.Model!) || app.Sensitive && !AiRules.IsTrusted(providerId)) return Gw.Fail(new AiFail(403, "model_not_allowed", "Diese App darf dieses Modell nicht benutzen."));

        // ---- the provider, the model, the owner's reserve ----
        var (provider, off) = await GatewayProviders.ForAppsAsync(registry, providerId, ct);
        if (provider is null) return Gw.Fail(off!);
        var unknown = new AiFail(400, "unknown_model", "Dieses Modell kennt der Anbieter nicht (siehe GET /models?kind=image).");
        if (provider is not IPictureProvider painter) return Gw.Fail(unknown);
        if (await GatewayProviders.ListedAsync(registry, provider, model, unknown, ct) is { } no) return Gw.Fail(no);
        if (await GatewayProviders.ReserveAsync(reserve, providerId, ct) is { } stop) return Gw.Fail(stop);
        var request = new AiPictureRequest(model, dto.Prompt!, [.. (dto.References ?? []).Select(r => new AiImage(r!.MediaType!, r.Data!))]);

        // ---- the limits and the call ----
        var full = providerId + "/" + model;
        var call = new UnitCall(app, person, "picture", full, 1, held, t => usage.ImageBudgetAsync(app, t),
            "Das Tageslimit dieser App für Bilder ist erreicht.", "Das Monatslimit dieser App für Bilder ist erreicht.",
            (result, counted, millis) => usage.RecordAsync(app.Id, providerId, model, result, 0, 0, millis, person, images: counted));
        var run = await UnitCalls.RunAsync(call, t => painter.DrawAsync(request, t), concurrency, apps, time, log, ct);
        if (!run.Ok) return run.Error!;
        return new ImageOutcome(run.Value.Id, full, run.Value.Warning, run.Value.Made);
    }

    private static AiFail Bad(string message) => new(400, "bad_request", message);

    private static AiFail? Check(AiApp app, ImageRequestDto dto)
    {
        if (dto.Model is null) return Bad("model fehlt.");
        if (string.IsNullOrWhiteSpace(dto.Prompt) || dto.Prompt.Length > MaxPromptChars) return Bad($"prompt hat 1 bis {MaxPromptChars} Zeichen.");
        if (dto.References is not { Length: > 0 } references) return null;
        if (!app.AllowFiles) return new AiFail(403, "files_not_allowed", "Diese App darf keine Dateien senden.");
        if (references.Length > MaxReferences) return Bad($"Höchstens {MaxReferences} Vorlagen.");
        long total = 0;
        foreach (var r in references)
        {
            if (r is null || r.MediaType is null || !ReferenceTypes.Contains(r.MediaType) || string.IsNullOrEmpty(r.Data) || !System.Buffers.Text.Base64.IsValid(r.Data, out var bytes))
                return Bad("Eine Vorlage braucht mediaType (image/png, image/jpeg, image/webp) und data (Base64).");
            total += bytes;
        }
        return total > MaxReferenceBytes ? new AiFail(413, "request_too_large", "Die Vorlagen sind zusammen zu groß.") : null;
    }
}
