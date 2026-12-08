using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

// The issue registry of a project (Autonomous Repair, Phase 2), kept on the board: one entry per problem, whoever found it (the final review, a verification
// command, a browser check), with what was seen when. No agent is asked anything here.
//   - The same problem is one issue: the reviewer names its id, or the text is the same. Similar words are never guessed to be the same.
//   - A resolved issue re-opens only on evidence: one of its files changed since it was resolved, or its regression test fails. Without that the claim is
//     "disputed" (one attempt to reproduce it), and claimed again it is the person's decision.
//   - Nothing is closed by silence: not by a review that does not mention it, not by an approval, not by a check that is no longer run. An issue is closed
//     by its own check passing, by a reviewer's assessment that names it and shows what was seen in files that are there, or by the person.
//   - A low finding that violates nothing is a "known issue": recorded, and it does not block completion. Everything else does until it is resolved.
//   - A failure of the environment is never an issue of the application.
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum IssueStatus { Open, Fixing, FixedUnverified, Resolved, Reopened, Disputed, Dismissed, NeedsPerson, Known }

public sealed class IssueSighting
{
    public DateTime At { get; set; }
    public string Requirement { get; set; } = "";
    public string Text { get; set; } = "";
    public string Print { get; set; } = "";                 // the code it was seen on (CodePrint.Meaning)
}

public sealed class Issue
{
    public const string Review = "review", Verification = "verification", Browser = "browser", Person = "person";

    public string Id { get; set; } = "";                    // IS1, IS2, ...
    public string Title { get; set; } = "";
    public string Problem { get; set; } = "";
    public List<string> Requirements { get; set; } = [];
    public string Severity { get; set; } = "high";
    public string Category { get; set; } = RequirementProblem.Defect;
    public string Violates { get; set; } = "";
    public string Source { get; set; } = Review;
    public List<string> Files { get; set; } = [];
    public List<string> Components { get; set; } = [];
    public string Pattern { get; set; } = "";
    public string RootCause { get; set; } = "";
    public List<string> RegressionTests { get; set; } = [];  // commands (or "browser task-1/task-1.json") whose failure proves it is back
    public IssueStatus Status { get; set; }
    public int Attempts { get; set; }                        // repair rounds that worked on it
    public List<string> ChangeIds { get; set; } = [];
    public List<IssueSighting> Sightings { get; set; } = [];
    public DateTime CreatedAt { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? Resolution { get; set; }
    public Dictionary<string, string> ResolvedFiles { get; set; } = [];   // path → content hash when it was resolved
    public bool CheckGone { get; set; }                      // the check that failed is not run any more: that is not a fix, and the person says what it means

    [JsonIgnore] public bool Blocks => Status is IssueStatus.Open or IssueStatus.Fixing or IssueStatus.FixedUnverified or IssueStatus.Reopened or IssueStatus.Disputed or IssueStatus.NeedsPerson;
}

// What one review or verification did to the registry (ids).
public sealed class IssueChanges
{
    public List<string> New { get; } = [];
    public List<string> Reopened { get; } = [];
    public List<string> Repeated { get; } = [];
    public List<string> Disputed { get; } = [];
    public List<string> Resolved { get; } = [];
    public HashSet<string> Reported { get; } = [];
}

public static partial class IssueRegistry
{
    public const int MaxIssues = 200, MaxSightings = 20, MaxTitle = 200, MaxText = 1200, MaxFiles = 20, MinEvidence = 20;

    [GeneratedRegex(@"\AIS[1-9]\d{0,5}\z")] private static partial Regex IdPattern();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    public static IReadOnlyList<Issue> Blocking(TaskBoard board) => [.. board.Project.Issues.Where(i => i.Blocks)];

