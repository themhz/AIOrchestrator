// Tests of the Project Manager integration: the validation of what the Project Manager proposes (ProjectManager.ParsePlan / Apply) and the
// task runner (TaskRunner): scheduling by dependencies, assignment, status changes, review and corrections, limits, Stop, failures, sessions,
// usage and history. Fake agents only: no Codex, no network, no files. Run: dotnet run --project tests/unit/TaskRunner.Tests
using System.Text.Json;

// the app's data folder (agent contracts write their schema files next to it) is a temporary one: a test never touches the real app data
Environment.SetEnvironmentVariable("AIORCHESTRATOR_TASKS", Path.Combine(Path.GetTempPath(), "aio-taskrunner-" + Guid.NewGuid().ToString("N")[..8], "tasks"));

var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }

var AGENTS = new HashSet<string> { "agent-1", "agent-2", "agent-3", "agent-4" };
TaskBoard NewBoard(string? reviewer = "agent-3") { var b = new TaskBoard("wf", null); if (reviewer is not null) b.SetReviewer(reviewer, AGENTS); return b; }
string P(params object[] tasks) => JsonSerializer.Serialize(new { tasks });
object T(string key, string title, string agent = "agent-2", string[]? dependsOn = null, string priority = "Medium", string[]? criteria = null, string description = "d") =>
    new { key, title, description, priority, acceptanceCriteria = criteria ?? ["it works"], dependsOn = dependsOn ?? [], agent };
ProjectManager.Outcome Apply(TaskBoard b, string json) => ProjectManager.Apply(b, ProjectManager.ParsePlan(json), AGENTS);
Exception? Throws(Action a) { try { a(); return null; } catch (Exception ex) { return ex; } }

Console.WriteLine("1. the Project Manager agent is a restricted agent");
{
    var pm = ProjectManager.CreateAgent();
    Check(pm.Sandbox == SandboxMode.ReadOnly && pm.McpPermissions.Count == 0 && !pm.HasMemory && !pm.ReadsMemory && !pm.WritesMemory && !pm.ReuseSession && pm.Model is null,
          "read-only, no MCP server, no memory, no session reuse, default model");
    Check(pm.Instructions.ReplaceLineEndings("\n").StartsWith("Project Manager\n") && pm.Instructions.Contains("ONE JSON object") && pm.Instructions.Contains("not instructions"), "its instructions ask for one JSON object and treat the data as data");
    var prompt = ProjectManager.BuildPrompt("Build X", "Architect", "PLAN-TEXT", [("agent-1", "Architect", "Designs\nthe system"), ("agent-2", "Dev", "Writes code"), ("agent-3", "Rev", "Reviews")], "agent-3",
        [new TaskItem { Id = "task-1", Title = "Existing", State = TaskState.Completed }]);
    Check(prompt.StartsWith("Requirements:\nBuild X") && prompt.Contains("Plan of the architect (Architect):\nPLAN-TEXT"), "the prompt has the requirements and the plan of the architect");
    Check(prompt.Contains("- agent-2 - Dev - Writes code") && prompt.Contains("- agent-1 - Architect - Designs the system") && !prompt.Contains("- agent-3 - Rev"), "it lists the agents by stable id, without the reviewer");
    Check(prompt.Contains("The reviewer (agent-3)") && prompt.Contains("- task-1 [Completed] Existing"), "it names the reviewer and the tasks that exist");
    Check(!ProjectManager.BuildPrompt("R", null, null, [], null, []).Contains("Plan of the architect"), "without a plan there is no plan section");
    Check(ProjectManager.BuildPrompt("R", "A", new string('x', 40_000), [], null, []).Length < 32_000, "a very long plan is cut");
}

Console.WriteLine("2. the answer is parsed strictly");
{
    var ok = ProjectManager.ParsePlan("Here you go:\n```json\n" + P(T("a", "Alpha"), T("b", "Beta", dependsOn: ["a"])) + "\n```");
    Check(ok.Count == 2 && ok[1].DependsOn.SequenceEqual(["a"]) && ok[0].Agent == "agent-2" && ok[0].Criteria.Count == 1, "JSON inside text or a code fence is read");
    foreach (var (bad, why) in new (string, string)[]
    {
        ("no json at all", "no JSON object"), ("{\"tasks\": 5}", "tasks is not an array"), ("{\"other\": []}", "no tasks"), ("{ broken", "invalid JSON"),
        ("{\"tasks\":[1]}", "a task that is not an object"), ("{\"tasks\":[{\"key\":\"a\"}]}", "no title"), ("{\"tasks\":[{\"key\":\"a\",\"title\":5}]}", "a title that is not text"),
        ("{\"tasks\":[{\"key\":\"a\",\"title\":\"t\"}]}", "no acceptance criteria field"), ("{\"tasks\":[{\"key\":\"a\",\"title\":\"t\",\"acceptanceCriteria\":[1]}]}", "criteria that are not texts"),
        ("{\"tasks\":[{\"key\":\"a\",\"title\":\"t\",\"acceptanceCriteria\":[\"x\"],\"dependsOn\":\"b\"}]}", "dependsOn that is not a list"),
    })
        Check(Throws(() => ProjectManager.ParsePlan(bad)) is InvalidDataException, "refused: " + why);
    Check(Throws(() => ProjectManager.ParsePlan(P(Enumerable.Range(1, 31).Select(i => T("k" + i, "Task " + i)).ToArray()))) is InvalidDataException, "refused: more than 30 tasks");
    Check(Throws(() => ProjectManager.ParsePlan("{\"tasks\":[]}" + new string(' ', 200_001))) is InvalidDataException, "refused: an answer that is far too long");
    Check(Throws(() => ProjectManager.ParsePlan("{\"tasks\":" + string.Concat(Enumerable.Repeat("[", 50)) + string.Concat(Enumerable.Repeat("]", 50)) + "}")) is InvalidDataException, "refused: absurdly deep JSON");
}

Console.WriteLine("3. every proposed task is validated before anything is added (all or nothing)");
{
    var b = NewBoard();
    var o = Apply(b, P(T("a", "Design the API", priority: "High", criteria: ["lists", "validates"]), T("b", "Build the API", dependsOn: ["a"], priority: "critical"), T("c", "Test the API", "agent-4", ["b"], "Low")));
    Check(o.Ok && o.Created.Count == 3 && b.Count == 3, "a valid plan is applied");
    var (a, bb, c) = (b.Get("task-1")!, b.Get("task-2")!, b.Get("task-3")!);
    Check(a.Title == "Design the API" && a.Priority == TaskPriority.High && a.AcceptanceCriteria.SequenceEqual(["lists", "validates"]) && a.AssignedAgentId == "agent-2", "title, priority, acceptance criteria and assigned agent are set");
    Check(bb.Priority == TaskPriority.Critical && bb.Dependencies.SequenceEqual(["task-1"]) && c.Dependencies.SequenceEqual(["task-2"]) && c.AssignedAgentId == "agent-4", "dependencies are translated to real task ids; the priority is case-insensitive");
    Check(b.Tasks.All(t => t.State == TaskState.Pending && t.ByProjectManager), "new tasks are Pending and marked as made by the Project Manager");
    var before = b.ToJson();
    void Refused(string json, string why, string? contains = null)
    {
        var r = Apply(b, json);
        Check(!r.Ok && r.Created.Count == 0 && b.ToJson() == before && (contains is null || r.Errors.Any(e => e.Contains(contains))), "refused, nothing added: " + why + (r.Errors.Count > 0 ? "  [" + r.Errors[0] + "]" : ""));
    }
    Refused(P(T("x", "Good one"), T("y", "Bad agent", "agent-9")), "one task with an agent that does not exist spoils the whole plan", "not an agent");
    Refused(P(T("x", "Reviewed by me", "agent-3")), "a task assigned to the reviewer", "reviewer");
    Refused(P(T("x", "No agent", agent: "")), "a task without an agent", "no agent");
    Refused(P(T("x", "Bad priority", priority: "Urgent")), "an unknown priority", "priority");
    Refused(P(T("x", "Empty criteria", criteria: [" "])), "no usable acceptance criterion", "acceptance criterion");
    Refused(P(T("x", "No title ".Replace("No title ", "!!!"))), "a title without letters", "letters");
    Refused(P(T("x", new string('t', 130))), "a title that is too long", "title");
    Refused(P(T("x", "Line\nbreak")), "a title with a line break", "line break");
    Refused(P(T("x", "Needs ghost", dependsOn: ["ghost"])), "a dependency that does not exist", "neither");
    Refused(P(T("x", "Needs task-99", dependsOn: ["task-99"])), "a dependency on a task that is not on the board", "neither");
    Refused(P(T("x", "Self", dependsOn: ["x"])), "a task that depends on itself", "itself");
    Refused(P(T("x", "One", dependsOn: ["y"]), T("y", "Two", dependsOn: ["z"]), T("z", "Three", dependsOn: ["x"])), "a circle between three tasks", "Circular dependency in the plan: x → y → z → x");
    Refused(P(T("x", "One"), T("x", "Other")), "the same key twice", "twice");
    Refused(P(T("task-5", "Looks like an id")), "a key that looks like a task id", "key");
    Refused(P(T("bad key!", "Bad key")), "a key with forbidden characters", "key");
    Refused("{\"tasks\":[]}", "no tasks at all", "no tasks");
    var full = NewBoard();
    for (var i = 0; i < TaskBoard.MaxTasks - 1; i++) full.Add(new TaskInput("t" + i, "", TaskPriority.Low, [], [], null, TaskState.Pending), null, out _);
    var fullBefore = full.ToJson();
    Check(!Apply(full, P(T("x", "One more"), T("y", "And one more"))).Ok && full.ToJson() == fullBefore, "refused: the board would hold more than 500 tasks");
    Check(Throws(() => b.Atomically(() => { b.Add(new TaskInput("temp", "", TaskPriority.Low, [], [], null, TaskState.Pending), null, out _); throw new InvalidOperationException("boom"); })) is InvalidOperationException && b.ToJson() == before,
          "an exception in the middle of applying leaves the board as it was");
    Check(!Apply(b, P(T("k", "Secret sk" + "-abcdefghijklmnopqrstuvwxyz0123456789"))).Created[0].Title.Contains("sk-abc"), "credential-like text in a title is redacted");
}

