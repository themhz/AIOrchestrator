# Phase 2 — Validated Agent Contracts Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** In project runs, every Architect, Project Manager, Developer and Reviewer answer is a validated JSON contract.
- The Architect's contract becomes blueprint items: Proposed, then Approved by the person.
- Tasks cover every mandatory requirement (or defer it) and carry stable criterion and test IDs.
- A task completes only on a valid, non-contradictory Reviewer assessment.
- Agent-reported test results are kept apart from the exit codes the app observed.

**Architecture:**
- `Contracts` holds the schemas, the instructions, the parsers/validators, the contradiction rules and the renderings.
- `SchemaFiles` writes the schemas for `codex exec --output-schema`.
- `ContractStep` wraps `AgentStepRunner` with the single correction run (a read-only reformat for the Developer) and collects the observed
  commands.
- The director (Architect, final review), `ProjectManager` (tasks, coverage) and `TaskRunner` (Developer, Reviewer, only when
  `TaskRunOptions.Contracts`) consume them.
- `ProjectMemory` commits the Architect's items, and `Observe` approves or removes them with the plan.

**Tech Stack:** C# .NET 10, System.Text.Json, Blazor Server; Node.js fake Codex and e2e suites.

**Spec:** `docs/superpowers/specs/2026-12-05-phase2-agent-contracts-design.md` (with its review amendments of 2026-12-06, and the
roadmap's A1–A9).

## Global Constraints

- **Contract scope**
  - Contracts only in project runs. Manual Task Board runs, canvas runs, sandboxes, sessions, security checks and MCP rules are unchanged.
  - Schemas are strict: every property is required, `additionalProperties: false`, and they use only `type`, `enum`, `properties`,
    `required`, `items` and `additionalProperties`. Limits are checked in C#.
  - Enforced: the prompt names the fields in ONE line. Not enforced: the compact template. Both come from `Contracts.Instructions`.
  - Agents are never asked for the task id, the agent or the round.
- **States**
  - Proposed (an agent proposed it), Approved (a person accepted it), Verified (the app observed it). One never stands in for another.
  - An agent's claim is never Verified.
- **Correction and failure**
  - One correction run per mismatch. On a second mismatch:
    - Architect or Project Manager: the project is Failed.
    - Developer: the task is Blocked.
    - Reviewer: a contradictory approval is sent back (Reject); any other mismatch Blocks.
  - The Developer's correction is a read-only reformat. It gets the whole previous answer (never cut; over 50,000 characters it is not
    attempted), the errors and the observed commands. It must invent nothing.
- **Texts and limits**
  - Every text is redacted with `Redaction.Redact`.
  - Essential texts (requirements, acceptance criteria, required tests, security constraints, contract fields) are never cut: too long is
    a mismatch.
  - Lists hold ≤ 10 items for files, tests and deliverables per task, and ≤ 50 elsewhere. Texts are ≤ 300 characters per list item and
    ≤ 4,000 for summaries, details and feedback.
- **Compatibility and process**
  - Old boards and stores load unchanged (new fields optional; old tasks get AC IDs on load; Phase 1.1 memory files are migrated).
  - The legacy review `{approved, feedback}` still parses outside projects (`ReviewDecision.TryParse` untouched).
  - TDD per task; targeted suites only (no full e2e regression); never push, never merge without approval.
  - Contract tests run with the fakes' automatic filling OFF (`STUBSTRICT` / `Strict = true`).

## Review Focus

- **A requirement referenced only by a component's refs:** it is not covered. The plan is corrected once, and fails if it is still
  uncovered. Test in Task 5.
- **A person edits a task's criteria mid-project** (reorders two, edits one):
  - the unchanged ones keep their IDs, and the edited one gets the next number;
  - a Reviewer answering the old ID is a mismatch.
  - Test in Task 5.
- **A Developer whose `npm test` failed (exit 1) and then passed (exit 0) in the same run:**
  - the latest observed result is a pass, so there is no contradiction;
  - an exit 1 from an earlier round does not count.
  - Test in Tasks 1 and 6.
- **An app-data path with a space** (`C:\Users\A B\AppData\...`): `--output-schema` is quoted and works. **A path with `&` or `"`:** no
  flag, the compact template is in the prompt, and the answer is still validated. Test in Task 2.
- **A project of the previous version paused in Execution**, with Economy-deferred Completed tasks and tasks without IDs:
  - it continues;
  - the old tasks get AC IDs, every remaining task is reviewed, and the deferred ones stay Completed.
  - Test in Task 6.
- **A Phase 1.1 memory file with a Verified plan entry and a Verified `final:` entry:** they load as Approved and Assumed, without a
  correction warning. Test in Task 4.

---

### Task 1: The contracts, and redaction that is fast on any input

