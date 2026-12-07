# Release checklist, real-project test and known limitations

Status: all seven phases of the Part 2 roadmap are implemented and merged locally into `main` (not pushed). **Feature freeze:** only fixes found by the verification below.

## Release checklist
- [ ] Working tree clean, `main` builds in Release with 0 warnings that matter (`dotnet build -c Release`).
- [ ] All unit suites pass (`tests/README.md` lists them; the Phase 6 and 7 ones: Change, Dashboard, Waterfall, Approval).
- [ ] Full e2e regression passes once (`tests/e2e/run-all.ps1`, about 40 min, fake Codex). Not run since the Phase 6/7 changes: run it before tagging.
- [ ] One real-project run in Autonomous mode (below) completes and its result is checked by a person.
- [ ] A bug report on that finished project is analysed, fixed and verified (or accepted) without a restart.
- [ ] A checkpoint restore and its Undo work on the real project.
- [ ] Cost shown in the dashboard is compared with what Codex / your account reports.
- [ ] No secret appears in the board, memory, chat, evidence or checkpoint files of the real run (search them for your keys).
- [ ] Nothing was pushed or deployed by the app (check `git log` / remotes of the workspace).
- [ ] Tag and push only after you approve (the app never pushes).

## Testing a new real project in Autonomous mode
1. **Prepare:** Codex CLI installed and signed in; a new, empty folder for the Project Workspace; `git init` it (needed for checkpoints / worktrees). Use a small, well-bounded idea first (a CLI tool or a small web page with tests), not your real repository.
2. **Workflow:** write the Requirements as short bullet points (one requirement per line: they become R1, R2 ...). Add agents: an Architect, one or two Developers (workspace-write), a Reviewer (read-only). Save the workflow and set its workspace to the new folder.
3. **Safety first:** in *Usage Limits* set a budget you accept losing; leave external-action authorization as it is (publishing, deploying, pushing stay blocked until you authorize them per task).
4. **Project panel:** open **Autonomous project**, pick the Architect, the Reviewer and the Developers, choose the **Waterfall** mode for a first run (no merge step), the profile **Economy** or **Balanced**, and set the approval mode to **Autonomous**.
5. **Start** and open the **Dashboard**. Watch: the active stage on the ring, the agents row, task states, cost. A plan that fails validation, a blocked task or an external action stops the project for you (*Needs attention*): that is intended.
6. **Intervene at least once:** ask the Chat "what is blocked?", send a Priority or Memory request, and Pause / Resume once.
7. **When Completed:** check the files and run the project's own tests yourself; compare with the Requirements. In the dashboard confirm every task is **Verified** (anything Completed, Outdated, At risk or Accepted is not).
8. **Change cycle:** report a real bug (Bug, hint a task id), read the impact before approving, approve, watch iteration 2 finish. Try one *Accept without full re-verification* only if a change ends in *Needs attention*.
9. **Recovery:** in the Safety tab restore the first task's checkpoint (type its id), check the files, Undo the restore.
10. **Afterwards:** note tokens / credits per verified task, total time, how many tasks needed review rounds, and every surprise.

