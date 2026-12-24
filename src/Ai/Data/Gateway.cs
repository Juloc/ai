using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ai;

/// <summary>An app of the family that uses the gateway. Its key is never here, only the last four characters.</summary>
public sealed record AiApp(Guid Id, string Name, string KeyHint, bool Active, string[] Allowed,
    [property: JsonPropertyName("dailyTokenLimit")] long? DailyTokens, [property: JsonPropertyName("monthlyTokenLimit")] long? MonthlyTokens, int RatePerMinute, bool AllowFiles,
    DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, string[] Scopes, bool Sensitive, string? FallbackModel, long? SpeechDayChars = null, long? SpeechMonthChars = null, long? ImageDay = null, long? ImageMonth = null, string[]? ModelOrder = null, string OrderMode = "order", string? OrderPreset = null);

/// <summary>A refusal with the shape of the contract: status, code, a German text for a log, and what a program may need (scope, resetsAt, Retry-After).</summary>
public sealed record AiFail(int Status, string Code, string Message, string? Scope = null, DateTimeOffset? ResetsAt = null, int? RetryAfter = null);

// ---- the contract for apps (/api/ai/v1), the shapes of docs/GATEWAY.md; camel case, nulls left out ----
public sealed record AiErrorDto(string Code, string Message, string? Scope = null, DateTimeOffset? ResetsAt = null);
public sealed record AiErrorBody(AiErrorDto Error);
public sealed record ChatMessageDto(string? Role, JsonElement Content);
public sealed record ChatRequestDto(string? Model, ChatMessageDto[]? Messages, string? Effort, int? MaxTokens, bool? Stream, string? Purpose = null);
public sealed record UsageDto(long InputTokens, long OutputTokens);
public sealed record BudgetPartDto(long Used, long? Limit);
public sealed record BudgetDto(BudgetPartDto Day, BudgetPartDto Month);
public sealed record ChatResponseDto(string Id, string Model, string Text, UsageDto Usage, BudgetDto Budget, string? Warning, bool? Fallback = null);
public sealed record StartEventDto(string Id, string Model);
public sealed record TextEventDto(string Text);
public sealed record DoneEventDto(string Id, string Model, UsageDto Usage, BudgetDto Budget, string? Warning, bool? Fallback = null);
public sealed record ApiModelDto(string Id, string Provider, string Name, string[] Efforts, bool Default);
public sealed record ModelsResponseDto(ApiModelDto[] Models, string? Default, string[] Unavailable);
public sealed record UsageDayDto(string Day, string Model, int Requests, long TokensIn, long TokensOut);
public sealed record UsageResponseDto(string App, BudgetDto Budget, string? Warning, int RatePerMinute, UsageDayDto[] Recent);

// ---- speech: POST /speech and GET /models?kind=speech ----
public sealed record SpeechReferenceDto(string? MediaType, string? Data, string? Text);
public sealed record SpeechRequestDto(string? Model, string? Text, string? Voice, string? Instructions, double? Speed, string? Format, SpeechReferenceDto? Reference, string? Purpose = null);
public sealed record SpeedRangeDto(double Min, double Max);
/// <summary>voices: left out when the model takes no voice, empty when it takes any name.</summary>
public sealed record ApiSpeechModelDto(string Id, string Provider, string Name, bool Free, string[] Formats, string[]? Voices, bool Clip, bool Instructions, SpeedRangeDto? Speed);
public sealed record SpeechModelsResponseDto(ApiSpeechModelDto[] Models, string[] Unavailable);

// ---- pictures: POST /images and GET /models?kind=image ----
public sealed record ImageReferenceDto(string? MediaType, string? Data);
public sealed record ImageRequestDto(string? Model, string? Prompt, ImageReferenceDto?[]? References, string? Purpose = null);
public sealed record ApiImageModelDto(string Id, string Provider, string Name);
public sealed record ImageModelsResponseDto(ApiImageModelDto[] Models, string[] Unavailable);

// ---- the tasks of an app: PUT /purposes ----
public sealed record PurposeNameDto(string? De, string? En);
public sealed record PurposeDto(string? Key, string? Kind, PurposeNameDto? Name);

// ---- the app's own choice: GET /purposes and PUT /purposes/{key}/model ----
/// <summary>free: the model costs nothing per call. left: percent left at its provider, null when nothing can be named.</summary>
public sealed record TaskModelDto(string Id, string Name, string Provider, bool Free, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? Left);
/// <summary>model: the choice now, null: automatic.</summary>
public sealed record TaskDto(string Key, string Kind, PurposeNameDto Name, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Model, TaskModelDto[] Models);
public sealed record TasksResponseDto(TaskDto[] Tasks);
/// <summary>"model": "provider/model" or null; left out is wrong.</summary>
public sealed record PurposeModelDto(JsonElement Model);

// ---- /api/system/apps (the owner's centre makes app entries; scope apps.manage) ----
public sealed record SystemAppRequest(string? Name, string[]? Allowed, long? DailyTokens, long? MonthlyTokens, int? RatePerMinute, bool? AllowFiles, string[]? Scopes, bool? Sensitive, string? FallbackModel);
public sealed record SystemAppView(Guid Id, string Name, string KeyHint, bool Active, string[] Allowed, long? DailyTokens, long? MonthlyTokens, int RatePerMinute, bool AllowFiles, string[] Scopes, bool Sensitive, string? FallbackModel, string? Key = null);

/// <summary>JSON for the gateway without reflection (an own context, so nothing else of the app is touched).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AiErrorBody))]
[JsonSerializable(typeof(ChatRequestDto))]
[JsonSerializable(typeof(ChatResponseDto))]
[JsonSerializable(typeof(StartEventDto))]
[JsonSerializable(typeof(TextEventDto))]
[JsonSerializable(typeof(DoneEventDto))]
[JsonSerializable(typeof(ModelsResponseDto))]
[JsonSerializable(typeof(UsageResponseDto))]
[JsonSerializable(typeof(PurposeDto[]))]
[JsonSerializable(typeof(TasksResponseDto))]
[JsonSerializable(typeof(PurposeModelDto))]
[JsonSerializable(typeof(SpeechRequestDto))]
[JsonSerializable(typeof(SpeechModelsResponseDto))]
[JsonSerializable(typeof(ImageRequestDto))]
[JsonSerializable(typeof(ImageModelsResponseDto))]
[JsonSerializable(typeof(SystemAppRequest))]
[JsonSerializable(typeof(SystemAppView))]
public sealed partial class AiJson : JsonSerializerContext;