**Files:**
- Create: `Contracts.cs`
- Create: `tests/unit/Contracts.Tests/Contracts.Tests.csproj`, `tests/unit/Contracts.Tests/Program.cs` (same layout as ProjectMemory.Tests)
- Modify: `Redaction.cs` (the `UrlCredentials` and `SecretAssignment` rules)
- Modify: `tests/unit/AIOrchestrator.Tests/Program.cs` (section 8: the redaction regression test)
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
    - `ReviewReport(bool Approved, IReadOnlyList<CriterionResult> Criteria, IReadOnlyList<TestResult> Tests, IReadOnlyList<ReviewProblem> Problems, string Feedback)`
    - `CriterionResult(string Id, bool Met, string Details)`, `TestResult(string Id, string Result, string Details)`, `ReviewProblem(string Criterion, string File, string Problem)`
    - `FinalReport(bool Approved, IReadOnlyList<RequirementProblem> Problems, string Feedback)`, `RequirementProblem(string Requirement, string Problem)`
  - Mutable classes (stored on the board by Task 5):
    - `public sealed class TaskCheck { string Id; string Text; }`: a required test (`T1`).
    - `public sealed class CommandEvidence { string Command; int ExitCode; string Role; int Round; DateTime At; }`: an observed command.
  - `public static class Contracts`:
    - `string Schema(ContractKind kind)`
    - `string Instructions(ContractKind kind, bool enforced)`
      - Enforced: ONE line naming the fields, < 300 characters.
      - Not enforced: the compact template with every field, its allowed values and the rules, < 1,500 characters.
    - `(ArchitectContract? Value, string? Error) ParseArchitect(string answer, IReadOnlySet<string> requirementIds)`
    - `(DeveloperReport? Value, string? Error) ParseDeveloper(string answer)`
    - `(ReviewReport? Value, string? Error) ReadReview(string answer, IReadOnlyList<string> criterionIds, IReadOnlyList<string> testIds)`: the
      shape, the limits and known IDs, with no duplicates.
    - `IReadOnlyList<string> Contradictions(ReviewReport r, IReadOnlyList<string> criterionIds, IReadOnlyList<TaskCheck> tests, IReadOnlyList<CommandEvidence> observed)`
    - `(ReviewReport? Value, string? Error) ParseReview(string answer, IReadOnlyList<string> criterionIds, IReadOnlyList<TaskCheck> tests, IReadOnlyList<CommandEvidence> observed)`
      = `ReadReview`, then `Contradictions` joined into the error.
    - `(FinalReport? Value, string? Error) ParseFinal(string answer, IReadOnlySet<string> requirementIds)`
    - `bool MatchesTest(string test, string command)`: normalised (lower-case, whitespace collapsed) containment.
    - `CommandEvidence? LatestFor(TaskCheck test, IEnumerable<CommandEvidence> observed)`
    - `IReadOnlyList<string> Unsupported(DeveloperReport r, string previousAnswer, IReadOnlyList<CommandEvidence> observed)`
      - A file or a command with outcome `passed` or `failed` is unsupported when it appears neither in the previous answer (normalised,
        `\` read as `/`) nor among the observed commands.
    - `string Render(ArchitectContract c)`, `string Render(DeveloperReport r)`, `string Render(FinalReport r)`

- [ ] **Step 1: Write the failing tests.**
  In `Contracts.Tests`, one section each:
  - **Architect**
    - a full valid answer parses;
    - prose around the JSON is ignored (first `{` to last `}`);
    - a missing property → an error naming it;
    - a component ref `R9` not in `{R1,R2}` → error `unknown requirement R9`;
    - constraint kind `legal` → error;
    - a 4,001-character `summary` → error (not cut);
    - `sk-` + 40 letters in a decision → redacted in the value;
    - 51 components → error.
  - **Developer**
    - `done` and `blocked` parse;
    - `status: finished` → error;
    - a `filesChanged` entry `..\x` or `C:\x` → error;
    - outcome `ok` → error.
  - **Review shape** (the task has `AC1, AC2`, tests `T1 "npm test"`):
    - a valid answer parses;
    - criterion id `AC9` → error `unknown criterion AC9`;
    - `AC1` twice → error;
    - test id `T7` → error;
    - a problem's criterion `AC3` → error, `""` → ok;
    - the legacy `{"approved":true,"feedback":""}` → error.
  - **Contradictions:**
    - approved with AC1 and AC2 met and T1 passed → none;
    - approved with AC2 missing → `AC2 is not reported met`;
    - approved with AC2 `met:false` → the same;
    - approved with T1 `failed` or `not-run` or missing → `T1 (npm test) is not reported passed`;
    - approved with one problem → `an approval lists problems`;
    - rejected with empty feedback and no problems → `a rejection must say what to fix`;
    - rejected with feedback → none.
  - **Observed evidence:**
    - `MatchesTest("npm test", "powershell -Command \"NPM  test\"")` is true;
    - `MatchesTest("npm test -- -u", "npm test")` is false;
    - an approval with T1 passed while the latest matching observed command has exit 1 → `T1 was observed failing (exit 1)`;
    - exit 1 then exit 0 (later `At`) → none;
    - a non-matching failing command → none.
  - **Unsupported**
    - a report with file `src/a.cs` when the previous answer says `src\a.cs` → none;
    - file `b.cs` not in the answer → `b.cs`;
    - a command `npm test` (passed) found only in the observed commands → none;
    - an invented command → it is listed.
  - **Final**
    - problems with `R1` → ok;
    - with `R7` → error;
    - approved with a problem → error;
    - rejected with no problems and empty feedback → error.
  - **Renderings**
    - `Render(ArchitectContract)` contains every component name, decision and constraint, and is the same string for the same input.
    - `Render(DeveloperReport)` starts with the summary and lists the files, the commands and the open issues.
  - **Schemas and instructions**
    - Each of the five schemas is valid JSON.
    - Every object level has `additionalProperties:false`, and `required` equals its property names.
    - The schemas use no keyword outside the allowed set.
    - `Instructions(k, true)` is one line < 300 characters.
    - `Instructions(k, false)` names every property of the schema and is < 1,500 characters.
  - **AIOrchestrator.Tests section 8 (redaction):**
    - each of `new string('x', 200_000)`, `"a-"`×100,000, `"a."`×100,000, `"a="`×100,000 and `"https://"`+`"a"`×200,000 redacts in
      < 1,000 ms;
    - the existing cases are unchanged;
    - `https://user:pw@host` → `https://[redacted]@host`;
    - `git+ssh://u:p@h` keeps `git+ssh://`;
    - `password_token=abcd1234` → `password_token=[redacted]`;
    - `MY_API_KEY=topsecret` → `MY_API_KEY=[redacted]`;
    - `max_tokens: 100` is unchanged.
- [ ] **Step 2: Run to verify it fails.**
  Run `dotnet run --project tests/unit/Contracts.Tests`, then `dotnet run --project tests/unit/AIOrchestrator.Tests`.
  Expected: a build error (`Contracts` is not defined), then FAILs on the timing checks.
- [ ] **Step 3: Implement `Contracts.cs` and the two redaction rules.**
  - **Parsing:** with `JsonDocument` (`MaxDepth = 16`), reading each property explicitly so that errors name the field.
  - **Errors** read `<path>: <problem>`, e.g. `components[2].requirements[0]: unknown requirement R9`.
  - **Schemas:** static strings, built by a small helper that emits strict objects.
  - **Redaction:**
    - `UrlCredentials` becomes `(?i)\b([a-z][a-z0-9+.-]{0,31}://)[^/\s:@]+:[^/\s@]+@`.
    - `SecretAssignment` drops the leading `\b[\w.-]*` and keeps the name by matching from the secret word.
      - The replacement keeps the matched name: `$1$2[redacted]`.
      - The texts that are redacted stay the same; the tests above pin this.
- [ ] **Step 4: Run to verify it passes.** Same commands. Expected: `ALL PASSED` for both.
- [ ] **Step 5: Commit** `Contracts: schemas, instructions, validation, contradictions and renderings; redaction in linear time`.

### Task 2: Delivering the schema to Codex (and to the fakes); observed exit codes

**Files:**
- Create: `SchemaFiles.cs`
- Modify: `Agent.cs`
  - add `OutputSchema` and `WithOutputSchema`;
  - extract the command string into `internal static string Command(string mcpOverrides, string security, string sandbox, string cd, CodexSession? resume, string? outputSchema)`.
- Modify: `AgentActivity.cs`, `ExecEvents.cs`
  - `ActivityEvent` gains `int? ExitCode = null` (last positional parameter);
  - `ExecEvents` sets it on `command_execution` items.
- Modify: `tests/fake-codex/exec.mjs`
  - read `--output-schema <file>`;
  - **Unless the instructions contain `STUBSTRICT`**, make the final message fit the schema like a cooperative model:
    - keep a JSON object's own known values and drop unknown ones (a legacy `notes` becomes `feedback`);
    - fill the missing required properties: string `""`, array `[]`, boolean `false`, enum = first value, object = filled recursively;
    - a non-JSON final becomes the filled object, with its first 2,000 characters in the first of `summary` / `feedback`;
    - **review schema:** missing `criteria` / `tests` are filled from the `[AC<n>]` / `[T<n>]` IDs in the prompt, with `met` = the
      answer's `approved` and `result` = `passed` when approved, else `not-run`;
    - **plan schema:** a task with no `requirements` gets every ID of the prompt's `Mandatory requirements:` line;
    - **final schema:** a rejection without problems gets none (its feedback stays).
- Create: `tests/unit/Shared/StructuredOutput.cs`
  - `public static string Fit(string? schemaPath, string output, string prompt, bool strict = false)`: the same filling, in C#, for the
    in-process fakes (`strict` returns `output` unchanged).
  - Compile it into Waterfall.Tests, Worktrees.Tests, TaskRunner.Tests and Profiles.Tests (`<Compile Include="../Shared/StructuredOutput.cs" />`).
  - Their fakes return `StructuredOutput.Fit(OutputSchema, answer, prompt, Strict)` and gain `public bool Strict { get; init; }`.
- Test: `tests/unit/AIOrchestrator.Tests/Program.cs` (new section), `tests/unit/AgentActivity.Tests/Program.cs`

**Interfaces:**
- Consumes: `Contracts.Schema(kind)` (Task 1).
- Produces:
  - `public static string? SchemaFiles.PathOf(ContractKind kind)`
    - It writes `<dir of TaskStore.Directory>\schemas\<kind lower>-v1.json` atomically when the file is missing or different.
    - It returns null when the path fails `ProjectWorkspace.Check`-style validation (quotes or cmd metacharacters) or on an IO error.
  - `public string? Agent.OutputSchema { get; private set; }`
  - `public Agent Agent.WithOutputSchema(string? path)`, using `MemberwiseClone`, so the runtime type (a test fake) is kept.
  - `ActivityEvent.ExitCode`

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
  - AgentActivity: a `command_execution` completed with `exit_code: 0` → `ExitCode == 0`; with 2 → `2`; still running → null.
- [ ] **Step 2: Run to verify it fails.**
  Run `dotnet run --project tests/unit/AIOrchestrator.Tests` and `dotnet run --project tests/unit/AgentActivity.Tests`.
  Expected: build errors (`Command`, `PathOf`, `WithOutputSchema`, `ExitCode`).
- [ ] **Step 3: Implement.**
  - `RunAsync` passes `OutputSchema` into `Command`.
  - Add the fake-Codex filling and `StructuredOutput.Fit`, and wire the fakes. They change nothing yet, because no one sets a schema.
- [ ] **Step 4: Run to verify it passes.**
  Run the same commands, then `dotnet run --project tests/unit/Waterfall.Tests` and `dotnet run --project tests/unit/Worktrees.Tests`.
  Expected: all pass, with the same counts as before.
- [ ] **Step 5: Commit** `Contracts: --output-schema for codex exec and resume; schema files in the app data; observed exit codes; fakes that honour a schema`.

### Task 3: One correction run (`ContractStep`)

**Files:**
- Create: `ContractStep.cs`
- Modify: `AgentSteps.cs` (`StepInfo` gains `Action<ActivityEvent>? Watch = null`, called for every activity event of the run)
- Test: `tests/unit/TaskRunner.Tests/Program.cs` (new section, with a strict queue fake)

**Interfaces:**
- Consumes:
  - `AgentStepRunner.RunAsync`
  - `SchemaFiles.PathOf`, `Agent.WithOutputSchema`, `ActivityEvent.ExitCode` (Task 2)
  - `Contracts.Instructions`, `CommandEvidence` (Task 1)
- Produces:
  - `public sealed record ContractSpec<T>(ContractKind Kind, Func<string, IReadOnlyList<CommandEvidence>, (T? Value, string? Error)> Parse,
    Func<T, string, IReadOnlyList<CommandEvidence>, IReadOnlyList<string>>? Reformat = null) where T : class`
    - `Reformat` set = the correction is a read-only reformat, and the function lists unsupported facts. For the Developer:
      `Contracts.Unsupported`.
  - `public sealed record ContractRun<T>(T? Value, string? Error, bool Cancelled, string? Mismatch, string? LastOutput, IReadOnlyList<CommandEvidence> Observed) where T : class`
    - `Error` = the agent run failed. `Mismatch` = still invalid after the correction (`Value` null).
  - `public static Task<ContractRun<T>> ContractStep.RunAsync<T>(AgentStepRunner steps, string nodeId, Agent agent, ContractSpec<T> spec, string prompt, StepInfo info,
    string? where, string? sessionKey, CancellationToken ct) where T : class`
    - It sets `agent.WithOutputSchema(SchemaFiles.PathOf(kind))`.
    - It appends `Contracts.Instructions(kind, enforced: path is not null)` to the prompt.
  - `public const int ContractStep.MaxReformatInput = 50_000;`
  - `public static string ContractStep.CorrectionNote(string errors)`
    - Text: `"\n\nYour previous answer did not match the required format: {errors}\nAnswer again with ONE JSON object of that format and nothing else."`
  - `public static string ContractStep.ReformatPrompt(string previous, string errors, IReadOnlyList<CommandEvidence> observed, string instructions)`
    - It contains the whole previous answer, the errors, the observed commands (`<command> → exit <n>`) and the rules: use only these
      facts; empty values or `not-run` where a fact is missing; do not run commands, do not change files, do not do the work again.

- [ ] **Step 1: Write the failing tests** with a strict fake that answers from a queue and can report command events:
  - A valid first answer → one run, `Value` set, `Mismatch` null.
  - Invalid then valid → two runs; the second prompt ends with `CorrectionNote(error)`.
  - `Reformat` set, invalid then valid:
    - the second run's sandbox is ReadOnly;
    - its prompt contains the WHOLE previous answer (a 30,000-character answer, all of it) and not the task prompt.
  - `Reformat` set, a previous answer of 50,001 characters → no second run, `Mismatch` says it is too long to reformat.
  - `Reformat` set, the reformatted answer names a file that is in neither the answer nor the observed commands → `Mismatch` names it.
  - Invalid twice → two runs, `Mismatch` = the second error, and `LastOutput` = the second answer.
  - Every run's agent has `OutputSchema == SchemaFiles.PathOf(kind)`, and the prompt contains `Instructions(kind, true)`.
  - With `PathOf` returning null (an `AIORCHESTRATOR_TASKS` folder with `&`):
    - no `OutputSchema`;
    - the prompt contains `Instructions(kind, false)`;
    - a wrong answer is still a mismatch.
  - The fake reports `npm test` exit 1 then exit 0 → `Observed` holds both, in order, with role and round from `StepInfo`.
  - A cancelled first run → `Cancelled`, no second run.
- [ ] **Step 2: Run to verify it fails.** Run `dotnet run --project tests/unit/TaskRunner.Tests`. Expected: build error (`ContractStep`).
- [ ] **Step 3: Implement `ContractStep.RunAsync`.**
  - Both runs go through `steps.RunAsync`: recorded, budget-gated, with the same `StepInfo`, whose `Evaluate` is the parse.
  - The correction's decision text is `format corrected` or `format still wrong`.
  - The observed commands are taken from `Watch`: Command events with an `ExitCode`, one per event id.
- [ ] **Step 4: Run to verify it passes.** Same command. Expected: `ALL PASSED`.
- [ ] **Step 5: Commit** `Contracts: one correction run (a read-only reformat that invents nothing for the Developer), then a clear failure`.

### Task 4: The Architect's contract becomes the blueprint; Proposed, Approved, Verified

**Files:**
- Modify: `ProjectMemory.cs`
  - `MemoryStatus` gains `Approved`.
  - `CommitArchitecture`.
  - The approval and outdating in `Observe`.
  - The plan entry is Approved; `final:` entries are Assumed.
  - The load rules and the migration of Phase 1.1 files.
- Modify: `ProjectDirector.cs`
  - The Architect phase uses `ContractStep` with `ContractKind.Architect`.
  - Its prompt lists the requirements as `R1: …` from the blueprint.
  - `p.Plan = Contracts.Render(contract)`.
  - `memory.CommitArchitecture(contract, $"{architectId}/architect")` is called before `Save()`. A refusal is a mismatch handled like
    any other.
  - A second mismatch → `End(Failed, "The Architect's answer did not match its contract twice: …")`.
- Modify: `Components/Pages/Home.razor` (the status legend and badge for Approved)
- Test: `tests/unit/ProjectMemory.Tests/Program.cs`, `tests/unit/Waterfall.Tests/Program.cs`

**Interfaces:**
- Consumes: `ArchitectContract`, `Contracts.Render` (Task 1); `ContractStep` (Task 3).
- Produces:
  - `public const string ArchitectReason = "Architect plan", ApprovedReason = "Plan approved", OutdatedReason = "Plan outdated";`
  - `public string? ProjectMemory.CommitArchitecture(ArchitectContract c, string author)` (null = committed). One revision, all Proposed:
    - Remove every active non-requirement item.
    - Add C (`"{Name}: {Responsibility}"`, Refs = the R-IDs, Files), I, M, D (Refs = the R-IDs), and K (Essential when the kind is `security`).
    - No revision when there is nothing to remove or add.
  - `Observe` additions (idempotent):
    - The plan is approved (executing, a plan entry) → revision `ApprovedReason` (author `user`) updating every active Proposed
      non-requirement item to Approved.
    - The plan entry turns Outdated (rejected or restarted) → revision `OutdatedReason` (author `app`) removing every active
      non-requirement item.
  - Rules:
    - **Approved** blueprint items only for non-requirement items, in a revision by `user` with reason `ApprovedReason`; otherwise refused
      at runtime and read as Proposed (with a correction) on load.
    - **Approved** entries only for the key `plan`, with `StatusBy` `user`.
    - **Verified** entries only for `done:`, `blocked:` and `completed:`.
    - **Migration on load**, without a correction: a Verified `plan` entry → Approved; a Verified `final:` entry → Assumed.

- [ ] **Step 1: Write the failing tests.**
  - **ProjectMemory.Tests**
    - `CommitArchitecture` adds C1, D1 and K1 as Proposed, with refs; a security constraint is Essential.
    - A second commit removes them and adds C2…, never reusing an ID.
    - Observe with the plan at PlanApproval, then Execution:
      - one `Plan approved` revision, and the items Approved (not Verified);
      - the plan entry Approved by `user`.
    - Observe again → no new revision.
    - Rejected (Plan null + PlanFeedback) → `Plan outdated` removes them.
    - `Commit("app", "x", [Update C1 → Approved])` → refused. `Remember(…, Verified, …, "app", "final:x")` → refused.
    - Loading:
      - a file with an Approved item from an `Architect plan` revision → read as Proposed, with a correction;
      - the same item from a `Plan approved` revision by `user` → it stays Approved;
      - a Phase 1.1 file with a Verified plan entry and a Verified `final:` entry → Approved and Assumed, with no correction.
    - The final review's findings are recorded as Assumed.
    - Update the earlier sections that expected a Verified plan entry or Verified `final:` entries.
  - **Waterfall.Tests** (strict fakes with complete answers)
    - A project's Architect prompt lists `R1: Build the shop`.
    - After the plan, the store has one `Architect plan` revision. The board's `Plan` is the rendering.
    - An Architect answering invalid JSON twice → Failed before the Project Manager, with 2 Architect runs.
    - Invalid once → the plan proceeds.
    - Approve → the items Approved.
    - Reject then a new plan → the old items removed, new IDs.
- [ ] **Step 2: Run to verify it fails.**
  Run `dotnet run --project tests/unit/ProjectMemory.Tests`, then `dotnet run --project tests/unit/Waterfall.Tests`.
  Expected: build error (`CommitArchitecture`, `Approved`), then FAILs on the new sections.
- [ ] **Step 3: Implement** as in Interfaces. The approval and outdating hook into the places where `Observe` marks the plan entry.
- [ ] **Step 4: Run to verify it passes.** Both projects: `ALL PASSED`.
- [ ] **Step 5: Commit** `Contracts: the Architect's contract is committed to the blueprint; the plan approval makes it Approved, never Verified`.

### Task 5: The Project Manager covers every mandatory requirement; stable criterion and test IDs

**Files:**
- Modify: `RequirementText.cs`
  - `public static IReadOnlySet<string> Headings(string text)`: the normalised texts of the heading items.
  - `public static bool IsMandatory(string itemText, IReadOnlySet<string> headings)`
    - False for a heading, a text ending with `:`, or a text matching `(?i)\b(optional|nice[- ]to[- ]have|if time permits)\b`.
- Modify: `ProjectManager.cs`
  - `PlannedTask` gains `IReadOnlyList<string> Requirements, Components, Files, Tests, Deliverables` and `string Risk` (defaults empty).
  - `ParsePlan` reads them, and `ParseDeferred` reads `deferred`.
  - `Apply(..., PlanContext? context = null)`:
    - validates the refs against the active blueprint items;
    - checks coverage: every R-ID of `context.MustCover` is in some created task's `requirements` (or an existing task's, for a
      corrective plan) or in `deferred`;
    - stores the fields on the tasks, and the deferrals on `board.Project.Deferred`.
  - `BuildPrompt`, given a context:
    - lists the R items (marking the mandatory ones), the C items and the line `Mandatory requirements: R1, R2, …`;
    - says to cover each with a task or defer it with a reason.
  - `RunPlanAsync(..., PlanContext? context = null)`:
    - with a context, it runs through `ContractStep` with `ContractKind.Plan`;
    - a refused plan is a mismatch, given one correction.
