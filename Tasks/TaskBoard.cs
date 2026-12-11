using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

// The Task Board: the planned work of one workflow in one Project Workspace. Tasks are only created, edited, assigned and
// deleted by the user here: nothing assigns or runs a task automatically yet, and no agent reads them.
//
// Storage: plain local JSON in the application's own data folder (never inside the Project Workspace, which agents can
// write to), one file per saved workflow AND workspace:
//   <folder>\<workflow name>\<ws-hash | no-workspace>.json
// so the board of one workflow never shows up in another workflow, and changing the workspace of a workflow gives another board.

// Proposed = planned by the Project Manager in a project and waiting for the person's approval: not on the board's columns, never run, never moved by hand.
public enum TaskState { Pending, InProgress, InReview, Completed, Blocked, Proposed }
public enum TaskPriority { Low, Medium, High, Critical }
// Worktree isolation (see GitWorktrees.cs): where a task is on its way into the integration branch.
public enum TaskIntegration { None, Approved, Merged, Conflict }

// The autonomous development team mode (see ProjectDirector.cs): where the project is, and the team that was chosen for it. Saved with the board, so a stopped or
// failed project can be continued and nothing that was done (the Architect's plan, the planning, the completed tasks) is done twice.
// (the phases are in their order: PlanApproval comes after the planning and before the execution)
public enum ProjectPhase { None, Architect, Planning, PlanApproval, Execution, FinalReview, Done }
public enum ProjectStatus { Idle, Running, Stopped, Failed, NeedsAttention, Completed, AwaitingApproval }
// Waterfall: one task at a time, in the plan's order, directly in the Project Workspace (no Git). Parallel: Git worktrees, an integration branch and a merge approval.
public enum ProjectMode { Parallel, Waterfall }

public sealed class ProjectInfo
{
    public ProjectStatus Status { get; set; }
    public ProjectPhase Phase { get; set; }
    public string? ArchitectId { get; set; }                       // the team: stable agent ids of the canvas
    public List<string> DeveloperIds { get; set; } = [];
    public string? Plan { get; set; }                              // the Architect's plan (given to the Project Manager); present = the Architect phase is done
    public string? Architecture { get; set; }                      // the Architect's validated contract (JSON) the Plan was rendered from; none for a plan of Phase 1
    public bool PlanningDone { get; set; }                         // the Project Manager has planned: it is not asked again (only for the final review's corrections)
    public int FinalRounds { get; set; }                           // how many times the final review sent the project back for corrections
    public string? FinalFeedback { get; set; }                     // the final review's latest feedback
    public string? Message { get; set; }                           // why the project stopped, failed or needs attention
    public string? TargetBranch { get; set; }                      // the user's branch when the project started: the only branch that can receive the integration, after approval
    public string? TargetCommit { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }                     // all tasks done and the final review succeeded
    public string? IntegratedCommit { get; set; }                  // the merge commit in the user's branch, after the explicit approval
    public DateTime? IntegratedAt { get; set; }
    public string? ExecutionId { get; set; }                       // the history record of the project's execution: a restart of the application goes on with it
    public ExecutionProfile Profile { get; set; } = ExecutionProfile.Balanced;          // the token economy of the project (see ExecutionProfiles.cs)
    public int? ContextTokens { get; set; }                                            // the context budget in estimated tokens (null: the profile's; see ContextBuilder.cs)
    public int? ContextCeiling { get; set; }                                           // the most it may grow to by itself for one task (null: it does not grow)
    public int? CheckpointKeep { get; set; }                                           // how many checkpoints are kept, 5 to 100 (null: 20; see CheckpointStore.cs)
    public BrowserSettings? Browser { get; set; }                                       // Browser Testing (Part 3; null: not set up - every existing project): see BrowserSpec.cs
    public int? StallRounds { get; set; }                                              // identical failures in a row with no progress that stop a task: 0 (off) or 2 to 5 (null: 2; see ProgressTracker.cs)
    public string? ExternalNotice { get; set; }                                        // files that changed outside the app since the last checkpoint, seen before a task started (see CheckpointRestore.cs)
    public List<string> CheckpointExcludes { get; set; } = [];                         // patterns a checkpoint never captures, in addition to the defaults (see CheckpointPolicy.cs)
    public Dictionary<string, TaskCost> PhaseCosts { get; set; } = [];                  // tokens and estimated cost per phase (architect, plan, implement, review, final-review)
    public ProjectMode? Mode { get; set; }                         // null = not chosen (see TaskBoard.EffectiveMode)
    public string? PlanFeedback { get; set; }                      // why the person sent the latest plan back (given to the Architect)
    public string? RejectedPlan { get; set; }                      // the plan that was sent back (given to the Architect with the feedback)
    public int PlanRejections { get; set; }                        // how many times the person sent a plan back
    public List<Deferral> Deferred { get; set; } = [];             // mandatory requirements the approved plan does not build, each with the Project Manager's reason
    public List<string> FinalRequirements { get; set; } = [];      // the requirements the latest final review found unmet: a corrective plan must cover them
    // Verification the app runs itself (Verification.cs): the commands the person authorized, and what the latest final review was a review OF (code,
    // evidence and requirements), so that it is not repeated while none of them changed.
    public List<VerifyCommand> VerifyCommands { get; set; } = [];
    public string? FinalKey { get; set; }
    public string? FinalVerdict { get; set; }                      // "approved" or "rejected": the answer to FinalKey
    public bool FinalOwed { get; set; }                            // a significant change was closed by verification: the final review still has to run
    public DateTime? FinalAt { get; set; }
    // Autonomous repair (Repair.cs): what the person authorized (null: nothing) and the rounds it used.
    public RepairPolicy? Repair { get; set; }
    public RepairState? RepairState { get; set; }
    // Phase 5 (see Approval.cs): the approval mode, how the current plan was approved, an architecture change the person asked for, interventions and authorizations
    public ApprovalMode Approval { get; set; }                     // Supervised (today's behaviour) when the file has none
    public string? PlanApprovedBy { get; set; }                    // "you" or "automatically (Autonomous mode)"
    public bool ArchitectureChange { get; set; }                   // the plan being made answers an architecture change request: only the person approves it, in every mode
    public string? ArchitectureRequest { get; set; }               // what the person asked for
    public string? PreviousArchitecture { get; set; }              // the architecture contract (JSON) before the change: the plan's diff is computed against it
    private readonly object extrasGate = new();
    private List<Intervention> interventions = [];
    private List<Authorization> authorizations = [];
    private List<Change> changes = [];
    private List<Issue> issues = [];
    public List<Intervention> Interventions { get { lock (extrasGate) return [.. interventions]; } set { lock (extrasGate) interventions = value ?? []; } }
    public List<Authorization> Authorizations { get { lock (extrasGate) return [.. authorizations]; } set { lock (extrasGate) authorizations = value ?? []; } }
    internal object ExtrasGate => extrasGate;
    internal List<Intervention> InterventionList => interventions;
    internal List<Authorization> AuthorizationList => authorizations;
    public List<Change> Changes { get { lock (extrasGate) return [.. changes]; } set { lock (extrasGate) changes = value ?? []; } }   // bug reports and change requests (Phase 6, Changes.cs)
    internal List<Change> ChangeList => changes;
    public List<Issue> Issues { get { lock (extrasGate) return [.. issues]; } set { lock (extrasGate) issues = value ?? []; } }     // the issue registry (Issues.cs)
    internal List<Issue> IssueList => issues;
    public List<CancelledTask> CancelledTasks { get; set; } = [];  // unfinished tasks of cancelled changes: off the plan, kept whole for the history and what they spent
}

public sealed class CancelledTask
{
    public string ChangeId { get; set; } = "";
    public DateTime At { get; set; }
    public TaskItem Task { get; set; } = new();
}

// A mandatory requirement the plan does not build, and why (the person sees it before approving the plan).
public sealed class Deferral
{
    public string Requirement { get; set; } = "";                  // R-ID
    public string Reason { get; set; } = "";
}

// A required test of a task after its review: what the Reviewer reported, and what the app observed (the latest matching command and its
// exit code in the task's runs). Reported "passed" without an observed command is the Reviewer's claim, never evidence.
public sealed class TaskTestResult
{
    public string Id { get; set; } = "";                          // T1, T2, ...
    public string Text { get; set; } = "";
    public string Reported { get; set; } = "";                    // passed | failed | not-run (the Reviewer's report)
    public string? ObservedCommand { get; set; }
    public int? ObservedExit { get; set; }
}

public sealed class TaskItem
{
    public string Id { get; set; } = "";                          // task-N: stable, never reused after a deletion
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public TaskPriority Priority { get; set; } = TaskPriority.Medium;
    public List<string> AcceptanceCriteria { get; set; } = [];
    public List<string> Dependencies { get; set; } = [];           // ids of the tasks this one depends on
    public string? AssignedAgentId { get; set; }                   // agent-N of the workflow, or none
    public TaskState State { get; set; } = TaskState.Pending;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    // Written by the task runner (see TaskRunner.cs); a person never has to type these.
    public bool ByProjectManager { get; set; }                     // the task was proposed by the Project Manager agent (and validated before it was added)
    public int Rounds { get; set; }                                // how many times the reviewer sent it back (reset when the user moves it to Pending)
    public string? ReviewFeedback { get; set; }                    // the reviewer's latest feedback, given to the agent with the correction
    public string? Result { get; set; }                            // the agent's latest result, waiting for or kept after the review
    public string? Note { get; set; }                              // why the runner blocked the task
    // Worktree isolation: the worktree and branch of the task, and its way into the integration branch. Absent when it ran in the workspace itself.
    public string? Worktree { get; set; }                          // the task's own worktree folder (kept, also when the task is Blocked)
    public string? Branch { get; set; }                            // aio/<workflow>/task-N
    public TaskIntegration Integration { get; set; }               // Approved = the reviewer approved, the merge is next; Merged = it is in the integration branch; Conflict = the merge conflicted
    public string? IntegratedCommit { get; set; }                  // the merge commit on the integration branch
    // Token economy (see ExecutionProfiles.cs)
    public TaskComplexity Complexity { get; set; } = TaskComplexity.Normal;   // set by the Project Manager (or by hand): chooses the reasoning effort in a project
    public bool ReviewDeferred { get; set; }                       // its own review was left to the project's final review (Economy, simple tasks)
    public DateTime? CompletedAt { get; set; }                     // when it last became Completed (an edit of a completed task does not change it)
    public bool ReviewApproved { get; set; }                       // the Reviewer approved it (not set by hand): only this makes a completed task Verified in the memory
    public TaskCost? Cost { get; set; }                            // tokens and estimated cost of every agent run of this task (implementation and review)
    // Agent contracts (Phase 2). Stable IDs: AC1.. for the acceptance criteria (an unchanged criterion keeps its ID when the task is edited; a new
    // or changed one gets the next, never reused) and T1.. for the required tests the Project Manager gave.
    public List<string> CriteriaIds { get; set; } = [];
    public int NextCheck { get; set; }                             // the next AC number
    public List<TaskCheck> Tests { get; set; } = [];
    public List<string> Requirements { get; set; } = [];           // R-IDs this task covers
    public List<string> Components { get; set; } = [];             // C-IDs it builds on
    public List<string> Files { get; set; } = [];                  // the files the plan expects it to touch
    public List<string> Deliverables { get; set; } = [];
    public string? Risk { get; set; }                              // low | medium | high
    public bool AwaitingAcceptance { get; set; }                   // Manual mode: the Reviewer approved it and it waits for the person's Accept (or Send back)
    public string? BrowserHold { get; set; }                       // Browser Testing: the browser check could not run (the test ENVIRONMENT failed): why, and what to do. The task waits for the person; its Developer is not asked again
    public bool BrowserWaived { get; set; }                        // the person accepted the task without browser evidence: it is never Verified
    public List<string> BrowserStatuses { get; set; } = [];        // pages of the check that answered with an undeclared error status ("404 GET <url>"): the person says whether that is intended
    public List<string> ExpectedStatuses { get; set; } = [];       // the ones the person said are intended: the next runs of the check expect them
    public string? BrowserNote { get; set; }                       // what the browser verified ("AC6 by BE3: 1440, 768, 390 px") or that the person waived it
    public List<string> PersonFeedback { get; set; } = [];         // the person's instructions for this task (interventions), given to the Developer and the Reviewer
    public ProgressState? Progress { get; set; }                   // the no-progress detection's memory of the last rejection (see ProgressTracker.cs)
    public DeveloperReport? Report { get; set; }                   // the Developer's latest report (its contract)
    public List<CommandEvidence> Evidence { get; set; } = [];      // commands the app observed in the task's runs, with their exit codes
    public List<TaskTestResult> TestResults { get; set; } = [];    // the required tests after the latest review: reported and observed
    public List<string>? ActualFiles { get; set; }                 // the files the app saw change when the task was approved (null: not known)
    public int? ContextUsed { get; set; }                          // the context budget it ran with when the project's grew for it (see ContextBudget.Expand)
}

