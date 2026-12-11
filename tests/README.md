# Tests

Everything that tests AI Orchestrator lives here. **The default is always the fake Codex**: no AI request, no network, no changes
to your real workflows, history or Codex configuration. Tests that use the **real** Codex are in [`live/`](live) and only run when
you opt in explicitly.

```
tests/
├── README.md              this file
├── unit/                  .NET console tests (no browser, no Codex)
│   ├── AIOrchestrator.Tests/   executor + history: retry, Continue Loop, limits, live activity per run (fake agents); local access rules (loopback, token)
│   ├── AgentActivity.Tests/    live agent activity: the event parser, redaction, limits, history
│   ├── Contracts.Tests/        agent contracts: the schemas, the instructions, strict validation, contradictory reviews, observed evidence, renderings
│   ├── SharedMemory.Tests/     shared memory: validation, limits, thread safety
│   ├── TaskBoard.Tests/        Task Board: validation, circular dependencies, persistence, isolation, untrusted files
│   ├── TaskRunner.Tests/       Project Manager plan validation and the task runner: scheduling, review, limits, Stop (fake agents)
│   ├── Profiles.Tests/         token economy of projects: efforts per profile, focused prompts, review-only tasks, deferred reviews, cost per task and phase (fake agents)
│   ├── Waterfall.Tests/        waterfall projects and the plan approval: the plan waits, rejections, one task at a time in the folder, no Git (fake agents)
│   ├── ProjectMemory.Tests/    the project memory: blueprint revisions (replay, never rewritten), memory entries, requirements capture, observing the board, the store file
│   ├── UsageBudget.Tests/      Usage Budget: the arithmetic, the self-pausing gate, chains / parallel / loops / Retry / Continue Loop / tasks, persistence across restarts (fake agents)
│   └── Worktrees.Tests/        Git worktree isolation and the autonomous project with REAL Git in temp repositories: hooks off, no repository-controlled programs (filters, drivers, tampered metadata), worktrees, merges, conflicts, parallel tasks, phases, approval (fake agents)
├── e2e/                   browser end-to-end suites (Node.js) + runners
│   ├── run-e2e.ps1             run ONE suite
│   ├── run-all.ps1             FULL REGRESSION (all suites, one after the other)
│   ├── e2e.mjs, e2e2.mjs … e2e59.mjs   (there is no e2e8: it was a diagnostic and is now diagnostics/mcp-panel.mjs; e2e53 and e2e54 are reserved for work not merged yet)
│   ├── diagnostics/            scripts that only print or capture something for a person to look at: NOT tests, never part of a regression
│   ├── mock/                   mock MCP servers (stdio and HTTP) used by the MCP suites
│   ├── CATALOG.md              what every suite covers (generated: node tests/e2e/make-catalog.mjs)
│   └── make-catalog.mjs
├── fake-codex/            the fake `codex` CLI the e2e suites run the app against (codex.cmd, exec/app-server/mcp stubs)
├── live/                  OPT-IN tests with the REAL Codex (see "Live tests")
└── .work/                 created by the runners: logs, throw-away workflows/history, browser profiles. Git-ignored; safe to delete.
```

## Requirements

- Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Node.js](https://nodejs.org/) 22 or newer
  (the suites use the built-in `fetch` and `WebSocket`; there is nothing to `npm install`).
- Microsoft Edge or Google Chrome (the suites drive it headless through the DevTools protocol). Another Chromium-based browser can be
  chosen with `$env:AIO_BROWSER = "C:\path\to\browser.exe"`.
- The e2e runners start the app on **http://localhost:5199** and the browser on DevTools port **9333**. Both ports must be free
  (stop a running app first); the runner refuses to start otherwise, so it never drives an instance you are using.

All commands below are run from the repository root (the folder that contains `AIOrchestrator.csproj`).

## Unit tests

```powershell
dotnet run --project tests/unit/AIOrchestrator.Tests     # executor, retry, Continue Loop, history, live activity per run (fake agents), local access rules
dotnet run --project tests/unit/AgentActivity.Tests       # live agent activity: parser, redaction, limits
dotnet run --project tests/unit/SharedMemory.Tests       # shared memory
dotnet run --project tests/unit/TaskBoard.Tests           # Task Board (a throw-away folder in %TEMP%)
dotnet run --project tests/unit/TaskRunner.Tests          # Project Manager plans and the task runner (fake agents)
dotnet run --project tests/unit/Profiles.Tests            # execution profiles (token economy) of autonomous projects
dotnet run --project tests/unit/Change.Tests              # Phase 6: hints, file areas, impact analysis on a fixture graph, corrective plan, invalidation, at-risk dependents, verification, modes, storage; feature names and suggestions, the AI analysis (a fake agent), preview, confirmation and re-analysis
dotnet run --project tests/unit/Report.Tests              # what the dashboard tells a person: features by area, problems in plain words, why it stopped, whether it can be used, where each button leads (no agents)
dotnet run --project tests/unit/Dashboard.Tests           # Phase 7: the dashboard snapshot: active stage, Completed / Verified / Accepted / Outdated / At risk, iterations, graph layers, cost counted once (no agents)
dotnet run --project tests/unit/History.Tests             # the Execution History as shown: step types, verdict vs run status, task titles, iterations, the latest Final Review, filters, search (no agents)
dotnet run --project tests/unit/Progress.Tests            # what the app shows of its own work: stages, commands, bounded and redacted output, reported by verification and the browser checks (no agents)
dotnet run --project tests/unit/Verification.Tests        # verification run by the app: code fingerprint, authorized commands, reuse, environment vs defect; one real `codex sandbox` check (skipped without Codex)
dotnet run --project tests/unit/Repair.Tests              # autonomous repair (no agents): the issue registry - one issue per problem, re-opened only on evidence, known issues, closed by passing checks; the loop guard, the planning of a round and the authorization
dotnet run --project tests/unit/Approval.Tests            # Phase 5: approval gates, requests and their application, external actions, architecture diff, the Project Chat (no agents)
dotnet run --project tests/unit/Checkpoints.Tests         # checkpoints: policy, shadow repository / snapshots, restore writer, store, evidence (REAL Git in %TEMP%)
dotnet run --project tests/unit/Waterfall.Tests           # waterfall projects and the plan approval (fake agents, a folder in %TEMP%, no Git)
dotnet run --project tests/unit/UsageBudget.Tests         # Usage Budget Control (fake agents that report 20 credits per run)
dotnet run --project tests/unit/Worktrees.Tests           # Git worktree isolation (needs git on the PATH; repositories in %TEMP%, no remote)
```
Each prints `PASS`/`ok` and `FAIL` lines and exits with a non-zero code if a check fails. They start no Codex and write no files.

## End-to-end suites (fake Codex)

The suites drive the real page with real mouse events. Each one needs the app **built in Release** (`bin\Release`): either build it
yourself or add `-Build`.

### Run one suite
```powershell
dotnet build -c Release                                   # once, and after changing the app
.\tests\e2e\run-e2e.ps1 -Test e2e33                       # one suite (Continue Loop)
.\tests\e2e\run-e2e.ps1 -Test e2e29 -Build                # build first, then run
.\tests\e2e\run-e2e.ps1 -List                             # the available suites
```
The output is one `PASS` / `FAIL` line per check; the script's exit code is 0 when the suite passed. The runner starts the app and a
headless browser, runs `tests/e2e/<suite>.mjs`, and always stops both again. The app only accepts a signed-in browser: the runner
chooses the access token for the run (`AIORCHESTRATOR_ACCESS_TOKEN`, random, never printed), starts the browser at the app's sign-in
link and waits until it is on the app's page (`AIORCHESTRATOR_NO_BROWSER=1` keeps the app from opening a browser of its own). See [`e2e/CATALOG.md`](e2e/CATALOG.md) for what each
suite covers; for example:

| Suite | Covers |
|---|---|
| `e2e` | canvas smoke test (never clicks Run) |
| `e2e2`–`e2e4` | agent settings, connections, execution order |
| `e2e5`, `e2e6` | the Loop node, the IF node |
| `e2e7`, `e2e9`–`e2e13` | MCP servers: panel, add/remove, per-agent selection, tool discovery, activity, per-tool permissions |
| `e2e15` | parallel branches |
| `e2e16`, `e2e17` | saving and loading workflows, the execution history |
| `e2e18`, `e2e19` | shared memory, agent memory |
| `e2e20` | token usage and subscription limits |
| `e2e21`–`e2e23` | Project Workspace and sandbox, project-level MCP configuration, the verified security configuration (also: web search off, no secret environment variables for agents' commands, Codex's Windows sandbox set up, browser / computer-use tools off) |
| `e2e24` | session reuse |
| `e2e25`, `e2e26` | UTF-8 handling, cost estimates per model |
| `e2e27`, `e2e28` | Stop, Pause/Resume |
| `e2e29` | Retry |
| `e2e30`, `e2e31` | Requirements saved with a workflow, model and reasoning-effort selection |
| `e2e32` | connector routing and waypoints |
| `e2e33` | Continue Loop |
| `e2e34` | Live agent activity: the current activity and elapsed time, the scrollable list, redaction, loops, parallel branches, Stop, Retry, history |
| `e2e35` | Task Board: create / edit / assign / move / delete, circular dependencies, persistence, isolation per workflow and workspace, storage outside the workspace |
| `e2e49` | Approval modes and interventions (fake Codex): Manual mode (Accept / Send back with feedback, a mode switch at the next gate), Autonomous plan approval recorded as the app's, the Project Chat from stored data with no agent call and one read-only *Ask with AI*, a requirement added / changed as blueprint revisions, an external action (deployment) blocked until authorized |
| `e2e51` | Live Dashboard (fake Codex): the ring with the Blueprint at its centre and the active stage, inspecting a stage / task / agent / memory entry, no agent call while browsing, cost, Chat and requests docked, a bug cycle seen live (iteration 2), accepting an unverified change from the dashboard, a narrow screen |
| `e2e55` | The Execution History as a person reads it (records written by the test, no agent runs): the latest Final Review pinned with every finding, newest first by day, technical detail folded, filters, search, copy buttons, old sparse records, a narrow screen, the stored files unchanged |
| `e2e56` | Autonomous repair through the page (fake Codex and fake command sandbox): authorizing it, a rejected final review repaired, verified and reviewed again until Completed, and a problem that does not go away stopping at the authorized round with the reason; the dashboard's repair view (also on a narrow screen) and "Authorize one more round" |
| `e2e57` | Recovery of a project that stopped at a rejected final review before the app kept a list of issues (fake Codex and fake command sandbox): the preview writes nothing and says what is missing, the confirmation runs no agent and keeps every task, and Continue repairs the finding without reviewing the unchanged code again |
| `e2e58` | Live progress of the app's own work: a recovery with a slow build is watched in the project panel and the Live Dashboard (stages, running command, output as it arrives, locked settings), survives a page refresh, and ends with exit codes and a copyable, redacted log |
| `e2e59` | The dashboard report and its buttons: a stopped project explained in plain words (why, usable or not, unfinished, next steps, limits, problems, features), and each button opens the right panel and marks the field without saving, authorizing or running anything |
| `e2e52` | Browser Testing (fake Codex, real headless Chromium for the unreachable target): the per-project settings (validation, nothing invalid saved), a browser check that cannot reach its target is an environment failure (Developer not run again, the independent task continues, wait panel), Continue without browser evidence (task done, never Verified, memory Assumed), the dashboard Browser tab. No AI requests. |
| `e2e50` | Bug reports and change requests (fake Codex): a bug on a finished project is analysed with no agent call and its impact (touched task, At-risk dependent) is shown first; approving runs only the corrective task and its review; the touched task's memory is Outdated then Verified again by the app, the dependent is Cleared, nothing unaffected runs again, no repeated final review; a second cycle with a rewritten requirement (blueprint revision) and the final review requested; an impact that cannot be determined asks the person; Autonomous goes on by itself |
| `e2e48` | Checkpoints and restore (fake Codex, Git): the initial checkpoint and one per approved task listed in the panel, `.env` in none; a file edited outside the app needs a second confirmation; Restore with the typed id brings back the files and board, Undo returns to the later state |
| `e2e43` | Runs outlive the browser: a project and a workflow run go on when the page is closed; a new tab / a refresh shows the live progress and controls (Pause, Resume, Stop act on that run); a second start runs nothing twice; the sign-in still applies |
| `e2e42` | Who may use the app (security, raw HTTP + the browser): nothing without the session cookie (pages, files, Blazor negotiation and WebSocket), signing in, Host checks against DNS rebinding, Origin / Sec-Fetch-Site checks, framing headers, a browser without the sign-in link, loopback-only start (refused addresses), the token never in the output |
| `e2e41` | A REAL restart of the application (ONLY its process killed in the middle of a project: its Job Object ends the running agent, its cmd.exe and child; then started again): the same history record, tokens, costs and budget limit restored, the interrupted run as unknown cost, nothing repeated or counted twice |
| `e2e40` | Execution profiles (real Git, fake Codex): Economy vs Quality efforts per role and complexity, review-only tasks left out, deferred reviews, concise prompts, cost per phase and task |
| `e2e39` | Autonomous team (Start Project, real Git, fake Codex): team selection, all phases, read-only Architect and final review, the detailed approval preview (files, full diff, exact commit), explicit approval before the user's branch, Stop / Continue, budget pause between phases |
| `e2e38` | Git worktree isolation (real Git, fake Codex): parallel tasks in their own worktrees, dependencies, integration before Completed, conflicts, no changes to the workspace's branch, no hooks, removal, sequential mode |
| `e2e37` | Usage Budget: entry and validation, the progress display, pausing when it is reached or the cost is unknown, raising it and resuming, Retry / Continue Loop / parallel / tasks, the history |
| `e2e36` | Project Manager and task execution: validated plans, duplicates, scheduling by dependencies, task context, automatic statuses, review and corrections, limits, failures, Stop, sessions, usage, history |

To keep a change cheap, run **the suites that touch it**, not everything (a handful of suites takes minutes).

### Full regression
```powershell
.\tests\e2e\run-all.ps1 -Build                  # every suite, one after the other
.\tests\e2e\run-all.ps1 -Only e2e29,e2e33       # a selection, with a summary
.\tests\e2e\run-all.ps1 -Skip e2e24             # everything except some suites
```
The full regression runs all 41 suites sequentially and takes **a long time (roughly 40–60 minutes)**, because the fake agents
deliberately take a moment to run. A summary goes to `tests/.work/full-regression/summary.txt` with one log per suite; the exit
code is 0 only if every suite passed. Live tests are never part of it.

### Diagnostic scripts (not tests)
`tests/e2e/diagnostics/` holds scripts that make **no checks**: they print or capture something for a person to look at, so they can
never fail and are never part of a regression (`run-all.ps1` and the catalog only take the `e2e*.mjs` suites). Run one like a suite:
`.\tests\e2e\run-e2e.ps1 -Test diagnostics/mcp-panel` (prints the MCP Servers panel and saves `tests/.work/mcp-real.png`).

### Where the state goes
The runner writes everything to `tests/.work/` and points the app there with `AIORCHESTRATOR_WORKFLOWS`, `AIORCHESTRATOR_HISTORY`,
`AIORCHESTRATOR_AGENTMEMORY` and `AIORCHESTRATOR_TASKS`, so your real data is never touched. Look there when a suite fails: `stub-calls.log` (every prompt
the fake agents received), `stub-exec.log`, `stub-args.log`, the history files in `history-test/`, and the screenshots some suites
take. Delete the folder at any time: `Remove-Item tests\.work -Recurse -Force`.

## The fake Codex

`tests/fake-codex/codex.cmd` is put first on the `PATH` by the runner, so every `codex` call the app makes (`login status`,
`exec`, `mcp list/get/add/remove`, `app-server`) is answered by the stubs in that folder. The prompt of a fake agent is its
instructions, and **directives** in the instructions steer what it does:

| Directive (own line in the agent's instructions) | Effect |
|---|---|
| `STUBFINAL <text>` | the final response of the agent |
| `STUBAPPROVEAT <n>` | a reviewer: rejects (`review #<run>`) until its n-th run, then approves (`{"approved": true}`) |
| `STUBUSAGE <in> <cached> <out>` / `STUBNOUSAGE` | the token usage reported (repeatable: one turn each) / none |
| `STUBFAILN <n>` / `STUBFAILRESUME <n>` | fail the first n runs / the first n *resumed* runs (for Retry) |
| `STUBERROR <text>` / `STUBSTDERRFAIL <text>` / `STUBNOFINAL` | fail with a Codex error / a stderr message / finish without a final message |
| `STUBSLEEP <s>` / `STUBHANG <s>` / `STUBHANGRESUME <s>` | be slower / stay busy (for Stop and Pause) / only when resumed |
| `STUBPARTIAL <text>` / `STUBCHILD` | write a partial message before hanging / start a child process (the whole tree must be stopped) |
| `STUBTOOL <server> <tool> <s> [fail]` | emit an MCP tool call (name, status, duration) |
| `STUBWRITE <path> <text>` | simulate the sandbox: write only in `workspace-write` and only inside `--cd` |
| `STUBNOTHREAD` / `STUBBADTHREAD` / `STUBFORGET` / `STUBRESUMEOTHER` | session edge cases (no id, an invalid id, an unsaved session, a different session on resume) |
| `STUBMSG <text>` | an agent message that is not the final response (live activity) |
| `STUBCMD <s> <exit> <command line>` | a command that runs for <s> seconds and ends with that exit code; its *output* is a secret marker that must never be shown |
| `STUBFILE <add\|update\|delete> <path>` / `STUBPLAN <done> <total>` / `STUBSEARCH <query>` | a file change / a plan update / a web search |
| `STUBPMFILE` (environment variable, set by the runner) | the answer of the Project Manager agent: the content of that file (the word `FAIL` makes it fail); the tests write the plan there; a file `<STUBPMFILE>.usage` ("<input> <cached> <output>") gives its token usage |
| `STUBIMPACTFILE` (environment variable, set by the runner) | the answer of the Impact Analyst agent (what a change request concerns): the content of that file; without one it finds nothing |
| `STUBMANY <n>` / `STUBSECRETCMD` | n short messages (the limit on kept events) / a command line that contains credentials (they must be redacted) |

Older, simpler markers (`FAILME`, `REVIEW_ALWAYS`, `REVIEW_NEVER`, `REVIEW_SECOND`, `REVIEW_BAD`) are still understood. The full
list and the exact behaviour are in the header comments of `fake-codex/exec.mjs` and `fake-codex/appserver.mjs`. The runner sets the
`STUB*` environment variables (log and state files under `tests/.work/`) that the suites read to check what the app asked for.

## Live tests (opt-in)

These use the **real** Codex CLI with **your** ChatGPT login. Some make **real AI requests that count against your usage**.
They refuse to run unless you opt in explicitly:

```powershell
$env:AIORCHESTRATOR_LIVE_TESTS = "1"
.\tests\live\run-live.ps1 -Test resume              # 2 real AI requests: a new session, then `codex exec resume`
.\tests\live\run-live.ps1 -Test sandbox             # real AI requests: the sandbox modes of the real Codex
.\tests\live\run-live.ps1 -Test e2e14               # browser test: a real agent run with a temporary local MCP server
.\tests\live\run-live.ps1 -Test mcp-permissions     # read-only `codex mcp list/get` (no AI request)
.\tests\live\run-live.ps1 -Test security-verify     # read-only `codex mcp` + `app-server config/read` (no AI request)
```
Without `AIORCHESTRATOR_LIVE_TESTS=1` every one of them exits immediately with an explanation (the .NET programs check it too, so
`dotnet run --project tests/live/LiveResume` is refused as well). They work in disposable folders under `tests/.work/live` and never
need to be part of a normal change. `run-e2e.ps1 -Real` (the real `codex` on the PATH for a normal suite) needs the same opt-in.

## Writing a new suite

1. Copy the closest existing suite (`e2e33.mjs` is a good template: it has the helpers for clicking, typing, loading a workflow
   from a file, running it and reading the fake Codex's logs) and keep its header (the helper block before the first scenario).
2. Describe the workflow as a JSON file in `process.env.AIORCHESTRATOR_WORKFLOWS`, load it through the UI, press Run, then assert
   with `check("what must be true", condition, "details")`; a failed check sets the exit code.
3. Steer the fake agents with directives (above) and assert on what the app did by reading the stub logs.
4. Run it with `run-e2e.ps1 -Test <name>` and regenerate the catalog: `node tests/e2e/make-catalog.mjs`.

## Troubleshooting

| Problem | Fix |
|---|---|
| `Port 5199 or 9333 is already in use` | stop the running app / browser (`Get-NetTCPConnection -LocalPort 5199,9333` shows who holds them) |
| `The app is not built in Release` | `dotnet build -c Release` or add `-Build` |
| `No Edge or Chrome found` | set `$env:AIO_BROWSER` to a Chromium-based browser |
| a suite hangs or fails oddly after an aborted run | stop leftover processes (`Get-Process AIOrchestrator`, headless browsers on port 9333) and delete `tests/.work` |

## What is deliberately not here
No credentials, no personal data, no recorded executions: the history and workflow folders the suites use are created fresh in
`tests/.work` on every run. The values that look like secrets in the suites (`sk-leak-check`, `tok-abc123`) are fake canaries that
the tests use to prove that the app never leaks them.