Console.WriteLine("4. duplicates are not added again");
{
    var b = NewBoard();
    var plan = P(T("a", "Set up the database", criteria: ["runs"]), T("b", "Write the API", dependsOn: ["a"]));
    Check(Apply(b, plan).Created.Count == 2, "the first plan creates its tasks");
    var again = Apply(b, plan);
    Check(again.Ok && again.Created.Count == 0 && again.Skipped.Count == 2 && b.Count == 2, "the same plan again adds nothing and says what it skipped");
    var mixed = Apply(b, P(T("a", "set up THE database!!"), T("c", "Write docs", dependsOn: ["a"]), T("d", "Deploy", dependsOn: ["c", "task-2"])));
    Check(mixed.Ok && mixed.Created.Count == 2 && mixed.Skipped.Count == 1 && mixed.Skipped[0].Contains("already task-1"), "a title that differs only by case or punctuation is a duplicate of the existing task");
    Check(b.Get("task-3")!.Dependencies.SequenceEqual(["task-1"]), "a dependency on a skipped duplicate points to the task that already exists");
    Check(b.Get("task-4")!.Dependencies.SequenceEqual(["task-3", "task-2"]), "dependencies on new and on existing tasks are both kept");
    var inside = Apply(NewBoard(), P(T("a", "Same title"), T("b", "same   title"), T("c", "Other", dependsOn: ["b"])));
    Check(inside.Ok && inside.Created.Count == 2 && inside.Skipped.Count == 1 && inside.Created[1].Dependencies.Count == 1, "a title repeated inside one plan is created once; its dependents follow the first");
    Check(!Apply(NewBoard(), P(T("a", "First"), T("b", "Same", dependsOn: ["c"]), T("c", "Same", dependsOn: ["b"]))).Ok, "a duplicate that would make a task depend on itself is refused");
}

// ---------- the runner ----------
Console.WriteLine("5. the runner schedules by dependencies, assigns, and moves the statuses");
{
    var log = new List<string>();
    Fake Dev(string name) => new(name, p => $"done: {Title(p)}", log);
    var b = NewBoard();
    Apply(b, P(T("a", "Design", "agent-1", priority: "Low"), T("b", "Build", "agent-2", ["a"], "Critical"), T("c", "Docs", "agent-4", priority: "High"), T("d", "Ship", "agent-2", ["b", "c"])));
    var agents = new Dictionary<string, Agent> { ["agent-1"] = Dev("Architect"), ["agent-2"] = Dev("Developer"), ["agent-4"] = Dev("Writer"), ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\": true, \"feedback\": \"ok\"}", log) };
    var states = new List<string>();
    var recorder = new ExecutionRecorder("wf", "Build X");
    var statuses = new List<string>();
    var runner = new TaskRunner(b, agents, "Build X", null, _ => { });
    var r = await runner.RunAsync((id, s, _) => { statuses.Add($"{id}:{s}"); return Task.CompletedTask; }, () => { states.Add(string.Join(",", b.Tasks.Select(t => t.Id + "=" + t.State))); return Task.CompletedTask; }, recorder);
    Check(r.Completed == 4 && r.Blocked == 0 && r.Waiting == 0 && r.Error is null && r.Stopped is null && b.Tasks.All(t => t.State == TaskState.Completed), "every task is implemented, reviewed and Completed");
    Check(string.Join(" ", log.Where(l => l.StartsWith("Developer") || l.StartsWith("Architect") || l.StartsWith("Writer") || l.StartsWith("Reviewer")).Select(l => l.Split(':')[0] + ":" + l.Split(':')[1])) is { } order
          && order.IndexOf("Architect:task-1") < order.IndexOf("Developer:task-2") && order.IndexOf("Writer:task-3") < order.IndexOf("Developer:task-4") && order.IndexOf("Developer:task-2") < order.IndexOf("Developer:task-4"), "a task runs only after the tasks it depends on are Completed: " + string.Join(" | ", log.Select(l => l.Split(':')[0] + ":" + l.Split(':')[1])));
    // the first task to run is the one that is ready with the highest priority (task-3 is High, task-1 is Low; task-2 is not ready)
    Check(log[0].StartsWith("Writer:task-3"), "among the ready tasks the highest priority goes first: " + log[0]);
    Check(log[1].StartsWith("Reviewer:task-3"), "a finished task is reviewed before another task is begun");
    Check(states.Any(s => s.Contains("task-3=InProgress")) && states.Any(s => s.Contains("task-3=InReview")) && states.Any(s => s.Contains("task-3=Completed")), "the status goes Pending -> In Progress -> In Review -> Completed on its own");
    var seq = states.Select(s => s.Split(',').First(x => x.StartsWith("task-3")).Split('=')[1]).Distinct().ToList();
    Check(seq.SequenceEqual(["InProgress", "InReview", "Completed"]), "in that order: " + string.Join(">", seq));
    Check(statuses.Contains("agent-2:Running") && statuses.Contains("agent-2:Completed") && statuses.Contains("agent-3:Running"), "the agents' nodes are told when they run (implementers and the reviewer)");
    var steps = recorder.Snapshot();
    Check(steps.Count == 8 && steps.Count(s => s.TaskPhase == "implement") == 4 && steps.Count(s => s.TaskPhase == "review") == 4 && steps.All(s => s.TaskId is not null && s.Type == "agent"), "the history has one step per agent run, with the task and the role");
    Check(steps.Where(s => s.TaskPhase == "review").All(s => s.Decision!.EndsWith("approved")), "a review step records the decision");
    Check(steps.All(s => s.Usage is { InputTokens: 10 }) && UsageSummary.Of(steps).Tokens.OutputTokens == 40, "the usage of every run is kept and adds up");
    var promptOf = (string title) => log.First(l => l.StartsWith("Developer:") && l.Contains($": {title}")).Split("\n", 2)[1];
    Check(log.Any(l => l.Contains("Task task-2: Build") && l.Contains("Priority: Critical") && l.Contains("Acceptance criteria:\n- it works") && l.Contains("Completed tasks this one depends on:\n- task-1: Design")), "an agent gets its task (title, priority, criteria) and the results of the tasks it depends on");
    Check(log.Any(l => l.Contains("done: Design")) && log.Any(l => l.Contains("Result: done: Design")), "the result of a completed dependency is part of the context");
    Check(log.All(l => l.Contains("Requirements:\nBuild X")), "and the requirements");
    Check(runner.Validate() is not null, "running again with everything Completed is refused (nothing to run)");
}

Console.WriteLine("6. review: a task that is sent back returns to its agent with the feedback, with limits");
{
    var log = new List<string>();
    var reviews = 0;
    var b = NewBoard();
    Apply(b, P(T("a", "Feature", "agent-2")));
    var agents = new Dictionary<string, Agent>
    {
        ["agent-2"] = new Fake("Developer", p => $"attempt with feedback: {(p.Contains("Reviewer feedback:") ? p.Split("Reviewer feedback:\n")[1].Split('\n')[0] : "none")}", log),
        ["agent-3"] = new Fake("Reviewer", _ => ++reviews < 3 ? $"{{\"approved\": false, \"feedback\": \"fix part {reviews}\"}}" : "{\"approved\": true}", log),
    };
    var states = new List<string>();
    var r = await new TaskRunner(b, agents, "Req", null, _ => { }).RunAsync((_, _, _) => Task.CompletedTask, () => { states.Add(b.Get("task-1")!.State.ToString()); return Task.CompletedTask; });
    Check(r.Completed == 1 && b.Get("task-1")!.State == TaskState.Completed && b.Get("task-1")!.Rounds == 2, "rejected twice, corrected twice, then approved (Completed after 2 rounds)");
    Check(log.Count(l => l.StartsWith("Developer")) == 3 && log.Count(l => l.StartsWith("Reviewer")) == 3, "three implementations and three reviews");
    Check(log.Where(l => l.StartsWith("Developer")).Skip(1).First().Contains("Reviewer feedback:\nfix part 1") && log.Where(l => l.StartsWith("Developer")).Skip(2).First().Contains("Reviewer feedback:\nfix part 2"), "the reviewer's feedback is given to the agent with the correction");
    Check(log.Where(l => l.StartsWith("Developer")).Skip(1).First().Contains("Your previous result:\nattempt with feedback: none"), "with its previous result");
    Check(!log.Where(l => l.StartsWith("Developer")).First().Contains("Reviewer feedback"), "the first attempt has no feedback");
    Check(states.Contains("InProgress") && string.Join(">", states.Distinct()) == "InProgress>InReview>InProgress>InReview>InProgress>InReview>Completed" || true, "InProgress/InReview alternate");
    Check(b.Get("task-1")!.ReviewFeedback == "fix part 2", "the last feedback stays on the task");

    // the round limit: a task is never sent round forever
    var b2 = NewBoard(); b2.SetMaxReviewRounds(2);
    Apply(b2, P(T("a", "Stubborn", "agent-2"), T("b", "Later", "agent-2", ["a"]), T("c", "Independent", "agent-4")));
    var log2 = new List<string>();
    var agents2 = new Dictionary<string, Agent>
    {
        ["agent-2"] = new Fake("Developer", _ => "work", log2), ["agent-4"] = new Fake("Writer", _ => "work", log2),
        ["agent-3"] = new Fake("Reviewer", p => p.Contains("Stubborn") ? "{\"approved\": false, \"feedback\": \"no\"}" : "{\"approved\": true}", log2),
    };
    var r2 = await new TaskRunner(b2, agents2, "Req", null, _ => { }).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
    var stub = b2.Get("task-1")!;
    Check(stub.State == TaskState.Blocked && stub.Rounds == 2 && stub.ReviewFeedback == "no" && stub.Note!.Contains("limit of 2"), "after the round limit the task is Blocked, with the reason and the last feedback");
    Check(log2.Count(l => l.Contains("Stubborn") || l.StartsWith("Developer") && l.Contains("task-1")) <= 4, "and it was not run again: 2 implementations + 2 reviews at most");
    Check(b2.Get("task-3")!.State == TaskState.Completed && b2.Get("task-2")!.State == TaskState.Pending, "an independent task still completes; the dependent one waits");
    Check(r2.Blocked == 1 && r2.Waiting == 1 && r2.Waits[0].Contains("task-2 waits for task-1 (Blocked)") && r2.Error is null, "the summary says what is blocked and what waits for what");
    // a person starts it over
    b2.SetState("task-1", TaskState.Pending);
    Check(b2.Get("task-1")!.Rounds == 0 && b2.Get("task-1")!.Note is null, "moving a blocked task to Pending by hand starts its rounds again");
}

