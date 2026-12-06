// Tests of Usage Budget Control: the arithmetic (UsageBudget), the self-pausing gate (PauseControl), the executor in every shape (chain, parallel
// branches, loop, Retry, Continue Loop), the Project Manager's planning and the task runner, and what the history and the workflow file keep.
// Fake agents only (each run reports 20 credits of usage on gpt-6.2-sol): no Codex, no network, no files. Run: dotnet run --project tests/unit/UsageBudget.Tests
using System.Text.Json;

// the history goes to a throw-away folder (set before anything touches ExecutionStore)
var historyDir = Path.Combine(Path.GetTempPath(), "aio-budget-history-" + Guid.NewGuid().ToString("N")[..8]);
Environment.SetEnvironmentVariable("AIORCHESTRATOR_HISTORY", historyDir);

Environment.SetEnvironmentVariable("AIORCHESTRATOR_TASKS", Path.Combine(Path.GetTempPath(), "aio-usagebudget-" + Guid.NewGuid().ToString("N")[..8], "tasks"));   // the app's data (the contracts' schema files) goes to a temp folder: a test never touches the real one
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
const double PerRun = 20;   // 400,000 input tokens on gpt-6.2-sol (50 credits per 1M) = 20 credits = $0.80

StepRecord Step(double? credits, string status = "Completed", bool usage = true, string type = "agent") => new()
{
    Type = type, Status = status, Usage = usage ? new TokenUsage(1, 0, 1) : null,
    Cost = credits is null ? new RunCost(null, null, null, null, null, "the model is not known") : new RunCost("gpt-6.2-sol", "high", null, credits, credits / 25, null),
};
async Task<bool> Until(Func<bool> cond, int ms = 15000) { for (var i = 0; i < ms / 20 && !cond(); i++) await Task.Delay(20); return cond(); }
async Task Quiet(int ms = 400) => await Task.Delay(ms);

Console.WriteLine("1. the arithmetic");
{
    var off = UsageBudget.Compute(null, [Step(20)]);
    Check(off.State == BudgetState.Off && off.Consumed == 20 && off.Usd == 0.8 && off.Remaining is null && off.Reason is null, "no budget: Off, but the consumption is still known");
    var within = UsageBudget.Compute(100, [Step(20), Step(15.5), Step(10, type: "if")]);
    Check(within.State == BudgetState.Within && within.Consumed == 35.5 && within.Remaining == 64.5 && within.Over is null && within.Reason is null, "within: consumed 35.5 of 100, remaining 64.5 (only agent steps count)");
    Check(Math.Abs(within.Usd - 1.42) < 1e-9 && Math.Abs(within.Percent - 35.5) < 1e-9 && within.BarPercent == within.Percent && Math.Abs(within.BudgetUsd!.Value - 4) < 1e-9, "USD-equivalent at 25 credits per dollar, percent, budget in USD");
    var exact = UsageBudget.Compute(40, [Step(20), Step(20)]);
    Check(exact.State == BudgetState.Reached && exact.Remaining == 0 && exact.Over is null && exact.Reason!.Contains("Budget reached"), "reached exactly: nothing new may start");
    var over = UsageBudget.Compute(30, [Step(20), Step(20)]);
    Check(over.State == BudgetState.Reached && over.Over == 10 && over.Remaining == 0 && over.Percent > 100 && over.BarPercent == 100, "over the budget (an agent that was already running): the overrun is shown, the bar is full");
    Check(UsageBudget.Compute(100, [Step(20), Step(null)]).State == BudgetState.Unknown, "a finished run whose cost is not known: Unknown");
    Check(UsageBudget.Compute(100, [Step(20), Step(null, "Failed", usage: false), Step(null, "Cancelled", usage: false)]).State == BudgetState.Within, "a run that failed or was stopped without reporting anything is not 'unknown' (a Retry must stay possible)");
    Check(UsageBudget.Compute(100, [Step(null, "Failed", usage: true)]).State == BudgetState.Unknown, "a failed run that reported tokens that cannot be priced is unknown");
    Check(UsageBudget.Compute(10, [Step(20), Step(null)]).State == BudgetState.Reached, "reached wins over unknown");
    Check(UsageBudget.Compute(null, [Step(null)]).State == BudgetState.Off && UsageBudget.Gate(null, [Step(null)]) is null, "without a budget unknown costs never stop anything");
    Check(UsageBudget.Gate(10, [Step(20)])!.Contains("20.00") && UsageBudget.Gate(100, [Step(20)]) is null, "the gate names the reason, or nothing");
    foreach (var bad in new double?[] { 0, -1, double.NaN, double.PositiveInfinity, 10_000_001 }) Check(UsageBudget.Validate(bad) is not null, $"refused budget: {bad}");
    Check(UsageBudget.Validate(null) is null && UsageBudget.Validate(0.01) is null && UsageBudget.Validate(10_000_000) is null, "no budget, 0.01 and 10,000,000 credits are fine");
}