// What the user types in the task form.
public sealed record TaskInput(string Title, string Description, TaskPriority Priority, IReadOnlyList<string> AcceptanceCriteria,
    IReadOnlyList<string> Dependencies, string? AgentId, TaskState State, TaskComplexity Complexity = TaskComplexity.Normal);

public sealed class TaskBoard
{
    public const int MaxDevelopers = 20, MaxPlanText = 200_000;   // the Architect's whole plan is kept (prompts get a shorter part of it)
    public const int MaxTasks = 500, MaxTitle = 120, MaxDescription = 5_000, MaxCriteria = 20, MaxCriterion = 500, MaxDependencies = 50;
    public const int MaxChangeText = 12_000, MaxLongDescription = 16_000;   // a bug report or change request of the person, and the task made from it (never cut)
    public const int MaxResult = 20_000, MaxFeedback = 5_000, MaxNote = 1_000, DefaultReviewRounds = 3, MaxReviewRoundsLimit = 5;

    private static readonly Regex TaskIdPattern = new(@"\Atask-[1-9][0-9]{0,5}\z"), AgentIdPattern = new(@"\Aagent-[0-9]{1,6}\z");

    public string Workflow { get; }
    public string? Workspace { get; }       // the canonical workspace path this board belongs to (null = the workflow has none)
    public int NextNumber { get; private set; } = 1;
    public string? ReviewerAgentId { get; private set; }               // the agent that reviews every finished task (required to run tasks)
    public int MaxReviewRounds { get; private set; } = DefaultReviewRounds; // how often a task may be sent back before it is blocked

    // Worktree isolation (optional, off by default; sequential execution in the workspace is the default). See GitWorktrees.cs.
    public const int MaxParallelTasks = 3;
    public const int MaxPlanRejections = 3;                             // the Architect re-plans after at most this many rejections; the next one needs a person
    public bool UseWorktrees { get; private set; }
    public int ParallelTasks { get; private set; } = MaxParallelTasks;      // how many independent tasks may run at once (worktree mode only)
    public string? ExecutionId { get; set; }                               // the task execution of this board (manual runs and planning, or a project): a restart goes on with it
    public ProjectInfo Project { get; private set; } = new();               // the autonomous project: team, phase and status (Idle when there is none)
    public string? IntegrationBranch { get; private set; }                  // aio/<workflow>/integration: approved tasks are merged here, never into the workspace's own branch
    public string? IntegrationPath { get; private set; }
    public string? BaseBranch { get; private set; }                         // the branch of the workspace when the integration branch was made (information only)
    public string? BaseCommit { get; private set; }                         // and its commit: the integration branch started here

    private static readonly Regex IntegrationBranchPattern = new(@"\Aaio/[a-z0-9-]{1,40}/integration\z"), TaskBranchPattern = new(@"\Aaio/[a-z0-9-]{1,40}/task-[1-9][0-9]{0,5}\z"),
        CommitPattern = new(@"\A[0-9a-f]{7,64}\z"), BaseBranchPattern = new(@"\A[A-Za-z0-9._/-]{1,100}\z");
    private static bool GoodPath(string? p) => p is not null && p.Length <= 400 && ProjectWorkspace.Check(p) is null;
    private readonly List<TaskItem> tasks = [];

    public TaskBoard(string workflow, string? workspace) => (Workflow, Workspace) = (workflow, workspace);

    public IReadOnlyList<TaskItem> Tasks => tasks;
    public int Count => tasks.Count;
    public TaskItem? Get(string id) => tasks.Find(t => t.Id == id);

    // The statuses a task can have on the board's columns and in its menus (Proposed tasks are shown in Project, waiting for the approval).
    public static readonly TaskState[] BoardStates = [TaskState.Pending, TaskState.InProgress, TaskState.InReview, TaskState.Completed, TaskState.Blocked];

    public static string StateLabel(TaskState s) => s switch
    {
        TaskState.InProgress => "In Progress",
        TaskState.InReview => "In Review",
        _ => s.ToString(),
    };

    // ---- validation --------------------------------------------------------------------------------------------------

    // Text typed by the user: trimmed, credential-like text redacted (the file is plain text), blank criteria dropped.
    public static TaskInput Sanitize(TaskInput i) => i with
    {
        Title = ExecutionStore.Clean(i.Title.Trim()) ?? "",
        Description = ExecutionStore.Clean(i.Description.Trim()) ?? "",
        AcceptanceCriteria = [.. i.AcceptanceCriteria.Select(c => ExecutionStore.Clean(c.Trim()) ?? "").Where(c => c.Length > 0)],
        Dependencies = [.. i.Dependencies.Select(d => d.Trim()).Where(d => d.Length > 0).Distinct()],
        AgentId = string.IsNullOrWhiteSpace(i.AgentId) ? null : i.AgentId.Trim(),
    };

    // The rules that need no board: null = acceptable.
    public static string? ValidateShape(TaskInput i, int maxDescription = MaxDescription)
    {
        if (i.Title.Length == 0) return "Enter a title.";
        if (i.Title.Length > MaxTitle) return $"The title is longer than {MaxTitle} characters.";
        if (i.Title.Any(char.IsControl)) return "The title cannot contain control characters or line breaks.";
        if (i.Description.Length > maxDescription) return $"The description is longer than {maxDescription:N0} characters.";
        if (i.AcceptanceCriteria.Count > MaxCriteria) return $"At most {MaxCriteria} acceptance criteria (one per line).";
        if (i.AcceptanceCriteria.Any(c => c.Length > MaxCriterion)) return $"An acceptance criterion is longer than {MaxCriterion} characters.";
        if (!Enum.IsDefined(i.Priority)) return "Unknown priority.";
        if (!Enum.IsDefined(i.State)) return "Unknown status.";
        if (!Enum.IsDefined(i.Complexity)) return "Unknown complexity.";
        if (i.Dependencies.Count > MaxDependencies) return $"At most {MaxDependencies} dependencies.";
        if (i.Dependencies.Any(d => !TaskIdPattern.IsMatch(d))) return "A dependency is not a valid task id.";
        if (i.AgentId is not null && !AgentIdPattern.IsMatch(i.AgentId)) return "Invalid agent id.";
        return null;
    }

    // The chain that makes <id> depend on itself if it got <deps> as dependencies ("task-1 → task-2 → task-1"), or null.
    public string? FindCycle(string id, IEnumerable<string> deps)
    {
        foreach (var dep in deps)
        {
            if (dep == id) return $"{id} cannot depend on itself.";
            var path = PathTo(dep, id, []);
            if (path is not null) return $"Circular dependency: {id} → {string.Join(" → ", path)}.";
        }
        return null;
    }

    // A dependency path from <from> to <target> through the existing dependencies, or null.
    private List<string>? PathTo(string from, string target, HashSet<string> seen)
    {
        if (from == target) return [from];
        if (!seen.Add(from) || Get(from) is not { } task) return null;
        foreach (var next in task.Dependencies)
            if (PathTo(next, target, seen) is { } rest) { rest.Insert(0, from); return rest; }
        return null;
    }

    private string? CheckAgainstBoard(string? selfId, TaskInput i, IReadOnlySet<string>? knownAgents, int? maxDescription = null)
    {
        // (a task made from a long request of the person stays editable)
        var longest = maxDescription ?? (selfId is not null && Get(selfId) is { Description.Length: > MaxDescription } ? MaxLongDescription : MaxDescription);
        if (ValidateShape(i, longest) is { } shape) return shape;
        foreach (var dep in i.Dependencies)
            if (Get(dep) is null) return $"{dep} does not exist on this board.";
        if (selfId is not null && FindCycle(selfId, i.Dependencies) is { } cycle) return cycle;
        if (i.AgentId is not null && knownAgents is not null && !knownAgents.Contains(i.AgentId)) return $"{i.AgentId} is not an agent of this workflow.";
        if (i.AgentId is not null && i.AgentId == ReviewerAgentId) return $"{i.AgentId} is the reviewer: it cannot also be assigned tasks.";
        return null;
    }

    // ---- changes (each one validates first and changes nothing when it returns an error) -----------------------------

    public string? Add(TaskInput input, IReadOnlySet<string>? knownAgents, out TaskItem? created, int maxDescription = MaxDescription)
    {
        created = null;
        if (tasks.Count >= MaxTasks) return $"A board holds at most {MaxTasks} tasks.";
        if (input.State == TaskState.Proposed) return ProposedByHand;
        input = Sanitize(input);
        if (CheckAgainstBoard(null, input, knownAgents, maxDescription) is { } error) return error; // a new task has no dependents yet: no cycle is possible
        var now = DateTime.UtcNow;
        created = new TaskItem { Id = "task-" + NextNumber++, CreatedAt = now, UpdatedAt = now };
        Apply(created, input);
        (created.CriteriaIds, created.NextCheck) = ([.. created.AcceptanceCriteria.Select((_, i) => $"AC{i + 1}")], created.AcceptanceCriteria.Count + 1);
        tasks.Add(created);
        return null;
    }

    public string? Update(string id, TaskInput input, IReadOnlySet<string>? knownAgents)
    {
        if (Get(id) is not { } task) return $"{id} does not exist.";
        if (task.State == TaskState.Proposed || input.State == TaskState.Proposed) return task.State == TaskState.Proposed ? AwaitsApproval : ProposedByHand;
        input = Sanitize(input);
        if (CheckAgainstBoard(id, input, knownAgents) is { } error) return error;
        var restarted = task.State != input.State && input.State == TaskState.Pending;
        var (oldCriteria, oldIds) = (task.AcceptanceCriteria.ToList(), task.CriteriaIds.ToList());
        Apply(task, input);
        // an unchanged criterion keeps its ID (the first unused one with the same text); a new or changed one gets the next ID
        var free = Enumerable.Range(0, Math.Min(oldCriteria.Count, oldIds.Count)).ToList();
        task.CriteriaIds = [.. task.AcceptanceCriteria.Select(c => free.FirstOrDefault(i => oldCriteria[i] == c, -1) is var i and >= 0 && free.Remove(i) ? oldIds[i] : $"AC{task.NextCheck++}")];
        if (restarted) StartOver(task);
        task.UpdatedAt = DateTime.UtcNow;
        return null;
    }

    public string? SetState(string id, TaskState state)
    {
        if (Get(id) is not { } task) return $"{id} does not exist.";
        if (!Enum.IsDefined(state)) return "Unknown status.";
        if (task.State == TaskState.Proposed) return AwaitsApproval;
        if (state == TaskState.Proposed) return ProposedByHand;
        if (task.State != state)
        {
            (task.State, task.UpdatedAt) = (state, DateTime.UtcNow);
            if (state == TaskState.Pending) StartOver(task); // started over by the user
            if (state == TaskState.Completed) task.CompletedAt = task.UpdatedAt;
        }
        return null;
    }

    // A task the person moves back to Pending starts over: a new round 0, so the evidence and test results of the earlier attempt go
    // (otherwise its observed commands would count as the new round's).
    private static void StartOver(TaskItem task)   // (the browser decisions of the earlier attempt go with it)
    {
        (task.Rounds, task.Note, task.Integration, task.Evidence, task.TestResults, task.ReviewApproved, task.Progress, task.AwaitingAcceptance) = (0, null, TaskIntegration.None, [], [], false, null, false);
        (task.BrowserHold, task.BrowserWaived, task.BrowserNote, task.BrowserStatuses, task.ExpectedStatuses) = (null, false, null, [], []);
    }

    private const string ProposedByHand = "Only a project's plan proposes tasks.", AwaitsApproval = "It is part of a plan that waits for your approval in Project.";

    // Deletes a task; the other tasks stop depending on it (<unlinked> = how many did).
    public string? Delete(string id, out int unlinked)
    {
        unlinked = 0;
        if (Get(id) is not { } task) return $"{id} does not exist.";
        tasks.Remove(task);
        foreach (var other in tasks)
            if (other.Dependencies.Remove(id)) { unlinked++; other.UpdatedAt = DateTime.UtcNow; }
        return null;
    }

