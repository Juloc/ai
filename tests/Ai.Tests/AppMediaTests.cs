using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>The one button of the app page for picture and speech limits: both kinds in one transaction, and no widening without the proof.</summary>
public sealed class AppMediaTests
{
    private static async Task<(long?, long?, long?, long?)> Now(Env env, Guid id)
    {
        var app = (await env.Run(env.Svc<ReadApp>(), id)).Value.App;
        return (app.ImageDay, app.ImageMonth, app.SpeechDayChars, app.SpeechMonthChars);
    }

    [Fact]
    public async Task Both_kinds_are_written_together_or_not_at_all_and_widening_needs_the_proof()
    {
        await using var env = await Start();
        var (id, _) = await env.NewApp();
        await env.Ok(env.Svc<WidenAppMedia>(), new AppMedia(id, 10, 100, 500, 1000));
        Assert.Equal("ai.app", env.Svc<WidenAppMedia>().Info.StepUp);

        // fewer pictures (a write) together with more characters: the refusal takes the first write back
        foreach (var wider in new[] { new AppMedia(id, 5, 50, 500, 2000), new AppMedia(id, 10, 200, 100, 500) })
        {
            Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SetAppMedia>(), wider)).Error!.Code);
            Assert.Equal((10, 100, 500, 1000), await Now(env, id));
        }
        // a wrong value in one kind: nothing of either
        var bad = await env.Run(env.Svc<WidenAppMedia>(), new AppMedia(id, 1, 2, -1, -1));
        Assert.False(bad.Ok);
        Assert.Equal(["speechDay", "speechMonth"], bad.Error!.Fields!.Keys.Order().ToArray());
        Assert.Equal((10, 100, 500, 1000), await Now(env, id));

        await env.Ok(env.Svc<SetAppMedia>(), new AppMedia(id, 5, 50, null, null));
        Assert.Equal((5, 50, null, null), await Now(env, id));
    }
}
