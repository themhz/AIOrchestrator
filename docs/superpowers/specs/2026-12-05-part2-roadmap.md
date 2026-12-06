# Part 2 — Autonomous Intelligence and Project Memory: Roadmap

Status: **approved 2026-12-05, with the amendments below**. Replaces the shorter "Part 2" section of `2026-12-05-waterfall-project-design.md`; its
items C1–C3 (contracts) and S1–S4 (project state) are folded into phases 1–3 below.

## Principles (apply to every phase)

- The app, not the agents, owns authoritative state. Agents propose through validated contracts; C# decides and records.
- Deterministic C# before another AI call. No vector database, no embeddings, and no new agents: the roles stay Architect,
  Project Manager, Developer and Reviewer.
- Storage stays as it is today: JSON files in `%LOCALAPPDATA%\AIOrchestrator`, never in the workspace, written atomically,
  redacted and validated on load.
- Old boards and projects load unchanged. A missing new file means "not yet captured", never an error.
- Autonomy never includes push, publish, deploy or any change outside the Project Workspace.

## Amendments (approved with the roadmap; they bind every phase)

- **A1.** The versioned Project Blueprint is the Single Source of Truth.
- **A2.** Only validated application logic may commit authoritative memory entries and blueprint revisions. Agents and the UI
  propose; the app validates and commits.
- **A3.** Context budgets are in **estimated tokens** as well as characters. Essential items are **never truncated**: requirements,
  security constraints and acceptance criteria. When they don't fit, the step is refused with a clear reason; it never silently cuts them.
- **A4.** Measure the actual tokens and cost per **successfully verified task**, not only the prompt size.
- **A5.** Test evidence is invalidated when the relevant files, dependencies, configuration or execution environment change.
- **A6.** Checkpoints exclude secrets, credentials, personal data and temporary files.
- **A7.** Human intervention requests are accepted at any time and applied at the earliest safe execution boundary.
- **A8.** No-progress detection is configurable and counts meaningful progress, not just activity.
- **A9.** Every existing security control and backward compatibility are preserved.

**Implementation status (2026-12-06): all seven phases are implemented and merged locally into `main` (not pushed). Feature freeze: only fixes from release verification, no new features, no refactoring.** Known limitations and what is still to verify: `docs/RELEASE.md`.

## Where we are (gap analysis)

| # | Requirement | Today | Status |
|---|---|---|---|
| 1 | Single source of truth (blueprint) | The Architect's plan is stored as free text, capped and redacted (`ProjectInfo.Plan`). There are no requirement IDs, structured decisions or revisions. | Partial |
| 2 | Persistent memory (5 layers) | Task Board/project JSON survives restarts and covers task state. Agent Memory is per agent key/value. Shared memory lasts one run only. No layers, no verified/assumed status. | Partial |
| 3 | Task decomposition | The PM's plan is validated all-or-nothing and has title, description, priority, acceptance criteria, dependencies, complexity and agent. Missing: requirement IDs, components, files, required tests, risk, deliverables. | Partial |
| 4 | Context Builder | `ExecutionProfiles`/`TaskPrompts` already cut requirements, summarize dependency results and size prompts per profile, but by text heuristics, not structured references or a budget. | Partial |
| 5 | Structured contracts | The review decision (`approved`/`feedback`) and the PM plan are JSON and validated. Architect and Developer output is free text, and completion rests on the Reviewer's word. | Partial |
| 6 | Continuous cycle | Select, implement, review and approve/correct/block are in place. Missing: memory update from results, checkpoint per task, skipping still-valid tests. | Partial |
| 7 | Manual / Supervised / Autonomous | One fixed behavior (approve the plan, then automatic execution) = Supervised. | Partial |
| 8 | Human intervention | Pause, Resume, Stop, plan reject with feedback, Task Board edits, budget. Missing: inject feedback, report bug, change requirements, architecture change, memory inspect/edit, checkpoint restore. | Partial |
| 9 | Bug fix / change management | A Parallel final review creates corrective tasks. No bug intake after completion, impact analysis, selective invalidation or external-change detection. | Missing |
| 10 | Token optimization | Profiles, complexity-based effort, effort escalation per rejection, usage per task and agent, budget gate, run and review-round limits. Missing: context budgets, test-evidence reuse, no-progress detection. | Partial |
| 11 | Live dashboard | Project panel shows phases, progress, live agent log (last 5), usage/cost and history. Missing: blueprint and memory views, changed files, test results, decisions, upcoming tasks. | Partial |
| 12 | Safety / compatibility | Sandbox, workspace rules, redaction, worktree isolation, Waterfall and Parallel, restart recovery are all in place. No checkpoints for Waterfall. | Partial |

