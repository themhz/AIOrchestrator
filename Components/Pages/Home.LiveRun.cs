namespace AIOrchestrator.Components.Pages;

// Executions outlive the browser. A run (a workflow Run / Retry / Continue Loop, "Generate tasks", "Run tasks", a project) is a task on the SERVER: closing,
// refreshing or losing the page (its Blazor circuit) never stops it. What the run changes and the page shows lives in a RunState object, not in the page:
//   - every page that shows the run (one or more, opened before or after it started) holds the SAME RunState, so it sees the live progress and its
//     Stop / Pause / Resume / budget act on that very execution;
//   - LiveRuns (one process-wide registry) knows every run in progress, one per workflow and Project Workspace: a page that opens - or loads that workflow,
//     or opens its board - takes the run over ("adopts" it) instead of mistaking it for one interrupted by a restart (which would offer to run it again);
//   - a second start of the same workflow is refused while it runs, so nothing runs twice;
//   - the run tells every page that shows it to render (a closed page is simply not told any more); nothing the run does depends on a page being open.
// The sign-in (LocalAccess), the budget gate, the history and every security check of the runs are unchanged: they never depended on the page.
public partial class Home : IDisposable
{
    // What a run changes and the page shows. A page creates its own; it shares the one of a run it adopts.
    private sealed class RunState
    {
        public bool Running, Stopping;
        public volatile bool AnyToolRunning, AnyAgentRunning;
        public CancellationTokenSource? RunCts;
        public PauseControl? PauseCtl;
        public PauseState PauseState;
        public string? PauseReason;
        public volatile BudgetSetting BudgetSetting = new(null);
        public Func<List<StepRecord>>? BudgetSteps;
        public ExecutionRecorder? BudgetRecorder;
        public TaskBoard? Board;
        public TaskExecution? TaskCtx;
        public string TaskPhase = "";
        public string? TaskNowAgent;
        public ActivityLog PmLive = new();
        public DateTime? PmStartedAt;
        public List<string> TaskReport = [];
        public bool TaskReportIsError;
        public string? TaskNotice, ProjNotice;
        public bool ProjNoticeIsError;
        public UsageSummary? RunUsage;
        public long? RunWallMs;
        public NodeStatus LoopStatus;
        public string LoopText = "";
        public RetryContext? RetryCtx;

        private readonly List<Home> viewers = [];
        public void Attach(Home page) { lock (viewers) if (!viewers.Contains(page)) viewers.Add(page); }
        public void Detach(Home page) { lock (viewers) viewers.Remove(page); }
        public List<Home> Viewers() { lock (viewers) return [.. viewers]; }
    }

    // One run in progress: its key (workflow + workspace), what kind of run it is, the page that started it (whose design the run works on) and its state.
    private sealed record LiveRun(string Key, string Kind, Home Owner, RunState State, DateTime StartedAt)
    {
        public string? RecorderId { get; set; }
    }

    private static readonly object liveGate = new();
    private static readonly Dictionary<string, LiveRun> liveRuns = new(StringComparer.Ordinal);

    private static LiveRun? FindLive(string key) { lock (liveGate) return liveRuns.GetValueOrDefault(key); }

    // A checkpoint restore is exclusive with every run of the same workflow and workspace: it starts only when no run is in progress (this page or another),
    // and no run starts while it works (BeginLive refuses). Returns false when a run is in progress.
    private static readonly HashSet<string> restoring = [];
    private static bool BeginRestore(string key) { lock (liveGate) return !liveRuns.ContainsKey(key) && restoring.Add(key); }
    private static void EndRestore(string key) { lock (liveGate) restoring.Remove(key); }
    private static LiveRun? LatestLive() { lock (liveGate) return liveRuns.Values.OrderByDescending(r => r.StartedAt).FirstOrDefault(); }
    private static bool IsLiveRecord(string id) { lock (liveGate) return liveRuns.Values.Any(r => r.RecorderId == id); }

    private RunState rs = new();

    // A run is identified by its workflow and Project Workspace (an unsaved workflow by its workspace only).
    private string RunKey => $"{wfName ?? "(unsaved)"}\n{(workspace is null ? "" : ProjectWorkspace.Normalize(workspace).ToLowerInvariant())}";

