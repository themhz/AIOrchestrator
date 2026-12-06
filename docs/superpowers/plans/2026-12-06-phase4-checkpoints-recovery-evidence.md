# Phase 4: Checkpoints, Recovery and Test Evidence. Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: use superpowers:executing-plans (Native) or superpowers:subagent-driven-development to carry out this plan task by task. Steps use checkbox (`- [ ]`) syntax.

**Status:** approved 2026-12-06, Native execution, with the adjustments below (they override the tasks where they differ). Phase 3 was merged locally into main (fast-forward); this work is on `feature/checkpoints-recovery`. Nothing is pushed.

**Goal:** After every approved task the app takes a checkpoint that a person can restore, and can undo. A passed test is reused only while nothing it depended on has changed. A task that keeps failing the same way without progress is stopped early. Changes made outside the app are noticed before the next task.

**Architecture:**
- New small files, each with one job: `CheckpointPolicy.cs` (what is never captured), `ShadowRepo.cs` (a Git repository in app data that tracks the workspace from outside), `FileSnapshots.cs` (fallback without Git), `CheckpointStore.cs` (the index, with copies of the board and the memory), `TestEvidence.cs` (fingerprints and reuse), `ProgressTracker.cs` (no-progress detection, pure).
- Waterfall: the shadow repo, or the snapshot fallback when `git.exe` is missing. Parallel: the existing integration commit is recorded as the checkpoint; no second mechanism.
- The app owns every record (A2). Agents never see or write the checkpoint folder, which lives next to the memory file, outside the workspace.
- Hooks stay where they are today: the checkpoint is taken where the runner approves a task, the freshness and external-change check runs where the director already syncs the memory (`SaveMemory`), and stall detection runs where the runner rejects.

**Tech stack:** C# .NET 10. Unit tests are console programs (new `tests/unit/Checkpoints.Tests`, same csproj pattern as `ProjectMemory.Tests`), plus one e2e suite (`e2e48`) against the fake Codex.

**Spec:** `docs/superpowers/specs/2026-12-05-part2-roadmap.md`, Phase 4, amendments A5, A6, A8 and A9.

## Approved adjustments (override "Decisions for approval" where they differ)
1. **Initial checkpoint** before the first task of a project starts (the baseline a person can return to).
2. **A failed checkpoint pauses the project before the next task** (status NeedsAttention with the reason); the board is saved and no progress is lost. Continue retries the checkpoint first. (Replaces decision 1.)
3. **Parallel:** checkpoints are only recorded (the integration commit). Parallel restore is deferred: Task 9 is dropped, and Restore is refused in worktree mode with that reason.
4. **Restore never overwrites external user changes silently:** when the workspace differs from the last checkpoint in files no unfinished task claims, restore needs a second explicit confirmation naming those files. The pre-restore checkpoint still captures them, so Undo returns them. (Adds to Task 5.)
5. **Evidence freshness uses the SHA-256 of the executable file** (cached by path, size and write time so a large `node.exe` is hashed once). When freshness cannot be established (no hash, unreadable, a covered file unreadable), the evidence is not valid and the test is rerun. (Replaces decision 4.)
6. **Evidence reuse is off in Parallel (worktree) mode** (decision 5 stays).
7. **Interrupted reviews resume without repeating a successful implementation:** a task that is In Review stays In Review after a stop or a restart and only the review runs again. Tested in Task 4 (it already holds today; the test pins it).
8. **Defaults unchanged:** no-progress limit 2 (configurable 2–5, 0 = off); 20 checkpoints kept (5–100).
9. **Verification:** only the new `Checkpoints.Tests`, the directly affected unit suites and e2e48. No full regression and no extra independent review.

