# Phase 6 — Change management (bugs and changes, during and after completion): plan (for approval, nothing implemented)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (Native execution) to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** the person reports a bug or asks for a change at any time (also on a Completed project); C# works out, without AI, exactly what it touches; only that is re-opened, re-tested and re-verified; everything else stays as it is.

**Architecture:** a `Change` is a new kind of the existing Phase 5 request (same queue, same boundaries, same stale-revision rule). `ImpactAnalysis` is a pure function over data the app already stores (requirement IDs, components, task dependencies, planned and changed files, memory entries, test evidence). The corrective tasks are built from a template by C# (no AI), shown with the impact list, approved according to the approval mode, and run by the existing runner, Reviewer, checkpoints and evidence.

**Tech Stack:** C# / .NET 10 / Blazor; JSON in the board file; Node e2e with the fake Codex.

**Spec:** `docs/superpowers/specs/2026-12-05-part2-roadmap.md` (Phase 6, A1–A9). Builds on Phases 1–5.

## Global constraints
- The approved Blueprint is the Single Source of Truth (A1): a requirement change is a blueprint revision by the person (the Phase 5 path, refused when its base revision is stale); a bug never rewrites the blueprint, it is a deviation from it. Only validated C# commits revisions and memory entries (A2).
- **AI calls: none for reporting, analysis, corrective-task creation, invalidation or regression selection.** The only AI work is the normal Developer + Reviewer run of each corrective task (the Reviewer stays mandatory) and the explicit, optional "Ask with AI" of Phase 5.
- Security unchanged (A9): report text is data (redacted, cut, never an instruction); external-action authorization, sandbox settings, the Parallel merge approval and architecture-change approval stay as in Phase 5; nothing pushes or deploys; hinted file paths must be inside the workspace (`CheckpointPolicy.Listed`).
- Completed work is never reset: unaffected tasks, their memory entries, evidence and checkpoints are not touched; the only way back stays Phase 4's Restore. Limits, budget and review-round limits hold.
- Old projects load unchanged (no changes recorded).

## Design

**1. Reporting.** `InterventionKind` gains `Bug` and `Change` (explicit form in the steer panel: text, optional hints — requirement IDs, task IDs, component names, file paths; no free-text parsing of actions). Stored in the board (`ProjectInfo.Changes`, ids CH1…, bounded to 100, validated on load): kind, text, hints, the blueprint revision seen, status `Reported → Analysed → Approved → Fixing → Verified` (or `Dismissed`), the impact snapshot, the corrective task ids. Accepted at any time: while an agent runs it waits for the next boundary (Phase 5); on a Completed/Stopped project it is analysed at once. A change that touches a task not yet Completed does not create a task: that task gets it as `PersonFeedback` (Phase 5), so unfinished work is corrected in its own run.

**2. Impact analysis** (`ImpactAnalysis.Compute(board, memory, evidence, change)`, pure, deterministic, unit-tested on a fixture graph). Seeds: the hinted IDs/files, plus IDs and file paths found in the text by exact patterns (`R\d+`, `task-\d+`, `C\d+`, paths that exist in the project) — no language guessing. Then:
- **Direct** tasks: Completed tasks whose `Requirements`, `Components`, `Files` or reported `FilesChanged` contain a seed.
- **Dependent** tasks (transitive `Dependencies` of a direct task): *at risk* — they stay Completed and verified; they are only re-tested (below), never re-implemented or invalidated unless the fix really changes a file they own (checked after the fix, from the observed changed files).
- **Memory entries** (the completion entries of the direct tasks, decisions/known issues naming the same components) and **evidence records** (of the direct tasks, or whose fingerprinted files include a changed file).
- Nothing matched → it says so and asks the person to name a requirement, task, component or file; it never guesses.
The result (requirements, components, files, tasks by level, entries, evidence) is stored with the change and shown **before any work starts**.

**3. Corrective tasks** (`CorrectiveTasks.Build(change, impact)`, template, no AI): one focused task per direct *cluster* (tasks sharing a requirement are one task), state `Proposed`: title `Fix: <first words of the report>`, description = the report (redacted, cut), acceptance criteria = "the reported problem no longer occurs" + the original criteria IDs of the affected tasks that must still hold, `Requirements/Components/Files` copied from the direct tasks, required tests = the direct tasks' tests (re-numbered, source kept). External-action detection (Phase 5) runs on the text. Optional later: a person-triggered "Plan with AI" (decision 2).

