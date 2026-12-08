// The Project Chat's engine (Part 2, Phase 5). It sees the project ONLY through a ProjectSnapshot: a read-only copy of what the app stores (the board, the
// blueprint, the memory, the checkpoints and the live run), so nothing in here can change the project. Common questions are answered from that data by plain C#
// (no AI call) and the answer says where it comes from. What it cannot answer is said so, with the questions it can; the person may then press "Ask with AI",
// which sends ONE read-only run only the lines of the snapshot that concern the question (ContextFor). A sentence in the chat never triggers an action: the
// interventions are explicit forms and buttons.
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

public sealed record SnapshotTask(string Id, string Title, string State, string Priority, int Rounds, string? Note, IReadOnlyList<string> Requirements, bool AwaitingAcceptance,
                                  bool ReviewApproved, string? Agent, TaskCost? Cost, int Instructions);

public sealed record SnapshotLine(string Layer, string Id, string Status, string Text);

// A bug report or change request and what it led to (Phase 6): everything the chat says about it comes from here.
public sealed record SnapshotChange(string Id, string Kind, string Status, string Text, string? Note, IReadOnlyList<string> Direct, IReadOnlyList<string> Open, IReadOnlyList<string> AtRisk,
                                    int Entries, int Evidence, IReadOnlyList<string> Corrective, IReadOnlyList<string> Rechecks, IReadOnlyList<string> ReVerified, IReadOnlyList<string> NotReVerified,
                                    bool Significant, bool FinalReview);

public sealed class ProjectSnapshot
{
    public DateTime At { get; init; } = DateTime.Now;
    public string Status { get; init; } = "";
    public string Phase { get; init; } = "";
    public string Mode { get; init; } = "";
    public string Approval { get; init; } = "";
    public string? Message { get; init; }
    public string? PlanApprovedBy { get; init; }
    public IReadOnlyList<SnapshotTask> Tasks { get; init; } = [];
    public IReadOnlyList<SnapshotLine> Blueprint { get; init; } = [];     // requirements, constraints, decisions, components ... by ID
    public IReadOnlyList<SnapshotLine> Knowledge { get; init; } = [];     // the memory's entries (known issues, completions, notes)
    public int Revisions { get; init; }
    public IReadOnlyList<string> Checkpoints { get; init; } = [];
    public IReadOnlyList<string> Live { get; init; } = [];                // what runs now (the page gives it: agent, phase, last events)
    public IReadOnlyDictionary<string, TaskCost> PhaseCosts { get; init; } = new Dictionary<string, TaskCost>();
    public IReadOnlyList<string> Requests { get; init; } = [];            // the person's queued and recent requests
    public IReadOnlyList<string> Authorizations { get; init; } = [];
    public IReadOnlyList<SnapshotChange> Changes { get; init; } = [];
    public IReadOnlyList<TaskCost> CancelledCosts { get; init; } = [];    // what tasks of cancelled changes spent

