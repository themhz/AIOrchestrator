# Phase 2 — Validated Agent Contracts Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** In project runs, every Architect, Project Manager, Developer and Reviewer answer is a validated JSON contract. The Architect's
contract becomes blueprint items. Tasks point at blueprint IDs. A task completes only on a valid Reviewer approval, which must report
the task's required tests as passed.

**Architecture:**
- One `Contracts` module holds the schemas, the parsers/validators and the renderings.
- `SchemaFiles` writes the schemas for `codex exec --output-schema`.
- `ContractStep` wraps `AgentStepRunner` with the single correction run.
- The director (Architect, final review), `ProjectManager` (tasks) and `TaskRunner` (Developer, Reviewer, only when
  `TaskRunOptions.Contracts`) consume them.
- `ProjectMemory` commits the Architect's items, and `Observe` verifies or removes them with the plan.

**Tech Stack:** C# .NET 10, System.Text.Json, Blazor Server; Node.js fake Codex and e2e suites.

**Spec:** `docs/superpowers/specs/2026-12-05-phase2-agent-contracts-design.md` (and the roadmap's amendments A1–A9).

## Global Constraints

- **Contract scope**
  - Contracts only in project runs. Manual Task Board runs, canvas runs, sandboxes, sessions, security checks and MCP rules are unchanged.
  - Schemas are strict: every property is required, `additionalProperties: false`, and they use only `type`, `enum`, `properties`,
    `required`, `items` and `additionalProperties`. Limits are checked in C#.
  - The prompt names the fields in ONE line (`Contracts.FieldsLine`), never the schema.
  - Agents are never asked for the task id, the agent or the round.
- **Correction and failure**
  - One correction run per mismatch.
  - On a second mismatch:
    - Architect or Project Manager: project Failed.
    - Developer or Reviewer: task Blocked.
  - Exception: a Reviewer approval still missing test results is a send-back (G8).
  - The Developer's correction is a read-only reformat run (`agent.AsReadOnly()`), with its previous answer cut to 4,000 characters
    plus the error.
- **Texts and limits**
  - Every text is redacted with `Redaction.Redact`.
  - Essential texts (requirements, acceptance criteria, security constraints) are never cut: too long is a mismatch.
  - Lists hold ≤ 10 items for files, tests and deliverables per task, and ≤ 50 elsewhere. Texts are ≤ 300 characters per list item and
    ≤ 4,000 for summaries and feedback.
- **Compatibility and process**
  - Old boards and stores load unchanged (new fields optional).
  - The legacy review `{approved, feedback}` still parses (`ReviewDecision.TryParse` untouched).
  - TDD per task; targeted suites only (no full e2e regression); never push.

## Review Focus

- A Developer answer that is valid JSON but `status: blocked` while files changed → the task is Blocked with the reason, no review,
  and its files stay as they are (Waterfall: in the folder; Parallel: in its worktree). Test in Task 6.
- A plan rejected after the Architect's items were committed, then a new plan → the old items are removed, and the new ones get new IDs
  (never reused). Test in Task 4.
- Required tests written differently by the PM and by the Reviewer ("npm test" vs "NPM  test ") → they match (normalised). "npm test --
  -u" does not match. Test in Task 1.
- A project of the previous version paused in Execution (tasks without refs, no architecture items) → it continues with Developer and
  Reviewer contracts and completes. Test in Task 6.
- An app-data path with a space (`C:\Users\A B\AppData\...`) → `--output-schema` is quoted and works; a path with `&` or `"` → no flag,
  and the run still validates the answer. Test in Task 2.

---

### Task 1: The contracts (schemas, parsers, renderings)

**Files:**
- Create: `Contracts.cs`
- Create: `tests/unit/Contracts.Tests/Contracts.Tests.csproj`, `tests/unit/Contracts.Tests/Program.cs` (same layout as ProjectMemory.Tests)
- Modify: `tests/README.md` (list the project)

**Interfaces:**
- Produces:
  - `public enum ContractKind { Architect, Plan, Developer, Review, FinalReview }`
  - Records (all lists `IReadOnlyList<…>`, never null after parsing):
    - `ArchitectContract(string Summary, IReadOnlyList<ArchComponent> Components, IReadOnlyList<ArchInterface> Interfaces, IReadOnlyList<ArchDataItem> DataModel,
      IReadOnlyList<ArchDecision> Decisions, IReadOnlyList<ArchConstraint> Constraints, ArchCommands Commands, IReadOnlyList<string> Risks, IReadOnlyList<string> Order)`
    - `ArchComponent(string Name, string Responsibility, IReadOnlyList<string> Requirements, IReadOnlyList<string> Files)`
    - `ArchInterface(string Name, IReadOnlyList<string> Between, string Description)`
    - `ArchDataItem(string Name, string Description)`
    - `ArchDecision(string Decision, string Reason, IReadOnlyList<string> Requirements)`
    - `ArchConstraint(string Constraint, string Kind)` (`security|technical|convention`)
    - `ArchCommands(string Build, string Test, string Run)`
    - `DeveloperReport(string Status, string Summary, IReadOnlyList<string> FilesChanged, IReadOnlyList<CommandRun> Commands, IReadOnlyList<string> Decisions,
      IReadOnlyList<string> Limitations, IReadOnlyList<string> OpenIssues, string NotesForNext)`
    - `CommandRun(string Command, string Outcome, string Note)`
    - `ReviewReport(bool Approved, IReadOnlyList<TestResult> Tests, IReadOnlyList<ReviewProblem> Problems, string Feedback)`
    - `TestResult(string Test, string Result, string Details)`
    - `ReviewProblem(int Criterion, string File, string Problem)`
    - `FinalReport(bool Approved, IReadOnlyList<RequirementProblem> Problems, string Feedback)`
    - `RequirementProblem(string Requirement, string Problem)`
  - `public static class Contracts`:
    - `string Schema(ContractKind kind)`
    - `string FieldsLine(ContractKind kind)`
    - `(ArchitectContract? Value, string? Error) ParseArchitect(string answer, IReadOnlySet<string> requirementIds)`
    - `(DeveloperReport? Value, string? Error) ParseDeveloper(string answer)`
    - `(ReviewReport? Value, string? Error) ParseReview(string answer, TaskItem task, bool requireTests = true)`
    - `(FinalReport? Value, string? Error) ParseFinal(string answer, IReadOnlySet<string> requirementIds)`
    - `IReadOnlyList<string> MissingTests(TaskItem task, ReviewReport report)`
    - `string Render(ArchitectContract c)`, `string Render(DeveloperReport r)`, `string Render(FinalReport r)`

- [ ] **Step 1: Write the failing tests** in `Contracts.Tests`, one section each:
  - **Architect**
    - a full valid answer parses;
    - prose around the JSON is ignored (first `{` to last `}`);
    - a missing property → error naming it;
    - a component ref `R9` not in `{R1,R2}` → error `unknown requirement R9`;
    - constraint kind `legal` → error;
    - a 4,001-character `summary` → error (not cut);
    - `sk-` + 40 letters in a decision → redacted in the value;
    - 51 components → error.
  - **Developer**
    - `done` and `blocked` parse;
    - `status: finished` → error;
    - a `filesChanged` entry `..\x` or `C:\x` → error;
    - an outcome `ok` → error.
  - **Review**
    - Shape: a valid approval parses; `criterion: -1` → error; the legacy `{"approved":true,"feedback":""}` (no `tests`) → error (for
      contracts).
    - Missing tests: for a task with `Tests=["npm test"]`:
      - approved with `tests:[{"test":"NPM  test ","result":"passed",…}]` → ok;
      - with `"result":"failed"` → error `npm test has no passing result`;
      - with `"test":"npm test -- -u"` → error;
      - with `requireTests:false` → ok.
    - `MissingTests` returns exactly the missing ones.
  - **Final:** problems with `R1` → ok; with `R7` → error.
  - **Renderings**
    - `Render(ArchitectContract)` contains every component name, decision and constraint, and is the same string for the same input.
    - `Render(DeveloperReport)` starts with the summary and lists the files and the open issues.
  - **Schemas**
    - Each of the five schemas is valid JSON.
    - Every object level has `additionalProperties:false`, and `required` equals its property names.
    - The schemas use no keyword outside the allowed set.
    - `FieldsLine` is < 300 characters.
- [ ] **Step 2: Run to verify it fails.**
  Run `dotnet run --project tests/unit/Contracts.Tests`. Expected: build error (`Contracts` not defined).
- [ ] **Step 3: Implement `Contracts.cs`.**
  - Parse with `JsonDocument` (`MaxDepth = 16`) and read each property explicitly. No reflection serializer, so that errors name the field.
  - Errors read `<path>: <problem>`, e.g. `components[2].requirements[0]: unknown requirement R9`.
  - Test names are matched normalised: lower-case, whitespace collapsed, trimmed.
  - The schemas are static strings built by a small helper that emits strict objects.
- [ ] **Step 4: Run to verify it passes.** Same command. Expected: `ALL PASSED`.
- [ ] **Step 5: Commit** `Contracts: built-in schemas, validation and renderings for the four roles`.

### Task 2: Delivering the schema to Codex (and to the fakes)

**Files:**
- Create: `SchemaFiles.cs`
- Modify: `Agent.cs`
  - add `OutputSchema` and `WithOutputSchema`;
  - extract the command string into `internal static string Command(string mcpOverrides, string security, string sandbox, string cd, CodexSession? resume, string? outputSchema)`.
- Modify: `tests/fake-codex/exec.mjs`
  - read `--output-schema <file>`;
  - unless the instructions contain `STUBRAW`, make the final message fit the schema: keep a JSON object's own values, fill the missing
    required properties (string `""`, array `[]`, boolean `false`, enum = first value, object = filled recursively). A non-JSON final
    becomes the filled object with its text in the first of `summary` / `feedback`.
- Create: `tests/unit/Shared/StructuredOutput.cs`
  - `public static string Fit(string? schemaPath, string output)`: the same filling, in C#, for the in-process fakes.
  - Compile it into Waterfall.Tests, Worktrees.Tests, TaskRunner.Tests and Profiles.Tests (`<Compile Include="../Shared/StructuredOutput.cs" />`).
  - Their `Fake` / `PmFake.RunAsync` return `StructuredOutput.Fit(OutputSchema, answer)`.
- Test: `tests/unit/AIOrchestrator.Tests/Program.cs` (new section).

**Interfaces:**
- Consumes: `Contracts.Schema(kind)` (Task 1).
- Produces:
  - `public static string? SchemaFiles.PathOf(ContractKind kind)`
    - It writes `<dir of TaskStore.Directory>\schemas\<kind lower>-v1.json` atomically when the file is missing or different.
    - It returns null when the path fails `ProjectWorkspace.Check`-style validation (quotes or cmd metacharacters) or on an IO error.
  - `public string? Agent.OutputSchema { get; private set; }`
  - `public Agent Agent.WithOutputSchema(string? path)`, using `MemberwiseClone`, so the runtime type (a test fake) is kept.

- [ ] **Step 1: Write the failing tests.**
  - `Agent.Command`:
    - with a schema `C:\A B\s.json`, the `exec` command contains `--output-schema "C:\A B\s.json"`;
    - the `exec resume` command contains it too;
    - without a schema, neither command contains `--output-schema`;
    - the rest of each string equals today's (assert the exact two strings for a fixed input).
  - `SchemaFiles.PathOf(ContractKind.Developer)`:
    - returns a path whose file equals `Contracts.Schema(Developer)`;
    - a second call does not rewrite the file (unchanged `LastWriteTimeUtc`);
    - with `AIORCHESTRATOR_TASKS` set under a folder named `a&b`, it returns null.
  - `WithOutputSchema` on a subclass returns that subclass with the path set; the original is unchanged.
- [ ] **Step 2: Run to verify it fails.** Run `dotnet run --project tests/unit/AIOrchestrator.Tests`. Expected: build errors (`Command`, `PathOf`, `WithOutputSchema`).
- [ ] **Step 3: Implement.** `RunAsync` passes `OutputSchema` into `Command`. Add the fake-Codex filling and `StructuredOutput.Fit`, and
  wire the fakes. The fakes change nothing yet, because no one sets a schema.
- [ ] **Step 4: Run to verify it passes.** Run the same command, then `dotnet run --project tests/unit/Waterfall.Tests` and
  `dotnet run --project tests/unit/Worktrees.Tests`. Expected: all pass, with the same counts as before.
- [ ] **Step 5: Commit** `Contracts: --output-schema for codex exec and resume; schema files in the app data; fakes that honour a schema`.

### Task 3: One correction run (`ContractStep`)

**Files:**
- Create: `ContractStep.cs`
- Test: `tests/unit/TaskRunner.Tests/Program.cs` (new section, with its `Fake`)

**Interfaces:**
- Consumes:
  - `AgentStepRunner.RunAsync(nodeId, agent, prompt, info, where, sessionKey, ct)`
  - `SchemaFiles.PathOf` and `Agent.WithOutputSchema` (Task 2)
- Produces:
  - `public sealed record ContractRun<T>(T? Value, string? Error, bool Cancelled, string? Mismatch, string? LastOutput) where T : class`
    - `Error` = the agent run failed.
    - `Mismatch` = still invalid after the correction (`Value` null).
  - `public static Task<ContractRun<T>> ContractStep.RunAsync<T>(AgentStepRunner steps, string nodeId, Agent agent, ContractKind kind, string prompt, StepInfo info,
    string? where, string? sessionKey, Func<string, (T? Value, string? Error)> parse, bool reformatOnly, CancellationToken ct) where T : class`
  - `public static string ContractStep.CorrectionNote(string error)`
    - Text: `"\n\nYour previous answer did not match the required format: {error}\nAnswer again with ONE JSON object of that format and nothing else."`

- [ ] **Step 1: Write the failing tests** with a fake that answers from a queue:
  - A valid first answer → one run, `Value` set, `Mismatch` null.
  - Invalid then valid:
    - two runs;
    - the second prompt ends with `CorrectionNote(error)`;
    - with `reformatOnly:true` the second run's sandbox is ReadOnly, and its prompt contains the previous answer (cut to 4,000) and not
      the task prompt.
  - Invalid twice → two runs, `Mismatch` = the second error, and `LastOutput` = the second answer.
  - Every run's agent has `OutputSchema == SchemaFiles.PathOf(kind)`.
  - A cancelled first run → `Cancelled`, no second run.
- [ ] **Step 2: Run to verify it fails.** Run `dotnet run --project tests/unit/TaskRunner.Tests`. Expected: build error (`ContractStep`).
- [ ] **Step 3: Implement `ContractStep.RunAsync`.** Both runs go through `steps.RunAsync` (recorded, budget-gated, same `StepInfo`; the
  correction's `info` carries the decision text `format corrected` or `format still wrong`).
- [ ] **Step 4: Run to verify it passes.** Same command. Expected: `ALL PASSED`.
- [ ] **Step 5: Commit** `Contracts: one correction run, then a clear failure`.

### Task 4: The Architect's contract becomes the blueprint

**Files:**
- Modify: `ProjectMemory.cs` (`CommitArchitecture`, the approval and outdating in `Observe`, the load rule for Verified items)
- Modify: `ProjectDirector.cs`
  - The Architect phase uses `ContractStep` with `ContractKind.Architect`.
  - Its prompt lists the requirements as `R1: …` from the blueprint, and adds `FieldsLine`.
  - `p.Plan = Contracts.Render(contract)`.
  - `memory.CommitArchitecture(contract, $"{architectId}/architect")` is called before `Save()`. A refusal is a mismatch handled like
    any other.
  - A second mismatch → `End(Failed, "The Architect's answer did not match its contract twice: …")`.
- Test: `tests/unit/ProjectMemory.Tests/Program.cs`, `tests/unit/Waterfall.Tests/Program.cs`

**Interfaces:**
- Consumes: `ArchitectContract`, `Contracts.Render` (Task 1); `ContractStep` (Task 3).
- Produces:
  - `public const string ArchitectReason = "Architect plan", ApprovedReason = "Plan approved", OutdatedReason = "Plan outdated";`
  - `public string? ProjectMemory.CommitArchitecture(ArchitectContract c, string author)` (null = committed). One revision:
    - Remove every active non-requirement item.
    - Add C (`"{Name}: {Responsibility}"`, Refs = the R-IDs, Files), I, M, D (Refs = the R-IDs), and K (Essential when the kind is `security`).
    - All Proposed.
  - `Observe` additions (idempotent):
    - The plan entry turns Verified by `user` → revision `ApprovedReason` (author `user`) updating every active Proposed non-requirement item to Verified.
    - The plan entry turns Outdated (rejected or restarted) → revision `OutdatedReason` (author `app`) removing every active non-requirement item.
  - Prepare's rule:
    - Verified is accepted only for non-requirement items, in a revision with author `user` and reason `ApprovedReason`.
    - Otherwise it is refused at runtime, and read as Assumed (and noted) on load.

- [ ] **Step 1: Write the failing tests.**
  - **ProjectMemory.Tests**
    - `CommitArchitecture` adds C1, D1 and K1 as Proposed, with refs.
    - A second commit removes them and adds C2…, never reusing an ID.
    - Observe with the plan at PlanApproval then Execution → one `Plan approved` revision, and the items Verified.
    - Observe again → no new revision.
    - Rejected (Plan null + PlanFeedback) → `Plan outdated` removes them.
    - A file whose Verified item comes from an `Architect plan` revision → read as Assumed, with a correction.
    - The same item from a `Plan approved` revision by `user` → stays Verified.
  - **Waterfall.Tests** (fakes via `StructuredOutput`)
    - A project's Architect prompt lists `R1: Build the shop`.
    - After the plan, the store has one `Architect plan` revision. The board's `Plan` is the rendering.
    - An Architect answering `STUBRAW`-style invalid JSON twice → Failed before the Project Manager, with 2 Architect runs.
    - Invalid once → the plan proceeds.
    - Approve → the items Verified.
    - Reject then a new plan → the old items removed, new IDs.
- [ ] **Step 2: Run to verify it fails.** Run `dotnet run --project tests/unit/ProjectMemory.Tests`, then
  `dotnet run --project tests/unit/Waterfall.Tests`. Expected: build error (`CommitArchitecture`), then FAILs on the new sections.
- [ ] **Step 3: Implement** as in Interfaces. The approval and outdating hook into the two places where `Observe` marks the plan entry.
- [ ] **Step 4: Run to verify it passes.** Both projects: `ALL PASSED`.
- [ ] **Step 5: Commit** `Contracts: the Architect's contract is committed to the blueprint; the plan approval verifies it`.

### Task 5: The Project Manager's tasks point at the blueprint

**Files:**
- Modify: `ProjectManager.cs`
  - `PlannedTask` gains `IReadOnlyList<string> Requirements, Components, Files, Tests, Deliverables` and `string Risk` (defaults empty).
  - `ParsePlan` reads them.
  - `Apply(..., IReadOnlyCollection<BlueprintItem>? blueprint = null)` validates the refs against the active items.
  - `BuildPrompt` lists the R and C items and the new fields when a blueprint is given.
  - `RunPlanAsync(..., IReadOnlyCollection<BlueprintItem>? blueprint = null, bool correct = false)`: when `correct` and the plan was
    refused, it runs once more with `ContractStep.CorrectionNote(errors)`.
- Modify: `TaskBoard.cs`
  - `TaskItem` gains `Requirements, Components, Files, Tests, Deliverables` (`List<string>`), `Risk` (`string?`) and
    `Report` (`DeveloperReport?`).
  - Load validation: the same limits as Task 1, refs shaped `^[RC][1-9]\d{0,5}$`.
- Modify: `ExecutionProfiles.DeferReview`, adding `&& t.Tests.Count == 0`.
- Modify:
  - `ProjectDirector.cs`: the Planning phase passes `memory?.Blueprint` and `correct: true`, and the schema via `WithOutputSchema(SchemaFiles.PathOf(ContractKind.Plan))`.
  - `Components/Pages/Home.razor` / `Home.Project.cs`:
    - the plan approval shows each task's R/C refs and tests;
    - `PlanCoverage(blueprint, board.Proposed)` lists the uncovered R-IDs as `p.proj-coverage`;
    - the task card shows the refs.
- Test: `tests/unit/TaskRunner.Tests/Program.cs` (ProjectManager sections), `tests/unit/TaskBoard.Tests/Program.cs`

**Interfaces:**
- Consumes: `ProjectMemory.Blueprint` (Phase 1); `ContractStep.CorrectionNote` (Task 3).
- Produces:
  - `TaskItem.Requirements/Components/Files/Tests/Deliverables/Risk/Report`
  - `public static IReadOnlyList<string> ProjectManager.Uncovered(IReadOnlyCollection<BlueprintItem> blueprint, IEnumerable<TaskItem> tasks)`: the R-IDs that no task
    and no component references, in ID order.

- [ ] **Step 1: Write the failing tests.**
  - Validation: a task with `requirements:["R1"], components:["C1"], tests:["npm test"], risk:"high"` applies, and the fields are
    stored. Each of these is refused, naming the task and the field:
    - `R9`;
    - `C9`;
    - `risk:"huge"`;
    - an 11th test;
    - a file `..\x`.
  - `requirements:[]` applies (coverage is only a warning).
  - `Uncovered` with R1..R3, one task on R1 and C1 covering R2 → `["R3"]`.
  - The prompt with a blueprint contains `R1:` and `C1:`.
  - `RunPlanAsync(correct:true)`: a refused first plan + a good second → 2 PM runs, applied once. Two refusals → `Error`.
  - TaskBoard: the new fields round-trip; an old board file without them loads.
  - `DeferReview(Economy, simple task with Tests)` is false.
- [ ] **Step 2: Run to verify it fails.** Run `dotnet run --project tests/unit/TaskRunner.Tests`, then
  `dotnet run --project tests/unit/TaskBoard.Tests`. Expected: build errors (new members).
- [ ] **Step 3: Implement.** Existing callers keep working (all new parameters optional).
- [ ] **Step 4: Run to verify it passes.** Both, plus `Waterfall.Tests` and `Worktrees.Tests`: `ALL PASSED`.
- [ ] **Step 5: Commit** `Contracts: the Project Manager's tasks carry requirement and component IDs, files, tests, risk and deliverables`.

### Task 6: The Developer and Reviewer contracts, the completion rule, the final review

**Files:**
- Modify: `TaskRunner.cs`
  - `TaskRunOptions` gains `bool Contracts = false`.
  - In BOTH the sequential loop and `RunIsolatedAsync`, when `options.Contracts`:
    - **implement:** `ContractStep` with `ContractKind.Developer`, `reformatOnly:true`.
      - `status: blocked` → `board.Block(id, "The developer reported it blocked: " + summary)`, and no review.
      - `done` → `task.Report = report; board.Submit(id, Contracts.Render(report))`.
      - A second mismatch → `Block(id, "The developer's answer did not match its contract twice: …")`.
    - **review:** `ContractStep` with `ContractKind.Review`, parse = `ParseReview(answer, task)`.
      - Valid → approve or reject, as today.
      - A second mismatch where `ParseReview(last, task, requireTests:false)` is an approval → `Reject(id, "No passing result was reported for the required test(s): …")`.
      - Any other second mismatch → `Block`, as for an invalid review today.
- Modify: `TaskPrompts.Implement` / `TaskPrompts.Review`
  - An optional `bool contracts` appends `FieldsLine`.
  - `Review` lists the task's `Tests` under `Required tests (report each one):`.
- Modify: `ProjectDirector.cs`
  - `new TaskRunOptions(..., Contracts: true)`.
  - Both final reviews use `ContractStep` with `ContractKind.FinalReview` and `ParseFinal`.
  - `p.FinalFeedback = Contracts.Render(final)` (the problems with their R-IDs, then the feedback).
- Test: `tests/unit/Waterfall.Tests/Program.cs`, `tests/unit/Worktrees.Tests/Program.cs`

**Interfaces:**
- Consumes: Tasks 1–5.
- Produces: `TaskRunOptions.Contracts`; `TaskItem.Report` filled; `Result` = the rendering.

- [ ] **Step 1: Write the failing tests.**
  - **Waterfall**
    - A full project with contracts completes. Each task has a `Report`, and its `Result` starts with the summary.
    - A Developer answering `{"status":"blocked","summary":"needs an API key",…}` → the task is Blocked with that reason, the Reviewer
      did not run for it, and the project is NeedsAttention.
    - A task with `Tests=["npm test"]`:
      - a Reviewer approving without tests twice → the task is sent back with "No passing result … npm test";
      - a Reviewer reporting `passed` → Completed.
    - A Developer answering invalid JSON twice → Blocked "did not match its contract twice". The second run was read-only and its prompt
      contains the first answer.
    - A project of the previous version in Execution (tasks without refs, a text plan) → it completes.
    - The final review's problems with R1 → `FinalFeedback` contains `R1`.
  - **Worktrees:** the same `blocked` and completion-rule cases in Parallel mode. The final review's R-IDs reach the corrective PM prompt.
  - **Manual runs:** a `TaskRunner` without `Contracts` → prompts without `FieldsLine`, and no agent with `OutputSchema` (unchanged behaviour).
- [ ] **Step 2: Run to verify it fails.** Run `dotnet run --project tests/unit/Waterfall.Tests`, then
  `dotnet run --project tests/unit/Worktrees.Tests`. Expected: FAILs on the new sections.
- [ ] **Step 3: Implement** as in Files.
- [ ] **Step 4: Run to verify it passes.** Waterfall, Worktrees, TaskRunner, Profiles and UsageBudget tests: `ALL PASSED`.
- [ ] **Step 5: Commit** `Contracts: Developer and Reviewer contracts in project runs; a task completes only on a valid approval with its test results`.

### Task 7: e2e46, docs

**Files:**
- Create: `tests/e2e/e2e46.mjs`. It uses the header and helpers of e2e45.
- Modify: `tests/fake-codex/exec.mjs` (the `STUBRAWONCE` directive: raw output on the first run of the instructions only)
- Modify: `tests/e2e/CATALOG.md` (regenerate with `node tests/e2e/make-catalog.mjs`)
- Modify: `README.md` (Project section and changelog line)
- Modify: the design doc (an "Implemented" note)

- [ ] **Step 1: Write e2e46** (a Waterfall project, two developers):
  - Every Codex run of the project (from `STUBEXECLOG` argv) has `--output-schema` with an existing file.
  - The plan approval shows components (`.proj-plan-text` contains the component name) and `p.proj-coverage` naming the uncovered R-ID.
  - Developer A with `STUBRAW` and a non-JSON final on its first run (`STUBRAWONCE`, a new fake-Codex directive: raw only on the first
    run, keyed by the instructions' first line) → the task still completes. The log shows a second, read-only run.
  - A task whose PM entry has `tests:["npm test"]`, with a Reviewer approving without tests → the board shows the task sent back
    (Rounds ≥ 1). The feedback names `npm test`.
- [ ] **Step 2: Run** `./tests/e2e/run-e2e.ps1 -Test e2e46 -Build`. Expected: FAIL only if Tasks 1–6 missed something; fix and rerun to
  all PASS.
- [ ] **Step 3: Regression.** `foreach ($t in "e2e39","e2e43","e2e44","e2e45") { ./tests/e2e/run-e2e.ps1 -Test $t }`. Expected: all
  PASS (their fixtures keep working through the fake's schema filling).
- [ ] **Step 4: Docs.** Regenerate the CATALOG. README: one paragraph on contracts and the completion rule, and a changelog line.
- [ ] **Step 5: Commit** `Contracts: e2e46, docs`.
