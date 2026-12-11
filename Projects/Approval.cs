// Approval modes, interventions and external-action authorizations of a project (Part 2, Phase 5). The data lives in the board's ProjectInfo
// (atomic, redacted and validated on load like the rest of the board); the rules are here, in plain C#: no agent decides any of it.
//
// Modes (one per project, switchable at any time; a switch counts from the NEXT gate, because every gate reads the mode when it is reached):
//   Supervised  today's behaviour: the plan waits for the person, tasks go on after the Reviewer approves them.
//   Manual      the plan waits AND every task the Reviewer approved waits for the person's Accept (or Send back with feedback).
//   Autonomous  a validated plan is approved automatically and the project goes on after every successful review.
// No mode ever merges into the person's branch, approves an architecture change, pushes, deploys or widens a sandbox: those stay with the person.
using System.Text.RegularExpressions;

public enum ApprovalMode { Supervised, Manual, Autonomous }

public static class ApprovalGates
{
    // The plan of an architecture change the person asked for always needs the person; otherwise only Autonomous approves by itself.
    public static bool PlanNeedsPerson(ApprovalMode mode, bool architectureChange) => architectureChange || mode != ApprovalMode.Autonomous;
    public static bool TaskNeedsAcceptance(ApprovalMode mode) => mode == ApprovalMode.Manual;

    public static string Label(ApprovalMode mode) => mode switch
    {
        ApprovalMode.Manual => "Manual: you approve the plan and every task",
        ApprovalMode.Autonomous => "Autonomous: a validated plan is approved and the project goes on by itself (merges and architecture changes stay yours)",
        _ => "Supervised: you approve the plan; tasks go on after their review",
    };
}

public enum InterventionKind { Feedback, Priority, Requirement, Memory, Architecture, Bug, Change }
public enum InterventionStatus { Queued, Applied, Refused }

// A request of the person, kept in order: it is applied at the earliest safe boundary (between agent runs; at once when no agent is running) and
// stays in the list with what came of it. Nothing is ever applied twice (the status changes under the board's lock).
public sealed class Intervention
{
    public string Id { get; set; } = "";                          // I1, I2, ... (never reused)
    public InterventionKind Kind { get; set; }
    public string? Target { get; set; }                           // a task id (feedback, priority), a requirement id, a memory entry id
    public string? Op { get; set; }                               // requirement: add | modify | withdraw; memory: note | outdate; priority: High | Medium | Low
    public string Text { get; set; } = "";
    public int? BasedOnRevision { get; set; }                     // the blueprint revision the person was looking at (a requirement change on a newer one is refused)
    public string? Hints { get; set; }                            // bug / change: what the person named (requirement, component, task, file), comma separated
    public string? RequirementId { get; set; }                    // change: the requirement the person rewrites ...
    public string? RequirementText { get; set; }                  // ... and what it should say now
    public bool FinalReview { get; set; }                         // change: the person asks for the final review to be repeated
    public ChangeAnalysis? Analysis { get; set; }                 // bug / change: how the app found what it concerns (then it is previewed and confirmed first)
    public InterventionStatus Status { get; set; }
    public DateTime RequestedAt { get; set; }
    public DateTime? AppliedAt { get; set; }
    public string? Result { get; set; }                           // what was done, or why it was refused
}

public enum ExternalAction { Push, Deploy, Publish, Network, System }

// The person's explicit permission for ONE kind of external action in ONE task. It is not inherited by another task, a mode or a later run (it ends
// with the task) and it widens nothing: an agent's sandbox is still set only in its own settings.
public sealed class Authorization
{
    public string Id { get; set; } = "";                          // X1, X2, ... (never reused)
    public string TaskId { get; set; } = "";
    public ExternalAction Action { get; set; }
    public string Evidence { get; set; } = "";                    // what in the task named it
    public DateTime At { get; set; }
}

