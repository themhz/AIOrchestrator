# Phase 1 — Project Store (Blueprint and Memory) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A persistent, versioned, app-maintained project record. It holds the Blueprint (replayed from append-only revisions) and five
memory layers. The record is filled deterministically from the Requirements text and the board, and shown read-only in the Project panel.

**Architecture:**
- `ProjectMemory` is a validated in-memory model: blueprint by replay, memory entries, commit API, JSON parse and write.
- `RequirementText` splits the Requirements deterministically.
- `ProjectMemoryStore` saves one file per project under `tasks\<workflow>\project\`.
- `ProjectDirector` syncs the requirements and calls `Observe(board)` at every save. The UI only reads.
- No agent prompt changes.

**Tech Stack:** C# / .NET 10, Blazor Server, System.Text.Json, console unit tests (`Check`), DevTools e2e with the fake Codex.

**Spec:** `docs/superpowers/specs/2026-12-05-phase1-project-store-design.md`, **including its "Amendments at approval" P1–P6, which override the plan where they differ**. Its parent is `docs/superpowers/specs/2026-12-05-part2-roadmap.md`, amendments A1–A9.

## Global Constraints

- **Authority.** Only validated app logic commits revisions and entries (A2). There is no method that edits or deletes a revision.
  Agents never write the store.
- **Never cut essential items.** Requirements and all blueprint item texts are never truncated (A3): a requirement item may be as long
  as 50,000 chars (`WorkflowFile.MaxRequirements`), other kinds 4,000; over that the item is refused with a reason. Memory entry text over 2,000 chars is cut with `"\n… (cut)"`.
- **Limits:**

  | What | Limit |
  |---|---|
  | Requirement items | 2,000 |
  | Revisions | 2,000 |
  | Changes per revision | 500 |
  | Reason | 500 chars (cut) |
  | Entries | 10,000 (refused beyond; **never pruned**) |
  | Files per item or entry | 50 |
  | Store file | 16,000,000 bytes |

- **Redaction.** Every stored text goes through `ExecutionStore.Clean` before validation and comparison.
- **Storage.** The store is at `Path.Combine(TaskStore.Directory, workflow, "project", TaskStore.KeyOf(workspace) + ".json")`,
  written with `AtomicFile.WriteAllText`, in JSON camelCase with string enums (the same options as `TaskBoard`). A damaged file
  throws `InvalidDataException` and is never overwritten.
- **Formats.**
  - Blueprint ID prefixes: Objective `O`, Requirement `R`, Constraint `K`, Decision `D`, Component `C`, Interface `I`, DataModel `M`. Entry ids are `E<n>`.
  - IDs are never reused.
  - Authors and sources match `^(user|app|agent-\d{1,4}/[a-z-]{1,20})$`.
  - Refs are an ID that ever existed in the blueprint, or `task-\d+`.
  - File paths are relative, contain no `..` segment, and are not rooted.
- **Compatibility.** Existing boards, tests and prompts are unchanged. `ProjectDirector` without a store behaves exactly as today.
- **Tests.** Run the new suite and the related ones only; never the full ~40 min e2e regression.

## Changes at approval (P1–P6 of the design; they apply to the tasks below)

- **Task 1**
  - `BlueprintItem` and `BlueprintChange` gain `MemoryStatus Status`.
  - `BlueprintRevision` gains `string? SourceText`.
  - Limit constants: `MaxRequirementText = WorkflowFile.MaxRequirements` (50,000), `MaxItemText = 4000` (other kinds),
    `MaxRequirements = 2000`, `MaxEntries = 10000`.
  - There is **no pruning**. Test 5 becomes: entry 10,001 is refused, and nothing is deleted.
  - Test 3 uses a 4,001-char *Decision* (refused) and a 50,001-char *Requirement* (refused).
- **Task 2**
  - The sync pairs unmatched old and new items by Jaccard ≥ 0.5 (P1) into `Update`s that keep the ID.
  - Every requirement is `Status = Assumed`.
  - Each sync revision stores `SourceText`.
  - New tests:
    - "reorder keeps IDs": the same lines in another order make no revision;
    - "edit keeps ID": changing one word in R2 makes one `Update` of R2 and no `Add`;
    - "rewrite is a new ID": a completely different line is a `Remove` plus an `Add`;
    - "extracted is Assumed": every R item has the `Assumed` status;
    - "original kept": revision 1's `SourceText` equals the first text after redaction, also after later edits.
  - The 4,001-char refusal becomes a 50,001-char refusal.
- **Task 3**: new rule and test: a project reset (`Status == Idle`, `Plan == null`, current plan entry not `Outdated`) → `Outdated`.
- **Task 5**
  - New test "crash between board and store":
    - Save the board with task-1 Completed, but not the store (simulate it with a store save that throws once).
    - The next run's start records `done:task-1` exactly once.
  - New test "leftover .tmp": a stray `<store>.tmp` is ignored on load and replaced on save.

## Review Focus

1. Requirements typed with Windows line endings, trailing spaces or a changed bullet style (`-` → `*`) must not create a revision.
   Normalisation absorbs them. Owner: Task 2, test "whitespace and bullet style are not changes".
2. A store file edited by hand into an inconsistent history (an update of an unknown ID, a duplicate number) must be refused as
   damaged, and the project must not run on it. Owner: Task 1 parse tests and Task 5 "damaged store fails the run".
3. A person moves a Completed task back to Pending, or deletes it. Its `done:` entry must become Outdated, not stay Verified.
   Owner: Task 3, test "un-completed task".
4. A requirement containing a credential-looking value must be stored redacted, and re-syncing the same text must still be a no-op.
   Owner: Task 2, test "redacted requirement is stable".
5. The board-file listings (`UnassignMissingAgents`, `CountTasks`) must never read the store file. Owner: Task 4, test "board listing
   ignores the store".

---

### Task 1: ProjectMemory model, revisions and entries

**Files:**
- Create: `ProjectMemory.cs`
- Create: `tests/unit/ProjectMemory.Tests/ProjectMemory.Tests.csproj` (copy of `Waterfall.Tests.csproj`), `tests/unit/ProjectMemory.Tests/Program.cs`
- Modify: `tests/README.md` (list the suite)

**Interfaces:**
- Produces:
  - **Enums**
    - `enum BlueprintKind { Objective, Requirement, Constraint, Decision, Component, Interface, DataModel }`
    - `enum ChangeOp { Add, Update, Remove }`
    - `enum MemoryLayer { Requirements, Architecture, ProjectState, Task, Knowledge }`
    - `enum MemoryStatus { Verified, Assumed, Proposed, Outdated }`
  - **Data classes** (public get/set, lists default `[]`)
    - `BlueprintItem { string Id; BlueprintKind Kind; string Text; bool Essential; List<string> Files; List<string> Refs }`
    - `BlueprintChange { ChangeOp Op; BlueprintKind Kind; string Id; string? Text; bool Essential; List<string> Files; List<string> Refs }`
    - `BlueprintRevision { int Number; DateTime At; string Author; string Reason; List<BlueprintChange> Changes }`
    - `MemoryEntry { string Id; MemoryLayer Layer; MemoryStatus Status; string Text; string Source; string? TaskId; List<string> Refs;
      List<string> Files; string Key; DateTime CreatedAt; DateTime UpdatedAt; string? StatusBy }`
  - **`sealed class ProjectMemory(string workflow, string? workspace)`**
    - Constants: `MaxItemText = 4000`, `MaxRequirements = 300`, `MaxRevisions = 2000`, `MaxChanges = 500`, `MaxReason = 500`, `MaxEntryText = 2000`, `MaxEntries = 2000`, `MaxFiles = 50`.
    - `string Workflow`, `string? Workspace`.
    - `IReadOnlyList<BlueprintRevision> Revisions`.
    - `IReadOnlyList<BlueprintItem> Blueprint`: the active items, ordered by kind, then by numeric id.
    - `IReadOnlyList<MemoryEntry> Entries`.
    - `string NextId(BlueprintKind kind)`: one above the highest number ever used for that prefix.
    - `string? Commit(string author, string reason, IReadOnlyList<BlueprintChange> changes)`: null = committed as revision N+1; an
      error = nothing changed. Refused when:
      - the changes are empty;
      - an add uses an ID that ever existed, or whose prefix doesn't match its kind;
      - an update or remove names an inactive ID;
      - the text is empty or over the limit;
      - a file or ref is invalid;
      - the requirement count would pass 300;
      - the author is invalid.
    - `string? Remember(MemoryLayer layer, MemoryStatus status, string text, string source, string key, string? taskId = null,
      IReadOnlyList<string>? refs = null, IReadOnlyList<string>? files = null)`.
    - `string? SetStatus(string entryId, MemoryStatus status, string by)`: sets `UpdatedAt` and `StatusBy`.
    - `string ToJson()`.
    - `static ProjectMemory Parse(string json, string workflow, string? workspace)`: throws `InvalidDataException` on bad JSON,
      on revision numbers that are not 1..n, or on a failed replay. It re-runs the same validation as `Commit` and `Remember`.

- [ ] **Step 1: Write the failing tests**

  The sections of `Program.cs`, in the `Check(bool, string)` style of `Waterfall.Tests`:
  - **1. commit and replay**
    - Add R1 and R2, then update R1, then remove R2.
    - `Blueprint` is `[R1 (updated text)]` and `Revisions.Count == 3`.
    - `NextId(Requirement) == "R3"`.
  - **2. refusals leave nothing changed**: each of the following returns an error, and the revision count is unchanged:
    - re-adding `R2`;
    - an update of `R9`;
    - the prefix `D1` with kind Requirement;
    - text of 4,001 chars;
    - a file `..\x`;
    - a ref `Z1`;
    - the author `"bob"`.
  - **3. essential text is never cut**: committing a 4,001-char requirement is refused and its message contains `"4000"`.
  - **4. entries**
    - `Remember` with text of 2,500 chars → the stored text ends with `"… (cut)"`.
    - `SetStatus(E1, Outdated, "user")` sets `StatusBy == "user"`.
    - An unknown id is refused.
  - **5. pruning**: with 2,000 entries, of which the oldest is `Outdated`, adding one more succeeds and E1 is gone. With none
    Outdated, the add is refused.
  - **6. redaction**: a requirement containing `sk-` followed by 40 letters is stored without them.
  - **7. round-trip**
    - `Parse(ToJson())` gives an equal blueprint, entries and ids, including `NextId`.
    - These are refused with `InvalidDataException`:
      - JSON whose revision 2 is renumbered to 3;
      - JSON with an update of an unknown ID;
      - malformed JSON.

- [ ] **Step 2:** Run `dotnet run --project tests/unit/ProjectMemory.Tests`. Expected: build errors (the type doesn't exist). Then, after adding
  empty stubs, FAIL on each section.
- [ ] **Step 3:** Implement `ProjectMemory.cs`.
  - Hold the revisions as the only blueprint truth. `Blueprint` is computed by replay and cached until the next commit.
  - Keep the counter `nextEntry` in the JSON. On load, refuse it if it isn't above every entry number.
- [ ] **Step 4:** Run the suite. Expected: `ALL PASSED`.
- [ ] **Step 5:** Commit: `Project memory: blueprint revisions and memory entries (model, validation, JSON)`.

### Task 2: Requirements split and sync

**Files:**
- Create: `RequirementText.cs`
- Modify: `ProjectMemory.cs` (add `SyncRequirements`)
- Test: `tests/unit/ProjectMemory.Tests/Program.cs` (sections 8–11)

**Interfaces:**
- Consumes: `ProjectMemory.Commit`, `NextId`, `Blueprint` (Task 1).
- Produces:
  - `static class RequirementText`
    - `IReadOnlyList<(string Text, int Line)> Split(string text)`
    - `string Normalize(string text)`: collapse whitespace and trim.
  - `ProjectMemory.SyncRequirements(string requirementsText, string author)`, returning `string?`: null = done. It commits one
    revision with reason `"Requirements captured"` (first time) or `"Requirements changed"` only when something changed. An error =
    nothing changed.

Split rules:
- Line endings are normalised to `\n`.
- A line starting with `-`, `*`, `•`, `+`, `\d+[.)]` or `#` starts its own item. The marker is removed, except `#` headings, which keep their text without the `#`s.
- Other non-blank lines join the current paragraph item with a single space.
- A blank line ends an item.
- `Line` is the 1-based line where the item starts.

