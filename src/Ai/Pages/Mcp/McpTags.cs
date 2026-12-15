using Base.Ui;

namespace Ai.Mcp;

/// <summary>The state tags of the agents pages: the words and the states of the app on the base's <see cref="StateTag"/> (KIT-05).</summary>
public static class McpTags
{
    /// <summary>
    /// What a person needs after making a key: the address of the door (this app's own address and the door's path) and a short example for Claude Code with the key in it. Shown with the key, once; the key is the person's own to copy anyway.
    /// </summary>
    public static IComponent[] HowTo(string origin, string key)
    {
        var address = origin + Ai.Gateway.McpRoutes.Path;
        return
        [
            new Muted("mcp.use_address"), new CopyText(address, "mcp.copy_address"),
            new Muted("mcp.use_example"), new CopyText($"claude mcp add --transport http ai {address} --header \"Authorization: Bearer {key}\"", "mcp.copy_example"),
        ];
    }

    private static void Show(ref Html h, string state, string? key, string? icon = null, string? text = null)
    {
        var t = new StateTag(state) { TextKey = key, Text = text, Icon = icon };
        t.Write(ref h);
    }

    /// <summary>The state of an agent: active, blocked or expired.</summary>
    public static void Client(ref Html h, bool active, bool expired)
    {
        if (!active) Show(ref h, "blocked", "mcp.state.blocked");
        else if (expired) Show(ref h, "hidden", "mcp.state.expired", Ic.Clock);
        else Show(ref h, "ok", "mcp.state.active");
    }

    /// <summary>One app of an agent's last tool list: allowed (with its tools), hidden (JulOS gives the agent no access there) or not reachable.</summary>
    public static void App(ref Html h, McpClientApp a)
    {
        var tools = a.State == McpClientAppStore.Allowed ? " " + a.Tools.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        var state = a.State switch { McpClientAppStore.Allowed => "ok", McpClientAppStore.Hidden => "hidden", _ => "warn" };
        Show(ref h, state, null, a.State == McpClientAppStore.Allowed ? Ic.Check : null, a.Name + tools);
    }

    /// <summary>The state of an app on its agent's page.</summary>
    public static void AppState(ref Html h, string state)
    {
        switch (state)
        {
            case McpClientAppStore.Allowed: Show(ref h, "ok", "mcp.app.allowed", Ic.Check); break;
            case McpClientAppStore.Hidden: Show(ref h, "hidden", "mcp.app.hidden"); break;
            default: Show(ref h, "warn", "mcp.app.unreachable"); break;
        }
    }

    /// <summary>No owner: the agent has no person behind it.</summary>
    public static void NoOwner(ref Html h) => Show(ref h, "warn", "mcp.no_owner");

    /// <summary>A waiting request: waiting, running or its agent gone.</summary>
    public static void Wait(ref Html h, string state)
    {
        switch (state)
        {
            case "gone": Show(ref h, "warn", "mcp.wait.gone"); break;
            case "taking": Show(ref h, "ok", "mcp.wait.taking", Ic.Refresh); break;
            default: Show(ref h, "waiting", "mcp.wait.waiting"); break;
        }
    }

    /// <summary>The result code of a history line: its words when the app has them, else the code itself.</summary>
    public static void Result(ref Html h, string code)
    {
        var (state, icon, known) = code switch
        {
            "ok" or "approval_done" => ("ok", Ic.Check, true),
            "approval_waiting" => ("waiting", null, true),
            "not_permitted" or "unknown_tool" => ("hidden", null, true),
            "approval_ended" or "approval_expired" => ("hidden", Ic.X, true),
            "client_blocked" or "client_expired" or "approval_denied" => ("blocked", null, true),
            "source_unavailable" or "source_error" or "is_error" or "approval_unclear" or "rate_limited" => ("warn", null, true),
            _ => ("hidden", Ic.Info, false),
        };
        Show(ref h, state, known ? "mcp.result." + code : null, icon, known ? null : code);
    }
}

/// <summary>The state tag of an agent as a component (a fact of its page).</summary>
public sealed class ClientTag(bool active, bool expired) : IComponent
{
    public void Write(ref Html h) => McpTags.Client(ref h, active, expired);
}

/// <summary>The tag "no owner" as a component.</summary>
public sealed class NoOwnerTag : IComponent
{
    public void Write(ref Html h) => McpTags.NoOwner(ref h);
}