    public static bool Valid(Issue i) =>
        i is not null && IdPattern().IsMatch(i.Id ?? "") && Enum.IsDefined(i.Status) && (i.Title?.Length ?? 0) <= MaxTitle + 20 && (i.Problem?.Length ?? 0) <= MaxText + 20
        && RequirementProblem.Severities.Contains(i.Severity) && RequirementProblem.Categories.Contains(i.Category)
        && i.Source is Issue.Review or Issue.Verification or Issue.Browser or Issue.Person
        && i.Requirements is { Count: <= 50 } && i.Files is { Count: <= MaxFiles } && i.Components is { Count: <= 20 } && i.RegressionTests is { Count: <= 20 } && i.ChangeIds is { Count: <= 50 }
        && i.Sightings is { Count: <= MaxSightings } && i.Sightings.All(s => s is not null && (s.Text?.Length ?? 0) <= MaxText + 20)
        && i.ResolvedFiles is { Count: <= MaxFiles } && (i.Pattern?.Length ?? 0) <= MaxText + 20 && (i.RootCause?.Length ?? 0) <= MaxText + 20 && (i.Resolution?.Length ?? 0) <= MaxText + 20 && i.Attempts is >= 0 and <= 100;

    private static bool Cosmetic(string severity, string violates) => severity == "low" && violates == "none";
    private static int Rank(string severity) => severity switch { "critical" => 3, "high" => 2, "medium" => 1, _ => 0 };

    // ---- the findings of a final review -----------------------------------------------------------------------------------------------------

    public static IssueChanges Ingest(TaskBoard board, IReadOnlyList<RequirementProblem> problems, string print, IReadOnlySet<string> failedTests)
    {
        var changes = new IssueChanges();
        lock (board.Project.ExtrasGate)
        {
            var list = board.Project.IssueList;
            foreach (var p in problems)
            {
                var files = Files(board.Workspace, p.Files);
                var text = Cut(p.Problem, MaxText);
                var issue = Match(list, p, files, text);
                if (issue is null)
                {
                    issue = Add(list, new Issue
                    {
                        Title = Title(p.Title, text), Problem = text, Severity = p.Severity, Category = p.Category, Violates = p.Violates, Source = Issue.Review,
                        Files = files, Pattern = Cut(p.Pattern, MaxText), Status = Cosmetic(p.Severity, p.Violates) ? IssueStatus.Known : IssueStatus.Open,
                    });
                    changes.New.Add(issue.Id);
                }
                else Seen(board, issue, p.Severity, p.Violates, files, failedTests, changes);
                if (p.Requirement.Length > 0 && !issue.Requirements.Contains(p.Requirement) && issue.Requirements.Count < 50) issue.Requirements.Add(p.Requirement);
                Sight(issue, p.Requirement, text, print);
                changes.Reported.Add(issue.Id);
            }
        }
        return changes;
    }

    private static Issue? Match(List<Issue> list, RequirementProblem p, List<string> files, string text)
    {
        if (p.Issue.Length > 0 && list.FirstOrDefault(i => i.Id == p.Issue) is { } named)
        {
            var unrelated = named.Files.Count > 0 && files.Count > 0 && !named.Files.Intersect(files, StringComparer.OrdinalIgnoreCase).Any()
                && p.Requirement.Length > 0 && !named.Requirements.Contains(p.Requirement);
            if (!unrelated) return named;
        }
        var wanted = Normal(text);
        return list.FirstOrDefault(i => Normal(i.Problem) == wanted || i.Sightings.Any(s => Normal(s.Text) == wanted));
    }

    private static void Seen(TaskBoard board, Issue issue, string severity, string violates, List<string> files, IReadOnlySet<string> failedTests, IssueChanges changes)
    {
        var worse = Rank(severity) > Rank(issue.Severity);
        if (worse) issue.Severity = severity;
        if (violates is not "" and not "none") issue.Violates = violates;
        var proof = issue.RegressionTests.Any(failedTests.Contains) || issue.ResolvedFiles.Any(f => Hash(board.Workspace, f.Key) != f.Value);
        switch (issue.Status)
        {
            case IssueStatus.Resolved or IssueStatus.Dismissed when proof:
                Reopen(issue, IssueStatus.Reopened); changes.Reopened.Add(issue.Id); break;
            case IssueStatus.Resolved:
                issue.Status = IssueStatus.Disputed; changes.Disputed.Add(issue.Id); break;
            case IssueStatus.Disputed:
                if (proof) { Reopen(issue, IssueStatus.Reopened); changes.Reopened.Add(issue.Id); }
                else { issue.Status = IssueStatus.NeedsPerson; changes.Disputed.Add(issue.Id); }
                break;
            case IssueStatus.Dismissed:
                break;
            case IssueStatus.Known:
                if (!Cosmetic(severity, violates)) issue.Status = IssueStatus.Open;
                changes.Repeated.Add(issue.Id); break;
            case IssueStatus.Fixing or IssueStatus.FixedUnverified:
                issue.Status = IssueStatus.Open; changes.Repeated.Add(issue.Id); break;      // the fix did not hold
            default:
                changes.Repeated.Add(issue.Id); break;
        }
        foreach (var f in files) if (issue.Files.Count < MaxFiles && !issue.Files.Contains(f, StringComparer.OrdinalIgnoreCase)) issue.Files.Add(f);
    }