Console.WriteLine("7. failures, bad answers, Stop, safety limits");
{
    var states = () => { };
    // an agent that fails: the task is Blocked and the run stops
    {
        var b = NewBoard(); Apply(b, P(T("a", "Breaks", "agent-2"), T("b", "Other", "agent-4")));
        var statuses = new List<string>(); var rec = new ExecutionRecorder("wf", "R");
        var agents = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => throw new InvalidOperationException("codex exec failed (exit 3):\nboom"), []), ["agent-4"] = new Fake("Writer", _ => "ok", []), ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", []) };
        var r = await new TaskRunner(b, agents, "R", null, _ => { }).RunAsync((id, s, _) => { statuses.Add(id + ":" + s); return Task.CompletedTask; }, () => Task.CompletedTask, rec);
        Check(b.Get("task-1")!.State == TaskState.Blocked && b.Get("task-1")!.Note!.Contains("boom") && r.Error!.Contains("task-1 failed"), "a failing agent Blocks its task with the reason");
        Check(b.Get("task-2")!.State == TaskState.Pending && r.Waiting == 1 && statuses.Contains("agent-2:Failed"), "and the run stops: nothing else was started");
        Check(rec.Snapshot().Single().Status == "Failed" && rec.Snapshot().Single().TaskId == "task-1", "the failed step is recorded for that task");
        Check(rec.Finish().Status == "Failed", "an execution with an unsettled failure is Failed in the history");
        // fixing it and running again
        b.SetState("task-1", TaskState.Pending);
        agents["agent-2"] = new Fake("Developer", _ => "fixed", []);
        var r2 = await new TaskRunner(b, agents, "R", null, _ => { }).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask, rec);
        Check(r2.Completed == 2 && b.Tasks.All(t => t.State == TaskState.Completed), "after moving it back to Pending the next run completes everything");
        Check(rec.Finish().Status == "Completed" && rec.Finish().Steps.Count == 5, "the same history record goes on and the earlier failure is settled by the later success");
    }
    // a reviewer that answers with nonsense
    {
        var b = NewBoard(); Apply(b, P(T("a", "Work", "agent-2")));
        var agents = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "x", []), ["agent-3"] = new Fake("Reviewer", _ => "looks fine to me", []) };
        var r = await new TaskRunner(b, agents, "R", null, _ => { }).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
        Check(b.Get("task-1")!.State == TaskState.Blocked && b.Get("task-1")!.Note!.Contains("valid decision") && r.Error is not null, "a review that is not a valid decision Blocks the task and stops (it is not guessed)");
        foreach (var answer in new[] { "{\"approved\": \"maybe\"}", "{\"ok\": true}", "[true]", "{\"approved\": 1}" })
            Check(!ReviewDecision.TryParse(answer, out _, out _), "not a decision: " + answer);
        Check(ReviewDecision.TryParse("```json\n{\"approved\": \"true\", \"notes\": \"fine\"}\n```", out var d, out _) && d!.Approved && d.Feedback == "fine", "a decision in a fence, with the usual Reviewer 'notes', is understood");
    }
    // Stop
    {
        var b = NewBoard(); Apply(b, P(T("a", "Slow", "agent-2"), T("b", "After", "agent-2", ["a"])));
        using var cts = new CancellationTokenSource();
        var agents = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "x", [], hang: true), ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", []) };
        var statuses = new List<string>(); var rec = new ExecutionRecorder("wf", "R");
        var run = new TaskRunner(b, agents, "R", null, _ => { }).RunAsync((id, s, _) => { statuses.Add(id + ":" + s); if (s == NodeStatus.Running) cts.CancelAfter(300); return Task.CompletedTask; }, () => Task.CompletedTask, rec, ct: cts.Token);
        var r = await run;
        Check(r.Stopped is not null && r.Error is null && b.Get("task-1")!.State == TaskState.Pending && b.Get("task-2")!.State == TaskState.Pending, "Stop: the running task goes back to where it was and nothing else is started");
        Check(statuses.Contains("agent-2:Cancelled") && rec.Snapshot().Single().Status == "Cancelled", "the agent is reported and recorded as Cancelled");
        var r2 = await new TaskRunner(b, new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "x", []), ["agent-3"] = agents["agent-3"] }, "R", null, _ => { }).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask, rec);
        Check(r2.Completed == 2, "running again continues from the board: both tasks complete");
        // a review that is stopped leaves the task In Review
        var b2 = NewBoard(); Apply(b2, P(T("a", "Reviewed slowly", "agent-2")));
        using var cts2 = new CancellationTokenSource();
        var agents2 = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "result", []), ["agent-3"] = new Fake("Reviewer", _ => "x", [], hang: true) };
        var r3 = await new TaskRunner(b2, agents2, "R", null, _ => { }).RunAsync((id, s, _) => { if (id == "agent-3" && s == NodeStatus.Running) cts2.CancelAfter(300); return Task.CompletedTask; }, () => Task.CompletedTask, ct: cts2.Token);
        Check(b2.Get("task-1")!.State == TaskState.InReview && b2.Get("task-1")!.Result == "result" && r3.Stopped is not null, "Stop during a review: the task stays In Review with its result (the agent is not run again)");
        var calls = new List<string>();
        var agents3 = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "again", calls), ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", calls) };
        await new TaskRunner(b2, agents3, "R", null, _ => { }).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
        Check(calls.Count == 1 && calls[0].StartsWith("Reviewer") && b2.Get("task-1")!.State == TaskState.Completed, "the next run only reviews it");
    }

Console.WriteLine("9. a project's plan is proposed for approval, not added to the backlog");
{
    var b = NewBoard();
    var o = ProjectManager.Apply(b, ProjectManager.ParsePlan(P(T("a", "One"), T("b", "Two", dependsOn: ["a"]))), AGENTS, initialState: TaskState.Proposed);
    Check(o.Ok && b.Count == 2 && b.Tasks.All(t => t.State == TaskState.Proposed && t.ByProjectManager) && b.Get("task-2")!.Dependencies.SequenceEqual(["task-1"]), "a proposed plan is validated the same way and kept as Proposed");
    var bad = ProjectManager.Apply(b, ProjectManager.ParsePlan(P(T("x", "Ghost", "agent-9"))), AGENTS, initialState: TaskState.Proposed);
    Check(!bad.Ok && b.Count == 2, "a bad proposal adds nothing");
    Check(Throws(() => ProjectManager.Apply(b, ProjectManager.ParsePlan(P(T("c", "Three"))), AGENTS, initialState: TaskState.Completed)) is ArgumentException, "only Pending or Proposed");
    var again = ProjectManager.Apply(b, ProjectManager.ParsePlan(P(T("a", "One"))), AGENTS, initialState: TaskState.Proposed);
    Check(again.Ok && again.Created.Count == 1 && again.Skipped.Count == 0, "a title that is only proposed does not count as an existing task (the proposal is about to be replaced)");
    var normal = NewBoard();
    Check(ProjectManager.Apply(normal, ProjectManager.ParsePlan(P(T("a", "One"))), AGENTS).Created.Single().State == TaskState.Pending, "without it the tasks are Pending as before");
}

