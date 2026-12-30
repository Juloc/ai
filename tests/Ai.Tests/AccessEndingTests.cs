using Base.Accounts;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Ai.Tests;

/// <summary>C-32: blocking a person ends the keys of their agents for good and what those agents wait for; other people's agents stay.</summary>
public class AccessEndingTests
{
    [Fact]
    public async Task Blocking_a_person_takes_their_agents_keys_and_waiting_requests()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Boss", "admin");
        var leaver = await kit.AddPersonAsync("Leaver", "admin");
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        async Task<Guid> Client(Guid person, string key)
        {
            var id = Guid.NewGuid();
            await using var cmd = db.CreateCommand("insert into mcp_clients (id, name, key_hash, key_hint, user_id) values ($1, $2, $3, 'hint', $4)");
            foreach (var v in new object[] { id, key, AiRules.HashKey(key), person }) cmd.Parameters.Add(new NpgsqlParameter { Value = v });
            await cmd.ExecuteNonQueryAsync();
            await using var waiting = db.CreateCommand("insert into mcp_approvals (id, client_id, client_name, user_id, app_origin, tool) values (gen_random_uuid(), $1, $2, $3, 'https://app.example', 't')");
            foreach (var v in new object[] { id, key, person }) waiting.Parameters.Add(new NpgsqlParameter { Value = v });
            await waiting.ExecuteNonQueryAsync();
            return id;
        }
        var gone = await Client(leaver.Id, "ai_mcp_leaver-test-key");
        var kept = await Client(admin.Id, "ai_mcp_boss-test-key");

        await using var scope = kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        await request.ResolveCallerAsync(admin.Token, default);
        var people = scope.ServiceProvider.GetRequiredService<BlockPerson>();
        var blocked = await request.Run(people, new BlockInput(leaver.Id, true), default);
        Assert.True(blocked.Ok, blocked.Error?.Code + " " + blocked.Error?.Message);
        Assert.True((await request.Run(people, new BlockInput(leaver.Id, false), default)).Ok);          // unblocked again: the old key stays gone

        var clients = kit.App.Services.GetRequiredService<McpClientStore>();
        Assert.Null(await clients.FindByKeyAsync("ai_mcp_leaver-test-key"));
        Assert.Equal(kept, (await clients.FindByKeyAsync("ai_mcp_boss-test-key"))!.Id);
        async Task<string?> State(Guid id)
        {
            await using var cmd = db.CreateCommand("select state from mcp_approvals where client_id = $1");
            cmd.Parameters.Add(new NpgsqlParameter { Value = id });
            return (string?)await cmd.ExecuteScalarAsync();
        }
        Assert.Equal("cancel", await State(gone));
        Assert.Equal("waiting", await State(kept));
    }
}
