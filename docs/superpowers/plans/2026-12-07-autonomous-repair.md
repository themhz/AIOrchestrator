# Autonomous Repair and Verification Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Status:** approved on 2026-12-07 with the adjustments below, which override the text wherever they differ.

## Approved adjustments

1. The Execution History redesign is committed first, separately.
2. All seven phases are implemented incrementally, without approval between phases unless a significant architectural decision or a real blocker comes up.
3. Build, test and browser operations the person authorized run automatically, inside the existing security boundaries.
4. Medium and higher defects block completion. A low finding is a "known issue" only if it violates no mandatory requirement, acceptance criterion, security or data integrity. (The reviewer states what each finding violates; a missing statement blocks.)
5. Defaults, all configurable: 3 repair rounds; adaptive context up to 12,000 estimated tokens; for TechStore 120 estimated credits of additional repair budget, proposed only, set by the person; Waterfall only.
6. No review is repeated when neither the implementation nor the verification evidence changed meaningfully (whitespace does not count).
7. Categories: application defect, missing verification evidence, infrastructure failure, business decision (and architecture change).
8. Each resolved issue and change closes on its own as soon as it has enough evidence.
9. A deterministic operation is preferred over an AI call.
10. The dashboard shows current activity, resolved and remaining issues, verified features, repair progress, cost and why the person is needed.
11. TechStore-Laravel recovers without a reset or loss.

Each phase: focused tests only, one commit. TechStoreV2 is not modified, resumed or given a budget; nothing is pushed.

**Goal:** In Autonomous mode, a rejected Final Review leads by itself to a fix, verification and a new review, within limits the person approved, until the software is verified or the person is really needed.

**Architecture:** One bounded repair loop in `ProjectDirector`, built on the existing change flow, checkpoints, test and browser evidence and approval modes. Three new plain-C# parts: a verification service that runs approved commands in Codex's own command sandbox, a persistent issue registry on the board, and a loop guard. No new agent role and no new kind of AI call.

**Tech Stack:** C# / .NET 10, Blazor Server, Codex CLI (`codex exec`, `codex sandbox`), Playwright.

**Spec:** the request "Design an Autonomous Repair and Verification system" (2026-12-07), sections 1 to 10, restated in the coverage table at the end.

## Global Constraints

- Existing boards, memory, history, checkpoints and evidence load unchanged. Every new stored field is optional. No stored file is rewritten on load.
- A project spends nothing new after the update. The app runs commands only after the person confirmed them for that project, and the repair loop runs only after the person saved a repair policy.
- No agent gets a wider sandbox. Commands run by the app are approved by the person, word for word.
- Software is never reported Completed without passing verification on exactly the code that is there.
- Rounds are always bounded (hard maximum 10). An unknown cost stops the loop, like the existing usage budget.
- Waterfall projects first. Parallel projects keep today's final-review behaviour in this plan.
- Never push, deploy or merge for the person.
- Do not touch TechStoreV2 or its state while implementing: tests use synthetic boards of the same shape.
- Run focused tests only (the suites each task names), not the full regression.

---

## 1. What the code does today, and what happened in TechStore

Read from the code and, read-only, from the stored TechStore-Laravel board, memory, evidence and execution `20261206T170139Z-0aa19c0a` (Waterfall, Autonomous, Economy; about 315 estimated credits; 5 final reviews, all rejected).