**4. Approval by mode (same gates as Phase 5, no new mode).**
| | Manual | Supervised | Autonomous |
|---|---|---|---|
| Impact + corrective plan | person approves | person approves | approved automatically **only when** analysis matched something, no external action is named and no component/decision changes |
| Each corrective task | waits for Accept (Phase 5) | automatic after the Reviewer | automatic |
| Component/decision change, Parallel merge | human | human | human (architecture path of Phase 5) |
After approval the run **continues by itself** (a Completed project is reopened to Execution; no extra "Continue" needed); when every corrective task is verified the project returns to **Completed**.

**5. Selective invalidation — at approval, only for what is affected.** Direct tasks' completion entries → `Outdated` ("change CH2 reported: …", by app); their evidence records get `InvalidatedBy = CH2` (new optional field; the record stays for history, `Reusable()` skips it, so exactly those tests re-run); the tasks themselves stay `Completed`. Unaffected tasks, entries, evidence: untouched. A direct task's entry becomes `Verified` again **only** when the corrective task has been approved by the Reviewer **and** the regression evidence for that task's required tests was captured after the fix (the app verifies, never the person or an agent); otherwise it stays Outdated and is listed as "not re-verified".

**6. Regression of the affected functionality.** The corrective task carries the direct tasks' required tests; the existing Phase 4 evidence capture records each run. After the fix, C# compares the **observed** changed files with the *dependent* tasks' files: dependents that overlap get one automatic "re-check" task (tests only, no code change); at most 2 generations, then the person decides. Tests of everything else are not run.

**7. Blueprint and completion.** Change request: the requirement is changed by the person's revision (Phase 5 path) when the plan is approved, so the corrective tasks and the Reviewer work against the new truth (decision 1). Bug: no revision; a known-issue memory note is added and becomes `Verified: fixed by task-N` when the fix is verified. A checkpoint is taken after each corrective task (Phase 4). The full AI final review is **not** repeated after a corrective cycle (the per-task Reviewer + regression evidence cover it); the person can still ask for it (decision 3).

**8. Project Chat and controls.** `ProjectSnapshot` gains the changes and their impact; the chat answers, from stored data and with no AI call: what changes are open, what CH2 affects, what was re-verified and what not, which tests were re-run and which were not, what waits for me. "Ask with AI" context includes the change's impact lines. Report/approve/dismiss are explicit buttons in the existing steer panel (never triggered by chat text).

## Tasks (Native execution, TDD, each ends with a commit)
1. **Change model, queue, storage** — `Changes.cs` (`Change`, status, hints), `InterventionKind.Bug/Change`, `TaskBoard.ReportChange/DismissChange`, load validation, bounds, redaction, stale-revision refusal. *Tests:* round-trip, old file loads, bounded, secrets redacted, hint paths outside the workspace refused.
2. **ImpactAnalysis** — pure function per Design 2. *Tests (fixture graph):* by requirement / component / file / task id / text pattern; dependents are at-risk only; nothing matched says so; unaffected tasks never listed; deterministic order.
3. **CorrectiveTasks + approval** — template builder, clustering, mode gates, Autonomous validation, external-action check, `ApproveChange` reopens a Completed project. *Tests:* each mode, Autonomous waits for the person when nothing matched or an action is named, architecture-level change takes the Phase 5 path, ids never reused.
4. **Selective invalidation and re-verification** — `ProjectMemory.MarkTasksOutdated` (exists), `EvidenceRecord.InvalidatedBy`, `Reusable()`, re-verify rule. *Tests:* only affected entries/evidence change; unaffected evidence is reused (not re-run); entry Verified only after Reviewer + fresh evidence.
5. **Regression and observed impact** — corrective tests carried over, post-fix dependent check, re-check task (cap 2). *Tests:* a fix that touches a dependent's file creates one re-check; one that does not creates none.
6. **Run integration** — Completed ⇄ Execution transitions, automatic continuation per mode, no repeated final review, change during a run becomes feedback/boundary work, Restore and Stop interplay. *Tests:* Waterfall + Parallel fixtures; nothing runs twice; Stop mid-fix resumes.
7. **Chat + UI** — snapshot lines, deterministic answers, steer-panel forms, impact list and approve/dismiss. (Razor/CSS kept small.)
8. **e2e50 + docs** — a bug on a finished Waterfall project: the impact list appears before any agent call; Manual approval; only the affected tests re-run (agent-call log and evidence); unaffected task's memory/evidence untouched; project returns to Completed; Autonomous variant; chat answers with no agent call. README, tests/README, CATALOG. Focused suites only (new `Change.Tests`, Approval, Waterfall, e2e44–e2e50).