    // Tasks assigned to an agent that is not in the (saved) workflow any more become unassigned. Returns how many.
    public int UnassignMissingAgents(IEnumerable<string> existingAgents)
    {
        var keep = existingAgents.ToHashSet();
        var changed = 0;
        if (ReviewerAgentId is not null && !keep.Contains(ReviewerAgentId)) (ReviewerAgentId, changed) = (null, changed + 1);
        if (Project.ArchitectId is not null && !keep.Contains(Project.ArchitectId)) (Project.ArchitectId, changed) = (null, changed + 1);
        changed += Project.DeveloperIds.RemoveAll(d => !keep.Contains(d));
        foreach (var t in tasks.Where(t => t.AssignedAgentId is not null && !keep.Contains(t.AssignedAgentId)))
            (t.AssignedAgentId, t.UpdatedAt, changed) = (null, DateTime.UtcNow, changed + 1);
        return changed;
    }

    // ---- reviewer and limits -----------------------------------------------------------------------------------------

    public string? SetReviewer(string? agentId, IReadOnlySet<string>? knownAgents)
    {
        if (string.IsNullOrWhiteSpace(agentId)) { ReviewerAgentId = null; return null; }
        agentId = agentId.Trim();
        if (!AgentIdPattern.IsMatch(agentId)) return "Invalid agent id.";
        if (knownAgents is not null && !knownAgents.Contains(agentId)) return $"{agentId} is not an agent of this workflow.";
        if (tasks.Find(t => t.AssignedAgentId == agentId) is { } assigned) return $"{assigned.Id} is assigned to {agentId}: the reviewer cannot also be assigned tasks.";
        ReviewerAgentId = agentId;
        return null;
    }

    public string? SetIsolation(bool useWorktrees, int parallelTasks)
    {
        if (parallelTasks < 1 || parallelTasks > MaxParallelTasks) return $"At most {MaxParallelTasks} tasks can run at once.";
        (UseWorktrees, ParallelTasks) = (useWorktrees, parallelTasks);
        return null;
    }

    // Recorded when the integration branch and its worktree were made.
    public void SetIntegration(string branch, string path, string baseCommit, string? baseBranch)
    {
        if (!IntegrationBranchPattern.IsMatch(branch) || !GoodPath(path) || !CommitPattern.IsMatch(baseCommit)) throw new InvalidOperationException("Invalid integration data.");
        (IntegrationBranch, IntegrationPath, BaseCommit, BaseBranch) = (branch, path, baseCommit, baseBranch is not null && BaseBranchPattern.IsMatch(baseBranch) ? baseBranch : null);
    }

    // The team of the autonomous project: one Architect, one or more Developers and one Reviewer, all different agents of the workflow. Nothing changes on an error.
    public string? SetTeam(string? architect, IEnumerable<string> developers, string? reviewer, IReadOnlySet<string> known)
    {
        var devs = developers.Distinct().ToList();
        if (architect is null || !AgentIdPattern.IsMatch(architect) || !known.Contains(architect)) return "Choose the Architect.";
        if (reviewer is null || !AgentIdPattern.IsMatch(reviewer) || !known.Contains(reviewer)) return "Choose the Reviewer.";
        if (devs.Count == 0) return "Choose at least one Developer.";
        if (devs.Count > MaxDevelopers || devs.Any(d => !AgentIdPattern.IsMatch(d) || !known.Contains(d))) return "A Developer is not an agent of this workflow.";
        if (devs.Contains(architect) || devs.Contains(reviewer) || architect == reviewer) return "The Architect, the Developers and the Reviewer must be different agents.";
        var oldReviewer = ReviewerAgentId;
        if (tasks.Find(t => t.AssignedAgentId == reviewer) is { } assigned && oldReviewer != reviewer) return $"{assigned.Id} is assigned to {reviewer}: the reviewer cannot also be assigned tasks.";
        ReviewerAgentId = reviewer;
        (Project.ArchitectId, Project.DeveloperIds) = (architect, devs);
        return null;
    }

    // The mode a project runs in: the chosen one, else Waterfall for a project that has not started and Parallel for one that did (a board saved before
    // there was a choice: its project ran in worktrees).
    public ProjectMode EffectiveMode => Project.Mode ?? (Project.Status == ProjectStatus.Idle ? ProjectMode.Waterfall : ProjectMode.Parallel);

    public string? SetMode(ProjectMode mode)
    {
        if (!Enum.IsDefined(mode)) return "Unknown mode.";
        if (Project.Status != ProjectStatus.Idle) return "The mode can only change before a project starts (reset it first).";
        Project.Mode = mode;
        return null;
    }

    // A new project: it starts at the Architect. Only from Idle (a project that is running, stopped or finished is continued or reset, never started twice), and
    // only on a board without open tasks, so that what runs is exactly the plan the person approves. Parallel needs the user's branch and commit; Waterfall no Git.
    public string? BeginProject(string? targetBranch = null, string? targetCommit = null)
    {
        if (Project.Status != ProjectStatus.Idle) return "A project is already in progress or finished: continue it, or reset it first.";
        var open = tasks.Count(t => t.State != TaskState.Completed);
        if (open > 0) return $"The board has {open} open task(s): finish or delete them on the Task Board first.";
        var mode = EffectiveMode;
        if (mode == ProjectMode.Parallel && (targetBranch is null || targetCommit is null || !BaseBranchPattern.IsMatch(targetBranch) || !CommitPattern.IsMatch(targetCommit))) return "Invalid branch or commit.";
        if (mode == ProjectMode.Waterfall && (targetBranch is not null && !BaseBranchPattern.IsMatch(targetBranch) || targetCommit is not null && !CommitPattern.IsMatch(targetCommit))) return "Invalid branch or commit.";
        var team = (Project.ArchitectId, Project.DeveloperIds);
        Project = new ProjectInfo { Repair = Project.Repair, Status = ProjectStatus.Running, Phase = ProjectPhase.Architect, StartedAt = DateTime.UtcNow, TargetBranch = targetBranch, TargetCommit = targetCommit, Profile = Project.Profile, Approval = Project.Approval, Interventions = Project.Interventions, Authorizations = Project.Authorizations, Mode = mode, ContextTokens = Project.ContextTokens, ContextCeiling = Project.ContextCeiling, CheckpointKeep = Project.CheckpointKeep, StallRounds = Project.StallRounds, CheckpointExcludes = Project.CheckpointExcludes, Browser = Project.Browser, VerifyCommands = Project.VerifyCommands };
        (Project.ArchitectId, Project.DeveloperIds) = team;
        return null;
    }

    // ---- the plan approval: the Project Manager's tasks wait as Proposed until the person approves them (then Pending) or sends the plan back ----

    public IReadOnlyList<TaskItem> Proposed => tasks.Where(t => t.State == TaskState.Proposed).ToList();

    public string? AwaitApproval(string message)
    {
        if (!tasks.Any(t => t.State == TaskState.Proposed)) return "There is no proposed task to approve.";
        (Project.Phase, Project.Status, Project.Message) = (ProjectPhase.PlanApproval, ProjectStatus.AwaitingApproval, Cut(message, MaxNote));
        return null;
    }

    public string? ApprovePlan(string by = "you")
    {
        if (Project.Status != ProjectStatus.AwaitingApproval || Project.Phase != ProjectPhase.PlanApproval) return "No plan is waiting for your approval.";
        var now = DateTime.UtcNow;
        foreach (var t in tasks.Where(t => t.State == TaskState.Proposed)) (t.State, t.UpdatedAt) = (TaskState.Pending, now);
        (Project.Phase, Project.Status, Project.PlanFeedback, Project.Message, Project.PlanApprovedBy) = (ProjectPhase.Execution, ProjectStatus.Running, null, null, by);
        (Project.ArchitectureChange, Project.ArchitectureRequest, Project.PreviousArchitecture) = (false, null, null);   // (the change is decided)
        return null;
    }

    // Sends the plan back: the proposal is removed and the Architect plans again with the feedback - at most MaxPlanRejections times. The corrections of a final
    // review that are sent back are not planned again: the project waits for the person, and Continue runs the final review again.
    public string? RejectPlan(string feedback)
    {
        if (Project.Status != ProjectStatus.AwaitingApproval || Project.Phase != ProjectPhase.PlanApproval) return "No plan is waiting for your approval.";
        var why = ExecutionStore.Clean(feedback?.Trim());
        if (string.IsNullOrEmpty(why)) return "Say what should change in the plan.";
        why = Cut(why, MaxFeedback);
        RemoveProposed();
        Project.PlanRejections++;
        if (Project.FinalRounds > 0)
            (Project.Status, Project.Message, Project.Phase) = (ProjectStatus.NeedsAttention, Cut($"You rejected the corrections of the final review: {why}. Fix the work yourself and continue (the final review runs again), or reset the project.", MaxNote), ProjectPhase.FinalReview);
        else if (Project.PlanRejections > MaxPlanRejections)
            (Project.Status, Project.Message, Project.Phase, Project.Plan, Project.Architecture) = (ProjectStatus.NeedsAttention, $"The plan was rejected {Project.PlanRejections} times: reset the project to start over.", ProjectPhase.Architect, null, null);
        else
            (Project.RejectedPlan, Project.Plan, Project.Architecture, Project.PlanFeedback, Project.Phase, Project.Status, Project.Message) = (Project.Plan, null, null, why, ProjectPhase.Architect, ProjectStatus.Running, null);
        if (Project.Plan is null) Project.Deferred = [];   // the plan's deferrals go with it (rejected corrections keep the approved plan's)
        return null;
    }

    private void RemoveProposed()
    {
        foreach (var t in tasks.Where(t => t.State == TaskState.Proposed).ToList()) Delete(t.Id, out _);
    }

    // Why a project cannot simply go on (Continue), or null: a plan rejected too often needs a reset, a waiting plan an answer.
    public string? ResumeBlocker =>
        Project.Status is not (ProjectStatus.Stopped or ProjectStatus.Failed or ProjectStatus.NeedsAttention) ? "There is no project to continue."
        : Project.FinalRounds == 0 && Project.PlanRejections > MaxPlanRejections ? $"The plan was rejected {Project.PlanRejections} times: reset the project to start over."
        : PlannedChange is { } waiting ? $"{waiting.Id} waits for your approval in Project: approve it or dismiss it first."
        : null;

    // While a project's plan waits for the person, nothing else plans or runs tasks on this board (Generate tasks, Run tasks).
    public string? ApprovalBlocker => Project.Status == ProjectStatus.AwaitingApproval
        ? (Project.Phase == ProjectPhase.PlanApproval ? "A project's plan waits for your approval in Project: approve it or send it back first." : "A project's task waits for your acceptance in Project: accept it or send it back first.") : null;

    // A stopped, failed or "needs attention" project goes on from where it was (nothing that is done is done again).
    public string? ResumeProject()
    {
        if (ResumeBlocker is { } why) return why;
        (Project.Status, Project.Message) = (ProjectStatus.Running, null);
        return null;
    }

    // ---- Phase 5: approval modes, acceptance of tasks (Manual), interventions and authorizations (see Approval.cs) ----

    public const int MaxInterventions = 200, MaxInterventionText = 2000, MaxPersonFeedback = 5, MaxPersonFeedbackText = MaxChangeText + 100;

    // The mode can be switched at any time (also while the project runs): every gate reads it when it is reached.
    public string? SetApproval(ApprovalMode mode)
    {
        if (!Enum.IsDefined(mode)) return "Unknown approval mode.";
        Project.Approval = mode;
        return null;
    }

    // Manual mode: the Reviewer approved the task; it waits for the person (not Completed, not merged). Its evidence and test results are already kept.
    public void HoldForAcceptance(string id)
    {
        var t = InState(id, TaskState.InReview);
        (t.AwaitingAcceptance, t.ReviewApproved, t.Note, t.UpdatedAt) = (true, !t.BrowserWaived, null, DateTime.UtcNow);
    }

    // ---- Browser Testing (Part 3): the browser check could not run, for a reason that is not the application's ----
    public IReadOnlyList<TaskItem> BrowserHeld => tasks.Where(t => t.BrowserHold is not null && t.State == TaskState.InReview).ToList();

    // The task waits: it is not Rejected (its Developer would change nothing) and not Blocked (it is not at fault); only the person can fix the environment.
    // statuses: not an environment failure but a question - pages answered with an error status the check did not declare (ExpectStatuses / SendBackStatuses).
    public const int MaxStatuses = 30;
    public void HoldForBrowser(string id, string why, IReadOnlyList<string>? statuses = null)
    {
        var t = InState(id, TaskState.InReview);
        (t.BrowserHold, t.BrowserStatuses, t.Note, t.UpdatedAt) = (Cut(why, MaxNote), [.. (statuses ?? []).Take(MaxStatuses)], null, DateTime.UtcNow);
    }