| # | Gap | Where | Seen in TechStore |
|---|-----|-------|-------------------|
| G1 | A Waterfall final review that finds problems only stops for the person. Parallel has 2 automatic rounds; Waterfall has none, and no counter. | `ProjectDirector.cs:569-575` | `finalRounds = 0` after 5 rejected reviews; each was followed by a hand-written bug report. |
| G2 | Findings are one text field, overwritten by the next review. A problem has only a requirement id and a sentence. | `Contracts.cs:49,126`, `ProjectDirector.cs:367` | The stale-inventory defect came back as R32, then as R42. Money rounding (R61) and English error pages (R59) were each fixed in one place and found again in another. |
| G3 | A change closes only when the whole project becomes Completed. | `ProjectDirector.cs:296-303` | CH2, CH3 and CH5 are all still "Fixing". 15 of 16 task memory entries are Outdated, 1 Verified. |
| G4 | Any shared requirement or component re-opens a completed task, and its memory and evidence are dropped before anything is changed. | `Changes.cs:161,459-460` | CH5 re-opened all 15 earlier tasks (R59 alone is on 12). 23 of 25 test records are invalidated. |
| G5 | Re-checks are agent tasks (Developer + Reviewer) even when nothing changes. | `Changes.cs:271`, `Changes.cs:634-648` | task-11, 14, 15 and 16 changed no file and cost about 22 credits. |
| G6 | A corrective task inherits every requirement of every affected task, all of them "essential" context, with a fixed budget that blocks the task when exceeded. | `Changes.cs:238`, `ContextBuilder.cs:17,103`, `TaskRunner.cs:178` | task-12 and task-17 carry 50 requirements (the cap). The budget was raised to 6,000 (Economy default 1,500). |
| G7 | The final review gets the requirements and the task titles: no test results, no browser evidence, no earlier findings. | `ProjectDirector.cs:97-102` | The reviewer reported finding no acceptance criteria in the workspace and ran its own partial tests. 9 passing browser records were never shown to it. |
| G8 | The final reviewer is read-only and cannot run the suite, and nothing tells it that this is not a defect. | `ProjectDirector.cs:98`, `SecurityConfig.cs:27-28` | Review 4 reported "full-suite and viewport acceptance remain unverified" as an R54 problem, which became part of CH5. The sandbox has no writable temp folder, so `php artisan test` fails first in almost every run. |
| G9 | A final review can be bought again for unchanged code. | `ProjectDirector.cs:561-576` | Reviews 1 and 2 had no agent run between them and cost about 6 credits each. |
| G10 | The corrective prompt asks for the narrowest fix. | `Changes.cs:235` ("Change only what the report concerns") | See G2: same pattern, new location. |
| G11 | No-progress detection is per task only; the usage budget is per page session, not a project limit. | `ProgressTracker.cs`, `Home.Budget.cs:50` | Nothing bounds the cycle review → report → fix. |

Reused as they are: the change flow (`ChangeFlow`), corrective task creation (`ProjectManager.Apply`), checkpoints and their file diff (`ShadowRepo.ChangedSinceAsync`), `TestEvidence`, `BrowserRunner` / `BrowserEvidence`, `ExecutionHistory`, approval modes, external-action authorization, `TaskRunOptions.Boundary`.

## 2. Design

```
Final review phase (Waterfall, repair policy saved)
  verify (app runs build, tests, browser specs on the current code)      no AI
    fails  -> issues ------------------------------+
    passes -> same code as the last rejected review? yes -> reuse its findings
              no -> Final Reviewer (gets evidence + issue registry)
                      approved -> Completed
                      rejected -> issues ----------+
                                                   v
                                    loop guard: may another round start?
                                      no  -> Needs you (one plain reason)
                                      yes -> one repair iteration (corrective tasks, auto-approved)
                                             -> Execution -> back to verify
```

Decisions:

1. **Verification is the app's job.** `codex sandbox` runs a command under the same restrictions as a workspace-write agent, with no model and no tokens. Checked on this machine (codex-cli 0.172.0): writing inside the folder works, writing outside is denied, external network is blocked, the exit code comes through. The app probes this before use and refuses to run commands if the probe fails. (Changed before the merge: "external network is blocked" held only for the `elevated` Windows sandbox, so every run now proves the refusal itself before its command starts. Also changed: a finding is never closed because a later review does not mention it.)
2. **Evidence is bound to a code fingerprint** (hash of every captured file). A result is valid only for the fingerprint it ran on. The final gate never reuses a result from other code.
3. **The registry is on the board** (`ProjectInfo.Issues`), so it is saved, validated, checkpointed and restored with everything else.
4. **Matching findings:** the reviewer is shown the registry and names the issue id when it is the same problem. The app also matches identical text. It never guesses from similar words.
5. **A resolved issue re-opens only on evidence:** its regression test or a verification command fails, or one of its files changed since it was resolved. Otherwise the claim is "disputed": one reproduction attempt in the next round; reproduced by a failing test → Reopened; not reproduced and claimed again → the person decides.
6. **"I could not run it" is not a defect.** It becomes a verification request. Only a command on the approved list is run; anything else is shown to the person.
7. **Repair tasks are scoped by the issues**, not by the tasks they touch: their requirements, files and criteria come from the findings.
8. **Re-checks run tests, not agents.**
9. **An iteration closes when its own work is reviewed and verification passes**, whether or not the final review later finds something else.