## Verified state (no work repeated)
- Branch `feature/context-builder`, working tree clean. Last commits: `766ec37` (Phase 3 review fixes), `30f34fa` (budget in the panel, cost per verified task, e2e47), `d47817d` (wiring), `8812bfb` (memory updates and freshness), `0eeb35c`, `7388efe`.
- Phase 3 delivered `ContextBuilder.cs`, freshness (`ProjectMemory.Refresh`, `Hashes`, `OutdatedBecause`, 5 MB hash cap, no hashes in worktree mode), the budget setting and e2e47. The checkboxes in its plan file were never ticked, but the commits cover all five tasks.
- Reusable today: `TaskItem.Evidence` (commands Codex reported, with exit codes), `TaskItem.TestResults`, `Contracts.LatestFor`, `ProjectMemory.HashOf/HashesOf`, `GitCli` (hardened Git: no hooks, no repository programs, one command at a time), `WorktreeManager.ValidateAsync`, `ProjectWorkspace.Validate`, `AtomicFile`, `Redaction`, `ProjectMemoryStore.PathOf` (the folder layout).
- Not existing yet: any checkpoint, restore, evidence reuse, no-progress rule or external-change check. Roadmap gap row 12 ("no checkpoints for Waterfall") is still open.

## Decisions for approval
1. **Failed checkpoint never stops the project.** It is recorded as `CheckpointProblem` in the panel (like `MemoryProblem`). The task stays Completed. *Alternative: stop the run. I recommend not stopping, because the work itself is fine.*
2. **Parallel restore.** I recommend Phase 4 does this in the last task, behind its own approval: it resets the integration branch to a recorded commit after saving the old tip on a new `aio/<slug>/before-restore-N` branch (nothing is deleted). Tasks completed after the checkpoint go back to Pending and their old task branches are kept and not reused (the new run gets fresh names). *If you prefer, Parallel checkpoints are only recorded and listed in Phase 4, and restore stays Waterfall-only.*
3. **No-progress default is 2** identical failures in a row (configurable 2–5, 0 = off). Today a task blocks at 3 sent-back rounds, so this stops one round earlier by default. If an existing suite relies on three identical rejections, I change that suite's setting, not the default.
4. **Tool versions without running any program.** The environment fingerprint is the OS version plus, for each tool the test command and the manifests imply (`dotnet`, `node`, `npm`, `python`, `git`), the absolute path, size and last-write time of the executable found on the PATH. No program is started and the workspace is never searched (it uses the same absolute-PATH-only rule as `GitCli`).
5. **Reuse in worktree mode is off.** Phase 3 already stores no file hashes there; evidence without hashes is never reused (A5). Waterfall and non-worktree runs only.
6. **Retention.** The last 20 checkpoints are kept (setting, 5–100). Older index entries and board/memory copies are removed; Git objects and snapshot blobs not used by a kept checkpoint are removed only by an explicit "Clean up" action.

## Global constraints
- No new agents, no extra AI calls, no embeddings (Principles). Nothing is pushed, published or deployed; no checkpoint or restore touches anything outside the Project Workspace and the app's own data folder (A9).
- **Never captured (A6), by default, case-insensitive:** `.env*`, `*.pem *.key *.pfx *.p12 *.crt *.cer *.keystore *.jks`, `id_rsa* id_ed25519*`, `.npmrc .pypirc .netrc credentials* secrets* *.secret`, `.aws .ssh .gnupg` folders, `appsettings.*.local.json`, `*.tmp *.temp *.log *.swp`, `node_modules .git bin obj dist build out target .venv __pycache__ .next .cache .vs .idea` and temp folders, plus a user-editable list (`ProjectInfo.CheckpointExcludes`, at most 100 patterns of 200 characters). Excludes can be added, never removed below the defaults.
- The checkpoint never writes inside the workspace's own `.git` (nor reads its objects). It never follows a link (reparse point) out of the workspace.
- Shadow repo path = `<tasks folder>\<workflow>\project\<board key>.shadow`, validated like a worktree path: inside the app's folder, no link, no `..`, created by the app only. Restore is confirmed by the person with a typed confirmation of the checkpoint id; the server refuses a restore while any run is active.
- Everything stored goes through `Redaction`, is size-capped, written atomically, and validated on load. A damaged checkpoint file is refused and never overwritten (like the memory file). Old boards and projects load unchanged: no file means "no checkpoints yet".
- Evidence is invalidated, never edited: it carries a fingerprint and is valid only while the fingerprint matches now (A5). Evidence never outlives its files.
- Checkpoint, evidence and stall settings load through validated setters on the board (`SetCheckpointKeep`, `SetStallRounds`, `SetCheckpointExcludes`), and the loader re-validates them.

