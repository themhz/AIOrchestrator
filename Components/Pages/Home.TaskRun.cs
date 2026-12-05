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
    private TaskExecution EnsureTaskCtx()
    {
        if (taskCtx is { } c && c.Requirements == requirements && c.WfName == wfName && c.Workspace == workspace) return c;
        if (TryRestoreExecution() is { } restored) return restored;   // after a restart: the project's execution goes on
        // the execution is saved while it runs (AutoSave): a restart of the application finds its steps, usage, budget and interrupted runs
        var recorder = new ExecutionRecorder(wfName ?? "Untitled", requirements) { AutoSave = ExecutionStore.Save };
        return taskCtx = new TaskExecution { Recorder = recorder, Sessions = new AgentSessions(), Requirements = requirements, WfName = wfName, Workspace = workspace };
    }

    // The execution of an interrupted project, from its history record (the application was restarted): the SAME record goes on, with its steps, tokens, costs,
    // budget limit and running time. The runs that were in progress when the application stopped are recorded as Interrupted with UNKNOWN usage (never as zero),
    // and accounted for exactly once: they are saved as ordinary steps before the board is updated, so a second restart does not count them again.
    // Codex sessions are not restored (the next runs start new ones).
    // The same for the board's manual execution (Run tasks, Generate tasks): the cost of the manual planning, which has history records of its own, is found
    // again through their CountsFor link - also when the tasks have not run yet - and counts for the budget again, exactly once.
    private TaskExecution? TryRestoreExecution()
    {
        if (board is null || wfName is null || FindLive(RunKey) is not null) return null;   // running right now (maybe shown on another page): nothing to restore
        var project = board.Project is { Status: not ProjectStatus.Idle, ExecutionId: not null };
        var id = project ? board.Project.ExecutionId! : board.ExecutionId;
        if (id is null) return null;
        var cleanRequirements = ExecutionStore.Clean(requirements) ?? "";
        var planningRecords = ExecutionRecorder.CountingFor(id).Where(r => r.Workflow == wfName && r.Requirements == cleanRequirements).ToList();
        var planning = planningRecords.SelectMany(r => r.Steps.Where(s => s.Type == "agent")).ToList();
        ExecutionRecord? record = null;
        try { record = ExecutionStore.Load(id); }
        catch (Exception) { /* no record (only the planning ran) or a damaged one */ }
        ExecutionRecorder recorder;
        IReadOnlyList<StepRecord> interrupted = [];
        if (record is not null)
        {
            if (record.Workflow != wfName || record.Requirements != cleanRequirements) return null;   // another execution: a new one starts
            (recorder, interrupted) = ExecutionRecorder.Restore(record);
        }
        else if (planning.Count > 0)
        {
            recorder = ExecutionRecorder.Planned(wfName, requirements, id);
            if (planningRecords.OrderByDescending(r => r.StartedAt).FirstOrDefault()?.Budget?.Credits is { } planned) recorder.NoteBudget(planned); // the limit in force when it planned
        }
        else return null;
        foreach (var step in planning) recorder.AddBudgetOnly(step);
        recorder.AutoSave = ExecutionStore.Save;
        if (interrupted.Count > 0) recorder.Checkpoint(force: true);   // the interrupted runs are now ordinary (Interrupted) steps on disk
        foreach (var step in interrupted) board.AddStepUsage(step, anyStatus: true);
        if (interrupted.Count > 0) { try { TaskStore.Save(board); } catch (Exception) { } }
        if (recorder.BudgetCredits is { } credits && credits != budgetCredits) budgetSetting = new BudgetSetting(credits); // the limit of the execution still applies
        var restored = $"The execution was restored after a restart of the application (history record {id})" +
            (interrupted.Count > 0 ? $": {interrupted.Count} agent run(s) were interrupted and their usage is unknown." : ".") +
            (planning.Count > 0 ? $" The Project Manager's planning ({planning.Count} run(s)) counts for its budget again." : "");
        if (project) (projNotice, projNoticeIsError) = (restored, false); else taskNotice = restored;
        return taskCtx = new TaskExecution { Recorder = recorder, Sessions = new AgentSessions(), Requirements = requirements, WfName = wfName, Workspace = workspace, WallMs = record?.DurationMs ?? 0, Fresh = record is null };
    }

    // taskCtx, taskPhase, taskNowAgent, pmLive (the Project Manager's live activity), pmStartedAt, taskReport, taskReportIsError: shared with every page that
    // shows the run (see Home.LiveRun.cs)
    private string? planSource;                        // the agent whose last output is the plan given to the Project Manager (null = auto, "" = none)

    private string PlanSourceId => planSource ?? DefaultPlanSource() ?? "";

    // The Architect's plan: the last output of the agent named Architect (when it has run). Nothing else is guessed.
    private string? DefaultPlanSource() =>
        nodes.FirstOrDefault(n => n.Agent.Name.Contains("architect", StringComparison.OrdinalIgnoreCase) && n.Response.Length > 0)?.Id;

    private bool PlanBlockedBy(out string reason)
    {
        reason =
            running ? "Another run is in progress."
            : board is null ? "The board is not available."
            : board.ApprovalBlocker is { } waiting ? waiting
            : string.IsNullOrWhiteSpace(requirements) ? "Enter the Requirements first."
            : nodes.Count == 0 ? "The workflow has no agents to assign tasks to."
            : WorkspaceBlocker() ?? "";
        return reason.Length > 0;
    }

    private string? RunTasksBlocker()
    {
        if (running) return "Another run is in progress.";
        if (board is null) return "The board is not available.";
        if (board.ApprovalBlocker is { } waiting) return waiting;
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
        if (BeginLive("plan") is not { } live) return;
        StartRunState();
        taskPhase = "The Project Manager is planning…";
        pmLive = new ActivityLog();
        pmStartedAt = DateTime.UtcNow;
        var recorder = new ExecutionRecorder(wfName ?? "Untitled", requirements) { CountsFor = execution.Recorder.Id };   // its runs count for the board's execution, also after a restart
        recorder.NoteBudget(budgetCredits);
        if (board!.ExecutionId != execution.Recorder.Id) { board.ExecutionId = execution.Recorder.Id; try { TaskStore.Save(board); } catch (Exception) { } }
        var source = nodes.FirstOrDefault(n => n.Id == PlanSourceId && n.Response.Length > 0);
        var agentList = nodes.Select(n => (n.Id, n.Agent.Name, n.Agent.Instructions)).ToList();
        using var cts = runCts = new CancellationTokenSource();
        using var tick = new System.Threading.Timer(_ => _ = Render(), null, 500, 500);
        // The planning is its own history record, and its cost counts for the budget of the task execution.
        var steps = new AgentStepRunner(MakeCallbacks(null), step => { recorder.Add(step); execution.Recorder.AddBudgetOnly(step); }, null, null);
        ProjectManager.PlanRun run;
        live.RecorderId = recorder.Id;
        try { run = await ProjectManager.RunPlanAsync(steps, board!, requirements, source?.Agent.Name, source?.Response, agentList, AgentIds, null, workspace, cts.Token, TaskStore.Save); }
        catch (Exception ex) { run = new ProjectManager.PlanRun(null, ex.Message, false, null); }
        finally { EndLive(live); }
        if (run.Outcome is { Ok: true } && run.Error is not null) LoadBoard(); // the plan was applied but could not be saved: what is on disk is the truth
        var (cancelled, runError, outcome) = (run.Cancelled, run.Error, run.Outcome);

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
        await Render();
    }

    // What the agents' runs report while they work (node status, live activity, tool calls) and the board changing: the same for the tasks, the Project Manager
    // and every phase of a project. <usageSource> (null: none) is the execution whose usage is shown after every finished run.
    private StepCallbacks MakeCallbacks(ExecutionRecorder? usageSource) => new(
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
                if (status != NodeStatus.Running && usageSource is not null) RefreshUsage(usageSource);
            }
            else if (status == NodeStatus.Running)
            {
                taskNowAgent = null; // the Project Manager: it has no node, its live activity is shown from pmLive
                pmLive = new ActivityLog();
            }
            await Render();
        },
        Render,
        (id, call) => Render(() =>
        {
            if (nodes.FirstOrDefault(n => n.Id == id) is not { } node) return;
            var i = node.Activity.FindIndex(a => a.Id == call.Id);
            if (i >= 0) node.Activity[i] = call; else node.Activity.Add(call);
            anyToolRunning = nodes.Any(n => n.Activity.Any(a => a.Status == ToolStatus.Running));
        }),
        (id, liveEvent) =>
        {
            // every event Codex reports while an agent runs, in the order it arrives; nothing is added or guessed
            if (nodes.FirstOrDefault(n => n.Id == id) is { } liveNode) liveNode.Live.Apply(liveEvent);
            else if (id == "project-manager") pmLive.Apply(liveEvent);
            return Render();
        });

    // ---- running the tasks ----------------------------------------------------------------------------------------------

    // What a run of the tasks (or of a whole project) tells the user afterwards, and whether the history record is Failed.
    private sealed record ExecutionOutcome(List<string> Report, string? Failure);

    // The ONE place that sets up and tears down a run on the Task Board's execution: the shared execution (one history record, sessions, usage), the budget, the
    // pause / stop controls, the live display and the history. <body> does the work with the callbacks and the pause control it is given: running the tasks, or
    // every phase of an autonomous project.
    private async Task RunExecutionAsync(string phaseText, Func<TaskExecution, StepCallbacks, PauseControl, CancellationToken, Task<ExecutionOutcome>> body)
    {
        RecheckWorkspace();
        if (WorkspaceBlocker() is not null) return;
        if (BeginLive(phaseText == "Project…" ? "project" : "tasks") is not { } live) return;
        var ctx = EnsureTaskCtx();
        live.RecorderId = ctx.Recorder.Id;
        StartRunState();
        if (ctx.Fresh)
        {
            foreach (var n in nodes) { n.Activity.Clear(); n.Live.Clear(); (n.RunStartedAt, n.RunEndedAt) = (null, null); n.Status = NodeStatus.Idle; n.Response = ""; }
            StartUsage();
            ctx.Fresh = false;
        }
        ctx.Recorder.BeginAnotherRun();
        if (board is not null && board.ExecutionId != ctx.Recorder.Id) { board.ExecutionId = ctx.Recorder.Id; try { TaskStore.Save(board); } catch (Exception) { } }
        UseBudget(ctx.Recorder); // everything the execution has used so far counts, also what an earlier run and the planning used
        var recorder = ctx.Recorder;
        taskPhase = phaseText;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        ExecutionOutcome? outcome = null;
        string? runError = null;
        using var cts = runCts = new CancellationTokenSource();
        var pause = NewPause(recorder);
        using var tick = new System.Threading.Timer(_ => { if (anyToolRunning || anyAgentRunning) _ = Render(); }, null, 500, 500);
        try
        {
            outcome = await body(ctx, MakeCallbacks(recorder), pause, cts.Token);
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
            var failure = runError ?? outcome?.Failure;
            taskReportIsError = failure is not null;
            taskReport = outcome?.Report ?? [];
            if (runError is not null) taskReport.Add(runError);
            SaveHistory(recorder, failure, cancelled);
            EndLive(live);
            _ = Render();
        }
    }

    private Task RunTasksAsync()
    {
        if (RunTasksBlocker() is not null) return Task.CompletedTask;
        var runner = NewTaskRunner();
        return RunExecutionAsync("Running the tasks…", async (ctx, cb, pause, ct) =>
        {
            var summary = await runner.RunAsync(cb.Report!, cb.Changed!, ctx.Recorder, ctx.Sessions, pause, cb.ToolActivity, cb.AgentActivity, ct);
            // What the user is told, and what the history says: the execution is Failed when an agent failed or a task ended up Blocked.
            var blocked = board?.Tasks.Count(t => t.State == TaskState.Blocked) ?? 0;
            var report = new List<string> { $"{summary.Completed} task(s) completed in {summary.AgentRuns} agent run(s)." + (summary.Stopped is not null ? " " + summary.Stopped : "") };
            if (summary.Error is not null) report.Add(summary.Error);
            if (summary.Blocked > 0) report.Add($"{summary.Blocked} task(s) are Blocked (see their notes).");
            if (summary.Waiting > 0) report.Add($"{summary.Waiting} task(s) not finished: {string.Join("; ", summary.Waits)}.");
            return new ExecutionOutcome(report, summary.Error ?? (blocked > 0 && summary.Stopped is null ? $"{blocked} task(s) are Blocked." : null));
        });
    }

    private void LoadBoardIfFailed(string? runError)
    {
        if (runError is not null) LoadBoard(); // an exception (for example a failed save): what is on disk is the truth
    }
}
