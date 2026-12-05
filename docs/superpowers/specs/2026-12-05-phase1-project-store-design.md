# Phase 1 — Project Store: Blueprint and Memory (design)

Part of `2026-12-05-part2-roadmap.md` (approved, amendments A1–A9 bind this design).

## Intent

Give every project one authoritative, versioned, persistent record:
- the **Blueprint**: what is being built (A1);
- the **Memory**: what is known about it, and how sure we are.

The record is written only by validated app logic (A2) and survives restarts. It does not depend on agent sessions.

Phase 1 builds the store and fills it **deterministically from what the app already knows**:
- the Requirements text;
- the board;
- the project's phases.

**Phase 1 changes no agent prompt**, so token use is unchanged. Phases 2–3 then feed the store from validated agent contracts and
build each agent's context from it.

## Goals

- **G1 Blueprint with stable IDs.**
  - The blueprint holds items of these kinds, each with its ID prefix:

    | Kind | ID prefix |
    |---|---|
    | Objective | `O` |
    | Requirement | `R` |
    | Constraint | `K` |
    | Decision | `D` |
    | Component | `C` |
    | Interface | `I` |
    | DataModel | `M` |

  - Each item has text, an *essential* flag, files and refs.
  - IDs are never reused, even after an item is removed.
- **G2 Versioned, append-only revisions.**
  - The blueprint is **only** the replay of its revisions; nothing else describes it.
  - A revision has: number, time, author, reason, and changes. A change is `add`, `update` or `remove` of one item.
  - There is no API to edit or delete a revision.
  - On load, the replay must succeed or the file is refused as damaged.
- **G3 Memory entries in five layers:** Requirements, Architecture, ProjectState, Task and Knowledge.
  - Each entry has: id `E#`, layer, status, text, source, an optional task, refs to blueprint IDs, files, a dedupe key and times.
  - The status is one of `Verified`, `Assumed`, `Proposed` or `Outdated`.
  - An entry's text never changes. Only its status changes, recorded with who changed it and when.
- **G4 Requirements captured deterministically.**
  - The Requirements text is split into requirement items:
    - one per bullet or numbered line;
    - one per paragraph;
    - one per Markdown heading line.
  - The text is kept verbatim: only the bullet marker and outer whitespace are removed.
  - Re-syncing compares the items' normalised text with the active requirements. Unchanged items keep their ID, new ones are added
    with new IDs, and missing ones are removed.
  - A sync makes a revision **only when something changed**.
  - Requirements are essential (A3): an item over the size limit is **refused** with the line it starts on, never cut.
- **G5 Memory observed from the board.**
  - `Observe(board)` is idempotent: it turns board and project facts into entries (rules below).
  - The project director calls it at every save.
  - Old projects are migrated by the same sweep: the first `Observe` of a project without a store records what the board already shows.
- **G6 Persistence.**
  - The store lives in its own file: `tasks\<workflow>\project\<board key>.json`. The subfolder keeps it out of the board-file listing.
  - It is written atomically (`AtomicFile`) and redacted (`ExecutionStore.Clean`), and is never in the workspace.
  - It is deleted with its workflow.
  - A damaged file is refused and **never overwritten**. The project shows the error and cannot run until the file is fixed or deleted.
- **G7 Read-only view.**
  - The Project panel gets a collapsible "Blueprint and memory" section.
  - The summary line shows the revision number, the number of requirements and the number of entries.
  - The section lists the requirements by ID, then the entries per layer with their status.
  - Nothing in it is editable yet (editing comes in Phase 5).

## Observe rules (deterministic; the dedupe key makes each one idempotent)

| Board fact | Entry (layer, status, key) |
|---|---|
| `Project.Plan` present, no plan entry with this text | Architecture, `Proposed` (`Verified` if the phase is Execution or later), key `plan`. Older `plan` entries become `Outdated` |
| Phase is Execution or later and the current plan entry is `Proposed` | it becomes `Verified` (approved by the person) |
| `Project.Plan` null, `PlanFeedback` set, current plan entry `Proposed` | it becomes `Outdated` (rejected) |
| Task Completed, no `done:<id>` entry | Task, `Verified`, "task-N completed (approved by the Reviewer): title" |
| `done:<id>` entry whose task is no longer Completed (or was deleted) | it becomes `Outdated` |
| Task Blocked, no open `blocked:<id>` entry | Knowledge, `Verified`, "task-N is Blocked: note" |
| `blocked:<id>` entry whose task is no longer Blocked | it becomes `Outdated` |
| Project Completed, no `completed:<CompletedAt>` entry | ProjectState, `Verified`, "Project completed" |
| Project NeedsAttention with `FinalFeedback` | Knowledge, `Verified`, key `final:<hash>`, "Final review found problems: …" |

Sources:
- `app` for facts read from the board;
- `user` for a requirements sync and for an approval or rejection the person made.

## Limits (validated on commit and on load)

| What | Limit | Over the limit |
|---|---|---|
| Item text | 4,000 chars | refused (essential items are never cut) |
| Requirement items | 300 | refused |
| Revisions | 2,000 | refused |
| Changes per revision | 500 | refused |
| Revision reason | 500 chars | cut |
| Entry text | 2,000 chars | cut with "… (cut)" (entries are not essential) |
| Entries | 2,000 | oldest `Outdated` entries are pruned first; if there are none, refused |
| Files per item or entry | 50 | refused |
| Store file | 4 MB | refused |

