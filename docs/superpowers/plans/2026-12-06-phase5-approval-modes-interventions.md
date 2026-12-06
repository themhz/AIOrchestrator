# Phase 5 — Approval modes, Project Chat and interventions: plan (for approval, nothing implemented)

**Goal:** the person chooses how much the project asks them (Manual / Supervised / Autonomous), can talk to the project and steer it at any time, and no external action ever happens without an explicit, recorded authorization.

**Spec:** `docs/superpowers/specs/2026-12-05-part2-roadmap.md` (Phase 5, principles, A1–A9). Builds on Phases 1–4 (blueprint revisions, memory, contracts, Context Builder, checkpoints).

## Global constraints (unchanged)
- The approved Blueprint is the Single Source of Truth (A1). Only validated C# commits blueprint revisions and memory entries (A2); the UI and the chat only *propose*.
- No new agents, no vector store, no new service. Storage stays JSON in the app data, atomic, redacted, validated on load; an old project loads unchanged (mode = Supervised).
- Limits, budget and review-round limits hold in every mode. Every security control stays (A9). **No mode ever includes push, publish, deploy, or a change outside the Project Workspace.**
- A request is accepted at any time and applied at the earliest safe boundary (A7); a running agent is never killed by an intervention (Stop stays the only way).

## Design

**1. Approval modes** (`ProjectInfo.ApprovalMode`, default Supervised; independent of Waterfall/Parallel). A pure function `ApprovalGates` decides, at each gate, from the *current* mode (so a switch applies at the next gate, no queue needed):

| Gate | Manual | Supervised (today) | Autonomous |
|---|---|---|---|
| Plan | waits for approval | waits for approval | auto-approved **after** validation (contract valid, every mandatory requirement covered, no blocker); recorded as "approved automatically" |
| Task completion | after the Reviewer approves, the task waits for **Accept** / **Send back with feedback** (a send-back costs a round like a Reviewer rejection) | automatic after the Reviewer | automatic |
| Parallel merge into the user's branch | human (unchanged) | human | **human** |
| Architecture change | human | human | human |

Manual needs no new task state: the task stays `InReview` with `ReviewApproved` and an `AcceptanceHold` flag; the project is `AwaitingApproval` at phase TaskApproval; the checkpoint is taken on Accept (Phase 4 order kept).

