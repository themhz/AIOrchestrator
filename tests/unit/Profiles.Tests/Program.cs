// Tests of the token economy of autonomous projects (ExecutionProfiles): reasoning efforts per profile, role, complexity and correction round; the focused prompts
// (relevant requirements, short dependency summaries, complete acceptance criteria and feedback); review-only tasks; deferred reviews; tokens and cost per task and
// phase. Fake agents only: no Codex, no network, no files. Run: dotnet run --project tests/unit/Profiles.Tests
using System.Text.Json;

Environment.SetEnvironmentVariable("AIORCHESTRATOR_TASKS", Path.Combine(Path.GetTempPath(), "aio-profiles-" + Guid.NewGuid().ToString("N")[..8], "tasks"));   // the app's data (the contracts' schema files) goes to a temp folder: a test never touches the real one
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
Exception? Throws(Action a) { try { a(); return null; } catch (Exception ex) { return ex; } }

IReadOnlyList<ModelOption> Models = [new ModelOption("m1", "M1", true, ["low", "medium", "high", "xhigh"]), new ModelOption("m2", "M2", false, ["medium", "high"])];

Console.WriteLine("1. reasoning effort: low for simple work, higher only where it is needed");
{
    string T(ExecutionProfile p, string role, TaskComplexity c = TaskComplexity.Normal, int r = 0) => ExecutionProfiles.Target(p, role, c, r);
    Check(T(ExecutionProfile.Economy, "implement", TaskComplexity.Simple) == "low" && T(ExecutionProfile.Economy, "implement", TaskComplexity.Complex) == "medium" && T(ExecutionProfile.Economy, "review") == "low"
          && T(ExecutionProfile.Economy, "architect") == "medium" && T(ExecutionProfile.Economy, "final-review") == "medium", "Economy: low for simple work and reviews, medium for complex work, the Architect and the final review");
    Check(T(ExecutionProfile.Balanced, "implement", TaskComplexity.Simple) == "low" && T(ExecutionProfile.Balanced, "implement") == "medium" && T(ExecutionProfile.Balanced, "implement", TaskComplexity.Complex) == "high"
          && T(ExecutionProfile.Balanced, "review") == "medium" && T(ExecutionProfile.Balanced, "architect") == "high" && T(ExecutionProfile.Balanced, "final-review") == "high", "Balanced: the effort follows the complexity; high for the Architect and the final review");
    Check(T(ExecutionProfile.Quality, "implement", TaskComplexity.Simple) == "medium" && T(ExecutionProfile.Quality, "implement") == "high" && T(ExecutionProfile.Quality, "review") == "high" && T(ExecutionProfile.Quality, "final-review") == "high", "Quality: high everywhere (medium only for simple work)");
    Check(T(ExecutionProfile.Economy, "implement", TaskComplexity.Simple, 1) == "medium" && T(ExecutionProfile.Economy, "implement", TaskComplexity.Simple, 2) == "high" && T(ExecutionProfile.Economy, "implement", TaskComplexity.Simple, 9) == "high"
          && T(ExecutionProfile.Quality, "implement", TaskComplexity.Complex, 5) == "xhigh", "a correction gets one step more per round, at most two steps");
    Check(ExecutionProfiles.Snap("low", ["medium", "high"]) == "medium" && ExecutionProfiles.Snap("xhigh", ["low", "medium", "high"]) == "high" && ExecutionProfiles.Snap("medium", ["low", "high"]) == "low"
          && ExecutionProfiles.Snap("high", ["turbo"]) is null && ExecutionProfiles.Snap("low", []) is null, "the effort is matched to what the model offers (the nearest, the lower on a tie); unknown names are never guessed");
    var withModel = new Agent("Dev", "x", null, sandbox: SandboxMode.WorkspaceWrite, model: "m1", reasoningEffort: "high");
    var adjusted = ExecutionProfiles.ForRole(withModel, ExecutionProfile.Economy, "implement", Models, TaskComplexity.Simple);
    Check(adjusted.ReasoningEffort == "low" && adjusted.Model == "m1" && adjusted.Sandbox == SandboxMode.WorkspaceWrite && adjusted.Instructions == "x" && withModel.ReasoningEffort == "high", "an agent with a model gets the profile's effort; everything else (sandbox, instructions, model) stays and the node is not changed");
    Check(ExecutionProfiles.ForRole(new Agent("D", "x", model: "m2"), ExecutionProfile.Economy, "implement", Models, TaskComplexity.Simple).ReasoningEffort == "medium", "a model without 'low' gets its lowest effort instead");
    var noModel = new Agent("D", "x");
    Check(ReferenceEquals(ExecutionProfiles.ForRole(noModel, ExecutionProfile.Economy, "implement", Models), noModel), "an agent on Codex's Default keeps its configuration (an effort needs a model)");
    Check(ReferenceEquals(ExecutionProfiles.ForRole(withModel, ExecutionProfile.Economy, "implement", null), withModel) && ReferenceEquals(ExecutionProfiles.ForRole(new Agent("D", "x", model: "unknown"), ExecutionProfile.Economy, "implement", Models).ReasoningEffort, null),
          "without the model list (or for a model Codex does not list) nothing is changed");
    var ro = withModel.AsReadOnly();
    Check(ExecutionProfiles.ForRole(ro, ExecutionProfile.Quality, "final-review", Models) is { Sandbox: SandboxMode.ReadOnly, ReasoningEffort: "high" }, "the read-only copy (Architect, final review) stays read-only with its effort");
}

