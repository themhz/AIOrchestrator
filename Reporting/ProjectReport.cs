// What the dashboard tells a person: which features the application has and why each has its status, what is still wrong in plain words, why execution
// stopped, whether the application can be used, and what to do next. Plain C# over what the app already stores: no I/O, no agent, no cost to draw.
//   - A feature is a requirement that describes the application. Headings name the areas; the goal, technology and process rules are listed apart.
//   - Missing verification is never called a defect, and a failing check is not called a broken feature: it is not known which of the two is wrong.
//   - Internal ids, commands, selectors and full agent text are in each problem's technical details, not in what is read first.
using System.Globalization;
using System.Text.RegularExpressions;

public enum FeatureStatus { Verified, NotVerified, BeingCorrected, Failed, NotImplemented }
public enum ProblemKind { Defect, NotVerified, BrowserCheck, BuildFails, TestsFail, Decision, Unconfirmed, Disputed, CheckGone }
public enum Usability { Yes, YesWithProblems, Partly, Unknown, No }

public sealed record ReportInput(TaskBoard Board, ProjectMemory? Memory, CodeState? Code, IReadOnlyList<(BrowserRecord Record, bool Holds, string? Why)> Browser, string? ProjectBudget = null);

public sealed record TechnicalLine(string Label, string Text);
public sealed record ProblemCard(string Id, ProblemKind Kind, string KindText, string Title, string Feature, string Expected, string Actual, string Impact, string Correction, string Verification,
    bool Blocks, string State, IReadOnlyList<TechnicalLine> Technical, bool CanConfirm, bool CanDismiss, NavTarget? Go);
public sealed record FeatureCard(string Id, string Name, FeatureStatus Status, string Why, NavTarget? Go);
public sealed record FeatureArea(string Name, IReadOnlyList<FeatureCard> Features);
public sealed record RuleRow(string Id, string Text, string? Problem);
public sealed record NextStep(string Text, NavTarget? Go);
public sealed record LimitRow(string Label, string Value, string Css);
public sealed record Situation(bool Stopped, bool NeedsYou, string Headline, string Why, IReadOnlyList<string> Unfinished, Usability Usable, string UsableText,
    IReadOnlyList<NextStep> Next, IReadOnlyList<LimitRow> Limits, string? RawMessage, string? Reason);   // Reason: HumanReasonKind of a repair that waits
public sealed record ReportCounts(int Features, int FeaturesVerified, int ProblemsOpen, int ProblemsResolved);

public static partial class ReportText
{
    public static string StatusName(FeatureStatus s) => s switch
    {
        FeatureStatus.Verified => "Implemented and verified", FeatureStatus.NotVerified => "Implemented, not verified", FeatureStatus.BeingCorrected => "Being corrected",
        FeatureStatus.Failed => "Failed", _ => "Not implemented",
    };

    [GeneratedRegex(@"\s*[\(\[](?:(?:IS|CH|BE|AC|R)\d+|task-\d+)(?:\s*,\s*(?:(?:IS|CH|BE|AC|R)\d+|task-\d+))*[\)\]]")] private static partial Regex IdList();
    [GeneratedRegex(@"\b(?:IS|CH|BE|AC|R)\d+\b(?::\s*|\s+(?=[A-Z]))")] private static partial Regex IdBeforeTitle();
    [GeneratedRegex(@"(?<start>\A|[.!?]\s+)?\b(?<kind>IS|CH|BE|AC|R)\d+\b")] private static partial Regex BareId();
    [GeneratedRegex(@"\btask-\d+\b")] internal static partial Regex TaskRef();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"(?<=[.!?])\s+")] private static partial Regex SentenceEnd();
    [GeneratedRegex(@"\A\s*(?:FAIL(?:ED)?|PASS(?:ED)?|UNVERIFIED|PARTIAL)\s*[.:–-]\s*", RegexOptions.IgnoreCase)] private static partial Regex Verdict();

    // Without the app's own ids.
    public static string Plain(string? text)
    {
        var without = IdBeforeTitle().Replace(IdList().Replace(text ?? "", ""), "");
        // an id that is part of a sentence is replaced by what it stands for, so that the sentence stays whole
        without = BareId().Replace(without, m =>
        {
            var noun = m.Groups["kind"].Value switch { "IS" => "an earlier problem", "CH" => "a change", "BE" => "a browser run", "AC" => "an acceptance criterion", _ => "a requirement" };
            return m.Groups["start"].Success ? m.Groups["start"].Value + char.ToUpperInvariant(noun[0]) + noun[1..] : noun;
        });
        return Spaces().Replace(TaskRef().Replace(without, "a task"), " ").Trim();
    }

    // The first whole sentences of a longer text, never a cut-off one. null: not even one whole sentence fits.
    public static string? Sentences(string? text, int max = 400)
    {
        var plain = Plain(Verdict().Replace(text ?? "", ""));
        if (plain.Length == 0) return null;
        var cut = plain.EndsWith('…');
        var parts = SentenceEnd().Split(plain);
        var result = "";
        for (var i = 0; i < parts.Length; i++)
        {
            var whole = parts[i].Length > 0 && (parts[i][^1] is '.' or '!' or '?' || i == parts.Length - 1 && !cut);
            if (!whole || result.Length + parts[i].Length > max) break;
            result += (result.Length > 0 ? " " : "") + parts[i];
        }
        return result.Length > 0 ? result : null;
    }
}

