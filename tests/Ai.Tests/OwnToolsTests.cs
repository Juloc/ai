using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text;
using Ai.Integrations;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using static Ai.Tests.AiGatewayTests;

namespace Ai.Tests;

/// <summary>
/// The AI app's own actions as tools of the base's tool door (<c>/api/mcp/v1</c>, docs/TOOLS.md): what a person's access token may reach (only their own rows), what a dangerous tool says about itself,
/// and what is never a tool (rights, keys). Through the real door with a real token; a write waits for the person's yes, so a write that has to run is freed for the test the way a person frees it (<c>freed_tools</c>).
/// </summary>
public sealed class OwnToolsTests
{
    private static readonly string[] NeverTools =
    [
        "create_mcp_client", "unblock_mcp_client", "rekey_mcp_client", "enable_mcp", "set_mcp_client_person",
        "create_app", "widen_app", "set_app_media", "widen_app_media", "unblock_app", "rotate_app_key", "delete_app", "enable_provider", "enable_provider_trust", "set_provider_trusted",
        "set_provider_key", "clear_provider_key", "widen_ai_settings", "widen_person_limits",
        "codex_start_login", "codex_cancel_login", "codex_logout", "run_suggestion", "decline_suggestion",
        "save_memory_proposal", "decline_memory_proposal", "undo_memory_proposal", "continue_daily_note_in_chat",
    ];

    /// <summary>A person with a token for the tool door (the token is shown once: here it is made straight in the table).</summary>
    internal static async Task<(Guid Id, string Token)> Person(Env env, string name, bool readOnly = false, string role = "owner")
    {
        var (id, _) = await env.Kit.AddPersonAsync(name, role);
        var token = AccessTokenStore.NewToken();
        await env.Exec("insert into access_tokens (id, user_id, name, hash, read_only, created_at, created_by, expires_at) values ($1, $2, 'test', $3, $4, now(), $2, now() + interval '1 day')", Guid.NewGuid(), id, AccessTokenStore.Hash(token), readOnly);
        return (id, token);
    }

    /// <summary>The person frees a routine tool (the page "AI tools" does this with a step-up).</summary>
    private static Task Free(Env env, Guid person, params string[] tools) =>
        Task.WhenAll(tools.Select(t => env.Exec("insert into freed_tools (user_id, tool, mode, freed_at) values ($1, $2, 'free', now())", person, t)));

    internal static async Task<JsonElement> Rpc(Env env, string token, string method, object? parameters = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1") { Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method, @params = parameters }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await env.Http.SendAsync(request, TestContext.Current.CancellationToken);
        return await Json(response);
    }

    /// <summary>The result of one call: whether it failed, and the text the tool answered with (its JSON on success, the code on a failure).</summary>
    internal static async Task<(bool Failed, string Text)> Call(Env env, string token, string tool, object? arguments = null)
    {
        var r = await Rpc(env, token, "tools/call", new { name = tool, arguments = arguments ?? new { } });
        Assert.True(r.TryGetProperty("result", out var result), r.ToString());
        var text = string.Join("\n", result.GetProperty("content").EnumerateArray().Select(c => c.GetProperty("text").GetString()));
        return (result.TryGetProperty("isError", out var e) && e.GetBoolean(), text);
    }

    internal static async Task<Dictionary<string, JsonElement>> ListAll(Env env, string token)
    {
        var tools = new Dictionary<string, JsonElement>();
        string? cursor = null;
        do
        {
            var r = await Rpc(env, token, "tools/list", cursor is null ? new { all = true } : new { all = true, cursor });
            var result = r.GetProperty("result");
            foreach (var t in result.GetProperty("tools").EnumerateArray()) tools[t.GetProperty("name").GetString()!] = t.Clone();
            cursor = result.TryGetProperty("nextCursor", out var n) ? n.GetString() : null;
        } while (cursor is not null);
        return tools;
    }

    private static Task<Guid> NewChat(Env env, Guid person, string title)
    {
        var id = Guid.NewGuid();
        return env.Exec("insert into chat_conversations (id, user_id, title) values ($1, $2, $3)", id, person, title).ContinueWith(_ => id, TaskScheduler.Default);
    }

