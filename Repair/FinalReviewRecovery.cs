// Recovery of a final review whose answer was refused because of the LENGTH of its fields (FieldRecovery.cs): the stored answer is used instead of a
// new review. Never automatic: the person looks at the preview and confirms. It holds only while everything the review judged is still there - the code
// (the fingerprint written in its prompt), the requirements, and a passing result of every authorized command and browser check on that code. Nothing is
// built, tested or opened in a browser again, no task is touched, and no finding is dropped: what an earlier attempt of the same review reported and
// the last one left out is kept too.
using System.Text.Json;
using System.Text.Json.Nodes;

public sealed record FinalRecoveryPreview(IReadOnlyList<FieldOverflow> Fields, IReadOnlyList<(string Requirement, string Title, string Severity)> Findings, int Carried, bool Approved,
                                          int Commands, int BrowserChecks, bool NeedsAgent, string? Blocker);

public sealed partial class ProjectDirector
{
    public const string FinalReviewRefused = "The final review's answer did not match its contract";   // how such a stop starts (the page offers the recovery then)

    // A project that stopped there and has what the recovery stands on: the page offers it instead of Continue (which pays for a whole new review).
    public static bool StoppedAtRefusedReview(TaskBoard board) => board.EffectiveMode == ProjectMode.Waterfall
        && board.Project is { Status: not (ProjectStatus.Idle or ProjectStatus.Running or ProjectStatus.Completed), Phase: ProjectPhase.FinalReview, VerifyCommands.Count: > 0, Message: { } why }
        && why.StartsWith(FinalReviewRefused, StringComparison.Ordinal);

    private sealed record Recoverable(FinalRecoveryPreview Preview, string Answer, VerifiedState Verified, string Key, DateTime ReviewedAt, ProjectMemory? Memory);

    private static Recoverable No(string why) => new(new([], [], 0, false, 0, 0, false, why), "", null!, "", default, null);

    private static JsonObject? AnswerOf(StepRecord step)
    {
        var output = step.Output;
        if (output is null) return null;
        var (start, end) = (output.IndexOf('{'), output.LastIndexOf('}'));
        if (start < 0 || end <= start) return null;
        try { return JsonNode.Parse(output[start..(end + 1)]) is JsonObject o && o["approved"] is not null && o["problems"] is JsonArray ? o : null; }
        catch (JsonException) { return null; }
    }