## Review focus (inputs no task's tests exercise directly)
1. **The workspace already is a Git repo with its own `.git`, hooks and a `core.hooksPath`.** Expected: the shadow repo ignores all of it; the workspace `.git` is byte-identical afterwards. Pinned in Task 2.
2. **A secret file created by the Developer (`.env`, `id_rsa`) and a `node_modules` of 50,000 files.** Expected: neither is captured, restored or counted, and the checkpoint stays fast. Pinned in Task 1 and Task 2.
3. **Restore while the task that follows was half done, or while a run is active.** Expected: refused with a reason before anything is changed. Pinned in Task 5.
4. **A restore that fails half way (a locked file).** Expected: the files already restored are reported, and the pre-restore checkpoint makes Undo possible. Pinned in Task 5.
5. **A test whose command is identical but the lock file changed, or `git.exe` was updated.** Expected: the evidence is stale and the Reviewer is told to run it. Pinned in Task 6.

---

### Task 1: Policy, settings and the checkpoint index (pure and storage)

**Files:** Create `CheckpointPolicy.cs`, `CheckpointStore.cs`; modify `TaskBoard.cs` (settings on `ProjectInfo`, setters, loader), `Redaction` use only. Test: `tests/unit/Checkpoints.Tests/Program.cs` (+ csproj).