    // The person says those pages are meant to answer with those statuses: the check runs again and expects them (the spec file is not touched).
    public string? ExpectStatuses(string id)
    {
        if (Get(id) is not { BrowserHold: not null, State: TaskState.InReview, BrowserStatuses.Count: > 0 } t) return $"{id} is not waiting for a decision about error statuses.";
        t.ExpectedStatuses = [.. t.ExpectedStatuses.Concat(t.BrowserStatuses).Distinct().TakeLast(MaxStatuses)];
        (t.BrowserHold, t.BrowserStatuses, t.UpdatedAt) = (null, [], DateTime.UtcNow);
        return null;
    }

    // The person says they are not intended: a defect, back to the Developer like any rejection.
    public string? SendBackStatuses(string id)
    {
        if (Get(id) is not { BrowserHold: not null, State: TaskState.InReview, BrowserStatuses.Count: > 0 } t) return $"{id} is not waiting for a decision about error statuses.";
        var feedback = "The browser check opened pages that answered with an error status, and the owner of the project says this is not intended:\n" + string.Join("\n", t.BrowserStatuses.Select(s => "- " + s));
        (t.BrowserHold, t.BrowserStatuses) = (null, []);
        Reject(id, feedback);
        return null;
    }

    // Retry: the browser check runs again at the next step; nothing else is asked of anyone.
    public string? RetryBrowser(string id)
    {
        if (Get(id) is not { BrowserHold: not null, State: TaskState.InReview } t) return $"{id} is not waiting for a browser check.";
        (t.BrowserHold, t.BrowserStatuses, t.UpdatedAt) = (null, [], DateTime.UtcNow);
        return null;
    }

    // The person goes on without browser evidence: the Reviewer still reviews, but the task is never Verified and says so.
    public string? WaiveBrowser(string id)
    {
        if (Get(id) is not { BrowserHold: not null, State: TaskState.InReview } t) return $"{id} is not waiting for a browser check.";
        t.BrowserStatuses = [];
        (t.BrowserHold, t.BrowserWaived, t.BrowserNote, t.UpdatedAt) = (null, true, "browser verification was waived by the person: not verified in a browser", DateTime.UtcNow);
        return null;
    }

    public IReadOnlyList<TaskItem> AwaitingAcceptance => tasks.Where(t => t.AwaitingAcceptance && t.State == TaskState.InReview).ToList();

    // The person accepts: the task is Completed (Parallel: approved for its merge into the integration branch).
    public string? Accept(string id)
    {
        if (Get(id) is not { AwaitingAcceptance: true, State: TaskState.InReview } t) return $"{id} is not waiting for your acceptance.";
        t.AwaitingAcceptance = false;
        if (UseWorktrees) ApproveForIntegration(id); else Approve(id);
        AfterAcceptance();
        return null;
    }

    // The person does not accept: the task goes back to its Developer with the feedback, and the round counts like a Reviewer's rejection.
    public string? SendBack(string id, string feedback)
    {
        if (Get(id) is not { AwaitingAcceptance: true, State: TaskState.InReview } t) return $"{id} is not waiting for your acceptance.";
        var why = ExecutionStore.Clean(feedback?.Trim());
        if (string.IsNullOrEmpty(why)) return "Say what should change.";
        t.AwaitingAcceptance = false; t.ReviewApproved = false;
        Reject(id, "The person did not accept the task: " + why);
        AfterAcceptance();
        return null;
    }

    // When nothing waits for the person any more, Continue goes on from where the project is.
    private void AfterAcceptance()
    {
        if (Project.Status == ProjectStatus.AwaitingApproval && Project.Phase != ProjectPhase.PlanApproval && !tasks.Any(t => t.AwaitingAcceptance))
            (Project.Status, Project.Message) = (ProjectStatus.Stopped, "Nothing waits for your acceptance now. Continue goes on.");
    }

    public string? AddPersonFeedback(string id, string text)
    {
        if (Get(id) is not { } t) return $"{id} does not exist.";
        if (t.State == TaskState.Completed) return $"{id} is Completed: a completed task is kept as it is.";
        var clean = ExecutionStore.Clean(text?.Trim());
        if (string.IsNullOrEmpty(clean)) return "Say what the task should do differently.";
        if (t.PersonFeedback.Count >= MaxPersonFeedback) return $"{id} already has {MaxPersonFeedback} instructions from you: edit the task instead.";
        t.PersonFeedback.Add(Cut(clean, MaxPersonFeedbackText)!);   // (a whole bug report fits: it is never cut)
        t.UpdatedAt = DateTime.UtcNow;
        return null;
    }

    public string? SetPriority(string id, TaskPriority priority)
    {
        if (Get(id) is not { } t) return $"{id} does not exist.";
        if (t.State == TaskState.Completed) return $"{id} is Completed.";
        if (!Enum.IsDefined(priority)) return "Unknown priority.";
        (t.Priority, t.UpdatedAt) = (priority, DateTime.UtcNow);
        return null;
    }

    // A request is accepted at any time; it is applied at the earliest safe boundary (InterventionApplier).
    public (Intervention? Request, string? Error) QueueIntervention(InterventionKind kind, string? target, string? op, string text, int? basedOn)
    {
        var clean = ExecutionStore.Clean(text?.Trim()) ?? "";
        if (!Enum.IsDefined(kind)) return (null, "Unknown request.");
        if (clean.Length == 0 && !(kind == InterventionKind.Priority || (kind == InterventionKind.Requirement && op == "withdraw") || (kind == InterventionKind.Memory && op == "outdate"))) return (null, "Write what you want.");
        if (clean.Length > MaxInterventionText) return (null, $"At most {MaxInterventionText} characters.");
        lock (Project.ExtrasGate)
        {
            var list = Project.InterventionList;
            if (list.Count(i => i.Status == InterventionStatus.Queued) >= 50) return (null, "There are 50 requests waiting: wait for them to be applied.");
            var next = list.Select(i => int.Parse(i.Id.AsSpan(1))).DefaultIfEmpty(0).Max() + 1;
            var request = new Intervention { Id = "I" + next, Kind = kind, Target = target, Op = op, Text = clean, BasedOnRevision = basedOn, Status = InterventionStatus.Queued, RequestedAt = DateTime.UtcNow };
            list.Add(request);
            while (list.Count > MaxInterventions && list.FindIndex(i => i.Status != InterventionStatus.Queued) is var old and >= 0) list.RemoveAt(old);
            return (request, null);
        }
    }

    // ---- Phase 6: bug reports and change requests (Changes.cs) ----

    public Change? PlannedChange { get { lock (Project.ExtrasGate) return Project.ChangeList.Find(c => c.Status == ChangeStatus.Planned); } }

    // A bug report or change request is accepted at any time and analysed at the earliest safe boundary (InterventionApplier), or at once when no agent runs.
    public (Intervention? Request, string? Error) QueueChange(InterventionKind kind, string text, string? hints, string? requirementId, string? requirementText, bool finalReview, int? basedOn, ChangeAnalysis? analysis = null)
    {
        if (kind is not (InterventionKind.Bug or InterventionKind.Change)) return (null, "Unknown request.");
        if (Project.Phase is not (ProjectPhase.Execution or ProjectPhase.FinalReview or ProjectPhase.Done)) return (null, "Change management starts once the plan is approved: until then, send the plan back with your feedback.");
        var clean = ExecutionStore.Clean(text?.Trim()) ?? "";
        if (clean.Length == 0) return (null, kind == InterventionKind.Bug ? "Describe the problem." : "Describe the change.");
        if (clean.Length > MaxChangeText) return (null, $"At most {MaxChangeText} characters.");
        if (analysis is not null && !analysis.Valid()) return (null, "Unknown request.");
        var (parsed, hintError) = ChangeHints.Parse(hints);
        if (hintError is not null) return (null, hintError);
        var changeKind = kind == InterventionKind.Bug ? ChangeKind.Bug : ChangeKind.Change;
        string? reqId = null, reqText = null;
        if (kind == InterventionKind.Change && (!string.IsNullOrWhiteSpace(requirementId) || !string.IsNullOrWhiteSpace(requirementText)))
        {
            reqId = requirementId?.Trim(); reqText = ExecutionStore.Clean(requirementText?.Trim());
            if (reqId is null || !RequirementRef.IsMatch(reqId)) return (null, "Choose the requirement to rewrite (R1, R2, ...).");
            if (string.IsNullOrWhiteSpace(reqText)) return (null, "Write what the requirement should say now.");
            if (reqText.Length > MaxInterventionText) return (null, $"At most {MaxInterventionText} characters for the requirement.");
        }
        // the same request is not taken twice: not while an identical one has an effect, and not while one waits in the queue
        var print = ChangeFlow.Fingerprint(changeKind, clean, parsed, reqId, reqText);
        if (ChangeFlow.Identical(this, print, null) is { } twin) return (null, ChangeFlow.DuplicateMessage(twin));
        lock (Project.ExtrasGate)
        {
            var list = Project.InterventionList;
            if (list.Find(i => i.Status == InterventionStatus.Queued && i.Kind == kind && ChangeFlow.Fingerprint(changeKind, i.Text, ChangeHints.Parse(i.Hints).Hints, i.RequirementId, i.RequirementText) == print) is { } waiting)
                return (null, $"The same request is already waiting to be analysed ({waiting.Id}).");
            if (list.Count(i => i.Status == InterventionStatus.Queued) >= 50) return (null, "There are 50 requests waiting: wait for them to be applied.");
            var next = list.Select(i => int.Parse(i.Id.AsSpan(1))).DefaultIfEmpty(0).Max() + 1;
            var request = new Intervention { Id = "I" + next, Kind = kind, Text = clean, Hints = parsed.Count == 0 ? null : string.Join(", ", parsed), RequirementId = reqId, RequirementText = reqText, FinalReview = finalReview,
                Analysis = analysis, BasedOnRevision = basedOn, Status = InterventionStatus.Queued, RequestedAt = DateTime.UtcNow };
            list.Add(request);
            while (list.Count > MaxInterventions && list.FindIndex(i => i.Status != InterventionStatus.Queued) is var old and >= 0) list.RemoveAt(old);
            return (request, null);
        }
    }

    // A task of a cancelled change leaves the plan; everything about it (report, result, cost) is kept, and its number is never used again.
    public void CancelTask(string id, string changeId)
    {
        if (Get(id) is not { } task) return;
        Delete(id, out _);
        Project.CancelledTasks.Add(new CancelledTask { ChangeId = changeId, At = DateTime.UtcNow, Task = task });
        if (Project.CancelledTasks.Count > MaxTasks) Project.CancelledTasks.RemoveAt(0);
    }

    // Every task something was spent on: the board's, and the ones a cancellation took off the plan.
    public IEnumerable<TaskItem> SpentTasks => tasks.Concat(Project.CancelledTasks.Select(x => x.Task));

    // After a cancellation the project waits for Continue (what it waited for may have been the cancelled work). It is never started here.
    public void StopAfterCancel(string changeId)
    {
        if (Project.Phase is not (ProjectPhase.Execution or ProjectPhase.FinalReview)) return;
        if (Project.Status is ProjectStatus.Stopped or ProjectStatus.Failed or ProjectStatus.NeedsAttention || Project.Status == ProjectStatus.AwaitingApproval && !tasks.Any(t => t.AwaitingAcceptance))
            (Project.Status, Project.Message) = (ProjectStatus.Stopped, $"{changeId} was cancelled. Continue goes on with what remains.");
    }

    // A project that is Completed, or at its final review (rejected or interrupted), goes back to Execution for the corrective work of an approved change: it stops there (Continue runs
    // the tasks, and the final review comes after them). The findings of a rejected final review are kept: they stand until a final review approves.
    public void ReopenForChange(string changeId)
    {
        var completed = Project.Status == ProjectStatus.Completed;
        if (!completed && Project.Phase != ProjectPhase.FinalReview) return;
        if (completed) (Project.CompletedAt, Project.FinalRounds, Project.FinalFeedback) = (null, 0, null);
        (Project.Status, Project.Phase, Project.Message) = (ProjectStatus.Stopped, ProjectPhase.Execution, $"{changeId} was approved: its corrective work is ready. Continue runs it.");
    }

    public IReadOnlyList<Intervention> QueuedInterventions { get { lock (Project.ExtrasGate) return [.. Project.InterventionList.Where(i => i.Status == InterventionStatus.Queued)]; } }

    public void FinishIntervention(string id, InterventionStatus status, string result)
    {
        lock (Project.ExtrasGate)
            if (Project.InterventionList.Find(i => i.Id == id && i.Status == InterventionStatus.Queued) is { } i)
                (i.Status, i.AppliedAt, i.Result) = (status, DateTime.UtcNow, Cut(ExecutionStore.Clean(result), MaxNote));
    }

