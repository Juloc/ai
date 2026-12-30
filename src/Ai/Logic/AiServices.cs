using Base.Web;
using Ai.Integrations;

namespace Ai;

/// <summary>Everything of the AI gateway for the service collection: the stores, the limits, the providers (the fake one only with AI_FAKE=on) and the Codex bridge with its runner.</summary>
public static class AiServices
{
    /// <summary>The socket of the Codex container (docs/CODEX-SIDECAR.md); the Compose file sets it. Without it the bridge cannot be reached and says so.</summary>
    public const string CodexSocketSetting = "AI_CODEX_SOCKET";

    public static IServiceCollection AddAi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<AiSettingsStore>();
        services.AddSingleton<ProviderStore>();
        services.AddSingleton<ModelMarkStore>();
        services.AddSingleton<CodexCheckStore>();
        services.AddSingleton(sp => new AiAuthLimiter(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(new AiConcurrency(AiRules.MaxConcurrentPerApp));
        services.AddSingleton<BudgetReservations>();
        services.AddSingleton<SpeechReservations>();
        services.AddSingleton<PictureReservations>();
        services.AddSingleton<ICodexRunner>(sp => new CodexSocketRunner(configuration[CodexSocketSetting] is { Length: > 0 } s ? s : "/run/codex/codex.sock", sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new CodexBridge(sp.GetRequiredService<ICodexRunner>(), sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ModelCatalog>();
        services.AddBinPurge(ChatRules.BinTable);          // a deleted chat is kept 30 days (Undo), then removed (decision 484)
        services.AddBinPurge(MemoryRules.BinTable);          // a deleted line of the memory is kept 30 days (Undo), then removed
        services.AddSingleton<MemoryStore>();
        services.AddSingleton<ChatStore>();
        services.AddSingleton<ChatMarks>();          // which chats read text of strangers (docs/CHAT.md)
        services.AddSingleton<ChatAgentStore>();
        services.AddSingleton<ChatToolbox>();
        services.AddSingleton<ChatEngine>();
        services.AddSingleton<Base.Accounts.IAccessEnding, AiAccessEnding>();
        services.AddSingleton<DailyNoteStore>();
        services.AddSingleton<DailyNoteMaker>();
        services.AddHostedService<DailyNoteWorker>();          // the morning overview and the evening look back (docs/OVERVIEW-PLAN.md); every minute, only for people who switched it on
        services.AddSingleton<McpClientStore>();
        services.AddSingleton<McpSettingsStore>();
        services.AddSingleton<McpAuditStore>();
        services.AddSingleton<McpChatStore>();
        services.AddSingleton<McpClientAppStore>();
        services.AddSingleton<McpSourceStore>();
        services.AddSingleton<ToolHttp>();
        services.AddSingleton<JulosStatements>();
        services.AddSingleton<McpApprovalStore>();
        services.AddSingleton<ApprovalTiming>();
        services.AddSingleton<McpRunGate>();
        services.AddSingleton<ApprovalFlow>();
        services.AddSingleton<AppSource>();
        services.AddSingleton<ApprovedRun>();
        services.AddSingleton<SuggestionStore>();          // the suggestion cards (docs/SUGGEST-PLAN.md): the intake of the chat and the notes, the press, and the worker step for cards JulOS holds for the person
        services.AddSingleton<SuggestionIntake>();
        services.AddSingleton<SuggestionRunner>();
        services.AddSingleton<SuggestionApprovals>();
        services.AddSingleton<McpChatEnds>();
        services.AddHttpContextAccessor();
        services.AddSingleton<McpToolChatEnds>();
        services.AddSingleton<HubHandoverStore>();
        services.AddHostedService<HubHandoverWorker>();          // after a one-click install: hands JulOS a key for apps.manage (docs/MCP.md)
        services.AddSingleton<ApprovalWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<ApprovalWorker>());
        services.AddSingleton(sp => new Ai.Gateway.McpAuthLimiter(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<GatewayAccess>();
        services.AddSingleton<AiUsageStore>();
        services.AddSingleton<AiAppStore>();
        services.AddSingleton<PurposeStore>();
        services.AddSingleton<Ai.PurposeOffer>();
        services.AddSingleton<AdminNotices>();          // one notice to the admins per key, kept in the database (D-1, D-5, D-6)
        services.AddSingleton<LimitNotices>();
        services.AddSingleton<FallbackNotices>();
        services.AddSingleton<CodexReadiness>();
        services.AddSingleton<ProviderProbe>();
        services.AddSingleton<ConnectAiKeys>();
        services.AddSingleton<CodexReserve>();
        services.AddSingleton(new Ai.Integrations.OpenRouterPrices());
        services.AddSingleton<ProviderRoom>();
        services.AddSingleton<AiApply>();
        services.AddSingleton<CodexVerification>();
        services.AddHostedService(sp => sp.GetRequiredService<CodexVerification>());
        services.AddSingleton(sp =>
        {
            var store = sp.GetRequiredService<ProviderStore>();
            var list = new List<IAiProvider>
            {
                sp.GetRequiredService<CodexBridge>(),
                new OpenAiProvider(ct => store.GetKeyAsync("openai", ct)),
                new AnthropicProvider(ct => store.GetKeyAsync("anthropic", ct)),
                new OpenRouterProvider(ct => store.GetKeyAsync("openrouter", ct)),
            };
            if (configuration["AI_FAKE"] == "on") list.Add(new FakeAiProvider());
            return new ProviderRegistry(list, sp.GetRequiredService<CodexBridge>(), store, sp.GetRequiredService<AiSettingsStore>(), sp.GetRequiredService<CodexCheckStore>(), sp.GetRequiredService<TimeProvider>());
        });
        return services;
    }
}