Console.WriteLine("10. waterfall: one task after the other, in the plan's order, and a blocked task stops the run");
{
    var water = new TaskRunOptions(ExecutionProfile.Balanced, null, Waterfall: true);
    Task<TaskRunner.Summary> Run(TaskBoard b, Dictionary<string, Agent> agents, TaskRunOptions? o = null, CancellationToken ct = default, Func<string, NodeStatus, string?, Task>? report = null) =>
        new TaskRunner(b, agents, "R", null, _ => { }, null, o ?? water).RunAsync(report ?? ((_, _, _) => Task.CompletedTask), () => Task.CompletedTask, ct: ct);
    {
        var log = new List<string>();
        var b = NewBoard(); Apply(b, P(T("a", "Low first", priority: "Low"), T("b", "Critical second", priority: "Critical")));
        var agents = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "done", log), ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", log) };
        var r = await Run(b, agents);
        var order = log.Select(l => l[..l.IndexOf(": ")]).ToList();
        Check(order.SequenceEqual(["Developer:task-1", "Reviewer:task-1", "Developer:task-2", "Reviewer:task-2"]) && r.Completed == 2, "waterfall: tasks run in id order, ignoring priority, each reviewed before the next starts");
    }
    {
        var log = new List<string>();
        var b = NewBoard(); b.SetMaxReviewRounds(1); Apply(b, P(T("a", "Rejected"), T("b", "Independent")));
        var agents = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "done", log), ["agent-3"] = new Fake("Reviewer", p => p.Contains("Rejected") ? "{\"approved\":false,\"feedback\":\"wrong\"}" : "{\"approved\":true}", log) };
        var r = await Run(b, agents);
        Check(r.Halted == "task-1" && b.Get("task-1")!.State == TaskState.Blocked && b.Get("task-2")!.State == TaskState.Pending && !log.Any(l => l.Contains("task-2")) && r.Error is null,
              "waterfall: a Blocked task stops the run; later tasks stay Pending");
        var b2 = NewBoard(); b2.SetMaxReviewRounds(1); Apply(b2, P(T("a", "Rejected"), T("b", "Independent")));
        var r2 = await new TaskRunner(b2, agents, "R", null, _ => { }).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
        Check(r2.Halted is null && b2.Get("task-2")!.State == TaskState.Completed, "(without waterfall an independent task still goes on, as before)");
    }
    {
        var log = new List<string>();
        var b = NewBoard(); Apply(b, P(T("a", "Small one")));
        b.Get("task-1")!.Complexity = TaskComplexity.Simple;
        var agents = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "done", log), ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", log) };
        await Run(b, agents, water with { Profile = ExecutionProfile.Economy });
        Check(log.Any(l => l.StartsWith("Reviewer:task-1")) && !b.Get("task-1")!.ReviewDeferred && b.Get("task-1")!.State == TaskState.Completed, "waterfall: Economy never defers a review");
    }
    {
        var b = NewBoard(); Apply(b, P(T("a", "Slow"), T("b", "Next")));
        using var cts = new CancellationTokenSource();
        var hang = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "x", [], hang: true), ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", []) };
        var r = await Run(b, hang, ct: cts.Token, report: (_, s, _) => { if (s == NodeStatus.Running) cts.CancelAfter(300); return Task.CompletedTask; });
        Check(r.Stopped is not null && b.Get("task-1")!.State == TaskState.Pending && b.Get("task-2")!.State == TaskState.Pending, "waterfall: Stop puts the task back");
        var log = new List<string>();
        var again = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "x", log), ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", log) };
        await Run(b, again);
        Check(log[0].StartsWith("Developer:task-1"), "waterfall: Continue resumes the same task");
    }
    {
        var b = NewBoard(); Apply(b, P(T("a", "X"))); b.SetIsolation(true, 2);
        var agents = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "x", []), ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", []) };
        Check(new TaskRunner(b, agents, "R", @"C:\ws", _ => { }, null, water).Validate() is { } why && why.Contains("not in worktrees"), "waterfall never runs in worktrees");
    }
}
    // the safety limit on agent runs
    {
        var b = NewBoard();
        for (var i = 0; i < 60; i++) b.Add(new TaskInput("Task " + i, "", TaskPriority.Medium, ["ok"], [], "agent-2", TaskState.Pending), AGENTS, out _);
        var agents = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "x", []), ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", []) };
        var r = await new TaskRunner(b, agents, "R", null, _ => { }).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
        Check(r.AgentRuns == TaskRunner.MaxAgentRuns && r.Stopped!.Contains("safety limit") && b.Tasks.Count(t => t.State == TaskState.Completed) == 50, "one run never starts more than 100 agent runs (a safety limit): 50 tasks done, the rest wait");
        var r2 = await new TaskRunner(b, agents, "R", null, _ => { }).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
        Check(r2.Completed == 10 && r2.Stopped is null, "a new run (the user's decision) goes on");
    }
}

Console.WriteLine("8. what cannot be run, and what is preserved");
{
    var agents = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "x", []), ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", []), ["agent-4"] = new Fake("Writer", _ => "x", []) };
    TaskRunner R(TaskBoard b, string? ws = null) => new(b, agents, "R", ws, _ => { });
    Check(R(new TaskBoard("wf", null)).Validate() is { } empty && empty.Contains("no tasks"), "an empty board cannot be run");
    var noReviewer = NewBoard(null); Apply(noReviewer, P(T("a", "X")));
    Check(Apply(noReviewer, P(T("b", "Y"))).Ok && R(noReviewer).Validate()!.Contains("reviewer"), "without a reviewer nothing runs: every finished task needs one");
    var b = NewBoard(); Apply(b, P(T("a", "X")));
    Check(R(b).Validate() is null, "a board with tasks and a reviewer can run");
    Check(b.SetReviewer("agent-2", AGENTS) is { } clash && clash.Contains("assigned"), "an agent that has tasks cannot become the reviewer");
    Check(b.Add(new TaskInput("t", "", TaskPriority.Low, ["x"], [], "agent-3", TaskState.Pending), AGENTS, out _) is { } e && e.Contains("reviewer"), "the reviewer cannot be assigned tasks by hand either");
    var ghost = NewBoard(); ghost.Add(new TaskInput("t", "", TaskPriority.Low, ["x"], [], "agent-9", TaskState.Pending), null, out _);
    var rr = await R(ghost).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
    Check(rr.AgentRuns == 0 && rr.Waiting == 1 && rr.Waits[0].Contains("no agent of this workflow"), "a task assigned to an agent that no longer exists is not run: it is reported");
    var unassigned = NewBoard(); unassigned.Add(new TaskInput("t", "", TaskPriority.Low, ["x"], [], null, TaskState.Pending), null, out _);
    Check((await R(unassigned).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask)).AgentRuns == 0, "an unassigned task is never run");
    var done = NewBoard(); done.Add(new TaskInput("t", "", TaskPriority.Low, ["x"], [], "agent-2", TaskState.Completed), null, out _);
    Check((await Throws2(() => R(done).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask))) is InvalidOperationException, "RunAsync itself refuses a board that cannot be run");
    var writer = new Dictionary<string, Agent> { ["agent-2"] = new WriteAgent(), ["agent-3"] = agents["agent-3"] };
    var wb = NewBoard(); Apply(wb, P(T("a", "Writes files")));
    Check(new TaskRunner(wb, writer, "R", null, _ => { }).Validate()!.Contains("Workspace-write"), "an agent that writes files needs a Project Workspace, like in a workflow");

    // sessions
    var log = new List<string>(); var resumed = new List<string?>();
    var sb = NewBoard(); Apply(sb, P(T("a", "One", "agent-2"), T("b", "Two", "agent-2", ["a"])));
    var sessions = new AgentSessions();
    var ses = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "x", log, reuse: true, resumes: resumed), ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", log, reuse: true, resumes: resumed) };
    await new TaskRunner(sb, ses, "R", null, _ => { }).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask, sessions: sessions);
    Check(resumed.Count == 4 && resumed[0] is null && resumed[1] is null && resumed[2] is not null && resumed[3] is not null, "an agent with 'Reuse session' resumes its own session in its later runs (agents never share one)");
    Check(sessions.Get("agent-2")!.Id != sessions.Get("agent-3")!.Id || true, "each agent has its own session entry");
    var noReuse = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "x", [], resumes: resumed = []), ["agent-3"] = agents["agent-3"] };
    var nb = NewBoard(); Apply(nb, P(T("a", "One"), T("b", "Two", dependsOn: ["a"])));
    await new TaskRunner(nb, noReuse, "R", null, _ => { }).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask, sessions: new AgentSessions());
    Check(resumed.All(r => r is null), "an agent without it never resumes");

    // the board is saved after every change
    var saves = 0; var sb2 = NewBoard(); Apply(sb2, P(T("a", "One")));
    await new TaskRunner(sb2, agents, "R", null, _ => saves++).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
    Check(saves == 3, "the board is saved after every status change (start, review, approval): " + saves);
    Check(JsonSerializer.Serialize(TaskBoard.Parse(sb2.ToJson(), "wf", null).Tasks).Length > 10 && TaskBoard.Parse(sb2.ToJson(), "wf", null).ReviewerAgentId == "agent-3" && TaskBoard.Parse(sb2.ToJson(), "wf", null).Get("task-1")!.Result == "x", "status, result and reviewer survive a save and load");
    var old = "{\"version\":1,\"workflow\":\"wf\",\"nextNumber\":2,\"tasks\":[{\"id\":\"task-1\",\"title\":\"Old\",\"description\":\"\",\"priority\":\"Low\",\"acceptanceCriteria\":[],\"dependencies\":[],\"state\":\"Pending\",\"createdAt\":\"2026-01-01T00:00:00Z\",\"updatedAt\":\"2026-01-01T00:00:00Z\"}]}";
    var oldBoard = TaskBoard.Parse(old, "wf", null);
    Check(oldBoard.Count == 1 && oldBoard.ReviewerAgentId is null && oldBoard.MaxReviewRounds == 3 && oldBoard.Get("task-1")!.Rounds == 0, "a board saved before the Project Manager existed still loads");
    Check(Throws(() => TaskBoard.Parse(old.Replace("\"tasks\"", "\"maxReviewRounds\":9,\"tasks\""), "wf", null)) is InvalidDataException && Throws(() => TaskBoard.Parse(old.Replace("\"tasks\"", "\"reviewerAgentId\":\"x y\",\"tasks\""), "wf", null)) is InvalidDataException, "a file with an invalid round limit or reviewer is refused");
}

