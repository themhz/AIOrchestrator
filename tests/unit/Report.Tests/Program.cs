// What the dashboard tells a person (ProjectReport.cs, Navigation.cs): features by area and why each has its status, problems in plain words, why execution stopped,
// whether the application can be used, what to do next and where each button goes. Pure: no agents, no AI. Run: dotnet run --project tests/unit/Report.Tests
using System.Text.RegularExpressions;
var failures = 0;
void Check(bool ok, string what, string? seen = null) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what + (ok || seen is null ? "" : "\n         " + seen)); if (!ok) failures++; }
var temp = Path.Combine(Path.GetTempPath(), "aio-report-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
var internalId = new Regex(@"\b(IS\d+|CH\d+|BE\d+|AC\d+|R\d+|C\d+|task-\d+)\b");

const string Requirements = """
Build an online shop.

## Technology Stack
- SQLite database.

## Storefront
- Product search shows matching products.
- Homepage with featured products.

## Cart and Checkout
- Add products to the cart.
- Order confirmation.

## Reports
- Monthly sales report.

## Quality
- Do not push to remote repositories.
""";
// R1 goal, R2 "Technology Stack", R3 SQLite, R4 "Storefront", R5 search, R6 homepage, R7 "Cart and Checkout", R8 cart, R9 confirmation, R10 "Reports", R11 sales report, R12 "Quality", R13 no push

(TaskBoard Board, ProjectMemory Memory) Project()
{
    var folder = Path.Combine(temp, Guid.NewGuid().ToString("N")[..6]); Directory.CreateDirectory(folder);
    var b = new TaskBoard("wf", folder);
    (b.Project.DeveloperIds, b.Project.Mode) = (["agent-1"], ProjectMode.Waterfall);
    foreach (var (title, reqs) in new (string, string[])[] { ("Build the storefront", ["R3", "R5", "R6"]), ("Build the cart and checkout", ["R8", "R9"]) })
    {
        b.Add(new TaskInput(title, "d", TaskPriority.Medium, ["works"], [], "agent-1", TaskState.Pending), new HashSet<string> { "agent-1" }, out var t);
        t!.State = TaskState.Completed; t.ReviewApproved = true; t.Requirements = [.. reqs];
    }
    b.SetVerifyCommands("build: npm run build\ntest: php artisan test");
    (b.Project.Status, b.Project.Phase, b.Project.Plan) = (ProjectStatus.Completed, ProjectPhase.Done, "plan");
    var m = new ProjectMemory("wf", folder);
    m.SyncRequirements(Requirements, "user");
    return (b, m);
}
CodeState Code(VerificationOutcome? build = VerificationOutcome.Passed, VerificationOutcome? test = VerificationOutcome.Passed) => new("P1",
    [new CommandCheck("npm run build", "build", build, build == VerificationOutcome.Failed ? 1 : 0, "vite: error in app.js"), new CommandCheck("php artisan test", "test", test, test == VerificationOutcome.Failed ? 2 : 0, "FAILED Tests\\Feature\\CartTest")]);
(BrowserRecord, bool, string?) Browser(string id, string task, bool passed, string print = "P1")
{
    var r = new BrowserRecord
    {
        Id = id, TaskId = task, Spec = task + ".json", Outcome = passed ? "Passed" : "Failed", Print = print, At = DateTime.UtcNow,
        Viewports = [new BrowserViewportRecord { Width = 1440, Passed = true, StepsDone = 15, StepsTotal = 15 },
                     new BrowserViewportRecord { Width = 390, Passed = passed, StepsDone = passed ? 15 : 11, StepsTotal = 15, Findings = passed ? [] : [new BrowserFinding("step", "click #add-to-cart button[type=submit]: Timeout 5000ms")] }],
    };
    return (r, passed, null);
}
ProjectReport Report(TaskBoard b, ProjectMemory? m, CodeState? code = null, IReadOnlyList<(BrowserRecord, bool, string?)>? browser = null, string? projectBudget = null) =>
    ProjectReport.Build(new ReportInput(b, m, code ?? Code(), browser ?? [], projectBudget));
FeatureCard Feature(ProjectReport r, string id) => r.Areas.SelectMany(a => a.Features).Single(f => f.Id == id);
RequirementProblem Found(string req, string title, string problem, string category = "defect", string severity = "high", string violates = "requirement") =>
    new(req, problem) { Title = title, Category = category, Severity = severity, Violates = violates };
void Stop(TaskBoard b, string reason, string text)
{
    (b.Project.Status, b.Project.Phase, b.Project.Message) = (ProjectStatus.NeedsAttention, ProjectPhase.FinalReview, text);
    b.Project.Repair = new RepairPolicy { Enabled = true, MaxRounds = 3, MaxCredits = 120 };
    b.Project.RepairState = new RepairState { Reason = reason, Text = text, Rounds = [new RepairRound { Number = 1, CreditsAtStart = 0, CreditsAtEnd = 125.2 }] };
}

Console.WriteLine("Features by area");
{
    var (b, m) = Project();
    var r = Report(b, m);
    Check(r.Areas.Select(a => a.Name).SequenceEqual(["Storefront", "Cart and Checkout", "Reports"]), "areas are the headings of the requirements", string.Join(" | ", r.Areas.Select(a => a.Name)));
    Check(r.Areas.SelectMany(a => a.Features).Select(f => f.Id).SequenceEqual(["R5", "R6", "R8", "R9", "R11"]), "headings, the goal, technology and process rules are not features",
        string.Join(",", r.Areas.SelectMany(a => a.Features).Select(f => f.Id)));
    Check(r.Rules.Select(x => x.Id).SequenceEqual(["R1", "R3", "R13"]), "they are listed apart, as rules for how it is built", string.Join(",", r.Rules.Select(x => x.Id)));
    Check(Feature(r, "R5") is { Status: FeatureStatus.Verified } v && v.Why.Contains("build") && v.Why.Contains("tests"), "built, and the build and tests pass on this code: verified, and it says by what", Feature(r, "R5").Why);
    Check(Feature(r, "R11") is { Status: FeatureStatus.NotImplemented } n && n.Why.Contains("No task"), "a feature nobody builds is Not implemented");
    Check(r.Counts is { Features: 5, FeaturesVerified: 4 }, "the counter counts features, not requirements or tasks", r.Counts.ToString());
    Check(Feature(Report(b, m, Code(test: null)), "R5") is { Status: FeatureStatus.NotVerified } s && s.Why.Contains("not been run"), "code that changed since the run is not verified");
    Check(Feature(Report(b, m, Code(test: VerificationOutcome.Failed)), "R5") is { Status: FeatureStatus.NotVerified } t && t.Why.Contains("tests fail"), "failing tests make features unverified, not Failed");
    b.Get("task-2")!.State = TaskState.Pending;
    Check(Feature(Report(b, m), "R8").Status == FeatureStatus.NotImplemented, "unfinished work is Not implemented");
    b.Get("task-2")!.State = TaskState.Completed;
    b.Project.Browser = new BrowserSettings { Enabled = true };
    var br = Report(b, m, browser: [Browser("BE1", "task-1", true), Browser("BE2", "task-2", false)]);
    Check(Feature(br, "R5").Status == FeatureStatus.Verified && Feature(br, "R8") is { Status: FeatureStatus.NotVerified } c && c.Why.Contains("browser check"),
        "a failing browser check leaves only the features it covers unverified", Feature(br, "R8").Why);
    IssueRegistry.Ingest(b, [Found("R8", "The cart forgets items", "Items vanish after sign-in."), Found("R9", "Not provable", "No evidence of a confirmation.", "unverified"), Found("R5", "Search ignores accents", "Greek accents are not matched.")], "p", new HashSet<string>());
    b.Project.Issues[2].Status = IssueStatus.Fixing;
    var i = Report(b, m);
    Check(Feature(i, "R8") is { Status: FeatureStatus.Failed } d && d.Why.Contains("The cart forgets items"), "a defect the review found: Failed, with the problem's title");
    Check(Feature(i, "R9") is { Status: FeatureStatus.NotVerified }, "missing evidence is never shown as a failure");
    Check(Feature(i, "R5") is { Status: FeatureStatus.BeingCorrected } f && f.Why.Contains("nothing is running"), "a planned correction, and that nothing runs now", Feature(i, "R5").Why);
    var plain = new ProjectMemory("wf", b.Workspace);
    plain.SyncRequirements("- Users browse the catalog\n- Users pay", "user");
    Check(Report(b, plain).Areas is [{ Name: "Features" }], "requirements without headings still make a list");
}

Console.WriteLine("Problems in plain words");
{
    var (b, m) = Project();
    IssueRegistry.Ingest(b, [Found("R8", "Overlapping requests lose the cart", "FAIL. The guest cart should remain after sign-in. A waiting request can open an empty session. " + new string('x', 1300)),
                             Found("R9", "Confirmation not proven", "No evidence shows the confirmation page.", "unverified", "medium"),
                             Found("R5", "Footer spacing", "Two pixels.", severity: "low", violates: "none")], "p", new HashSet<string>());
    b.Project.Browser = new BrowserSettings { Enabled = true };
    IssueRegistry.Observe(b, new VerifiedState(new VerificationReport(new CodePrint("P1", "P1"), [new VerificationRecord { Command = "npm run build", Kind = "build", Outcome = VerificationOutcome.Passed }], null),
        new BrowserSweep(false, [Browser("BE2", "task-2", false).Item1], null), null));
    Stop(b, "Budget", "The repair used about 125.2 of the 120 estimated credits you authorized.");
    var r = Report(b, m, browser: [Browser("BE2", "task-2", false)]);
    var review = r.Problems.Single(p => p.Title == "Overlapping requests lose the cart");
    Check(review is { Kind: ProblemKind.Defect, Blocks: true } && review.Feature.Contains("Cart and Checkout") && review.Expected.Contains("Add products to the cart"), "the affected feature, and what it should do", $"{review.Feature} / {review.Expected}");
    Check(review.Actual.StartsWith("The guest cart should remain") && !review.Actual.Contains('…') && !review.Actual.Contains("FAIL"), "what goes wrong: whole sentences, never a cut-off answer", review.Actual);
    Check(review.Impact.Length > 0 && review.Correction.Length > 0 && review.Verification.Contains("final review"), "consequence, correction and how it will be verified", $"{review.Impact} | {review.Correction} | {review.Verification}");
    var proof = r.Problems.Single(p => p.Title == "Confirmation not proven");
    Check(proof.Kind == ProblemKind.NotVerified && proof.Impact.Contains("Nothing is known to be broken"), "missing verification is not presented as a defect", proof.Impact);
    var check = r.Problems.Single(p => p.Kind == ProblemKind.BrowserCheck);
    Check(check.Title == "Cart and Checkout: browser check failed" && check.Actual.Contains("390 px") && check.Actual.Contains("step 12 of 15"), "a browser check is named by the feature, with where it stopped", $"{check.Title} / {check.Actual}");
    Check(check.Impact.Contains("not been successfully verified") && check.Correction.Contains("whether") && check.Correction.Contains("test"), "and does not claim the feature is broken", check.Impact + " | " + check.Correction);
    var primary = r.Problems.SelectMany(p => new[] { p.Title, p.Feature, p.Expected, p.Actual, p.Impact, p.Correction, p.Verification, p.State }).ToList();
    Check(primary.All(t => !internalId.IsMatch(t) && !t.Contains('{') && !t.Contains("#add-to-cart")), "no internal ids, JSON or selectors in what is read first", string.Join(" // ", primary.Where(t => internalId.IsMatch(t) || t.Contains('{') || t.Contains('#'))));
    Check(check.Technical.Any(t => t.Text.Contains("#add-to-cart")) && check.Technical.Any(t => t.Text.Contains("IS")) && review.Technical.Any(t => t.Text.Length > 1000), "the technical evidence is all kept, apart");
    Check(check.Go is { Place: NavPlace.BrowserResult, Id: "BE2" } && check.Go.Label == "View failed test", "a failed browser check leads to exactly that run", check.Go?.ToString());
    Check(r.Known is [{ Blocks: false, Title: "Footer spacing" }] && r.Problems.Count == 3 && r.Counts is { ProblemsOpen: 3 }, "a known issue does not block delivery and is not counted as open");
}

Console.WriteLine("A failing command");
{
    var (b, m) = Project();
    IssueRegistry.Observe(b, new VerifiedState(new VerificationReport(new CodePrint("P1", "P1"), [new VerificationRecord { Command = "npm run build", Kind = "build", Outcome = VerificationOutcome.Failed, Exit = 1, Tail = "vite: error" }], null), null, null));
    b.Project.Status = ProjectStatus.NeedsAttention;
    var r = Report(b, m, Code(build: VerificationOutcome.Failed, test: null));
    Check(r.Problems is [{ Kind: ProblemKind.BuildFails, Title: "The application does not build" }] && r.Problems[0].Technical.Any(t => t.Text.Contains("npm run build")), "a failing build says so in words; the command is in the details");
    Check(r.Situation.Usable == Usability.No && r.Situation.UsableText.Contains("does not build"), "and the application is not usable", r.Situation.UsableText);
}

Console.WriteLine("Why it stopped");
{
    var (b, m) = Project();
    IssueRegistry.Ingest(b, [Found("R8", "The cart forgets items", "Items vanish.")], "p", new HashSet<string>());
    Stop(b, "Budget", "The repair used about 125.2 of the 120 estimated credits you authorized.");
    var s = Report(b, m, projectBudget: "no project budget set").Situation;
    Check(s is { Stopped: true, NeedsYou: true } && s.Headline.Contains("repair budget") && s.Why.Contains("125.2") && s.Why.Contains("120"), "the headline and the reason", s.Headline + " / " + s.Why);
    Check(s.Unfinished.Any(u => u.Contains("1 problem")) && s.Unfinished.Any(u => u.Contains("1 of 5 features")) && s.Unfinished.Any(u => u.Contains("final review")), "what remains unfinished", string.Join(" | ", s.Unfinished));
    Check(s.Usable == Usability.Partly && s.UsableText.Contains("not built"), "usable only partly: something is not built", s.Usable + " " + s.UsableText);
    Check(s.Next.Any(n => n.Go is { Place: NavPlace.RepairBudget } g && g.Label == "Adjust repair budget") && s.Next.Any(n => n.Go?.Place == NavPlace.Problems && n.Go.Label == "View remaining problems"), "next actions, each with its place",
        string.Join(" | ", s.Next.Select(n => n.Go?.ToString() ?? n.Text)));
    Check(s.Limits.Any(l => l.Value.Contains("1 of 3") && l.Value.Contains("2 left")) && s.Limits.Any(l => l.Value.Contains("125.2") && l.Value.Contains("120") && l.Value.Contains("nothing left")) && s.Limits.Any(l => l.Value == "no project budget set"),
        "remaining budget and repair limits", string.Join(" | ", s.Limits.Select(l => l.Label + ": " + l.Value)));
    Stop(b, "RoundLimit", "All 3 authorized repair round(s) were used. Still open: IS1 The cart forgets items.");
    var rounds = Report(b, m).Situation;
    Check(rounds.Next.Any(n => n.Go?.Place == NavPlace.RepairRounds) && !internalId.IsMatch(rounds.Why) && rounds.RawMessage!.Contains("IS1"), "ids stay in the details", rounds.Why);
    Stop(b, "Infrastructure", "Verification could not run: PHP is missing.");
    Check(Report(b, m).Situation is { } inf && inf.Why.Contains("PHP is missing") && inf.Next.Any(n => n.Go?.Place == NavPlace.Verification), "an environment failure names what is missing and where the commands are");
    (b.Project.RepairState, b.Project.Repair) = (null, null);
    (b.Project.Status, b.Project.Message) = (ProjectStatus.Stopped, "Stopped by the user.");
    Check(Report(b, m).Situation is { Headline: "Stopped by you" } u && u.Next.Any(n => n.Go?.Place == NavPlace.Continue), "stopped by the person: Continue");
    (b.Project.Status, b.Project.Message) = (ProjectStatus.Running, null);
    Check(Report(b, m).Situation is { Stopped: false, Usable: Usability.Unknown }, "while it runs nothing is claimed");
    var (ok, okm) = Project();
    var done = Report(ok, okm);
    Check(done.Situation is { Stopped: false, NeedsYou: false } && done.Situation.Headline == "Finished", "a finished project asks for nothing");
}

Console.WriteLine("What leads where");
{
    var (b, m) = Project();
    b.Get("task-2")!.State = TaskState.Blocked; b.Get("task-2")!.Note = "the task's essential context does not fit: it needs 20,000 estimated tokens";
    (b.Project.Status, b.Project.Message) = (ProjectStatus.NeedsAttention, "task-2 is Blocked");
    var n = Report(b, m).Situation.Next.Select(x => x.Go).Where(g => g is not null).ToList();
    Check(n.Any(g => g is { Place: NavPlace.Task, Id: "task-2" } && g.Label == "Open blocked task") && n.Any(g => g is { Place: NavPlace.ContextBudget } && g.Label == "Adjust context limit"), "a blocked task, and the context limit when that blocked it", string.Join(" | ", n));
    var (c, cm) = Project();
    c.Project.VerifyCommands.Clear();
    (c.Project.Status, c.Project.Message) = (ProjectStatus.NeedsAttention, "stopped");
    Check(Report(c, cm, new CodeState("P1", [])).Situation.Next.Any(x => x.Go is { Place: NavPlace.Verification } g && g.Label == "Authorize verification"), "no authorized command: Authorize verification");
    var (p, pm) = Project();
    (p.Project.Status, p.Project.Phase) = (ProjectStatus.AwaitingApproval, ProjectPhase.PlanApproval);
    Check(Report(p, pm).Situation.Next.Any(x => x.Go?.Place == NavPlace.PlanApproval), "a waiting plan");
    Check(Enum.GetValues<NavPlace>().All(place => { var g = new NavTarget(place, "x"); return g.Label.Length > 0 && g.Selector.Length > 0; }), "every destination has a button text and an element to reach");
    Check(new NavTarget(NavPlace.Task, "a\"]x").Selector is var sel && !sel.Contains("a\"]x"), "an id cannot break out of the selector", sel);
}

Console.WriteLine("Wording");
{
    Check(ReportText.Plain("Sign-in works. BE129 and the tests cover it (AC3, R4).") == "Sign-in works. A browser run and the tests cover it.", "an id inside a sentence is replaced by what it is, so the sentence stays whole", ReportText.Plain("Sign-in works. BE129 and the tests cover it (AC3, R4)."));
    Check(ReportText.Plain("Still open: IS1 The cart forgets items.") == "Still open: The cart forgets items.", "an id in front of its title just goes", ReportText.Plain("Still open: IS1 The cart forgets items."));
    var (b, m) = Project();
    IssueRegistry.Ingest(b, [Found("R13", "Pushing cannot be ruled out", "No evidence about pushes.", "unverified", "medium")], "p", new HashSet<string>());
    b.Project.Status = ProjectStatus.NeedsAttention;
    var r = Report(b, m);
    Check(r.Problems[0].Impact == "Nothing is known to be broken. It has not been proven that this requirement is met.", "a rule is not spoken of as a feature", r.Problems[0].Impact);
    Check(r.Situation.Unfinished.Contains("1 of 5 features is not built."), "one feature is, not are", string.Join(" | ", r.Situation.Unfinished));
}

Console.WriteLine("Singulars, small amounts and failed operations");
{
    var (b, m) = Project();
    IssueRegistry.Ingest(b, [Found("R8", "The cart forgets items", "Items vanish.")], "p", new HashSet<string>());
    Stop(b, "RoundLimit", "stop");
    b.Project.Repair = new RepairPolicy { Enabled = true, MaxRounds = 1, MaxCredits = 120 };
    b.Project.RepairState!.Rounds[0].CreditsAtEnd = 0.003;
    var s = Report(b, m).Situation;
    Check(s.Why == "The authorized repair round was used and 1 problem is still open.", "one round and one problem, in words", s.Why);
    Check(s.Limits.Single(l => l.Css == "dash-repair-cost").Value.StartsWith("less than 0.1 of 120 "), "a tiny amount is not 'about less than'", s.Limits.Single(l => l.Css == "dash-repair-cost").Value);
    b.Project.Repair.MaxRounds = 3;
    Check(Report(b, m).Situation.Why == "All 3 authorized repair rounds were used and 1 problem is still open.", "several rounds", Report(b, m).Situation.Why);
    var one = new ProjectMemory("wf", b.Workspace);
    one.SyncRequirements("- Monthly sales report", "user");
    Check(Report(b, one).Situation.Unfinished.Contains("1 of 1 feature is not built."), "one feature of one", string.Join(" | ", Report(b, one).Situation.Unfinished));

    OperationView Op(OperationKind kind, params (string Id, StepStatus Status)[] stages) => new("o", kind, "t", DateTime.UtcNow, DateTime.UtcNow, OperationOutcome.Failed, "m",
        [.. stages.Select(x => new StageRow(x.Id, x.Id, x.Status, null, null, null))], [], [], 0);
    Check(NavTarget.For(Op(OperationKind.Repair, ("browser", StepStatus.Passed))).Place == NavPlace.Problems, "a repair that ended without success leads to what is still open, not to the commands");
    Check(NavTarget.For(Op(OperationKind.Verification, ("browser", StepStatus.Failed))).Place == NavPlace.BrowserSettings, "a failed browser stage: the browser settings");
    Check(NavTarget.For(Op(OperationKind.Verification, ("test", StepStatus.Failed))).Place == NavPlace.Verification, "failed commands: the verification settings");
}

Console.WriteLine("The summary counts features the way the list names them");
{
    var (b, m) = Project();
    IssueRegistry.Ingest(b, [Found("R8", "The cart forgets items", "Items vanish."), Found("R9", "Not provable", "No evidence.", "unverified")], "p", new HashSet<string>());
    (b.Project.Status, b.Project.Message) = (ProjectStatus.NeedsAttention, "stopped");
    var u = Report(b, m).Situation.Unfinished;
    Check(u.Contains("1 of 5 features has a defect found by review.") && u.Contains("1 of 5 features is built but not confirmed to work.") && u.Contains("1 of 5 features is not built."),
        "Failed, not verified and not built are each counted once, as such", string.Join(" | ", u));
    b.Project.Issues[0].Status = IssueStatus.Fixing;
    Check(Report(b, m).Situation.Unfinished.Contains("1 of 5 features is being corrected."), "and one being corrected", string.Join(" | ", Report(b, m).Situation.Unfinished));
}

Console.WriteLine("A repair that could not be planned says why");
{
    var (b, m) = Project();
    IssueRegistry.Ingest(b, [Found("R8", "The cart forgets items", "Items vanish.")], "p", new HashSet<string>());
    const string text = "The repair could not be planned: the repair tasks could not be made: 'repair1': files: at most 10.";
    Stop(b, "Planning", text);
    var s = Report(b, m).Situation;
    Check(s.Headline == "Stopped: the repair could not be planned" && s.Why.Contains("files: at most 10") && !s.Headline.Contains("would not help"), "the actual failure, not 'another repair would not help'", s.Headline + " / " + s.Why);
    Stop(b, "NoProgress", text);      // as a project of the previous version stored it
    var old = Report(b, m).Situation;
    Check(old.Headline == "Stopped: the repair could not be planned" && old.Why.Contains("files: at most 10"), "a project that stopped this way before the fix says it too", old.Headline + " / " + old.Why);
    Stop(b, "NoProgress", "IS1 \"The cart forgets items\" is still there after 2 repair attempts. Another round would repeat the same work.");
    Check(Report(b, m).Situation.Headline == "Stopped: another repair would not help", "a real lack of progress is still said as it was");
}

Console.WriteLine("A change that waits for the person");
{
    var (b, m) = Project();
    (b.Project.Status, b.Project.Message) = (ProjectStatus.NeedsAttention, "CH1: task-1 cannot be verified again.");
    b.Project.Changes = [new Change { Id = "CH1", Status = ChangeStatus.Fixing, Corrective = ["task-2"], NotReVerified = ["task-1"] }];
    var s = Report(b, m).Situation;
    Check(s.Why == "“Build the storefront” cannot be verified again.", "the task is named by its title", s.Why);
    Check(s.Next.Any(n => n.Go is { Place: NavPlace.Change, Id: "CH1" } g && g.Label == "Review the unverified change"), "an unverified change: a button to the decision", string.Join(" | ", s.Next.Select(n => n.Go?.ToString())));
    b.Project.Changes[0].Status = ChangeStatus.NeedsPerson;
    Check(Report(b, m).Situation.Next.Any(n => n.Go is { Place: NavPlace.Change, Id: "CH1" } g && g.Label == "Open the change"), "a change that needs an answer");
}

Console.WriteLine("Every finding dismissed");
{
    var (b, m) = Project();
    IssueRegistry.Ingest(b, [Found("R5", "Search misses products", "The search misses products.")], "p", new HashSet<string>());
    (b.Project.Status, b.Project.Phase, b.Project.Message) = (ProjectStatus.NeedsAttention, ProjectPhase.FinalReview, "The final review was not repeated. Its findings: - R5: The search misses products.");
    (b.Project.FinalVerdict, b.Project.FinalKey, b.Project.FinalAt) = ("rejected", "k", DateTime.UtcNow.AddMinutes(-1));
    IssueRegistry.Dismiss(b, "IS1");
    var s = Report(b, m).Situation;
    Check(s.Headline == "Nothing is open: ready to finish", "the headline says it can be finished", s.Headline);
    Check(s.Why.Contains("dismissed") && s.Why.Contains("without a new review") && !s.Why.Contains("not repeated"), "and why, instead of the old findings", s.Why);
    Check(s.Next is [{ Go.Place: NavPlace.Continue }], "one thing to do: Continue", string.Join(" | ", s.Next.Select(n => n.Text)));
    Check(!s.Unfinished.Any(u => u.Contains("final review")), "the answered review is not listed as unfinished", string.Join(" | ", s.Unfinished));
    (b.Project.Status, b.Project.Phase, b.Project.FinalVerdict, b.Project.Message) = (ProjectStatus.Completed, ProjectPhase.Done, "approved", null);
    var done = Report(b, m).Situation;
    Check(done.Headline == "Finished" && done.Why.Contains("1 finding") && done.Why.Contains("dismissed") && done.Why.Contains("not corrected"), "a finished project does not claim what was dismissed was approved", done.Why);
}

Console.WriteLine("A final review refused for the length of a field");
{
    var (b, m) = Project();
    (b.Project.Status, b.Project.Phase, b.Project.Message) = (ProjectStatus.Failed, ProjectPhase.FinalReview, "The final review's answer did not match its contract twice: resolved[31].evidence: longer than 1000 characters.");
    if (b.SetVerifyCommands("") is { } cleared) throw new Exception(cleared);
    Check(Report(b, m).Situation.Next.Any(n => n.Go?.Place == NavPlace.Continue), "without verification commands there is nothing to recover: Continue");
    if (b.SetVerifyCommands("test: php artisan test") is { } bad) throw new Exception(bad);
    var s = Report(b, m).Situation;
    Check(!s.Next.Any(n => n.Go?.Place == NavPlace.Continue) && s.Next.Any(n => n.Go?.Place == NavPlace.ProjectPanel && n.Text.Contains("Recover the final review")),
        "it is not told to Continue (a new, paid review): it is led to the recovery", string.Join(" | ", s.Next.Select(n => n.Text)));
}

Console.WriteLine("Every destination exists on the page");
{
    var root = new DirectoryInfo(AppContext.BaseDirectory);
    while (root is not null && !File.Exists(Path.Combine(root.FullName, "AIOrchestrator.csproj"))) root = root.Parent;
    var markup = string.Concat(Directory.EnumerateFiles(Path.Combine(root!.FullName, "Components"), "*.razor", SearchOption.AllDirectories).Select(File.ReadAllText));
    var missing = Enum.GetValues<NavPlace>().SelectMany(place => Regex.Matches(Regex.Replace(new NavTarget(place, "x").Selector, @"\[[^\]]*\]", ""), @"\.([A-Za-z][A-Za-z0-9_-]*)")
            .Select(hit => (place, Class: hit.Groups[1].Value)))
        .Where(x => !Regex.IsMatch(markup, "class=[\"'][^\"']*(?<![A-Za-z0-9_-])" + Regex.Escape(x.Class) + "(?![A-Za-z0-9_-])")).Distinct().ToList();
    Check(missing.Count == 0, "every class a button looks for is in the markup", string.Join(", ", missing));
}

try { Directory.Delete(temp, true); } catch (IOException) { }
Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