An honest limit: no change can make a reviewer find every defect in one pass. This plan reduces new findings (exhaustive review, pattern sweeps, regression tests) and bounds what late ones cost.

---

## Phase 1: Verification and evidence for the Final Review

Useful on its own, in every approval mode, once the person has confirmed the project's verification commands. Without them the final review works as today.

### Task 1.1: Code fingerprint

**Files:** Create `Verification.cs`; Test `tests/unit/Verification.Tests/`.

**Produces:** `static (string? Print, string? Why) WorkspacePrint.Of(string workspace, IReadOnlyList<string> excludes)` over `WorkspaceScan.Run` (SHA-256 of sorted path + content hash).

- [ ] Failing tests: same files → same print; one byte changed → different; a file under an excluded folder or `.aio-tmp/` changed → same; a locked or oversized file → `Print == null` with the reason.
- [ ] Implement; add `.aio-tmp/` to the default excludes in `CheckpointPolicy.cs`.

### Task 1.2: Command verification service

**Files:** Modify `Verification.cs`, `TaskBoard.cs` (`ProjectInfo.VerifyCommands`), `Components/Pages/Home.Project.cs`, `Home.razor`; Create `CodexSandbox.cs`.

The panel proposes commands from the Architect contract and the tasks' required tests. The person edits and confirms them; an unconfirmed command is never run.

**Produces:**
- `record VerifyCommand(string Id, string Command, string Kind, int TimeoutSeconds)` (`Kind`: build, test)
- `interface ICommandSandbox { Task<string?> ProbeAsync(string workspace, CancellationToken ct); Task<SandboxRun> RunAsync(string command, string workspace, TimeSpan timeout, CancellationToken ct); }` with `record SandboxRun(int? Exit, string Output, string? Infra, long Ms)`
- `class VerificationRecord { Id; CommandId; Command; Outcome (Passed|Failed|Infrastructure); Exit; Tail; Print; At; Ms }`, stored like `TestEvidence` (`ws-*.verification.json`, atomic, redacted, 200 records)
- `VerificationService.RunAsync(IReadOnlyList<VerifyCommand>, CancellationToken) -> VerificationReport(string Print, IReadOnlyList<VerificationRecord> Records, bool Passed)`

`CodexSandbox` runs `codex sandbox` with `SecurityConfig.Overrides(SandboxMode.WorkspaceWrite)`, the command written to a script in `.aio-tmp/<run>/`, `TEMP`/`TMP` pointing there, variables whose names contain KEY, SECRET, TOKEN or PASSWORD removed, the process tree killed on timeout, the folder deleted afterwards. Build commands run before tests. The fingerprint is taken after the last command.

- [ ] Failing tests (fake sandbox): exit 0 → Passed; exit 1 → Failed with the output tail; probe failure → every record Infrastructure and no command started; a record is reused only for an equal print; a command matching `ExternalActions.Detect` is refused.
- [ ] Failing tests: a command suggested by an agent is not run before confirmation; a command that writes a tracked file does not invalidate its own run; a download failure (`could not resolve host`, `ENOTFOUND`, `EAI_AGAIN`) is Infrastructure and shows the command, not a defect.
- [ ] One real-sandbox test, skipped with a printed notice when Codex is absent: write outside fails, network fails, exit 7 returns 7.
- [ ] Implement.

### Task 1.3: Application-wide browser verification

**Files:** Modify `BrowserGate.cs`, `BrowserEvidence.cs` (optional `Print` on `BrowserRecord`).

**Produces:** `Task<BrowserSweep> BrowserGate.SweepAsync(IReadOnlyList<TaskItem> tasks, string print, CancellationToken ct)` with `record BrowserSweep(bool Passed, IReadOnlyList<BrowserRecord> Records, string? Infra)`.