**Interfaces:**
- Produces: `CheckpointPolicy.IsExcluded(string relativePath, IReadOnlyList<string> userPatterns) -> bool`; `CheckpointPolicy.Defaults`; `Checkpoint { string Id (C1…); string TaskId; CheckpointKind Kind (Shadow|Snapshot|Integration|PreRestore); string Ref; DateTime At; int Files; string Summary; string? Note }`; `CheckpointStore.Load/Save/Add/List/Prune(workflow, workspace)` with the layout from `ProjectMemoryStore.PathOf` (`<key>.checkpoints.json`, per-checkpoint `board.json` and `memory.json` copies under `<key>.checkpoints\<id>\`).
- `TaskBoard.SetCheckpointKeep(int)`, `SetCheckpointExcludes(IEnumerable<string>)` returning `string?` (error), same style as `SetMaxReviewRounds`.

- [ ] **Step 1: tests** `policy_excludes_secrets_and_build_output` (`.env`, `.env.local`, `a/id_rsa`, `x.pem`, `node_modules/a.js`, `.git/config` excluded; `src/app.cs`, `environment.md` not), `policy_user_patterns_add_never_remove`, `policy_blocks_traversal_and_absolute_paths`, `store_round_trips_and_refuses_damaged_file_without_overwriting`, `store_prune_keeps_last_n`, `board_loads_without_checkpoint_settings_unchanged`.
- [ ] **Step 2:** run `dotnet run --project tests/unit/Checkpoints.Tests`; expect FAIL (types missing).
- [ ] **Step 3:** implement. Pattern matching: simple glob (`*`, `?`) on the normalized relative path and on each folder name; no regex from user input.
- [ ] **Step 4:** run it; expect PASS. Run `TaskBoard.Tests` once (settings touch the board file).
- [ ] **Step 5:** commit `Checkpoints: the policy (what is never captured), the settings and the index`.

### Task 2: Shadow Git repository

**Files:** Create `ShadowRepo.cs`; modify `GitWorktrees.cs` (`GitCli` only: one new entry `RunShadowAsync(shadowDir, workspace, args, ct)` that applies the existing `Safety` flags, `NoHooksFolder` and the repository-program check to the shadow repo). Test: `Checkpoints.Tests`.

**Interfaces:**
- Produces: `ShadowRepo(string shadowDir, string workspace, IReadOnlyList<string> userExcludes)` with `EnsureAsync(ct) -> string?` (error), `CommitAsync(message, ct) -> (string? Error, string? Commit, int Files)`, `ChangedSince(commit, ct) -> IReadOnlyList<ChangedFile>`, `RestoreAsync(commit, ct) -> RestoreResult { IReadOnlyList<string> Restored, Failed }`, `static bool Available()` (git.exe found). Uses `git --git-dir=<shadow> --work-tree=<workspace>`. The exclusions are written to the shadow's `info/exclude` from `CheckpointPolicy` on every commit.
- Consumes: `CheckpointPolicy`, `ChangedFile` (existing record).

- [ ] **Step 1: tests** (temp folders, real Git): `shadow_commit_tracks_workspace_without_touching_it`, `workspace_dotgit_is_byte_identical_after_commit_and_restore` (Review focus 1: a workspace repo with a hook and `core.hooksPath`; also asserts the hook never ran), `secrets_and_node_modules_are_not_committed` (`ls-tree` has no `.env`, no `node_modules`; Review focus 2), `restore_returns_files_and_removes_files_added_after_but_keeps_excluded`, `shadow_path_outside_app_folder_or_a_link_is_refused`, `no_git_available_reports_unavailable`.
- [ ] **Step 2:** run; expect FAIL.
- [ ] **Step 3:** implement. Restore = `read-tree`/`checkout-index` of that commit plus removal of tracked files that the commit lacks; never `clean` (untracked/excluded files, such as `.env`, are never deleted). The shadow's `HEAD` moves only by `commit`, never by restore.
- [ ] **Step 4:** run `Checkpoints.Tests` and `TaskRunner.Tests` (its worktree part exercises `GitCli`). Expect PASS.
- [ ] **Step 5:** commit `Checkpoints: a shadow Git repository in app data that tracks the workspace from outside`.

### Task 3: File snapshot fallback

**Files:** Create `FileSnapshots.cs`. Test: `Checkpoints.Tests`.

**Interfaces:**
- Produces: `FileSnapshots(string dir, string workspace, IReadOnlyList<string> userExcludes)` with `TakeAsync(id) -> (string? Error, int Files)`, `ChangedSince(id)`, `RestoreAsync(id) -> RestoreResult`. Content-addressed blobs (`blobs\<sha256>`), a manifest per snapshot (path to sha256). Only changed files are copied. Caps: 5 MB per file (a larger file is recorded as skipped and listed in `Note`), 5,000 files, 200 MB of blobs; over a cap the checkpoint is refused with the reason (no partial snapshot is ever presented as complete).

- [ ] **Step 1: tests** `snapshot_stores_only_changed_files`, `snapshot_restore_round_trips`, `snapshot_over_cap_is_refused_not_partial`, `snapshot_never_follows_a_link_out_of_the_workspace`, `snapshot_skips_excluded`.
- [ ] **Step 2:** run; FAIL. **Step 3:** implement (reuse `ProjectMemory.HashOf` made `internal` instead of a second hasher; paths checked by the same safe-path rule). **Step 4:** run; PASS.
- [ ] **Step 5:** commit `Checkpoints: the file snapshot fallback when Git is not installed`.

### Task 4: Taking checkpoints after approved tasks

**Files:** Create `CheckpointService.cs`; modify `TaskRunner.cs` (an option `Checkpointer` like `Context`; called after `board.Approve` in the Waterfall/non-worktree path, and after `IntegrateAsync` succeeds in the worktree path, recording `merged.Commit` as an `Integration` checkpoint), `ProjectDirector.cs` (builds the service, exposes `CheckpointProblem`). Test: `Checkpoints.Tests`, `TaskRunner.Tests` (one added case).

**Interfaces:**
- Produces: `CheckpointService.TakeAsync(TaskItem task, TaskBoard board, ProjectMemory? memory, CancellationToken) -> Checkpoint?`, choosing Shadow when `ShadowRepo.Available()`, else Snapshot. It copies the board JSON and the memory JSON (already redacted) into the checkpoint folder, then adds the index entry, then prunes.
- Consumes: Tasks 1–3.

- [ ] **Step 1: tests** `approved_task_takes_one_checkpoint_with_board_and_memory`, `rejected_or_blocked_task_takes_none`, `checkpoint_failure_is_reported_and_the_task_stays_completed` (decision 1), `parallel_records_the_integration_commit_only`, `manual_runs_without_a_project_take_none`.
- [ ] **Step 2:** run; FAIL. **Step 3:** implement. **Step 4:** run `Checkpoints.Tests` and `TaskRunner.Tests`; PASS.
- [ ] **Step 5:** commit `Checkpoints: one after every approved task (shadow repo, snapshot or the integration commit)`.

### Task 5: Restore and undo

**Files:** Modify `CheckpointService.cs`, `ProjectDirector.cs`, `TaskBoard.cs` (restore of a saved board, reusing the loader's validation), `ProjectMemory.cs` (`ReplaceWith(ProjectMemory saved)` validated, keeps revisions append-only by recording a new revision "restored from C#" rather than rewriting history), `Components/Pages/Home.Project.cs` and `Home.razor` (list, Restore and Undo buttons, typed confirmation). Test: `Checkpoints.Tests`.

**Interfaces:**
- Produces: `CheckpointService.RestoreAsync(string checkpointId, string confirmation, CancellationToken) -> RestoreOutcome { bool Ok; string? Refused; IReadOnlyList<string> Restored, Failed; string? UndoId }`. It first takes a `PreRestore` checkpoint (the current state), then restores files, board and memory. `Undo` is the same call with `UndoId`.

- [ ] **Step 1: tests** `restore_returns_files_board_and_memory`, `restore_can_be_undone_to_the_exact_prior_state`, `restore_refused_while_a_run_is_active_or_a_task_is_in_progress` (Review focus 3), `restore_refused_without_the_typed_confirmation`, `restore_with_a_locked_file_reports_it_and_keeps_undo` (Review focus 4), `restore_never_deletes_excluded_files`, `memory_revisions_stay_append_only_after_restore`.
- [ ] **Step 2:** run; FAIL. **Step 3:** implement. **Step 4:** run `Checkpoints.Tests`, `ProjectMemory.Tests`, `TaskBoard.Tests`; PASS.
- [ ] **Step 5:** commit `Checkpoints: restore of files, board and memory, confirmed by the person, and undoable`.

### Task 6: Test evidence and reuse (A5)

**Files:** Create `TestEvidence.cs`; modify `TaskRunner.cs` (record evidence after an approval; accept still-valid evidence for a test the Reviewer did not rerun), `ContextBuilder.cs` (one Optional line per valid evidence for the Reviewer: `[E3] T1 "npm test" passed at <time>, files unchanged: no need to rerun`), `Contracts.cs` only if `Contradictions` requires an observation for an unobserved pass (read lines 380–396 first; extend, never loosen). Test: `Checkpoints.Tests`, `ContextBuilder.Tests`.

**Interfaces:**
- Produces: `EvidenceFingerprint { Dictionary<string,string> Files; Dictionary<string,string> Manifests; string Config; string Environment }`, `TestEvidence.Capture(workspace, task, testCheck, observed) -> EvidenceRecord?` (only a passed, observed, exit 0 result; null when hashes cannot be taken, e.g. worktree mode), `TestEvidence.Validate(record, workspace) -> (bool Valid, string? Why)`.
- Manifests: `package.json`, `package-lock.json`, `yarn.lock`, `pnpm-lock.yaml`, `*.csproj`, `*.sln`, `packages.lock.json`, `global.json`, `nuget.config`, `requirements*.txt`, `pyproject.toml`, `poetry.lock`, `go.mod`, `go.sum`, `Cargo.toml`, `Cargo.lock`, at the workspace root and in the folders of the covered files. Config: `tsconfig*.json`, `jest.config.*`, `pytest.ini`, `.editorconfig`, `Directory.Build.props`, and the Architect's `Commands.Test`. Environment: decision 4. Records are stored in `<key>.evidence.json` (cap 200 records, redacted, atomic).

- [ ] **Step 1: tests** `valid_evidence_is_reused_in_the_reviewer_context`, `changed_covered_file_invalidates`, `changed_lock_file_invalidates` and `updated_tool_executable_invalidates` (Review focus 5), `changed_config_or_test_command_invalidates`, `failed_or_unobserved_result_is_never_stored`, `worktree_mode_never_stores_reusable_evidence` (decision 5), `evidence_is_never_valid_for_a_file_that_was_deleted`, `reviewer_prompt_without_valid_evidence_is_unchanged_byte_for_byte`, `an_approval_with_unobserved_tests_still_needs_valid_evidence_or_an_observation`.
- [ ] **Step 2:** run; FAIL. **Step 3:** implement. **Step 4:** run `Checkpoints.Tests`, `ContextBuilder.Tests`, `Contracts.Tests`, `TaskRunner.Tests`; PASS.
- [ ] **Step 5:** commit `Test evidence: a passed test is reused only while its files, manifests, configuration and tools are unchanged`.

### Task 7: No-progress detection (A8)

**Files:** Create `ProgressTracker.cs`; modify `TaskRunner.cs` (called in the reject path, before `board.Reject`'s round count blocks), `TaskBoard.cs` (`SetStallRounds`, `ProjectInfo.StallRounds`, default 2, 0 = off, range 2–5), `TaskItem` (a small `Progress` record: last failure signature, repeat count, last meaningful-file hash; loaded with defaults). Test: `Checkpoints.Tests`.

**Interfaces:**
- Produces: `ProgressTracker.Judge(ProgressState previous, ReviewReport report, IReadOnlyDictionary<string,string>? fileHashes) -> (ProgressState Next, bool Progress, string? Reason)`. **Progress means any of:** a criterion newly met; a different failure signature (the sorted set of unmet criteria, failed tests and `(criterion,file)` problems); a meaningful file change (the whitespace-insensitive content hash of a file changed). Touching a file without changing its content, or reformatting only whitespace, is not progress. When `fileHashes` is null (worktree mode), only the first two count.
- When the same signature repeats `StallRounds` times with no progress, the task is Blocked with: `No progress: the same failure ("…") repeated N times and no criterion newly passed and no meaningful file change.`

- [ ] **Step 1: tests** `identical_failure_without_change_stops_at_the_threshold`, `a_criterion_newly_passing_resets`, `a_different_failure_is_progress`, `whitespace_only_change_is_not_progress`, `touch_without_content_change_is_not_progress`, `threshold_is_configurable_and_zero_is_off`, `worktree_mode_without_hashes_uses_the_other_two_signals`, `old_board_without_progress_state_loads`.
- [ ] **Step 2:** run; FAIL. **Step 3:** implement. **Step 4:** run `Checkpoints.Tests`, `TaskRunner.Tests`, `TaskBoard.Tests`, `Waterfall.Tests`; PASS. Then grep `tests/e2e` for suites that reject repeatedly with identical feedback, and fix suite settings only (decision 3).
- [ ] **Step 5:** commit `No-progress detection: repeated identical failures with no progress block the task with the reason`.

### Task 8: External-change detection, panel, e2e48 and docs

**Files:** Modify `ProjectDirector.cs` (check inside `SaveMemory`'s sync point, before each task), `ProjectMemory.cs` (`MarkOutdatedForFiles(IEnumerable<string> files, string reason)`, a validated method so entries without hashes are also outdated), `Components/Pages/Home.Project.cs`/`Home.razor` (checkpoint list, evidence status Valid/Stale with the reason, external-change notice, settings: keep count, stall threshold, exclude list), `README.md`, `docs/…`, `tests/e2e/CATALOG.md`; create `tests/e2e/e2e48.mjs`.

**Rule:** only when a task is about to start and no task is InProgress or InReview. Changes since the last checkpoint in files that no unfinished (Blocked or Pending-with-report) task claims are "unexpected": the related memory becomes Outdated with the reason, and the files are listed in the panel. The work is not blocked. The next checkpoint includes them, labelled "includes external changes".

- [ ] **Step 1: unit tests** `unexpected_change_outdates_related_memory_and_is_listed`, `changes_of_a_blocked_task_are_expected`, `no_check_while_a_task_is_in_progress`, `excluded_files_are_never_reported`.
- [ ] **Step 2:** `e2e48`: Waterfall project with the fake Codex: two tasks complete (two checkpoints in the panel); the test edits a workspace file; the next start shows the external-change notice; Restore to the first checkpoint with the typed confirmation brings back the files, board and memory; Undo returns to the later state; a `.env` created by the fake Developer is in neither checkpoint. Expected: PASS via `.\tests\e2e\run-e2e.ps1 -Test e2e48 -Build`.
- [ ] **Step 3:** implement; run the unit suites again (`Checkpoints`, `ProjectMemory`, `ContextBuilder`, `TaskRunner`, `Waterfall`) once, then e2e48 and the related project suites e2e44–e2e47 only (no full regression, per the saved preference). Update docs and the e2e catalog.
- [ ] **Step 4:** commit `Checkpoints: external-change detection, the panel, e2e48 and docs`.

### Task 9 (separate approval, decision 2): Parallel restore

Only if approved: `WorktreeManager.ResetIntegrationAsync(commit, preRestoreBranch, ct)` (validates with `ValidateAsync`, refuses when a task worktree has uncommitted work, creates `aio/<slug>/before-restore-N` first, then `reset --hard` inside the integration worktree), tasks done after the checkpoint go back to Pending with their old branches kept, and tests `parallel_restore_keeps_the_old_tip_on_a_branch`, `parallel_restore_refuses_with_uncommitted_task_work`, `parallel_undo_returns_to_the_old_tip`. Commit `Checkpoints: restore of the integration branch in worktree runs`.

---

## Self-review
- **Spec coverage:** checkpoint after each approved task (Tasks 3–4); shadow repo and fallback (2–3); restore of files, board and memory, undoable (5); verification reuse with files, manifests, config and environment (6); no-progress, configurable (7); external-change detection (8); A5, A6, A8, A9 and every acceptance line (no `.git` write: Task 2; reuse never older than its files: Task 6; restore undoable: Task 5). One e2e restore in a Waterfall project: e2e48.
- **Names:** `Checkpoint`, `CheckpointService.TakeAsync/RestoreAsync`, `EvidenceFingerprint`, `ProgressTracker.Judge` and the setters are used identically in all tasks.
- **Proportion:** the plan lists signatures, test names and decisions only.

## Cost and risk notes
- **Test runs:** per task only the new suite plus the suites it touches; one e2e (e2e48) plus e2e44–e2e47 at the end. No full ~40 minute regression.
- **Largest risks:** Git behaviour of `--git-dir` with a `.git` already in the workspace (Task 2, tested first); behaviour change from the stall default (decision 3); Parallel restore (decision 2, isolated in Task 9).
