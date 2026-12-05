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
  - Re-syncing keeps an ID only when the match is reliable (Phase 1.1):
    1. the same normalised text, wherever it moved;
    2. the same words (case and punctuation aside), when no other old or new item has them;
    3. an edit: the old and new item are each other's clear best match - content-word Jaccard ≥ 0.6 (filler words such as
       "the", "must", "can" do not count), at least 2 content words shared, and every other candidate on either side at least 0.1
       less similar.
    Anything else is a new ID (the old one is removed): never a guess. The revision's reason counts what was edited, added and removed.
  - A sync makes a revision **only when something changed**.
  - Requirements are essential (A3): an item over the size limit is **refused** with the line it starts on, never cut.
- **G5 Memory observed from the board.**
  - `Observe(board)` is idempotent: it turns board and project facts into entries (rules below).
  - The project director calls it at every save of the board, also the task runner's and the Project Manager's saves (Phase 1.1).
  - Old projects are migrated by the same sweep: the first `Observe` of a project without a store records what the board already shows.
- **G6 Persistence.**
  - The store lives in its own file: `tasks\<workflow>\project\<board key>.json`. The subfolder keeps it out of the board-file listing.
  - It is written atomically (`AtomicFile`) and redacted (`Redaction.Redact`, which never cuts), and is never in the workspace.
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
| Task Completed, no open `done:<id>@<created>` entry | Task, `Verified`, "task-N completed (approved by the Reviewer): title" |
| `done:` entry whose task (same id AND creation time) is no longer Completed, was deleted, or is another task with the same number | it becomes `Outdated` |
| Task Blocked, no open `blocked:<id>@<created>` entry | Knowledge, `Verified`, "task-N is Blocked: note" |
| `blocked:` entry whose task is no longer Blocked (same identity rule) | it becomes `Outdated` |
| `Project.Plan` null and the project is Idle or back at the Architect (a reset, a new start) | the plan entry and the `final:` entries become `Outdated` |
| Project Completed, no `completed:<CompletedAt>` entry | ProjectState, `Verified`, "Project completed" |
| Project NeedsAttention with `FinalFeedback` | Knowledge, `Verified`, key `final:<hash>`, "Final review found problems: …" |

Sources:
- `app` for facts read from the board;
- `user` for a requirements sync and for an approval or rejection the person made.

## Limits (validated on commit and on load)

Nothing authoritative is ever cut: over a limit, the text or item is refused. Only the panel and the prompts shorten texts.

| What | Limit | Over the limit |
|---|---|---|
| Requirement text | 50,000 chars (`WorkflowFile.MaxRequirements`) | refused, naming its line |
| Other item text | 4,000 chars | refused |
| Requirement items | 2,000 | refused (reported; the run goes on) |
| Revisions | 2,000 | refused |
| Changes per revision | 4,000 | refused |
| Revision reason | 500 chars | refused |
| Entry text | 200,000 chars (`TaskBoard.MaxPlanText`: the whole plan) | refused |
| Entries | 10,000 | refused; nothing is ever pruned |
| Files / refs per item or entry | 50 | refused |
| Store file | 16,000,000 bytes | refused |

Other checks:
- File paths must be relative, without `..`, and not rooted.
- Refs must name an existing blueprint ID or a task id.

## Wiring (Phase 1 only)

- **`ProjectDirector.RunAsync` start**
  - Load the store, sync the requirements (author `user`), then `Observe` the board. That covers migration and Continue.
  - A damaged store ends the run as Failed. A refused sync is reported (`MemoryProblem`) and the run goes on.
- **Every save of the board** (the director's, the task runner's, the Project Manager's) calls `Observe` and saves the store after it.
- **Before every phase** the memory must be saved (`MemoryReady`): a failed write is tried 3 times (250 ms, then 500 ms apart); if it
  still fails, the project **Stops** before the next agent runs, saying why. Nothing is lost: Continue brings the memory up to date
  from the board. (In Phase 1 no agent reads the memory; Phase 3, which gives tasks memory context, will gate each task as well.)
- **UI**
  - The Project panel loads the store when it is shown, when a page takes over a running project, after every save of the memory
    during a run, and after each run. It observes the board for display only (never saved).
  - Long texts are shortened in the panel only; an entry can show all of its text.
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
- **An edited requirement keeps its ID only when the match is reliable** (see G4; this replaced the first design's "remove plus add").
- **Separate file per project, in a subfolder**, rather than inside the board JSON. The board stays small, and a damaged store never takes the board down.
- **Memory is observed from board facts** rather than written at each code path, so one idempotent sweep also performs the migration.

## Tests

- **New unit project `ProjectMemory.Tests`:**
  - replay and integrity (bad replay refused, IDs never reused);
  - limits (everything over a limit refused, nothing cut or pruned);
  - redaction;
  - splitter cases: bullets, numbers, paragraphs, headings, CRLF;
  - sync (unchanged, added, removed, no-op makes no revision);
  - each Observe rule and its idempotency;
  - store save/load, a damaged file not overwritten, deletion with the workflow, the board listing ignoring the store;
  - migration of an old in-progress board fixture.
- **Waterfall.Tests:** a full waterfall project leaves the expected revisions and entries, and a requirements change between runs makes
  exactly one revision.
- **e2e45:** the Project panel shows R-IDs and Verified task entries after a waterfall run, and they persist after a page reload.

## Amendments at approval (history: the text above shows the rules as they are now)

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

## After the final review (history)

- **The memory never stopped the work** (replaced in Phase 1.1: a write that keeps failing now stops the project before its next
  phase). A refusal of the content (Requirements the memory cannot hold, a full memory) is still only reported.
- **Starting a project again** (Plan cleared after a reset, or back at the Architect) makes the previous plan and its final-review problems
  `Outdated`, even though the reset itself is never observed.
- **Requirements are split as written, then redacted item by item**, so a credential rule can never merge two requirements.
- **The panel observes the board for display** (not saved), so edits made outside a project run show at once.
- **A revision may hold up to 4,000 changes** (2 × 2,000 requirements), so any accepted Requirements text can be captured in one revision.

## Phase 1.1 — integrity pass (implemented)

- **Reliable requirement IDs.** Matching in three tiers (G4); an ambiguous or weak match gets a new ID, never a guessed one.
- **Task identity.** Task entries are keyed by the task's id and creation time (`done:task-1@<ticks>`), so a number used again (a board
  made again, a lost write) never keeps a stale `Verified`. Entries of the first version (`done:task-1`) are replaced on the next observe.
- **Loaded files are not trusted.** Every text is redacted again. Only facts the app derives from the board (`plan`, `done:`, `blocked:`,
  `final:`, `completed:`, source `app`) can be `Verified`; any other `Verified` entry, and any `Verified` blueprint item (no evidence is
  recorded before Phase 2), is read as `Assumed`. `ProjectMemory.LoadCorrections` lists each correction; the run reports it and the panel
  shows it. `Remember`, `SetStatus` and `Commit` refuse such a `Verified` in the first place.
- **Writes before dependent work.** The memory follows every board save, and no phase starts while it is unsaved (see Wiring).
- **Live memory.** A page that takes over a running project shows its memory at once, and every page follows each save of it.
- **The whole plan is kept.** The board and the memory keep the Architect's whole plan (up to 200,000 characters; a longer one fails the
  run rather than being cut). The prompts get the same shortened part as before (the profile's `PlanChars`), so no prompt changed.
- **Cosmetic.** A removal is stored without a status (`BlueprintChange.Status` is optional; Add / Update default to `Assumed`).
