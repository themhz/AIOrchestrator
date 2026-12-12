using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

// Autonomous repair (Phase 5): what the app does by itself after a failed verification or a rejected final review, and when it stops. Plain C#, no agent
// decides any of it. One round is one change (like a bug report) with corrective tasks for the open issues of the registry; it runs like any change, and the
// app verifies and reviews again. It only exists while the person saved a policy for it: that IS the authorization, in rounds and estimated credits.
public sealed class RepairPolicy
{
    public const int DefaultRounds = 3, MaxRoundsLimit = 10;
    public const double ProposedCredits = 120;
    public const int ProposedContext = 12_000;

    public bool Enabled { get; set; }
    public int MaxRounds { get; set; } = DefaultRounds;
    public double MaxCredits { get; set; }                       // estimated credits the repair may spend, from the moment it is saved

    [JsonIgnore]
    public string? Problem => MaxRounds < 1 || MaxRounds > MaxRoundsLimit ? $"Repair rounds are 1 to {MaxRoundsLimit}."
        : !double.IsFinite(MaxCredits) || MaxCredits <= 0 || MaxCredits > UsageBudget.MaxCredits ? "The additional repair budget is a number of estimated credits above 0." : null;
}

public sealed class RepairRound
{
    public int Number { get; set; }
    public string ChangeId { get; set; } = "";
    public string Print { get; set; } = "";                      // the code when it started (CodePrint.Meaning)
    public string? Failure { get; set; }                         // the verification failure it answers (null: the final review's findings)
    public List<string> Issues { get; set; } = [];
    public List<string> Resolved { get; set; } = [];
    public double CreditsAtStart { get; set; }
    public int UnpricedAtStart { get; set; }
    public double? CreditsAtEnd { get; set; }                    // null: the round is open
    public int UnpricedAtEnd { get; set; }
    public DateTime At { get; set; }

    [JsonIgnore] public bool Open => CreditsAtEnd is null;
}

public enum HumanReasonKind { Budget, RoundLimit, NoProgress, Decision, Permission, Architecture, Infrastructure, Evidence, Planning }

public sealed record HumanReason(HumanReasonKind Kind, string Text);

public sealed class RepairState
{
    public const int MaxKept = 50;
    public List<RepairRound> Rounds { get; set; } = [];
    public string? Reason { get; set; }                          // a HumanReasonKind: why it waits for the person (null: it does not)
    public string? Text { get; set; }

    public static bool Valid(RepairState s)
    {
        s.Rounds ??= [];
        if (s.Reason is not null && !Enum.TryParse<HumanReasonKind>(s.Reason, out _) || (s.Text?.Length ?? 0) > 1200 || s.Rounds.Count > MaxKept) return false;
        return s.Rounds.All(r => r is not null && r.Number is >= 0 and <= 1000 && (r.ChangeId?.Length ?? 0) <= 12 && (r.Print?.Length ?? 0) <= 200 && (r.Failure?.Length ?? 0) <= 200
            && (r.Issues ??= []).Count <= IssueRegistry.MaxIssues && (r.Resolved ??= []).Count <= IssueRegistry.MaxIssues
            && double.IsFinite(r.CreditsAtStart) && (r.CreditsAtEnd is null || double.IsFinite(r.CreditsAtEnd.Value)) && r.UnpricedAtStart >= 0 && r.UnpricedAtEnd >= 0);
    }
}

public static class RepairSpend
{
    // What the rounds of this authorization spent so far, and how many of their runs have no known cost.
    public static (double Credits, int Unpriced) Of(TaskBoard board)
    {
        var (credits, unpriced) = board.CostTotals();
        var rounds = board.Project.RepairState?.Rounds ?? [];
        return (rounds.Sum(r => Math.Max(0, (r.CreditsAtEnd ?? credits) - r.CreditsAtStart)),
                rounds.Sum(r => Math.Max(0, (r.Open ? unpriced : r.UnpricedAtEnd) - r.UnpricedAtStart)));
    }
}