public sealed partial class ProjectReport
{
    public required Situation Situation { get; init; }
    public IReadOnlyList<ProblemCard> Problems { get; init; } = [];      // what blocks delivery
    public IReadOnlyList<ProblemCard> Resolved { get; init; } = [];
    public IReadOnlyList<ProblemCard> Known { get; init; } = [];         // recorded, does not block
    public IReadOnlyList<FeatureArea> Areas { get; init; } = [];
    public IReadOnlyList<RuleRow> Rules { get; init; } = [];
    public required ReportCounts Counts { get; init; }

    private const string ContextRefusal = "essential context does not fit";      // ContextBuilder's refusal, kept in the blocked task's note

    [GeneratedRegex(@"\b(tech|technology|technologies|technical|stack|tooling|quality|constraints?|rules|process|conventions|out of scope|non[- ]goals?)\b|τεχνολογ|ποιότητ|περιορισμ|κανόν", RegexOptions.IgnoreCase)]
    private static partial Regex RuleArea();
    [GeneratedRegex(@"\A(do not|don't|never|avoid|reuse|use only|only use|keep (the )?(code|architecture)|deliver )", RegexOptions.IgnoreCase)]
    private static partial Regex RuleLine();

    private sealed record Requirement(BlueprintItem Item, string Area, bool Rule);

    public static ProjectReport Build(ReportInput input)
    {
        var board = input.Board;
        var requirements = Classify(input.Memory);
        var issues = board.Project.Issues;
        var open = issues.Where(i => i.Blocks).Select(i => Card(input, requirements, i)).ToList();
        var resolved = issues.Where(i => i.Status is IssueStatus.Resolved or IssueStatus.Dismissed).OrderByDescending(i => i.ResolvedAt).Select(i => Card(input, requirements, i)).ToList();
        var known = issues.Where(i => i.Status == IssueStatus.Known).Select(i => Card(input, requirements, i)).ToList();

        var features = requirements.Where(r => !r.Rule).Select(r => (r.Area, Card: Feature(input, r.Item, open))).ToList();
        var areas = features.GroupBy(f => f.Area).Select(g => new FeatureArea(g.Key, [.. g.Select(f => f.Card)])).ToList();
        var rules = requirements.Where(r => r.Rule).Select(r => new RuleRow(r.Item.Id, r.Item.Text,
            issues.FirstOrDefault(i => i.Blocks && i.Requirements.Contains(r.Item.Id)) is { } i ? open.First(c => c.Id == i.Id).Title : null)).ToList();
        var counts = new ReportCounts(features.Count, features.Count(f => f.Card.Status == FeatureStatus.Verified), open.Count, resolved.Count);

        return new ProjectReport
        {
            Situation = Describe(input, open, [.. features.Select(f => f.Card)]),
            Problems = [.. open.OrderBy(c => c.Kind is ProblemKind.NotVerified or ProblemKind.Unconfirmed or ProblemKind.Disputed ? 1 : 0)],
            Resolved = resolved, Known = known, Areas = areas, Rules = rules, Counts = counts,
        };
    }

    // ---- requirements: areas, features and rules ------------------------------------------------------------------------------------------------

    // The requirements with the area each is under, and whether it is a rule rather than a feature (also what a change request is chosen from, see FeatureCatalog).
    public static IReadOnlyList<(BlueprintItem Item, string Area, bool Rule)> Requirements(ProjectMemory? memory) => [.. Classify(memory).Select(r => (r.Item, r.Area, r.Rule))];

    private static List<Requirement> Classify(ProjectMemory? memory)
    {
        if (memory is null) return [];
        var blueprint = memory.Blueprint;
        var source = memory.Revisions.LastOrDefault(r => r.SourceText is not null)?.SourceText ?? "";
        var headings = RequirementText.Headings(source);
        var under = new Dictionary<string, string?>();
        string? heading = null;
        foreach (var (item, _) in RequirementText.Split(source))
        {
            var key = RequirementText.Normalize(Redaction.Redact(item).Trim());
            if (headings.Contains(RequirementText.Normalize(item))) heading = item; else under.TryAdd(key, heading);
        }
        var components = blueprint.Where(i => i.Kind == BlueprintKind.Component).ToList();
        var list = new List<Requirement>();
        foreach (var r in blueprint.Where(i => i.Kind == BlueprintKind.Requirement))
        {
            var text = RequirementText.Normalize(r.Text);
            if (headings.Contains(text) || text.EndsWith(':')) continue;      // it names a part of the requirements; it is not one to build
            var written = under.TryGetValue(text, out var area);
            var goal = headings.Count > 0 && written && area is null;           // said before the first heading: what the project is
            area ??= components.FirstOrDefault(c => c.Refs.Contains(r.Id))?.Text.Split(':')[0].Trim() ?? (headings.Count > 0 ? "Other" : "Features");
            list.Add(new Requirement(r, area, goal || RuleArea().IsMatch(area) || RuleLine().IsMatch(text)));
        }
        return list;
    }