    // The person authorizes one kind of external action for one task (not inherited by another task or run; it ends with the task).
    public string? Authorize(string taskId, ExternalAction action, string evidence)
    {
        if (Get(taskId) is not { } t) return $"{taskId} does not exist.";
        if (t.State == TaskState.Completed) return $"{taskId} is Completed.";
        if (!Enum.IsDefined(action)) return "Unknown action.";
        lock (Project.ExtrasGate)
        {
            var list = Project.AuthorizationList;
            if (list.Any(a => a.TaskId == taskId && a.Action == action)) return null;
            if (list.Count >= 500) return "Too many authorizations are kept.";
            var next = list.Select(a => int.Parse(a.Id.AsSpan(1))).DefaultIfEmpty(0).Max() + 1;
            list.Add(new Authorization { Id = "X" + next, TaskId = taskId, Action = action, Evidence = Cut(ExecutionStore.Clean(evidence) ?? "", 120)!, At = DateTime.UtcNow });
        }
        // a task blocked only for this is released
        if (t.State == TaskState.Blocked && t.Note is { } note && note.StartsWith(AuthorizationNote, StringComparison.Ordinal) && NeedsAuthorization(t, false).Count == 0)
            (t.State, t.Note, t.UpdatedAt) = (TaskState.Pending, null, DateTime.UtcNow);
        return null;
    }

    // The person asks for another architecture: the approved plan is replaced by a new one the Architect makes against it (the existing "send the plan back"
    // path, so the Project Manager only adds tasks that do not exist yet), and the person approves the result in EVERY mode. Completed work is untouched.
    public string? RequestArchitectureChange(string text)
    {
        if (Project.Phase != ProjectPhase.Execution) return Project.Phase == ProjectPhase.PlanApproval ? "A plan waits for your approval: send it back with your feedback instead."
            : Project.Phase == ProjectPhase.Done ? "The project is completed: a change after completion is not part of this phase." : "There is no approved plan to change yet: Start the project first.";
        if (Project.ArchitectureChange) return "An architecture change is already being planned.";
        var why = ExecutionStore.Clean(text?.Trim());
        if (string.IsNullOrEmpty(why)) return "Say what should change in the architecture.";
        Project.ArchitectureChange = true;
        Project.ArchitectureRequest = Cut(why, MaxInterventionText);
        Project.PreviousArchitecture = Project.Architecture;
        (Project.RejectedPlan, Project.Plan, Project.Architecture, Project.PlanningDone) = (Project.Plan, null, null, false);
        Project.PlanFeedback = Cut("The person asked for an architecture change; the work already completed stays as it is. Change what is needed and keep the rest. The change: " + why, MaxFeedback);
        Project.Phase = ProjectPhase.Architect;
        if (Project.Status == ProjectStatus.AwaitingApproval) (Project.Status, Project.Message) = (ProjectStatus.Stopped, "An architecture change was requested. Continue plans it.");
        return null;
    }

    public const string AuthorizationNote = "Needs your authorization:";
    public IReadOnlyList<(ExternalAction Action, string Evidence)> NeedsAuthorization(TaskItem t, bool observed)
    {
        lock (Project.ExtrasGate) return ExternalActions.Unauthorized(t, Project.AuthorizationList, observed);
    }

    // Back to "no project": the team stays selected, the tasks stay on the board.
    public void ResetProject()
    {
        RemoveProposed();
        var team = (Project.ArchitectId, Project.DeveloperIds);
        Project = new ProjectInfo { Profile = Project.Profile, Approval = Project.Approval, Authorizations = Project.Authorizations, Mode = Project.Mode, ContextTokens = Project.ContextTokens, ContextCeiling = Project.ContextCeiling, CheckpointKeep = Project.CheckpointKeep, StallRounds = Project.StallRounds, CheckpointExcludes = Project.CheckpointExcludes, Browser = Project.Browser, VerifyCommands = Project.VerifyCommands };
        (Project.ArchitectId, Project.DeveloperIds) = team;
    }

    public string? SetMaxReviewRounds(int rounds)
    {
        if (rounds < 1 || rounds > MaxReviewRoundsLimit) return $"The number of review rounds must be between 1 and {MaxReviewRoundsLimit}.";
        MaxReviewRounds = rounds;
        return null;
    }

    // ---- what the task runner does to a task (every step checks the state it starts from) -----------------------------

    private TaskItem InState(string id, params TaskState[] allowed) =>
        Get(id) is { } t && allowed.Contains(t.State) ? t : throw new InvalidOperationException($"{id} is not in a state where that can happen.");

    private static string? Cut(string? text, int max)
    {
        text = ExecutionStore.Clean(text);
        return text is null || text.Length <= max ? text : text[..max] + "\n… (cut)";
    }

    // The agent starts working on the task (also a correction after a review).
    public void Start(string id)
    {
        var t = InState(id, TaskState.Pending, TaskState.InProgress);
        (t.State, t.Note, t.UpdatedAt) = (TaskState.InProgress, null, DateTime.UtcNow);
    }

    // ---- worktree isolation: the extra steps of a task ----

    public void AttachWorktree(string id, string path, string branch)
    {
        var t = InState(id, TaskState.Pending, TaskState.InProgress, TaskState.InReview, TaskState.Blocked);
        if (!GoodPath(path) || !TaskBranchPattern.IsMatch(branch)) throw new InvalidOperationException("Invalid worktree data.");
        (t.Worktree, t.Branch, t.UpdatedAt) = (path, branch, DateTime.UtcNow);
    }

    // The reviewer approved: the task now waits for its merge into the integration branch (it is NOT Completed yet).
    public void ApproveForIntegration(string id)
    {
        var t = InState(id, TaskState.InReview);
        (t.Integration, t.Note, t.ReviewApproved, t.UpdatedAt) = (TaskIntegration.Approved, null, !t.BrowserWaived, DateTime.UtcNow);
    }

    // The merge succeeded: only now is the task Completed.
    public void MarkIntegrated(string id, string? commit)
    {
        var t = InState(id, TaskState.InReview);
        if (t.Integration != TaskIntegration.Approved) throw new InvalidOperationException($"{id} was not approved for integration.");
        (t.State, t.Integration, t.IntegratedCommit, t.Note, t.UpdatedAt) = (TaskState.Completed, TaskIntegration.Merged, commit is not null && CommitPattern.IsMatch(commit) ? commit : null, null, DateTime.UtcNow);
        t.CompletedAt = t.UpdatedAt;
    }

    // The merge conflicted (or could not be done): the task is Blocked; its worktree and branch stay exactly as they are.
    public void MarkConflict(string id, string note)
    {
        var t = InState(id, TaskState.InReview);
        (t.State, t.Integration, t.Note, t.UpdatedAt) = (TaskState.Blocked, TaskIntegration.Conflict, Cut(note, MaxNote), DateTime.UtcNow);
    }

    // A finished task's worktree folder was removed (the branch stays).
    public void DetachWorktree(string id)
    {
        var t = InState(id, TaskState.Completed);
        (t.Worktree, t.UpdatedAt) = (null, DateTime.UtcNow);
    }

    // The agent finished: its result goes to the review.
    public void Submit(string id, string result)
    {
        var t = InState(id, TaskState.InProgress);
        (t.State, t.Result, t.Note, t.UpdatedAt) = (TaskState.InReview, Cut(result, MaxResult) ?? "", null, DateTime.UtcNow);
    }

    public void Approve(string id)
    {
        var t = InState(id, TaskState.InReview);
        (t.State, t.Note, t.ReviewApproved, t.UpdatedAt) = (TaskState.Completed, null, !t.BrowserWaived, DateTime.UtcNow);   // (a task accepted without browser evidence is never Verified)
        t.CompletedAt = t.UpdatedAt;
    }

    // The reviewer sent the task back. It returns to the agent with the feedback, until the round limit: then it is blocked.
    // Returns true when it was blocked.
    public bool Reject(string id, string feedback)
    {
        var t = InState(id, TaskState.InReview);
        t.Rounds++;
        t.ReviewFeedback = Cut(string.IsNullOrWhiteSpace(feedback) ? "The reviewer gave no feedback." : feedback.Trim(), MaxFeedback);
        t.UpdatedAt = DateTime.UtcNow;
        if (t.Rounds >= MaxReviewRounds)
        {
            (t.State, t.Note) = (TaskState.Blocked, $"Sent back {t.Rounds} time(s) by the reviewer: the limit of {MaxReviewRounds} was reached. The last feedback is kept; move the task to Pending to start over.");
            return true;
        }
        t.State = TaskState.InProgress;
        return false;
    }

    // A rejection with the no-progress judgement (ProgressTracker): the same, and when the same failure came back without progress the task is Blocked with why.
    public bool Reject(string id, string feedback, ProgressState? progress, string? stall)
    {
        var blocked = Reject(id, feedback);
        var t = Get(id)!;
        t.Progress = progress;
        if (!blocked && stall is not null) { (t.State, t.Note) = (TaskState.Blocked, Cut(stall, MaxNote)); blocked = true; }
        return blocked;
    }

    // ---- a review that gave no usable answer (the Reviewer's FORMAT failed, not the work): the task is Blocked, but only the review needs to run again ----
    public static readonly string[] ReviewFailureNotes = ["The reviewer did not answer with a valid assessment", "The reviewer did not answer with a valid decision", "The review failed:"];
    public static bool IsReviewFailure(string? note) => note is not null && ReviewFailureNotes.Any(n => note.StartsWith(n, StringComparison.Ordinal));

    // Blocked only because the review could not be read, and the implementation is there: the Developer has nothing to do.
    public IReadOnlyList<TaskItem> ReviewFailed => tasks.Where(t => t.State == TaskState.Blocked && IsReviewFailure(t.Note) && !string.IsNullOrWhiteSpace(t.Result)).ToList();

    // The person asks the Reviewer again: the task is In Review exactly as it was (its result, rounds, evidence and test results are untouched); the Developer is not run.
    public string? ReviewAgain(string id)
    {
        if (Get(id) is not { State: TaskState.Blocked } t || !IsReviewFailure(t.Note)) return $"{id} is not blocked by an unreadable review.";
        if (string.IsNullOrWhiteSpace(t.Result)) return $"{id} has no implementation to review: move it back to Pending.";
        (t.State, t.Note, t.UpdatedAt) = (TaskState.InReview, null, DateTime.UtcNow);
        return null;
    }

    // ---- a Developer that reported "blocked": a real blocker stays; work that only waits for verification can go to it without the Developer ----
    public const string DeveloperBlockedNote = "The developer reported it blocked:";

    // What keeps the reported work from going on to verification, or null: a blocker it names as one of the implementation, or (for a "blocked" report)
    // a required test that failed - as the app observed it in this round, else as reported. Never guessed from the report's free text.
    public static string? StoppingBlocker(TaskItem t, DeveloperReport r)
    {
        if (r.Blockers.Where(b => b.Kind == DevBlocker.Implementation).ToList() is { Count: > 0 } real) return string.Join("; ", real.Select(b => b.Detail));
        if (r.Status != "blocked") return null;
        var round = t.Evidence.Where(e => e.Round == t.Rounds).ToList();
        var failed = t.Tests.FirstOrDefault(x => Contracts.LatestFor(x, round) is { } seen ? seen.ExitCode != 0 : r.Commands.Any(c => c.Command == x.Text && c.Outcome == "failed"));
        return failed is null ? null : $"the required test {failed.Id} ({failed.Text}) failed";
    }

    private bool CanVerify(TaskItem t) => !UseWorktrees && t is { State: TaskState.Blocked, Report.Status: "blocked" } && t.Note?.StartsWith(DeveloperBlockedNote, StringComparison.Ordinal) == true
                                          && StoppingBlocker(t, t.Report) is null && NeedsAuthorization(t, true).Count == 0;

    // Blocked by the Developer's own report with nothing the app knows to be wrong: the person may say the implementation is complete.
    public IReadOnlyList<TaskItem> AwaitingVerification => tasks.Where(CanVerify).ToList();

    // The person sends the reported work to verification: In Review with its report, rounds, observed commands and usage as they are. The Developer is
    // not run, and nothing is verified by this: the browser check and the Reviewer decide.
    public string? VerifyWithoutDeveloper(string id)
    {
        if (Get(id) is not { } t || !CanVerify(t)) return $"{id} cannot be verified as it is: it is not blocked by the Developer's report alone.";
        (t.State, t.Result, t.Note, t.UpdatedAt) = (TaskState.InReview, Cut(Contracts.Render(t.Report!) + "\n\nNote from the Orchestrator: the Developer reported blocked; the owner of the project sent the work to verification as it is. Judge the work itself: approve only what the code, the tests and the browser evidence show.", MaxResult), null, DateTime.UtcNow);
        return null;
    }