Console.WriteLine("2. prompts: only what the task needs, nothing it needs left out");
{
    var paragraphs = new List<string> { "OVERVIEW: a shop application with a catalogue, a basket and a checkout." };
    for (var i = 0; i < 40; i++) paragraphs.Add($"Section {i}: the warehouse inventory synchronisation runs nightly and reconciles stock numbers {new string('x', 80)}.");
    paragraphs.Insert(20, "CHECKOUT: the checkout must accept card payments, show a receipt and send a confirmation email to the customer.");
    var requirements = string.Join("\n\n", paragraphs);
    var task = new TaskItem { Id = "task-2", Title = "Build the checkout", Description = "Card payments and the receipt", Priority = TaskPriority.High, AcceptanceCriteria = ["accepts card payments", "shows a receipt", "sends a confirmation email"], Dependencies = ["task-1"], Rounds = 0 };
    var excerpt = ExecutionProfiles.Excerpt(requirements, $"{task.Title}\n{task.Description}\n{string.Join("\n", task.AcceptanceCriteria)}", 1_500);
    Check(requirements.Length > 5_000 && excerpt.Length < 1_800, $"long requirements are cut for the task ({requirements.Length} -> {excerpt.Length} characters)");
    Check(excerpt.StartsWith("OVERVIEW") && excerpt.Contains("CHECKOUT: the checkout must accept card payments") && excerpt.Contains("shortened to the parts that concern this task"), "the overview and the paragraph about the task are kept, and the note says it was shortened");
    Check(ExecutionProfiles.Excerpt("short requirements", "x", 1_500) == "short requirements", "short requirements are given as they are");
    Check(ExecutionProfiles.Excerpt(requirements, "checkout card receipt", 1_500) == ExecutionProfiles.Excerpt(requirements, "checkout card receipt", 1_500), "the same task always gets the same text");

    var board = new TaskBoard("wf", null);
    board.Add(new TaskInput("Build the catalogue", "", TaskPriority.Medium, ["lists products"], [], "agent-2", TaskState.Pending), null, out var dep);
    dep!.Result = string.Join("\n", Enumerable.Range(1, 200).Select(i => $"line {i} of a very long report about the catalogue"));
    task.Dependencies = [dep.Id];
    var limits = ExecutionProfiles.Limits(ExecutionProfile.Economy);
    var full = TaskPrompts.Implement(requirements, task, board);
    var lean = TaskPrompts.Implement(requirements, task, board, limits);
    Check(lean.Length < full.Length / 3, $"the Economy prompt is much smaller ({full.Length} -> {lean.Length} characters)");
    Check(task.AcceptanceCriteria.All(c => lean.Contains("- " + c)) && lean.Contains("Task task-2: Build the checkout") && lean.Contains("Priority: High"), "every acceptance criterion, the task and its priority are always there");
    Check(lean.Contains("- task-1: Build the catalogue") && lean.Contains("(shortened)") && !lean.Contains("line 150 of"), "a dependency's result is a short summary, not the whole report");
    Check(lean.Contains("at most 80 words"), "the agent is asked for a short report");
    Check(full.Contains(requirements) && !full.Contains("at most"), "without a profile (manual Task Board runs) the prompt is exactly as before");
    task.Rounds = 1; task.ReviewFeedback = "the receipt is missing the VAT line " + new string('!', 2000); task.Result = new string('r', 10_000);
    var correction = TaskPrompts.Implement(requirements, task, board, limits);
    Check(correction.Contains(task.ReviewFeedback) && correction.Contains("Your previous result:") && !correction.Contains(new string('r', 2_000)), "a correction gets the COMPLETE reviewer feedback and a short version of its previous result");
    var review = TaskPrompts.Review(requirements, task, "Dev", limits: limits);
    Check(task.AcceptanceCriteria.All(c => review.Contains("- " + c)) && review.Contains("shortened to the parts") && review.Contains("at most 80 words") && !review.Contains(new string('r', 5_000)), "the review prompt: all criteria, the relevant requirements, the result cut, short feedback asked");
    Check(ExecutionProfiles.Limits(ExecutionProfile.Economy).Requirements < ExecutionProfiles.Limits(ExecutionProfile.Balanced).Requirements && ExecutionProfiles.Limits(ExecutionProfile.Balanced).Requirements < ExecutionProfiles.Limits(ExecutionProfile.Quality).Requirements
          && ExecutionProfiles.Limits(ExecutionProfile.Economy).PlanWords < ExecutionProfiles.Limits(ExecutionProfile.Quality).PlanWords, "Economy < Balanced < Quality in every size");
    Check(ProjectDirector.ArchitectPrompt("R", ["Dev"], 300).Contains("at most 300 words"), "the Architect is asked for a concise plan");
}

