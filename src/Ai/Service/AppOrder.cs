using Ai.Integrations;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;

namespace Ai;

/// <summary>An app's order: at most five models (empty: takes the order away), and how it is read (<see cref="Candidates.ByOrder"/> or <see cref="Candidates.ByRoom"/>).</summary>
public sealed record AppOrder(Guid Id, string[] Models, string Mode);

/// <summary>
/// Sets what an app uses first. Every entry must be in the app's allowed list (a sensitive app: a trusted provider). A model that costs money (no plan, not free) and is new, neither in the order nor the fallback, widens the app
/// like a new paid fallback does: refused with <c>order_needs_proof</c>, the confirmed service is <see cref="WidenAppOrder"/>. An empty list takes the order away. Permission <c>ai.write</c>.
/// </summary>
[Tool]
public sealed class SetAppOrder(AuditStore audit, ProviderRegistry registry) : Service<AppOrder, None>
{
    // it chooses which outside provider gets the app's data from then on
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = true };
    protected override Error? Validate(AppOrder input) => AppOrderWrite.Check(input);
    protected override ValueTask<Result<None>> Run(Call<AppOrder> c) => AppOrderWrite.Run(c, audit, registry, refuseWidening: true);
}

/// <summary>The same when it brings a new model that costs money: a dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class WidenAppOrder(AuditStore audit, ProviderRegistry registry) : Service<AppOrder, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };
    protected override Error? Validate(AppOrder input) => AppOrderWrite.Check(input);
    protected override ValueTask<Result<None>> Run(Call<AppOrder> c) => AppOrderWrite.Run(c, audit, registry, refuseWidening: false);
}

internal static class AppOrderWrite
{
    public static readonly Error NeedsProof = Error.Forbidden("order_needs_proof", "A model that costs money is new in the order. Confirm that on the app's page.");

    public static Error? Check(AppOrder input)
    {
        var v = new Validator();
        if (input.Models is null || input.Models.Length > Candidates.MaxOrder || input.Models.Any(string.IsNullOrWhiteSpace) || input.Models.Select(m => m.Trim()).Distinct(StringComparer.Ordinal).Count() != input.Models.Length)
            v.Fail("order", Validator.NotValid);
        if (!Candidates.ValidMode(input.Mode)) v.Fail("mode", Validator.NotValid);
        return v.Error;
    }

    /// <summary>The models of the list that cost nothing, asked before the app's row is locked. A provider that is off or does not answer: none of its models counts as free.</summary>
    private static async Task<HashSet<string>> FreeAsync(ProviderRegistry registry, string[] models, CancellationToken ct)
    {
        var free = new HashSet<string>(StringComparer.Ordinal);
        foreach (var provider in await registry.ActiveAsync(ct, forApps: true))
        {
            if (Candidates.IsPlan(provider.Id) || !models.Any(m => m.StartsWith(provider.Id + "/", StringComparison.Ordinal))) continue;
            try { foreach (var m in await registry.AllModelsAsync(provider, ct)) if (m.Free) free.Add(provider.Id + "/" + m.Id); }
            catch (Exception e) when (e is AiProviderException or HttpRequestException or IOException) { }
        }
        return free;
    }

    /// <summary>A text choice that is no longer in the order goes with it (same transaction as the change of the order).</summary>
    public static async ValueTask ClearChoicesAsync(SqlTx tx, Guid app, string[] order, CancellationToken ct) =>
        await tx.ExecAsync("update ai_app_purposes set model = null where app_id = $1 and kind = 'text' and model is not null and model <> all($2)", ct, app, order);

    public static async ValueTask<Result<None>> Run(Call<AppOrder> c, AuditStore audit, ProviderRegistry registry, bool refuseWidening)
    {
        var models = c.In.Models.Select(m => m.Trim()).ToArray();
        var free = refuseWidening ? await FreeAsync(registry, models, c.Ct) : null;
        var apps = await c.Tx.QueryAsync($"select {AiAppStore.Columns} from ai_apps where id = $1 and not builtin for update", r => AiAppStore.Read(r), c.Ct, c.In.Id);
        if (apps.Count != 1) return Error.NotFound();
        var app = apps[0];
        if (!AppRules.Order(app.Allowed, app.Sensitive, models).SequenceEqual(models))
        {
            var v = new Validator();
            v.Fail("order", Validator.NotValid);
            return v.Error!;
        }
        // an empty list takes the order away; an order that narrowing emptied is another state ([] in the row, not null)
        var order = models.Length == 0 ? null : models;
        if ((order is null ? app.ModelOrder is null : app.ModelOrder is not null && order.SequenceEqual(app.ModelOrder)) && c.In.Mode == app.OrderMode) return new None();
        if (refuseWidening && order is not null && order.Any(m => !free!.Contains(m) && !Candidates.IsPlan(m[..m.IndexOf('/')]) && m != app.FallbackModel && app.ModelOrder?.Contains(m) != true))
            return NeedsProof;
        await c.Tx.ExecAsync("update ai_apps set model_order = $2, order_mode = $3 where id = $1", c.Ct, app.Id, order, c.In.Mode);
        if (order is not null) await ClearChoicesAsync(c.Tx, app.Id, order, c.Ct);
        await audit.AddAsync(c.Caller.Name, refuseWidening ? "ai.app.order" : "ai.app.order.widen", c.Client.Address, app.Name + " " + c.In.Mode + " " + (order is null ? "-" : string.Join(' ', order)), c.Ct);
        return new None();
    }
}
