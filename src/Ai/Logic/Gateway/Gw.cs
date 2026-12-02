using Base.Core;

namespace Ai;

/// <summary>
/// Refusals of the gateway as an <see cref="Error"/> (what a service returns) and back as an <see cref="AiFail"/> (what the contract writes). The status is the kind (400 to 504: the base's kinds stop at 503, 504 is cast),
/// the scope and the time to try again travel in the fields, Retry-After in <c>RetryAfter</c>.
/// </summary>
public static class Gw
{
    public static Error Fail(AiFail f)
    {
        Dictionary<string, string>? fields = null;
        if (f.Scope is not null || f.ResetsAt is not null)
        {
            fields = [];
            if (f.Scope is not null) fields["scope"] = f.Scope;
            if (f.ResetsAt is not null) fields["resetsAt"] = f.ResetsAt.Value.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        }
        return new Error((ErrorKind)f.Status, f.Code, f.Message, fields, f.RetryAfter ?? 0);
    }

    public static AiFail Back(Error e) => new(e.Status, e.Code, e.Message, e.Fields?.GetValueOrDefault("scope"),
        e.Fields is not null && e.Fields.TryGetValue("resetsAt", out var at) && DateTimeOffset.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var when) ? when : null,
        e.RetryAfter > 0 ? e.RetryAfter : null);
}
