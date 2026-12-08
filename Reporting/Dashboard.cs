// Live Dashboard (Part 2, Phase 7): ONE immutable snapshot of what the app already stores - the board, the project memory (the Blueprint, its revisions and the entries), the test evidence,
// the checkpoints and what the agents report they are doing - for the dashboard to draw. Plain C#: no I/O, no agent call, nothing is stored and nothing is calculated that another part of
// the app already knows (the Phase 6 change flow, the costs the runs recorded). A number that is not known is null / counted as unpriced, never shown as a zero that looks real.
using System.Text.RegularExpressions;

public enum Stage { Requirements, Architecture, Plan, Execute, Verify, Change }
// Open = the stage has an open cycle in it but is not the one being worked on right now (a change cycle: the Change stage while the fix runs in Execute / Verify)
public enum StageState { Idle, Waiting, Done, Current, NeedsYou, Open }
// What a task IS, in one word (the colour and the icon of the dashboard): Completed = the work is done but not verified; Verified = the Reviewer approved it AND its memory entry is Verified;
// Accepted = the person accepted a change that could not re-verify it; Outdated = its memory entry is Outdated; AtRisk = a change may have broken it and the impact is not settled.
public enum Standing { Pending, Active, InReview, Blocked, Completed, Verified, Accepted, Outdated, AtRisk }

public sealed record RingSegment(Stage Stage, string Label, StageState State, string Detail, IReadOnlyList<string> Facts, IReadOnlyList<string> Tasks);
public sealed record IterationRow(int Number, string Label, string Status);
public sealed record AgentLive(string Id, string Name, bool Running, string? Activity, DateTime? Since);
public sealed record AgentRow(string Id, string Name, bool Running, string? TaskId, string? Activity, DateTime? Since);
public sealed record TestRow(string Id, string Text, string Result);
public sealed record TaskNode(string Id, string Title, int Layer, TaskState State, Standing Standing, string Why, IReadOnlyList<string> Dependencies, IReadOnlyList<string> Dependents,
    string? AgentId, IReadOnlyList<string> Criteria, IReadOnlyList<TestRow> Tests, IReadOnlyList<string> Files, IReadOnlyList<string> Requirements, string? Summary, string? Note, int Rounds, bool Corrective);
public sealed record RequirementRow(string Id, string Kind, string Text, bool Essential, MemoryStatus Status, IReadOnlyList<string> Refs);
public sealed record RevisionRow(int Number, DateTime At, string Author, string Reason, IReadOnlyList<string> Changes);
public sealed record MemoryRow(string Id, string Layer, MemoryStatus Status, string Text, int TextLength, string? TaskId, string Source, string? Why, DateTime UpdatedAt);
public sealed record EvidenceRow(string Id, string TaskId, string TestId, string Test, string Command, bool Valid, string? Why, DateTime At);
public sealed record AtRiskRow(string TaskId, string State, string Why);
public sealed record ChangeRow(string Id, ChangeKind Kind, ChangeStatus Status, string Text, string? Note, IReadOnlyList<string> Direct, IReadOnlyList<AtRiskRow> AtRisk, IReadOnlyList<string> Corrective,
    IReadOnlyList<string> ReVerified, IReadOnlyList<string> NotReVerified, string? ApprovedBy, DateTime ReportedAt);
public sealed record BrowserViewportRow(int Width, bool Passed, int StepsDone, int StepsTotal, IReadOnlyList<string> Findings);
public sealed record BrowserShotRow(int Width, string Name, string File);
public sealed record BrowserRow(string Id, string TaskId, string Spec, string Outcome, string? Infra, string? Detail, IReadOnlyList<string> Covers, bool Holds, string? Why, DateTime At,
    IReadOnlyList<BrowserViewportRow> Viewports, IReadOnlyList<BrowserShotRow> Shots);