Console.WriteLine("2. the pause control pauses itself, and Resume is refused until the gate allows it");
{
    string? reason = "Budget reached";
    var pause = new PauseControl { Gate = () => reason };
    var autos = new List<string>(); var states = new List<PauseState>();
    pause.AutoPaused += autos.Add; pause.Changed += states.Add;
    using var cts = new CancellationTokenSource(20_000);
    var waiting = pause.WaitAsync(cts.Token);
    await Quiet();
    Check(!waiting.IsCompleted && pause.State == PauseState.Paused && pause.Reason == "Budget reached" && autos.Count == 1, "nothing new starts: the control is Paused, with the reason, announced once");
    var begin = pause.BeginAsync(cts.Token);
    await Quiet();
    Check(!begin.IsCompleted && autos.Count == 1, "an agent cannot be counted as running either");
    pause.Resume(); await Quiet();
    Check(!waiting.IsCompleted && pause.State == PauseState.Paused && pause.Reason is not null, "Resume is refused while the gate still names a reason");
    reason = null;
    pause.Resume();
    await waiting.WaitAsync(TimeSpan.FromSeconds(5)); var token = await begin.WaitAsync(TimeSpan.FromSeconds(5));
    Check(pause.State == PauseState.Running && pause.Reason is null && states.Contains(PauseState.Running), "after the gate allows it, Resume releases everything that waited");
    token.Dispose();
    reason = "Again";
    var again = pause.WaitAsync(cts.Token); await Quiet();
    Check(!again.IsCompleted && autos.Count == 2, "it pauses itself again the next time the gate says so");
    var stop = new CancellationTokenSource(); var stopped = pause.WaitAsync(stop.Token); stop.Cancel();
    Check(await Task.WhenAny(stopped, Task.Delay(2000)) == stopped && stopped.IsCanceled, "Stop releases a paused execution as usual");
    // a manual pause does not need the gate; with no gate nothing changes
    var plain = new PauseControl();
    plain.Pause(); var w = plain.WaitAsync(CancellationToken.None); await Quiet();
    Check(!w.IsCompleted && plain.Reason is null, "a pause by the user has no reason");
    plain.Resume(); await w.WaitAsync(TimeSpan.FromSeconds(5));
    Check(plain.State == PauseState.Running, "and Resume works without any gate");
    // an agent that is running when the gate fires finishes; the state is Pausing until then
    var live = new PauseControl { Gate = () => null }; var running = await live.BeginAsync(CancellationToken.None);
    string? why = "Budget reached"; live.Gate = () => why;
    var next = live.BeginAsync(CancellationToken.None); await Quiet();
    Check(live.State == PauseState.Pausing && !next.IsCompleted, "agents that are running finish: Pausing, and nothing new starts");
    running.Dispose(); await Quiet();
    Check(live.State == PauseState.Paused, "then Paused");
}

// ---- fake agents ------------------------------------------------------------------------------------------------------------
var calls = new List<string>();
Agent A(string name, Func<string>? answer = null, bool report = true, int ms = 0, Func<int, bool>? fail = null) => new Fake(name, calls, answer ?? (() => "{\"ok\":1}"), report, ms, fail);

// Everything the budget needs of an execution: the recorder, a changeable budget, a pause control gated by both
(ExecutionRecorder Rec, Func<double?> Budget, Action<double?> Set, Func<PauseControl> NewPause, List<string> Autos) Setup(double? initial)
{
    var rec = new ExecutionRecorder("wf", "req");
    double? budget = initial; rec.NoteBudget(initial);
    var autos = new List<string>();
    return (rec, () => budget, v => { budget = v; rec.NoteBudget(v); }, () =>
    {
        var p = new PauseControl { Gate = () => UsageBudget.Gate(budget, rec.BudgetSteps()) };
        p.AutoPaused += r => { autos.Add(r); rec.NoteBudgetPause(r); };
        return p;
    }, autos);
}
double Used(ExecutionRecorder r) => UsageBudget.Compute(1, r.BudgetSteps()).Consumed;