    private static string Of(JsonNode? finding, string name) => finding?[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";

    // The same finding written twice: the same issue, the same words, the same requirement with a file in common, or both only "the evidence is missing".
    private static bool Same(JsonNode a, JsonNode b)
    {
        static HashSet<string> Files(JsonNode n) => n["files"] is JsonArray f ? [.. f.Select(x => x?.ToString() ?? "")] : [];
        return Of(a, "issue").Length > 0 && Of(a, "issue") == Of(b, "issue")
            || RequirementText.Normalize(Of(a, "problem")) == RequirementText.Normalize(Of(b, "problem"))
            || Of(a, "title").Length > 0 && Of(a, "title") == Of(b, "title")
            || Of(a, "category") == RequirementProblem.Unverified && Of(b, "category") == RequirementProblem.Unverified
            || Of(a, "requirement").Length > 0 && Of(a, "requirement") == Of(b, "requirement") && (Files(a).Count == 0 || Files(b).Count == 0 || Files(a).Overlaps(Files(b)));
    }

    // Reads only.
    private Recoverable Look(ExecutionRecord record)
    {
        var p = board.Project;
        if (p.Status == ProjectStatus.Running) return No("The project is running: stop it first.");
        if (p.Phase != ProjectPhase.FinalReview || p.Message?.StartsWith(FinalReviewRefused, StringComparison.Ordinal) != true) return No("The project did not stop because of a refused final review.");
        if (checkpointStore is null || board.EffectiveMode != ProjectMode.Waterfall || p.VerifyCommands.Count == 0)
            return No("The recovery needs verification commands: without them nothing shows that the code is still what the review judged. Continue the project to review it again.");

        // the attempts of the review that failed: the answers after the last one that was accepted
        var answers = record.Steps.Where(s => s.TaskPhase == "final-review").OrderBy(s => s.StartedAt).Select(s => (Step: s, Answer: AnswerOf(s))).Where(x => x.Answer is not null).ToList();
        var attempts = answers.Skip(answers.FindLastIndex(x => x.Step.Status == "Completed") + 1).ToList();
        if (attempts.Count == 0) return No("The refused answer is not in the project's history.");
        var last = attempts[^1];
        if (Contracts.Overflows(ContractKind.FinalReview, last.Step.Output!) is null) return No("The answer was not refused only for the length of its fields. Continue the project to review it again.");

        ProjectMemory? memory = null;
        if (memoryStore is not null)
            try { memory = memoryStore.Load(workflow, board.Workspace); }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException) { return No("The project memory could not be read: " + ex.Message); }
        var known = memory;
        if (known is null) { known = new ProjectMemory(workflow, board.Workspace); known.SyncRequirements(requirements, "user"); }
        var listed = ListedWith(known.Blueprint);

        // is it still the same code, under the same requirements, with its evidence?
        var (print, why) = WorkspacePrint.Of(workspace, p.CheckpointExcludes);
        if (print is null) return No("The project's files cannot be read: " + why);
        var seen = $"(fingerprint {print.Strict[..12]})";
        if (last.Step.Input?.Contains(seen, StringComparison.Ordinal) != true) return No("The code changed since that review: its answer is not about the code that is there now. Continue the project to review it again.");
        var head = "Requirements:\n" + ExecutionStore.Clean(listed)!.Trim() + "\n\n";
        if (!last.Step.Input.ReplaceLineEndings("\n").Contains(head.ReplaceLineEndings("\n"), StringComparison.Ordinal)) return No("The requirements changed since that review. Continue the project to review it again.");
        var store = new VerificationStore(checkpointStore.VerificationPath(workflow, board.Workspace));
        var records = new List<VerificationRecord>();
        foreach (var command in p.VerifyCommands)
        {
            if (store.Passed(command.Command, print.Strict) is not { } passed) return No($"There is no passing result of \"{command.Command}\" for this code any more. Continue the project: it verifies and reviews again.");
            records.Add(passed);
        }
        BrowserSweep? sweep = null;
        if (p.Browser is { Enabled: true } settings)
        {
            var gate = new BrowserGate(settings, workspace, new BrowserEvidence(checkpointStore.BrowserPath(workflow, board.Workspace), checkpointStore.BrowserFolder(workflow, board.Workspace), workspace, p.CheckpointExcludes), BrowserDriver ?? new PlaywrightDriver());
            if ((sweep = gate.Kept(board.Tasks.ToList(), print.Strict)) is null) return No("A browser check has no passing result for this code any more. Continue the project: it verifies and reviews again.");
        }

        // every finding of every attempt
        var merged = (JsonObject)last.Answer!.DeepClone();
        var problems = (JsonArray)merged["problems"]!;
        var carried = 0;
        foreach (var finding in attempts.Take(attempts.Count - 1).Where(a => a.Step.Input?.Contains(seen, StringComparison.Ordinal) == true).SelectMany(a => (JsonArray)a.Answer!["problems"]!))
        {
            if (finding is not JsonObject || Of(finding, "problem").Length == 0 || problems.Any(x => x is not null && Same(x, finding))) continue;
            problems.Add(finding.DeepClone());
            carried++;
        }
        if (carried > 0) merged["approved"] = false;
        var answer = FieldRecovery.Split(ContractKind.FinalReview, merged.ToJsonString());
        var over = Contracts.Overflows(ContractKind.FinalReview, answer);
        var fields = Contracts.Overflows(ContractKind.FinalReview, last.Step.Output!)!;
        if (over is null)
        {
            var (report, error) = ReadFinal(answer, known);
            if (report is null) return No("The stored answer cannot be used: " + error + " Continue the project to review it again.");
        }

        var verified = new VerifiedState(new VerificationReport(print, records, null), sweep, null);
        var findings = problems.Select(x => (Of(x, "requirement"), Of(x, "title") is { Length: > 0 } title ? title : Cut(Of(x, "problem"), 160), Of(x, "severity"))).ToList();
        var preview = new FinalRecoveryPreview(fields, findings, carried, merged["approved"]?.ToString() == "true", records.Count, sweep?.Records.Count ?? 0, over is not null, null);
        return new(preview, answer, verified, verified.Key(listed), last.Step.StartedAt, memory);
    }

    private (FinalReport? Report, string? Error) ReadFinal(string answer, ProjectMemory known) => Contracts.ParseFinal(answer,
        known.Blueprint.Where(i => i.Kind == BlueprintKind.Requirement).Select(i => i.Id).ToHashSet(),
        board.Project.Issues is { Count: > 0 } registry ? registry.Select(i => i.Id).ToHashSet() : null);

    public FinalRecoveryPreview PreviewFinalReview(ExecutionRecord record) => Look(record).Preview;

