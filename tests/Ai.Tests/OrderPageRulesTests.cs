using Ai.Integrations;

namespace Ai.Tests;

/// <summary>The pure rules behind the app's page: who does a task when a plan is full, and how a provider's models move.</summary>
public sealed class OrderPageRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private static RoomOfProvider Plan(double used, int stopAt) => new("codex", true, 100 - used,
        Windows: [new CodexPlanWindow(used, 7 * 24 * 60, Now.AddDays(2)), new CodexPlanWindow(1, 300, Now.AddHours(2))], StopAtUsed: stopAt);

    [Fact]
    public void A_plan_at_the_owners_reserve_is_full_and_the_next_model_does_the_task()
    {
        Assert.Equal((RestKind.Week, 30, false), Of(Plan(50, 80)));
        var full = Rest.Of(Plan(80, 80), false, Now);
        Assert.Equal((0, true, (DateTimeOffset?)Now.AddDays(2)), (full.Value, full.Full, full.New));

        var who = Candidates.Who(["codex/gpt", "anthropic/haiku"], m => m.StartsWith("codex/", StringComparison.Ordinal) ? new Passed(full.Full, full.New) : null);
        Assert.Equal(new Doing("anthropic/haiku", "codex/gpt", new Passed(true, Now.AddDays(2))), who);

        static (RestKind, int, bool) Of(RoomOfProvider room) => Rest.Of(room, false, Now) is var r ? (r.Kind, r.Value, r.Full) : default;
    }

    [Fact]
    public void Money_is_told_only_when_it_is_known()
    {
        Assert.Equal(Rest.Unknown, Rest.Of(new RoomOfProvider("openai", true, null, Amount: 10, EstimatedDollars: 2, EstimateComplete: false), false, Now));
        Assert.Equal(Rest.Unknown, Rest.Of(new RoomOfProvider("openrouter", false, null), false, Now));
        Assert.Equal((RestKind.Dollars, 8), Rest.Of(new RoomOfProvider("openai", true, 80, Amount: 10, EstimatedDollars: 1.5m, EstimateComplete: true), false, Now) is var r ? (r.Kind, r.Value) : default);
        Assert.Equal(Rest.Free, Rest.Of(new RoomOfProvider("openrouter", false, null), true, Now));
    }

    [Fact]
    public void The_models_of_one_provider_move_and_leave_as_one_block()
    {
        string[] order = ["anthropic/opus", "codex/gpt", "anthropic/haiku", "openai/gpt"];
        Assert.Equal(["codex/gpt", "anthropic/opus", "anthropic/haiku", "openai/gpt"], OrderEdit.Move(order, "codex", up: true));
        Assert.Equal(["anthropic/opus", "anthropic/haiku", "openai/gpt", "codex/gpt"], OrderEdit.Move(order, "codex", up: false) is var down ? OrderEdit.Move(down, "codex", up: false) : []);
        Assert.Equal(order, OrderEdit.Move(order, "anthropic", up: true));
        Assert.Equal(["codex/gpt", "openai/gpt"], OrderEdit.Without(order, "anthropic"));
    }
}