Sync:
- Compare `Normalize(Clean(text))` against the active requirements' normalised text.
- Matches keep their ID. New texts are `Add`s with `NextId`, `Essential = true`, in split order. Unmatched active ones are `Remove`s.
- Duplicate texts in the input count once.
- An item over 4,000 chars → error `"Requirement starting on line {Line} is longer than 4000 characters: split it."`.

- [ ] **Step 1: Write the failing tests** (sections 8–11):
  - **8. split**: `"Intro text\nmore\n\n- a\n* b\n1. c\n2) d\n# Title"` gives
    `["Intro text more", "a", "b", "c", "d", "Title"]`, with lines `[1, 4, 5, 6, 7, 8]`.
  - **9. sync**
    - The first sync makes R1..R3 with reason `"Requirements captured"`.
    - The same text again → no new revision.
    - Editing one line → one revision with exactly 1 Remove and 1 Add (R4), reason `"Requirements changed"`.
  - **10. whitespace and bullet style are not changes**: the same text with `\r\n`, trailing spaces and `*` instead of `-` makes no revision.
  - **11. limits**
    - A 4,001-char line → the error names its line and nothing is committed.
    - 301 items → refused.
    - **redacted requirement is stable**: a line with a secret syncs once; re-syncing the same text makes no revision.