## Phased roadmap

Each phase ships on its own, keeps every existing test green, and has its own plan, its own branch and the same TDD process as Part 1.

### Phase 1 — Project store, blueprint and memory model (foundation) — **implemented**

- **What it builds**
  - A `ProjectStore` per project (`tasks\<workflow>\<hash>.project.json`).
  - **Blueprint**: requirements with stable IDs (`R1…`, functional or non-functional), objectives, constraints, architecture
    decisions (`D1…`), components (name, responsibility, files), interfaces/contracts, and data structure.
  - Revisions: append-only, each with author (user, agent or app), reason, the changed IDs and an impact list.
  - **Memory layers** as typed entries: Requirements, Architecture, Project State, Task Memory and Knowledge (known issues,
    working solutions). Each entry has a status (`Verified` / `Assumed` / `Proposed` / `Outdated`), source, task and time.
- **Acceptance**
  - The store round-trips and survives restart.
  - Bad or oversized data is refused on load, like a bad board.
  - A revision can be read back but never rewritten.
  - Old projects open with an empty store.
- **Migration**: the existing `Project.Plan` becomes revision 1's summary. Requirement IDs are created the first time the Architect runs.
- **Security**: everything stored goes through `Redaction`. Size caps apply per layer. The file lives outside the workspace, so agents can't write it.
- **Tests**: unit tests for the store, revision immutability, caps, redaction and migration of an old board.

### Phase 2 — Validated agent contracts (Architect, Developer, Reviewer) — **implemented**

- **What it builds**
  - Built-in JSON schemas for each role:
    - **Architect**: requirements with IDs, decisions, components, conventions, commands, risks.
    - **Developer**: task id, status, summary, files changed, commands run with results, decisions, limitations, open issues and notes for the next task.
    - **Reviewer**: approved, tests run with pass/fail, problems by criterion and file, feedback.
  - The schemas go through `codex exec --output-schema` where supported, otherwise in the prompt. The app validates every answer.
    On a mismatch it asks once more with the error; a second mismatch fails the step.
  - The PM's task format gains requirement IDs, components, files, required tests, risk and deliverables, all validated against the blueprint.
- **Completion rule**
  - The Developer's `done` alone never completes a task. A task is Completed only by a valid Reviewer approval.
  - If the task lists required tests, that approval must have test evidence attached.
- **Acceptance**
  - A malformed answer never reaches the next agent.
  - The old `approved`/`feedback` review still parses.
- **Tests**: unit tests for each schema, the one retry, the completion rule and the PM's references to the blueprint. One e2e run with the fake Codex where the Developer first answers in the wrong shape.

### Phase 3 — Context Builder and memory updates (the token win) — **implemented**

- **What it builds**
  - **Context Builder**: deterministic C# that, for a role and task, selects:
    - the task's requirements by ID;
    - the decisions and constraints that apply;
    - the knowledge for the affected components;
    - the contract outputs of its dependencies;
    - the last feedback and the relevant known issues.
  - The selection is sized by a per-profile **context budget** in estimated tokens and characters (A3). When over budget,
    lower-priority items are summarized deterministically (titles and IDs kept, bodies dropped). Essential items are never cut.
  - **Freshness**: an item tied to files is marked `Outdated` when those files' hashes changed since the item was verified.
  - **Memory updates** come only from validated contract fields, applied by the app after each step.
- **Acceptance**
  - No prompt carries the full history, other tasks' outputs or source code.
  - Every included item is traceable to an ID.
  - The budget is never exceeded.
- **Tests**:
  - unit tests for selection per role, the budget, freshness, and that memory updates happen only from valid contracts;
  - token-size regression tests comparing prompts before and after on a fixed fixture;
  - tokens and cost per verified task, recorded and shown (A4).

### Phase 4 — Checkpoints, verification reuse and no-progress detection — **implemented**