    // The reviewer's assessments: the only way a review closes an issue. It must be an open finding of a review (a check is closed by the check, what waits
    // for the person by the person), not reported again by the same review, with real words about what was seen and at least one file that is there.
    public static IReadOnlyList<string> Assess(TaskBoard board, IReadOnlyList<IssueAssessment> assessments, IssueChanges review)
    {
        var resolved = new List<string>();
        foreach (var a in assessments)
        {
            if (board.Project.Issues.FirstOrDefault(i => i.Id == a.Issue) is not { Blocks: true, Source: Issue.Review or Issue.Person, Status: not IssueStatus.NeedsPerson } issue) continue;
            if (review.Reported.Contains(issue.Id)) continue;
            var evidence = Spaces().Replace(a.Evidence, " ").Trim();
            var shown = Files(board.Workspace, a.Files).Where(f => Hash(board.Workspace, f) is not ("missing" or "unknown")).ToList();
            if (evidence.Length < MinEvidence || shown.Count == 0) continue;
            lock (board.Project.ExtrasGate)      // what shows the fix is watched too: a change there is a reason to look again
                foreach (var f in shown) if (issue.Files.Count < MaxFiles && !issue.Files.Contains(f, StringComparer.OrdinalIgnoreCase)) issue.Files.Add(f);
            Resolve(board, issue, $"the final review confirmed it in {string.Join(", ", shown.Take(3))}: {evidence}");
            resolved.Add(issue.Id);
        }
        return resolved;
    }

    public static void Resolve(TaskBoard board, Issue issue, string how)
    {
        lock (board.Project.ExtrasGate)
        {
            (issue.Status, issue.ResolvedAt, issue.Resolution) = (IssueStatus.Resolved, DateTime.UtcNow, Cut(how, MaxText));
            issue.ResolvedFiles = issue.Files.Take(MaxFiles).ToDictionary(f => f, f => Hash(board.Workspace, f), StringComparer.Ordinal);
        }
    }

    private static void Reopen(Issue issue, IssueStatus status) => (issue.Status, issue.ResolvedAt, issue.Resolution, issue.ResolvedFiles) = (status, null, null, []);

    // ---- the person's answers ----------------------------------------------------------------------------------------------------------------

    // "Fix it": whatever was open about it (a decision, a doubt), it is now a defect the repair works on.
    public static string? Confirm(TaskBoard board, string id)
    {
        if (board.Project.Status == ProjectStatus.Running) return "The project is running: stop it first.";
        if (board.Project.Issues.FirstOrDefault(i => i.Id == id) is not { Blocks: true } issue) return $"{id} is not open.";
        lock (board.Project.ExtrasGate) (issue.Category, issue.Status, issue.Attempts) = (RequirementProblem.Defect, IssueStatus.Open, 0);
        return null;
    }

    // "Dismiss": the person says it is not a problem. A failing check is not an opinion: it stays until it passes.
    public static string? Dismiss(TaskBoard board, string id)
    {
        if (board.Project.Status == ProjectStatus.Running) return "The project is running: stop it first.";
        if (board.Project.Issues.FirstOrDefault(i => i.Id == id) is not { Blocks: true } issue) return $"{id} is not open.";
        if (issue.Source is Issue.Verification or Issue.Browser && !issue.CheckGone) return $"{id} is a failing check: fix it, change the check, or remove the command.";
        Resolve(board, issue, "dismissed by you");
        lock (board.Project.ExtrasGate) issue.Status = IssueStatus.Dismissed;
        return null;
    }