- [ ] Failing tests (fake driver): every valid spec of every completed task runs; a Passed record with an equal print is reused; one with another print runs again; an Infrastructure result is never a defect.
- [ ] Implement.

### Task 1.4: The Final Reviewer sees the evidence

**Files:** Modify `ProjectDirector.cs` (`FinalPrompt`, both final-review cases), `Contracts.cs` (final-review shape); Test `tests/unit/Waterfall.Tests`, `Contracts.Tests`.

**Produces:** `record FinalProblem(string Requirement, string Problem, string Title, string Severity, string Category, IReadOnlyList<string> Files, string Issue, string Pattern, string Violates)`; `Category`: defect, unverified, infrastructure, decision, architecture; `Severity`: critical, high, medium, low; `Violates`: none, requirement, criterion, security, data. The new fields are `Opt` in the parser, so old answers still parse (defaults: defect, high, empty, and a missing `Violates` blocks).

The prompt adds: the verification results for this fingerprint; browser results per width; the files changed since the last final review; per requirement the tasks and evidence that cover it. It states that being read-only is by design, that the listed results are authoritative, that a missing run is `unverified`, and that every problem found now must be listed (the word limit stays on `feedback` only). With a repair policy, the final review runs at no lower than "high" effort.

- [ ] Failing tests: the prompt contains the command, exit code and fingerprint of each record; an `unverified` problem alone with passing verification does not become `FinalRequirements` and cannot create work; an approval while verification is failing or missing is refused with the reason; a second review on an equal fingerprint with open findings is not started; files edited while the reviewer ran make its approval invalid.
- [ ] Implement.

**Phase 1 acceptance (commands confirmed):** the final reviewer receives build, test and browser results for the exact code; no approval is accepted without them; "could not run it" creates no corrective work; unchanged code is never reviewed twice.

---

## Phase 2: Issue registry

### Task 2.1: Registry model and storage

**Files:** Create `Issues.cs`; Modify `TaskBoard.cs` (`ProjectInfo.Issues`, load validation, cap 200); Test `tests/unit/Repair.Tests/`.

**Produces:**
- `enum IssueStatus { Open, Fixing, FixedUnverified, Resolved, Reopened, Disputed, Dismissed, NeedsPerson }`
- `class Issue { Id ("IS1"); Title; Problem; Requirements; Severity; Category; Source (review|verification|browser|person); Files; Components; Pattern; RootCause; RegressionTests; Status; Attempts; ChangeIds; Sightings (At, Requirement, Text, Print); ResolvedAt; ResolvedFiles (path → hash) }`

- [ ] Failing tests: round-trip; a board without issues loads; an invalid id, status or oversized text makes the board invalid with a reason, as for changes.
- [ ] Implement.

### Task 2.2: Ingestion, duplicates, recurrence

**Produces:** `IngestResult IssueRegistry.Ingest(TaskBoard board, IReadOnlyList<FinalProblem> problems, string print, IReadOnlySet<string> changedSinceResolution, IReadOnlySet<string> failedTests)` with `record IngestResult(IReadOnlyList<string> New, IReadOnlyList<string> Reopened, IReadOnlyList<string> Repeated, IReadOnlyList<string> Disputed, IReadOnlyList<FinalProblem> Unverified)`.

- [ ] Failing tests: a problem naming `IS3` is a sighting of IS3 even under another requirement id; identical text is one issue; resolved + unchanged files + passing tests → Disputed, not Reopened; resolved + changed file → Reopened; resolved + failed regression test → Reopened; same pattern with a different file → a new issue linked by `Pattern`; an unknown id is refused by the contract; a known id with no file in common and another requirement → a new issue.
- [ ] Implement; give the final prompt the open and resolved issues with ids; show issue titles in `HistoryView` findings.

**Phase 2 acceptance:** every finding of every review has one registry entry with requirement, severity, files, status and history; nothing resolved re-opens without one of the listed proofs.

---

## Phase 3: Impact analysis and closing iterations

### Task 3.1: Narrow impact