    public static ProjectSnapshot Build(TaskBoard board, ProjectMemory? memory, IReadOnlyList<Checkpoint> checkpoints, IReadOnlyList<string>? live)
    {
        var p = board.Project;
        return new ProjectSnapshot
        {
            Status = p.Status.ToString(), Phase = p.Phase.ToString(), Mode = board.EffectiveMode.ToString(), Approval = p.Approval.ToString(), Message = p.Message, PlanApprovedBy = p.PlanApprovedBy,
            Tasks = [.. board.Tasks.Select(t => new SnapshotTask(t.Id, t.Title, TaskBoard.StateLabel(t.State), t.Priority.ToString(), t.Rounds, t.Note, [.. t.Requirements], t.AwaitingAcceptance, t.ReviewApproved,
                                                                  t.AssignedAgentId, t.Cost, t.PersonFeedback.Count))],
            Blueprint = [.. (memory?.Blueprint ?? []).Select(i => new SnapshotLine(i.Kind.ToString(), i.Id, i.Status.ToString(), i.Text))],
            Knowledge = [.. (memory?.Entries ?? []).Where(e => e.Status != MemoryStatus.Outdated || e.Layer == MemoryLayer.Knowledge).TakeLast(60).Select(e => new SnapshotLine(e.Layer.ToString(), e.Id, e.Status.ToString(), e.Text))],
            Revisions = memory?.Revisions.Count ?? 0,
            Checkpoints = [.. checkpoints.TakeLast(5).Select(c => $"{c.Id} {c.TaskId} {c.Summary} ({c.At.ToLocalTime():g})")],
            Live = [.. live ?? []],
            PhaseCosts = new Dictionary<string, TaskCost>(p.PhaseCosts),
            CancelledCosts = [.. p.CancelledTasks.Select(x => x.Task.Cost).OfType<TaskCost>()],
            Requests = [.. p.Interventions.TakeLast(10).Select(i => $"{i.Id} {i.Kind} {i.Status}: {Short(i.Text, 80)}{(i.Result is null ? "" : " → " + Short(i.Result, 120))}")],
            Authorizations = [.. p.Authorizations.Select(a => $"{a.TaskId}: {ExternalActions.Name(a.Action)}")],
            Changes = [.. p.Changes.TakeLast(20).Select(c => new SnapshotChange(c.Id, c.Kind == ChangeKind.Bug ? "Bug report" : "Change request", c.Status.ToString(), c.Text, c.Note, [.. c.Direct], [.. c.Open],
                [.. c.AtRisk.Select(r => $"{r.TaskId} ({r.State}): {r.Why}")], c.Entries.Count, c.Evidence.Count, [.. c.Corrective], [.. c.Rechecks.Select(x => x.Split('=').Last())], [.. c.ReVerified], [.. c.NotReVerified], c.Significant, c.FinalReview))],
        };
    }

    internal static string Short(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";
}

public static partial class ProjectChat
{
    public const string Help = "I answer from the stored project data, without an AI call: progress, what runs now, what is next, what is blocked or waits for you, a task (task-2), a requirement (R3), decisions, constraints, open issues, cost, checkpoints, what changed, the approval mode, your requests, and your bug reports and change requests (CH1: what it touches, what is at risk, what was re-verified). Anything else: \"Ask with AI\".";