    // ---- the app's own verification ----------------------------------------------------------------------------------------------------------

    public static IssueChanges Observe(TaskBoard board, VerifiedState verified)
    {
        var changes = new IssueChanges();
        var print = verified.Print?.Meaning ?? "";
        foreach (var r in verified.Commands.Records.Where(r => r.Outcome != VerificationOutcome.Infrastructure))
        {
            var output = r.Tail.Length <= MaxText - 100 ? r.Tail : r.Tail[^(MaxText - 100)..];
            Check(board, changes, Issue.Verification, r.Command, r.Outcome == VerificationOutcome.Passed, $"`{r.Command}` fails", $"`{r.Command}` exits with {r.Exit}.\n{output}".Trim(), RequirementProblem.Defect, [], print);
        }
        foreach (var r in verified.Browser?.Records ?? [])
        {
            if (r.Outcome == nameof(BrowserOutcome.Infrastructure)) continue;
            var found = string.Join("; ", r.Viewports.Where(v => !v.Passed).SelectMany(v => v.Findings.Take(3).Select(f => $"{v.Width} px {f.Kind}: {f.Text}")));
            var question = !r.Passed && BrowserGate.OnlyStatuses(r);
            Check(board, changes, Issue.Browser, $"browser {r.TaskId}/{r.Spec}", r.Passed, $"The browser check of {r.TaskId} fails", found.Length > 0 ? found : "Not every step of the check ran.",
                question ? RequirementProblem.Decision : RequirementProblem.Defect, board.Get(r.TaskId)?.Requirements ?? [], print);
        }
        // everything that is checked passed, but an open issue's check was not among them
        if (verified.Passed)
            foreach (var issue in Blocking(board).Where(i => i.Source is Issue.Verification or Issue.Browser && !changes.Reported.Contains(i.Id)))
            {
                var test = issue.RegressionTests.FirstOrDefault() ?? "";
                if (issue.Source == Issue.Browser && verified.Browser is null) continue;
                if (issue.Source == Issue.Browser && verified.Browser!.Waived.Any(t => test.StartsWith($"browser {t}/", StringComparison.Ordinal))) issue.Status = IssueStatus.Dismissed;
                else (issue.Status, issue.CheckGone) = (IssueStatus.NeedsPerson, true);    // the check itself is gone: that is not a fix
            }
        return changes;
    }

    private static void Check(TaskBoard board, IssueChanges changes, string source, string test, bool passed, string title, string problem, string category, IReadOnlyList<string> requirements, string print)
    {
        var issue = board.Project.Issues.FirstOrDefault(i => i.Source == source && i.RegressionTests.Contains(test));
        if (passed)
        {
            if (issue is { Blocks: true }) { Resolve(board, issue, "the check passes"); changes.Resolved.Add(issue.Id); }
            return;
        }
        var text = Cut(Redaction.Redact(problem), MaxText);
        lock (board.Project.ExtrasGate)
        {
            if (issue is null)
            {
                issue = Add(board.Project.IssueList, new Issue
                {
                    Title = Cut(title, MaxTitle), Problem = text, Source = source, Category = category, Violates = "requirement", Severity = "high",
                    RegressionTests = [test], Requirements = [.. requirements.Take(50)], Status = IssueStatus.Open,
                });
                changes.New.Add(issue.Id);
            }
            else if (!issue.Blocks) { Reopen(issue, IssueStatus.Reopened); changes.Reopened.Add(issue.Id); }
            else
            {
                if (issue.Status is IssueStatus.Fixing or IssueStatus.FixedUnverified or IssueStatus.Disputed) issue.Status = IssueStatus.Open;
                changes.Repeated.Add(issue.Id);
            }
            (issue.Problem, issue.Category, issue.CheckGone) = (text, category, false);
            Sight(issue, "", text, print);
        }
        changes.Reported.Add(issue.Id);
    }

    // ---- what the final reviewer is shown ----------------------------------------------------------------------------------------------------