**Files:** Modify `Changes.cs` (`ImpactAnalysis.Compute`, `Approve`); Test `tests/unit/Change.Tests`.

Order of evidence: named tasks and files → components → requirements. A requirement held by more than `max(3, completed / 4)` tasks, or a file listed by more than that, never makes a task directly affected on its own. Requirement-only matches are "At risk", and their memory and evidence stay until the real change is known. Dependents are followed through task dependencies, as today. The app has no per-line coverage data: a task's files and required tests stand in for test coverage.

- [ ] Failing tests on a 16-task board with R54/R59 on 12 tasks: a report naming `app/Views/price.blade.php` and R59 affects only the tasks owning that file; a report naming only R54 affects none and asks for a file or component; approval invalidates only directly affected tasks.
- [ ] Implement.

### Task 3.2: Actual changed files and test-run re-checks

**Files:** Modify `TaskRunner.cs`, `TaskBoard.cs` (`TaskItem.ActualFiles`), `Changes.cs` (`Establish`, `Assess`, `Blockers`).

`ActualFiles` = the diff against the previous checkpoint when a task is approved; the Developer's own list is the fallback. A task at risk whose files overlap is re-checked by running its required tests through the verification service; no re-check agent task is created. A failing test becomes an issue.

- [ ] Failing tests: a fix that changes nothing a dependent owns clears it; an overlap with passing tests clears it with no new task and no agent run; with failing tests it opens an issue; a dependent whose tests are not on the approved command list falls back to today's re-check task.
- [ ] Implement.

### Task 3.3: Iterations close

**Produces:** `static string? ChangeFlow.Settle(TaskBoard board, ProjectMemory? memory, VerificationReport report)`.

- [ ] Failing tests: corrective work reviewed + verification passed → `Verified` and its tasks Verified again in memory, with the project still not Completed; verification failed → stays `Fixing`; two earlier changes both settle in one call.
- [ ] Implement; call it after verification and before the final review.

**Phase 3 acceptance:** an unrelated task is never re-opened because of a broad requirement; no iteration stays open after its work is verified.

---

## Phase 4: Adaptive context budget

**Files:** Modify `ContextBuilder.cs` (`BuiltContext.NeededTokens`), `TaskRunner.cs`, `TaskBoard.cs` (`ProjectInfo.ContextCeiling`, 500 to 50,000); Test `tests/unit/ContextBuilder.Tests`.

**Produces:** `static ContextBudget? ContextBudget.Expand(ContextBudget current, int needed, int? ceiling)` = `needed + 10%`, capped at the ceiling; null when `needed > ceiling` or there is no ceiling.

Before expanding, remove duplication: repair tasks state each issue once (no report text repeated in both description and criteria), and requirement text appears once per prompt.

- [ ] Failing tests: needs 3,400 with budget 3,000 and ceiling 12,000 → runs with 3,740 and the task records it; needs 13,000 → blocked as today, saying what to raise; no ceiling → today's behaviour exactly; essential items are never shortened.
- [ ] Implement.

**Phase 4 acceptance:** no run stops for context while the need is within the approved maximum.

---

## Phase 5: The repair loop

### Task 5.1: Policy

**Files:** Create `Repair.cs`; Modify `TaskBoard.cs`, `Components/Pages/Home.Project.cs`, `Home.razor`.

**Produces:** `class RepairPolicy { bool Enabled; int MaxRounds = 3 (1..10); double MaxCredits; string BlockFrom = "medium" }` on `ProjectInfo.Repair`. It needs confirmed `VerifyCommands` (Task 1.2), and its form also sets `ContextCeiling` (Phase 4), proposing 12,000. Findings below `BlockFrom` are listed as known issues and do not block.

- [ ] Failing tests: invalid limits are refused; a policy without confirmed commands is refused; without a saved policy the director behaves as today.
- [ ] Implement.

### Task 5.2: Loop guard