- Modify: `TaskBoard.cs`
  - `TaskItem` gains:
    - `CriteriaIds` (`List<string>`), `NextCheck` (`int`);
    - `Tests` (`List<TaskCheck>`);
    - `Requirements, Components, Files, Deliverables` (`List<string>`), `Risk` (`string?`);
    - `Report` (`DeveloperReport?`), `Evidence` (`List<CommandEvidence>`), `TestResults` (`List<TaskTestResult>`).
  - `ProjectInfo` gains `Deferred` (`List<Deferral>`) and `FinalRequirements` (`List<string>`). `RejectPlan` and `ResetProject` clear
    `Deferred`.
  - **IDs:**
    - `Add` assigns `AC1..n` and `T1..m`.
    - `Update` keeps the ID of every unchanged criterion text (first unused match) and gives a changed or new one `AC{NextCheck++}`.
    - Load assigns `AC1..n` when `CriteriaIds` is missing or inconsistent.
  - Load validation: the same limits as Task 1, refs shaped `^[RC][1-9]\d{0,5}$`, IDs shaped `^(AC|T)[1-9]\d{0,2}$`.
- Modify:
  - `ProjectDirector.cs`, the Planning phase:
    - it passes `new PlanContext(blueprint, mustCover)`;
    - `mustCover` is the mandatory R-IDs, or for a corrective plan `p.FinalRequirements`.
  - `Components/Pages/Home.razor` / `Home.Project.cs`:
    - the plan approval shows each task's R/C refs and tests (`[T1] …`);
    - `p.proj-coverage` says "Every mandatory requirement is covered" or lists the deferred ones with their reasons;
    - the task card shows the refs, the criterion IDs and the tests.
