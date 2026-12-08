using System.Text.Json;
using System.Text.RegularExpressions;

// Recovery of a project that stopped at a rejected final review before there was an issue registry (Autonomous Repair, Phase 7). Never automatic: the person
// saves the verification commands and the repair authorization, reads the preview and confirms. Nothing is reset and no completed work is touched; the stored
// final reviews become the registry, the app verifies (no agent), and the project stops, ready to Continue (see ProjectDirector.RecoverAsync).
public sealed record RecoveredFinding(string Requirement, string Problem, string Category, DateTime At, string? CoveredBy);

// Open: the latest review's findings. Fixed: earlier ones with a reviewed fix made after them. Unconfirmed: earlier ones no later change covers. Neither
// is closed by the recovery: the next final review judges them, with evidence. Changes: the changes that are still being fixed. Blocker: why it cannot be applied (null: it can).
public sealed record RecoveryPreview(int Reviews, IReadOnlyList<RecoveredFinding> Open, IReadOnlyList<RecoveredFinding> Fixed, IReadOnlyList<RecoveredFinding> Unconfirmed,
    IReadOnlyList<string> Changes, string? Blocker)
{
    public DateTime ReviewedAt { get; init; }          // when the latest final review started
}

public static partial class RepairRecovery
{
    public const string Reviewed = "recovered:";       // ProjectInfo.FinalKey: the stored review stands for the code with this fingerprint

    [GeneratedRegex(@"\b(could not|cannot|can't|was not|were not|not been|unable to)\b[^.]{0,60}\b(verif\w*|confirm\w*|run|execute\w*)\b|\bunverified\b", RegexOptions.IgnoreCase)]
    private static partial Regex NoEvidence();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    private static RecoveryPreview Nothing(string why) => new(0, [], [], [], [], why);

    // Reads only.
    public static RecoveryPreview Preview(TaskBoard board, ExecutionRecord? record)
    {
        var p = board.Project;
        if (p.Status is ProjectStatus.Running or ProjectStatus.Idle or ProjectStatus.Completed) return Nothing("Recovery is for a project that stopped before it was complete.");
        if (board.EffectiveMode != ProjectMode.Waterfall) return Nothing("Recovery is available for Waterfall projects.");
        if (p.Issues.Count > 0) return Nothing("The project already has an issue registry: there is nothing to recover.");
        if (record is null) return Nothing("The project's execution history was not found, so its final reviews cannot be read.");

        var reviews = record.Steps.Where(s => s.TaskPhase == "final-review" && s.Status == "Completed").OrderBy(s => s.StartedAt)
            .Select(s => Read(s.Output, s.StartedAt)).OfType<(bool Approved, List<RecoveredFinding> Problems)>().ToList();
        if (reviews.Count == 0 || reviews[^1].Approved || reviews[^1].Problems.Count == 0) return Nothing("There is no rejected final review with findings to recover from.");

        var open = reviews[^1].Problems;
        var seen = open.Select(f => Normal(f.Problem)).ToHashSet();
        var fixedLater = new List<RecoveredFinding>();
        var unconfirmed = new List<RecoveredFinding>();
        // newest first, so that a finding repeated across reviews is counted once, as it was last seen
        foreach (var finding in reviews.AsEnumerable().Reverse().Skip(1).SelectMany(r => r.Problems))
        {
            if (!seen.Add(Normal(finding.Problem))) continue;
            if (Covering(board, finding) is { } change) fixedLater.Add(finding with { CoveredBy = change.Id });
            else unconfirmed.Add(finding);
        }
        var blocker = p.VerifyCommands.Count == 0 ? "Save the project's verification commands first (Verification): the recovery checks the code with them."
            : p.Repair is not { Enabled: true } ? "Save the automatic repair settings first: they are your authorization for what follows the recovery."
            : null;
        return new RecoveryPreview(reviews.Count, open, [.. fixedLater.OrderBy(f => f.At)], [.. unconfirmed.OrderBy(f => f.At)], [.. ChangeFlow.Fixing(board).Select(c => c.Id)], blocker) { ReviewedAt = open[0].At };
    }

    // An approved change about the same requirement whose corrective work was reviewed and finished after the finding was made.
    private static Change? Covering(TaskBoard board, RecoveredFinding finding) => finding.Requirement.Length == 0 ? null : board.Project.Changes.LastOrDefault(c =>
        c.Status is ChangeStatus.Fixing or ChangeStatus.Verified or ChangeStatus.Accepted && c.Requirements.Contains(finding.Requirement) && c.Corrective.Count > 0
        && c.Corrective.Select(board.Get).All(t => t is { State: TaskState.Completed, ReviewApproved: true }) && c.Corrective.Any(id => board.Get(id)!.CompletedAt > finding.At));

    // A stored final review answer, of this version or an older one. null: not readable.
    private static (bool Approved, List<RecoveredFinding> Problems)? Read(string? output, DateTime at)
    {
        if (output is null) return null;
        var (start, end) = (output.IndexOf('{'), output.LastIndexOf('}'));
        if (start < 0 || end < start) return null;
        try
        {
            using var doc = JsonDocument.Parse(output[start..(end + 1)]);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("approved", out var approved) || approved.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
            var problems = new List<RecoveredFinding>();
            if (root.TryGetProperty("problems", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var item in list.EnumerateArray().Take(Contracts.MaxList))
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    string Text(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
                    var problem = ExecutionStore.Clean(Text("problem")) ?? "";
                    if (problem.Length == 0) continue;
                    var requirement = Text("requirement");
                    var category = Text("category") is var c && RequirementProblem.Categories.Contains(c) ? c : NoEvidence().IsMatch(problem) ? RequirementProblem.Unverified : RequirementProblem.Defect;
                    if (category == RequirementProblem.Infrastructure) continue;
                    problems.Add(new RecoveredFinding(requirement.Length <= 20 ? requirement : "", problem, category, at, null));
                }
            return (approved.GetBoolean(), problems);
        }
        catch (JsonException) { return null; }
    }

    // The preview as the registry's entries (print: the code as it is now).
    public static void Fill(TaskBoard board, RecoveryPreview preview, string print)
    {
        var all = preview.Fixed.Concat(preview.Unconfirmed).Select(f => (Finding: f, Status: IssueStatus.FixedUnverified))
            .Concat(preview.Open.Select(f => (Finding: f, Status: IssueStatus.Open))).OrderBy(x => x.Finding.At);
        foreach (var (f, status) in all)
        {
            var problem = new RequirementProblem(f.Requirement, f.Problem) { Category = f.Category, Severity = "high", Violates = "requirement" };
            var added = IssueRegistry.Ingest(board, [problem], print, new HashSet<string>()).New;
            if (added.Count != 1 || board.Project.Issues.FirstOrDefault(i => i.Id == added[0]) is not { } issue) continue;
            (issue.Status, issue.CreatedAt) = (status, f.At);
            issue.Sightings[0].At = f.At;
            if (f.CoveredBy is not null) issue.ChangeIds.Add(f.CoveredBy);
        }
    }

    private static string Normal(string text) => Spaces().Replace(text, " ").Trim().ToLowerInvariant();
}
