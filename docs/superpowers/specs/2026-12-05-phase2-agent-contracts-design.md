# Phase 2 — Validated agent contracts (design)

Status: **approved with amendments (2026-12-06); implemented** on `feature/agent-contracts` (plan `docs/superpowers/plans/2026-12-05-phase2-agent-contracts.md`; tests: unit suites and e2e46). Not merged. Implements Phase 2 of `2026-12-05-part2-roadmap.md` (amendments
A1–A9 bind it) on top of Phase 1 / 1.1 (`2026-12-05-phase1-project-store-design.md`). The review amendments of 2026-12-06 are folded in
below and listed at the end.

## Intent

Today the Architect and the Developer answer in free text, and a task is completed on the Reviewer's word alone. Phase 2 makes every
answer of a project's agents a **contract**: a JSON object of a fixed shape that the app validates before anything uses it. A malformed
or self-contradicting answer never reaches the next agent.
- The Architect's plan becomes blueprint items with IDs.
- The Project Manager's tasks point at those IDs, and every mandatory requirement is covered by a task or explicitly deferred.
- Acceptance criteria and required tests get stable IDs.
- A task is completed only by a valid Reviewer assessment that accounts for every one of them.
- What an agent *reports* is kept apart from what the app *observed*.

Phase 3 (Context Builder) is built on these contracts.

## States: Proposed, Approved, Verified (amends Phase 1.1)

Three states that never stand in for one another:

| State | Meaning | Who sets it |
|---|---|---|
| **Proposed** | An agent proposed it. Nobody has accepted it. | The app, for an agent's answer (the Architect's items, a plan waiting for approval) |
| **Approved** | A person accepted it. Approval says nothing about whether it works. | The app, when the person approves the plan (author `user`) |
| **Verified** | The app itself observed it: a state of the board, or an exit code Codex reported. | The app, only for observed facts |

- **What can be Verified.** A memory entry can be Verified only when it is a fact the app derives from the board: a completed task, a
  blocked task, the completion. A blueprint item cannot be Verified in Phase 2.
- **What can never be Verified.** An agent's claim (a reported test result, the final review's findings, a Developer's report) is never
  Verified.
- **The plan entry** of the memory is Approved once the person approves the plan (Phase 1.1 made it Verified).
- **The final review's findings** are Assumed (Phase 1.1 made them Verified).
- **Files from Phase 1.1** are migrated on load: a Verified plan entry becomes Approved, a Verified `final:` entry becomes Assumed.
- **Load rule:** an Approved blueprint item stands only when a `Plan approved` revision by `user` made it Approved. Otherwise it is read as
  Proposed, with a correction. An Approved entry other than the plan is read as Assumed.

## Goals

- **G1 Five contracts, built in and versioned (`v1`).** The schemas are strict: every property is required and nothing else is allowed.
  An empty list or an empty string means "none".
  - **Architect** `{summary, components[{name, responsibility, requirements[R-IDs], files[]}], interfaces[{name, between[], description}],
    dataModel[{name, description}], decisions[{decision, reason, requirements[]}], constraints[{constraint, kind: security|technical|convention}],
    commands{build, test, run}, risks[], order[]}`
  - **Project Manager** `{tasks[…], deferred[{requirement, reason}]}`.
    - Each task keeps today's fields (key, title, description, priority, complexity, acceptanceCriteria, dependsOn, agent).
    - It adds `requirements[R-IDs], components[C-IDs], files[], tests[], risk: low|medium|high, deliverables[]`.
  - **Developer** `{status: done|blocked, summary, filesChanged[], commands[{command, outcome: passed|failed|not-run, note}], decisions[],
    limitations[], openIssues[], notesForNext}`
  - **Reviewer**, for one task: `{approved, criteria[{id, met, details}], tests[{id, result: passed|failed|not-run, details}],
    problems[{criterion, file, problem}], feedback}`. `criterion` is an acceptance-criterion ID, or `""` for a general problem.
  - **Final review** `{approved, problems[{requirement, problem}], feedback}`.
  - Agents are never asked for what the app already knows, such as the task id, the agent or the round.