## Known limitations
- **Never run against the real Codex end to end by the test suites:** every automated test uses the fake Codex. Real output (schemas, token usage, pricing, resume) is verified only by the manual run above. The roadmap's `--output-schema` question depends on the installed Codex version.
- **Cost is an estimate** from reported tokens and the built-in price table; unpriced runs are flagged and excluded from the totals. The fake Codex reports no cost, so cost display is covered by unit tests only.
- **Impact analysis is deterministic, not semantic:** it matches requirement ids, components, task ids, files and dependencies, plus interface / database / configuration / dependency file patterns. A bug whose cause is elsewhere needs a hint, and an unclear report asks you instead of guessing.
- **Regression selection** is the touched tasks' required tests carried to the corrective task (at most 10 tests); a task whose tests do not all fit is not re-verified and the project waits for you (re-check or accept).
- **Accepted** is a person's decision, not a verification: such tasks stay Outdated / At risk and are shown that way.
- **Not built in Phase 6/7 (kept simple):** AI wording of corrective tasks, a known-issue memory note for bugs, reopening a Parallel project already merged into your branch, charts, per-iteration cost history, a separate dashboard route, polling (the dashboard updates when the page renders, like the rest of the project panel).
- **Dashboard:** a very deep dependency chain makes the graph wide (it scrolls); the ring and layout were checked at 1500 and 760 px wide only; elapsed times refresh only on render.
- **Browser Testing (Part 3):** Waterfall projects only (Parallel / worktree runs do not use it). Chromium (~170 MB) is downloaded only when you press "Install browser" and lives in `%LOCALAPPDATA%\AIOrchestratorrowsers`. The optional start command is run by the Orchestrator through `cmd.exe` in the workspace and is trusted like any command you type: only you can set it. Agents ask for a check with a spec file `.aio/browser/<task>.json`; the real Chromium run is covered by `Browser.Tests` and `e2e52`, the pipeline by `Waterfall.Tests` with a fake browser; no real Codex run has produced a spec yet.
- **Notifications:** the Windows toast (PowerShell) and the ntfy.sh phone message are tested with fakes only; use "Send a test" in the Notifications panel to check them on your machine.
- **Reviewer format:** the Reviewer's output schema is limited to the task's own ids (criteria AC.., tests T..), a test id filed as a problem's criterion is corrected deterministically (the problem is kept, named "[T1] ..."), and a review that still cannot be read blocks the task with its implementation kept: "Ask the Reviewer again" (Project panel) re-runs only the review. The Final Review's requirement ids have no such correction yet.
- **Change after a rejected final review:** an approved bug report or change takes the project back to Execution; the corrective task and the re-checks run and are reviewed before the final review is asked again, and a project saved at "final review" with open work recovers the same way on Continue (a waiting corrective task whose report was cut by an earlier version gets the whole report back). The final review is not told which findings a report covers: findings you leave out of the report stay yours to report. Continue on a rejected final review with nothing open still runs the review again (for work you fixed by hand).
- **Browser verification handoff:** a Developer's "blocked" stops the task unless its report says, by kind (`blockers`), that only the Orchestrator's own verification is pending and no required test failed; free text is never interpreted. A task blocked by a report without that field can be sent to verification from the Project panel ("Verify and review"), which runs no Developer and verifies nothing by itself: that is your judgement that the work is complete, checked by the browser and the Reviewer. A browser spec declares an intended error page with `"status":404` on its `goto` (400-499); without it, a run whose only findings are such pages asks you instead of sending the task back. A 403 / 404 with an empty body is still reported as a failed step by Chromium.
- **Duplicate and cancelled change requests:** a request identical to one that still has an effect (same kind, text, hints and requirement rewrite, case and spacing aside) is refused; a differently worded report of the same problem is not detected. An approved request can be cancelled from the Project panel while nothing runs: its unfinished tasks leave the plan and are kept in the board's history with their cost, completed tasks and every file stay as they are (nothing is reverted: use a checkpoint restore if you want the files back). Memory and test evidence come back only when none of the cancelled work ran, nothing else holds the task, its requirements read as before and its files are byte-for-byte unchanged; otherwise they stay Outdated / invalid. Cancelling the only change of a project that was Completed does not mark it Completed again: Continue runs the final review.
- **Execution History:** a presentation of the stored records only (they are never rewritten). A record does not store the project iteration or the task titles: they are worked out from the stored prompts and from the task board of that execution, so after a project is reset (or its board deleted) its older records have no iteration headings, and a task named in no stored prompt shows as "Task N". "Correction" means a task run again after a rejection, or the corrective task of a bug report / change. The pinned Final Review is the newest one that decided something; it says so when other work ran after it. An open history does not refresh by itself while a project runs: go back to the list and open it again.
- **Platform:** developed and tested on Windows with Edge / Chrome (headless); other platforms and browsers are untested.
- **Parallel mode** (worktrees, merges, integration approval) is covered by tests with the fake Codex and real Git, not by a real long run.

## Remaining verification (not done yet)
1. Full e2e regression and all unit suites on the merged `main` (only directly affected tests were run for Phases 6 and 7).
2. The real Autonomous project above, then a real Parallel project including the integration approval.
3. An independent review of the Phase 6 and Phase 7 code (not done, to save cost) and a security pass on the new inputs: change reports, hints, requirement text, dashboard text (cut and redacted, but not externally reviewed).
4. Real-Codex check of token usage / cost against the account.
5. Long-run stability: memory file growth, board size at 100+ tasks, a restart in the middle of a run, a failed checkpoint during a change cycle.
6. A manual accessibility and small-screen pass of the dashboard (keyboard, focus, reduced motion).