- Test: `tests/unit/TaskRunner.Tests/Program.cs` (ProjectManager sections), `tests/unit/TaskBoard.Tests/Program.cs`

**Interfaces:**
- Consumes: `ProjectMemory.Blueprint` (Phase 1); `ContractStep` (Task 3); `TaskCheck`, `CommandEvidence` (Task 1).
- Produces:
  - `public sealed record PlanContext(IReadOnlyCollection<BlueprintItem> Blueprint, IReadOnlySet<string> MustCover)`
  - `public sealed class Deferral { string Requirement; string Reason; }`
  - `public sealed class TaskTestResult { string Id; string Text; string Reported; string? ObservedCommand; int? ObservedExit; }`
  - `public static IReadOnlySet<string> ProjectManager.Mandatory(IReadOnlyCollection<BlueprintItem> blueprint, string requirementsText)`
  - `TaskItem.CriteriaIds/Tests/Requirements/Components/Files/Deliverables/Risk/Report/Evidence/TestResults`, `ProjectInfo.Deferred/FinalRequirements`

- [ ] **Step 1: Write the failing tests.**
  - **Validation**
    - A task with `requirements:["R1"], components:["C1"], tests:["npm test"], risk:"high"` applies; the fields are stored and the test
      gets `T1`.
    - Each of these is refused, naming the task and the field:
      - `R9`;
      - `C9`;
      - `risk:"huge"`;
      - an 11th test;
      - a file `..\x`.
  - **Coverage** (blueprint R1..R3, all mandatory, C1 refs R2):
    - tasks on R1 and R3 only (R2 only through C1) → refused: `R2 … is covered by no task and not deferred`;
    - plus `deferred:[{"requirement":"R2","reason":"later release"}]` → applies, and `board.Project.Deferred` holds it;
    - a deferral of `R9`, or with an empty reason → refused.
  - **Mandatory**
    - `# Shop` (heading), `Features:` and `Dark mode (optional)` are not mandatory;
    - `Users can log in` is mandatory.
  - **Corrective plan**
    - with `MustCover = {R2}`, a plan with one task on R2 applies;
    - with none on R2 and no deferral → refused.
  - **Prompt:** with a context it contains `R1:`, `C1:` and `Mandatory requirements: R1, R2, R3`.
  - **`RunPlanAsync` with a context** (strict fake):
    - an uncovered first plan + a covered second → 2 PM runs, applied once;
    - two refusals → `Error`.
  - **TaskBoard**
    - `Add` with 3 criteria → `AC1..AC3`.
    - `Update` with the criteria reordered and the 2nd edited → the two unchanged keep their IDs, and the edited one is `AC4`.
    - An old board file without IDs loads with `AC1..n`.
    - The new fields round-trip.
    - A board file with `CriteriaIds` `["AC1","AC1"]` loads with fresh IDs.
