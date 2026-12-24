using Ai.Integrations;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Ai;

// The services of this file call another program or server (a provider, the Codex container): they are Op.Execute because nothing of that may sit inside a transaction or hold a connection of the request,
// and they are exempt from the trip budget for the same reason (PERF-01, PERF-02). The statements they need run in the stores of Logic/, on connections of their own.

/// <summary>Tries a provider: asks its state and lists its models. Changes nothing. Ten tries a minute and person. Permission <c>ai.write</c> (it uses the provider's quota and the key).</summary>
[Tool]
public sealed class TestProvider(ProviderRegistry registry, AiSettingsStore settings, RateLimit limit) : Service<string, ProviderTest>
{
    // lists the models of a provider the owner set up, with the stored key; nothing of the caller goes with it
    public override ServiceInfo Info => new(Op.Execute, "ai.write") { GoesOut = false };

    protected override Error? Validate(string input) => registry.Get(input) is null ? Error.NotFound() : null;

    protected override async ValueTask<Result<ProviderTest>> Run(Call<string> c)
    {
        if (!limit.Allow("ai-test", c.UserId.ToString(), 10, out var wait)) return Error.TooMany(wait);
        var provider = registry.Get(c.In)!;
        if (!(await settings.ReadAsync(c.Ct)).Enabled) return Error.Conflict("ai_off", "The AI is switched off.");
        if (!(await registry.ActiveAsync(c.Ct)).Contains(provider)) return Error.Conflict("provider_off", "This provider is not switched on.");
        try
        {
            var state = await provider.GetStateAsync(c.Ct);
            if (!state.Ready) return new ProviderTest(false, 0, state.Status);
            await provider.CheckKeyAsync(c.Ct);          // the key itself: OpenRouter's model list answers without one
            registry.ForgetModels(c.In);
            return new ProviderTest(true, (await registry.ModelsAsync(provider, c.Ct)).Count, null);
        }
        catch (AiProviderException e) { return new ProviderTest(false, 0, e.Code); }
    }
}

/// <summary>The models of every provider that is on, for the models page. Live (kept for a minute); a provider that does not answer is named. Permission <c>ai.read</c>.</summary>
[Tool(Main = true)]
public sealed class ReadModels(ModelCatalog catalog, ModelMarkStore marks) : Service<None, ModelList>
{
    // the names of the models are written by the providers
    public override ServiceInfo Info => new(Op.Read, "ai.read") { ForeignText = true };

    protected override async ValueTask<Result<ModelList>> Run(Call<None> c)
    {
        var list = await catalog.ListAsync(null, c.Ct);
        var (favorites, recent) = await marks.ReadAsync(c.UserId, c.Ct);
        return list with { Favorites = favorites, Recent = recent };
    }
}

/// <summary>Starts the device sign-in of the Codex bridge (a running one is reused): the page then shows the address and the code, the person signs in in their own browser. No password goes through this app. Permission <c>ai.write</c>.</summary>
[NoTool("it starts the sign-in of a ChatGPT account (a credential flow)")]
public sealed class CodexStartLogin(ProviderRegistry registry, AiSettingsStore settings, ProviderStore providers, AuditStore audit, RateLimit limit) : Service<None, CodexLoginState>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.write");

    protected override async ValueTask<Result<CodexLoginState>> Run(Call<None> c)
    {
        if (!limit.Allow("ai-write", c.UserId.ToString(), 30, out var wait)) return Error.TooMany(wait);
        if (!(await settings.ReadAsync(c.Ct)).Enabled) return Error.Conflict("ai_off", "The AI is switched off.");
        if (!(await providers.ListAsync(c.Ct)).TryGetValue("codex", out var f) || !f.Enabled) return Error.Conflict("provider_off", "This provider is not switched on.");
        try
        {
            var state = registry.Codex.StartLogin();
            await audit.AddAsync(c.Caller.Name, "ai.login.start", c.Client.Address, null, c.Ct);
            return state;
        }
        catch (AiProviderException e) { return Error.Conflict(e.Code, "The sign-in could not be started."); }
    }
}

/// <summary>Cancels a running device sign-in. Permission <c>ai.write</c>.</summary>
[NoTool("it works on the sign-in of a ChatGPT account (a credential flow)")]
public sealed class CodexCancelLogin(ProviderRegistry registry, AuditStore audit) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.write");

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        registry.Codex.CancelLogin();
        await audit.AddAsync(c.Caller.Name, "ai.login.cancel", c.Client.Address, null, c.Ct);
        return new None();
    }
}

/// <summary>Signs the ChatGPT account out of the Codex bridge (the sign-in lives in the container's own volume). Permission <c>ai.write</c>.</summary>
[NoTool("it signs the ChatGPT account out of the bridge")]
public sealed class CodexLogout(ProviderRegistry registry, AuditStore audit) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Execute, "ai.write") { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        if (!await registry.Codex.LogoutAsync(c.Ct)) return Error.Conflict("provider_unavailable", "The sign-out did not work; the Codex program did not finish it.");
        await audit.AddAsync(c.Caller.Name, "ai.logout", c.Client.Address, null, c.Ct);
        return new None();
    }
}

/// <summary>Runs the self-test of the Codex container now (it also runs when the bridge is switched on and once a day). Six a minute. The result is stored and counted by the gateway. Permission <c>ai.write</c>.</summary>
[Tool]
public sealed class CodexSelfTestNow(CodexVerification verification, AuditStore audit, RateLimit limit) : Service<None, CodexSelfTestResult>
{
    // checks the separation of the Codex container with a word of our own; no model, nothing of the caller
    public override ServiceInfo Info => new(Op.Execute, "ai.write") { GoesOut = false };

    protected override async ValueTask<Result<CodexSelfTestResult>> Run(Call<None> c)
    {
        if (!limit.Allow("ai-selftest", c.UserId.ToString(), 6, out var wait)) return Error.TooMany(wait);
        var result = await verification.RunNowAsync(c.Ct);
        await audit.AddAsync(c.Caller.Name, result.Ok ? "ai.selftest.ok" : "ai.selftest.red", c.Client.Address, result.Ok ? null : string.Join(",", result.Failed), c.Ct);
        return result;
    }
}

/// <summary>The plan windows of the ChatGPT account and the reserve mark, for the Codex card (Execute: it asks the container, only while the bridge runs). Permission <c>ai.read</c>.</summary>
[Tool]
public sealed class ReadCodexReserve(CodexReserve reserve) : Service<None, ReserveState>
{
    // asks the owner's ChatGPT plan how much is left; nothing of the caller goes with it
    public override ServiceInfo Info => new(Op.Execute, "ai.read") { GoesOut = false };

    protected override async ValueTask<Result<ReserveState>> Run(Call<None> c) => await reserve.StateAsync(c.Ct);
}