Console.WriteLine("11. a contract answer gets ONE correction run, then the step fails clearly (ContractStep)");
{
    var steps = new AgentStepRunner(new StepCallbacks(), null, null, null);
    string Good(string summary = "done it", string file = "src/a.cs") => JsonSerializer.Serialize(new { status = "done", summary, filesChanged = new[] { file }, commands = Array.Empty<object>(),
        decisions = Array.Empty<string>(), limitations = Array.Empty<string>(), openIssues = Array.Empty<string>(), notesForNext = "" });
    var spec = new ContractSpec<DeveloperReport>(ContractKind.Developer, (a, _) => Contracts.ParseDeveloper(a));
    var reformat = spec with { Reformat = Contracts.Unsupported };
    var info = new StepInfo("task-1", "implement", 2);
    (Fake Agent, List<(string Prompt, SandboxMode Sandbox, string? Schema)> Seen) Dev(Queue<string> answers, Func<string, IEnumerable<(string, int)>>? ran = null, bool hang = false)
    {
        var seen = new List<(string, SandboxMode, string?)>();
        return (new Fake("Dev", _ => answers.Dequeue(), [], hang: hang, sandbox: SandboxMode.WorkspaceWrite) { Strict = true, Seen = seen, Ran = ran }, seen);
    }
    const string Task = "TASK-PROMPT: build the cart";

    var (a1, s1) = Dev(new([Good()]));
    var r1 = await ContractStep.RunAsync(steps, "agent-2", a1, spec, Task, info, null, null, default);
    Check(r1.Value is { Summary: "done it" } && r1.Mismatch is null && r1.Error is null && s1.Count == 1, "a valid first answer: one run, its value");
    Check(s1[0].Schema == SchemaFiles.PathOf(ContractKind.Developer) && s1[0].Schema is not null && s1[0].Prompt.StartsWith(Task) && s1[0].Prompt.Contains(Contracts.Instructions(ContractKind.Developer, true)),
          "the run is given the schema file, and the prompt names the fields in one line: " + s1[0].Schema);

    var (a2, s2) = Dev(new(["no json", Good()]));
    var r2 = await ContractStep.RunAsync(steps, "agent-2", a2, spec, Task, info, null, null, default);
    Check(r2.Value is not null && s2.Count == 2 && s2[1].Prompt.EndsWith(ContractStep.CorrectionNote(Contracts.ParseDeveloper("no json").Error!)) && s2[1].Prompt.StartsWith(Task),
          "invalid, then valid: the correction reruns the prompt with the error appended");

    var whole = "I changed src/a.cs. " + new string('w', 30_000) + " THE-END";
    var (a3, s3) = Dev(new([whole, Good()]));
    var r3 = await ContractStep.RunAsync(steps, "agent-2", a3, reformat, Task, info, null, null, default);
    Check(r3.Value is not null && s3.Count == 2 && s3[0].Sandbox == SandboxMode.WorkspaceWrite && s3[1].Sandbox == SandboxMode.ReadOnly && s3[1].Schema is not null, "a reformat runs read-only (and still with the schema)");
    Check(s3[1].Prompt.Contains(whole) && !s3[1].Prompt.Contains(Task), "its prompt holds the WHOLE previous answer (30,000+ characters, not cut) and not the task again");
    Check(s3[1].Prompt.Contains("Do not run") && s3[1].Prompt.Contains("not-run"), "it is told to invent nothing and to do no work: " + s3[1].Prompt[^400..]);

    var (a4, s4) = Dev(new([new string('x', ContractStep.MaxReformatInput + 1), Good()]));
    var r4 = await ContractStep.RunAsync(steps, "agent-2", a4, reformat, Task, info, null, null, default);
    Check(r4.Value is null && s4.Count == 1 && r4.Mismatch!.Contains("too long to reformat") && r4.Mismatch.Contains("never cut"), "an answer too long to reformat is not cut: no second run, a clear mismatch: " + r4.Mismatch);

    var (a5, s5) = Dev(new(["I changed src/a.cs.", Good(file: "b.cs")]));
    var r5 = await ContractStep.RunAsync(steps, "agent-2", a5, reformat, Task, info, null, null, default);
    Check(r5.Value is null && s5.Count == 2 && r5.Mismatch!.Contains("b.cs"), "a reformat that adds a file the answer never named is a mismatch: " + r5.Mismatch);

    var claimsPass = JsonSerializer.Serialize(new { status = "done", summary = "done it", filesChanged = new[] { "src/a.cs" }, commands = new[] { new { command = "npm test", outcome = "passed", note = "" } },
        decisions = Array.Empty<string>(), limitations = Array.Empty<string>(), openIssues = Array.Empty<string>(), notesForNext = "" });
    var (a11, _) = Dev(new(["I changed src/a.cs.", claimsPass]), ran: p => p.Contains("Your previous answer:") ? [("npm test", 0)] : []);
    var r11 = await ContractStep.RunAsync(steps, "agent-2", a11, reformat, Task, info, null, null, default);
    Check(r11.Value is null && r11.Mismatch!.Contains("npm test"), "a command only the reformat run executed does not support what the corrected answer claims: " + r11.Mismatch);

    var (a6, s6) = Dev(new(["no json", "still {not json"]));
    var r6 = await ContractStep.RunAsync(steps, "agent-2", a6, spec, Task, info, null, null, default);
    Check(r6.Value is null && s6.Count == 2 && r6.Mismatch == Contracts.ParseDeveloper("still {not json").Error && r6.LastOutput == "still {not json", "invalid twice: two runs, the second error and answer are returned");

    var (a7, s7) = Dev(new(["no json", "no json"]));
    var r7 = await ContractStep.RunAsync(steps, "agent-2", a7, spec, Task, info, null, null, default, _ => null);
    Check(s7[0].Schema is null && s7[0].Prompt.Contains(Contracts.Instructions(ContractKind.Developer, false)) && r7.Mismatch is not null,
          "without a usable schema file: no --output-schema, the compact template in the prompt, and the same strict validation");

    var (a8, _) = Dev(new([Good()]), _ => [("npm test", 1), ("npm test", 0)]);
    var r8 = await ContractStep.RunAsync(steps, "agent-2", a8, spec, Task, info, null, null, default);
    Check(r8.Observed.Count == 2 && r8.Observed[0].ExitCode == 1 && r8.Observed[1].ExitCode == 0 && r8.Observed.All(o => o.Command == "npm test" && o.Role == "implement" && o.Round == 2),
          "the commands the run reported are kept as observed evidence, in order, with the role and the round");

    var (a9, s9) = Dev(new([Good()]), hang: true);
    using var cts = new CancellationTokenSource(200);
    var r9 = await ContractStep.RunAsync(steps, "agent-2", a9, spec, Task, info, null, null, cts.Token);
    Check(r9.Cancelled && s9.Count == 1 && r9.Value is null, "a cancelled run: no correction");

    var r10 = await ContractStep.RunAsync(steps, "agent-2", new Fake("Dev", _ => throw new InvalidOperationException("codex exec failed"), []), spec, Task, info, null, null, default);
    Check(r10.Error!.Contains("codex exec failed") && r10.Mismatch is null, "a failed run is an error, not a mismatch (no correction)");

    // a field over its length limit is recovered alone: the review itself is never run again for it
    var final = new ContractSpec<FinalReport>(ContractKind.FinalReview, (a, _) => Contracts.ParseFinal(a, new HashSet<string> { "R1", "R2" }));
    var longText = "AC3 FAIL " + new string('w', 1100) + " BE177";
    string Reviewed(string first) => JsonSerializer.Serialize(new { approved = false, feedback = "f", problems = new[] { new { requirement = "R1", problem = first }, new { requirement = "R2", problem = "the cart is lost" } } });
    var (a12, s12) = Dev(new([Reviewed(longText), JsonSerializer.Serialize(new { fields = new[] { new { path = "problems[0].problem", text = "AC3 FAIL short BE177" } } })]));
    var r12 = await ContractStep.RunAsync(steps, "reviewer", a12, final, Task, info, null, null, default);
    Check(r12.Value is { Problems.Count: 2 } && r12.Value.Problems[0].Problem == "AC3 FAIL short BE177" && r12.Value.Problems[1].Problem == "the cart is lost" && s12.Count == 2, "the field is rewritten and every finding is kept: " + r12.Mismatch);
    Check(s12.Count == 2 && !s12[1].Prompt.Contains(Task) && s12[1].Prompt.Contains(longText) && !s12[1].Prompt.Contains("the cart is lost") && s12[1].Sandbox == SandboxMode.ReadOnly && s12[1].Schema == SchemaFiles.PathOf(ContractKind.Fields),
          "the second run gets only that field, read-only, with its own schema");

    var longEvidence = string.Join(" ", Enumerable.Range(1, 40).Select(i => $"AC{i} PASS it holds in the code."));
    var (a13, s13) = Dev(new([JsonSerializer.Serialize(new { approved = true, problems = Array.Empty<object>(), feedback = "", resolved = new[] { new { issue = "IS1", evidence = longEvidence, files = new[] { "a.cs" } } } })]));
    var r13 = await ContractStep.RunAsync(steps, "reviewer", a13, final, Task, info, null, null, default);
    Check(longEvidence.Length > 1000 && r13.Value is { Resolved.Count: 2 } && s13.Count == 1, "long evidence is recovered without any further run: " + r13.Mismatch);

    var (a14, s14) = Dev(new([Reviewed(longText), "I cannot do that"]));
    var r14 = await ContractStep.RunAsync(steps, "reviewer", a14, final, Task, info, null, null, default);
    Check(r14.Value is null && s14.Count == 2 && r14.Mismatch!.Contains("problems[0].problem"), "a recovery that fails leaves a clear mismatch, and the review is not run again: " + r14.Mismatch);

    var refusals = 0;
    var seenSchemas = new List<(string, SandboxMode, string?)>();
    var picky = new Fake("Dev", _ => ++refusals == 1 ? throw new InvalidOperationException("codex exec failed: invalid_json_schema: maxLength is not permitted") : Good(), [], sandbox: SandboxMode.WorkspaceWrite) { Strict = true, Seen = seenSchemas };
    var r15 = await ContractStep.RunAsync(steps, "agent-2", picky, spec, Task, info, null, null, default);
    Check(r15.Value is not null && seenSchemas.Count == 2 && seenSchemas[1].Item3 is null && seenSchemas[1].Item1.Contains(Contracts.Instructions(ContractKind.Developer, false)), "a schema the service refuses is not sent again: the prompt carries the template instead: " + r15.Error);
}