- [ ] **Step 2:** Run the suite. Expected: FAIL in sections 8–11 only.
- [ ] **Step 3:** Implement `RequirementText` and `SyncRequirements`.
- [ ] **Step 4:** Run the suite. Expected: `ALL PASSED`.
- [ ] **Step 5:** Commit: `Project memory: deterministic requirements capture and sync`.

### Task 3: Observe the board

**Files:**
- Modify: `ProjectMemory.cs` (add `Observe`)
- Test: `tests/unit/ProjectMemory.Tests/Program.cs` (sections 12–14)

**Interfaces:**
- Consumes: `TaskBoard`, `ProjectInfo` (`Plan`, `PlanFeedback`, `Phase`, `Status`, `CompletedAt`, `FinalFeedback`), `TaskItem`
  (`Id`, `Title`, `State`, `Note`); Task 1 `Remember` and `SetStatus`.
- Produces: `bool ProjectMemory.Observe(TaskBoard board)`. It returns true if anything changed, and is idempotent.

It implements exactly the "Observe rules" table of the design:
- The keys are `plan`, `done:<task>`, `blocked:<task>`, `completed:<CompletedAt:O>` and `final:<first 12 hex of SHA-256 of the feedback>`.
- "Phase is Execution or later" means `Phase is Execution or FinalReview or Done`.
- Entry texts:
  - `"{id} completed (approved by the Reviewer): {Title}"`;
  - `"{id} is Blocked: {Note}"`;
  - `"Project completed"`;
  - `"Final review found problems: {FinalFeedback}"`;
  - the plan text for the plan entry.