public sealed record BrowserLiveRow(string TaskId, string Spec, int Width, string Step, DateTime Since);
public sealed record BrowserWaitRow(string TaskId, string Reason);
public sealed record CheckpointRow(string Id, string TaskId, string Kind, DateTime At, int Files, string Summary);
public sealed record CostRow(string TaskId, string Title, bool Verified, double Credits, long Input, long Cached, long Output, int Runs, int Unpriced, IReadOnlyList<string> Includes);
public sealed record CostSummary(IReadOnlyList<CostRow> Rows, double OverheadCredits, long OverheadTokens, double TaskCredits, double TotalCredits, int Unpriced, int Verified, double? PerVerified,
    double? PerVerifiedWithOverhead, double UnverifiedCredits);

public sealed class DashboardModel
{
    public ProjectReport? Report { get; init; }             // what a person reads first (ProjectReport.cs); null: the project has not started
    public string Now { get; init; } = "";
    public ProjectStatus Status { get; init; }
    public ProjectPhase Phase { get; init; }
    public string StatusText { get; init; } = "";
    public string? Message { get; init; }
    public Stage? Active { get; init; }
    public IReadOnlyList<RingSegment> Ring { get; init; } = [];
    public int Iteration { get; init; } = 1;
    public IReadOnlyList<IterationRow> Iterations { get; init; } = [];
    public int Total { get; init; }
    public int CompletedCount { get; init; }
    public int VerifiedCount { get; init; }
    public int Percent { get; init; }                       // verified tasks of all tasks, 0 to 100
    public int BlueprintRevision { get; init; }
    public IReadOnlyList<AgentRow> Agents { get; init; } = [];
    public IReadOnlyList<TaskNode> Tasks { get; init; } = [];
    public IReadOnlyList<RequirementRow> Blueprint { get; init; } = [];
    public IReadOnlyList<RevisionRow> Revisions { get; init; } = [];
    public IReadOnlyList<MemoryRow> Memory { get; init; } = [];
    public IReadOnlyList<EvidenceRow> Evidence { get; init; } = [];
    public IReadOnlyList<ChangeRow> Changes { get; init; } = [];
    public IReadOnlyList<CheckpointRow> Checkpoints { get; init; } = [];
    public bool BrowserEnabled { get; init; }
    public IReadOnlyList<BrowserRow> Browser { get; init; } = [];                  // the browser runs, newest first
    public BrowserLiveRow? BrowserLive { get; init; }                              // the run that is going on now
    public IReadOnlyList<BrowserWaitRow> BrowserWaits { get; init; } = [];         // tasks whose browser check waits for the person (environment failed, or an undeclared error status)
    public CostSummary Cost { get; init; } = new([], 0, 0, 0, 0, 0, 0, null, null, 0);

    public TaskNode? Task(string id) => Tasks.FirstOrDefault(t => t.Id == id);

    // What the app itself is doing right now, in words.
    private static string NowText(TaskBoard board, IReadOnlyList<TaskNode> nodes, IReadOnlyList<AgentRow> agents, string? verifying, BrowserLive? browserLive)
    {
        var running = board.Project.Status == ProjectStatus.Running;
        var working = agents.FirstOrDefault(a => a.Running);
        return verifying is not null ? "Verifying: running " + Cut(verifying, 160)
            : browserLive is not null ? $"Verifying in the browser at {browserLive.Width} px"
            : running && working is not null ? $"{working.Name}: {(working.TaskId is { } id && nodes.FirstOrDefault(n => n.Id == id) is { } t ? t.Title : working.Activity ?? "working")}"
            : running ? "Working" : board.Project.Status == ProjectStatus.Completed ? "Finished" : "Nothing is running";
    }
    public int Count(Standing s) => Tasks.Count(t => t.Standing == s);

    public const int MaxMemory = 300, MaxRevisions = 50, MaxText = 600;
    private static readonly string[] OverheadExcluded = ["implement", "review"];   // (the task costs: counted per task, not twice)

    private static string Cut(string? s, int max = MaxText) => string.IsNullOrEmpty(s) ? "" : s.Length <= max ? s : s[..(max - 1)] + "…";

    public static string StatusLabel(ProjectStatus s) => s switch
    {
        ProjectStatus.Idle => "Not started", ProjectStatus.Running => "Running", ProjectStatus.Stopped => "Stopped", ProjectStatus.Failed => "Failed",
        ProjectStatus.NeedsAttention => "Needs attention", ProjectStatus.Completed => "Completed", ProjectStatus.AwaitingApproval => "Waiting for you", _ => s.ToString(),
    };