    public void Block(string id, string note)
    {
        var t = InState(id, TaskState.Pending, TaskState.InProgress, TaskState.InReview, TaskState.Blocked);
        (t.State, t.Note, t.UpdatedAt) = (TaskState.Blocked, Cut(note, MaxNote), DateTime.UtcNow);
    }

    // The run was stopped before the agent finished: the task is exactly as it was.
    public void Release(string id, TaskState previous)
    {
        var t = InState(id, TaskState.InProgress, TaskState.InReview);
        (t.State, t.UpdatedAt) = (previous, DateTime.UtcNow);
    }

    // ---- all or nothing ------------------------------------------------------------------------------------------------

    // Runs <change>; when it returns an error (or throws) the board is put back exactly as it was.
    public string? Atomically(Func<string?> change)
    {
        var before = ToJson();
        try
        {
            var error = change();
            if (error is not null) Restore(before);
            return error;
        }
        catch
        {
            Restore(before);
            throw;
        }
    }

    // A restore to a checkpoint (CheckpointService): the tasks and the project's progress come from the checkpoint's board JSON (validated like any stored
    // board; a damaged one throws InvalidDataException and changes nothing). What stays as it is NOW: the team, the settings, the execution's id and the
    // money already spent (per phase and per task - spent is spent), and the task numbers (an id is never reused). The project is then Stopped, so that
    // Continue goes on from the restored state.
    public void RestoreFromCheckpoint(string json, string message)
    {
        var old = Parse(json, Workflow, Workspace);
        lock (usageGate)
        {
            var spent = SpentTasks.Where(t => t.Cost is not null).ToDictionary(t => t.Id, t => t.Cost!);
            foreach (var t in old.tasks) if (spent.TryGetValue(t.Id, out var cost)) t.Cost = cost;
            var (now, restored) = (Project, old.Project);
            (restored.ArchitectId, restored.DeveloperIds, restored.Profile, restored.Approval, restored.Interventions, restored.Authorizations, restored.ContextTokens, restored.CheckpointKeep, restored.StallRounds, restored.CheckpointExcludes, restored.PhaseCosts, restored.ExecutionId, restored.Browser, restored.VerifyCommands, restored.ContextCeiling, restored.Repair, restored.RepairState) =
                (now.ArchitectId, now.DeveloperIds, now.Profile, now.Approval, now.Interventions, now.Authorizations, now.ContextTokens, now.CheckpointKeep, now.StallRounds, now.CheckpointExcludes, now.PhaseCosts, now.ExecutionId, now.Browser, now.VerifyCommands, now.ContextCeiling, now.Repair, now.RepairState);
            restored.CancelledTasks = [.. now.CancelledTasks.Where(x => old.tasks.All(t => t.Id != x.Task.Id))];   // (one the restore brings back is on the board again)
            restored.Status = ProjectStatus.Stopped;
            restored.Message = ExecutionStore.Clean(message);
            tasks.Clear();
            tasks.AddRange(old.tasks);
            NextNumber = Math.Max(NextNumber, old.NextNumber);
            Project = restored;
        }
    }

    private void Restore(string json)
    {
        var old = Parse(json, Workflow, Workspace);
        tasks.Clear();
        tasks.AddRange(old.tasks);
        (NextNumber, ReviewerAgentId, MaxReviewRounds, Project) = (old.NextNumber, old.ReviewerAgentId, old.MaxReviewRounds, old.Project);
        (UseWorktrees, ParallelTasks, IntegrationBranch, IntegrationPath, BaseBranch, BaseCommit, ExecutionId) = (old.UseWorktrees, old.ParallelTasks, old.IntegrationBranch, old.IntegrationPath, old.BaseBranch, old.BaseCommit, old.ExecutionId);
    }

    // ---- the contract fields of a task (Phase 2): a stored file is untrusted, so they are checked like the contracts' own limits ----

    private static readonly Regex RequirementRef = new(@"\AR[1-9][0-9]{0,5}\z"), ComponentRef = new(@"\AC[1-9][0-9]{0,5}\z"),
        CriterionId = new(@"\AAC[1-9][0-9]{0,2}\z"), TestId = new(@"\AT[1-9][0-9]{0,2}\z");
    private static readonly string[] Risks = ["low", "medium", "high"], Outcomes = ["passed", "failed", "not-run"];
    public const int MaxEvidence = 200;

    private static string? ContractProblem(TaskItem t)
    {
        (t.CriteriaIds, t.Tests, t.Requirements, t.Components, t.Files, t.Deliverables, t.Evidence, t.TestResults) =
            (t.CriteriaIds ?? [], t.Tests ?? [], t.Requirements ?? [], t.Components ?? [], t.Files ?? [], t.Deliverables ?? [], t.Evidence ?? [], t.TestResults ?? []);
        if (t.Requirements.Count > Contracts.MaxList || t.Requirements.Any(r => r is null || !RequirementRef.IsMatch(r))) return "requirements";
        if (t.Components.Count > Contracts.MaxList || t.Components.Any(c => c is null || !ComponentRef.IsMatch(c))) return "components";
        if (t.Files.Count > Contracts.MaxTaskList || t.Files.Any(f => f is null || Contracts.PathProblem(f) is not null)) return "files";
        if (t.Deliverables.Count > Contracts.MaxTaskList || t.Deliverables.Any(d => d is null || d.Length > Contracts.MaxName)) return "deliverables";
        if (t.Risk is not null && !Risks.Contains(t.Risk)) return "risk";
        if (t.Tests.Count > Contracts.MaxTaskList || t.Tests.Any(x => x is null || x.Id is null || !TestId.IsMatch(x.Id) || string.IsNullOrWhiteSpace(x.Text) || x.Text.Length > Contracts.MaxName)
            || t.Tests.Select(x => x.Id).Distinct().Count() != t.Tests.Count) return "tests";
        if (t.Evidence.Count > MaxEvidence || t.Evidence.Any(e => e is null || e.Command is null || e.Command.Length > 4000 || e.Role is null || e.Role.Length > 20 || e.Round is < 0 or > 1000)) return "evidence";
        if (t.Progress is { } progress && !ProgressTracker.Valid(progress)) return "progress";
        if (t.TestResults.Count > Contracts.MaxTaskList || t.TestResults.Any(r => r is null || r.Id is null || !TestId.IsMatch(r.Id) || r.Text is null || r.Text.Length > Contracts.MaxName
            || !Outcomes.Contains(r.Reported) || (r.ObservedCommand?.Length ?? 0) > 4000)) return "test results";
        if (t.Report is not null && Contracts.CheckStored(t.Report) is not null) return "report";
        return null;
    }

    // AC1..n when the IDs are missing (a board of the previous version) or do not fit the criteria (damaged): fresh IDs, never a guess.
    private static void NormalizeCriteriaIds(TaskItem t)
    {
        var ids = t.CriteriaIds;
        var fits = ids.Count == t.AcceptanceCriteria.Count && ids.All(i => i is not null && CriterionId.IsMatch(i)) && ids.Distinct().Count() == ids.Count;
        var highest = fits && ids.Count > 0 ? ids.Max(i => int.Parse(i[2..])) : 0;
        if (!fits)
        {
            t.CriteriaIds = [.. t.AcceptanceCriteria.Select((_, i) => $"AC{i + 1}")];
            highest = t.AcceptanceCriteria.Count;
        }
        t.NextCheck = Math.Clamp(Math.Max(t.NextCheck, highest + 1), 1, 1000);
    }

    private static void Apply(TaskItem t, TaskInput i) =>
        (t.Title, t.Description, t.Priority, t.AcceptanceCriteria, t.Dependencies, t.AssignedAgentId, t.State, t.Complexity) =
        (i.Title, i.Description, i.Priority, [.. i.AcceptanceCriteria], [.. i.Dependencies], i.AgentId, i.State, i.Complexity);

    // ---- token economy ----

    private readonly object usageGate = new();

    // Adds a finished agent run to its task (when it belongs to one) and, while a project runs, to its phase. Thread-safe (parallel tasks).
    // anyStatus: also when the project is not running (the runs that a restart found interrupted are accounted for once, when they are restored).
    public void AddStepUsage(StepRecord s, bool anyStatus = false)
    {
        if (s.Type != "agent") return;
        lock (usageGate)
        {
            if (s.TaskId is { } id && Get(id) is { } t) (t.Cost ??= new TaskCost()).Add(s);
            if ((anyStatus || Project.Status == ProjectStatus.Running) && s.TaskPhase is { } phase && ProjectPhaseNames.Contains(phase))
            {
                if (!Project.PhaseCosts.TryGetValue(phase, out var cost)) Project.PhaseCosts[phase] = cost = new TaskCost();
                cost.Add(s);
            }
        }
    }

    // The project's estimated credits so far and the runs whose cost is not known (every phase).
    public (double Credits, int Unpriced) CostTotals()
    {
        lock (usageGate) return (Project.PhaseCosts.Values.Sum(c => c.Credits), Project.PhaseCosts.Values.Sum(c => c.Unpriced));
    }

    // Automatic repair: saving it IS the authorization, from now on (rounds and spending are counted again). null or not enabled: off.
    public string? SetRepair(RepairPolicy? policy)
    {
        if (Project.Status == ProjectStatus.Running) return "The project is running: stop it to change the repair settings.";
        if (policy is { Enabled: true })
        {
            if (policy.Problem is { } bad) return bad;
            if (Project.VerifyCommands.Count == 0) return "Automatic repair needs verification commands: save the project's build and test commands first (Verification).";
            if (EffectiveMode != ProjectMode.Waterfall) return "Automatic repair is available for Waterfall projects.";
        }
        Project.Repair = policy;
        // a round that is under way goes on and is counted from now
        var open = Project.RepairState?.Rounds.LastOrDefault(r => r.Open);
        if (open is not null) (open.CreditsAtStart, open.UnpricedAtStart) = CostTotals();
        Project.RepairState = open is null ? null : new RepairState { Rounds = [open] };
        foreach (var issue in Project.Issues.Where(i => i.Blocks)) issue.Attempts = 0;
        return null;
    }

    // One more repair round, on top of the ones already used (the credit limit stays as it was saved).
    public string? AddRepairRound()
    {
        if (Project.Status == ProjectStatus.Running) return "The project is running: stop it first.";
        if (Project.Repair is not { Enabled: true } policy) return "Automatic repair is off.";
        var used = Project.RepairState?.Rounds.Count ?? 0;
        var rounds = Math.Max(policy.MaxRounds, used) + 1;
        if (rounds > RepairPolicy.MaxRoundsLimit) return $"At most {RepairPolicy.MaxRoundsLimit} rounds: save the repair settings again to start a new count.";
        policy.MaxRounds = rounds;
        if (Project.RepairState is { } state) (state.Reason, state.Text) = (null, null);
        return null;
    }

    public static readonly string[] ProjectPhaseNames = ["architect", "plan", "implement", "review", "final-review"];

    // Everything the tasks spent (every run: retries, corrections and reviews, also of tasks that were never verified) per task the Reviewer
    // approved (A4): the app's estimate of the prompts it sent and the tokens Codex reported, side by side. null while none is verified.
    public sealed record VerifiedCost(int Verified, double EstimatedPrompt, double Input, double Cached, double Output, double Runs, double Credits);

    public VerifiedCost? PerVerifiedTask()
    {
        var verified = tasks.Count(t => t.State == TaskState.Completed && t.ReviewApproved);
        if (verified == 0) return null;
        var costs = SpentTasks.Select(t => t.Cost).OfType<TaskCost>().ToList();
        double Per(Func<TaskCost, double> f) => costs.Sum(f) / verified;
        return new(verified, Per(c => c.EstimatedPrompt), Per(c => c.Input), Per(c => c.Cached), Per(c => c.Output), Per(c => c.Runs), Per(c => c.Credits));
    }

    // The project's context budget in estimated tokens (null: the profile's own). Returns why it is refused, or null.
    // The most the context budget may grow to for a task whose essentials need more (null: it does not grow).
    public string? SetContextCeiling(int? tokens)
    {
        if (tokens is { } t && (t < ContextBudget.MinTokens || t > ContextBudget.MaxTokens)) return $"The maximum context budget is {ContextBudget.MinTokens:N0} to {ContextBudget.MaxTokens:N0} estimated tokens (or empty: it does not grow).";
        Project.ContextCeiling = tokens;
        return null;
    }

    public string? SetContextTokens(int? tokens)
    {
        if (tokens is { } t && (t < ContextBudget.MinTokens || t > ContextBudget.MaxTokens)) return "The context budget is 500 to 50,000 estimated tokens (or empty for the profile's own).";
        Project.ContextTokens = tokens;
        return null;
    }