- Sources: `app`, except the plan entry turning `Verified` or `Outdated`, which records `StatusBy = "user"`.

- [ ] **Step 1: Write the failing tests** (sections 12–14). Build boards with `new TaskBoard(...)`, `SetTeam` and `Add`, and set `Project` fields directly.
  - **12. plan lifecycle**
    - A plan in phase PlanApproval → one `Proposed` Architecture entry.
    - Phase Execution → the same entry is `Verified`, with `StatusBy == "user"`.
    - A new plan text → the old entry is `Outdated` and a new one is `Verified`.
    - Plan null with `PlanFeedback` set while the entry is `Proposed` → `Outdated`.
  - **13. tasks**
    - task-1 Completed → `done:task-1` is `Verified`.
    - **un-completed task**: moving it to Pending → `Outdated`.
    - Deleting the task → still `Outdated` (no error).
    - task-2 Blocked with a note → a Knowledge entry. Back to Pending → `Outdated`.
  - **14. idempotent and project facts**
    - `Observe` twice → the second returns false and the entry count is unchanged.
    - Completed with `CompletedAt` → one ProjectState entry.
    - NeedsAttention with `FinalFeedback` → one Knowledge `final:` entry.
- [ ] **Step 2:** Run the suite. Expected: FAIL in sections 12–14 only.
- [ ] **Step 3:** Implement `Observe`.
- [ ] **Step 4:** Run the suite. Expected: `ALL PASSED`.
- [ ] **Step 5:** Commit: `Project memory: observe the board (plan, tasks, issues, completion)`.

