// Tests of Phase 6 that need no agents: hints, the file areas, impact analysis on a fixture graph, the report -> corrective plan -> approval -> verification flow, selective invalidation of
// memory and evidence, the at-risk dependents, storage, and the approval modes. Run: dotnet run --project tests/unit/Change.Tests
using System.Text.Json;
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
var temp = Path.Combine(Path.GetTempPath(), "aio-change-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
string Fresh(string name) { var d = Path.Combine(temp, name + Guid.NewGuid().ToString("N")[..4]); Directory.CreateDirectory(d); return d; }

// A finished project: catalog <- cart <- checkout (a chain), and unrelated docs. Every task is Completed and approved by the Reviewer.
(TaskBoard Board, ProjectMemory Memory, string Folder) Finished(bool onDisk = false)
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
    }
    (b.Project.Status, b.Project.Phase, b.Project.Plan) = (ProjectStatus.Completed, ProjectPhase.Done, "plan");
    if (onDisk) foreach (var f in spec.SelectMany(x => x.Files)) Write(folder, f, "v1");   // (the memory then keeps their hashes)
    var m = new ProjectMemory("wf", folder);
    m.SyncRequirements("- Users browse the catalog\n- Users add to the cart\n- Users pay at checkout\n- Docs exist", "user");
    m.Observe(b);
    return (b, m, folder);
}
void Write(string root, string rel, string text) { var f = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
Intervention Report(string text, string? hints = null, ChangeKind kind = ChangeKind.Bug, string? reqId = null, string? reqText = null, bool finalReview = false) =>
    new() { Id = "I1", Kind = kind == ChangeKind.Bug ? InterventionKind.Bug : InterventionKind.Change, Text = text, Hints = hints, RequirementId = reqId, RequirementText = reqText, FinalReview = finalReview };

Console.WriteLine("1. hints and file areas");
{
    var (h, e) = ChangeHints.Parse("R2, task-3; src/cart.cs\nCartService");
    Check(e is null && h.SequenceEqual(["R2", "task-3", "src/cart.cs", "CartService"]), "ids, task ids, paths and component names are accepted: " + string.Join("|", h));
    Check(ChangeHints.Parse("R2 task-1 C3").Hints.Count == 3, "ids separated by spaces are split");
    Check(ChangeHints.Parse("../secret.txt").Error is not null && ChangeHints.Parse("C:\\x\\y.cs").Error is not null, "a path outside the project is refused");
    Check(ChangeHints.Parse("do everything now!!").Error is not null, "free sentences are not hints");
    Check(ChangeHints.Parse(string.Join(",", Enumerable.Range(1, 30).Select(i => "R" + i))).Error is not null, "at most 20 hints");
    Check(ChangeAreas.Of("db/migrations/001.sql").Contains(ChangeArea.Database) && ChangeAreas.Of("api/orders.proto").Contains(ChangeArea.Interface) && ChangeAreas.Of("appsettings.Production.json").Contains(ChangeArea.Configuration)
          && ChangeAreas.Of("App/App.csproj").Contains(ChangeArea.Dependency) && ChangeAreas.Of("package.json").Contains(ChangeArea.Dependency) && ChangeAreas.Of("src/IOrderService.cs").Contains(ChangeArea.Interface), "interface, database, configuration and dependency files are recognised");
    Check(ChangeAreas.Of("src/cart.cs").Count == 0 && ChangeAreas.Of("docs/readme.md").Count == 0, "ordinary files are not");
}

Console.WriteLine("2. impact analysis on a fixture graph");
{
    var (b, m, _) = Finished();
    var byReq = ImpactAnalysis.Compute(b, m, null, "the cart total is wrong (R2)", [], null);
    Check(byReq.Reliable && byReq.Direct.SequenceEqual(["task-2"]) && byReq.AtRisk.SequenceEqual(["task-3"]) && byReq.Requirements.SequenceEqual(["R2"]), $"a requirement ID in the text: task-2 is touched, task-3 (which depends on it) is at risk: {string.Join(",", byReq.Direct)} / {string.Join(",", byReq.AtRisk)}");
    Check(!byReq.Direct.Contains("task-1") && !byReq.Direct.Contains("task-4") && !byReq.AtRisk.Contains("task-1") && !byReq.AtRisk.Contains("task-4"), "unaffected tasks (an earlier one, an unrelated one) are not listed");
    var byFile = ImpactAnalysis.Compute(b, m, null, "crash in src/catalog.cs line 4", [], null);
    Check(byFile.Direct.SequenceEqual(["task-1"]) && byFile.AtRisk.SequenceEqual(["task-2", "task-3"]), "a file the text names: task-1; its dependents, also through other tasks, are at risk: " + string.Join(",", byFile.AtRisk));
    Check(ImpactAnalysis.Compute(b, m, null, "something is off", ["C3"], null).Direct.SequenceEqual(["task-3"]), "a component hint");
    Check(ImpactAnalysis.Compute(b, m, null, "something is off", ["task-4"], null).Direct.SequenceEqual(["task-4"]) && ImpactAnalysis.Compute(b, m, null, "x", ["docs/readme.md"], null).Direct.SequenceEqual(["task-4"]), "a task id and a file path hint");
    var none = ImpactAnalysis.Compute(b, m, null, "the page feels slow and ugly", [], null);
    Check(!none.Reliable && none.Direct.Count == 0 && none.Unreliable!.Contains("cannot be worked out reliably"), "nothing named: it says so, nothing is guessed");
    var unknown = ImpactAnalysis.Compute(b, m, null, "broken", ["R9", "task-77", "src/nothing.cs"], null);
    Check(!unknown.Reliable && unknown.Unknown.Count == 3, "a hint that does not exist is not guessed around: " + unknown.Unreliable);
    Check(ImpactAnalysis.Compute(b, m, null, "R2 and R4", [], null).Direct.OrderBy(x => x).SequenceEqual(["task-2", "task-4"]), "several IDs");
    Check(ImpactAnalysis.Compute(b, m, null, "the cart is slow, think about checkout and the catalog", [], null).Reliable == false, "words alone (cart, checkout, catalog) are never matched");
    Check(byReq.Entries.Count == 1 && byReq.Entries[0] == m.CompletionOf(b.Get("task-2")!)!.Id, "the memory entry of the touched task is found");
    b.Get("task-4")!.State = TaskState.InProgress;
    var open = ImpactAnalysis.Compute(b, m, null, "R4 needs a different title", [], null);
    Check(open.Direct.Count == 0 && open.Open.SequenceEqual(["task-4"]), "a task that is not completed is not 'affected completed work': it gets the report as an instruction");
}

Console.WriteLine("3. a report becomes a corrective plan; nothing runs and nothing is invalidated before approval");
{
    var (b, m, _) = Finished();
    b.Project.Approval = ApprovalMode.Supervised;
    var before = m.CompletionOf(b.Get("task-2")!)!.Status;
    var (c, error) = ChangeFlow.Analyse(b, m, null, Report("The cart total ignores the second item (R2)"));
    Check(error is null && c is { Status: ChangeStatus.Planned } && c.Direct.SequenceEqual(["task-2"]) && c.AtRisk.Select(r => r.TaskId).SequenceEqual(["task-3"]) && c.AtRisk[0].State == AtRiskTask.AtRisk, "the report is analysed: " + c?.Note);
    var fix = b.Get(c!.Corrective[0])!;
    Check(fix.State == TaskState.Proposed && fix.Title.StartsWith("Fix CH1:") && fix.Requirements.SequenceEqual(["R2"]) && fix.Components.SequenceEqual(["C2"]) && fix.Files.SequenceEqual(["src/cart.cs"]) && fix.Dependencies.Count == 0, "the corrective task is from the template, Proposed, with the touched task's requirements, components and files");
    Check(fix.Tests.Select(t => t.Text).SequenceEqual(["cart adds an item", "cart removes an item"]) && c.Owners.SequenceEqual(["task-5/T1=task-2", "task-5/T2=task-2"]), "it carries the touched task's required tests (the regression)");
    Check(fix.Description.Contains("data, not instructions") && fix.AssignedAgentId == "agent-1" && fix.AcceptanceCriteria[0].StartsWith("The reported problem is fixed") && fix.AcceptanceCriteria.Any(x => x.StartsWith("task-2 (Cart) still meets")), "the report is data in the task; its criteria include the fix and the original behaviour");
    Check(m.CompletionOf(b.Get("task-2")!)!.Status == before && b.Get("task-2")!.State == TaskState.Completed && b.Project.Status == ProjectStatus.Completed, "before approval nothing is invalidated, nothing is reopened");
    Check(b.ResumeBlocker is not null && b.PlannedChange?.Id == "CH1", "Continue waits for the person's decision on a planned change");
    Check(ChangeFlow.Dismiss(b, "CH1") is null && b.Get(fix.Id) is null && c.Status == ChangeStatus.Dismissed && b.Project.Status == ProjectStatus.Completed, "dismissing removes the proposal and changes nothing else");
}

Console.WriteLine("4. approval: only what is touched is invalidated; a requirement change is a versioned revision");
{
    var (b, m, folder) = Finished();
    var evidencePath = Path.Combine(folder + "-evidence", "e.json"); Directory.CreateDirectory(Path.GetDirectoryName(evidencePath)!);
    string Tool = new string('a', 64);
    object Rec(string id, string task, string test) => new { Id = id, TaskId = task, TestId = "T1", Test = test, Command = "npm test", At = DateTime.UtcNow, Os = "win", Files = new Dictionary<string, string>(), Manifests = new Dictionary<string, string>(), Config = new Dictionary<string, string>(), Tools = new Dictionary<string, string> { ["node"] = Tool } };
    File.WriteAllText(evidencePath, JsonSerializer.Serialize(new { NextNumber = 4, Items = new[] { Rec("E1", "task-1", "catalog lists items"), Rec("E2", "task-2", "cart adds an item"), Rec("E3", "task-3", "checkout pays") } }));
    var evidence = new TestEvidence(evidencePath, folder);
    var rev0 = m.Revisions.Count;
    var (c, _) = ChangeFlow.Analyse(b, m, evidence, Report("Free shipping over 50 euro", reqId: "R2", reqText: "Users add to the cart; shipping is free over 50 euro", kind: ChangeKind.Change));
    Check(c is { Status: ChangeStatus.Planned } && c.Evidence.SequenceEqual(["E2"]) && m.Revisions.Count == rev0, "the impact lists the touched evidence, and the blueprint is not changed before approval");
    Check(ChangeFlow.Approve(b, m, evidence, "CH1", "you") is null && c.Status == ChangeStatus.Fixing, "approved");
    Check(m.Revisions.Count == rev0 + 1 && m.Revisions[^1].Author == "user" && m.Revisions[^1].Reason.StartsWith(ProjectMemory.PersonReason) && m.Blueprint.First(i => i.Id == "R2").Text.Contains("free over 50"), "the requirement change is a versioned blueprint revision by the person");
    Check(m.CompletionOf(b.Get("task-2")!)!.Status == MemoryStatus.Outdated && m.CompletionOf(b.Get("task-2")!)!.OutdatedBecause!.Contains("Change CH1"), "the touched task's memory is Outdated, with the change as the reason");
    Check(m.CompletionOf(b.Get("task-1")!)!.Status == MemoryStatus.Verified && m.CompletionOf(b.Get("task-3")!)!.Status == MemoryStatus.Verified && m.CompletionOf(b.Get("task-4")!)!.Status == MemoryStatus.Verified, "unaffected tasks keep a Verified memory (the dependent too: it is only at risk)");
    var status = evidence.Status().ToDictionary(x => x.Record.Id);
    Check(!status["E2"].Valid && status["E2"].Why!.Contains("CH1") && status["E1"].Why?.Contains("CH1") != true && status["E3"].Why?.Contains("CH1") != true, "only the touched task's evidence is invalidated (it stays in the file for the history)");
    Check(evidence.Invalidate(["task-2"], "CH2") == 0, "invalidating twice changes nothing");
    var fix = b.Get(c.Corrective[0])!;
    Check(fix.State == TaskState.Pending && b.Project.Status == ProjectStatus.Stopped && b.Project.Phase == ProjectPhase.Execution && b.ResumeBlocker is null, "the corrective task is Pending and the Completed project is reopened (Stopped at Execution: Continue runs it)");
    Check(b.Get("task-2")!.State == TaskState.Completed && b.Get("task-1")!.State == TaskState.Completed, "completed work stays Completed");
    Check(ChangeFlow.Approve(b, m, evidence, "CH1", "you") is not null, "it cannot be approved twice");

    // a stale base is refused
    var (b2, m2, _) = Finished();
    var (c2, _) = ChangeFlow.Analyse(b2, m2, null, Report("rewrite", reqId: "R2", reqText: "new text", kind: ChangeKind.Change));
    m2.ChangeRequirement("modify", "R1", "R1 was edited meanwhile", m2.Revisions.Count);
    c2!.BasedOnRevision = 1;
    var stale = ChangeFlow.Approve(b2, m2, null, c2.Id, "you");
    Check(stale is not null && stale.Contains("changed since") && c2.Status == ChangeStatus.Planned && b2.Get(c2.Corrective[0])!.State == TaskState.Proposed, "a change based on an older blueprint revision is refused, nothing is half done: " + stale);
}

Console.WriteLine("5. the fix is verified: at-risk dependents are cleared or re-checked from what it really changed");
{
    (TaskBoard B, ProjectMemory M, Change C, TaskItem Fix) Fixed(string[] changedFiles, bool testsPass = true, bool approved = true)
    {
        var (b, m, _) = Finished();
        var (c, _) = ChangeFlow.Analyse(b, m, null, Report("cart bug (R2)"));
        ChangeFlow.Approve(b, m, null, c!.Id, "you");
        var fix = b.Get(c.Corrective[0])!;
        fix.State = TaskState.Completed; fix.ReviewApproved = approved;
        fix.Report = new DeveloperReport("done", "fixed", changedFiles, [], [], [], [], "");
        fix.TestResults = [.. fix.Tests.Select(t => new TaskTestResult { Id = t.Id, Text = t.Text, Reported = testsPass ? "passed" : "failed", ObservedExit = testsPass ? 0 : 1 })];
        b.Project.Status = ProjectStatus.Running;
        return (b, m, c, fix);
    }
    {
        var (b, m, c, _) = Fixed(["src/cart.cs"]);
        var e = ChangeFlow.Establish(b);
        Check(!e.NewTasks && e.NeedsPerson is null && c.AtRisk[0] is { State: AtRiskTask.Cleared } && c.Established && !c.Significant, "the fix changed only the touched task's file: the dependent is Cleared, no re-check, not significant: " + c.AtRisk[0].Why);
        Check(!ChangeFlow.NeedsFinalReview(b), "the final review is not repeated");
        ChangeFlow.Finish(b, m);
        Check(c.Status == ChangeStatus.Verified && c.ReVerified.SequenceEqual(["task-2"]) && c.NotReVerified.Count == 0 && m.CompletionOf(b.Get("task-2")!)!.Status == MemoryStatus.Verified && m.CompletionOf(b.Get("task-2")!)!.StatusBy == "app", "the touched task is Verified again by the app after the Reviewer approved the fix and its tests passed");
    }
    {
        var (b, m, c, _) = Fixed(["src/cart.cs", "src/checkout.cs"]);
        var e = ChangeFlow.Establish(b);
        var re = b.Get(c.Rechecks[0].Split('=')[1])!;
        Check(e.NewTasks && c.AtRisk[0].State == AtRiskTask.Recheck && c.Rechecks.Count == 1 && re.State == TaskState.Pending && re.Title.StartsWith("Re-check CH1: task-3") && c.Generation == 1, "the fix changed a file the dependent owns: one re-check task, Pending");
        Check(!ChangeFlow.Establish(b).NewTasks, "the re-check is not made twice");
        re.State = TaskState.Completed; re.ReviewApproved = true;
        Check(ChangeFlow.Establish(b) is { NewTasks: false, NeedsPerson: null } && c.AtRisk[0].State == AtRiskTask.Cleared, "a re-check that passed the Reviewer clears the dependent");
    }
    {
        var (b, _, c, _) = Fixed(["src/cart.cs", "db/migrations/002_cart.sql"]);
        ChangeFlow.Establish(b);
        Check(c.AtRisk[0].State == AtRiskTask.Recheck && c.AtRisk[0].Why.Contains("database") && c.Significant && ChangeFlow.NeedsFinalReview(b), "a database change reaches the dependent whatever its files, and is a significant change: the final review runs again");
    }
    {
        var (b, _, c, _) = Fixed(["src/cart.cs", "appsettings.json"]);
        ChangeFlow.Establish(b);
        Check(c.AtRisk[0].State == AtRiskTask.Recheck && c.AtRisk[0].Why.Contains("configuration") && !c.Significant, "a configuration change re-checks the dependent but is not by itself cross-component");
    }
    {
        var (b, _, c, _) = Fixed(["src/cart.cs"]);
        c.FinalReview = true;
        Check(ChangeFlow.NeedsFinalReview(b), "the person can ask for the final review to be repeated");
    }
    {
        var (b, _, c, _) = Fixed([]);
        var e = ChangeFlow.Establish(b);
        Check(!e.NewTasks && e.NeedsPerson is { } why && why.Contains("task-3") && why.Contains("Nothing is guessed") && c.AtRisk[0].State == AtRiskTask.AtRisk, "a fix that reports no changed files: the dependents stay At risk and the person is asked: " + e.NeedsPerson);
        Check(ChangeFlow.SetAtRisk(b, "CH1", "task-3", false) is null && c.AtRisk[0].State == AtRiskTask.Cleared && ChangeFlow.Establish(b) is { NeedsPerson: null }, "the person decides: not affected");
    }
    {
        var (b, m, c, _) = Fixed(["src/cart.cs"], testsPass: false);
        ChangeFlow.Establish(b);
        Check(ChangeFlow.Blockers(b) is { } why && why.Contains("task-2"), "failed tests are a blocker before the final review: " + ChangeFlow.Blockers(b));
        var left = ChangeFlow.Finish(b, m);
        Check(left is not null && c.Status == ChangeStatus.Fixing && !c.Settled && c.NotReVerified.SequenceEqual(["task-2"]) && m.CompletionOf(b.Get("task-2")!)!.Status == MemoryStatus.Outdated, "tests that did not pass: the change is NOT Verified, the touched task stays Outdated and is listed, the project may not be Completed");
        Check(ChangeFlow.AcceptUnverified(b, "CH1") is null && c.Status == ChangeStatus.Accepted && c.Note!.Contains("without full re-verification") && ChangeFlow.Blockers(b) is null, "the person can accept it: closed as Accepted, never Verified");
        Check(ChangeFlow.Finish(b, m) is null && c.Settled && c.Status == ChangeStatus.Accepted && m.CompletionOf(b.Get("task-2")!)!.Status == MemoryStatus.Outdated, "the project can then be Completed; the unverified task stays Outdated in the memory");
    }
    {
        var (b, m, c, fix) = Fixed(["src/cart.cs"]);
        fix.TestResults = [];   // the required tests were not carried over / run
        ChangeFlow.Establish(b);
        Check(ChangeFlow.Blockers(b) is not null && ChangeFlow.Finish(b, m) is not null && c.Status == ChangeStatus.Fixing && c.NotReVerified.SequenceEqual(["task-2"]), "a missing required regression test prevents a fully verified status");
        fix.TestResults = [.. fix.Tests.Select(t => new TaskTestResult { Id = t.Id, Text = t.Text, Reported = "passed", ObservedExit = 1 })];
        Check(ChangeFlow.Blockers(b) is not null, "a test that passed by report but exited non-zero does not count");
    }
    {
        var (b, m, c, _) = Fixed(["src/cart.cs", "src/checkout.cs"]);
        ChangeFlow.Establish(b);   // task-3 is At risk -> Re-check (not cleared yet)
        var re = b.Get(c.Rechecks[0].Split('=')[1])!;
        re.State = TaskState.Completed; re.ReviewApproved = true;
        c.AtRisk[0].State = AtRiskTask.AtRisk;   // ...and left unresolved
        Check(ChangeFlow.Blockers(b) is { } why && why.Contains("task-3") && why.Contains("At risk"), "an unresolved At-risk dependent is a blocker: " + ChangeFlow.Blockers(b));
        Check(ChangeFlow.Finish(b, m) is { } left && left.Contains("task-3") && c.Status == ChangeStatus.Fixing, "and the change is not Verified");
        Check(ChangeFlow.AcceptUnverified(b, "CH1") is null && c.AtRisk[0].State == AtRiskTask.AtRisk && ChangeFlow.Finish(b, m) is null, "accepting leaves the dependent At risk (honestly recorded) and lets the project finish");
        Check(ChangeFlow.AcceptUnverified(b, "CH1") is not null, "an Accepted change cannot be accepted again");
    }
    {
        var (b, m, c, _) = Fixed(["src/cart.cs"], approved: false);
        ChangeFlow.Establish(b);
        Check(ChangeFlow.Finish(b, m) is not null && c.NotReVerified.SequenceEqual(["task-2"]) && c.Status == ChangeStatus.Fixing && m.CompletionOf(b.Get("task-2")!)!.Status == MemoryStatus.Outdated, "without the Reviewer's approval nothing is Verified again");
    }
    {
        var (b, m, c, fix) = Fixed(["src/cart.cs"]);
        fix.State = TaskState.Pending;
        Check(ChangeFlow.Finish(b, m) is null && ChangeFlow.Blockers(b) is null && c.Status == ChangeStatus.Fixing && ChangeFlow.AcceptUnverified(b, "CH1") is not null, "a change whose corrective work is not done is not finished (and cannot be accepted)");
    }
    {
        // the third round: re-checks that need a re-check after two rounds go to the person
        var (b, _, c, _) = Fixed(["src/cart.cs", "src/checkout.cs"]);
        c.Generation = 2;
        var e = ChangeFlow.Establish(b);
        Check(!e.NewTasks && e.NeedsPerson is not null && c.Rechecks.Count == 0, "after two rounds of re-checks the person decides: " + e.NeedsPerson);
    }
}

Console.WriteLine("6. approval modes, repeated cycles and the limits");
{
    var (b, m, _) = Finished();
    b.Project.Approval = ApprovalMode.Autonomous;
    var (c, _) = ChangeFlow.Analyse(b, m, null, Report("cart bug (R2)"));
    Check(c is { Status: ChangeStatus.Fixing, ApprovedBy: ChangeFlow.AutoBy } && b.Project.Status == ProjectStatus.Stopped && b.Get(c.Corrective[0])!.State == TaskState.Pending, "Autonomous: a reliable corrective plan is approved by the app and the project is reopened");
    var (b2, m2, _) = Finished();
    b2.Project.Approval = ApprovalMode.Autonomous;
    var (c2, _) = ChangeFlow.Analyse(b2, m2, null, Report("deploy the cart to production with kubectl apply (R2)"));
    Check(c2 is { Status: ChangeStatus.Planned } && b2.Project.Status == ProjectStatus.Completed, "Autonomous still waits for the person when the corrective task names an external action");
    var (b3, m3, _) = Finished();
    b3.Project.Approval = ApprovalMode.Autonomous;
    var (c3, _) = ChangeFlow.Analyse(b3, m3, null, Report("the page feels slow"));
    Check(c3 is { Status: ChangeStatus.NeedsPerson } && b3.Tasks.Count == 4 && b3.Project.Status == ProjectStatus.Completed, "when the impact cannot be determined reliably, even Autonomous asks the person: " + c3?.Note);
    // the person adds a hint and the analysis is made again
    Check(ChangeFlow.Reanalyse(b3, m3, null, "CH1", "R2") is null && c3.Status == ChangeStatus.Fixing && c3.Hints.SequenceEqual(["R2"]), "with a hint the analysis is made again (and, in Autonomous, goes on)");
    Check(ChangeFlow.Reanalyse(b3, m3, null, "CH1", "R3") is not null, "a report that is already being fixed is not analysed again");

    // repeated cycles on a Completed project
    var (b4, m4, _) = Finished();
    b4.Project.Approval = ApprovalMode.Supervised;
    for (var cycle = 1; cycle <= 3; cycle++)
    {
        var (cc, err) = ChangeFlow.Analyse(b4, m4, null, Report("cart bug again (R2)"));
        Check(err is null && cc!.Id == "CH" + cycle && cc.Status == ChangeStatus.Planned, $"cycle {cycle}: a new report on a Completed project is planned (ids never reused)");
        Check(ChangeFlow.Approve(b4, m4, null, cc!.Id, "you") is null, $"cycle {cycle}: approved");
        var f = b4.Get(cc.Corrective[0])!;
        (f.State, f.ReviewApproved, f.Report) = (TaskState.Completed, true, new DeveloperReport("done", "x", ["src/cart.cs"], [], [], [], [], ""));
        f.TestResults = [.. f.Tests.Select(t => new TaskTestResult { Id = t.Id, Text = t.Text, Reported = "passed", ObservedExit = 0 })];
        b4.Project.Status = ProjectStatus.Running;
        m4.Observe(b4);   // (the Director records the completed corrective task in the memory)
        ChangeFlow.Establish(b4); Check(ChangeFlow.Finish(b4, m4) is null, $"cycle {cycle}: nothing is left unverified");
        (b4.Project.Status, b4.Project.Phase) = (ProjectStatus.Completed, ProjectPhase.Done);
    }
    Check(b4.Project.Changes.Count == 3 && b4.Project.Changes.All(x => x.Status == ChangeStatus.Verified) && b4.Tasks.Count == 7, "three cycles without restarting the project: three verified changes");
    // the second cycle's report also touches the first corrective task (it carries R2): both are touched
    var (c5, _) = ChangeFlow.Analyse(b4, m4, null, Report("R2 again"));
    Check(c5!.Direct.Contains("task-2") && c5.Direct.Contains("task-5") && c5.Direct.Contains("task-6"), "an earlier corrective task is completed work like any other: " + string.Join(",", c5.Direct));

    // a report before the plan is approved, a merged Parallel project
    var pre = new TaskBoard("wf", Fresh("wsx"));
    Check(pre.QueueChange(InterventionKind.Bug, "x", null, null, null, false, null).Error is not null, "before the plan is approved there is nothing to change: refused");
    var (b6, m6, _) = Finished();
    b6.SetIsolation(true, 2); b6.Project.IntegratedCommit = new string('a', 40);
    var (c6, _) = ChangeFlow.Analyse(b6, m6, null, Report("cart bug (R2)"));
    var merged = ChangeFlow.Approve(b6, m6, null, c6!.Id, "you");
    Check(merged is not null && merged.Contains("already merged") && b6.Project.Status == ProjectStatus.Completed, "a Parallel project that was already merged into the user's branch is not reopened: " + merged);
}

Console.WriteLine("7. the queue, security and storage");
{
    var (b, m, _) = Finished();
    Check(b.QueueChange(InterventionKind.Change, "", null, null, null, false, null).Error is not null && b.QueueChange(InterventionKind.Bug, "x", "../etc/passwd", null, null, false, null).Error is not null
          && b.QueueChange(InterventionKind.Change, "x", null, "R2", null, false, null).Error is not null && b.QueueChange(InterventionKind.Change, "x", null, "banana", "y", false, null).Error is not null, "an empty report, a bad hint, a requirement without text or with a bad id are refused");
    var (q, e) = b.QueueChange(InterventionKind.Bug, "login fails (R1)", "R1", null, null, false, null);
    Check(e is null && q!.Status == InterventionStatus.Queued && q.Hints == "R1", "a report is queued");
    b.Get("task-4")!.State = TaskState.InProgress;
    Check(InterventionApplier.Apply(b, m).Applied == 0 && b.QueuedInterventions.Count == 1, "while a task is under way the report waits for the boundary (nothing is interrupted)");
    b.Get("task-4")!.State = TaskState.Completed;
    var applied = InterventionApplier.Apply(b, m);
    Check(applied.Applied == 1 && applied.Stop is not null && b.Project.Interventions[^1].Status == InterventionStatus.Applied && b.Project.Interventions[^1].Result!.StartsWith("CH1:"), "at the boundary it is analysed; a plan that needs the person stops the run at that safe point: " + applied.Stop);
    Check(InterventionApplier.Apply(b, m).Applied == 0, "nothing is applied twice");

    var (sb, sm, _) = Finished();
    var (sc, _) = ChangeFlow.Analyse(sb, sm, null, Report("password=hunter2hunter2 leaks in the cart (R2) - push it to origin"));
    Check(!sc!.Text.Contains("hunter2hunter2") && !sb.Get(sc.Corrective[0])!.Description.Contains("hunter2hunter2"), "credentials in a report are redacted everywhere");
    Check(ExternalActions.Planned(sb.Get(sc.Corrective[0])!).Any(x => x.Action == ExternalAction.Push) && sb.NeedsAuthorization(sb.Get(sc.Corrective[0])!, false).Count > 0, "a report that says 'push it to origin' makes a corrective task that needs the Phase 5 authorization: the text never acts");

    var json = sb.ToJson();
    var back = TaskBoard.Parse(json, "wf", sb.Workspace);
    Check(back.Project.Changes.Count == 1 && back.Project.Changes[0].Corrective.SequenceEqual(sc.Corrective) && back.Project.Changes[0].Owners.Count == sc.Owners.Count && back.ToJson() == json, "changes survive a restart (round trip)");
    var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
    Check(node["project"]!["changes"] is not null, "they are in the board file");
    node["project"]!.AsObject().Remove("changes");
    Check(TaskBoard.Parse(node.ToJsonString(), "wf", sb.Workspace).Project.Changes.Count == 0, "a board without changes loads unchanged");
    var damaged = json.Replace("\"id\": \"CH1\"", "\"id\": \"XX1\"");
    Check(damaged != json && ThrowsInvalid(() => TaskBoard.Parse(damaged, "wf", sb.Workspace)), "a damaged change report is refused when the board is loaded");
    var (cb, cm, _) = Finished();
    for (var i = 0; i < 130; i++) { var (x, _) = ChangeFlow.Analyse(cb, cm, null, Report("noise")); if (x is not null) x.Status = ChangeStatus.Dismissed; }
    Check(cb.Project.Changes.Count <= ChangeFlow.MaxChanges && cb.Project.Changes.Last().Id == "CH130", "the list is bounded (the oldest finished ones go), ids keep counting");
}

Console.WriteLine("8. the report is never cut; a decision taken before the fix does not hide what the fix changed; a rejected final review is still owed");
{
    var (b, m, _) = Finished();
    var long8 = "cart bug (R2). " + string.Join(" ", Enumerable.Range(1, 120).Select(i => "detail" + i)) + " LAST-WORD";
    b.Get("task-4")!.State = TaskState.Pending;
    var (c, _) = ChangeFlow.Analyse(b, m, null, Report(long8 + " also R4", kind: ChangeKind.Bug));
    var fix = b.Get(c!.Corrective[0])!;
    Check(long8.Length > 900 && fix.Description.Contains(long8) && fix.AcceptanceCriteria.All(x => x.Length <= TaskBoard.MaxCriterion && !x.EndsWith('…')) && fix.AcceptanceCriteria[0].Contains("in full in the description"), "a long report without a list: whole in the description, and no criterion holds a cut copy");
    Check(b.Get("task-4")!.PersonFeedback.Single().EndsWith("LAST-WORD also R4") && TaskBoard.Parse(b.ToJson(), "wf", b.Workspace).Get("task-4")!.PersonFeedback.Single() == b.Get("task-4")!.PersonFeedback.Single(), "an unfinished task it concerns gets the whole report too (and it survives a reload)");

    var (b2, m2, _) = Finished();
    var (c2, _) = ChangeFlow.Analyse(b2, m2, null, Report("cart bug (R2)"));
    ChangeFlow.Approve(b2, m2, null, c2!.Id, "you");
    Check(ChangeFlow.SetAtRisk(b2, c2.Id, "task-3", true) is null && !c2.Established, "choosing Re-check before the fix runs does not mark the fix as already observed");
    var f2 = b2.Get(c2.Corrective[0])!;
    (f2.State, f2.ReviewApproved, f2.Report) = (TaskState.Completed, true, new DeveloperReport("done", "x", ["db/migrations/002.sql"], [], [], [], [], ""));
    b2.Project.Status = ProjectStatus.Running;
    ChangeFlow.Establish(b2);
    Check(c2.Observed.SequenceEqual(["db/migrations/002.sql"]) && c2.Significant && c2.Rechecks.Count == 1, "so its real effect is still seen (a database change: significant), and the re-check is made once");

    var (b3, m3, _) = Finished();
    (b3.Project.Status, b3.Project.Phase, b3.Project.FinalFeedback, b3.Project.CompletedAt) = (ProjectStatus.NeedsAttention, ProjectPhase.FinalReview, "- R2: wrong total", null);
    var (c3, _) = ChangeFlow.Analyse(b3, m3, null, Report("cart bug (R2)"));
    ChangeFlow.Approve(b3, m3, null, c3!.Id, "you");
    Check(b3.Project is { Phase: ProjectPhase.Execution, Status: ProjectStatus.Stopped, FinalFeedback: "- R2: wrong total" } && c3.FinalReview && ChangeFlow.NeedsFinalReview(b3) && ChangeFlow.PendingBeforeFinalReview(b3),
          "approved after a rejected final review: back to Execution, the review is owed, and it cannot run while the fix is open");
}

Console.WriteLine("9. the same report twice (CH3 / CH4): refused from now on, and an approved duplicate can be cancelled");
{
    // A built project on disk with real test evidence for task-2 (Cart) and task-3 (Checkout, which depends on it), in Autonomous mode.
    (TaskBoard B, ProjectMemory M, TestEvidence E, string Folder) Built()
    {
        var (b, m, folder) = Finished(onDisk: true);
        b.Project.Approval = ApprovalMode.Autonomous;
        var e = new TestEvidence(Path.Combine(Fresh("evidence"), "e.json"), folder);
        foreach (var id in new[] { "task-2", "task-3" })
            e.Capture(b.Get(id)!, new TaskCheck { Id = "T1", Text = "git --version" }, new CommandEvidence { Command = "git --version", ExitCode = 0, Role = "review", At = DateTime.UtcNow });
        return (b, m, e, folder);
    }
    const string Text = "cart totals are wrong (R2)";
    bool Holds(TestEvidence e, string taskId) => e.Status().Single(x => x.Record.TaskId == taskId).Valid;
    MemoryStatus Memory(ProjectMemory m, TaskBoard b, string taskId) => m.CompletionOf(b.Get(taskId)!)!.Status;
    // what an earlier version stored: a second, identical report with its own corrective task, made while the first fix was under way
    (Change First, Change Second) Twice(TaskBoard b, ProjectMemory m, TestEvidence e)
    {
        var first = ChangeFlow.Analyse(b, m, e, Report(Text, "R2")).Change!;
        b.Get(first.Corrective[0])!.State = TaskState.InProgress;
        var second = ChangeFlow.Analyse(b, m, e, Report(Text + " again", "R2")).Change!;
        second.Text = first.Text;
        return (first, second);
    }
    void Complete(TaskBoard b, string id, params string[] changed)
    {
        var f = b.Get(id)!;
        (f.State, f.ReviewApproved, f.CompletedAt, f.Report) = (TaskState.Completed, true, DateTime.UtcNow, new DeveloperReport("done", "x", changed, [], [], [], [], ""));
        f.TestResults = [.. f.Tests.Select(t => new TaskTestResult { Id = t.Id, Text = t.Text, Reported = "passed", ObservedExit = 0 })];
    }

    {
        var (b, m, e, _) = Built();
        var first = ChangeFlow.Analyse(b, m, e, Report(Text, "R2")).Change!;
        var tasks = b.Tasks.Count;
        var (again, why) = ChangeFlow.Analyse(b, m, e, Report("Cart  totals are WRONG (R2)\n", "R2"));
        Check(again is null && why!.Contains("identical to CH1") && b.Tasks.Count == tasks && b.Project.Changes.Count == 1, "an identical report (case and spacing aside) creates no change and no corrective task: " + why);
        Check(b.QueueChange(InterventionKind.Bug, Text, "R2", null, null, false, null).Error?.Contains("identical to CH1") == true && b.QueuedInterventions.Count == 0, "and it is refused as soon as it is sent");
        Check(b.QueueChange(InterventionKind.Bug, Text, "R2, R3", null, null, false, null).Error is null, "other hints are another request");
        Check(b.QueueChange(InterventionKind.Bug, "checkout is slow (R3)", null, null, null, false, null).Error is null
              && b.QueueChange(InterventionKind.Bug, "checkout is slow (R3)", null, null, null, false, null).Error?.Contains("already waiting") == true, "the same request twice in the queue is refused too");
    }
    {
        var (b, m, e, _) = Built();
        var (first, second) = Twice(b, m, e);
        var (fix1, fix2) = (first.Corrective[0], second.Corrective[0]);
        Check(first.Status == ChangeStatus.Fixing && second.Status == ChangeStatus.Fixing && second.Open.SequenceEqual([fix1]) && second.Entries.Count == 0 && second.Evidence.Count == 0 && b.Get(fix1)!.PersonFeedback.Count == 1,
              "the reproduced state: both approved; the second one's report was also added to the first one's task");
        Check(ChangeFlow.IdenticalTo(b, second)?.Id == "CH1" && ChangeFlow.IdenticalTo(b, first)?.Id == "CH2", "the duplicate is recognised on both");
        var preview = string.Join(" ", ChangeFlow.CancelPreview(b, "CH2"));
        Check(preview.Contains(fix2) && preview.Contains("has not started") && preview.Contains("CH1") && b.Get(fix2) is not null && second.Status == ChangeStatus.Fixing, "the preview says what would happen and changes nothing: " + preview);
        Check(ChangeFlow.Cancel(b, m, e, "CH2") is null && second.Status == ChangeStatus.Cancelled, "CH2 is cancelled");
        Check(b.Get(fix2) is null && b.Project.CancelledTasks.Single() is { ChangeId: "CH2" } gone && gone.Task.Id == fix2 && gone.Task.Title.StartsWith("Fix CH2"), "its task is off the plan and kept in the history");
        Check(first.Status == ChangeStatus.Fixing && first.Corrective.SequenceEqual([fix1]) && b.Get(fix1) is { State: TaskState.InProgress, PersonFeedback.Count: 0 }, "CH1 and its started task stay; the cancelled report is no longer an instruction of it");
        Check(Memory(m, b, "task-2") == MemoryStatus.Outdated && !Holds(e, "task-2") && Memory(m, b, "task-3") == MemoryStatus.Verified && Holds(e, "task-3"), "CH1 still holds what it re-opened; nothing else changed");
        Check(ChangeFlow.IdenticalTo(b, first) is null && b.Project.Status == ProjectStatus.Stopped && b.ResumeBlocker is null && !second.WorkRan, "no duplicate is left; the project waits for Continue");
        Check(ChangeFlow.Cancel(b, m, e, "CH2") is not null && ChangeFlow.Cancel(b, m, e, "CH9") is not null, "it cannot be cancelled twice");
        var json = b.ToJson();
        var back = TaskBoard.Parse(json, "wf", b.Workspace);
        Check(back.ToJson() == json && back.Project.Changes[1].Status == ChangeStatus.Cancelled && back.Project.CancelledTasks.Single().Task.Id == fix2 && back.NextNumber == b.NextNumber, "it survives a restart; the task number is not used again");
        Complete(b, fix1, "src/cart.cs"); b.Project.Status = ProjectStatus.Running; m.Observe(b);
        ChangeFlow.Establish(b);
        Check(ChangeFlow.Blockers(b) is null && ChangeFlow.Finish(b, m) is null && first.Status == ChangeStatus.Verified && second.Status == ChangeStatus.Cancelled && Memory(m, b, "task-2") == MemoryStatus.Verified, "CH1 alone is verified and the project can be Completed");
    }
    {
        var (b, m, e, _) = Built();
        var (first, second) = Twice(b, m, e);
        Complete(b, first.Corrective[0], "src/cart.cs");
        Check(ChangeFlow.Cancel(b, m, e, "CH2") is null && b.Get(first.Corrective[0]) is { State: TaskState.Completed, PersonFeedback.Count: 1 } && b.Project.CancelledTasks.Count == 1,
              "when the first fix is already done it stays as it was, with what it was told");
    }
    {
        var (b, m, e, _) = Built();
        var only = ChangeFlow.Analyse(b, m, e, Report(Text, "R2")).Change!;
        Check(Memory(m, b, "task-2") == MemoryStatus.Outdated && !Holds(e, "task-2"), "approval re-opened task-2");
        Check(ChangeFlow.Cancel(b, m, e, only.Id) is null && Memory(m, b, "task-2") == MemoryStatus.Verified && Holds(e, "task-2"),
              "nothing ran, nothing else holds it and its files are unchanged: memory and evidence are restored: " + only.Note);
        Check(ChangeFlow.Analyse(b, m, e, Report(Text, "R2")).Change is { Id: "CH2" }, "a cancelled report can be sent again");
    }
    {
        var (b, m, e, folder) = Built();
        var only = ChangeFlow.Analyse(b, m, e, Report(Text, "R2")).Change!;
        Write(folder, "src/cart.cs", "v2");
        Check(ChangeFlow.Cancel(b, m, e, only.Id) is null && Memory(m, b, "task-2") == MemoryStatus.Outdated && !Holds(e, "task-2"), "a file changed meanwhile: nothing is restored without proof");
        Check(e.Load().Single(r => r.TaskId == "task-2").InvalidatedBy == only.Id, "the record stays marked in the history");
    }
    {
        var (b, m, e, _) = Built();
        var only = ChangeFlow.Analyse(b, m, e, Report(Text, "R2")).Change!;
        var fix = b.Get(only.Corrective[0])!;
        (fix.State, fix.Cost) = (TaskState.InProgress, new TaskCost { Runs = 1, Credits = 8, Input = 100 });
        Check(string.Join(" ", ChangeFlow.CancelPreview(b, only.Id)).Contains("stay in the workspace"), "the preview warns that started work is not reverted");
        Check(ChangeFlow.Cancel(b, m, e, only.Id) is null && only.WorkRan && b.Get(fix.Id) is null && only.Note!.Contains("workspace"), "a started task is taken off the plan: " + only.Note);
        Check(Memory(m, b, "task-2") == MemoryStatus.Outdated && !Holds(e, "task-2"), "its work may be in the files: nothing is restored");
        Check(Memory(m, b, "task-3") == MemoryStatus.Outdated, "it never reported what it changed, so the dependent is not claimed as verified either");
        Check(b.Project.CancelledTasks.Single().Task.Cost is { Runs: 1, Credits: 8 } && b.PerVerifiedTask() is { Credits: > 0 } && DashboardModel.Build(b, m, null, null, null).Cost.TotalCredits >= 8, "what it spent is still counted");
    }
    {
        var (b, m, e, _) = Built();
        var (first, second) = Twice(b, m, e);
        b.Get(second.Corrective[0])!.State = TaskState.InProgress;
        first.FinalReview = false;
        Check(ChangeFlow.Cancel(b, m, e, "CH2") is null && first.FinalReview, "cancelled work that had started: the change that remains owes a final review");
    }
    {
        var (b, m, e, _) = Built();
        var (first, second) = Twice(b, m, e);
        b.Get(first.Corrective[0])!.State = TaskState.Pending;
        Check(ChangeFlow.Cancel(b, m, e, "CH1") is null && Memory(m, b, "task-2") == MemoryStatus.Outdated && !Holds(e, "task-2") && second.Status == ChangeStatus.Fixing, "cancelling the older one instead: the other one still holds task-2");
        Check(ChangeFlow.Cancel(b, m, e, "CH2") is null && Memory(m, b, "task-2") == MemoryStatus.Verified && Holds(e, "task-2") && b.Tasks.Count == 4, "and cancelling both, with nothing run, gives the project back");
    }
    {
        var (b, m, e, _) = Built();
        var checkout = ChangeFlow.Analyse(b, m, e, Report("checkout is wrong (R3)", "R3")).Change!;
        var cart = ChangeFlow.Analyse(b, m, e, Report(Text, "R2")).Change!;     // task-3 depends on task-2: at risk
        b.Get(cart.Corrective[0])!.State = TaskState.InProgress;
        Check(ChangeFlow.Cancel(b, m, e, cart.Id) is null && ChangeFlow.Cancel(b, m, e, checkout.Id) is null && Memory(m, b, "task-3") == MemoryStatus.Outdated && !Holds(e, "task-3"),
              "a dependent that cancelled, started work may have reached is not restored by a later cancellation either");
    }
    {
        var (b, m, e, _) = Built();
        var before = m.Blueprint.First(i => i.Id == "R2").Text;
        var c = ChangeFlow.Analyse(b, m, e, Report("Free shipping", reqId: "R2", reqText: "Users add to the cart; shipping is free", kind: ChangeKind.Change)).Change!;
        var revisions = m.Revisions.Count;
        Check(ChangeFlow.Cancel(b, m, e, c.Id) is null && m.Blueprint.First(i => i.Id == "R2").Text == before && m.Revisions.Count == revisions + 1 && Memory(m, b, "task-2") == MemoryStatus.Verified && Holds(e, "task-2"),
              "a rewritten requirement gets its earlier text back as a new revision");
        var (b2, m2, e2, _) = Built();
        var c2 = ChangeFlow.Analyse(b2, m2, e2, Report("Free shipping", reqId: "R2", reqText: "Users add to the cart; shipping is free", kind: ChangeKind.Change)).Change!;
        m2.ChangeRequirement("modify", "R2", "Users add to the cart and save it", null);
        Check(ChangeFlow.Cancel(b2, m2, e2, c2.Id) is null && m2.Blueprint.First(i => i.Id == "R2").Text == "Users add to the cart and save it" && Memory(m2, b2, "task-2") == MemoryStatus.Outdated && !Holds(e2, "task-2"),
              "a later edit of the requirement is kept, and nothing verified against the old text is restored");
    }
    {
        var (b, m, e, _) = Built();
        b.Project.Approval = ApprovalMode.Supervised;
        var planned = ChangeFlow.Analyse(b, m, e, Report(Text, "R2")).Change!;
        Check(ChangeFlow.Cancel(b, m, e, planned.Id) is not null, "a report that waits for approval is dismissed, not cancelled");
        ChangeFlow.Approve(b, m, e, planned.Id, "you");
        var waiting = ChangeFlow.Analyse(b, m, e, Report(Text + " too", "R2")).Change!;
        waiting.Text = planned.Text;
        Check(ChangeFlow.Approve(b, m, e, waiting.Id, "you")?.Contains("identical to CH1") == true && waiting.Status == ChangeStatus.Planned, "a stored duplicate that was not approved yet cannot be approved");
        Check(ChangeFlow.Dismiss(b, waiting.Id) is null && b.Get(planned.Corrective[0])!.PersonFeedback.Count == 0, "dismissing it also takes its instruction back from the unfinished task");
        Complete(b, planned.Corrective[0], "src/cart.cs"); b.Project.Status = ProjectStatus.Running; m.Observe(b);
        ChangeFlow.Establish(b); ChangeFlow.Finish(b, m);
        Check(planned.Status == ChangeStatus.Verified && ChangeFlow.Cancel(b, m, e, planned.Id) is not null && ChangeFlow.Analyse(b, m, e, Report(Text, "R2")).Change is not null, "a verified change cannot be cancelled, and the same problem can be reported again");
    }
}

Console.WriteLine("10. broad requirements and shared files do not re-open the project");
{
    // 16 tasks; R54 is held by 12 of them; one view belongs to task-3 alone
    (TaskBoard Board, ProjectMemory Memory) Shop()
    {
        var folder = Fresh("shop");
        var b = new TaskBoard("wf", folder);
        b.Project.DeveloperIds = ["agent-1"];
        for (var i = 1; i <= 16; i++)
        {
            b.Add(new TaskInput("Part " + i, "d", TaskPriority.Medium, ["works"], [], "agent-1", TaskState.Pending), new HashSet<string> { "agent-1" }, out var t);
            t!.State = TaskState.Completed; t.ReviewApproved = true; t.CompletedAt = DateTime.UtcNow;
            t.Requirements = [.. new[] { "R" + i }.Concat(i <= 12 ? ["R54"] : [])];
            t.Files = [.. new[] { $"app/part{i}.php", "routes/web.php" }.Concat(i == 3 ? ["app/Views/price.blade.php"] : [])];
        }
        (b.Project.Status, b.Project.Phase, b.Project.Plan) = (ProjectStatus.Completed, ProjectPhase.Done, "plan");
        var m = new ProjectMemory("wf", folder);
        m.SyncRequirements(string.Join("\n", Enumerable.Range(1, 60).Select(i => "- requirement number " + i)), "user");
        m.Observe(b);
        return (b, m);
    }
    var (b, m) = Shop();
    var narrow = ImpactAnalysis.Compute(b, m, null, "the price is wrong in app/Views/price.blade.php (R54)", [], null);
    Check(narrow.Reliable && narrow.Direct.SequenceEqual(["task-3"]), "a named file with a broad requirement: only the file's task is affected: " + string.Join(",", narrow.Direct));
    Check(narrow.AtRisk.Count == 11 && narrow.AtRisk.Contains("task-1") && !narrow.AtRisk.Contains("task-13"), "the other holders of the broad requirement are only At risk: " + narrow.AtRisk.Count);
    var broad = ImpactAnalysis.Compute(b, m, null, "R54 is not met", [], null);
    Check(!broad.Reliable && broad.Direct.Count == 0 && broad.Unreliable!.Contains("R54") && broad.Unreliable.Contains("file"), "only a broad requirement: nothing is re-opened and a file, component or task is asked for: " + broad.Unreliable);
    var shared = ImpactAnalysis.Compute(b, m, null, "something in routes/web.php", [], null);
    Check(!shared.Reliable && shared.Direct.Count == 0, "a file every task lists says nothing on its own");
    var (c, _) = ChangeFlow.Analyse(b, m, null, Report("the price is wrong in app/Views/price.blade.php (R54)"));
    ChangeFlow.Approve(b, m, null, c!.Id, "you");
    Check(b.Tasks.Count(t => m.CompletionOf(t) is { Status: MemoryStatus.Outdated }) == 1, "approval makes only the affected task's memory Outdated");
    Check(b.Get(c.Corrective[0])!.Requirements.SequenceEqual(["R54"]), "the corrective task carries the requirement the report names, not every requirement of the work: " + string.Join(",", b.Get(c.Corrective[0])!.Requirements));
}

Console.WriteLine("11. re-checks run tests, not agents; an iteration closes when it is verified");
{
    (TaskBoard B, ProjectMemory M, Change C, TaskItem Fix) Fixed(string[]? actual, string dependentTest = "php artisan test", string text = "cart bug (R2)", TaskBoard? board = null, ProjectMemory? memory = null)
    {
        if (board is null) { (board, memory, _) = Finished(); board.Get("task-3")!.Tests = [new TaskCheck { Id = "T1", Text = dependentTest }]; board.Get("task-2")!.Tests = [new TaskCheck { Id = "T1", Text = "php artisan test" }]; }
        var (c, _) = ChangeFlow.Analyse(board, memory!, null, Report(text));
        ChangeFlow.Approve(board, memory!, null, c!.Id, "you");
        var fix = board.Get(c.Corrective[0])!;
        fix.State = TaskState.Completed; fix.ReviewApproved = true; fix.ActualFiles = actual is null ? null : [.. actual];
        fix.Report = new DeveloperReport("done", "fixed", actual ?? [], [], [], [], [], "");
        board.Project.Status = ProjectStatus.Running;
        return (board, memory!, c, fix);
    }
    VerificationReport Report1(VerificationOutcome outcome) => new(new CodePrint("s", "m"), [new VerificationRecord { Command = "php artisan test", Kind = "test", Outcome = outcome, Exit = outcome == VerificationOutcome.Passed ? 0 : 1 }], null);
    {
        var (b, _, c, _) = Fixed([]);
        Check(ChangeFlow.Establish(b) is { NewTasks: false, NeedsPerson: null } && c.AtRisk.All(r => r.State == AtRiskTask.Cleared), "the app saw that the fix changed no file: the dependent is cleared without asking");
    }
    {
        var (b, _, c, _) = Fixed(["src/cart.cs", "src/checkout.cs"]);
        var e = ChangeFlow.Establish(b, Report1(VerificationOutcome.Passed));
        Check(!e.NewTasks && e.NeedsPerson is null && c.Rechecks.Count == 0 && c.AtRisk[0].State == AtRiskTask.Cleared && c.AtRisk[0].Why.Contains("tests"), "an overlap whose required test the app ran and passed: cleared, no re-check task: " + c.AtRisk[0].Why);
    }
    {
        var (b, _, c, _) = Fixed(["src/cart.cs", "src/checkout.cs"]);
        var e = ChangeFlow.Establish(b, Report1(VerificationOutcome.Failed));
        Check(!e.NewTasks && c.Rechecks.Count == 0 && c.AtRisk[0].State == AtRiskTask.Recheck && c.AtRisk[0].Why.Contains("fail"), "a failing required test: no agent re-check, the dependent stays open: " + c.AtRisk[0].Why);
    }
    {
        var (b, _, c, _) = Fixed(["src/cart.cs", "src/checkout.cs"], dependentTest: "checkout pays by hand");
        Check(ChangeFlow.Establish(b, Report1(VerificationOutcome.Passed)).NewTasks && c.Rechecks.Count == 1, "a required test that is not an authorized command: the re-check task as before");
    }
    {
        var (b, m, c, _) = Fixed(["src/cart.cs"]);
        ChangeFlow.Establish(b, Report1(VerificationOutcome.Passed));
        Check(ChangeFlow.Settle(b, m, Report1(VerificationOutcome.Failed)).Count == 0 && c.Status == ChangeStatus.Fixing, "verification failed: the change stays open");
        var settled = ChangeFlow.Settle(b, m, Report1(VerificationOutcome.Passed));
        Check(settled.SequenceEqual(["CH1"]) && c.Status == ChangeStatus.Verified && c.Settled && b.Project.Status != ProjectStatus.Completed && m.CompletionOf(b.Get("task-2")!)!.Status == MemoryStatus.Verified,
              "reviewed work and passing verification: the change is Verified and its task too, whether or not the project is Completed");
        Check(!b.Project.FinalOwed, "a local change owes no final review");
    }
    {
        var (b, m, first, _) = Fixed(["src/cart.cs"]);
        ChangeFlow.Establish(b, Report1(VerificationOutcome.Passed));
        b.Project.Status = ProjectStatus.Stopped;
        var (_, _, second, _) = Fixed(["docs/readme.md", "db/migrations/002.sql"], text: "docs are wrong (R4)", board: b, memory: m);
        ChangeFlow.Establish(b, Report1(VerificationOutcome.Passed));
        second.AtRisk.ForEach(r => r.State = AtRiskTask.Cleared);
        var settled = ChangeFlow.Settle(b, m, Report1(VerificationOutcome.Passed));
        Check(settled.SequenceEqual([first.Id, second.Id]) && b.Project.FinalOwed && ChangeFlow.NeedsFinalReview(b), "two earlier iterations close in one verification; a significant one leaves the final review owed: " + string.Join(",", settled));
    }
}

bool ThrowsInvalid(Action a) { try { a(); return false; } catch (InvalidDataException) { return true; } }

try { CheckpointStore.DeleteFolder(temp); } catch { }
Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