    [Fact]
    public async Task Person_B_cannot_read_rename_or_delete_the_chat_of_person_A_through_the_tool_door()
    {
        await using var env = await Start();
        var (a, tokenA) = await Person(env, "tools-a");
        var (b, tokenB) = await Person(env, "tools-b");
        var chat = await NewChat(env, a, "Private plans of A");
        await Free(env, b, "rename_chat");

        var own = await Call(env, tokenA, "read_chat", new { id = chat });
        Assert.False(own.Failed, own.Text);
        Assert.Contains("Private plans of A", own.Text);

        var read = await Call(env, tokenB, "read_chat", new { id = chat });
        Assert.True(read.Failed);
        Assert.DoesNotContain("Private plans", read.Text);
        var list = await Call(env, tokenB, "read_chats");
        Assert.False(list.Failed, list.Text);
        Assert.DoesNotContain("Private plans", list.Text);

        var rename = await Call(env, tokenB, "rename_chat", new { id = chat, title = "Taken over" });          // B has freed the tool, so it runs, and still finds no chat of its own with this id
        Assert.True(rename.Failed);
        var delete = await Call(env, tokenB, "delete_chat", new { id = chat });                                // a dangerous tool is never freed: it asks, and runs for nobody's id but its own
        Assert.True(delete.Failed);
        Assert.Contains("approval_needed", delete.Text);
        var restore = await Call(env, tokenB, "restore_chat", new { id = chat });
        Assert.True(restore.Failed);

        Assert.Equal("Private plans of A", (await env.Kit.Data.QueryAsync("select title from chat_conversations where id = $1 and deleted_at is null", r => r.GetString(0), TestContext.Current.CancellationToken, chat)).Single());
    }

    [Fact]
    public async Task A_person_deletes_a_chat_with_the_tool_only_after_a_yes_and_the_bin_keeps_it()
    {
        await using var env = await Start();
        var (a, tokenA) = await Person(env, "tools-del");
        var chat = await NewChat(env, a, "To the bin");
        await Free(env, a, "delete_chat", "restore_chat");          // the person's own switch does not free a dangerous tool

        var asked = await Call(env, tokenA, "delete_chat", new { id = chat });
        Assert.True(asked.Failed);
        Assert.Contains("approval_needed", asked.Text);
        Assert.Equal(1, await env.Scalar("select count(*) from chat_conversations where id = $1 and deleted_at is null", chat));

        // the person's own press (the page) deletes it; the tool then brings it back from the bin
        await env.Exec("update chat_conversations set deleted_at = now() where id = $1", chat);
        var restored = await Call(env, tokenA, "restore_chat", new { id = chat });
        Assert.False(restored.Failed, restored.Text);
        Assert.Equal(1, await env.Scalar("select count(*) from chat_conversations where id = $1 and deleted_at is null", chat));
    }

