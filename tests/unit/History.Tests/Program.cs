// Tests of the Execution History presentation (HistoryView.cs): what a step IS (Architecture, Planning, Implementation, Correction, Task Review, Final Review), the difference between "the agent ran" and
// "the work was approved", task titles, project iterations, newest-first grouping, the pinned Final Review, filters and search - all from what is already stored, and without changing it.
// Pure: no agents, no AI. Run: dotnet run --project tests/unit/History.Tests
var temp = Path.Combine(Path.GetTempPath(), "aio-hist-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(temp);
Environment.SetEnvironmentVariable("AIORCHESTRATOR_TASKS", Path.Combine(temp, "tasks"));
var failures = 0;
void Check(bool ok, string what, object? got = null) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what + (ok || got is null ? "" : "   got: " + got)); if (!ok) failures++; }

var t0 = new DateTime(2026, 12, 6, 17, 0, 0, DateTimeKind.Utc);
StepRecord S(int minute, string? phase, string name, string? task = null, string status = "Completed", string? decision = null, string? output = null, string? input = null, int? round = null, string? error = null, string type = "agent", int dayOffset = 0) =>
    new() { Type = type, NodeId = name, Name = name, StartedAt = t0.AddDays(dayOffset).AddMinutes(minute), DurationMs = 30_000, Status = status, Decision = decision, Output = output, Input = input, TaskId = task, TaskPhase = phase, TaskRound = round, Error = error };

const string ReqText = "Build a shop.\n- [R1] Users browse the catalog\n- [R2] Users pay at checkout\n- [R3] Admins see orders";
const string Done = """{"status":"done","summary":"Added the cart page","filesChanged":["src/cart.cs"],"commands":[],"decisions":[],"limitations":[],"openIssues":[],"notesForNext":""}""";
const string SentBack = """{"approved":false,"criteria":[{"id":"AC1","met":false,"details":"the total is wrong"}],"tests":[{"id":"T1","result":"failed","details":"expected 3"}],"problems":[{"criterion":"AC1","file":"src/cart.cs","problem":"Quantities are ignored"}],"feedback":"Fix the total."}""";
const string Approved = """{"approved":true,"criteria":[{"id":"AC1","met":true,"details":""}],"tests":[],"problems":[],"feedback":""}""";
const string FinalBad = """{"approved":false,"problems":[{"requirement":"R2","problem":"Checkout charges twice"},{"requirement":"R3","problem":"No orders page"},{"requirement":"","problem":"The README is empty"}],"feedback":"Not ready."}""";
const string FinalGood = """{"approved":true,"problems":[],"feedback":"All good."}""";