    public static DashboardModel Build(TaskBoard board, ProjectMemory? memory, IReadOnlyList<(EvidenceRecord Record, bool Valid, string? Why)>? evidence, IReadOnlyList<Checkpoint>? checkpoints, IReadOnlyList<AgentLive>? agents,
        IReadOnlyList<(BrowserRecord Record, bool Holds, string? Why)>? browser = null, BrowserLive? browserLive = null, CodeState? code = null, string? verifying = null, string? projectBudget = null)
    {
        var pj = board.Project;
        var tasks = board.Tasks;
        var changes = pj.Changes;
        evidence ??= []; checkpoints ??= []; agents ??= []; browser ??= [];
        var byId = tasks.ToDictionary(t => t.Id);

        // corrective and re-check tasks, and the tasks each re-opens or re-checks
        var corrective = new HashSet<string>(changes.SelectMany(c => c.Corrective.Concat(c.Rechecks.Select(x => x.Split('=').Last()))));
        var standing = new Dictionary<string, (Standing S, string Why)>();
        foreach (var t in tasks) standing[t.Id] = StandingOf(t, memory, changes);

        // layers: the longest dependency path to the task (a cycle cannot be stored, but a damaged file must not hang the page)
        var layers = new Dictionary<string, int>();
        int Layer(string id, int depth)
        {
            if (layers.TryGetValue(id, out var l)) return l;
            if (depth > tasks.Count || !byId.TryGetValue(id, out var t)) return 0;
            layers[id] = 0;   // (guards a cycle)
            var v = t.Dependencies.Where(byId.ContainsKey).Select(d => Layer(d, depth + 1) + 1).DefaultIfEmpty(0).Max();
            return layers[id] = v;
        }
        foreach (var t in tasks) Layer(t.Id, 0);
        var dependents = tasks.ToDictionary(t => t.Id, t => (IReadOnlyList<string>)[.. tasks.Where(o => o.Dependencies.Contains(t.Id)).Select(o => o.Id)]);

        var nodes = tasks.Select(t => new TaskNode(t.Id, Cut(t.Title, 200), layers.GetValueOrDefault(t.Id), t.State, standing[t.Id].S, standing[t.Id].Why,
            [.. t.Dependencies.Where(byId.ContainsKey)], dependents[t.Id], t.AssignedAgentId,
            [.. t.AcceptanceCriteria.Select((a, i) => (i < t.CriteriaIds.Count ? t.CriteriaIds[i] + " " : "") + Cut(a, 300))],
            [.. t.Tests.Select(x => new TestRow(x.Id, Cut(x.Text, 300), t.TestResults.FirstOrDefault(r => r.Id == x.Id) is { } r ? (r.Reported + (r.ObservedExit is { } e ? $" (exit {e})" : "")) : "not run"))],
            [.. t.Files.Take(20)], [.. t.Requirements], Cut(t.Report?.Summary, 400), Cut(t.Note, 300) is { Length: > 0 } n ? n : null, t.Rounds, corrective.Contains(t.Id))).ToList();

        var completed = tasks.Count(t => t.State == TaskState.Completed);
        var verified = nodes.Count(n => n.Standing == Standing.Verified);
        var iterations = IterationRows(pj, changes);
        var (ring, active) = RingOf(board, memory, evidence, changes, nodes, iterations.Count);
        var agentRows = agents.Select(a => new AgentRow(a.Id, a.Name, a.Running, a.Running ? tasks.FirstOrDefault(t => t.AssignedAgentId == a.Id && t.State is TaskState.InProgress or TaskState.InReview)?.Id : null,
            Cut(a.Activity, 200) is { Length: > 0 } act ? act : null, a.Since)).ToList();

        return new DashboardModel
        {
            Report = tasks.Count == 0 && pj.Status == ProjectStatus.Idle && pj.Issues.Count == 0 ? null : ProjectReport.Build(new ReportInput(board, memory, code, browser, projectBudget)),
            Now = NowText(board, nodes, agentRows, verifying, browserLive),
            Status = pj.Status, Phase = pj.Phase, StatusText = StatusLabel(pj.Status), Message = Cut(pj.Message, 400) is { Length: > 0 } m ? m : null, Active = active, Ring = ring,
            Iteration = iterations.Count, Iterations = iterations, Total = tasks.Count, CompletedCount = completed, VerifiedCount = verified, Percent = tasks.Count == 0 ? 0 : verified * 100 / tasks.Count,
            BlueprintRevision = memory?.Revisions.Count ?? 0, Agents = agentRows, Tasks = nodes,
            Blueprint = memory is null ? [] : [.. memory.Blueprint.Select(i => new RequirementRow(i.Id, i.Kind.ToString(), Cut(i.Text), i.Essential, i.Status, [.. i.Refs]))],
            Revisions = memory is null ? [] : [.. memory.Revisions.TakeLast(MaxRevisions).Reverse().Select(r => new RevisionRow(r.Number, r.At, r.Author, Cut(r.Reason, 300),
                [.. r.Changes.Take(30).Select(c => $"{c.Op} {c.Id}" + (c.Text is { Length: > 0 } ? ": " + Cut(c.Text, 160) : ""))]))],
            Memory = memory is null ? [] : [.. memory.Entries.TakeLast(MaxMemory).Reverse().Select(e => new MemoryRow(e.Id, e.Layer.ToString(), e.Status, Cut(e.Text), e.Text.Length, e.TaskId, Cut(e.Source, 80), e.OutdatedBecause, e.UpdatedAt))],
            Evidence = [.. evidence.TakeLast(TestEvidence.MaxRecords).Reverse().Select(x => new EvidenceRow(x.Record.Id, x.Record.TaskId, x.Record.TestId, Cut(x.Record.Test, 200), Cut(x.Record.Command, 200), x.Valid, x.Why, x.Record.At))],
            Changes = [.. changes.Reverse<Change>().Select(c => new ChangeRow(c.Id, c.Kind, c.Status, Cut(c.Text, 300), Cut(c.Note, 500) is { Length: > 0 } cn ? cn : null, [.. c.Direct],
                [.. c.AtRisk.Select(r => new AtRiskRow(r.TaskId, r.State, Cut(r.Why, 200)))], [.. c.Corrective], [.. c.ReVerified], [.. c.NotReVerified], c.ApprovedBy, c.ReportedAt))],
            Checkpoints = [.. checkpoints.Reverse().Select(c => new CheckpointRow(c.Id, c.TaskId, c.Kind.ToString(), c.At, c.Files, Cut(c.Summary, 200)))],
            BrowserEnabled = pj.Browser is { Enabled: true },
            Browser = [.. browser.OrderByDescending(x => x.Record.At).Take(60).Select(x => new BrowserRow(x.Record.Id, x.Record.TaskId, Cut(x.Record.Spec, 80), x.Record.Outcome, x.Record.Infra, Cut(x.Record.InfraDetail, 300) is { Length: > 0 } d ? d : null, [.. x.Record.Covers], x.Holds, x.Why, x.Record.At,
                [.. x.Record.Viewports.Select(v => new BrowserViewportRow(v.Width, v.Passed, v.StepsDone, v.StepsTotal, [.. v.Findings.Take(10).Select(f => f.Kind + ": " + Cut(f.Text, 240))]))],
                [.. x.Record.Shots.Select(s => new BrowserShotRow(s.Width, s.Name, s.File))]))],
            BrowserLive = browserLive is null ? null : new BrowserLiveRow(browserLive.TaskId, Cut(browserLive.Spec, 80), browserLive.Width, Cut(browserLive.Step, 160), browserLive.Since),
            BrowserWaits = [.. board.BrowserHeld.Select(t => new BrowserWaitRow(t.Id, Cut(t.BrowserHold, 500)))],
            Cost = Costs(board, nodes),
        };
    }