    public static string PromptNote(TaskBoard board, bool verified)
    {
        var all = board.Project.Issues;
        if (all.Count == 0) return "";
        string Line(Issue i) => $"- {i.Id} [{i.Severity}] {(i.Requirements.Count > 0 ? string.Join(", ", i.Requirements.Take(4)) + " " : "")}{i.Title}{(i.Files.Count > 0 ? " (" + string.Join(", ", i.Files.Take(3)) + ")" : "")}";
        var open = all.Where(i => i.Blocks && i.Source == Issue.Review).OrderBy(i => i.Status == IssueStatus.FixedUnverified ? 0 : 1).Take(Contracts.MaxList).ToList();   // what waits for evidence first
        var closed = all.Where(i => i.Status is IssueStatus.Resolved or IssueStatus.Known or IssueStatus.Dismissed && i.Source == Issue.Review).TakeLast(30).ToList();
        var note = "\n\nThe project's issue registry. When you report one of these again, put its id in \"issue\"; for a new problem leave \"issue\" empty.";
        if (open.Count > 0)
            note += "\nOpen - check EVERY one of these. Still there: report it in \"problems\". Fixed: list it in \"resolved\" with its id, what you saw in the code that shows it"
                  + (verified ? " (and which of the results above exercises it)" : "") + ", and the files concerned. One you leave out of both stays open, also when you approve:\n"
                  + string.Join("\n", open.Select(i => Line(i) + "\n    " + Cut(Spaces().Replace(i.Problem, " "), 300) + (i.ChangeIds.Count > 0 ? $" (a fix was made: {i.ChangeIds[^1]})" : "")));
        if (closed.Count > 0) note += "\nClosed - report one again only if you can point to what is wrong in the code now:\n" + string.Join("\n", closed.Select(Line));
        return note;
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------------------------

    private static Issue Add(List<Issue> list, Issue issue)
    {
        var next = list.Count == 0 ? 1 : list.Max(i => int.Parse(i.Id[2..])) + 1;
        if (list.Count >= MaxIssues) list.Remove(list.FirstOrDefault(i => !i.Blocks) ?? list[0]);
        (issue.Id, issue.CreatedAt) = ("IS" + next, DateTime.UtcNow);
        list.Add(issue);
        return issue;
    }

    private static void Sight(Issue issue, string requirement, string text, string print)
    {
        issue.Sightings.Add(new IssueSighting { At = DateTime.UtcNow, Requirement = requirement, Text = text, Print = print });
        if (issue.Sightings.Count > MaxSightings) issue.Sightings.RemoveAt(1);      // the first sighting is kept
    }

    // Paths inside the project, relative, with /: what a reviewer writes is untrusted.
    private static List<string> Files(string? workspace, IReadOnlyList<string> files)
    {
        var list = new List<string>();
        var root = workspace is null ? null : Path.GetFullPath(workspace).Replace('\\', '/').TrimEnd('/') + "/";
        foreach (var raw in files)
        {
            var f = raw.Trim().Replace('\\', '/');
            if (root is not null && f.StartsWith(root, StringComparison.OrdinalIgnoreCase)) f = f[root.Length..];
            while (f.StartsWith("./", StringComparison.Ordinal)) f = f[2..];
            if (f.Length is 0 or > 260 || f.StartsWith('/') || f.Contains(':') || f.Split('/').Contains("..") || f.Any(char.IsControl)) continue;
            if (!list.Contains(f, StringComparer.OrdinalIgnoreCase) && list.Count < MaxFiles) list.Add(f);
        }
        return list;
    }

    private static string Hash(string? workspace, string file)
    {
        if (workspace is null) return "unknown";
        try
        {
            var path = Path.Combine(workspace, file.Replace('/', '\\'));
            return File.Exists(path) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant() : "missing";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return "unknown"; }
    }

    private static string Normal(string text) => Spaces().Replace(text, " ").Trim().ToLowerInvariant();

    private static string Title(string title, string problem)
    {
        var t = Spaces().Replace(title.Length > 0 ? title : problem, " ").Trim();
        if (title.Length == 0 && t.IndexOf(". ", StringComparison.Ordinal) is var dot and > 15) t = t[..dot];
        return t.Length <= 90 ? t.TrimEnd('.') : t[..89] + "…";
    }

    private static string Cut(string? text, int max) => text is null ? "" : text.Length <= max ? text : text[..max] + "…";
}