    // Registers the run that is about to start. Refused (and that run is shown here instead) when the same workflow and workspace already run.
    private LiveRun? BeginLive(string kind)
    {
        var key = RunKey;
        LiveRun? existing;
        lock (liveGate)
        {
            if (restoring.Contains(key)) { existing = null; wfMessage = "A checkpoint restore or a recovery is in progress: wait for it to finish, then start again."; wfMessageIsError = true; return null; }
            existing = liveRuns.GetValueOrDefault(key);
            if (existing is null)
            {
                var live = new LiveRun(key, kind, this, rs, DateTime.UtcNow);
                liveRuns[key] = live;
                return live;
            }
        }
        if (!ReferenceEquals(existing.State, rs)) Adopt(existing);
        wfMessage = "This workflow is already running (it was started in another window): that execution is shown here. It was not started again.";
        wfMessageIsError = true;
        return null;
    }

    private static void EndLive(LiveRun? live)
    {
        if (live is null) return;
        lock (liveGate) if (liveRuns.TryGetValue(live.Key, out var current) && ReferenceEquals(current, live)) liveRuns.Remove(live.Key);
    }

    // Tells every page that shows this run to render (the page that started it may be closed: then it is not among them any more).
    private Task Render()
    {
        foreach (var page in rs.Viewers()) _ = page.SafeRenderAsync();
        return Task.CompletedTask;
    }

    // Changes something the page enumerates while it renders (a list of tool calls) on the dispatcher of a page that shows it, then renders every page.
    private Task Render(Action change)
    {
        var pages = rs.Viewers();
        if (pages.Count == 0) { lock (rs) change(); return Task.CompletedTask; }
        return pages[0].InvokeSafeAsync(change).ContinueWith(_ => Render(), TaskScheduler.Default);
    }

    private async Task SafeRenderAsync()
    {
        try { await InvokeAsync(StateHasChanged); }
        catch (Exception) { /* the page is gone (its circuit was closed): the run goes on without it */ }
    }

    private async Task InvokeSafeAsync(Action change)
    {
        try { await InvokeAsync(change); }
        catch (Exception) { lock (rs) change(); }   // the page is gone: the change is made anyway
    }

    // Takes over a run in progress: this page shows the run's design (the very node objects it updates), its board, execution, live state and controls.
    private void Adopt(LiveRun live)
    {
        if (ReferenceEquals(rs, live.State)) return;
        var owner = live.Owner;
        rs.Detach(this);
        rs = live.State;
        rs.Attach(this);
        (formOpen, mcpOpen, histOpen, limOpen, wsOpen, wfDialog, selected, amConfirmClear) = (false, false, false, false, false, WfDialog.None, null, false);
        nodes.Clear(); nodes.AddRange(owner.nodes);
        ifNodes.Clear(); ifNodes.AddRange(owner.ifNodes);
        connections.Clear(); connections.AddRange(owner.connections);
        followedEdges = owner.followedEdges;
        (loopSlot, loopX, loopY, loopIterations) = (owner.loopSlot, owner.loopX, owner.loopY, owner.loopIterations);
        (requirements, workspace, workspaceError, wfName, nextId, nextIfId) = (owner.requirements, owner.workspace, owner.workspaceError, owner.wfName, owner.nextId, owner.nextIfId);
        (initialMemory, runMemory, planSource) = (owner.initialMemory, owner.runMemory, owner.planSource);
        (projGit, taskGit, taskError) = (owner.projGit, owner.taskGit, owner.taskError);
        if (board is { } b) (pjArchitect, pjReviewer, pjDevs) = (b.Project.ArchitectId ?? "", b.ReviewerAgentId ?? "", [.. b.Project.DeveloperIds]);
        // the canvas of this page: the nodes where the run's page had them
        pendingPositions = new Dictionary<string, JsPos> { [RequirementsId] = new JsPos { X = 40, Y = 100 } };
        foreach (var n in nodes) pendingPositions[n.Id] = new JsPos { X = n.X, Y = n.Y };
        foreach (var n in ifNodes) pendingPositions[n.Id] = new JsPos { X = n.X, Y = n.Y };
        if (loopSlot is not null) pendingPositions[WorkflowExecutor.LoopId] = new JsPos { X = loopX, Y = loopY };
        pendingWaypoints = [];
        baselinePending = true;
        projOpen = live.Kind == "project";
        if (projOpen) LoadProjectMemory();   // the project's memory as it is now (it then follows every save of the run)
        taskOpen = live.Kind is "tasks" or "plan";
        (wfMessage, wfMessageIsError) = (running ? "This execution kept running on the server while no page showed it: here it is again." : null, false);
    }

