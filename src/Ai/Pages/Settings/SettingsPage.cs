using Base.Service;
using Base.Ui;
using Base.Web.Pages;

namespace Ai.Settings;

/// <summary>The settings of the app: the base's appearance card (light or dark, colour, language). The account, the people, the installation and the central sign-in are pages of the base. Any signed-in person may change their own settings.</summary>
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage : Page
{
    private Caller _caller = null!;

    public override ValueTask Load(PageContext c)
    {
        _caller = c.Caller!;
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("columns");
        page.Add(new SettingsAreas());          // a phone has no side menu: the list of areas (providers, people, account, ...)
        page.Add(AppearanceCard.For(_caller, Form, "/settings"));
    }
}