### Task 4: ProjectMemoryStore (persistence)

**Files:**
- Create: `ProjectMemoryStore.cs`
- Test: `tests/unit/ProjectMemory.Tests/Program.cs` (sections 15–17)

**Interfaces:**
- Consumes: Task 1 `ToJson` and `Parse`; `TaskStore.Directory`, `TaskStore.KeyOf`, `WorkflowStore.ValidateName`, `AtomicFile`.
- Produces: `sealed class ProjectMemoryStore(string root)`:
  - `static ProjectMemoryStore Default` (root = `TaskStore.Directory`);
  - `string PathOf(string workflow, string? workspace)`: `root\<workflow>\project\<KeyOf(workspace)>.json`. It validates the
    workflow name and never leaves the root;
  - `ProjectMemory Load(string workflow, string? workspace)`: an empty store when there is no file. A file over 4,000,000 bytes, or
    a damaged one, throws `InvalidDataException("The project memory of '<workflow>' is damaged (<reason>). Fix or delete <path>.")`.
    The file is never modified;
  - `void Save(ProjectMemory memory)`: creates the folder and writes atomically.
  - One lock per instance.

- [ ] **Step 1: Write the failing tests** (sections 15–17), with a store on a temp root:
  - **15.** Save, then Load, round-trips. A missing file loads empty.
  - **16.** A damaged file throws, and its bytes are unchanged afterwards.
  - **17. board listing ignores the store**
    - Set `AIORCHESTRATOR_TASKS` to a temp root **on the first line of `Program.cs`**, before anything touches `TaskStore`. The
      suite then uses that root everywhere.
    - Save a board and a store for workflow `wf`.
    - `TaskStore.CountTasks("wf")` counts only the board's tasks.
    - `TaskStore.UnassignMissingAgents` leaves the store file's bytes unchanged.
    - `TaskStore.DeleteWorkflow("wf")` removes the store file too.
- [ ] **Step 2:** Run the suite. Expected: FAIL in sections 15–17.
- [ ] **Step 3:** Implement `ProjectMemoryStore.cs`.
- [ ] **Step 4:** Run the suite. Expected: `ALL PASSED`.
- [ ] **Step 5:** Commit: `Project memory: store per project, beside the board`.

### Task 5: Director wiring and migration

**Files:**
- Modify: `ProjectDirector.cs` (constructor and `RunAsync` start; the local `Save()`)
- Test: `tests/unit/Waterfall.Tests/Program.cs` (sections 16–18)

**Interfaces:**
- Consumes: Tasks 2–4.
- Produces: a new last optional constructor parameter `ProjectMemoryStore? memoryStore = null` on `ProjectDirector`. With null,
  nothing changes.

Behaviour, when a store is given:
- **At the start of `RunAsync`**, after `Validate`:
  - load the store;
  - `SyncRequirements(requirements, "user")`;
  - `Observe(board)`;
  - save.
- **Failures at the start**: a load `InvalidDataException`, or a sync error, returns `End(ProjectStatus.Failed, <message>)`. The board
  is unchanged except for its status and message.
- **The local `Save()`**, after `save(board)`: `Observe` and save the store when it changed. An exception propagates the same way a
  board save failure does today.

