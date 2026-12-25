using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>The area "AI and models" of the administration: found from the overview and the administration, a suggestion that is not a choice, the save, and the same guard as before. And the rule of the suggestion (pure).</summary>
public sealed partial class AiModelsPageTests
{
    private const string Area = "/settings/ai-models";

    [GeneratedRegex(@"name=""_token""\s+value=""([^""]+)""")]
    private static partial Regex TokenField();

    private static ModelView Model(string id, string provider, bool free = false, bool textOnly = true) => new(id, provider, id, [], false, free, TextOnly: textOnly);

    private static async Task<string> Html(Env env, string url)
    {
        using var r = await env.Kit.Client.SendAsync(env.Kit.Get(url, env.Admin), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void The_suggestion_costs_nothing_when_it_can_and_never_answers_with_more_than_text()
    {
        ModelView paid = Model("openai/a", "openai"), free = Model("openrouter/b:free", "openrouter", free: true), codex = Model("codex/c", "codex"), other = Model("codex/d", "codex"), picture = Model("codex/p", "codex", textOnly: false);
        Assert.Null(ModelPicker.SuggestDefault([], [], []));
        Assert.Null(ModelPicker.SuggestDefault([picture], [], []));
        Assert.Equal(paid.Id, ModelPicker.SuggestDefault([paid], [], []));
        Assert.Equal(free.Id, ModelPicker.SuggestDefault([paid, free], [], [paid.Id]));          // a favourite that costs money does not go before a free one
        Assert.Equal(codex.Id, ModelPicker.SuggestDefault([paid, free, picture, codex, other], [], []));
        Assert.Equal(other.Id, ModelPicker.SuggestDefault([codex, other], [other.Id], []));
        Assert.Equal(codex.Id, ModelPicker.SuggestDefault([other, codex], [other.Id], [codex.Id]));
    }

    [Fact]
    public async Task Without_a_default_the_overview_leads_to_the_area_and_only_saving_chooses()
    {
        await using var env = await Start();
        await env.Exec("update ai_settings set enabled = true, default_model = null");
        var area = await Html(env, Area);
        Assert.Contains($"class=\"notice warn\"", await Html(env, "/"), StringComparison.Ordinal);
        Assert.Contains($"href=\"{Area}\"", await Html(env, "/"), StringComparison.Ordinal);
        Assert.Contains($"href=\"{Area}\"", await Html(env, "/administration"), StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"reserve\"", await Html(env, "/settings"), StringComparison.Ordinal);
        Assert.Contains("name=\"reserve\"", area, StringComparison.Ordinal);
        Assert.Matches(@"<option[^>]*value=""fake/[^""]+""[^>]*selected|<option[^>]*selected[^>]*value=""fake/", area);          // offered
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_settings where default_model is null"));          // and not chosen by looking

        using var post = env.Kit.Get(Area, env.Admin);
        post.Method = HttpMethod.Post;
        post.Headers.Add("Origin", "http://localhost");
        post.Content = new FormUrlEncodedContent([new("_token", TokenField().Match(area).Groups[1].Value), new("do", "settings"), new("model", "fake/echo"), new("reserve", "70")]);
        using var saved = await env.Kit.Client.SendAsync(post, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.SeeOther, saved.StatusCode);
        Assert.StartsWith(Area, saved.Headers.Location!.OriginalString, StringComparison.Ordinal);
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_settings where default_model = 'fake/echo' and enabled and codex_reserve_percent = 70"));
    }

    [Fact]
    public async Task A_member_neither_sees_nor_opens_the_area()
    {
        await using var env = await Start();
        var (_, member) = await env.Kit.AddPersonAsync("area-member", "member");
        using var refused = await env.Kit.Client.SendAsync(env.Kit.Get(Area, member), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        using var list = await env.Kit.Client.SendAsync(env.Kit.Get("/settings", member), TestContext.Current.CancellationToken);
        Assert.DoesNotContain(Area, await list.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }
}
