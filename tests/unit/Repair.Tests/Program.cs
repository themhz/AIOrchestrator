// Tests of Autonomous Repair's plain parts (no agents, no Codex): the issue registry (this file) and, later, the loop guard and the recovery.
// Run: dotnet run --project tests/unit/Repair.Tests
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures++; }
var temp = Path.Combine(Path.GetTempPath(), "aio-repair-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
var n = 0;
string Folder() { var d = Path.Combine(temp, "ws" + ++n); Directory.CreateDirectory(d); return d; }
void Write(string ws, string rel, string text) { var f = Path.Combine(ws, rel.Replace('/', '\\')); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
RequirementProblem Problem(string requirement, string text, string[]? files = null, string issue = "", string severity = "high", string violates = "requirement", string category = "defect", string title = "", string pattern = "") =>
    new(requirement, text) { Files = files ?? [], Issue = issue, Severity = severity, Violates = violates, Category = category, Title = title, Pattern = pattern };
var none = new HashSet<string>();

try
{
    Console.WriteLine("1. new findings become issues; the same one is never a second issue");
    {
        var ws = Folder(); Write(ws, "app/Cart.php", "a"); Write(ws, "app/Price.php", "p");
        var board = new TaskBoard("flow", ws);
        var first = IssueRegistry.Ingest(board, [Problem("R42", "The cart keeps stale stock.", ["app/Cart.php"], title: "Stale stock", pattern: "read before lock"), Problem("R61", "Totals round twice.", ["app\\Price.php"])], "print1", none);
        var issues = board.Project.Issues;
        Check(first.New.SequenceEqual(["IS1", "IS2"]) && issues is [{ Id: "IS1", Title: "Stale stock", Status: IssueStatus.Open, Source: Issue.Review }, { Id: "IS2" }], "two findings, two open issues");
        Check(issues[1].Title.Length > 0 && issues[1].Files.SequenceEqual(["app/Price.php"]), "an untitled finding gets a title from its text; paths are kept with /: " + issues[1].Title);
        var again = IssueRegistry.Ingest(board, [Problem("R32", "the stock of the cart is out of date", ["app/Cart.php"], issue: "IS1")], "print2", none);
        Check(again.New.Count == 0 && again.Repeated.SequenceEqual(["IS1"]) && board.Project.Issues[0].Requirements.SequenceEqual(["R42", "R32"]) && board.Project.Issues[0].Sightings.Count == 2, "naming IS1 is a sighting of IS1, also under another requirement");
        var same = IssueRegistry.Ingest(board, [Problem("R61", "  Totals   round TWICE. ")], "print3", none);
        Check(same.New.Count == 0 && same.Repeated.SequenceEqual(["IS2"]), "identical text (case and spacing aside) is the same issue");
        var wrongId = IssueRegistry.Ingest(board, [Problem("R7", "The admin page has no authorization.", ["app/Admin.php"], issue: "IS1")], "print4", none);
        Check(wrongId.New.SequenceEqual(["IS3"]), "a known id with no file in common and another requirement is a new issue");
        var sibling = IssueRegistry.Ingest(board, [Problem("R42", "The checkout also reads before it locks.", ["app/Checkout.php"], pattern: "read before lock")], "print5", none);
        Check(sibling.New.SequenceEqual(["IS4"]) && board.Project.Issues[3].Pattern == "read before lock", "the same kind of mistake elsewhere is its own issue, linked by its pattern");
    }

    Console.WriteLine("2. a resolved issue re-opens only on evidence");
    {
        var ws = Folder(); Write(ws, "app/Cart.php", "a");
        TaskBoard Resolved()
        {
            var b = new TaskBoard("flow", ws);
            IssueRegistry.Ingest(b, [Problem("R42", "Stale stock.", ["app/Cart.php"])], "p1", none);
            IssueRegistry.Resolve(b, b.Project.Issues[0], "fixed and verified");
            return b;
        }
        var board = Resolved();
        Check(board.Project.Issues[0] is { Status: IssueStatus.Resolved, ResolvedAt: not null } r && r.ResolvedFiles.ContainsKey("app/Cart.php"), "resolving keeps the state of its files");
        var claim = Problem("R42", "Stale stock.", ["app/Cart.php"], issue: "IS1");
        var disputed = IssueRegistry.Ingest(board, [claim], "p2", none);
        Check(disputed.Disputed.SequenceEqual(["IS1"]) && disputed.Reopened.Count == 0 && board.Project.Issues[0].Status == IssueStatus.Disputed, "claimed again with its files unchanged: disputed, not re-opened");
        var person = IssueRegistry.Ingest(board, [claim], "p3", none);
        Check(board.Project.Issues[0].Status == IssueStatus.NeedsPerson && person.Disputed.SequenceEqual(["IS1"]), "claimed once more without proof: the person decides");
        board = Resolved(); Write(ws, "app/Cart.php", "changed");
        Check(IssueRegistry.Ingest(board, [claim], "p4", none).Reopened.SequenceEqual(["IS1"]) && board.Project.Issues[0].Status == IssueStatus.Reopened, "one of its files changed since: re-opened");
        board = Resolved(); board.Project.Issues[0].RegressionTests.Add("php artisan test");
        Check(IssueRegistry.Ingest(board, [claim], "p5", new HashSet<string> { "php artisan test" }).Reopened.SequenceEqual(["IS1"]), "its regression test fails: re-opened");
        board = Resolved(); board.Project.Issues[0].Status = IssueStatus.Dismissed;
        var dismissed = IssueRegistry.Ingest(board, [claim], "p6", none);
        Check(board.Project.Issues[0].Status == IssueStatus.Dismissed && dismissed.Reopened.Count == 0, "what the person dismissed stays dismissed without new proof");
    }

    Console.WriteLine("3. what blocks completion");
    {
        var board = new TaskBoard("flow", Folder());
        IssueRegistry.Ingest(board,
        [
            Problem("R1", "A label is misaligned.", severity: "low", violates: "none"),
            Problem("R2", "A small rounding slip in the total.", severity: "low", violates: "data"),
            Problem("R3", "Nothing says what it breaks.", severity: "low", violates: ""),
            Problem("R4", "A medium one.", severity: "medium", violates: "none"),
        ], "p", none);
        var statuses = board.Project.Issues.Select(i => i.Status).ToList();
        Check(statuses.SequenceEqual([IssueStatus.Known, IssueStatus.Open, IssueStatus.Open, IssueStatus.Open]), "only a low finding that violates nothing is a known issue: " + string.Join(", ", statuses));
        Check(IssueRegistry.Blocking(board).Select(i => i.Id).SequenceEqual(["IS2", "IS3", "IS4"]), "the others block");
        IssueRegistry.Ingest(board, [Problem("R1", "A label is misaligned.", issue: "IS1", severity: "high", violates: "requirement")], "p2", none);
        Check(board.Project.Issues[0].Status == IssueStatus.Open && board.Project.Issues[0].Severity == "high", "a known issue reported as more severe blocks again");
    }

    Console.WriteLine("4. verification: a failing command is an issue, and passing closes it without any agent");
    {
        var board = new TaskBoard("flow", Folder());
        VerificationRecord Run(string command, VerificationOutcome outcome, string tail = "") => new() { Command = command, Kind = "test", Outcome = outcome, Exit = outcome == VerificationOutcome.Passed ? 0 : 1, Tail = tail };
        var failed = new VerifiedState(new VerificationReport(new CodePrint("a", "a"), [Run("npm run build", VerificationOutcome.Passed), Run("php artisan test", VerificationOutcome.Failed, "Tests: 1 failed")], null), null, null);
        var seen = IssueRegistry.Observe(board, failed);
        Check(seen.New.SequenceEqual(["IS1"]) && board.Project.Issues[0] is { Source: Issue.Verification, Status: IssueStatus.Open } i && i.RegressionTests.SequenceEqual(["php artisan test"]) && i.Title.Contains("php artisan test"), "one issue for the failing command, with the command as its regression test");
        Check(IssueRegistry.Observe(board, failed).Repeated.SequenceEqual(["IS1"]) && board.Project.Issues.Count == 1, "failing again is the same issue");
        var passed = new VerifiedState(new VerificationReport(new CodePrint("b", "b"), [Run("npm run build", VerificationOutcome.Passed), Run("php artisan test", VerificationOutcome.Passed)], null), null, null);
        var closed = IssueRegistry.Observe(board, passed);   // (the passing run of the issue's own check)
        Check(closed.Resolved.SequenceEqual(["IS1"]) && board.Project.Issues[0].Status == IssueStatus.Resolved, "the command passes: the issue is resolved");
        var infra = new VerifiedState(new VerificationReport(new CodePrint("c", "c"), [Run("php artisan test", VerificationOutcome.Infrastructure)], "no network"), null, "no network");
        Check(IssueRegistry.Observe(board, infra) is { New.Count: 0, Reopened.Count: 0 } && board.Project.Issues[0].Status == IssueStatus.Resolved, "an environment failure is never an issue of the application");
    }

    Console.WriteLine("5. a review closes an issue only with evidence: saying nothing about it says nothing");
    {
        var ws = Folder(); Write(ws, "app/Cart.php", "locked");
        TaskBoard Two()
        {
            var b = new TaskBoard("flow", ws);
            IssueRegistry.Ingest(b, [Problem("R1", "one"), Problem("R2", "two")], "p1", none);
            return b;
        }
        IssueAssessment Seen(string issue, string evidence = "The row is locked before the stock is read.", params string[] files) => new(issue, evidence, files.Length > 0 ? files : ["app/Cart.php"]);
        var board = Two();
        var silent = IssueRegistry.Ingest(board, [Problem("R2", "two", issue: "IS2")], "p2", none);
        Check(IssueRegistry.Assess(board, [], silent).Count == 0 && board.Project.Issues.All(i => i.Blocks), "a later review that does not mention IS1 leaves it open");
        var closed = IssueRegistry.Assess(board, [Seen("IS1"), Seen("IS2")], silent);
        Check(closed.SequenceEqual(["IS1"]) && board.Project.Issues[0] is { Status: IssueStatus.Resolved } r && r.Resolution!.Contains("locked") && r.Resolution.Contains("app/Cart.php") && r.ResolvedFiles.ContainsKey("app/Cart.php"),
              "an assessment with evidence and its files closes it, and says why: " + board.Project.Issues[0].Resolution);
        Check(board.Project.Issues[1].Blocks, "one that the same review reports again stays open, whatever its assessment says");
        foreach (var (bad, what) in new[] { (Seen("IS1", "ok"), "no real evidence"), (new IssueAssessment("IS1", "The row is locked before the stock is read.", []), "no file"),
                 (Seen("IS1", files: ["app/Nothing.php"]), "a file that is not there"), (Seen("IS1", files: ["../outside.php"]), "a file outside the project"), (Seen("IS9"), "an unknown issue") })
        {
            board = Two();
            Check(IssueRegistry.Assess(board, [bad], new IssueChanges()).Count == 0 && board.Project.Issues[0].Blocks, $"{what}: nothing is closed");
        }
        board = Two(); board.Project.Issues[0].Status = IssueStatus.NeedsPerson;
        Check(IssueRegistry.Assess(board, [Seen("IS1")], new IssueChanges()).Count == 0, "what waits for the person's decision is not closed by a reviewer");

        board = new TaskBoard("flow", ws);
        VerificationRecord Run(string command, VerificationOutcome outcome) => new() { Command = command, Kind = "test", Outcome = outcome, Exit = outcome == VerificationOutcome.Passed ? 0 : 1 };
        VerifiedState State(params VerificationRecord[] runs) => new(new VerificationReport(new CodePrint("a", "a"), runs, null), null, null);
        IssueRegistry.Observe(board, State(Run("php artisan test", VerificationOutcome.Failed)));
        Check(IssueRegistry.Assess(board, [Seen("IS1")], new IssueChanges()).Count == 0 && board.Project.Issues[0].Blocks, "a failing check is closed by the check, never by an opinion");
        Check(IssueRegistry.Dismiss(board, "IS1") is not null, "and cannot be dismissed while it is run");
        IssueRegistry.Observe(board, State(Run("npm run build", VerificationOutcome.Passed)));
        Check(board.Project.Issues[0] is { Status: IssueStatus.NeedsPerson, CheckGone: true }, "a command taken off the list is not a fix: the issue stays, for the person");
        Check(IssueRegistry.Dismiss(board, "IS1") is null && board.Project.Issues[0].Status == IssueStatus.Dismissed, "who can then dismiss it");
    }

    Console.WriteLine("6. stored with the board");
    {
        var ws = Folder(); Write(ws, "a.php", "x");
        var board = new TaskBoard("flow", ws);
        IssueRegistry.Ingest(board, [Problem("R1", "broken", ["a.php"], title: "Broken")], "p1", none);
        IssueRegistry.Resolve(board, board.Project.Issues[0], "fixed");
        var json = board.ToJson();
        var back = TaskBoard.Parse(json, "flow", ws);
        Check(back.Project.Issues is [{ Id: "IS1", Title: "Broken", Status: IssueStatus.Resolved }] && back.ToJson() == json, "issues survive a restart (round trip)");
        var old = System.Text.RegularExpressions.Regex.Replace(new TaskBoard("flow", ws).ToJson(), "\"issues\"\\s*:\\s*\\[\\s*\\],?", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        Check(TaskBoard.Parse(old, "flow", ws).Project.Issues.Count == 0, "a board without issues loads");
        foreach (var (from, to) in new[] { ("\"IS1\"", "\"X1\""), ("\"Resolved\"", "\"Gone\""), ("\"Broken\"", "\"" + new string('a', 900) + "\"") })
        {
            var refused = false;
            try { TaskBoard.Parse(json.Replace(from, to), "flow", ws); } catch (InvalidDataException) { refused = true; }
            Check(refused, $"a board with an invalid issue ({from} changed) is refused");
        }
    }

    Console.WriteLine("7. the loop guard: one more round only while it can help and is paid for");
    {
        var policy = new RepairPolicy { Enabled = true, MaxRounds = 3, MaxCredits = 120 };
        RepairRound Round(string print, int resolved, string? failure = null) => new() { Print = print, Failure = failure, Resolved = [.. Enumerable.Range(1, resolved).Select(i => "IS" + i)] };
        Issue Open(int attempts = 0) => new() { Id = "IS9", Title = "Stale stock", Status = IssueStatus.Open, Attempts = attempts };
        HumanReason? Check1(IReadOnlyList<RepairRound> rounds, double spent = 0, int unpriced = 0, string print = "now", string? failure = null, int attempts = 0) =>
            LoopGuard.Check(policy, rounds, [Open(attempts)], spent, unpriced, print, failure);
        Check(Check1([]) is null && Check1([Round("a", 2)], spent: 40, attempts: 1) is null, "the first round, and steady progress below the limits, go on");
        Check(Check1([], unpriced: 1) is { Kind: HumanReasonKind.Budget }, "a cost that cannot be estimated stops it");
        Check(Check1([Round("a", 1)], spent: 120) is { Kind: HumanReasonKind.Budget } b && b.Text.Contains("120"), "the authorized credits are the limit");
        Check(Check1([Round("a", 1), Round("b", 1), Round("c", 1)]) is { Kind: HumanReasonKind.RoundLimit }, "no more rounds than authorized");
        Check(Check1([Round("a", 1)], attempts: 2) is { Kind: HumanReasonKind.NoProgress } stuck && stuck.Text.Contains("IS9") && stuck.Text.Contains("Stale stock"), "an issue that survived two attempts is named");
        Check(Check1([Round("same", 1)], print: "same") is { Kind: HumanReasonKind.NoProgress }, "a round that did not change the code");
        Check(Check1([Round("a", 0), Round("b", 0)]) is { Kind: HumanReasonKind.NoProgress }, "two rounds that resolved nothing");
        Check(Check1([Round("a", 1, "F1")], failure: "F1") is { Kind: HumanReasonKind.NoProgress }, "the same verification failure again");
    }

    Console.WriteLine("8. planning a round");
    {
        TaskBoard Board(ApprovalMode mode)
        {
            var b = new TaskBoard("flow", Folder());
            b.Project.DeveloperIds = ["agent-1"];
            (b.Project.Approval, b.Project.Status, b.Project.Phase) = (mode, ProjectStatus.Running, ProjectPhase.FinalReview);
            return b;
        }
        var board = Board(ApprovalMode.Autonomous);
        IssueRegistry.Ingest(board,
        [
            Problem("R42", "The cart reads the stock before it locks.", ["app/Cart.php"], title: "Cart stock", pattern: "read before lock"),
            Problem("R32", "The checkout reads the stock before it locks.", ["app/Checkout.php"], title: "Checkout stock", pattern: "read before lock"),
            Problem("R61", "Totals round twice.", ["app/Price.php"], title: "Rounding"),
            Problem("R59", "Rounding differs in the invoice.", ["app/Price.php"], title: "Invoice rounding"),
            Problem("R7", "Nothing shows the admin page is protected.", category: "unverified", title: "Admin protection"),
            Problem("R8", "Should guests be able to order?", category: "decision", title: "Guest orders"),
        ], "p", none);
        var repairable = RepairPlanner.Repairable(IssueRegistry.Blocking(board));
        Check(repairable.Select(i => i.Id).SequenceEqual(["IS1", "IS2", "IS3", "IS4", "IS5"]), "defects and missing evidence are repaired; a business decision is not: " + string.Join(",", repairable.Select(i => i.Id)));
        Check(RepairPlanner.Group(repairable).Select(g => string.Join("+", g.Select(i => i.Id))).SequenceEqual(["IS1+IS2", "IS3+IS4", "IS5"]), "issues that share a pattern or a file are one task");
        var (change, error) = RepairPlanner.Plan(board, null, null, repairable, 1);
        var tasks = change?.Corrective.Select(id => board.Get(id)!).ToList() ?? [];
        Check(error is null && tasks.Count == 3 && change!.Status == ChangeStatus.Fixing && change.ApprovedBy!.Contains("Autonomous repair") && tasks.All(t => t.State == TaskState.Pending), "Autonomous: three tasks, approved by the app: " + error);
        Check(tasks[0].Requirements.SequenceEqual(["R42", "R32"]) && tasks[0].Files.SequenceEqual(["app/Cart.php", "app/Checkout.php"]), "a task carries its issues' requirements and files only");
        Check(tasks[0].AcceptanceCriteria.Count == 3 && tasks[0].AcceptanceCriteria[0].Contains("IS1") && tasks[0].AcceptanceCriteria[2].Contains("same"), "one criterion per issue, and the same mistake elsewhere");
        Check(tasks[0].Description.Split("reads the stock before it locks").Length == 3 && tasks[0].Description.Contains("root cause") && tasks[0].Description.Contains("regression") && tasks[0].Description.Contains("unrelated"), "each problem once; root cause, sweep and regression tests are asked for");
        Check(tasks[2].Description.Contains("test") && tasks[2].Description.Contains("only if"), "missing evidence asks for a test, and changes the application only if it shows a defect");
        Check(change.Issues.SequenceEqual(["IS1", "IS2", "IS3", "IS4", "IS5"]) && board.Project.FinalOwed, "the change names its issues and the final review is owed");
        var supervised = Board(ApprovalMode.Supervised);
        IssueRegistry.Ingest(supervised, [Problem("R1", "broken")], "p", none);
        var (waiting, _) = RepairPlanner.Plan(supervised, null, null, RepairPlanner.Repairable(IssueRegistry.Blocking(supervised)), 1);
        Check(waiting!.Status == ChangeStatus.Planned && supervised.Get(waiting.Corrective[0])!.State == TaskState.Proposed, "Supervised: planned, and it waits for the person");
        var many = Board(ApprovalMode.Autonomous);
        IssueRegistry.Ingest(many, [.. Enumerable.Range(1, 9).Select(i => Problem("R" + i, "problem number " + i, [$"app/f{i}.php"]))], "p", none);
        Check(RepairPlanner.Group(IssueRegistry.Blocking(many)).Count == 5 && RepairPlanner.Group(IssueRegistry.Blocking(many)).Sum(g => g.Count) == 9, "never more than five tasks a round");
    }

    Console.WriteLine("8c. a repair that is over a structural limit is split into smaller tasks, never rejected");
    {
        TaskBoard Board()
        {
            var b = new TaskBoard("flow", Folder());
            b.Project.DeveloperIds = ["agent-1"];
            (b.Project.Approval, b.Project.Status, b.Project.Phase) = (ApprovalMode.Autonomous, ProjectStatus.Running, ProjectPhase.FinalReview);
            return b;
        }
        string[] Files(string stem, int count) => [.. Enumerable.Range(1, count).Select(i => $"app/{stem}{i}.php")];
        string Criteria(TaskBoard b, Change c) => string.Join("\n", c.Corrective.Select(id => string.Join("\n", b.Get(id)!.AcceptanceCriteria)));

        // what stopped the real project: two issues that share a file, 12 files together (the limit of a task is 10)
        var board = Board();
        IssueRegistry.Ingest(board,
        [
            Problem("R21", "An overlapping cart request discards the session.", [.. Files("a", 9)], title: "Cart session"),
            Problem("R42", "The seeder keeps a known password.", ["app/a9.php", "app/b1.php", "app/b2.php", "app/b3.php"], title: "Seeder password"),
        ], "p", none);
        var repairable = RepairPlanner.Repairable(IssueRegistry.Blocking(board));
        Check(RepairPlanner.Group(repairable).Count == 1, "the two issues are one group: they share a file");
        var (change, error) = RepairPlanner.Plan(board, null, null, repairable, 1);
        var tasks = change?.Corrective.Select(id => board.Get(id)!).ToList() ?? [];
        Check(error is null && change is not null && tasks.Count == 2 && tasks.All(t => t.Files.Count <= 10), "split in two tasks of at most 10 files: " + error);
        Check(tasks.SelectMany(t => t.Files).Distinct().Count() == 12 && change!.Issues.SequenceEqual(["IS1", "IS2"]) && board.Project.Issues.All(i => i.Status == IssueStatus.Fixing), "every file and every issue is in the round");
        var all = change is null ? "" : Criteria(board, change);
        Check(all.Split("IS1 is fixed").Length == 2 && all.Split("IS2 is fixed").Length == 2 && tasks.All(t => t.AcceptanceCriteria.Any(c => c.Contains("same mistake"))), "each issue's criterion is in exactly one task, and each task keeps the sweep criterion");
        Check(tasks.Select(t => t.Title).Distinct().Count() == 2 && tasks.All(t => t.State == TaskState.Pending), "distinct titles; Autonomous approved them");

        // one issue with more files than a task may name: its files are shared out, the parts run in order, and the last one holds the whole criterion
        var one = Board();
        IssueRegistry.Ingest(one, [Problem("R1", "The checkout validates nothing.", [.. Files("c", 15)], title: "Checkout validation")], "p", none);
        var (split, splitError) = RepairPlanner.Plan(one, null, null, RepairPlanner.Repairable(IssueRegistry.Blocking(one)), 1);
        var parts = split?.Corrective.Select(id => one.Get(id)!).ToList() ?? [];
        Check(splitError is null && parts.Count == 2 && parts.All(t => t.Files.Count <= 10) && parts.SelectMany(t => t.Files).Distinct().Count() == 15, "an issue of 15 files: two tasks that together name all of them: " + splitError);
        Check(parts.Count == 2 && parts[1].Dependencies.SequenceEqual([parts[0].Id]) && parts[0].Dependencies.Count == 0, "the second part depends on the first");
        Check(parts.Count == 2 && parts.All(t => t.AcceptanceCriteria.Any(c => c.Contains("IS1"))) && parts[1].AcceptanceCriteria.Any(c => c.StartsWith("IS1 is fixed: Checkout validation")), "every part says what of IS1 it fixes; the last holds the whole criterion");

        // a round is never more than the cap: what does not fit waits for the next round, open
        var many = Board();
        IssueRegistry.Ingest(many, [.. Enumerable.Range(1, 8).Select(i => Problem("R" + i, "problem number " + i, [.. Files("m" + i + "_", 12)], title: "Big " + i))], "p", none);
        var (capped, cappedError) = RepairPlanner.Plan(many, null, null, RepairPlanner.Repairable(IssueRegistry.Blocking(many)), 1);
        var inRound = capped?.Issues ?? [];
        Check(cappedError is null && capped!.Corrective.Count is > 0 and <= RepairPlanner.MaxRoundTasks && inRound.Count is > 0 and < 8, $"a round of big issues holds at most {RepairPlanner.MaxRoundTasks} tasks: {capped?.Corrective.Count} tasks for {inRound.Count} issue(s) {cappedError}");
        Check(many.Project.Issues.Where(i => !inRound.Contains(i.Id)).All(i => i.Status == IssueStatus.Open && i.Attempts == 0), "the issues left out are still open, not lost, and no attempt is counted for them");

        // the check the planner makes before anything is added is the one the board makes
        var eleven = new ProjectManager.PlannedTask("repair1", "Repair 1: x", "d", "High", ["IS1 is fixed"], [], "agent-1") { Files = [.. Files("z", 11)] };
        Check(ProjectManager.Problem(eleven) == "files: at most 10." && ProjectManager.Problem(eleven with { Files = [.. Files("z", 10)] }) is null, "the same rule, asked before the tasks are made: " + ProjectManager.Problem(eleven));
    }

    Console.WriteLine("8b. closing a round");
    {
        IssueStatus After(string now)
        {
            var b = new TaskBoard("flow", Folder());
            b.Project.DeveloperIds = ["agent-1"];
            IssueRegistry.Ingest(b, [Problem("R1", "broken")], "p", none);
            b.Project.Issues[0].Status = IssueStatus.Fixing;
            b.Project.RepairState = new RepairState { Rounds = [new RepairRound { Number = 1, Print = "before", Issues = ["IS1"] }] };
            RepairPlanner.Close(b, now);
            return b.Project.Issues[0].Status;
        }
        Check(After("after") == IssueStatus.FixedUnverified, "the code changed and nothing judged the issue yet: fixed, not verified");
        Check(After("before") == IssueStatus.Open, "a round that did not change the code fixed nothing: the issue stays open");
    }

    Console.WriteLine("8d. a round's outcome is what the registry says now, not what it said when the round closed");
    {
        // the real case: rounds 2 and 3 closed before the final review judged their fixes, and the review then resolved them; a new finding must not be refused for it
        var b = new TaskBoard("flow", Folder());
        b.Project.DeveloperIds = ["agent-1"];
        IssueRegistry.Ingest(b, [Problem("R1", "first", title: "First"), Problem("R2", "second", title: "Second"), Problem("R3", "third", title: "Third")], "p", none);
        IssueRegistry.Resolve(b, b.Project.Issues[0], "the final review confirmed it");
        IssueRegistry.Resolve(b, b.Project.Issues[1], "the final review confirmed it");
        b.Project.RepairState = new RepairState { Rounds =
        [
            new RepairRound { Number = 1, Print = "a", Issues = ["IS1"], Resolved = [], CreditsAtStart = 0, CreditsAtEnd = 10 },
            new RepairRound { Number = 2, Print = "b", Issues = ["IS2"], Resolved = [], CreditsAtStart = 10, CreditsAtEnd = 20 },
        ] };
        var policy = new RepairPolicy { Enabled = true, MaxRounds = 4, MaxCredits = 100 };
        var third = RepairPlanner.Repairable(IssueRegistry.Blocking(b));
        Check(LoopGuard.Check(policy, b.Project.RepairState.Rounds, third, 20, 0, "c", null)?.Kind == HumanReasonKind.NoProgress, "as stored, the two rounds look like nothing was resolved (the refusal the person met)");
        RepairPlanner.Refresh(b);
        var rounds = b.Project.RepairState.Rounds;
        Check(rounds[0].Resolved.SequenceEqual(["IS1"]) && rounds[1].Resolved.SequenceEqual(["IS2"]), "each round shows what it resolved in the end");
        Check(LoopGuard.Check(policy, rounds, third, 20, 0, "c", null) is null, "and a new finding is repaired");
        rounds.Add(new RepairRound { Number = 3, Print = "c", Issues = ["IS3"], Resolved = [], CreditsAtStart = 20, CreditsAtEnd = 30 });
        RepairPlanner.Refresh(b);
        Check(rounds[2].Resolved.Count == 0 && LoopGuard.Check(policy, rounds, third, 30, 0, "d", null) is null, "a round whose issue is still open resolved nothing, and one such round does not stop the next");
        rounds.Add(new RepairRound { Number = 4, Print = "d", Issues = ["IS3"], Resolved = [], CreditsAtStart = 30, CreditsAtEnd = 40 });
        RepairPlanner.Refresh(b);
        Check(LoopGuard.Check(new RepairPolicy { Enabled = true, MaxRounds = 9, MaxCredits = 100 }, rounds, third, 40, 0, "e", null)?.Kind == HumanReasonKind.NoProgress, "two rounds that really resolved nothing still stop it");
    }

    Console.WriteLine("9. the policy is the person's authorization");
    {
        var ws = Folder();
        var board = new TaskBoard("flow", ws);
        RepairPolicy P(int rounds = 3, double credits = 120) => new() { Enabled = true, MaxRounds = rounds, MaxCredits = credits };
        Check(board.SetRepair(P())!.Contains("verification"), "refused without authorized verification commands");
        board.SetVerifyCommands("test: php artisan test");
        Check(board.SetRepair(P(rounds: 0)) is not null && board.SetRepair(P(rounds: 11)) is not null && board.SetRepair(P(credits: 0)) is not null && board.SetRepair(P(credits: double.NaN)) is not null, "rounds are 1 to 10 and the credits a positive number");
        Check(board.SetRepair(P()) is null && board.Project.Repair!.MaxRounds == 3, "saved");
        var back = TaskBoard.Parse(board.ToJson(), "flow", ws);
        Check(back.Project.Repair is { Enabled: true, MaxRounds: 3, MaxCredits: 120 }, "it survives a restart");
        board.Project.RepairState = new RepairState { Reason = "RoundLimit" };
        IssueRegistry.Ingest(board, [Problem("R1", "broken")], "p", none);
        board.Project.Issues[0].Attempts = 2;
        Check(board.SetRepair(P(credits: 60)) is null && board.Project.RepairState is null && board.Project.Issues[0].Attempts == 0, "saving again authorizes afresh from now");
        var next = new TaskBoard("flow", Folder());
        next.SetVerifyCommands("test: php artisan test");
        next.SetRepair(P());
        Check(next.BeginProject() is null && next.Project.Repair is { Enabled: true }, "authorized before Start, it holds for the project that starts");
        next.Project.Status = ProjectStatus.Stopped;
        next.ResetProject();
        Check(next.Project.Status == ProjectStatus.Idle && next.Project.Repair is null, "a reset takes the authorization back: a new project is authorized anew");
    }

    Console.WriteLine("10. recovering a project of the previous version: what the stored final reviews become");
    {
        var board = new TaskBoard("flow", Folder());
        board.Project.DeveloperIds = ["agent-1"];
        var done = new List<TaskItem>();
        foreach (var title in new[] { "Cart", "Prices", "Fix the stale stock" })
        {
            board.Add(new TaskInput(title, "d", TaskPriority.Medium, ["works"], [], "agent-1", TaskState.Pending), new HashSet<string> { "agent-1" }, out var t);
            (t!.State, t.ReviewApproved, t.CompletedAt) = (TaskState.Completed, true, new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc));
            done.Add(t);
        }
        done[2].CompletedAt = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        ChangeFlow.Add(board, new Change { Kind = ChangeKind.Bug, Status = ChangeStatus.Fixing, Text = "fix the review", Requirements = ["R2"], Corrective = [done[2].Id] });
        (board.Project.Status, board.Project.Phase, board.Project.Mode) = (ProjectStatus.NeedsAttention, ProjectPhase.FinalReview, ProjectMode.Waterfall);
        string Review(bool approved, params (string R, string Text)[] problems) => System.Text.Json.JsonSerializer.Serialize(new { approved, feedback = "", problems = problems.Select(x => new { requirement = x.R, problem = x.Text }) });
        StepRecord Final(int hour, string output) => new() { Type = "agent", Name = "Reviewer", TaskPhase = "final-review", Status = "Completed", StartedAt = new DateTime(2026, 12, 7, hour, 0, 0, DateTimeKind.Utc), Output = output };
        var record = new ExecutionRecord { Id = "20261207T100000Z-aaaaaaaa", Workflow = "flow", Steps =
        [
            Final(11, Review(false, ("R2", "A stale form overwrites the stock."), ("R3", "Totals round twice."), ("R9", "Concurrent registration fails."))),
            Final(13, Review(false, ("R9", "Concurrent registration fails."), ("R5", "The browser behaviour could not be verified."))),
        ] };
        var before = board.ToJson();
        var preview = RepairRecovery.Preview(board, record);
        Check(preview.Blocker!.Contains("verification"), "it needs the saved verification commands first: " + preview.Blocker);
        board.SetVerifyCommands("test: php artisan test");
        Check(RepairRecovery.Preview(board, record).Blocker!.Contains("repair"), "and the saved repair authorization");
        board.Project.Status = ProjectStatus.Stopped; board.SetRepair(new RepairPolicy { Enabled = true, MaxCredits = 120 }); board.Project.Status = ProjectStatus.NeedsAttention;
        before = board.ToJson();
        preview = RepairRecovery.Preview(board, record);
        Check(preview.Blocker is null && preview.Reviews == 2 && board.ToJson() == before, "the preview changes nothing: " + preview.Blocker);
        Check(preview.Open.Select(f => f.Requirement).SequenceEqual(["R9", "R5"]) && preview.Open[1].Category == "unverified" && preview.Open[0].Category == "defect", "the latest review's findings are open; 'could not be verified' is missing evidence, not a defect");
        Check(preview.Fixed is [{ Requirement: "R2", CoveredBy: "CH1" }], "an earlier finding whose reviewed fix came after it is fixed, to be verified");
        Check(preview.Unconfirmed.Select(f => f.Requirement).SequenceEqual(["R3"]) && preview.Changes.SequenceEqual(["CH1"]), "one the latest review no longer names and no change covers is left for the next review; one repeated later is counted once");
        RepairRecovery.Fill(board, preview, "print");
        var issues = board.Project.Issues;
        Check(issues.Count == 4 && issues.Count(i => i.Status == IssueStatus.Open) == 2 && issues.Count(i => i.Status == IssueStatus.FixedUnverified) == 2 && issues.Single(i => i.Requirements.Contains("R2")).ChangeIds.SequenceEqual(["CH1"]), "the registry is filled: " + string.Join(",", issues.Select(i => i.Status)));
        Check(RepairRecovery.Preview(board, record).Blocker!.Contains("already"), "a second recovery changes nothing");
        Check(RepairRecovery.Preview(board, null).Blocker is not null, "without the stored history there is nothing to recover from");
    }
}
finally { try { Directory.Delete(temp, true); } catch (Exception) { } }

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
