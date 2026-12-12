# AI Orchestrator: guide for Claude Code

A .NET 10 Blazor Server app (Windows) that runs Codex CLI agents as a workflow canvas and as an autonomous project team
(plan, build, verify, review, repair). The README describes what it does; this file says how to work on it.

## Run and build

- `dotnet run` starts it on http://localhost:5199. The person using it may have it open: **never stop a process you did not start**.
- Build for tests with `-c Release`. A running app locks `bin\Debug`, so unit tests are run as
  `dotnet run --project tests/unit/<Area>.Tests -c Release`.

## Layout (see README "Project layout")

`Projects/` the autonomous team (ProjectDirector), `Repair/` issues, planner, loop guard, `Tasks/` board, contracts, task runner,
`Verification/` build, test and browser checks, `Reporting/` what the dashboard says, `Components/` the single page (Home.*.cs partials),
`Codex/` the Codex CLI wrapper, `Security/`, `Checkpoints/`, `tests/unit` one project per area.

## Tests

- Unit tests use fake agents: no Codex, no network, no AI request. Add the test first, watch it fail for the right reason, then fix.
- Run the **new tests and the related suites** after a change (for example Repair, Waterfall, Report, Dashboard for repair work).
  Run all `tests/unit` projects before a commit that changes shared code. They take a few minutes.
- **Do not run the e2e regression** (`tests/e2e/run-all.ps1`, 40-60 minutes) for a normal change. The e2e runners use ports 5199 and 9333
  and stop AIOrchestrator processes, so they would end the person's running app. Run one suite (`run-e2e.ps1 -Test eNN`) only
  when the change touches that page, and only with the app closed.
- Never point a test at the person's real data (`%LOCALAPPDATA%\AIOrchestrator`) or at a project folder they are working in. Use a
  copy in the scratchpad, and compare the real folders before and after.

## Rules of this code base

- Anything an agent returns is untrusted: strict JSON schemas (with length limits, in the schema and in the instructions), a validation step, and at most
  one correction run. A limit that is exceeded is recovered for the invalid fields only, never by repeating a whole review.
- Decisions that can be made by code are made by code (no AI call): grouping, planning checks, the loop guard, recovery.
- Every stored fact has an owner. A round's outcome, an issue's state and a task's state come from one place (`IssueRegistry`, the board), and
  a view or a guard reads the current value, not a copy taken earlier.
- A stop must say its real reason (`HumanReasonKind`). Never reuse "another repair would not help" for a different failure.
- Secrets are redacted before anything is stored, shown or logged. The app never pushes or deploys on its own.
- Costs are estimates. Do not present them as billing.

## Working with the person who uses it

- Reply in the language they write in (they write Greek): short, plain sentences, and what is verified apart from what is not.
- Every instruction about the UI names the exact place to click (the panel, the button, the line it is under).
- Commit and push only when asked. End commit messages with the attribution line the session gives.
- A project folder they asked you not to touch (for example the application being built by the orchestrator) is read-only for you.
- When something still runs in the background, say so and end with "please wait...".

## Workflow (Superpowers skills)

Use the skills before acting, not after:
- `superpowers:brainstorming` before a new feature or a behaviour change (skip it for a clear bug fix).
- `superpowers:systematic-debugging` for any failure: find the cause with evidence (read the stored state, reproduce on a copy) before a fix.
- `superpowers:test-driven-development` for every fix and feature, as above.
- `superpowers:verification-before-completion` before saying that something works: run the checks and report what they showed, and what was not run.
- Specs and plans live in `docs/superpowers/specs` and `docs/superpowers/plans`, dated `YYYY-MM-DD-<topic>.md`.