ExecutionRecord Project()
{
    return new ExecutionRecord
    {
        Id = "20261206T170000Z-aaaaaaaa", Workflow = "wf", Requirements = "Build a shop.", StartedAt = t0, EndedAt = t0.AddDays(1).AddHours(1), Status = "Failed",
        Steps =
        [
            S(0, "architect", "Architect", status: "Failed", output: "not json", error: "the answer does not match its contract."),
            S(1, "architect", "Architect", decision: "Architect answer valid (format corrected)", output: """{"summary":"A small web shop"}"""),
            S(2, "plan", "Planner", decision: "2 task(s) created, 0 duplicate(s) skipped, 0 requirement(s) deferred"),
            S(3, "implement", "Dev", "task-1", decision: "Developer answer valid", output: Done, input: "Do it.\nTask task-1: Shopping cart\nPriority: High\nAcceptance criteria:\n- [AC1] the total counts quantities\n", round: 0),
            S(4, "review", "Rev", "task-1", decision: "task-1 sent back", output: SentBack, input: "Review.\nTask task-1: Shopping cart\nPriority: High\nAcceptance criteria:\n- [AC1] the total counts quantities\nRequired tests:\n- [T1] total of two items\n"),
            S(5, "implement", "Dev", "task-1", decision: "Developer answer valid", output: Done, round: 1),
            S(6, "review", "Rev", "task-1", decision: "task-1 approved", output: Approved),
            S(7, "final-review", "Rev", decision: "final review: problems found", output: FinalBad, input: ReqText),
            // the next day: the bug the person reported is fixed (task-2), then the final review is asked again and does not answer in the format
            S(10, "implement", "Dev", "task-2", decision: "Developer answer valid", output: Done, input: "Task task-2: Fix: checkout charges twice\nPriority: High\n", round: 0, dayOffset: 1),
            S(11, "review", "Rev", "task-2", decision: "task-2 approved", output: Approved, dayOffset: 1),
            S(12, "final-review", "Rev", decision: "final review: problems found", output: FinalBad, input: ReqText, dayOffset: 1),
            S(13, "final-review", "Rev", status: "Failed", output: "oops", error: "the answer does not match its contract.", dayOffset: 1),
        ],
    };
}
TaskBoard Board(ExecutionRecord r)
{
    var b = new TaskBoard("wf", Path.Combine(temp, "ws"));
    var agents = new HashSet<string> { "agent-1" };
    b.Add(new TaskInput("Cart (renamed since)", "d", TaskPriority.Medium, ["works"], [], "agent-1", TaskState.Pending), agents, out _);
    b.Add(new TaskInput("Fix: checkout charges twice", "d", TaskPriority.Medium, ["works"], [], "agent-1", TaskState.Pending), agents, out _);
    b.Project.ExecutionId = r.Id;
    b.Project.Changes = [new Change { Id = "CH1", Kind = ChangeKind.Bug, Status = ChangeStatus.Fixing, Text = "Checkout charges twice", ReportedAt = t0.AddHours(2), Corrective = ["task-2"] }];
    return b;
}

Console.WriteLine("-- what each step is, and newest first");
var record = Project();
var stored = record.ToJson();
var view = HistoryView.Build(record, Board(record));
Check(view.Entries.Count == 12, "every stored step is shown", view.Entries.Count);
Check(view.Entries.Select(e => e.Number).SequenceEqual(Enumerable.Range(1, 12).Reverse()), "newest first, each keeping its number in the stored order", string.Join(",", view.Entries.Select(e => e.Number)));
HistoryEntry N(int number) => view.Entries.Single(e => e.Number == number);
Check(N(2).Kind == StepKind.Architecture && N(3).Kind == StepKind.Planning, "Architecture and Planning");
Check(N(4).Kind == StepKind.Implementation && N(6).Kind == StepKind.Correction, "a second attempt after a rejection is a Correction", N(6).Kind);
Check(N(9).Kind == StepKind.Correction, "the corrective task of a bug report is a Correction too", N(9).Kind);
Check(N(5).Kind == StepKind.TaskReview && N(8).Kind == StepKind.FinalReview, "Task Review and Final Review");

Console.WriteLine("-- the agent ran vs the work was approved");
Check(N(5).Step.Status == "Completed" && N(5).Outcome == StepOutcome.Rejected && N(5).OutcomeLabel == "Changes requested" && N(5).Tone == "bad", "a review that ran fine and sent the task back is not a success", N(5).OutcomeLabel);
Check(N(7).Outcome == StepOutcome.Approved && N(7).Tone == "good", "an approval is the only green");
Check(N(8).Outcome == StepOutcome.Rejected && N(8).OutcomeLabel == "Problems found", "a rejected Final Review says Problems found", N(8).OutcomeLabel);
Check(N(4).Outcome == StepOutcome.Done && N(4).Tone == "info", "finished implementation is not shown as approved", N(4).Tone);
Check(N(1).Outcome == StepOutcome.BadFormat && N(1).Tone == "warn", "an answer in the wrong format is said so", N(1).OutcomeLabel);
Check(N(8).Summary.Contains("3 problem"), "the summary says how many problems", N(8).Summary);
Check(N(4).Summary.Contains("Added the cart page"), "the implementation's own summary is shown first", N(4).Summary);
Check(N(5).Findings.Count == 2 && N(5).Findings[0].Problem == "Quantities are ignored" && N(5).Findings[0].Title == "the total counts quantities" && N(5).Findings[1].Title == "total of two items", "review findings name the criterion and the failed test in words", string.Join(" | ", N(5).Findings.Select(f => f.Ref + ":" + f.Title)));