// What counts as an external action, recognised in the plan's text and in the commands an agent reported. Plain patterns: a miss is possible, a false alarm
// only asks the person once; the sandbox is the real barrier.
public static class ExternalActions
{
    private static readonly (ExternalAction Action, Regex Pattern)[] Patterns =
    [
        (ExternalAction.Push, new(@"\bgit\s+push\b|\bpush(?:es|ed|ing)?\s+(?:it\s+|them\s+|the\s+\w+\s+)?(?:to|into)\s+(?:the\s+)?(?:remote|origin|github|gitlab|upstream|main|master)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))),
        (ExternalAction.Deploy, new(@"\bdeploy(?:s|ed|ing|ment)?\b|\bkubectl\s+(?:apply|rollout|delete)\b|\bterraform\s+apply\b|\bhelm\s+(?:install|upgrade)\b|\baz\s+(?:webapp|functionapp|deployment)\b|\baws\s+(?:s3\s+(?:sync|cp)|cloudformation|ecs|lambda)\b|\bgcloud\s+(?:app|run|functions)\s+deploy\b|\bvercel\b|\bnetlify\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))),
        (ExternalAction.Publish, new(@"\b(?:npm|yarn|pnpm|dotnet\s+nuget|nuget|twine|cargo|gem)\s+(?:publish|push|upload)\b|\bdocker\s+push\b|\bpublish(?:es|ed|ing)?\s+(?:it\s+|the\s+\w+\s+)?(?:to|on)\s+(?:npm|nuget|pypi|docker|the\s+registry|a\s+registry|the\s+store)\b|\bcreate\s+a\s+release\b|\bgh\s+release\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))),
        (ExternalAction.Network, new(@"\b(?:curl|wget|Invoke-WebRequest|Invoke-RestMethod|scp|sftp|ftp|ssh)\b|\bsend(?:s|ing)?\s+(?:an?\s+)?(?:e-?mail|sms|message|notification)\b|\bpost(?:s|ing)?\s+(?:it\s+)?to\s+(?:the\s+|an?\s+)?(?:api|webhook|slack|server|endpoint)\b|\bupload(?:s|ed|ing)?\s+(?:it\s+|them\s+|the\s+\w+\s+)?to\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))),
        (ExternalAction.System, new(@"\bsudo\b|\bnpm\s+(?:install|i)\s+(?:-g|--global)\b|\bpip\s+install\s+--user\b|\breg(?:\.exe)?\s+(?:add|delete)\b|\bchoco(?:latey)?\s+install\b|\bwinget\s+install\b|\bSet-ExecutionPolicy\b|\bformat\s+[a-z]:|\brm\s+-rf\s+(?:/|~)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))),
    ];

    // The kinds of external action a text names, each with the words that matched.
    public static IReadOnlyList<(ExternalAction Action, string Evidence)> Detect(string? text)
    {
        var found = new List<(ExternalAction, string)>();
        if (string.IsNullOrWhiteSpace(text)) return found;
        var sample = text.Length > 20_000 ? text[..20_000] : text;
        foreach (var (action, pattern) in Patterns)
        {
            try { if (pattern.Match(sample) is { Success: true } m) found.Add((action, m.Value.Length > 80 ? m.Value[..80] : m.Value)); }
            catch (RegexMatchTimeoutException) { }
        }
        return found;
    }

    public static string Name(ExternalAction a) => a switch
    {
        ExternalAction.Push => "a Git push", ExternalAction.Deploy => "a deployment", ExternalAction.Publish => "publishing a package or release",
        ExternalAction.Network => "a network or messaging action", _ => "a change to the system outside the project",
    };

    // What the task itself names (title, description, criteria, deliverables): the plan asks for it.
    public static IReadOnlyList<(ExternalAction Action, string Evidence)> Planned(TaskItem t) =>
        Detect(string.Join("\n", new[] { t.Title, t.Description }.Concat(t.AcceptanceCriteria).Concat(t.Deliverables)));

    // What an agent said it ran.
    public static IReadOnlyList<(ExternalAction Action, string Evidence)> Observed(TaskItem t) =>
        Detect(string.Join("\n", (t.Report?.Commands ?? []).Select(c => c.Command).Concat(t.Evidence.Select(e => e.Command))));

    // The needs of a task the person has not authorized yet (empty = nothing to ask).
    public static IReadOnlyList<(ExternalAction Action, string Evidence)> Unauthorized(TaskItem t, IReadOnlyList<Authorization> given, bool observed) =>
        [.. (observed ? Planned(t).Concat(Observed(t)) : Planned(t)).Where(x => !given.Any(a => a.TaskId == t.Id && a.Action == x.Action)).DistinctBy(x => x.Action)];
}