**Produces:** `HumanReason? LoopGuard.Check(RepairPolicy policy, IReadOnlyList<RepairRound> rounds, IReadOnlyList<Issue> issues, double spent, int unpriced)`; `record RepairRound(string Print, IReadOnlyList<string> Open, IReadOnlyList<string> Resolved, string VerificationSignature, double Spent)`; `record HumanReason(HumanReasonKind Kind, string Text)`; kinds: Budget, RoundLimit, NoProgress, Decision, Permission, Architecture, Infrastructure.

Stop when: rounds reach `MaxRounds`; spent ≥ `MaxCredits` or a cost is unknown; a blocking issue survives 2 attempts; a round leaves the fingerprint unchanged; 2 rounds in a row resolve nothing; the same verification failure twice. An infrastructure failure is retried once by itself first.

- [ ] One failing test per rule, plus: steady progress below the limits → null.
- [ ] Implement.

### Task 5.3: Repair iteration

**Files:** Modify `Repair.cs`, `ProjectDirector.cs`, `Changes.cs` (`Change.Issues`, a repair change may have no directly affected task), `Contracts.cs` (optional developer fields `rootCause`, `placesChecked`, `regressionTests`, `reproduced`).

**Produces:** `static (Change? Change, string? Error) RepairPlanner.Plan(TaskBoard board, ProjectMemory? memory, TestEvidence? evidence, IReadOnlyList<Issue> open)`.

One change per round; one corrective task per group of issues that share a pattern or a file, at most 5. Criteria: one per issue, plus "every place with the same pattern was checked and listed". The prompt asks for the root cause, a sweep of related components, and regression tests that cover boundary values, concurrent requests, authorization and data integrity where they apply. It replaces "change only what the report concerns" with "keep unrelated behaviour as it is".

In Autonomous mode the change is approved by the app ("automatically (Autonomous repair)"). In Supervised and Manual it waits for the person's Approve in the existing change panel. A task that names an external action still needs authorization.

- [ ] Failing tests (fake agents, Waterfall): rejected review → change and tasks → reviewed → verification → second review approves → Completed, with no hand-written report; three findings with one pattern → one task; task requirements equal the issues' requirements; the credit limit stops before the next agent run (`TaskRunOptions.Boundary`); `decision` and `architecture` findings wait for the person while defects are still fixed; Stop and restart resume the same round without repeating an agent run; a browser spec that fails only on its second run gets at most the guarded rounds and ends with a question naming the spec.
- [ ] Implement.
- [ ] `tests/e2e/e2e56.mjs`: the same loop through the UI with the fake Codex, including one stop at the round limit.