Console.WriteLine("3. no review-only tasks in a project; complexity from the Project Manager");
{
    Check(new[] { "Review the code", "Final review", "Code review of the API", "QA pass", "Quality assurance of the release", "Sign-off", "Verify everything", "Check all the work", "Project review" }.All(t => ExecutionProfiles.IsReviewOnly(t, "")),
          "review / QA / sign-off tasks are recognised");
    Check(new[] { "Write tests for the login", "Add unit tests", "Implement the review screen", "Review and fix the parser", "Test the checkout end to end", "Build the API", "Fix the review comments" }.All(t => !ExecutionProfiles.IsReviewOnly(t, "")),
          "tasks that write, fix, build or test something are never dropped");
    Check(!ExecutionProfiles.IsReviewOnly("Verify the payment flow", "write tests that cover the payment flow") && !ExecutionProfiles.IsReviewOnly("QA", "Add tests for every endpoint"), "a 'review' whose description writes tests is kept");
    var ids = new HashSet<string> { "agent-2", "agent-4" };
    string Plan(params object[] t) => JsonSerializer.Serialize(new { tasks = t });
    object T(string key, string title, string[]? deps = null, string complexity = "") => new { key, title, description = "d", priority = "Medium", complexity, acceptanceCriteria = new[] { "works" }, dependsOn = deps ?? [], agent = "agent-2" };
    var plan = Plan(T("a", "Build the model", complexity: "simple"), T("b", "Build the views", complexity: "COMPLEX"), T("r", "Final code review", ["a", "b"]), T("s", "Ship the release notes", ["r"]));
    var project = new TaskBoard("wf", null);
    var o = ProjectManager.Apply(project, ProjectManager.ParsePlan(plan), ids, dropReviewOnly: true);
    Check(o.Ok && project.Count == 3 && project.Tasks.All(t => t.Title != "Final code review") && o.Skipped.Any(s => s.Contains("review only")), "in a project the review-only task is left out (and reported)");
    var ship = project.Tasks.Single(t => t.Title == "Ship the release notes");
    Check(ship.Dependencies.OrderBy(d => d).SequenceEqual(project.Tasks.Where(t => t.Title.StartsWith("Build")).Select(t => t.Id).OrderBy(d => d)), "the task that depended on it now depends on what it depended on (nothing is lost from the order)");
    Check(project.Tasks.Single(t => t.Title == "Build the model").Complexity == TaskComplexity.Simple && project.Tasks.Single(t => t.Title == "Build the views").Complexity == TaskComplexity.Complex && ship.Complexity == TaskComplexity.Normal, "complexity is read (any case) and defaults to normal");
    var manual = new TaskBoard("wf", null);
    Check(ProjectManager.Apply(manual, ProjectManager.ParsePlan(plan), ids).Ok && manual.Count == 4, "the manual 'Generate tasks' keeps every task (it has no final review)");
    Check(!ProjectManager.Apply(new TaskBoard("wf", null), ProjectManager.ParsePlan(Plan(T("a", "x", complexity: "huge"))), ids).Ok, "an unknown complexity refuses the plan (all or nothing)");
    var pmPrompt = ProjectManager.BuildPrompt("R", null, null, [("agent-2", "Dev", "d")], null, [], project: true);
    Check(pmPrompt.Contains("Do NOT create tasks that only review") && pmPrompt.Contains("write or run tests are welcome") && !ProjectManager.BuildPrompt("R", null, null, [], null, []).Contains("Do NOT create"), "the Project Manager is told so in a project only");
    Check(ProjectManager.Instructions.Contains("\"complexity\"") && ProjectManager.Instructions.Contains("at most 80 words"), "its instructions ask for the complexity and short descriptions");
}