Other checks:
- File paths must be relative, without `..`, and not rooted.
- Refs must name an existing blueprint ID or a task id.

## Wiring (Phase 1 only)

- **`ProjectDirector.RunAsync` start**
  - Sync the requirements, as author `user`.
  - Then `Observe` the board. That covers migration and Continue.
  - A refused sync (a requirement over the limit) or a damaged store ends the run as Failed with the reason.
  - Nothing else is changed.
- **Every director save** (phase change and End) calls `Observe` after saving the board.
- **UI**
  - The Project panel loads the store when it is shown and after each run.
  - Start Project is blocked while the store is damaged, and shows the error.

## Non-goals (Phase 1)

- No prompt changes and no agent writes.
- No contracts, context builder, checkpoints or editing.
- No change to Task Board manual runs or the canvas Run.

## Anti-goals

- A revision rewritten or reordered.
- A requirement silently cut.
- Store data reaching an agent unredacted.
- The board code reading the store as a board.
- A damaged store replaced by an empty one.

## Decided by Claude (may be changed)

- **Replay-only blueprint**, no separate snapshot: there is one truth, and integrity is checked on load.
- **An edited requirement is a remove plus an add**, not an update. There is no fuzzy matching, so it stays deterministic. The display is ordered by ID.
- **Separate file per project, in a subfolder**, rather than inside the board JSON. The board stays small, and a damaged store never takes the board down.
- **Memory is observed from board facts** rather than written at each code path, so one idempotent sweep also performs the migration.

## Tests

- **New unit project `ProjectMemory.Tests`:**
  - replay and integrity (bad replay refused, IDs never reused);
  - limits (essential refused, entries cut and pruned);
  - redaction;
  - splitter cases: bullets, numbers, paragraphs, headings, CRLF;
  - sync (unchanged, added, removed, no-op makes no revision);
  - each Observe rule and its idempotency;
  - store save/load, a damaged file not overwritten, deletion with the workflow, the board listing ignoring the store;
  - migration of an old in-progress board fixture.
- **Waterfall.Tests:** a full waterfall project leaves the expected revisions and entries, and a requirements change between runs makes
  exactly one revision.
- **e2e45:** the Project panel shows R-IDs and Verified task entries after a waterfall run, and they persist after a page reload.

## Amendments at approval (bind this phase; they override the text above where they differ)

- **P1. Stable requirement IDs across edits and reordering.**
  - Reordering: matching is by normalised text, so order never changes an ID.
  - Editing: the active items and new texts left unmatched are paired by word-set similarity. Jaccard of lower-case `\w+` tokens
    ≥ 0.5, greedy best pair first; ties go to the lower ID number, then the earlier position.
  - A paired item is an `update` that keeps its ID. Only unpaired items are `add` / `remove`. This replaces "an edited requirement
    is a remove plus an add".
- **P2. Extracted is not verified.**
  - Blueprint items carry a status, using the memory statuses.
  - Requirements extracted from the text are `Assumed`: the split is the app's reading, not a confirmed meaning.
  - Only a later explicit confirmation can make them `Verified`: a person in Phase 5, or a validated, approved Architect contract
    in Phase 2. Phase 1 never sets `Verified` on a blueprint item.
- **P3. Board ↔ store consistency and crash recovery.**
  - The board is authoritative for task and project state. The store's observed entries are derived from it by the idempotent `Observe`.
  - Write order: board first, then store. If the store write is lost (a crash or an interrupted write), the next `Observe` (start of
    every run, every save) catches up, and nothing is recorded twice.
  - Both files are written atomically; a leftover `.tmp` is ignored and replaced by the next save.
  - A reset project marks its plan entry `Outdated`.
- **P4. Original requirements and complete history.**
  - Every requirements revision stores the full redacted Requirements text it was made from (`sourceText`, ≤ 50,000 chars), so
    revision 1 keeps the original.
  - Revisions are never pruned or rewritten.
  - Memory entries are never pruned either: an entry's text never changes, only its status.
  - The entry cap is 10,000. Over it the entry is refused and the run reports it, rather than deleting history.
- **P5. No new AI calls and no change to execution.**
  - A requirement item may be as long as the Requirements field itself (50,000 chars, `WorkflowFile.MaxRequirements`). Any
    Requirements text the app accepts today is captured without refusal or cuts. The item limit is 2,000.
  - Other blueprint kinds keep 4,000.
  - The only new way for a run to stop is a damaged store file, which is refused and never overwritten.
  - Store file limit: 16,000,000 bytes.
- **P6.** All logic is deterministic C#: the split, the matching, `Observe`, and the validation.

## After the final review (implemented)

- **The memory never stops the work.** A store write that fails is reported (`ProjectDirector.MemoryProblem`, shown in the run's report)
  and retried at the next save; the board stays the authority. This covers a locked file, a full disk, the file or entry limits, and
  Requirements the memory cannot hold. Only a damaged file stops a run.
- **Starting a project again** (Plan cleared after a reset, or back at the Architect) makes the previous plan and its final-review problems
  `Outdated`, even though the reset itself is never observed.
- **Requirements are split as written, then redacted item by item**, so a credential rule can never merge two requirements.
- **The panel observes the board for display** (not saved), so edits made outside a project run show at once.
- **A revision may hold up to 4,000 changes** (2 × 2,000 requirements), so any accepted Requirements text can be captured in one revision.
