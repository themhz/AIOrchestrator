# Phase 3: Context Builder and Memory Updates. Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: use superpowers:executing-plans (Native) to carry out this plan task by task. Steps use checkbox (`- [ ]`) syntax.

**Status:** approved 2026-12-06 with the adjustments below (Native execution). They override the tasks where they differ.

**Goal:** In project contract runs, the Developer and the Reviewer get a deterministic, budgeted context instead of today's text excerpts:
- the task's requirements by ID;
- the decisions and constraints that apply to it;
- the knowledge about its components;
- the contract outputs of its dependencies;
- the last feedback.

Every included item carries its ID. The project memory is updated only from validated contract fields. Every Verified entry tied to files becomes Outdated when those files change.

**Architecture:**
- The selection and fitting are pure C# in a new `ContextBuilder.cs`. The builder only reads the blueprint, the memory and the board, and never calls an agent.
- `TaskPrompts.Implement` and `TaskPrompts.Review` take the built context in place of their `Requirements:` excerpt and dependency results, in contract runs only. Manual runs and runs without a project memory keep today's prompts byte for byte.
- Freshness uses file hashes stored on memory entries. The `ProjectDirector` re-checks them before each phase, where it already syncs the memory.

**Tech stack:** C# .NET 10. Unit tests are console programs under `tests/unit/*`, plus one e2e suite against the fake Codex.

**Spec:** `docs/superpowers/specs/2026-12-05-part2-roadmap.md`, Phase 3, amendments A1–A4 and A9. Phase 2 provides the contracts this phase reads (`DeveloperReport`, `ReviewReport`, `TaskItem.Requirements/Components/Files/Tests`).

