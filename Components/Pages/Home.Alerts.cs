namespace AIOrchestrator.Components.Pages;

// Alerts (see Alerts.cs): a Windows notification and an optional phone notification (ntfy) when the project stops, is blocked, fails, waits for the
// person's approval or pauses itself because of the budget; and the "!" that shows the reason in the project panel and the dashboard.
public partial class Home
{
    private bool alertsOpen, alertBusy;
    private AlertSettings alertEdit = new();
    private string? alertError, alertNotice, alertLastProblem;

    // What needs the person right now, as text for the "!" (null: nothing).
    private static bool NeedsPerson(ProjectStatus s) => s is ProjectStatus.Failed or ProjectStatus.NeedsAttention or ProjectStatus.AwaitingApproval;
    private string? BudgetPauseText => running && pauseState != PauseState.Running && !string.IsNullOrWhiteSpace(pauseReason) ? pauseReason : null;

    // Called when a run ends (or pauses itself): sends the alert in the background; a sender that fails only leaves a line to read.
    private void RaiseAlert(Alert? alert)
    {
        if (alert is null) return;
        _ = Task.Run(async () =>
        {
            var problems = await AlertCenter.RaiseAsync(alert);
            alertLastProblem = problems.Count == 0 ? null : "Alert not delivered: " + string.Join("; ", problems);
            if (problems.Count > 0) _ = Render();
        });
    }

    private void RaiseProjectAlert(ProjectStatus status, string? message) => RaiseAlert(Alert.For(status, message, board?.Workflow ?? "Project"));

    private void OpenAlerts()
    {
        (limOpen, formOpen, mcpOpen, histOpen, wfDialog) = (false, false, false, false, WfDialog.None);
        (alertEdit, alertError, alertNotice, alertsOpen) = (AlertStore.Load(), null, null, true);
    }

    private void CloseAlerts() => alertsOpen = false;
    private void NewAlertTopic() => alertEdit.NtfyTopic = AlertStore.NewTopic();

    private void SaveAlerts()
    {
        (alertError, alertNotice) = (null, null);
        try { AlertStore.Save(alertEdit); alertNotice = "Saved."; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { alertError = ex.Message; }
    }

    // One test message to what is set on the form (not yet saved), so the person sees it work before relying on it.
    private async Task TestAlerts()
    {
        (alertError, alertNotice) = (null, null);
        if (AlertStore.Validate(alertEdit) is { } problem) { alertError = problem; return; }
        alertBusy = true;
        StateHasChanged();
        try
        {
            var sinks = AlertCenter.SinksFor(alertEdit);
            if (sinks.Count == 0) { alertError = "Turn on the Windows notification or enter an ntfy topic first."; return; }
            var problems = await AlertCenter.RaiseAsync(new Alert(AlertKind.NeedsAttention, "AIOrchestrator", "This is a test alert: it works."), sinks);
            if (problems.Count == 0) alertNotice = "Test sent.";
            else alertError = string.Join(" ", problems);
        }
        finally { alertBusy = false; }
    }
}