- [ ] **Step 2: Run to verify it fails.**
  Run `dotnet run --project tests/unit/TaskRunner.Tests`, then `dotnet run --project tests/unit/TaskBoard.Tests`.
  Expected: build errors (new members).
- [ ] **Step 3: Implement.** Existing callers keep working (all new parameters optional).
- [ ] **Step 4: Run to verify it passes.** Both, plus `Waterfall.Tests` and `Worktrees.Tests`: `ALL PASSED`.
- [ ] **Step 5: Commit** `Contracts: the Project Manager covers every mandatory requirement or defers it; tasks carry refs and stable criterion and test IDs`.

### Task 6: The Developer and Reviewer contracts, observed evidence, the completion rule, the final review

**Files:**
- Modify: `TaskRunner.cs`
  - `TaskRunOptions` gains `bool Contracts = false`.
  - In BOTH the sequential loop and `RunIsolatedAsync`, when `options.Contracts`:
    - **No deferred review:** `ExecutionProfiles.DeferReview` is not applied (Economy reviews every task).
    - **Implement:** `ContractStep` with `ContractKind.Developer` and `Reformat = Contracts.Unsupported`.
      - The observed commands are appended to `task.Evidence` (role `implement`, round `task.Rounds`; the latest 50 are kept).
      - `status: blocked` → `board.Block(id, "The developer reported it blocked: " + summary)`, and no review.
      - `done` → `task.Report = report; board.Submit(id, Contracts.Render(report))`.
      - A second mismatch → `Block(id, "The developer's answer did not match its contract twice: …")`.
    - **Review:** `ContractStep` with `ContractKind.Review`.
      - The parse is `ParseReview(answer, task.CriteriaIds, task.Tests, evidence of this round + observed so far)`.
      - The observed commands are appended to `task.Evidence` (role `review`).
      - **Valid approval:** first `task.TestResults` is written, one per required test (reported result, and the latest matching
        observed command of the round), then the task is approved.
      - **Valid rejection:** `Reject` with the feedback and the problems (`AC2: …`).
      - **A second mismatch** where `ReadReview(last, …)` parses and is an approval → `Reject(id, "The review's approval was not accepted: " + contradictions)`.
      - **Any other second mismatch** → `Block`, as for an invalid review today.
