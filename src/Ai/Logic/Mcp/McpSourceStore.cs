using Base.Accounts;
using Base.Data;
using Base.Web;

namespace Ai;

/// <summary>
/// What the base's asking half of connect made (table <c>app_connections</c>, read with the base's own statement): the connections of kind app. Their keys are sealed by the base and opened only by <see cref="AppConnections"/>; a key leaves
/// this class only to the call at the app it belongs to.
/// <list type="bullet">
/// <item><b>JulOS</b> is the connection (kind hub with the right <c>tools</c>, or kind app) whose address is the hub's (the sign-in centre this app is switched on with, or the connection of kind hub) and NOTHING else: not a right a connection holds (an app answering with
/// <c>statements</c> is not JulOS), not a name. It is the one that signs statements and lists the apps (JulOS has no tools of its own). Without a hub there is no JulOS.</item>
/// <item><b>The apps</b> are the other connections of kind app that hold the right <c>tools</c>: their tools come through this door as <c>&lt;app&gt;_&lt;tool&gt;</c>, every call with a statement JulOS signed.</item>
/// </list>
/// </summary>
public sealed class McpSourceStore(DataSources data, AppConnections connections, HubSettingsStore hub)
{
    /// <summary>The origin of the hub: the sign-in centre while it is switched on, else the connection of kind hub if there is one. A page reads it with no trip (it is kept in memory by the base).</summary>
    private static string? HubOrigin(string? active, IEnumerable<ConnectionRow> rows) =>
        ConnectRules.OriginOf(active) ?? rows.Where(r => r.Kind == ConnectionKind.Hub).Select(r => ConnectRules.OriginOf(r.Origin)).FirstOrDefault(o => o is not null);

    /// <summary>
    /// Which of the connections is JulOS (pure, so the pages and the door agree): a connection at the hub's address, and only there: a right a connection says it holds proves nothing. Either the connection of kind hub that holds
    /// <c>tools</c> (what the install link from the store makes: one key for signin, tools, notify and aihost) or one of kind app (the older way by hand). When both are there the newer wins: every connect gives a new key at JulOS
    /// and the older one stops working there.
    /// </summary>
    public static ConnectionRow? PickJulos(IReadOnlyList<ConnectionRow> rows, string? hubOrigin) =>
        hubOrigin is null ? null : rows
            .Where(r => ConnectRules.OriginOf(r.Origin) == hubOrigin && (r.Kind == ConnectionKind.App || r.Kind == ConnectionKind.Hub && r.Scopes.Contains(McpRules.JulosScope)))
            .OrderByDescending(r => r.LinkedAt).FirstOrDefault();

    /// <summary>The apps that offer their tools: kind app, the right <c>tools</c>, and not JulOS.</summary>
    public static IReadOnlyList<ConnectionRow> PickApps(IReadOnlyList<ConnectionRow> rows, ConnectionRow? julos) =>
        [.. rows.Where(r => r.Kind == ConnectionKind.App && r.Scopes.Contains(McpRules.JulosScope) && r.Id != julos?.Id)];

    private async Task<IReadOnlyList<ConnectionRow>> RowsAsync(CancellationToken ct) => await data.Read.QueryAsync(AppConnectionStore.ListSql, AppConnectionStore.Read, ct);

    /// <summary>The connection of JulOS, for the page: from rows already read.</summary>
    public ConnectionRow? JulosOf(IReadOnlyList<ConnectionRow> rows) => PickJulos(rows, HubOrigin(hub.ActiveOrigin, rows));

    /// <summary>The hub's address as the page finds it (the sign-in centre while it is switched on, else the connection of kind hub), from rows already read; null when none is known.</summary>
    public string? HubOriginOf(IReadOnlyList<ConnectionRow> rows) => HubOrigin(hub.ActiveOrigin, rows);

    public async Task<ConnectionRow?> RowAsync(CancellationToken ct = default) => JulosOf(await RowsAsync(ct));

    /// <summary>Where to call (the address JulOS names itself) and the key; null when JulOS is not connected.</summary>
    public async Task<AppConnection?> GetAsync(CancellationToken ct = default) =>
        await RowAsync(ct) is { } row ? await connections.GetAsync(row.Origin, ct) : null;

    /// <summary>The apps that offer their tools (never JulOS).</summary>
    public async Task<IReadOnlyList<ConnectionRow>> AppsAsync(CancellationToken ct = default)
    {
        var rows = await RowsAsync(ct);
        return PickApps(rows, JulosOf(rows));
    }

    /// <summary>The address and key of one app, from its connection; null when the connection is gone or its key cannot be opened.</summary>
    public Task<AppConnection?> GetAsync(ConnectionRow row, CancellationToken ct = default) => connections.GetAsync(row.Origin, ct);
}
