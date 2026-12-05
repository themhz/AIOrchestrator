# Waterfall projects with plan approval, and a visible agent log

Date: 2026-12-05. Status: approved by the user. Two parts, built in order: **Part 1** (waterfall, plan approval, visible log, board
fix) first, then **Part 2** (hand-off contracts and project state, at the end of this document).

## Why

The user built a LegoShop workflow on the canvas (Requirements -> Architect -> Loop -> Developer -> Reviewer -> IF) and pressed **Run**.
They expected the Architect to break the work into tasks on the Task Board and the Developer to take them one by one. Instead the
Developer received the whole plan as one prompt and the Task Board stayed empty ("No tasks yet"), because the canvas Run never
touches the board. The closest existing feature, **Project** (Start Project), almost matches but: it does not stop for the person to
approve the plan, it runs up to 3 tasks in parallel in Git worktrees, and it refuses a workspace that is not a Git repository
(LegoShop is not one).

The user's own description of the flow they want:

1. The Architect (analyst) receives the requirements, analyses them and produces a complete implementation plan split into tasks.
2. The plan comes back to the person for confirmation.
3. Only after acceptance do the tasks go into the Task Board's backlog.
4. The Architect "tells the Developer to pick them up"; the Developer implements one task.
5. When done, the Developer hands the result to the Reviewer, who reviews and tests it.
6. If review and tests pass, the task is accepted and the next task starts.
7. No new tasks are added after the start: a waterfall model. Then loop (rejected work goes back to the Developer).

The user also wants to **see a small log of what the running agent is doing**, without opening anything.

## Goals

- **G1 - Plan approval gate** in Project: after the Architect's plan has been turned into tasks, the project stops and waits for the
  person. The person sees the plan and the proposed tasks and either **approves** or **rejects with feedback**.
  - Approve: the tasks are put on the board as **Pending** (the backlog) and execution starts.
  - Reject: the proposed tasks are discarded, the Architect writes a new plan taking the feedback into account, it is turned into
    tasks again, and the project waits for approval again.
  - Before approval the proposed tasks are **not** on the board's columns (the board shows them, if at all, only as a proposal in
    the approval view). This is the user's explicit wish: "only after acceptance do the tasks go to the backlog".
- **G2 - Waterfall mode** for Project: one task at a time, in the plan's order, written **directly into the Project Workspace folder**
  (no Git, no worktrees, no integration branch, no merge approval). For each task: Developer implements -> the Reviewer reviews and
  tests -> approved = Completed, next task; rejected = back to the Developer with the feedback, up to the board's rejection limit
  (existing setting, 1-5, default 3), then Blocked. After approval **no new tasks are added**, including after the final review.
- **G3 - Visible agent log**: on the canvas node of a running agent, the **last 5 activity events** are always visible under the
  existing "Now" line, newest last, updating live. The full list stays in the existing collapsible "Live activity".
- **G4 - Bug fix**: the Task Board (and Project panel) must show the board of the workflow currently loaded. Today, while a run is in
  progress, loading another workflow keeps showing the previous board (seen: canvas "LegoShop", board "Workflow 'TechStore2'").

## Non-goals

- The canvas **Run** does not change. The Loop / IF wiring on the canvas is not used by Project and stays as it is.
- Parallel (Git worktree) projects are not removed or changed except for the plan approval gate (G1), which applies to both modes.
- No editing of individual proposed tasks in the approval view (approve or reject the whole plan). Editing tasks on the board after
  approval is already possible and stays.
- No new kinds of agents. The Project Manager stays the component that turns the plan into validated tasks (see decisions).

## Anti-goals (would be a failure even if it technically works)

- Tasks appearing in Pending **before** the person approved.
- The Developer starting work before approval.
- Waterfall running two tasks at once, or adding tasks on its own after approval.
- Waterfall refusing to start because the folder is not a Git repository.
- The log taking over the node (it must stay small: 5 lines, one line each, cut with ellipsis).
- Breaking anything that exists: manual Task Board (Generate tasks / Run tasks), parallel projects, canvas Run, restarts/resume,
  budget, pause/stop, history.

