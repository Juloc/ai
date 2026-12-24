namespace Ai.Tests;

/// <summary>The three ready-made orders (pure).</summary>
public sealed class OrderPresetTests
{
    private static ModelView M(string id, bool free = false, int? context = null, bool text = true) => new(id, id[..id.IndexOf('/')], id, [], false, free, Context: context, TextOnly: text);

    // the newest of a family is never the first or the last of the list
    private static readonly ModelView[] All =
    [
        M("codex/gpt-6-art", text: false), M("codex/gpt-5.5"), M("codex/gpt-5.4"),
        M("openai/gpt-5.2"), M("openai/gpt-5.10"), M("openai/gpt-5.9"), M("openai/gpt-4o"), M("openai/gpt-6-pro"), M("openai/gpt-4.1-mini"), M("openai/gpt-5-mini"), M("openai/gpt-5.4-mini"), M("openai/gpt-5.4-mini-2026-03-17"),
        M("anthropic/claude-3-5-haiku-20241022"), M("anthropic/claude-haiku-4-5-20251001"), M("anthropic/claude-opus-4-20250514"), M("anthropic/claude-opus-4-8"), M("anthropic/claude-opus-4-1-20250805"), M("anthropic/claude-sonnet-5-6"),
        M("openrouter/vendor/pro"), M("openrouter/vendor/small:free", free: true, context: 1000), M("openrouter/vendor/large:free", free: true, context: 9000), M("openrouter/openrouter/free", free: true), M("openrouter/anthropic/claude-opus-9"),
    ];

    [Fact]
    public void Each_preset_takes_the_newest_of_its_families_by_the_version_in_the_name()
    {
        Assert.Equal(["codex/gpt-5.5", "openrouter/openrouter/free"], OrderPresets.Of("save", All, false, null));
        Assert.Equal(["codex/gpt-5.5", "anthropic/claude-haiku-4-5-20251001", "openai/gpt-5.4-mini", "openrouter/openrouter/free"], OrderPresets.Of("even", All, false, null));
        Assert.Equal(["anthropic/claude-opus-4-8", "codex/gpt-5.5", "openai/gpt-5.10"], OrderPresets.Of("best", All, false, null));
        Assert.Empty(OrderPresets.Of("cheapest", All, false, null));
    }

    [Fact]
    public void Save_never_holds_a_model_that_costs_money_by_use()
    {
        // whatever is the default, and also when nothing free and no plan is there
        foreach (var fallback in All.Select(m => m.Id).Append(null))
            Assert.All(OrderPresets.Of("save", All, false, fallback), id => Assert.True(All.Single(m => m.Id == id) is { Free: true } or { Provider: "codex" }, id));
        var paid = All.Where(m => !m.Free && m.Provider != "codex").ToArray();
        Assert.Empty(OrderPresets.Of("save", paid, false, "openai/gpt-5.10"));
    }

    [Fact]
    public void The_free_pick_is_the_free_default_else_the_free_router_else_the_suggested_one()
    {
        Assert.Equal("openrouter/vendor/small:free", OrderPresets.Of("save", All, false, "openrouter/vendor/small:free")[1]);
        Assert.Equal("openrouter/openrouter/free", OrderPresets.Of("save", All, false, "openai/gpt-5.10")[1]);
        Assert.Equal("openrouter/vendor/large:free", OrderPresets.Of("save", [.. All.Where(m => m.Id != "openrouter/openrouter/free")], false, null)[1]);
    }

    [Fact]
    public void A_sensitive_app_never_gets_a_provider_that_is_not_trusted()
    {
        foreach (var preset in OrderPresets.Keys)
            Assert.DoesNotContain(OrderPresets.Of(preset, All, true, "openrouter/openrouter/free"), id => id.StartsWith("openrouter/", StringComparison.Ordinal));
        Assert.Equal(["codex/gpt-5.5"], OrderPresets.Of("save", All, true, "openrouter/openrouter/free"));
        Assert.Null(OrderPresets.ForProvider("openrouter", All, true, null));
    }

    [Fact]
    public void A_provider_without_the_family_is_left_out_and_nothing_stands_twice()
    {
        ModelView[] some = [M("openai/o4"), M("openai/gpt-4o-mini"), M("anthropic/claude-sonnet-5"), M("openrouter/openrouter/free", free: true)];
        Assert.Equal(["openrouter/openrouter/free"], OrderPresets.Of("even", some, false, "openrouter/openrouter/free"));
        Assert.Empty(OrderPresets.Of("best", some, false, null));
        // switched on by itself a provider brings its small one, a free one, the plan's first, else the first it lists
        Assert.Equal("openai/o4", OrderPresets.ForProvider("openai", some, false, null));
        Assert.Equal("anthropic/claude-haiku-4-5-20251001", OrderPresets.ForProvider("anthropic", All, false, null));
        Assert.Equal("codex/gpt-5.5", OrderPresets.ForProvider("codex", All, false, null));
        Assert.Equal("openrouter/openrouter/free", OrderPresets.ForProvider("openrouter", All, false, null));
    }
}