Console.WriteLine("3. a regular workflow: it stops starting agents when the budget is reached, and goes on after the budget is raised");
{
    calls.Clear();
    var s = Setup(30);
    var agents = new Dictionary<string, Agent> { ["agent-1"] = A("A"), ["agent-2"] = A("B"), ["agent-3"] = A("C") };
    var ex = new WorkflowExecutor(agents, [new("requirements", "agent-1"), new("agent-1", "agent-2"), new("agent-2", "agent-3")]);
    var pause = s.NewPause();
    var statuses = new Dictionary<string, NodeStatus>();
    var run = Task.Run(() => ex.RunAsync("req", (id, st, _) => { lock (statuses) statuses[id] = st; return Task.CompletedTask; }, recorder: s.Rec, pause: pause));
    check_(await Until(() => pause.State == PauseState.Paused), "the execution paused itself");
    Check(string.Join("", calls) == "AB" && Used(s.Rec) == 2 * PerRun, "A (20) ran, B (40 >= 30) ran, C did not start: 40 credits consumed");
    Check(pause.Reason!.Contains("Budget reached") && s.Autos.Count == 1 && !run.IsCompleted, "paused by the budget, announced once, the run is still alive (nothing is lost)");
    pause.Resume(); await Quiet();
    Check(pause.State == PauseState.Paused && string.Join("", calls) == "AB", "Resume without raising the budget is refused");
    s.Set(100);
    pause.Resume();
    var result = await run.WaitAsync(TimeSpan.FromSeconds(15));
    Check(result is null && string.Join("", calls) == "ABC", "after raising the budget and Resume: only C ran (A and B were not repeated)");
    var rec = s.Rec.Finish();
    Check(rec.Status == "Completed" && rec.Budget is { InitialCredits: 30, Credits: 100, Changes: 1, Paused: 1, State: "Within" } && Math.Abs(rec.Budget.ConsumedCredits - 60) < 1e-9 && Math.Abs(rec.Budget.Usd - 2.4) < 1e-9,
          "the history keeps the budget: started with 30, now 100, changed once, paused once, 60 credits = $2.40, Within");
    Check(rec.Budget!.LastReason!.Contains("Budget reached"), "and why it paused");
    var json = rec.ToJson(); var back = ExecutionRecord.Parse(json);
    Check(back.Budget is { InitialCredits: 30, Credits: 100, Paused: 1 } && json.Contains("\"budget\""), "it survives saving and loading");
    var noBudget = new ExecutionRecorder("wf", "req"); noBudget.Add(Step(5));
    Check(noBudget.Finish().Budget is null && !noBudget.Finish().ToJson().Contains("\"budget\""), "an execution that never had a budget has no budget record (older records load as before)");
    var turnedOff = new ExecutionRecorder("wf", "req"); turnedOff.NoteBudget(50); turnedOff.NoteBudget(null);
    Check(turnedOff.Finish().Budget is { Credits: null, InitialCredits: 50, Changes: 1, State: "Off" }, "a budget that was turned off is recorded as such");
}

Console.WriteLine("4. parallel branches: agents started together may overrun, nothing NEW starts afterwards");
{
    calls.Clear();
    var s = Setup(10);
    var agents = new Dictionary<string, Agent> { ["agent-1"] = A("A", ms: 300), ["agent-2"] = A("B", ms: 300), ["agent-3"] = A("C") };
    var ex = new WorkflowExecutor(agents, [new("requirements", "agent-1"), new("requirements", "agent-2"), new("agent-1", "agent-3"), new("agent-2", "agent-3")]);
    var pause = s.NewPause();
    var run = Task.Run(() => ex.RunAsync("req", (_, _, _) => Task.CompletedTask, recorder: s.Rec, pause: pause));
    check_(await Until(() => pause.State == PauseState.Paused), "paused by the budget");
    Check(calls.Order().SequenceEqual(["A", "B"]) && Used(s.Rec) == 40, "both parallel agents had started before anything was consumed: 40 credits for a budget of 10 (the overrun the note warns about)");
    Check(!calls.Contains("C"), "the agent that needed both did not start");
    s.Set(1000); pause.Resume();
    Check(await run.WaitAsync(TimeSpan.FromSeconds(15)) is null && calls.Count(c => c == "C") == 1 && calls.Count == 3, "after raising the budget it ran once; A and B were not repeated");
}