    [Fact]
    public async Task A_dangerous_tool_lists_destructiveHint_a_read_lists_readOnlyHint_and_no_rights_service_is_a_tool()
    {
        await using var env = await Start();
        var (_, token) = await Person(env, "tools-list");
        var tools = await ListAll(env, token);

        Assert.True(tools["delete_chat"].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
        Assert.True(tools["read_chats"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        Assert.False(tools["create_chat"].GetProperty("annotations").TryGetProperty("destructiveHint", out var d) && d.GetBoolean());
        foreach (var never in NeverTools) Assert.DoesNotContain(never, tools.Keys);
    }

    [Fact]
    public async Task Person_B_cannot_read_change_or_delete_the_memory_of_person_A_through_the_tool_door()
    {
        await using var env = await Start();
        var (a, tokenA) = await Person(env, "tools-ma");
        var (b, tokenB) = await Person(env, "tools-mb");
        await Free(env, a, "add_memory", "edit_memory");
        await Free(env, b, "edit_memory", "restore_memory");
        var made = await Call(env, tokenA, "add_memory", new { kind = "fact", text = "A keeps bees" });
        Assert.False(made.Failed, made.Text);
        var line = (await env.Kit.Data.QueryAsync("select id from memories where user_id = $1", r => r.GetGuid(0), TestContext.Current.CancellationToken, a)).Single();

        var read = await Call(env, tokenB, "read_memory");
        Assert.False(read.Failed, read.Text);
        Assert.DoesNotContain("bees", read.Text);
        Assert.True((await Call(env, tokenB, "edit_memory", new { id = line, text = "B was here" })).Failed);          // freed for B, still not B's line
        var delete = await Call(env, tokenB, "delete_memory", new { id = line });
        Assert.True(delete.Failed);
        Assert.Contains("approval_needed", delete.Text);
        var clear = await Call(env, tokenB, "clear_memory");                                                          // dangerous: asks first, and B has no line of A's to clear anyway
        Assert.True(clear.Failed);
        Assert.Contains("approval_needed", clear.Text);
        Assert.Equal("A keeps bees", (await env.Kit.Data.QueryAsync("select text from memories where id = $1 and deleted_at is null", r => r.GetString(0), TestContext.Current.CancellationToken, line)).Single());

        // the owner's own freed edit works and can be taken back with the undo the tool names
        var edit = await Call(env, tokenA, "edit_memory", new { id = line, text = "A keeps bees and goats" });
        Assert.False(edit.Failed, edit.Text);
        var back = await Call(env, tokenA, "revert_memory", new { id = line });
        Assert.True(back.Failed);                                                       // revert_memory is routine but not freed here: it asks
        Assert.Contains("approval_needed", back.Text);
    }

    [Fact]
    public async Task The_agent_door_reads_never_a_key_and_only_takes_rights_away()
    {
        await using var env = await Start();
        var (_, tokenA) = await Person(env, "tools-mcp");
        var made = await env.Run(env.Svc<EnableMcp>(), new None());
        Assert.True(made.Ok, made.Error?.Code);
        var created = await env.Run(env.Svc<CreateMcpClient>(), new NewMcpClient("Claude Code", null));
        Assert.True(created.Ok, created.Error?.Code);
        var admin = await env.Kit.Data.ScalarAsync<Guid>("select id from users where name = 'admin1'", TestContext.Current.CancellationToken);
        await McpTests.SaveConnection(env, "https://julos.example", "JulOS", McpTests.JulosKey, [McpRules.JulosScope], admin);
        await McpTests.SetHub(env, "https://julos.example");
        await env.Exec("insert into mcp_client_apps (client_id, app_key, app_name, state, tools, seen_at) values ($1, 'https://notes.example', 'Notes', 'allowed', 3, now()), ($1, 'https://nameless.example', 'https://nameless.example', 'allowed', 1, now())", created.Value.Id);
        await env.Exec("insert into mcp_approvals (id, client_id, client_name, user_id, app_origin, tool) values ($1, $2, 'Claude Code', $3, 'https://nameless.example', 'add_item')", Guid.NewGuid(), created.Value.Id, admin);
        var tools = await ListAll(env, tokenA);
        Assert.True(tools["block_mcp_client"].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
        Assert.True(tools["delete_mcp_client"].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
        Assert.True(tools["disable_mcp"].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
        Assert.False(tools["cancel_mcp_approval"].GetProperty("annotations").TryGetProperty("destructiveHint", out var d) && d.GetBoolean());

        foreach (var read in new[] { await Call(env, tokenA, "read_mcp"), await Call(env, tokenA, "read_mcp_client", new { id = created.Value.Id }) })
        {
            Assert.False(read.Failed, read.Text);
            Assert.Contains("Claude Code", read.Text);
            Assert.DoesNotContain(created.Value.Key, read.Text);
            var hash = AiRules.HashKey(created.Value.Key);
            Assert.DoesNotContain(Convert.ToHexString(hash), read.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Convert.ToBase64String(hash), read.Text);
            Assert.DoesNotContain("keyHash", read.Text, StringComparison.OrdinalIgnoreCase);          // the hashes of the keys of the JulOS connection are no part of the answer
            Assert.DoesNotContain("://", read.Text);                                                  // no internal address
            Assert.Contains("\"julosConnected\":true", read.Text);
        }
        var asked = await Call(env, tokenA, "block_mcp_client", new { id = created.Value.Id });
        Assert.True(asked.Failed);
        Assert.Contains("approval_needed", asked.Text);
        Assert.Equal(1, await env.Scalar("select count(*) from mcp_clients where id = $1 and active", created.Value.Id));
    }

    [Fact]
    public async Task The_AI_cannot_widen_an_app_a_provider_the_settings_or_the_limits_through_a_tool()
    {
        await using var env = await Start();
        var (a, token) = await Person(env, "tools-widen");
        var app = await env.NewApp("Notes", allowed: ["fake"], daily: 100, monthly: 1000);
        await env.Ok(env.Svc<WidenPersonLimits>(), new PersonLimits(50, 500));
        var wider = new AppInput("Notes", ["fake"], 100, 1000, 60, true, ["ai"], false, null);
        (string Tool, object Arguments)[] calls =
        [
            ("update_app", new { id = app.Id, input = new { name = "Notes", allowed = new[] { "fake" }, dailyTokens = 100, monthlyTokens = 1000, ratePerMinute = 60, allowFiles = true, scopes = new[] { "ai" }, sensitive = false } }),
            ("save_person_limits", new { dayTokens = 90, monthTokens = 500 }),
            ("set_provider_enabled", new { id = "openai", enabled = true }),
            ("save_ai_settings", new { enabled = true, defaultModel = "", codexReservePercent = 100 }),
            ("set_app_speech", new { id = app.Id, dayChars = (long?)null, monthChars = 1000 }),
            ("set_app_images", new { id = app.Id, dayImages = (long?)null, monthImages = 10 }),
            ("set_paid_speech", new { value = true }),
            ("set_app_active", new { id = app.Id, active = true }),
        ];
        // all of them are dangerous: the person's own switch frees none of them, so a token never runs one
        await Free(env, a, calls.Select(c => c.Tool).ToArray());
        foreach (var (tool, arguments) in calls)
        {
            var asked = await Call(env, token, tool, arguments);
            Assert.True(asked.Failed, tool);
            Assert.Contains("approval_needed", asked.Text);
        }
        // and with the person's yes the service itself still refuses what gives more
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<UpdateApp>(), new AppChange(app.Id, wider))).Error!.Code);
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SavePersonLimits>(), new PersonLimits(90, 500))).Error!.Code);
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SetProviderEnabled>(), new ProviderSwitch("openai", true))).Error!.Code);
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SaveAiSettings>(), new AiSettingsInput(true, null, 100))).Error!.Code);
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SetAppSpeech>(), new AppSpeech(app.Id, null, 1000))).Error!.Code);
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SetAppImages>(), new AppImages(app.Id, null, 10))).Error!.Code);
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SetPaidSpeech>(), true)).Error!.Code);
        Assert.Equal("widening_needs_proof", (await env.Run(env.Svc<SetAppActive>(), new AppActive(app.Id, true))).Error!.Code);
    }

    [Fact]
    public async Task Every_service_of_the_app_in_the_areas_User_and_Admin_carries_exactly_one_mark_and_no_door_service_is_a_tool()
    {
        await using var env = await Start();
        var services = env.Kit.App.Services.GetServices<IService>().ToList();
        Assert.Empty(ToolMarks.Unmarked(services));
        foreach (var s in services.Where(s => s.Info.Area is Area.Door or Area.System or Area.Public)) Assert.False(ToolMarks.IsTool(s.GetType()), s.GetType().Name);
        var (_, token) = await Person(env, "tools-marks");
        var names = (await ListAll(env, token)).Keys.ToHashSet();
        Assert.Subset(names, new HashSet<string>(["read_chats", "read_chat", "read_memory", "read_daily_note_today", "read_mcp", "read_apps", "read_ai_overview", "read_usage", "read_models"]));
        Assert.True((await Rpc(env, token, "tools/list")).GetProperty("result").GetProperty("tools").GetArrayLength() <= 10);          // the main tools only: at most about ten
    }

    [Fact]
    public async Task No_tool_leaves_the_outside_unsaid_and_the_list_marks_what_holds_text_and_what_goes_out()
    {
        await using var env = await Start();
        Assert.Empty(ToolMarks.UnsaidOut(env.Kit.App.Services.GetServices<IService>()));
        var (_, token) = await Person(env, "tools-out");
        var tools = await ListAll(env, token);
        bool Meta(string tool, string mark) => tools[tool].TryGetProperty("_meta", out var m) && m.TryGetProperty(mark, out var v) && v.ValueKind == JsonValueKind.True;
        foreach (var read in new[] { "read_chats", "read_chat", "read_daily_note_today", "read_memory", "read_mcp", "read_mcp_client", "read_apps", "read_app", "read_usage", "delete_memory", "read_models", "read_chat_models" }) Assert.True(Meta(read, "foreignText"), read);
        Assert.True(Meta("save_daily_note", "outside"));
        Assert.Equal(["save_ai_settings", "save_daily_note", "set_app_active", "set_app_images", "set_app_models", "set_app_order", "set_app_speech", "set_free_only", "set_memory_use", "set_paid_speech", "set_provider_enabled", "update_app"], tools.Keys.Where(t => Meta(t, "outside")).Order());
    }

    [Fact]
    public async Task The_limits_of_an_app_are_numbers_through_the_tool_door_and_passing_them_back_leaves_them_unchanged()
    {
        await using var env = await Start();
        var (_, token) = await Person(env, "tools-limits");
        var app = await env.NewApp("Notes", allowed: ["fake"], daily: 1234, monthly: 56789);
        await env.Ok(env.Svc<WidenPersonLimits>(), new PersonLimits(50, 500));

        var read = await Call(env, token, "read_app", new { id = app.Id });
        Assert.False(read.Failed, read.Text);
        var shown = JsonDocument.Parse(read.Text).RootElement.GetProperty("app");
        Assert.Equal(1234, shown.GetProperty("dailyTokenLimit").GetInt64());
        Assert.Equal(56789, shown.GetProperty("monthlyTokenLimit").GetInt64());
        foreach (var tool in new[] { "read_apps", "read_usage", "read_ai_overview" })
        {
            var answer = await Call(env, token, tool, tool == "read_usage" ? new { value = 7 } : null);
            Assert.False(answer.Failed, answer.Text);
            Assert.DoesNotContain("[removed]", answer.Text);
        }

        var arguments = new
        {
            id = app.Id,
            input = new
            {
                name = "Notes renamed",
                allowed = shown.GetProperty("allowed").EnumerateArray().Select(x => x.GetString()).ToArray(),
                dailyTokens = shown.GetProperty("dailyTokenLimit").GetInt64(),
                monthlyTokens = shown.GetProperty("monthlyTokenLimit").GetInt64(),
                ratePerMinute = shown.GetProperty("ratePerMinute").GetInt32(),
                allowFiles = shown.GetProperty("allowFiles").GetBoolean(),
                scopes = shown.GetProperty("scopes").EnumerateArray().Select(x => x.GetString()).ToArray(),
                sensitive = shown.GetProperty("sensitive").GetBoolean(),
            },
        };
        // update_app is dangerous and waits for the person's yes: what the tool door binds from these arguments is run here as that yes would run it
        var bound = JsonSerializer.SerializeToElement(arguments).Deserialize<AppChange>(JsonSerializerOptions.Web)!;
        await env.Ok(env.Svc<UpdateApp>(), bound);
        Assert.Equal(1L, await env.Scalar("select count(*) from ai_apps where id = $1 and name = 'Notes renamed' and daily_tokens = 1234 and monthly_tokens = 56789", app.Id));
    }

    [Fact]
    public async Task What_takes_something_away_that_only_the_person_can_give_back_is_dangerous()
    {
        await using var env = await Start();
        var (_, token) = await Person(env, "tools-danger");
        var tools = await ListAll(env, token);
        foreach (var name in new[] { "save_ai_settings", "set_provider_enabled", "set_paid_speech", "set_app_speech", "set_app_images", "set_app_models", "set_app_order", "update_app", "save_person_limits" })
            Assert.True(tools[name].GetProperty("annotations").GetProperty("destructiveHint").GetBoolean(), name);
    }

    /// <summary>An agent of a person with one request that waits; returns the request.</summary>
    private static async Task<Guid> Waiting(Env env, Guid person, string agent)
    {
        var client = Guid.NewGuid();
        var request = Guid.NewGuid();
        await env.Exec("insert into mcp_clients (id, name, key_hash, key_hint, user_id) values ($1, $2, sha256($2::text::bytea), 'abcd', $3)", client, agent, person);
        await env.Exec("insert into mcp_approvals (id, client_id, client_name, user_id, app_origin, tool) values ($1, $2, $3, $4, 'https://notes.example', 'add_item')", request, client, agent, person);
        return request;
    }

    [Fact]
    public async Task Through_the_tool_door_an_administrator_ends_only_the_requests_of_their_own_agents()
    {
        await using var env = await Start();
        var (admin, token) = await Person(env, "tools-cancel-admin", role: Roles.Admin);
        var (other, _) = await Person(env, "tools-cancel-other");
        var own = await Waiting(env, admin, "own agent");
        var theirs = await Waiting(env, other, "their agent");
        await Free(env, admin, "cancel_mcp_approval");

        var refused = await Call(env, token, "cancel_mcp_approval", new { id = theirs });
        Assert.True(refused.Failed, refused.Text);
        Assert.Equal(1L, await env.Scalar("select count(*) from mcp_approvals where id = $1 and state = 'waiting'", theirs));
        var done = await Call(env, token, "cancel_mcp_approval", new { id = own });
        Assert.False(done.Failed, done.Text);
        Assert.Equal(0L, await env.Scalar("select count(*) from mcp_approvals where id = $1 and state = 'waiting'", own));          // cancelled (the worker may have ended and removed it already)

        await env.Ok(env.Svc<CancelMcpApproval>(), theirs);          // the administrator's own press on the page reaches anybody's, as before
    }

    private const string SignInAddress = "https://auth.openai.com/codex/device", SignInCode = "ABCD-12345";

    /// <summary>A Codex program whose device sign-in prints its address and code and then waits for the person; every other command ends with a failure.</summary>
    private sealed class SigningIn : ICodexRunner
    {
        public bool Available => true;
        public string? Version => "0";
        public string WorkDirectory => "/work";
        public Task RefreshAsync(CancellationToken ct) => Task.CompletedTask;
        public ICodexProcess Start(CodexCommand command, CodexSelfTestArgs? selfTest = null) =>
            command == CodexCommand.Login ? new Program(SignInAddress + "\n" + SignInCode + "\n", waits: true) : new Program("", waits: false);

        private sealed class Program(string output, bool waits) : ICodexProcess
        {
            public Stream StandardInput { get; } = new MemoryStream();
            public Stream StandardOutput { get; } = new MemoryStream(Encoding.UTF8.GetBytes(output));
            public async Task<int> WaitForExitAsync(CancellationToken ct) { if (waits) await Task.Delay(Timeout.Infinite, ct); return 1; }
            public void Kill() { }
            public void Dispose() { }
        }
    }

    [Fact]
    public async Task No_tool_hands_out_the_address_or_the_code_of_a_running_ChatGPT_sign_in()
    {
        await using var env = await Start(replace: s => s.AddSingleton<ICodexRunner>(new SigningIn()));
        var (a, token) = await Person(env, "tools-signin");
        await env.Exec("insert into ai_providers (id, enabled) values ('codex', true) on conflict (id) do update set enabled = true");
        var bridge = env.Svc<ProviderRegistry>().Codex;
        bridge.StartLogin();
        for (var i = 0; i < 300 && bridge.LoginState().State != "waiting"; i++) await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.Equal((SignInAddress, SignInCode), (bridge.LoginState().Url, bridge.LoginState().Code));          // what the page shows
        await Free(env, a, "read_codex_reserve", "codex_self_test_now", "test_provider", "read_chat_models");

        var overview = await Call(env, token, "read_ai_overview");
        Assert.False(overview.Failed, overview.Text);
        Assert.Contains("\"state\":\"waiting\"", overview.Text);          // that a sign-in is running
        (string Tool, object Arguments)[] calls =
        [
            ("read_ai_overview", new { }), ("read_codex_reserve", new { }), ("codex_self_test_now", new { }), ("test_provider", new { value = "codex" }),
            ("read_ai_totals", new { }), ("read_mcp", new { }), ("read_models", new { }), ("read_chat_models", new { }),
        ];
        foreach (var (tool, arguments) in calls)
        {
            var raw = (await Rpc(env, token, "tools/call", new { name = tool, arguments })).ToString();
            Assert.DoesNotContain("approval_needed", raw);
            Assert.DoesNotContain(SignInCode, raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("auth.openai.com", raw, StringComparison.OrdinalIgnoreCase);
        }
    }
}