Console.WriteLine("-- task titles");
Check(N(4).TaskTitle == "Shopping cart", "the title the task had when it ran", N(4).TaskTitle);
Check(N(6).TaskTitle == "Shopping cart" && N(7).TaskTitle == "Shopping cart", "a step without it in its input takes it from the task's other steps", N(7).TaskTitle);
Check(N(4).Title.Contains("Shopping cart") && !N(4).Title.Contains("task-1"), "the headline has the title, not the internal id", N(4).Title);
var noInputs = Project(); foreach (var s in noInputs.Steps) s.Input = null;
Check(HistoryView.Build(noInputs, Board(noInputs)).Entries.Single(e => e.Number == 4).TaskTitle == "Cart (renamed since)", "without inputs the board names it");
Check(HistoryView.Build(noInputs).Entries.Single(e => e.Number == 4).TaskTitle == "Task 1", "without anything: 'Task 1'");

var recheck = Project(); recheck.Steps = [S(0, "implement", "Dev", "task-9", output: Done, input: "Task task-9: Re-check CH3: task-1 Shopping cart\nPriority: High\n")];
var rt = HistoryView.Build(recheck).Entries.Single().Title;
Check(rt == "Re-check CH3: Shopping cart", "the internal id inside a re-check's title is left out", rt);

Console.WriteLine("-- iterations and dates");
Check(view.Entries.Where(e => e.Number <= 8).All(e => e.Iteration == 1) && view.Entries.Where(e => e.Number >= 9).All(e => e.Iteration == 2), "the first build is iteration 1; the bug fix and what follows are iteration 2", string.Join(",", view.Entries.Select(e => e.Number + ":" + e.Iteration)));
Check(view.Iterations.Count == 2 && view.Iterations[1].Label.StartsWith("Bug CH1"), "iterations are named like on the Dashboard", string.Join(" / ", view.Iterations.Select(i => i.Label)));
var days = HistoryView.Group(view.Entries, oldestFirst: false);
Check(days.Count == 2 && days[0].Date > days[1].Date && days[0].Groups.Single().Iteration == 2 && days[1].Groups.Single().Iteration == 1, "grouped by date and iteration, newest first", days.Count);
var oldest = HistoryView.Group(view.Entries, oldestFirst: true);
Check(oldest[0].Groups[0].Entries[0].Number == 1, "oldest first on request");
var other = Board(record); other.Project.ExecutionId = "20260101T000000Z-bbbbbbbb";
Check(HistoryView.Build(record, other).Entries.All(e => e.Iteration is null), "a board of another execution is not used");

Console.WriteLine("-- the latest Final Review");
var latest = view.LatestFinalReview!;
Check(latest.Number == 11, "the newest Final Review that decided something is pinned, not the later unreadable attempt", latest.Number);
Check(view.LaterFinalAttempt, "and the later attempt is mentioned");
Check(latest.Findings.Count == 3 && latest.Findings[0].Ref == "R2" && latest.Findings[0].Title == "Users pay at checkout" && latest.Findings[2].Ref == "" && latest.Feedback == "Not ready.", "all its findings, each with its requirement in words", string.Join(" | ", latest.Findings.Select(f => f.Ref + ":" + f.Title)));
Check(latest.ReportText.Contains("Problems found") && latest.ReportText.Contains("Checkout charges twice") && latest.ReportText.Contains("No orders page") && latest.ReportText.Contains("The README is empty") && latest.ReportText.Contains("Not ready."), "the copied report has everything", latest.ReportText);
var approvedLast = Project(); approvedLast.Steps.Add(S(20, "final-review", "Rev", decision: "final review: approved", output: FinalGood, dayOffset: 1));
var av = HistoryView.Build(approvedLast);
Check(av.LatestFinalReview!.Outcome == StepOutcome.Approved && av.LatestFinalReview.Findings.Count == 0 && !av.LaterFinalAttempt && av.StepsAfterFinalReview == 0, "an approved Final Review");
var worked = Project(); worked.Steps.Add(S(30, "implement", "Dev", "task-2", output: Done, dayOffset: 1));
Check(HistoryView.Build(worked).StepsAfterFinalReview > 0, "work that ran after it is counted: the report may be out of date");

