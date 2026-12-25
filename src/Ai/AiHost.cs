using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Settings;

using Ai.Gateway;

namespace Ai;

/// <summary>
/// The start app's own part of an app on 1.0: its definition (id, name, roles with their permissions, migrations) and the four calls of the base. Everything else (the data sources,
/// the accounts, the door, the guard, the headers, the texts and files) is the base's.
/// </summary>
public static class AiHost
{
    public const string AppIdValue = "ai";

    public static MigrationSet Migrations => MigrationSet.FromAssembly(typeof(AiHost).Assembly, "ai");

    /// <summary>The app's definition. The roles and their permissions are the one table of SEC-03; the role "admin" holds every permission and names none.</summary>
    public static BaseAppOptions Options => new(AppIdValue, "AI", typeof(AiHost).Assembly)
    {
        Migrations = [Migrations],
        Description = new Localized("The AI gateway of the family: provider keys, budgets and usage for every app.", "Das KI-Tor der Familie: Anbieter-Schlüssel, Budgets und Nutzung für jede App."),
        Icon = "spark",
        // this app is itself the AI: the hub's AI pages and cards stay out (its own are the app's pages)
        BaseApp = BasePageSet.All & ~BasePageSet.Ai,
        // granting half of connect (CONTRACT-03): apps_manage lets the owner's centre make, change and remove app entries; ai lets any app of the family use the AI directly (the hook in Build adds the gateway key to the answer)
        Connect = new ConnectOptions { Scopes = [new(AiRules.ManageScope, "connect.scope.apps_manage"), new(ConnectAiKeys.Scope, "connect.scope.ai")] },
        // the rights the AI app asks the hub for besides the built-in ones (decision 416): aihost lets the hub take the key for apps.manage after a one-click install (docs/MCP.md); tools lets this app list the apps of JulOS and have statements signed
        // (what the button on /mcp asks for, and a hand connect on the base page); JulOS's install code decides what the link really grants
        HubScopes = [HubHandoverWorker.HubScope, McpRules.JulosScope],
        AccentHue = 270,                       // the hue for /api/about and the hub tile (CONTRACT-02); the colour is AccentColor
        AccentColor = "#1f1f1f",                          // the same colour as --accent-color in Assets/app.css (COLOR-01): graphite like Caddy
        // the menu: five places in the phone's bar (375 px): chat, overview, apps, agents and the settings at the foot. The AI and its models, the providers and the people are areas of the administration, not places;
        // the usage is a part of the overview (its page /usage stays, reached from there)
        Places =
        [
            new("/chat", "nav.chat", "bot", "ai.chat"),
            new("/", "nav.overview", "home", "ai.read", Also: ["/usage"]),
            new("/apps", "nav.apps", "grid", "ai.read"),
            new("/mcp", "nav.mcp", "key", "ai.read"),
            new("/settings", "settings.title", "sliders", Permissions.Session, Foot: true),
            // the person's memory is a personal area of the settings (the owner's answer of 13 Dec: the chat menu and the settings, the pill keeps its four places)
            new("/memory", "memory.title", Ic.Memory, "ai.chat", SettingsGroup: "settings.group.person", SubKey: "settings.sub.memory"),
            new("/daily", "daily.title", Ic.Sun, "ai.chat", SettingsGroup: "settings.group.person", SubKey: "settings.sub.daily"),
            // the administration (UI-12, decision 859): its own side menu on a wide screen, a list on a phone. Nothing of it may stand on /settings itself, which a wide screen leaves at once
            new(Settings.AiModelsPage.Address, "settings.ai_area", Ic.Cpu, "ai.read", SettingsGroup: "settings.group.ai", SubKey: "settings.sub.ai_area") { Admin = true },
            new("/providers", "nav.providers", "spark", "ai.read", Also: ["/models"], SettingsGroup: "settings.group.ai", SubKey: "settings.sub.providers") { Admin = true },
            // People is the base's own place; the app declares it here so it stands in the same group (the base adds it among the working places otherwise)
            new("/people", "people.title", Ic.User, BasePermissions.People, SettingsGroup: "settings.group.ai", SubKey: "settings.sub.people") { Admin = true },
        ],
        // the administrator, the owner of the family and a member; the hub sends one of these keys as the role (AUTH-13)
        Roles =
        [
            new(Roles.Admin, new Localized("Administrator", "Administration")),
            new("owner", new Localized("Owner", "Eigentümer"), ["ai.read", "ai.write", "ai.chat"]),
            // a person who only has their own chat, memory, daily note and settings. It stays LAST: JulOS gives a new person the last role of this list that is not admin, and the base's AppRoles.Least takes the one with the fewest permissions
            new("member", new Localized("Member", "Mitglied"), ["ai.chat"]),
        ],
    };