## Adjustments (approved 2026-12-06)
1. **Configurable budget.** `ProjectInfo.ContextTokens` (int?, null means the profile's default) is set in the project panel next to the profile; 500 to 50,000 estimated tokens. The character budget is 4 × the tokens. `TaskBoard.SetContextTokens(int?)` validates the value, and so does the loader.
2. **Always preserved.** There are three levels: `Essential` is never shortened; `Keep` may shrink to its `[ID] title` line but is never dropped; `Optional` may be dropped. Essential: the task's requirements, every security constraint and every global constraint (no Refs). Keep: the task's components and its dependencies' reports, **direct and indirect** (the whole dependency closure; indirect ones are labelled so). The rest of the prompt (task, criteria, tests, feedback, result) is outside the context and never cut: the budget counts it as fixed text.
3. **The blueprint is the single source of truth.** Constraints, decisions, components and interfaces come only from **Approved** blueprint items. Requirements come from the active requirement items. Nothing comes from the plan text or from the agents' free text.
4. **Labels, never promotion.** Each memory-derived line carries its status: knowledge `(Assumed)` / `(Verified)`; a dependency report is `(reported by its Developer; approved by the Reviewer)`, `(reported by its Developer; not reviewed)` or `(reported by its Developer; its files changed since its review)`. Outdated entries are left out. A done entry that freshness marked Outdated is not re-verified until the task completes again.
5. **Two measures.** `TaskCost.EstimatedPrompt` holds the sum of ⌈UTF-8 bytes/4⌉ of every prompt sent (`StepRecord.Input`: retries, corrections and reviews included). Next to it are the reported Input, Cached and Output tokens Codex gave. The panel shows both per verified task, never mixed.
6. **Before and after.** The regression fixture compares today's prompt with the context prompt for the same task: the after prompt is smaller and within the budget, and both contain every acceptance criterion, every required test, every requirement of the task and the feedback.
7. **Reviewer:** no dependency reports. Its own result stays in the fixed text as today (no separate "own report" item).
8. **Fallback:** a task with no requirement IDs (manual, or a board from before Phase 2), or a run without a memory, keeps today's prompt.

## Global constraints
- No new agents, no extra AI calls, no embeddings and no vector store (Principles).
- Essential items are never cut (A3): the task's requirements, every Essential (security) constraint, the acceptance criteria, the required tests and the last feedback. If they don't fit, the step is refused with a clear reason, and the task is Blocked with that reason as its note.
- The budget holds in both estimated tokens and characters (A3). Estimated tokens = ⌈UTF-8 bytes / 4⌉, deterministic and conservative for non-ASCII text.
- Budgets per profile, for the whole built context:

  | Profile | Estimated tokens | Characters |
  |---|---|---|
  | Economy | 1,500 | 6,000 |
  | Balanced | 3,000 | 12,000 |
  | Quality | 6,000 | 24,000 |

  These are my call, sized near today's `PromptLimits` totals.
- A prompt never carries the full history, another task's raw `Result`, a task that is not a dependency, or source code.
- The memory changes only through `ProjectMemory`'s validated methods (A2). An agent answer that failed its contract updates nothing.
- Old boards and memories load unchanged. An entry without hashes is never marked Outdated for freshness (A9).
- Every existing security control stays in place: `Redaction` on everything stored, the safe-path rule for every file hashed, and no reading outside the Project Workspace.

## Review focus (inputs no task's tests exercise directly)
1. **A requirement whose text is longer than the whole budget.** Expected: the step is refused, naming the requirement ID and its size. Pinned in Task 1 (`essentials_over_budget_refuse`).
2. **A dependency that was completed by hand, with no `Report`.** Expected: its title and ID are shown with "(no report)" and nothing else. Pinned in Task 2.
3. **A file named in an entry that was deleted from the workspace.** Expected: the entry becomes Outdated ("file removed"), never an exception. Pinned in Task 3.
4. **A path in a report that escapes the workspace (`..\x`, absolute, a link).** Expected: it is never hashed, and the entry stays without a hash. Pinned in Task 3.
5. **A board saved before Phase 3 (no hashes, no `ReviewApproved`).** Expected: it loads, and its context falls back to the IDs that exist. Pinned in Task 4.

---

### Task 1: Budget and fitting (pure)

**Files:** create `ContextBuilder.cs`; test in `tests/unit/ContextBuilder.Tests/` (a new console project, same shape as `Contracts.Tests`).

**Produces:**
- `public sealed record ContextBudget(int Tokens, int Chars)`. `ContextBudget.For(ExecutionProfile)` returns the table values.
- `public static int ContextBuilder.EstimateTokens(string text)`.
- `public sealed record ContextItem(string Id, string Section, string Title, string Body, bool Essential, int Priority)`. Priority: 0 is dropped to a title first, higher is kept longer.
- `public sealed record BuiltContext(string Text, IReadOnlyList<string> Ids, int Tokens, int Chars, string? Refusal)`.
- `public static BuiltContext ContextBuilder.Fit(IReadOnlyList<ContextItem> items, ContextBudget budget)`.

**Fitting algorithm:**
1. Render everything as `[Id] Title` plus the body.
2. While over budget, summarize the lowest-priority non-essential item to the line `[Id] Title`. Ties go to the later item.
3. If the budget is still exceeded with every non-essential item summarized, drop non-essential summaries the same way, lowest priority first.
4. If the essentials alone exceed the budget, return `Refusal`: "the task's essential context needs N estimated tokens (M characters); the {profile} budget is T / C: shorten requirement R…, or use a larger profile."
5. Sections are rendered in a fixed order, items in ID order. The text is identical for identical input.

- [ ] Write the tests:
  - `estimate_is_utf8_bytes_over_4`: "abcd" gives 1, "αβγδ" gives 2.
  - `fits_unchanged_when_under_budget`.
  - `summarizes_lowest_priority_first`.
  - `never_cuts_essentials`: the Text contains every essential body whole.
  - `essentials_over_budget_refuse`: Refusal names the ID and both sizes.
  - `deterministic`: two runs give equal Text.
  - `every_line_has_an_id`: each non-header line starts with `[`.
- [ ] Run `dotnet run --project tests/unit/ContextBuilder.Tests`. Expected: a compile error (RED).
- [ ] Implement the Produces block. Run again. Expected: ALL PASSED. Commit.

### Task 2: Selection per role

**Files:** `ContextBuilder.cs`; tests in `ContextBuilder.Tests`.

**Consumes:** Task 1, `ProjectMemory.Blueprint` / `Entries`, `TaskItem`, `TaskBoard`.

**Produces:** `public static IReadOnlyList<ContextItem> ContextBuilder.Select(string role, TaskItem task, TaskBoard board, ProjectMemory memory)`. `role` is "implement" or "review".

Selection rules (the priorities are my call):

| Item | Selected when | Essential | Priority |
|---|---|---|---|
| Requirements (`R…`) | in `task.Requirements` | yes | – |
| Constraints (`K…`) | Essential ones always; others when their Refs meet the task's requirements or components, or they have no Refs | Essential ones only | 3 |
| Decisions (`D…`) | Refs meet the task's requirements, or no Refs (project-wide) | no | 2 |
| Components (`C…`) | in `task.Components` (name, responsibility, files) | no | 4 |
| Interfaces (`I…`) | text names one of those components | no | 1 |
| Dependency outputs (`task-N report`) | each dependency in `task.Dependencies`: the `DeveloperReport`'s summary, filesChanged and notesForNext. Without a report: "(no report)". Never the raw `Result`. | no | 5 |
| Knowledge (`E…`) | non-Outdated Knowledge entries whose Refs or Files meet the task's, or whose TaskId is a dependency | no | 0 |
| Last feedback (`feedback`) | `task.Rounds > 0` | yes | – |

The Reviewer gets the same items except the dependency outputs. It also gets this task's own `Report` (`task-N report`, essential).

- [ ] Write the tests:
  - `developer_gets_its_requirements_only`: R2, which belongs to another task, is absent.
  - `security_constraint_always_present`.
  - `decision_by_ref_and_projectwide`.
  - `dependency_report_not_raw_result`: a dependency whose `Result` contains `RAW-OUTPUT` → absent.
  - `non_dependency_task_absent`.
  - `hand_completed_dependency_shows_no_report`.
  - `outdated_knowledge_absent`.
  - `reviewer_gets_own_report_not_dependencies`.
- [ ] Watch them fail, implement, run (Expected: ALL PASSED), commit.

### Task 3: Memory updates from contracts, and freshness

**Files:** `ProjectMemory.cs`, `ProjectDirector.cs`; tests in `tests/unit/ProjectMemory.Tests`.

**Produces:**
- `public bool ProjectMemory.RecordReport(TaskItem task, DeveloperReport report, string author)`. It is called only after the report parsed. It adds:
  - each `openIssues`/`limitations` line as a Knowledge entry: Assumed, key `issue:<taskKey>:<n>`, Refs = the task's requirements, Files = the report's filesChanged;
  - the files on the task's `done:` entry when that entry is written.
- `ProjectMemoryEntry.Hashes`: `Dictionary<string,string>`, path to SHA-256 hex. It is optional, and an old file loads without it.
- `public int ProjectMemory.Refresh(string workspace)`:
  - It covers every non-Outdated entry with Hashes.
  - It re-hashes each file through the safe-path rule.
  - An entry whose file changed or was removed becomes Outdated (source "app", reason "files changed: a.cs"). Removing it is not an error.
  - It returns the number of entries marked.
- Hashes are taken when a `done:` entry is written Verified, from the files in the Project Workspace. In worktree mode that is after the merge.

**Limits** (my call):
- at most 50 files per entry;
- a file over 5 MB is hashed by its size and modification time, not its content;
- a path the safe-path rule refuses is skipped.

`ProjectDirector` calls `Refresh` where it already runs `MemoryReady`, before each phase.

- [ ] Write the tests:
  - `report_issues_become_assumed_knowledge`.
  - `invalid_report_records_nothing`: the director path never calls it on a mismatch. Asserted through `ContractStep`'s null `Value`.
  - `done_entry_has_files_and_hashes`.
  - `changed_file_outdates_entry`.
  - `removed_file_outdates_entry`.
  - `escaping_path_never_hashed`.
  - `legacy_entry_without_hashes_stays`.
  - `refresh_is_idempotent`.
- [ ] Watch them fail, implement, run `ProjectMemory.Tests` and `Waterfall.Tests` (Expected: ALL PASSED), commit.

### Task 4: Wiring into project runs, and token regression

**Files:** `TaskRunner.cs` (`TaskRunOptions` gains `ProjectMemory? Memory = null`), `ProjectDirector.cs` (passes it); tests in `tests/unit/TaskRunner.Tests`, `Waterfall.Tests` and `Worktrees.Tests`.

**Behaviour:**
- When `options.Contracts && options.Memory is not null`:
  - `TaskPrompts.Implement(..., context: BuiltContext)` replaces the `Requirements:` excerpt and the "Completed tasks this one depends on" block with `Context (each item by its ID):` plus `context.Text`.
  - `Describe` (criteria and tests) is unchanged.
  - `Review` is changed the same way.
- A `Refusal` blocks the task before any agent run, with the refusal as its note. A waterfall stops, as for a Developer mismatch.
- Otherwise the prompts are unchanged.

- [ ] Write the tests:
  - `manual_prompt_unchanged`: a snapshot of today's `Implement`/`Review` output for a fixed task.
  - `project_prompt_uses_context`: contains `[R1]`, does not contain "Completed tasks this one depends on".
  - `refusal_blocks_without_a_run`: zero agent runs, note = Refusal.
  - `token_regression_fixture`: a fixed 8-task board, a 6,000-character Requirements text, Balanced. The context prompt has fewer estimated tokens than today's prompt for the same task, and stays within the budget. Both numbers are printed.
  - `old_board_falls_back`: no `Components`, no memory items → only the requirements and the criteria.
- [ ] Watch them fail, implement, run `TaskRunner.Tests`, `Waterfall.Tests` and `Worktrees.Tests` (Expected: ALL PASSED), commit.

### Task 5: Tokens and cost per verified task (A4), e2e and docs

**Files:**
- `TaskBoard.cs`: `public (long Tokens, double Credits, int Verified) TaskBoard.PerVerifiedTask()`. It sums the `Cost` of every task and divides by the count of Completed tasks with `ReviewApproved`.
- `Components/Pages/Home.razor`: one line in the project panel, "≈ N tokens, X credits per verified task", hidden when no task is verified.
- `tests/e2e/e2e47.mjs` (new), `tests/e2e/CATALOG.md`, README.

**e2e47** (fake Codex, waterfall, contracts). Two dependent tasks; the first Developer's report says `notesForNext: "NEXT-NOTE"` and its free text says `RAW-RESULT`. The checks:
- the second Developer's prompt contains `NEXT-NOTE` and `[R1]`, and not `RAW-RESULT`;
- every Codex prompt is within the Balanced budget in characters;
- the project panel shows the per-verified-task line.

- [ ] Write `PerVerifiedTask` tests in `TaskBoard.Tests` and run them (RED), implement them (GREEN).
- [ ] Write e2e47, run `.\tests\e2e\run-e2e.ps1 -Test e2e47` (Expected: all PASS), then e2e45 and e2e46 (Expected: unchanged counts).
- [ ] Regenerate the catalog, update the README, commit.

### Final
One independent review of the whole branch on the most capable model, then one fix pass with a test first for each fix. No merge or push without approval.

**Directly affected suites** (the full e2e run is not needed):
- unit: ContextBuilder, ProjectMemory, TaskRunner, TaskBoard, Waterfall, Worktrees;
- e2e: e2e45, e2e46, e2e47.
