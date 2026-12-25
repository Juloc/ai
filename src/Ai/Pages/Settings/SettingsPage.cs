using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Pages;

namespace Ai.Settings;

/// <summary>
/// The settings of the app: only the list of the personal areas (UI-12), as a phone shows it. A wide screen never stays here (the base's SettingsLayout.js goes on to the first area), so nothing that a person has to find may stand on this
/// page: the switch of the AI, the default model and the door of the agents are an area of the administration (<see cref="AiModelsPage"/>).
/// </summary>
[Budget(Calls = 0, Trips = 2)]
[Page("/settings", Permissions.Session)]
public sealed class SettingsPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("narrow stack");
        page.Add(new SettingsAreas());
    }
}