**Phase 5 acceptance:** a rejected final review in an enabled Autonomous project ends in Completed or in exactly one stated reason; it can never run more rounds or credits than approved (at most one running agent beyond the credit limit, as with today's budget).

---

## Phase 6: Dashboard

**Files:** Modify `Dashboard.cs`; Create `Components/Dashboard/DashRepair.razor`; Test `tests/unit/Dashboard.Tests`.

**Produces:** `DashboardModel.Repair` = round x of N, credits spent of limit, items `Fixing` (title, why = requirement text), `Resolved`, `Remaining`, `Known` (below the bar), features by requirement section with Verified / Not verified, and `Waiting` (one plain sentence and the buttons that answer it: raise limit, one more round, dismiss issue, retry, open the change).

- [ ] Failing tests: titles, not ids, lead every row; a feature is Verified only with evidence on the current fingerprint; an unpriced run shows "not known", never 0.
- [ ] Implement; check desktop and narrow screens in `e2e56`.

**Phase 6 acceptance:** the person can tell what is being fixed, why, what is done, what remains, what it cost and why they are asked, without opening the history.

---

## Phase 7: Recovery of an existing project (TechStore)

**Files:** Create `RepairRecovery.cs`; Test `tests/unit/Repair.Tests`, `tests/e2e/e2e57.mjs`.

**Produces:** `RecoveryPreview RepairRecovery.Preview(TaskBoard, ProjectMemory, ExecutionRecord)` (changes nothing) and `string? RepairRecovery.Apply(...)`.

Never automatic. The person saves a repair policy, reads the preview and confirms:

1. Take a checkpoint of the current state (the undo).
2. Fill the registry from the stored final-review answers. The latest review's problems are Open. Earlier ones covered by an approved, finished change are FixedUnverified. An "unverified" claim is a verification request.
3. Run verification (no AI). If it passes, FixedUnverified issues become Resolved and finished changes settle.
4. The project stays Stopped. Continue starts the first repair round.

Expected for TechStore, to be confirmed by the preview: about 21 recorded findings from 5 reviews; 3 open (checkout after an account is deactivated; a stale form overwriting the low-stock threshold; concurrent registration with one email); CH2, CH3 and CH5 settle if `php artisan test`, `npm run build` and the browser specs pass; no completed task runs again; CH1 and CH4 are left as they are.

- [ ] Failing tests on a synthetic board of the same shape: preview writes nothing; apply calls no agent; verification failure leaves the changes open and says why; task states, results, history, checkpoints and invalidated evidence records are byte-for-byte kept; restoring the checkpoint undoes the recovery; applying twice changes nothing.
- [ ] Implement.

**Phase 7 acceptance:** the project continues from its rejected final review with one repair round for the open findings, without a reset or any loss.

---

## Recovery strategy while the loop runs

| Event | What happens |
|-------|--------------|
| App closed or Stop | The round and its fingerprint are on the board; Continue resumes there. Finished verification on the same code is reused. |
| Agent run fails | Task Blocked; during a repair the person is told it is an infrastructure problem. Not retried by itself: a failed run has no known cost, so the credit limit could not be kept (ruling, changed while building). |
| Verification cannot run | Infrastructure: nothing goes to a Developer, nothing is approved. |
| A repair makes things worse | The checkpoint before the round can be restored from the existing panel. The app never restores by itself. |
| The registry or evidence file is damaged | Never overwritten; the loop stops and says so. |
| A downgrade to the previous version | It ignores the new fields and drops them at its next save. Keep the checkpoint. |

## Focused regression tests

Unit (each ends `ALL PASSED`): `dotnet run --project tests/unit/Verification.Tests`, `Repair.Tests` (both new), `Change.Tests`, `Contracts.Tests`, `ContextBuilder.Tests`, `Waterfall.Tests`, `TaskBoard.Tests`, `Browser.Tests`, `Dashboard.Tests`, `History.Tests`.

End to end: `e2e56` (repair loop), `e2e57` (recovery), and the existing change, final-review, browser and history suites touched by a phase. `e2e53` and `e2e54` stay reserved.

## Review Focus

1. A browser spec that is not repeatable (it registers the same email twice) fails on the second sweep: it must lead to a bounded fix of the spec or a clear question, never an endless round.
2. A build writes files that are inside the fingerprint: verification must not invalidate itself.
3. A test suite that needs the network (package download) fails in the sandbox: it must be Infrastructure with the exact command to run, not an application defect.
4. The reviewer invents an issue id or reuses one for a different problem: unknown ids are refused by the contract; different files make a new issue.
5. The person edits files while a round runs: evidence for the old fingerprint must not approve the new code.

## Coverage of the request

| Request | Phases |
|---------|--------|
| 1 Repair loop | 5 |
| 2 Issue registry | 2 |
| 3 Impact analysis | 3 |
| 4 Verification and evidence | 1 |
| 5 Adaptive context | 4 |
| 6 Comprehensive review | 1.4, 5.3 |
| 7 Loop protection | 5.2 |
| 8 Human intervention | 5.2, 6 |
| 9 Dashboard | 6 |
| 10 Existing project | 7 |

## Decisions to approve

1. The app runs the confirmed build and test commands itself, inside `codex sandbox`. They run in your workspace, so what they write there stays. The browser check keeps starting your app outside the sandbox, as it does today.
2. Findings of severity medium and above block completion; low ones are listed as known issues.
3. Default limits: 3 rounds, context ceiling 12,000; the credit limit is set per project (for TechStore, 120 estimated credits: about 3 rounds at 30 to 40 each).
4. Waterfall only in this plan.

## Order of delivery

Phases 1 → 7, one commit or more per task, each phase usable on its own. Phase 1 already stops the false findings and repeated reviews. Phases 2 to 5 depend on the earlier ones; 6 and 7 come last. The uncommitted Execution History redesign in the working tree should be committed first.
