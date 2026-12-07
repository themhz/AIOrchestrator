namespace AIOrchestrator.Components.Pages;

// Execution History: every run is saved as a local JSON file (see ExecutionHistory.cs) and can be viewed afterwards.
public partial class Home
{
    private bool histOpen;
    private IReadOnlyList<ExecutionInfo> histList = [];
    private ExecutionRecord? histDetail;   // the execution shown in detail (null = the list)
    private HistoryView? histView;         // the same execution as it is shown (see HistoryView.cs)
    private (string Id, string Workflow, HistoryView View)? histListFinal;   // the latest Final Review of all executions, pinned over the list
    private HistoryFilter histFilter = new();
    private bool histOldestFirst;
    private string? histError;

    private string HistSearch { get => histFilter.Search; set => histFilter = histFilter with { Search = value ?? "" }; }
    private string HistKind { get => histFilter.Kind; set => histFilter = histFilter with { Kind = value ?? "" }; }
    private string HistOutcome { get => histFilter.Outcome; set => histFilter = histFilter with { Outcome = value ?? "" }; }
    private string HistTask { get => histFilter.Task; set => histFilter = histFilter with { Task = value ?? "" }; }
    private string HistAgent { get => histFilter.Agent; set => histFilter = histFilter with { Agent = value ?? "" }; }
    private string HistIteration { get => histFilter.Iteration; set => histFilter = histFilter with { Iteration = value ?? "" }; }
    private void ClearHistFilters() => histFilter = new();

    // The execution of the project on the board: its record holds the project's Final Reviews.
    private string? ProjectExecutionId => board?.Project.ExecutionId ?? board?.ExecutionId;

    // Dashboard: straight to the latest Final Review (the history opens on the project's execution, where it is pinned at the top).
    private void ViewLatestFinalReview()
    {
        if (ProjectExecutionId is not { } id) return;
        OpenHistory();
        ShowExecution(id);
    }

    private void OpenHistory()
    {
        (histOpen, histDetail, histView, formOpen, mcpOpen, wfDialog) = (true, null, null, false, false, WfDialog.None);
        LoadHistoryList();
    }

    private void CloseHistory() => (histOpen, histDetail, histView, histError) = (false, null, null, null);

    private void BackToHistoryList()
    {
        (histDetail, histView) = (null, null);
        LoadHistoryList();
    }

    private void LoadHistoryList()
    {
        try
        {
            (histList, histError) = (ExecutionStore.List(), null);
            histListFinal = null;
            if (histList.Where(i => i.FinalReviewAt is not null).MaxBy(i => i.FinalReviewAt) is { } newest)
            {
                var view = ViewOf(ExecutionStore.Load(newest.Id));
                if (view.LatestFinalReview is not null) histListFinal = (newest.Id, newest.Workflow, view);
            }
        }
        catch (Exception ex)
        {
            (histList, histListFinal, histError) = ([], null, ex.Message);
        }
    }

    private void ShowExecution(string id)
    {
        try
        {
            var record = ExecutionStore.Load(id);
            (histDetail, histView, histError) = (record, ViewOf(record), null);
            (histFilter, histOldestFirst) = (new(), false);
        }
        catch (Exception ex)
        {
            histError = $"Could not open '{id}': {ex.Message}";
        }
    }

    // The record with its task titles and iterations (from the board that ran it, when it is still there).
    private static HistoryView ViewOf(ExecutionRecord record) => HistoryView.Build(record,
        TaskStore.FindByExecution(record.Workflow, record.Id) ?? (record.CountsFor is { } other ? TaskStore.FindByExecution(record.Workflow, other) : null));

    private static string DayLabel(DateTime day) => HistoryView.DayLabel(day, DateTime.Today);

    // an end time on the same day as the start needs no date
    private static string EndText(DateTime start, DateTime end) => start.Year >= 2000 && start.ToLocalTime().Date == end.ToLocalTime().Date ? end.ToLocalTime().ToString("HH:mm:ss") : HistoryView.Time(end);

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