**2. Interventions** (`InterventionQueue`, file `<key>.interventions.json`, capped, redacted): each has id, kind, payload, the blueprint revision it was based on, status Queued → Applied / Refused, when and at which boundary. Boundaries (already exist as hooks, generalised from `BeforeTask`): before a task, after a task completes, between phases. Kinds:
- **Feedback** to the current task (reaches the *next round's* prompt) or to a later task: stored on the task, injected by the Context Builder as an essential item (never cut, A3).
- **Priority** change (the board already allows it; now also while running, at a boundary).
- **Requirement** add / modify / withdraw → a `BlueprintRevision` (author "person", reason) via the existing Prepare/Apply validation; refused if the revision it was based on is no longer current (no silent overwrite).
- **Architecture change request** → at a boundary with no agent running, **one** read-only Architect run with the approved blueprint *summary* + the request, existing contract; C# computes the diff (components, decisions, constraints) and shows it; only after the person approves does it become a blueprint revision and the existing Project Manager path add *only new* tasks (as Proposed). Two person-initiated AI calls at most, shown beforehand.
- **Memory** entries: confirm (the only way to a person-`Verified` entry), mark Outdated with a note, add a note — append-only, never rewriting history.

**Preserving completed work:** an intervention never resets a Completed task. If a changed requirement or architecture touches a completed task (mapped by requirement id / component name — the full impact analysis is Phase 6), its memory entry becomes Outdated ("requirement R2 changed after its verification") and a corrective task is *proposed*. The only way back is Phase 4's Restore.

**3. Project Chat** (a drawer in the Project panel, usable while running, paused, stopped or complete). `ProjectSnapshot` is one read-only record built from the Blueprint, Project Memory, Task Board, checkpoints and the live run (phase, running agent, last events, tokens/cost per verified task); the chat code receives *only* that record, so it cannot change anything. `ProjectChat.Answer(question, snapshot)` is deterministic C#: recognised questions (status, progress, current/next task, what is blocked and why, requirement R-n and its tasks, decisions, open issues, cost, last checkpoint, what changed since a revision) are answered from stored data with no AI call and the answer names its source ("from the board, 14:02"). Interventions are **not** parsed from free text: they are explicit forms/buttons (feedback box with a target, mode switch, requirement editor, …), so a sentence can never trigger an action. A question it cannot answer says so and lists what it can answer. History: last 200 messages, redacted, `<key>.chat.json`.

**4. External actions** (`ExternalActions`, `<key>.authorizations.json`, append-only). The app itself never pushes, deploys or publishes and still will not. C# detects (keyword patterns, no AI) push / deploy / publish / release / upload / external API calls / changes outside the workspace in a task's description and criteria, and — after a run — in the observed commands (Phase 2 evidence). A task that names such an action is flagged **Needs authorization** and will not start, in *any* mode, until the person authorizes *that task + that action + that target text* (single use, never inherited by a mode or another run) or removes the action. A command observed without authorization blocks the task for the person (the Reviewer cannot approve past it). An authorization records the person's decision and responsibility; it does **not** loosen any sandbox — widening an agent's sandbox stays the existing per-agent setting.

## Tasks (Native execution, TDD, each ends with a commit)
1. **Modes and gates** — `ApprovalMode.cs`, `ProjectInfo.ApprovalMode` (+load validation, old = Supervised), `ApprovalGates`; Director/Runner use it for plan and task gates; Manual acceptance hold + Accept/Send back in `TaskBoard`. *Tests:* each mode's gates, Autonomous refuses an invalid plan, mode switch mid-run applied at the next gate, merge stays human.
2. **Intervention queue and boundaries** — `InterventionQueue.cs`, generalise `BeforeTask` to a boundary callback, feedback + priority + stale-revision refusal. *Tests:* applied at the earliest boundary, never mid-agent, survives restart, nothing lost.
3. **Requirement and memory interventions** — person revisions through existing blueprint validation, confirm/outdate/note, Outdated + proposed corrective task for touched completed work. *Tests:* completed work kept, revisions append-only, stale base refused.
4. **Architecture change request** — read-only Architect run on the summary, diff view, approve → revision + Proposed new tasks only. *Tests:* diff correctness, no completed task touched, refused while an agent runs.
5. **ProjectSnapshot and Project Chat engine** — read-only snapshot, deterministic answers, no AI call (a test asserts zero agent calls), transcript store. *Tests:* each question type from stored data, unknown question, secrets redacted, snapshot cannot mutate the board.
6. **External-action gate** — detection, `Needs authorization`, authorization store, observed-command block. *Tests:* each action kind, single use, other task/run not covered, no mode bypasses it, sandbox flags unchanged.
7. **UI** — mode selector, Chat drawer, intervention forms, authorization prompts, Accept/Send back, diff approval (Home.razor / Home.Project.cs / app.css).
8. **e2e49 + docs** — Manual approval of one task (Accept, then Send back), a mode switch to Autonomous mid-run, a chat answer with no agent call logged, feedback reaching the next prompt, an unauthorized "git push" task refused; README, tests/README, CATALOG. Focused suites only (e2e44–e2e48 + e2e49 + affected unit suites).

## Review focus (tests pin each)
- A mode switch or intervention while an agent works must not interrupt or duplicate it.
- Two interventions racing on the same blueprint revision: the second is refused, not merged silently.
- Chat text containing "approve", "push" or "delete" must never act.
- An intervention received while the project is paused, stopped or completed (applies on Continue / at once with no agent running).
- Restore or restart with queued interventions: nothing lost, nothing applied twice.

## Decisions for your approval
1. **Chat fallback to AI:** none by default (answers only from stored data). *Recommended.* Alternative: an explicit "Ask with AI" button (one read-only run, counted in the budget, labelled) for questions the data cannot answer — small, but it is the only new AI path.
2. **Autonomous scope:** plan auto-approval only; architecture changes and Parallel merges stay human in every mode. *Recommended.*
3. **External actions:** gate + authorization record, the app still has no push/deploy capability. *Recommended.* Alternative: a typed-confirmation "Push" button in a later phase.
4. **Mode granularity:** one mode per project (switchable any time), not per task.

**Estimated effort:** about the size of Phase 4 minus the storage work (no shadow repo); main risk is the Manual acceptance hold interacting with Phase 4's checkpoint order and Parallel merging, covered by tasks 1 and 8.

## Approved adjustments and what was built differently (implementation notes)
- **Approved:** the four decisions as recommended, with *Ask with AI* added as an optional action (one read-only run of the Reviewer's model with only the stored data that concerns the question; answer-only instructions, no MCP tools, no session, read-only sandbox). Autonomous = a validated plan is approved by the app and the project continues after successful reviews; architecture changes and Parallel merges always need the person. External actions stay blocked unless authorized; no sandbox is widened and no push/deploy capability exists. The stale e2e40 expectations were updated to the mandatory-review behaviour.
- **Stored in the board file, not in separate files:** the mode, the requests (`Interventions`) and the authorizations live in the project's board JSON (atomic, redacted, validated on load; an old file loads as Supervised). The chat history (last 200 messages, each cut at 4,000 characters, redacted, atomic, validated on load) is kept in `<tasks folder>\<workflow>\project\<key>.chat.json` (`ChatStore.cs`, added at the Phase 5 approval); it is only shown and never added to an agent's context. **Also at approval:** when the *last* task's checkpoint failed, Continue now retries it before the final review (it used to be skipped once every task was Completed).
- **Architecture change** reuses the existing "send the plan back" path (the Architect gets the approved plan and the change, the Project Manager adds only tasks that do not exist yet, the person approves in every mode, a diff of components/decisions/constraints is shown); it is applied only between tasks, and ends the run at that point so that Continue plans it.
- **Requirements:** a person's change is a blueprint revision by `user` ("Person: …"); the requirement is *pinned* so that capturing the Requirements text again neither removes it nor reads the line it replaced as a new requirement. Completed tasks stay Completed; their memory entry becomes Outdated. Corrective tasks are not created automatically (the result says what is affected: full impact analysis is Phase 6).
- **Not included (kept simple):** a person's confirmation of a memory entry as Verified (only the app verifies; the person can add a note or mark an entry Outdated).
- **Manual in Waterfall** ends the run at the held task (the next task would build on unaccepted work); in Parallel independent tasks go on and dependents wait.