Console.WriteLine("5. a loop: the iteration counter, the outputs and the costs go on after the budget is raised; Continue Loop keeps counting");
{
    calls.Clear();
    var s = Setup(50);
    var agents = new Dictionary<string, Agent> { ["agent-1"] = A("Dev", () => "code"), ["agent-2"] = A("Rev", () => "{\"approved\": false, \"feedback\": \"no\"}") };
    Connection[] wires = [new("requirements", "loop"), new("loop", "agent-1"), new("agent-1", "agent-2"), new("agent-2", "if-1"), new("if-1", "loop", "false")];
    WorkflowExecutor Ex(int max) => new(agents, wires, max, new Dictionary<string, Condition> { ["if-1"] = new("approved", "equals", "true") });
    var pause = s.NewPause();
    var loopText = "";
    var run = Task.Run(() => Ex(3).RunAsync("req", (id, st, t) => { if (id == "loop") loopText = $"{st}|{t}"; return Task.CompletedTask; }, recorder: s.Rec, pause: pause));
    check_(await Until(() => pause.State == PauseState.Paused), "paused by the budget in the middle of iteration 2");
    Check(string.Join(",", calls) == "Dev,Rev,Dev" && Used(s.Rec) == 60, "iteration 1 (Dev, Rev) and the Developer of iteration 2 ran: 60 credits; the Reviewer is waiting");
    s.Set(1000); pause.Resume();
    var state = await run.WaitAsync(TimeSpan.FromSeconds(20));
    Check(string.Join(",", calls) == "Dev,Rev,Dev,Rev,Dev,Rev" && state is { LoopExhausted: true, LoopIteration: 3 }, "it went on from the Reviewer of iteration 2: 3 iterations, nothing repeated");
    var usedAtExhaustion = Used(s.Rec);
    Check(usedAtExhaustion == 6 * PerRun, "120 credits for six runs");

    // Continue Loop: the SAME recorder, so the earlier cost counts at once
    s.Set(130);
    var pause2 = s.NewPause();
    s.Rec.BeginContinue();
    var before = calls.Count;
    var run2 = Task.Run(() => Ex(3).RunAsync("req", (_, _, _) => Task.CompletedTask, recorder: s.Rec, pause: pause2, retry: state, continueIterations: 2));
    check_(await Until(() => pause2.State == PauseState.Paused), "Continue Loop pauses again, because the 120 credits already used count");
    Check(calls.Count - before == 1 && calls[^1] == "Dev" && Used(s.Rec) == 140, "only one agent ran (the Developer of iteration 4): 140 credits");
    s.Set(null); pause2.Resume();
    var state2 = await run2.WaitAsync(TimeSpan.FromSeconds(20));
    Check(state2 is { LoopExhausted: true, LoopIteration: 5 } && calls.Count - before == 4 && Used(s.Rec) == 10 * PerRun, "the budget turned off: it finished the two continued iterations; total 10 runs = 200 credits, counted across the continuation");
    var rec = s.Rec.Finish();
    Check(rec.Budget is { InitialCredits: 50, Credits: null, Changes: 3, Paused: 2, State: "Off" } && Math.Abs(rec.Budget.ConsumedCredits - 200) < 1e-9, "the history: 50 -> 1000 -> 130 -> off, paused twice, 200 credits");
}

Console.WriteLine("6. Retry keeps the accumulated cost; failed runs count; a failed run with nothing reported does not block");
{
    calls.Clear();
    var s = Setup(50);
    var agents = new Dictionary<string, Agent> { ["agent-1"] = A("A"), ["agent-2"] = A("B", fail: n => n == 1) };   // B fails its first run, after reporting its usage
    var ex = new WorkflowExecutor(agents, [new("requirements", "agent-1"), new("agent-1", "agent-2")]);
    var state = await ex.RunAsync("req", (_, _, _) => Task.CompletedTask, recorder: s.Rec, pause: s.NewPause());
    Check(state is { FailedAgents.Count: 1 } && Used(s.Rec) == 40, "A (20) and the failed B (20, its tokens were reported) = 40 credits");
    s.Rec.BeginRetry();
    var done = await ex.RunAsync("req", (_, _, _) => Task.CompletedTask, recorder: s.Rec, pause: s.NewPause(), retry: state);
    Check(done is null && string.Join("", calls) == "ABB" && Used(s.Rec) == 60, "Retry ran only B: 60 credits in all, accumulated across the retry");

    calls.Clear();
    var t = Setup(40);
    var again = new WorkflowExecutor(new Dictionary<string, Agent> { ["agent-1"] = A("A"), ["agent-2"] = A("B", fail: n => n == 1) }, [new("requirements", "agent-1"), new("agent-1", "agent-2")]);
    var st = await again.RunAsync("req", (_, _, _) => Task.CompletedTask, recorder: t.Rec, pause: t.NewPause());
    t.Rec.BeginRetry();
    var pause = t.NewPause();
    var run = Task.Run(() => again.RunAsync("req", (_, _, _) => Task.CompletedTask, recorder: t.Rec, pause: pause, retry: st));
    check_(await Until(() => pause.State == PauseState.Paused), "a Retry that starts with the budget already reached waits instead of running");
    Check(string.Join("", calls) == "AB", "nothing new started");
    t.Set(100); pause.Resume();
    Check(await run.WaitAsync(TimeSpan.FromSeconds(15)) is null && string.Join("", calls) == "ABB", "after raising the budget the retry ran B once");

    // a failed run that never reported anything costs nothing known: a Retry stays possible
    var silent = new[] { Step(null, "Failed", usage: false) };
    Check(UsageBudget.Gate(100, silent) is null, "such a run does not pause scheduling");
}