    /// <summary>
    /// Makes the app. The connection string comes from the setting BASE_DB. <paramref name="configure"/> lets a test change the host (for example the test server); <paramref name="options"/> lets it
    /// change the app's definition (a place of the menu that only some roles may open).
    /// </summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        builder.Services.AddAi(builder.Configuration);
        var o = options is null ? Options : options(Options);
        // the answer of a connect that was granted "ai" carries a gateway key: the hook needs the database, which exists only after the build
        ConnectAiKeys? keys = null;
        if (o.Connect is { } connect) o = o with { Connect = connect with { ExtraForAsync = (granted, keyMade, ct) => keys is null ? ValueTask.FromResult<IReadOnlyDictionary<string, JsonNode?>?>(null) : keys.ExtraForAsync(granted, keyMade, ct), OnChanged = (tx, granted, _, after, ct) => ConnectAiKeys.EndAsync(tx, granted, after, ct) } };
        builder.AddBase(o);
        var app = builder.Build();
        keys = app.Services.GetRequiredService<ConnectAiKeys>();
        app.UseBase();
        app.MapBase();
        app.MapMcp();           // /api/agents/v1: the door for the owner's AI agents (A5)
        app.MapSystemApps();    // /api/system/apps: the centre makes app entries (a key of connect with the right apps.manage)
        app.MapGateway();       // /api/ai/v1: the contract for apps (docs/GATEWAY.md)
        app.MapMemory();        // /memory/download: the person's own lines as a text file (docs/MEMORY-PLAN.md)
        // after a committed change of the settings or a provider: stop or wake what runs (AiApply)
        var apply = app.Services.GetRequiredService<AiApply>();
        app.Services.GetRequiredService<Base.Service.WriteNotifier>().Subscribe(done =>
        {
            if (done.Service == typeof(SaveAiSettings) || done.Service == typeof(WidenAiSettings) || done.Service == typeof(SetProviderEnabled) || done.Service == typeof(EnableProvider)) _ = apply.RunAsync();
        });
        // a door that was shut (a client blocked, deleted or re-keyed, the MCP door switched off): what its client waits for is ended at JulOS at once (the worker does it again every turn)
        var approvals = app.Services.GetRequiredService<ApprovalWorker>();
        var toolEnds = app.Services.GetRequiredService<McpToolChatEnds>();
        app.Services.GetRequiredService<Base.Service.WriteNotifier>().Subscribe(done =>
        {
            if (done.Service == typeof(BlockMcpClient) || done.Service == typeof(DeleteMcpClient)) toolEnds.TellCommitted();          // the chats a tool call ended (a page tells its own)
        });
        app.Services.GetRequiredService<Base.Service.WriteNotifier>().Subscribe(done =>
        {
            if (done.Service == typeof(BlockMcpClient) || done.Service == typeof(DeleteMcpClient) || done.Service == typeof(RekeyMcpClient) || done.Service == typeof(CancelMcpApproval) || done.Service == typeof(DisableMcp)) _ = approvals.CancelAsync(CancellationToken.None);
        });
        return app;
    }

    /// <summary>Brings the schema up to date, writes the setup code to the log while there is no account, then starts.</summary>
    public static async Task StartAsync(WebApplication app)
    {
        await app.StartBaseAsync();
        await app.StartAsync();
    }
}

public static class AiProgram
{
    public static async Task Main(string[] args)
    {
        // two helpers for scripts/measure.sh, throwaway data only: a person with a real password hash and known one-time codes, and the code of the moment for a made-up secret
        if (args is ["seed-person", var name, var password, var secret, var recoveryPrefix, var count]) { await AiTools.SeedPersonAsync(name, password, secret, recoveryPrefix, int.Parse(count)); return; }
        if (args is ["code", var key]) { Console.WriteLine(AiTools.CodeNow(key)); return; }

        var app = AiHost.Build(args);
        await AiHost.StartAsync(app);
        await app.WaitForShutdownAsync();
    }
}

/// <summary>
/// What scripts/measure.sh needs to sign in for real: a person whose password is hashed by the base's own hasher, a made-up authenticator secret, and many one-time recovery
/// codes (a code of the app works once per 30 seconds, so a measurement of twenty sign-ins could not use it). Never a real person: the values come from the script.
/// </summary>
internal static class AiTools
{
    public static async Task SeedPersonAsync(string name, string password, string secret, string recoveryPrefix, int count)
    {
        var app = AiHost.Build([]);
        await app.StartBaseAsync();
        var users = app.Services.GetRequiredService<UserStore>();
        var hasher = app.Services.GetRequiredService<PasswordHasher>();
        var codes = Enumerable.Range(1, count).Select(i => RecoveryCodes.Hash($"{recoveryPrefix}-{i:0000}"));
        await users.CreateAsync(name, await hasher.HashAsync(password), secret, confirmed: true, codes, [Roles.Admin], replacePending: false);
    }

    public static string CodeNow(string secret) => Totp.Hotp(Base32.Decode(secret), TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);
}