Console.WriteLine("4. tokens and cost per task and per phase");
{
    var board = new TaskBoard("wf", null);
    board.Add(new TaskInput("t", "", TaskPriority.Low, ["x"], [], "agent-2", TaskState.Pending), null, out var t);
    StepRecord S(string? task, string phase, long input, double? credits, string type = "agent") => new() { Type = type, TaskId = task, TaskPhase = phase, Status = "Completed", Usage = new TokenUsage(input, 10, 5), Cost = credits is null ? null : new RunCost("m", "low", null, credits, credits / 25, null) };
    board.AddStepUsage(S("task-1", "implement", 100, 1.5));
    Check(t!.Cost is { Runs: 1, Input: 100, Cached: 10, Output: 5, Credits: 1.5 } && board.Project.PhaseCosts.Count == 0, "a task run counts for its task; with no project running, no phase is counted");
    board.SetTeam("agent-1", ["agent-2"], "agent-3", new HashSet<string> { "agent-1", "agent-2", "agent-3" });
    board.SetState("task-1", TaskState.Completed);   // (a project only starts on a board without open tasks)
    board.BeginProject("main", "0123456789abcdef");
    board.AddStepUsage(S("task-1", "review", 50, 0.5)); board.AddStepUsage(S(null, "architect", 300, 3)); board.AddStepUsage(S(null, "architect", 200, null)); board.AddStepUsage(S(null, "architect", 1, 1, type: "integration"));
    Check(t.Cost is { Runs: 2, Input: 150, Credits: 2.0 }, "the review of the task adds to the task");
    Check(board.Project.PhaseCosts["review"] is { Runs: 1, Input: 50 } && board.Project.PhaseCosts["architect"] is { Runs: 2, Input: 500, Credits: 3, Unpriced: 1 }, "and to its phase; an unpriced run counts its tokens and is marked as not priced; non-agent steps do not count");
    var back = TaskBoard.Parse(board.ToJson(), "wf", null);
    Check(back.Get("task-1")!.Cost is { Runs: 2, Credits: 2.0 } && back.Project.PhaseCosts["architect"].Unpriced == 1 && back.Project.Profile == ExecutionProfile.Balanced, "it survives a save and load (Balanced is the default profile)");
    var json = board.ToJson();
    Check(Throws(() => TaskBoard.Parse(json.Replace("\"input\": 150", "\"input\": -5"), "wf", null)) is InvalidDataException && Throws(() => TaskBoard.Parse(json.Replace("\"architect\":", "\"evil\":"), "wf", null)) is InvalidDataException
          && Throws(() => TaskBoard.Parse(json.Replace("\"profile\": \"Balanced\"", "\"profile\": \"Cheap\""), "wf", null)) is InvalidDataException, "invalid costs, phases or profiles in a file are refused");
    board.SetProfile(ExecutionProfile.Economy);
    board.ResetProject();
    Check(board.Project.Profile == ExecutionProfile.Economy && board.Project.PhaseCosts.Count == 0, "the profile is kept by a reset; the phase costs start again");
    Check(ExecutionProfiles.DeferReview(ExecutionProfile.Economy, new TaskItem { Complexity = TaskComplexity.Simple }) && !ExecutionProfiles.DeferReview(ExecutionProfile.Economy, new TaskItem { Complexity = TaskComplexity.Simple, Rounds = 1 })
          && !ExecutionProfiles.DeferReview(ExecutionProfile.Economy, new TaskItem { Complexity = TaskComplexity.Normal }) && !ExecutionProfiles.DeferReview(ExecutionProfile.Balanced, new TaskItem { Complexity = TaskComplexity.Simple }),
          "only Economy leaves the review of a simple task (never sent back) to the final review");
}