    // ---- what a task is -------------------------------------------------------------------------------------------------------------------------------------------------------------

    private static (Standing, string) StandingOf(TaskItem t, ProjectMemory? memory, IReadOnlyList<Change> changes)
    {
        switch (t.State)
        {
            case TaskState.Pending or TaskState.Proposed: return (Standing.Pending, t.State == TaskState.Proposed ? "Proposed: waits for approval." : "Waiting to run.");
            case TaskState.InProgress: return (Standing.Active, "A Developer is working on it.");
            case TaskState.InReview: return (Standing.InReview, t.BrowserStatuses.Count > 0 ? "Waiting for you: pages of the browser check answered with an error status it did not declare - say whether that is intended." : t.BrowserHold is not null ? "Waiting for you: the browser check could not run (the test environment failed, not the application)." : "The Reviewer is checking it.");
            case TaskState.Blocked: return (Standing.Blocked, Cut(t.Note, 200) is { Length: > 0 } b ? b : "Blocked.");
        }
        foreach (var c in changes.Where(c => c.Status is ChangeStatus.Planned or ChangeStatus.Fixing or ChangeStatus.Accepted))
            if (c.AtRisk.FirstOrDefault(r => r.TaskId == t.Id && r.State != AtRiskTask.Cleared) is { } risk)
                return (Standing.AtRisk, $"At risk after {c.Id}: {Cut(risk.Why, 200)} ({risk.State})");
        foreach (var c in changes.Where(c => c.Status == ChangeStatus.Accepted))
            if (c.NotReVerified.Contains(t.Id)) return (Standing.Accepted, $"Accepted by you without full re-verification ({c.Id}); it was not verified again.");
        var entry = memory?.CompletionOf(t);
        if (entry is { Status: MemoryStatus.Outdated }) return (Standing.Outdated, Cut(entry.OutdatedBecause, 250) is { Length: > 0 } why ? "Outdated: " + why : "Outdated: what it was verified against changed.");
        if (t.ReviewApproved && (memory is null || entry is { Status: MemoryStatus.Verified })) return (Standing.Verified, "Approved by the Reviewer" + (memory is null ? "." : "; its memory entry is Verified."));
        return (Standing.Completed, t.BrowserWaived ? "Done and reviewed, but you went on without browser evidence: not verified in a browser." : t.ReviewDeferred ? "Done; its own review was left to the final review." : !t.ReviewApproved ? "Done, but the Reviewer has not approved it." : "Done, but its memory entry is not Verified.");
    }