- Modify: `TaskPrompts.Implement` / `TaskPrompts.Review`
  - `Describe` shows `[AC1] …` when the task has IDs, and `Required tests:` with `[T1] …`.
  - `Review`, with contracts:
    - lists the observed commands of the round that match a required test (`npm test → exit 0`, at most 10);
    - says to report every criterion and required test by ID.
- Modify: `ProjectDirector.cs`
  - `new TaskRunOptions(..., Contracts: true)`.
  - Both final reviews use `ContractStep` with `ContractKind.FinalReview` and `ParseFinal`.
  - `p.FinalFeedback = Contracts.Render(final)` (the problems with their R-IDs, then the feedback).
  - `p.FinalRequirements` = the problems' R-IDs (the corrective plan's `MustCover`).
- Modify: `Components/Pages/Home.razor`
  - The task card shows the Developer's status and each required test as `T1 npm test — passed (observed: exit 0)` or
    `— passed (reported only)`.
- Test: `tests/unit/Waterfall.Tests/Program.cs`, `tests/unit/Worktrees.Tests/Program.cs`

**Interfaces:**
- Consumes: Tasks 1–5.
- Produces:
  - `TaskRunOptions.Contracts`;
  - `TaskItem.Report`, `Evidence` and `TestResults` filled;
  - `Result` = the rendering;
  - `ProjectInfo.FinalRequirements`.

