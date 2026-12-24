using Ai.Integrations;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;

namespace Ai;

/// <summary>
/// An app's order: at most five models (empty: takes the order away), and how it is read (<see cref="Candidates.ByOrder"/> or <see cref="Candidates.ByRoom"/>). With a <paramref name="Preset"/> (<see cref="OrderPresets"/>) the server
/// works out the models itself and reads them as written: <paramref name="Models"/> and <paramref name="Mode"/> do not count then. <paramref name="Nothing"/> (only with an empty list): an order with nothing in it, so the app gets
/// no answer until something is released again; without it an empty list takes the order away, which releases everything the app is allowed again and so needs the proof. <paramref name="WasMode"/> and <paramref name="Was"/>
/// (null: no order) say what the sender saw: when the app's order is another one by now, nothing is written (<c>order_changed</c>). Without <paramref name="WasMode"/> nothing is compared.
/// </summary>
public sealed record AppOrder(Guid Id, string[] Models, string Mode, string? Preset = null, bool Nothing = false, string[]? Was = null, string? WasMode = null);

/// <summary>
/// Sets what an app uses first. Every entry is "provider/model" of a known provider (a sensitive app: a trusted one). An entry the app's allowed list does not cover yet, and a model that costs money (no plan, not free) and is new,
/// neither in the order nor the fallback, widen the app like a new paid fallback does; so does taking an order away (also an empty one), because everything allowed is released again then. All of that is refused with
/// <c>order_needs_proof</c>, the confirmed service is <see cref="WidenAppOrder"/>. An empty list with <c>nothing</c> releases nothing and needs no proof. Permission <c>ai.write</c>.
/// </summary>
[Tool]
public sealed class SetAppOrder(AuditStore audit, ProviderRegistry registry, ModelCatalog catalog) : Service<AppOrder, None>
{
    // it chooses which outside provider gets the app's data from then on
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = true };
    protected override Error? Validate(AppOrder input) => AppOrderWrite.Check(input);
    protected override ValueTask<Result<None>> Run(Call<AppOrder> c) => AppOrderWrite.Run(c, audit, registry, catalog, refuseWidening: true);
}

/// <summary>The same when it gives more: a new model that costs money, one the app may not use yet, which is then added to its allowed list (never anything is taken from it), or the order taken away. A dangerous step (AUTH-15). Permission <c>ai.write</c>.</summary>
[NoTool("it gives rights; only the person gives rights (owner, 22 Dec)")]
public sealed class WidenAppOrder(AuditStore audit, ProviderRegistry registry, ModelCatalog catalog) : Service<AppOrder, None>
{
    public override ServiceInfo Info => new(Op.Write, "ai.write") { StepUp = "ai.app" };
    protected override Error? Validate(AppOrder input) => AppOrderWrite.Check(input);
    protected override ValueTask<Result<None>> Run(Call<AppOrder> c) => AppOrderWrite.Run(c, audit, registry, catalog, refuseWidening: false);
}

internal static class AppOrderWrite
{
    public static readonly Error NeedsProof = Error.Forbidden("order_needs_proof", "This releases more: a model that costs money, one the app may not use yet, or the whole allowed list when the order is taken away. Confirm that on the app's page.");

    public static readonly Error Changed = Error.Conflict("order_changed", "The order has changed in the meantime. Nothing was written.");