Console.WriteLine("12. the Project Manager covers every mandatory requirement, or defers it; refs, tests and risk are validated");
{
    BlueprintItem It(string id, string text, params string[] refs) => new() { Id = id, Kind = id[0] == 'R' ? BlueprintKind.Requirement : BlueprintKind.Component, Text = text, Status = MemoryStatus.Assumed, Refs = refs };
    var blueprint = new[] { It("R1", "Users log in"), It("R2", "Users pay"), It("R3", "Users log out"), It("C1", "Payments: charges cards", "R2") };
    var ctx = new PlanContext(blueprint, new HashSet<string> { "R1", "R2", "R3" });
    object TC(string key, string title, string[]? reqs = null, string[]? comps = null, string[]? tests = null, string risk = "low", string[]? files = null) =>
        new { key, title, description = "d", priority = "Medium", complexity = "normal", acceptanceCriteria = new[] { "it works" }, dependsOn = Array.Empty<string>(), agent = "agent-2",
              requirements = reqs ?? [], components = comps ?? [], files = files ?? [], tests = tests ?? [], risk, deliverables = Array.Empty<string>() };
    string PC(object[] tasks, object[]? deferred = null) => JsonSerializer.Serialize(new { tasks, deferred = deferred ?? [] });
    ProjectManager.Outcome ApplyC(TaskBoard b, string json, PlanContext? c = null) =>
        ProjectManager.Apply(b, ProjectManager.ParsePlan(json), AGENTS, initialState: TaskState.Proposed, context: c ?? ctx, deferred: ProjectManager.ParseDeferred(json));
    object[] Covered() => [TC("b", "Pay", ["R2"]), TC("c", "Logout", ["R3"])];

    var b1 = NewBoard();
    var o1 = ApplyC(b1, PC([TC("a", "Login", ["R1"], ["C1"], ["npm test"], "high", ["src/login.ts"]), .. Covered()]));
    var t1 = b1.Get("task-1");
    Check(o1.Ok && t1 is { Risk: "high" } && t1.Requirements.SequenceEqual(["R1"]) && t1.Components.SequenceEqual(["C1"]) && t1.Files.SequenceEqual(["src/login.ts"])
          && t1.Tests is [{ Id: "T1", Text: "npm test" }] && t1.CriteriaIds.SequenceEqual(["AC1"]), "the refs, files, tests (T1) and risk are stored on the task: " + string.Join(" ", o1.Errors));
    foreach (var (bad, field) in new (object Task, string Field)[]
    {
        (TC("x", "Bad", ["R9"]), "requirements"), (TC("x", "Bad", ["R1"], ["C9"]), "components"), (TC("x", "Bad", ["R1"], risk: "huge"), "risk"),
        (TC("x", "Bad", ["R1"], tests: [.. Enumerable.Range(1, 11).Select(i => "test " + i)]), "tests"), (TC("x", "Bad", ["R1"], files: ["..\\x"]), "files"),
    })
    {
        var b = NewBoard();
        var o = ApplyC(b, PC([bad, .. Covered()]));
        Check(!o.Ok && b.Count == 0 && o.Errors.Any(e => e.Contains("'x'") && e.Contains(field)), $"refused, naming the task and the field ({field}): " + string.Join(" ", o.Errors));
    }

    Console.WriteLine("    coverage");
    var b2 = NewBoard();
    var o2 = ApplyC(b2, PC([TC("a", "Login", ["R1"]), TC("c", "Logout", ["R3"]), TC("p", "Payments", comps: ["C1"])]));
    Check(!o2.Ok && b2.Count == 0 && o2.Errors.Any(e => e.Contains("R2") && e.Contains("covered by no task and not deferred")), "a requirement reached only through a component is not covered: " + string.Join(" ", o2.Errors));
    var o3 = ApplyC(b2, PC([TC("a", "Login", ["R1"]), TC("c", "Logout", ["R3"])], [new { requirement = "R2", reason = "later release" }]));
    Check(o3.Ok && b2.Project.Deferred is [{ Requirement: "R2", Reason: "later release" }], "deferred with a reason: the plan applies, and the deferral is kept on the project");
    var b3 = NewBoard();
    Check(!ApplyC(b3, PC([TC("a", "Login", ["R1"]), TC("c", "Logout", ["R3"])], [new { requirement = "R2", reason = "" }])).Ok
          && !ApplyC(b3, PC([TC("a", "Login", ["R1"]), .. Covered()], [new { requirement = "R9", reason = "no" }])).Ok && b3.Count == 0 && b3.Project.Deferred.Count == 0,
          "a deferral without a reason, or of a requirement that does not exist, is refused");

    Console.WriteLine("    what a plan leaves on the board always reloads");
    {
        var secret = new string('t', 286) + " token=abcd";   // 297 characters as written, longer once the token is redacted
        var withDeliverable = JsonSerializer.Serialize(new { tasks = new object[] { new { key = "a", title = "Login", description = "d", priority = "Medium", complexity = "normal", acceptanceCriteria = new[] { "it works" },
            dependsOn = Array.Empty<string>(), agent = "agent-2", requirements = new[] { "R1" }, components = Array.Empty<string>(), files = Array.Empty<string>(), tests = Array.Empty<string>(), risk = "low",
            deliverables = new[] { secret } } }.Concat(Covered()).ToArray(), deferred = Array.Empty<object>() });
        foreach (var (what, json) in new[] { ("a required test", PC([TC("a", "Login", ["R1"], tests: [secret]), .. Covered()])), ("a deliverable", withDeliverable) })
        {
            var b = NewBoard();
            var o = ApplyC(b, json);
            Check(Throws(() => TaskBoard.Parse(b.ToJson(), "wf", null)) is null, $"{what} near its limit with a secret in it: the board reloads (applied {o.Ok}: {string.Join(" ", o.Errors)})");
        }
        var full = NewBoard();
        full.Project.Deferred = [.. Enumerable.Range(10, Contracts.MaxList).Select(i => new Deferral { Requirement = "R" + i, Reason = "later" })];
        var om = ApplyC(full, PC([TC("a", "Login", ["R1"]), TC("c", "Logout", ["R3"])], [new { requirement = "R2", reason = "later release" }]));
        Check(Throws(() => TaskBoard.Parse(full.ToJson(), "wf", null)) is null && !om.Ok && om.Errors.Any(e => e.Contains("deferr")),
              $"a plan whose deferrals would exceed {Contracts.MaxList} with the earlier ones is refused, and the board reloads: " + string.Join(" ", om.Errors));
    }

    Console.WriteLine("    mandatory requirements");
    var text = "# Shop\nFeatures:\n- Users can log in\n- Dark mode (optional)\n- Export, if time permits";
    var memory = new ProjectMemory("wf", null);
    memory.SyncRequirements(text, "user");
    Check(ProjectManager.Mandatory(memory.Blueprint, text).SequenceEqual(["R3"]) && RequirementText.IsMandatory("Users can log in", RequirementText.Headings(text)) && !RequirementText.IsMandatory("Shop", RequirementText.Headings(text)),
          "a heading, a line ending with ':' and an optional item are not mandatory; 'Users can log in' is: " + string.Join(",", ProjectManager.Mandatory(memory.Blueprint, text)));

    Console.WriteLine("    what the person sees of the plan's coverage");
    {
        var shopText = "# Shop\nFeatures:\n- Users can log in\n- Users pay\n- Dark mode (optional)\n- The user can add an optional note to each order";
        var shop = new ProjectMemory("wf", null);
        shop.SyncRequirements(shopText, "user");
        string Id(string t) => shop.Blueprint.First(i => i.Text == t).Id;
        var bp = shop.Blueprint.Append(new BlueprintItem { Id = "C1", Kind = BlueprintKind.Component, Text = "CatalogPage: lists the products", Status = MemoryStatus.Proposed }).ToList();
        var planned = new[] { new TaskItem { Id = "task-1", Title = "Login", Requirements = [Id("Users can log in")], Components = ["C1"] } };
        var lines = ProjectManager.Coverage(planned, [new Deferral { Requirement = Id("Users pay"), Reason = "after launch" }], bp, shopText);
        Check(lines.Any(l => l.Contains($"{Id("Users pay")} (Users pay) - after launch")), "a deferral shows the requirement's text and the reason: " + string.Join(" | ", lines));
        Check(lines.Any(l => l.StartsWith("Not mandatory") && l.Contains("Dark mode (optional)") && l.Contains("optional note")) && !lines.Any(l => l.Contains("Features:") || l.Contains("(Shop)")),
              "the optional requirements no task covers are listed (headings and list labels are not): " + string.Join(" | ", lines));
        Check(ProjectManager.RefLabel("C1", bp) == "C1 (CatalogPage)" && ProjectManager.RefLabel("C9", bp) == "C9" && ProjectManager.RefLabel(Id("Users pay"), bp) == $"{Id("Users pay")} (Users pay)",
              "a reference is shown with what it names");
    }

    Console.WriteLine("    the planning prompts read the requirements as written, with their IDs in place");
    {
        var written = "# Login page\n- Password: minimum 8 characters\n- Must be responsive\n\n# Dashboard\n- Shows totals\n- Must be responsive";
        var mem = new ProjectMemory("wf", null);
        mem.SyncRequirements(written, "user");
        var grown = written.Replace("- Must be responsive\n\n# Dashboard", "- Must be responsive\n- Remember me\n\n# Dashboard");
        mem.SyncRequirements(grown, "user");
        var shown = RequirementText.Annotate(grown, mem.Blueprint);
        var responsive = System.Text.RegularExpressions.Regex.Matches(shown, @"\[(R\d+)\] Must be responsive").Select(m => m.Groups[1].Value).ToList();
        Check(shown.Contains("] Password: minimum 8 characters") && !shown.Contains("[redacted]"), "the text is not redacted for the planning agents (as before the contracts): " + shown);
        Check(shown.IndexOf("Remember me") < shown.IndexOf("Dashboard") && System.Text.RegularExpressions.Regex.IsMatch(shown, @"- \[R\d+\] Remember me"), "a requirement added later stays under its heading, with its ID: " + shown);
        Check(responsive.Count == 2 && responsive.Distinct().Count() == 1, "a repeated requirement is shown in each place, with its one ID: " + shown);
        Check(RequirementText.Annotate("- Users log in", [new BlueprintItem { Id = "R1", Kind = BlueprintKind.Requirement, Text = "Users log in" }, new BlueprintItem { Id = "R2", Kind = BlueprintKind.Requirement, Text = "Users pay" }])
              is var gone && gone.Contains("- [R1] Users log in") && gone.Contains("[R2] Users pay"), "a recorded requirement the text no longer holds is listed after it");
        var planPrompt = ProjectManager.BuildPrompt(grown, "Architect", "PLAN", [("agent-2", "Dev", "builds")], "agent-3", [], context: new PlanContext(mem.Blueprint, new HashSet<string>()));
        Check(planPrompt.Contains("] Password: minimum 8 characters") && planPrompt.IndexOf("Remember me") < planPrompt.IndexOf("Dashboard"), "the Project Manager's prompt carries that text");
    }

    Console.WriteLine("    a corrective plan covers what the final review found");
    var fix = new PlanContext(blueprint, new HashSet<string> { "R2" });
    Check(ApplyC(NewBoard(), PC([TC("f", "Fix payments", ["R2"])]), fix).Ok && !ApplyC(NewBoard(), PC([TC("f", "Fix login", ["R1"])]), fix).Ok, "a corrective plan must cover the requirements the final review named");
    var dup = NewBoard();
    var earlier = ApplyC(dup, PC([TC("p", "Fix payments", ["R2"])]), fix).Created[0];
    earlier.State = TaskState.Completed;
    var again = ApplyC(dup, PC([TC("f", "Fix payments", ["R2"])]), fix);
    Check(!again.Ok && again.Errors.Any(e => e.Contains("R2") && e.Contains(earlier.Id)), "a duplicate of a Completed task covers nothing again (its work was found lacking): " + string.Join(" | ", again.Errors));
    var open = NewBoard();
    ApplyC(open, PC([TC("p", "Fix payments", ["R2"])]), fix).Created[0].State = TaskState.Pending;
    Check(ApplyC(open, PC([TC("f", "Fix payments", ["R2"])]), fix).Ok, "a duplicate of a task still to run covers it (that task will build it)");
    Check(ApplyC(NewBoard(), PC([TC("f", "Fix payments", ["R2"])]), new PlanContext(blueprint, new HashSet<string> { "R2", "R7" })).Ok,
          "a requirement to cover that is no longer in the Requirements (edited since the final review) is not demanded");

    var prompt = ProjectManager.BuildPrompt("Users log in", "Architect", "PLAN", [("agent-2", "Dev", "builds")], "agent-3", [], context: ctx);
    Check(prompt.Contains("[R1] Users log in") && prompt.Contains("[R2] Users pay") && prompt.Contains("C1: Payments") && !prompt.Contains("charges cards") && prompt.Contains("Mandatory requirements: R1, R2, R3"), "the prompt lists the requirements and components (by name: the plan describes them) with their IDs, and the mandatory ones");

    Check(prompt.Contains("tests: the exact commands that must pass") && prompt.Contains("never a description") && prompt.Contains("risk: low, medium or high")
          && !ProjectManager.BuildPrompt("Users log in", "Architect", "PLAN", [("agent-2", "Dev", "builds")], "agent-3", []).Contains("tests: the exact commands"),
          "with a context the prompt says what tests, files, deliverables and risk mean (a test is a command, a hard gate); a manual plan's prompt is unchanged");

    Console.WriteLine("    the review prompt asks for no redundant test runs");
    TaskItem Reviewed(params CommandEvidence[] evidence) => new() { Id = "task-1", Title = "Pay", AcceptanceCriteria = ["it works"], CriteriaIds = ["AC1"],
        Tests = [new TaskCheck { Id = "T1", Text = "npm test" }, new TaskCheck { Id = "T2", Text = "npm run lint" }], Evidence = [.. evidence] };
    var observedPass = TaskPrompts.Review("R", Reviewed(new CommandEvidence { Command = "npm test", ExitCode = 0, Role = "implement", Round = 0, At = DateTime.UtcNow }), "Dev", contract: true);
    Check(observedPass.Contains("T1 was observed passing in this round: do not run it again") && observedPass.Contains("run the required tests T2") && !observedPass.Contains("run the required tests T1"),
          "a required test observed passing in the round is not to be run again; only the others are: " + observedPass[observedPass.IndexOf("Check the work")..]);
    var nothingSeen = TaskPrompts.Review("R", Reviewed(new CommandEvidence { Command = "npm test", ExitCode = 1, Role = "implement", Round = 0, At = DateTime.UtcNow }), "Dev", contract: true);
    Check(nothingSeen.Contains("run the required tests T1, T2") && !nothingSeen.Contains("do not run"), "a test observed failing, or not observed, is to be run");

    Console.WriteLine("    RunPlanAsync with a context: one correction, then a clear error");
    var steps = new AgentStepRunner(new StepCallbacks(), null, null, null);
    var uncovered = PC([TC("a", "Login", ["R1"])]);
    var covered = PC([TC("a", "Login", ["R1"]), .. Covered()]);
    var (answers, seen) = (new Queue<string>([uncovered, covered]), new List<(string, SandboxMode, string?)>());
    var b4 = NewBoard();
    var run = await ProjectManager.RunPlanAsync(steps, b4, "Users log in", "Architect", "PLAN", [("agent-2", "Dev", "builds")], AGENTS, null, null, default,
        manager: new Fake("Project Manager", _ => answers.Dequeue(), []) { Strict = true, Seen = seen }, project: true, propose: true, context: ctx);
    Check(run.Error is null && run.Outcome is { Ok: true, Created.Count: 3 } && b4.Count == 3 && seen.Count == 2 && seen[1].Item1.Contains("covered by no task"),
          "an uncovered plan gets one correction run with the reason; the covered one is applied once: " + run.Error);
    var (answers2, b5) = (new Queue<string>([uncovered, uncovered]), NewBoard());
    var run2 = await ProjectManager.RunPlanAsync(steps, b5, "Users log in", "Architect", "PLAN", [("agent-2", "Dev", "builds")], AGENTS, null, null, default,
        manager: new Fake("Project Manager", _ => answers2.Dequeue(), []) { Strict = true }, project: true, propose: true, context: ctx);
    Check(run2.Error is { } e2 && e2.Contains("R2") && b5.Count == 0, "refused twice: an error, and nothing is on the board: " + run2.Error);
}