Console.WriteLine("5. the task runner with a profile (sequential)");
{
    var log = new List<(string Agent, string? Effort, string Prompt, string? Resume)>();
    var ids = new HashSet<string> { "agent-2", "agent-3" };
    TaskBoard Board() { var b = new TaskBoard("wf", null); b.SetReviewer("agent-3", ids); return b; }
    var reviews = 0;
    Dictionary<string, Agent> Agents(Func<string> decide) => new() { ["agent-2"] = new Fake("Dev", log, () => "done", "m1", "high", reuse: true), ["agent-3"] = new Fake("Rev", log, decide, "m1", "high") };
    var b1 = Board();
    b1.Add(new TaskInput("Simple one", "", TaskPriority.Medium, ["ok"], [], "agent-2", TaskState.Pending, TaskComplexity.Simple), ids, out _);
    b1.Add(new TaskInput("Complex one", "", TaskPriority.Low, ["ok"], [], "agent-2", TaskState.Pending, TaskComplexity.Complex), ids, out _);
    var recorder = new ExecutionRecorder("wf", "R");
    var r1 = await new TaskRunner(b1, Agents(() => "{\"approved\": true}"), "R", null, _ => { }, null, new TaskRunOptions(ExecutionProfile.Economy, Models)).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask, recorder, new AgentSessions());
    Check(r1.Completed == 2 && log.Count(l => l.Agent == "Rev") == 1, "Economy: the simple task was not reviewed on its own (the final review will); the complex one was");
    Check(b1.Get("task-1")!.ReviewDeferred && b1.Get("task-1")!.State == TaskState.Completed && !b1.Get("task-2")!.ReviewDeferred, "the simple task is marked as reviewed by the final review");
    Check(log.First(l => l.Prompt.Contains("Simple one")).Effort == "low" && log.First(l => l.Agent == "Dev" && l.Prompt.Contains("Complex one")).Effort == "medium" && log.Single(l => l.Agent == "Rev").Effort == "low", "the efforts: low for the simple task, medium for the complex one, low for the review (the node says high)");
    Check(b1.Get("task-1")!.Cost is { Runs: 1 } && b1.Get("task-2")!.Cost is { Runs: 2 } && recorder.Snapshot().All(s => s.TaskId is not null), "every run is counted for its task");

    log.Clear(); reviews = 0;
    var b2 = Board();
    b2.Add(new TaskInput("Needs a correction", "", TaskPriority.Medium, ["ok"], [], "agent-2", TaskState.Pending, TaskComplexity.Simple), ids, out _);
    var r2 = await new TaskRunner(b2, Agents(() => ++reviews == 1 ? "{\"approved\": false, \"feedback\": \"redo\"}" : "{\"approved\": true}"), "R", null, _ => { }, null, new TaskRunOptions(ExecutionProfile.Balanced, Models))
        .RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask, null, new AgentSessions());
    var devRuns = log.Where(l => l.Agent == "Dev").ToList();
    Check(r2.Completed == 1 && devRuns.Count == 2 && devRuns[0].Effort == "low" && devRuns[1].Effort == "medium", "Balanced: the correction got more reasoning (low -> medium)");
    Check(devRuns[0].Resume is null && devRuns[1].Resume is null, "and a new session, because a session is only resumed with the effort it was started with");
    Check(log.Count(l => l.Agent == "Rev") == 2 && log.Where(l => l.Agent == "Rev").All(l => l.Effort == "medium"), "Balanced reviews every task (medium)");

    log.Clear();
    var b3 = Board();
    b3.Add(new TaskInput("Plain", "", TaskPriority.Medium, ["ok"], [], "agent-2", TaskState.Pending, TaskComplexity.Simple), ids, out _);
    await new TaskRunner(b3, Agents(() => "{\"approved\": true}"), "R", null, _ => { }).RunAsync((_, _, _) => Task.CompletedTask, () => Task.CompletedTask);
    Check(log.All(l => l.Effort == "high") && log.Count == 2 && !b3.Get("task-1")!.ReviewDeferred && log[0].Prompt.Contains("Requirements:\nR") && !log[0].Prompt.Contains("at most"), "without a profile (the manual Task Board) nothing changes: the agents' own effort, full prompts, every task reviewed");
}

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;

sealed class Fake(string name, List<(string Agent, string? Effort, string Prompt, string? Resume)> log, Func<string> answer, string? model = null, string? effort = null, bool reuse = false)
    : Agent(name, "fake", null, reuseSession: reuse, model: model, reasoningEffort: effort)
{
    public override Agent WithReasoningEffort(string? e) => new Fake(Name, log, answer, Model, e, ReuseSession);
    public override Agent AsReadOnly() => new Fake(Name, log, answer, Model, ReasoningEffort, false);
    public override Task<string> RunAsync(string prompt, Action<ToolActivity>? onTool = null, Action<TokenUsage>? onUsage = null, string? workspace = null,
                                          CodexSession? resume = null, Action<string>? onSession = null, Action<ModelInfo>? onModel = null,
                                          Action<ActivityEvent>? onActivity = null, CancellationToken ct = default)
    {
        log.Add((Name, ReasoningEffort, prompt, resume?.Id));
        onUsage?.Invoke(new TokenUsage(100, 0, 10));
        onSession?.Invoke(Guid.NewGuid().ToString());
        return Task.FromResult(StructuredOutput.Fit(OutputSchema, answer(), prompt));
    }
}
