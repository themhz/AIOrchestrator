# Phase 7 — Live Dashboard: plan (for approval, nothing implemented)

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (Native execution) to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** one clean, interactive page that shows the whole development lifecycle live — the Blueprint at the centre of a circular lifecycle, with progress, agents, tasks, evidence, changes, checkpoints, cost and the Project Chat — built only from data the app already stores.

**Architecture:** a pure `DashboardModel.Build(board, memory, evidence, checkpoints, activity)` turns the stored state into one immutable snapshot (no I/O, no AI, no new storage). A small set of Razor components renders it (SVG/CSS only, no JavaScript library). It refreshes through the project panel's existing live updates (`InvokeAsync(StateHasChanged)` after the Director's events), so there is no new polling and no extra agent call. Every action on it is an existing handler (Continue, Stop, Accept, requests, Restore, Chat).

**Tech Stack:** C# / .NET 10 / Blazor Server, inline SVG + CSS (`wwwroot/app.css`), Node e2e with the fake Codex.

**Spec:** `docs/superpowers/specs/2026-12-05-part2-roadmap.md` (Phase 7). Builds on Phases 1–6.

## Global Constraints
- **Zero AI calls for the dashboard.** Opening it, refreshing it and every interaction on it only read stored data. (The existing Chat "Ask AI" button stays exactly as it is, still explicit and opt-in.)
- Authoritative data only: `TaskBoard` (tasks, dependencies, states, `Cost`, `PhaseCosts`, changes, interventions), `ProjectMemory` (Blueprint, revisions, entries, freshness), `TestEvidence`, `CheckpointStore`, `AgentActivity`, `UsageBudget` / `CodexPricing`. Nothing is estimated again, nothing is stored twice; a number that is not known is shown as *unknown*, never as 0.
- Read-only by itself: no new capability. Restore, Stop, Continue, Accept and the requests keep their current confirmations, authorization, limits and redaction. Everything shown is redacted exactly like the existing panels (no secrets, no raw prompts, bounded text).
- The Blueprint stays the Single Source of Truth: the dashboard displays it and links into the existing edit/request path; it never edits it.
- No new storage file, no new route; an old project opens unchanged. Existing panels and their e2e selectors keep working.
- Responsive and accessible: keyboard-operable, visible focus, colour never the only signal (state also has an icon and a word), reduced-motion respected, light/dark as the app already is.

## Design
**Layout.** A "Dashboard" view on the project page (a toggle next to the existing project panels, which stay available). Top: a slim status strip (project status, phase, iteration, progress %, cost so far, budget). Centre-left: the **lifecycle ring**. Right: a **detail panel** that shows whatever is selected. Bottom/side: the **Chat dock**. Everything is clickable; one click selects, the detail panel shows the stored facts behind it.

**1. Circular lifecycle (Blueprint at the centre).** Segments around the ring: Requirements → Architecture → Plan → Execute → Verify (Review + tests) → Change (bugs / change requests) → back to Execute. The Blueprint is the centre disc (current revision number, requirement count, "N revisions"); each segment shows its state (done / current / waiting / needs you) from `Project.Phase` and the task states. **Iteration** = the initial build is iteration 1, every approved bug/change cycle adds one (from `Project.Changes`); the ring shows the current one and a small history of past ones. Click the centre → Blueprint inspector; click a segment → its tasks and evidence.

**2. Progress and agents.** Overall progress (verified / total tasks, current phase, current iteration), then one row per active agent from `AgentActivity` (agent, task, current activity, elapsed) — the same bounded, redacted text the live-activity panel already shows. Idle agents are shown as idle, not hidden.

**3. Tasks and dependencies.** A layered dependency graph (SVG, layers = longest dependency path), nodes coloured by state with an icon (Pending, In progress, In review, Completed-Verified, At risk, Outdated, Failed/Needs attention). Click a task → criteria, tests and their results, files, review verdict, checkpoint, evidence, cost, and its dependents. A filter: All / Active / At risk / Needs me.

**4. Blueprint revisions and memory inspection.** Inspector drawer: the Blueprint requirements with their revision history (author, reason, diff of text — from `ProjectMemory.Revisions`) and the memory entries with status (Verified, Outdated + reason, Assumed, Proposed) and freshness, filterable by task or requirement. Read-only; "Request a change" opens the existing Change form with the requirement pre-filled.

**5. Test evidence, bugs and change requests.** Evidence per task (command, observed exit, valid / invalidated-by, fingerprint age) and the Phase 6 changes list: status, direct/at-risk tasks, corrective tasks, Verified / Accepted notes. The existing Accept / Dismiss / Approve / Re-check buttons are reused, not re-implemented.

**6. Checkpoints and recovery.** Timeline of checkpoints (kind, task, time, evidence) from `CheckpointStore`; the existing Restore control with its existing confirmation. A restore is never triggered by a dashboard click without that confirmation.

