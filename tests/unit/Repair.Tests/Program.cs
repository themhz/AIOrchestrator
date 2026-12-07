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
        var closed = IssueRegistry.Observe(board, passed);
        Check(closed.Resolved.SequenceEqual(["IS1"]) && board.Project.Issues[0].Status == IssueStatus.Resolved, "the command passes: the issue is resolved");
        var infra = new VerifiedState(new VerificationReport(new CodePrint("c", "c"), [Run("php artisan test", VerificationOutcome.Infrastructure)], "no network"), null, "no network");
        Check(IssueRegistry.Observe(board, infra) is { New.Count: 0, Reopened.Count: 0 } && board.Project.Issues[0].Status == IssueStatus.Resolved, "an environment failure is never an issue of the application");
    }

    Console.WriteLine("5. after a review: what it no longer reports");
    {
        var board = new TaskBoard("flow", Folder());
        IssueRegistry.Ingest(board, [Problem("R1", "one"), Problem("R2", "two")], "p1", none);
        var later = IssueRegistry.Ingest(board, [Problem("R2", "two", issue: "IS2")], "p2", none);
        Check(IssueRegistry.ResolveUnreported(board, later).SequenceEqual(["IS1"]) && board.Project.Issues[0].Status == IssueStatus.Resolved && board.Project.Issues[1].Status == IssueStatus.Open,
              "an open review issue the verified review no longer reports is resolved; the reported one stays open");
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
}
finally { try { Directory.Delete(temp, true); } catch (Exception) { } }

Console.WriteLine(failures == 0 ? "\nALL PASSED" : $"\n{failures} FAILED");
return failures == 0 ? 0 : 1;