- **What it builds**
  - **Checkpoints after every approved task.**
    - Parallel mode: the existing integration commits.
    - Waterfall mode: a **shadow Git repository** stored in app data that tracks the workspace without touching it. It needs `git.exe`;
      the fallback is a file snapshot of the changed files.
    - Restore returns files, board and memory to a checkpoint.
  - **Verification reuse**: a passed test result is stored with the hashes of the files it covered, the dependency manifests and
    lock files, the configuration and the environment (tool versions). It is reused only until any of these change (A5).
  - **No-progress detection** (configurable thresholds, A8): progress means a criterion newly passing, a different failure or a
    meaningful file change. Repeated identical failures with no progress stop the task as Blocked with the reason.
  - **External-change detection**: before each task, the workspace is compared with the last checkpoint. Changes nobody expected mark the
    related memory `Outdated` and are shown to the person.
- **Acceptance**
  - A restore can be undone.
  - No checkpoint ever writes inside the workspace's own `.git`.
  - Reused evidence is never older than its files.
- **Security**: the shadow repo path is validated like a worktree path, and restore is confirmed by the person. Checkpoints exclude
  secrets, credentials, personal data and temporary files: `.env*`, key and certificate files, credential stores, `node_modules`,
  build output and temp folders, plus a user-editable exclude list (A6).
- **Tests**: unit tests for checkpoint, restore, evidence invalidation and stall detection. One e2e restore in a Waterfall project.

### Phase 5 — Approval modes and interventions — **implemented**

- **What it builds**
  - **Approval modes**, independent of Waterfall and Parallel:
    - **Manual**: approve the plan and every task's completion.
    - **Supervised**: today's behavior.
    - **Autonomous**: the plan is auto-approved after validation.
    - All modes keep within the budget and the run and review-round limits.
  - A mode change, and every intervention, is accepted at any time and applied at the earliest safe boundary (A7).
  - **Interventions**, each recorded as a revision or memory entry:
    - inject feedback (to the current or next task);
    - change task priority;
    - add or modify a requirement;
    - request an architecture change, which re-runs the Architect on a diff only;
    - edit or mark memory entries.
- **Acceptance**
  - Completed work is kept after any intervention.
  - Autonomous never pushes or merges into the user's branch: the Parallel merge stays a human approval.
- **Tests**: unit tests for each mode's gates and for a mode switch mid-run. An e2e with Manual approval of one task.

### Phase 6 — Change management (bugs and changes after completion) — **implemented**

- **What it builds**
  - **Report bug** and **change request**, also on a Completed project.
  - **Impact analysis** in C#: requirement IDs, components and files map to the affected tasks, decisions and evidence.
  - Only the affected verification is invalidated.
  - Focused corrective tasks are created, through approval in Manual or Supervised mode.
  - Once they are verified, the blueprint gets a revision and the project returns to Completed.
- **Acceptance**
  - Nothing unaffected is re-run.
  - The impact list is shown before any work starts.
- **Tests**: unit tests for impact analysis on a fixture graph. One e2e for a bug on a finished Waterfall project.

### Phase 7 — Live project dashboard — **implemented**

- **What it builds**: extend the Project panel, all from authoritative state:
  - phase and iteration;
  - current and upcoming tasks;
  - active agents and their live log;
  - changed files per task;
  - test and review results;
  - decisions;
  - blueprint revisions with their diffs;
  - the memory inspector and editor;
  - tokens and cost;
  - blockers with the actions available for each.
- **Acceptance**: every figure comes from the store or board, never from parsing agent prose.
- **Tests**: e2e tests for each view. The existing project suites stay green.

## Order and dependencies

- 1 → 2 → 3 is the core. Phase 3 delivers the token savings and needs phases 1 and 2.
- 4 needs 1. It can run in parallel with 3 if wanted.
- 5 needs 2. It is simplest after 4, because restore is one of its actions.
- 6 needs 1, 3 and 4.
- 7 grows with each phase: every phase adds its own view, and phase 7 finishes the rest.

## Main risks

- **`--output-schema` support** in the installed Codex version, including on `exec resume`. Check this first in Phase 2; the fallback is
  the schema in the prompt plus app-side validation.
- **Over-strict contracts** could stall agents. Limits are generous, with one retry and a clear error.
- **The shadow Git repository** needs `git.exe` even for Waterfall projects. The fallback is file snapshots, which are slower and have no diffs.
- **Scope**: this is 7 plans, each of about Part 1's size. Shipping 1–3 first gives most of the value.
