# Phase 2 — Validated agent contracts (design)

Status: **draft for approval**. Implements Phase 2 of `2026-12-05-part2-roadmap.md` (amendments A1–A9 bind it) on top of Phase 1 / 1.1
(`2026-12-05-phase1-project-store-design.md`).

## Intent

Today the Architect and the Developer answer in free text, and a task is completed on the Reviewer's word alone. Phase 2 makes every
answer of a project's agents a **contract**: a JSON object of a fixed shape that the app validates before anything uses it. A malformed
answer never reaches the next agent. The Architect's plan becomes blueprint items with IDs. The Project Manager's tasks point at
those IDs. A task is completed only by a valid Reviewer approval, with test results when the task names tests. Phase 3 (Context Builder) is
built on these contracts.

## Goals

- **G1 Four contracts, built in and versioned (`v1`).** The schemas are strict: every property is required and nothing else is allowed.
  An empty list or an empty string means "none".
  - **Architect** `{summary, components[{name, responsibility, requirements[R-IDs], files[]}], interfaces[{name, between[], description}],
    dataModel[{name, description}], decisions[{decision, reason, requirements[]}], constraints[{constraint, kind: security|technical|convention}],
    commands{build, test, run}, risks[], order[]}`
  - **Project Manager** (the existing plan, extended per task): `requirements[R-IDs], components[C-IDs], files[], tests[], risk: low|medium|high,
    deliverables[]` beside today's fields.
  - **Developer** `{status: done|blocked, summary, filesChanged[], commands[{command, outcome: passed|failed|not-run, note}], decisions[],
    limitations[], openIssues[], notesForNext}`
  - **Reviewer**, for one task: `{approved, tests[{test, result: passed|failed|not-run, details}], problems[{criterion, file, problem}], feedback}`
    (`criterion` = the acceptance criterion's number, 0 = general). For the final review: `{approved, problems[{requirement, problem}], feedback}`.
  - Agents are never asked for what the app already knows, such as the task id, the agent or the round.
- **G2 Delivery through Codex.** The installed Codex (0.172.0) accepts `--output-schema <file>` on `exec` and on `exec resume`.
  - The app writes each schema once to `<app data>\schemas\<contract>-v1.json` and passes its path.
  - The path is validated like `--cd` (no quotes, no cmd.exe metacharacters). If it fails, the flag is left out and the app-side validation
    still applies.
  - The prompt carries only one short line naming the fields, never the schema itself: few extra tokens.
- **G3 Deterministic validation (C#).**
  - Parsing: the JSON object from the first `{` to the last `}`, then the shape and the limits.
  - Every ID must exist and be active in the blueprint (R, C).
  - Paths must be relative and stay inside the project, as in Phase 1.
  - Texts are redacted.
  - Essential texts (requirements, acceptance criteria, security constraints) are never cut. Too long is a mismatch, not a cut.
- **G4 One correction, then the step fails.**
  - On a mismatch the role runs **once more**, with the validation error.
    - The Developer's second run is a read-only reformat run: its previous answer and the error. No work is redone.
    - Every other role reruns its prompt with the error appended.
  - A second mismatch fails the step:
    - Architect or Project Manager: the project is **Failed**, saying why (as for a refused plan today).
    - Developer or Reviewer: the task is **Blocked**, saying why (as for an invalid review today).
  - Both runs are recorded, counted in usage and cost, and pass the budget gate.
- **G5 The Architect's contract becomes the blueprint (A1, A2).**
  - **Accepted contract:**
    - The app commits one revision (author `agent-N/architect`, reason `Architect plan`). It removes the active non-requirement items and
      adds the new components (C), interfaces (I), data model (M), decisions (D) and constraints (K), all **Proposed**. Security
      constraints are essential.
    - Refs to unknown R-IDs are a mismatch.
    - `Project.Plan` becomes a deterministic rendering of the contract, so the board, the approval screen and the plan memory entry work
      as before.
  - **The person approves the plan:** the memory's `Observe` (idempotent and crash-safe, like Phase 1) commits `Plan approved` (author
    `user`), which makes those items **Verified**.
  - **The plan is rejected or the project restarted:** `Observe` commits `Plan outdated` (author `app`), which removes them.
  - **Loading a file (amends 1.1):** a Verified non-requirement item stands only when a `Plan approved` revision by `user` made it Verified.
    Requirements stay Assumed (a person confirms them in Phase 5).
- **G6 The Project Manager points at the blueprint.**
  - Each task carries:
    - `Requirements` (active R-IDs; may be empty: uncovered requirements show in the coverage warning, never a refusal);
    - `Components` (active C-IDs);
    - `Files`, `Tests` and `Deliverables` (≤ 10 each, ≤ 300 characters each);
    - `Risk`.
  - These are validated in `ProjectManager.Apply` against the blueprint, stored on the task, and shown on the plan approval and the task card.
  - **Coverage:** requirements that no task (and no component) references are listed above the Approve button as a warning. The person decides.
- **G7 The Developer's contract.**
  - `done` → the review, as today.
  - `blocked` → the task is Blocked with the Developer's reason, and **no review is run** (one agent run saved).
  - The contract is stored on the task (`TaskItem.Report`).
  - `TaskItem.Result` becomes its deterministic rendering (summary, files, commands, open issues), so every prompt that quotes a result
    keeps its shape and size limits.
- **G8 The completion rule.**
  - A task is Completed only by a valid Reviewer approval.
  - When the task lists `Tests`, the approval must report every one of them as `passed`. Matching is by normalised text
    (case and whitespace).
    - If one is missing or not passed, the approval is a mismatch and gets one correction.
    - If it is still missing, the task is sent back (a normal correction round), with the missing evidence as the feedback.
  - Tasks with `Tests` are never left to the final review (the Economy profile's deferral).
  - The old `{approved, feedback}` answer still parses: tests only, and outside projects.
  - The final review's problems name R-IDs; a corrective plan (Parallel) gets them as data.
- **Scope:** contracts apply in **project runs** (Waterfall and Parallel). The director sets `TaskRunOptions.Contracts`. Manual Task Board
  runs and canvas runs are unchanged.

## Non-goals (Phase 2)

- Memory updates from contract fields (open issues, decisions → knowledge): Phase 3.
- The Context Builder and context budgets: Phase 3.
- The app running tests itself, and test-evidence invalidation: Phase 4. In Phase 2, "evidence" is the Reviewer's reported test results.
- Editing the blueprint by hand, or confirming requirements: Phase 5.

## Anti-goals

- A task completed on an agent's claim without a valid Reviewer approval.
- A malformed or unvalidated answer passed to the next agent.
- An essential text cut, or a schema repeated in full in every prompt.
- A second correction loop, or a retry that redoes a Developer's work.
- Any change to manual Task Board runs, canvas runs, sandboxes, sessions or security checks.

## Compatibility

- Old boards and projects load unchanged: every new field is optional.
- A project in progress continues:
  - in Execution, its tasks without references run with the Developer and Reviewer contracts;
  - a plan without blueprint items is shown as before.
- A project of the previous version that is still at the Architect gets the contract on its next run.
- Sessions: `--output-schema` is passed on `exec resume` too, so session reuse keeps working.

## Tokens (A3, A4)

- The schema travels as a Codex argument, not prompt text.
- A blocked Developer saves a review.
- Corrections happen only on a mismatch. With an enforced schema a shape mismatch is rare; most mismatches are semantic (an unknown ID,
  missing test results).
- The rendered plan and results keep the profile's limits, so prompts do not grow.

## Decided by Claude (may be changed)

- **Projects only.** The Task Board's manual runs keep free-text answers, so a hand-built workflow does not suddenly need contracts.
- **Coverage is a warning, not a refusal.** Headings become requirements (Phase 1), and refusing them would stall the Project Manager.
- **Approving the plan verifies the Architect's items.** The person's approval is the evidence: it is recorded as a `user` revision.
- **A blocked Developer skips the review.** There is nothing to review, and a run is saved.
- **The tests use fakes that behave like an enforced schema.** The fake Codex and the in-process test agents fill a schema's missing fields
  with empty values, as Codex's structured output would. Existing fixtures keep working, and `STUBRAW` turns this off to test a wrong shape.

## Tests

- **New unit project `Contracts.Tests`:** each schema's parser and validator (good, wrong shape, unknown ID, path, limits, redaction,
  never cut), renderings, the legacy review.
- **`AIOrchestrator.Tests`:** the codex command carries `--output-schema "<file>"` on `exec` and on `exec resume`; the schema file is
  written once and validated; an invalid path leaves the flag out.
- **`ProjectMemory.Tests`:** the Architect revision, `Plan approved` / `Plan outdated` through `Observe`, and the load rule for Verified items.
- **`TaskRunner.Tests`:** the Project Manager's new fields validated against the blueprint, the one correction, and coverage.
- **`Waterfall.Tests` and `Worktrees.Tests`:** a full project with contracts; Developer `blocked` skips the review; the completion rule
  with and without test results; a second mismatch blocks or fails; the final review's R-IDs reach the corrective plan (Parallel).
- **New `e2e46`:**
  - the Developer first answers in the wrong shape (`STUBRAW`) and the correction makes it pass;
  - the plan approval shows components and a coverage warning;
  - a task with `Tests` and no reported results is sent back;
  - every run carries `--output-schema` with an existing file.
- **Regression:** the suites that run projects (e2e39, e2e43, e2e44, e2e45), not the full e2e regression.