    private static FeatureCard Feature(ReportInput input, BlueprintItem item, List<ProblemCard> open)
    {
        var board = input.Board;
        var running = board.Project.Status == ProjectStatus.Running;
        FeatureCard Is(FeatureStatus status, string why, NavTarget? go = null) => new(item.Id, item.Text, status, why, go);

        var corrective = board.Project.Changes.SelectMany(c => c.Corrective.Concat(c.Rechecks.Select(x => x.Split('=').Last()))).ToHashSet();
        var builders = board.Tasks.Where(t => t.Requirements.Contains(item.Id)).ToList();
        var own = builders.Where(t => !corrective.Contains(t.Id)).ToList();
        if (own.Count == 0) own = builders;
        if (own.Count == 0)
            return Is(FeatureStatus.NotImplemented, board.Project.Deferred.FirstOrDefault(d => d.Requirement == item.Id) is { } later ? "Left out of the plan: " + ReportText.Plain(later.Reason) : "No task of the plan builds it.");
        if (own.Count(t => t.State == TaskState.Completed) is var done && done < own.Count)
            return Is(FeatureStatus.NotImplemented, $"Its work is not finished ({done} of {own.Count} task(s) done).",
                new NavTarget(NavPlace.Task, own.First(t => t.State != TaskState.Completed).Id));

        var linked = board.Project.Issues.Where(i => i.Blocks && i.Requirements.Contains(item.Id)).Select(i => (Issue: i, Card: open.First(c => c.Id == i.Id))).ToList();
        if (linked.FirstOrDefault(x => x.Issue.Status == IssueStatus.Fixing) is { Card: { } fixing })
            return Is(FeatureStatus.BeingCorrected, running ? $"A correction is being worked on: {fixing.Title}." : $"A correction is planned, but nothing is running now: {fixing.Title}.", new NavTarget(NavPlace.Problem, fixing.Id));
        if (linked.FirstOrDefault(x => x.Card.Kind == ProblemKind.Defect) is { Card: { } defect })
            return Is(FeatureStatus.Failed, $"The final review found a defect: {defect.Title}.", new NavTarget(NavPlace.Problem, defect.Id));
        if (linked.FirstOrDefault(x => x.Card.Kind == ProblemKind.BrowserCheck) is { Card: { } check })
            return Is(FeatureStatus.NotVerified, "A browser check that covers it failed. It is not known yet whether the feature or the check is wrong.", new NavTarget(NavPlace.Problem, check.Id));
        if (linked.Count > 0) return Is(FeatureStatus.NotVerified, $"Not proven yet: {linked[0].Card.Title}.", new NavTarget(NavPlace.Problem, linked[0].Card.Id));

        var commands = input.Code?.Commands ?? [];
        if (commands.Count == 0) return Is(FeatureStatus.NotVerified, "No build or test command is authorized, so the app has not run it.", new NavTarget(NavPlace.Verification) { Text = "Authorize verification" });
        if (running) return Is(FeatureStatus.NotVerified, "The code is being changed. It is verified when the run reaches verification.");
        if (commands.Any(c => c.Kind == "build" && c.Now == VerificationOutcome.Failed)) return Is(FeatureStatus.NotVerified, "The application does not build, so nothing in it can be confirmed.");
        if (commands.Any(c => c.Now == VerificationOutcome.Failed)) return Is(FeatureStatus.NotVerified, "The automated tests fail, so it is not confirmed.");
        if (commands.Any(c => c.Now != VerificationOutcome.Passed)) return Is(FeatureStatus.NotVerified, "The checks have not been run on the code as it is now.");
        var checks = board.Project.Browser is { Enabled: true } ? Latest(input.Browser).Where(r => builders.Any(t => t.Id == r.TaskId)).ToList() : [];
        if (checks.FirstOrDefault(r => !r.Passed) is { } failed) return Is(FeatureStatus.NotVerified, "A browser check of its work failed.", new NavTarget(NavPlace.BrowserResult, failed.Id));
        if (checks.Any(r => r.Print != input.Code!.Print)) return Is(FeatureStatus.NotVerified, "A browser check of its work was not run on the code as it is now.");
        return Is(FeatureStatus.Verified, (own.All(t => t.ReviewApproved) ? "Built and reviewed. " : "Built. ")
            + (checks.Count > 0 ? "The build, the tests and the browser checks of the task that built it pass on the current code." : "The build and tests pass on the current code; no browser check opens it."));
    }

    private static IEnumerable<BrowserRecord> Latest(IReadOnlyList<(BrowserRecord Record, bool Holds, string? Why)> browser) =>
        browser.GroupBy(b => (b.Record.TaskId, b.Record.Spec)).Select(g => g.MaxBy(b => b.Record.At).Record);

    // ---- one problem, in words ---------------------------------------------------------------------------------------------------------------------

