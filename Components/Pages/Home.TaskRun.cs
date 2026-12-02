using Microsoft.AspNetCore.Components;

namespace AIOrchestrator.Components.Pages;

// Project Manager and task execution on the Task Board (see ProjectManager.cs and TaskRunner.cs). Both only ever start from a click of the
// user. They use the same run state as a workflow (running, Stop, Pause), so nothing else can be edited while they work, and every agent
// run is an ordinary Agent.RunAsync with all its security checks.
public partial class Home
{
    // The execution of the tasks: one history record, the Codex sessions and the usage of the agents go on while the user runs the tasks
    // again (after a Stop, a failure or a fix). Dropped when another workflow is loaded or the requirements / workspace change.
    private sealed class TaskExecution
    {
        public required ExecutionRecorder Recorder { get; init; }
        public required AgentSessions Sessions { get; init; }
        public required string Requirements { get; init; }
        public string? WfName { get; init; }
        public string? Workspace { get; init; }
        public long WallMs { get; set; }
        public bool Fresh { get; set; } = true;       // no run of the tasks has started in it yet (the Project Manager may already have planned)
    }

    // The execution of the tasks of this workflow, workspace and requirements (a new one when any of them changed). The Project Manager's planning
    // belongs to it too: its cost counts for the same budget.
    private TaskExecution EnsureTaskCtx() =>
        taskCtx is { } c && c.Requirements == requirements && c.WfName == wfName && c.Workspace == workspace
            ? c
            : taskCtx = new TaskExecution { Recorder = new ExecutionRecorder(wfName ?? "Untitled", requirements), Sessions = new AgentSessions(), Requirements = requirements, WfName = wfName, Workspace = workspace };

    private TaskExecution? taskCtx;
    private string taskPhase = "";                     // what the Project Manager / the runner is doing now
    private string? taskNowAgent;                      // the agent that is running (its live activity is shown)
    private ActivityLog pmLive = new();                // the live activity of the Project Manager (it has no node on the canvas)
    private DateTime? pmStartedAt;
    private string? planSource;                        // the agent whose last output is the plan given to the Project Manager (null = auto, "" = none)
    private List<string> taskReport = [];              // what the last planning / run did (shown on the board)
    private bool taskReportIsError;

    private string PlanSourceId => planSource ?? DefaultPlanSource() ?? "";

    // The Architect's plan: the last output of the agent named Architect (when it has run). Nothing else is guessed.
    private string? DefaultPlanSource() =>
        nodes.FirstOrDefault(n => n.Agent.Name.Contains("architect", StringComparison.OrdinalIgnoreCase) && n.Response.Length > 0)?.Id;

    private bool PlanBlockedBy(out string reason)
    {
        reason =
            running ? "Another run is in progress."
            : board is null ? "The board is not available."
            : string.IsNullOrWhiteSpace(requirements) ? "Enter the Requirements first."
            : nodes.Count == 0 ? "The workflow has no agents to assign tasks to."
            : WorkspaceBlocker() ?? "";
        return reason.Length > 0;
    }

    private string? RunTasksBlocker()
    {
        if (running) return "Another run is in progress.";
        if (board is null) return "The board is not available.";
        if (string.IsNullOrWhiteSpace(requirements)) return "Enter the Requirements first.";
        if (WorkspaceBlocker() is { } workspaceProblem) return workspaceProblem;
        if (board.UseWorktrees && taskGit is { Problem: { } gitProblem }) return "Worktree isolation: " + gitProblem;
        return NewTaskRunner().Validate();
    }

    private TaskRunner NewTaskRunner() => new(board!, nodes.ToDictionary(n => n.Id, n => n.Agent), requirements, workspace, TaskStore.Save,
        board!.UseWorktrees && workspace is not null && wfName is not null ? new WorktreeManager(workspace, wfName) : null);

    private void SetReviewer(ChangeEventArgs e)
    {
        if (running || board is null) return;
        var id = e.Value?.ToString();
        ApplyBoardChange(() => board.SetReviewer(id, AgentIds), () => string.IsNullOrEmpty(id) ? "No reviewer." : $"{AgentName(id)} reviews every finished task.");
    }

    private void SetReviewRounds(ChangeEventArgs e)
    {
        if (running || board is null || !int.TryParse(e.Value?.ToString(), out var rounds)) return;
        ApplyBoardChange(() => board.SetMaxReviewRounds(rounds), () => $"A task can be sent back at most {rounds - 1} time(s) before it is blocked.");
    }

    private void SetPlanSource(ChangeEventArgs e) => planSource = e.Value?.ToString() ?? "";

    private void StartRunState()
    {
        running = true;
        amConfirmClear = false;
        formOpen = false;
        (mcpAdding, confirmRemove) = (false, null);
        wfDialog = WfDialog.None;
        selected = null;
        anyToolRunning = false;
        anyAgentRunning = false;
        retryCtx = null; // the nodes' outputs change: a kept Retry / Continue Loop state would no longer match
        (taskReport, taskReportIsError, taskNotice) = ([], false, null);
        stopping = false;
    }