    // null Answer = not a question this engine can answer from the data.
    public static (string? Answer, string Source) Answer(string? question, ProjectSnapshot s)
    {
        var q = Plain(question);
        var source = $"from the board and the project memory, {s.At:HH:mm:ss}";
        if (q.Length == 0) return (Help, "help");
        if (ChangeRef().Match(question ?? "") is { Success: true } cm && s.Changes.FirstOrDefault(c => c.Id.Equals("CH" + cm.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) is { } chg) return (ChangeAnswer(chg), source);
        if (TaskRef().Match(q) is { Success: true } tm && s.Tasks.FirstOrDefault(t => t.Id == "task-" + tm.Groups[1].Value) is { } task) return (TaskAnswer(task, s), source);
        if (ReqRef().Match(question ?? "") is { Success: true } rm && s.Blueprint.FirstOrDefault(i => i.Layer == "Requirement" && string.Equals(i.Id, rm.Groups[1].Value, StringComparison.OrdinalIgnoreCase)) is { } req) return (RequirementAnswer(req, s), source);
        bool Has(params string[] words) => words.Any(w => q.Contains(w, StringComparison.Ordinal));
        if (Has("help", "what can you", "voitheia", "τι μπορεις", "βοηθεια")) return (Help, "help");
        if (Has("waiting for me", "waits for me", "need from me", "wait for me", "waiting for", "needs me", "my approval", "approve", "περιμενει", "εγκριση", "χρειαζεται")) return (WaitingAnswer(s), source);
        if (Has("change request", "bug", "at risk", "at-risk", "re-verif", "reverif", "invalidat", "affected", "regression", "σφαλμα", "αιτημα", "επηρεαζ")) return (ChangesAnswer(s), source);
        if (Has("blocked", "stuck", "failed", "why did", "μπλοκαρ", "κολλησ", "απετυχ")) return (BlockedAnswer(s), source);
        if (Has("what is running", "running now", "working on", "current", "right now", "now?", "τρεχει", "τωρα", "τι κανει")) return (CurrentAnswer(s), source);
        if (Has("next", "επομεν")) return (NextAnswer(s), source);
        if (Has("cost", "token", "spent", "budget", "credits", "κοστος", "κοστη", "ποσο")) return (CostAnswer(s), source);
        if (Has("checkpoint", "restore", "σημειο επαναφορας")) return (s.Checkpoints.Count == 0 ? "There are no checkpoints yet." : "The latest checkpoints:\n" + string.Join("\n", s.Checkpoints.Select(c => "- " + c)), source);
        if (Has("decision", "αποφασ")) return (Lines(s, "Decision", "The decisions of the approved blueprint"), source);
        if (Has("constraint", "security", "περιορισμ", "ασφαλ")) return (Lines(s, "Constraint", "The constraints of the blueprint"), source);
        if (Has("component", "architecture", "αρχιτεκτον", "συστατικ")) return (Lines(s, "Component", "The components of the blueprint"), source);
        if (Has("requirement", "απαιτησ")) return (Lines(s, "Requirement", "The requirements"), source);
        if (Has("issue", "problem", "open", "known", "προβλημ", "ανοιχτ")) return (IssuesAnswer(s), source);
        if (Has("changed", "revision", "history", "αλλαγ", "ιστορικ")) return ($"The blueprint has {s.Revisions} revision(s). Your requests:\n{(s.Requests.Count == 0 ? "none yet" : string.Join("\n", s.Requests.Select(r => "- " + r)))}", source);
        if (Has("mode", "autonomous", "manual", "supervised", "λειτουργια")) return (ModeAnswer(s), source);
        if (Has("progress", "status", "how far", "done", "complete", "finished", "where are we", "πρόοδος", "προοδος", "καταστασ", "που ειμαστε", "ποσα", "τελειωσ", "ολοκληρ")) return (ProgressAnswer(s), source);
        return (null, source);
    }

    private static string ProgressAnswer(ProjectSnapshot s)
    {
        var done = s.Tasks.Count(t => t.State == "Completed");
        var sb = new StringBuilder($"Project {s.Status}, phase {s.Phase}, mode {s.Approval}. {done} of {s.Tasks.Count} task(s) are Completed");
        var counts = s.Tasks.Where(t => t.State != "Completed").GroupBy(t => t.State).Select(g => $"{g.Count()} {g.Key}");
        if (s.Tasks.Any(t => t.State != "Completed")) sb.Append(" (").Append(string.Join(", ", counts)).Append(')');
        sb.Append('.');
        if (!string.IsNullOrWhiteSpace(s.Message)) sb.Append(" ").Append(s.Message);
        if (s.Live.Count > 0) sb.Append("\nRunning now: ").Append(string.Join("; ", s.Live.Take(3)));
        return sb.ToString();
    }

    private static string CurrentAnswer(ProjectSnapshot s)
    {
        var active = s.Tasks.Where(t => t.State is "In Progress" or "In Review").ToList();
        if (s.Live.Count == 0 && active.Count == 0) return $"Nothing runs now (project {s.Status}, phase {s.Phase}).";
        return (s.Live.Count > 0 ? "Running now: " + string.Join("; ", s.Live.Take(4)) + "\n" : "") + (active.Count > 0 ? "Tasks under way: " + string.Join(", ", active.Select(t => $"{t.Id} {t.Title} ({t.State})")) : "");
    }

    private static string NextAnswer(ProjectSnapshot s)
    {
        var done = s.Tasks.Where(t => t.State == "Completed").Select(t => t.Id).ToHashSet();
        var next = s.Tasks.Where(t => t.State is "Pending" or "In Progress" or "In Review" && !t.AwaitingAcceptance).OrderBy(t => t.Id.Length).ThenBy(t => t.Id, StringComparer.Ordinal).FirstOrDefault();
        return next is null ? (s.Tasks.All(t => t.State == "Completed") && s.Tasks.Count > 0 ? "Every task is Completed." : "No task is ready to run next.") : $"Next: {next.Id} {next.Title} ({next.State}, priority {next.Priority}).";
    }

    private static string BlockedAnswer(ProjectSnapshot s)
    {
        var blocked = s.Tasks.Where(t => t.State == "Blocked").ToList();
        if (blocked.Count == 0) return s.Status is "NeedsAttention" or "Failed" ? $"No task is Blocked, but the project is {s.Status}: {s.Message}" : "No task is Blocked.";
        return string.Join("\n", blocked.Select(t => $"{t.Id} {t.Title} is Blocked: {t.Note ?? "(no note)"}"));
    }

    private static string ChangeAnswer(SnapshotChange c)
    {
        var sb = new StringBuilder($"{c.Id} ({c.Kind}, {c.Status}): {SnapshotShort(c.Text)}");
        if (c.Note is not null) sb.Append('\n').Append(c.Note);
        if (c.Direct.Count > 0) sb.Append("\nCompleted work it touches: ").Append(string.Join(", ", c.Direct)).Append($". Memory made Outdated: {c.Entries} entr{(c.Entries == 1 ? "y" : "ies")}; evidence invalidated: {c.Evidence} record(s).");
        if (c.Open.Count > 0) sb.Append("\nUnfinished tasks that got it as an instruction: ").Append(string.Join(", ", c.Open)).Append('.');
        if (c.AtRisk.Count > 0) sb.Append("\nDependents: ").Append(string.Join("; ", c.AtRisk)).Append('.');
        if (c.Corrective.Count > 0) sb.Append("\nCorrective task(s): ").Append(string.Join(", ", c.Corrective)).Append(c.Rechecks.Count > 0 ? "; re-checks: " + string.Join(", ", c.Rechecks) : "").Append('.');
        if (c.ReVerified.Count > 0) sb.Append("\nVerified again: ").Append(string.Join(", ", c.ReVerified)).Append('.');
        if (c.NotReVerified.Count > 0) sb.Append("\nNot re-verified: ").Append(string.Join(", ", c.NotReVerified)).Append('.');
        if (c.Status == "Verified" || c.Status == "Fixing") sb.Append(c.Significant || c.FinalReview ? "\nThe final review is repeated for it." : "\nThe final review is not repeated (not a significant cross-component change).");
        return sb.ToString();
    }

    private static string ChangesAnswer(ProjectSnapshot s) =>
        s.Changes.Count == 0 ? "No bug reports or change requests yet."
        : "Bug reports and change requests (ask about one, e.g. CH1, for its impact):\n" + string.Join("\n", s.Changes.Select(c => $"- {c.Id} {c.Kind}, {c.Status}: {SnapshotShort(c.Text)}" + (c.AtRisk.Count(r => r.Contains("(At risk)")) is var risk and > 0 ? $" ({risk} dependent(s) still At risk)" : "")));

    private static string WaitingAnswer(ProjectSnapshot s)
    {
        var lines = new List<string>();
        lines.AddRange(s.Changes.Where(c => c.Status == "Planned").Select(c => $"{c.Id} ({c.Kind}) waits for your approval: its corrective task and the list of what it touches are in the Changes panel."));
        lines.AddRange(s.Changes.Where(c => c.Status == "NeedsPerson" || c.Status == "Fixing" && c.AtRisk.Any(r => r.Contains("(At risk)"))).Select(c => $"{c.Id} needs your help: {SnapshotShort(c.Note ?? "its impact is not established")}"));
        if (s.Status == "AwaitingApproval" && s.Phase == "PlanApproval") lines.Add("The plan waits for your approval.");
        lines.AddRange(s.Tasks.Where(t => t.AwaitingAcceptance).Select(t => $"{t.Id} {t.Title} is approved by the Reviewer and waits for your acceptance."));
        lines.AddRange(s.Tasks.Where(t => t.Note?.StartsWith(TaskBoard.AuthorizationNote, StringComparison.Ordinal) == true).Select(t => $"{t.Id} needs your authorization: {t.Note![TaskBoard.AuthorizationNote.Length..].Trim()}"));
        if (s.Status == "Completed") lines.Add("The project is completed: the merge into your branch (Parallel) is yours to approve.");
        return lines.Count == 0 ? "Nothing waits for you right now." : string.Join("\n", lines);
    }

    private static string CostAnswer(ProjectSnapshot s)
    {
        var verified = s.Tasks.Count(t => t.ReviewApproved && t.State == "Completed");
        var all = s.Tasks.Where(t => t.Cost is not null).Select(t => t.Cost!).Concat(s.CancelledCosts).ToList();
        if (all.Count == 0) return "No cost has been recorded yet.";
        long input = all.Sum(c => c.Input), output = all.Sum(c => c.Output), estimated = all.Sum(c => c.EstimatedPrompt);
        return $"Tokens reported by Codex across the tasks: {input:N0} input, {output:N0} output (the app's estimate of the prompts it sent: {estimated:N0}). {verified} task(s) are verified by the Reviewer" +
               (verified > 0 ? $", about {(input + output) / verified:N0} reported tokens per verified task." : ".");
    }

    private static string IssuesAnswer(ProjectSnapshot s)
    {
        var issues = s.Knowledge.Where(k => k.Status != "Outdated" && (k.Text.Contains("issue", StringComparison.OrdinalIgnoreCase) || k.Text.Contains("problem", StringComparison.OrdinalIgnoreCase) || k.Layer == "Knowledge")).Take(10).ToList();
        var blocked = s.Tasks.Count(t => t.State == "Blocked");
        return (issues.Count == 0 ? "No open issues are recorded." : "Open issues recorded in the memory (status in brackets):\n" + string.Join("\n", issues.Select(i => $"- [{i.Status}] {SnapshotShort(i.Text)}"))) + (blocked > 0 ? $"\n{blocked} task(s) are Blocked." : "");
    }

    private static string ModeAnswer(ProjectSnapshot s) => $"{ApprovalGatesText(s.Approval)} {(s.PlanApprovedBy is null ? "" : "The plan was approved " + s.PlanApprovedBy + ".")}".Trim();

    private static string ApprovalGatesText(string name) => Enum.TryParse<ApprovalMode>(name, out var m) ? ApprovalGates.Label(m) + "." : name;

    private static string TaskAnswer(SnapshotTask t, ProjectSnapshot s) =>
        $"{t.Id} {t.Title}: {t.State}{(t.AwaitingAcceptance ? " (approved by the Reviewer, waits for your acceptance)" : "")}, priority {t.Priority}, {t.Rounds} correction round(s)" +
        (t.Requirements.Count > 0 ? $", builds {string.Join(", ", t.Requirements)}" : "") + (t.Note is null ? "." : $". Note: {t.Note}") + (t.Instructions > 0 ? $" It has {t.Instructions} instruction(s) from you." : "");

    private static string RequirementAnswer(SnapshotLine r, ProjectSnapshot s)
    {
        var tasks = s.Tasks.Where(t => t.Requirements.Contains(r.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        return $"{r.Id} ({r.Status}): {r.Text}\n" + (tasks.Count == 0 ? "No task builds it yet." : "Built by: " + string.Join(", ", tasks.Select(t => $"{t.Id} ({t.State})")) + ".");
    }

    private static string Lines(ProjectSnapshot s, string layer, string title)
    {
        var items = s.Blueprint.Where(i => i.Layer == layer).Take(25).ToList();
        return items.Count == 0 ? $"{title}: none recorded." : title + ":\n" + string.Join("\n", items.Select(i => $"- {i.Id} ({i.Status}): {SnapshotShort(i.Text)}"));
    }

    private static string SnapshotShort(string text) => ProjectSnapshot.Short(text.Replace('\n', ' '), 240);

    // ---- "Ask with AI": only the lines of the snapshot that concern the question, within a small budget ----

    public const int ContextChars = 3500;

    public static string ContextFor(string question, ProjectSnapshot s)
    {
        var words = Words(question);
        var sb = new StringBuilder($"Project {s.Status}, phase {s.Phase}, approval mode {s.Approval}. {s.Tasks.Count(t => t.State == "Completed")} of {s.Tasks.Count} tasks Completed.{(string.IsNullOrWhiteSpace(s.Message) ? "" : " " + s.Message)}\n");
        var ids = Regex.Matches(question ?? "", @"\b(?:task-\d{1,6}|CH\d{1,6}|[ORKDCIM]\d{1,6})\b", RegexOptions.IgnoreCase).Select(m => m.Value.ToLowerInvariant()).ToHashSet();
        var lines = new List<(int Score, string Text)>();
        foreach (var t in s.Tasks) lines.Add((Score($"{t.Id} {t.Title} {string.Join(" ", t.Requirements)}", words, ids, t.Id), $"Task {t.Id} {t.Title}: {t.State}, {t.Rounds} round(s){(t.Note is null ? "" : ", " + SnapshotShort(t.Note))}; builds {string.Join(",", t.Requirements)}"));
        foreach (var b in s.Blueprint) lines.Add((Score(b.Text + " " + b.Id, words, ids, b.Id), $"{b.Layer} {b.Id} ({b.Status}): {SnapshotShort(b.Text)}"));
        foreach (var c in s.Changes) lines.Add((Score($"{c.Id} {c.Text} {string.Join(" ", c.Direct)} {string.Join(" ", c.Corrective)}", words, ids, c.Id) + (c.Status is "Fixing" or "Planned" or "NeedsPerson" ? 1 : 0), $"Change {c.Id} ({c.Kind}, {c.Status}): {SnapshotShort(c.Text)}; touches {string.Join(",", c.Direct)}; at risk {c.AtRisk.Count}; corrective {string.Join(",", c.Corrective)}"));
        foreach (var k in s.Knowledge) lines.Add((Score(k.Text, words, ids, k.Id), $"Memory {k.Id} ({k.Status}): {SnapshotShort(k.Text)}"));
        foreach (var line in lines.Where(l => l.Score > 0).OrderByDescending(l => l.Score))
        {
            if (sb.Length + line.Text.Length + 1 > ContextChars) break;
            sb.Append(line.Text).Append('\n');
        }
        if (s.Live.Count > 0 && sb.Length < ContextChars - 300) sb.Append("Running now: ").Append(string.Join("; ", s.Live.Take(3))).Append('\n');
        return sb.ToString();
    }

    private static int Score(string text, HashSet<string> words, HashSet<string> ids, string id)
    {
        var score = ids.Contains(id.ToLowerInvariant()) ? 10 : 0;
        var mine = Words(text);
        return score + words.Count(w => mine.Contains(w));
    }

    private static readonly HashSet<string> Stop = ["the", "a", "an", "is", "are", "was", "of", "to", "in", "and", "or", "what", "why", "how", "does", "do", "it", "this", "that", "for", "with", "on", "me", "my", "about", "which", "who", "when", "should", "can", "i"];
    private static HashSet<string> Words(string? text) => [.. Regex.Matches(Plain(text), @"[\p{L}\p{N}]{3,}").Select(m => m.Value).Where(w => !Stop.Contains(w))];

    // lower case without accents (Greek questions with or without tonos match the same words)
    private static string Plain(string? text)
    {
        var d = (text ?? "").Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        return new string([.. d.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)]);
    }

    [GeneratedRegex(@"\btask[\s-]*(\d{1,6})\b")] private static partial Regex TaskRef();
    [GeneratedRegex(@"\b(R\d{1,6})\b", RegexOptions.IgnoreCase)] private static partial Regex ReqRef();
    [GeneratedRegex(@"\bCH(\d{1,6})\b", RegexOptions.IgnoreCase)] private static partial Regex ChangeRef();
}
