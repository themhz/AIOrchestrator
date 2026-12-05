# Waterfall Project with Plan Approval — Implementation Plan (Part 1)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Projects stop for the person's approval of the plan before any task reaches the backlog, can run as a waterfall (one task at a time, in the folder, no Git), every running agent node shows its last 5 activity events, and the Task Board always shows the loaded workflow's board.

**Architecture:** Proposed tasks live on the board in a new `TaskState.Proposed` (hidden from the board's columns) until approval turns them into `Pending`. `ProjectDirector` gets a `PlanApproval` phase that ends the run with `ProjectStatus.AwaitingApproval`; approve / reject start a new run of the same execution, like Continue. Waterfall is a `ProjectMode` on `ProjectInfo`; it runs `TaskRunner` in its existing sequential (non-worktree) mode with a `Waterfall` option (id order, stop at the first Blocked task, every task reviewed) and does a read-only final review in the workspace.

**Tech Stack:** .NET 10, Blazor Server (`Components/Pages/Home.*`), console-style unit tests (`tests/unit/*/Program.cs`, `Check(bool, string)`), browser e2e with the fake Codex (`tests/e2e/*.mjs`, `tests/fake-codex`).

**Spec:** `docs/superpowers/specs/2026-12-05-waterfall-project-design.md` (Part 1 only; Part 2 is planned separately).

## Global Constraints

- Close the running AI Orchestrator app before building: `dotnet run` locks `bin/Debug/.../AIOrchestrator.exe`.
- Run only the new and related suites (user preference), never the full ~40 min e2e regression. Unit: `dotnet run --project tests/unit/<X>.Tests`. E2E: `.\tests\e2e\run-e2e.ps1 -Test <suite> -Build` (first one with `-Build`, the rest without).
- Waterfall needs **no Git**: no branches, commits, worktrees, integration branch or merge approval, even when the folder is a repository.
- No task reaches `Pending` without the person's approval, in either mode.
- After approval a waterfall project never adds tasks (also not after a rejected final review).
- Plan rejections: the Architect re-plans at most **3** times (`MaxPlanRejections = 3`); a 4th rejection ends the project as Needs attention.
- Visible log: the last **5** events, one line each, newest last.
- Everything stored goes through `ExecutionStore.Clean` (redaction), like the existing board data.
- Existing behaviour must stay: manual Task Board (Generate tasks / Run tasks), canvas Run, restarts/resume, budget, pause/stop, history. Parallel projects change only by the approval gate.
- Commit after each task with a message ending in `Co-Authored-By: Claude Sonnet 5.5 <noreply@anthropic.com>`.

## Review Focus

1. **A board saved by the previous version** (no `mode` field, maybe a parallel project in progress) must keep running as Parallel, and an idle one must default to Waterfall. → Task 1 test `legacy board keeps Parallel`.
2. **The person edits the board while a plan awaits approval** (adds a task by hand, tries to move a proposed task): proposed tasks cannot be moved or edited by hand, and a hand-made task does not break approval. → Task 1 tests.
3. **The app restarts while awaiting approval**: the proposal, plan and status are still there; Approve continues the same execution. → Task 4 test `approval survives a reload of the board`.
4. **Stop in the middle of a waterfall task**: the task goes back to where it was, the project is Stopped and Continue resumes the same task (no second task starts). → Task 3 test.
5. **Loading another workflow while a run is in progress, then loading the first again**: the second shows its own board and no run; the first shows its run still in progress. → Task 7 e2e checks.

---

### Task 1: Board model — proposed tasks, mode, approval state

**Files:**
- Modify: `TaskBoard.cs` (enums at lines 15-23, `ProjectInfo` 25-45, `ValidateShape` ~145, `SetState` 213, `BeginProject` 293, `ResumeProject` 304, `ResetProject` 312, `Parse` ~532)
- Test: `tests/unit/TaskBoard.Tests/Program.cs` (new numbered section at the end)

**Interfaces:**
- Produces:
  - `enum TaskState { Pending, InProgress, InReview, Completed, Blocked, Proposed }` (appended last).
  - `enum ProjectMode { Parallel, Waterfall }`.
  - `ProjectPhase { None, Architect, Planning, PlanApproval, Execution, FinalReview, Done }` (inserted between Planning and Execution: `PhaseState` compares phases by order).
  - `ProjectStatus { Idle, Running, Stopped, Failed, NeedsAttention, Completed, AwaitingApproval }`.
  - `ProjectInfo`: `ProjectMode? Mode`, `string? PlanFeedback` (the person's latest rejection), `string? RejectedPlan` (the plan that was rejected, cut to `MaxPlanText`), `int PlanRejections`.
  - `TaskBoard.MaxPlanRejections = 3`.
  - `ProjectMode TaskBoard.EffectiveMode` → `Project.Mode ?? (Project.Status == ProjectStatus.Idle ? ProjectMode.Waterfall : ProjectMode.Parallel)`.
  - `string? TaskBoard.SetMode(ProjectMode mode)` — error unless `Project.Status == Idle`.
  - `string? TaskBoard.BeginProject(string? targetBranch = null, string? targetCommit = null)` — fixes `Project.Mode = EffectiveMode` (kept through the reset of `Project`); refuses `"The board has N open task(s): finish or delete them on the Task Board first."` when any task is not Completed; Parallel requires valid branch + commit, Waterfall accepts nulls.
  - `IReadOnlyList<TaskItem> TaskBoard.Proposed` → tasks in `Proposed`.
  - `string? TaskBoard.AwaitApproval(string message)` — `Phase = PlanApproval`, `Status = AwaitingApproval`, `Message = message`; error unless there is at least one proposed task.
  - `string? TaskBoard.ApprovePlan()` — only in `AwaitingApproval`: every proposed task → `Pending` (`UpdatedAt` set), `Phase = Execution`, `Status = Running`, `PlanFeedback = null`, `Message = null`.
  - `string? TaskBoard.RejectPlan(string feedback)` — only in `AwaitingApproval`; feedback required (trimmed, `Clean`ed, cut to `MaxFeedback`); deletes every proposed task (unlinking as `Delete` does); `PlanRejections++`; corrective round (`Project.FinalRounds > 0`) → `Status = NeedsAttention`, `Message` names the feedback; `PlanRejections > MaxPlanRejections` → `NeedsAttention`, `Message = "The plan was rejected 4 times: reset the project to start over."`; otherwise `RejectedPlan = Plan`, `Plan = null`, `PlanFeedback = feedback`, `Phase = Architect`, `Status = Running`.
  - `ResetProject()` also deletes proposed tasks and keeps `Mode`.

- [ ] **Step 1: Write the failing tests** (new section `"N. proposed tasks, the project mode and the plan approval"`):

```csharp
var b = new TaskBoard("wf", null);
Check(b.EffectiveMode == ProjectMode.Waterfall, "an idle project defaults to Waterfall");
var legacy = TaskBoard.Parse("""{"version":1,"workflow":"wf","nextNumber":1,"maxReviewRounds":3,"parallelTasks":3,"project":{"status":"Stopped","phase":"Execution"},"tasks":[]}""", "wf", null);
Check(legacy.EffectiveMode == ProjectMode.Parallel, "legacy board keeps Parallel (a started project without a mode)");
// BeginProject
b.Add(new TaskInput("Open", "", TaskPriority.Medium, ["x"], [], null, TaskState.Pending), null, out _);
Check(b.BeginProject() is { } e1 && e1.Contains("1 open task"), "a project does not start over open tasks");
b.SetState("task-1", TaskState.Completed);
Check(b.BeginProject() is null && b.Project.Mode == ProjectMode.Waterfall && b.Project.Status == ProjectStatus.Running, "waterfall starts without Git");
var p = new TaskBoard("wf", null); p.SetMode(ProjectMode.Parallel);
Check(p.BeginProject() is not null && p.BeginProject("main", "0123456789abcdef") is null, "parallel still needs branch and commit");
// proposed tasks cannot be typed in or moved by hand
Check(b.Add(new TaskInput("X", "", TaskPriority.Medium, ["x"], [], null, TaskState.Proposed), null, out _) is not null, "a task cannot be created as Proposed by hand");
```

Then, on a board with two tasks added as Proposed through a test helper that mirrors `ProjectManager.Apply(..., initialState: Proposed)` (call Task 2's API once it exists; until then put them on the board with `TaskBoard.Parse` from JSON with `"state":"Proposed"`):

```csharp
Check(board.SetState("task-2", TaskState.Pending) is not null && board.Update("task-2", input, null) is not null, "a proposed task cannot be moved or edited by hand");
Check(board.AwaitApproval("2 tasks") is null && board.Project.Status == ProjectStatus.AwaitingApproval && board.Project.Phase == ProjectPhase.PlanApproval, "awaiting approval");
Check(board.ApprovePlan() is null && board.Tasks.All(t => t.State == TaskState.Pending) && board.Project.Phase == ProjectPhase.Execution && board.Project.Status == ProjectStatus.Running, "approve: Pending, Execution, Running");
// reject (fresh board awaiting approval with 2 proposed)
Check(r.RejectPlan(" ") is not null, "feedback is required");
Check(r.RejectPlan("too big") is null && r.Proposed.Count == 0 && r.Project.Plan is null && r.Project.Phase == ProjectPhase.Architect && r.Project.PlanFeedback == "too big" && r.Project.PlanRejections == 1, "reject: proposal gone, back to the Architect with the feedback");
// 4th rejection -> NeedsAttention; corrective round rejection -> NeedsAttention
// round-trip: ToJson -> Parse keeps Mode, PlanFeedback, PlanRejections, Proposed state and AwaitingApproval
// ResetProject removes proposed tasks and keeps Mode
```

- [ ] **Step 2: Run, expect FAIL (does not compile)** — `dotnet run --project tests/unit/TaskBoard.Tests`
- [ ] **Step 3: Implement** the Interfaces above. `ValidateShape` refuses `Proposed` for user input ("Unknown status." is fine); `SetState`, `Update` and `Delete`-by-hand: `SetState`/`Update` refuse a task in `Proposed` ("It is waiting for the plan approval in Project."), `Delete` stays allowed. `Parse` validates `Mode` (`Enum.IsDefined` when not null), `PlanRejections` 0..10, `PlanFeedback` length ≤ `MaxFeedback + 20`, `RejectedPlan` length ≤ `MaxPlanText + 20`.
- [ ] **Step 4: Run, expect `ALL PASSED`** — `dotnet run --project tests/unit/TaskBoard.Tests`
- [ ] **Step 5: Commit** — `git commit -m "Task board: proposed tasks, project mode and plan approval state"`

---

### Task 2: Project Manager can propose instead of adding

**Files:**
- Modify: `ProjectManager.cs` (`Apply` line 176, `RunPlanAsync` line 89)
- Test: `tests/unit/TaskRunner.Tests/Program.cs` (new section)

**Interfaces:**
- Consumes: `TaskState.Proposed` (Task 1).
- Produces:
  - `Outcome ProjectManager.Apply(TaskBoard board, IReadOnlyList<PlannedTask> plan, IReadOnlySet<string> agentIds, bool dropReviewOnly = false, TaskState initialState = TaskState.Pending)` — `initialState` is `Pending` or `Proposed` only (`ArgumentException` otherwise). Duplicate detection ignores tasks in `Proposed` (they are about to be replaced).
  - `RunPlanAsync(..., bool project = false, bool propose = false)` — passes `initialState: propose ? Proposed : Pending`; the step's decision text says `"N task(s) proposed"` when proposing.

- [ ] **Step 1: Failing test**

```csharp
var b = NewBoard();
var o = ProjectManager.Apply(b, ProjectManager.ParsePlan(P(T("a", "One"), T("b", "Two", dependsOn: ["a"]))), AGENTS, initialState: TaskState.Proposed);
Check(o.Ok && b.Tasks.All(t => t.State == TaskState.Proposed) && b.Get("task-2")!.Dependencies.SequenceEqual(["task-1"]), "a proposed plan is validated the same way and kept as Proposed");
Check(Throws(() => ProjectManager.Apply(b, ProjectManager.ParsePlan(P(T("c", "Three"))), AGENTS, initialState: TaskState.Completed)) is ArgumentException, "only Pending or Proposed");
```

- [ ] **Step 2: Run, expect FAIL** — `dotnet run --project tests/unit/TaskRunner.Tests`
- [ ] **Step 3: Implement** the two signatures.
- [ ] **Step 4: Run, expect `ALL PASSED`** — `dotnet run --project tests/unit/TaskRunner.Tests`
- [ ] **Step 5: Commit** — `"Project Manager: propose tasks for approval"`

---

### Task 3: Waterfall option in the task runner

**Files:**
- Modify: `TaskRunner.cs` (`TaskRunOptions` line 22, `Summary` line 34, `Next()` line 59, sequential loop 108-160)
- Test: `tests/unit/TaskRunner.Tests/Program.cs` (new section)

**Interfaces:**
- Produces:
  - `record TaskRunOptions(ExecutionProfile Profile, IReadOnlyList<ModelOption>? Models, bool Waterfall = false)`.
  - `record Summary(int AgentRuns, int Completed, int Blocked, int Waiting, string? Stopped, string? Error, IReadOnlyList<string> Waits, string? Halted = null)` — `Halted` = id of the task whose Block stopped a waterfall run.
  - Waterfall behaviour (sequential mode only; `UseWorktrees` must be false, `Validate()` says `"Waterfall runs in the workspace, not in worktrees."` otherwise): order = review first, then In Progress, then **task id** (priority ignored); `DeferReview` never applies; when `board.Reject` returns true (Blocked) the loop stops at once with `Halted = task.Id`.

- [ ] **Step 1: Failing tests** with the existing fake agents of this file:
  - `"waterfall: tasks run in id order, ignoring priority"` — task-1 Low, task-2 Critical, no deps → implement calls are task-1, task-2.
  - `"waterfall: a Blocked task stops the run; later tasks stay Pending"` — `SetMaxReviewRounds(1)`, reviewer always rejects task-1 → `summary.Halted == "task-1"`, task-2 `Pending`, no call for task-2.
  - `"waterfall: Economy never defers a review"` — Economy profile, `Complexity = Simple` → a review call exists for the task.
  - `"waterfall: Stop puts the task back and Continue resumes the same task"` — cancel during the implement call → task back in its previous state, `Stopped` set; a second `RunAsync` implements task-1 again, not task-2.
- [ ] **Step 2: Run, expect FAIL** — `dotnet run --project tests/unit/TaskRunner.Tests`
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run, expect `ALL PASSED`.**
- [ ] **Step 5: Commit** — `"Task runner: waterfall order and stop at the first blocked task"`

---

### Task 4: Project director — approval gate and waterfall

**Files:**
- Modify: `ProjectDirector.cs` (`ArchitectPrompt` 44-50, `FinalPrompt` 54-73, `RunAsync` switch 102-198)
- Modify (existing tests that run a parallel project): `tests/unit/Worktrees.Tests/Program.cs` (`Project()` helper line 387, `RunProject` line 409), `tests/unit/Profiles.Tests/Program.cs` (line ~104)
- Create: `tests/unit/Waterfall.Tests/Waterfall.Tests.csproj` (copy of `Worktrees.Tests.csproj`), `tests/unit/Waterfall.Tests/Program.cs` (own `Fake` / `PmFake` agents copied from `Worktrees.Tests`, a temp non-Git folder as workspace)

**Interfaces:**
- Consumes: Tasks 1-3.
- Produces:
  - `ProjectDirector.ArchitectPrompt(string requirements, IEnumerable<string> developerNames, int words, ProjectMode mode, string? rejectedPlan = null, string? feedback = null)` — Waterfall text: `"one task at a time, by one developer at a time, directly in the project folder"` instead of the worktree sentence; with feedback: `"The person rejected your previous plan with this feedback: {feedback}\nPrevious plan:\n{rejectedPlan}"` (plan cut to `limits.PlanChars`). Keep the existing overloads compiling.
  - `ProjectDirector.FinalPrompt(string requirements, IEnumerable<TaskItem> tasks, PromptLimits limits)` — waterfall variant: no branch, no diff; says it is a READ-ONLY look at the project folder.
  - `RunAsync` phases:
    - Architect: as today, plus `p.PlanFeedback` and `p.RejectedPlan` (Task 1) in the prompt when the feedback is set.
    - Planning: `RunPlanAsync(..., project: true, propose: true)`; then `board.AwaitApproval($"The plan has {n} task(s): approve it or send it back.")`, save, `return new ProjectResult(ProjectStatus.AwaitingApproval, message)`. Corrective round with 0 new proposed tasks keeps today's NeedsAttention.
    - PlanApproval reached while Running: `Failed("The plan is waiting for approval.")` (defensive).
    - Execution: Waterfall → `board.SetIsolation(false, board.ParallelTasks)`, `new TaskRunner(board, agents, requirements, workspace, save, git: null, new TaskRunOptions(profile, models, Waterfall: true))`; `summary.Halted is { } id` → `NeedsAttention($"{id} is Blocked: {task.Note} Last feedback: {cut feedback 600}. Fix it on the Task Board (or move it back to Pending) and continue.")`. Parallel → unchanged.
    - FinalReview: Waterfall → reviewer read-only in `workspace` with the waterfall `FinalPrompt`; approve → Completed (no merge step: `PreviewAsync` / `ApproveAsync` return "not waiting" in Waterfall); reject → `NeedsAttention` with the feedback, `FinalRounds` unchanged, no new planning. Parallel → unchanged except that corrective planning now goes through approval.
  - Test helpers updated: Worktrees `Project()` calls `board.SetMode(ProjectMode.Parallel)`; `RunProject` loops `while (result.Status == ProjectStatus.AwaitingApproval) { board.ApprovePlan(); result = await dir.RunAsync(...); }`. Existing assertions keep their meaning (agent-run counts are unchanged).

- [ ] **Step 1: Write failing tests in `tests/unit/Waterfall.Tests/Program.cs`:**
  - `"1. the run stops at the plan: nothing is Pending and no Developer ran"` — result `AwaitingApproval`, phase `PlanApproval`, all tasks `Proposed`, calls = Architect, Project Manager only.
  - `"2. the Architect is told it is a waterfall"` — prompt contains `"one task at a time"` and not `"Git worktree"`.
  - `"3. approve: tasks run one at a time in id order, each reviewed, then a read-only final review in the folder; Completed without Git"` — max concurrent agents = 1; call order `DevOne task-1, Reviewer task-1, DevOne task-2, Reviewer task-2, ...`; final review sandbox ReadOnly, workspace = the folder; no `.git` created; `board.IntegrationBranch == null`.
  - `"4. reject: the Architect gets the feedback and the previous plan; the new proposal replaces the old"`.
  - `"5. the 4th rejection ends as Needs attention"`.
  - `"6. a Blocked task stops the project at once"` — status NeedsAttention, message names the task and the feedback, later tasks never ran.
  - `"7. a rejected final review ends as Needs attention and adds no task"`.
  - `"8. approval survives a reload of the board"` — `TaskBoard.Parse(board.ToJson(), ...)` while awaiting, `ApprovePlan`, run → Completed.
  - `"9. a project does not start over open tasks"`.
- [ ] **Step 2: Run, expect FAIL** — `dotnet run --project tests/unit/Waterfall.Tests`
- [ ] **Step 3: Implement `ProjectDirector` changes; update the Worktrees / Profiles helpers.**
- [ ] **Step 4: Run, expect `ALL PASSED` in all three:**
  `dotnet run --project tests/unit/Waterfall.Tests`, `dotnet run --project tests/unit/Worktrees.Tests`, `dotnet run --project tests/unit/Profiles.Tests`
- [ ] **Step 5: Commit** — `"Project: plan approval gate and waterfall mode"`

---

### Task 5: Project panel and Task Board UI

**Files:**
- Modify: `Components/Pages/Home.Project.cs` (`ProjectBlocker` 108-120, `StartProjectAsync` 122-130, `ProjectPhases` 214, `ApprovalState` 226), `Components/Pages/Home.razor` (project panel 576-700, board columns ~911, state selects 791 and 952), `wwwroot/app.css`
- Test: covered by Task 8's e2e suite.

**Interfaces:**
- Consumes: Tasks 1 and 4.
- Produces (CSS classes the e2e suite uses):
  - `select.proj-mode` with options `Waterfall` / `Parallel` (`SetMode`, disabled unless Idle and not running), text `"Waterfall – one task at a time, in the folder"` / `"Parallel – Git worktrees"`.
  - `.proj-plan-approval` block (only when `Status == AwaitingApproval`): `.proj-plan-text` (the plan, scrollable `pre`), `.proj-proposed` list with one `.proj-proposed-task` per proposed task (id, title, priority, agent name, dependencies, acceptance criteria), for a corrective round `.proj-plan-final-feedback`; buttons `button.proj-approve-plan` ("Approve plan") and `button.proj-reject-plan` ("Reject…") which reveals `textarea.proj-reject-feedback` and `button.proj-reject-send` ("Send back to the Architect", disabled while the text is blank).
  - Handlers `ApprovePlanAsync()` → `board.ApprovePlan()`, save, `RunProjectAsync()`; `RejectPlanAsync()` → `board.RejectPlan(text)`, save, then `RunProjectAsync()` only if the status became Running.
  - Phase tracker: `(ProjectPhase.PlanApproval, "Plan approval")` between Project Manager and Tasks, `data-state="current"` while awaiting. `.proj-phase-approval` ("Your approval") is not rendered in Waterfall.
  - `ProjectBlocker`: Git checks only when `board.EffectiveMode == Parallel`; Waterfall needs only a Project Workspace (`"A project needs a Project Workspace."`). `StartProjectAsync`: Waterfall → `board.BeginProject()` without `GitCli`.
  - Intro text (`.proj-intro`) describes the chosen mode.
  - Status label `AwaitingApproval` → `"Awaiting your approval"`.
  - Task Board: the columns loop skips `TaskState.Proposed`; the two state `<select>`s do not offer it; when `board.Proposed.Count > 0` show `p.task-proposed-notice`: `"A plan with N task(s) is waiting for your approval in Project."`

- [ ] **Step 1: Implement the markup and handlers above.**
- [ ] **Step 2: Build** — `dotnet build -c Release` → `Build succeeded`, 0 errors.
- [ ] **Step 3: Commit** — `"Project panel: mode choice and plan approval view"`

---

### Task 6: Visible 5-line agent log

**Files:**
- Modify: `AgentActivity.cs` (`ActivityLog`, after `Snapshot()` ~line 58), `Components/Pages/Home.razor` (node live block 174-197), `wwwroot/app.css`
- Test: `tests/unit/AgentActivity.Tests/Program.cs` (new section)

**Interfaces:**
- Produces: `List<ActivityEvent> ActivityLog.Recent(int count)` — the last `count` events (fewer if there are fewer), oldest first; `count <= 0` → empty.
- Markup: directly under `.live-now`, `<ul class="live-recent">` with one `<li class="live-recent-ev live-ev-{kind} live-st-{status}" title="{full text}">` per `node.Live.Recent(5)`: `+mm:ss` (`Offset`), `KindLabel`, `ev.Text`, `EventStatus(...)`. CSS: one line per row (`white-space: nowrap; overflow: hidden; text-overflow: ellipsis`), the same font size as `.live-log`. Same render condition as `.live-now` (`node.RunStartedAt is not null`).

- [ ] **Step 1: Failing test** — 8 events applied → `Recent(5)` returns events 4..8 in order; an update of event 7 (same id) is reflected in place; `Recent(0)` empty; 2 events → `Recent(5).Count == 2`.
- [ ] **Step 2: Run, expect FAIL** — `dotnet run --project tests/unit/AgentActivity.Tests`
- [ ] **Step 3: Implement `Recent` and the markup/CSS.**
- [ ] **Step 4: Run, expect `ALL PASSED`; `dotnet build -c Release` succeeds.**
- [ ] **Step 5: Commit** — `"Agent nodes show their last 5 activity events"`

---

### Task 7: The Task Board shows the loaded workflow's board

**Files:**
- Modify: `Components/Pages/Home.Workflows.cs` (`ClearDesign` 142, `LoadWorkflow` 271), `Components/Pages/Home.LiveRun.cs` (`UnshareRunState` 152), `Components/Pages/Home.Tasks.cs` (`LoadBoard` 37)
- Test: in Task 8's e2e suite.

**Cause (from review):** `UnshareRunState` returns early while `running`, so a page that loads another workflow keeps the previous run's `RunState` (and its `Board`), and `LoadBoard` returns early whenever `running` is true.

**Required behaviour:**
- Loading a workflow whose `RunKey` differs from the key of the run the page is showing detaches the page from that run (the run keeps going; `rs = new RunState()` attached to this page), so `running` is false for the new workflow and `LoadBoard` reads the new workflow's board.
- Loading the first workflow again adopts its live run (existing `AdoptIfLive`).
- `LoadBoard` keeps using the live board only when the live run's board belongs to the loaded workflow and workspace (`board.Workflow == wfName` and same workspace).

- [ ] **Step 1: Implement.**
- [ ] **Step 2: Build** — `dotnet build -c Release` succeeds.
- [ ] **Step 3: Commit** — `"Task board: never show another workflow's board while a run is in progress"`

---

### Task 8: End-to-end suite, existing project suites, README

**Files:**
- Create: `tests/e2e/e2e44.mjs` (style and helpers as in `tests/e2e/e2e41.mjs`)
- Modify: `tests/e2e/e2e21.mjs`, `e2e39.mjs`, `e2e40.mjs`, `e2e41.mjs`, `e2e43.mjs` — before Start Project pick `Parallel` in `select.proj-mode`; after starting, wait for `.proj-plan-approval` and click `button.proj-approve-plan` (also after a corrective final review)
- Modify: `tests/e2e/CATALOG.md` (regenerate: `node tests/e2e/make-catalog.mjs`), `README.md` (Project section, Execution "Live agent activity" bullet, Task Board, changelog)

- [ ] **Step 1: Write `e2e44.mjs`** with checks:
  1. a workflow with Architect, Developer (`workspace-write`, instructions with `STUBCMD 1 0 npm test`, `STUBFILE add src/a.js`, `STUBMSG working`), Reviewer (`REVIEW_ALWAYS`), STUBPMFILE with 2 tasks, a non-Git folder as workspace; mode Waterfall is preselected;
  2. Start Project → `.proj-plan-approval` appears, `.proj-proposed-task` count 2, the Task Board columns hold 0 tasks and show `.task-proposed-notice`; no Developer call in STUBLOG;
  3. Reject with feedback "smaller tasks" → the Architect's next prompt contains it; a new proposal appears;
  4. Approve → tasks go Pending → one In Progress at a time (never two) → Completed; status Completed; no `.proj-phase-approval`; no `.git` in the folder;
  5. while the Developer runs, its node shows `.live-recent` with ≤ 5 `.live-recent-ev` rows, including the command and the file change;
  6. board fix: start a canvas Run of workflow A with a slow agent (`STUBCMD 20 0 sleep`), load workflow B → `.task-board-id` says `Workflow 'B'` and B shows no running state; load A again → A's run is shown in progress; then Stop.
- [ ] **Step 2: Run** — `.\tests\e2e\run-e2e.ps1 -Test e2e44 -Build` → every line `PASS`.
- [ ] **Step 3: Update the five project suites, run each** — `.\tests\e2e\run-e2e.ps1 -Test e2e21` (then 39, 40, 41, 43) → all `PASS`.
- [ ] **Step 4: README + catalog.**
- [ ] **Step 5: Commit** — `"E2E: waterfall project with plan approval; README"`
