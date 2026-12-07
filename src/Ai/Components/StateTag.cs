using Base.Ui;

namespace Ai;

/// <summary>
/// A soft tag with an icon for a state (active, blocked, an app's state, the result of a call): the base's <see cref="Badge"/> draws a dot, the redesigned agents pages draw an icon (a colour alone says too little).
/// The classes are the base's own (<c>badge</c> and its kinds); a badge with an icon in it has no dot. A number after the words (the tools of an app) is bold.
/// // stopgap: belongs in base (CODE-07)
/// </summary>
public sealed class StateTag(string kind, string icon, string? key, string? text = null, int? count = null) : IComponent
{
    public void Write(ref Html h) => Write(ref h, kind, icon, key, text, count);

    public static void Write(ref Html h, string kind, string icon, string? key, string? text = null, int? count = null)
    {
        h.Open(Tag.Span); h.Class("badge"u8); h.Class(Badge.ClassOf(kind));
        Icon.Write(ref h, icon);
        if (key is not null) h.T(key); else h.Text(text ?? "");
        if (count is { } n) { h.Text(" "); h.Open(Tag.Strong); h.Text(n.ToString(System.Globalization.CultureInfo.InvariantCulture)); h.Close(Tag.Strong); }
        h.Close(Tag.Span);
    }

    /// <summary>The state of an agent: active, blocked or expired.</summary>
    public static void Client(ref Html h, bool active, bool expired)
    {
        if (!active) Write(ref h, "danger", "lock", "mcp.state.blocked");
        else if (expired) Write(ref h, "no", "clock", "mcp.state.expired");
        else Write(ref h, "ok", Ic.CheckCircle, "mcp.state.active");
    }

    /// <summary>One app of an agent's last tool list: allowed (with its tools), hidden (JulOS gives the agent no access there) or not reachable.</summary>
    public static void App(ref Html h, McpClientApp a)
    {
        var (kind, icon) = a.State switch { McpClientAppStore.Allowed => ("ok", Ic.Check), McpClientAppStore.Hidden => ("no", "eye-off"), _ => ("gone", Ic.Alert) };
        Write(ref h, kind, icon, null, a.Name, a.State == McpClientAppStore.Allowed ? a.Tools : null);
    }

    /// <summary>The result code of a history line: its words when the app has them, else the code itself.</summary>
    public static void Result(ref Html h, string code)
    {
        var (kind, icon) = code switch
        {
            "ok" or "approval_done" => ("ok", Ic.Check),
            "approval_waiting" => ("wait", Ic.Clock),
            "not_permitted" or "unknown_tool" => ("no", "eye-off"),
            "approval_ended" => ("no", Ic.X),
            "client_blocked" or "client_expired" or "approval_denied" => ("danger", "lock"),
            "source_unavailable" or "source_error" or "is_error" or "approval_unclear" or "rate_limited" => ("gone", Ic.Alert),
            _ => ("no", Ic.Info),
        };
        h.Open(Tag.Span); h.Class("badge"u8); h.Class(Badge.ClassOf(kind));
        Icon.Write(ref h, icon);
        if (!h.TryT("mcp.result." + code)) h.Text(code);
        h.Close(Tag.Span);
    }
}

/// <summary>The state tag of an agent as a component (a fact of its page).</summary>
public sealed class ClientTag(bool active, bool expired) : IComponent
{
    public void Write(ref Html h) => StateTag.Client(ref h, active, expired);
}