- **G2 Delivery through Codex, and without it.** The installed Codex (0.172.0) accepts `--output-schema <file>` on `exec` and on `exec resume`.
  - The app writes each schema once to `<app data>\schemas\<contract>-v1.json` and passes its path.
  - The path is validated like `--cd` (no quotes, no cmd.exe metacharacters).
  - **Enforced** (the flag is passed): the prompt carries one short line naming the fields, never the schema.
  - **Not enforced** (the path is unusable, or the schema file cannot be written): the flag is left out. The prompt then carries the
    contract's compact template (`Contracts.Instructions(kind, enforced: false)`): every field, its allowed values and the rules, in a
    few hundred characters. The app's validation is exactly as strict either way.
- **G3 Deterministic validation (C#).**
  - Parsing: the JSON object from the first `{` to the last `}`, then the shape and the limits.
  - Every ID must exist and be active: R and C in the blueprint, AC and T on the task.
  - Paths must be relative and stay inside the project, as in Phase 1.
  - Texts are redacted.
  - **Nothing essential is cut.** Requirements, acceptance criteria, required tests, security constraints and a contract's own fields are
    never shortened. Too long is a mismatch, not a cut.
- **G4 One correction, then the step fails.**
  - On a mismatch the role runs **once more**, with the validation errors (all of them, never shortened).
  - **The Developer's correction is a read-only reformat run.**
    - It gets its **whole** previous answer, the errors, and the commands the app observed in its run. It is told to use only those
      facts, to put empty values (or `not-run`) where a fact is missing, and not to run anything or change any file.
    - An answer too long to reformat (over `ContractStep.MaxReformatInput` = 50,000 characters) is never cut: the step fails, saying why.
    - **No invented facts:** every `filesChanged` entry and every command with an outcome in the reformatted answer must appear in the
      previous answer or among the observed commands. Anything else is a mismatch.
  - Every other role reruns its prompt with the errors appended. Its work is read-only, so nothing is redone.
  - A second mismatch fails the step:
    - Architect or Project Manager: the project is **Failed**, saying why (as for a refused plan today).
    - Developer: the task is **Blocked**, saying why.
    - Reviewer: see G8.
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
    `user`), which makes those items **Approved**, never Verified.
  - **The plan is rejected or the project restarted:** `Observe` commits `Plan outdated` (author `app`), which removes them.
- **G6 The Project Manager points at the blueprint, and covers every mandatory requirement.**
  - Each task carries:
    - `Requirements` (active R-IDs);
    - `Components` (active C-IDs);
    - `Files`, `Tests` and `Deliverables` (≤ 10 each, ≤ 300 characters each);
    - `Risk`.
  - **Mandatory requirements.** A requirement is mandatory unless:
    - it is a Markdown heading;
    - it is a lead-in that ends with `:`;
    - or it says it is optional (`optional`, `nice to have`, `if time permits`).
    - This is deterministic: `RequirementText.IsMandatory`.
  - **Coverage is required.** Every mandatory requirement must be named in the `requirements` of at least one task of the plan, or be listed
    in `deferred` with a reason.
    - A component's refs do not count: only tasks implement.
    - An uncovered requirement is a mismatch: one correction, then the project fails.
    - Deferred requirements are kept on the project (`ProjectInfo.Deferred`) and shown above the Approve button. The person decides.
  - **A corrective plan** (Parallel, after a rejected final review) must cover, or defer, the R-IDs that the final review's problems named.
  - The fields are validated in `ProjectManager.Apply` against the blueprint, stored on the task, and shown on the plan approval and the
    task card.
- **G7 Stable IDs for acceptance criteria and required tests.**
  - **IDs.** Each task's acceptance criteria get `AC1`, `AC2`, … and its required tests `T1`, `T2`, …, in order, when the task is created.
  - **Stability.** An ID never changes and is never reused within its task:
    - editing a task keeps the ID of every criterion whose text is unchanged;
    - a new or changed text gets the next number.
  - **Old boards** get `AC1..n` on load. They have no tests.
  - **Prompts.** They show the IDs (`[AC1] …`, `[T1] …`), and the Reviewer answers by ID.