    public async Task<(string? Error, string? Summary)> RecoverFinalReviewAsync(ExecutionRecord record, CancellationToken ct)
    {
        var found = Look(record);
        if (found.Preview.Blocker is { } blocked) return (blocked, null);
        if (LiveOperations.TryBegin(workspace, OperationKind.Recovery, "Final review recovery", ("checkpoint", "Creating checkpoint"), ("review", "Recovering the review's answer"), ("findings", "Recording the findings")) is not { } live)
            return ("A recovery or a verification of this project folder is already running: its progress is shown. Nothing was started.", null);
        try
        {
            var (error, summary) = await RecoverFinalStagesAsync(live, found, ct);
            live.Finish(error is null ? OperationOutcome.Done : ct.IsCancellationRequested ? OperationOutcome.Stopped : OperationOutcome.Failed, error ?? summary);
            return (error, summary);
        }
        catch (Exception ex) { live.Finish(OperationOutcome.Failed, "The recovery failed: " + ex.Message); throw; }
    }

    private async Task<(string? Error, string? Summary)> RecoverFinalStagesAsync(LiveOperation live, Recoverable found, CancellationToken ct)
    {
        var p = board.Project;
        var preview = found.Preview;
        var memory = found.Memory;
        live.Stage("checkpoint", StepStatus.Running);
        if (await new CheckpointService(checkpointStore!, board, workspace, CurrentMemoryJson).TakeNowAsync("Before the final review recovery", ct) is { } notTaken)
        {
            live.Stage("checkpoint", StepStatus.Failed, notTaken);
            return ("Nothing was changed: " + notTaken, null);
        }
        live.Stage("checkpoint", StepStatus.Passed, "the project as it was before the recovery");

        live.Stage("review", StepStatus.Running, preview.NeedsAgent ? "the Reviewer rewrites only the fields that are too long" : "no agent is needed");
        var answer = found.Answer;
        if (Contracts.Overflows(ContractKind.FinalReview, answer) is { } over)
        {
            if (board.ReviewerAgentId is not { } reviewerId || !agents.TryGetValue(reviewerId, out var reviewer)) return ("Choose the Reviewer first: it rewrites the long fields.", null);
            var path = (Schemas ?? SchemaFiles.PathOf)(ContractKind.Fields);
            var steps = new AgentStepRunner(new StepCallbacks(), step => board.AddStepUsage(step, anyStatus: true), null, null);   // its cost is the project's
            var (output, failed, cancelled) = await steps.RunAsync("final-review-fields", reviewer.AsReadOnly().WithOutputSchema(path),
                FieldRecovery.Prompt(over) + "\n\n" + Contracts.Instructions(ContractKind.Fields, enforced: path is not null), new StepInfo(null, "final-review"), workspace, null, ct);
            if (cancelled || output is null) return (cancelled ? "Stopped. Nothing was changed." : "Nothing was changed: the fields could not be rewritten: " + failed, null);
            var (applied, refused) = FieldRecovery.Apply(answer, over, output);
            if (applied is null) return ("Nothing was changed: " + refused, null);
            answer = applied;
        }
        var (report, error) = ReadFinal(answer, memory ?? Transient());
        if (report is null) return ("Nothing was changed: " + error, null);
        live.Stage("review", StepStatus.Passed, $"{report.Problems.Count} finding(s), {report.Resolved.Count} assessment(s)");

        live.Stage("findings", StepStatus.Running);
        IssueRegistry.Observe(board, found.Verified);
        ChangeFlow.Settle(board, memory, found.Verified.Commands);
        Remember(report);
        var accepted = ApplyVerdict(report, found.Verified, found.Key);
        p.FinalAt = found.ReviewedAt;
        var summary = accepted ? "The final review was recovered: it approved the application. Continue completes the project; nothing is verified or reviewed again."
            : $"The final review was recovered: {report.Problems.Count} finding(s). {WhyRejected(report)}";
        (p.Status, p.Message) = (accepted ? ProjectStatus.Stopped : ProjectStatus.NeedsAttention, ExecutionStore.Clean(Cut(summary, 900)));
        save(board);
        if (memory is not null)
            try { memory.Observe(board); memoryStore!.Save(memory); }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException) { MemoryProblem = "The project memory could not be saved: " + ex.Message; }
        live.Stage("findings", StepStatus.Passed, MemoryProblem ?? "the project is saved");
        return (null, p.Message);
    }

    private ProjectMemory Transient()
    {
        var memory = new ProjectMemory(workflow, board.Workspace);
        memory.SyncRequirements(requirements, "user");
        return memory;
    }
}