- [ ] **Step 1: Write the failing tests** (strict fakes, complete answers, unless the case is about a wrong answer).
  - **Waterfall**
    - A full project with contracts completes.
      - Each task has a `Report`, its `Result` starts with the summary, and its `TestResults` are written.
      - The memory's `done:` entries are Verified, and nothing else is Verified.
    - A Developer answering `{"status":"blocked","summary":"needs an API key",…}`:
      - the task is Blocked with that reason;
      - the Reviewer did not run for it;
      - the project is NeedsAttention.
    - A task with `Tests=[T1 "npm test"]`:
      - a Reviewer approving without T1, twice → the task is sent back (Rounds 1) with feedback naming `T1`;
      - then approving with T1 passed → Completed, `TestResults[0].Reported == "passed"` and `ObservedExit == null` (reported only).
    - Observed evidence:
      - the Developer's run reports `npm test` exit 1, then the Reviewer approves with T1 passed → a contradiction, corrected;
      - the same with exit 1 and then exit 0 → Completed with `ObservedExit == 0`.
    - An approval with AC2 unmet → corrected; still unmet → sent back.
    - A Developer answering invalid JSON twice → Blocked "did not match its contract twice". The second run was read-only and its prompt
      contains the whole first answer.
    - Economy: a simple task is reviewed (its review run exists; `ReviewDeferred` false).
    - A project of the previous version in Execution:
      - it has tasks without IDs, a Completed task with `ReviewDeferred`, and a text plan;
      - it completes, and the deferred task is not run again.
    - The final review's problems with R1 → `FinalFeedback` contains `R1`.
  - **Worktrees:**
    - the same `blocked`, contradiction and Economy cases in Parallel mode;
    - the final review's R-IDs reach `FinalRequirements`, and the corrective plan must cover them.
  - **Manual runs:** a `TaskRunner` without `Contracts`:
    - prompts without `Instructions`;
    - no agent with `OutputSchema`;
    - Economy deferral unchanged (unchanged behaviour).
