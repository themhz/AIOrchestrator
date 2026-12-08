namespace AIOrchestrator.Components.Pages;

// Going where a warning, an error or a question points (Navigation.cs): the panel opens, the section unfolds, the field is scrolled to and marked.
// Only what is shown changes. No setting is saved, nothing is authorized, nothing is started: that stays the person's own click.
public partial class Home
{
    private NavTarget? navPending;      // shown after the render that opens its panel

    private async Task GoTo(NavTarget go)
    {
        var onDashboard = go.Place == NavPlace.Continue && dashOpen;
        if (!onDashboard)
            switch (go.Panel)
            {
                case NavPanel.Dashboard:
                    (taskOpen, histOpen) = (false, false);
                    if (!projOpen) OpenProject();
                    if (!dashOpen) OpenDashboard();
                    if (go.Place == NavPlace.BrowserResult) dashTab = "browser";
                    break;
                case NavPanel.Project:
                    (dashOpen, histOpen, taskOpen) = (false, false, false);
                    if (!projOpen) OpenProject();
                    break;
                case NavPanel.Tasks:
                    (dashOpen, histOpen, projOpen) = (false, false, false);
                    OpenTasks();
                    if (go.Id is { } id && board?.Get(id) is { } task) EditTask(task);
                    break;
                case NavPanel.Workspace: CloseOverlays(); OpenWorkspace(); break;
                case NavPanel.Alerts: CloseOverlays(); OpenAlerts(); break;
                case NavPanel.Agent:
                    if (nodes.FirstOrDefault(n => n.Id == go.Id) is not { } node) return;
                    CloseOverlays();
                    await OpenSettings(node);
                    break;
                case NavPanel.SaveDialog: CloseOverlays(); OpenSaveAs(); break;
                case NavPanel.History: ViewLatestFinalReview(); break;
                case NavPanel.Main: CloseOverlays(); break;
            }
        navPending = go;
    }

    private void CloseOverlays() => (dashOpen, projOpen, taskOpen, histOpen) = (false, false, false, false);
}