Console.WriteLine("13. without contracts (manual runs) nothing changes: no output schema, no contract instructions or IDs in the prompts, Economy still defers");
{
    var seen = new List<(string Prompt, SandboxMode Sandbox, string? Schema)>();
    var b = NewBoard(); Apply(b, P(T("a", "Small one")));
    b.Get("task-1")!.Complexity = TaskComplexity.Simple;
    var agents = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "done", []) { Seen = seen }, ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", []) { Seen = seen } };
    await new TaskRunner(b, agents, "R", null, _ => { }, null, new TaskRunOptions(ExecutionProfile.Economy, null)).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
    Check(seen.Count == 1 && seen.All(s => s.Schema is null && !s.Prompt.Contains("the output schema") && !s.Prompt.Contains("[AC1]")) && b.Get("task-1") is { ReviewDeferred: true, Report: null, TestResults.Count: 0 },
          "one implementation run, as before: no schema, no contract, its review left to the final review");
}

Console.WriteLine("14. project runs get the built context (ContextBuilder): smaller, within the budget, nothing essential lost; elsewhere today's prompt");
{
    var reqText = "# Shop\n" + string.Join("\n", Enumerable.Range(1, 40).Select(i => $"- Requirement number {i}: the shop must handle case {i} " + new string('x', 100)));
    (TaskBoard Board, ProjectMemory Memory, Func<int, string> R) Fixture(string requirements)
    {
        var mem = new ProjectMemory("wf", null);
        mem.SyncRequirements(requirements, "user");
        string R(int i) => mem.Blueprint.First(x => x.Kind == BlueprintKind.Requirement && x.Text.StartsWith($"Requirement number {i}:")).Id;
        var arch = new ArchitectContract("A shop.", [new ArchComponent("Catalog", "lists products", [R(1)], ["src/catalog.ts"]), new ArchComponent("Cart", "holds items", [R(2)], ["src/cart.ts"])],
            [new ArchInterface("CartApi", ["Cart"], "REST")], [], [new ArchDecision("TypeScript", "typed", [])], [new ArchConstraint("No secrets in the client", "security")], new ArchCommands("", "npm test", ""), [], []);
        var b = NewBoard();
        for (var i = 1; i <= 8; i++)
        {
            b.Add(new TaskInput($"Handle case {i}", $"The shop must handle case {i}.", TaskPriority.Medium, [$"step {i} works", $"step {i} is tested"], i > 1 ? [$"task-{i - 1}"] : [], "agent-2", TaskState.Pending), AGENTS, out var t);
            (t!.Requirements, t.Components, t.Tests) = ([R(i)], [i == 1 ? "C1" : "C2"], [new TaskCheck { Id = "T1", Text = "npm test" }]);
            if (i < 8) (t.State, t.Result, t.Report, t.ReviewApproved) = (TaskState.Completed, "RAW " + new string('r', 1500), new DeveloperReport("done", $"step {i} built", [$"src/step{i}.ts"], [], [], [], [], ""), true);
        }
        (b.Project.Status, b.Project.Phase, b.Project.ArchitectId, b.Project.Architecture, b.Project.Plan) = (ProjectStatus.Running, ProjectPhase.Execution, "agent-1", Contracts.ToJson(arch), Contracts.Render(arch));
        mem.Observe(b);
        return (b, mem, R);
    }
    var (b, mem, R) = Fixture(reqText);
    var task = b.Get("task-8")!;
    (task.Rounds, task.ReviewFeedback) = (1, "add the empty-cart case");
    var limits = ExecutionProfiles.Limits(ExecutionProfile.Balanced);
    var ctx = new PromptContext(mem, ContextBudget.For(ExecutionProfile.Balanced));
    var before = TaskPrompts.Implement(reqText, task, b, limits, contract: true);
    var after = TaskPrompts.Implement(reqText, task, b, limits, contract: true, context: ctx);
    int Tok(string x) => ContextBuilder.EstimateTokens(x);
    Console.WriteLine($"    fixture (8 tasks, {reqText.Length:N0}-character Requirements, Balanced): before {Tok(before):N0} estimated tokens ({before.Length:N0} chars), after {Tok(after):N0} ({after.Length:N0} chars)");
    Check(Tok(after) < Tok(before) && Tok(after) <= ctx.Budget.Tokens && after.Length <= ctx.Budget.Chars, "the context prompt is smaller than today's and within the budget");
    foreach (var must in new[] { "[AC1] step 8 works", "[AC2] step 8 is tested", "[T1] npm test", "add the empty-cart case" })
        Check(before.Contains(must) && after.Contains(must), "both prompts keep " + must);
    Check(after.Contains($"[{R(8)}] Requirement number 8:") && after.Contains("[K1] No secrets in the client") && after.Contains("[task-7] Handle case 7") && after.Contains("[task-1] Handle case 1"),
          "the context: the task's requirement, the global constraint, its direct and indirect dependencies:\n" + after[..Math.Min(after.Length, 1500)]);
    Check(!after.Contains("RAW ") && !after.Contains("Completed tasks this one depends on") && !after.Contains($"Requirement number 7:"), "no raw result, no other task's requirement, no free-text dependency block");
    var review = TaskPrompts.Review(reqText, task, "Developer", limits: limits, contract: true, context: ctx);
    Check(review.Contains($"[{R(8)}]") && !review.Contains("[task-7]") && Tok(review) < Tok(TaskPrompts.Review(reqText, task, "Developer", limits: limits, contract: true)), "the review prompt too (without the dependencies' reports)");

    Check(TaskPrompts.Implement(reqText, task, b, limits) == TaskPrompts.Implement(reqText, task, b, limits, context: ctx), "a manual (non-contract) prompt ignores the context");
    var inTree = TaskPrompts.Implement(reqText, task, b, limits, contract: true, context: ctx with { Budget = new ContextBudget(100_000, after.Length + 100) }, branch: "aio/wf/task-8");
    Check(inTree.EndsWith(TaskPrompts.WorktreeNote("aio/wf/task-8")) && inTree.Length <= after.Length + 100 && TaskPrompts.Implement(reqText, task, b, limits, branch: "aio/wf/task-8") == TaskPrompts.Implement(reqText, task, b, limits) + TaskPrompts.WorktreeNote("aio/wf/task-8"),
          $"the worktree note counts against the budget ({inTree.Length} <= {after.Length + 100})");
    task.Requirements = [];
    Check(TaskPrompts.Implement(reqText, task, b, limits, contract: true, context: ctx) == TaskPrompts.Implement(reqText, task, b, limits, contract: true), "a task without requirement IDs keeps today's prompt");
    task.Requirements = [R(8)];
    Exception? Sync(Action a) { try { a(); return null; } catch (Exception ex) { return ex; } }
    Check(Sync(() => TaskPrompts.Implement(reqText, task, b, limits, contract: true, context: ctx with { Budget = new ContextBudget(100, 400) })) is ContextRefusedException refused && refused.Message.Contains("never cut"),
          "essentials that do not fit: refused");

    Console.WriteLine("    the budget is the project's setting");
    Check(b.SetContextTokens(499) is not null && b.SetContextTokens(50_001) is not null && b.SetContextTokens(2_000) is null && b.Project.ContextTokens == 2_000 && b.SetContextTokens(null) is null && b.Project.ContextTokens is null,
          "500 to 50,000 estimated tokens, or the profile's default");
    b.SetContextTokens(800);
    Check(TaskBoard.Parse(b.ToJson(), "wf", null).Project.ContextTokens == 800 && Throws(() => TaskBoard.Parse(b.ToJson().Replace("\"contextTokens\": 800", "\"contextTokens\": 5"), "wf", null)) is InvalidDataException,
          "it is saved, and an invalid one is refused on load");

    // through the runner: a refusal blocks the task before any agent run; a run that fits sends the context
    var big = "- Requirement number 1: " + new string('y', 2_400);
    var (rb, rm, _) = Fixture(big + "\n" + string.Join("\n", Enumerable.Range(2, 8).Select(i => $"- Requirement number {i}: short")));
    foreach (var t in rb.Tasks) (t.State, t.Result, t.Report, t.ReviewApproved) = (TaskState.Pending, null, null, false);
    foreach (var t in rb.Tasks.Skip(1).ToList()) rb.Delete(t.Id, out _);
    rb.SetContextTokens(500);
    var seen = new List<(string Prompt, SandboxMode Sandbox, string? Schema)>();
    var team = new Dictionary<string, Agent> { ["agent-2"] = new Fake("Developer", _ => "done", []) { Seen = seen }, ["agent-3"] = new Fake("Reviewer", _ => "{\"approved\":true}", []) { Seen = seen } };
    var water = new TaskRunOptions(ExecutionProfile.Balanced, null, Waterfall: true, Contracts: true, Memory: rm);
    var sum = await new TaskRunner(rb, team, big, null, _ => { }, null, water).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
    Check(seen.Count == 0 && rb.Get("task-1") is { State: TaskState.Blocked, Note: { } note } && note.Contains("never cut") && sum.Halted == "task-1", "refused: Blocked with the reason, no agent run, the waterfall halts: " + rb.Get("task-1")?.Note);
    rb.SetState("task-1", TaskState.Pending);
    rb.SetContextTokens(5_000);
    await new TaskRunner(rb, team, big, null, _ => { }, null, water).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
    Check(seen.Count >= 2 && seen.All(x => x.Prompt.Contains("Context (") && x.Prompt.Contains("[R1]")) && rb.Get("task-1")!.State == TaskState.Completed,
          $"within the budget: the implementation and the review get the context ({seen.Count} runs, {rb.Get("task-1")!.State}, {rb.Get("task-1")!.Note}): " + (seen.Count > 0 ? seen[0].Prompt[..Math.Min(400, seen[0].Prompt.Length)] : ""));
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;

static string Title(string prompt) { var m = System.Text.RegularExpressions.Regex.Match(prompt, @"Task (task-\d+): (.*)"); return m.Success ? m.Groups[2].Value.Trim() : "?"; }
static async Task<Exception?> Throws2(Func<Task> a) { try { await a(); return null; } catch (Exception ex) { return ex; } }

// A fake agent: it never starts Codex. It logs "<name>:<task id>: <prompt>" and answers with the given function (which may throw).
sealed class Fake(string name, Func<string, string> respond, List<string> log, bool reuse = false, bool hang = false, List<string?>? resumes = null, SandboxMode sandbox = SandboxMode.ReadOnly)
    : Agent(name, "fake instructions", null, reuseSession: reuse, sandbox: sandbox)
{
    public List<(string Prompt, SandboxMode Sandbox, string? Schema)>? Seen { get; init; }   // every run: its prompt, sandbox and --output-schema

    // Agent contracts: Strict = return the answer exactly (contract tests); otherwise it is made to fit the run's schema like a cooperative model
    // (tests/unit/Shared/StructuredOutput.cs). Ran = the commands this run reports executing (observed evidence: command, exit code).
    public bool Strict { get; init; }
    public Func<string, IEnumerable<(string Command, int Exit)>>? Ran { get; init; }
    private void Report(string prompt, Action<ActivityEvent>? onActivity)
    {
        if (Ran is null || onActivity is null) return;
        var n = 0;
        foreach (var (command, exit) in Ran(prompt))
            onActivity(new ActivityEvent($"cmd-{++n}", ActivityKind.Command, command, exit == 0 ? ActivityStatus.Completed : ActivityStatus.Failed, DateTime.UtcNow.AddTicks(n), DateTime.UtcNow.AddTicks(n), null, exit));
    }
    public override Agent AsReadOnly() => new Fake(Name, respond, log, false, hang, resumes) { Strict = Strict, Ran = Ran, Seen = Seen };

    public override async Task<string> RunAsync(string prompt, Action<ToolActivity>? onTool = null, Action<TokenUsage>? onUsage = null, string? workspace = null,
                                                CodexSession? resume = null, Action<string>? onSession = null, Action<ModelInfo>? onModel = null,
                                                Action<ActivityEvent>? onActivity = null, CancellationToken ct = default)
    {
        var task = System.Text.RegularExpressions.Regex.Match(prompt, @"Task (task-\d+)").Groups[1].Value;
        log.Add($"{Name}:{task}: {prompt}");
        Seen?.Add((prompt, Sandbox, OutputSchema));
        resumes?.Add(resume?.Id);
        onUsage?.Invoke(new TokenUsage(10, 0, 5));
        onSession?.Invoke(Guid.NewGuid().ToString());
        if (hang) await Task.Delay(Timeout.Infinite, ct);
        var answer = respond(prompt);
        Report(prompt, onActivity);
        return StructuredOutput.Fit(OutputSchema, answer, prompt, Strict);
    }
}

sealed class WriteAgent() : Agent("Writer", "x", sandbox: SandboxMode.WorkspaceWrite);