    // ---- the lifecycle --------------------------------------------------------------------------------------------------------------------------------------------------------------

    internal static List<IterationRow> IterationRows(ProjectInfo pj, IReadOnlyList<Change> changes)   // the Execution History numbers its iterations the same way
    {
        var rows = new List<IterationRow> { new(1, "Initial build", pj.Status == ProjectStatus.Completed || pj.CompletedAt is not null || changes.Any(c => c.Status is ChangeStatus.Fixing or ChangeStatus.Verified or ChangeStatus.Accepted) ? "Completed" : pj.Status == ProjectStatus.Idle ? "Not started" : "In progress") };
        foreach (var c in changes.Where(c => c.Status is ChangeStatus.Fixing or ChangeStatus.Verified or ChangeStatus.Accepted))
            rows.Add(new(rows.Count + 1, $"{(c.Kind == ChangeKind.Bug ? "Bug" : "Change")} {c.Id}: {Cut(c.Text, 60)}", c.Status switch { ChangeStatus.Verified => "Verified", ChangeStatus.Accepted => "Accepted, not fully verified", _ => "In progress" }));
        return rows;
    }

    private static (List<RingSegment>, Stage?) RingOf(TaskBoard board, ProjectMemory? memory, IReadOnlyList<(EvidenceRecord Record, bool Valid, string? Why)> evidence, IReadOnlyList<Change> changes, List<TaskNode> nodes, int iteration)
    {
        var pj = board.Project;
        var started = pj.Phase != ProjectPhase.None;
        var needsYou = pj.Status is ProjectStatus.AwaitingApproval or ProjectStatus.NeedsAttention or ProjectStatus.Failed;
        var openChange = changes.Where(c => c.Status is ChangeStatus.NeedsPerson or ChangeStatus.Planned or ChangeStatus.Fixing || c.Status == ChangeStatus.Accepted && !c.Settled).ToList();
        var waitingOnChange = openChange.Any(c => c.Status is ChangeStatus.NeedsPerson or ChangeStatus.Planned);
        var phase = pj.Phase;
        var finished = phase == ProjectPhase.Done || pj.Status == ProjectStatus.Completed;
        var working = nodes.Any(n => n.Standing == Standing.Active);
        var reviewing = nodes.Any(n => n.Standing == Standing.InReview);

        // the ONE stage being worked on (or waiting for the person) right now
        Stage? active = waitingOnChange ? Stage.Change
            : phase switch
            {
                ProjectPhase.Architect => Stage.Architecture,
                ProjectPhase.Planning or ProjectPhase.PlanApproval => Stage.Plan,
                ProjectPhase.Execution => !working && reviewing ? Stage.Verify : Stage.Execute,
                ProjectPhase.FinalReview => Stage.Verify,
                _ => null,
            };
        if (finished && !waitingOnChange) active = null;
        if (!started && !finished) active = pj.Status == ProjectStatus.Idle ? null : Stage.Requirements;

        StageState State(Stage s, bool doneWhen)
        {
            if (active == s) return needsYou || s == Stage.Change && waitingOnChange ? StageState.NeedsYou : StageState.Current;
            if (s == Stage.Change) return openChange.Count > 0 ? StageState.Open : StageState.Idle;
            return doneWhen ? StageState.Done : StageState.Waiting;
        }

        var tasks = board.Tasks;
        string Count(Func<TaskNode, bool> f) => nodes.Count(f).ToString();
        var testsValid = evidence.Count(e => e.Valid);
        var execute = nodes.Where(n => n.Standing is Standing.Pending or Standing.Active or Standing.Blocked).Select(n => n.Id).ToList();
        var verify = nodes.Where(n => n.Standing is Standing.InReview or Standing.Completed).Select(n => n.Id).ToList();
        var changeTasks = openChange.SelectMany(c => c.Direct.Concat(c.AtRisk.Where(r => r.State != AtRiskTask.Cleared).Select(r => r.TaskId))).Distinct().Where(id => nodes.Any(n => n.Id == id)).ToList();

        var reqs = memory?.Blueprint.Count(i => i.Kind == BlueprintKind.Requirement) ?? 0;
        var segments = new List<RingSegment>
        {
            new(Stage.Requirements, "Requirements", State(Stage.Requirements, started || finished), started || finished ? $"The approved Blueprint, revision {memory?.Revisions.Count ?? 0}." : "Waiting for the project to start.",
                [$"{reqs} requirement(s)", $"{memory?.Revisions.Count ?? 0} revision(s)"], []),
            new(Stage.Architecture, "Architecture", State(Stage.Architecture, phase > ProjectPhase.Architect || finished), pj.Architecture is not null ? "The Architect's contract is in place." : phase == ProjectPhase.Architect ? "The Architect is designing." : "Not designed yet.",
                [pj.Architecture is not null ? "Contract: yes" : "Contract: no"], []),
            new(Stage.Plan, "Plan", State(Stage.Plan, phase > ProjectPhase.PlanApproval || finished), phase == ProjectPhase.PlanApproval ? "The plan waits for your approval." : tasks.Count > 0 ? $"{tasks.Count} task(s) planned." : "Not planned yet.",
                [$"{tasks.Count} task(s)", pj.PlanApprovedBy is null ? "Plan not approved yet" : "Plan approved: " + pj.PlanApprovedBy], []),
            new(Stage.Execute, "Execute", State(Stage.Execute, phase >= ProjectPhase.FinalReview || finished), execute.Count == 0 ? "Nothing left to build." : $"{execute.Count} task(s) to build or running.",
                [$"{Count(n => n.Standing == Standing.Pending)} waiting", $"{Count(n => n.Standing == Standing.Active)} in progress", $"{Count(n => n.Standing == Standing.Blocked)} blocked"], execute),
            new(Stage.Verify, "Verify", State(Stage.Verify, finished && !nodes.Any(n => n.Standing is Standing.Completed or Standing.Outdated or Standing.AtRisk)), $"{Count(n => n.Standing == Standing.Verified)} of {nodes.Count} task(s) verified.",
                [$"{Count(n => n.Standing == Standing.InReview)} in review", $"Tests: {testsValid} valid of {evidence.Count}", pj.FinalRounds > 0 ? $"Final review sent it back {pj.FinalRounds} time(s)" : "Final review: not sent back"], verify),
            new(Stage.Change, "Change", State(Stage.Change, false), openChange.Count == 0 ? "No open bug or change request. Report one at any time." : $"{openChange.Count} open: {string.Join(", ", openChange.Select(c => c.Id))}.",
                [$"{changes.Count} report(s) in all", $"Iteration {iteration}"], changeTasks),
        };
        return (segments, active);
    }

