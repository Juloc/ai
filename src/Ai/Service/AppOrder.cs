using Base.Accounts;
using Base.Core;
using Base.Service;

namespace Ai;

/// <summary>An app's order: at most five models (empty: no order), and how it is read (<see cref="Candidates.ByOrder"/> or <see cref="Candidates.ByRoom"/>).</summary>
public sealed record AppOrder(Guid Id, string[] Models, string Mode);

/// <summary>
/// Sets what an app uses first. Every entry must be in the app's allowed list (a sensitive app: a trusted provider); it widens nothing, every call checks each model again. Permission <c>ai.write</c>.
/// </summary>
[Tool]
public sealed class SetAppOrder(AuditStore audit) : Service<AppOrder, None>
{
    // it chooses which outside provider gets the app's data from then on
    public override ServiceInfo Info => new(Op.Write, "ai.write") { Danger = Danger.Dangerous, GoesOut = true };

    protected override Error? Validate(AppOrder input)
    {
        var v = new Validator();
        if (input.Models is null || input.Models.Length > Candidates.MaxOrder || input.Models.Any(string.IsNullOrWhiteSpace) || input.Models.Select(m => m.Trim()).Distinct(StringComparer.Ordinal).Count() != input.Models.Length)
            v.Fail("order", Validator.NotValid);
        if (!Candidates.ValidMode(input.Mode)) v.Fail("mode", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<AppOrder> c)
    {
        var apps = await c.Tx.QueryAsync($"select {AiAppStore.Columns} from ai_apps where id = $1 and not builtin for update", r => AiAppStore.Read(r), c.Ct, c.In.Id);
        if (apps.Count != 1) return Error.NotFound();
        var app = apps[0];
        var models = c.In.Models.Select(m => m.Trim()).ToArray();
        if (!AppRules.Order(app.Allowed, app.Sensitive, models).SequenceEqual(models))
        {
            var v = new Validator();
            v.Fail("order", Validator.NotValid);
            return v.Error!;
        }
        if (models.SequenceEqual(app.ModelOrder ?? []) && c.In.Mode == app.OrderMode) return new None();
        await c.Tx.ExecAsync("update ai_apps set model_order = $2, order_mode = $3 where id = $1", c.Ct, app.Id, models, c.In.Mode);
        await audit.AddAsync(c.Caller.Name, "ai.app.order", c.Client.Address, app.Name + " " + c.In.Mode + " " + (models.Length > 0 ? string.Join(' ', models) : "-"), c.Ct);
        return new None();
    }
}