- **G8 The Developer's report, the Reviewer's assessment and the completion rule.**
  - **Developer.**
    - `done` → the review, as today.
    - `blocked` → the task is Blocked with the Developer's reason, and no review is run: nothing is completed.
    - The report is stored on the task (`TaskItem.Report`). `TaskItem.Result` becomes its deterministic rendering, so every prompt that
      quotes a result keeps its shape and size limits.
  - **Every completed project task has a valid Reviewer assessment.** The Economy profile no longer leaves simple tasks to the final
    review in project runs.
  - **A valid approval** (`approved: true`):
    - reports every acceptance criterion of the task as `met`;
    - reports every required test as `passed`;
    - lists no problem;
    - is not contradicted by an observed result (below).
    - Anything else is a **contradictory approval**: a mismatch, which gets one correction.
    - A contradictory approval after the correction is **rejected**: the task is sent back (a normal correction round), with the
      contradictions as the feedback.
    - A rejection (`approved: false`) must name a problem or give feedback.
    - Any other second mismatch Blocks the task.
  - **Observed evidence.**
    - **Capture.** The app keeps the commands Codex reports running in the Developer's and the Reviewer's runs (`command_execution`
      events): the command line (redacted) and its exit code, the role, the round and the time. They are stored on the task
      (`TaskItem.Evidence`, the latest 50). No test is ever run by the app.
    - **Matching.** A required test matches an observed command when the command contains the test's text (normalised: case and
      whitespace).
    - **Contradiction.** When the latest matching command of the current round failed (exit code ≠ 0), a reported `passed` is a
      contradiction.
  - **Test results on the task.** At completion each required test is stored (`TaskItem.TestResults`) with the reported result and,
    separately, the observed one:
    - `observed: passed (exit 0)` when a matching command succeeded in the round;
    - otherwise `reported only`.
    - Only the observed one is evidence. The task card shows both.
- **G9 The final review names requirements.**
  - Its problems name R-IDs. An approval that lists problems is contradictory.
  - The findings are kept as data (`ProjectInfo.FinalRequirements`), and a corrective plan (Parallel) must address them (G6).
- **G10 Redaction is fast on any input.**
  - Two credential rules took quadratic time on long unbroken text: `\w+://` without an anchor, and `\b[\w.-]*<secret word>`. For example,
    20,000 `a-` pairs took 1.3 seconds and 200,000 would take minutes.
  - They are rewritten to match the same texts in linear time. The URL scheme is bounded and anchored, and the secret-assignment rule
    starts at the secret word, keeping the name before it.
  - A regression test redacts 200,000-character texts of every shape in well under a second each.
- **Scope:** contracts apply in **project runs** (Waterfall and Parallel). The director sets `TaskRunOptions.Contracts`. Manual Task Board
  runs and canvas runs are unchanged.

## Non-goals (Phase 2)

- Memory updates from contract fields (open issues, decisions → knowledge): Phase 3.
- The Context Builder and context budgets: Phase 3.
- The app running tests itself, and invalidating evidence when files change: Phase 4. In Phase 2 the evidence is what Codex reports.
- Editing the blueprint by hand, or confirming requirements: Phase 5.

## Anti-goals

- A task completed without a valid Reviewer assessment, or with an unmet criterion or a failed required test.
- An agent's claim recorded or shown as Verified, or a reported test result shown as observed.
- A malformed, contradicting or unvalidated answer passed to the next agent.
- An essential text cut, a correction that invents facts or redoes a Developer's work, or a schema repeated in full in every prompt.
- A second correction loop.
- Any change to manual Task Board runs, canvas runs, sandboxes, sessions or security checks.

## Compatibility

- Old boards and projects load unchanged: every new field is optional, and old tasks get criterion IDs on load.
- A project in progress continues:
  - in Execution, its tasks without references run with the Developer and Reviewer contracts;
  - a plan without blueprint items is shown as before;
  - coverage is checked only when the Project Manager plans.
- A project of the previous version that is still at the Architect gets the contract on its next run.
- Tasks whose review an earlier version left to the final review stay as they are. The final review still checks them, as before.
- Sessions: `--output-schema` is passed on `exec resume` too, so session reuse keeps working.

## Tokens (A3, A4)

- The schema travels as a Codex argument, not prompt text. Only without enforcement does the prompt carry the compact template.
- A blocked Developer saves a review.
- Corrections happen only on a mismatch. With an enforced schema a shape mismatch is rare; most mismatches are semantic (an unknown ID,
  an uncovered requirement, a contradictory approval).