**7. Token consumption and cost per verified task.** From `TaskItem.Cost` and `Project.PhaseCosts`: tokens (input / cached / output) and estimated credits and USD (`CodexPricing`) per task, and the headline **cost per verified task** = credits spent on a task and every corrective / re-check task that re-verified it, shown beside the project overhead (architect, plan, final review) so the total reconciles with `UsageBudget`. Tasks that were never verified show their spend under "unverified", not hidden. Runs whose cost could not be estimated (`Unpriced`) are counted and flagged. A bar list (SVG) sorted by cost, with the budget gauge.

**8. Integrated Chat and interventions.** The existing `ProjectChat` (deterministic answers, persisted bounded history) docked in the dashboard, and the existing intervention controls (Pause/Stop, Continue, mode switch, Accept / send back, requests, Bug/Change) in a compact "Control" bar. Selecting a task/requirement/change on the dashboard fills the Chat/request target (`task-2`, `R3`, `CH1`) — no free-text parsing added.

**Visual direction.** Calm and premium: one neutral surface, a restrained palette (one accent, state colours used only for state), generous spacing, soft depth, smooth but short transitions (150–200 ms), no decorative charts. Numbers use tabular figures. Nothing animates continuously except a subtle pulse on the active segment/agent (off with reduced motion).

## File Structure
- Create `Dashboard.cs` — `DashboardModel` and its small records (`RingSegment`, `AgentRow`, `TaskNode`, `CostRow`, …) and `Build(...)`; pure, no I/O. One responsibility: stored state → snapshot.
- Create `Components/Pages/Dashboard/*.razor` — `Lifecycle.razor` (ring), `TaskGraph.razor`, `Inspector.razor` (blueprint / memory / evidence / changes / checkpoints tabs), `CostPanel.razor`, `StatusStrip.razor`. Each takes the snapshot (or one part of it) as a parameter and raises selection callbacks only.
- Modify `Components/Pages/Home.razor` / `Home.Project.cs` — the Dashboard toggle, selection state, wiring of the existing handlers and the existing Chat/request components into the dock (the smallest possible change).
- Modify `wwwroot/app.css` — dashboard styles (a `.dash-*` namespace, nothing else touched).
- Create `tests/unit/Dashboard.Tests` and `tests/e2e/e2e51.mjs`; update `README.md`, `tests/README.md`, `tests/e2e/CATALOG.md`.

## Review Focus
- A project with no tasks / no plan yet, a Completed project, a Stopped one, and an old board file with no changes or costs: the dashboard renders, nothing throws, empty states say what is missing.
- A 200-task project (graph layout and filtering stay responsive; text is cut, not overflowing); unknown / unpriced costs are shown as unknown and never produce NaN or a zero that looks real.
- Cost reconciliation: per-task + overhead = `UsageBudget` consumed, including after a change cycle (rework and corrective cost attributed to the task they re-verified, nothing counted twice).
- Redaction and security: no secret, raw prompt or unbounded text reaches the page; no dashboard click performs Restore / Accept / external action without the existing confirmation.
- A change while someone is watching: a Bug/Change, a failed checkpoint or an Accepted-unverified change appear on the next refresh without a reload and without any agent call.

## Tasks

### Task 1: DashboardModel (the snapshot)
**Files:** Create `Dashboard.cs`; Test `tests/unit/Dashboard.Tests/Program.cs`.
**Interfaces:** Produces `DashboardModel Build(TaskBoard board, ProjectMemory? memory, TestEvidence? evidence, IReadOnlyList<Checkpoint> checkpoints, IReadOnlyList<ActivityRow> activity)` with: `Ring` (segments + state + `Iteration`, `Iterations`), `Progress` (verified, total, percent, phase), `Agents`, `Tasks` (nodes: layer, state, at-risk, dependencies), `Blueprint` (revision, requirements, revisions), `Memory`, `Evidence`, `Changes`, `Checkpoints`, `Cost` (rows, overhead, total, unknown count).
- [ ] Write failing tests on a fixture graph: ring state per phase; iteration count after two approved changes; layers of a diamond graph; at-risk and outdated shown; Completed-but-not-verified (Phase 6 `Accepted`) is not counted as verified.
- [ ] Write failing tests for cost: per-task + overhead = total = budget consumed; a corrective task's cost lands on the task it re-verified; `Unpriced` runs are flagged; no tasks → empty model (no exception).
- [ ] Implement `Build` as pure functions over the stored types (reuse `ChangeFlow`, `UsageBudget`, `CodexPricing`; no new calculation of anything already computed elsewhere).
- [ ] Run `dotnet run --project tests/unit/Dashboard.Tests` → ALL PASSED. Commit.

### Task 2: Shell, status strip, lifecycle ring
**Files:** Create `Components/Pages/Dashboard/StatusStrip.razor`, `Lifecycle.razor`; Modify `Home.razor`, `Home.Project.cs`, `wwwroot/app.css`.
**Consumes:** `DashboardModel` (Task 1). **Produces:** selection state `DashSelection(Kind, Id)` (Segment / Blueprint / Task / Change / Checkpoint) used by Tasks 3–5.
- [ ] Add the Dashboard toggle and the snapshot built on each existing refresh (cached per board revision, so a refresh with nothing changed costs nothing).
- [ ] Render the ring (SVG): Blueprint disc at the centre, segments with state, current iteration; keyboard focusable, `aria-label` per segment.
- [ ] Build and check by eye in a browser (empty, running, completed). Commit.