    // Checkpoints kept (5 to 100), the no-progress limit (0 = off, or 2 to 5) and the person's extra exclude patterns. Each returns why it is refused, or null.
    public int CheckpointKeepEffective => Project.CheckpointKeep ?? CheckpointStore.DefaultKeep;
    public int StallRoundsEffective => Project.StallRounds ?? 2;

    public string? SetCheckpointKeep(int? keep)
    {
        if (keep is { } k && (k < CheckpointStore.MinKeep || k > CheckpointStore.MaxKeep)) return $"Checkpoints kept: {CheckpointStore.MinKeep} to {CheckpointStore.MaxKeep} (or empty for {CheckpointStore.DefaultKeep}).";
        Project.CheckpointKeep = keep;
        return null;
    }

    // The verification commands the person authorized (one per line, "build: ..." or "test: ..."; empty: the app runs nothing). Saving them IS the authorization.
    public string? SetVerifyCommands(string? text)
    {
        var (commands, error) = global::VerifyCommands.Parse(text);
        if (error is not null) return error;
        Project.VerifyCommands = [.. commands];
        return null;
    }

    // also after an approval that left issues open: it may not have said anything about them
    public bool CanRepeatFinalReview => Project.FinalVerdict == "rejected" || Project.FinalVerdict == "approved" && IssueRegistry.Blocking(this).Count > 0;

    // The latest final review rejected the application and named what is wrong, and none of it (nor anything else) is open any more: the person answered it.
    // The same code is then not reviewed again to say so: Continue closes the project. A rejection that names no finding is never answered this way.
    // (A recovered review is older than FinalAt: its findings are the ones the recovery listed.)
    public bool FinalFindingsAnswered => Project.FinalVerdict == "rejected" && Project.FinalKey is { } key && IssueRegistry.Blocking(this).Count == 0
        && Project.Issues.Any(i => i.Source == Issue.Review && (key.StartsWith(RepairRecovery.Reviewed, StringComparison.Ordinal) || i.Sightings.Any(s => s.At >= Project.FinalAt)));

    // The person asks for the final review again although the code and the evidence have not changed.
    public string? RepeatFinalReview()
    {
        if (Project.Status == ProjectStatus.Running) return "The project is running.";
        (Project.FinalKey, Project.FinalVerdict) = (null, null);
        return null;
    }

    // Browser Testing settings (null turns them off). Validated; the project's own state is not touched.
    public string? SetBrowser(BrowserSettings? settings)
    {
        if (settings?.Validate() is { } problem) return problem;
        Project.Browser = settings;
        return null;
    }

    public string? SetStallRounds(int? rounds)
    {
        if (rounds is { } r && r != 0 && (r < 2 || r > 5)) return "The no-progress limit is 0 (off) or 2 to 5 identical failures in a row (or empty for 2).";
        Project.StallRounds = rounds;
        return null;
    }

    public string? SetCheckpointExcludes(IEnumerable<string>? patterns)
    {
        var list = (patterns ?? []).Select(p => p?.Trim() ?? "").Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (CheckpointPolicy.ValidateUser(list) is { } why) return why;
        Project.CheckpointExcludes = list;
        return null;
    }

    public void SetProfile(ExecutionProfile profile)
    {
        if (!Enum.IsDefined(profile)) throw new InvalidOperationException("Unknown profile.");
        Project.Profile = profile;
    }

    // Economy: the task's own review is left to the final review. With worktrees it is still merged (it waits for that); without, it is Completed.
    public void DeferReview(string id, bool integrate)
    {
        var t = InState(id, TaskState.InReview);
        t.ReviewDeferred = true;
        if (integrate) (t.Integration, t.Note) = (TaskIntegration.Approved, null);
        else (t.State, t.Note) = (TaskState.Completed, null);
        t.UpdatedAt = DateTime.UtcNow;
        if (t.State == TaskState.Completed) t.CompletedAt = t.UpdatedAt;
    }

    // ---- file ----------------------------------------------------------------------------------------------------------

    private sealed class BoardFile
    {
        public int Version { get; set; } = 1;
        public string? Workflow { get; set; }
        public string? Workspace { get; set; }
        public int NextNumber { get; set; } = 1;
        public string? ReviewerAgentId { get; set; }
        public int MaxReviewRounds { get; set; } = DefaultReviewRounds;
        public bool UseWorktrees { get; set; }
        public int ParallelTasks { get; set; } = MaxParallelTasks;
        public string? IntegrationBranch { get; set; }
        public string? IntegrationPath { get; set; }
        public string? BaseBranch { get; set; }
        public string? BaseCommit { get; set; }
        public ProjectInfo? Project { get; set; }
        public string? ExecutionId { get; set; }
        public List<TaskItem>? Tasks { get; set; }
    }

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };

    public string ToJson() { lock (usageGate) return ToJsonLocked(); }   // the costs may be updated by parallel tasks meanwhile

    private string ToJsonLocked() => JsonSerializer.Serialize(new BoardFile { Workflow = Workflow, Workspace = Workspace, NextNumber = NextNumber, ReviewerAgentId = ReviewerAgentId, MaxReviewRounds = MaxReviewRounds,
        UseWorktrees = UseWorktrees, ParallelTasks = ParallelTasks, IntegrationBranch = IntegrationBranch, IntegrationPath = IntegrationPath, BaseBranch = BaseBranch, BaseCommit = BaseCommit, Project = Project, ExecutionId = ExecutionId, Tasks = tasks }, WriteOptions);

    // Reads and VALIDATES a stored board (untrusted input): it must belong to this workflow + workspace, and every task and
    // dependency must be valid, without circles. Throws InvalidDataException with a readable reason.
    public static TaskBoard Parse(string json, string workflow, string? workspace)
    {
        BoardFile file;
        try
        {
            file = JsonSerializer.Deserialize<BoardFile>(json, ReadOptions) ?? throw new InvalidDataException("the file is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"the file is not valid JSON ({ex.Message}).");
        }
        static InvalidDataException Bad(string m) => new(m);
        if (file.Version != 1) throw Bad($"unsupported version {file.Version}.");
        if (file.Workflow != workflow || !string.Equals(file.Workspace, workspace, StringComparison.OrdinalIgnoreCase))
            throw Bad("it belongs to another workflow or workspace.");
        var list = file.Tasks ?? [];
        if (list.Count > MaxTasks) throw Bad($"more than {MaxTasks} tasks.");

        var ids = new HashSet<string>();
        var highest = 0;
        foreach (var t in list)
        {
            if (t is null || t.Id is null || !TaskIdPattern.IsMatch(t.Id) || !ids.Add(t.Id)) throw Bad("task ids must be valid and unique.");
            highest = Math.Max(highest, int.Parse(t.Id[5..]));
            t.Description ??= "";
            t.AcceptanceCriteria ??= [];
            t.Dependencies ??= [];
            if (t.Title is null || t.AcceptanceCriteria.Any(c => c is null) || t.Dependencies.Any(d => d is null)) throw Bad($"{t.Id} is incomplete.");
            var shape = ValidateShape(new TaskInput(t.Title, t.Description, t.Priority, t.AcceptanceCriteria, t.Dependencies, t.AssignedAgentId, t.State), MaxLongDescription);
            if (shape is not null) throw Bad($"{t.Id}: {shape}");
            if (t.Dependencies.Distinct().Count() != t.Dependencies.Count) throw Bad($"{t.Id} lists a dependency twice.");
            (t.BrowserStatuses, t.ExpectedStatuses) = (t.BrowserStatuses ?? [], t.ExpectedStatuses ?? []);
            if (t.BrowserStatuses.Count > MaxStatuses || t.ExpectedStatuses.Count > MaxStatuses || t.BrowserStatuses.Concat(t.ExpectedStatuses).Any(x => x is null || x.Length > 400)) throw Bad($"{t.Id} has invalid browser data.");
            t.PersonFeedback ??= [];
            if (t.PersonFeedback.Count > MaxPersonFeedback || t.PersonFeedback.Any(f => f is null || f.Length > MaxPersonFeedbackText + 100)) throw Bad($"{t.Id} has invalid instructions.");
            if (t.Rounds is < 0 or > 1000 || (t.ReviewFeedback?.Length ?? 0) > MaxFeedback + 20 || (t.Result?.Length ?? 0) > MaxResult + 20 || (t.Note?.Length ?? 0) > MaxNote + 20 || (t.BrowserHold?.Length ?? 0) > MaxNote + 20 || (t.BrowserNote?.Length ?? 0) > 600)
                throw Bad($"{t.Id} has invalid work data.");
            if (!Enum.IsDefined(t.Integration) || (t.Worktree is not null && !GoodPath(t.Worktree)) || (t.Branch is not null && !TaskBranchPattern.IsMatch(t.Branch)) || (t.IntegratedCommit is not null && !CommitPattern.IsMatch(t.IntegratedCommit)))
                throw Bad($"{t.Id} has invalid worktree data.");
            if (!Enum.IsDefined(t.Complexity) || (t.Cost is not null && !t.Cost.Valid)) throw Bad($"{t.Id} has invalid usage data.");
            if (ContractProblem(t) is { } contract) throw Bad($"{t.Id} has invalid contract data: {contract}");
            NormalizeCriteriaIds(t);
        }
        if (file.NextNumber < 1 || file.NextNumber > 999_999 || file.NextNumber <= highest) throw Bad("the next task number is invalid.");

        if (file.ReviewerAgentId is not null && !AgentIdPattern.IsMatch(file.ReviewerAgentId)) throw Bad("the reviewer is not a valid agent id.");
        if (file.MaxReviewRounds is < 1 or > MaxReviewRoundsLimit) throw Bad("the number of review rounds is invalid.");
        if (file.ReviewerAgentId is not null && list.Any(t => t.AssignedAgentId == file.ReviewerAgentId)) throw Bad("the reviewer is also assigned a task.");
        if (file.ParallelTasks is < 1 or > MaxParallelTasks) throw Bad("the number of parallel tasks is invalid.");
        if ((file.IntegrationBranch is not null && !IntegrationBranchPattern.IsMatch(file.IntegrationBranch)) || (file.IntegrationPath is not null && !GoodPath(file.IntegrationPath))
            || (file.BaseCommit is not null && !CommitPattern.IsMatch(file.BaseCommit)) || (file.BaseBranch is not null && !BaseBranchPattern.IsMatch(file.BaseBranch)))
            throw Bad("the integration data is invalid.");
        var project = file.Project ?? new ProjectInfo();
        if (!Enum.IsDefined(project.Status) || !Enum.IsDefined(project.Phase) || project.FinalRounds is < 0 or > 10 || (project.Plan?.Length ?? 0) > MaxPlanText + 20 || (project.Architecture?.Length ?? 0) > MaxPlanText || (project.FinalFeedback?.Length ?? 0) > MaxFeedback + 20
            || (project.Message?.Length ?? 0) > MaxNote + 20 || (project.ArchitectId is not null && !AgentIdPattern.IsMatch(project.ArchitectId)) || (project.TargetBranch is not null && !BaseBranchPattern.IsMatch(project.TargetBranch))
            || (project.TargetCommit is not null && !CommitPattern.IsMatch(project.TargetCommit)) || (project.ExecutionId is not null && ExecutionStore.ValidateId(project.ExecutionId) is not null) || (project.IntegratedCommit is not null && !CommitPattern.IsMatch(project.IntegratedCommit)))
            throw Bad("the project data is invalid.");
        if ((project.Mode is { } mode && !Enum.IsDefined(mode)) || project.PlanRejections is < 0 or > 10 || (project.PlanFeedback?.Length ?? 0) > MaxFeedback + 20 || (project.RejectedPlan?.Length ?? 0) > MaxPlanText + 20)
            throw Bad("the project's plan approval data is invalid.");
        (project.Deferred, project.FinalRequirements) = (project.Deferred ?? [], project.FinalRequirements ?? []);
        if (project.Deferred.Count > Contracts.MaxList || project.Deferred.Any(d => d is null || d.Requirement is null || !RequirementRef.IsMatch(d.Requirement) || string.IsNullOrWhiteSpace(d.Reason) || d.Reason.Length > Contracts.MaxName)
            || project.FinalRequirements.Count > Contracts.MaxList || project.FinalRequirements.Any(r => r is null || !RequirementRef.IsMatch(r)))
            throw Bad("the project's deferred or final-review requirements are invalid.");
        project.DeveloperIds ??= [];
        project.PhaseCosts ??= [];
        project.CancelledTasks ??= [];
        if (project.CancelledTasks.Count > MaxTasks || project.CancelledTasks.Any(x => x?.Task is not { Id: not null, Title: not null } t || x.ChangeId is null || !System.Text.RegularExpressions.Regex.IsMatch(x.ChangeId, @"\ACH[1-9]\d{0,5}\z")
                || !TaskIdPattern.IsMatch(t.Id) || !ids.Add(t.Id) || int.Parse(t.Id[5..]) >= file.NextNumber || (t.Cost is not null && !t.Cost.Valid) || (t.Description?.Length ?? 0) > MaxLongDescription + 20 || (t.Result?.Length ?? 0) > MaxResult + 20))
            throw Bad("the cancelled tasks are invalid.");
        project.CheckpointExcludes ??= [];
        if (project.ExternalNotice is { } notice && (notice.Length > 2000 || notice.Any(c => char.IsControl(c) && c != '\n'))) throw Bad("the notice about outside changes is invalid.");
        if (!Enum.IsDefined(project.Approval) || (project.PlanApprovedBy?.Length ?? 0) > 100 || (project.ArchitectureRequest?.Length ?? 0) > MaxInterventionText + 20 || (project.PreviousArchitecture?.Length ?? 0) > MaxPlanText + 20)
            throw Bad("the project's approval data is invalid.");
        {
            var interventions = project.Interventions; var authorizations = project.Authorizations;
            if (interventions.Count > MaxInterventions + 50 || interventions.Any(i => i is null || i.Id is null || !System.Text.RegularExpressions.Regex.IsMatch(i.Id, @"^I[1-9]\d{0,5}$") || !Enum.IsDefined(i.Kind) || !Enum.IsDefined(i.Status)
                    || (i.Text?.Length ?? 0) > (i.Kind is InterventionKind.Bug or InterventionKind.Change ? MaxChangeText : MaxInterventionText) + 20 || (i.Result?.Length ?? 0) > MaxNote + 20 || (i.Target?.Length ?? 0) > 100 || (i.Op?.Length ?? 0) > 20) || interventions.Select(i => i.Id).Distinct().Count() != interventions.Count)
                throw Bad("the interventions are invalid.");
            if (authorizations.Count > 500 || authorizations.Any(a => a is null || a.Id is null || !System.Text.RegularExpressions.Regex.IsMatch(a.Id, @"^X[1-9]\d{0,5}$") || !Enum.IsDefined(a.Action) || a.TaskId is null || !System.Text.RegularExpressions.Regex.IsMatch(a.TaskId, @"^task-[1-9]\d{0,5}$") || (a.Evidence?.Length ?? 0) > 200))
                throw Bad("the authorizations are invalid.");
            project.Interventions = [.. interventions.Select(i => { i.Text ??= ""; return i; })];
            if (interventions.Any(i => (i.Hints?.Length ?? 0) > ChangeHints.MaxLength + 20 || (i.RequirementId?.Length ?? 0) > 10 || (i.RequirementText?.Length ?? 0) > MaxInterventionText + 20 || i.Analysis is { } a && !a.Valid())) throw Bad("the interventions are invalid.");
            var changes = project.Changes;
            if (changes.Count > ChangeFlow.MaxChanges + 20 || changes.Any(c => !ChangeFlow.Valid(c)) || changes.Select(c => c.Id).Distinct().Count() != changes.Count) throw Bad("the bug reports and change requests are invalid.");
        }
        if (project.CheckpointKeep is { } keep && (keep < CheckpointStore.MinKeep || keep > CheckpointStore.MaxKeep)) throw Bad("the number of checkpoints kept is invalid.");
        if (project.StallRounds is { } stall && stall != 0 && (stall < 2 || stall > 5)) throw Bad("the no-progress limit is invalid.");
        if (project.Browser is { } browser && browser.Validate() is { } browserProblem) throw Bad("the browser testing settings are invalid: " + browserProblem);
        {
            var registry = project.Issues;
            if (registry.Count > IssueRegistry.MaxIssues || registry.Any(i => !IssueRegistry.Valid(i)) || registry.Select(i => i.Id).Distinct().Count() != registry.Count) throw Bad("the issue registry is invalid.");
        }
        if (list.Any(t => t.ActualFiles is { } actual && (actual.Count > 200 || actual.Any(f => f is null || f.Length > 260)))) throw Bad("a task's changed files are invalid.");
        if (project.Repair is { Enabled: true, Problem: not null }) throw Bad("the project's repair settings are invalid.");
        if (project.RepairState is { } repairState && !RepairState.Valid(repairState)) throw Bad("the project's repair rounds are invalid.");
        project.VerifyCommands ??= [];
        if (project.VerifyCommands.Count > global::VerifyCommands.MaxCommands || project.VerifyCommands.Any(c => global::VerifyCommands.Problem(c) is not null)
            || (project.FinalKey?.Length ?? 0) > 200 || (project.FinalVerdict?.Length ?? 0) > 20) throw Bad("the verification settings are invalid.");
        if (CheckpointPolicy.ValidateUser(project.CheckpointExcludes) is not null) throw Bad("the checkpoint exclude patterns are invalid.");
        if (project.ContextTokens is { } budget && (budget < ContextBudget.MinTokens || budget > ContextBudget.MaxTokens)) throw Bad("the project's context budget is invalid.");
        if (project.ContextCeiling is { } ceiling && (ceiling < ContextBudget.MinTokens || ceiling > ContextBudget.MaxTokens)) throw Bad("the project's maximum context budget is invalid.");
        if (!Enum.IsDefined(project.Profile) || project.PhaseCosts.Count > ProjectPhaseNames.Length || project.PhaseCosts.Any(kv => !ProjectPhaseNames.Contains(kv.Key) || kv.Value is null || !kv.Value.Valid))
            throw Bad("the project's profile or costs are invalid.");
        if (project.DeveloperIds.Count > MaxDevelopers || project.DeveloperIds.Any(d => d is null || !AgentIdPattern.IsMatch(d)) || project.DeveloperIds.Distinct().Count() != project.DeveloperIds.Count) throw Bad("the project's developers are invalid.");
        if (file.ExecutionId is not null && ExecutionStore.ValidateId(file.ExecutionId) is not null) throw Bad("the execution id is invalid.");
        var board = new TaskBoard(workflow, workspace)
        {
            ExecutionId = file.ExecutionId,
            Project = project,
            NextNumber = file.NextNumber, ReviewerAgentId = file.ReviewerAgentId, MaxReviewRounds = file.MaxReviewRounds,
            UseWorktrees = file.UseWorktrees, ParallelTasks = file.ParallelTasks, IntegrationBranch = file.IntegrationBranch, IntegrationPath = file.IntegrationPath, BaseBranch = file.BaseBranch, BaseCommit = file.BaseCommit,
        };
        board.tasks.AddRange(list);
        foreach (var t in list)
        {
            foreach (var dep in t.Dependencies)
                if (!ids.Contains(dep)) throw Bad($"{t.Id} depends on {dep}, which does not exist.");
            if (board.FindCycle(t.Id, t.Dependencies) is { } cycle) throw Bad(cycle);
        }
        return board;
    }
}