Console.WriteLine("7. cost information that is not available pauses scheduling while a budget is on");
{
    calls.Clear();
    var s = Setup(1000);
    var agents = new Dictionary<string, Agent> { ["agent-1"] = A("A", report: false), ["agent-2"] = A("B") };   // A reports no usage and no model
    var ex = new WorkflowExecutor(agents, [new("requirements", "agent-1"), new("agent-1", "agent-2")]);
    var pause = s.NewPause();
    var run = Task.Run(() => ex.RunAsync("req", (_, _, _) => Task.CompletedTask, recorder: s.Rec, pause: pause));
    check_(await Until(() => pause.State == PauseState.Paused), "paused: the cost of the finished agent is not available");
    Check(string.Join("", calls) == "A" && pause.Reason!.Contains("not available"), "B did not start; the reason says the cost is unknown");
    pause.Resume(); await Quiet();
    Check(pause.State == PauseState.Paused, "raising the budget does not help: Resume is refused");
    s.Set(null); pause.Resume();
    Check(await run.WaitAsync(TimeSpan.FromSeconds(15)) is null && string.Join("", calls) == "AB", "with the budget turned off it went on");
    calls.Clear();
    var free = Setup(null);
    var ex2 = new WorkflowExecutor(new Dictionary<string, Agent> { ["agent-1"] = A("A", report: false), ["agent-2"] = A("B") }, [new("requirements", "agent-1"), new("agent-1", "agent-2")]);
    Check(await ex2.RunAsync("req", (_, _, _) => Task.CompletedTask, recorder: free.Rec, pause: free.NewPause()) is null && string.Join("", calls) == "AB", "without a budget nothing changes: unknown costs never stop an execution");
}

Console.WriteLine("8. Project Manager planning and task execution count for the same budget");
{
    calls.Clear();
    var s = Setup(70);
    var plan = Step(20); plan.TaskPhase = "plan";
    s.Rec.AddBudgetOnly(plan);   // the planning: it has a record of its own, its cost counts here
    Check(Used(s.Rec) == 20 && s.Rec.Finish().Steps.Count == 0 && s.Rec.Finish().Budget!.ConsumedCredits == 20, "the planning's cost counts although the step is not part of this record");
    var board = new TaskBoard("wf", null); board.SetReviewer("agent-3", new HashSet<string> { "agent-1", "agent-2", "agent-3" });
    board.Add(new TaskInput("First", "", TaskPriority.High, ["ok"], [], "agent-2", TaskState.Pending), null, out _);
    board.Add(new TaskInput("Second", "", TaskPriority.Medium, ["ok"], ["task-1"], "agent-2", TaskState.Pending), null, out _);
    var agents = new Dictionary<string, Agent> { ["agent-2"] = A("Dev", () => "done"), ["agent-3"] = A("Rev", () => "{\"approved\": true}") };
    var runner = new TaskRunner(board, agents, "req", null, _ => { });
    var pause = s.NewPause();
    var run = Task.Run(() => runner.RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask, s.Rec, new AgentSessions(), pause));
    check_(await Until(() => pause.State == PauseState.Paused), "the task execution paused itself");
    Check(string.Join(",", calls) == "Dev,Rev,Dev" && board.Get("task-1")!.State == TaskState.Completed && board.Get("task-2")!.State == TaskState.InReview && Used(s.Rec) == 80,
          "planning (20) + task 1 (implementation and review, 40) = 60 is within 70, so task 2 was implemented (80); its review did not start");
    Check(pause.Reason is not null && !run.IsCompleted, "paused by the budget with the work kept on the board");
    s.Set(1000); pause.Resume();
    var summary = await run.WaitAsync(TimeSpan.FromSeconds(20));
    Check(string.Join(",", calls) == "Dev,Rev,Dev,Rev" && summary.Completed == 2 && board.Tasks.All(t => t.State == TaskState.Completed), "after raising the budget only the review ran: nothing completed was repeated");
}