    private static ProblemCard Card(ReportInput input, List<Requirement> requirements, Issue i)
    {
        var board = input.Board;
        var running = board.Project.Status == ProjectStatus.Running;
        var check = i.RegressionTests.FirstOrDefault();
        var command = i.Source == Issue.Verification ? board.Project.VerifyCommands.FirstOrDefault(c => c.Command == check) : null;
        var record = i.Source == Issue.Browser && check is not null
            ? Latest(input.Browser).Where(r => $"browser {r.TaskId}/{r.Spec}" == check).MaxBy(r => r.At) : null;
        var asks = i.Category is RequirementProblem.Decision or RequirementProblem.Architecture || i.Status == IssueStatus.NeedsPerson;

        var kind = i.CheckGone ? ProblemKind.CheckGone
            : asks ? ProblemKind.Decision
            : i.Source == Issue.Verification ? (command?.Kind == "build" ? ProblemKind.BuildFails : ProblemKind.TestsFail)
            : i.Source == Issue.Browser ? ProblemKind.BrowserCheck
            : i.Status == IssueStatus.FixedUnverified ? ProblemKind.Unconfirmed
            : i.Status == IssueStatus.Disputed ? ProblemKind.Disputed
            : i.Category is RequirementProblem.Unverified or RequirementProblem.Infrastructure ? ProblemKind.NotVerified
            : ProblemKind.Defect;

        var linked = i.Requirements.Select(id => requirements.FirstOrDefault(r => r.Item.Id == id)).Where(r => r is not null).Select(r => r!).ToList();
        var areas = linked.Where(r => !r.Rule).Select(r => r.Area).Distinct().ToList();
        var area = areas.Count switch
        {
            0 => kind is ProblemKind.BuildFails or ProblemKind.TestsFail || i.Requirements.Count == 0 ? "The whole application" : "No single feature: a rule for how it is built",
            1 => areas[0],
            2 => areas[0] + " and " + areas[1],
            _ => $"{areas[0]}, {areas[1]} and {areas.Count - 2} more",
        };
        var feature = linked.Count == 1 && !linked[0].Rule ? $"{area}: {linked[0].Item.Text}" : area;
        var subject = areas.Count > 0 ? area : i.Requirements.Count == 0 ? "The application" : "This requirement";
        var said = ReportText.Sentences(i.Problem);
        var title = kind switch
        {
            ProblemKind.BuildFails => "The application does not build",
            ProblemKind.TestsFail => "The automated tests fail",
            _ when i.Source == Issue.Browser => subject + (kind == ProblemKind.Decision ? ": a page answered with an unexpected error" : kind == ProblemKind.CheckGone ? ": the browser check is no longer run" : ": browser check failed"),
            _ => i.Title.EndsWith('…') ? ReportText.Sentences(i.Problem, 120)?.TrimEnd('.') ?? ReportText.Plain(i.Title.TrimEnd('…')) : ReportText.Plain(i.Title),
        };
        var expected = kind switch
        {
            ProblemKind.BuildFails => "The application builds without errors.",
            ProblemKind.TestsFail => "All automated tests pass.",
            _ when i.Source == Issue.Browser => $"The automated browser check of {(areas.Count > 0 ? area : "it")} completes at every screen width.",
            _ when linked.Count > 0 => string.Join(" ", linked.Take(2).Select(r => r.Item.Text.TrimEnd('.') + ".")),
            _ => "The application works as your requirements describe.",
        };
        var actual = kind switch
        {
            ProblemKind.BuildFails => "The build stopped with an error.",
            ProblemKind.TestsFail => "The test run reported failures.",
            _ when i.Source == Issue.Browser => Stopped(record),
            _ => said ?? title + ".",
        };
        var impact = kind switch
        {
            ProblemKind.BuildFails => "The application cannot be built, so it cannot be delivered as it is.",
            ProblemKind.TestsFail => "It is not known whether what these tests cover still works.",
            ProblemKind.BrowserCheck => $"{subject} has not been successfully verified.",
            ProblemKind.NotVerified => "Nothing is known to be broken. It has not been proven that " + (areas.Count > 0 ? area + " works." : "this requirement is met."),
            ProblemKind.Unconfirmed => "A change was made for it, but nothing has shown that it is solved.",
            ProblemKind.Disputed => "It was solved before and is reported again. It is not confirmed that it is back.",
            ProblemKind.CheckGone => $"The check that failed is no longer run, so {(areas.Count > 0 ? area : "it")} is not verified.",
            ProblemKind.Decision => "Work on it waits for your answer.",
            _ => i.Violates == "security" ? "A security weakness: it can be misused."
                : i.Violates == "data" ? "Data can be lost or become wrong."
                : $"{subject} does not do what was asked in this case, and the people using it can run into this.",
        };
        var correction = kind switch
        {
            ProblemKind.BuildFails => "Fix the error that stops the build.",
            ProblemKind.TestsFail => "Find what makes the tests fail, and correct it in the application or in the test.",
            ProblemKind.BrowserCheck => "Find out whether the feature is broken or the browser test is outdated, and correct whichever is wrong.",
            ProblemKind.NotVerified => "Show that it works with a test or a browser check. Change the application only if that shows a defect.",
            ProblemKind.Unconfirmed => "Have it confirmed: repeat the final review, or answer Fix it or Dismiss.",
            ProblemKind.Disputed => "Reproduce it with a test before anything is changed.",
            ProblemKind.CheckGone => "Say whether the check was meant to be removed: Fix it, or Dismiss.",
            ProblemKind.Decision => i.Source == Issue.Browser ? "Say whether these error pages are intended." : "Say what is intended: Fix it, or Dismiss.",
            _ => "Change the application so that this no longer happens." + (i.Pattern.Length > 0 ? $" The same kind of mistake is looked for elsewhere ({ReportText.Plain(i.Pattern).TrimEnd('.')})." : ""),
        };
        var verification = i.Source switch
        {
            Issue.Verification => "The same command runs again and has to succeed.",
            Issue.Browser => "The same browser check runs again and has to pass at every screen width.",
            _ => "The next final review has to confirm it in the code" + (board.Project.VerifyCommands.Count > 0 ? ", after the build and tests pass." : ". No test command is authorized, so only the review looks at it."),
        };
        var state = i.Status switch
        {
            IssueStatus.Resolved => "Resolved", IssueStatus.Dismissed => "Dismissed by you or no longer asked", IssueStatus.Known => "Known, does not block",
            _ when asks => "Needs your decision",
            IssueStatus.Fixing => running ? "Being fixed now" : "Correction planned, not running",
            IssueStatus.FixedUnverified => "Changed, not confirmed", IssueStatus.Reopened => "Back again", IssueStatus.Disputed => "Reported again, not confirmed",
            _ => "Open",
        };
        var kindText = kind switch
        {
            ProblemKind.Defect => "Defect found by review", ProblemKind.NotVerified => "Not verified", ProblemKind.BrowserCheck => "Verification failed",
            ProblemKind.BuildFails => "Build fails", ProblemKind.TestsFail => "Tests fail", ProblemKind.Decision => "Needs your decision",
            ProblemKind.Unconfirmed => "Fix not confirmed", ProblemKind.Disputed => "Reported again", _ => "Check no longer run",
        };

        var technical = new List<TechnicalLine>
        {
            new("Reference", $"{i.Id} · {i.Severity} severity · found by {(i.Source == Issue.Person ? "you" : i.Source == Issue.Review ? "the final review" : "the app's " + i.Source + " check")}"
                + (i.ChangeIds.Count > 0 ? " · worked on in " + string.Join(", ", i.ChangeIds) : "")),
        };
        void Add(string label, string? text) { if (!string.IsNullOrWhiteSpace(text)) technical.Add(new(label, text)); }
        Add("Requirements", string.Join("\n", i.Requirements.Select(id => requirements.FirstOrDefault(r => r.Item.Id == id) is { } r ? $"{id} {r.Item.Text}" : id)));
        Add("As reported", i.Problem);
        Add("Files", string.Join("\n", i.Files));
        Add("Check", string.Join("\n", i.RegressionTests));
        if (record is not null)
            Add($"Browser run {record.Id}", string.Join("\n", record.Viewports.Select(v => $"{v.Width} px: {(v.Passed ? "passed" : "failed")}, {v.StepsDone} of {v.StepsTotal} steps"
                + string.Concat(v.Findings.Take(10).Select(f => $"\n  {f.Kind}: {f.Text}")))));
        if (command is not null && input.Code?.Commands.FirstOrDefault(c => c.Command == command.Command) is { Tail.Length: > 0 } output) Add("Command output (end)", output.Tail);
        Add("Cause given by the developer", i.RootCause);
        Add("How it was closed", i.Resolution);

        var go = !i.Blocks ? null
            : i.Source == Issue.Browser && record is not null ? new NavTarget(NavPlace.BrowserResult, record.Id)
            : i.Source == Issue.Verification ? new NavTarget(NavPlace.Verification)
            : kind == ProblemKind.Unconfirmed ? new NavTarget(NavPlace.RepeatReview)
            : i.Source == Issue.Review ? new NavTarget(NavPlace.FinalReview) : null;

        return new ProblemCard(i.Id, kind, kindText, title, feature, expected, actual, impact, correction, verification, i.Blocks, state, technical,
            i.Blocks && !running && (asks || i.Status == IssueStatus.FixedUnverified), i.Blocks && !running && (i.Source is Issue.Review or Issue.Person || i.CheckGone), go);
    }