    public static Error? Check(AppOrder input)
    {
        var v = new Validator();
        if (input.Preset is not null)
        {
            if (!OrderPresets.Valid(input.Preset)) v.Fail("preset", Validator.NotValid);
            return v.Error;
        }
        if (input.Models is null || input.Models.Length > Candidates.MaxOrder || input.Models.Any(string.IsNullOrWhiteSpace) || input.Models.Select(m => m.Trim()).Distinct(StringComparer.Ordinal).Count() != input.Models.Length)
            v.Fail("order", Validator.NotValid);
        else if (input.Nothing && input.Models.Length > 0) v.Fail("order", Validator.NotValid);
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

    /// <summary>The text models of every provider that is on for apps, not only the allowed ones: what a preset picks from. Asked before the app's row is locked.</summary>
    public static Task<ModelList> OfferedAsync(ModelCatalog catalog, CancellationToken ct, bool sensitive = false) => catalog.ListAsync([.. AiRules.ProviderIds, AiRules.FakeId], ct, sensitive);

    public static async ValueTask<Result<None>> Run(Call<AppOrder> c, AuditStore audit, ProviderRegistry registry, ModelCatalog catalog, bool refuseWidening)
    {
        var preset = c.In.Preset;
        var offered = preset is null ? null : await OfferedAsync(catalog, c.Ct);
        var models = preset is null ? c.In.Models.Select(m => m.Trim()).ToArray() : [];
        var free = refuseWidening ? await FreeAsync(registry, offered is null ? models : [.. offered.Models.Select(m => m.Id)], c.Ct) : null;
        var mode = preset is null ? c.In.Mode : Candidates.ByOrder;
        var apps = await c.Tx.QueryAsync($"select {AiAppStore.Columns} from ai_apps where id = $1 and not builtin for update", r => AiAppStore.Read(r), c.Ct, c.In.Id);
        if (apps.Count != 1) return Error.NotFound();
        var app = apps[0];
        // compared under the lock: a press made on an older state writes nothing, so it cannot bring back what another one just switched off
        if (c.In.WasMode is { } wasMode && !(wasMode == app.OrderMode && (c.In.Was is null ? app.ModelOrder is null : app.ModelOrder is not null && c.In.Was.SequenceEqual(app.ModelOrder)))) return Changed;
        if (offered is not null)
        {
            models = [.. OrderPresets.Of(preset!, offered.Models, app.Sensitive, offered.DefaultModel)];
            // nothing to pick is not "no order": the app keeps what it has
            if (models.Length == 0) return Error.Invalid("preset_empty", "No provider that is on offers a model for this.");
        }
        // every entry is a model of a known provider, a sensitive app only of a trusted one; what the allowed list does not cover yet is added to it (with the proof), up to the list's own limit
        var missing = models.Where(m => !AiRules.Allows(app.Allowed, m)).ToArray();
        var (allowed, wrong) = missing.Length == 0 ? (app.Allowed, null) : AiRules.ValidateAllowed([.. app.Allowed, .. missing], registry.Get(AiRules.FakeId) is not null);
        if (wrong is not null || models.Any(m => !AiRules.TrySplitModel(m, out var provider, out _) || !(AiRules.ProviderIds.Contains(provider) || provider == AiRules.FakeId && registry.Get(AiRules.FakeId) is not null) || app.Sensitive && !AiRules.IsTrusted(provider)))
        {
            var v = new Validator();
            v.Fail("order", Validator.NotValid);
            return v.Error!;
        }
        // an empty list takes the order away, unless nothing is to be released; that, and an order that narrowing emptied, is another state ([] in the row, not null)
        var order = models.Length == 0 && !(c.In.Nothing && preset is null) ? null : models;
        if ((order is null ? app.ModelOrder is null : app.ModelOrder is not null && order.SequenceEqual(app.ModelOrder)) && mode == app.OrderMode && (preset is null || preset == app.OrderPreset)) return new None();
        // without an order everything allowed is released: taking one away gives more, also an empty one
        var widens = order is null ? app.ModelOrder is not null
            : missing.Length > 0 || refuseWidening && order.Any(m => !free!.Contains(m) && !Candidates.IsPlan(m[..m.IndexOf('/')]) && m != app.FallbackModel && app.ModelOrder?.Contains(m) != true);
        if (refuseWidening && widens) return NeedsProof;
        await c.Tx.ExecAsync("update ai_apps set model_order = $2, order_mode = $3, allowed = $4, order_preset = $5 where id = $1", c.Ct, app.Id, order, mode, allowed!, preset);
        if (order is not null) await ClearChoicesAsync(c.Tx, app.Id, order, c.Ct);
        await audit.AddAsync(c.Caller.Name, refuseWidening ? "ai.app.order" : "ai.app.order.widen", c.Client.Address,
            app.Name + " " + mode + " " + (order is null ? "-" : order.Length == 0 ? "(nothing released)" : string.Join(' ', order)) + (preset is null ? "" : " preset=" + preset) + (missing.Length > 0 ? " allowed+ " + string.Join(' ', missing) : ""), c.Ct);
        return new None();
    }
}
