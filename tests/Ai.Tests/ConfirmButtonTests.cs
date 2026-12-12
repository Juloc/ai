using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Npgsql;

namespace Ai.Tests;

/// <summary>
/// AUTH-15, decision 466: the button of a form is the confirmation of its step, and only with the purpose of that step, the form token of the session IN the form and the own origin.
/// Anything less ends on the confirm page and the step does not run.
/// </summary>
public sealed partial class ConfirmButtonTests
{
    [GeneratedRegex(@"name=""_token""\s+value=""([^""]+)""")]
    private static partial Regex TokenField();

    [Fact]
    public async Task Unblocking_an_app_by_its_button_needs_the_purpose_the_form_token_and_the_own_origin()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (_, session) = await kit.AddPersonAsync("admin1", Roles.Admin);
        var id = Guid.NewGuid();
        await Exec(kit, "insert into ai_apps (id, name, key_hash, key_hint, active, allowed) values ($1, 'Notes', $2, 'abcd', false, array['fake']::text[])", id, new byte[32]);

        var page = await kit.Client.SendAsync(kit.Get("/apps/" + id, session), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("name=\"_confirms\" value=\"ai.app\"", html);          // the page's own button carries the purpose of the step
        var m = TokenField().Match(html);
        Assert.True(m.Success);
        var token = m.Groups[1].Value;

        // no purpose: the person is sent to the confirm page and nothing runs
        await Post(kit, session, id, [("do", "unblock"), ("_token", token)]);
        Assert.False(await Active(kit, id));
        // the purpose of another step does not count for this one
        await Post(kit, session, id, [("do", "unblock"), ("_confirms", "ai.key"), ("_token", token)]);
        Assert.False(await Active(kit, id));
        // the purpose without the token of the form confirms nothing, with the header of a script neither
        await Post(kit, session, id, [("do", "unblock"), ("_confirms", "ai.app")], script: true);
        Assert.False(await Active(kit, id));
        await Post(kit, session, id, [("do", "unblock"), ("_confirms", "ai.app"), ("_token", "wrong" + token)]);
        Assert.False(await Active(kit, id));
        // a foreign origin is refused before anything
        await Post(kit, session, id, [("do", "unblock"), ("_confirms", "ai.app"), ("_token", token)], origin: "https://evil.example");
        Assert.False(await Active(kit, id));

        // the purpose, the token in the form and the own origin: one press, no confirm page
        var done = await Post(kit, session, id, [("do", "unblock"), ("_confirms", "ai.app"), ("_token", token)]);
        Assert.True(await Active(kit, id));
        Assert.Equal("/apps/" + id, done.Headers.Location?.OriginalString);
    }

    private static async Task<HttpResponseMessage> Post(AppKit kit, string session, Guid id, (string, string)[] fields, bool script = false, string origin = "http://localhost")
    {
        var request = kit.Get("/apps/" + id, session);
        request.Method = HttpMethod.Post;
        request.Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)));
        request.Headers.Add("Origin", origin);
        if (script) request.Headers.Add("X-Base", "1");
        return await kit.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<bool> Active(AppKit kit, Guid id)
    {
        await using var cmd = kit.Data.CreateCommand("select active from ai_apps where id = $1");
        cmd.Parameters.Add(new NpgsqlParameter { Value = id });
        return (bool)(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    private static async Task Exec(AppKit kit, string sql, params object[] args)
    {
        await using var cmd = kit.Data.CreateCommand(sql);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