Console.WriteLine("-- filters and search");
int[] Numbers(HistoryFilter f) => [.. view.Filter(f).Select(e => e.Number).Order()];
Check(Numbers(new(Agent: "Planner")).SequenceEqual([3]), "by agent");
Check(Numbers(new(Task: "task-1")).SequenceEqual([4, 5, 6, 7]), "by task");
Check(Numbers(new(Iteration: "2")).SequenceEqual([9, 10, 11, 12]), "by iteration");
Check(Numbers(new(Kind: nameof(StepKind.FinalReview))).SequenceEqual([8, 11, 12]), "by execution type");
Check(Numbers(new(Outcome: nameof(StepOutcome.Rejected))).SequenceEqual([5, 8, 11]), "by result");
Check(Numbers(new(Search: "CHARGES twice")).SequenceEqual([8, 9, 10, 11]), "search finds titles, reports, inputs and outputs, in any case", string.Join(",", Numbers(new(Search: "CHARGES twice"))));
Check(Numbers(new(Task: "task-1", Outcome: nameof(StepOutcome.Approved))).SequenceEqual([7]), "filters combine");
Check(new HistoryFilter().IsEmpty && !new HistoryFilter(Search: "x").IsEmpty && Numbers(new()).Length == 12, "no filter shows everything");

Console.WriteLine("-- times a person can read");
string D(double seconds) => HistoryView.Duration(TimeSpan.FromSeconds(seconds));
Check(D(0.4) == "400 ms" && D(1.84) == "1.8 s" && D(65) == "1 min 5 s" && D(3600) == "1 h 0 min" && D(88_200) == "24 h 30 min" && D(-5) == "0 ms", "short runs as before, long ones in minutes and hours", string.Join(" / ", D(0.4), D(1.84), D(65), D(3600), D(88_200)));
Check(HistoryView.DayLabel(default, t0) == "Date not recorded" && HistoryView.Time(default) == "—", "a record without dates does not claim the year 1");
Check(HistoryView.DayLabel(new DateTime(2026, 12, 7), new DateTime(2026, 12, 7)) == "Today · Monday 7 December 2026" && HistoryView.DayLabel(new DateTime(2026, 12, 6), new DateTime(2026, 12, 7)).StartsWith("Yesterday · "), "today and yesterday are named");

Console.WriteLine("-- the stored data is not touched");
Check(record.ToJson() == stored, "the record is unchanged");

Console.WriteLine("-- an approval the app did not accept, a blocked developer, stopped runs");
var odd = Project();
odd.Steps =
[
    S(0, "review", "Rev", "task-1", decision: "task-1 approved", output: Approved),
    S(1, "implement", "Dev", "task-1", output: """{"status":"blocked","summary":"No database","openIssues":["no server"]}""", input: "The review's approval was not accepted: AC1 is covered by a browser check without a passing run that still holds.", round: 1),
    S(2, "implement", "Dev", "task-1", status: "Cancelled", error: "Cancelled by user."),
    S(3, "review", "Rev", "task-1", status: "Interrupted"),
    S(4, "implement", "Dev", "task-1", status: "Failed", error: "codex exec failed\nstack"),
];
var ov = HistoryView.Build(odd);
HistoryEntry O(int number) => ov.Entries.Single(e => e.Number == number);
Check(O(1).Outcome == StepOutcome.Rejected && O(1).OutcomeLabel == "Approval not accepted", "an approval that did not hold is not shown as approved", O(1).OutcomeLabel);
Check(O(2).Outcome == StepOutcome.Blocked && O(2).Tone == "warn" && O(2).Summary.Contains("No database"), "a blocked developer", O(2).Summary);
Check(O(3).Outcome == StepOutcome.Cancelled && O(4).Outcome == StepOutcome.Interrupted && O(5).Outcome == StepOutcome.Failed && O(5).Summary.Contains("codex exec failed"), "cancelled, interrupted, failed", O(5).Summary);
Check(ov.LatestFinalReview is null, "no Final Review: nothing pinned");