Console.WriteLine("9. the budget is saved with the workflow");
{
    var json = "{\"version\":1,\"nodes\":[],\"connections\":[],\"budgetCredits\":12.5}";
    var file = WorkflowFile.Parse(json);
    Check(file.BudgetCredits == 12.5 && file.ToJson().Contains("\"budgetCredits\": 12.5") && WorkflowFile.Parse(file.ToJson()).BudgetCredits == 12.5, "a budget is saved and read back");
    var none = WorkflowFile.Parse("{\"version\":1,\"nodes\":[],\"connections\":[]}");
    Check(none.BudgetCredits is null && !none.ToJson().Contains("budget"), "a workflow without one has none (and older files load)");
    foreach (var bad in new[] { "0", "-5", "10000001", "1e30" })
        Check(Throws(() => WorkflowFile.Parse("{\"version\":1,\"nodes\":[],\"connections\":[],\"budgetCredits\":" + bad + "}")) is InvalidDataException, "a file with the budget " + bad + " is refused");
    Check(Throws(() => WorkflowFile.Parse("{\"version\":1,\"nodes\":[],\"connections\":[],\"budgetCredits\":\"lots\"}")) is InvalidDataException, "a budget that is not a number is refused");
}

Console.WriteLine("10. persistence across a restart of the application");
{
    var saved = new List<ExecutionRecord>();
    StepRecord Priced(string node, string? task, string phase, double credits) => new() { Type = "agent", NodeId = node, Name = node, TaskId = task, TaskPhase = phase, Status = "Completed", StartedAt = DateTime.UtcNow, Usage = new TokenUsage(400_000, 0, 0), Cost = new RunCost("gpt-6.2-sol", "high", null, credits, credits / 25, null) };
    var rec = new ExecutionRecorder("flow", "Build it") { AutoSave = r => saved.Add(ExecutionRecord.Parse(r.ToJson())) };
    rec.BeginAnotherRun();   // a run of the tasks begins (only a running execution is saved as Running)
    rec.NoteBudget(100);
    rec.Add(Priced("agent-1", null, "architect", 20));
    var end = rec.MarkRunning(new StepRecord { Type = "agent", NodeId = "agent-2", Name = "Dev", TaskId = "task-1", TaskPhase = "implement", StartedAt = DateTime.UtcNow, Input = "token sk-" + "abcdefghijklmnopqrstuvwxyz123456 inside" });
    var whileRunning = saved[^1];
    Check(whileRunning.Status == "Running" && whileRunning.Steps.Count == 1 && whileRunning.Running is { Count: 1 } && whileRunning.Running[0].Status == "Running" && whileRunning.Id == rec.Id, "while it runs the record is saved as Running, with the run that is in progress");
    Check(!whileRunning.Running![0].Input!.Contains("abcdefghijklmnop"), "a run in progress is saved redacted like any step");
    Check(whileRunning.Budget is { Credits: 100, InitialCredits: 100 } && Math.Abs(whileRunning.Budget.ConsumedCredits - 20) < 1e-9, "and with its budget and what it used so far");
    rec.Add(Priced("agent-4", "task-2", "implement", 20));
    var crashed = saved[^1];   // the application is killed now: task-1's run never ends
    Check(crashed.Running is { Count: 1 } && crashed.Steps.Count == 2, "the last save before the crash: two finished runs and one in progress");

    // ---- the restart ----
    var (restored, interrupted) = ExecutionRecorder.Restore(ExecutionRecord.Parse(crashed.ToJson()));
    Check(restored.Id == crashed.Id && restored.Snapshot().Count == 3 && interrupted.Count == 1, "the SAME execution (history record) goes on: its two steps plus the interrupted run");
    var lost = interrupted[0];
    Check(lost.Status == "Interrupted" && lost.Usage is null && lost.Cost is { Credits: null } && lost.TaskId == "task-1" && lost.TaskPhase == "implement" && lost.Error!.Contains("unknown"), "the interrupted run: status Interrupted, usage and cost UNKNOWN (not zero), still tied to its task and phase");
    Check(restored.BudgetCredits == 100, "the budget limit of the execution is restored");
    var budget = UsageBudget.Compute(restored.BudgetCredits, restored.BudgetSteps());
    Check(Math.Abs(budget.Consumed - 40) < 1e-9 && budget.State == BudgetState.Unknown && budget.Unknown == 1, "what it used before the restart still counts (40 credits) and the interrupted run makes the cost unknown: scheduling pauses while a budget is on");
    Check(UsageBudget.Gate(restored.BudgetCredits, restored.BudgetSteps())!.Contains("not available"), "the gate says so");
    Check(UsageBudget.Compute(1000, [Priced("a", null, "x", 1), new StepRecord { Type = "agent", Status = "Interrupted" }]).State == BudgetState.Unknown, "any interrupted run is unknown cost, also without usage");

    // ---- accounted for exactly once ----
    var savedAfter = new List<ExecutionRecord>();
    restored.AutoSave = r => savedAfter.Add(ExecutionRecord.Parse(r.ToJson()));
    restored.Checkpoint();
    Check(savedAfter.Count == 0, "a restored execution is not saved as Running by itself (it is not running)");
    restored.Checkpoint(force: true);
    Check(savedAfter[^1].Running is null && savedAfter[^1].Steps.Count(s => s.Status == "Interrupted") == 1, "after the restore the interrupted run is saved as an ordinary step and no run is 'in progress' any more");
    var (again, interruptedAgain) = ExecutionRecorder.Restore(ExecutionRecord.Parse(savedAfter[^1].ToJson()));
    Check(interruptedAgain.Count == 0 && again.Snapshot().Count == 3, "a second restart finds nothing new to account for: no run is counted twice");
    var board = new TaskBoard("flow", null);
    board.Add(new TaskInput("t", "", TaskPriority.Low, ["x"], [], "agent-2", TaskState.InProgress), null, out var task);
    board.AddStepUsage(lost, anyStatus: true);
    Check(task!.Cost is { Runs: 1, Unpriced: 1, Input: 0 } && board.Project.PhaseCosts["implement"] is { Runs: 1, Unpriced: 1 }, "the interrupted run is counted once for its task and phase, as a run that could not be priced");

    // ---- going on ----
    restored.BeginAnotherRun();
    restored.Add(Priced("agent-2", "task-1", "implement", 20));
    var final = restored.Finish();
    Check(final.Id == crashed.Id && final.Steps.Count == 4 && final.Steps.Count(s => s.TaskId == "task-1") == 2 && final.Status == "Completed" && final.Running is null, "after the continuation the same record holds everything, and it is Completed (an interrupted run is not a failure)");
    Check(final.Budget is { Credits: 100 } && Math.Abs(final.Budget.ConsumedCredits - 60) < 1e-9 && final.Budget.State == "Unknown", "the budget record: 60 credits known, and Unknown because of the interrupted run");
    Check(final.DurationMs >= crashed.DurationMs, "the running time goes on from where it was");
    var afterFinish = savedAfter.Count;
    restored.Add(Priced("x", null, "approve", 0));
    Check(savedAfter.Count == afterFinish, "a finished execution is never turned back into 'Running' by a later change");
    Check(ExecutionRecord.Parse(final.ToJson()).Steps.Count == 4 && !final.ToJson().Contains("\"running\""), "it saves and loads (no runs in progress)");

    // ---- the step runner marks a run while it runs, and ends the mark before the step is recorded ----
    var marks = new List<string>();
    var rec2 = new ExecutionRecorder("flow", "R") { AutoSave = r => marks.Add($"save:{r.Running?.Count ?? 0}:{r.Steps.Count}") };
    rec2.BeginAnotherRun(); marks.Clear();
    var steps = new AgentStepRunner(new StepCallbacks(), s => { marks.Add("record"); rec2.Add(s); }, null, null, rec2.MarkRunning);
    await steps.RunAsync("agent-1", A("A"), "p", new StepInfo("task-1", "implement"), null, null, CancellationToken.None);
    Check(marks.SequenceEqual(["save:1:0", "record", "save:0:1"]), "a run is saved as in progress when it starts; when it ends the step replaces it (never both): " + string.Join(" ", marks));
    marks.Clear();
    await steps.RunAsync("agent-1", A("B", fail: _ => true), "p", new StepInfo("task-2", "implement"), null, null, CancellationToken.None);
    Check(marks.SequenceEqual(["save:1:1", "record", "save:0:2"]), "also when the agent fails");
}

