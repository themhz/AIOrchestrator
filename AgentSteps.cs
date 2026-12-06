// One agent run inside a larger execution (the tasks of a Task Board, the Project Manager's planning, the Architect and the final review of a
// project): it is waited for at the pause / budget gate, reported to the agent's node, recorded as a history step (usage, session, live activity,
// the task and role it belongs to) and returned as (output, error, cancelled). The run itself is the ordinary Agent.RunAsync, with all its
// security checks. TaskRunner and ProjectDirector share this, so there is one implementation of "run an agent as a step".

public sealed record StepCallbacks(Func<string, NodeStatus, string?, Task>? Report = null, Func<Task>? Changed = null,
                                   Func<string, ToolActivity, Task>? ToolActivity = null, Func<string, ActivityEvent, Task>? AgentActivity = null);

// What a step is for. Evaluate (optional) looks at the output before the step is recorded: it returns what the history shows as the result
// (Decision) and, when the output is not acceptable, an error (the step is then recorded as Failed and returned as an error).
// Watch (optional) sees every activity event of the run as it is observed (the agent contracts keep the commands and their exit codes as evidence).
public sealed record StepInfo(string? TaskId, string Phase, int? Round = null, Func<string, (string? Decision, string? Error)>? Evaluate = null, Action<ActivityEvent>? Watch = null);

// markRunning (optional): told when a run STARTS (a provisional step); it returns what to call when the run ends, right before the step is recorded. The
// history uses it to keep the runs that are in progress on disk, so that a restart of the application knows which runs were interrupted.
public sealed class AgentStepRunner(StepCallbacks callbacks, Action<StepRecord>? record, AgentSessions? sessions, PauseControl? pause, Func<StepRecord, Action>? markRunning = null)
{
    // nodeId: the agent's node on the canvas, or a pseudo id such as "project-manager" (reported like any node: unknown ids are ignored by the UI).
    // where: the folder the agent runs in. sessionKey: a session is only resumed in the folder it was started in (default: the node id).
    public async Task<(string? Output, string? Error, bool Cancelled)> RunAsync(string nodeId, Agent agent, string prompt, StepInfo info, string? where, string? sessionKey, CancellationToken ct)
    {
        sessionKey ??= nodeId;
        IDisposable? token = null;
        try { token = pause is null ? null : await pause.BeginAsync(ct); }   // waits while paused or while the budget forbids anything new
        catch (OperationCanceledException) { return (null, null, true); }
        try
        {
            var started = DateTime.UtcNow;
            if (callbacks.Report is not null) await callbacks.Report(nodeId, NodeStatus.Running, null);
            var (onTool, tools) = WorkflowExecutor.CollectTools(nodeId, callbacks.ToolActivity);
            var (collect, activity) = WorkflowExecutor.CollectActivity(nodeId, callbacks.AgentActivity);
            var onActivity = info.Watch is not { } watch ? collect : e => { collect(e); watch(e); };
            var usage = new WorkflowExecutor.UsageCollector();
            var resume = agent.ReuseSession ? sessions?.Get(sessionKey) : null;
            // a session is only resumed with the model and effort it was started with: when a profile gives a correction more reasoning, a new session starts
            if (resume is not null && (resume.Model != agent.Model || resume.Effort != agent.ReasoningEffort)) resume = null;
            string? sessionId = null; ModelInfo? model = null;
            var ended = markRunning?.Invoke(new StepRecord { Type = "agent", NodeId = nodeId, Name = agent.Name, StartedAt = started, Input = prompt, TaskId = info.TaskId, TaskPhase = info.Phase, TaskRound = info.Round });
            void Record(StepRecord step) { ended?.Invoke(); ended = null; record?.Invoke(step); }
            StepRecord Step(string? output, string? err, bool cancelled, ActivityStatus closeAs, string? decision = null)
            {
                var step = WorkflowExecutor.AgentStep(nodeId, agent.Name, null, started, prompt, output, err, tools(), usage.Total, sessionId, resume is not null, model, cancelled, null, activity(closeAs));
                (step.TaskId, step.TaskPhase, step.TaskRound, step.Decision) = (info.TaskId, info.Phase, info.Round, decision);
                return step;
            }
            try
            {
                var output = await agent.RunAsync(prompt, onTool, usage.Add, where, resume, id => sessionId = id, m => model = m, onActivity, ct);
                WorkflowExecutor.RememberSession(sessionKey, agent, sessions, sessionId, where);
                (string? Decision, string? Error) evaluated = (null, null);
                if (info.Evaluate is not null)
                {
                    try { evaluated = info.Evaluate(output); }
                    catch (Exception ex) { evaluated = (null, ex.Message); }
                }
                Record(Step(output, evaluated.Error, false, ActivityStatus.Interrupted, evaluated.Decision));
                if (callbacks.Report is not null) await callbacks.Report(nodeId, evaluated.Error is null ? NodeStatus.Completed : NodeStatus.Failed, evaluated.Error ?? output);
                return (output, evaluated.Error, false);
            }
            catch (OperationCanceledException oce) when (ct.IsCancellationRequested)
            {
                var partial = (oce as RunCancelledException)?.Partial;
                Record(Step(partial, "Cancelled by user.", true, ActivityStatus.Cancelled));
                if (callbacks.Report is not null) await callbacks.Report(nodeId, NodeStatus.Cancelled, partial ?? "Cancelled by user.");
                return (null, null, true);
            }
            catch (Exception ex)
            {
                Record(Step(null, ex.Message, false, ActivityStatus.Interrupted));
                if (callbacks.Report is not null) await callbacks.Report(nodeId, NodeStatus.Failed, ex.Message);
                return (null, ex.Message, false);
            }
        }
        finally
        {
            token?.Dispose();
        }
    }
}
