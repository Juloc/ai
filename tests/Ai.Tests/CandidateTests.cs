namespace Ai.Tests;

/// <summary>The list of models a call tries (pure).</summary>
public sealed class CandidateTests
{
    private static readonly string[] Order = ["openai/paid", "openrouter/a:free", "codex/big", "openai/other"];
    private static bool Free(string model) => model.EndsWith(":free", StringComparison.Ordinal);

    [Fact]
    public void Without_an_order_it_is_the_named_model_then_the_fallback_each_once()
    {
        Assert.Equal(["a/x"], Candidates.List(null, "a/x", null, [], Candidates.ByOrder));
        Assert.Equal(["a/x", "a/y"], Candidates.List(null, "a/x", "a/y", [], Candidates.ByOrder));
        Assert.Equal(["a/x"], Candidates.List(null, "a/x", "a/x", [], Candidates.ByOrder));
        Assert.Equal(["a/z", "a/y"], Candidates.List("a/z", "a/x", "a/y", [], Candidates.ByRoom));
    }

    [Fact]
    public void With_an_order_the_choice_goes_first_and_neither_the_named_model_nor_the_fallback_counts()
    {
        Assert.Equal(Order, Candidates.List(null, "a/named", "a/fallback", Order, Candidates.ByOrder));
        Assert.Equal(["codex/big", "openai/paid", "openrouter/a:free", "openai/other"], Candidates.List("codex/big", "a/named", "a/fallback", Order, Candidates.ByOrder));
    }

    [Fact]
    public void Most_room_takes_plans_by_what_is_left_then_free_then_paid_in_the_owners_order()
    {
        var left = new Dictionary<string, double> { ["codex"] = 0 };
        // a plan without anything left still stands first: the call passes it over
        Assert.Equal(["codex/big", "openrouter/a:free", "openai/paid", "openai/other"], Candidates.List(null, null, null, Order, Candidates.ByRoom, left, Free));
        Assert.Equal(["codex/big", "openrouter/a:free", "openai/paid", "openai/other"], Candidates.List(null, null, null, Order, Candidates.ByRoom, null, Free));
        Assert.Equal(["openai/other", "codex/big", "openrouter/a:free", "openai/paid"], Candidates.List("openai/other", null, null, Order, Candidates.ByRoom, left, Free));
        // two plan models keep the owner's order, and unknown room comes after a reading
        Assert.Equal(["codex/a", "codex/b", "openai/paid"], Candidates.List(null, null, null, ["openai/paid", "codex/a", "codex/b"], Candidates.ByRoom, left, Free));
        Assert.True(Candidates.ValidMode("order") && Candidates.ValidMode("room") && !Candidates.ValidMode("cheap") && !Candidates.ValidMode(null));
    }

    [Fact]
    public void Who_does_it_now_is_the_first_that_is_not_at_its_limit_and_the_first_skipped_one_is_named()
    {
        var until = new DateTimeOffset(2026, 12, 26, 23, 0, 0, TimeSpan.Zero);
        var list = Candidates.List(null, null, null, ["codex/big", "openai/paid", "openrouter/a:free"], Candidates.ByOrder);
        Passed? Full(string model, params string[] providers) => providers.Any(p => model.StartsWith(p + "/", StringComparison.Ordinal)) ? new Passed(true, until) : null;

        Assert.Equal(new Doing("codex/big"), Candidates.Who(list, _ => null));
        // a full plan: the next one does it, and the page can say why and until when
        Assert.Equal(new Doing("openai/paid", "codex/big", new Passed(true, until)), Candidates.Who(list, m => Full(m, "codex")));
        // only the FIRST of the list is told about
        Assert.Equal(new Doing("codex/big"), Candidates.Who(list, m => Full(m, "openai")));
        Assert.Equal(new Doing(null, "codex/big", new Passed(true, until)), Candidates.Who(list, m => Full(m, "codex", "openai", "openrouter")));
        Assert.Equal(new Doing(null), Candidates.Who([], _ => null));
    }

    [Theory]
    [InlineData(30, 70, 40.0)]
    [InlineData(70, 70, 0.0)]
    [InlineData(90, 70, 0.0)]
    [InlineData(30, 100, 70.0)]
    [InlineData(0, 0, 0.0)]
    public void For_apps_the_plan_is_left_only_up_to_the_reserve(double used, int reserve, double left)
    {
        Assert.Equal(left, ProviderRoom.PlanLeftForApps(new("plus", [new(used, 300, null)]), reserve));
        Assert.Null(ProviderRoom.PlanLeftForApps(null, reserve));
    }

    [Fact]
    public void The_plan_left_is_that_of_the_fuller_window()
    {
        Assert.Null(ProviderRoom.PlanLeft(null));
        Assert.Null(ProviderRoom.PlanLeft(new("plus", [])));
        Assert.Equal(20, ProviderRoom.PlanLeft(new("plus", [new(30, 300, null), new(80, 10080, null)])));
    }
}