- [ ] **Step 1: Write the failing tests** (Waterfall.Tests sections 16–18). Pass `new ProjectMemoryStore(<temp root>)` through `Team(...)`, via a new optional `memory` parameter:
  - **16. a full waterfall project fills the memory**
    - Run it: start → approval → approve → complete.
    - Revision 1 holds the requirements (`"Build the shop"` → R1).
    - The plan entry is `Verified`.
    - `done:task-1` and `done:task-2` are `Verified`.
    - There is one "Project completed" entry.
  - **17. requirements change between runs**
    - Continue a NeedsAttention project (section 7's scenario) with different requirements text.
    - Exactly one new revision.
  - **18. migration and damage**
    - **Migration**: an old board in Execution with a plan and a Completed task (built in code, no store file) runs, and afterwards
      the store holds R1, a `Verified` plan entry and `done:task-1`.
    - **Damaged store fails the run**: with a store file containing `{` → the result is `Failed`, the message contains `"damaged"`,
      and the file is unchanged.
- [ ] **Step 2:** Run `dotnet run --project tests/unit/Waterfall.Tests`. Expected: FAIL in sections 16–18 only. The existing 35 checks
  stay ok.
- [ ] **Step 3:** Implement the wiring.
- [ ] **Step 4:** Run Waterfall.Tests, Worktrees.Tests, Profiles.Tests and ProjectMemory.Tests. Expected: `ALL PASSED` in each.
- [ ] **Step 5:** Commit: `Project: the director keeps the project memory (requirements, plan, tasks)`.

### Task 6: Read-only view, Start blocker, e2e and docs

**Files:**
- Modify:
  - `Components/Pages/Home.Project.cs`: field `ProjectMemory? projMemory`, `string? projMemoryError`, `LoadProjectMemory()`. Call it
    when the panel opens and after each project run. `ProjectBlocker` returns `projMemoryError` when it is set. `NewDirector()`
    passes `ProjectMemoryStore.Default`.
  - `Components/Pages/Home.razor`: in the project panel, `<details class="proj-memory">`:
    - `<summary>`: `Blueprint and memory — revision {n} · {r} requirements · {e} entries`;
    - `ul.proj-reqs` with `li.proj-req` showing `"{Id} {Text}"`;
    - one `div.proj-layer[data-layer]` per layer that has entries, with `li.proj-entry` and `span.proj-entry-status.status-{status lowercase}`;
    - `p.proj-memory-error` when damaged.
  - `wwwroot/app.css`: small styles for the above.
  - `README.md`: the Project section gets one paragraph on the Blueprint and memory, plus a changelog line.
  - `tests/e2e/CATALOG.md`: regenerated.
- Create: `tests/e2e/e2e45.mjs`

**Interfaces:**
- Consumes: `ProjectMemoryStore.Default.Load`, `ProjectMemory.Blueprint` and `Entries`; the director parameter from Task 5.

- [ ] **Step 1: Write the failing e2e** `tests/e2e/e2e45.mjs`. Copy its setup and helpers from `e2e44.mjs` section 2: the waterfall
  "shop" workflow with the fake Codex, Requirements of two bullet lines.
  - Run the project and approve its plan.
  - Wait until it is Completed.
  - Open the `details.proj-memory`. Check:
    - the summary contains `"2 requirements"`;
    - the `li.proj-req` texts start with `"R1 "` and `"R2 "`;
    - the Task layer has 2 entries with `.status-verified`;
    - the Architecture layer has 1 `.status-verified` entry.
  - Reload the page, open the panel again, and check that the same counts are shown.
  - The store file exists under `<tasks dir>\shop\project\` and **not** in the workspace.
  - End with `ws.close(); process.exit(...)`.
- [ ] **Step 2:** Run `powershell -NoProfile -ExecutionPolicy Bypass -File tests/e2e/run-e2e.ps1 -Test e2e45 -Build`.
  Expected: FAIL at `"details.proj-memory"` (not found).
- [ ] **Step 3:** Implement the view, the loader, the blocker and the director parameter in the UI. Add the CSS.
- [ ] **Step 4:** Run e2e45 (with `-Build`), then e2e44 and e2e39. Expected: all PASS. Then run
  `node tests/e2e/make-catalog.mjs`.
- [ ] **Step 5:** Update the READMEs. Commit: `Project panel: Blueprint and memory (read-only); e2e45; docs`.
