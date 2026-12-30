using System.Text.Json;

namespace Ai.Integrations;

/// <summary>
/// What a tool list says about one tool, as far as this app's own rules need it: <see cref="ReadOnly"/> is <c>readOnlyHint</c> (null: not said, or the list could not be read), <see cref="Destructive"/> <c>destructiveHint</c>,
/// <see cref="Outside"/> <c>_meta.outside</c> (true: the tool gives something out; false: the app says it does not; null: not said), <see cref="ForeignText"/> <c>_meta.foreignText</c> (its answer holds text of strangers). <see cref="Known"/> is false when nothing could be read.
/// </summary>
public sealed record ToolFacts(bool? ReadOnly = null, bool Destructive = false, bool? Outside = null, bool ForeignText = false, bool Known = false)
{
    public static readonly ToolFacts Unknown = new();

    /// <summary>
    /// What JulOS is told as <c>goesOut</c> for the tool <paramref name="tool"/> of the app with the prefix <paramref name="prefix"/>. A read goes out only when the app says so. Everything else (in doubt a write) goes out when the app says
    /// so, when nothing is known about it, or when the app says nothing and nobody judged it to stay inside (<see cref="InsideTools"/>). It never makes a tool dangerous (<see cref="AppSource.Danger"/>).
    /// </summary>
    public bool GoesOut(string prefix, string tool) =>
        Outside == true || !Known || ReadOnly != true && Outside is null && !InsideTools.Is(prefix, tool);