### Task 3: Agents and task graph
**Files:** Create `Components/Pages/Dashboard/TaskGraph.razor`, agent list inside `StatusStrip`/side panel.
- [ ] Layered dependency graph with state icons, filter (All / Active / At risk / Needs me), selection → detail panel (task facts, tests, evidence, cost, dependents).
- [ ] Agent rows from the snapshot: agent, task, activity, elapsed; idle shown.
- [ ] Build; a 200-task fixture renders without layout overflow. Commit.

### Task 4: Inspector (Blueprint, memory, evidence, changes, checkpoints) and cost panel
**Files:** Create `Inspector.razor`, `CostPanel.razor`.
- [ ] Tabs: Blueprint (revisions + text diff), Memory (status/freshness filter), Evidence, Changes (reusing the Phase 6 action buttons), Checkpoints (existing Restore with its confirmation).
- [ ] Cost panel: bar list per task, overhead, total, cost per verified task, unknown/unpriced flags, budget gauge.
- [ ] Build. Commit.

### Task 5: Chat dock, controls, e2e, docs
**Files:** Modify `Home.razor` (dock), Create `tests/e2e/e2e51.mjs`; update `README.md`, `tests/README.md`, `tests/e2e/CATALOG.md`.
- [ ] Dock the existing Chat and the existing intervention controls; selection fills their target.
- [ ] e2e51 (fake Codex, no AI requests): the dashboard opens on a finished project; the ring shows iteration 1, then 2 after an approved Bug; a task click shows its detail; the cost rows reconcile with the usage panel; Restore asks for its confirmation; the number of agent calls while browsing the dashboard is 0.
- [ ] Run Dashboard.Tests, e2e51 and only the directly related e2e suites (the project panel: e2e49, e2e50); no full regression. Commit.

## Decisions for approval (recommended first)
1. **Placement:** a Dashboard view on the existing project page, existing panels kept. *Recommended.* Alternative: a separate route (more navigation, duplicated wiring).
2. **Refresh:** reuse the existing live updates, snapshot cached per board revision. *Recommended.* Alternative: a timer (extra load, can show stale/half-written state).
3. **Cost per verified task:** spend of the task plus the corrective / re-check tasks that re-verified it; overhead shown separately; unverified spend shown, not dropped. *Recommended.* Alternative: only the task's own cost (simpler, understates rework).
4. **Charts:** hand-written SVG/CSS, no JavaScript library. *Recommended* (no dependency, no supply-chain surface). Alternative: a chart library.
5. **Iteration:** initial build = 1, +1 per approved bug/change cycle. *Recommended.* Alternative: count every Execution re-entry (noisier).
6. **Recovery controls:** surface the existing Restore only, with its existing confirmation; nothing new. *Recommended.*

**Estimated effort:** roughly the size of Phase 6's UI part: one pure model with unit tests, five small components, one e2e suite. No new storage, agent or AI call. Main risks: the task graph at large sizes and keeping the cost reconciliation exact after change cycles (both covered by Review Focus tests).

## Approved decisions and what was built differently (implementation notes)
- **Approved:** all six decisions as recommended, plus: the Blueprint permanently at the ring's centre; the *actual* active stage highlighted; every stage, task, agent and memory entry inspectable; Completed / Verified / Accepted / Outdated / At risk told apart; costs never counted twice across corrective tasks; Chat and intervention controls easy to reach; stored data only; the existing dark theme, responsive.
- **Where:** a full-screen panel opened from the project panel's **Dashboard** button (it replaces the project panel while open, so each control exists once). The Chat, the request form (*Steer*), the Changes panel and the Checkpoints / evidence panel were moved into `RenderFragment`s of `Home.razor` (same markup and CSS classes, so the existing suites are unchanged) and are shown in the project panel or in the dashboard. Components live in `Components/Dashboard/` (not `Pages/`: nothing is routable).
- **Snapshot:** `DashboardModel.Build(...)` is rebuilt on each render of the open dashboard (it is O(tasks), pure; a per-revision cache was not worth its staleness risk). Restore uses the existing panel and its typed-id confirmation (the Safety tab).
- **Task standing precedence:** At risk (unsettled impact) > Accepted (you accepted it unverified) > Outdated (memory) > Verified (Reviewer approved and memory Verified) > Completed. Accepted and At risk tasks are never counted as verified.
- **Cost:** a corrective / re-check task's cost is moved to the task(s) it fixed or re-checked (split equally, followed to the end if that task was itself fixed later): the rows add up to the sum of every task's cost. *Per verified task* = task spend / verified tasks (also given with the overhead); unverified spend and unpriced runs are shown.
- **Iteration:** 1 + the number of approved (Fixing / Verified / Accepted) changes.
- **Not built (kept simple):** the line charts; per-iteration cost history; a separate route; any polling.