Console.WriteLine("11. the manual planning still counts after a restart, exactly once");
{
    StepRecord Run(string phase, double credits, string name = "Project Manager") => new() { Type = "agent", NodeId = name == "Project Manager" ? "project-manager" : "agent-2", Name = name, TaskPhase = phase, Status = "Completed", StartedAt = DateTime.UtcNow, Usage = new TokenUsage(400_000, 0, 0), Cost = new RunCost("gpt-6.2-sol", "high", null, credits, credits / 25, null) };
    var execution = new ExecutionRecorder("flow", "Build it") { AutoSave = ExecutionStore.Save };
    execution.NoteBudget(100);
    Check(!File.Exists(Path.Combine(historyDir, execution.Id + ".json")), "an execution that has not run yet is not saved (no empty 'Running' record)");
    // "Generate tasks": its own record, linked to the board's execution
    var planning = new ExecutionRecorder("flow", "Build it") { CountsFor = execution.Id };
    planning.NoteBudget(100);
    planning.Add(Run("plan", 20));
    execution.AddBudgetOnly(planning.Snapshot()[0]);
    ExecutionStore.Save(planning.Finish());
    Check(ExecutionRecord.Parse(File.ReadAllText(Path.Combine(historyDir, planning.Id + ".json"))).CountsFor == execution.Id, "the planning record names the execution it counts for");
    Check(Math.Abs(UsageBudget.Compute(100, execution.BudgetSteps()).Consumed - 20) < 1e-9, "before the restart the planning counts for the execution's budget");

    // ---- restart before the tasks ran: there is no execution record yet, only the planning ----
    var linked = ExecutionRecorder.CountingFor(execution.Id);
    Check(linked.Count == 1 && linked[0].Id == planning.Id && ExecutionRecorder.CountingFor("20260101T000000Z-0000abcd").Count == 0, "the planning record is found again through its link (and only for that execution)");
    var planned = ExecutionRecorder.Planned("flow", "Build it", execution.Id);
    foreach (var s in linked.SelectMany(r => r.Steps)) planned.AddBudgetOnly(s);
    planned.NoteBudget(linked[0].Budget?.Credits);
    Check(planned.Id == execution.Id && planned.BudgetCredits == 100 && Math.Abs(UsageBudget.Compute(planned.BudgetCredits, planned.BudgetSteps()).Consumed - 20) < 1e-9, "after the restart: the same execution id, the budget limit of 100 and the 20 credits of the planning");

    // ---- the tasks run, then another restart ----
    planned.AutoSave = ExecutionStore.Save;
    planned.BeginAnotherRun();
    planned.Add(Run("implement", 20, "Dev"));
    ExecutionStore.Save(planned.Finish());
    var onDisk = ExecutionStore.Load(execution.Id);
    Check(onDisk.Steps.Count == 1 && !File.ReadAllText(Path.Combine(historyDir, execution.Id + ".json")).Contains("Project Manager"), "the execution's record holds only its own runs: the planning is not copied into it");
    Check(Math.Abs(onDisk.Budget!.ConsumedCredits - 40) < 1e-9, "but its budget record counts the planning (20 + 20)");
    var (again, _) = ExecutionRecorder.Restore(onDisk);
    foreach (var s in ExecutionRecorder.CountingFor(execution.Id).SelectMany(r => r.Steps)) again.AddBudgetOnly(s);
    Check(Math.Abs(UsageBudget.Compute(100, again.BudgetSteps()).Consumed - 40) < 1e-9 && again.BudgetSteps().Count == 2, "a second restart counts the planning once and the task once: 40 credits, nothing twice");
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
try { Directory.Delete(historyDir, true); } catch { }
return failures == 0 ? 0 : 1;

void check_(bool ok, string what) => Check(ok, what);
static Exception? Throws(Action a) { try { a(); return null; } catch (Exception ex) { return ex; } }

// A fake agent: never starts Codex. Each run reports 400,000 input tokens (20 credits on gpt-6.2-sol) unless report is false.
sealed class Fake(string name, List<string> calls, Func<string> answer, bool report, int ms, Func<int, bool>? fail) : Agent(name, "fake", null)
{
    private int runs;
    public override async Task<string> RunAsync(string prompt, Action<ToolActivity>? onTool = null, Action<TokenUsage>? onUsage = null, string? workspace = null,
                                                CodexSession? resume = null, Action<string>? onSession = null, Action<ModelInfo>? onModel = null,
                                                Action<ActivityEvent>? onActivity = null, CancellationToken ct = default)
    {
        int n; lock (calls) { calls.Add(Name); n = ++runs; }
        if (report) { onModel?.Invoke(new ModelInfo("gpt-6.2-sol", "high", null)); onUsage?.Invoke(new TokenUsage(400_000, 0, 0)); }
        if (ms > 0) await Task.Delay(ms, ct);
        if (fail?.Invoke(n) == true) throw new InvalidOperationException("simulated failure");
        return answer();
    }
}