Console.WriteLine("-- ordinary workflow runs and sparse old records");
var plain = new ExecutionRecord { Id = "20261201T000000Z-cccccccc", Workflow = "Untitled", Steps = [S(0, null, "Architect", output: "A plan"), S(1, null, "Is it ok?", type: "if", decision: "score > 5 → True"), S(2, null, "Loop", type: "loop", output: "Iteration 1/3"), new StepRecord { Name = "x" }] };
var pv = HistoryView.Build(plain);
Check(pv.Entries.Single(e => e.Number == 1).Kind == StepKind.Agent && pv.Entries.Single(e => e.Number == 2).Kind == StepKind.Condition && pv.Entries.Single(e => e.Number == 3).Kind == StepKind.Loop, "agent, condition and loop steps");
Check(pv.Entries.All(e => e.Iteration is null) && pv.Entries.Single(e => e.Number == 1).Title == "Architect" && !pv.IsProject, "no project iterations; the step is named after the agent");
Check(pv.Entries.Count == 4 && HistoryView.Group(pv.Entries, false).Sum(d => d.Groups.Sum(g => g.Entries.Count)) == 4, "a step with nothing in it still shows");
var damaged = Project(); damaged.Steps = [S(0, "final-review", "Rev", decision: "final review: problems found", output: "{\"approved\":false,\"problems\":\"nonsense\"}"), S(1, "review", "Rev", "task-1", output: "{broken")];
var dv = HistoryView.Build(damaged);
Check(dv.LatestFinalReview!.Outcome == StepOutcome.Rejected && dv.LatestFinalReview.Findings.Count == 0 && dv.Entries.Single(e => e.Number == 2).Outcome == StepOutcome.NoDecision, "unreadable reports break nothing", dv.Entries.Single(e => e.Number == 2).Outcome);

Console.WriteLine("-- finding the board of an execution (read only)");
var saved = Board(record);
TaskStore.Save(saved);
var file = Directory.GetFiles(Path.Combine(temp, "tasks"), "*.json", SearchOption.AllDirectories).Single();
var before = File.ReadAllText(file);
Check(TaskStore.FindByExecution("wf", record.Id)?.Tasks.Count == 2, "found by the execution id");
Check(TaskStore.FindByExecution("wf", "20260101T000000Z-dddddddd") is null && TaskStore.FindByExecution("none", record.Id) is null && TaskStore.FindByExecution("..\\x", record.Id) is null, "nothing for another execution, an unknown or an unsafe workflow name");
File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!, "ws-damaged.json"), "{");
Check(TaskStore.FindByExecution("wf", record.Id) is not null && File.ReadAllText(file) == before, "a damaged neighbour is ignored and nothing is written");

try { Directory.Delete(temp, true); } catch (IOException) { }
Console.WriteLine("a final review finding shows its own title");
{
    var titled = Project();
    titled.Steps = [S(0, "final-review", "Rev", decision: "final review: problems found", output: """{"approved":false,"feedback":"","problems":[{"requirement":"R1","problem":"the cart forgets","title":"Cart forgets items"}]}""")];
    var finding = HistoryView.Build(titled).LatestFinalReview!.Findings.Single();
    Check(finding is { Ref: "R1", Title: "Cart forgets items", Problem: "the cart forgets" }, "the finding's title is shown, with its requirement id: " + finding.Title);
}

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;