    // ---- cost: every credit is counted once ---------------------------------------------------------------------------------------------------------------------------------------

    // A corrective or re-check task's cost goes to the task(s) it fixed or re-checked (split equally when it fixed several; followed to the end when a corrective task was itself fixed later),
    // so no cost is counted twice and none is lost: the rows add up to the sum of every task's own cost. The cost of the phases that are not a task (architect, plan, final review) is the overhead.
    private static CostSummary Costs(TaskBoard board, List<TaskNode> nodes)
    {
        var tasks = board.Tasks;
        var byId = tasks.ToDictionary(t => t.Id);
        var flows = new Dictionary<string, List<string>>();
        foreach (var c in board.Project.Changes)
        {
            foreach (var k in c.Corrective) flows.TryAdd(k, [.. c.Direct.Where(d => d != k && byId.ContainsKey(d)).Distinct()]);
            foreach (var r in c.Rechecks) if (r.Split('=') is [var owner, var k]) flows.TryAdd(k, owner != k && byId.ContainsKey(owner) ? [owner] : []);
        }
        var rows = new Dictionary<string, (double Credits, double Input, double Cached, double Output, int Runs, int Unpriced, List<string> Includes)>();
        void Put(string id, double share, TaskCost cost, bool first, int depth, string origin)
        {
            if (flows.TryGetValue(id, out var to) && to.Count > 0 && depth < 8)
            {
                for (var i = 0; i < to.Count; i++) Put(to[i], share / to.Count, cost, first && i == 0, depth + 1, origin);
                return;
            }
            var r = rows.GetValueOrDefault(id, (0, 0, 0, 0, 0, 0, new List<string>()));
            r.Credits += cost.Credits * share; r.Input += cost.Input * share; r.Cached += cost.Cached * share; r.Output += cost.Output * share;
            if (first) (r.Runs, r.Unpriced) = (r.Runs + cost.Runs, r.Unpriced + cost.Unpriced);
            if (origin != id && !r.Includes.Contains(origin)) r.Includes.Add(origin);
            rows[id] = r;
        }
        foreach (var t in board.SpentTasks) if (t.Cost is { } c) Put(t.Id, 1, c, true, 0, t.Id);   // (also what cancelled tasks spent)

        var list = rows.Select(kv => new CostRow(kv.Key, byId.TryGetValue(kv.Key, out var t) ? Cut(t.Title, 120) : kv.Key, nodes.Any(n => n.Id == kv.Key && n.Standing == Standing.Verified),
                kv.Value.Credits, (long)Math.Round(kv.Value.Input), (long)Math.Round(kv.Value.Cached), (long)Math.Round(kv.Value.Output), kv.Value.Runs, kv.Value.Unpriced, [.. kv.Value.Includes]))
            .OrderByDescending(r => r.Credits).ThenBy(r => r.TaskId, StringComparer.Ordinal).ToList();
        var over = board.Project.PhaseCosts.Where(p => !OverheadExcluded.Contains(p.Key)).Select(p => p.Value).ToList();
        var overCredits = over.Sum(c => c.Credits);
        var taskCredits = list.Sum(r => r.Credits);
        var verified = list.Count(r => r.Verified);
        return new CostSummary(list, overCredits, over.Sum(c => c.Input + c.Cached + c.Output), taskCredits, taskCredits + overCredits, list.Sum(r => r.Unpriced) + over.Sum(c => c.Unpriced), verified,
            verified == 0 ? null : taskCredits / verified, verified == 0 ? null : (taskCredits + overCredits) / verified, list.Where(r => !r.Verified).Sum(r => r.Credits));
    }
}