    // ---- the Project Manager --------------------------------------------------------------------------------------------

    private async Task PlanTasksAsync()
    {
        if (PlanBlockedBy(out _)) return;
        RecheckWorkspace();
        if (WorkspaceBlocker() is not null) return;
        var execution = EnsureTaskCtx();
        UseBudget(execution.Recorder);
        if (BudgetGate() is { } budgetReason)
        {
            // the Project Manager is an agent run too: it does not start when the budget forbids anything new
            (taskReport, taskReportIsError) = ([budgetReason + " The Project Manager did not run. Raise the budget (or turn it off) first."], true);
            return;
        }
        StartRunState();
        taskPhase = "The Project Manager is planning…";
        pmLive = new ActivityLog();
        pmStartedAt = DateTime.UtcNow;
        var recorder = new ExecutionRecorder(wfName ?? "Untitled", requirements);
        recorder.NoteBudget(budgetCredits);
        var source = nodes.FirstOrDefault(n => n.Id == PlanSourceId && n.Response.Length > 0);
        var agentList = nodes.Select(n => (n.Id, n.Agent.Name, n.Agent.Instructions)).ToList();
        var prompt = ProjectManager.BuildPrompt(requirements, source?.Agent.Name, source?.Response, agentList, board!.ReviewerAgentId, board.Tasks);
        var started = DateTime.UtcNow;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var cts = runCts = new CancellationTokenSource();
        var usage = new WorkflowExecutor.UsageCollector();
        string? sessionId = null, runError = null; ModelInfo? model = null;
        var (onTool, tools) = WorkflowExecutor.CollectTools("project-manager", null);
        var (onActivity, activity) = WorkflowExecutor.CollectActivity("project-manager", (_, e) => { pmLive.Apply(e); return InvokeAsync(StateHasChanged); });
        using var tick = new System.Threading.Timer(_ => _ = InvokeAsync(StateHasChanged), null, 500, 500);
        var cancelled = false;
        string? answer = null;
        try
        {
            answer = await ProjectManager.CreateAgent().RunAsync(prompt, onTool, usage.Add, workspace, null, id => sessionId = id, m => model = m, onActivity, cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            cancelled = true;
        }
        catch (Exception ex)
        {
            runError = ex.Message;
        }

        // What the Project Manager answered is validated as a whole before anything is added to the board.
        ProjectManager.Outcome? outcome = null;
        if (answer is not null)
        {
            try
            {
                outcome = ProjectManager.Apply(board, ProjectManager.ParsePlan(answer), AgentIds);
                if (!outcome.Ok) runError = "The plan was not applied: " + string.Join(" ", outcome.Errors);
                else if (outcome.Created.Count > 0) TaskStore.Save(board);
            }
            catch (InvalidDataException ex)
            {
                runError = "The plan was not applied: " + ex.Message;
            }
            catch (Exception ex)
            {
                runError = $"The plan could not be saved: {ex.Message}";
                LoadBoard(); // what is on disk is the truth
            }
        }
        var step = WorkflowExecutor.AgentStep("project-manager", ProjectManager.Name, null, started, prompt, answer, runError, tools(), usage.Total, sessionId, false, model, cancelled, null,
            activity(cancelled ? ActivityStatus.Cancelled : ActivityStatus.Interrupted));
        (step.TaskPhase, step.Decision) = ("plan", outcome is { Ok: true } ? $"{outcome.Created.Count} task(s) created, {outcome.Skipped.Count} duplicate(s) skipped" : null);
        recorder.Add(step);
        execution.Recorder.AddBudgetOnly(step); // its cost counts for the budget of the task execution

        running = false;
        (runCts, stopping, taskPhase) = (null, false, "");
        pmLive.CloseRunning(cancelled ? ActivityStatus.Cancelled : ActivityStatus.Interrupted, DateTime.UtcNow);
        anyAgentRunning = false;
        if (cancelled) (taskReport, taskReportIsError) = (["Stopped by the user. Nothing was added."], false);
        else if (runError is not null)
        {
            taskReportIsError = true;
            taskReport = outcome is { Ok: false } ? ["The plan was not applied: nothing was added to the board.", .. outcome.Errors] : [runError];
        }
        else
        {
            taskReport = [$"The Project Manager added {outcome!.Created.Count} task(s): {string.Join(", ", outcome.Created.Select(t => t.Id))}." + (outcome.Created.Count == 0 ? " Nothing new." : "")];
            if (outcome.Skipped.Count > 0) taskReport.Add($"Skipped {outcome.Skipped.Count} duplicate(s): {string.Join("; ", outcome.Skipped)}.");
        }
        SaveHistory(recorder, runError, cancelled);
    }

    // ---- running the tasks ----------------------------------------------------------------------------------------------

    private async Task RunTasksAsync()
    {
        if (RunTasksBlocker() is not null) return;
        RecheckWorkspace();
        if (WorkspaceBlocker() is not null) return;
        var runner = NewTaskRunner();
        var ctx = EnsureTaskCtx();
        StartRunState();
        if (ctx.Fresh)
        {
            foreach (var n in nodes) { n.Activity.Clear(); n.Live.Clear(); (n.RunStartedAt, n.RunEndedAt) = (null, null); n.Status = NodeStatus.Idle; n.Response = ""; }
            StartUsage();
            ctx.Fresh = false;
        }
        else ctx.Recorder.BeginAnotherRun();
        UseBudget(ctx.Recorder); // everything the execution has used so far counts, also what an earlier run and the planning used
        var recorder = ctx.Recorder;
        taskPhase = "Running the tasks…";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        TaskRunner.Summary? summary = null;
        string? runError = null;
        using var cts = runCts = new CancellationTokenSource();
        var pause = NewPause(recorder);
        using var tick = new System.Threading.Timer(_ => { if (anyToolRunning || anyAgentRunning) _ = InvokeAsync(StateHasChanged); }, null, 500, 500);
        try
        {
            summary = await runner.RunAsync(
                async (id, status, output) =>
                {
                    if (nodes.FirstOrDefault(n => n.Id == id) is { } node)
                    {
                        node.Status = status;
                        if (status == NodeStatus.Running)
                        {
                            node.Activity.Clear();
                            node.Live.Clear();
                            (node.RunStartedAt, node.RunEndedAt) = (DateTime.UtcNow, null);
                            taskNowAgent = id;
                            taskPhase = $"{node.Agent.Name} is working…";
                        }
                        else
                        {
                            node.Live.CloseRunning(status == NodeStatus.Cancelled ? ActivityStatus.Cancelled : ActivityStatus.Interrupted, DateTime.UtcNow);
                            node.RunEndedAt ??= DateTime.UtcNow;
                        }
                        anyAgentRunning = nodes.Any(n => n.Status == NodeStatus.Running);
                        if (output is not null) node.Response = output;
                        if (status != NodeStatus.Running) RefreshUsage(recorder);
                    }
                    await InvokeAsync(StateHasChanged);
                },
                () => InvokeAsync(StateHasChanged),
                recorder, ctx.Sessions, pause,
                (id, call) => InvokeAsync(() =>
                {
                    if (nodes.FirstOrDefault(n => n.Id == id) is not { } node) return;
                    var i = node.Activity.FindIndex(a => a.Id == call.Id);
                    if (i >= 0) node.Activity[i] = call; else node.Activity.Add(call);
                    anyToolRunning = nodes.Any(n => n.Activity.Any(a => a.Status == ToolStatus.Running));
                    StateHasChanged();
                }),
                (id, liveEvent) =>
                {
                    if (nodes.FirstOrDefault(n => n.Id == id) is { } liveNode) liveNode.Live.Apply(liveEvent);
                    return InvokeAsync(StateHasChanged);
                },
                cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            runError = ex.Message;
        }
        finally
        {
            var cancelled = cts.IsCancellationRequested;
            running = false;
            (runCts, stopping, taskPhase, taskNowAgent) = (null, false, "", null);
            (pauseCtl, pauseState, pauseReason) = (null, PauseState.Running, null);
            if (cancelled)
            {
                foreach (var n in nodes) { n.Live.CloseRunning(ActivityStatus.Cancelled, DateTime.UtcNow); if (n.RunStartedAt is not null) n.RunEndedAt ??= DateTime.UtcNow; }
                anyToolRunning = false;
            }
            anyAgentRunning = false;
            ctx.WallMs += clock.ElapsedMilliseconds;
            runWallMs = ctx.WallMs;
            RefreshUsage(recorder);
            LoadBoardIfFailed(runError);
            // What the user is told, and what the history says: the execution is Failed when an agent failed or a task ended up Blocked.
            var blocked = board?.Tasks.Count(t => t.State == TaskState.Blocked) ?? 0;
            var failure = runError ?? summary?.Error ?? (blocked > 0 && summary?.Stopped is null ? $"{blocked} task(s) are Blocked." : null);
            taskReportIsError = failure is not null;
            taskReport = [];
            if (summary is not null)
            {
                taskReport.Add($"{summary.Completed} task(s) completed in {summary.AgentRuns} agent run(s)." + (summary.Stopped is not null ? " " + summary.Stopped : ""));
                if (summary.Error is not null) taskReport.Add(summary.Error);
                if (summary.Blocked > 0) taskReport.Add($"{summary.Blocked} task(s) are Blocked (see their notes).");
                if (summary.Waiting > 0) taskReport.Add($"{summary.Waiting} task(s) not finished: {string.Join("; ", summary.Waits)}.");
            }
            if (runError is not null) taskReport.Add(runError);
            SaveHistory(recorder, failure, cancelled);
        }
    }

    private void LoadBoardIfFailed(string? runError)
    {
        if (runError is not null) LoadBoard(); // an exception (for example a failed save): what is on disk is the truth
    }
}
