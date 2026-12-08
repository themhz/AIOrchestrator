// Tests of Phase 7 (the Live Dashboard's snapshot): the lifecycle ring and its active stage, what a task IS (Completed / Verified / Accepted / Outdated / At risk), the iteration, the layers of the
// dependency graph, the cost rows (every credit counted once), the Blueprint / memory / evidence / change rows, empty and large projects. Pure: no agents, no AI. Run: dotnet run --project tests/unit/Dashboard.Tests
using System.Diagnostics;
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
var temp = Path.Combine(Path.GetTempPath(), "aio-dash-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
string Fresh(string name) { var d = Path.Combine(temp, name + Guid.NewGuid().ToString("N")[..4]); Directory.CreateDirectory(d); return d; }

// A finished project: catalog <- cart <- checkout (a chain), and unrelated docs. Every task is Completed and approved by the Reviewer; each has a cost.
(TaskBoard Board, ProjectMemory Memory, string Folder) Finished()
{
    var folder = Fresh("ws");
    var b = new TaskBoard("wf", folder);
    b.Project.DeveloperIds = ["agent-1"];
    (string Title, string[] Reqs, string[] Comps, string[] Files, string[] Deps, string[] Tests)[] spec =
    [
        ("Catalog page", ["R1"], ["C1"], ["src/catalog.cs"], [], ["catalog lists items"]),
        ("Cart", ["R2"], ["C2"], ["src/cart.cs"], ["task-1"], ["cart adds an item", "cart removes an item"]),
        ("Checkout", ["R3"], ["C3"], ["src/checkout.cs"], ["task-2"], []),
        ("Docs", ["R4"], ["C4"], ["docs/readme.md"], [], []),
    ];
    foreach (var s in spec)
    {
        b.Add(new TaskInput(s.Title, "d", TaskPriority.Medium, ["works"], s.Deps, "agent-1", TaskState.Pending), new HashSet<string> { "agent-1" }, out var t);
        t!.State = TaskState.Completed; t.ReviewApproved = true; t.CompletedAt = DateTime.UtcNow;
        (t.Requirements, t.Components, t.Files) = ([.. s.Reqs], [.. s.Comps], [.. s.Files]);
        t.Tests = [.. s.Tests.Select((x, i) => new TaskCheck { Id = "T" + (i + 1), Text = x })];
        t.Report = new DeveloperReport("done", "built", s.Files, [], [], [], [], "");
        t.Cost = new TaskCost { Credits = 1, Input = 100, Cached = 10, Output = 20, Runs = 2 };
    }
    (b.Project.Status, b.Project.Phase, b.Project.Plan) = (ProjectStatus.Completed, ProjectPhase.Done, "plan");
    b.Project.PhaseCosts = new() { ["architect"] = new TaskCost { Credits = 0.5, Input = 50, Runs = 1 }, ["plan"] = new TaskCost { Credits = 0.25, Input = 25, Runs = 1 }, ["final-review"] = new TaskCost { Credits = 0.25, Input = 25, Runs = 1, Unpriced = 1 },
        ["implement"] = new TaskCost { Credits = 3, Runs = 4 }, ["review"] = new TaskCost { Credits = 1, Runs = 4 } };
    var m = new ProjectMemory("wf", folder);
    m.SyncRequirements("- Users browse the catalog\n- Users add to the cart\n- Users pay at checkout\n- Docs exist", "user");
    m.Observe(b);
    return (b, m, folder);
}
Intervention Report(string text, ChangeKind kind = ChangeKind.Bug) => new() { Id = "I1", Kind = kind == ChangeKind.Bug ? InterventionKind.Bug : InterventionKind.Change, Text = text };
DashboardModel Build(TaskBoard b, ProjectMemory? m, IReadOnlyList<AgentLive>? agents = null) => DashboardModel.Build(b, m, null, null, agents);
void Fix(TaskBoard b, TaskItem fix, bool testsPass = true, params string[] files)
{
    fix.State = TaskState.Completed; fix.ReviewApproved = true;
    fix.Report = new DeveloperReport("done", "fixed", files, [], [], [], [], "");
    fix.TestResults = [.. fix.Tests.Select(t => new TaskTestResult { Id = t.Id, Text = t.Text, Reported = testsPass ? "passed" : "failed", ObservedExit = testsPass ? 0 : 1 })];
    fix.Cost = new TaskCost { Credits = 2, Input = 200, Runs = 2 };
    b.Project.Status = ProjectStatus.Running;
}

Console.WriteLine("1. a finished project");
{
    var (b, m, _) = Finished();
    var d = Build(b, m);
    Check(d.Active is null && d.Ring.Count == 6 && d.Ring.Take(5).All(s => s.State == StageState.Done) && d.Ring[5] is { Stage: Stage.Change, State: StageState.Idle }, "every stage is Done, the Change stage is available, nothing is active: " + string.Join(",", d.Ring.Select(s => s.State)));
    Check(d.Iteration == 1 && d.Iterations.Count == 1 && d.Iterations[0].Status == "Completed" && d.Total == 4 && d.VerifiedCount == 4 && d.Percent == 100 && d.StatusText == "Completed", "one iteration, 4 of 4 verified, 100%");
    Check(d.Tasks.All(t => t.Standing == Standing.Verified) && d.Task("task-2")!.Why.Contains("Reviewer"), "every task is Verified");
    Check(d.Task("task-1")!.Layer == 0 && d.Task("task-2")!.Layer == 1 && d.Task("task-3")!.Layer == 2 && d.Task("task-4")!.Layer == 0 && d.Task("task-2")!.Dependents.SequenceEqual(["task-3"]) && d.Task("task-2")!.Dependencies.SequenceEqual(["task-1"]), "layers follow the longest dependency path; dependents are listed");
    Check(d.Task("task-2")!.Tests.Count == 2 && d.Task("task-2")!.Criteria.Count == 1 && d.Task("task-2")!.Summary == "built" && d.Blueprint.Count == 4 && d.Revisions.Count >= 1 && d.Memory.Count > 0 && d.BlueprintRevision == m.Revisions.Count, "task detail, Blueprint, revisions and memory entries are carried");
    var noMemory = Build(b, null);
    Check(noMemory.VerifiedCount == 4 && noMemory.Blueprint.Count == 0, "without a readable memory the tasks are still shown (approved by the Reviewer)");
}

Console.WriteLine("2. the active stage follows the real phase");
{
    var (b, m, _) = Finished();
    Stage? Of(ProjectStatus s, ProjectPhase p, Action<TaskBoard>? tweak = null) { (b.Project.Status, b.Project.Phase) = (s, p); tweak?.Invoke(b); return Build(b, m).Active; }
    var idle = new TaskBoard("wf2", Fresh("ws2"));
    Check(Build(idle, null).Active is null && Build(idle, null).Ring.All(s => s.State is StageState.Waiting or StageState.Idle) && Build(idle, null).StatusText == "Not started", "a project that has not started: nothing is active");
    Check(Of(ProjectStatus.Running, ProjectPhase.Architect) == Stage.Architecture && Build(b, m).Ring[1].State == StageState.Current && Build(b, m).Ring[0].State == StageState.Done, "Architect: Architecture is the current stage, Requirements is Done");
    Check(Of(ProjectStatus.AwaitingApproval, ProjectPhase.PlanApproval) == Stage.Plan && Build(b, m).Ring[2].State == StageState.NeedsYou, "the plan waits for you: Plan needs you");
    Check(Of(ProjectStatus.Running, ProjectPhase.Execution, x => x.Get("task-4")!.State = TaskState.InProgress) == Stage.Execute && Build(b, m).Agents.Count == 0, "a task in progress: Execute");
    Check(Of(ProjectStatus.Running, ProjectPhase.Execution, x => x.Get("task-4")!.State = TaskState.InReview) == Stage.Verify, "only reviews running: Verify");
    Check(Of(ProjectStatus.Running, ProjectPhase.FinalReview, x => x.Get("task-4")!.State = TaskState.Completed) == Stage.Verify && Build(b, m).Ring[3].State == StageState.Done, "final review: Verify, Execute is Done");
    Check(Of(ProjectStatus.NeedsAttention, ProjectPhase.Execution) == Stage.Execute && Build(b, m).Ring[3].State == StageState.NeedsYou, "needs attention: the stage that needs you");
    var live = Build(b, m, [new("agent-1", "Developer", true, "editing src/cart.cs", DateTime.UtcNow), new("agent-9", "Reviewer", false, null, null)]);
    Check(live.Agents.Count == 2 && live.Agents[1].Running == false, "idle agents are listed as idle");
    b.Get("task-2")!.State = TaskState.InProgress;
    var live2 = Build(b, m, [new("agent-1", "Developer", true, "editing src/cart.cs", DateTime.UtcNow)]);
    Check(live2.Agents[0].TaskId == "task-2" && live2.Agents[0].Activity == "editing src/cart.cs" && live2.Task("task-2")!.Standing == Standing.Active && live2.Task("task-3")!.Standing == Standing.Verified, "a running agent is shown on the task it works on");
}

Console.WriteLine("3. Completed, Verified, Accepted, Outdated and At risk are told apart");
{
    var (b, m, _) = Finished();
    b.Get("task-4")!.ReviewApproved = false;
    Check(Build(b, m).Task("task-4")!.Standing == Standing.Completed && Build(b, m).CompletedCount == 4 && Build(b, m).VerifiedCount == 3, "done but not approved by the Reviewer: Completed (not Verified)");
    b.Get("task-4")!.ReviewApproved = true;

    // a reported bug: planned (waits for you), then approved
    var (c, _) = ChangeFlow.Analyse(b, m, null, Report("cart bug (R2)"));
    var planned = Build(b, m);
    Check(planned.Active == Stage.Change && planned.Ring[5].State == StageState.NeedsYou && planned.Task("task-3")!.Standing == Standing.AtRisk && planned.Task("task-2")!.Standing == Standing.Verified && planned.Changes[0].Status == ChangeStatus.Planned && planned.Iteration == 1,
          "a planned change waits for you: the Change stage needs you, the dependent is At risk, nothing is touched yet, still iteration 1");
    ChangeFlow.Approve(b, m, null, c!.Id, "you");
    var approved = Build(b, m);
    Check(approved.Task("task-2")!.Standing == Standing.Outdated && approved.Task("task-2")!.Why.Contains("CH1") && approved.Task("task-3")!.Standing == Standing.AtRisk && approved.Task("task-1")!.Standing == Standing.Verified
          && approved.Task("task-5")!.Standing == Standing.Pending && approved.Task("task-5")!.Corrective && approved.Iteration == 2 && approved.Iterations[1].Status == "In progress" && approved.Ring[5].State == StageState.Open && approved.Active == Stage.Execute,
          "approved: the touched task is Outdated, the dependent At risk, the rest Verified; iteration 2; the fix is being built: Execute is current, Change is Open");

    // the fix did not re-verify the touched task, and the person accepted it
    var fix = b.Get(c.Corrective[0])!;
    Fix(b, fix, false, "src/cart.cs");
    ChangeFlow.Establish(b);
    Check(ChangeFlow.AcceptUnverified(b, "CH1") is null, "(accepted without full re-verification)");
    var accepted = Build(b, m);
    Check(accepted.Task("task-2")!.Standing == Standing.Accepted && accepted.Task("task-2")!.Why.Contains("without full re-verification") && accepted.Task("task-3")!.Standing == Standing.Verified && accepted.Changes[0].Status == ChangeStatus.Accepted,
          "Accepted is its own state, distinct from Verified and Outdated: " + accepted.Task("task-2")!.Standing + " / task-3 " + accepted.Task("task-3")!.Standing);
    Check(accepted.Count(Standing.Verified) == accepted.VerifiedCount && accepted.VerifiedCount < accepted.Total, "accepted tasks are not counted as verified");
}

Console.WriteLine("4. cost: every credit is counted once");
{
    var (b, m, _) = Finished();
    var (c, _) = ChangeFlow.Analyse(b, m, null, Report("bug in the catalog and the cart (R1) (R2)"));
    ChangeFlow.Approve(b, m, null, c!.Id, "you");
    Check(c.Direct.SequenceEqual(["task-1", "task-2"]) && c.Corrective.Count == 1, "(one corrective task fixes two tasks)");
    var fix = b.Get(c.Corrective[0])!;
    Fix(b, fix, true, "src/cart.cs");
    var d = Build(b, m);
    var all = b.Tasks.Sum(t => t.Cost?.Credits ?? 0);
    Check(Math.Abs(d.Cost.TaskCredits - all) < 1e-9 && Math.Abs(d.Cost.TaskCredits - 6) < 1e-9 && d.Cost.Rows.All(r => r.TaskId != fix.Id), "the rows add up to the sum of every task's cost (6), and the corrective task has no row of its own");
    var r1 = d.Cost.Rows.First(r => r.TaskId == "task-1"); var r2 = d.Cost.Rows.First(r => r.TaskId == "task-2");
    Check(Math.Abs(r1.Credits - 2) < 1e-9 && Math.Abs(r2.Credits - 2) < 1e-9 && r1.Includes.SequenceEqual([fix.Id]) && r2.Includes.SequenceEqual([fix.Id]) && r1.Runs + r2.Runs == 4 + 2, "its 2 credits are split between the two tasks it fixed (1 each), counted once; its runs once: " + r1.Credits + "/" + r2.Credits);
    Check(Math.Abs(d.Cost.OverheadCredits - 1.0) < 1e-9 && Math.Abs(d.Cost.TotalCredits - 7.0) < 1e-9 && d.Cost.OverheadTokens == 100 && d.Cost.Unpriced == 1, "overhead = architect + plan + final review only (the task phases are not counted twice): total " + d.Cost.TotalCredits);
    Check(d.Cost.Verified == 1 && d.Cost.PerVerified is { } pv && Math.Abs(pv - 6) < 1e-9 && d.Cost.PerVerifiedWithOverhead is { } pvo && Math.Abs(pvo - 7) < 1e-9, "cost per verified task: everything spent on tasks / verified tasks (only task-4 is Verified now; the rework is part of the price): " + d.Cost.PerVerified);
    Check(Math.Abs(d.Cost.UnverifiedCredits - d.Cost.Rows.Where(r => !r.Verified).Sum(r => r.Credits)) < 1e-9 && d.Cost.UnverifiedCredits > 0, "spend on tasks that are not verified is shown, not hidden");

    // a second cycle that touches the first corrective task as well: the cost follows to the end
    fix.State = TaskState.Completed;
    m.Observe(b);
    b.Project.Status = ProjectStatus.Completed;
    var (c2, _) = ChangeFlow.Analyse(b, m, null, Report("cart again (R2)"));
    ChangeFlow.Approve(b, m, null, c2!.Id, "you");
    var fix2 = b.Get(c2.Corrective[0])!;
    Fix(b, fix2, true, "src/cart.cs");
    var d2 = Build(b, m);
    Check(Math.Abs(d2.Cost.TaskCredits - b.Tasks.Sum(t => t.Cost?.Credits ?? 0)) < 1e-9 && d2.Cost.Rows.All(r => r.TaskId is not null && b.Get(r.TaskId) is not null) && d2.Cost.Rows.Count(r => r.TaskId == fix.Id || r.TaskId == fix2.Id) == 0,
          $"after a second cycle nothing is counted twice or lost ({d2.Cost.TaskCredits} of {b.Tasks.Sum(t => t.Cost?.Credits ?? 0)}), and no corrective task is a row of its own");
    Check(d2.Cost.Rows.All(r => double.IsFinite(r.Credits)), "no NaN");
}

Console.WriteLine("5. empty, damaged and large projects");
{
    var b = new TaskBoard("empty", Fresh("ws"));
    var d = Build(b, null);
    Check(d.Total == 0 && d.Percent == 0 && d.Cost.PerVerified is null && d.Cost.PerVerifiedWithOverhead is null && d.Cost.Rows.Count == 0 && d.Tasks.Count == 0 && d.Changes.Count == 0 && d.Iteration == 1, "no tasks, no memory, no costs: it renders, nothing is invented (no per-task cost when nothing is verified)");
    // unknown cost stays unknown
    var (f, fm, _) = Finished();
    f.Get("task-1")!.Cost = new TaskCost { Credits = 0, Runs = 2, Unpriced = 2, Input = 5 };
    var du = Build(f, fm);
    Check(du.Cost.Rows.First(r => r.TaskId == "task-1") is { Unpriced: 2 } && du.Cost.Unpriced >= 2, "runs whose cost could not be estimated are counted as unpriced");
    // large: a chain of 200 tasks
    var big = new TaskBoard("big", Fresh("wsb"));
    big.Project.DeveloperIds = ["agent-1"];
    for (var i = 1; i <= 200; i++)
    {
        big.Add(new TaskInput("Task " + i, "d", TaskPriority.Low, ["works"], i == 1 ? [] : ["task-" + (i - 1)], "agent-1", TaskState.Pending), new HashSet<string> { "agent-1" }, out var t);
        t!.State = TaskState.Completed; t.ReviewApproved = true; t.Cost = new TaskCost { Credits = 0.1, Runs = 1 };
    }
    var sw = Stopwatch.StartNew();
    var dbig = Build(big, null);
    Check(dbig.Total == 200 && dbig.Tasks[199].Layer == 199 && sw.ElapsedMilliseconds < 2000 && Math.Abs(dbig.Cost.TaskCredits - 20) < 1e-6, $"200 tasks: layered, built in {sw.ElapsedMilliseconds} ms");
}

Console.WriteLine("Browser Testing");
{
    var (b, m, folder) = Finished();
    var rec = new BrowserRecord { Id = "BE1", TaskId = "task-2", Spec = "task-2.json", Covers = ["AC1"], Outcome = "Passed", At = DateTime.UtcNow, Viewports = [new BrowserViewportRecord { Width = 1440, Passed = true, StepsDone = 2, StepsTotal = 2 }, new BrowserViewportRecord { Width = 390, Passed = true, StepsDone = 2, StepsTotal = 2 }],
        Shots = [new BrowserShotRecord { Width = 390, Name = "home", File = "BE1-390-home.png" }] };
    var bad = new BrowserRecord { Id = "BE2", TaskId = "task-3", Spec = "task-3.json", Outcome = "Failed", At = DateTime.UtcNow.AddMinutes(1), Viewports = [new BrowserViewportRecord { Width = 390, Passed = false, StepsDone = 1, StepsTotal = 2, Findings = [new BrowserFinding("overflow", "wider than the viewport")] }] };
    var infra = new BrowserRecord { Id = "BE3", TaskId = "task-4", Spec = "task-4.json", Outcome = "Infrastructure", Infra = "NotInstalled", InfraDetail = "Chromium is not installed.", At = DateTime.UtcNow.AddMinutes(2) };
    b.Project.Browser = new BrowserSettings { Enabled = true };
    var d0 = DashboardModel.Build(b, m, [], [], []);
    Check(d0.BrowserEnabled && d0.Browser.Count == 0 && d0.BrowserLive is null && d0.BrowserWaits.Count == 0, "no run yet: enabled, nothing to show");
    var d1 = DashboardModel.Build(b, m, [], [], [], [(rec, true, null), (bad, true, null), (infra, false, "freshness cannot be established")], new BrowserLive("task-2", "task-2.json", 390, "click a.nav", DateTime.UtcNow));
    Check(d1.Browser.Select(r => r.Id).SequenceEqual(["BE3", "BE2", "BE1"]), "runs are listed newest first");
    Check(d1.Browser.Single(r => r.Id == "BE2").Viewports[0].Findings.Single() == "overflow: wider than the viewport" && d1.Browser.Single(r => r.Id == "BE2").Outcome == "Failed", "an application defect shows its findings");
    Check(d1.Browser.Single(r => r.Id == "BE3").Infra == "NotInstalled" && d1.Browser.Single(r => r.Id == "BE3").Detail == "Chromium is not installed.", "an environment failure is labelled as such and keeps its detail (it is not an application defect)");
    Check(d1.Browser.Single(r => r.Id == "BE1").Shots.Single().File == "BE1-390-home.png" && d1.Browser.Single(r => r.Id == "BE1").Holds, "a passed run lists its screenshots and says it still holds");
    Check(d1.BrowserLive is { TaskId: "task-2", Width: 390 } && d1.BrowserLive.Step == "click a.nav", "the live browser activity is shown");
    b.Get("task-3")!.State = TaskState.InReview; b.Get("task-3")!.Result = "r"; b.HoldForBrowser("task-3", "Browser verification of task-3 could not run (NotInstalled). Install browser.");
    var d2 = DashboardModel.Build(b, m, [], [], []);
    Check(d2.BrowserWaits is [{ TaskId: "task-3" }] && d2.Task("task-3")!.Why.Contains("test environment failed") && d2.Task("task-3")!.Standing == Standing.InReview, "a task waiting for the browser says the environment failed, and is not Verified");
    b.WaiveBrowser("task-3"); b.Get("task-3")!.State = TaskState.Completed; b.Get("task-3")!.ReviewApproved = false;
    var d3 = DashboardModel.Build(b, m, [], [], []);
    Check(d3.Task("task-3")!.Standing == Standing.Completed && d3.Task("task-3")!.Why.Contains("without browser evidence"), "a task accepted without browser evidence is Completed, never Verified, and says why");
    var old = new TaskBoard("wf", Fresh("old"));
    Check(DashboardModel.Build(old, null, [], [], []) is { BrowserEnabled: false, Browser.Count: 0 }, "a project without browser settings (every existing project) shows nothing");
}

Console.WriteLine("Repair and verification as a person reads it (Autonomous Repair, Phase 6)");
{
    var (b, m, folder) = Finished();
    Check(DashboardModel.Build(new TaskBoard("wf", folder), null, [], [], []).Report is null, "a project that has not started has no report yet");
    CodeState Code(VerificationOutcome? now) => new("p", [new CommandCheck("php artisan test", "test", now, now is null ? null : 0, "")]);
    b.SetVerifyCommands("test: php artisan test");
    RequirementProblem Found(string req, string title, string category = "defect", string severity = "high", string violates = "requirement") =>
        new(req, title + " (details).") { Title = title, Category = category, Severity = severity, Violates = violates };
    IssueRegistry.Ingest(b, [Found("R2", "The cart forgets items"), Found("R3", "Checkout charges twice"), Found("R1", "Guests or members only?", "decision"), Found("R4", "Footer spacing", severity: "low", violates: "none"), Found("R4", "Old typo")], "p", new HashSet<string>());
    var issues = b.Project.Issues;
    issues[1].Status = IssueStatus.Fixing;
    IssueRegistry.Resolve(b, issues[4], "verified");
    {
        var other = new TaskBoard("flow", b.Workspace);
        IssueRegistry.Ingest(other, [new RequirementProblem("R1", "waits for evidence")], "p", new HashSet<string>());
        other.Project.Issues[0].Status = IssueStatus.FixedUnverified;
        Check(DashboardModel.Build(other, null, [], [], []).Report?.Problems is [{ CanConfirm: true, CanDismiss: true }], "an issue nothing confirmed as fixed can be answered: Fix it or Dismiss");
    }
    (b.Project.Status, b.Project.Phase, b.Project.Message) = (ProjectStatus.NeedsAttention, ProjectPhase.FinalReview, "stopped");
    b.Project.Repair = new RepairPolicy { Enabled = true, MaxRounds = 3, MaxCredits = 120 };
    b.Project.RepairState = new RepairState { Reason = "Decision", Text = "Your decision is needed: IS3 Guests or members only?.", Rounds = [new RepairRound { Number = 1, CreditsAtStart = 1, CreditsAtEnd = 4.5, Issues = ["IS2"] }] };
    var v = DashboardModel.Build(b, m, [], [], [], code: Code(VerificationOutcome.Passed), projectBudget: "none set").Report!;
    string Limit(ProjectReport r, string css) => r.Situation.Limits.FirstOrDefault(l => l.Css == css)?.Value ?? "";
    Check(v.Problems.Select(p => p.Title).Order().SequenceEqual(["Checkout charges twice", "Guests or members only?", "The cart forgets items"]) && v.Resolved is [{ Title: "Old typo" }] && v.Known is [{ Title: "Footer spacing" }],
        "what blocks, what is resolved and what is only known are apart: " + string.Join("; ", v.Problems.Select(p => p.Title)));
    var decision = v.Problems.Single(p => p.Title == "Guests or members only?");
    Check(decision is { State: "Needs your decision", CanConfirm: true, CanDismiss: true } && v.Problems.Single(p => p.Title == "The cart forgets items") is { CanConfirm: false }, "a decision can be answered: fix it or dismiss it");
    Check(Limit(v, "dash-rounds") == "1 of 3 used, 2 left" && Limit(v, "dash-repair-cost").Contains("3.5 of 120") && Limit(v, "dash-project-budget") == "none set",
        "the rounds, what the repair cost of its limit, and the project's budget: " + Limit(v, "dash-repair-cost"));
    Check(v.Situation is { NeedsYou: true, Reason: "Decision", Headline: "Stopped: your decision is needed" }, "the headline says why you are needed: " + v.Situation.Headline);
    Check(v.Counts is { Features: 4, ProblemsOpen: 3, ProblemsResolved: 1 } && v.Areas.SelectMany(a => a.Features).Where(f => f.Id is "R1" or "R2").All(f => f.Status != FeatureStatus.Verified),
        "a feature with an open problem is not verified");
    var (b2, m2, _) = Finished();
    b2.SetVerifyCommands("test: php artisan test");
    var good = DashboardModel.Build(b2, m2, [], [], [], code: Code(VerificationOutcome.Passed)).Report!;
    var stale = DashboardModel.Build(b2, m2, [], [], [], code: Code(null)).Report!;
    Check(good.Counts.FeaturesVerified == 4 && stale.Counts.FeaturesVerified == 0, "Verified only with the app's verification of the code as it is now");
    b2.Project.PhaseCosts = new() { ["implement"] = new TaskCost { Runs = 1, Unpriced = 1 } };
    var unknown = Limit(DashboardModel.Build(b2, m2, [], [], []).Report!, "dash-total-cost");
    Check(unknown.Contains("not known") && !unknown.Contains("about 0"), "an unpriced run is 'not known', never zero: " + unknown);
    b2.Project.PhaseCosts = new() { ["implement"] = new TaskCost { Runs = 1, Credits = 0.003 } };
    var tiny = Limit(DashboardModel.Build(b2, m2, [], [], []).Report!, "dash-total-cost");
    Check(tiny == "less than 0.1 estimated credits", "a small cost is not shown as zero: " + tiny);
    Check(DashboardModel.Build(b2, m2, [], [], [], verifying: "php artisan test").Now.Contains("php artisan test"), "what is happening now includes the command the app is running");
}

Console.WriteLine("The person's answers to an issue");
{
    var (b, m, _) = Finished();
    IssueRegistry.Ingest(b, [new RequirementProblem("R1", "Guests or members only?") { Category = "decision", Severity = "high" }, new RequirementProblem("R2", "A race?") { Severity = "high" }], "p", new HashSet<string>());
    b.Project.Status = ProjectStatus.NeedsAttention;
    Check(IssueRegistry.Confirm(b, "IS1") is null && b.Project.Issues[0] is { Status: IssueStatus.Open, Category: "defect" }, "'fix it' makes a decision a defect the repair works on");
    Check(IssueRegistry.Dismiss(b, "IS2") is null && b.Project.Issues[1] is { Status: IssueStatus.Dismissed } && !b.Project.Issues[1].Blocks && IssueRegistry.Dismiss(b, "IS2") is not null, "'dismiss' closes it, once");
    b.Project.Status = ProjectStatus.Running;
    Check(IssueRegistry.Dismiss(b, "IS1") is not null && b.Project.Issues[0].Status == IssueStatus.Open, "not while the project runs");
    b.Project.Status = ProjectStatus.NeedsAttention;
    b.Project.Issues[0].Source = Issue.Verification;
    Check(IssueRegistry.Dismiss(b, "IS1")!.Contains("check"), "a failing check cannot be dismissed away");
    b.Project.Repair = new RepairPolicy { Enabled = true, MaxRounds = 1, MaxCredits = 10 };
    b.Project.RepairState = new RepairState { Reason = "RoundLimit", Text = "all used", Rounds = [new RepairRound { Number = 1, CreditsAtEnd = 0 }] };
    Check(b.AddRepairRound() is null && b.Project.Repair.MaxRounds == 2 && b.Project.RepairState is { Reason: null, Rounds.Count: 1 }, "one more round is one more, what was used stays counted");
}

try { Directory.Delete(temp, true); } catch (IOException) { }
Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