// Whether one more round may start. Never unlimited: money, rounds, and signs that another round cannot help.
public static class LoopGuard
{
    public static HumanReason? OverBudget(RepairPolicy policy, double spent, int unpriced) =>
        unpriced > 0 ? new(HumanReasonKind.Budget, $"{unpriced} repair run(s) have no known cost (interrupted, or a model the app has no price for), so the repair budget cannot be enforced. Save the repair settings again to go on from now.")
        : spent >= policy.MaxCredits ? new(HumanReasonKind.Budget, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The repair used about {spent:0.#} of the {policy.MaxCredits:0.#} estimated credits you authorized. Authorize more in the repair settings to go on."))
        : null;

    public static HumanReason? Check(RepairPolicy policy, IReadOnlyList<RepairRound> rounds, IReadOnlyList<Issue> repairable, double spent, int unpriced, string print, string? failure)
    {
        if (OverBudget(policy, spent, unpriced) is { } budget) return budget;
        var open = Names(repairable);
        if (rounds.Count >= policy.MaxRounds)
            return new(HumanReasonKind.RoundLimit, $"All {policy.MaxRounds} authorized repair round(s) were used. Still open: {open}. Authorize more rounds in the repair settings, or fix them yourself.");
        if (repairable.FirstOrDefault(i => i.Attempts >= 2) is { } stuck)
            return new(HumanReasonKind.NoProgress, $"{stuck.Id} \"{stuck.Title}\" is still there after {stuck.Attempts} repair attempts.{Question(stuck)} Another round would repeat the same work.");
        if (rounds.LastOrDefault() is not { } last) return null;
        var why = last.Print == print ? $"Repair round {last.Number} did not change the code."
            : failure is not null && failure == last.Failure ? $"Repair round {last.Number} left exactly the same verification failure."
            : rounds.Count >= 2 && rounds[^1].Resolved.Count == 0 && rounds[^2].Resolved.Count == 0 ? "Two repair rounds in a row resolved nothing."
            : null;
        return why is null ? null : new(HumanReasonKind.NoProgress, $"{why} Still open: {open}.{repairable.Select(Question).FirstOrDefault(q => q.Length > 0)}");
    }

    private static string Names(IReadOnlyList<Issue> issues) =>
        string.Join("; ", issues.Take(5).Select(i => $"{i.Id} {i.Title}")) + (issues.Count > 5 ? $" and {issues.Count - 5} more" : "");

    // a check that keeps failing may itself be what is wrong: the person is asked about it by name
    private static string Question(Issue i) => i.Source == Issue.Browser && i.RegressionTests.Count > 0 ? $" Is the check \"{i.RegressionTests[0]}\" still what you expect?" : "";
}

// A round: which issues, grouped into how many tasks, and what the Developer is asked.
public static class RepairPlanner
{
    public const string AutoBy = "automatically (Autonomous repair)";
    public const int MaxTasks = 5;                           // groups of issues in a round
    public const int MaxRoundTasks = 10;                     // tasks in a round, after a group is split to fit the limits of a task
    private const int MaxPerRound = 19;                          // (a task holds at most 20 criteria)

    public static IReadOnlyList<Issue> Repairable(IReadOnlyList<Issue> blocking) =>
        [.. blocking.Where(i => i.Status is not (IssueStatus.NeedsPerson or IssueStatus.FixedUnverified) && i.Category is RequirementProblem.Defect or RequirementProblem.Unverified)];

    // Nothing that is left can be repaired by the app: what the person has to do.
    public static HumanReason Waiting(IReadOnlyList<Issue> blocking)
    {
        string Names(IEnumerable<Issue> issues) => string.Join("; ", issues.Take(5).Select(i => $"{i.Id} {i.Title}"));
        if (blocking.Where(i => i.Category == RequirementProblem.Architecture).ToList() is { Count: > 0 } architecture)
            return new(HumanReasonKind.Architecture, $"These need a change of the approved architecture, which is yours to decide: {Names(architecture)}.");
        if (blocking.Where(i => i.Category == RequirementProblem.Decision || i.Status == IssueStatus.NeedsPerson).ToList() is { Count: > 0 } decide)
            return new(HumanReasonKind.Decision, $"Your decision is needed: {Names(decide)}.");
        if (blocking.Where(i => i.Status == IssueStatus.FixedUnverified).ToList() is { Count: > 0 } unconfirmed)
            return new(HumanReasonKind.Evidence, $"Nothing shows yet that these are fixed (the final review did not say): {Names(unconfirmed)}. Press Repeat the final review, or say Fix it / Dismiss for each.");
        return new(HumanReasonKind.NoProgress, $"Nothing is left that the app can repair by itself. Still open: {Names(blocking)}.");
    }

    private static bool Linked(Issue a, Issue b) =>
        a.Pattern.Length > 0 && string.Equals(a.Pattern.Trim(), b.Pattern.Trim(), StringComparison.OrdinalIgnoreCase) || a.Files.Intersect(b.Files, StringComparer.OrdinalIgnoreCase).Any();

    // Issues that share a kind of mistake or a file are one task; never more than MaxTasks.
    public static IReadOnlyList<IReadOnlyList<Issue>> Group(IReadOnlyList<Issue> issues)
    {
        var groups = new List<List<Issue>>();
        foreach (var issue in issues)
        {
            var linked = groups.Where(g => g.Any(o => Linked(o, issue))).ToList();
            if (linked.Count == 0) { groups.Add([issue]); continue; }
            linked[0].Add(issue);
            foreach (var other in linked.Skip(1)) { linked[0].AddRange(other); groups.Remove(other); }
        }
        while (groups.Count > MaxTasks)
        {
            var last = groups[^1];
            groups.RemoveAt(groups.Count - 1);
            groups.MinBy(g => g.Count)!.AddRange(last);
        }
        return groups;
    }

    // What a round of the planner is made of: a task covers these issues and names these files (at most what the board allows a task to name). An issue with more files
    // than that is shared out in several parts, which run in order; the last one holds the criterion of the whole issue.
    private sealed record Part(List<Issue> Issues, List<string> Files, int Chunk = 1, int Chunks = 1);

    private static List<string> Named(Issue issue) => [.. issue.Files.Where(f => Contracts.PathProblem(f) is null).Distinct(StringComparer.OrdinalIgnoreCase)];

    // The tasks of one group, each within the limits of a task: issues stay together while their files fit, the rest is a task of its own.
    private static List<Part> Parts(IReadOnlyList<Issue> group)
    {
        var parts = new List<Part>();
        foreach (var issue in group)
        {
            var files = Named(issue);
            if (files.Count > Contracts.MaxTaskList)
            {
                var chunks = (files.Count + Contracts.MaxTaskList - 1) / Contracts.MaxTaskList;
                for (var c = 0; c < chunks; c++) parts.Add(new([issue], [.. files.Skip(c * Contracts.MaxTaskList).Take(Contracts.MaxTaskList)], c + 1, chunks));
                continue;
            }
            var fits = parts.Where(p => p.Chunks == 1 && p.Files.Union(files, StringComparer.OrdinalIgnoreCase).Count() <= Contracts.MaxTaskList).ToList();
            var home = fits.FirstOrDefault(p => p.Issues.Any(o => Linked(o, issue))) ?? fits.MinBy(p => p.Issues.Count);
            if (home is null) parts.Add(new([issue], files));
            else { home.Issues.Add(issue); foreach (var f in files) if (!home.Files.Contains(f, StringComparer.OrdinalIgnoreCase)) home.Files.Add(f); }
        }
        return parts;
    }

    // The change of one round with its corrective tasks. In Autonomous mode the app approves it; otherwise it waits for the person like any change.
    // A structural limit never refuses the round: what does not fit a task is split into more tasks, and what does not fit the round waits, still open, for the next one.
    public static (Change? Change, string? Error) Plan(TaskBoard board, ProjectMemory? memory, TestEvidence? evidence, IReadOnlyList<Issue> open, int round)
    {
        static int Rank(string severity) => severity switch { "critical" => 0, "high" => 1, "medium" => 2, _ => 3 };
        var ranked = open.OrderBy(i => Rank(i.Severity)).Take(MaxPerRound).ToList();
        if (ranked.Count == 0) return (null, "there is no issue to repair.");
        List<Issue> chosen; List<Part> parts;
        while (true)
        {
            chosen = [.. open.Where(ranked.Contains)];
            parts = [.. Group(chosen).SelectMany(Parts)];
            if (parts.Count <= MaxRoundTasks || ranked.Count == 1) break;
            ranked.RemoveAt(ranked.Count - 1);
        }
        var number = board.Project.Changes.Count(c => c.Issues.Count > 0) + 1;     // (titles stay unique across authorizations)
        var planned = new List<ProjectManager.PlannedTask>();
        for (var i = 0; i < parts.Count; i++)
        {
            var previous = parts[i].Chunk > 1 ? $"repair{i}" : null;       // the part before it, of the same issue
            planned.Add(Task(board, parts[i], number, i + 1, previous));
        }
        // the same rules the board applies, asked before anything is added: a failure names the task and the rule
        foreach (var task in planned)
            if (ProjectManager.Problem(task) is { } why) return (null, $"{task.Title}: {why}");
        var outcome = ProjectManager.Apply(board, planned, board.Project.DeveloperIds.ToHashSet(), initialState: TaskState.Proposed);
        if (!outcome.Ok || outcome.Created.Count != planned.Count)
        {
            foreach (var t in outcome.Created) board.Delete(t.Id, out _);
            return (null, "the repair tasks could not be made: " + string.Join(" ", outcome.Errors.DefaultIfEmpty("one of them repeats an existing task.")));
        }
        var change = ChangeFlow.Add(board, new Change
        {
            Kind = ChangeKind.Bug, Status = ChangeStatus.Planned, FinalReview = true,
            Text = Cut($"Autonomous repair, round {round}: " + string.Join("; ", chosen.Select(i => $"{i.Id} {i.Title}")), TaskBoard.MaxInterventionText),
            Requirements = [.. chosen.SelectMany(i => i.Requirements).Distinct().Where(r => r.Length <= 20).Take(50)],
            Components = [.. chosen.SelectMany(i => i.Components).Distinct().Where(c => c.Length <= 20).Take(50)],
            Files = [.. chosen.SelectMany(i => i.Files).Distinct(StringComparer.OrdinalIgnoreCase).Take(50)],
            Issues = [.. chosen.Select(i => i.Id)],
            Corrective = [.. outcome.Created.Select(t => t.Id)],
        });
        var later = open.Count(i => !chosen.Contains(i));
        change.Note = $"Repair of {chosen.Count} issue(s) in {change.Corrective.Count} task(s) ({string.Join(", ", change.Corrective)}), waiting for your approval."
            + (later > 0 ? $" {later} more issue(s) stay open for the next round." : "");
        foreach (var issue in chosen)
        {
            if (issue.Status != IssueStatus.Disputed) issue.Status = IssueStatus.Fixing;
            issue.Attempts++;
            if (issue.ChangeIds.Count < 50) issue.ChangeIds.Add(change.Id);
        }
        board.Project.FinalOwed = true;      // a repaired application is reviewed again
        if (board.Project.Approval == ApprovalMode.Autonomous && ChangeFlow.AutoApprovable(board, change)) ChangeFlow.Approve(board, memory, evidence, change.Id, AutoBy);
        return (change, null);
    }

    private static ProjectManager.PlannedTask Task(TaskBoard board, Part part, int number, int index, string? after)
    {
        var group = part.Issues;
        var split = part.Chunks > 1;
        var each = Math.Max(150, 3000 / group.Count);
        var text = new System.Text.StringBuilder("Fix these problems, found by the project's verification and final review.\n");
        if (split)
            text.Append($"\nThis is part {part.Chunk} of {part.Chunks} of one repair: it covers these files only: {string.Join(", ", part.Files)}."
                + (part.Chunk > 1 ? " The earlier part is done before it: build on it." : "") + (part.Chunk < part.Chunks ? " The next part covers the other files of the same problem." : " As the last part, make sure the problem is fixed as a whole.") + "\n");
        foreach (var i in group)
        {
            text.Append($"\n{i.Id} [{i.Severity}] {i.Title}{(i.Requirements.Count > 0 ? " (" + string.Join(", ", i.Requirements.Take(6)) + ")" : "")}\n{Cut(i.Problem, each)}\n");
            if (i.Files.Count > 0) text.Append($"Files: {string.Join(", ", (split ? part.Files : i.Files.ToList()).Take(split ? Contracts.MaxTaskList : 5))}\n");
            if (i.RegressionTests.Count > 0) text.Append($"Check that fails: {i.RegressionTests[0]}\n");
            if (i.Category == RequirementProblem.Unverified) text.Append("This is missing evidence, not a confirmed defect: add a test or browser check that shows the behaviour, and change the application only if it shows a defect.\n");
            if (i.Status == IssueStatus.Disputed) text.Append("It was fixed and verified before: first reproduce it with a test. If you cannot, change nothing and say so.\n");
        }
        text.Append("""

            How to work:
            1. Find the root cause of each problem and state it in your summary.
            2. Look for the same mistake everywhere else it can occur and fix it there too; list the places you checked in your decisions.
            3. Add or extend regression tests, covering boundary values, concurrent requests, authorization and data integrity where they apply.
            4. Keep unrelated behaviour as it is.
            """);
        string Whole(Issue i) => Cut((i.Category == RequirementProblem.Unverified ? $"{i.Id} is shown by a test or browser check, and fixed if that shows a defect: " : $"{i.Id} is fixed: ") + i.Title, TaskBoard.MaxCriterion);
        var criteria = group.Select(i => !split || part.Chunk == part.Chunks ? Whole(i) : Cut($"{i.Id} is fixed in these files (part {part.Chunk} of {part.Chunks}): {string.Join(", ", part.Files)}", TaskBoard.MaxCriterion))
            .Append("Every other place with the same mistake was checked, and the places are listed").ToList();
        var priority = group.Any(i => i.Severity == "critical") ? "Critical" : group.Any(i => i.Severity == "high") ? "High" : group.Any(i => i.Severity == "medium") ? "Medium" : "Low";
        var related = group.SelectMany(i => i.Requirements).ToHashSet();
        var title = Cut($"Repair {number}{(index > 1 ? "." + index : "")}: {group[0].Title}{(split ? $" (part {part.Chunk} of {part.Chunks})" : "")}{(group.Count > 1 ? $" (+{group.Count - 1})" : "")}", TaskBoard.MaxTitle);
        var agent = CorrectiveTasks.Agent(board, board.Tasks.Where(t => t.State == TaskState.Completed && t.Requirements.Any(related.Contains)));
        return new ProjectManager.PlannedTask($"repair{index}", title, Cut(text.ToString(), TaskBoard.MaxDescription), priority, criteria, after is null ? [] : [after], agent, "complex")
        {
            Requirements = [.. group.SelectMany(i => i.Requirements).Distinct().Take(20)],
            Components = [.. group.SelectMany(i => i.Components).Distinct().Take(20)],
            Files = [.. part.Files],
        };
    }

    // What a closed round resolved is what the registry says now: a round closes when its fix is verified, often before the final review judges it, and the review
    // resolves the issue later. Without this, "two rounds resolved nothing" would stop a project whose rounds did resolve what they were for.
    public static void Refresh(TaskBoard board)
    {
        foreach (var round in board.Project.RepairState?.Rounds.Where(r => !r.Open) ?? [])
            round.Resolved = [.. round.Issues.Where(id => board.Project.Issues.FirstOrDefault(i => i.Id == id) is not { Blocks: true })];
    }

    // The round's outcome is known (verification, and the review when it ran): what it cost and what it resolved. print: the code as it is now.
    public static void Close(TaskBoard board, string print)
    {
        if (board.Project.RepairState?.Rounds.LastOrDefault() is not { Open: true } round) return;
        (var credits, round.UnpricedAtEnd) = board.CostTotals();
        round.CreditsAtEnd = credits;
        var change = ChangeFlow.Find(board, round.ChangeId);
        var dropped = change?.Status is ChangeStatus.Dismissed or ChangeStatus.Cancelled;
        var cause = change?.Corrective.Select(board.Get).Select(t => t?.Report?.Summary).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        var issues = board.Project.Issues.Where(i => round.Issues.Contains(i.Id)).ToList();
        foreach (var issue in issues)
        {
            if (dropped)
            {
                if (issue.Status == IssueStatus.Fixing) (issue.Status, issue.Attempts) = (IssueStatus.Open, Math.Max(0, issue.Attempts - 1));
                continue;
            }
            // code that did not change was not fixed; otherwise nothing has judged it yet
            if (issue.Status == IssueStatus.Fixing) issue.Status = print == round.Print ? IssueStatus.Open : IssueStatus.FixedUnverified;
            else if (issue.Status == IssueStatus.Disputed && print == round.Print) issue.Status = IssueStatus.NeedsPerson;   // not reproduced: yours to say
            if (cause is not null) issue.RootCause = Cut(cause, IssueRegistry.MaxText);
        }
        round.Resolved = [.. round.Issues.Where(id => issues.FirstOrDefault(i => i.Id == id) is not { Blocks: true })];
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}