    // Where a browser check stopped, in words (what it looked for is in the technical details).
    private static string Stopped(BrowserRecord? record)
    {
        var failed = record?.Viewports.Where(v => !v.Passed).ToList();
        if (failed is not { Count: > 0 }) return "The automated browser check did not complete.";
        var widths = string.Join(" and ", failed.Select(v => v.Width + " px"));
        var first = failed[0];
        if (first.StepsDone < first.StepsTotal) return $"The automated browser check could not complete at {widths}: it stopped at step {first.StepsDone + 1} of {first.StepsTotal}.";
        var what = first.Findings.FirstOrDefault()?.Kind switch
        {
            "status" => "a page answered with an error", "console" => "the browser console showed an error", "pageerror" => "the page had a script error",
            "request" => "a request of the page failed", "overflow" => "the page is wider than the screen", "image" => "an image did not load", _ => "it found something wrong",
        };
        return $"The automated browser check ran every step at {widths}, but {what}.";
    }

    // ---- why it stopped, whether it can be used, what to do --------------------------------------------------------------------------------------

    private static Situation Describe(ReportInput input, List<ProblemCard> open, List<FeatureCard> features)
    {
        var board = input.Board;
        var p = board.Project;
        var tasks = board.Tasks;
        var running = p.Status == ProjectStatus.Running;
        var stopped = p.Status is ProjectStatus.Stopped or ProjectStatus.Failed or ProjectStatus.NeedsAttention or ProjectStatus.AwaitingApproval;
        // at the final review with every finding dismissed: the stored message still lists them, so it is not repeated here
        var answered = p.Status == ProjectStatus.NeedsAttention && p.Phase == ProjectPhase.FinalReview && board.FinalFindingsAnswered && tasks.All(t => t.State == TaskState.Completed);
        var dismissed = p.Issues.Count(i => i.Source == Issue.Review && i.Status == IssueStatus.Dismissed);
        var reason = stopped && !answered && Enum.TryParse<HumanReasonKind>(p.RepairState?.Reason, out var kind) ? kind : (HumanReasonKind?)null;
        // (a project of the previous version stored a failure to plan the repair as "no progress")
        if (reason == HumanReasonKind.NoProgress && p.RepairState?.Text?.StartsWith("The repair could not be planned", StringComparison.Ordinal) == true) reason = HumanReasonKind.Planning;
        var blocked = tasks.Where(t => t.State == TaskState.Blocked).ToList();
        var byUser = p.Status == ProjectStatus.Stopped && p.Message == "Stopped by the user.";
        var (spent, unpriced) = RepairSpend.Of(board);
        var policy = p.Repair is { Enabled: true } enabled ? enabled : null;
        var rounds = p.RepairState?.Rounds.Count ?? 0;
        var raw = p.RepairState?.Text ?? p.Message;
        static string N(double d) => d.ToString("0.#", CultureInfo.InvariantCulture);
        // a task is spoken of by its title, not by its number
        string Said() => ReportText.Sentences(ReportText.TaskRef().Replace(raw ?? "", m => board.Get(m.Value) is { } t ? $"“{t.Title}”" : m.Value), 600) ?? "The details are below.";

        var headline = p.Status switch
        {
            ProjectStatus.Running => "Working",
            ProjectStatus.Completed => open.Count == 0 ? "Finished" : "Finished, with open problems",
            ProjectStatus.Idle => "Not started",
            ProjectStatus.AwaitingApproval => p.Phase == ProjectPhase.PlanApproval ? "Waiting for you: approve the plan" : "Waiting for you: accept a task",
            ProjectStatus.Stopped => byUser ? "Stopped by you" : "Stopped",
            ProjectStatus.Failed => "Stopped by an error",
            _ when answered => "Nothing is open: ready to finish",
            _ => reason switch
            {
                HumanReasonKind.Budget => "Stopped: the repair budget is used up",
                HumanReasonKind.RoundLimit => "Stopped: all repair rounds are used",
                HumanReasonKind.NoProgress => "Stopped: another repair would not help",
                HumanReasonKind.Planning => "Stopped: the repair could not be planned",
                HumanReasonKind.Decision or HumanReasonKind.Architecture => "Stopped: your decision is needed",
                HumanReasonKind.Permission => "Stopped: your permission is needed",
                HumanReasonKind.Evidence => "Stopped: a fix is not confirmed yet",
                HumanReasonKind.Infrastructure => "Stopped: the checks could not run on this computer",
                _ => blocked.Count > 0 ? "Stopped: a task is blocked" : open.Count > 0 ? "Stopped: the final review did not approve the application" : "Stopped: your attention is needed",
            },
        };
        var why = p.Status switch
        {
            ProjectStatus.Running => "Agents are working. The result is judged when they finish.",
            ProjectStatus.Completed => open.Count > 0 ? "It was completed, and problems were recorded since."
                : dismissed == 0 ? "The final review approved the application."
                : $"Nothing is open. {(dismissed == 1 ? "1 finding of the final review was" : dismissed + " findings of the final review were")} dismissed by you and not corrected.",
            ProjectStatus.Idle => "Nothing has run yet.",
            ProjectStatus.AwaitingApproval => p.Phase == ProjectPhase.PlanApproval ? "No task is built before you approve the plan." : "The next work waits until you accept the task or send it back.",
            ProjectStatus.Stopped => byUser ? "You pressed Stop. Nothing that was done is lost." : Said(),
            ProjectStatus.Failed => "An error stopped the run: " + Said(),
            _ when answered => "You dismissed what the final review found. Press Continue: the project is closed without a new review, unless the code has changed since it.",
            _ => reason switch
            {
                HumanReasonKind.Budget when unpriced == 0 && policy is not null => $"The automatic repair used about {N(spent)} of the {N(policy.MaxCredits)} estimated credits you authorized, so it does not start another round.",
                HumanReasonKind.RoundLimit when policy is not null => (policy.MaxRounds == 1 ? "The authorized repair round was used" : $"All {policy.MaxRounds} authorized repair rounds were used")
                    + $" and {(open.Count == 1 ? "1 problem is" : open.Count + " problems are")} still open.",
                HumanReasonKind.Decision => $"{open.Count(c => c.State == "Needs your decision")} problem(s) can only be settled by you.",
                HumanReasonKind.Evidence => "Nothing has confirmed yet that the corrections work.",
                not null => Said(),
                _ => blocked.Count > 0 ? "A task could not be finished, so the work after it has not run." : open.Count > 0 ? "The final review found problems that are still open." : Said(),
            },
        };

        var total = features.Count;
        var notBuilt = features.Count(f => f.Status == FeatureStatus.NotImplemented);
        var notVerified = features.Count(f => f.Status == FeatureStatus.NotVerified);
        var failed = features.Count(f => f.Status == FeatureStatus.Failed);
        var correcting = features.Count(f => f.Status == FeatureStatus.BeingCorrected);
        var unfinished = new List<string>();
        if (open.Count > 0) unfinished.Add($"{open.Count} problem{(open.Count == 1 ? "" : "s")} still block{(open.Count == 1 ? "s" : "")} delivery.");
        if (tasks.Count(t => t.State != TaskState.Completed) is > 0 and var left) unfinished.Add(left == 1 ? "1 task is not finished." : $"{left} tasks are not finished.");
        if (failed > 0) unfinished.Add($"{failed} of {total} {(total == 1 ? "feature" : "features")} {(failed == 1 ? "has" : "have")} a defect found by review.");
        if (correcting > 0) unfinished.Add($"{Of(correcting, total)} being corrected.");
        if (notBuilt > 0) unfinished.Add($"{Of(notBuilt, total)} not built.");
        if (notVerified > 0) unfinished.Add($"{Of(notVerified, total)} built but not confirmed to work.");
        if (p.Status != ProjectStatus.Completed && p.Status != ProjectStatus.Idle && p.FinalVerdict != "approved" && !answered) unfinished.Add("The final review has not approved the application.");

        var (usable, usableText) = Usable(input, open, notBuilt, total);

        var next = new List<NextStep>();
        void Do(string text, NavTarget go) { if (!next.Any(n => n.Go == go)) next.Add(new NextStep(text, go)); }
        if (!running && p.Status != ProjectStatus.Idle)
        {
            if (p.Status == ProjectStatus.AwaitingApproval)
            {
                if (p.Phase == ProjectPhase.PlanApproval) Do("Approve or reject the plan.", new NavTarget(NavPlace.PlanApproval));
                else Do("Accept the task or send it back.", new NavTarget(NavPlace.Acceptance, board.AwaitingAcceptance.FirstOrDefault()?.Id));
            }
            if (answered) Do("Press Continue to finish the project.", new NavTarget(NavPlace.Continue));
            if (p.Status != ProjectStatus.Completed)
            {
                foreach (var t in blocked.Take(3))
                {
                    if (t.Note?.StartsWith(TaskBoard.AuthorizationNote, StringComparison.Ordinal) == true) Do($"“{t.Title}” waits for your authorization.", new NavTarget(NavPlace.Authorization, t.Id));
                    else if (board.ReviewFailed.Any(r => r.Id == t.Id) || board.AwaitingVerification.Any(r => r.Id == t.Id)) Do($"“{t.Title}” was built but not judged.", new NavTarget(NavPlace.ReviewFailed, t.Id));
                    else Do($"“{t.Title}” is blocked: fix it and move it back to Pending.", new NavTarget(NavPlace.Task, t.Id) { Text = "Open blocked task" });
                    if (t.Note?.Contains(ContextRefusal, StringComparison.Ordinal) == true) Do("The task needs more context than the project allows.", new NavTarget(NavPlace.ContextBudget));
                }
                foreach (var t in board.BrowserHeld.Take(3)) Do($"Answer the question about the browser check of “{t.Title}”.", new NavTarget(NavPlace.BrowserQuestion, t.Id));
                if (board.PlannedChange is { } planned) Do("A correction is proposed and waits for your approval.", new NavTarget(NavPlace.Change, planned.Id));
                foreach (var c in p.Changes.Where(c => c.Status == ChangeStatus.NeedsPerson).Take(2))
                    Do("A reported bug or change needs your answer.", new NavTarget(NavPlace.Change, c.Id) { Text = "Open the change" });
                // the same condition under which the project panel offers "Accept without full re-verification"
                if (p.Status == ProjectStatus.NeedsAttention && p.Changes.FirstOrDefault(c => c.Status == ChangeStatus.Fixing && string.IsNullOrEmpty(c.Note) && c.Corrective.Count > 0
                        && (c.AtRisk.Any(r => r.State != AtRiskTask.Cleared) || c.NotReVerified.Count > 0 || p.Message?.Contains(c.Id + ":") == true)) is { } unproven)
                    Do("A change is not fully verified: have it checked again, or accept it as it is.", new NavTarget(NavPlace.Change, unproven.Id) { Text = "Review the unverified change" });
                switch (reason)
                {
                    case HumanReasonKind.Budget: Do("Decide whether to spend more: raise the repair budget, save it, then press Continue.", new NavTarget(NavPlace.RepairBudget)); break;
                    case HumanReasonKind.RoundLimit: Do("Decide whether to allow more rounds, then press Continue.", new NavTarget(NavPlace.RepairRounds)); break;
                    case HumanReasonKind.Evidence: Do("Ask for the final review again, or answer Fix it or Dismiss on each problem.", new NavTarget(NavPlace.RepeatReview)); break;
                    case HumanReasonKind.Infrastructure: Do("Install or repair what is missing on this computer, then press Continue.", new NavTarget(NavPlace.Verification)); break;
                    case HumanReasonKind.Permission: Do("Give or refuse the permission that is asked.", new NavTarget(NavPlace.Authorization)); break;
                }
                if (board.EffectiveMode == ProjectMode.Waterfall && p.VerifyCommands.Count == 0) Do("No build or test command is authorized, so nothing can be proven.", new NavTarget(NavPlace.Verification) { Text = "Authorize verification" });
            }
            if (open.Count > 0) Do(reason is HumanReasonKind.Decision or HumanReasonKind.Architecture ? "Answer each problem that waits for you." : "See what is still open.", new NavTarget(NavPlace.Problems));
            if (open.FirstOrDefault(c => c.Go?.Place == NavPlace.BrowserResult) is { Go: { } failedTest }) Do("See where the browser check stopped.", failedTest);
            if (ProjectDirector.StoppedAtRefusedReview(board)) Do("Recover the final review from its stored answer (project panel, under the status): nothing is run again.", new NavTarget(NavPlace.ProjectPanel) { Text = "Open the recovery" });
            else if (p.Status is ProjectStatus.Stopped or ProjectStatus.Failed) Do(p.Status == ProjectStatus.Failed ? "Remove the cause of the error, then press Continue." : "Press Continue to go on from where it stopped.", new NavTarget(NavPlace.Continue));
            if (stopped && next.Count == 0) Do("The project panel says what is waiting.", new NavTarget(NavPlace.ProjectPanel));
        }

        var limits = new List<LimitRow>();
        if (policy is null) limits.Add(new("Automatic repair", "off", "dash-rounds"));
        else
        {
            limits.Add(new("Repair rounds", $"{rounds} of {policy.MaxRounds} used, {(policy.MaxRounds - rounds > 0 ? (policy.MaxRounds - rounds) + " left" : "none left")}", "dash-rounds"));
            limits.Add(new("Repair budget", unpriced > 0 && spent <= 0 ? $"use not known, limit {N(policy.MaxCredits)} estimated credits"
                : $"{(spent is > 0 and < 0.1 ? "less than 0.1" : "about " + N(spent))} of {N(policy.MaxCredits)} estimated credits used, {(policy.MaxCredits - spent > 0 ? "about " + N(policy.MaxCredits - spent) + " left" : "nothing left")}", "dash-repair-cost"));
        }
        if (input.ProjectBudget is not null) limits.Add(new("Project budget", input.ProjectBudget, "dash-project-budget"));
        var (cost, costUnpriced) = board.CostTotals();
        limits.Add(new("Spent on the project so far", costUnpriced > 0 && cost <= 0 ? "not known" : (cost is > 0 and < 0.1 ? "less than 0.1 estimated credits" : $"about {N(cost)} estimated credits")
            + (costUnpriced > 0 ? $" (+ {costUnpriced} run(s) not known)" : ""), "dash-total-cost"));

        return new Situation(stopped, stopped, headline, why, unfinished, usable, usableText, next, limits, stopped ? raw : null, reason?.ToString());
    }