// The stored task boards: JSON files in a folder that belongs to the app (outside every Project Workspace).
public static class TaskStore
{
    // AIORCHESTRATOR_TASKS overrides the folder (used by the tests).
    public static string Directory { get; } = Path.GetFullPath(
        Environment.GetEnvironmentVariable("AIORCHESTRATOR_TASKS")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIOrchestrator", "tasks"));

    private const long MaxFileBytes = 2_000_000;
    private static readonly object gate = new();

    private static string FolderOf(string workflow)
    {
        if (WorkflowStore.ValidateName(workflow) is { } error) throw new ArgumentException(error);
        var folder = Path.GetFullPath(Path.Combine(Directory, workflow));
        if (Path.GetDirectoryName(folder) != Directory) throw new ArgumentException("Invalid workflow name."); // never leave the folder
        return folder;
    }

    // One board per workspace: the file name is a hash of the canonical path (case-insensitive, like Windows), so no path
    // text is ever used as a file name.
    public static string KeyOf(string? workspace) =>
        workspace is null ? "no-workspace"
        : "ws-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(workspace.ToLowerInvariant())))[..16].ToLowerInvariant();

    private static string PathOf(string workflow, string? workspace) => Path.Combine(FolderOf(workflow), KeyOf(workspace) + ".json");

    // The saved board (an empty one when there is none). A damaged file throws InvalidDataException; it is never overwritten here.
    public static TaskBoard Load(string workflow, string? workspace)
    {
        lock (gate)
        {
            var path = PathOf(workflow, workspace);
            if (!File.Exists(path)) return new TaskBoard(workflow, workspace);
            try
            {
                if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException("the file is too large.");
                var board = TaskBoard.Parse(File.ReadAllText(path, Encoding.UTF8), workflow, workspace);
                // a project that was "Running" when the application ended is not running any more: it can be continued
                if (board.Project.Status == ProjectStatus.Running) (board.Project.Status, board.Project.Message) = (ProjectStatus.Stopped, "The application was closed while the project was running.");
                return board;
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException($"The task board of '{workflow}' is damaged ({ex.Message.TrimEnd('.')}). Fix or delete its file in {Directory}.");
            }
        }
    }

    // The board whose tasks an execution ran (the Execution History's task titles and iterations). Only reads; null when there is none.
    public static TaskBoard? FindByExecution(string workflow, string executionId)
    {
        lock (gate)
        {
            FileInfo[] files;
            try
            {
                var folder = new DirectoryInfo(FolderOf(workflow));
                if (!folder.Exists) return null;
                files = folder.GetFiles("*.json");
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
            foreach (var file in files)
            {
                try
                {
                    if (file.Length > MaxFileBytes) continue;
                    var json = File.ReadAllText(file.FullName, Encoding.UTF8);
                    if (!json.Contains(executionId, StringComparison.Ordinal)) continue;
                    string? workspace = null;
                    using (var doc = JsonDocument.Parse(json))
                        foreach (var p in doc.RootElement.EnumerateObject())
                            if (p.Name.Equals("workspace", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.String) workspace = p.Value.GetString();
                    var board = TaskBoard.Parse(json, workflow, workspace);
                    if (board.ExecutionId == executionId || board.Project.ExecutionId == executionId) return board;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException) { }
            }
            return null;
        }
    }

    // Saves the whole board atomically (a failed save never leaves half a file). A board larger than Load accepts is never written: the save is
    // refused (IOException) and the board saved before stays as it was - a project run stops there with this message.
    public static void Save(TaskBoard board)
    {
        lock (gate)
        {
            var path = PathOf(board.Workflow, board.Workspace);
            var json = board.ToJson();
            var bytes = System.Text.Encoding.UTF8.GetByteCount(json);
            if (bytes > MaxFileBytes)
                throw new IOException($"The task board is too large to save ({bytes:N0} bytes, at most {MaxFileBytes:N0}): it was not saved, and the board saved before is kept. Delete finished tasks to make room.");
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.WriteAllText(path, json);
        }
    }

    // All the boards of a workflow (when the workflow is deleted or replaced by another one).
    public static void DeleteWorkflow(string workflow)
    {
        lock (gate)
        {
            var folder = FolderOf(workflow);
            CheckpointStore.DeleteFolder(folder);   // (a shadow repository inside has read-only files)
        }
    }

    // Every board of the workflow: tasks assigned to an agent that no longer exists become unassigned. A damaged board is left alone.
    public static void UnassignMissingAgents(string workflow, IEnumerable<string> existingAgents)
    {
        lock (gate)
        {
            var folder = FolderOf(workflow);
            if (!System.IO.Directory.Exists(folder)) return;
            var agents = existingAgents.ToHashSet();
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json"))
            {
                try
                {
                    if (file.Length > MaxFileBytes) continue;
                    var json = File.ReadAllText(file.FullName, Encoding.UTF8);
                    using var doc = JsonDocument.Parse(json);
                    var workspace = doc.RootElement.TryGetProperty("workspace", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null;
                    var board = TaskBoard.Parse(json, workflow, workspace);
                    if (board.UnassignMissingAgents(agents) > 0) Save(board);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException) { }
            }
        }
    }

    // The number of tasks stored for a workflow (for the delete confirmation).
    public static int CountTasks(string workflow)
    {
        var folder = FolderOf(workflow);
        if (!System.IO.Directory.Exists(folder)) return 0;
        var total = 0;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json"))
        {
            try
            {
                if (file.Length > MaxFileBytes) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(file.FullName, Encoding.UTF8));
                if (doc.RootElement.TryGetProperty("tasks", out var t) && t.ValueKind == JsonValueKind.Array) total += t.GetArrayLength();
            }
            catch (Exception ex) when (ex is JsonException or IOException) { }
        }
        return total;
    }
}
