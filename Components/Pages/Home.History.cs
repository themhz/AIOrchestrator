namespace AIOrchestrator.Components.Pages;

// Execution History: every run is saved as a local JSON file (see ExecutionHistory.cs) and can be viewed afterwards.
public partial class Home
{
    private bool histOpen;
    private IReadOnlyList<ExecutionInfo> histList = [];
    private ExecutionRecord? histDetail;   // the execution shown in detail (null = the list)
    private string? histError;

    private void OpenHistory()
    {
        (histOpen, histDetail, formOpen, mcpOpen, wfDialog) = (true, null, false, false, WfDialog.None);
        LoadHistoryList();
    }

    private void CloseHistory() => (histOpen, histDetail, histError) = (false, null, null);

    private void LoadHistoryList()
    {
        try
        {
            (histList, histError) = (ExecutionStore.List(), null);
        }
        catch (Exception ex)
        {
            (histList, histError) = ([], ex.Message);
        }
    }

    private void ShowExecution(string id)
    {
        try
        {
            (histDetail, histError) = (ExecutionStore.Load(id), null);
        }
        catch (Exception ex)
        {
            histError = $"Could not open '{id}': {ex.Message}";
        }
    }

    // Saves the finished run. A history problem never affects the run itself: it is only reported.
    private void SaveHistory(ExecutionRecorder recorder, string? error, bool cancelled = false)
    {
        try
        {
            ExecutionStore.Save(recorder.Finish(error, cancelled));
            if (histOpen && histDetail is null) LoadHistoryList();
        }
        catch (Exception ex)
        {
            Report($"Could not save the execution history: {ex.Message}", error: true);
        }
    }

    // The time the execution was really running (a retry does not count the waiting before it).
    private static TimeSpan RecordDuration(ExecutionRecord d) => d.DurationMs is { } ms ? TimeSpan.FromMilliseconds(ms) : d.EndedAt - d.StartedAt;

    private static string FormatTime(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    // A record saved while its execution ran ("Running") whose execution is not running now: the application was stopped meanwhile.
    private string HistStatus(string id, string status) => status == "Running" && !(running && taskCtx?.Recorder.Id == id) && !IsLiveRecord(id) ? "Interrupted" : status;

    private static string Snippet(string text) => text.Length <= 80 ? text.ReplaceLineEndings(" ") : text[..80].ReplaceLineEndings(" ") + "…";

    // A task card's tooltips: its acceptance criteria and required tests, each with its ID.
    private static string CriteriaTitle(TaskItem t) => string.Join("\n", t.AcceptanceCriteria.Select((c, i) => (i < t.CriteriaIds.Count ? t.CriteriaIds[i] + ": " : "") + c));
    private static string TestsTitle(TaskItem t) => string.Join("\n", t.Tests.Select(x => x.Id + ": " + x.Text));
    // "T1 npm test — passed (observed: exit 0)", or "(reported only)": what the Reviewer reported is never shown as evidence
    // A task's references with what they name (the project memory's blueprint), and what a proposed plan leaves out.
    private string RefsText(IEnumerable<string> ids) => string.Join(", ", ids.Select(id => ProjectManager.RefLabel(id, projMemory?.Blueprint ?? [])));
    private string CoverageText(IEnumerable<TaskItem> proposed, IReadOnlyList<Deferral> deferred) =>
        string.Join(" ", ProjectManager.Coverage(proposed, deferred, projMemory?.Blueprint ?? [], requirements));
    private static string TestLine(TaskTestResult r) => $"{r.Id} {r.Text} — {r.Reported} " + (r.ObservedExit is int exit ? $"(observed: exit {exit})" : "(reported only)");
}