    private static string Of(int some, int all) => $"{some} of {all} {(all == 1 ? "feature" : "features")} {(some == 1 ? "is" : "are")}";

    private static (Usability, string) Usable(ReportInput input, List<ProblemCard> open, int notBuilt, int total)
    {
        var board = input.Board;
        var commands = input.Code?.Commands ?? [];
        if (board.Project.Status == ProjectStatus.Running) return (Usability.Unknown, "Not known while the code is being changed.");
        if (!board.Tasks.Any(t => t.State == TaskState.Completed)) return (Usability.No, "No: nothing has been built yet.");
        if (commands.Count == 0) return (Usability.Unknown, "Not known: no build or test command is authorized, so the app has never run it.");
        if (commands.Any(c => c.Kind == "build" && c.Now == VerificationOutcome.Failed)) return (Usability.No, "No: the application does not build.");
        if (commands.Any(c => c.Now == VerificationOutcome.Failed)) return (Usability.Unknown, "Not certain: automated tests fail.");
        if (commands.Any(c => c.Now != VerificationOutcome.Passed)) return (Usability.Unknown, "Not known: the checks have not been run on the code as it is now.");
        if (notBuilt > 0) return (Usability.Partly, $"Partly: it builds and its tests pass, but {Of(notBuilt, total)} not built.");
        var checks = board.Project.Browser is { Enabled: true } ? Latest(input.Browser).ToList() : [];
        if (checks.Count(r => !r.Passed) is > 0 and var failing) return (Usability.Partly, $"Partly checked: it builds and its tests pass, but {failing} of {checks.Count} browser checks fail.");
        var browser = checks.Count == 0 ? "Nothing has opened it in a browser." : checks.All(r => r.Print == input.Code!.Print) ? "Its browser checks pass too." : "Its browser checks were last run on earlier code.";
        if (open.Count(c => c.Kind == ProblemKind.Defect) is > 0 and var defects)
            return (Usability.YesWithProblems, $"Yes, with known problems: it builds and its tests pass, but {(defects == 1 ? "1 defect found by review remains" : defects + " defects found by review remain")}. {browser}");
        if (open.Count > 0) return (Usability.YesWithProblems, $"Yes, as far as it was checked: it builds and its tests pass; {open.Count} point(s) are still open. {browser}");
        return (Usability.Yes, $"Yes, as far as it was checked: it builds and its tests pass. {browser}");
    }
}
