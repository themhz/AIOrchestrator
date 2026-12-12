# AI Orchestrator

A local, visual orchestrator for [OpenAI Codex CLI](https://github.com/openai/codex) agents. You describe what to build, draw a
workflow of agents on a canvas (Architect → Developer → Reviewer, with conditions and loops), and run it. Every agent is a real
`codex exec` run on your machine, under your ChatGPT login, with a strict, verified security configuration.

Nothing leaves your machine except what Codex itself sends: the app has no database, no cloud service and no telemetry of its own.

> **Platform:** Windows only for now (Codex is started through `cmd.exe`). Tested on Windows 11.

---

## Screenshots

**A finished run.** Requirements → Architect → Loop → Developer → Reviewer → IF. The reviewer approved on the second iteration;
every agent shows its status, session, tokens, time, model and estimated cost.

![A finished workflow run](docs/screenshots/workflow-run.png)

**Continue Loop.** The loop used all of its iterations without approval. *Continue Loop* adds more and goes on from the last
Reviewer feedback; the Architect and everything completed are not repeated.

![The loop reached its maximum: Continue Loop is offered](docs/screenshots/continue-loop.png)

**Execution History.** The same execution after it was continued: one record, with every step, iteration and the cost of all runs.

![Execution history of a continued loop](docs/screenshots/execution-history.png)

> The screenshots were taken with a **fake Codex** (no AI requests were made), so the agents' answers are canned text.

---

## Features

### Visual workflow canvas
- **Requirements** node (the task, up to 50,000 characters), **Agent** nodes, **IF / ELSE** nodes and one **Loop** node.
- Drag nodes by their header, draw connections from an output port to an input port, add waypoints to a connection with a double-click.
  Connections that run backward are routed around the nodes automatically.
- **Flip** and **Rotate** buttons on every agent: the input/output ports can be on the left, top, right or bottom of the box
  (saved with the workflow).

### Agents
- A name and instructions, and per agent:
  - **MCP permissions**: which MCP servers and which tools it may use (everything is disabled by default).
  - **Shared workflow memory**: read and/or write a key/value memory shared by the agents of one run.
  - **Agent Memory**: an individual persistent memory, kept per workflow and per agent across runs.
  - **Sandbox**: `read-only` (default) or `workspace-write` (only inside the Project Workspace).
  - **Model and reasoning effort**: discovered from Codex itself (`model/list`), or *Default*.
  - **Reuse session**: later runs of the agent (loop iterations) resume its own Codex session.

### Execution
- Sequential or **parallel** branches (at most 3 agents at once); an agent with several inputs waits for all of them.
- **IF / ELSE** on a field of the previous agent's JSON output (`equals` / `not equals`); only the chosen branch is followed.
- **Loop**: repeat the nodes after it (1–10 iterations), typically Developer → Reviewer → IF approved.
- **Live agent activity**: while an agent runs, its node shows what Codex is doing right now ("Running command: dotnet build") with the
  elapsed time, and an expandable, scrollable list of everything Codex reported: agent messages, commands, file changes, plan updates,
  web searches and MCP tool calls. Only events that were really observed are shown, in real time, and the list follows the newest event
  until you scroll up to read. The **last 5 events** are always visible on the node, one line each, without opening anything. It works for loops (each iteration starts a fresh list), parallel branches (each agent has its own),
  resumed sessions, failures and Stop (what was running is shown as cancelled). The existing MCP *Activity* panel is unchanged.
- **Pause / Resume** (running agents finish, nothing new starts) and **Stop** (only the Codex processes this app started are killed).
- **Retry**: after a failure, re-run only the failed agents and continue; completed agents never run again.
- **Continue Loop**: when a loop reaches its maximum iterations without approval, add more iterations (1–10 at a time, at most 50 per
  execution) and carry on from the last Reviewer feedback. The nodes before the Loop are not re-run, and sessions, memory, outputs,
  iteration counters, usage and the history record are all preserved.
- **Project Workspace**: one local folder in which every agent runs; only `workspace-write` agents may change files, and only there.
- **Runs live on the server, not in the browser**: closing the tab or the browser, refreshing, or losing the connection never stops a run (a
  workflow Run / Retry / Continue Loop, *Generate tasks*, *Run tasks* or a project). A page opened again - or a second tab - shows the run in
  progress at once, with its live activity, budget and *Pause / Resume / Stop*, which act on that very run. A workflow runs at most once at a
  time per Project Workspace: a second start (from any tab) starts nothing and shows the run in progress. (Stopping the application itself
  still ends its runs: see *Restarts*.)

### Task Board
- **Task Board** (button in the workflow bar): a board of the planned work of the saved workflow in its Project Workspace, with the
  columns *Pending*, *In Progress*, *In Review*, *Completed* and *Blocked*.
- A task has a stable id (`task-1`, `task-2`, ... never reused after a deletion), a title, a description, a priority
  (Low / Medium / High / Critical), acceptance criteria, dependencies on other tasks and an optional assigned agent.
- Create, edit, assign, move (change the status) and delete tasks by hand. **Circular dependencies are refused** (the chain is
  shown), and a deleted task is removed from the dependencies of the others.
- Tasks are saved at once and survive restarts. Each **saved workflow + Project Workspace** has its own board; the files are in the
  application's own data folder (`%LOCALAPPDATA%\AIOrchestrator\tasks`), **never inside the workspace** the agents can write to.
- **Project Manager agent** (*Generate tasks*): a built-in agent (read-only, no MCP servers, no memory) turns the Requirements and the
  plan of the Architect into tasks with priorities, dependencies, acceptance criteria and an assigned agent (by its stable id). What it
  answers is untrusted: the whole plan is validated first (known agents, no task for the reviewer, valid priorities, dependencies that
  exist, no circles, limits) and applied **all or nothing**; a task that already exists (same title) is skipped, never duplicated. It can
  only add tasks.
- **Run tasks**: pick a **reviewer** agent and press *Run tasks*. A task is started only when everything it depends on is Completed
  (ready tasks: started work first, then priority, then id; one at a time). Its agent gets the task as context: the Requirements, the
  acceptance criteria, the results of the tasks it depends on and, after a rejection, the reviewer's feedback. The status moves by itself:
  *In Progress* while the agent works, *In Review* when it finishes, *Completed* when the reviewer approves. If the reviewer rejects, the
  task goes back to its agent with the feedback; after a limit of rejections (1–5, default 3) it is **Blocked** instead. A failing agent
  blocks its task and stops the run. Stop puts the running task back where it was. At most 100 agent runs per click, and nothing starts
  by itself: every run is a click.
- **Git worktree isolation** (optional, off by default; needs a Project Workspace that is the root of a Git repository). Every task
  works in its own **worktree and branch** (`aio/<workflow>/task-N`, in a folder next to the workspace), so up to **3 independent
  tasks run at once**. Each task is implemented, committed by the orchestrator and **reviewed inside its own worktree**; approved work is
  merged, **one task at a time**, into a dedicated **integration branch** (`aio/<workflow>/integration`, with its own worktree), and a
  task is **Completed only after that merge succeeded**. A task starts only when everything it depends on is integrated, so it begins
  from their work. A merge conflict is aborted cleanly and **Blocks only that task**, whose worktree and branch are kept untouched. The
  board shows each task's branch, worktree and integration status. It never merges into your own branch (except the one merge a person approves at the end of an autonomous project), never pushes, never deletes
  uncommitted work (a finished task's worktree can be removed on request with the plain `git worktree remove`, which refuses when
  anything is uncommitted), every worktree is checked again before every agent run and before every Git operation on it, and **Git hooks are disabled** for all Git commands
  the orchestrator runs. Git never starts a program the repository controls (see *Security*). Sequential execution in the workspace stays available (the default).
- Every agent run is an ordinary one (same sandbox, MCP isolation, workspace and security verification); the sessions of agents with
  *Reuse session*, the token usage and the Execution History steps (with the task and its role) go on across the runs of one execution.

### Autonomous development team (Start Project)
- **Project** (button in the workflow bar): choose an **Architect**, one or more **Developers** and a **Reviewer** from the agents of the workflow, then press
  **Start Project**. It needs a saved workflow, Requirements and a Project Workspace, and a board without open tasks (finish or delete them first), so that
  exactly the plan you approve is what runs.
- **Mode**: **Waterfall** (the default for a new project) or **Parallel**.
  - **Waterfall** - one task at a time, in the plan's order (priority does not reorder it), written **directly in the Project Workspace**: no Git is needed
    and none is used. Every task is implemented, then reviewed and tested by the Reviewer; a rejected task goes back to its Developer with the feedback, and a
    task that reaches the rejection limit **stops the project** (Needs attention), so that no later task builds on rejected work. The final review reads the
    folder (read-only); if it finds problems the project needs attention - a waterfall adds no tasks after the approval. There is no merge step at the end.
  - **Parallel** - as described below: Git worktrees, an integration branch and your approval of the merge (the workspace must be a Git repository on a branch).
- **Plan approval** (both modes): after the Architect's plan has been turned into tasks the project **stops and waits for you**. The panel shows the plan and the
  proposed tasks (title, priority, Developer, dependencies, acceptance criteria); the Task Board only says that a plan waits - nothing is in the backlog yet and
  no Developer has started. **Approve plan** puts the tasks in Pending and starts the work; **Reject…** sends the plan back to the Architect with your feedback
  (it gets the rejected plan too) and a new proposal replaces the old one - at most 3 times, the 4th rejection ends as Needs attention. The corrections a
  Parallel final review asks for wait for your approval too (rejecting them ends as Needs attention). A plan waiting for approval survives a restart.
- **Project memory** (both modes): the app keeps one record per project in its own data folder (never in the workspace, never written by an agent).
  The **Blueprint** is versioned: every change is a numbered revision that is never rewritten. The requirements are read from the Requirements text,
  one per bullet, paragraph or heading, and keep stable IDs (R1, R2 …) across reordering and clear edits; an edit that could match more than one
  requirement, or shares only boilerplate words, gets a new ID instead of a guessed one. Extracted requirements are *Assumed* until they are
  confirmed, and the original text is kept with each revision. The Architect's components, interfaces, data model, decisions and
  constraints become blueprint items too: *Proposed* with its plan, *Approved* when you approve the plan, removed when it is rejected. The
  **memory** records what the board shows: the whole plan (Proposed, then Approved once you approve it, Outdated when it is rejected or
  replaced), completed tasks, blocked tasks, final-review problems (Assumed: an agent's claim) and the project's completion. Nothing in it is
  ever cut. An approval is never a verification: only what the app observes itself (completed and blocked tasks, the completion) is *Verified*;
  a hand-edited memory file is redacted again, its other "Verified" claims are read as Assumed and an "Approved" item without your approval
  as Proposed. The memory is saved with every save of the board, and no phase starts before it is saved: if it cannot be written
  (a full disk, a locked file) the project stops before its next step and Continue picks it up. The Project panel shows both under **Blueprint
  and memory** (read-only, also while the project runs). A damaged memory file is never overwritten: the project waits until it is fixed or
  deleted. The Architect, the Project Manager and the final review read the Requirements as written, each marked with its ID ([R1] …);
  the memory itself is never sent to an agent.
- **Agent contracts** (both modes): the Architect, the Project Manager, every Developer and the Reviewer answer with a JSON contract that the
  app validates strictly. Codex gets its schema (`--output-schema`); without a usable schema file the prompt carries a compact template
  and the validation is just as strict. The Architect's contract (components, interfaces, data model, decisions, constraints, build and test
  commands) is the plan you approve. The Project Manager must cover every mandatory requirement (R1, R2 …) with a task or defer it with a
  reason, shown under the plan with its text (so are the optional requirements no task covers); a component that names a requirement
  covers nothing by itself. Acceptance criteria and required tests keep
  stable IDs (AC1 …, T1 …). A Developer reports *done* or *blocked*; the Reviewer reports every criterion and every required test. A task
  completes only on a valid, consistent approval - every criterion met, every required test passed and none observed failing - also in
  Economy mode. The commands the app saw Codex run, with their exit codes, are kept as the task's evidence, apart from what the agents
  report: the card shows each test as "passed (observed: exit 0)" or "(reported only)", never a report as an observation, and the
  Reviewer is told not to run again a required test the app saw pass in the round. A command counts for a test only when it runs it and
  its exit code is the test's (`echo npm test`, `npm test || true`, `npm test | tee log` and `npm test:unit` do not count for `npm test`).
  In the project memory only a task the Reviewer approved is a Verified completion; one completed by hand or with its review left to
  the final review is Assumed and says so. An answer that does not match gets ONE correction run with all the errors (for a Developer a read-only reformat of its
  whole answer that may invent nothing and does no work); after that the step fails clearly: a contradictory approval sends the task back,
  an invalid one blocks it. Manual task runs (Run tasks) are unchanged.
- **Length limits of an answer** are part of its JSON schema and of the instructions of the run, so the agent knows them before it
  answers. When an answer is refused only because some texts are too long, nothing is run again as a whole: the app divides what it can
  without losing a word (a long evidence into several entries, a list of issue ids into one entry each), and otherwise ONE short
  read-only run rewrites those texts alone, keeping every reference, verdict and finding. A project that had already stopped for this at
  the final review shows **Preview final review recovery** under its status in the Project panel (Waterfall with verification commands):
  it uses the stored answer, and the stored passing build, test and browser results, as long as the code and the requirements are the
  ones the review saw. Nothing is built, tested or reviewed again, a checkpoint is taken first, and findings that an earlier attempt of
  the same review reported are kept.
- **Context Builder** (project runs): a Developer's and the Reviewer's prompts no longer carry an excerpt of the whole Requirements and the
  dependencies' free-text results. Deterministic C# (no AI call) builds them from the *approved* blueprint and the project memory, each line
  by its ID: the task's requirements, every security or global constraint, the decisions, components and interfaces that concern it, its
  dependencies' reports (direct and indirect; never their raw output) and the known issues that concern it. Every memory line carries its
  status ("reported by its Developer", "Assumed", "its files changed since its review"): nothing assumed or outdated reads as verified. The
  **context budget** (estimated tokens; set it next to the profile, or leave it empty for the profile's 1,500 / 3,000 / 6,000) caps the whole
  prompt: lower-priority items shrink to their ID line first. Requirements, constraints, acceptance criteria, required tests and feedback
  are never cut: a task whose essentials do not fit is blocked with the reason before any run. A completed task's open issues and
  limitations become Assumed knowledge, and a verified completion keeps its files' hashes: when one of those files changes it becomes
  Outdated. The panel shows the cost **per verified task**: the app's estimate of the prompt tokens it sent, apart from the tokens Codex
  reported (input, cached, output), retries included.
- **Checkpoints, restore and test evidence** (Waterfall projects; Parallel records only): the app takes a **checkpoint** before the first task and after every
  approved task - the files (in a shadow Git repository kept in the app's data, never in your project and never touching your own `.git`; a plain file snapshot
  when Git is not installed), the board and the project memory. Secrets, credentials, personal and temporary files, dependency folders and build output (`.env`,
  `*.pem`, `node_modules`, `bin`, `obj`, ...) are **never** captured, restored over or deleted; you can only add exclude patterns. The newest **20**
  checkpoints are kept (configurable). When one cannot be taken the task stays completed, the board is saved and the project pauses before the next task.
  **Restore** (Project panel) needs you to type the checkpoint id, saves the current state first, and puts the files, board and memory back; **Undo** returns to
  it. Files changed outside the app since the last checkpoint are listed and are never overwritten without a **second** confirmation; the same check runs when
  the project continues and before each task (the memory about those files becomes Outdated and you are told). A passed test is **reused** by the Reviewer only
  while its files, dependency manifests, configuration and tool executables (SHA-256) are unchanged; if that cannot be established it is run again. A task that
  fails the same way again with no criterion newly met and no meaningful file change is blocked with the reason (2 rounds by default, configurable). No AI calls.
- **Approval modes, Project Chat and interventions**: the project has one **approval mode**, switchable at any time (it counts from the next gate):
  *Supervised* (today's behaviour: you approve the plan), *Manual* (you also **accept** every task the Reviewer approved, or send it back with
  feedback, which counts as a round and reaches the Developer) and *Autonomous* (a validated plan is approved by the app, recorded as the app's approval,
  and the project goes on after every successful review). In every mode the merge into your branch, an architecture change, a push, a deployment and
  anything outside the project stay yours, and the budget and round limits apply.
  **Steer the project**: requests are accepted at any time and applied at the earliest safe boundary (between agent runs; at once when nothing runs;
  a running agent is never interrupted): an instruction for a task (it reaches the next prompt of the Developer and the Reviewer), a priority,
  a requirement added, changed or withdrawn (a blueprint revision by you; a change made after the screen was shown is refused, never merged; completed
  work is kept and only its memory becomes Outdated), a note or an Outdated mark in the project memory, and an **architecture change** (the Architect plans it
  against the approved architecture, you see the diff and approve it in every mode; completed tasks stay). **Project Chat** answers common questions
  (progress, what runs now, what is next or blocked or waits for you, a task, a requirement, decisions, cost, checkpoints, changes) from the stored data with
  **no AI call**; for anything else, *Ask with AI* is one read-only run of the Reviewer's model with only the stored data that concerns the question, no tools
  and no changes. The chat history (last 200 messages, redacted) is kept with the project and never sent to an agent on its own. A task whose plan or reported commands name an external action (a Git push, a deployment, publishing, a network or system change) does not
  start, or is blocked, until you **authorize that action for that task** (not inherited, not widening any sandbox); the app itself never pushes or deploys.
- **Bug reports and change requests** (during or after the project, in *Steer the project*; as many cycles as you like, the project is never restarted): you only
  **describe what you want in your own words** (up to 12,000 characters, with a live counter). No internal id is ever needed: you may pick the features and requirements
  it concerns **by name** (searchable, several at once; the ones your words point at are suggested while you type), or leave that to the app. It uses, in this order, your
  choice; what the text names exactly; the words of the features, their components and the work that built them (no AI call); and only when none of these is enough,
  **one focused AI analysis** that sees your description and the feature names, nothing else (inside the usage budget). *Show what will change* then gives the impact in
  words **before any work starts**: the features and parts affected, the completed work that will be changed, what is checked again, what becomes out of date, and the
  implementation tasks with their acceptance criteria. **Nothing runs until you press *Confirm and start*** (in Autonomous mode too); you can first correct what it
  concerns and analyse again, also for a request that is still waiting for your choice. The corrective tasks carry over the touched tasks' requirements, components,
  files and required tests as the regression. A request that is already confirmed is not re-analysed: cancel it and send it again. Ids stay under *Technical details*.
  Confirming a *change request* that rewrites a requirement records a **versioned blueprint revision** (refused if the blueprint moved on since you looked); only the
  touched tasks' memory becomes Outdated and only their evidence invalid. After the fix, what it **really changed** decides the dependents: a file they own, or an
  interface, database, configuration or dependency file, makes them **re-checked** (a tests-only task, at most two rounds); otherwise they are **Cleared**; when the fix
  reports no changed files the dependents stay At risk and you decide. A touched task is **Verified again only after** the corrective task passed the Reviewer and its
  copy of that task's required tests passed. The project returns to Completed **only when nothing is unverified** (no dependent still At risk, every touched task verified again); otherwise it stops with Needs attention and names them, and you re-check them or accept the change without full re-verification (recorded as Accepted, never Verified); the **final review is repeated only** for a significant cross-component change
  (interface, database or dependency files, or several components) or when you ask. Unaffected tasks keep their state, memory, evidence and checkpoints. A Parallel
  project already merged into your branch is not reopened.
- **Live Dashboard** (*Autonomous project* -> **Dashboard**): one full-screen, interactive view of the whole project, built only from data the app already stores - **no AI
  call**, ever, for opening, refreshing or clicking anything. The **lifecycle ring** (Requirements, Architecture, Plan, Execute, Verify, Change) has the **Project Blueprint
  permanently at its centre** (its revision and requirement count) and highlights the *actual* active stage (it pulses; a stage that needs you turns amber; a change cycle
  leaves the Change stage as an open cycle). Click any stage, task, agent, memory entry or the Blueprint to inspect what was stored about it. Finished work is told apart in
  words, icons and colour: **Completed** (done, not verified), **Verified** (Reviewer approved *and* memory Verified), **Accepted** (you accepted a change without full
  re-verification), **Outdated** and **At risk**. Tabs: the task dependency graph (with filters), the Blueprint and its revisions, the memory, the changes, checkpoints and
  evidence (with the existing Restore and its confirmation) and the cost. **Cost** counts every credit once: a corrective or re-check task's cost belongs to the task it
  fixed; the architect / plan / final-review phases are the overhead; **cost per verified task** is all task spend, rework included, divided by the verified tasks; runs that
  could not be priced are shown as unpriced, never as zero. The Project Chat, the request form (Bug / Change / ...) and the run controls are docked in the dashboard.
- **The report at the top of the dashboard** says in plain words why execution stopped, whether the application can be used, what is unfinished, what to do next and what
  is left of the repair limits and budget. Below it: every **open problem** (feature, what it should do, what goes wrong, the consequence, the correction, how it is
  checked, whether it blocks delivery) and the **features by area**, each *Implemented and verified*, *Implemented, not verified*, *Being corrected*, *Failed* or *Not
  implemented*, with the reason. A feature is a requirement that describes the application (features, tasks and problems are counted apart); missing verification is never
  called a defect; ids, commands and agent text are kept under *Technical details*.
- **Buttons with an arrow** next to warnings, blockers and questions open the panel, unfold the section and mark the exact field or task. They only take you there: nothing
  is saved, authorized or run by them.
- **Verification by the app itself** (Waterfall; off until you save the commands): you authorize the exact **build and test commands** of the project, and before the final
  review the app runs them in Codex's command sandbox (writes only inside the project, outgoing connections refused; a sandbox that cannot show the refusal runs
  nothing), then runs every browser check of the project. No agent is involved. A command that fails is a defect of the application; a missing tool or a sandbox that
  cannot be confirmed is a failure of the environment and says nothing about the application. A result holds only for the code it ran on.
- **Issue list and automatic repair** (Waterfall; off until you save the settings): every problem found by the final review, a command or a browser check is **one issue**,
  closed only on evidence (its own check passes, a reviewer names it and shows what was seen, or you decide) - never because a later review does not mention it.
  Saving the repair settings **is your authorization**, in rounds (3 proposed, at most 10) and estimated credits (120 proposed): the app then plans corrective tasks for
  the open issues, runs them, verifies and reviews again, until the project is complete or you are needed (a limit is reached, a round makes no progress, or a decision
  is yours). A project that stopped before the app kept this list can be **recovered**: a preview first, nothing is reset, no agent runs. When you have dismissed every
  finding of the last final review and the code has not changed, **Continue** completes the project without another review.
  A repair is planned by deterministic code and checked before any task exists, with the same rules as the task board (no AI call): issues that share files stay in one
  task while their files fit the limit of 10 per task, an issue with more files is split into parts that run one after the other (the last part carries the criterion of
  the whole issue), a round has at most 10 tasks (what does not fit stays open for the next round and is not counted as an attempt), and a plan that still cannot be built
  stops the project as **Stopped: the repair could not be planned** with the real reason, never as "another repair would not help". What a round resolved is what the issue
  list says now, so a fix confirmed by a later final review counts for its round and does not make the guard think two rounds achieved nothing.
- **Browser testing** (Waterfall, per project): a Developer *asks* for a check by writing `.aio/browser/task-N.json`; the app validates it as untrusted data, starts your
  application with the command **you** configured and drives headless Chromium at desktop, tablet and mobile widths, only on the addresses you authorized. It reports
  failed steps, console and page errors, failed requests, horizontal overflow, broken images and screenshots. A failed check goes back to the Developer; a broken test
  environment does not. Chromium is downloaded only when you press **Install browser** (about 150 MB, into the app's own folder).
- **Live progress of the app's own work** (verification, browser checks, recovery, repair): the stages, the command that runs, how long it has been running, its output as
  it arrives (redacted, the last 1000 lines) with **Copy logs**; a command that is silent for a minute is flagged. It keeps running when you close the page.
- **Notifications**: when a project fails, is blocked, waits for you or pauses because of the budget, the app shows a **Windows notification** and, if you enter an
  [ntfy](https://ntfy.sh) topic, sends it to your phone. The phone alert is off until then: it is the only thing the app itself sends off this computer, and the topic works
  like a password.
- Parallel mode: one driver, five phases, built from the components above (no second execution engine): the **Architect** writes the plan (read-only) -> the **Project Manager**
  turns Requirements + plan into validated tasks for the chosen Developers -> the tasks run in **parallel Git worktrees** with reviews, correction cycles and
  merges into the integration branch -> the Reviewer does a **final read-only review** of the *integrated* application against the original Requirements ->
  **Completed**. The Architect and the final review always run read-only, whatever the sandbox of their nodes.
- Limits against runaway work: a task is sent back at most as often as the board allows (1-5, default 3); the final review can send the project back for
  corrections at most **2 times** (then it *Needs attention*); one run never starts more than 100 agent runs; a plan that is asked for again only adds
  tasks that do not exist yet; a project that is running, stopped or finished cannot be started a second time.
- The panel shows the status, the phase tracker, the task progress, the live activity, usage and estimated cost, and the budget. **Pause, Resume, Stop and the budget
  work in every phase** (also between phases); **Retry / Continue** goes on from where it stopped or failed without repeating what is done (the Architect's plan,
  the planning, completed tasks). One Execution History record holds all phases.
- The project is marked **Completed only after every task is done and the final review succeeded**. Then the work waits on the integration branch for your
  **explicit approval**: the panel previews what would be merged - the exact commit, the changed files and the **full diff**, with **security-sensitive files**
  (CI pipelines, Git configuration and hooks, build and package files, scripts and programs, editor tasks, Codex/agent instructions, files that may hold
  secrets) listed first with the reason; when there are any, you must tick that you read them. Only then does it merge **exactly the reviewed commit** into the
  branch the project started on (a merge commit, hooks off): if the integration branch changed after the preview, nothing is merged. It is refused if your
  workspace has uncommitted changes or is on another branch, a conflict is aborted and changes nothing, and **nothing is ever pushed**. Manual workflows and the Task Board stay exactly as they were.
- **Restarts**: a project's execution is saved while it runs (its history record, the agent runs in progress, tokens, estimated costs, the
  budget limit and what it counted). If the application stops in the middle, the project shows as *Stopped*; opening it restores the SAME
  execution and history record, its usage, costs and budget limit, and *Retry / Continue* goes on without repeating completed work or counting
  anything twice. A run that was interrupted has **unknown** usage (never counted as zero): with a budget on, scheduling pauses until you
  turn the budget off. Codex sessions are not resumed after a restart.
- **Execution profiles (token economy)**: *Economy*, *Balanced* (default) or *Quality*, chosen in the Project panel. A profile decides how much each run
  is given and with which reasoning effort, never what is checked:
  - **Reasoning effort** low for simple work, higher only where it is needed (complex tasks, the Architect, the final review), one step more for each
    correction. It is chosen among the efforts Codex offers for the **model set on the agent** (Agent Settings); an agent on *Default* keeps Codex's own
    configuration. The Project Manager rates every task *simple*, *normal* or *complex*.
  - **Focused prompts**: only the parts of the requirements that concern the task, short summaries of the tasks it depends on and of a previous attempt; the
    acceptance criteria and the reviewer's feedback are always complete. Short reports and a concise Architect plan are asked for.
  - **No redundant reviews**: the Project Manager does not create review-only tasks in a project (tasks that write or run tests are kept); in Economy a
    simple task is checked by the final review, which then gets its acceptance criteria, instead of a review of its own.
  - **Tokens and estimated cost** per phase (Architect, Project Manager, implementation, task reviews, final review) and per task, in the Project panel
    and on the Task Board cards. Manual workflows and manual Task Board runs are unchanged.
### Workflows, history and usage
- **Save / Load / Delete** workflows as validated, versioned JSON files.
- **Execution History**: every run is saved locally (what each agent was given and answered, timing, loop iterations, IF decisions,
  MCP call *metadata* and the live activity of every agent run). Credentials are redacted; tool arguments and results are never stored.
- **Usage**: tokens and time per agent and per workflow, and an **estimated** cost from the official Codex price list
  (an estimate only, never an actual charge).
- **Usage Budget**: an optional budget, in credits, for one execution (empty = none), saved with the workflow and shown with a progress
  bar: credits consumed, credits remaining and the estimated USD-equivalent. It covers regular workflows, loops, parallel branches, the
  Project Manager's planning and the task execution. When the budget is reached the execution **pauses itself**: the agents that are running
  finish, nothing new starts. Raise the budget (also while it waits) and press *Resume*: nothing that completed is repeated, and the cost
  keeps adding up across Retry, Continue Loop and the runs of the tasks. While a budget is on and the cost of a finished run cannot be
  estimated (unknown model or price, no token usage) scheduling pauses too, until the budget is turned off. **It is an estimate**
  (reported tokens x the public price list, not your subscription charge), and agents that are already running, or started together, can
  exceed it. The budget and what the execution used are kept in the Execution History.
- **Usage Limits**: your subscription limits and reset times, read from the official `codex app-server` interface.
- **MCP Servers**: list, add (by URL) and remove the MCP servers of the Codex configuration, and inspect their tools
  (`tools/list` only: no tool is ever called by this app).

### Security (every agent run)
- `approval_policy=never`, hooks off, and **no** `danger-full-access` or approval-bypass flags: those are deliberately unsupported.
- **No internet for agents**: a read-only agent runs in Codex's read-only sandbox; a workspace-write agent gets `network_access=false`.
  **Web search is disabled** for every run (a search, or the pages it fetches, could carry data out). In the tested configuration (see
  *Security: what is NOT guaranteed*) external internet access was blocked, but **loopback (`127.0.0.1` / `localhost`) stays reachable**.
- The commands an agent runs get **no environment variables whose names contain KEY, SECRET or TOKEN** (Codex's default exclusions, forced on).
- **Codex's Windows sandbox must be set up** (`windows.sandbox` = `elevated` or `unelevated` in your Codex `config.toml`): without it Codex
  cannot enforce read-only / workspace-write on Windows, so agents do not run. The browser and computer-use tools must be off, and a trusted project
  may not set `notify`, `apps`, `browser_use` or `computer_use`.
- ChatGPT login only: `OPENAI_API_KEY` and `CODEX_API_KEY` are removed from the environment of every Codex process.
- MCP servers an agent may not use (user-level and project-level) are disabled for that run only; the shared Codex configuration is
  never modified by a run. MCP servers run **outside** the sandbox (with your rights and network access): Agent Settings warns that an agent
  could pass what it read to a permitted tool, so permit only the tools an agent needs.
- The effective configuration is read back from Codex (`config/read`) and **verified before every run**, including retries and
  continued loops. If it cannot be verified, the agent does not run.
- **One redaction everywhere**: the history, the live activity, agent memory, the Task Board and the project (plans, results, feedback,
  notes, messages) all replace the same credentials (private keys, JWTs, GitHub / GitLab / AWS / Google / Slack / npm tokens, bearer and
  authorization headers, `sk-` keys, URL passwords, `--token` options and `password: …`-style assignments).
- Live activity shows the command *lines* and messages Codex reports, redacted and cut in length; at most 200 events are kept per agent run. The **output** of commands, the text of the model's reasoning
  and the arguments and results of tool calls are never read, shown or stored.
- Workflow files, history files and memory are validated as untrusted input.
- **A Project Workspace can never be** (or contain, or lie inside) a folder with credentials or one that runs code by itself: `.ssh`, `.aws`, `.azure`,
  `.kube`, `.gnupg`, `.docker`, `.config`, `.codex`, your roaming application data (with the Windows Startup folder), your local application data
  (except its Temp folder), the PowerShell profile folders, the Windows and Program Files folders, and this app's own data and program folders.
- **Every process the app starts ends with it**: at start the app puts itself into a Windows **Job Object** (kill on close), so Codex, Git, MCP
  servers it queries and the agents' commands end when the app ends - also when it crashes or is killed. If the job cannot be set up, the app does not start.

### Security (the orchestrator's own Git commands)
Agents write files in their worktree (and, in sequential mode, in the Project Workspace), so nothing there may decide what Git starts:
- The Git metadata is located from trusted places only, by reading files: the workspace's own `.git` folder and, for a worktree, its registration in
  `.git\worktrees`. A worktree's `.git` file is only compared with that registration (a changed one refuses everything), never followed; links and a
  `commondir` that leads elsewhere are refused. Git is always started with `--git-dir` / `--work-tree`, from an absolute path, without any `GIT_*`
  variable of the app, with hooks, fsmonitor, signing, editors, pagers, submodule recursion, automatic maintenance and every transport switched off.
- While Git runs, the repository's config and the worktree's registration and `.git` file are held open read-only: nobody can change them between the
  check and the use.
- If the repository's **own** configuration (`.git/config`, not your global one) defines a program Git could start - a filter, textconv, diff or merge
  driver, an external diff, an `include`, a Git LFS transfer program - the orchestrator runs no Git there and says why. Git LFS and other filters
  installed in your **global** configuration keep working. Diffs never use external diff or textconv.
- Anything that cannot be verified is refused: the task is Blocked (or the project step fails) with the reason; nothing was run.

### Security (who may use the app)
- It listens on **this computer only** (loopback): another address in `--urls`, `ASPNETCORE_URLS`, the Kestrel configuration or `HTTP_PORTS` stops it
  before it starts, and the addresses it really bound are checked again.
- Every request must come from a loopback address, name the app in its `Host` header (`localhost`, `127.0.0.1` or `[::1]` with its own port) and,
  when the browser says where it comes from (`Origin`, `Sec-Fetch-Site`), come from the app's own page. This defeats **DNS rebinding** and
  cross-site requests, also on the Blazor / SignalR WebSocket.
- **Sign-in**: every page, file and the Blazor connection needs a session cookie (HttpOnly, SameSite=Strict). When the app starts it opens your
  default browser at its **sign-in link** (`http://localhost:<port>/auth#<token>`). The token is random and new at every start, kept in memory only,
  and **works once**: the first sign-in uses it up, so the link is worthless wherever it was seen afterwards. It sits in the link's *fragment*, which
  browsers never send to a server, so it never appears in a request or a log, and it is **never written to a file** (agents can read files on this
  computer). That browser stays signed in while the app runs, also after it is closed; to use another browser, restart the app.

---

## Built with

| | |
|---|---|
| Language / framework | **C# on .NET 10**, ASP.NET Core **Blazor Server** (interactive server components) |
| Front end | Razor components, plain CSS and one small vanilla-JS file for the canvas (`wwwroot/canvas.js`: dragging, connectors, waypoints) |
| AI runtime | The **Codex CLI** (`codex exec`, `codex mcp`, `codex app-server`) |
| Storage | Plain local JSON files (no database) |
| Tests | A plain .NET console test project (fake agents) and browser end-to-end tests (Node.js + Chrome DevTools Protocol, fake Codex) |

---

## Install

### Requirements
1. **Windows** 10/11.
2. **[.NET 10 SDK](https://dotnet.microsoft.com/download)** (`dotnet --version` should print `10.x`).
3. **[Node.js](https://nodejs.org/)** (needed to install the Codex CLI).
4. The **Codex CLI**, logged in with your **ChatGPT account** (an API key is not used and not accepted):
   ```powershell
   npm i -g @openai/codex
   codex login
   codex login status      # must say: Logged in using ChatGPT
   ```

### Run
```powershell
git clone <your-repository-url>
cd AIOrchestrator
dotnet run
```
The app opens your default browser at its sign-in link and you are in (see *Security (who may use the app)*). That browser stays signed in while the
app runs (<http://localhost:5199> again works there); another browser shows *Sign-in required* - restart the app to get a new link.
For a Release run:
```powershell
dotnet run -c Release
```
To use another address on this computer: `dotnet run --urls http://localhost:6000`. Set `AIORCHESTRATOR_NO_BROWSER=1` to not open a browser.

### Quick start
1. Type what to build in the **Requirements** box.
2. Click **+ Add Agent** and give it a name and instructions (e.g. *Architect*, *Developer*, *Reviewer*).
3. Connect **Requirements → agent → agent …** by dragging from an output port (●) to an input port.
4. Optional: **+ Add Loop** and **+ Add IF** for a review loop. Have the Reviewer answer with JSON such as
   `{"approved": true}` and set the IF to `approved equals true`; connect its *False* output back to the Loop.
5. Press **Run**. Use **Save As** to keep the workflow.

---

## Configuration

Data is kept under `%LOCALAPPDATA%\AIOrchestrator\`. Each folder can be moved with an environment variable:

| Variable | Default | What it holds |
|---|---|---|
| `AIORCHESTRATOR_WORKFLOWS` | `%LOCALAPPDATA%\AIOrchestrator\workflows` | saved workflows |
| `AIORCHESTRATOR_HISTORY` | `%LOCALAPPDATA%\AIOrchestrator\history` | execution history |
| `AIORCHESTRATOR_AGENTMEMORY` | `%LOCALAPPDATA%\AIOrchestrator\agent-memory` | persistent agent memories |
| `AIORCHESTRATOR_TASKS` | `%LOCALAPPDATA%\AIOrchestrator\tasks` | Task Board data (one folder per workflow) |
| `AIORCHESTRATOR_ALERTS` | `%LOCALAPPDATA%\AIOrchestrator\alerts.json` | notification settings |
| `AIORCHESTRATOR_BROWSERS` | `%LOCALAPPDATA%\AIOrchestrator\browsers` | the Chromium used for browser testing |
| `AIORCHESTRATOR_NO_BROWSER` | (not set) | `1`: do not open the browser at start (then only a launcher with its own token can sign in) |
| `AIORCHESTRATOR_ACCESS_TOKEN` | (random) | for launchers only (the test runners): the sign-in token to use, 32-256 letters, digits, `-` or `_`; removed from the app's environment at once and never printed |

The listening address is set in [`Properties/launchSettings.json`](Properties/launchSettings.json) (default `http://localhost:5199`)
or with `--urls`. Only loopback addresses are accepted, and only the browser that opened the sign-in link can use the app.

---

## Project layout

```
AIOrchestrator.csproj        the web app
Program.cs                   host setup

Components/Pages/Home.*      the single page: canvas, run/retry/continue, history, memory, MCP, usage (partial classes); Home.LiveRun.cs keeps runs
                             independent of the browser (shared run state, the registry of runs in progress)
Components/Dashboard/        the components of the Live Dashboard (report, ring, graph, inspector, cost)
Components/History/          the Execution History panel

Codex/                       talking to the Codex CLI: one `codex exec` run with every security check (Agent.cs), its event stream and live
                             activity, models, limits, prices, the command sandbox, MCP servers
Execution/                   running a workflow graph (parallel branches, IF, Loop, pause/stop, retry), the usage budget, workflow files,
                             execution history, shared and agent memory
Tasks/                       the Task Board, the Project Manager agent and the task runner, agent contracts, Git worktree isolation (the guarded
                             Git command runner)
Projects/                    the autonomous team (ProjectDirector.cs), project memory and Blueprint, context builder, execution profiles,
                             approval modes, interventions, change requests, Project Chat, notifications
Verification/                the build and test commands the app runs itself, test evidence, browser testing
Repair/                      the issue list, automatic repair and the recovery of older projects
Checkpoints/                 checkpoints, restore, file snapshots and no-progress detection
Reporting/                   what the dashboard shows: the snapshot, the plain-words report, where its buttons lead, live progress
Security/                    who may use the app, workspace rules, credential redaction, the Windows Job Object, atomic saves

wwwroot/                     app.css and canvas.js
tests/unit                   unit tests, one project per area (no Codex, no network, no AI requests)
tests/e2e                    55 browser end-to-end suites, their runners and one diagnostic script (tests/e2e/diagnostics)
tests/fake-codex             the fake Codex CLI the e2e suites run against (no AI requests)
tests/live                   opt-in tests that use the real Codex
docs/screenshots             the images used in this README
LICENSE                      GNU General Public License, version 2
```

---

## Tests

```powershell
dotnet run --project tests/unit/AIOrchestrator.Tests      # unit tests with fake agents: no Codex, no network, no AI requests
dotnet build -c Release                                   # the e2e suites run the Release build
.\tests\e2e\run-e2e.ps1 -Test e2e33                       # ONE browser end-to-end suite (here: Continue Loop)
```
The browser end-to-end suites drive the real page (Microsoft Edge/Chrome over the DevTools Protocol) against a **fake Codex** on
the `PATH`, so they never make AI requests and never touch your workflows or history. A full regression
(`.\tests\e2e\run-all.ps1`) takes about 40–60 minutes: run the suites that touch your change instead. Tests that use the *real*
Codex exist too, but only run if you opt in explicitly. See [`tests/README.md`](tests/README.md) for everything.

---

## Notes and limitations
- Costs are estimates from public prices and the tokens Codex reports. They are not your subscription charges.
- A workflow with a Loop is sequential: parallel branches are not supported inside a loop.
- Only one Loop node per workflow, and an execution never exceeds 50 loop iterations, however often it is continued.
- Retry and Continue Loop only exist for the execution that just ran; stopping a run discards that state, and so does editing the
  workflow or the requirements.
- Git worktree isolation needs Git for Windows on the PATH. The worktrees are made in `<workspace>.aio-worktrees\<workflow>\` next to the
  workspace; they and the `aio/...` branches are never removed automatically. Changes that are not committed in the workspace are not part
  of the worktrees (they start from the last commit), and the workspace must be the main checkout of the repository, not a sub-folder.
- A Task Board belongs to a **saved** workflow and to the Project Workspace saved with it: save the workflow after choosing a workspace,
  otherwise its board is not found again when the workflow is loaded. Deleting a workflow deletes its task boards; "Save As" starts
  an empty board for the new name.
- Adding or removing an MCP server changes the **shared** Codex configuration (all Codex sessions on this machine).
- Only the executions of the Task Board and of projects are saved while they run. An ordinary workflow run (Run, Retry, Continue Loop) is
  saved to the history when it ends: if the application stops in the middle, that run is lost and cannot be retried. Codex sessions are
  not resumed after a restart (the next runs start new ones).
- Execution profiles choose reasoning efforts only for agents that have a model set; their effort table and prompt sizes have not yet been
  tuned against real Codex runs.
- With worktree isolation, an agent that works on two tasks at the same time has one node on the canvas: its live display shows the latest run.

### Security: what is NOT guaranteed
Verified with the real Codex (live test, Codex CLI 0.172, ChatGPT login, Windows sandbox `elevated`, 3 requests): read-only agents changed nothing;
workspace-write agents wrote only inside their workspace / worktree (nothing outside, no escalation, also after `codex exec resume`); they could not
change a worktree's `.git` file or the repository's `.git\config`; no web search tool was offered; cancelling a run ended every process it had started.
What that does NOT cover:
- **Loopback network access remains available.** In every mode - read-only, workspace-write and after a resume - an agent could connect to a
  listener on `127.0.0.1`, although Codex reports `network_access=false`. An agent can therefore reach any service on this computer that listens on
  loopback (local MCP or development servers, databases, this app - which needs its sign-in). A local service that itself has internet access could
  become a way out. The app cannot close this: it is how Codex's Windows sandbox behaves.
- **External internet access was blocked in the tested configuration** (a request to `https://example.com` failed in read-only and in workspace-write
  mode). This is what Codex's command output showed for that configuration (version, `elevated` sandbox); it was not checked against an external
  server of our own, nor with other Codex versions. With the `unelevated` Windows sandbox a direct connection **does** leave the computer (Codex 0.172
  only points tools at a dead proxy): agents are not protected from the internet there. Use `elevated`. The verification commands the app runs itself
  check this in every run and refuse to start when a connection is not rejected; name lookups through Windows' DNS service work even in `elevated`.
- **Filesystem reads are not limited.** Codex's sandbox limits writing only: an agent can read whatever your Windows user can read, inside and outside
  the workspace, credential files included (the live test deliberately did not read any). Without internet or web search it cannot send them out
  itself, but it can put what it read into its answer (stored redacted, shown to you), into a call of a permitted MCP tool (MCP servers run outside
  the sandbox) or to a service on loopback.
- **Sub-agent isolation is unverified.** Codex offers agents tools to start sub-agents (`spawn_agent` and related). Whether a sub-agent always gets the
  same sandbox, network and approval restrictions as the agent that started it has not been tested.
- The sandbox itself is Codex's: the app verifies that Codex reports the settings above as in effect (and that its Windows sandbox is set up), not
  how the operating system enforces them.
- Processes that Codex's Windows sandbox starts through its own service (not as children of this app) are ended by Codex, not by the app's Job Object.
- Until the first sign-in, the sign-in link is in the browser's command line (readable by your other programs); it is worthless once used. The
  browser keeps the session cookie in its own profile.
- The list of security-sensitive files in the approval preview is a heuristic: read the whole diff (it is cut after 200 KB in the panel; use
  `git diff` for the rest).

## Changelog (since v1.0)

**Features**
- **A dashboard you can read** - why a project stopped, whether the application can be used, what to do next, the open problems in plain words and the features by area; buttons that take you to the exact setting, task or test result without changing anything.
- **Live progress** of verification, browser checks, recovery and repair: stages, the running command, its output and a copyable, redacted log.
- **Verification and automatic repair** - authorized build and test commands run by the app in a sandbox that refuses outgoing connections, one issue per problem closed only on evidence, repair rounds within the limits you save, an adaptive context limit, recovery of older projects.
- **Browser testing** - headless Chromium run by the app from checks a Developer asks for, with application defects kept apart from a broken test environment.
- **Notifications** - Windows, and optionally your phone through ntfy.
- **Execution History redesigned** - newest first, grouped by day and iteration, verdicts first, the latest Final Review pinned.

**Fixes**
- A repair over a structural limit is split instead of refused, and a planning failure is shown as it is; the final review answer is recovered when only a field is too long (the limits are now part of the schema); a repair round counts what the final review confirmed later.
- Corrective iterations and the recovery of a final review; the hand-over from a Developer to browser verification; test ids confused with criterion ids in a review; duplicate change requests are detected and an approved one can be cancelled.

## Changelog (v1.0)

What was built and fixed on the way to v1.0, in order. Every step was tested against the fake Codex (no AI requests) unless it says otherwise.

**Features**
- **Live Agent Activity** - what Codex reports while an agent runs (messages, commands, file changes, tool calls), live on its node, redacted and kept in the history.
- **Task Board** - persistent tasks per saved workflow and Project Workspace: create, edit, assign, dependencies (no cycles), states, stored outside the workspace.
- **Project Manager agent** - turns the Requirements (and an Architect's plan) into validated tasks, all-or-nothing; **Run tasks** runs them in dependency order with reviews, corrections and limits.
- **Usage Budget** - an optional credit budget per execution: running agents finish, nothing new starts once it is reached or when a cost is unknown; raise it and resume.
- **Git worktree isolation** - up to three tasks at once, each in its own worktree and branch, merged one by one into an integration branch; conflicts block only that task; hooks never run.
- **Autonomous team (Start Project)** - Architect -> Project Manager -> tasks in parallel worktrees -> final read-only review -> **your explicit approval** before anything goes into your branch; never pushes.
- **Execution profiles** (Economy / Balanced / Quality) - reasoning effort and prompt size per role and task complexity; tokens and estimated cost per phase and task.
- **Restarts** - a project's execution, usage, costs and budget are saved while it runs and restored after a restart of the application; interrupted runs count as unknown cost, nothing is counted twice; the manual planning's cost survives too.
- **Runs outlive the browser** - closing or refreshing the page never stops a run; a page opened again (or a second tab) shows the run in progress with its controls; a workflow never runs twice at once.
- **Waterfall projects and plan approval** - a project's plan waits for your approval before anything reaches the backlog (reject it with feedback and the Architect plans again); Waterfall mode builds one task at a time in the folder itself, without Git; a blocked task stops the project. Every running agent shows its last 5 events on its node.
- **Project memory** - a versioned Blueprint (requirements with stable IDs, revisions that are never rewritten) and a memory of the plan, the tasks and the known issues, kept by the app beside the board and shown in the Project panel. No new AI calls.
- **Context Builder** - project prompts are built from the approved blueprint and the memory within a configurable budget (essentials never cut); memory updates only from validated reports; freshness by file hashes; cost per verified task, estimated apart from reported.
- **Approval modes and interventions** - Manual / Supervised / Autonomous at project level, switchable at safe boundaries; requests applied between agent runs; versioned requirement and architecture changes with completed work kept; a read-only Project Chat answering from stored data (optional *Ask with AI*); external actions blocked until explicitly authorized.
- **Change management** - bug reports and change requests on a running or finished project: deterministic impact analysis (requirement IDs, components, task ids, files, dependencies; no AI call), the impact shown before any work, focused corrective tasks from a template, versioned requirement changes, selective invalidation of memory and evidence, dependents At risk until the fix's real effect (files, interface, database, configuration, dependency) is known, re-verification only after the Reviewer and the tests, the final review repeated only for significant changes, repeated cycles without a restart.
- **Checkpoints and recovery** - a checkpoint (files, board, memory) after every approved task, restore with typed confirmation and Undo, outside changes never overwritten silently, secrets never captured; test evidence reused only while its files, manifests, configuration and tool executables are unchanged; no-progress detection.
- **Agent contracts** - every project role answers a JSON contract the app validates (one correction run, never a loop); every mandatory requirement is covered by a task or deferred with a reason; stable criterion and test IDs; a task completes only on a valid, consistent review, also in Economy; observed command evidence kept apart from what agents report.

**Fixes before the release**
- The Task Board showed the previous workflow's board after loading another workflow and starting a run.
- The unsaved-changes dialog after *New* (a race in taking the baseline), outdated test fixtures (now stricter), a diagnostic script that was counted as a test, an intermittent failure when saving a file another program was reading (saves now retry), the cost of the manual planning lost after a restart, and a test whose "no repository" folder was inside this repository.

**Security hardening (v1.0 audit)**
- **Git** - the orchestrator's Git commands use verified metadata only, lock it while Git runs, and never start a program the repository defines (filters, drivers, includes); a tampered worktree blocks its task.
- **Who may use the app** - loopback only, strict Host / Origin checks (DNS rebinding), a single-use sign-in link (the token is never logged or written to disk) and an HttpOnly, SameSite=Strict session cookie.
- **Agents** - web search off, no KEY / SECRET / TOKEN environment variables for their commands, Codex's Windows sandbox required, browser / computer-use tools refused; a warning that MCP tools run outside the sandbox.
- **Processes** - a Windows Job Object ends everything the app started when it ends, also on a crash.
- **Data** - one credential redaction for history, activity, memory and the Task Board; credential and auto-start folders (`.ssh`, `.aws`, AppData, Startup, PowerShell profile, ...) can never be a workspace.
- **Approval** - the full diff and the security-sensitive files of the exact commit are shown, sensitive changes must be acknowledged, and exactly the reviewed commit is merged.
- **Live verification with the real Codex** (3 requests): read-only and workspace-write limits, resumed sessions, protected Git metadata and process cleanup confirmed; loopback stays reachable and sub-agent isolation is unverified (see *Security: what is NOT guaranteed*).

## License

AI Orchestrator is free software, released under the **GNU General Public License version 2 or later** (`GPL-2.0-or-later`).

```
AI Orchestrator
Copyright (C) 2026 AI Orchestrator contributors

This program is free software; you can redistribute it and/or modify it under the terms of the GNU General Public License
as published by the Free Software Foundation; either version 2 of the License, or (at your option) any later version.

This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty
of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.
```

OpenAI Codex CLI is a separate program with its own license and terms; it is not part of, or distributed with, this project.
