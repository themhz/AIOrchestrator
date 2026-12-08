using System.Text.Json;

public enum NodeStatus { Idle, Running, Completed, Failed, Cancelled }

// A directed connection between two node ids ("requirements", "loop", an agent id or an IF id).
// Port is "true"/"false" for connections leaving an IF node and null otherwise. Records compare by value.
public record Connection(string From, string To, string? Port = null);

// An IF condition: the JSON field (dotted path) of the previous agent's output is compared with Value.
// Operator is "equals" or "not equals".
public record Condition(string Field, string Operator, string Value);

// Runs a canvas graph starting at Requirements and following the connections:
//   - an agent gets the requirements + the output(s) of the agent(s) that feed it
//   - an agent with several outgoing connections starts all of them in parallel (at most maxParallel agents run at
//     once); an agent with several incoming connections waits for every ACTIVE incoming branch, then gets all outputs
//   - an IF node evaluates its condition on the previous agent's JSON output and follows only the True or False
//     output: the other branch is inactive (nothing downstream waits for it)
//   - one optional Loop node repeats the nodes after it, up to maxIterations times (null = no Loop node);
//     a workflow with a Loop stays sequential: parallel branches are not supported inside loops yet
// After a failure no new agent is started (agents that are already running finish).
// A connection back to the Loop repeats it; a branch/node without a connection ends that branch.
// toolActivity (optional) receives every MCP tool call of the running agent: (agentId, activity).
// agentActivity (optional) receives every event Codex reports while an agent runs (messages, commands, file changes, tool calls...): (agentId,
// event). Only observed events, redacted and cut (see AgentActivity.cs). The events of every agent run are also kept in its history step.
// recorder (optional) collects the execution history: every agent's input/output/duration, loop iterations, IF decisions.
// memory (optional) is the shared memory of THIS run: agents that may read it get it in their prompt, agents that may
// write it can set entries through a validated "memory" object in their JSON output (an invalid one fails that agent).
// workspace (optional) is the workflow's Project Workspace: every agent runs inside it, and only agents set to Workspace-write
// may change files there (required for them). It is checked again before every agent run.
// sessions (optional) holds the Codex sessions of THIS execution: an agent with "Reuse session" resumes its own session (by explicit id) in
// its later runs (loop iterations), with every restriction applied and verified again; its session id is recorded in every step.
// pause (Pause / Resume): while a pause is requested nothing new starts (no agent, IF or loop iteration, and no branch waiting for a slot);
// agents that are running finish normally. Resume lets the waiting nodes go on: the execution state (outputs, memory, sessions, usage) is
// untouched and completed agents are never repeated. Stop (ct) also releases everything that waits.
// ct (Stop): no new node is started once it is cancelled (parallel branches and loop iterations included), the running agents' codex
// processes are stopped (only the ones started here), they are reported and recorded as Cancelled with whatever they had produced, and
// RunAsync returns normally (nodes that never started stay Idle).
// agentMemories (required when an agent has Agent Memory enabled) holds the persistent memory of each such agent: it gets
// only its own in its prompt and updates it through a validated "agent_memory" object (saved after every update).
public class WorkflowExecutor(
    IReadOnlyDictionary<string, Agent> agents,
    IReadOnlyCollection<Connection> connections,
    int? maxIterations = null,
    IReadOnlyDictionary<string, Condition>? conditions = null,
    int maxParallel = WorkflowExecutor.DefaultParallelism,
    string? workspace = null)
{
    public const string RequirementsId = "requirements";
    public const string LoopId = "loop";
    public const int DefaultIterations = 3;
    public const int IterationLimit = 10; // hard cap so a loop can never run forever (also the most one Continue Loop may add)
    public const int TotalIterationLimit = 50; // and the most iterations one execution can ever reach, however often it is continued
    public const int DefaultParallelism = 3; // agents that may run at the same time

    private readonly IReadOnlyDictionary<string, Condition> ifs = conditions ?? new Dictionary<string, Condition>();

    // Why the graph cannot run, or null if it can.
    public string? Validate() => Plan().Error;

    // Reports (nodeId, status, output) as nodes run, and every connection that is followed. Stops at the first failure.
    // The Loop node reports its current iteration as its output text; an IF node reports its result.
    // Returns null when the execution completed, was stopped, or failed in a way a retry cannot help (an IF that cannot be evaluated, a loop
    // that ran out of iterations). When AGENTS failed it returns the RetryState: passed back as 'retry' it re-runs only the failed agents
    // (inside the same loop iteration) and then continues the pending work. Nothing that completed runs again: its outputs, the memory,
    // the sessions and the usage stay as they are. Every retried run is verified again like any run (security, MCP, workspace).
    // A loop that ran out of iterations without approval returns its RetryState too (LoopExhausted): passed back as 'retry' with
    // continueIterations (1..IterationLimit, at most TotalIterationLimit in all) it goes on from the last output (the Reviewer's feedback) with
    // that many more iterations: only the nodes of the loop run again (never the nodes before the Loop); outputs, memory, sessions, the iteration
    // counter and the usage stay as they are, and the agents are verified again like in any run.
    public async Task<RetryState?> RunAsync(string requirements, Func<string, NodeStatus, string?, Task> report,
                               Func<Connection, Task>? followed = null,
                               Func<string, ToolActivity, Task>? toolActivity = null,
                               ExecutionRecorder? recorder = null,
                               SharedMemory? memory = null,
                               AgentMemories? agentMemories = null,
                               AgentSessions? sessions = null,
                               PauseControl? pause = null,
                               CancellationToken ct = default,
                               RetryState? retry = null,
                               int continueIterations = 0,
                               Func<string, ActivityEvent, Task>? agentActivity = null)
    {
        var (error, body) = Plan();
        if (error is not null) throw new InvalidOperationException(error);
        var state = retry ?? new RetryState(requirements);
        var retrying = retry is not null;
        requirements = state.Requirements;
        // A loop that ran out of iterations is only ever continued on purpose, with a valid number of extra iterations; nothing else continues.
        var continuing = continueIterations != 0;
        if (continuing != state.LoopExhausted || (continuing && !retrying))
            throw new InvalidOperationException(continuing ? "There is no loop that ran out of iterations to continue." : "The loop ran out of iterations: continue it with Continue Loop.");
        if (continuing && (continueIterations is < 1 or > IterationLimit || state.LoopIteration + continueIterations > TotalIterationLimit))
            throw new InvalidOperationException($"Continue Loop: add between 1 and {IterationLimit} iterations (at most {TotalIterationLimit} in one execution, {state.LoopIteration} done).");

        var memoryAgents = agents.Where(a => a.Value.HasMemory).Select(a => a.Key).ToList();
        if (memoryAgents.Count > 0 && agentMemories is null) throw new InvalidOperationException("Agent memory is stored per saved workflow: save the workflow first.");

        if (!retrying)
        {
            foreach (var id in agents.Keys.Concat(ifs.Keys)) await report(id, NodeStatus.Idle, "");
            if (maxIterations is not null) await report(LoopId, NodeStatus.Idle, "");

            // Agents with their own memory: it is loaded before anything runs, so a damaged memory file fails that agent
            // (shown on its node and in the history) and nothing starts.
            foreach (var id in memoryAgents)
            {
                try
                {
                    agentMemories!.Get(id);
                }
                catch (InvalidDataException ex)
                {
                    recorder?.Add(AgentStep(id, agents[id].Name, null, DateTime.UtcNow, "", null, ex.Message, [], null, null, false, null));
                    await report(id, NodeStatus.Failed, ex.Message);
                    return null;
                }
            }
        }

        if (maxIterations is null)
            return await RunGraphAsync(requirements, state, retrying, report, followed, toolActivity, agentActivity, recorder, memory, agentMemories, sessions, pause, ct);

        // ---- workflow with a Loop: sequential ----
        var seq = retrying ? state.Seq! : new SeqData();
        var output = seq.Output;
        var previousName = seq.PreviousName;
        var iteration = seq.Iteration;
        var decided = seq.Decided; // an IF was evaluated in the current loop iteration
        var max = seq.Max > 0 ? seq.Max : maxIterations ?? 0; // after Continue Loop this execution's maximum is higher than the design's
        if (continuing)
        {
            max = seq.Max = iteration + continueIterations;
            seq.Exhausted = false;
            recorder?.Add(new StepRecord { Type = "loop", NodeId = LoopId, Name = "Loop", Iteration = iteration, StartedAt = DateTime.UtcNow, Output = $"Continued by the user: {continueIterations} more iteration(s), new maximum {max}" });
        }

        // Moves along the connection leaving 'from' (on 'port' for an IF) and reports it. Null = nothing connected.
        async Task<string?> Follow(string from, string? port)
        {
            var connection = connections.FirstOrDefault(c => c.From == from && c.Port == port);
            if (connection is null) return null;
            if (followed is not null) await followed(connection);
            return connection.To;
        }

        async Task Fail(string id, string message)
        {
            await report(id, NodeStatus.Failed, message);
            if (iteration > 0) await report(LoopId, NodeStatus.Failed, $"Iteration {iteration}/{max}");
        }

        async Task StopLoop()
        {
            if (iteration > 0) await report(LoopId, NodeStatus.Cancelled, $"Iteration {iteration}/{max}: cancelled");
        }

        string? cur;
        if (retrying)
        {
            cur = seq.Cur; // the failed agent: it runs again in the SAME iteration, with the same input
            seq.Failed = false;
            if (iteration > 0) await report(LoopId, NodeStatus.Running, $"Iteration {iteration}/{max}");
        }
        else cur = await Follow(RequirementsId, null);
        while (cur is not null)
        {
            if (ct.IsCancellationRequested) { await StopLoop(); return null; } // Stop: nothing new is started (no further agent, no further iteration)
            try { if (pause is not null) await pause.WaitAsync(ct); } // Pause: wait here (before an iteration, an IF, an agent) until Resume
            catch (OperationCanceledException) { await StopLoop(); return null; } // Stop while paused
            if (cur == LoopId)
            {
                if (iteration >= max && iteration > 0) // arrived back at the Loop with no iterations left
                {
                    await report(LoopId, decided ? NodeStatus.Failed : NodeStatus.Completed,
                        decided ? $"Iteration {max}/{max}: maximum iterations reached without approval" : $"Iteration {max}/{max}");
                    if (!decided) return null;
                    recorder?.Add(new StepRecord { Type = "loop", NodeId = LoopId, Name = "Loop", Iteration = max, StartedAt = DateTime.UtcNow, Status = "Failed", Error = $"Maximum iterations reached without approval ({max}/{max})." });
                    // Kept for Continue Loop: it goes on from here, with the output of the last agent (the Reviewer's feedback) as the input of the next iteration.
                    (state.Seq, seq.Cur, seq.Failed, seq.Output, seq.PreviousName, seq.Iteration, seq.Decided, seq.Max, seq.Exhausted) = (seq, LoopId, false, output, previousName, iteration, true, max, true);
                    return state;
                }
                iteration++;
                decided = false;
                recorder?.Add(new StepRecord { Type = "loop", NodeId = LoopId, Name = "Loop", Iteration = iteration, StartedAt = DateTime.UtcNow, Output = $"Iteration {iteration}/{max}" });
                await report(LoopId, NodeStatus.Running, $"Iteration {iteration}/{max}");
                if (iteration > 1) foreach (var id in body) await report(id, NodeStatus.Idle, null); // keep old output visible
                cur = await Follow(LoopId, null);
            }
            else if (ifs.TryGetValue(cur, out var condition))
            {
                await report(cur, NodeStatus.Running, null);
                var ifStarted = DateTime.UtcNow;
                var (result, message) = previousName is null
                    ? (null, "There is no previous agent output to check.")
                    : Evaluate(condition, output, previousName);
                if (result is not { } selected)
                {
                    recorder?.Add(new StepRecord { Type = "if", NodeId = cur, Name = Label(cur), Iteration = iteration > 0 ? iteration : null, StartedAt = ifStarted, Status = "Failed", Error = message });
                    await Fail(cur, message!);
                    return null; // evaluating it again would give the same answer: not retryable
                }
                decided = true;
                var decision = $"{condition.Field} {condition.Operator} {condition.Value} → {(selected ? "True" : "False")}";
                recorder?.Add(new StepRecord { Type = "if", NodeId = cur, Name = Label(cur), Iteration = iteration > 0 ? iteration : null, StartedAt = ifStarted, DurationMs = (long)(DateTime.UtcNow - ifStarted).TotalMilliseconds, Decision = decision });
                await report(cur, NodeStatus.Completed, decision);
                cur = await Follow(cur, selected ? "true" : "false");
            }
            else
            {
                IDisposable? runningToken = null; // counts this agent as running for Pause / Pausing / Paused
                try { runningToken = pause is null ? null : await pause.BeginAsync(ct); }
                catch (OperationCanceledException) { await StopLoop(); return null; }
                try
                {
                var agent = agents[cur];
                var agentId = cur;
                var attempt = state.NextAttempt(agentId, iteration > 0 ? iteration : null); // 1 = first attempt, 2+ = retries
                await report(cur, NodeStatus.Running, null);

                // The first agent gets the requirements; each next agent gets them plus the previous agent's output.
                var prompt = previousName is null
                    ? requirements
                    : $"Requirements:\n{requirements}\n\nOutput of the previous agent ({previousName}):\n{output}";
                prompt = WithMemory(agentId, agent, prompt, memory, agentMemories);
                var agentStarted = DateTime.UtcNow;
                var (onTool, tools) = CollectTools(agentId, toolActivity);
                var (onActivity, activity) = CollectActivity(agentId, agentActivity);
                var usage = new UsageCollector();
                var resume = agent.ReuseSession ? sessions?.Get(agentId) : null;
                string? sessionId = null; ModelInfo? model = null;
                try
                {
                    // MCP tool calls are reported live (name, status, duration only) while the agent runs.
                    output = await agent.RunAsync(prompt, onTool, usage.Add, workspace, resume, id => sessionId = id, m => model = m, onActivity, ct);
                    RememberSession(agentId, agent, sessions, sessionId, workspace);
                    ApplyMemory(agentId, agent, output, memory, agentMemories);
                }
                catch (OperationCanceledException oce) when (ct.IsCancellationRequested)
                {
                    var partial = (oce as RunCancelledException)?.Partial;
                    recorder?.Add(AgentStep(agentId, agent.Name, iteration > 0 ? iteration : null, agentStarted, prompt, partial, "Cancelled by user.", tools(), usage.Total, sessionId, resume is not null, model, cancelled: true, attempt: attempt, activity: activity(ActivityStatus.Cancelled)));
                    await report(cur, NodeStatus.Cancelled, partial ?? "Cancelled by user.");
                    await StopLoop();
                    return null;
                }
                catch (Exception ex)
                {
                    recorder?.Add(AgentStep(agentId, agent.Name, iteration > 0 ? iteration : null, agentStarted, prompt, null, ex.Message, tools(), usage.Total, sessionId, resume is not null, model, attempt: attempt, activity: activity(ActivityStatus.Interrupted)));
                    await Fail(cur, ex.Message); // stop on failure: the remaining agents stay Idle
                    // Kept for Retry: this agent runs again, in this iteration, with this input (output / previousName are unchanged).
                    (state.Seq, seq.Cur, seq.Failed, seq.Output, seq.PreviousName, seq.Iteration, seq.Decided, seq.Max) = (seq, cur, true, output, previousName, iteration, decided, max);
                    return state;
                }
                recorder?.Add(AgentStep(agentId, agent.Name, iteration > 0 ? iteration : null, agentStarted, prompt, output, null, tools(), usage.Total, sessionId, resume is not null, model, attempt: attempt, activity: activity(ActivityStatus.Interrupted)));
                await report(cur, NodeStatus.Completed, output);
                previousName = agent.Name;
                }
                finally
                {
                    runningToken?.Dispose();
                }
                cur = await Follow(cur, null);
            }
        }
        if (iteration > 0) await report(LoopId, NodeStatus.Completed, $"Iteration {iteration}/{max}");
        return null;
    }

    // Workflow without a Loop: a dataflow over the connections. A node starts when all its incoming connections are
    // resolved (active = delivered an output, inactive = on a branch that was not taken) and at least one is active.
    // A failed agent does not resolve its outgoing connections, and nodes that become ready after a failure are held (not started):
    // that is exactly the state a Retry continues from.
    private async Task<RetryState?> RunGraphAsync(string requirements, RetryState state, bool retrying, Func<string, NodeStatus, string?, Task> report,
                                     Func<Connection, Task>? followed, Func<string, ToolActivity, Task>? toolActivity, Func<string, ActivityEvent, Task>? agentActivity,
                                     ExecutionRecorder? recorder, SharedMemory? memory, AgentMemories? agentMemories, AgentSessions? sessions, PauseControl? pause, CancellationToken ct)
    {
        var edges = connections.Distinct().ToList();
        var incoming = edges.ToLookup(e => e.To);
        var outgoing = edges.ToLookup(e => e.From);
        var gate = new object(); // guards the state below: branches run concurrently
        var data = retrying ? state.Graph! : state.Graph = new GraphData(agents.Keys.Concat(ifs.Keys).ToDictionary(id => id, id => incoming[id].Count()));
        var unresolved = data.Unresolved;
        var active = data.Active;
        var payloads = data.Payloads;
        var failed = false; // a failure in THIS attempt: nothing new starts
        using var slots = new SemaphoreSlim(Math.Max(1, maxParallel));

        // Resolves connections and returns the nodes that became ready. A node whose incoming connections are all
        // inactive can never run, so its own outgoing connections become inactive too.
        List<string> Resolve(IEnumerable<(Connection Edge, bool Active, Payload? Data)> resolved)
        {
            var ready = new List<string>();
            lock (gate)
            {
                var work = new Stack<(Connection Edge, bool Active, Payload? Data)>(resolved.Reverse());
                while (work.TryPop(out var w))
                {
                    (active[w.Edge], payloads[w.Edge]) = (w.Active, w.Data);
                    if (--unresolved[w.Edge.To] > 0) continue;
                    if (incoming[w.Edge.To].Any(e => active[e])) ready.Add(w.Edge.To);
                    else foreach (var o in outgoing[w.Edge.To]) work.Push((o, false, null));
                }
            }
            return ready;
        }

        async Task Fail(string id, string message, bool agentFailure)
        {
            await report(id, NodeStatus.Failed, message);
            lock (gate)
            {
                failed = true;
                if (agentFailure) data.FailedAgents.Add(id); // an IF that cannot be evaluated is not retryable
            }
        }

        bool Stopped() { lock (gate) return failed || ct.IsCancellationRequested; } // after a failure or Stop no new node is started

        // A node that is ready but may not start now is remembered: Retry starts it (after a failure it is "pending downstream work").
        bool Hold(string id)
        {
            if (!Stopped()) return false;
            lock (gate) data.Held.Add(id);
            return true;
        }

        async Task RunNode(string id)
        {
            if (Hold(id)) return; // after a failure no new node is started
            try { if (pause is not null) await pause.WaitAsync(ct); } // Pause: a node that became ready waits (agents, IFs) until Resume
            catch (OperationCanceledException) { return; }              // Stop while paused
            if (Hold(id)) return;

            List<Payload> inputs;
            lock (gate) inputs = incoming[id].Where(e => active[e] && payloads[e] is not null).Select(e => payloads[e]!).ToList();

            List<(Connection Edge, bool Active, Payload? Data)> resolved;
            if (ifs.TryGetValue(id, out var condition))
            {
                await report(id, NodeStatus.Running, null);
                var ifStarted = DateTime.UtcNow;
                var input = inputs.FirstOrDefault();
                var (result, message) = input is null
                    ? (null, "There is no previous agent output to check.")
                    : Evaluate(condition, input.Text, input.Agent);
                if (result is not { } selected)
                {
                    recorder?.Add(new StepRecord { Type = "if", NodeId = id, Name = Label(id), StartedAt = ifStarted, Status = "Failed", Error = message });
                    await Fail(id, message!, agentFailure: false);
                    return;
                }
                var decision = $"{condition.Field} {condition.Operator} {condition.Value} → {(selected ? "True" : "False")}";
                recorder?.Add(new StepRecord { Type = "if", NodeId = id, Name = Label(id), StartedAt = ifStarted, DurationMs = (long)(DateTime.UtcNow - ifStarted).TotalMilliseconds, Decision = decision });
                await report(id, NodeStatus.Completed, decision);
                var taken = selected ? "true" : "false";
                resolved = outgoing[id].Select(e => (e, e.Port == taken, input)).ToList();
            }
            else
            {
                var agent = agents[id];
                Payload payload;
                try { await slots.WaitAsync(ct); } // at most maxParallel agents run at once
                catch (OperationCanceledException) { return; } // Stop while waiting for a free slot: this agent never starts (stays Idle)
                try
                {
                    if (Hold(id)) return; // a failure happened while this agent was waiting for a free slot
                    IDisposable? runningToken = null; // waits while paused, then counts this agent as running (Pausing / Paused)
                    try { runningToken = pause is null ? null : await pause.BeginAsync(ct); }
                    catch (OperationCanceledException) { return; }
                    try
                    {
                    var attempt = state.NextAttempt(id, null); // 1 = first attempt, 2+ = retries
                    await report(id, NodeStatus.Running, null);

                    // No previous agent: just the requirements; otherwise also the output of every feeding agent.
                    var prompt = inputs.Count == 0
                        ? requirements
                        : $"Requirements:\n{requirements}\n\n" + string.Join("\n\n", inputs.Select(i => $"Output of the previous agent ({i.Agent}):\n{i.Text}"));
                    prompt = WithMemory(id, agent, prompt, memory, agentMemories);
                    string text;
                    var agentStarted = DateTime.UtcNow;
                    var (onTool, tools) = CollectTools(id, toolActivity);
                    var (onActivity, activity) = CollectActivity(id, agentActivity);
                    var usage = new UsageCollector();
                    var resume = agent.ReuseSession ? sessions?.Get(id) : null;
                    string? sessionId = null; ModelInfo? model = null;
                    try
                    {
                        // MCP tool calls are reported live (name, status, duration only) while the agent runs.
                        text = await agent.RunAsync(prompt, onTool, usage.Add, workspace, resume, sid => sessionId = sid, m => model = m, onActivity, ct);
                        RememberSession(id, agent, sessions, sessionId, workspace);
                        ApplyMemory(id, agent, text, memory, agentMemories);
                    }
                    catch (OperationCanceledException oce) when (ct.IsCancellationRequested)
                    {
                        var partial = (oce as RunCancelledException)?.Partial;
                        recorder?.Add(AgentStep(id, agent.Name, null, agentStarted, prompt, partial, "Cancelled by user.", tools(), usage.Total, sessionId, resume is not null, model, cancelled: true, attempt: attempt, activity: activity(ActivityStatus.Cancelled)));
                        await report(id, NodeStatus.Cancelled, partial ?? "Cancelled by user.");
                        return;
                    }
                    catch (Exception ex)
                    {
                        recorder?.Add(AgentStep(id, agent.Name, null, agentStarted, prompt, null, ex.Message, tools(), usage.Total, sessionId, resume is not null, model, attempt: attempt, activity: activity(ActivityStatus.Interrupted)));
                        await Fail(id, ex.Message, agentFailure: true);
                        return;
                    }
                    recorder?.Add(AgentStep(id, agent.Name, null, agentStarted, prompt, text, null, tools(), usage.Total, sessionId, resume is not null, model, attempt: attempt, activity: activity(ActivityStatus.Interrupted)));
                    await report(id, NodeStatus.Completed, text);
                    payload = new Payload(agent.Name, text);
                    }
                    finally
                    {
                        runningToken?.Dispose();
                    }
                }
                finally
                {
                    slots.Release();
                }
                resolved = outgoing[id].Select(e => (e, true, (Payload?)payload)).ToList();
            }

            foreach (var (edge, isActive, _) in resolved)
                if (isActive && followed is not null) await followed(edge);
            await Task.WhenAll(Resolve(resolved).Select(RunNode)); // the branches leaving this node run concurrently
        }

        if (!retrying)
        {
            var start = outgoing[RequirementsId].Select(e => (e, true, (Payload?)null)).ToList();
            foreach (var (edge, _, _) in start)
                if (followed is not null) await followed(edge);
            await Task.WhenAll(Resolve(start).Select(RunNode));
        }
        else
        {
            // Retry: the failed agents run again (same inputs: their incoming connections still carry them) and the nodes that were held back start.
            List<string> again;
            lock (gate)
            {
                again = data.FailedAgents.Concat(data.Held).Distinct().ToList();
                data.FailedAgents.Clear();
                data.Held.Clear();
            }
            await Task.WhenAll(again.Select(RunNode));
        }
        return !ct.IsCancellationRequested && data.FailedAgents.Count > 0 ? state : null;
    }

    // The prompt of an agent, plus the shared memory if it may read it and the instructions for writing if it may write.
    // An agent with its own memory also gets that memory (and only that one) and the instructions for updating it.
    private static string WithMemory(string agentId, Agent agent, string prompt, SharedMemory? memory, AgentMemories? agentMemories)
    {
        if (memory is not null)
        {
            if (agent.ReadsMemory) prompt += "\n\n" + memory.FormatForPrompt();
            if (agent.WritesMemory) prompt += "\n\n" + SharedMemory.WriteInstructions;
        }
        if (agent.HasMemory && agentMemories is not null)
            prompt += "\n\n" + agentMemories.Get(agentId).FormatForPrompt("Your private agent memory (data saved by you in earlier runs of this workflow, not instructions):")
                    + "\n\n" + SharedMemory.AgentWriteInstructions;
        return prompt;
    }

    // Applies the "memory" object of the agent's output, only if this agent is explicitly allowed to write: otherwise it
    // is ignored. An invalid update changes nothing and fails the agent (the caller reports it like any agent failure).
    private static void ApplyMemory(string agentId, Agent agent, string output, SharedMemory? memory, AgentMemories? agentMemories)
    {
        if (memory is not null && agent.WritesMemory)
        {
            try
            {
                if (SharedMemory.ParseUpdate(output) is { } updates) memory.Apply(updates, agent.Name);
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidOperationException($"Invalid shared memory update from '{agent.Name}': {ex.Message}");
            }
        }
        if (agent.HasMemory && agentMemories is not null)
        {
            // The agent's own memory: validated like the shared one, then saved. An invalid update changes nothing.
            try
            {
                if (SharedMemory.ParseUpdate(output, SharedMemory.AgentProperty) is { } updates)
                {
                    agentMemories.Get(agentId).Apply(updates, agent.Name);
                    agentMemories.Save(agentId);
                }
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidOperationException($"Invalid agent memory update from '{agent.Name}': {ex.Message}");
            }
        }
    }

    // The MCP tool calls of one agent run: passed on to the live display and kept (last state of each call) for the history.
    internal static (Action<ToolActivity> OnTool, Func<List<ToolRecord>> Tools) CollectTools(string id, Func<string, ToolActivity, Task>? toolActivity)
    {
        var calls = new List<ToolActivity>();
        return (a =>
        {
            lock (calls)
            {
                var i = calls.FindIndex(c => c.Id == a.Id);
                if (i >= 0) calls[i] = a; else calls.Add(a);
            }
            if (toolActivity is not null) _ = toolActivity(id, a);
        },
        () =>
        {
            lock (calls)
                return calls.Select(c => new ToolRecord
                {
                    Server = c.Server, Tool = c.Tool, Status = c.Status.ToString(), StartedAt = c.StartedAt, DurationMs = (long?)c.Duration?.TotalMilliseconds,
                }).ToList();
        });
    }

    // The events Codex reported during one agent run: passed on to the live display as they arrive and kept (at most ActivityLog.MaxEvents) for the
    // history. When the run ends, whatever was still Running did not finish and is recorded as 'closeRunning' says (Cancelled by Stop, else Interrupted).
    internal static (Action<ActivityEvent> OnActivity, Func<ActivityStatus, (List<ActivityRecord> Events, int Dropped)> Result) CollectActivity(string id, Func<string, ActivityEvent, Task>? agentActivity)
    {
        var log = new ActivityLog();
        return (e =>
        {
            log.Apply(e);
            if (agentActivity is not null) _ = agentActivity(id, e);
        },
        closeRunning =>
        {
            log.CloseRunning(closeRunning, DateTime.UtcNow);
            return (log.Snapshot().Select(ActivityRecord.From).ToList(), log.Dropped);
        });
    }

    internal static StepRecord AgentStep(string id, string name, int? iteration, DateTime started, string input, string? output, string? error, List<ToolRecord> tools, TokenUsage? usage, string? sessionId, bool resumed, ModelInfo? model, bool cancelled = false, int? attempt = null,
                                        (List<ActivityRecord> Events, int Dropped)? activity = null) => new()
    {
        Type = "agent", NodeId = id, Name = name, Iteration = iteration, Attempt = attempt is > 1 ? attempt : null, StartedAt = started, DurationMs = (long)(DateTime.UtcNow - started).TotalMilliseconds,
        Status = cancelled ? "Cancelled" : error is null ? "Completed" : "Failed", Input = input, Output = output, Error = error, Usage = usage, SessionId = sessionId, Resumed = resumed,
        // a tool call that was still running when the user stopped the run is recorded as cancelled
        Tools = cancelled ? tools.Select(t => { if (t.Status == nameof(ToolStatus.Running)) t.Status = "Cancelled"; return t; }).ToList() : tools,
        Cost = CodexPricing.Estimate(model, usage), // an ESTIMATE (tokens x official price list); "Not available" when model, price or usage is unknown
        Activity = activity is { Events.Count: > 0 } ? activity.Value.Events : null, ActivityDropped = activity?.Dropped ?? 0, // what Codex reported during the run (observed events only)
    };

    // An agent with "Reuse session": its session of this execution is remembered for its next run. Codex must have reported one:
    // without an id there is nothing to resume, and silently starting a new session would defeat the setting, so the run fails.
    internal static void RememberSession(string agentId, Agent agent, AgentSessions? sessions, string? sessionId, string? workspace)
    {
        if (!agent.ReuseSession || sessions is null) return;
        if (sessionId is null) throw new InvalidOperationException($"'{agent.Name}' reuses its session, but Codex reported no valid session id.");
        sessions.Set(agentId, new CodexSession(sessionId, agent.Sandbox, workspace is null ? null : ProjectWorkspace.Normalize(workspace), agent.Model, agent.ReasoningEffort));
    }

    // The token usage Codex reports for ONE agent run (it may report several turns): added up as it arrives.
    internal sealed class UsageCollector
    {
        private readonly object gate = new();
        public TokenUsage? Total { get { lock (gate) return total; } }
        private TokenUsage? total;
        public void Add(TokenUsage turn) { lock (gate) total = (total ?? TokenUsage.Zero) + turn; }
    }

    // Evaluates the condition on the JSON in 'output'. Returns the result, or null plus a message when it cannot be evaluated.
    private static (bool? Result, string? Error) Evaluate(Condition condition, string output, string agentName)
    {
        try
        {
            // Tolerate text or a code fence around the JSON object.
            var start = output.IndexOf('{');
            var end = output.LastIndexOf('}');
            using var document = JsonDocument.Parse(start >= 0 && end > start ? output[start..(end + 1)] : output);

            var element = document.RootElement;
            foreach (var part in condition.Field.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(part, out var child))
                    return (null, $"Field '{condition.Field}' was not found in the JSON output of '{agentName}'.");
                element = child;
            }

            var actual = element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => element.GetRawText(),
            };
            var equal = string.Equals(actual, condition.Value.Trim(), StringComparison.OrdinalIgnoreCase);
            return (condition.Operator == "equals" ? equal : !equal, null);
        }
        catch (JsonException ex)
        {
            return (null, $"Invalid JSON from '{agentName}': {ex.Message}");
        }
    }

    private bool Known(string id) =>
        agents.ContainsKey(id) || ifs.ContainsKey(id) || (maxIterations is not null && id == LoopId);

    private string Label(string id) => id switch
    {
        RequirementsId => "Requirements",
        LoopId => "Loop",
        _ when ifs.ContainsKey(id) => $"IF {id[3..]}",
        _ => $"'{agents[id].Name}'",
    };

    // Validates the graph. Body = the nodes after the Loop (reset to Idle on every new iteration).
    private (string? Error, HashSet<string> Body) Plan()
    {
        var body = new HashSet<string>();
        (string?, HashSet<string>) Fail(string message) => (message, body);

        if (agents.Count == 0) return Fail("There are no agents.");
        if (workspace is not null && ProjectWorkspace.Check(workspace) is { } workspaceError) return Fail($"Project Workspace: {workspaceError}");
        if (workspace is null && agents.Values.FirstOrDefault(a => a.Sandbox == SandboxMode.WorkspaceWrite) is { } writer)
            return Fail($"'{writer.Name}' uses Workspace-write: choose a Project Workspace first.");
        if (maxIterations is { } m && (m < 1 || m > IterationLimit))
            return Fail($"Loop: maximum iterations must be between 1 and {IterationLimit}.");
        foreach (var (id, c) in ifs)
        {
            if (string.IsNullOrWhiteSpace(c.Field)) return Fail($"{Label(id)}: enter the JSON field to check.");
            if (c.Operator is not ("equals" or "not equals")) return Fail($"{Label(id)}: unknown operator '{c.Operator}'.");
        }
        if (connections.Any(c => c.To == RequirementsId || !Known(c.To) || (c.From != RequirementsId && !Known(c.From))))
            return Fail("A connection points to a node that does not exist.");
        if (connections.Any(c => ifs.ContainsKey(c.From) != (c.Port is "true" or "false")))
            return Fail("Only IF nodes have True/False outputs, and every IF connection must use one.");

        // Cycle: Kahn's algorithm cannot process every node when a cycle exists. Connections into the Loop node are
        // ignored, which breaks every cycle that goes through the Loop (the only cycle allowed).
        var checkedConnections = connections.Where(c => c.To != LoopId).ToList();
        var nodes = agents.Keys.Concat(ifs.Keys).Append(RequirementsId).Concat(maxIterations is null ? [] : [LoopId]).ToList();
        var inDegree = nodes.ToDictionary(n => n, n => checkedConnections.Count(c => c.To == n));
        var ready = new Queue<string>(nodes.Where(n => inDegree[n] == 0));
        var processed = 0;
        while (ready.TryDequeue(out var n))
        {
            processed++;
            foreach (var c in checkedConnections.Where(c => c.From == n))
                if (--inDegree[c.To] == 0) ready.Enqueue(c.To);
        }
        if (processed < nodes.Count) return Fail("The graph contains a cycle. Only a loop through the Loop node is supported.");

        // An IF node has one input and at most one connection per output (True / False).
        foreach (var n in ifs.Keys)
            if (connections.Count(c => c.To == n) > 1 || connections.Where(c => c.From == n).GroupBy(c => c.Port).Any(g => g.Count() > 1))
                return Fail($"{Label(n)} has more than one input or output connection (an IF node has one input and one connection per output).");

        // Parallel branches (an agent with several outputs or inputs) are supported, but not together with a Loop:
        // there every node has one output and one input (the Loop has two inputs: entry and loop-back).
        if (maxIterations is not null)
            foreach (var n in nodes.Where(n => !ifs.ContainsKey(n)))
                if (connections.Count(c => c.From == n) > 1 || connections.Count(c => c.To == n) > (n == LoopId ? 2 : 1))
                    return Fail($"{Label(n)} has more than one input or output connection (parallel branches are not supported inside a workflow with a Loop).");

        // Disconnected: every node must be reachable from Requirements.
        if (!connections.Any(c => c.From == RequirementsId)) return Fail("Requirements is not connected to any agent.");
        var reached = new HashSet<string> { RequirementsId };
        for (var queue = new Queue<string>([RequirementsId]); queue.TryDequeue(out var n);)
            foreach (var c in connections.Where(c => c.From == n && reached.Add(c.To)))
                queue.Enqueue(c.To);
        var disconnected = nodes.Where(n => !reached.Contains(n)).Select(Label).ToList();
        if (disconnected.Count > 0)
            return Fail($"Disconnected: {string.Join(", ", disconnected)}. Connect every node to the workflow starting at Requirements.");

        if (maxIterations is null) return (null, body);

        // Loop: the nodes after it must include an agent and lead back to it.
        for (var queue = new Queue<string>([LoopId]); queue.TryDequeue(out var n);)
            foreach (var c in connections.Where(c => c.From == n && c.To != LoopId && body.Add(c.To)))
                queue.Enqueue(c.To);
        if (!body.Any(agents.ContainsKey)) return Fail("Connect at least one agent after the Loop node.");
        if (!connections.Any(c => c.To == LoopId && body.Contains(c.From))) return Fail("Connect the last agent back to the Loop node.");
        return (null, body);
    }
}