- [ ] **Step 2: Run to verify it fails.**
  Run `dotnet run --project tests/unit/Waterfall.Tests`, then `dotnet run --project tests/unit/Worktrees.Tests`.
  Expected: FAILs on the new sections.
- [ ] **Step 3: Implement** as in Files.
- [ ] **Step 4: Run to verify it passes.** Waterfall, Worktrees, TaskRunner, Profiles and UsageBudget tests: `ALL PASSED`.
- [ ] **Step 5: Commit** `Contracts: Developer and Reviewer contracts in project runs; observed evidence; a task completes only on a valid, consistent assessment`.

### Task 7: e2e46, regression, docs

**Files:**
- Create: `tests/e2e/e2e46.mjs`. It uses the header and helpers of e2e45.
- Modify: `tests/fake-codex/exec.mjs`
  - `STUBRAWONCE`: on the first run of these instructions only, the final is the raw text after the directive (no filling).
  - `STUBANSWERS <file>`: answers taken in turn from the lines of a JSON-lines file (per agent), for strict complete answers.
- Modify: `tests/e2e/CATALOG.md` (regenerate with `node tests/e2e/make-catalog.mjs`)
- Modify: `README.md` (Project section and changelog line)
- Modify: the design doc (an "Implemented" note)

- [ ] **Step 1: Write e2e46** (a Waterfall project, two developers, every agent `STUBSTRICT`):
  - Every Codex run of the project (from `STUBEXECLOG` argv) has `--output-schema` with an existing file.
  - The plan approval:
    - shows components (`.proj-plan-text` contains the component name);
    - `p.proj-coverage` lists the deferred requirement with its reason.
  - Developer A answers non-JSON on its first run (`STUBRAWONCE`) → the task still completes. The log shows a second, read-only run
    whose prompt contains the first answer.
  - A task with a required test `npm test`:
    - the Reviewer approves without T1 → corrected, then sent back (Rounds ≥ 1), with feedback naming `T1`;
    - the next approval reports it;
    - the card shows `T1` with `passed (observed: exit 0)` (the Developer's run reports `STUBCMD 0 0 npm test`).
- [ ] **Step 2: Run** `./tests/e2e/run-e2e.ps1 -Test e2e46 -Build`.
  Expected: FAIL only if Tasks 1–6 missed something; fix and rerun to all PASS.
- [ ] **Step 3: Regression.** `foreach ($t in "e2e39","e2e43","e2e44","e2e45") { ./tests/e2e/run-e2e.ps1 -Test $t }`.
  Expected: all PASS (their fixtures keep working through the fake's cooperative filling).
- [ ] **Step 4: Docs.** Regenerate the CATALOG. README: one paragraph on contracts, the states and the completion rule, and a changelog line.
- [ ] **Step 5: Commit** `Contracts: e2e46, docs`.

### Final review

- Run one independent review of `7688d60..HEAD` (Phase 1.1 and Phase 2), with the spec, this plan, the Review Focus and the ledger's rulings.
- Fix the Critical and Important findings test-first, in one pass.
- Do not merge or push; report and wait for approval.