## Decided

Decided by the user:
- Flow as in "Why" above; plan approval before the backlog; waterfall, one task at a time; review + tests per task; rejected work
  loops back; no new tasks after the start.
- Build this on the existing **Project** feature rather than the canvas Run (the user agreed to the proposal).
- A visible small log on the running agent.

Decided by Claude (the user may still change these; flagged as Claude's call):
- **Mode choice** in the Project panel: "Waterfall - one task at a time, in the folder" (**default** for new projects) and
  "Parallel - Git worktrees" (today's behaviour). The mode is saved with the project and cannot change while the project runs.
- **Waterfall does not need Git**. The work is written straight into the workspace, like the canvas Run. If the folder happens to be a
  Git repository, nothing Git-related is done either (no branches, no commits). The final merge approval exists only in Parallel mode.
- **The Project Manager stays** behind the scenes: the Architect writes the plan and the Project Manager turns it into validated tasks
  (it already validates: known agents, dependencies, no cycles, limits). In the UI the step is presented as part of "the Architect's
  plan": the person approves the plan and its tasks together.
- **Waterfall order** = the plan's order (task id order), and a task still waits for its dependencies. Priority does not reorder tasks
  in waterfall.
- **Final review** stays at the end in both modes. In waterfall it runs read-only in the workspace folder against the requirements and
  the completed tasks (no Git diff exists, so none is given). If it rejects, the project ends as **Needs attention** with the feedback
  (no new tasks - G2). If it approves, the project is **Completed** (no merge step).
- **Rejecting the plan**: the feedback is limited to the existing feedback length; at most **3** plan rejections per project, after that
  the project is Needs attention (reset to start over). Each new plan replaces the previous proposal entirely.
- The Architect prompt in waterfall mode says the work will be done **sequentially by one developer at a time in the workspace**
  (today it says "in parallel, each task in a Git worktree").
- **Existing tasks on the board**: a project (either mode) does not start while the board has tasks that are not Completed; the
  notice tells the person to finish or delete them on the Task Board first. So the approved plan is exactly what runs, and old ids
  never jump ahead of it. (Completed tasks may stay; they are not run again.)
- **A Blocked task stops a waterfall project at once** (Needs attention, naming the task and the reviewer's last feedback). Later tasks
  do not start on top of rejected, half-finished changes in the shared folder. The person fixes the task (or moves it back to Pending)
  and presses Continue. Parallel mode keeps today's behaviour (other independent tasks go on).
- **Parallel mode, final review rejected**: the corrective tasks the Project Manager plans also go through the approval gate (no task
  reaches Pending unapproved, in any mode). In that case the approval view shows the final review's feedback above the proposed tasks;
  Approve puts them in Pending and continues; Reject ends the project as Needs attention (the Architect is not re-run for corrections).
- **Log line format**: kind label + the event's text (the same text the "Now" line uses, `ActivityText.Describe`), its status, cut to
  one line. Shown only while the node has a run (same condition as the "Now" line), and it stays visible after the run ends showing
  the last 5 events of that run.

## Behaviour details

### Phases and states

Project phases become: Architect -> Planning -> **PlanApproval** -> Execution -> FinalReview -> Done.

- In PlanApproval the project status is a new **Awaiting approval** state (not Running, not consuming budget, nothing runs). The run
  that produced the plan ends; approval starts a new run of the same execution (same history record, usage, budget), the way
  Continue already does.
- Phase tracker in the Project panel shows the new step ("Plan approval") between "Project Manager" and "Tasks".
- Resume after a restart while awaiting approval: the proposal is still there and the person can approve or reject.
- Pause / Stop / budget work as today in all running phases. Stop during a waterfall task leaves whatever the Developer already wrote in
  the folder (same as canvas Run; Parallel mode is unchanged).

### Approval view (Project panel)

- Shows the Architect's plan (scrollable) and the list of proposed tasks: id-to-be or order number, title, priority, assigned agent,
  dependencies, acceptance criteria.
- Buttons: **Approve plan** and **Reject...** (opens a feedback text box, required, then "Send back to the Architect").
- The Task Board shows a short notice while a plan awaits approval ("A plan with N tasks is waiting for your approval in Project").

### Waterfall execution

- Exactly one task In Progress at a time. Developer -> Reviewer (existing per-task review with JSON approved/feedback; review runs with the
  Reviewer's own sandbox so it can run tests) -> Completed or back with feedback -> Blocked after the rejection limit.
- A Blocked task stops the project at once (Needs attention, see decisions); a failing agent stops it as Failed, as today. The person
  can fix the board and Continue.
- Economy profile's "deferred review of simple tasks" does not apply in waterfall: every task is reviewed (the user asked for review +
  tests per task).

### Visible log (G3)

- Under the "Now / Last" line of an agent node: up to 5 rows, newest at the bottom, each `+mm:ss  Kind  text  status`, one line,
  ellipsis when long, full text in a tooltip.
- Applies to every agent node with a run: canvas Run, Task Board runs and projects.
- Same data and redaction as the existing live activity; nothing new is read from Codex.

### Board bug (G4)

- Loading or switching workflows must show the board of the loaded workflow + workspace. A run that is in progress for another
  workflow keeps running and is still reachable from that workflow; it must not leak its board into the newly loaded one.
- Cause found during review: `ClearDesign` never clears `board`, and `LoadBoard` (Home.Tasks.cs) returns early whenever `running` is
  true, so the previous workflow's board stays on screen.

## Tests

- Unit tests (existing projects under `tests/unit`): phase transitions with PlanApproval (approve, reject, reject limit, restart while
  awaiting), waterfall ordering (id order, dependencies, one at a time, no tasks added after approval, final review reject ->
  Needs attention), no Git needed in waterfall.
- E2E (existing fake-codex harness under `tests/e2e`): a new suite that starts a waterfall project in a non-Git folder, sees the
  approval view, rejects once, approves, watches tasks go Pending -> In Progress -> In Review -> Completed one at a time, and checks the
  5-line log on the running node. Per the user's standing preference, run the new and related suites only, not the full regression.
- README: update the Project section and the changelog.

## Left to the builder

- How proposed tasks are held before approval (a draft list on the project, a separate state, ...), as long as they are not in the
  board's columns before approval and approval puts them in Pending.
- Exact markup/CSS of the approval view and the log rows (follow the existing styles).
- How the mode is stored and validated, and how Parallel-only code paths (integration branch, merge preview) are skipped in waterfall.
- Exact wording of prompts and notices, within the decisions above.

---

# Part 2: Hand-off contracts and project state

Built after Part 1, on top of it (plan approval, waterfall order, per-task review).

## Why (Part 2)

The user asked how memory works per agent, and wants two things: what one agent hands over must **fit the next agent's input
exactly**, and the agents must **remember the project state**. Today neither is guaranteed:

- Between agents the hand-off is free text: the next agent gets "Requirements + Output of the previous agent" as prose
  (`WorkflowExecutor.cs`); only IF reads a JSON field. In Project mode the per-task prompts are richer (`TaskPrompts`), but the
  Developer's result is still free text the Reviewer has to interpret.
- Shared workflow memory lives for one run only; Agent Memory is private per agent; Reuse session ends with a restart. The only
  durable project state is the Task Board / project, and it is not given to every agent as one coherent picture.

## Goals (Part 2)

- **C1 - Fixed contracts per Project role.** The Architect, the Developer (per task) and the Reviewer (per task and final) answer in a
  fixed JSON shape defined by the app:
  - **Architect**: `summary`, `components[]` (name, responsibility), `decisions[]`, `conventions` (stack, folder layout),
    `commands` (`build`, `test`, `run`; each may be empty), `order_notes`.
  - **Developer**: `task_id`, `status` (`done` | `blocked`), `summary`, `files_changed[]`, `how_to_verify` (commands / steps),
    `decisions[]`, `open_issues[]`, `notes_for_next`.
  - **Reviewer (task)**: `approved`, `tests_run[]` (command, passed), `problems[]` (file, issue), `feedback`.
    **Reviewer (final)**: `approved`, `problems[]`, `feedback`.
  - The existing review decision (`approved` / `feedback`) stays compatible: the new fields are additions.
- **C2 - Enforced and validated.** The schema is passed to Codex with `codex exec --output-schema <file>` and the answer is validated
  by the app. On a mismatch the agent is asked **once** more, with the validation error; if it fails again, the step fails (the
  wrong data is never passed on). If `--output-schema` is not accepted on `codex exec resume` (to verify), the schema goes into the
  prompt and the app-side validation still applies.
- **C3 - Structured hand-off.** The next agent receives the fields, not prose: the Reviewer gets the Developer's `files_changed` and
  `how_to_verify`; a rejected task goes back to the Developer with the Reviewer's `problems[]` as a list; the next task's Developer
  gets the `notes_for_next` and open issues of the tasks it depends on.
- **S1 - Project state** (one per project), kept by the app with the board in `%LOCALAPPDATA%\AIOrchestrator\tasks` (never in the
  workspace, so no agent can change it directly). Contents:
  - goal and the approved plan's summary;
  - conventions and commands (from the Architect);
  - a decision log (each entry: who, which task, the decision);
  - task progress: per task its status, summary and files changed;
  - open issues and notes for the next task.
- **S2 - Updated only by the app**, from the validated contract fields (Architect -> conventions, commands, decisions; Developer ->
  task summary, files, decisions, open issues; Reviewer approval -> task done, its open issues resolved or kept). Agents never write
  it free-form. Everything stored goes through the existing redaction.
- **S3 - Given to every Project agent**, compacted at the top of its prompt; size limits per execution profile (Economy smallest,
  Quality largest), newest and most relevant first (the current task's dependencies before the rest).
- **S4 - Visible and editable** by the person in the Project panel (view the state; edit conventions, commands and decisions;
  remove an open issue). Edits are validated like other board data.

## Non-goals (Part 2)

- No user-defined schemas for canvas nodes (possible later). The canvas Run, Shared workflow memory, Agent Memory and Reuse session
  stay as they are.
- No new storage technology: JSON files next to the board, like the rest.

## Anti-goals (Part 2)

- An agent's malformed answer reaching the next agent.
- The project state growing until it eats the token budget (it must stay within the profile's limits).
- An agent being able to rewrite history in the project state (only appends/updates from validated fields).

## Decided by Claude (Part 2; the user may change these)

- Built-in schemas for the three roles rather than configurable ones.
- The app, not the agents, maintains the project state.
- One retry on a schema mismatch.
- Project state instead of resuming Codex sessions across tasks (cheaper, survives restarts, the same for every agent).
- Applies to both Project modes (waterfall and parallel); the manual Task Board runs get the Developer/Reviewer contracts too, without
  the project state.

## Tests (Part 2)

- Unit: schema validation and the one retry; state updates from each contract; compaction within limits; redaction of state.
- E2E (fake codex): a waterfall project where the fake Developer first answers with a wrong shape (retried, then accepted), the
  Reviewer receives `files_changed`, a rejection returns `problems[]`, and the Project panel shows the state after two tasks.

## Left to the builder (Part 2)

- Exact JSON Schema files, field length limits, and the compaction algorithm.
- Prompt wording around the state and the contract.
- The Project panel layout for viewing / editing the state.