    // Before this page changes its design (New, Load): if it shares its run state with another open page (a run it took over and that has ended),
    // it gets a state of its own again, so that nothing it does reaches the other page.
    private void UnshareRunState()
    {
        if (running || !rs.Viewers().Any(p => !ReferenceEquals(p, this))) return;
        rs.Detach(this);
        rs = new RunState();
        rs.Attach(this);
    }

    // A page that opens (or reloads) while a run is in progress shows that run.
    private void AdoptLatestLiveRun()
    {
        if (LatestLive() is { } live && !ReferenceEquals(live.State, rs)) Adopt(live);
    }

    // A page that loads a workflow (or opens its board) that is running elsewhere shows that run instead.
    private bool AdoptIfLive()
    {
        if (FindLive(RunKey) is not { } live || ReferenceEquals(live.State, rs)) return false;
        Adopt(live);
        return true;
    }

    public void Dispose()
    {
        rs.Detach(this);   // the run goes on; it simply does not render this page any more
        self?.Dispose();
    }

    // ---- the page's run state (read by the markup, written by the runs): it is the shared RunState ----
    private bool running { get => rs.Running; set => rs.Running = value; }
    private bool stopping { get => rs.Stopping; set => rs.Stopping = value; }
    private bool anyToolRunning { get => rs.AnyToolRunning; set => rs.AnyToolRunning = value; }
    private bool anyAgentRunning { get => rs.AnyAgentRunning; set => rs.AnyAgentRunning = value; }
    private CancellationTokenSource? runCts { get => rs.RunCts; set => rs.RunCts = value; }
    private PauseControl? pauseCtl { get => rs.PauseCtl; set => rs.PauseCtl = value; }
    private PauseState pauseState { get => rs.PauseState; set => rs.PauseState = value; }
    private string? pauseReason { get => rs.PauseReason; set => rs.PauseReason = value; }
    private BudgetSetting budgetSetting { get => rs.BudgetSetting; set => rs.BudgetSetting = value; }
    private Func<List<StepRecord>>? budgetSteps { get => rs.BudgetSteps; set => rs.BudgetSteps = value; }
    private ExecutionRecorder? budgetRecorder { get => rs.BudgetRecorder; set => rs.BudgetRecorder = value; }
    private TaskBoard? board { get => rs.Board; set => rs.Board = value; }
    private TaskExecution? taskCtx { get => rs.TaskCtx; set => rs.TaskCtx = value; }
    private string taskPhase { get => rs.TaskPhase; set => rs.TaskPhase = value; }
    private string? taskNowAgent { get => rs.TaskNowAgent; set => rs.TaskNowAgent = value; }
    private ActivityLog pmLive { get => rs.PmLive; set => rs.PmLive = value; }
    private DateTime? pmStartedAt { get => rs.PmStartedAt; set => rs.PmStartedAt = value; }
    private List<string> taskReport { get => rs.TaskReport; set => rs.TaskReport = value; }
    private bool taskReportIsError { get => rs.TaskReportIsError; set => rs.TaskReportIsError = value; }
    private string? taskNotice { get => rs.TaskNotice; set => rs.TaskNotice = value; }
    private string? projNotice { get => rs.ProjNotice; set => rs.ProjNotice = value; }
    private bool projNoticeIsError { get => rs.ProjNoticeIsError; set => rs.ProjNoticeIsError = value; }
    private UsageSummary? runUsage { get => rs.RunUsage; set => rs.RunUsage = value; }
    private long? runWallMs { get => rs.RunWallMs; set => rs.RunWallMs = value; }
    private NodeStatus loopStatus { get => rs.LoopStatus; set => rs.LoopStatus = value; }
    private string loopText { get => rs.LoopText; set => rs.LoopText = value; }
    private RetryContext? retryCtx { get => rs.RetryCtx; set => rs.RetryCtx = value; }
}