## Review focus (tests pin each)
- A report on a task that is still running must not interrupt or duplicate it (feedback at the boundary).
- Two reports on the same task/requirement: one corrective task each is not created twice; the second is merged into the first's analysis or refused as a duplicate, never silently dropped.
- A report whose text says "push", "deploy" or "approve" never acts; a corrective task naming an external action needs the Phase 5 authorization in every mode.
- A change reported while the project is Stopped after a restore, or Completed in Parallel mode (merge still human).
- Restart with a change half-way (analysed, approved, task running): nothing lost, nothing applied twice.

## Decisions for your approval
1. **Blueprint revision timing (differs from the spec's wording):** a change request's requirement revision is committed **when the plan is approved**, not after verification, so the Blueprint stays the truth the work is checked against; bugs get a memory note, not a revision. *Recommended.* Alternative (spec wording): revision after verification.
2. **Corrective task wording:** template only, no AI. *Recommended.* Alternative: an explicit, person-triggered "Plan with AI" (one Project Manager call with the impact list only).
3. **Final AI review after a corrective cycle:** not repeated by default (per-task Reviewer + regression evidence), available on request. *Recommended.*
4. **Dependents of an affected task:** *at risk*, re-tested only when the fix really touches their files; not invalidated up front. *Recommended.* Alternative: invalidate them all (more re-runs).

**Estimated effort:** a little more than Phase 5's interventions part; no new storage file, no new agent. Main risks: reopening a Completed project (status/phase transitions, Parallel integration) and keeping "nothing unaffected re-runs" true through evidence reuse — tasks 4 and 6 and e2e50 cover both.

## Approved adjustments and what was built differently (implementation notes)
- **Approved:** the four decisions as recommended, with these adjustments: a requirement change is a versioned blueprint revision (at approval) and its implementation is Verified only after a successful review; corrective tasks come from deterministic C# templates; dependents stay *At risk* until the impact is established, considering interface, database, configuration and dependency changes and not only changed files; the final review is repeated only for a significant cross-component change or on request; when the impact cannot be determined reliably the person is asked; unaffected work, memory, evidence and checkpoints are preserved; repeated bug-fix and change cycles work without restarting the project. No AI call is used for the analysis.
- **Stored in the board file** (`ProjectInfo.Changes`, validated on load, bounded to 100, an old file loads with none), not in a separate file. The only new field elsewhere is `InvalidatedBy` on an evidence record (the record stays for the history and is never reused).
- **One corrective task per report** (not one per cluster of tasks), carrying the touched tasks' required tests (at most 10: a touched task whose tests do not all fit is simply *not re-verified* and listed as such). Re-check tasks (tests only, one per dependent that needs it, at most two rounds, then the person decides) are part of the approved change and are not asked for again, in any mode; in Manual mode each still waits for Accept.
- **At risk → decided from the fix:** after the corrective work, the files it reported are compared with each dependent's files; an interface / database / configuration / dependency file (`ChangeAreas`) re-checks every dependent; a fix that reports no changed files leaves them At risk and asks the person (*Re-check* / *Not affected*). The change is *significant* (final review again) when such an interface, database or dependency file changed or two or more components are involved.
- **Boundaries:** a report is analysed only when no task is in progress or in review (like an architecture change); in Manual/Supervised a planned change stops the run at that safe point and Continue is refused until it is approved or dismissed; Autonomous approves a reliable plan that names no external action and goes on by itself, also from a Completed project.
- **Not built (kept simple):** the optional "Plan with AI" for corrective wording, a known-issue note for bugs in the memory (the corrective task's own Verified completion entry is the record), reopening a Parallel project that was already merged into the user's branch (refused with the reason).
- **The Execution phase is entered again after the last task** (so the last task's checkpoint retry, the corrective work of a change and the way on to the final review share one place).
- **Correction after approval - no fully verified status with unverified work:** a change is `Verified` (and the project `Completed`) only when no dependent is still At risk and every touched task was verified again (Reviewer approval + all its required tests carried over and passed). Otherwise, before any final review is paid for, the project ends `NeedsAttention` and names the tasks; `ChangeFlow.Finish` also refuses (safety net). The person can re-check them, or accept the change without full re-verification: it is then closed as `Accepted` (never `Verified`), the tasks stay Outdated / At risk, and the project can complete.