- The Reviewer's prompt adds the IDs and only the observed commands that match a required test, so it need not run them again.
- The rendered plan and results keep the profile's limits, so prompts do not grow.
- The Economy profile's deferred reviews are given up in projects (G8). That costs one review run per simple task.

## Decided by Claude (may be changed)

- **Projects only.** The Task Board's manual runs keep free-text answers, so a hand-built workflow does not suddenly need contracts.
- **Mandatory requirements** are every requirement except headings, lead-ins ending with `:` and those that say they are optional.
  Headings are requirements since Phase 1, and requiring a task for each would stall the Project Manager.
- **A blocked Developer skips the review.** There is nothing to review, and a run is saved.
- **Test matching is by containment** of the normalised test text in the observed command. A test written as a description ("totals are
  correct") never matches, so it stays "reported only". That is honest, not a failure.
- **Fakes.** The fake Codex and the in-process fakes keep the earlier fixtures working by behaving like a cooperative model with an
  enforced schema. They fill missing fields, take requirement IDs and the AC/T IDs from the prompt, and turn a legacy `notes` into
  `feedback`. Every contract test switches this off (`STUBSTRICT`, `Strict = true`) and gives complete answers.

## Tests

- **New unit project `Contracts.Tests`:**
  - each schema's parser and validator: good, wrong shape, unknown ID, path, limits, redaction, never cut;
  - contradictory approvals and rejections without a reason;
  - the observed-evidence contradiction;
  - the instructions with and without enforcement;
  - renderings.
- **`AIOrchestrator.Tests`:**
  - the codex command carries `--output-schema "<file>"` on `exec` and on `exec resume`;
  - the schema file is written once and validated, and an invalid path leaves the flag out;
  - the redaction speed and the unchanged redaction results.
- **`AgentActivity.Tests`:** a command's exit code reaches the activity event.
- **`ProjectMemory.Tests`:**
  - the Architect revision;
  - `Plan approved` (Approved, not Verified) and `Plan outdated` through `Observe`;
  - the load rules, and the migration of Phase 1.1 files.
- **`TaskBoard.Tests`:** criterion and test IDs, their stability on edit and on load, and the new fields round-trip.
- **`TaskRunner.Tests`:**
  - the Project Manager's new fields validated against the blueprint;
  - coverage and deferral;
  - the one correction.
- **`Waterfall.Tests` and `Worktrees.Tests`** (strict fakes):
  - a full project with contracts;
  - Developer `blocked` skips the review;
  - contradictory approvals are corrected, then sent back;
  - the observed evidence is stored, and a reported pass contradicted by an observed failure is not accepted;
  - Economy reviews every task;
  - a second mismatch blocks or fails;
  - the final review's R-IDs reach the corrective plan (Parallel).
- **New `e2e46`** (strict fake):
  - a Developer first answers in the wrong shape and the read-only correction makes it pass;
  - the plan approval shows components, coverage and a deferral;
  - an approval without its required test result is corrected, then sent back;
  - the task card shows observed and reported test results;
  - every run carries `--output-schema` with an existing file.
- **Regression:** the suites that run projects (e2e39, e2e43, e2e44, e2e45), not the full e2e regression.
- **Final review:** one independent review of Phase 1.1 and Phase 2 together (`7688d60..HEAD`).

## Review amendments (2026-12-06)

1. Proposed, Approved and Verified are separate states (section States).
2. Every mandatory requirement is covered by a task or explicitly deferred; component refs do not count (G6).
3. Acceptance criteria and required tests have stable IDs (G7).
4. Every completed project task has a valid Reviewer assessment, Economy included (G8).
5. Agent-reported test results are kept apart from observed execution evidence, captured from Codex's command events without extra runs (G8).
6. An unsupported claim is never Verified (section States).
7. Contradictory approvals, failed required tests and unmet criteria are rejected (G8).
8. A format correction cuts nothing essential, invents no facts and repeats no implementation (G4).
9. Without schema enforcement the prompt carries the compact contract, and the validation is as strict (G2).
10. Contract tests run with the fakes' automatic filling switched off (Decided by Claude, Tests).
11. The redaction performance issue is fixed, with a regression test (G10).
12. The final review covers Phase 1.1 as well (Tests).
