using System.Reflection;
using Base.Service;

namespace Ai.Tests;

/// <summary>
/// The button of a critical step is its confirmation (base 2.0.1-dev.38, decision 762): a page presses it for the one call it posts. The tests run services as a page would, so they press it for the step they run.
/// Stopgap: base has no public way for an app's tests to press (<c>RequestScope.ConfirmByButton</c> is internal); asked of the base chief. Only a browser session can press, as in the app.
/// </summary>
internal static class Press
{
    private static readonly MethodInfo Confirm = typeof(RequestScope).GetMethod("ConfirmByButton", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("RequestScope.ConfirmByButton is gone: use base's own way to press in tests.");

    public static void For<TIn, TOut>(RequestScope rs, Service<TIn, TOut> service)
    {
        if (service.Info.StepUp is { } purpose) Confirm.Invoke(rs, [purpose]);
    }
}