    /// <summary>The facts of one entry of a tool list. A mark that is there and is not <c>false</c> counts (in doubt the stricter reading).</summary>
    public static ToolFacts Of(JsonElement tool)
    {
        static JsonElement Object(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;
        static bool Marked(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.False;
        var hints = Object(tool, "annotations");
        var meta = Object(tool, "_meta");
        bool? readOnly = hints.ValueKind == JsonValueKind.Object && hints.TryGetProperty("readOnlyHint", out var r) && r.ValueKind is JsonValueKind.True or JsonValueKind.False ? r.GetBoolean() : null;
        var destructive = hints.ValueKind == JsonValueKind.Object && hints.TryGetProperty("destructiveHint", out var d) && d.ValueKind == JsonValueKind.True;
        bool? outside = meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("outside", out var o) ? o.ValueKind != JsonValueKind.False : null;
        return new ToolFacts(readOnly, destructive, outside, Marked(meta, "foreignText"), true);
    }
}

/// <summary>
/// Which tool answers hold text of strangers (docs/CHAT.md, "Text of strangers"). An app says it with <c>_meta.foreignText</c> in its tool list, and a true mark always counts. Without the mark the default is YES: an app or a tool nobody has
/// judged counts as text of strangers, its errors and the answers of its writes too. The ONE table below, and only it, names what is the family's OWN state. It has to: a tool list can say "text of strangers", but not "none",
/// so no app can say this about its tool itself.
/// </summary>
public static class ForeignTools
{
    /// <summary>The tools whose answers are the family's own state, one by one: a new tool of an app counts as text of others until somebody judged it.</summary>
    private static readonly Dictionary<string, string[]> Own = new()
    {
        ["caddy"] = [
            "add_allowed", "add_fixed_address", "add_trusted", "apply_dns_change", "apply_staged", "apply_staged_with_approval", "block_sign_in", "check_certificates",
            "clear_staged_dns", "count_pending", "create_block", "create_ddns_job", "create_domain", "delete_ddns_job", "delete_domain", "delete_grant", "delete_provider",
            "disable_grant", "discard_staged", "dismiss_dns_change", "lookup_country", "maintain_stats", "mark_sign_in_own", "preview_ddns_job", "preview_dns_change",
            "preview_dns_undo", "preview_staged", "read_app_list", "read_block", "read_blocks", "read_certificates", "read_ddns_job", "read_ddns_jobs", "read_dns_change",
            "read_dns_changes", "read_dns_listed", "read_dns_records", "read_dns_staged", "read_domain", "read_domain_certs", "read_domain_ddns", "read_domain_list",
            "read_domain_routes", "read_exceptions", "read_front_proxies", "read_gateways", "read_history", "read_listed_record", "read_overview", "read_person_settings",
            "read_protection_span", "read_providers", "read_proxy_status", "read_refused_by", "read_revision", "read_revisions", "read_route", "read_routes", "read_rule",
            "read_rules", "read_suggestions", "read_trusted", "recheck_proxy", "release_block", "release_blocks", "reload_limiter", "remove_allowed",
            "remove_fixed_address", "remove_trusted", "reopen_block", "restage_dns_change", "resume_ddns_job", "rollback_to_last_good",
            "rollback_to_last_good_with_approval", "save_protection_settings", "save_shield_settings", "set_domain_enabled", "stage_dns_delete", "stage_dns_record",
            "stage_route_create", "stage_route_delete", "stage_route_enabled", "stage_route_update", "test_provider", "test_provider_write", "trust_blocked_address",
            "undo_dns_change", "unstage_dns", "update_ddns_job", "update_domain", "update_provider"],
        ["docker"] = [          // those the live Docker marks itself (0.2.1-dev.66) are not repeated here
            "add_nas_backup_target", "answer_install", "check_updates", "close_terminal", "connect_app", "continue_without_backup", "copy_volume", "create_network",
            "delete_schedule", "delete_volume", "down_stack", "forget_stack", "grant_exception", "install_app", "list_schedules", "mark_event_seen", "open_terminal",
            "pause_container", "publish_catalog", "pull_image", "pull_stack", "read_link_state", "read_person_settings", "read_update_list", "read_update_status",
            "reinstall_app", "remove_app_source", "remove_container", "remove_database", "remove_exception", "remove_image", "remove_nas_backup_target", "remove_network",
            "restart_container", "restart_stack", "restore_from_backup", "restore_volume_copy", "run_backup_test", "run_cleanup", "run_machine_backup", "run_schedule",
            "save_schedule", "set_database_limit", "set_schedule_paused", "set_stack_address", "set_stack_reach", "start_container", "start_stack", "stop_container",
            "stop_stack", "take_over_stack", "terminal_send", "uninstall_app", "uninstall_app_delete_data", "unpause_container", "update_apps", "update_unproven"],
        ["nas"] = [
            "nas_check_connection", "nas_delete_rule", "nas_delete_window", "nas_end_lease", "nas_read_backup_target", "nas_read_plan", "nas_read_settings", "nas_release",
            "nas_save_care", "nas_save_place", "nas_save_rule", "nas_save_window", "nas_set_automatics", "nas_set_wol_target", "nas_skip_evening", "nas_status",
            "nas_stay_awake", "nas_wake", "read_person_settings"],
        ["pages"] = ["read_sites"],
        ["todo"] = ["list_areas"],          // the items come from linked Google lists and can hold a mail's subject or somebody else's words
    };

    /// <summary>Every tool the table names, with the app's id (the tests hold them against the real tools of the apps).</summary>
    public static IEnumerable<(string App, string Tool)> Named => Own.SelectMany(e => e.Value.Select(t => (e.Key, t)));

    /// <summary>Whether an answer of the tool <paramref name="tool"/> of the app with the prefix <paramref name="prefix"/> (<c>mail_</c>) holds text of strangers. What could not be read about a tool counts as yes.</summary>
    public static bool Is(string prefix, string tool, ToolFacts facts)
    {
        if (!facts.Known || facts.ForeignText) return true;
        return !Own.Any(o => IsApp(prefix, o.Key) && o.Value.Contains(tool));
    }

    /// <summary>The prefix of this app, and only its exact id: a longer name (<c>nasfacade</c>) or the name with the hash two apps of one name get is not this app (in doubt: text of strangers).</summary>
    internal static bool IsApp(string prefix, string app) => prefix.Length == app.Length + 1 && prefix[^1] == '_' && prefix.StartsWith(app, StringComparison.Ordinal);
}

/// <summary>
/// Which writes stay inside (docs/MCP.md, "What goes out"), for an app that says nothing about it with <c>_meta.outside</c>. An entry stands here only while the app that runs today does not say it: an app that says <c>outside</c> needs none. A write stays inside when somebody read its service and judged that it changes only the app's own data, or starts, stops
/// or pauses something that is installed here already. It does NOT when it opens or stores an address, sends, publishes, shares or gives a right to a person, makes something reachable from the internet, fetches from an address the caller names,
/// adds a source, installs, updates or publishes software, runs text as a command, writes files of a website or a stack, applies a change to the proxy, or gives the AI more to do by itself. Reading a source again that the person set up is inside. In doubt it is left out. The table names what stays inside, never "all but these": a new tool goes out
/// until somebody judged it. The app's mark wins: <c>true</c> goes out although the table names the tool.
/// </summary>
public static class InsideTools
{
    private static readonly Dictionary<string, string[]> Inside = new()
    {
        ["caddy"] = [          // live 1.0.0-dev.40 says nothing for these. the app's own records and checks, nothing is applied to the proxy or changed at the DNS provider. Never here: staging a route with a target, because Caddy tries every target at once, and changing a provider, because its address decides where the DNS changes and the key go.
            "clear_staged_dns", "delete_ddns_job", "delete_domain", "delete_provider", "discard_staged"],
        ["cook"] = [          // no version of the app says it yet.
            "add_list", "add_place", "add_to_list", "delete_list", "delete_place", "finish_run", "move_meal", "plan_meal", "put_in_stock", "remove_from_list", "rename_list", "rename_place", "set_minimum", "take_from_stock", "tick", "unplan_meal", "untick", "use_from_stock", "withdraw_source"],
        ["files"] = [          // live 0.2.0-dev.24 says nothing for these.
            "delete_forever", "restore_trash"],
        ["gehalt"] = [          // no version of the app says it yet.
            "create_item", "delete_item", "set_item_done", "undo_item_done", "update_item"],
        ["health"] = [          // live 0.1.0-dev.12 says nothing for these.
            "add_entry", "add_medication", "add_routine", "add_workout", "delete_entry", "delete_medication", "delete_routine", "delete_workout", "record_intake", "remove_goal", "remove_workout_goal", "restore_entry", "restore_medication", "restore_routine", "restore_workout", "set_goal", "set_workout_goal", "tick_routine", "untick_routine", "update_entry", "update_medication", "update_routine", "update_workout"],
        ["kata"] = [          // no version of the app says it yet.
            "check_answer", "mark_lesson_done", "rate_card", "save_learner_settings", "undo_review", "unmark_lesson"],
        ["kita"] = [          // no version of the app says it yet.
            "add_entry", "add_theme", "copy_week", "delete_forever", "delete_theme", "fill_from_template", "move_item", "move_to_bin", "plan_item", "remove_item", "restore", "save_template", "set_favourite", "set_material_ready", "set_week_theme", "undo_add_entry", "undo_set_favourite", "undo_set_material_ready", "undo_theme_change", "undo_update_entry", "undo_week_change", "update_entry", "update_theme"],
        ["nas"] = [          // live 0.2.0-dev.24 says nothing for these.
            "nas_delete_window", "nas_end_lease", "nas_release", "nas_set_automatics", "nas_skip_evening", "nas_stay_awake", "nas_wake"],
        ["notes"] = [          // live 1.0.0-dev.14 says nothing yet.
            "create_task", "delete_task", "tick_step", "tick_task", "undo_create_task", "undo_tick_step", "undo_tick_task", "undo_update_task", "update_task"],
        ["pages"] = [          // live 1.0.1-dev.14 says nothing yet.
            "create_site", "test_proxy", "unpublish_site"],
        ["pantry"] = [          // no version of the app says it yet.
            "create_item", "delete_item", "set_item_done", "undo_item_done", "update_item"],
        ["photos"] = [          // no version of the app says it yet.
            "create_album", "delete_album", "delete_forever", "move_to_bin", "remove_from_album", "rename_album", "restore_from_bin", "scan_source", "set_caption", "set_favourite", "set_tags", "undo_change"],
        ["purchases"] = [          // no version of the app says it yet.
            "create_item", "delete_item", "set_item_done", "undo_item_done", "update_item"],
        ["receipts"] = [          // no version of the app says it yet.
            "accept_difference", "change_receipt", "change_receipt_lines", "confirm_receipt", "create_receipt", "delete_receipt", "forget_learned", "reread_receipt", "restore_receipt", "undo_receipt_change"],
    };

    /// <summary>Every write the table names, with the app's id (the tests hold them against the real tools of the apps).</summary>
    public static IEnumerable<(string App, string Tool)> Named => Inside.SelectMany(e => e.Value.Select(t => (e.Key, t)));

    /// <summary>Whether the tool <paramref name="tool"/> of the app with the prefix <paramref name="prefix"/> was judged to stay inside: the exact app id only (<see cref="ForeignTools"/>).</summary>
    public static bool Is(string prefix, string tool) => Inside.Any(e => ForeignTools.IsApp(prefix, e.Key) && e.Value.Contains(tool));
}

/// <summary>
/// Updating what is installed, to a newer version from the same source. The app decides whether that stays inside (<c>_meta.outside: false</c>); until it says so it goes out like everything nobody judged. Then the built-in chat runs it without
/// a question, but an agent from outside is asked for ONCE in each of its chats: what its program read elsewhere (web pages, files) is not seen here, so its chat only looks clean.
/// </summary>
public static class UpdateTools
{
    /// <summary>Docker's tools that update: every name that begins with <c>update_</c>, so one that comes later is asked for as well.</summary>
    public static bool Is(string prefix, string tool) => ForeignTools.IsApp(prefix, "docker") && tool.StartsWith("update_", StringComparison.Ordinal);

    /// <summary>The caller picks a stored version itself (it can be an older one, or hold another image): that is no "newer version from the same source", so it goes out whatever the app says about the tool.</summary>
    public static bool PicksVersion(JsonElement arguments) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.EnumerateObject().Any(p => p.Name.Equals("version", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind != JsonValueKind.Null);
}
